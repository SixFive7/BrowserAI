// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Security.AccessControl;
using System.Text.Json;
using BrowserAI.Hosting;
using BrowserAI.Registration;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// BrowserAI registers itself once for the user in every AI app RegisterAI finds, and takes its
/// entries out again at an uninstall.
/// </summary>
/// <remarks>
/// <para>
/// What Velopack's hooks decide runs against <see cref="FakeRegisterAi"/>, because a hook that
/// exits the process cannot be entered from a test host. The tests against the real clients hand
/// RegisterAI scratch folders (<see cref="ScratchHomes"/>) and then prove that the user's own
/// configuration does not name the path they registered.
/// </para>
/// <para>
/// The test over the real clients runs beside nothing, because it starts the real Claude Code and
/// Codex many times. Every other test works in scratch folders of its own and shares nothing.
/// </para>
/// </remarks>
internal sealed class RegistrationTests
{
    /// <summary>
    /// Velopack's stub is refused and the binary inside <c>current\</c> is taken, decided from the
    /// path alone.
    /// </summary>
    /// <remarks>
    /// The stub starts the app and exits after 59 ms, so a client registered against it sees its MCP
    /// server die at the handshake every time, with nothing in any log to say why.
    /// </remarks>
    [Test]
    public async Task TheExecutionStubIsRefusedAndTheBinaryInsideCurrentIsRegistered()
    {
        using var install = await ScratchDirectory.CreateAsync("registration-stub");

        var root = install.Path;
        var app = await InstalledLayout.CreateAsync(root);

        var targetResolution = await RegistrationTarget.ResolveAsync(app);
        var target = targetResolution.Target;
        await Assert.That(targetResolution.Resolved).IsTrue();
        await Assert.That(target!.Command).IsEqualTo(InstalledLayout.ServerIn(root));
        await Assert.That(target.InstallRoot).IsEqualTo(root);

        // The stub sits directly under the root. It is refused on the shape of its path, before
        // anything on disk is opened, so no file is written for it here.
        var stubResolution = await RegistrationTarget.ResolveAsync(Path.Combine(root, RegistrationTarget.AppFileName));
        var stub = stubResolution.Target;
        var refusal = stubResolution.Refusal;
        await Assert.That(stubResolution.Resolved).IsFalse();
        await Assert.That(stub).IsNull();
        await Assert.That(refusal).Contains("current");
        await Assert.That(refusal).Contains("59 ms");
    }

    /// <summary>
    /// The one executable is what a client is given, with <c>--mcp</c>: that argument is what tells a
    /// client's start from a person's.
    /// </summary>
    [Test]
    public async Task TheOneExecutableIsRegisteredWithTheMcpArgument()
    {
        using var install = await ScratchDirectory.CreateAsync("registration-one-file");

        var app = await InstalledLayout.CreateAsync(install.Path);

        var targetResolution = await RegistrationTarget.ResolveAsync(app);
        var target = targetResolution.Target;
        var refusal = targetResolution.Refusal;
        await Assert.That(targetResolution.Resolved).IsTrue();
        await Assert.That(refusal).IsEmpty();
        await Assert.That(target!.Command).IsEqualTo(app);
        await Assert.That(target.CommandLine).IsEquivalentTo([app, Program.McpArgument]);
        await Assert.That(target.InstallRoot).IsEqualTo(install.Path);

        // What RegisterAI is handed: the command and the argument after the separator, one element
        // each, so the client receives them unchanged.
        var arguments = McpRegistrar.Arguments(
            "register", apps: null, install.Path, replace: false, target.Command, target.Arguments);

        await Assert.That(arguments.Skip(arguments.IndexOf("--") + 1)).IsEquivalentTo([app, Program.McpArgument]);
    }

    /// <summary>
    /// A <c>current\</c> with no <c>BrowserAI.exe</c> in it registers nothing and says which file it
    /// looked for. That happens when the image that asks is a renamed copy.
    /// </summary>
    [Test]
    public async Task AFolderWithoutTheOneExecutableIsRefusedByName()
    {
        using var install = await ScratchDirectory.CreateAsync("registration-no-server");

        var renamed = await InstalledLayout.CreateUnderAnotherNameAsync(install.Path);

        var targetResolution = await RegistrationTarget.ResolveAsync(renamed);
        var target = targetResolution.Target;
        var refusal = targetResolution.Refusal;
        await Assert.That(targetResolution.Resolved).IsFalse();
        await Assert.That(target).IsNull();
        await Assert.That(refusal).Contains(RegistrationTarget.AppFileName);
        await Assert.That(refusal).Contains(InstalledLayout.ServerIn(install.Path));
    }

    /// <summary>
    /// A program that something holds for a moment is read again, because an app would go without its entry until the next
    /// start of BrowserAI.
    /// </summary>
    [Test]
    public async Task AProgramThatIsHeldForAMomentIsReadAgain()
    {
        using var install = await ScratchDirectory.CreateAsync("target-held");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var clock = new StandingClock();
        Task<RegistrationResolution> asked;

        await using (await TestFiles.OpenAloneAsync(image, FileAccess.Read))
        {
            asked = RegistrationTarget.ResolveAsync(image, clock);

            // The holder lets go only once the first try has met it, however long this test stands still.
            await WaitUntilAsync(() => clock.Waits > 0 || asked.IsCompleted, "the program was neither read nor waited for");
        }

        await Assert.That((await asked.WaitAsync(TestDefaults.InProcessHang)).Refusal).IsEmpty();
    }

    /// <summary>
    /// A file at the one executable's name that is not windowless is refused, and so is one that is
    /// not an executable at all.
    /// </summary>
    /// <remarks>
    /// The name cannot decide it: both files sit at exactly the right path. <see cref="PeSubsystem"/>
    /// reads the field the linker writes. A console file at that name is an older server or a wrongly
    /// packed release.
    /// </remarks>
    [Test]
    public async Task AFileAtTheOneExecutablesNameThatIsNotWindowlessIsRefused()
    {
        using var install = await ScratchDirectory.CreateAsync("registration-wrong-subsystem");

        var app = await InstalledLayout.CreateAsync(install.Path);

        // A console binary under the one executable's name.
        await InstalledLayout.WritePortableExecutableAsync(app, PeSubsystem.WindowsCui);

        var consoleResolution = await RegistrationTarget.ResolveAsync(app);
        var console = consoleResolution.Target;
        var consoleRefusal = consoleResolution.Refusal;
        await Assert.That(consoleResolution.Resolved).IsFalse();
        await Assert.That(console).IsNull();
        await Assert.That(consoleRefusal).Contains("Windows-subsystem");

        await InstalledLayout.WriteSomethingThatIsNotAnExecutableAsync(app);

        var garbageResolution = await RegistrationTarget.ResolveAsync(app);
        var garbage = garbageResolution.Target;
        var garbageRefusal = garbageResolution.Refusal;
        await Assert.That(garbageResolution.Resolved).IsFalse();
        await Assert.That(garbage).IsNull();
        await Assert.That(garbageRefusal).Contains("no readable PE header");
    }

    [Test]
    public async Task APathThatIsNotAnInstalledBrowserAiIsRefused()
    {
        var noPathResolution = await RegistrationTarget.ResolveAsync(null);
        var noPath = noPathResolution.Refusal;
        await Assert.That(noPathResolution.Resolved).IsFalse();
        await Assert.That(noPath).Contains("no path");

        var relativeResolution = await RegistrationTarget.ResolveAsync(@"current\BrowserAI.exe");
        var relative = relativeResolution.Refusal;
        await Assert.That(relativeResolution.Resolved).IsFalse();
        await Assert.That(relative).Contains("fully qualified");

        // Case is not what decides it: the directory is `current` either way.
        using var shoutingInstall = await ScratchDirectory.CreateAsync("registration-shouting");
        var shoutingCurrent = Directory.CreateDirectory(Path.Combine(shoutingInstall.Path, "CURRENT"));

        await InstalledLayout.WritePortableExecutableAsync(
            Path.Combine(shoutingCurrent.FullName, RegistrationTarget.AppFileName), PeSubsystem.WindowsGui);

        var shoutingResolution = await RegistrationTarget.ResolveAsync(Path.Combine(shoutingCurrent.FullName, RegistrationTarget.AppFileName));
        var shouting = shoutingResolution.Target;
        await Assert.That(shoutingResolution.Resolved).IsTrue();
        await Assert.That(shouting!.InstallRoot).IsEqualTo(shoutingInstall.Path);
    }

