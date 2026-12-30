// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;
using BrowserAI.Registration;
using BrowserAI.Relay;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;
using Microsoft.Win32;
using Velopack.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// The shipping install may be in one folder only, because each Windows user has one copy. A copy in another
/// folder sets nothing up, says why at every start, and leaves the standard install alone when it is uninstalled.
/// </summary>
/// <remarks>
/// Velopack's Setup takes <c>--installto</c>, and a hook that fails does not undo the install (checked at
/// Velopack 1.2.161). So the hooks and every start refuse such a copy themselves.
/// </remarks>
internal sealed class StandardLocationTests
{
    [Test]
    public async Task AShippingCopyOutsideTheStandardFolderIsRefusedAndNothingElseIs()
    {
        using var standard = await ScratchDirectory.CreateAsync("standard-location");
        using var elsewhere = await ScratchDirectory.CreateAsync("standard-location-elsewhere");

        await Assert.That(StandardLocation.ShippingPackId).IsEqualTo(ReleaseLayout.PackId);

        var refused = StandardLocation.Judge(ReleaseLayout.PackId, elsewhere.Path, standard.Path);

        await Assert.That(refused).IsNotNull();
        await Assert.That(refused!.Sentence).Contains($"is in '{elsewhere.Path}'");
        await Assert.That(refused.Sentence).Contains($"installs only into '{standard.Path}'");
        await Assert.That(refused.Sentence).Contains("because each Windows user has one copy");
        await Assert.That(refused.Sentence).EndsWith(StandardLocation.Remedy);
        await Assert.That(StandardLocation.Remedy).IsEqualTo("Uninstall this copy, then run BrowserAI.exe again without --installto.");

        // The parts that a relay answers with: the install root, why, and what to do as part of a sentence.
        var parts = refused.AsRootRefusal();

        await Assert.That(parts.Which).IsEqualTo(JudgedRoot.Install);
        await Assert.That(parts.Root).IsEqualTo(elsewhere.Path);
        await Assert.That(parts.Remedy).IsEqualTo("uninstall this copy, then run BrowserAI.exe again without --installto.");

        // Another case and a separator at the end are still the standard folder.
        await Assert.That(StandardLocation.Judge(ReleaseLayout.PackId, standard.Path, standard.Path)).IsNull();
        await Assert.That(StandardLocation.Judge(ReleaseLayout.PackId, standard.Path.ToUpperInvariant() + "\\", standard.Path)).IsNull();

        // The suite's test pack may be anywhere, and a build that is not installed has no install root.
        await Assert.That(StandardLocation.Judge(ReleaseLayout.TestPackId, elsewhere.Path, standard.Path)).IsNull();
        await Assert.That(StandardLocation.Judge(null, elsewhere.Path, standard.Path)).IsNull();
        await Assert.That(StandardLocation.Judge(ReleaseLayout.PackId, null, standard.Path)).IsNull();

        // The shipping install keeps its data in the default root, whatever it is told.
        await Assert.That(StandardLocation.DataRootFor(ReleaseLayout.PackId, elsewhere.Path)).IsNull();
        await Assert.That(StandardLocation.DataRootFor(ReleaseLayout.TestPackId, elsewhere.Path)).IsEqualTo(elsewhere.Path);
        await Assert.That(StandardLocation.DataRootFor(null, elsewhere.Path)).IsEqualTo(elsewhere.Path);

        // Another pack that was handed none has a folder of its own, and never the shipping install's.
        var other = StandardLocation.DataRootFor(ReleaseLayout.TestPackId, null);

        await Assert.That(other).IsNotNull();
        await Assert.That(other).IsNotEqualTo(LocalAppDataPaths.Default);
        await Assert.That(Path.GetDirectoryName(other)).IsEqualTo(Path.GetDirectoryName(LocalAppDataPaths.Default));
        await Assert.That(StandardLocation.DataRootFor(null, null)).IsNull();

        // And it takes its updates from the production feed.
        await Assert.That(StandardLocation.UpdateSourceFor(ReleaseLayout.PackId, elsewhere.Path)).IsNull();
        await Assert.That(StandardLocation.UpdateSourceFor(ReleaseLayout.TestPackId, elsewhere.Path)).IsEqualTo(elsewhere.Path);
        await Assert.That(StandardLocation.UpdateSourceFor(null, elsewhere.Path)).IsEqualTo(elsewhere.Path);
    }

