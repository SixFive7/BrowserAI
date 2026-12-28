// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using BrowserAI.App;
using BrowserAI.App.Page;
using BrowserAI.Registration;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The configuration app's state and its report, asserted without a window.
/// </summary>
/// <remarks>
/// <para>
/// <b>What each client's registration says, and what it offers, is a pure function
/// of an <c>AppState</c></b>, read once and rendered twice: by the browser tab's
/// registration section and by <c>--report</c>. <i>Corrected 2026-10-03 (previously
/// "Everything the dialog says is a pure function of an AppState ... covered by
/// RealInstallerTests.TheInstalledMainExecutableOpensOneDialogAndNoConsoleWindow
/// and by TaskDialogLayoutTests"): the configuration window is deleted (Q319 b), its
/// arms went with it, and what a click does is <c>PageRegistrationTests</c>'.</i>
/// </para>
/// <para>
/// ⚠️ <b>Nothing here starts the app.</b> The arms below read the same state
/// object <c>--report</c> serialises and the page renders, so a divergence
/// between the two is a red and not a support artifact that disagrees with
/// the screen.
/// </para>
/// </remarks>
internal sealed class ConfigurationAppTests
{
    /// <summary>
    /// Each client's status sentence names the states a person can be in, and
    /// never offers to change one it does not own.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>PER CLIENT SINCE 2026-09-24, and the one real change is
    /// <c>MayRegister</c> over an entry that is already ours and present.</b> It
    /// used to be false there, which meant a person whose registration was
    /// correct had no way to make BrowserAI rewrite it -- the re-register
    /// affordance the research found missing. It is true now, the LABEL is what
    /// changes with the state, and the two states that must still offer nothing
    /// are unchanged: foreign is somebody else's and unreadable is nobody's
    /// business to write over.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheStatusSentenceAndTheOfferedActionsFollowTheStatePerClient()
    {
        using var install = await ScratchDirectory.CreateAsync("app-state");

        var app = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);

        var absent = Claude(StateFor(install.Path, server, null, RegistrationOwnership.Absent));

        await Assert.That(absent.StatusSentence()).Contains("Not registered for your Claude Code projects");
        await Assert.That(absent.MayRegister).IsTrue();
        await Assert.That(absent.MayUnregister).IsFalse();

        var ours = Claude(StateFor(install.Path, server, server, RegistrationOwnership.OursAndPresent));

        await Assert.That(ours.StatusSentence()).Contains("Registered for all your Claude Code projects");
        await Assert.That(ours.MayUnregister).IsTrue();

        // ⚠️ THE RE-REGISTER AFFORDANCE. Offered over an entry that is already
        // correct, because the entry is ours and a person who edited it by hand
        // needs a way back to what BrowserAI writes.
        await Assert.That(ours.MayRegister).IsTrue();

        var stale = Claude(StateFor(install.Path, server, server + ".gone", RegistrationOwnership.OursAndStale));

        await Assert.That(stale.StatusSentence()).Contains("not there any more");
        await Assert.That(stale.MayRegister).IsTrue();
        await Assert.That(stale.MayUnregister).IsFalse();

        // ⚠️ STALE AND NOT MISSING -- 2026-09-16. An entry naming
        // `current\BrowserAI.exe` in a pre-split install points at a file that
        // IS there and is the configuration app, so "which is not there any
        // more" would be a sentence a person could check and find false. The
        // offer is the same one either way: registering again re-points it.
        var wrongBinary = Claude(StateFor(install.Path, server, app, RegistrationOwnership.OursAndStale));

        await Assert.That(wrongBinary.StatusSentence()).Contains("to the wrong binary");
        await Assert.That(wrongBinary.StatusSentence()).Contains(app);
        await Assert.That(wrongBinary.StatusSentence()).DoesNotContain("not there any more");

        // Both say what puts it right in words for what there is: a start, and the page (2026-12-28,
        // previously "Register again to repair it.").
        foreach (var sentence in new[] { stale.StatusSentence(), wrongBinary.StatusSentence() })
        {
            await Assert.That(sentence).EndsWith($"The next start of BrowserAI tries to put that right. BrowserAI's page does it at once, under {PageContent.AppsTitle}, while the app is switched on there.");
        }

