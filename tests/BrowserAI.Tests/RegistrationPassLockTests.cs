// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Registration;
using BrowserAI.TestProbe;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A hook's registration pass and a background's never run at once, in two processes as in one.
/// Also what each does when the other does not end in time, and that no pass begins while
/// Velopack may be ending the install's processes.
/// </summary>
/// <remarks>
/// In the first two tests the hook runs here and the background's side is the suite's probe
/// (<see cref="RegistrationProbe"/>), over entries that are files both sides change
/// (<see cref="SharedRegisterAi"/>). One side's change is held until the other is seen to wait, so
/// nothing depends on how long anything takes. The other tests hold the lock themselves.
/// </remarks>
internal sealed partial class RegistrationPassLockTests
{
    /// <summary>What a pass logs before it waits, up to what it is for.</summary>
    private const string WaitingLine = "Another set-up of the AI apps is under way in this install";

    private const string Version = "9.9.9";

    /// <summary>
    /// Codex switched off on the page while an install's hook registers it ends with no entry in
    /// Codex: the change waits for the hook and then takes the entry out.
    /// </summary>
    /// <remarks>
    /// Without the lock the change finds no entry and ends, and the hook, which read the settings
    /// before the change, then writes Codex's entry against them.
    /// </remarks>
    [Test]
    public async Task CodexSwitchedOffWhileAnInstallRegistersInAnotherProcessEndsWithNoEntry()
    {
        using var install = await ScratchDirectory.CreateAsync("pass-lock-install");
        using var data = await ScratchDirectory.CreateAsync("pass-lock-install-data");
        using var shared = await ScratchDirectory.CreateAsync("pass-lock-install-shared");
        using var scope = new JobObjectScope();

        var image = await InstalledLayout.CreateAsync(install.Path);
        var hold = SharedRegisterAi.HoldOf(shared.Path, "hook");

        await File.WriteAllTextAsync(hold, "until the change waits");

        var hook = HookAsync(RegistrationIntent.Install, image, new SharedRegisterAi(shared.Path, "hook"), data.Path);

        await WaitUntilAsync(() => File.Exists(SharedRegisterAi.BegunBy(shared.Path, "hook")) || hook.IsCompleted, "the install's hook never began to register");

        var background = await StartTheBackgroundAsync(scope, image, data.Path, shared.Path, RegistrationProbe.CodexOff);

        File.Delete(hold);

        var installed = await hook.WaitAsync(TestDefaults.ProcessHang);

        await TheBackgroundEndsAsync(scope, background, shared.Path);

        await Assert.That(installed.IsWhatWasAskedFor).IsTrue();
        await Assert.That((await RegistrationSettingsFile.In(data.Path).ReadAsync()).Settings!.IsSetUpIn(SharedRegisterAi.Codex)).IsFalse();
        await Assert.That(await SharedRegisterAi.EntryAsync(shared.Path, SharedRegisterAi.Codex)).IsNull().Because("the settings say Codex is off");
        await Assert.That(await SharedRegisterAi.EntryAsync(shared.Path, SharedRegisterAi.ClaudeCode)).IsEqualTo(InstalledLayout.ServerIn(install.Path));
        await Assert.That(File.Exists(SharedRegisterAi.Overlap(shared.Path))).IsFalse().Because("two runs of RegisterAI were under way at once");
    }