    /// <summary>
    /// The hook writes its outcome into the data root. Under the install root it leaves only the
    /// task's saved definition and the file that says when the hook ended, which belong to the
    /// install.
    /// </summary>
    /// <remarks>
    /// A person reads the record after a repair install or an uninstall, and both empty the install
    /// root, so a record kept there would be gone. The data root is a scratch directory here, or the
    /// test would write a record into the developer's own.
    /// </remarks>
    [Test]
    public async Task TheHookWritesItsOutcomeIntoTheDataRootAndNothingUnderTheInstallRoot()
    {
        using var install = await ScratchDirectory.CreateAsync("registration-hook");
        using var data = await ScratchDirectory.CreateAsync("registration-hook-data");

        var command = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();

        var before = Directory
            .EnumerateFileSystemEntries(install.Path, "*", SearchOption.AllDirectories)
            .Select(entry => Path.GetRelativePath(install.Path, entry))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var report = (await HookRegistration.RunAsync(
            RegistrationIntent.Install,
            "9.9.9",
            command,
            tool,
            new LocalAppDataPaths(data.Path),
            new ScratchUserPath(),
            new ScratchLogonTasks(),
            ScratchLogonTasks.AppId)).For(TestApps.ClaudeCode.Key);

        await Assert.That(report.Status).IsEqualTo(RegistrationStatus.Registered);

        var record = Path.Combine(data.Path, RegistrationRecord.FileName);

        await Assert.That(File.Exists(record)).IsTrue();
        await Assert.That(record.Contains(@"\current\", StringComparison.OrdinalIgnoreCase)).IsFalse();

        var written = await File.ReadAllTextAsync(record);

        await Assert.That(written).Contains("\"outcome\": \"Registered\"");
        await Assert.That(written).Contains("\"browserAiVersion\": \"9.9.9\"");
        await Assert.That(written).Contains("\"isWhatWasAskedFor\": true");

        // The hook writes its own log before it returns, because VelopackApp.Run exits the process when
        // it has served one, and anything still buffered is lost at that exit.
        var logs = Directory.EnumerateFiles(Path.Combine(data.Path, "logs"), "*.log").ToList();

        await Assert.That(logs).IsNotEmpty();

        var text = string.Join("\n", await Task.WhenAll(logs.Select(TestFiles.ReadSharedAsync)));

        await Assert.That(text).Contains("Velopack's Install hook is running for BrowserAI 9.9.9, as ");
        await Assert.That(text).Contains($"Registered '{McpRegistrar.ServerName}'");

        // Taken as a difference against what was there first, so any file the hook writes under the
        // install root fails this, except two that belong to the install and go with it: the task's
        // saved definition, which a person's start registers a missing task again from, and hook-ended,
        // whose time says when Velopack is about to end every process of this install.
        var afterwards = Directory
            .EnumerateFileSystemEntries(install.Path, "*", SearchOption.AllDirectories)
            .Select(entry => Path.GetRelativePath(install.Path, entry))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        afterwards.ExceptWith(before);

        await Assert.That(string.Join(", ", afterwards.Order(StringComparer.Ordinal))).IsEqualTo($"{SignInTask.SavedDefinitionFileName}, {HookEnd.FileName}");
    }

    /// <summary>
    /// A hook that registered nothing still says so on disk, for an app that was not found and for
    /// one whose write failed, which carries the line to run by hand.
    /// </summary>
    [Test]
    public async Task AFailedRegistrationIsRecordedRatherThanLeavingTheInstallSilent()
    {
        using var install = await ScratchDirectory.CreateAsync("registration-hook-failed");
        using var data = await ScratchDirectory.CreateAsync("registration-hook-failed-data");

        var command = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi { Missing = { "claude-code", "codex" }, Failing = { "deepseek-harness" } };

        tool.Knows.Add(TestApps.UnheardApp with { ByHand = "quietly add" });
        _ = tool.Failing.Add(TestApps.Unheard.Key);

        var outcome = await HookRegistration.RunAsync(
            RegistrationIntent.Install,
            "9.9.9",
            command,
            tool,
            new LocalAppDataPaths(data.Path),
            new ScratchUserPath(),
            new ScratchLogonTasks(),
            ScratchLogonTasks.AppId);

        await Assert.That(outcome.IsWhatWasAskedFor).IsFalse();
        await Assert.That(outcome.For(TestApps.ClaudeCode.Key).Status).IsEqualTo(RegistrationStatus.ClientNotFound);
        await Assert.That(outcome.For(TestApps.DeepSeek.Key).Status).IsEqualTo(RegistrationStatus.Failed);
        await Assert.That(outcome.For(TestApps.Unheard.Key).Status).IsEqualTo(RegistrationStatus.Failed);

        var written = await File.ReadAllTextAsync(Path.Combine(data.Path, RegistrationRecord.FileName));

        await Assert.That(written).Contains("\"outcome\": \"ClientNotFound\"");
        await Assert.That(written).Contains("\"outcome\": \"Failed\"");
        await Assert.That(written).Contains($"\"displayName\": \"{TestApps.Unheard.DisplayName}\"");
        await Assert.That(written).Contains("\"manual\": \"quietly add");
        await Assert.That(written).Contains("\"isWhatWasAskedFor\": false");
        await Assert.That(written).DoesNotContain("\r").Because("the record has line feeds, as every other file that BrowserAI writes in JSON");
    }

    /// <summary>
    /// One hook registers every app RegisterAI knows, one BrowserAI has never heard of included, and
    /// the record carries an entry for each of them.
    /// </summary>
    /// <remarks>
    /// The record is what a person opens when an app cannot see BrowserAI, so it has to say which app
    /// was not registered.
    /// </remarks>
    [Test]
    public async Task OneHookRegistersEveryClientAndTheRecordCarriesAnEntryForEach()
    {
        using var install = await ScratchDirectory.CreateAsync("registration-both");
        using var data = await ScratchDirectory.CreateAsync("registration-both-data");

        var command = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();

        tool.Knows.Add(TestApps.UnheardApp);

        var outcome = await HookRegistration.RunAsync(
            RegistrationIntent.Install,
            "9.9.9",
            command,
            tool,
            new LocalAppDataPaths(data.Path),
            new ScratchUserPath(),
            new ScratchLogonTasks(),
            ScratchLogonTasks.AppId,
            elapsed: NoTimeAtAll);

        var written = await File.ReadAllTextAsync(Path.Combine(data.Path, RegistrationRecord.FileName));

        // One entry per app, by RegisterAI's id and name.
        foreach (var who in TestApps.All.Append(TestApps.Unheard))
        {
            await Assert.That(written).Contains($"\"key\": \"{who.Key}\"");
            await Assert.That(written).Contains($"\"displayName\": \"{who.DisplayName}\"");
            await Assert.That(outcome.For(who.Key).Status).IsEqualTo(RegistrationStatus.Registered);
        }

        // RegisterAI is run once for all of them, names no app and gives none a time limit. This
        // install's root is what makes an entry ours. The run gets the install hook's budget: the number
        // is written out as well, because it has to fit inside Velopack's limit.
        var call = tool.Calls.Single();

        await Assert.That(call[0]).IsEqualTo("register");
        await Assert.That(FakeRegisterAi.Option(call, "--harness")).IsNull();
        await Assert.That(FakeRegisterAi.Option(call, "--startup-timeout")).IsNull();
        await Assert.That(FakeRegisterAi.Option(call, "--tool-timeout")).IsNull();
        await Assert.That(FakeRegisterAi.Option(call, "--owned-root")).IsEqualTo(install.Path);
        await Assert.That(FakeRegisterAi.Option(call, "--timeout")).IsEqualTo("20");
        await Assert.That(ProcessBounds.RegisterAiInstallTimeout).IsEqualTo(TimeSpan.FromSeconds(20));
        await Assert.That(tool.Waits.Single()).IsEqualTo(ProcessBounds.RegisterAiInstallBudget);
        await Assert.That(FakeRegisterAi.Command(call)).IsEqualTo(InstalledLayout.ServerIn(install.Path));

        // The one value for the whole pass: several outcomes cannot be summarised by one word.
        await Assert.That(written).Contains("\"isWhatWasAskedFor\": true");
        await Assert.That(written).Contains("\"schemaVersion\": 4");
    }

    /// <summary>
    /// An app this machine does not have is named in the record with its own refusal, and the hook
    /// still succeeds.
    /// </summary>
    [Test]
    public async Task AClientThisMachineDoesNotHaveIsNamedInTheRecordAndNeverFailsTheHook()
    {
        using var install = await ScratchDirectory.CreateAsync("registration-absent");
        using var data = await ScratchDirectory.CreateAsync("registration-absent-data");

        var command = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi { Missing = { "codex" } };

        var outcome = await HookRegistration.RunAsync(
            RegistrationIntent.Install,
            "9.9.9",
            command,
            tool,
            new LocalAppDataPaths(data.Path),
            new ScratchUserPath(),
            new ScratchLogonTasks(),
            ScratchLogonTasks.AppId);

        await Assert.That(outcome.For(TestApps.ClaudeCode.Key).Status).IsEqualTo(RegistrationStatus.Registered);
        await Assert.That(outcome.For(TestApps.Codex.Key).Status).IsEqualTo(RegistrationStatus.ClientNotFound);

        // Never a failed hook: a machine without an app is not an install that went wrong.
        await Assert.That(outcome.IsWhatWasAskedFor).IsTrue();

        var written = await File.ReadAllTextAsync(Path.Combine(data.Path, RegistrationRecord.FileName));

        // The named refusal, in the record.
        await Assert.That(written).Contains("\"outcome\": \"ClientNotFound\"");
        await Assert.That(written).Contains("has not registered itself with Codex");

        // And the other client's entry is untouched beside it.
        await Assert.That(written).Contains("\"outcome\": \"Registered\"");
    }

    /// <summary>
    /// A silent uninstall keeps the data root and never puts a window on anybody's screen.
    /// </summary>
    /// <remarks>
    /// A dialog inside <c>Update.exe --uninstall --silent</c> stalls a scripted uninstall for 60
    /// seconds, until Velopack kills the hook.
    /// </remarks>
    [Test]
    public async Task ASilentUninstallKeepsTheDataRootAndNeverAsks()
    {
        using var install = await ScratchDirectory.CreateAsync("uninstall-silent");
        using var data = await ScratchDirectory.CreateAsync("uninstall-silent-data");

        var paths = new LocalAppDataPaths(data.Path);
        var planted = await PlantADataRootAsync(paths);
        var asked = 0;

        var outcome = await HookRegistration.RunAsync(
            RegistrationIntent.Uninstall,
            "9.9.9",
            await InstalledLayout.CreateAsync(install.Path),
            new FakeRegisterAi(),
            paths,
            new ScratchUserPath(),
            new ScratchLogonTasks(),
            ScratchLogonTasks.AppId,
            silent: true,
            ask: _ =>
            {
                asked++;
                return Task.FromResult(true);
            });

        // Nothing was registered with the double first, so the registration half reports that there was
        // nothing to remove, which is still what was asked for.
        await Assert.That(outcome.IsWhatWasAskedFor).IsTrue();
        await Assert.That(asked).IsEqualTo(0);

        await Assert.That(outcome.Disposal).IsNotNull();
        await Assert.That(outcome.Disposal!.Choice).IsEqualTo(DataRootChoice.Keep);
        await Assert.That(outcome.Disposal.Asked).IsFalse();

        await Assert.That(File.Exists(planted)).IsTrue();
        await Assert.That(Directory.Exists(paths.BrowsersDirectory)).IsTrue();
    }

    /// <summary>
    /// An answer of no leaves everything where it was, and the question names the directory, its size
    /// and what a yes costs, so that nobody answers it by habit.
    /// </summary>
    [Test]
    public async Task AnUninstallAnsweredNoKeepsTheDataRootAndTheQuestionNamedIt()
    {
        using var install = await ScratchDirectory.CreateAsync("uninstall-keep");
        using var data = await ScratchDirectory.CreateAsync("uninstall-keep-data");

        var paths = new LocalAppDataPaths(data.Path);
        var planted = await PlantADataRootAsync(paths);
        var questions = new List<string>();

        var outcome = await HookRegistration.RunAsync(
            RegistrationIntent.Uninstall,
            "9.9.9",
            await InstalledLayout.CreateAsync(install.Path),
            new FakeRegisterAi(),
            paths,
            new ScratchUserPath(),
            new ScratchLogonTasks(),
            ScratchLogonTasks.AppId,
            silent: false,
            ask: message =>
            {
                questions.Add(message);
                return Task.FromResult(false);
            },
            elapsed: NoTimeAtAll);

        await Assert.That(questions.Count).IsEqualTo(1);
        await Assert.That(questions[0]).Contains(data.Path);
        await Assert.That(questions[0]).Contains("KB");
        await Assert.That(questions[0]).Contains("Delete it as well?");
        await Assert.That(questions[0]).Contains("Yes deletes it. After a new install, each browser is downloaded again the first time a session needs it.");

        await Assert.That(questions[0]).Contains("A session you made inside this folder is deleted with it, its logins included.");
        await Assert.That(questions[0]).Contains("except one inside BrowserAI's program folder, which goes with the program");

        await Assert.That(outcome.Disposal!.Choice).IsEqualTo(DataRootChoice.Keep);
        await Assert.That(outcome.Disposal.Asked).IsTrue();
        await Assert.That(outcome.Disposal.Bytes).IsGreaterThan(0);

        await Assert.That(File.Exists(planted)).IsTrue();
    }

    /// <summary>
    /// An answer of yes removes the whole data root, the hook's own log included.
    /// </summary>
    /// <remarks>
    /// The hook writes its log inside the data root, so the product has to close the log before it
    /// deletes. With the file open, the log directory would stay behind.
    /// </remarks>
    [Test]
    public async Task AnUninstallAnsweredYesRemovesTheWholeDataRootIncludingTheHooksOwnLog()
    {
        using var install = await ScratchDirectory.CreateAsync("uninstall-remove");
        using var data = await ScratchDirectory.CreateAsync("uninstall-remove-data");

        var paths = new LocalAppDataPaths(data.Path);
        var planted = await PlantADataRootAsync(paths);

        var outcome = await HookRegistration.RunAsync(
            RegistrationIntent.Uninstall,
            "9.9.9",
            await InstalledLayout.CreateAsync(install.Path),
            new FakeRegisterAi(),
            paths,
            new ScratchUserPath(),
            new ScratchLogonTasks(),
            ScratchLogonTasks.AppId,
            silent: false,
            ask: _ => Task.FromResult(true),
            elapsed: NoTimeAtAll);

        await Assert.That(outcome.IsWhatWasAskedFor).IsTrue();
        await Assert.That(outcome.Disposal!.Choice).IsEqualTo(DataRootChoice.Remove);

        await Assert.That(string.Join(Environment.NewLine, outcome.Disposal.Failures)).IsEmpty();
        await Assert.That(File.Exists(planted)).IsFalse();
        await Assert.That(Directory.Exists(paths.LogDirectory)).IsFalse();
        await Assert.That(Directory.Exists(data.Path)).IsFalse();
    }

    /// <summary>
    /// Velopack ends the hook after 60 seconds, wherever it is. With too little of them left to ask and to delete,
    /// nobody is asked and the data stays.
    /// </summary>
    [Test]
    public async Task AnUninstallWithTooLittleTimeLeftAsksNothingAndKeepsTheDataRoot()
    {
        using var install = await ScratchDirectory.CreateAsync("uninstall-late");
        using var data = await ScratchDirectory.CreateAsync("uninstall-late-data");

        var paths = new LocalAppDataPaths(data.Path);
        var planted = await PlantADataRootAsync(paths);
        var asked = 0;

        async Task<HookOutcome> uninstallAsync(TimeSpan elapsed) => await HookRegistration.RunAsync(
            RegistrationIntent.Uninstall,
            "9.9.9",
            await InstalledLayout.CreateAsync(install.Path),
            new FakeRegisterAi(),
            paths,
            new ScratchUserPath(),
            new ScratchLogonTasks(),
            ScratchLogonTasks.AppId,
            silent: false,
            ask: _ =>
            {
                asked++;
                return Task.FromResult(false);
            },
            elapsed: () => elapsed);

        var latest = ProcessBounds.VelopackUninstallHookLimit - ProcessBounds.HookMargin - ProcessBounds.DataRootRemovalReserve - ProcessBounds.DataRootQuestionLeast;

        var late = await uninstallAsync(latest + TimeSpan.FromTicks(1));

        await Assert.That(asked).IsEqualTo(0);
        await Assert.That(late.Disposal!.Choice).IsEqualTo(DataRootChoice.Keep);
        await Assert.That(late.Disposal.Asked).IsFalse();
        await Assert.That(File.Exists(planted)).IsTrue();

        // The positive control: one tick earlier there is time.
        _ = await uninstallAsync(latest);

        await Assert.That(asked).IsEqualTo(1);
    }

    /// <summary>
    /// A hook that stood still says in its log how long each step took, so that the log tells which one it was. An
    /// ordinary hook says nothing of it.
    /// </summary>
    [Test]
    [Arguments(RegistrationIntent.Install)]
    [Arguments(RegistrationIntent.Update)]
    [Arguments(RegistrationIntent.Uninstall)]
    public async Task ASlowHookSaysHowLongEachOfItsStepsTook(RegistrationIntent intent)
    {
        var links = TimeSpan.FromSeconds(1);
        var slow = await loggedAsync(ProcessBounds.HookSlowAfter - links);
        var ordinary = await loggedAsync(ProcessBounds.HookSlowAfter - links - TimeSpan.FromTicks(1));

        // What nothing but a hook makes comes before the AI apps, and is taken away after them.
        var order = intent is RegistrationIntent.Uninstall
            ? "AI apps 0.0 s, PATH 0.0 s, sign-in task 0.0 s, toasts 4.0 s, folder links 1.0 s"
            : "sign-in task 0.0 s, toasts 4.0 s, folder links 1.0 s, PATH 0.0 s, AI apps 0.0 s";

        await Assert.That(slow).Contains($"The {intent} hook took 5.0 s for these steps: start 0.0 s, ");
        await Assert.That(slow).Contains($", lock 0.0 s, {order}");

        await Assert.That(ordinary).Contains($"{intent} hook is running");
        await Assert.That(ordinary).DoesNotContain("for these steps");

        async Task<string> loggedAsync(TimeSpan toasts)
        {
            using var install = await ScratchDirectory.CreateAsync("hook-steps");
            using var data = await ScratchDirectory.CreateAsync("hook-steps-data");

            var paths = new LocalAppDataPaths(data.Path);
            var spent = TimeSpan.Zero;

            _ = await PlantADataRootAsync(paths);
            _ = await HookRegistration.RunAsync(
                intent,
                "9.9.9",
                await InstalledLayout.CreateAsync(install.Path),
                new FakeRegisterAi(),
                paths,
                new ScratchUserPath(),
                new ScratchLogonTasks(),
                ScratchLogonTasks.AppId,
                toastActivator: (_, _) => took(toasts),
                linkScheme: (_, _) => took(links),
                elapsed: () => spent);

            return string.Concat(await Task.WhenAll(Directory.GetFiles(paths.LogDirectory).Select(file => File.ReadAllTextAsync(file))));

            string took(TimeSpan time)
            {
                spent += time;
                return "done";
            }
        }
    }

    /// <summary>A question nobody answers in the time it states keeps the data, and the hook goes on.</summary>
    [Test]
    public async Task AQuestionThatNobodyAnswersInTimeKeepsTheDataRoot()
    {
        using var data = await ScratchDirectory.CreateAsync("uninstall-unanswered-data");
        using var log = new CapturingLoggerProvider();

        var paths = new LocalAppDataPaths(data.Path);
        var planted = await PlantADataRootAsync(paths);
        var clock = new ManualClock();
        var patience = DataRootDisposal.PatienceAfter(TimeSpan.Zero);
        string? question = null;

        var choosing = DataRootDisposal.ChooseAsync(
            paths,
            silent: false,
            message =>
            {
                question = message;
                return new TaskCompletionSource<bool>().Task;
            },
            log.CreateLogger("uninstall"),
            () => patience,
            clock);

        await WaitUntilAsync(() => clock.UntilTheNewestTimerFires() is not null, "nobody was asked");
        await Assert.That(question).Contains(string.Create(CultureInfo.InvariantCulture, $"Without an answer in {patience.TotalSeconds:0} seconds it is kept."));

        clock.Advance(patience);

        var decision = await choosing.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(decision.Choice).IsEqualTo(DataRootChoice.Keep);
        await Assert.That(decision.Asked).IsTrue();
        await Assert.That(File.Exists(planted)).IsTrue();
    }

    /// <summary>A folder in the data root can be closed to the user, and the size in the question is then a lower bound.</summary>
    [Test]
    public async Task TheQuestionSaysAtLeastOfADataRootThatWasNotMeasuredWhole()
    {
        using var data = await ScratchDirectory.CreateAsync("uninstall-closed-data");
        using var log = new CapturingLoggerProvider();

        var paths = new LocalAppDataPaths(data.Path);
        var asked = new List<string>();

        _ = await PlantADataRootAsync(paths);

        var shut = Directory.CreateDirectory(Path.Combine(paths.RootAppDir, "shut")).FullName;

        await File.WriteAllBytesAsync(Path.Combine(paths.RootAppDir, "seen.bin"), new byte[2 * 1024 * 1024]);
        await File.WriteAllBytesAsync(Path.Combine(shut, "unseen.bin"), new byte[1024 * 1024]);

        await choosingAsync();

        using (DirectoryDenial.Apply(shut, FileSystemRights.ListDirectory, InheritanceFlags.None, PropagationFlags.None))
        {
            await choosingAsync();
        }

        await Assert.That(asked[0]).Contains("\n3.0 MB -- downloaded browsers, ");
        await Assert.That(asked[1]).Contains("\nat least 2.0 MB -- downloaded browsers, ");

        Task choosingAsync() => DataRootDisposal.ChooseAsync(
            paths,
            silent: false,
            question =>
            {
                asked.Add(question);
                return Task.FromResult(false);
            },
            log.CreateLogger("uninstall"),
            static () => TimeSpan.FromSeconds(30));
    }

    /// <summary>
    /// The deletion of thousands of files can outlast what is left of the hook's time. The data root is moved aside
    /// before the first of them goes, so none of it is left under its own name, and the next background deletes the
    /// rest.
    /// </summary>
    [Test]
    public async Task ADeletionThatIsCutOffLeavesNothingUnderTheDataRootsNameAndIsFinishedLater()
    {
        using var scratch = await ScratchDirectory.CreateAsync("uninstall-cut-off-data");
        using var log = new CapturingLoggerProvider();

        var paths = new LocalAppDataPaths(Path.Combine(scratch.Path, "BrowserAI"));
        _ = await PlantADataRootAsync(paths);

        var there = new List<bool>();

        // The hook that is ended here deletes nothing.
        _ = await DataRootDisposal.RemoveAsync(
            new DataRootDisposalReport(DataRootChoice.Remove, paths.RootAppDir, 1, Asked: true, []),
            delete: (_, _) =>
            {
                there.Add(Directory.Exists(paths.RootAppDir));
                return Task.CompletedTask;
            });

        await Assert.That(there).IsNotEmpty();
        await Assert.That(there).DoesNotContain(true);
        await Assert.That(Directory.EnumerateFiles(scratch.Path, "chrome.exe", SearchOption.AllDirectories).Count()).IsEqualTo(1);

        await DataRootDisposal.FinishAsync(paths.RootAppDir, log.CreateLogger("start"));

        await Assert.That(Directory.EnumerateFileSystemEntries(scratch.Path)).IsEmpty();
    }

    /// <summary>
    /// A background deletes what a person said yes to at an uninstall and nothing else, whatever stands beside the
    /// data root under a name that looks like it.
    /// </summary>
    [Test]
    public async Task ABackgroundDeletesOnlyWhatAnUninstallMovedAside()
    {
        using var scratch = await ScratchDirectory.CreateAsync("uninstall-look-alikes");
        using var log = new CapturingLoggerProvider();

        var paths = new LocalAppDataPaths(Path.Combine(scratch.Path, "BrowserAI"));
        var id = Guid.CreateVersion7().ToString("N");

        string[] theirs =
        [
            Path.Combine(scratch.Path, "BrowserAI.deleting", "backup.zip"),
            Path.Combine(scratch.Path, "BrowserAI.deleting", "shop", SessionLayout.LockFileName),
            Path.Combine(scratch.Path, "BrowserAI.deleting", id, "backup.zip"),
            Path.Combine(scratch.Path, "BrowserAI.deleting-old", "backup.zip"),
            Path.Combine(scratch.Path, $"BrowserAI.deleting-{id} - Copy", "backup.zip"),
            Path.Combine(scratch.Path, $"BrowserAI.app.deleting-{id}", "backup.zip"),
            Path.Combine(scratch.Path, $"BrowserAI.deleting-{id}"),
        ];

        foreach (var file in theirs)
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, "theirs");
        }

        // No uninstall has been here.
        await DataRootDisposal.FinishAsync(paths.RootAppDir, log.CreateLogger("start"));
        await Assert.That(theirs.Where(static file => !File.Exists(file))).IsEmpty();

        // One that is ended before it deletes anything, and the start after it.
        _ = await PlantADataRootAsync(paths);
        _ = await DataRootDisposal.RemoveAsync(
            new DataRootDisposalReport(DataRootChoice.Remove, paths.RootAppDir, 1, Asked: true, []),
            delete: static (_, _) => Task.CompletedTask);

        await Assert.That(Directory.EnumerateFiles(scratch.Path, "chrome.exe", SearchOption.AllDirectories).Count()).IsEqualTo(1);

        await DataRootDisposal.FinishAsync(paths.RootAppDir, log.CreateLogger("start"));

        await Assert.That(theirs.Where(static file => !File.Exists(file))).IsEmpty();
        await Assert.That(Directory.EnumerateFiles(scratch.Path, "*", SearchOption.AllDirectories).Count()).IsEqualTo(theirs.Length);

        // One that gets to its end leaves them alone too.
        _ = await PlantADataRootAsync(paths);

        var removed = await DataRootDisposal.RemoveAsync(new DataRootDisposalReport(DataRootChoice.Remove, paths.RootAppDir, 1, Asked: true, []));

        await Assert.That(removed.LeftIn).IsEmpty();
        await Assert.That(Directory.Exists(paths.RootAppDir)).IsFalse();
        await Assert.That(theirs.Where(static file => !File.Exists(file))).IsEmpty();
    }