    /// <summary>
    /// The standard install owns the data root, the apps' entries, the toasts' activator and the link scheme, so
    /// the uninstall of a refused copy leaves them alone. It does take off what an older build of the same copy
    /// added for its own folder: the PATH entry and the task.
    /// </summary>
    [Test]
    public async Task ARefusedCopysHooksSetNothingUpAndItsUninstallTouchesNeitherTheDataRootNorTheClients()
    {
        using var install = await ScratchDirectory.CreateAsync("refused-copy");
        using var standard = await ScratchDirectory.CreateAsync("refused-copy-standard");
        using var data = await ScratchDirectory.CreateAsync("refused-copy-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var kept = Path.Combine(data.Path, "the-standard-installs.txt");
        await File.WriteAllTextAsync(kept, "browsers, sessions and a log");

        var tool = new FakeRegisterAi();
        var store = new ScratchUserPath();
        var tasks = new ScratchLogonTasks();
        var activated = new List<RegistrationIntent>();
        var linked = new List<RegistrationIntent>();
        var asked = 0;

        async Task<HookOutcome> hookAsync(RegistrationIntent intent, string standardRoot) =>
            await HookRegistration.RunAsync(
                intent,
                "9.9.9",
                image,
                tool,
                new LocalAppDataPaths(data.Path),
                store,
                tasks,
                ReleaseLayout.PackId,
                silent: false,
                ask: _ =>
                {
                    asked++;
                    return Task.FromResult(true);
                },
                toastActivator: (asking, _) =>
                {
                    activated.Add(asking);
                    return "registered";
                },
                standardRoot: standardRoot,
                linkScheme: (asking, _) =>
                {
                    linked.Add(asking);
                    return "registered";
                });

        foreach (var intent in new[] { RegistrationIntent.Install, RegistrationIntent.Update, RegistrationIntent.Uninstall })
        {
            var outcome = await hookAsync(intent, standard.Path);

            await Assert.That(outcome.NotSetUp).IsNotNull().Because($"{intent}");
            await Assert.That(outcome.Registrations).IsEmpty().Because($"{intent}");
            await Assert.That(outcome.Disposal).IsNull().Because($"{intent}");
        }

        await Assert.That(tool.Calls).IsEmpty();
        await Assert.That(activated).IsEmpty();
        await Assert.That(linked).IsEmpty();
        await Assert.That(asked).IsEqualTo(0);
        await Assert.That(store.Value).IsNull();
        await Assert.That(tasks.Registered).IsEmpty();
        await Assert.That(string.Join(" | ", Directory.EnumerateFileSystemEntries(data.Path).Select(entry => Path.GetFileName(entry)))).IsEqualTo("the-standard-installs.txt");

        // What an older build of the same copy added for itself is taken off.
        var folder = Path.GetDirectoryName(image)!;
        store.Value = new UserPathValue(folder, RegistryValueKind.ExpandString);
        _ = await tasks.RegisterAsync(SignInTask.NameFor(ReleaseLayout.PackId, install.Path), "<Task/>");

        _ = await hookAsync(RegistrationIntent.Uninstall, standard.Path);

        await Assert.That(store.Value?.Text ?? string.Empty).DoesNotContain(folder);
        await Assert.That(tasks.Registered).IsEmpty();
        await Assert.That(tool.Calls).IsEmpty();

        // With its own folder as the standard one, the same copy is set up like any install.
        var setUp = await hookAsync(RegistrationIntent.Install, install.Path);

        await Assert.That(setUp.NotSetUp).IsNull();
        await Assert.That(tool.Calls).IsNotEmpty();
        await Assert.That(activated).IsEquivalentTo([RegistrationIntent.Install]);
        await Assert.That(store.Value?.Text ?? string.Empty).Contains(folder);
    }

    /// <summary>
    /// A copy elsewhere is known by its folder, also while something holds its program. So its uninstall asks nothing about
    /// the data of the standard install and starts no RegisterAI on the entries of that one.
    /// </summary>
    [Test]
    public async Task ARefusedCopyWhoseProgramCannotBeReadIsRefusedToo()
    {
        using var install = await ScratchDirectory.CreateAsync("refused-copy-held");
        using var standard = await ScratchDirectory.CreateAsync("refused-copy-held-standard");
        using var data = await ScratchDirectory.CreateAsync("refused-copy-held-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();
        var asked = 0;

        using var holder = new FileStream(image, FileMode.Open, FileAccess.Read, FileShare.None, bufferSize: 1, FileOptions.Asynchronous);

        var outcome = await HookRegistration.RunAsync(
            RegistrationIntent.Uninstall,
            "9.9.9",
            image,
            tool,
            new LocalAppDataPaths(data.Path),
            new ScratchUserPath(),
            new ScratchLogonTasks(),
            ReleaseLayout.PackId,
            silent: false,
            ask: _ =>
            {
                asked++;
                return Task.FromResult(false);
            },
            standardRoot: standard.Path);

        await Assert.That(asked).IsEqualTo(0).Because("the uninstall asked whether the data of the standard install goes");
        await Assert.That(outcome.NotSetUp).IsNotNull();
        await Assert.That(tool.Calls).IsEmpty();
    }

    /// <summary>
    /// The exit code makes the installer's log say that the hook failed. An update or an uninstall of such a copy
    /// ends as usual.
    /// </summary>
    [Test]
    public async Task AnInstallThatSetNothingUpEndsWithItsOwnCodeAndNoOtherHookDoes()
    {
        var refused = new StandardLocationRefusal(@"D:\Tools\BrowserAI.app", @"C:\Users\someone\AppData\Local\BrowserAI.app");
        var notSetUp = new HookOutcome([], null, NotSetUp: refused);
        var setUp = new HookOutcome([], null);

        await Assert.That(VelopackStartup.ExitCodeFor(RegistrationIntent.Install, notSetUp)).IsEqualTo(StandardLocation.RefusedExitCode);
        await Assert.That(VelopackStartup.ExitCodeFor(RegistrationIntent.Update, notSetUp)).IsNull();
        await Assert.That(VelopackStartup.ExitCodeFor(RegistrationIntent.Uninstall, notSetUp)).IsNull();
        await Assert.That(VelopackStartup.ExitCodeFor(RegistrationIntent.Install, setUp)).IsNull();

        var lines = new List<(VelopackLogLevel Level, string Message)>();
        VelopackStartup.Mirror(notSetUp, RegistrationIntent.Install, "9.9.9", (level, message, _) => lines.Add((level, message)));

        await Assert.That(lines.Single().Level).IsEqualTo(VelopackLogLevel.Warning);
        await Assert.That(lines.Single().Message).IsEqualTo($"BrowserAI 9.9.9 -- not set up (Install): {refused.Sentence}");
    }

    /// <summary>
    /// A start from the Start Menu, one for the page and the installer's own start have a person watching. Nobody
    /// watches the others, so nobody would close the box.
    /// </summary>
    [Test]
    public async Task ARefusedCopyIsToldInABoxAtAPersonsStartAndNowhereElse()
    {
        await Assert.That(Page.Start.Program.TellsThePersonItWasNotSetUp([], restarted: false)).IsTrue();
        await Assert.That(Page.Start.Program.TellsThePersonItWasNotSetUp([BrowserAI.Background.PageStart.SessionsArgument], restarted: false)).IsTrue();

        await Assert.That(Page.Start.Program.TellsThePersonItWasNotSetUp([Page.Start.Program.ReportArgument, @"C:\report.json"], restarted: false)).IsFalse();
        await Assert.That(Page.Start.Program.TellsThePersonItWasNotSetUp([], restarted: true)).IsFalse();
        await Assert.That(Page.Start.Program.TellsThePersonItWasNotSetUp([AfterUpdate.Argument, "1.2.0"], restarted: false)).IsFalse();
        await Assert.That(Page.Start.Program.TellsThePersonItWasNotSetUp([ToastActivatorRegistration.Argument, "-Embedding"], restarted: false)).IsFalse();
    }

    /// <summary>Without this the relay would say that the background is not running, which does not help.</summary>
    [Test]
    public async Task ARelayInARefusedCopyAnswersEveryCallAtOnceWithWhyAndTheRemedy()
    {
        using var data = await ScratchDirectory.CreateAsync("refused-copy-relay");

        var refused = new StandardLocationRefusal(@"D:\Tools\BrowserAI.app", @"C:\Users\someone\AppData\Local\BrowserAI.app");
        var log = Path.Combine(data.Path, "logs", "browserai.log");

        using var finder = new BackgroundFinder(
            new BackgroundFinderSettings
            {
                PipeName = $"browserai-refused-{Guid.NewGuid():N}",
                RecordPath = Path.Combine(data.Path, "background.json"),
                InstallRoot = refused.InstallRoot,
                DataRoot = data.Path,
                TaskName = "BrowserAI.app sign-in refused",
                Executable = @"D:\Tools\BrowserAI.app\current\BrowserAI.exe",
                Build = "9.9.9",
                LogAt = _ => log,
                NotSetUp = refused.AsRootRefusal(),
                ReadTask = static _ => throw new InvalidOperationException("a refused copy's relay reads no task"),
                FindUpdater = static _ => throw new InvalidOperationException("a refused copy's relay looks for no updater"),
            },
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

        var absence = await finder.ExplainAsync(null);

        await Assert.That(absence).IsTypeOf<BackgroundAbsence.RootRefused>();

        var said = RelayErrors.RootRefused("browser_navigate", ((BackgroundAbsence.RootRefused)absence).Refusal, log);

        await Assert.That(said).Contains($"install root '{refused.InstallRoot}'");
        await Assert.That(said).Contains("'browser_navigate' was NOT run");
        await Assert.That(said).Contains("The person at this computer needs to uninstall this copy, then run BrowserAI.exe again without --installto.");
        await Assert.That(said).Contains("until it is put right");
    }

    /// <summary>Every background and every sweep asks this first.</summary>
    [Test]
    public async Task TheRootJudgementRefusesARefusedCopyBeforeItAsksTheProfile()
    {
        // Both under the profile, so that only the rule about the standard folder can refuse them.
        using var install = await ScratchDirectory.CreateUnderProfileAsync("refused-copy-scope");
        using var data = await ScratchDirectory.CreateUnderProfileAsync("refused-copy-scope-data");

        var refused = InstallRootScope.Judge(data.Path, install.Path, ReleaseLayout.PackId);

        await Assert.That(refused.MayServe).IsFalse();
        await Assert.That(refused.Refusal!).EndsWith(StandardLocation.Remedy);
        await Assert.That(refused.Detail!.Which).IsEqualTo(JudgedRoot.Install);
        await Assert.That(refused.Detail.Remedy).StartsWith("uninstall this copy");

        // The test pack in the same folder is judged by the profile alone, and may serve.
        await Assert.That(InstallRootScope.Judge(data.Path, install.Path, ReleaseLayout.TestPackId).MayServe).IsTrue();
    }
}