        await Assert.That(wrongBinary.StatusSentence()).Contains("which is not this install's BrowserAI");
        await Assert.That(wrongBinary.MayRegister).IsTrue();
        await Assert.That(wrongBinary.MayUnregister).IsFalse();

        // ⚠️ THE ONE THAT MUST NOT OFFER ANYTHING. A foreign entry is another
        // BrowserAI's, and neither registering over it nor removing it is this
        // product's to do.
        var foreign = Claude(StateFor(install.Path, server, @"D:\someone\else\current\BrowserAI.Server.exe", RegistrationOwnership.Foreign));

        await Assert.That(foreign.StatusSentence()).Contains("Another BrowserAI is registered with Claude Code at");
        await Assert.That(foreign.StatusSentence()).Contains(@"D:\someone\else");
        await Assert.That(foreign.MayRegister).IsFalse();
        await Assert.That(foreign.MayUnregister).IsFalse();

        // No client at all: said before anything about registration, because it
        // is the thing a person can act on. And it is said about THAT client, not
        // about the machine, which is the correction two clients force.
        var clientless = ours with { ClientPath = null };

        await Assert.That(clientless.StatusSentence()).Contains("Claude Code was not found on this PC");
        await Assert.That(clientless.MayRegister).IsFalse();
        await Assert.That(clientless.MayUnregister).IsFalse();

        // An unreadable configuration is never read as "not registered", and
        // nothing is offered on top of it.
        var unreadable = ours with
        {
            UserScope = ours.UserScope with { Unreadable = "'x' is not readable JSON (reading stops at line 1, byte 2), so what is registered there is not known." },
        };

        await Assert.That(unreadable.StatusSentence()).Contains("is not known");
        await Assert.That(unreadable.MayRegister).IsFalse();
        await Assert.That(unreadable.MayUnregister).IsFalse();

        // Registered, and switched off in the app, which then starts nothing: said, since
        // 2026-12-26 (previously "Registered for all your ... projects", which was true and
        // left out why the app had no BrowserAI).
        var switchedOff = ours with { UserScope = ours.UserScope with { Enabled = false } };