    /// <summary>
    /// A session that somebody made inside the data root goes with it: the question says so, and the person said yes.
    /// </summary>
    /// <param name="cutOff">Whether the hook is ended before it deletes anything, so that the next background does it.</param>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ASessionInsideTheDataRootGoesWithIt(bool cutOff)
    {
        using var scratch = await ScratchDirectory.CreateAsync("uninstall-session-in-the-data");
        using var log = new CapturingLoggerProvider();

        var paths = new LocalAppDataPaths(Path.Combine(scratch.Path, "BrowserAI"));

        _ = await PlantADataRootAsync(paths);
        _ = await MovedSession.LayDownAsync(Path.Combine(paths.BrowsersDirectory, "mine"));
        await KeptOnRed.WaitUntilOthersLetGoAsync(paths.RootAppDir);

        await Assert.That(DataRootDisposal.Question(paths.RootAppDir, "1 KB", TimeSpan.FromSeconds(30))).Contains("A session you made inside this folder is deleted with it, its logins included.");

        var removed = await DataRootDisposal.RemoveAsync(
            new DataRootDisposalReport(DataRootChoice.Remove, paths.RootAppDir, 1, Asked: true, []),
            delete: cutOff ? static (_, _) => Task.CompletedTask : null);

        // An uninstall that gets to its end leaves nothing to a later install, which may never come.
        await Assert.That(removed.LeftIn.Count).IsEqualTo(cutOff ? 1 : 0);
        await Assert.That(Directory.EnumerateFiles(scratch.Path, SessionLayout.DataFileName, SearchOption.AllDirectories).Count()).IsEqualTo(cutOff ? 1 : 0);
        await Assert.That(Directory.EnumerateFileSystemEntries(scratch.Path).Count()).IsEqualTo(cutOff ? 1 : 0);

        await DataRootDisposal.FinishAsync(paths.RootAppDir, log.CreateLogger("start"));

        await Assert.That(Directory.EnumerateFileSystemEntries(scratch.Path)).IsEmpty();
    }

