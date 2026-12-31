// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Xml.Linq;
using BrowserAI.Background;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Page.Start;
using BrowserAI.Registration;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;
using Velopack.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// The per-user task that starts BrowserAI's background at sign-in: its definition, what each installer hook
/// does to it, and what the real Task Scheduler keeps of it.
/// </summary>
/// <remarks>
/// The hooks run in this process against a scheduler that only records. The real scheduler gets a task named
/// for the test pack's id and a scratch root's key, which no real install can have.
/// </remarks>
internal sealed class SignInTaskTests
{
    /// <summary>
    /// Read as XML, so that the test sees what the scheduler reads. The path has an ampersand in it, because an
    /// unescaped one makes the document fail to parse. <c>IgnoreNew</c> is the second guard against a second
    /// background; the first is that only one process can own its pipe.
    /// </summary>
    [Test]
    public async Task TheDefinitionIsAUserScopedLogonTriggerWithNoDelayThatStartsOneBackground()
    {
        const string Root = @"C:\Users\someone\AppData\Local\Tom & Jerry";
        const string Image = Root + @"\current\BrowserAI.exe";

        var sid = NamedPipes.CurrentUserSid();
        var task = XDocument.Parse(SignInTask.DefinitionFor(Image, sid, Root));

        XElement one(string name) => task.Descendants().Single(element => element.Name.LocalName == name);

        var trigger = one("LogonTrigger");

        await Assert.That(trigger.Elements().Single(element => element.Name.LocalName == "UserId").Value).IsEqualTo(sid);
        await Assert.That(task.Descendants().Any(element => element.Name.LocalName == "Delay")).IsFalse();
        await Assert.That(task.Descendants().Count(element => element.Name.LocalName is "LogonTrigger" or "BootTrigger" or "TimeTrigger" or "CalendarTrigger" or "EventTrigger")).IsEqualTo(1);

        var principal = one("Principal");

        await Assert.That(principal.Elements().Single(element => element.Name.LocalName == "UserId").Value).IsEqualTo(sid);
        await Assert.That(principal.Elements().Single(element => element.Name.LocalName == "LogonType").Value).IsEqualTo("InteractiveToken");
        await Assert.That(principal.Elements().Single(element => element.Name.LocalName == "RunLevel").Value).IsEqualTo("LeastPrivilege");

        await Assert.That(one("Command").Value).IsEqualTo(Image);
        await Assert.That(one("Arguments").Value).IsEqualTo("--background --started-by $(Arg0)");
        await Assert.That(one("Arguments").Value).IsEqualTo(SignInTask.Arguments);
        await Assert.That(task.Descendants().Count(element => element.Name.LocalName == "Exec")).IsEqualTo(1);

        await Assert.That(one("MultipleInstancesPolicy").Value).IsEqualTo("IgnoreNew");
        await Assert.That(one("DisallowStartIfOnBatteries").Value).IsEqualTo("false");
        await Assert.That(one("ExecutionTimeLimit").Value).IsEqualTo("PT0S");
        await Assert.That(one("AllowStartOnDemand").Value).IsEqualTo("true");
        await Assert.That(one("Priority").Value).IsEqualTo("5");

        await Assert.That(one("Description").Value).IsEqualTo(
            $"Starts BrowserAI, installed in {Root}, when you sign in, when you start it from the Start Menu and after an update. "
            + "BrowserAI then runs in the background and holds its browser sessions, its page and its updates. "
            + "While this task is disabled, BrowserAI does not start. Deleting it keeps BrowserAI from starting at sign-in until it is started from the Start Menu, "
            + "which registers the task again. If that fails, the start says why in BrowserAI's log.");

        // The installer's settings travel in the same action, escaped like the rest.
        var named = XDocument.Parse(SignInTask.DefinitionFor(Image, sid, Root, SignInTask.ArgumentsFor(Root + @"\data", @"D:\feeds\BrowserAI")));

        await Assert.That(named.Descendants().Single(element => element.Name.LocalName == "Arguments").Value)
            .IsEqualTo($"--background --data-root \"{Root}\\data\" --update-source \"D:\\feeds\\BrowserAI\" --started-by $(Arg0)");
    }

