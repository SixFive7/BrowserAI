// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using BrowserAI.Interop;
using BrowserAI.Protocol;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// Which process a session waits on to know that its browser ended, and which windows are that browser's. A
/// visible session counts what a person does in its browser as use, and knows the browser by the process that
/// owns the window in front.
/// </summary>
internal sealed class BrowserExitWatchTests
{
    /// <summary>
    /// A real browser that shows a window is known by that window, whichever of its processes owns it.
    /// </summary>
    /// <remarks>
    /// The browser starts with the arguments Playwright gives a visible one that decide which process shows the
    /// window, and on a desktop of the suite's own, so nobody sees it.
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task ARealBrowsersWindowBelongsToTheBrowserThatIsWatched(string browser)
    {
        var firefox = browser is ProvisionedBrowsers.Firefox;

        if (firefox)
        {
            await SuiteEnvironment.RequireProvisionedFirefoxAsync();
        }
        else
        {
            await SuiteEnvironment.RequireProvisionedChromiumAsync();
        }

        using var scratch = await ScratchDirectory.CreateAsync($"window-owner-{browser}");

        var executable = firefox ? BrowserAiPaths.FirefoxExecutable : BrowserAiPaths.ExpectedChromiumExecutable;
        var profile = Path.Combine(scratch.Path, "profile");

        _ = Directory.CreateDirectory(profile);

        string[] arguments = firefox
            ? ["-no-remote", "-wait-for-browser", "-foreground", "-profile", profile, "about:blank"]
            : [$"--user-data-dir={profile}", "--no-first-run", "--no-default-browser-check", "--disable-component-update", "about:blank"];

        using var desktop = PrivateDesktop.Create($"window-owner-{browser}");
        using var job = JobObject.CreateKillOnClose();
        using var started = await desktop.LaunchAsync(job, executable, arguments, scratch.Path, ChildEnvironment.Build());

        // Read, because a browser whose pipe is full stops.
        _ = started.StandardOutput.CopyToAsync(Stream.Null);
        _ = started.StandardError.CopyToAsync(Stream.Null);

        var shown = Stopwatch.StartNew();
        var owner = await OwnerOfTheWindowAsync(desktop, job, firefox ? "MozillaWindowClass" : "Chrome_WidgetWin_1");

        shown.Stop();

        // The process that started the browser is the test host here, and the session's Node in the product.
        using var watch = BrowserExitWatch.Start(job, Environment.ProcessId, executable, _ => { });

        await Assert.That(watch).IsNotNull();

        await (TestContext.Current?.OutputWriter.WriteLineAsync(
            $"{browser}: started pid {started.Id}, watched pid {watch!.Browser.ProcessId}, and the window belongs to pid {owner}, which showed it after {shown.Elapsed.TotalSeconds:F1} s") ?? Task.CompletedTask);

        await Assert.That(watch!.HasAWindowOf(owner)).IsTrue();

        // Somebody else's window is not the browser's.
        await Assert.That(watch.HasAWindowOf(Environment.ProcessId)).IsFalse();
    }

    /// <summary>
    /// The browser is the one the session's Node started, whichever process of the same program is older. A
    /// window of either is the browser's; that of another session's browser, or of another program in the same
    /// job, is not.
    /// </summary>
    [Test]
    public async Task TheBrowserIsTheProcessThatNodeStartedAndNoOlderHelper()
    {
        using var scratch = await ScratchDirectory.CreateAsync("exit-watch-helper");
        using var scope = new JobObjectScope();
        using var another = new JobObjectScope();

        var (helper, image) = await PlantedProcess.CreateSuspendedInAsync(scope, Path.Combine(scratch.Path, "browser"));
        var browser = await scope.LaunchAsync(image, scratch.Path);
        var stranger = await scope.LaunchAsync(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"), scratch.Path);
        var elsewhere = await another.LaunchAsync(image, scratch.Path);

        await Assert.That(ProcessIdentity.CreationTimeOf(helper)).IsLessThanOrEqualTo(ProcessIdentity.CreationTimeOf(browser.Id));

        var ended = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watch = BrowserExitWatch.Start(scope.Job, Environment.ProcessId, image, ended.SetResult);

        await Assert.That(watch!.Browser.ProcessId).IsEqualTo(browser.Id);

        await Assert.That(watch.HasAWindowOf(browser.Id)).IsTrue();
        await Assert.That(watch.HasAWindowOf(helper)).IsTrue();
        await Assert.That(watch.HasAWindowOf(stranger.Id)).IsFalse();
        await Assert.That(watch.HasAWindowOf(elsewhere.Id)).IsFalse();

        // The helper's end says nothing, and the browser's does.
        ProcessIdentity.Terminate(helper, ProcessIdentity.CreationTimeOf(helper));

        await Assert.That(ended.Task.IsCompleted).IsFalse();

        ProcessIdentity.Terminate(browser.Id, ProcessIdentity.CreationTimeOf(browser.Id));

        await Assert.That(await ended.Task.WaitAsync(TestDefaults.ProcessHang)).IsEqualTo(ProcessIdentity.TerminationExitCode);

        // Nothing is the browser's once the watch is let go of.
        watch.Dispose();

        await Assert.That(watch.HasAWindowOf(browser.Id)).IsFalse();
    }

    /// <summary>
    /// A helper is not taken for a browser that Windows does not let this process read, and of two browsers
    /// neither is chosen. The session looks again after its next call.
    /// </summary>
    [Test]
    public async Task ABrowserThatCannotBeToldFromTheOthersIsNotWatchedYet()
    {
        using var scratch = await ScratchDirectory.CreateAsync("exit-watch-unsure");
        using var scope = new JobObjectScope();

        var (_, image) = await PlantedProcess.CreateSuspendedInAsync(scope, Path.Combine(scratch.Path, "browser"));
        var browser = await scope.LaunchAsync(image, scratch.Path);
        var second = await scope.LaunchAsync(image, scratch.Path);

        await Assert.That(BrowserExitWatch.Start(scope.Job, Environment.ProcessId, image, _ => { })).IsNull();

        ProcessIdentity.DenyEveryOpen(browser.Id);
        ProcessIdentity.DenyEveryOpen(second.Id);

        await Assert.That(BrowserExitWatch.Start(scope.Job, Environment.ProcessId, image, _ => { })).IsNull();
    }

    /// <summary>The process in the job that owns a visible window of this class on the desktop.</summary>
    private static async Task<int> OwnerOfTheWindowAsync(PrivateDesktop desktop, JobObject job, string className)
    {
        int? found = null;

        await WaitUntilAsync(
            () =>
            {
                var members = job.ProcessIds();

                found = desktop.TopLevelWindows()
                    .Where(window => TopLevelWindows.IsVisible(window) && TopLevelWindows.ClassNameOf(window) == className)

                    // Asked once, because a window that closes in between has no owner at the second question.
                    .Select(static window => (int?)TopLevelWindows.ProcessIdOf(window))
                    .FirstOrDefault(owner => members.Contains(owner!.Value));

                return found is not null;
            },
            $"the browser showed no window of the class '{className}'",
            TestDefaults.ProcessHang);

        return found!.Value;
    }
}