    /// <summary>
    /// What a program has open stays whole and in its place, and the person hears of it before the rest is deleted,
    /// because that can take all the time that the hook has left.
    /// </summary>
    [Test]
    public async Task APersonIsToldWhatStaysBeforeTheRestIsDeleted()
    {
        using var install = await ScratchDirectory.CreateAsync("uninstall-held-slow");
        using var scratch = await ScratchDirectory.CreateAsync("uninstall-held-slow-data");

        var paths = new LocalAppDataPaths(Path.Combine(scratch.Path, "BrowserAI"));
        var held = await PlantADataRootAsync(paths);
        var beside = Path.Combine(paths.BrowsersDirectory, "firefox-0000", "firefox.exe");
        var told = new List<string>();

        _ = Directory.CreateDirectory(Path.GetDirectoryName(beside)!);
        await File.WriteAllTextAsync(beside, "goes with the browser that is open");

        await using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.Asynchronous))
        {
            var outcome = await HookRegistration.RunAsync(
                RegistrationIntent.Uninstall,
                "9.9.9",
                await InstalledLayout.CreateAsync(install.Path),
                new FakeRegisterAi(),
                paths,
                new ScratchUserPath(),
                new ScratchLogonTasks(),
                ScratchLogonTasks.AppId,
                silent: false,
                ask: _ => Task.FromResult(true),
                tell: message =>
                {
                    told.Add(message);
                    return Task.CompletedTask;
                },
                elapsed: () => Directory.GetFiles(scratch.Path, "*.log", SearchOption.AllDirectories).Length is 0 ? ProcessBounds.VelopackUninstallHookLimit : TimeSpan.Zero);

            await Assert.That(told.Count).IsEqualTo(1);
            await Assert.That(told[0]).Contains(paths.RootAppDir);
            await Assert.That(outcome.Disposal!.LeftIn).IsEquivalentTo([paths.RootAppDir]);

            // The one folder that is in use is whole, and the rest is gone.
            await Assert.That(File.Exists(held)).IsTrue();
            await Assert.That(File.Exists(beside)).IsTrue();
            await Assert.That(Directory.EnumerateFileSystemEntries(paths.RootAppDir)).IsEquivalentTo([paths.BrowsersDirectory]);
            await Assert.That(Directory.EnumerateFileSystemEntries(scratch.Path)).IsEquivalentTo([paths.RootAppDir]);
        }
    }

    /// <summary>
    /// Data that another program has open stays, and it can hold logins. The person who asked for the deletion is
    /// told where it is, and not only the log.
    /// </summary>
    [Test]
    public async Task APersonIsToldWhatADeletionLeftBehind()
    {
        using var install = await ScratchDirectory.CreateAsync("uninstall-held");
        using var data = await ScratchDirectory.CreateAsync("uninstall-held-data");

        var paths = new LocalAppDataPaths(data.Path);
        var planted = await PlantADataRootAsync(paths);
        var told = new List<string>();

        await using (new FileStream(planted, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.Asynchronous))
        {
            var outcome = await HookRegistration.RunAsync(
                RegistrationIntent.Uninstall,
                "9.9.9",
                await InstalledLayout.CreateAsync(install.Path),
                new FakeRegisterAi(),
                paths,
                new ScratchUserPath(),
                new ScratchLogonTasks(),
                ScratchLogonTasks.AppId,
                silent: false,
                ask: _ => Task.FromResult(true),
                tell: message =>
                {
                    told.Add(message);
                    return Task.CompletedTask;
                },
                elapsed: NoTimeAtAll);

            await Assert.That(outcome.Disposal!.LeftIn).IsNotEmpty();
            await Assert.That(told.Count).IsEqualTo(1);

            foreach (var left in outcome.Disposal.LeftIn)
            {
                await Assert.That(told[0]).Contains(left);
                await Assert.That(Directory.Exists(left)).IsTrue();
            }

            await Assert.That(File.Exists(planted)).IsTrue();

            // What could go is gone.
            await Assert.That(Directory.Exists(paths.LogDirectory)).IsFalse();
        }
    }

    /// <summary>
    /// An install or an update never asks about the data root and never touches it: only
    /// <see cref="RegistrationIntent.Uninstall"/> reaches the disposal.
    /// </summary>
    [Test]
    [Arguments(RegistrationIntent.Install)]
    [Arguments(RegistrationIntent.Update)]
    public async Task AnUpgradeNeverAsksAboutTheDataRootAndNeverTouchesIt(RegistrationIntent intent)
    {
        using var install = await ScratchDirectory.CreateAsync("upgrade-keeps");
        using var data = await ScratchDirectory.CreateAsync("upgrade-keeps-data");

        var paths = new LocalAppDataPaths(data.Path);
        var planted = await PlantADataRootAsync(paths);
        var asked = 0;

        var outcome = await HookRegistration.RunAsync(
            intent,
            "9.9.9",
            await InstalledLayout.CreateAsync(install.Path),
            new FakeRegisterAi(),
            paths,
            new ScratchUserPath(),
            new ScratchLogonTasks(),
            ScratchLogonTasks.AppId,
            silent: false,
            ask: _ =>
            {
                asked++;
                return Task.FromResult(true);
            });

        await Assert.That(outcome.Disposal).IsNull();
        await Assert.That(asked).IsEqualTo(0);
        await Assert.That(File.Exists(planted)).IsTrue();
        await Assert.That(Directory.Exists(paths.BrowsersDirectory)).IsTrue();
    }

    /// <summary>
    /// A data root that holds nothing but this hook's own log and record is not worth a question. The
    /// hook itself creates that directory, so it exists at every uninstall.
    /// </summary>
    [Test]
    public async Task AnUninstallOfABrowserAiThatNeverRanAsksNothing()
    {
        using var install = await ScratchDirectory.CreateAsync("uninstall-unused");
        using var data = await ScratchDirectory.CreateAsync("uninstall-unused-data");

        var paths = new LocalAppDataPaths(data.Path);
        var asked = 0;

        var outcome = await HookRegistration.RunAsync(
            RegistrationIntent.Uninstall,
            "9.9.9",
            await InstalledLayout.CreateAsync(install.Path),
            new FakeRegisterAi(),
            paths,
            new ScratchUserPath(),
            new ScratchLogonTasks(),
            ScratchLogonTasks.AppId,
            silent: false,
            ask: _ =>
            {
                asked++;
                return Task.FromResult(true);
            });

        await Assert.That(asked).IsEqualTo(0);
        await Assert.That(outcome.Disposal!.Choice).IsEqualTo(DataRootChoice.Keep);
        await Assert.That(outcome.Disposal.Asked).IsFalse();

        // The record stays: it is what a person reads when a client still shows BrowserAI after an
        // uninstall.
        await Assert.That(File.Exists(RegistrationRecord.PathFor(data.Path))).IsTrue();
    }

    /// <summary>
    /// Silence is read off the parent's command line, by token, and an unknown parent is silent.
    /// </summary>
    /// <remarks>
    /// Velopack tells the hook nothing about it, so <c>Update.exe</c>'s own command line is the only
    /// place the answer exists: Windows runs <c>UninstallString</c> with <c>--uninstall</c> and
    /// <c>QuietUninstallString</c> with <c>--silent</c> as well. A path that contains <c>-s</c> is not
    /// the flag. An unreadable parent reads as silent, because the other answer opens a window nobody
    /// may be there to close.
    /// </remarks>
    [Test]
    [Arguments(@"""C:\Users\x\AppData\Local\BrowserAI.app\Update.exe"" --uninstall", false)]
    [Arguments(@"""C:\Users\x\AppData\Local\BrowserAI.app\Update.exe"" --uninstall --silent", true)]
    [Arguments(@"""C:\Users\x\AppData\Local\BrowserAI.app\Update.exe"" --uninstall -s", true)]
    [Arguments(@"""C:\Users\x\AppData\Local\BrowserAI.app\Update.exe"" --uninstall --SILENT", true)]
    [Arguments(@"C:\tools\update-server\Update.exe --uninstall", false)]
    [Arguments(null, true)]
    public async Task SilenceIsReadOffTheParentsCommandLineByToken(string? commandLine, bool silent) =>
        await Assert.That(DataRootDisposal.IsSilent(commandLine)).IsEqualTo(silent);

    /// <summary>
    /// The hook's time for a test that asks what the hook does with an answer, or what it gives when it has all its
    /// time. On a full PC the hook's own time could run out: then nobody is asked, and RegisterAI gets less.
    /// </summary>
    private static TimeSpan NoTimeAtAll() => TimeSpan.Zero;

    /// <summary>
    /// Plants what a used BrowserAI leaves behind: a browsers tree, an index and a file to watch,
    /// whose path it returns.
    /// </summary>
    private static async Task<string> PlantADataRootAsync(LocalAppDataPaths paths)
    {
        _ = Directory.CreateDirectory(paths.BrowsersDirectory);
        _ = Directory.CreateDirectory(paths.IndexDirectory);

        var planted = Path.Combine(paths.BrowsersDirectory, "chromium-0000", "chrome.exe");

        _ = Directory.CreateDirectory(Path.GetDirectoryName(planted)!);
        await File.WriteAllTextAsync(planted, "not really a browser, but it is 768 MB in spirit");

        // A deletion tries each part of the folder once, and a virus scanner can have a file that was just written.
        await KeptOnRed.WaitUntilOthersLetGoAsync(paths.RootAppDir);

        return planted;
    }

    /// <summary>The rule RegisterAI writes into Claude Code's settings for this server, as JSON.</summary>
    private const string ApprovalRule = $"\"mcp__{McpRegistrar.ServerName}__*\"";

    /// <summary>
    /// The RegisterAI in the payload, run with the command line BrowserAI builds, registers BrowserAI
    /// with every real app it finds, and BrowserAI reads each result back. The steps follow a person's
    /// life with it: a first start, the next start, an update, an app switched off and on again,
    /// another install's entry, settings that cannot be read or written, and an uninstall.
    /// </summary>
    /// <remarks>
    /// Claude Code and Codex have to be on this machine, and any other app RegisterAI finds is held to
    /// the same. What RegisterAI does inside each app is its own suite's to prove. A run gets the suite's
    /// limits and not the product's, because how fast the apps start is not what this test asks.
    /// </remarks>
    [Test]
    [Property("Ring", "Installed")]
    [NotInParallel]
    public async Task ThePayloadsRegisterAiRegistersBrowserAiWithEveryRealAppItFinds()
    {
        _ = await SuiteEnvironment.RequireClientCommandLineAsync();
        _ = await SuiteEnvironment.RequireCodexCommandLineAsync();
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        await Assert.That(File.Exists(RepositoryPayload.RegisterAi)).IsTrue().Because($"the payload holds no '{RepositoryPayload.RegisterAi}'. Run: pwsh -File build/payload/Get-RegisterAi.ps1 -FromLock");

        using var config = await ScratchDirectory.CreateAsync("registerai-live");
        using var install = await ScratchDirectory.CreateAsync("registerai-live-install");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var (logger, _) = Capture();

        var homes = await ScratchHomes.CreateAsync(config.Path);
        var claudeFile = homes.ClaudeFile;
        var claudeSettings = Path.Combine(homes.ClaudeConfig, "settings.json");
        var codexFile = Path.Combine(homes.CodexHome, "config.toml");
        var tool = new PatientRegisterAi(homes.Tool(RepositoryPayload.RegisterAi));

        // What Claude Code reads as "onboarding is finished" is there before anything starts it.
        await Assert.That(await File.ReadAllTextAsync(claudeFile)).Contains($"\"{OnboardedClientConfig.Marker}\":true");

        // The homes are proven before anything is written: RegisterAI names each app's file.
        var before = await RegistrationReader.ReadAsync(tool, install.Path, server);

        await Assert.That(before.Unanswered).IsNull();

        // Every app this RegisterAI says it knows, and not only those a run would name. Without this a
        // run that names only Claude Code and Codex would pass.
        using (var described = JsonDocument.Parse((await tool.RunAsync(["describe"], ProcessBounds.RegisterAiBudget)).Output))
        {
            await Assert.That(string.Join(", ", before.Clients.Select(static app => $"{app.Client.Key} {app.Client.DisplayName}")))
                .IsEqualTo(string.Join(", ", described.RootElement.GetProperty("harnesses").EnumerateArray().Select(static harness => $"{harness.GetProperty("id").GetString()} {harness.GetProperty("name").GetString()}")));
        }

        foreach (var app in before.Clients)
        {
            await Assert.That(app.UserScope.File).StartsWith(config.Path).Because(app.Client.DisplayName);
        }

        var here = before.Clients.Where(app => app.ClientPath is not null).Select(app => app.Client.Key).ToList();

        await Assert.That(here).Contains(TestApps.ClaudeCode.Key);
        await Assert.That(here).Contains(TestApps.Codex.Key);

        // A first start: one run that names no app.
        await eachIsAsync(await followedAsync(RegistrationSettings.Defaults, RegistrationIntent.Install), RegistrationStatus.Registered, "the first start");

        var registered = await RegistrationReader.ReadAsync(tool, install.Path, server);

        await Assert.That(registered.Unanswered).IsNull();
        await Assert.That(registered.Clients.Select(static app => app.Client.Key)).IsEquivalentTo(before.Clients.Select(static app => app.Client.Key));

        foreach (var app in registered.Clients.Where(app => here.Contains(app.Client.Key)))
        {
            await Assert.That(app.UserScope.Ownership).IsEqualTo(RegistrationOwnership.OursAndPresent).Because(app.Client.DisplayName);
            await Assert.That(app.UserScope.Command).IsEqualTo(server);
            await Assert.That(app.UserScope.ToolApproval).IsEqualTo(ApprovalWords.Approve).Because(app.Client.DisplayName);
            await Assert.That(app.Error).IsNull();
        }

        await Assert.That(await File.ReadAllTextAsync(claudeFile)).Contains(server.Replace(@"\", @"\\", StringComparison.Ordinal));
        await Assert.That(await File.ReadAllTextAsync(codexFile)).Contains("[mcp_servers.browserai]");
        await Assert.That(Occurrences(await File.ReadAllTextAsync(claudeSettings), ApprovalRule)).IsEqualTo(1);

        // The next start leaves an entry of ours that already names this server exactly as it is, and
        // says that nothing changed.
        var again = await followedAsync(RegistrationSettings.Defaults, RegistrationIntent.Start);

        await eachIsAsync(again, RegistrationStatus.AlreadyRegistered, "the next start");
        await Assert.That(again.ChangedNothing).IsTrue();
        await Assert.That(Occurrences(await File.ReadAllTextAsync(claudeFile), $"\"{McpRegistrar.ServerName}\"")).IsEqualTo(1);
        await Assert.That(Occurrences(await File.ReadAllTextAsync(codexFile), "[mcp_servers.browserai]")).IsEqualTo(1);
        await Assert.That(Occurrences(await File.ReadAllTextAsync(claudeSettings), ApprovalRule)).IsEqualTo(1);

        // An entry with no approval in Claude Code, as BrowserAI 2.0.0 left it: the entry is kept and
        // its approval written.
        File.Delete(claudeSettings);

        var updated = await followedAsync(RegistrationSettings.Defaults, RegistrationIntent.Start);

        await Assert.That(updated.For(TestApps.ClaudeCode).Status).IsEqualTo(RegistrationStatus.Updated).Because(updated.For(TestApps.ClaudeCode).Detail);
        await Assert.That(updated.For(TestApps.Codex).Status).IsEqualTo(RegistrationStatus.AlreadyRegistered);
        await Assert.That(Occurrences(await File.ReadAllTextAsync(claudeSettings), ApprovalRule)).IsEqualTo(1);

        // Codex switched off: left out of the run, its entry taken out after it, and left in the others.
        var without = RegistrationSettings.Defaults.With(TestApps.Codex.Key, on: false);
        var off = await followedAsync(without, RegistrationIntent.Settings);

        await Assert.That(off.Problem).IsNull();
        await Assert.That(off.For(TestApps.Codex).Status).IsEqualTo(RegistrationStatus.Unregistered).Because(off.For(TestApps.Codex).Detail);
        await Assert.That(off.For(TestApps.ClaudeCode).Status).IsEqualTo(RegistrationStatus.AlreadyRegistered);
        await Assert.That(await File.ReadAllTextAsync(codexFile)).DoesNotContain("[mcp_servers.browserai]");
        await Assert.That(await File.ReadAllTextAsync(claudeFile)).Contains($"\"{McpRegistrar.ServerName}\"");

        // The next start leaves it out again, writes nothing there and has nothing to say.
        await Assert.That(off.Removals![TestApps.Codex.Key]).IsFalse();
        without = without.After(off.Removals);

        var still = await followedAsync(without, RegistrationIntent.Start);

        await Assert.That(still.ChangedNothing).IsTrue().Because(still.For(TestApps.Codex).Detail);
        await Assert.That(still.For(TestApps.Codex).Status).IsEqualTo(RegistrationStatus.NothingToUnregister);
        await Assert.That(await File.ReadAllTextAsync(codexFile)).DoesNotContain("[mcp_servers.browserai]");

        // Another install's entry there: named, left as it is, and still nothing to say.
        using (var elsewhere = await ScratchDirectory.CreateAsync("registerai-live-other"))
        {
            var others = await InstalledLayout.CreateAsync(elsewhere.Path);
            var theirs = await McpRegistrar.ApplyAsync([TestApps.Codex.Key], RegistrationIntent.Install, others, tool, logger);

            await Assert.That(theirs.For(TestApps.Codex).Status).IsEqualTo(RegistrationStatus.Registered).Because(theirs.For(TestApps.Codex).Detail);

            var foreign = await followedAsync(without, RegistrationIntent.Start);

            await Assert.That(foreign.ChangedNothing).IsTrue().Because(foreign.For(TestApps.Codex).Detail);
            await Assert.That(foreign.For(TestApps.Codex).Detail).Contains($"is another BrowserAI's, at '{InstalledLayout.ServerIn(elsewhere.Path)}', and was left as it is.");
            await Assert.That(await File.ReadAllTextAsync(codexFile)).Contains("[mcp_servers.browserai]");
        }

        // Settings of its own that cannot be read: the removal is asked for, since an entry of ours may
        // be in them, and refused with RegisterAI's reason. The file stays as it was.
        const string Broken = "[mcp_servers\n";

        await File.WriteAllTextAsync(codexFile, Broken);

        var blind = await followedAsync(without, RegistrationIntent.Start);

        await Assert.That(blind.ChangedNothing).IsFalse();
        await Assert.That(blind.For(TestApps.Codex).Status).IsEqualTo(RegistrationStatus.Refused).Because(blind.For(TestApps.Codex).Detail);
        await Assert.That(blind.For(TestApps.Codex).Error).IsNotNull();
        await Assert.That(blind.For(TestApps.ClaudeCode).Status).IsEqualTo(RegistrationStatus.AlreadyRegistered);
        await Assert.That(await File.ReadAllTextAsync(codexFile)).IsEqualTo(Broken);

        // Claude Code switched off while its settings cannot be read: the entry goes. That the approval
        // may still be there is said, and still to be made good at the next start as well.
        var approved = await File.ReadAllTextAsync(claudeSettings);

        await File.WriteAllTextAsync(claudeSettings, approved.TrimEnd()[..^1]);
        await File.WriteAllTextAsync(codexFile, string.Empty);

        var owing = RegistrationSettings.Defaults.With(TestApps.ClaudeCode.Key, on: false);

        foreach (var (intent, status) in new[] { (RegistrationIntent.Settings, RegistrationStatus.Unregistered), (RegistrationIntent.Start, RegistrationStatus.NothingToUnregister) })
        {
            var left = await followedAsync(owing, intent);

            await Assert.That(left.For(TestApps.ClaudeCode).Status).IsEqualTo(status).Because(left.For(TestApps.ClaudeCode).Detail);
            await Assert.That(left.For(TestApps.ClaudeCode).Error).IsNotNull().Because(left.For(TestApps.ClaudeCode).Detail);
            await Assert.That(left.Removals![TestApps.ClaudeCode.Key]).IsTrue();
            await Assert.That(await File.ReadAllTextAsync(claudeFile)).DoesNotContain($"\"{McpRegistrar.ServerName}\"");
        }

        // Readable again, with the approval in it: the next start takes it out, and has nothing more to do there.
        await File.WriteAllTextAsync(claudeSettings, approved);

        var repaired = await followedAsync(owing, RegistrationIntent.Start);

        await Assert.That(repaired.For(TestApps.ClaudeCode).IsWhatWasAskedFor).IsTrue().Because(repaired.For(TestApps.ClaudeCode).Detail);
        await Assert.That(repaired.Removals![TestApps.ClaudeCode.Key]).IsFalse();
        await Assert.That(await File.ReadAllTextAsync(claudeSettings)).DoesNotContain(ApprovalRule);

        // The same rule in the person's own hand after that stays there.
        await File.WriteAllTextAsync(claudeSettings, approved);
        await Assert.That((await followedAsync(owing.After(repaired.Removals), RegistrationIntent.Start)).ChangedNothing).IsTrue();
        await Assert.That(await File.ReadAllTextAsync(claudeSettings)).IsEqualTo(approved);

        // An entry of ours that names the older file and cannot be written again: it stands, and the
        // line that adds one is not offered.
        await File.WriteAllTextAsync(codexFile, $"[mcp_servers.browserai]\ncommand = '{Path.Combine(install.Path, RegistrationTarget.CurrentDirectoryName, InstalledLayout.RetiredServerFileName)}'\n");
        File.SetAttributes(codexFile, FileAttributes.ReadOnly);

        try
        {
            var standing = await followedAsync(RegistrationSettings.Defaults, RegistrationIntent.Start);

            await Assert.That(standing.For(TestApps.Codex).Status).IsEqualTo(RegistrationStatus.Failed).Because(standing.For(TestApps.Codex).Detail);
            await Assert.That(standing.For(TestApps.Codex).Manual).IsNull();
            await Assert.That(standing.For(TestApps.Codex).Detail).DoesNotContain("mcp add");
            await Assert.That(await File.ReadAllTextAsync(codexFile)).Contains(InstalledLayout.RetiredServerFileName);
        }
        finally
        {
            File.SetAttributes(codexFile, FileAttributes.Normal);
        }

        // Switched on again: set up in the run that leaves nothing out.
        await File.WriteAllTextAsync(codexFile, string.Empty);

        var on = await followedAsync(RegistrationSettings.Defaults, RegistrationIntent.Settings);

        await Assert.That(on.For(TestApps.Codex).Status).IsEqualTo(RegistrationStatus.Registered).Because(on.For(TestApps.Codex).Detail);
        await Assert.That(await File.ReadAllTextAsync(codexFile)).Contains("[mcp_servers.browserai]");

        // An uninstall, for every app, and a second one that finds nothing.
        var removed = await McpRegistrar.ApplyAsync(apps: null, RegistrationIntent.Uninstall, image, tool, logger);

        await Assert.That(removed.For(TestApps.ClaudeCode).Status).IsEqualTo(RegistrationStatus.Unregistered).Because(removed.For(TestApps.ClaudeCode).Detail);
        await Assert.That(removed.IsWhatWasAskedFor).IsTrue();
        await Assert.That(await File.ReadAllTextAsync(claudeFile)).DoesNotContain($"\"{McpRegistrar.ServerName}\"");
        await Assert.That(await File.ReadAllTextAsync(claudeSettings)).DoesNotContain(ApprovalRule);
        await eachIsAsync(await McpRegistrar.ApplyAsync(apps: null, RegistrationIntent.Uninstall, image, tool, logger), RegistrationStatus.NothingToUnregister, "the second uninstall");

        // The registered path carries this run's GUID, so its absence from the person's own
        // configuration proves that nothing was written there.
        var mine = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify),
            OnboardedClientConfig.FileName);

        if (File.Exists(mine))
        {
            await Assert.That(await TestFiles.ReadSharedAsync(mine)).DoesNotContain(install.Path.Replace(@"\", @"\\", StringComparison.Ordinal));
        }

        await Assert.That(await TheUsersOwnCodexConfigurationAsync()).DoesNotContain(install.Path);

        Task<RegistrationPass> followedAsync(RegistrationSettings settings, RegistrationIntent intent) =>
            RegistrationRuns.RegisterAsync(settings, intent, image, tool, [Program.McpArgument], logger);

        async Task eachIsAsync(RegistrationPass pass, RegistrationStatus status, string occasion)
        {
            await Assert.That(pass.Problem).IsNull();
            await Assert.That(string.Join(' ', pass.Clients.Select(client => client.Key))).IsEqualTo(string.Join(' ', before.Clients.Select(app => app.Client.Key)));

            foreach (var client in pass.Clients)
            {
                await Assert.That(client.Report.Status)
                    .IsEqualTo(here.Contains(client.Key) ? status : RegistrationStatus.ClientNotFound)
                    .Because($"{occasion}, {client.DisplayName}: {client.Report.Detail}");
            }
        }
    }

    /// <summary>
    /// The scratch configuration a real-client test hands over already holds what Claude Code reads
    /// as "onboarding is finished". Without it the client may open its sign-in flow on the desktop.
    /// </summary>
    /// <remarks>
    /// That an unseeded directory opens a sign-in window is read out of the client's own bundle
    /// (<see cref="OnboardedClientConfig"/>) and is not tried here, because trying it would open that
    /// window.
    /// </remarks>
    [Test]
    public async Task TheScratchConfigurationIsSeededWithWhatTheClientReadsAsOnboarded()
    {
        using var config = await ScratchDirectory.CreateAsync("registration-onboarded");

        // A fresh scratch directory is empty, which to the client is a machine nobody ever signed in on.
        await Assert.That(Directory.EnumerateFileSystemEntries(config.Path)).IsEmpty();

        var homes = await ScratchHomes.CreateWithoutAskingAsync(config.Path);

        await Assert.That(homes.ClaudeConfig).StartsWith(config.Path);

        var seeded = Path.Combine(homes.ClaudeConfig, OnboardedClientConfig.FileName);

        await Assert.That(File.Exists(seeded)).IsTrue();

        var written = await File.ReadAllTextAsync(seeded);

        await Assert.That(written).Contains($"\"{OnboardedClientConfig.Marker}\":true");

        // The client prefers `.config.json` in the same directory when it exists. A scratch directory
        // holds none, so the file above is the one it reads.
        await Assert.That(File.Exists(Path.Combine(homes.ClaudeConfig, ".config.json"))).IsFalse();

        // The variable really names that directory in what a child is handed.
        await Assert.That(homes.Environment[AppVariables.ClaudeConfigDir]).IsEqualTo(homes.ClaudeConfig);

        // RegisterAI was not asked which apps it knows, so these folders are not handed to one.
        await Assert.That(() => homes.Tool(RepositoryPayload.RegisterAi)).Throws<InvalidOperationException>();
    }

    /// <summary>
    /// The user's own Codex configuration, or nothing when there is none. It is only read, to prove
    /// an absence. The path comes from the profile and not from <c>CODEX_HOME</c>, which these tests
    /// move.
    /// </summary>
    private static async Task<string> TheUsersOwnCodexConfigurationAsync()
    {
        var file = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify),
            ".codex",
            "config.toml");

        return File.Exists(file) ? await TestFiles.ReadSharedAsync(file) : string.Empty;
    }

    private static (ILogger Logger, CapturingLoggerProvider Log) Capture()
    {
        var provider = new CapturingLoggerProvider();
        return (provider.CreateLogger("BrowserAI.Registration"), provider);
    }

    private static int Occurrences(string text, string needle)
    {
        var count = 0;
        var at = text.IndexOf(needle, StringComparison.Ordinal);

        while (at >= 0)
        {
            count++;
            at = text.IndexOf(needle, at + needle.Length, StringComparison.Ordinal);
        }

        return count;
    }
}
