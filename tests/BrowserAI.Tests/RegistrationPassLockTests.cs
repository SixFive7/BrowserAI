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
/// A hook's registration pass and a background's never run at once, in two processes as in one,
/// what each does when the other does not end in time leaves no entry against the settings and
/// holds up no hook, and none begins while Velopack may be ending the install's processes.
/// </summary>
/// <remarks>
/// <para>
/// <b>Added 2026-12-25 with <see cref="RegistrationPassLock"/>.</b> The first two arms are two
/// processes: the hook runs here and the background's side is the suite's probe
/// (<see cref="RegistrationProbe"/>), over entries that are files both sides change
/// (<see cref="SharedRegisterAi"/>). What they assert is the state the two end in, and nothing
/// in them depends on how long anything takes: one side's change is held until the other is
/// seen to wait, or, without the lock, to have ended.
/// </para>
/// <para>
/// <b>The others hold the lock themselves</b> and drive one side against it.
/// </para>
/// </remarks>
internal sealed partial class RegistrationPassLockTests
{
    /// <summary>What a pass logs before it waits, up to what it is for.</summary>
    private const string WaitingLine = "Another set-up of BrowserAI's clients is under way in this install";

    /// <summary>The version every arm's passes run as.</summary>
    private const string Version = "9.9.9";

    /// <summary>
    /// Codex switched off on the page while an install's hook registers it, in another process,
    /// ends with no entry in Codex: the change waits for the hook and then takes the entry out.
    /// </summary>
    /// <remarks>
    /// Red without the lock, on either side: the change read that Codex had no entry, found
    /// nothing to do and ended, and the hook, which had read the settings before the change,
    /// then wrote Codex's entry against them.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        await BackgroundServerRig.WaitUntilAsync(() => File.Exists(SharedRegisterAi.BegunBy(shared.Path, "hook")) || hook.IsCompleted, "the install's hook never began to register");

        var background = await StartTheBackgroundAsync(scope, image, data.Path, shared.Path, RegistrationProbe.CodexOff);

        File.Delete(hold);

        var installed = await hook.WaitAsync(TestDefaults.ProcessHang);

        await TheBackgroundEndsAsync(scope, background, shared.Path);