        await Assert.That(switchedOff.StatusSentence()).IsEqualTo("Registered for all your Claude Code projects, and switched off in Claude Code, which does not start it.");
        await Assert.That((ours with { UserScope = ours.UserScope with { Enabled = true } }).StatusSentence()).IsEqualTo(ours.StatusSentence());
    }

    /// <summary>
    /// The state holds one app per result of RegisterAI's answer, one nobody has heard of
    /// included, each with what RegisterAI says of it; and with no answer it holds no app and the
    /// reason, in the state's one sentence as well.
    /// </summary>
    /// <remarks>
    /// Red against a state that listed BrowserAI's own two apps: the invented one was not in it,
    /// and with no answer both were, each unknown.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheStateHoldsTheAppsRegisterAiAnswersWithAndTheReasonWhenItGivesNone()
    {
        using var data = await ScratchDirectory.CreateAsync("app-apps-data");

        const string TheirCommand = @"D:\someone\else\current\BrowserAI.exe";

        var tool = new FakeRegisterAi { StatusErrors = { [TestApps.Codex.Key] = "Codex's settings could not all be read." } };

        tool.Knows.Add(TestApps.UnheardHarness);

        foreach (var app in TestApps.All.Append(TestApps.Unheard))
        {
            tool.Register(app.Key, TheirCommand);
        }

        var state = await AppState.ReadAsync(tool, data.Path);

        await Assert.That(state.Unanswered).IsNull();
        await Assert.That(string.Join(", ", state.Clients.Select(client => client.Client.DisplayName)))
            .IsEqualTo(string.Join(", ", TestApps.All.Append(TestApps.Unheard).Select(app => app.DisplayName)));
        await Assert.That(state.For(TestApps.Unheard.Key).UserScope.Ownership).IsEqualTo(RegistrationOwnership.Foreign);
        await Assert.That(state.StatusSentence()).Contains(TestApps.Unheard.DisplayName);

        var none = await AppState.ReadAsync(new FakeRegisterAi { Answer = new ToolRun(null, string.Empty, string.Empty, TimedOut: false, "Access is denied.") }, data.Path);

        await Assert.That(none.Clients).IsEmpty();
        await Assert.That(none.Unanswered).Contains("Access is denied.");
        await Assert.That(none.StatusSentence()).IsEqualTo(none.Unanswered);
    }

    /// <summary>
    /// <c>--report</c> writes the state as JSON, and the schema is what the
    /// page shows.
    /// </summary>
    /// <remarks>
    /// <i>Renamed 2026-10-03 (previously
    /// <c>TheReportCarriesEveryAnswerTheWindowWouldHaveShown</c>), when the browser
    /// tab replaced the window as what renders the same state.</i>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheReportCarriesEveryAnswerThePageShows()
    {
        using var install = await ScratchDirectory.CreateAsync("app-report");
        using var output = await ScratchDirectory.CreateAsync("app-report-out");

        _ = await InstalledLayout.CreateAsync(install.Path);

        var server = InstalledLayout.ServerIn(install.Path);
        var plain = StateFor(install.Path, server, server, RegistrationOwnership.OursAndPresent);
        var state = plain with
        {
            Clients =
            [
                plain.Clients[0] with { UserScope = plain.Clients[0].UserScope with { Enabled = true } },
                plain.Clients[1] with { Error = "It said why.", Advice = [new ToolAdvice("a-later-code", "It says what to do.")] },
            ],
        };
        var path = await StatusReport.WriteAsync(state, Path.Combine(output.Path, "nested", "report.json"));

        await Assert.That(File.Exists(path)).IsTrue();

        var text = await File.ReadAllTextAsync(path);

        // LF and a trailing newline, like every other file this repository
        // writes.
        await Assert.That(text).DoesNotContain("\r\n");
        await Assert.That(text).EndsWith("\n");

        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;

        await Assert.That(root.GetProperty("schemaVersion").GetInt32()).IsEqualTo(StatusReport.SchemaVersion);
        await Assert.That(root.GetProperty("product").GetString()).IsEqualTo("BrowserAI");
        await Assert.That(root.GetProperty("version").GetString()).IsEqualTo(state.Version);
        await Assert.That(root.GetProperty("installRoot").GetString()).IsEqualTo(install.Path);
        await Assert.That(root.GetProperty("dataRoot").GetString()).IsEqualTo(state.DataRoot);
        await Assert.That(root.GetProperty("serverCommand").GetString()).IsEqualTo(server);

        // The one sentence the state leads with, in the file that stands in for
        // the page.
        await Assert.That(root.GetProperty("status").GetString()).IsEqualTo(state.StatusSentence());

        await Assert.That(root.GetProperty("unanswered").ValueKind).IsEqualTo(JsonValueKind.Null);

        // ONE ENTRY PER CLIENT SINCE 2026-09-24, and nothing at the top level
        // describes a client any more: this file is what somebody attaches when
        // they say it is not working, and with two clients the useful sentence is
        // almost always about which ONE of them is wrong.
        var clients = root.GetProperty("clients").EnumerateArray().ToList();

        await Assert.That(clients.Count).IsEqualTo(state.Clients.Count);

        for (var index = 0; index < clients.Count; index++)
        {
            await Assert.That(clients[index].GetProperty("key").GetString())
                .IsEqualTo(state.Clients[index].Client.Key);
            await Assert.That(clients[index].GetProperty("displayName").GetString())
                .IsEqualTo(state.Clients[index].Client.DisplayName);
            await Assert.That(clients[index].GetProperty("status").GetString())
                .IsEqualTo(state.Clients[index].StatusSentence());

            // No project is looked for since 2026-12-25 (235), so the report names none.
            await Assert.That(clients[index].TryGetProperty("projectScope", out _)).IsFalse();
            await Assert.That(clients[index].TryGetProperty("projectDirectory", out _)).IsFalse();
        }

        var first = clients[0];

        await Assert.That(first.GetProperty("clientFound").GetBoolean()).IsTrue();

        var user = first.GetProperty("userScope");

        await Assert.That(user.GetProperty("command").GetString()).IsEqualTo(server);
        await Assert.That(user.GetProperty("ownership").GetString()).IsEqualTo("OursAndPresent");
        await Assert.That(user.GetProperty("unreadable").ValueKind).IsEqualTo(JsonValueKind.Null);

        // Whether the app has it switched on, and what RegisterAI says of the app, since 2026-12-26.
        await Assert.That(user.GetProperty("enabled").GetBoolean()).IsTrue();
        await Assert.That(first.GetProperty("error").ValueKind).IsEqualTo(JsonValueKind.Null);
        await Assert.That(first.GetProperty("advice").GetArrayLength()).IsEqualTo(0);

        var second = clients[1];

        await Assert.That(second.GetProperty("userScope").GetProperty("enabled").ValueKind).IsEqualTo(JsonValueKind.Null);
        await Assert.That(second.GetProperty("error").GetString()).IsEqualTo("It said why.");
        await Assert.That(second.GetProperty("advice")[0].GetProperty("code").GetString()).IsEqualTo("a-later-code");
        await Assert.That(second.GetProperty("advice")[0].GetProperty("text").GetString()).IsEqualTo("It says what to do.");

        // With no answer there is no app to write about, and the reason is in the file.
        var unanswered = await StatusReport.WriteAsync(plain with { Clients = [], Unanswered = "RegisterAI could not be asked." }, Path.Combine(output.Path, "unanswered.json"));

        using (var said = JsonDocument.Parse(await File.ReadAllTextAsync(unanswered)))
        {
            await Assert.That(said.RootElement.GetProperty("clients").GetArrayLength()).IsEqualTo(0);
            await Assert.That(said.RootElement.GetProperty("unanswered").GetString()).IsEqualTo("RegisterAI could not be asked.");
            await Assert.That(said.RootElement.GetProperty("status").GetString()).IsEqualTo("RegisterAI could not be asked.");
        }

        // And the argument is only honoured when it carries a path.
        await Assert.That(App.Program.ReportPathFrom(["--report", "x"])).IsEqualTo("x");
        await Assert.That(App.Program.ReportPathFrom(["--report"])).IsNull();
        await Assert.That(App.Program.ReportPathFrom([])).IsNull();
    }

    /// <summary>
    /// A state with the given registration for Claude Code and an unregistered
    /// Codex beside it.
    /// </summary>
    /// <remarks>
    /// <b>Two clients in every state since 2026-09-24</b>, so that no arm passes against a state
    /// with one of them. Which apps there are is RegisterAI's answer since 2026-12-26.
    /// </remarks>
    private static AppState StateFor(string installRoot, string server, string? registered, RegistrationOwnership ownership) =>
        StateFor(
            installRoot,
            server,
            [
                ClientFor(TestApps.ClaudeCode, registered, ownership),
                ClientFor(TestApps.Codex, null, RegistrationOwnership.Absent),
            ]);

    /// <summary>A state carrying the given clients exactly.</summary>
    private static AppState StateFor(string installRoot, string server, IReadOnlyList<ClientState> clients) =>
        new()
        {
            Version = "9.9.9",
            InstallRoot = installRoot,
            DataRoot = Path.Combine(installRoot, "data"),
            ServerCommand = server,
            ServerRefusal = null,
            Clients = clients,
        };

    /// <summary>One client's state, constructed and not read.</summary>
    private static ClientState ClientFor(
        AiApp who,
        string? registered,
        RegistrationOwnership ownership,
        string? clientPath = @"C:\double\client.exe") =>
        new()
        {
            Client = who,
            ClientPath = clientPath,
            ServerComposed = true,
            UserScope = new RegistrationView("<constructed>", registered, ownership, null),
        };

    /// <summary>The Claude Code half of a state, which is what most arms are about.</summary>
    private static ClientState Claude(AppState state) => state.For(TestApps.ClaudeCode.Key);

    /// <summary>The Codex half of a state.</summary>
    private static ClientState Codex(AppState state) => state.For(TestApps.Codex.Key);
}
