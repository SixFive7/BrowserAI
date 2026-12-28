// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using BrowserAI.Hosting;
using BrowserAI.Registration;
using BrowserAI.Runtime;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// The charter's founding sentence, which nothing implemented until 2026-08-16:
/// <i>"registered once at system or user scope, available in every repository,
/// with no per-repo files"</i>
/// ([DECISIONS](../../internals/DECISIONS.md#locking-logging-versioning-and-registration)).
/// </summary>
/// <remarks>
/// <para>
/// <b>Two layers, and the split is the whole design.</b> Everything above
/// <see cref="IRegisterAi"/> runs against <see cref="FakeRegisterAi"/>, because a
/// Velopack fast-exit hook is a context no test host can enter -- the same reason the
/// update lane is driven through <c>IUpdateClient</c>. What only the real tool and the
/// real clients can answer is asked of them, in the same run, against a
/// <b>scratch configuration directory</b>.
/// </para>
/// <para>
/// <b>Since 2026-10-03 the registering is RegisterAI's</b>, and its own suite holds what
/// it does against each client: the wording, the exit codes, the readers and the
/// search. <i>Previously the layer below the seam was each client's own command line,
/// and this class held the decisions above it against a double of each client; those
/// arms moved to RegisterAI with the code, and <see cref="RegisterAiTests"/> holds
/// what BrowserAI makes of RegisterAI's answers.</i>
/// </para>
/// <para>
/// ⚠️ <b>Nothing here may touch the maintainer's own MCP configuration, and that
/// is asserted, not intended.</b> The real-client arms hand RegisterAI, and so every
/// client it starts, a <see cref="ScratchHomes"/> under <c>.work\</c> and then
/// prove the negative: the user's own configuration file does not contain the
/// path this test registered, and that path carries a GUID, so it cannot be
/// there by coincidence.
/// </para>
/// <para>
/// ⚠️ <b><c>[NotInParallel]</c> with no key, on the class, which in TUnit means
/// these arms run beside nothing at all.</b> <i>Corrected 2026-09-15 (previously
/// a <c>ClientGroup</c> key on the two arms that open a scope: "they both write
/// one process-wide environment variable -- <c>CLAUDE_CONFIG_DIR</c> -- and
/// then start a process that reads it. Two at once would each register into the
/// other's scratch directory ... every member writes the same variable and
/// nothing else in the suite starts the client".)</i> Every sentence of that was
/// true and the conclusion did not follow: a key holds an arm apart from the
/// arms carrying the <b>same key</b>, and a process-wide variable is read by
/// <b>every child any arm in the suite starts</b> -- none of which holds a key,
/// and none of which can be enumerated. The measured failure is
/// <see cref="RealInstallerTests"/>' -- the sibling member of the old group,
/// whose <c>BROWSERAI_ROOT</c> reached three unrelated arms' browsers. The same
/// hazard is here: a <c>claude</c> CLI started by anything else during the
/// window would read this scratch configuration directory. <b>The class carries
/// it and not the two arms</b>, so an arm added later inherits the rule
/// instead of having to remember it.
/// </para>
/// <para>
/// <b>Since 2026-12-26 no arm here opens a scope</b>: the folders go to RegisterAI alone, and it
/// hands them to every client it starts. The class still runs beside nothing, because the arm over
/// the real clients gives RegisterAI the product's own budget, which a run of the real Codex under
/// the full suite's load has outlasted (<see cref="ClientReconnectTests"/> says when).
/// </para>
/// </remarks>
[NotInParallel]
internal sealed class RegistrationTests
{
    // ---- What is registered: never the execution stub -----------------------