    /// <summary>
    /// A backslash in front of a closing quote would escape that quote on the way to the program's command line, so
    /// the trailing separators come off. The action is split here the way the C runtime does it.
    /// </summary>
    [Test]
    [Arguments(null, null, null, null)]
    [Arguments(@"C:\Users\some one\BrowserAI data", null, @"C:\Users\some one\BrowserAI data", null)]
    [Arguments(@"C:\Users\some one\BrowserAI data\", null, @"C:\Users\some one\BrowserAI data", null)]
    [Arguments(@"C:\Users\someone\data\\", null, @"C:\Users\someone\data", null)]
    [Arguments(null, @"D:\feeds\BrowserAI\", null, @"D:\feeds\BrowserAI")]
    [Arguments(null, "https://example.invalid/feeds/browserai/", null, "https://example.invalid/feeds/browserai")]
    [Arguments(@"C:\Users\someone\data/", @"\\server\share\feed\", @"C:\Users\someone\data", @"\\server\share\feed")]
    public async Task TheInstallersSettingsReachTheActionQuotedAndTrimmedAndTheProgramReadsThemBack(string? dataRoot, string? updateSource, string? readRoot, string? readSource)
    {
        var action = SignInTask.ArgumentsFor(dataRoot, updateSource);

        await Assert.That(action).StartsWith(SignInTask.BackgroundArgument + " ");
        await Assert.That(action).EndsWith(" " + SignInTask.StartedByArgument + " $(Arg0)");

        // What the program that the task starts receives, with the placeholder filled as a person's start fills it.
        var args = Relay.ClientRecognition.Split(@"""C:\Users\someone\BrowserAI\current\BrowserAI.exe"" " + action.Replace("$(Arg0)", "person", StringComparison.Ordinal))
            .Skip(1)
            .ToList();

        await Assert.That(Program.IsTheTasksStart(args)).IsTrue();
        await Assert.That(StartArguments.ValueOf(args, Program.DataRootArgument)).IsEqualTo(readRoot);
        await Assert.That(StartArguments.ValueOf(args, UpdateSource.Argument)).IsEqualTo(readSource);
        await Assert.That(StartArguments.ValueOf(args, Program.StartedByArgument)).IsEqualTo("person");
        await Assert.That(args.Count).IsEqualTo(3 + (readRoot is null ? 0 : 2) + (readSource is null ? 0 : 2)).Because(string.Join(" | ", args));
    }

    /// <summary>The live-marker gate ends in the same key.</summary>
    [Test]
    public async Task TheTaskIsNamedForThePackIdAndTheInstallRootsKey()
    {
        using var root = await ScratchDirectory.CreateAsync("sign-in-name");

        var key = RootKey.For(root.Path);

        await Assert.That(SignInTask.NameFor("BrowserAI.app", root.Path)).IsEqualTo($"BrowserAI.app sign-in {key}");
        await Assert.That(SignInTask.NameFor(ReleaseLayout.TestPackId, root.Path)).IsEqualTo($"{ReleaseLayout.TestPackId} sign-in {key}");
        await Assert.That(SignInTask.NameFor("BrowserAI.app", root.Path.ToUpperInvariant())).IsEqualTo(SignInTask.NameFor("BrowserAI.app", root.Path));
        await Assert.That(LiveInstances.MutexNameFor(root.Path).EndsWith(key, StringComparison.Ordinal)).IsTrue();
    }

    /// <summary>
    /// The settings that the hook read out of the installer's environment exist nowhere else once the installer is
    /// gone. So the saved definition has to be exactly the registered one: a person's start registers a missing
    /// task from it.
    /// </summary>
    [Test]
    public async Task TheInstallAndUpdateHooksRegisterTheTaskAndTheUninstallHookRemovesIt()
    {
        using var install = await ScratchDirectory.CreateAsync("sign-in-hooks");
        using var data = await ScratchDirectory.CreateAsync("sign-in-hooks-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tasks = new ScratchLogonTasks();
        var name = SignInTask.NameFor(ScratchLogonTasks.AppId, install.Path);

        await Assert.That(await SignInTask.SavedDefinitionAsync(install.Path)).IsNull();

        var installed = await HookAsync(RegistrationIntent.Install, image, data.Path, tasks);

        await Assert.That(installed.SignInTask!.Change).IsEqualTo(TaskChange.Registered).Because(installed.SignInTask.Detail);
        await Assert.That(installed.SignInTask.Name).IsEqualTo(name);

        var definition = XDocument.Parse(tasks.Registered[name]);

        await Assert.That(definition.Descendants().Single(element => element.Name.LocalName == "Command").Value)
            .IsEqualTo(Path.Combine(install.Path, RegistrationTarget.CurrentDirectoryName, RegistrationTarget.AppFileName));
        await Assert.That(await SignInTask.SavedDefinitionAsync(install.Path)).IsEqualTo(tasks.Registered[name])
            .Because("the definition a person's start registers again is not the one the hook registered");

        var updated = await HookAsync(RegistrationIntent.Update, image, data.Path, tasks);

        await Assert.That(updated.SignInTask!.Change).IsEqualTo(TaskChange.Registered).Because(updated.SignInTask.Detail);
        await Assert.That(await SignInTask.SavedDefinitionAsync(install.Path)).IsEqualTo(tasks.Registered[name]);

        var removed = await HookAsync(RegistrationIntent.Uninstall, image, data.Path, tasks);

        await Assert.That(removed.SignInTask!.Change).IsEqualTo(TaskChange.Removed).Because(removed.SignInTask.Detail);
        await Assert.That(tasks.Registered.IsEmpty).IsTrue();
        await Assert.That(string.Join(", ", tasks.Calls)).IsEqualTo($"register {name}, replace {name}, remove {name}");
        await Assert.That(await SignInTask.SavedDefinitionAsync(install.Path)).IsNull();
        await Assert.That(File.Exists(Path.Combine(install.Path, SignInTask.SavedDefinitionFileName))).IsFalse();
        // The hook looked for a background to stop first, and found none.
        await Assert.That(await HookLogAsync(data.Path)).Contains("Background stop: No BrowserAI background was running, so none was stopped.");
    }

    /// <summary>
    /// Velopack ends a hook that takes too long, and RegisterAI is what can take long. So the task and its saved copy
    /// are there before an install starts it, because nothing but the hook makes them. An uninstall takes the apps'
    /// entries out first: one that stays behind names a program that is gone.
    /// </summary>
    [Test]
    public async Task AnInstallHasItsTaskBeforeItStartsRegisterAiAndAnUninstallKeepsItUntilAfter()
    {
        using var install = await ScratchDirectory.CreateAsync("sign-in-first");
        using var data = await ScratchDirectory.CreateAsync("sign-in-first-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tasks = new ScratchLogonTasks();
        var seen = new List<string>();
        var tool = new RegisterAiWithALook(verb => seen.Add(
            $"{verb}: {(tasks.Registered.IsEmpty ? "no task" : "the task")}, {(File.Exists(Path.Combine(install.Path, SignInTask.SavedDefinitionFileName)) ? "its copy" : "no copy")}"));

        _ = await HookAsync(RegistrationIntent.Install, image, data.Path, tasks, tool);

        await Assert.That(string.Join(" | ", seen)).IsEqualTo("register: the task, its copy")
            .Because("an install that Velopack ends while RegisterAI runs would have nothing that starts BrowserAI");

        _ = await HookAsync(RegistrationIntent.Uninstall, image, data.Path, tasks, tool);

        await Assert.That(seen[^1]).IsEqualTo("unregister: the task, its copy");
        await Assert.That(tasks.Registered.IsEmpty).IsTrue();
    }

    /// <summary>
    /// Each open window is told of the new PATH in turn and may take a second, and nobody knows how many there are. So they
    /// are told when everything else is done. An uninstall removes the task before it writes its record, for which a slow
    /// disk can take the time that is left.
    /// </summary>
    [Test]
    public async Task TheOpenWindowsAreToldWhenEverythingElseIsDone()
    {
        using var install = await ScratchDirectory.CreateAsync("sign-in-windows");
        using var data = await ScratchDirectory.CreateAsync("sign-in-windows-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var record = RegistrationRecord.PathFor(data.Path);
        var tasks = new ScratchLogonTasks();
        var path = new ScratchUserPath();
        var seen = new List<string>();
        var ran = new List<string>();
        var tool = new RegisterAiWithALook(ran.Add);

        path.WhenAnnounced = () => seen.Add($"{string.Join(' ', ran)}: {(tasks.Registered.IsEmpty ? "no task" : "the task")}, {(File.Exists(record) ? "the record" : "no record")}");

        _ = await HookAsync(RegistrationIntent.Install, image, data.Path, tasks, tool, userPath: path);

        await Assert.That(string.Join(" | ", seen)).IsEqualTo("register: the task, the record");

        File.Delete(record);
        ran.Clear();
        tasks.WhenRemoved = () => seen.Add($"removing the task: {(File.Exists(record) ? "the record" : "no record")}, {(path.Value is null ? "no PATH entry" : "the PATH entry")}");

        _ = await HookAsync(RegistrationIntent.Uninstall, image, data.Path, tasks, tool, userPath: path);

        await Assert.That(string.Join(" | ", seen.Skip(1))).IsEqualTo("removing the task: no record, no PATH entry | unregister: no task, the record");
    }

    /// <summary>
    /// A call that the Task Scheduler did not answer in time is made by a thread of the hook's own process, and ends with it.
    /// So the hook waits for it at its end, with what it has left: a task that stays behind names a program that is gone.
    /// </summary>
    /// <param name="intent">Which hook.</param>
    /// <param name="copyFails">Whether the task's saved copy cannot be written. That stays a failure, whatever the answer is.</param>
    [Test]
    [Arguments(RegistrationIntent.Uninstall, false)]
    [Arguments(RegistrationIntent.Install, false)]
    [Arguments(RegistrationIntent.Install, true)]
    public async Task ASchedulerThatAnswersLateIsWaitedForAtTheEndOfTheHook(RegistrationIntent intent, bool copyFails)
    {
        using var install = await ScratchDirectory.CreateAsync("sign-in-late-answer");
        using var data = await ScratchDirectory.CreateAsync("sign-in-late-answer-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tasks = new LateScheduler();
        var path = new ScratchUserPath { Value = new UserPathValue(Path.GetDirectoryName(image)!, Microsoft.Win32.RegistryValueKind.ExpandString) };

        // The windows are told behind all other steps. An install finds its entry there and tells nobody.
        if (intent is RegistrationIntent.Install)
        {
            path.Value = null;
        }

        path.WhenAnnounced = tasks.Answer;

        if (copyFails)
        {
            _ = Directory.CreateDirectory(Path.Combine(install.Path, SignInTask.SavedDefinitionFileName));
        }

        var outcome = await HookAsync(intent, image, data.Path, tasks, userPath: path);
        const string Later = $"The Task Scheduler answered later: {LateScheduler.Answered}";

        await Assert.That(outcome.SignInTask!.Change).IsEqualTo(copyFails ? TaskChange.Failed : intent is RegistrationIntent.Uninstall ? TaskChange.Removed : TaskChange.Registered).Because(outcome.SignInTask.Detail);
        await Assert.That(outcome.SignInTask.Detail).StartsWith(copyFails ? $"{LateScheduler.TooLate} Its saved copy, {SignInTask.SavedDefinitionFileName}, could not be written: " : $"{LateScheduler.TooLate} {Later}");
        await Assert.That(outcome.SignInTask.Detail).EndsWith(Later);
        await Assert.That(outcome.SignInTask.UnderWay is null).IsTrue();
    }

    /// <summary>
    /// RegisterAI can take an uninstall to the end of its time, and the Task Scheduler can be slow to answer. So what Windows
    /// has of BrowserAI in its registry goes before that wait, and the wait ends with the hook's time and not later.
    /// </summary>
    [Test]
    public async Task AnUninstallWithLittleTimeLeftHasCleanedTheRegistryBeforeItWaitsForTheScheduler()
    {
        using var install = await ScratchDirectory.CreateAsync("sign-in-little-time");
        using var data = await ScratchDirectory.CreateAsync("sign-in-little-time-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var clock = new ManualClock();
        var steps = new List<string>();
        var hook = HookAsync(
            RegistrationIntent.Uninstall,
            image,
            data.Path,
            new LateScheduler(saysThatItIsLate: false),
            new RegisterAiWithALook(_ => clock.Advance(TimeSpan.FromSeconds(55))),
            toastActivator: (_, _) => step("toasts"),
            linkScheme: (_, _) => step("folder links"),
            clock: clock);

        await WaitUntilAsync(() => clock.UntilTheNewestTimerFires() is not null || hook.IsCompleted, "the hook waits for the scheduler for as long as that takes");
        await Assert.That(string.Join(", ", steps)).IsEqualTo("toasts, folder links");
        await Assert.That(clock.UntilTheNewestTimerFires()).IsEqualTo(TimeSpan.FromSeconds(2));
        clock.Advance(TimeSpan.FromSeconds(2));

        var outcome = await hook.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(outcome.SignInTask!.Change).IsEqualTo(TaskChange.Failed);
        await Assert.That(outcome.SignInTask.Detail).EndsWith("in the time that the installer leaves.");

        string step(string name)
        {
            steps.Add(name);
            return name;
        }
    }

    /// <summary>
    /// A scheduler that never answers, and a window that never does, cost a hook what it has left and not a second more. The
    /// scheduler has taken ten seconds of it before.
    /// </summary>
    [Test]
    [Arguments(RegistrationIntent.Uninstall, 47)]
    [Arguments(RegistrationIntent.Update, 2)]
    [Arguments(RegistrationIntent.Install, 17)]
    public async Task WhatNeverAnswersCostsAHookOnlyTheTimeItHasLeft(RegistrationIntent intent, int seconds)
    {
        using var install = await ScratchDirectory.CreateAsync("sign-in-never");
        using var data = await ScratchDirectory.CreateAsync("sign-in-never-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var clock = new ManualClock();
        var hook = HookAsync(intent, image, data.Path, new LateScheduler(() => clock.Advance(TimeSpan.FromSeconds(10))), clock: clock);

        await WaitUntilAsync(() => clock.UntilTheNewestTimerFires() is not null || hook.IsCompleted, "the hook neither ended nor waited");
        await Assert.That(clock.UntilTheNewestTimerFires()).IsEqualTo(TimeSpan.FromSeconds(seconds));
        clock.Advance(TimeSpan.FromSeconds(seconds));

        var outcome = await hook.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(outcome.SignInTask!.Change).IsEqualTo(TaskChange.Failed);
        await Assert.That(outcome.SignInTask.Detail).IsEqualTo(LateScheduler.TooLate);

        // The windows, each of which may take a second. That the hook hands them what it has left is read from the source.
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI.Core", "Registration", "HookRegistration.cs")))
            .Contains("pathEntry = await UserPath.AnnouncedAsync(pathEntry, announcing, RegistrationBudget.HookLeftAfter(intent, elapsed()), time)");

        var told = new UserPathReport(UserPathChange.Added, @"C:\entry", "The folder is on the PATH.");
        var silent = new TaskCompletionSource<bool>();
        var began = clock.GetTimestamp();
        var announced = UserPath.AnnouncedAsync(told, silent.Task, TimeSpan.FromSeconds(seconds), clock);

        clock.Advance(TimeSpan.FromSeconds(seconds) - TimeSpan.FromMilliseconds(1));
        await Assert.That(announced.IsCompleted).IsFalse();
        clock.Advance(TimeSpan.FromMilliseconds(1));

        await Assert.That((await announced.WaitAsync(TestDefaults.InProcessHang))!.Detail).StartsWith("The folder is on the PATH. Not every open window was told of it in time");
        await Assert.That(clock.GetElapsedTime(began)).IsEqualTo(TimeSpan.FromSeconds(seconds));
    }

    /// <summary>
    /// Velopack can end a hook before its first step for Windows, and then neither the task nor its copy is there. A person's
    /// start of the shipping install makes both from what every shipping install has. Nobody knows what another install's
    /// installer was given, and an uninstall that is under way removes both.
    /// </summary>
    [Test]
    public async Task AStandardInstallWithoutATaskAndWithoutItsCopyGetsBothAgain()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sign-in-default");

        var root = Path.Combine(scratch.Path, StandardLocation.InstallFolderName);
        var image = await InstalledLayout.CreateAsync(root);
        var copy = Path.Combine(root, SignInTask.SavedDefinitionFileName);

        await Assert.That(await SignInTask.DefinitionToRegisterAsync(root, appId: null, root)).IsNull();
        await Assert.That(await SignInTask.DefinitionToRegisterAsync(root, ScratchLogonTasks.AppId, root)).IsNull();
        await Assert.That(await SignInTask.DefinitionToRegisterAsync(root, StandardLocation.ShippingPackId, Path.Combine(scratch.Path, "standard"))).IsNull();

        await File.WriteAllTextAsync(SettingsRegistration.UninstallMarkerIn(root), "an uninstall is under way");
        await Assert.That(await SignInTask.DefinitionToRegisterAsync(root, StandardLocation.ShippingPackId, root)).IsNull();
        await Assert.That(File.Exists(copy)).IsFalse();
        await TestFiles.RemoveAsync(SettingsRegistration.UninstallMarkerIn(root));

        var made = await SignInTask.DefinitionToRegisterAsync(root, StandardLocation.ShippingPackId, root);

        await Assert.That(made).IsEqualTo(SignInTask.DefinitionFor(image, NamedPipes.CurrentUserSid(), root));
        await Assert.That(await SignInTask.SavedDefinitionAsync(root)).IsEqualTo(made);

        // What an install hook saves is that same text, and a copy that is there is what counts.
        var tasks = new ScratchLogonTasks();

        _ = await HookRegistration.RunAsync(
            RegistrationIntent.Install, "9.9.9", image, new FakeRegisterAi(), new LocalAppDataPaths(Path.Combine(scratch.Path, "data")), new ScratchUserPath(), tasks, StandardLocation.ShippingPackId, standardRoot: root);

        await Assert.That(tasks.Registered.Values.Single()).IsEqualTo(made);

        // Removed first, because a virus scanner can have open what the hook has just written.
        await TestFiles.RemoveAsync(copy);
        await File.WriteAllTextAsync(copy, "what the installer was given");
        await Assert.That(await SignInTask.DefinitionToRegisterAsync(root, StandardLocation.ShippingPackId, root)).IsEqualTo("what the installer was given");
    }

    /// <summary>
    /// A copy that a program has open is there. It holds what the installer was given, so nothing else is taken in its place
    /// and nobody is told to install again: whoever asks is told to read it again.
    /// </summary>
    [Test]
    public async Task ASavedCopyThatAProgramHasOpenIsNotOneThatIsMissing()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sign-in-held-copy");

        var root = Path.Combine(scratch.Path, StandardLocation.InstallFolderName);

        _ = await InstalledLayout.CreateAsync(root);

        var copy = Path.Combine(root, SignInTask.SavedDefinitionFileName);
        var clock = new ManualClock();

        await File.WriteAllTextAsync(copy, "what the installer was given");

        await using (await TestFiles.OpenAloneAsync(copy, FileAccess.Read))
        {
            var reading = SignInTask.DefinitionToRegisterAsync(root, StandardLocation.ShippingPackId, root, clock);

            await clock.AdvanceUntilAsync(reading, TimeSpan.FromSeconds(1));
            await Assert.That((await Assert.ThrowsAsync<IOException>(() => reading))!.Message).Contains($"'{copy}', could not be read");
        }

        await Assert.That(await SignInTask.DefinitionToRegisterAsync(root, StandardLocation.ShippingPackId, root)).IsEqualTo("what the installer was given");
    }

    /// <summary>
    /// A virus scanner can hold the program that a hook runs in. That costs an install the apps' entries, which the next
    /// start makes, and nothing else: no start makes the task, and nothing comes after an uninstall.
    /// </summary>
    [Test]
    public async Task AProgramThatSomethingHoldsCostsAHookNothingThatLasts()
    {
        using var install = await ScratchDirectory.CreateAsync("sign-in-held");
        using var data = await ScratchDirectory.CreateAsync("sign-in-held-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tasks = new ScratchLogonTasks();
        var tool = new FakeRegisterAi();
        var steps = new List<RegistrationIntent>();

        string step(RegistrationIntent intent, string root)
        {
            steps.Add(intent);
            return root;
        }

        await using (await TestFiles.OpenAloneAsync(image, FileAccess.Read))
        {
            await Assert.That((await RegistrationTarget.ResolveAsync(image)).Resolved).IsFalse().Because("the control: the program cannot be read");

            var installed = await HookAsync(RegistrationIntent.Install, image, data.Path, tasks, tool, toastActivator: step, linkScheme: step, theTestHoldsTheProgram: true);

            await Assert.That(installed.SignInTask?.Change).IsEqualTo(TaskChange.Registered).Because(installed.SignInTask?.Detail ?? "no detail");
            await Assert.That(installed.PathEntry?.Change).IsEqualTo(UserPathChange.Added);
            await Assert.That(await SignInTask.SavedDefinitionAsync(install.Path)).IsEqualTo(tasks.Registered.Values.Single());

            tool.Register("claude-code", image);

            var removed = await HookAsync(RegistrationIntent.Uninstall, image, data.Path, tasks, tool, toastActivator: step, linkScheme: step, theTestHoldsTheProgram: true);

            await Assert.That(removed.SignInTask?.Change).IsEqualTo(TaskChange.Removed).Because(removed.SignInTask?.Detail ?? "no detail");
            await Assert.That(removed.PathEntry).IsNotNull();
            await Assert.That(await SignInTask.SavedDefinitionAsync(install.Path)).IsNull();
            await Assert.That(tool.UserEntry("claude-code")).IsNull();
        }

        await Assert.That(string.Join(", ", steps)).IsEqualTo("Install, Install, Uninstall, Uninstall");
    }

    /// <summary>
    /// A task that a person disabled stays disabled through an update, and gets the new definition. The saved
    /// copy is the enabled one, because a person's start registers a deleted task from it.
    /// </summary>
    [Test]
    public async Task AnUpdateLeavesADisabledTaskDisabled()
    {
        using var install = await ScratchDirectory.CreateAsync("sign-in-disabled");
        using var data = await ScratchDirectory.CreateAsync("sign-in-disabled-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tasks = new ScratchLogonTasks();
        var name = SignInTask.NameFor(ScratchLogonTasks.AppId, install.Path);

        _ = await HookAsync(RegistrationIntent.Install, image, data.Path, tasks);

        await Assert.That(ScratchLogonTasks.IsDisabled(tasks.Registered[name])).IsFalse();

        // A person disables it. The program it starts is an old one, so that the test sees it brought up to date.
        tasks.Registered[name] = SignInTask.DefinitionFor(@"C:\old\BrowserAI.exe", NamedPipes.CurrentUserSid(), install.Path, disabled: true);

        var updated = await HookAsync(RegistrationIntent.Update, image, data.Path, tasks);

        await Assert.That(updated.SignInTask!.Change).IsEqualTo(TaskChange.Registered).Because(updated.SignInTask.Detail);
        await Assert.That(ScratchLogonTasks.IsDisabled(tasks.Registered[name])).IsTrue().Because("the update enabled a task that a person had disabled");
        await Assert.That(tasks.Registered[name]).Contains(Path.Combine(install.Path, RegistrationTarget.CurrentDirectoryName, RegistrationTarget.AppFileName));
        await Assert.That(ScratchLogonTasks.IsDisabled((await SignInTask.SavedDefinitionAsync(install.Path))!)).IsFalse();

        // An install is a person's own act, and starts BrowserAI at sign-in again.
        _ = await HookAsync(RegistrationIntent.Install, image, data.Path, tasks);

        await Assert.That(ScratchLogonTasks.IsDisabled(tasks.Registered[name])).IsFalse();
    }

    /// <summary>
    /// A task that a person deleted is registered again neither by an update nor by the start after it, until the
    /// person's own start has done so.
    /// </summary>
    /// <param name="copied">Whether the copy is there. It is saved after the task and can fail by itself, so that it is missing says nothing.</param>
    /// <param name="recorded">Whether the background could write its record. A file where its folder goes prevents that.</param>
    [Test]
    [Arguments(true, true)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    public async Task AnUpdateLeavesADeletedTaskDeleted(bool copied, bool recorded)
    {
        using var install = await ScratchDirectory.CreateAsync("sign-in-deleted");
        using var data = await ScratchDirectory.CreateAsync("sign-in-deleted-data");
        using var log = new CapturingLoggerProvider();

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tasks = new ScratchLogonTasks();
        var name = SignInTask.NameFor(ScratchLogonTasks.AppId, install.Path);

        _ = await HookAsync(RegistrationIntent.Install, image, data.Path, tasks);

        if (recorded)
        {
            await ABackgroundRunsAsync(data.Path, install.Path);
        }
        else
        {
            await File.WriteAllTextAsync(Path.Combine(data.Path, BackgroundRecord.DirectoryName), "somebody's");
            _ = await Assert.ThrowsAsync<IOException>(() => ABackgroundRunsAsync(data.Path, install.Path));
        }

        await Assert.That(tasks.Registered.TryRemove(name, out _)).IsTrue();

        if (!copied)
        {
            File.Delete(Path.Combine(install.Path, SignInTask.SavedDefinitionFileName));
        }

        // An update that fails runs no hook, and the same start comes after it.
        await Assert.That(await AfterAnUpdateAsync(install.Path, data.Path, name, tasks, log)).IsFalse();
        await Assert.That(tasks.Registered.IsEmpty).IsTrue();

        var updated = await HookAsync(RegistrationIntent.Update, image, data.Path, tasks);

        await Assert.That(updated.SignInTask!.Change).IsEqualTo(TaskChange.NotRegistered).Because(updated.SignInTask.Detail);
        await Assert.That(updated.SignInTask.Detail).Contains("was deleted, and the update leaves it so");
        await Assert.That(tasks.Registered.IsEmpty).IsTrue().Because("the update registered a task that a person had deleted");
        await Assert.That(await AfterAnUpdateAsync(install.Path, data.Path, name, tasks, log)).IsFalse();
        await Assert.That(tasks.Registered.IsEmpty).IsTrue().Because("the start after the update registered a task that a person had deleted");

        // A person's start registers it from the saved copy, and the next update finds it.
        var saved = await SignInTask.SavedDefinitionAsync(install.Path);

        await Assert.That(saved).IsNotNull();

        _ = await tasks.RegisterAsync(name, saved!);
        _ = await HookAsync(RegistrationIntent.Update, image, data.Path, tasks);

        await Assert.That(tasks.Registered.ContainsKey(name)).IsTrue();
        await Assert.That(await AfterAnUpdateAsync(install.Path, data.Path, name, tasks, log)).IsTrue();
    }

    /// <summary>
    /// Settings that cannot be read cost the registration in the AI apps and none of the steps after it, also when they are
    /// JSON and only one of their texts is none: .NET parses half a character, and throws when it is asked for.
    /// </summary>
    /// <param name="settings">What is in the file.</param>
    [Test]
    [Arguments("""{"schemaVersion":1,"toolsWithoutAsking":"\uD800"}""")]
    [Arguments("""{"schemaVersion":1,"setUpIn":{"\uD800":true}}""")]
    [Arguments("""{"schemaVersion":1,"toTakeOut":["\uD800"]}""")]
    [Arguments("""{"schemaVersion":1,""")]
    public async Task AnInstallOverSettingsThatCannotBeReadStillMakesTheTask(string settings)
    {
        using var install = await ScratchDirectory.CreateAsync("sign-in-unreadable");
        using var data = await ScratchDirectory.CreateAsync("sign-in-unreadable-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tasks = new ScratchLogonTasks();
        var file = RegistrationSettingsFile.In(data.Path).Where;

        await File.WriteAllTextAsync(file, settings);

        var outcome = await HookAsync(RegistrationIntent.Install, image, data.Path, tasks);

        await Assert.That(outcome.Problem).Contains("cannot be used as BrowserAI's settings");
        await Assert.That(outcome.PathEntry).IsNotNull();
        await Assert.That(tasks.Registered.ContainsKey(SignInTask.NameFor(ScratchLogonTasks.AppId, install.Path))).IsTrue();
        await Assert.That(await SignInTask.SavedDefinitionAsync(install.Path)).IsNotNull();
        await Assert.That(await File.ReadAllTextAsync(file)).IsEqualTo(settings);
    }

    /// <summary>
    /// The copy can be missing while the task is there, because it is saved after the task and can fail by itself. What
    /// a person did to the task holds through an update then too.
    /// </summary>
    [Test]
    public async Task AnUpdateLeavesADisabledTaskDisabledAlsoWithoutASavedCopy()
    {
        using var install = await ScratchDirectory.CreateAsync("sign-in-disabled-no-copy");
        using var data = await ScratchDirectory.CreateAsync("sign-in-disabled-no-copy-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tasks = new ScratchLogonTasks();
        var name = SignInTask.NameFor(ScratchLogonTasks.AppId, install.Path);

        tasks.Registered[name] = SignInTask.DefinitionFor(@"C:\old\BrowserAI.exe", NamedPipes.CurrentUserSid(), install.Path, disabled: true);

        var updated = await HookAsync(RegistrationIntent.Update, image, data.Path, tasks);

        await Assert.That(updated.SignInTask!.Change).IsEqualTo(TaskChange.Registered).Because(updated.SignInTask.Detail);
        await Assert.That(ScratchLogonTasks.IsDisabled(tasks.Registered[name])).IsTrue().Because("the update enabled a task that a person had disabled");
        await Assert.That(tasks.Registered[name]).Contains(Path.Combine(install.Path, RegistrationTarget.CurrentDirectoryName, RegistrationTarget.AppFileName));
        await Assert.That(ScratchLogonTasks.IsDisabled((await SignInTask.SavedDefinitionAsync(install.Path))!)).IsFalse();
    }

    /// <summary>What a background leaves in its data folder when it runs. Only a background installs an update.</summary>
    private static async Task ABackgroundRunsAsync(string dataRoot, string installRoot)
    {
        var record = BackgroundRecord.PathFor(dataRoot, BackgroundPipe.NameFor(installRoot, dataRoot));

        // It replaces a record that is there, and gives a virus scanner two seconds to let that one go.
        if (File.Exists(record))
        {
            await (await TestFiles.OpenAloneAsync(record, FileAccess.Read)).DisposeAsync();
        }

        _ = await BackgroundRecord.StartedAsync(record, "9.9.9", "image", DateTimeOffset.UtcNow);
    }

    /// <summary>Asks for the background as the start after an update does, with what is on disk.</summary>
    private static Task<bool> AfterAnUpdateAsync(string installRoot, string dataRoot, string name, ScratchLogonTasks tasks, CapturingLoggerProvider log) =>
        Page.Start.Program.AskTheTaskForTheBackgroundAsync(
            tasks,
            name,
            () => SignInTask.SavedDefinitionAsync(installRoot),
            () => SignInTask.NeverHadOne(dataRoot),
            static _ => Task.FromResult(new ScheduledTaskReading(ScheduledTaskState.Ready, null)),
            PersonStart.StartedAfterAnUpdate,
            TimeSpan.Zero,
            new ManualClock(),
            log.CreateLogger("BrowserAI.App"));

    /// <summary>
    /// An update of a version that had no task registers it. When the scheduler refuses, the start after the update
    /// does it from the saved copy, and only then.
    /// </summary>
    [Test]
    public async Task ATaskThatTheFirstUpdateCouldNotRegisterIsRegisteredByTheStartAfterIt()
    {
        using var data = await ScratchDirectory.CreateAsync("sign-in-first-update-data");
        using var log = new CapturingLoggerProvider();

        using (var answered = await ScratchDirectory.CreateAsync("sign-in-first-update"))
        {
            var atOnce = new ScratchLogonTasks();

            var registered = await HookAsync(RegistrationIntent.Update, await InstalledLayout.CreateAsync(answered.Path), data.Path, atOnce);

            await Assert.That(registered.SignInTask!.Change).IsEqualTo(TaskChange.Registered).Because(registered.SignInTask.Detail);
            await Assert.That(atOnce.Registered.ContainsKey(SignInTask.NameFor(ScratchLogonTasks.AppId, answered.Path))).IsTrue();
        }

        using var install = await ScratchDirectory.CreateAsync("sign-in-first-update-refused");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var name = SignInTask.NameFor(ScratchLogonTasks.AppId, install.Path);
        var refusing = new ScratchLogonTasks { FailWith = "The Task Scheduler could not replace it: the scheduler did not answer within 5 s." };

        var late = await HookAsync(RegistrationIntent.Update, image, data.Path, refusing);

        await Assert.That(late.SignInTask!.Change).IsEqualTo(TaskChange.Failed).Because(late.SignInTask.Detail);

        // The scheduler answers by the time of the start.
        var tasks = new ScratchLogonTasks();

        await Assert.That(await AfterAnUpdateAsync(install.Path, data.Path, name, tasks, log)).IsTrue();
        await Assert.That(tasks.Registered.ContainsKey(name)).IsTrue();

        // Once the background has run, a task that is missing was deleted by a person. The next update fails, so no
        // hook runs before the start after it.
        await ABackgroundRunsAsync(data.Path, install.Path);
        _ = tasks.Registered.TryRemove(name, out _);

        await Assert.That(await AfterAnUpdateAsync(install.Path, data.Path, name, tasks, log)).IsFalse();
        await Assert.That(tasks.Registered.IsEmpty).IsTrue().Because("the start after a failed update registered a task that a person had deleted");

        var next = await HookAsync(RegistrationIntent.Update, image, data.Path, tasks);

        await Assert.That(next.SignInTask!.Change).IsEqualTo(TaskChange.NotRegistered).Because(next.SignInTask.Detail);
        await Assert.That(await AfterAnUpdateAsync(install.Path, data.Path, name, tasks, log)).IsFalse();
        await Assert.That(tasks.Registered.IsEmpty).IsTrue();
    }

    /// <summary>
    /// The definition is saved all the same, because the task that could not be registered is the one that a
    /// person's start will find missing.
    /// </summary>
    [Test]
    public async Task ATaskTheSchedulerRefusesNeverFailsTheHookAndTheInstallersLogSaysSo()
    {
        using var install = await ScratchDirectory.CreateAsync("sign-in-refused");
        using var data = await ScratchDirectory.CreateAsync("sign-in-refused-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tasks = new ScratchLogonTasks { FailWith = "The task scheduler could not register it: 0x80070005, Access is denied." };

        var outcome = await HookAsync(RegistrationIntent.Install, image, data.Path, tasks);

        await Assert.That(outcome.SignInTask!.Change).IsEqualTo(TaskChange.Failed).Because(outcome.SignInTask.Detail);
        await Assert.That(outcome.IsWhatWasAskedFor).IsTrue();
        await Assert.That(outcome.PathEntry).IsNotNull();
        await Assert.That(await SignInTask.SavedDefinitionAsync(install.Path)).IsNotNull()
            .Because("a person's start registers the missing task from the saved definition, and none was saved for a task the scheduler refused");

        var lines = new List<(VelopackLogLevel Level, string Message)>();

        VelopackStartup.Mirror(outcome, RegistrationIntent.Install, "9.9.9", (level, message, _) => lines.Add((level, message)));

        var (level, message) = lines.Single(entry => entry.Message.Contains("sign-in task", StringComparison.Ordinal));

        await Assert.That(level).IsEqualTo(VelopackLogLevel.Warning);
        await Assert.That(message).Contains("Access is denied");

        // A registration that worked is information, not a warning.
        var fine = await HookAsync(RegistrationIntent.Install, image, data.Path, new ScratchLogonTasks());

        lines.Clear();
        VelopackStartup.Mirror(fine, RegistrationIntent.Install, "9.9.9", (level, message, _) => lines.Add((level, message)));

        await Assert.That(lines.Single(entry => entry.Message.Contains("sign-in task", StringComparison.Ordinal)).Level).IsEqualTo(VelopackLogLevel.Information);
    }

    /// <summary>
    /// The hooks are the only place that reads a <c>BROWSERAI_</c> variable. What they find has to be in both the
    /// relay's registration and the task's action, or the relay would look for the background of another data root.
    /// </summary>
    [Test]
    public async Task TheHooksCarryTheInstallersSettingsIntoTheRelaysRegistrationAndTheTasksAction()
    {
        using var install = await ScratchDirectory.CreateAsync("sign-in-settings");
        using var data = await ScratchDirectory.CreateAsync("sign-in-settings-data");

        const string Root = @"C:\Users\someone\BrowserAI data";
        const string Source = @"D:\feeds\BrowserAI";

        var image = await InstalledLayout.CreateAsync(install.Path);
        var name = SignInTask.NameFor(ScratchLogonTasks.AppId, install.Path);

        var tool = new FakeRegisterAi();
        var tasks = new ScratchLogonTasks();

        _ = await HookAsync(RegistrationIntent.Install, image, data.Path, tasks, tool, new InstallerSettings(Root, Source));

        await Assert.That(RegisteredCommand(tool)).IsEqualTo($"{image} | {Program.McpArgument} | {Program.DataRootArgument} | {Root}");
        await Assert.That(ActionOf(tasks.Registered[name])).IsEqualTo(SignInTask.ArgumentsFor(Root, Source));

        // The update hook registers nothing. Every start of the background registers with the settings that the
        // install's hook saved.
        var afterUpdate = new FakeRegisterAi();

        _ = await SettingsRegistration.FollowAsync(RegistrationIntent.Start, image, afterUpdate, data.Path, ScratchLogonTasks.AppId, "9.9.9", Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

        await Assert.That(RegisteredCommand(afterUpdate)).IsEqualTo($"{image} | {Program.McpArgument} | {Program.DataRootArgument} | {Root}");

        // Nothing named: the task has no argument more, and the relay is told the folder of this pack.
        var plainTool = new FakeRegisterAi();
        var plainTasks = new ScratchLogonTasks();

        plainTasks.Registered[name] = tasks.Registered[name];

        _ = await HookAsync(RegistrationIntent.Update, image, data.Path, plainTasks, plainTool, settings: null);

        await Assert.That(plainTool.Calls).IsEmpty();
        await Assert.That(ActionOf(plainTasks.Registered[name])).IsEqualTo(SignInTask.Arguments);

        _ = await SettingsRegistration.FollowAsync(RegistrationIntent.Start, image, plainTool, data.Path, ScratchLogonTasks.AppId, "9.9.9", Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

        await Assert.That(RegisteredCommand(plainTool)).IsEqualTo($"{image} | {ScratchLogonTasks.RelayArguments}");
    }

    /// <summary>
    /// The test hands in a stand-in for the step that registers the COM class behind the toasts, because the real
    /// one writes into the registry of whoever runs the suite.
    /// </summary>
    [Test]
    public async Task TheToastActivatorFollowsTheInstallAndIsLeftAloneWithoutTheSeam()
    {
        using var install = await ScratchDirectory.CreateAsync("sign-in-activator");
        using var data = await ScratchDirectory.CreateAsync("sign-in-activator-data");
        using var quiet = await ScratchDirectory.CreateAsync("sign-in-activator-quiet");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var asked = new List<string>();

        string activator(RegistrationIntent intent, string root)
        {
            asked.Add($"{intent} {root}");
            return $"the suite's activator, at the {intent} hook";
        }

        foreach (var intent in new[] { RegistrationIntent.Install, RegistrationIntent.Update, RegistrationIntent.Uninstall })
        {
            _ = await HookAsync(intent, image, data.Path, new ScratchLogonTasks(), toastActivator: activator);
        }

        await Assert.That(string.Join(" | ", asked))
            .IsEqualTo($"{RegistrationIntent.Install} {install.Path} | {RegistrationIntent.Update} {install.Path} | {RegistrationIntent.Uninstall} {install.Path}");

        var log = await HookLogAsync(data.Path);

        await Assert.That(log).Contains($"Toast activator: the suite's activator, at the {RegistrationIntent.Install} hook");
        await Assert.That(log).Contains($"Toast activator: the suite's activator, at the {RegistrationIntent.Uninstall} hook");

        // No step handed in: no question and no line.
        _ = await HookAsync(RegistrationIntent.Install, image, quiet.Path, new ScratchLogonTasks(), toastActivator: null);

        await Assert.That(await HookLogAsync(quiet.Path)).DoesNotContain("Toast activator:");
        await Assert.That(asked.Count).IsEqualTo(3);
    }

    /// <summary>
    /// A stand-in here too, because the real step would take over the scheme that the folder links of an installed
    /// BrowserAI use. What the real one writes is in <see cref="LinkSchemeTests"/>.
    /// </summary>
    [Test]
    public async Task TheLinkSchemeFollowsTheInstallAndIsLeftAloneWithoutTheSeam()
    {
        using var install = await ScratchDirectory.CreateAsync("sign-in-scheme");
        using var data = await ScratchDirectory.CreateAsync("sign-in-scheme-data");
        using var quiet = await ScratchDirectory.CreateAsync("sign-in-scheme-quiet");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var asked = new List<string>();

        string scheme(RegistrationIntent intent, string root)
        {
            asked.Add($"{intent} {root}");
            return $"the suite's scheme, at the {intent} hook";
        }

        foreach (var intent in new[] { RegistrationIntent.Install, RegistrationIntent.Update, RegistrationIntent.Uninstall })
        {
            _ = await HookAsync(intent, image, data.Path, new ScratchLogonTasks(), linkScheme: scheme);
        }

        await Assert.That(string.Join(" | ", asked))
            .IsEqualTo($"{RegistrationIntent.Install} {install.Path} | {RegistrationIntent.Update} {install.Path} | {RegistrationIntent.Uninstall} {install.Path}");

        var log = await HookLogAsync(data.Path);

        await Assert.That(log).Contains($"Folder links: the suite's scheme, at the {RegistrationIntent.Install} hook");
        await Assert.That(log).Contains($"Folder links: the suite's scheme, at the {RegistrationIntent.Uninstall} hook");

        // No step handed in: no question and no line.
        _ = await HookAsync(RegistrationIntent.Install, image, quiet.Path, new ScratchLogonTasks(), linkScheme: null);

        await Assert.That(await HookLogAsync(quiet.Path)).DoesNotContain("Folder links:");
        await Assert.That(asked.Count).IsEqualTo(3);
    }

    /// <summary>
    /// The background gets its stop through its own pipe, so that it closes its sessions, and only then does the
    /// task go. The hook's log shows the order, because the hook writes it as it works.
    /// </summary>
    [Test]
    public async Task AnUninstallAsksTheBackgroundToStopThroughItsPipeBeforeTheTaskGoes()
    {
        using var install = await ScratchDirectory.CreateAsync("sign-in-stop");
        using var data = await ScratchDirectory.CreateAsync("sign-in-stop-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var name = SignInTask.NameFor(ScratchLogonTasks.AppId, install.Path);
        var tasks = new ScriptedLogonTasks();

        await using var background = await BackgroundServerRig.StartAsync(BackgroundPipe.NameFor(install.Path, data.Path), data.Path);

        _ = await HookAsync(RegistrationIntent.Install, image, data.Path, tasks);
        _ = await HookAsync(RegistrationIntent.Update, image, data.Path, tasks);

        await Assert.That(background.Verbs.Stops).IsEqualTo(0).Because("an install or an update stopped the background");

        var removed = await HookAsync(RegistrationIntent.Uninstall, image, data.Path, tasks);

        await Assert.That(removed.SignInTask!.Change).IsEqualTo(TaskChange.Removed).Because(removed.SignInTask.Detail);

        await Assert.That(string.Join(" | ", tasks.Events)).IsEqualTo($"register {name} | replace {name} | remove {name}");

        var log = await HookLogAsync(data.Path);
        // This background's record names no process, so the hook does not wait for one to end.
        var stopped = log.IndexOf("Background stop: BrowserAI's background was asked to stop; its record named no process to wait for.", StringComparison.Ordinal);
        var taskGone = log.IndexOf($"Sign-in task: The task '{name}' is removed.", StringComparison.Ordinal);

        await Assert.That(stopped).IsGreaterThanOrEqualTo(0).Because(log);
        await Assert.That(taskGone).IsGreaterThan(stopped).Because("the task went before the background was asked to stop");

        // The background stops only after its answer is written, so the test waits for it.
        await WaitUntilAsync(() => background.Verbs.Stops is 1, "the background was never asked to stop");
    }

    /// <summary>
    /// A person's start registers a missing task from <see cref="SignInTask.SavedDefinitionFileName"/>, so what is
    /// saved has to be a complete definition.
    /// </summary>
    [Test]
    public async Task ATaskTheSchedulerRefusedStillLeavesItsDefinitionForAPersonsStart()
    {
        using var install = await ScratchDirectory.CreateAsync("sign-in-refused-saved");
        using var data = await ScratchDirectory.CreateAsync("sign-in-refused-saved-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var tasks = new ScratchLogonTasks { FailWith = "The task scheduler could not register it: 0x80070005, Access is denied." };

        var outcome = await HookAsync(RegistrationIntent.Install, image, data.Path, tasks);

        await Assert.That(outcome.SignInTask!.Change).IsEqualTo(TaskChange.Failed).Because(outcome.SignInTask.Detail);

        var saved = await SignInTask.SavedDefinitionAsync(install.Path);

        await Assert.That(saved).IsNotNull().Because("the definition is what a person's start registers the missing task from");

        var definition = XDocument.Parse(saved!);

        await Assert.That(definition.Descendants().Single(element => element.Name.LocalName == "Command").Value)
            .IsEqualTo(Path.Combine(install.Path, RegistrationTarget.CurrentDirectoryName, RegistrationTarget.AppFileName));
        await Assert.That(definition.Descendants().Single(element => element.Name.LocalName == "Arguments").Value)
            .IsEqualTo(SignInTask.Arguments);
    }

    /// <summary>
    /// Registering the task and saving its copy fail apart, each with a sentence of its own. A directory with the
    /// copy's name makes both writing and deleting it fail, without a change to any access rule. The text after the
    /// colon is Windows' own, so only the part before it is compared.
    /// </summary>
    [Test]
    public async Task ACopyThatCannotBeSavedIsThePartThatFailedAndTheTaskIsSaidToBeChanged()
    {
        using var install = await ScratchDirectory.CreateAsync("sign-in-copy");
        using var data = await ScratchDirectory.CreateAsync("sign-in-copy-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var name = SignInTask.NameFor(ScratchLogonTasks.AppId, install.Path);

        // The copy's failure is said after the scheduler's own sentence.
        var tasks = new ScriptedLogonTasks();

        _ = Directory.CreateDirectory(Path.Combine(install.Path, SignInTask.SavedDefinitionFileName));

        var installed = await HookAsync(RegistrationIntent.Install, image, data.Path, tasks);

        await Assert.That(tasks.Registered.ContainsKey(name)).IsTrue().Because("the scheduler was not asked to register the task");
        await Assert.That(installed.SignInTask!.Change).IsEqualTo(TaskChange.Failed).Because(installed.SignInTask.Detail);
        await Assert.That(installed.SignInTask.Detail)
            .StartsWith($"The task '{name}' is registered. Its saved copy, {SignInTask.SavedDefinitionFileName}, could not be written: ");

        var removed = await HookAsync(RegistrationIntent.Uninstall, image, data.Path, tasks);

        await Assert.That(tasks.Registered.IsEmpty).IsTrue().Because("the scheduler was not asked to remove the task");
        await Assert.That(removed.SignInTask!.Change).IsEqualTo(TaskChange.Failed).Because(removed.SignInTask.Detail);
        await Assert.That(removed.SignInTask.Detail)
            .StartsWith($"The task '{name}' is removed. Its saved copy, {SignInTask.SavedDefinitionFileName}, could not be deleted: ");

        // The hooks' own log has the same sentences.
        var log = await HookLogAsync(data.Path);

        await Assert.That(log).Contains($"Sign-in task: The task '{name}' is registered. Its saved copy, {SignInTask.SavedDefinitionFileName}, could not be written: ");
        await Assert.That(log).Contains($"Sign-in task: The task '{name}' is removed. Its saved copy, {SignInTask.SavedDefinitionFileName}, could not be deleted: ");

        // A failure before the scheduler is asked leaves the task as it was, and says so.
        Directory.Delete(Path.Combine(install.Path, SignInTask.SavedDefinitionFileName));

        var thrown = await HookAsync(RegistrationIntent.Install, image, data.Path, new ThrowingScheduler());

        await Assert.That(thrown.SignInTask!.Change).IsEqualTo(TaskChange.Failed).Because(thrown.SignInTask.Detail);
        await Assert.That(thrown.SignInTask.Detail).IsEqualTo($"The task '{name}' was not changed: {ThrowingScheduler.Message}");
        await Assert.That(File.Exists(Path.Combine(install.Path, SignInTask.SavedDefinitionFileName))).IsFalse();
    }

    /// <summary>
    /// All accounts share the folder the task is in, so a task of this name can be another account's, and starting it
    /// would start that account's program. It is neither started nor replaced nor removed, and a look says whose it is.
    /// </summary>
    /// <remarks>
    /// The task is this user's and the scheduler is told to take another SID for the user, because a test has one
    /// account. Its program does not exist, so a start that came through all the same would start nothing.
    /// </remarks>
    [Test]
    public async Task ATaskThatAnotherAccountMadeIsLeftAsItIsAndNamedAsThatAccounts()
    {
        using var root = await ScratchDirectory.CreateAsync("sign-in-not-ours");

        var name = SignInTask.NameFor(ReleaseLayout.TestPackId, root.Path);
        var image = Path.Combine(root.Path, RegistrationTarget.CurrentDirectoryName, RegistrationTarget.AppFileName);
        var definition = SignInTask.DefinitionFor(image, NamedPipes.CurrentUserSid(), root.Path);
        var elsewhere = new PatientScheduler(new ScheduledTasks(AnotherAccountsPipe.NobodyHere), TimeProvider.System);

        try
        {
            // Its own user makes it: a registration that Windows answers too late is made again, and the other account
            // would be refused then.
            await Assert.That((await PatientScheduler.Real.RegisterAsync(name, definition)).Change).IsEqualTo(TaskChange.Registered);

            var before = await StoredTasks.DefinitionOfAsync(name);
            var started = await elsewhere.RunThatStartsNothingAsync(name, Page.Start.PersonStart.StartedByPerson);
            var changed = definition.Replace("sign in", "sign in, changed", StringComparison.Ordinal);
            var registered = await elsewhere.RegisterAsync(name, changed);
            var replaced = await elsewhere.ReplaceAsync(name, changed, changed);
            var removed = await elsewhere.RemoveAsync(name);

            foreach (var (what, report) in ((string, TaskReport)[])[("start", started), ("register", registered), ("replace", replaced), ("remove", removed)])
            {
                await Assert.That(report.Change).IsEqualTo(TaskChange.Failed).Because(report.Detail);
                await Assert.That(report.Detail).StartsWith($"The Task Scheduler could not {what} '{name}': the task of that name belongs to another Windows account, '");
                await Assert.That(report.Detail).EndsWith($@"\{Environment.UserName}'.", StringComparison.OrdinalIgnoreCase);
            }

            await Assert.That(await StoredTasks.DefinitionOfAsync(name)).IsEqualTo(before);

            var read = await PatientScheduler.StateOfAsync(name, AnotherAccountsPipe.NobodyHere);

            await Assert.That(read.State).IsEqualTo(ScheduledTaskState.NotOurs).Because(read.Detail ?? "it said nothing");
            await Assert.That(read.Detail).StartsWith("That account is '");

            // The control: its own user reads it, and removes it below.
            await Assert.That((await PatientScheduler.StateOfAsync(name)).State).IsEqualTo(ScheduledTaskState.Ready);
        }
        finally
        {
            var removed = await PatientScheduler.Real.RemoveAsync(name);

            await Assert.That(removed.Change).IsEqualTo(TaskChange.Removed).Because(removed.Detail);
        }
    }

    /// <summary>The reason is often an exception's message, which already ends in a full stop.</summary>
    [Test]
    public async Task ASchedulerFailureEndsInOneFullStopWhateverItsReasonEndsIn()
    {
        static string sentence(string why) => ScheduledTasks.Failed("register 'the task'", why).Detail;

        await Assert.That(sentence("0x80070005, Access is denied.")).IsEqualTo("The Task Scheduler could not register 'the task': 0x80070005, Access is denied.");
        await Assert.That(sentence("0x80070005, Access is denied.\r\n")).IsEqualTo("The Task Scheduler could not register 'the task': 0x80070005, Access is denied.");
        await Assert.That(sentence("the scheduler did not answer within 5 s")).IsEqualTo("The Task Scheduler could not register 'the task': the scheduler did not answer within 5 s.");
        await Assert.That(ScheduledTasks.Failed("register 'the task'", "it ended.").Change).IsEqualTo(TaskChange.Failed);
    }

    /// <summary>
    /// The definition is read back because the Task Scheduler of Windows 11 rewrites it: it stores the trigger's
    /// user as <c>DOMAIN\user</c> where the definition gave the SID, and drops every element that equals its
    /// default. The task is never started, so its program need not exist.
    /// </summary>
    [Test]
    public async Task TheRealSchedulerKeepsTheTaskAndRemovesItAgain()
    {
        using var root = await ScratchDirectory.CreateAsync("sign-in-real");

        var name = SignInTask.NameFor(ReleaseLayout.TestPackId, root.Path);
        var image = Path.Combine(root.Path, RegistrationTarget.CurrentDirectoryName, RegistrationTarget.AppFileName);
        TaskReport removed;

        try
        {
            var registered = await PatientScheduler.Real.RegisterAsync(name, SignInTask.DefinitionFor(image, NamedPipes.CurrentUserSid(), root.Path));

            await Assert.That(registered.Change).IsEqualTo(TaskChange.Registered).Because(registered.Detail);

            var kept = XDocument.Parse((await StoredTasks.DefinitionOfAsync(name))!);

            await Assert.That(kept.Descendants().Count(element => element.Name.LocalName == "LogonTrigger")).IsEqualTo(1);
            await Assert.That(kept.Descendants().Single(element => element.Name.LocalName == "LogonTrigger").Elements().Single(element => element.Name.LocalName == "UserId").Value)
                .IsEqualTo($@"{Environment.UserDomainName}\{Environment.UserName}", StringComparison.OrdinalIgnoreCase);
            await Assert.That(kept.Descendants().Any(element => element.Name.LocalName == "Delay")).IsFalse();
            await Assert.That(kept.Descendants().Single(element => element.Name.LocalName == "Command").Value).IsEqualTo(image);
            await Assert.That(kept.Descendants().Single(element => element.Name.LocalName == "Arguments").Value).IsEqualTo(SignInTask.Arguments);

            // Registering again replaces it.
            await Assert.That((await PatientScheduler.Real.RegisterAsync(name, SignInTask.DefinitionFor(image, NamedPipes.CurrentUserSid(), root.Path))).Change)
                .IsEqualTo(TaskChange.Registered);

            // What the update hook does keeps the task as a person left it: enabled, and then disabled.
            foreach (var disabled in new[] { false, true })
            {
                string definition(string arguments, bool off) => SignInTask.DefinitionFor(image, NamedPipes.CurrentUserSid(), root.Path, arguments, off);

                await Assert.That((await PatientScheduler.Real.RegisterAsync(name, definition("--before", disabled))).Change).IsEqualTo(TaskChange.Registered);

                var replaced = await PatientScheduler.Real.ReplaceAsync(name, definition("--after", off: false), definition("--after", off: true));

                await Assert.That(replaced.Change).IsEqualTo(TaskChange.Registered).Because(replaced.Detail);
                await Assert.That((await PatientScheduler.StateOfAsync(name)).State).IsEqualTo(disabled ? ScheduledTaskState.Disabled : ScheduledTaskState.Ready);
                await Assert.That(ActionOf((await StoredTasks.DefinitionOfAsync(name))!)).IsEqualTo("--after");
            }
        }
        finally
        {
            // Asserted behind this block, because a failure in here takes the place of the one that led here.
            removed = await PatientScheduler.Real.RemoveAsync(name);
        }

        await Assert.That(removed.Change).IsEqualTo(TaskChange.Removed).Because(removed.Detail);
        await Assert.That(await StoredTasks.DefinitionOfAsync(name)).IsNull();

        var absent = await PatientScheduler.Real.RemoveWhatIsNotThereAsync(name);

        await Assert.That(absent.Change).IsEqualTo(TaskChange.Absent).Because(absent.Detail);

        // A task that is gone is made by a replacement only when that is asked for.
        var none = SignInTask.DefinitionFor(image, NamedPipes.CurrentUserSid(), root.Path);

        try
        {
            var made = await PatientScheduler.Real.ReplaceAsync(name, none, none, orCreate: true);

            await Assert.That(made.Change).IsEqualTo(TaskChange.Registered).Because(made.Detail);
            await Assert.That((await PatientScheduler.StateOfAsync(name)).State).IsEqualTo(ScheduledTaskState.Ready);
        }
        finally
        {
            _ = await PatientScheduler.Real.RemoveAsync(name);
        }

        await Assert.That((await PatientScheduler.Real.ReplaceAsync(name, none, none)).Change).IsEqualTo(TaskChange.NotRegistered);
        await Assert.That(await StoredTasks.DefinitionOfAsync(name)).IsNull();

        // A missing task is made. One that has come since is left as a person left it: a call that nobody waited for any
        // more can be made after that.
        string says(string arguments, bool off = false) => SignInTask.DefinitionFor(image, NamedPipes.CurrentUserSid(), root.Path, arguments, off);

        try
        {
            var made = await PatientScheduler.Real.RegisterMissingAsync(name, says("--first"));

            await Assert.That(made.Change).IsEqualTo(TaskChange.Registered).Because(made.Detail);
            await Assert.That((await PatientScheduler.StateOfAsync(name)).State).IsEqualTo(ScheduledTaskState.Ready);

            _ = await PatientScheduler.Real.RegisterAsync(name, says("--theirs", off: true));

            var late = await PatientScheduler.Real.RegisterMissingAsync(name, says("--late"));

            await Assert.That(late).IsEqualTo(new TaskReport(TaskChange.Registered, $"The task '{name}' is there already, and is left as it is."));
            await Assert.That((await PatientScheduler.StateOfAsync(name)).State).IsEqualTo(ScheduledTaskState.Disabled);
            await Assert.That(ActionOf((await StoredTasks.DefinitionOfAsync(name))!)).IsEqualTo("--theirs");
        }
        finally
        {
            _ = await PatientScheduler.Real.RemoveAsync(name);
        }

        var unstarted = await PatientScheduler.Real.RunThatStartsNothingAsync(name, Page.Start.PersonStart.StartedByPerson);

        await Assert.That(unstarted.Change).IsEqualTo(TaskChange.NotRegistered).Because(unstarted.Detail);
    }

    /// <summary>
    /// A busy PC can take longer to answer than the product waits, and a test that uses the real scheduler must not
    /// fail on that. The clock is the test's own, so nothing is waited out here.
    /// </summary>
    [Test]
    public async Task ASchedulerThatDoesNotAnswerInTimeIsAskedAgainAndAnyOtherAnswerIsTheOneJudged()
    {
        _ = Patience.KeepApart();

        var clock = new ManualClock();
        var late = ScheduledTasks.Failed("register 'x'", "the scheduler did not answer within 5 s");
        var refused = ScheduledTasks.Failed("register 'x'", "Access is denied.");

        // Two that ran past the bound, and an answer.
        var slow = new SlowScheduler(clock, (ScheduledTasks.CallBound, late), (ScheduledTasks.CallBound, late), (TimeSpan.Zero, new TaskReport(TaskChange.Registered, "x")));
        await Assert.That((await new PatientScheduler(slow, clock).RegisterAsync("x", "<Task />")).Change).IsEqualTo(TaskChange.Registered);
        await Assert.That(slow.Left).IsEqualTo(0);

        // A refusal within the bound is judged on the first ask.
        var refusing = new SlowScheduler(clock, (TimeSpan.FromSeconds(1), refused), (TimeSpan.Zero, new TaskReport(TaskChange.Registered, "x")));
        await Assert.That(await new PatientScheduler(refusing, clock).RegisterAsync("x", "<Task />")).IsEqualTo(refused);
        await Assert.That(refusing.Left).IsEqualTo(1);

        // A removal that ran past the bound was made after all; one that finds no task at once was not.
        var removedLate = new SlowScheduler(clock, (ScheduledTasks.CallBound, late), (TimeSpan.Zero, new TaskReport(TaskChange.Absent, "x")));
        await Assert.That((await new PatientScheduler(removedLate, clock).RemoveAsync("x")).Change).IsEqualTo(TaskChange.Removed);

        var absent = new SlowScheduler(clock, (TimeSpan.Zero, new TaskReport(TaskChange.Absent, "x")));
        await Assert.That((await new PatientScheduler(absent, clock).RemoveAsync("x")).Change).IsEqualTo(TaskChange.Absent);

        // A test that expects no task gets the scheduler's own answer, also after a late one.
        var absentLate = new SlowScheduler(clock, (ScheduledTasks.CallBound, late), (TimeSpan.Zero, new TaskReport(TaskChange.Absent, "x")));
        await Assert.That((await new PatientScheduler(absentLate, clock).RemoveWhatIsNotThereAsync("x")).Change).IsEqualTo(TaskChange.Absent);

        // A start that ran past the bound can still come: it is not asked for again, and counts as made.
        var startedLate = new SlowScheduler(clock, (ScheduledTasks.CallBound, late), (TimeSpan.Zero, new TaskReport(TaskChange.Started, "x")));
        await Assert.That(await new PatientScheduler(startedLate, clock).RunAsync("x", "--y")).IsEqualTo(late with { Change = TaskChange.Started });
        await Assert.That(startedLate.Left).IsEqualTo(1);

        // A refusal is one, however long it took.
        var notStarted = new SlowScheduler(clock, (ScheduledTasks.CallBound, refused));
        await Assert.That(await new PatientScheduler(notStarted, clock).RunAsync("x", "--y")).IsEqualTo(refused);

        // Where no task is, the first answer counts, and only a scheduler that was late is asked again.
        var none = new TaskReport(TaskChange.NotRegistered, "x");
        var lateThenNone = new SlowScheduler(clock, (ScheduledTasks.CallBound, late), (TimeSpan.Zero, none));
        await Assert.That(await new PatientScheduler(lateThenNone, clock).RunThatStartsNothingAsync("x", "--y")).IsEqualTo(none);

        foreach (var wrong in new[] { refused, new TaskReport(TaskChange.Started, "x") })
        {
            await Assert.That(await new PatientScheduler(new SlowScheduler(clock, (TimeSpan.Zero, wrong), (TimeSpan.Zero, none)), clock).RunThatStartsNothingAsync("x", "--y")).IsEqualTo(wrong);
        }

        // One that never answers is given up on, with its last answer.
        var never = new SlowScheduler(clock, [.. Enumerable.Repeat((TimeSpan.FromMinutes(4), late), 9)]);
        await Assert.That(await new PatientScheduler(never, clock).RegisterAsync("x", "<Task />")).IsEqualTo(late);
        await Assert.That(never.Left).IsEqualTo(6);
    }

    /// <summary>
    /// A call that ran past the bound can still do its work. The next ask waits for its end, so that a late first
    /// registration never lands on what a test did after the second.
    /// </summary>
    [Test]
    public async Task ASchedulerThatWasLateIsAskedAgainOnlyWhenItsLateCallHasEnded()
    {
        _ = Patience.KeepApart();

        var clock = new ManualClock();
        var late = ScheduledTasks.Failed("register 'x'", "the scheduler did not answer within 5 s");
        var ended = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var waitedFor = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var slow = new SlowScheduler(clock, (ScheduledTasks.CallBound, late), (TimeSpan.Zero, new TaskReport(TaskChange.Registered, "x")));
        var patient = new PatientScheduler(slow, clock, () =>
        {
            waitedFor.SetResult();
            return ended.Task;
        });

        var registering = patient.RegisterAsync("x", "<Task />");

        await waitedFor.Task.WaitAsync(TestDefaults.InProcessHang);
        await Assert.That(slow.Left).IsEqualTo(1);
        await Assert.That(registering.IsCompleted).IsFalse();

        ended.SetResult(true);

        await Assert.That((await registering.WaitAsync(TestDefaults.InProcessHang)).Change).IsEqualTo(TaskChange.Registered);
        await Assert.That(slow.Left).IsEqualTo(0);

        // One whose late call never ends is not asked again. Its last answer says why.
        var stuck = new SlowScheduler(clock, (ScheduledTasks.CallBound, late), (TimeSpan.Zero, new TaskReport(TaskChange.Registered, "x")));

        await Assert.That(await new PatientScheduler(stuck, clock, () => Task.FromResult(false)).RegisterAsync("x", "<Task />")).IsEqualTo(late);
        await Assert.That(stuck.Left).IsEqualTo(1);
    }

    /// <summary>
    /// The harness knows a call to the scheduler that still runs by the name of its thread. With another name it would
    /// find none, and ask again too early.
    /// </summary>
    [Test]
    public async Task ACallToTheSchedulerRunsOnAThreadThatTheHarnessKnowsByItsName()
    {
        IReadOnlyList<string> meanwhile = [];

        _ = await PatientScheduler.ReadAsync(() => ScheduledTasks.CallAsync("look at the threads", folder =>
        {
            meanwhile = ThreadDescriptions.Of(Environment.ProcessId);

            return new TaskReport(TaskChange.Absent, "looked");
        }));

        await Assert.That(meanwhile).Contains(PatientScheduler.CallThread);
    }

    /// <summary>
    /// A call that the scheduler does not answer in time says that it can still do its work, which is what a click on the
    /// Start Menu waits on. It says so in the words that the tests here take for a scheduler that was late.
    /// </summary>
    [Test]
    public async Task ACallThatIsNotAnsweredInTimeSaysThatItCanStillCome()
    {
        var clock = new ManualClock();
        var silent = new TaskCompletionSource<TaskReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = ScheduledTasks.AnsweredAsync("start 'x'", silent.Task, clock);

        clock.Advance(ScheduledTasks.CallBound - TimeSpan.FromMilliseconds(1));
        await Assert.That(asked.IsCompleted).IsFalse();

        clock.Advance(TimeSpan.FromMilliseconds(1));
        var late = await asked.WaitAsync(TestDefaults.ProcessHang);

        await Assert.That(late.Change).IsEqualTo(TaskChange.Failed);
        await Assert.That(late.CanStillCome).IsTrue();
        await Assert.That(InstalledTask.SaysTooLate(late.Detail)).IsTrue().Because(late.Detail);
        await Assert.That(ReferenceEquals(late.UnderWay, silent.Task)).IsTrue().Because("a hook has nothing to wait for at its end");

        // A hook with little time gives up on the call before the call gives up on the scheduler, and gets its answer all the same.
        var collecting = SignInTask.AnsweredAsync(new SignInTaskReport("x", TaskChange.Failed, "No answer.", Task.FromResult(late)), ScheduledTasks.CallBound, clock);

        await Assert.That(collecting.IsCompleted).IsFalse();
        silent.SetResult(new TaskReport(TaskChange.Removed, "The task 'x' is removed."));

        var collected = await collecting.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(collected!.Change).IsEqualTo(TaskChange.Removed);
        await Assert.That(collected.Detail).IsEqualTo("No answer. The Task Scheduler answered later: The task 'x' is removed.");

        // A refusal is an answer, and nothing comes after it.
        var refused = ScheduledTasks.Failed("start 'x'", "Access is denied.");

        await Assert.That(await ScheduledTasks.AnsweredAsync("start 'x'", Task.FromResult(refused), clock)).IsEqualTo(refused);
        await Assert.That(refused.CanStillCome).IsFalse();
    }

    /// <summary>
    /// An installer test gets the task that a busy scheduler kept from the hook, from the definition that the hook
    /// saved. A task that is missing for any other reason fails that test, with the hook's own line.
    /// </summary>
    [Test]
    public async Task ATestsInstallGetsTheTaskThatTheSchedulerWasTooLateForAndNoOther()
    {
        const string Name = "BrowserAI.app.scratch sign-in installed-task-tests";
        const string Saved = "<Task />";
        const string SetupSaid = "the last line of the installer";

        var missing = new ScheduledTaskReading(ScheduledTaskState.Missing, null);
        var ready = new ScheduledTaskReading(ScheduledTaskState.Ready, null);

        var refused = ScheduledTasks.Failed($"register '{Name}'", "0x80070005, Access is denied.").Detail;
        var tooLate = ScheduledTasks.Failed($"register '{Name}'", $"the scheduler did not answer within {ScheduledTasks.CallBound.TotalSeconds:F0} s").Detail;

        var tooLateForTheHook = $"The Task Scheduler did not answer about the task '{Name}' {SignInTask.InTheTimeLeft}";

        // The hook had given up on the scheduler, and heard from it before it ended.
        var madeLater = $"{tooLateForTheHook} {SignInTask.AnsweredLater}The task '{Name}' is registered.";
        var refusedLater = $"{tooLateForTheHook} {SignInTask.AnsweredLater}{refused}";
        var refusedLaterStill = $"{tooLate} {SignInTask.AnsweredLater}{refused}";

        var there = new ScratchLogonTasks();
        await InstalledTask.EnsureAsync(Name, ready, $"The task '{Name}' is registered.", saved: null, SetupSaid, there);
        await InstalledTask.EnsureAsync(Name, ready, madeLater, Saved, SetupSaid, there);
        await InstalledTask.EnsureAsync(Name, ready, tooLate, Saved, SetupSaid, there);
        await InstalledTask.EnsureAsync(Name, ready, tooLateForTheHook, Saved, SetupSaid, there);
        await Assert.That(there.Calls).IsEmpty();

        var registering = new ScratchLogonTasks();
        await InstalledTask.EnsureAsync(Name, missing, tooLate, Saved, SetupSaid, registering);
        await Assert.That(registering.Registered[Name]).IsEqualTo(Saved);

        var forTheHook = new ScratchLogonTasks();
        await InstalledTask.EnsureAsync(Name, missing, tooLateForTheHook, Saved, SetupSaid, forTheHook);
        await Assert.That(forTheHook.Registered[Name]).IsEqualTo(Saved);

        foreach (var (found, hookSaid, saved) in ((ScheduledTaskReading, string?, string?)[])
        [
            (missing, refused, Saved),
            (missing, null, Saved),
            (missing, tooLate, null),
            (ready, null, Saved),
            (ready, refused, Saved),
            (ready, refusedLater, Saved),
            (ready, refusedLaterStill, Saved),
            (missing, refusedLater, Saved),
            (missing, refusedLaterStill, Saved),
            (new ScheduledTaskReading(ScheduledTaskState.Disabled, null), tooLate, Saved),
        ])
        {
            var tasks = new ScratchLogonTasks();
            var failure = await Assert.That(() => InstalledTask.EnsureAsync(Name, found, hookSaid, saved, SetupSaid, tasks)).Throws<InvalidOperationException>();

            await Assert.That(failure!.Message).Contains(hookSaid ?? "<none").And.Contains(SetupSaid).And.Contains($"'{Name}' is {found.State}");
            await Assert.That(tasks.Calls).IsEmpty();
        }

        // One that will not take the definition either is said too.
        var refusing = new ScratchLogonTasks { FailWith = "It still refuses." };
        var still = await Assert.That(() => InstalledTask.EnsureAsync(Name, missing, tooLate, Saved, SetupSaid, refusing)).Throws<InvalidOperationException>();

        await Assert.That(still!.Message).Contains("It still refuses.");
    }

    /// <summary>A scheduler that gives one answer after another, and moves its clock by the time each one took.</summary>
    private sealed class SlowScheduler(ManualClock clock, params (TimeSpan Took, TaskReport Report)[] answers) : ILogonTasks
    {
        private int _given;

        /// <summary>How many answers were not asked for.</summary>
        public int Left => answers.Length - _given;

        /// <inheritdoc />
        public Task<TaskReport> RegisterAsync(string name, string definition) => Next();

        /// <inheritdoc />
        public Task<TaskReport> ReplaceAsync(string name, string definition, string disabledDefinition, bool orCreate = false) => Next();

        /// <inheritdoc />
        public Task<TaskReport> RemoveAsync(string name) => Next();

        /// <inheritdoc />
        public Task<TaskReport> RunAsync(string name, string argument) => Next();

        private Task<TaskReport> Next()
        {
            var (took, report) = answers[_given++];
            clock.Advance(took);

            return Task.FromResult(report);
        }
    }

    /// <summary>
    /// A scheduler whose every call throws, which the real one never does. It stands in for a step that fails
    /// before the scheduler is asked.
    /// </summary>
    private sealed class ThrowingScheduler : ILogonTasks
    {
        public const string Message = "The suite's scheduler throws before it is asked anything.";

        /// <inheritdoc />
        public Task<TaskReport> RegisterAsync(string name, string definition) => throw new InvalidOperationException(Message);

        /// <inheritdoc />
        public Task<TaskReport> ReplaceAsync(string name, string definition, string disabledDefinition, bool orCreate = false) => throw new InvalidOperationException(Message);

        /// <inheritdoc />
        public Task<TaskReport> RemoveAsync(string name) => throw new InvalidOperationException(Message);

        /// <inheritdoc />
        public Task<TaskReport> RunAsync(string name, string argument) => throw new InvalidOperationException(Message);
    }

    /// <summary>A scheduler that answers no call in time. What each call came to is known once <see cref="Answer"/> was called.</summary>
    /// <param name="whenAsked">Happens at each call.</param>
    /// <param name="saysThatItIsLate">Whether a call ends with the word that no answer came, or does not end before there is one.</param>
    private sealed class LateScheduler(Action? whenAsked = null, bool saysThatItIsLate = true) : ILogonTasks
    {
        public const string TooLate = "The scheduler did not answer in time.";

        public const string Answered = "It is done.";

        private readonly TaskCompletionSource _answered = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Lets every call end.</summary>
        public void Answer() => _answered.TrySetResult();

        /// <inheritdoc />
        public Task<TaskReport> RegisterAsync(string name, string definition) => Late(TaskChange.Registered);

        /// <inheritdoc />
        public Task<TaskReport> ReplaceAsync(string name, string definition, string disabledDefinition, bool orCreate = false) => Late(TaskChange.Registered);

        /// <inheritdoc />
        public Task<TaskReport> RemoveAsync(string name) => Late(TaskChange.Removed);

        /// <inheritdoc />
        public Task<TaskReport> RunAsync(string name, string argument) => throw new InvalidOperationException("A hook starts no task.");

        private Task<TaskReport> Late(TaskChange change)
        {
            whenAsked?.Invoke();

            return saysThatItIsLate
                ? Task.FromResult(new TaskReport(TaskChange.Failed, TooLate, CanStillCome: true) { UnderWay = AnsweredAsync(change) })
                : AnsweredAsync(change);
        }

        private async Task<TaskReport> AnsweredAsync(TaskChange change)
        {
            await _answered.Task;

            return new TaskReport(change, Answered);
        }
    }

    /// <summary>A RegisterAI that looks at something at the moment each of its runs is started.</summary>
    /// <param name="look">What looks, handed the verb of the run.</param>
    internal sealed class RegisterAiWithALook(Action<string> look) : IRegisterAi
    {
        private readonly FakeRegisterAi _tool = new();

        /// <inheritdoc />
        public string Executable => _tool.Executable;

        /// <inheritdoc />
        public Task<ToolRun> RunAsync(IReadOnlyList<string> arguments, TimeSpan budget)
        {
            look(arguments[0]);

            return _tool.RunAsync(arguments, budget);
        }
    }

    /// <summary>Runs one hook against a scratch install, a scratch data root and a scratch PATH.</summary>
    /// <remarks>
    /// The hook reads the program and replaces or deletes the task's saved copy, and gives each a second at most. Both
    /// were just written, so it starts once no virus scanner has them open.
    /// </remarks>
    private static async Task<HookOutcome> HookAsync(
        RegistrationIntent intent,
        string image,
        string data,
        ILogonTasks tasks,
        IRegisterAi? tool = null,
        InstallerSettings? settings = null,
        Func<RegistrationIntent, string, string>? toastActivator = null,
        Func<RegistrationIntent, string, string>? linkScheme = null,
        bool theTestHoldsTheProgram = false,
        IUserPathStore? userPath = null,
        TimeProvider? clock = null)
    {
        var saved = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(image))!, SignInTask.SavedDefinitionFileName);

        foreach (var file in theTestHoldsTheProgram ? [saved] : (string[])[image, saved])
        {
            if (File.Exists(file))
            {
                await (await TestFiles.OpenAloneAsync(file, FileAccess.Read)).DisposeAsync();
            }
        }

        return await HookRegistration.RunAsync(
            intent,
            "9.9.9",
            image,
            tool ?? new FakeRegisterAi(),
            new LocalAppDataPaths(data),
            userPath ?? new ScratchUserPath(),
            tasks,
            ScratchLogonTasks.AppId,
            silent: true,
            ask: _ => Task.FromResult(false),
            settings: settings,
            toastActivator: toastActivator,
            linkScheme: linkScheme,
            clock: clock);
    }

    /// <summary>The command and arguments of the one registration that RegisterAI was asked for: all after <c>--</c>.</summary>
    private static string RegisteredCommand(FakeRegisterAi tool)
    {
        // The calls that there were say more than a sequence with no element.
        if (tool.Calls.Where(arguments => arguments[0] is "register").ToList() is not [var call])
        {
            throw new InvalidOperationException($"RegisterAI was not asked for one registration, but for: {string.Join("; ", tool.Calls.Select(arguments => string.Join(' ', arguments)).DefaultIfEmpty("nothing"))}");
        }

        return string.Join(" | ", call.Skip(call.ToList().IndexOf("--") + 1));
    }

    private static string ActionOf(string definition) =>
        XDocument.Parse(definition).Descendants().Single(element => element.Name.LocalName == "Arguments").Value;

    /// <summary>Everything the hooks logged under a data root, in the order the files were written.</summary>
    private static async Task<string> HookLogAsync(string data)
    {
        var logs = new List<string>();

        foreach (var path in Directory.EnumerateFiles(Path.Combine(data, "logs"), "*.log").Order(StringComparer.Ordinal))
        {
            // Shared, because the log keeps the file open.
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
            using var reader = new StreamReader(stream);
            logs.Add(await reader.ReadToEndAsync());
        }

        return string.Join("\n", logs);
    }

    /// <summary>
    /// A write that was cut off can leave the saved copy without text. A start that finds the task gone then has
    /// nothing to register, and says so.
    /// </summary>
    [Test]
    [Arguments("")]
    [Arguments(" \r\n")]
    public async Task ASavedCopyWithoutTextIsNone(string text)
    {
        using var install = await ScratchDirectory.CreateAsync("sign-in-task-empty");

        await File.WriteAllTextAsync(Path.Combine(install.Path, SignInTask.SavedDefinitionFileName), text);

        await Assert.That(await SignInTask.SavedDefinitionAsync(install.Path)).IsNull();
    }
}