    /// <summary>
    /// An uninstall whose hook meets a background's register under way leaves no entry: the hook
    /// waits for it and then takes every entry out.
    /// </summary>
    /// <remarks>
    /// Without the lock the hook finds no entry to take out and ends, and the register then writes
    /// both. The background here serves no pipe, so the hook cannot ask it to stop.
    /// </remarks>
    [Test]
    public async Task AnUninstallThatMeetsARegisterInAnotherProcessLeavesNoEntry()
    {
        using var install = await ScratchDirectory.CreateAsync("pass-lock-uninstall");
        using var data = await ScratchDirectory.CreateAsync("pass-lock-uninstall-data");
        using var shared = await ScratchDirectory.CreateAsync("pass-lock-uninstall-shared");
        using var scope = new JobObjectScope();

        var image = await InstalledLayout.CreateAsync(install.Path);
        var hold = SharedRegisterAi.HoldOf(shared.Path, RegistrationProbe.Who);

        await File.WriteAllTextAsync(hold, "until the hook waits");

        var background = await LaunchTheBackgroundAsync(scope, image, data.Path, shared.Path, RegistrationProbe.Start);

        await WaitUntilAsync(() => File.Exists(SharedRegisterAi.BegunBy(shared.Path, RegistrationProbe.Who)) || background.HasExited, "the background's pass never began to register");

        // With more time than Velopack gives a hook, because the test itself can be late to let the background go on.
        var hook = HookAsync(RegistrationIntent.Uninstall, image, new SharedRegisterAi(shared.Path, "hook"), data.Path, passWait: TestDefaults.ProcessHang);

        await UntilAsync(async () => hook.IsCompleted || (await ProbeProcess.ReadProcessLogAsync(data.Path)).Contains(WaitingLine, StringComparison.Ordinal), "the hook neither waited for the background's pass nor ended");

        File.Delete(hold);

        _ = await hook.WaitAsync(TestDefaults.ProcessHang);

        await TheBackgroundEndsAsync(scope, background, shared.Path);

        foreach (var app in new[] { SharedRegisterAi.ClaudeCode, SharedRegisterAi.Codex })
        {
            await Assert.That(await SharedRegisterAi.EntryAsync(shared.Path, app)).IsNull().Because($"{app} still names an install that is gone");
        }

        await Assert.That(File.Exists(SharedRegisterAi.Overlap(shared.Path))).IsFalse().Because("two runs of RegisterAI were under way at once");
    }