    /// <summary>
    /// The stub is refused and the binary inside <c>current\</c> is taken,
    /// decided from the path alone.
    /// </summary>
    /// <remarks>
    /// §G landmine 3. The stub is <b>392,704 bytes</b> beside a
    /// <b>17,853,952-byte</b> binary, is compiled as a Windows-subsystem
    /// executable and <b>exits in 59 ms</b> while the app runs on -- so a client
    /// registered against it watches its MCP server die at the handshake, every
    /// time, with nothing in any log to say why.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // The stub, which sits directly under the root. It is refused on the
        // SHAPE of its path, before anything on disk is opened, which is why
        // this arm never has to write one.
        var stubResolution = await RegistrationTarget.ResolveAsync(Path.Combine(root, RegistrationTarget.AppFileName));
        var stub = stubResolution.Target;
        var refusal = stubResolution.Refusal;
        await Assert.That(stubResolution.Resolved).IsFalse();
        await Assert.That(stub).IsNull();
        await Assert.That(refusal).Contains("current");
        await Assert.That(refusal).Contains("59 ms");
    }

    /// <summary>
    /// The one executable is what a client is given, with <c>--mcp</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Rewritten 2026-10-08, D7 a, the maintainer's words verbatim:
    /// <i>"d7 a"</i></b> (previously
    /// <c>TheSiblingServerIsRegisteredRatherThanTheAppThatComposedIt</c>, which held
    /// that the composed sibling <c>BrowserAI.Server.exe</c> was registered and not
    /// the app that composed it). There is one file, so the path a hook runs as and
    /// the path a client is given are one string again, and what tells a client's
    /// start from a person's is the argument the registration carries.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-08</b> against the tree before the change, where the
    /// registered command was the sibling server and carried no argument.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // What RegisterAI is handed: the command and the argument after "--", one
        // element each, so the client receives them unchanged.
        var arguments = McpRegistrar.Arguments(
            "register", apps: null, install.Path, replace: false, target.Command, target.Arguments);

        await Assert.That(arguments.Skip(arguments.IndexOf("--") + 1)).IsEquivalentTo([app, Program.McpArgument]);
    }

    /// <summary>
    /// A <c>current\</c> with no <c>BrowserAI.exe</c> in it registers nothing and
    /// says which file it went looking for.
    /// </summary>
    /// <remarks>
    /// <i>Corrected 2026-10-08 (previously
    /// <c>AnInstallWithNoServerBesideTheAppIsRefusedByName</c>, a <c>current\</c>
    /// holding the app and no server): with one file, the composed file is missing
    /// only when the image asking is a renamed copy.</i>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// A file at the one executable's name that is not windowless is refused, and
    /// so is one that is not an executable at all.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The name is not the check and cannot be.</b> Both arms here put a file
    /// at exactly the path the composition produces; what separates them from
    /// the passing case is a field the linker writes, which is why
    /// <see cref="PeSubsystem"/> reads it instead of trusting the extension.
    /// </para>
    /// <para>
    /// ⚠️ <b>Turned round 2026-10-08, D7 a</b> (previously
    /// <c>AFileAtTheServersNameThatIsNotAConsoleBinaryIsRefused</c>, which refused a
    /// Windows-subsystem file at the server's name): the one executable is
    /// windowless, so a console file at its name, an older server or a mispacked
    /// release, is the one refused. <b>Planted red 2026-10-08</b> against the tree
    /// before the change, which accepted the console file.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AFileAtTheOneExecutablesNameThatIsNotWindowlessIsRefused()
    {
        using var install = await ScratchDirectory.CreateAsync("registration-wrong-subsystem");

        var app = await InstalledLayout.CreateAsync(install.Path);

        // A console binary wearing the one executable's name.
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

    /// <summary>A path that cannot be resolved is refused and not guessed at.</summary>
    /// <returns>The assertion task.</returns>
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

    // ---- The state a person can find ---------------------------------------

    /// <summary>
    /// The hook writes its outcome where a person looking for it will find it:
    /// in the <b>data</b> root, and nothing under the install root but the task's
    /// saved definition and the file that says when the hook ended, which belong to
    /// the install.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Re-pointed 2026-09-15 (previously "beside <c>current\</c> rather
    /// than inside it ... an update replaces that directory wholesale").</b> The
    /// right rule, aimed one level too low. A sibling of <c>current\</c> is still
    /// inside the install root, and the two events a person reads this file
    /// after are the two that empty it: a repair install, which renames the root
    /// aside and deletes it, and an uninstall. The assertion is the stronger one
    /// now -- the record and the log are not under the install root at all, and
    /// the hook leaves that root untouched.
    /// </para>
    /// <para>
    /// <b>The data root is a scratch directory here, and it has to be.</b> The
    /// product resolves a constant under <c>%LocalAppData%</c>; a test that let
    /// it do so would write a registration record into the developer's own data
    /// root -- which is why the overload the suite drives takes the seam instead
    /// of defaulting it.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // The hook's own log is written inside the hook, because VelopackApp.Run
        // exits the process when it has served one -- anything merely buffered
        // is discarded at that exit.
        var logs = Directory.EnumerateFiles(Path.Combine(data.Path, "logs"), "*.log").ToList();

        await Assert.That(logs).IsNotEmpty();

        var text = string.Join("\n", await Task.WhenAll(logs.Select(ReadSharedAsync)));

        // In words since the texts polish of 2026-10-10 (previously "Velopack Install hook
        // running for BrowserAI 9.9.9. image=...").
        await Assert.That(text).Contains("Velopack's Install hook is running for BrowserAI 9.9.9, as ");
        await Assert.That(text).Contains($"Registered '{McpRegistrar.ServerName}'");

        // ⚠️ THE HALF THAT IS RED AGAINST THE OLD LAYOUT: the install root the
        // image path names is a directory Setup.exe renames aside and deletes,
        // and the hook leaves nothing of its RECORD in it.
        //
        // ⚠️ Narrowed 2026-09-15 (previously the install root was expected to be
        // EMPTY). It is not empty any more and cannot be: the two executables
        // have to be on disk for the composed server path to be checkable at
        // all, so this arm builds a `current\` before it runs. What is asserted
        // is the property that was always meant -- the hook ADDS nothing -- and it
        // is taken as a difference against what was there first, so a file the
        // hook writes anywhere under that root fails it exactly as before.
        //
        // ⚠️ Narrowed again 2026-10-09 (previously "the hook ADDS nothing"), by one
        // file and for a stated reason: the task's saved definition,
        // background-task.xml, which a person's start registers a missing task
        // again from (RESOLUTIONS 9). It belongs to the install and goes with it,
        // which is exactly why it lives there and the record does not; the
        // uninstall hook deletes it. Anything else the hook writes under that root
        // still fails this arm. Watched red that day against a hook that saved no
        // definition, where the difference came back empty.
        //
        // ⚠️ Narrowed once more 2026-12-26, by one file and for the same reason:
        // hook-ended, whose time says when Velopack is about to end every process of
        // this install, whatever data root each one serves. It means nothing ten
        // seconds later and it goes with the install, so nothing is lost with it.
        var afterwards = Directory
            .EnumerateFileSystemEntries(install.Path, "*", SearchOption.AllDirectories)
            .Select(entry => Path.GetRelativePath(install.Path, entry))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        afterwards.ExceptWith(before);

        await Assert.That(string.Join(", ", afterwards.Order(StringComparer.Ordinal))).IsEqualTo($"{SignInTask.SavedDefinitionFileName}, {HookEnd.FileName}");
    }

    /// <summary>
    /// A hook that registered nothing still says so on disk, for a run that found no app and for one
    /// whose write failed, which carries the line to run by hand.
    /// </summary>
    /// <remarks>
    /// <i>Corrected 2026-12-26 (previously the line to run by hand stood in the record of an app that
    /// was not found as well).</i> It is RegisterAI's line since RegisterAI 1.0.0, and it is shown
    /// where a change failed, which is where somebody can use it.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AFailedRegistrationIsRecordedRatherThanLeavingTheInstallSilent()
    {
        using var install = await ScratchDirectory.CreateAsync("registration-hook-failed");
        using var data = await ScratchDirectory.CreateAsync("registration-hook-failed-data");


        var command = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi { Missing = { "claude-code", "codex" }, Failing = { "deepseek-harness" } };

        tool.Knows.Add(TestApps.UnheardHarness with { ByHand = "quietly add" });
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
    }

    // ---- Every app, one pass each --------------------------------------------

    /// <summary>
    /// One hook registers <b>every</b> app RegisterAI knows, one nobody has heard of
    /// included, and the record carries an entry for each of them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Q258 step 2, and the maintainer's ask is the reason it is two and not
    /// one:</b> <i>"I want the system level and repo level registration to also
    /// work for codex and not only for claude code."</i> A hook that registered
    /// one client and left the other to a person is the state this closes.
    /// </para>
    /// <para>
    /// ⚠️ <b>The record's shape is the assertion, not the hook's return value.</b>
    /// <c>mcp-registration.json</c> is what a person opens when a client cannot
    /// see BrowserAI, and a file carrying one outcome for two clients cannot say
    /// <i>which</i> one did not happen -- which is the whole reason the entries
    /// are keyed. <i>Corrected 2026-12-26 (previously "Both keys are read off
    /// <c>RegistrationClient.All</c>, so a third client added later fails this arm until the
    /// record carries it")</i>: the apps are RegisterAI's answer, and one it learns later is
    /// registered, recorded and shown with no change here, which the invented one stands for.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-09-24</b> by a hook that registered only the first
    /// client (<c>.Take(1)</c> over the client list): the record carried no
    /// <c>codex</c> entry, and the arm failed on exactly that.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task OneHookRegistersEveryClientAndTheRecordCarriesAnEntryForEach()
    {
        using var install = await ScratchDirectory.CreateAsync("registration-both");
        using var data = await ScratchDirectory.CreateAsync("registration-both-data");

        var command = await InstalledLayout.CreateAsync(install.Path);
        var tool = new FakeRegisterAi();

        tool.Knows.Add(TestApps.UnheardHarness);

        var outcome = await HookRegistration.RunAsync(
            RegistrationIntent.Install,
            "9.9.9",
            command,
            tool,
            new LocalAppDataPaths(data.Path),
            new ScratchUserPath(),
            new ScratchLogonTasks(),
            ScratchLogonTasks.AppId);

        var written = await File.ReadAllTextAsync(Path.Combine(data.Path, RegistrationRecord.FileName));

        // One entry per app, by RegisterAI's id and name.
        foreach (var who in TestApps.All.Append(TestApps.Unheard))
        {
            await Assert.That(written).Contains($"\"key\": \"{who.Key}\"");
            await Assert.That(written).Contains($"\"displayName\": \"{who.DisplayName}\"");
            await Assert.That(outcome.For(who.Key).Status).IsEqualTo(RegistrationStatus.Registered);
        }

        // ⚠️ AND RegisterAI WAS RUN ONCE FOR ALL OF THEM, since 2026-10-03: one register,
        // this install's root as what makes an entry ours, and the budget that bounds the
        // whole pass. Since 2026-12-26 it names no app and gives none a time limit
        // (previously "--client all --scope user").
        var call = tool.Calls.Single();

        await Assert.That(call[0]).IsEqualTo("register");
        await Assert.That(FakeRegisterAi.Option(call, "--harness")).IsNull();
        await Assert.That(FakeRegisterAi.Option(call, "--startup-timeout")).IsNull();
        await Assert.That(FakeRegisterAi.Option(call, "--tool-timeout")).IsNull();
        await Assert.That(FakeRegisterAi.Option(call, "--owned-root")).IsEqualTo(install.Path);
        await Assert.That(FakeRegisterAi.Option(call, "--timeout")).IsEqualTo("20");
        await Assert.That(FakeRegisterAi.Command(call)).IsEqualTo(InstalledLayout.ServerIn(install.Path));

        // The whole pass is what was asked for, which is the one aggregate the
        // file still carries: two outcomes cannot be summarised by one word, and
        // a boolean is the only honest reduction of them.
        await Assert.That(written).Contains("\"isWhatWasAskedFor\": true");
        await Assert.That(written).Contains("\"schemaVersion\": 4");
    }

    /// <summary>
    /// A client this machine does not have is named in the record with its own
    /// refusal, and the hook still succeeds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>The failure this closes is a silent one, and it is the reason the
    /// entries are per client.</b> With one outcome for two clients, a machine
    /// with no Codex would either read as a failed registration -- which it is
    /// not, because Claude Code was registered -- or read as a clean pass, with
    /// nothing anywhere to say that the second client was never reached.
    /// </para>
    /// <para>
    /// <b>The missing client is RegisterAI's answer, since 2026-10-03.</b> Finding a
    /// client is RegisterAI's job now, so the fake says Codex was not found and this
    /// arm holds what BrowserAI makes of that. <i>Previously the client set was
    /// supplied, because Codex's discovery looked in three places below the seam
    /// this repository had then.</i>
    /// </para>
    /// <para>
    /// <b>Planted red 2026-09-24</b> by the same one-client hook: there was no
    /// Codex pass to report at all, and asking for it threw.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // Never a failed hook: an absent client is a machine that has none, not
        // an install that went wrong.
        await Assert.That(outcome.IsWhatWasAskedFor).IsTrue();

        var written = await File.ReadAllTextAsync(Path.Combine(data.Path, RegistrationRecord.FileName));

        // The named refusal, in the record.
        await Assert.That(written).Contains("\"outcome\": \"ClientNotFound\"");
        await Assert.That(written).Contains("has not registered itself with Codex");

        // And the other client's entry is untouched beside it.
        await Assert.That(written).Contains("\"outcome\": \"Registered\"");
    }

    // ---- The data root at uninstall -----------------------------------------

    /// <summary>
    /// A silent uninstall keeps the data root and never puts a window on
    /// anybody's screen.
    /// </summary>
    /// <remarks>
    /// <b>Both halves, and the second is the one that would break a scripted
    /// uninstall.</b> A dialog inside <c>Update.exe --uninstall --silent</c> is a
    /// 60-second stall ending in the hook being killed -- so the assertion is not
    /// only that the directory survived, it is that the question was never
    /// asked at all.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // Nothing was registered with the double first, so the registration half
        // reports that there was nothing to remove -- which is still what was
        // asked for, and is the half this arm does not judge.
        await Assert.That(outcome.IsWhatWasAskedFor).IsTrue();
        await Assert.That(asked).IsEqualTo(0);

        await Assert.That(outcome.Disposal).IsNotNull();
        await Assert.That(outcome.Disposal!.Choice).IsEqualTo(DataRootChoice.Keep);
        await Assert.That(outcome.Disposal.Asked).IsFalse();

        await Assert.That(File.Exists(planted)).IsTrue();
        await Assert.That(Directory.Exists(paths.BrowsersDirectory)).IsTrue();
    }

    /// <summary>
    /// The prompt's default is <i>keep</i>: an answer of no leaves everything
    /// exactly where it was.
    /// </summary>
    /// <remarks>
    /// <b>The question is asserted as well as the answer</b>, because a prompt
    /// that did not name the directory or say what it holds is a prompt answered
    /// by habit. The size is the whole of what makes it a real question: saying
    /// yes means each browser is downloaded again. <i>Added 2026-12-28 by addition:</i> what a
    /// yes costs, without the size of a download that no install makes.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
            });

        await Assert.That(questions.Count).IsEqualTo(1);
        await Assert.That(questions[0]).Contains(data.Path);
        await Assert.That(questions[0]).Contains("KB");
        await Assert.That(questions[0]).Contains("Delete it as well?");
        await Assert.That(questions[0]).Contains("Yes deletes it. After a new install, each browser is downloaded again the first time a session needs it.");

        // Until 2026-12-28 it said that sessions are never touched, also of one inside this folder.
        await Assert.That(questions[0]).Contains("A session you made inside this folder is deleted with it, its logins included.");

        await Assert.That(outcome.Disposal!.Choice).IsEqualTo(DataRootChoice.Keep);
        await Assert.That(outcome.Disposal.Asked).IsTrue();
        await Assert.That(outcome.Disposal.Bytes).IsGreaterThan(0);

        await Assert.That(File.Exists(planted)).IsTrue();
    }

    /// <summary>
    /// An answer of yes removes the data root, through <c>TreeDelete</c>, with
    /// nothing left behind -- the hook's own open log included.
    /// </summary>
    /// <remarks>
    /// <b>The log is the interesting node and it is why the removal is split
    /// from the decision.</b> The hook writes its process log inside the data
    /// root, so a delete performed while that file was open would leave exactly
    /// one directory standing -- the one holding the record of the decision. The
    /// product closes the log first; this asserts the consequence and not
    /// the arrangement.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
            ask: _ => Task.FromResult(true));

        await Assert.That(outcome.IsWhatWasAskedFor).IsTrue();
        await Assert.That(outcome.Disposal!.Choice).IsEqualTo(DataRootChoice.Remove);

        await Assert.That(string.Join(Environment.NewLine, outcome.Disposal.Failures)).IsEmpty();
        await Assert.That(File.Exists(planted)).IsFalse();
        await Assert.That(Directory.Exists(paths.LogDirectory)).IsFalse();
        await Assert.That(Directory.Exists(data.Path)).IsFalse();
    }

    /// <summary>
    /// An update never asks about the data root and never touches it -- which is
    /// the founding promise of separating the two directories at all.
    /// </summary>
    /// <remarks>
    /// <b>By construction and not by care, and this is what holds the
    /// construction.</b> Only <see cref="RegistrationIntent.Uninstall"/> reaches
    /// the disposal; an install and an update come back with no disposal report
    /// at all, so there is no path on which a wrong answer could delete
    /// somebody's browsers mid-upgrade.
    /// </remarks>
    /// <param name="intent">The lifecycle event that is not an uninstall.</param>
    /// <returns>The assertion task.</returns>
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
    /// A data root holding nothing but this hook's own log is not worth a
    /// question.
    /// </summary>
    /// <remarks>
    /// <b>The install hook creates the data root itself</b> -- it opens a log
    /// there -- so by the time an uninstall runs, the directory always exists.
    /// Asking about a few kilobytes of log and a registration record, which are
    /// the two files somebody reads <i>after</i> an uninstall, would be a modal
    /// window with nothing in it.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // The record survives, which is the point of not asking: it is what a
        // person reads when a client still shows BrowserAI after an uninstall.
        await Assert.That(File.Exists(RegistrationRecord.PathFor(data.Path))).IsTrue();
    }

    /// <summary>
    /// Silence is read off the parent's command line, by token, and an unknown
    /// parent is silent.
    /// </summary>
    /// <remarks>
    /// <b>Velopack passes the hook nothing</b> -- not a flag, not an environment
    /// variable -- so <c>Update.exe</c>'s own command line is the only place the
    /// answer exists. Windows keeps the two shapes apart in the registry:
    /// <c>UninstallString</c> is <c>Update.exe --uninstall</c> and
    /// <c>QuietUninstallString</c> is the same with <c>--silent</c>. The last two
    /// arguments are the controls that matter: a path containing <c>-s</c> is not
    /// the flag, and an unreadable parent must read as silent, because the
    /// consequence of the other answer is a modal window nobody is there to
    /// close.
    /// </remarks>
    /// <param name="commandLine">What the parent was started with.</param>
    /// <param name="silent">What that means.</param>
    /// <returns>The assertion task.</returns>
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
    /// Plants what a used BrowserAI leaves behind: a browsers tree, an index and
    /// a file to watch.
    /// </summary>
    /// <param name="paths">The scratch data seam.</param>
    /// <returns>The planted file's path.</returns>
    private static async Task<string> PlantADataRootAsync(LocalAppDataPaths paths)
    {
        _ = Directory.CreateDirectory(paths.BrowsersDirectory);
        _ = Directory.CreateDirectory(paths.IndexDirectory);

        var planted = Path.Combine(paths.BrowsersDirectory, "chromium-0000", "chrome.exe");

        _ = Directory.CreateDirectory(Path.GetDirectoryName(planted)!);
        await File.WriteAllTextAsync(planted, "not really a browser, but it is 768 MB in spirit");

        return planted;
    }

    // ---- The RegisterAI the payload carries, against the real clients ------

    /// <summary>The rule RegisterAI writes into Claude Code's settings for this server, as JSON.</summary>
    private const string ApprovalRule = $"\"mcp__{McpRegistrar.ServerName}__*\"";

    /// <summary>
    /// The RegisterAI the payload carries registers BrowserAI with every real app it finds, in one
    /// run that names none; changes nothing at the next start; gives an entry as BrowserAI 2.0.0
    /// left it its approval; leaves one app a person switched off out of the run, takes its own entry
    /// out of it and leaves another program's alone; asks again for an approval that could not be
    /// taken out until it is, and leaves the person's own after that; offers no line to run by hand
    /// over an entry that stands; removes it everywhere on an uninstall; and touches nothing of the
    /// person's own.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-10-03 with the switch to RegisterAI (Q332, Q349 a).</b> What
    /// RegisterAI does against each client is held by its own suite; what this holds is
    /// BrowserAI's half, end to end: the command line the registrar builds, run by the
    /// file the build put in the payload, against the real clients, read back by
    /// BrowserAI. <i>Corrected 2026-12-26 (previously
    /// <c>ThePayloadsRegisterAiRegistersBrowserAiWithBothRealClients</c>, which named two apps)</i>:
    /// Claude Code and Codex have to be here, and any other app RegisterAI finds is held to the same.
    /// </para>
    /// <para>
    /// <b>Every client points at scratch</b> (<see cref="ScratchHomes"/>), and the class runs
    /// beside nothing, for the reason on the class.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ThePayloadsRegisterAiRegistersBrowserAiWithEveryRealAppItFinds()
    {
        _ = await SuiteEnvironment.RequireClientCommandLineAsync();
        _ = await SuiteEnvironment.RequireCodexCommandLineAsync();
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        await Assert.That(File.Exists(RepositoryPayload.RegisterAi)).IsTrue().Because($"the payload holds no '{RepositoryPayload.RegisterAi}'. Run: pwsh -File build/Get-RegisterAi.ps1");

        using var config = await ScratchDirectory.CreateAsync("registerai-live");
        using var install = await ScratchDirectory.CreateAsync("registerai-live-install");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var (logger, _) = Capture();

        var homes = await ScratchHomes.CreateAsync(config.Path);
        var claudeFile = homes.ClaudeFile;
        var claudeSettings = Path.Combine(homes.ClaudeConfig, "settings.json");
        var codexFile = Path.Combine(homes.CodexHome, "config.toml");
        var tool = homes.Tool(RepositoryPayload.RegisterAi);

        // ⚠️ THE HOMES ARE PROVEN BEFORE ANYTHING IS WRITTEN: RegisterAI names each app's file.
        var before = await RegistrationReader.ReadAsync(tool, install.Path, server);

        await Assert.That(before.Unanswered).IsNull();

        // Every app this RegisterAI says it knows, and not only those a run would name: without this
        // the arm passed while every run named Claude Code and Codex, planted on 2026-12-26.
        using (var described = JsonDocument.Parse((await tool.RunAsync(["describe"], McpRegistrar.ToolBudget)).Output))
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

        foreach (var app in (await RegistrationReader.ReadAsync(tool, install.Path, server)).Clients.Where(app => here.Contains(app.Client.Key)))
        {
            await Assert.That(app.UserScope.Ownership).IsEqualTo(RegistrationOwnership.OursAndPresent).Because(app.Client.DisplayName);
            await Assert.That(app.UserScope.Command).IsEqualTo(server);
            await Assert.That(app.UserScope.ToolApproval).IsEqualTo(ApprovalWords.Approve).Because(app.Client.DisplayName);
            await Assert.That(app.Error).IsNull();
        }

        await Assert.That(await File.ReadAllTextAsync(claudeFile)).Contains(server.Replace(@"\", @"\\", StringComparison.Ordinal));
        await Assert.That(await File.ReadAllTextAsync(codexFile)).Contains("[mcp_servers.browserai]");
        await Assert.That(Occurrences(await File.ReadAllTextAsync(claudeSettings), ApprovalRule)).IsEqualTo(1);

        // Q347 a, against the real clients: the next start leaves an entry of ours that already
        // names this server exactly as it is, and says that nothing changed.
        var again = await followedAsync(RegistrationSettings.Defaults, RegistrationIntent.Start);

        await eachIsAsync(again, RegistrationStatus.AlreadyRegistered, "the next start");
        await Assert.That(again.ChangedNothing).IsTrue();
        await Assert.That(Occurrences(await File.ReadAllTextAsync(claudeFile), $"\"{McpRegistrar.ServerName}\"")).IsEqualTo(1);
        await Assert.That(Occurrences(await File.ReadAllTextAsync(codexFile), "[mcp_servers.browserai]")).IsEqualTo(1);
        await Assert.That(Occurrences(await File.ReadAllTextAsync(claudeSettings), ApprovalRule)).IsEqualTo(1);

        // The first start after an update from 2.0.0, whose entry is the same and whose RegisterAI
        // set no approval in Claude Code: the entry is kept and its approval written.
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

        // Another install's entry there, by RegisterAI too: named, left as it is, and still nothing to say.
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

        // Settings of its own that cannot be read: the removal is asked for, since an entry of ours
        // may be in them, and refused with RegisterAI's reason; the file stays as it was.
        const string Broken = "[mcp_servers\n";

        await File.WriteAllTextAsync(codexFile, Broken);

        var blind = await followedAsync(without, RegistrationIntent.Start);

        await Assert.That(blind.ChangedNothing).IsFalse();
        await Assert.That(blind.For(TestApps.Codex).Status).IsEqualTo(RegistrationStatus.Refused).Because(blind.For(TestApps.Codex).Detail);
        await Assert.That(blind.For(TestApps.Codex).Error).IsNotNull();
        await Assert.That(blind.For(TestApps.ClaudeCode).Status).IsEqualTo(RegistrationStatus.AlreadyRegistered);
        await Assert.That(await File.ReadAllTextAsync(codexFile)).IsEqualTo(Broken);

        // Claude Code switched off while its settings cannot be read: the entry goes, and that the
        // approval may still be there is said and still to be made good, at the next start as well.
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
        await File.WriteAllTextAsync(codexFile, $"[mcp_servers.browserai]\ncommand = '{Path.Combine(install.Path, RegistrationTarget.CurrentDirectoryName, RegistrationTarget.RetiredServerFileName)}'\n");
        File.SetAttributes(codexFile, FileAttributes.ReadOnly);

        try
        {
            var standing = await followedAsync(RegistrationSettings.Defaults, RegistrationIntent.Start);

            await Assert.That(standing.For(TestApps.Codex).Status).IsEqualTo(RegistrationStatus.Failed).Because(standing.For(TestApps.Codex).Detail);
            await Assert.That(standing.For(TestApps.Codex).Manual).IsNull();
            await Assert.That(standing.For(TestApps.Codex).Detail).DoesNotContain("mcp add");
            await Assert.That(await File.ReadAllTextAsync(codexFile)).Contains(RegistrationTarget.RetiredServerFileName);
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

        // ⚠️ The negative that matters: the registered path carries this run's GUID,
        // so its absence from the person's own configuration is proof and not an
        // argument.
        var mine = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify),
            OnboardedClientConfig.FileName);

        if (File.Exists(mine))
        {
            await Assert.That(await File.ReadAllTextAsync(mine)).DoesNotContain(install.Path.Replace(@"\", @"\\", StringComparison.Ordinal));
        }

        await Assert.That(await TheMaintainersOwnCodexConfigurationAsync()).DoesNotContain(install.Path);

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

    // ---- The scratch configuration the real clients are pointed at -----------

    /// <summary>
    /// The scratch configuration a real-client arm hands over already carries
    /// what the client reads as "onboarding is finished".
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The behavioural half of the onboarding guard.</b>
    /// <see cref="HouseRuleTests.EveryScratchClientConfigurationIsSeededAsOnboardedBeforeTheClientRuns"/>
    /// holds that every site goes through the seam; this holds that the seam
    /// writes the file the client would read, in the directory the client would
    /// read it from, before the set is anything a child could be handed.
    /// It runs on every build and needs no client, because what it asserts is a
    /// file on disk and not a behaviour of somebody else's binary.
    /// </para>
    /// <para>
    /// ⚠️ <b>Asserted, not measured against the flow.</b> Nothing here shows that
    /// an unseeded directory would have opened a sign-in window -- establishing
    /// that means running the flow on the maintainer's desktop, which is the
    /// event being guarded against. The reasoning, the bundle source it was read
    /// out of and the absence of any non-interactive signal to set instead are on
    /// <see cref="OnboardedClientConfig"/>.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheScratchConfigurationIsSeededWithWhatTheClientReadsAsOnboarded()
    {
        using var config = await ScratchDirectory.CreateAsync("registration-onboarded");

        // A fresh scratch directory is empty, which is the state being guarded
        // against: to the client that is a machine nobody has ever signed in on.
        await Assert.That(Directory.EnumerateFileSystemEntries(config.Path)).IsEmpty();

        var homes = await ScratchHomes.CreateAsync(config.Path);

        await Assert.That(homes.ClaudeConfig).StartsWith(config.Path);

        var seeded = Path.Combine(homes.ClaudeConfig, OnboardedClientConfig.FileName);

        await Assert.That(File.Exists(seeded)).IsTrue();

        var written = await File.ReadAllTextAsync(seeded);

        await Assert.That(written).Contains($"\"{OnboardedClientConfig.Marker}\":true");

        // The client prefers `.config.json` in the same directory when it
        // exists, and a scratch directory holds none -- so the file above is
        // the one it resolves. Read out of the bundle, quoted on
        // OnboardedClientConfig.
        await Assert.That(File.Exists(Path.Combine(homes.ClaudeConfig, ".config.json"))).IsFalse();

        // The variable really names that directory in what a child is handed,
        // which is what makes the seeding reachable at all.
        await Assert.That(homes.Environment[HarnessVariables.ClaudeConfigDir]).IsEqualTo(homes.ClaudeConfig);
    }

    /// <summary>
    /// The maintainer's own Codex configuration, or nothing when there is none.
    /// </summary>
    /// <remarks>
    /// <b>Read, never written, and read only to prove an absence.</b> The path
    /// is the default home's, composed from the profile and never from
    /// <c>CODEX_HOME</c>, which is exactly what these arms move.
    /// </remarks>
    /// <returns>Its text.</returns>
    private static async Task<string> TheMaintainersOwnCodexConfigurationAsync()
    {
        var file = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify),
            ".codex",
            "config.toml");

        return File.Exists(file) ? await File.ReadAllTextAsync(file) : string.Empty;
    }

    // ---- Helpers ------------------------------------------------------------

    /// <summary>
    /// Reads a log file the way everything else in this suite does -- sharing
    /// with a writer that may still hold it.
    /// </summary>
    /// <remarks>
    /// The process log is machine-wide, so any BrowserAI on this machine may
    /// have it open; <c>File.ReadAllText</c> asks for <c>FileShare.Read</c>,
    /// which denies write to an existing writer and is refused.
    /// </remarks>
    /// <param name="path">The log file.</param>
    /// <returns>Its text.</returns>
    private static async Task<string> ReadSharedAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
        using var reader = new StreamReader(stream);

        return await reader.ReadToEndAsync();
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