        await Assert.That(installed.IsWhatWasAskedFor).IsTrue();
        await Assert.That((await RegistrationSettingsFile.In(data.Path).ReadAsync()).Settings!.IsSetUpIn(RegistrationClient.Codex)).IsFalse();
        await Assert.That(await SharedRegisterAi.EntryAsync(shared.Path, RegistrationClient.Codex.ToolId)).IsNull().Because("the settings say Codex is off");
        await Assert.That(await SharedRegisterAi.EntryAsync(shared.Path, RegistrationClient.ClaudeCode.ToolId)).IsEqualTo(InstalledLayout.ServerIn(install.Path));
        await Assert.That(File.Exists(SharedRegisterAi.Overlap(shared.Path))).IsFalse().Because("two runs of RegisterAI were under way at once");
    }

    /// <summary>
    /// An uninstall whose hook meets a background's register under way, in another process,
    /// leaves no entry: the hook waits for it and then takes every entry out.
    /// </summary>
    /// <remarks>
    /// Red without the lock, on either side: the hook found no entry to take out and ended, and
    /// the register then wrote both. The background here serves no pipe, which is the one the
    /// hook could not ask to stop; one that did not end within the stop's bound is the same.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        await BackgroundServerRig.WaitUntilAsync(() => File.Exists(SharedRegisterAi.BegunBy(shared.Path, RegistrationProbe.Who)) || background.HasExited, "the background's pass never began to register");

        var hook = HookAsync(RegistrationIntent.Uninstall, image, new SharedRegisterAi(shared.Path, "hook"), data.Path);

        await UntilAsync(async () => hook.IsCompleted || (await ProbeProcess.ReadProcessLogAsync(data.Path)).Contains(WaitingLine, StringComparison.Ordinal), "the hook neither waited for the background's pass nor ended");

        File.Delete(hold);

        _ = await hook.WaitAsync(TestDefaults.ProcessHang);

        await TheBackgroundEndsAsync(scope, background, shared.Path);

        foreach (var client in RegistrationClient.All)
        {
            await Assert.That(await SharedRegisterAi.EntryAsync(shared.Path, client.ToolId)).IsNull().Because($"{client.DisplayName} still names an install that is gone");
        }

        await Assert.That(File.Exists(SharedRegisterAi.Overlap(shared.Path))).IsFalse().Because("two runs of RegisterAI were under way at once");
    }

    /// <summary>
    /// An install that does not get the lock in time registers its clients all the same, writes
    /// the record and does the rest of its work, and its log says it did not wait any longer.
    /// </summary>
    /// <remarks>
    /// Velopack ends the pass it waited for once the hook has returned, and a silent install
    /// starts no BrowserAI after it. <i>Turned round 2026-12-26 (previously
    /// <c>AnInstallThatDoesNotGetTheLockRegistersNothingAndDoesTheRest</c>)</i>: red against the
    /// install that left the clients to that pass, which registered nothing and wrote no record.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
        await Assert.That(outcome.Registrations.Count).IsEqualTo(RegistrationClient.All.Count);

        foreach (var client in RegistrationClient.All)
        {
            await Assert.That(outcome.For(client.Key).Status).IsEqualTo(RegistrationStatus.Registered);
            await Assert.That(tool.UserEntry(client.ToolId)).IsEqualTo(InstalledLayout.ServerIn(install.Path));
        }

        await Assert.That(File.Exists(RegistrationRecord.PathFor(data.Path))).IsTrue();
        await Assert.That(await ProbeProcess.ReadProcessLogAsync(data.Path)).Contains("The Install goes on without waiting any longer");
        await Assert.That(userPath.Writes).IsEqualTo(1);
        await Assert.That(tasks.Registered.Count).IsEqualTo(1);
    }

    /// <summary>
    /// An uninstall that does not get the lock in time takes every entry out all the same, and
    /// its log says it did not wait any longer.
    /// </summary>
    /// <remarks>Red against an uninstall that gave up its registration the way an install does: both entries stayed.</remarks>
    /// <returns>The assertion task.</returns>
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
    /// A change on the page that does not get the lock in time is refused before it is written,
    /// a switch and a set-up alike, and says why.
    /// </summary>
    /// <remarks>Red without the follower's lock: the switch was written and followed beside the pass that held it.</remarks>
    /// <returns>The assertion task.</returns>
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

        var changed = await follower.ChangeAsync(settings => settings.With(RegistrationClient.Codex, on: false));
        var ran = false;
        var said = await follower.RunAsync(
            settings => settings.With(RegistrationClient.Codex, on: false),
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
    /// A start's pass waits again as often as another pass outlasts its wait, and follows the
    /// settings once that one has ended.
    /// </summary>
    /// <remarks>Red against a start that took the first refusal for its answer: no client was set up until the next start.</remarks>
    /// <returns>The assertion task.</returns>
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

        await BackgroundServerRig.WaitUntilAsync(() => Waits(log) > 2 || start.IsCompleted, "the start neither waited again nor ended");
        await Assert.That(start.IsCompleted).IsFalse();
        await Assert.That(tool.Calls.Count).IsEqualTo(0);

        await other.DisposeAsync();
        await BackgroundServerRig.WaitUntilAsync(() => clock.TimersCreated > 0 || start.IsCompleted, "the start neither took the lock nor ended");

        clock.Advance(ProcessBounds.AfterAnotherPass);

        var outcome = await start.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(outcome.NotFollowed).IsNull();
        await Assert.That(tool.UserEntry("codex")).IsEqualTo(InstalledLayout.ServerIn(install.Path));
    }

    /// <summary>
    /// A pass that waited for another process's starts no RegisterAI until
    /// <see cref="ProcessBounds.AfterAnotherPass"/> is over, and none at all when the
    /// background stops in that time.
    /// </summary>
    /// <remarks>
    /// Velopack ends the background and everything it started once a hook has returned, and a
    /// RegisterAI ended inside a client's start leaves the client suspended. Red against a pass
    /// that began when the lock came free: it ran RegisterAI with the clock standing still.
    /// </remarks>
    /// <param name="stops">Whether the background stops in that time.</param>
    /// <returns>The assertion task.</returns>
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

        await using var follower = new SettingsFollower(image, tool, data.Path, ScratchLogonTasks.AppId, Version, log.CreateLogger("follower"), clock);
        await using var other = await HeldByAnotherAsync(install.Path, data.Path);

        var pass = follower.FollowAsync(RegistrationIntent.Start);

        await BackgroundServerRig.WaitUntilAsync(() => Waits(log) > 0 || pass.IsCompleted, "the pass neither waited nor ended");
        await other.DisposeAsync();
        await BackgroundServerRig.WaitUntilAsync(() => clock.TimersCreated > 0 || pass.IsCompleted, "the pass neither took the lock nor ended");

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
    /// A stop ends a wait for another process's pass at once, so an uninstall that asks a
    /// background to end is never held up by the pass that background waits for.
    /// </summary>
    /// <remarks>
    /// The other pass holds the lock until after the assertions, so the wait ended by the stop
    /// and by nothing else: the lock says so, and a background's wait, longer here than the
    /// suite waits for anything in a process, is over. Red against a wait the stop did not
    /// reach: the lock said that the other pass was still under way.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        await BackgroundServerRig.WaitUntilAsync(() => Waits(log) > 0 || taking.IsCompleted, "the lock was neither waited for nor answered");
        await stopping.CancelAsync();

        await using var stopped = await taking.WaitAsync(TestDefaults.ProcessHang);

        await Assert.That(stopped.NotHeld).IsEqualTo("BrowserAI is stopping");
        await Assert.That(stopped.MayComeFree).IsFalse();

        await using var follower = new SettingsFollower(image, new FakeRegisterAi(), data.Path, ScratchLogonTasks.AppId, Version, log.CreateLogger("follower"), passWait: TestDefaults.ProcessHang);

        var pass = follower.FollowAsync(RegistrationIntent.Start);

        await BackgroundServerRig.WaitUntilAsync(() => Waits(log) > 1 || pass.IsCompleted, "the pass neither waited nor ended");
        await follower.DisposeAsync().AsTask().WaitAsync(TestDefaults.InProcessHang);

        var outcome = await pass.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(outcome.NotFollowed).Contains("BrowserAI is stopping");
        await Assert.That(other.Held).IsTrue();
    }

    /// <summary>
    /// A set-up asked for on the page while an uninstall runs is refused: it would add an entry
    /// the uninstall has already taken out.
    /// </summary>
    /// <remarks>
    /// Red against a <see cref="SettingsFollower.RunAsync"/> that did not read the uninstall's
    /// marker, which every pass reads: it ran the set-up.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// A lock that cannot be opened is an answer at once and not a wait: the start's pass ends,
    /// and says what refused it.
    /// </summary>
    /// <remarks>
    /// The name is taken here by another kind of kernel object, one of the ways the object
    /// manager refuses a mutex. Red against a lock that said of any refusal that it may come
    /// free, which a start waits for again and again.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// The lock is one per install root and data root, whatever the spelling, so a test pack
    /// never waits for the shipping install.
    /// </summary>
    /// <returns>The assertion task.</returns>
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
        await BackgroundServerRig.WaitUntilAsync(() => background.HasExited, "the background's side never ended");
        await Assert.That(File.Exists(RegistrationProbe.OutcomeIn(shared))).IsTrue().Because(await scope.SaidByAsync(background.Id));
    }

    /// <summary>What the background's side has logged so far; its writer may be adding a line meanwhile.</summary>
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

    /// <summary>Waits for an event that takes a read to see, bounded by the suite's hang detector for another process.</summary>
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

    /// <summary>Runs one hook the way Velopack does, against a scratch install, a scratch PATH and a scratch scheduler.</summary>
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
            clients: RegistrationClient.All,
            passWait: passWait);
}