    /// <summary>
    /// An install that does not get the lock in time registers its clients all the same, writes the
    /// record and does the rest of its work.
    /// </summary>
    /// <remarks>
    /// It cannot leave the clients to the pass it waited for: Velopack ends that pass once the hook
    /// has returned, and a silent install starts no BrowserAI after it.
    /// </remarks>
    [Test]
    public async Task AnInstallThatDoesNotGetTheLockRegistersAllTheSame()
    {
        using var install = await ScratchDirectory.CreateAsync("pass-lock-refused");
        using var data = await ScratchDirectory.CreateAsync("pass-lock-refused-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();
        var userPath = new ScratchUserPath();
        var tasks = new ScratchLogonTasks();

        await using var other = await HeldByAnotherAsync(install.Path, data.Path);

        var outcome = await HookAsync(RegistrationIntent.Install, image, tool, data.Path, userPath, tasks, TimeSpan.Zero);

        await Assert.That(outcome.IsWhatWasAskedFor).IsTrue();
        await Assert.That(outcome.Registrations.Count).IsEqualTo(TestApps.All.Count);

        foreach (var client in TestApps.All)
        {
            await Assert.That(outcome.For(client.Key).Status).IsEqualTo(RegistrationStatus.Registered);
            await Assert.That(tool.UserEntry(client.Key)).IsEqualTo(InstalledLayout.ServerIn(install.Path));
        }

        await Assert.That(File.Exists(RegistrationRecord.PathFor(data.Path))).IsTrue();
        await Assert.That(await ProbeProcess.ReadProcessLogAsync(data.Path)).Contains("The Install goes on without waiting any longer");
        await Assert.That(userPath.Writes).IsEqualTo(1);
        await Assert.That(tasks.Registered.Count).IsEqualTo(1);
    }

    /// <summary>
    /// The pass that has the lock can be a switch a person flips on the page, and it writes the same settings. An
    /// install without the lock leaves that file alone, and the next pass writes down what it removed.
    /// </summary>
    [Test]
    public async Task AnInstallThatDoesNotGetTheLockWritesNothingIntoTheSettings()
    {
        using var install = await ScratchDirectory.CreateAsync("pass-lock-settings");
        using var data = await ScratchDirectory.CreateAsync("pass-lock-settings-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();
        var file = RegistrationSettingsFile.In(data.Path);

        _ = await HookAsync(RegistrationIntent.Install, image, tool, data.Path);

        await file.WriteAsync(RegistrationSettings.Defaults.With("codex", on: false));

        await using (await HeldByAnotherAsync(install.Path, data.Path))
        {
            var withoutTheLock = await HookAsync(RegistrationIntent.Install, image, tool, data.Path, passWait: TimeSpan.Zero);

            await Assert.That(tool.UserEntry("codex")).IsNull().Because(withoutTheLock.For("codex").Detail);
            await Assert.That(string.Join(" ", (await file.ReadAsync()).Settings!.ToTakeOut)).IsEqualTo("codex");

            // An entry that the settings do not name as one to remove stays too, because that would have to be written first.
            await file.WriteAsync(RegistrationSettings.Defaults.With("codex", on: false) with { ToTakeOut = [] });
            tool.Register("codex", InstalledLayout.ServerIn(install.Path));

            _ = await HookAsync(RegistrationIntent.Install, image, tool, data.Path, passWait: TimeSpan.Zero);

            await Assert.That(tool.UserEntry("codex")).IsNotNull();
            await Assert.That((await file.ReadAsync()).Settings!.ToTakeOut).IsEmpty();
        }

        // With the lock it is written down. The hook tries that once, and a virus scanner can have the file.
        await KeptOnRed.WaitUntilOthersLetGoAsync(data.Path);

        var withTheLock = await HookAsync(RegistrationIntent.Install, image, tool, data.Path);

        await Assert.That(tool.UserEntry("codex")).IsNull().Because(withTheLock.For("codex").Detail);
        await Assert.That((await file.ReadAsync()).Settings!.ToTakeOut).IsEmpty();
        await Assert.That((await file.ReadAsync()).Settings!.IsSetUpIn("codex")).IsFalse();
    }

    [Test]
    public async Task AnUninstallThatDoesNotGetTheLockTakesTheEntriesOutAllTheSame()
    {
        using var install = await ScratchDirectory.CreateAsync("pass-lock-goes-on");
        using var data = await ScratchDirectory.CreateAsync("pass-lock-goes-on-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();

        _ = await HookAsync(RegistrationIntent.Install, image, tool, data.Path);

        await Assert.That(tool.UserEntry("codex")).IsNotNull();

        await using var other = await HeldByAnotherAsync(install.Path, data.Path);

        var outcome = await HookAsync(RegistrationIntent.Uninstall, image, tool, data.Path, passWait: TimeSpan.Zero);

        await Assert.That(outcome.IsWhatWasAskedFor).IsTrue();
        await Assert.That(tool.UserEntry("codex")).IsNull();
        await Assert.That(tool.UserEntry("claude-code")).IsNull();
        await Assert.That(await ProbeProcess.ReadProcessLogAsync(data.Path)).Contains("without waiting any longer");
    }

    /// <summary>
    /// A change on the page that does not get the lock in time is refused before it is written, a
    /// switch and a set-up alike, and says why.
    /// </summary>
    [Test]
    public async Task AChangeThatDoesNotGetTheLockIsRefusedBeforeItIsWritten()
    {
        using var install = await ScratchDirectory.CreateAsync("pass-lock-change");
        using var data = await ScratchDirectory.CreateAsync("pass-lock-change-data");
        using var log = new CapturingLoggerProvider();

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();

        await using var follower = new SettingsFollower(image, tool, data.Path, ScratchLogonTasks.AppId, Version, log.CreateLogger("follower"), passWait: TimeSpan.Zero);
        await using var other = await HeldByAnotherAsync(install.Path, data.Path);

        var changed = await follower.ChangeAsync(settings => settings.With(TestApps.Codex.Key, on: false));
        var ran = false;
        var said = await follower.RunAsync(
            settings => settings.With(TestApps.Codex.Key, on: false),
            _ =>
            {
                ran = true;
                return Task.FromResult("it ran");
            },
            why => why);

        await Assert.That(changed.NotFollowed).Contains("still under way in this install");
        await Assert.That(follower.Last).IsEqualTo(changed);
        await Assert.That(said).Contains("still under way in this install");
        await Assert.That(ran).IsFalse();
        await Assert.That(File.Exists(follower.Settings.Where)).IsFalse();
        await Assert.That(tool.Calls.Count).IsEqualTo(0);
    }

    /// <summary>
    /// A start's pass waits again as often as another pass outlasts its wait. If it took the first
    /// refusal for its answer, no client would be set up until the next start.
    /// </summary>
    [Test]
    public async Task AStartsPassWaitsAgainUntilTheOtherPassHasEnded()
    {
        using var install = await ScratchDirectory.CreateAsync("pass-lock-again");
        using var data = await ScratchDirectory.CreateAsync("pass-lock-again-data");
        using var log = new CapturingLoggerProvider();

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();
        var clock = new ManualClock();

        await using var follower = new SettingsFollower(image, tool, data.Path, ScratchLogonTasks.AppId, Version, log.CreateLogger("follower"), clock, TimeSpan.FromMilliseconds(20));
        await using var other = await HeldByAnotherAsync(install.Path, data.Path);

        var start = follower.FollowAfterStartingAsync();

        await WaitUntilAsync(() => Waits(log) > 2 || start.IsCompleted, "the start neither waited again nor ended");
        await Assert.That(start.IsCompleted).IsFalse();
        await Assert.That(tool.Calls.Count).IsEqualTo(0);

        await other.DisposeAsync();
        await WaitUntilAsync(() => clock.TimersCreated > 0 || start.IsCompleted, "the start neither took the lock nor ended");

        clock.Advance(ProcessBounds.AfterAnotherPass);

        var outcome = await start.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(outcome.NotFollowed).IsNull();
        await Assert.That(tool.UserEntry("codex")).IsEqualTo(InstalledLayout.ServerIn(install.Path));
    }

    /// <summary>
    /// A pass that waited for another process's starts no RegisterAI until
    /// <see cref="ProcessBounds.AfterAnotherPass"/> is over, and none at all when the background
    /// stops in that time.
    /// </summary>
    /// <remarks>
    /// Velopack ends the background and everything it started once a hook has returned, and a
    /// RegisterAI that is ended while it starts a client leaves that client suspended.
    /// </remarks>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task APassThatWaitedForAHooksStartsNothingBeforeVelopackHasEndedTheInstall(bool stops)
    {
        using var install = await ScratchDirectory.CreateAsync("pass-lock-after");
        using var data = await ScratchDirectory.CreateAsync("pass-lock-after-data");

        var image = await InstalledLayout.CreateAsync(install.Path);

        using var log = new CapturingLoggerProvider();

        var tool = new FakeRegisterAi();
        var clock = new ManualClock();

        await using var follower = new SettingsFollower(image, tool, data.Path, ScratchLogonTasks.AppId, Version, log.CreateLogger("follower"), clock, passWait: TestDefaults.InProcessHang);
        await using var other = await HeldByAnotherAsync(install.Path, data.Path);

        var pass = follower.FollowAsync(RegistrationIntent.Start);

        await WaitUntilAsync(() => Waits(log) > 0 || pass.IsCompleted, "the pass neither waited nor ended");
        await other.DisposeAsync();
        await WaitUntilAsync(() => clock.TimersCreated > 0 || pass.IsCompleted, "the pass neither took the lock nor ended");

        clock.Advance(ProcessBounds.AfterAnotherPass - TimeSpan.FromTicks(ManualClock.OneTick));

        await Assert.That(pass.IsCompleted).IsFalse();
        await Assert.That(tool.Calls.Count).IsEqualTo(0);

        if (stops)
        {
            await follower.DisposeAsync().AsTask().WaitAsync(TestDefaults.InProcessHang);
        }
        else
        {
            clock.AdvanceTicks(ManualClock.OneTick);
        }

        var outcome = await pass.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(tool.Calls.Count is 0).IsEqualTo(stops);
        await Assert.That(outcome.NotFollowed is null).IsEqualTo(!stops).Because(outcome.NotFollowed ?? "it ran");
    }

    /// <summary>
    /// A stop ends a wait for another process's pass at once, so an uninstall that asks a background
    /// to end is never held up by the pass that background waits for.
    /// </summary>
    /// <remarks>
    /// The other pass holds the lock until after the assertions, so only the stop can have ended the
    /// wait.
    /// </remarks>
    [Test]
    public async Task AStopEndsTheWaitForAnotherProcessesPass()
    {
        using var install = await ScratchDirectory.CreateAsync("pass-lock-stop");
        using var data = await ScratchDirectory.CreateAsync("pass-lock-stop-data");
        using var log = new CapturingLoggerProvider();

        var image = await InstalledLayout.CreateAsync(install.Path);
        using var stopping = new CancellationTokenSource();

        await using var other = await HeldByAnotherAsync(install.Path, data.Path);

        var taking = RegistrationPassLock.TakeAsync(RegistrationIntent.Start, install.Path, data.Path, TestDefaults.InProcessHang, log.CreateLogger("lock"), stopping: stopping.Token);

        await WaitUntilAsync(() => Waits(log) > 0 || taking.IsCompleted, "the lock was neither waited for nor answered");
        await stopping.CancelAsync();

        await using var stopped = await taking.WaitAsync(TestDefaults.ProcessHang);

        await Assert.That(stopped.NotHeld).IsEqualTo("BrowserAI is stopping");
        await Assert.That(stopped.MayComeFree).IsFalse();

        await using var follower = new SettingsFollower(image, new FakeRegisterAi(), data.Path, ScratchLogonTasks.AppId, Version, log.CreateLogger("follower"), passWait: TestDefaults.ProcessHang);

        var pass = follower.FollowAsync(RegistrationIntent.Start);

        await WaitUntilAsync(() => Waits(log) > 1 || pass.IsCompleted, "the pass neither waited nor ended");
        await follower.DisposeAsync().AsTask().WaitAsync(TestDefaults.InProcessHang);

        var outcome = await pass.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(outcome.NotFollowed).Contains("BrowserAI is stopping");
        await Assert.That(other.Held).IsTrue();
    }

    /// <summary>
    /// A set-up asked for on the page while an uninstall runs is refused: it would add an entry the
    /// uninstall has already taken out.
    /// </summary>
    [Test]
    public async Task ASetUpOnThePageDuringAnUninstallIsRefused()
    {
        using var install = await ScratchDirectory.CreateAsync("pass-lock-marker");
        using var data = await ScratchDirectory.CreateAsync("pass-lock-marker-data");
        using var log = new CapturingLoggerProvider();

        var image = await InstalledLayout.CreateAsync(install.Path);

        _ = await HookAsync(RegistrationIntent.Uninstall, image, new FakeRegisterAi(), data.Path);

        await using var follower = new SettingsFollower(image, new FakeRegisterAi(), data.Path, ScratchLogonTasks.AppId, Version, log.CreateLogger("follower"));

        var said = await follower.RunAsync(null, _ => Task.FromResult("it ran"), why => why);

        await Assert.That(said).Contains("being uninstalled");
    }

    /// <summary>
    /// A lock that cannot be opened at all is an answer at once and not a wait: the start's pass ends
    /// and says what refused it.
    /// </summary>
    /// <remarks>The name is taken here by another kind of kernel object, so no mutex can be made on it.</remarks>
    [Test]
    public async Task ALockThatCannotBeOpenedIsAnAnswerAndNotAWait()
    {
        using var install = await ScratchDirectory.CreateAsync("pass-lock-refusal");
        using var data = await ScratchDirectory.CreateAsync("pass-lock-refusal-data");
        using var log = new CapturingLoggerProvider();
        using var taken = new EventWaitHandle(initialState: false, EventResetMode.ManualReset, RegistrationPassLock.NameFor(install.Path, data.Path));

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();

        await using var refused = await RegistrationPassLock.TakeAsync(RegistrationIntent.Start, install.Path, data.Path, RegistrationPassLock.BackgroundWait, log.CreateLogger("lock"));

        await Assert.That(refused.Held).IsFalse();
        await Assert.That(refused.MayComeFree).IsFalse().Because("a start would wait again for a lock that never comes free");

        await using var follower = new SettingsFollower(image, tool, data.Path, ScratchLogonTasks.AppId, Version, log.CreateLogger("follower"));

        var outcome = await follower.FollowAfterStartingAsync().WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(outcome.NotFollowed).Contains("could not be opened");
        await Assert.That(tool.Calls.Count).IsEqualTo(0);
        await Assert.That(Waits(log)).IsEqualTo(0);
    }

    /// <summary>
    /// The lock is one per install root and data root, whatever the spelling, so a test pack never
    /// waits for the shipping install.
    /// </summary>
    [Test]
    public async Task TheLockIsOnePerInstallRootAndDataRoot()
    {
        using var first = await ScratchDirectory.CreateAsync("pass-lock-name");
        using var second = await ScratchDirectory.CreateAsync("pass-lock-name-other");

        var name = RegistrationPassLock.NameFor(first.Path, second.Path);

        await Assert.That(name).StartsWith(RegistrationPassLock.MutexPrefix);
        await Assert.That(RegistrationPassLock.NameFor(first.Path.ToUpperInvariant() + Path.DirectorySeparatorChar, second.Path)).IsEqualTo(name);
        await Assert.That(RegistrationPassLock.NameFor(second.Path, first.Path)).IsNotEqualTo(name);
        await Assert.That(RegistrationPassLock.NameFor(first.Path, first.Path)).IsNotEqualTo(name);

        await using var held = await HeldByAnotherAsync(first.Path, second.Path);
        using var log = new CapturingLoggerProvider();
        await using var beside = await RegistrationPassLock.TakeAsync(RegistrationIntent.Install, second.Path, first.Path, TimeSpan.Zero, log.CreateLogger("beside"));

        await Assert.That(beside.Held).IsTrue();
        await Assert.That(beside.Waited).IsEqualTo(TimeSpan.Zero);
    }

    /// <summary>How many times a pass has begun to wait for another.</summary>
    private static int Waits(CapturingLoggerProvider log) =>
        log.Records.Count(record => record.Message.StartsWith(WaitingLine, StringComparison.Ordinal));

    /// <summary>Takes the lock the way another process's pass holds it.</summary>
    private static async Task<RegistrationPassLock> HeldByAnotherAsync(string installRoot, string dataRoot)
    {
        using var log = new CapturingLoggerProvider();

        var held = await RegistrationPassLock.TakeAsync(RegistrationIntent.Install, installRoot, dataRoot, TimeSpan.Zero, log.CreateLogger("other"));

        await Assert.That(held.Held).IsTrue().Because(held.NotHeld ?? string.Empty);

        return held;
    }

    /// <summary>Starts the background's side in a process of its own.</summary>
    private static Task<LaunchedProcess> LaunchTheBackgroundAsync(JobObjectScope scope, string image, string dataRoot, string shared, string what) =>
        scope.LaunchAsync(Path.Combine(AppContext.BaseDirectory, ProbeImage.Name + ".exe"), shared, "follow-settings", image, dataRoot, shared, what);

    /// <summary>Starts the background's side and returns once it waits for the hook's pass or has ended without waiting.</summary>
    private static async Task<LaunchedProcess> StartTheBackgroundAsync(JobObjectScope scope, string image, string dataRoot, string shared, string what)
    {
        var background = await LaunchTheBackgroundAsync(scope, image, dataRoot, shared, what);

        await UntilAsync(
            async () => background.HasExited || File.Exists(RegistrationProbe.OutcomeIn(shared)) || (await LogAsync(shared)).Contains(WaitingLine, StringComparison.Ordinal),
            "the background's change neither waited for the hook's pass nor ended");

        return background;
    }

    /// <summary>Waits for the background's side to conclude and end.</summary>
    private static async Task TheBackgroundEndsAsync(JobObjectScope scope, LaunchedProcess background, string shared)
    {
        await WaitUntilAsync(() => background.HasExited, "the background's side never ended");
        await Assert.That(File.Exists(RegistrationProbe.OutcomeIn(shared))).IsTrue().Because(await scope.SaidByAsync(background.Id));
    }

    /// <summary>What the background's side has logged so far. Its writer may be adding a line meanwhile.</summary>
    private static async Task<string> LogAsync(string shared)
    {
        var path = RegistrationProbe.LogIn(shared);

        if (!File.Exists(path))
        {
            return string.Empty;
        }

        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        return await reader.ReadToEndAsync();
    }

    /// <summary>Waits for a condition that takes a read to see, bounded by the suite's hang detector for another process.</summary>
    private static async Task UntilAsync(Func<Task<bool>> condition, string whatWentWrong)
    {
        var began = System.Diagnostics.Stopwatch.GetTimestamp();

        while (!await condition())
        {
            if (System.Diagnostics.Stopwatch.GetElapsedTime(began) > TestDefaults.ProcessHang)
            {
                throw new TimeoutException($"{whatWentWrong}, within {TestDefaults.ProcessHang}.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }
    }

    /// <summary>Runs one hook the way Velopack does, against a scratch install, PATH and scheduler, and with all the time it needs.</summary>
    private static Task<HookOutcome> HookAsync(
        RegistrationIntent intent,
        string image,
        IRegisterAi tool,
        string dataRoot,
        ScratchUserPath? userPath = null,
        ILogonTasks? tasks = null,
        TimeSpan? passWait = null) =>
        HookRegistration.RunAsync(
            intent,
            Version,
            image,
            tool,
            new LocalAppDataPaths(dataRoot),
            userPath ?? new ScratchUserPath(),
            tasks ?? new ScratchLogonTasks(),
            ScratchLogonTasks.AppId,
            passWait: passWait,
            clock: new StandingClock());
}
