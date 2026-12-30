// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using BrowserAI.Page;
using BrowserAI.Page.Start;
using BrowserAI.Registration;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// What BrowserAI says about its registration in each AI app, and what it offers there, follows from one
/// <c>AppState</c>. The page and <c>--report</c> both render that state. Nothing here starts the app.
/// </summary>
internal sealed class ConfigurationAppTests
{
    [Test]
    public async Task TheStatusSentenceAndTheOfferedActionsFollowTheStatePerClient()
    {
        using var install = await ScratchDirectory.CreateAsync("app-state");

        var app = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);

        var absent = Claude(StateFor(install.Path, server, null, RegistrationOwnership.Absent));

        await Assert.That(absent.StatusSentence()).Contains("Not registered for your Claude Code projects");
        await Assert.That(absent.MayRegister).IsTrue();

        var ours = Claude(StateFor(install.Path, server, server, RegistrationOwnership.OursAndPresent));

        await Assert.That(ours.StatusSentence()).Contains("Registered for all your Claude Code projects");

        // Offered over a correct entry too: a person who edited it by hand needs a way back to what BrowserAI
        // writes.
        await Assert.That(ours.MayRegister).IsTrue();

        var stale = Claude(StateFor(install.Path, server, server + ".gone", RegistrationOwnership.OursAndStale));

        await Assert.That(stale.StatusSentence()).Contains("not there any more");
        await Assert.That(stale.MayRegister).IsTrue();

        // Stale and not missing: the file the entry names is there and is another program, so "not there any
        // more" would be false.
        var wrongBinary = Claude(StateFor(install.Path, server, app, RegistrationOwnership.OursAndStale));

        await Assert.That(wrongBinary.StatusSentence()).Contains("to the wrong binary");
        await Assert.That(wrongBinary.StatusSentence()).Contains(app);
        await Assert.That(wrongBinary.StatusSentence()).DoesNotContain("not there any more");

        // Both say what puts it right: a start, and the page.
        foreach (var sentence in new[] { stale.StatusSentence(), wrongBinary.StatusSentence() })
        {
            await Assert.That(sentence).EndsWith($"The next start of BrowserAI tries to put that right. BrowserAI's page does it at once, under {PageContent.AppsTitle}, while the app is switched on there.");
        }

        await Assert.That(wrongBinary.StatusSentence()).Contains("which is not this install's BrowserAI");
        await Assert.That(wrongBinary.MayRegister).IsTrue();

        // Another BrowserAI's entry is not replaced, so nothing is offered.
        var foreign = Claude(StateFor(install.Path, server, @"D:\someone\else\current\BrowserAI.Server.exe", RegistrationOwnership.Foreign));

        await Assert.That(foreign.StatusSentence()).Contains("Another BrowserAI is registered with Claude Code at");
        await Assert.That(foreign.StatusSentence()).Contains(@"D:\someone\else");
        await Assert.That(foreign.MayRegister).IsFalse();

        // An app that is not on this PC: said before anything about registration, and about that app only.
        var clientless = ours with { ClientPath = null };

        await Assert.That(clientless.StatusSentence()).Contains("Claude Code was not found on this PC");
        await Assert.That(clientless.MayRegister).IsFalse();

        // A configuration that cannot be read is never taken for "not registered", and nothing is offered on
        // top of it.
        var unreadable = ours with
        {
            UserScope = ours.UserScope with { Unreadable = "'x' is not readable JSON (reading stops at line 1, byte 2), so what is registered there is not known." },
        };

        await Assert.That(unreadable.StatusSentence()).Contains("is not known");
        await Assert.That(unreadable.MayRegister).IsFalse();

        // Registered and switched off in the app, which then starts nothing: both are said.
        var switchedOff = ours with { UserScope = ours.UserScope with { Enabled = false } };

        await Assert.That(switchedOff.StatusSentence()).IsEqualTo("Registered for all your Claude Code projects, and switched off in Claude Code, which does not start it.");
        await Assert.That((ours with { UserScope = ours.UserScope with { Enabled = true } }).StatusSentence()).IsEqualTo(ours.StatusSentence());
    }

    /// <summary>
    /// Which apps there are is RegisterAI's answer, an app this suite never heard of included. With no answer the
    /// state holds no app and the reason.
    /// </summary>
    [Test]
    public async Task TheStateHoldsTheAppsRegisterAiAnswersWithAndTheReasonWhenItGivesNone()
    {
        using var data = await ScratchDirectory.CreateAsync("app-apps-data");

        const string TheirCommand = @"D:\someone\else\current\BrowserAI.exe";

        var tool = new FakeRegisterAi { StatusErrors = { [TestApps.Codex.Key] = "Codex's settings could not all be read." } };

        tool.Knows.Add(TestApps.UnheardApp);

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

        // The sentence the state leads with.
        await Assert.That(root.GetProperty("status").GetString()).IsEqualTo(state.StatusSentence());

        await Assert.That(root.GetProperty("unanswered").ValueKind).IsEqualTo(JsonValueKind.Null);

        // One entry for each app, and nothing about an app at the top level.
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

            // The report names no project, because none is looked for.
            await Assert.That(clients[index].TryGetProperty("projectScope", out _)).IsFalse();
            await Assert.That(clients[index].TryGetProperty("projectDirectory", out _)).IsFalse();
        }

        var first = clients[0];

        await Assert.That(first.GetProperty("clientFound").GetBoolean()).IsTrue();

        var user = first.GetProperty("userScope");

        await Assert.That(user.GetProperty("command").GetString()).IsEqualTo(server);
        await Assert.That(user.GetProperty("ownership").GetString()).IsEqualTo("OursAndPresent");
        await Assert.That(user.GetProperty("unreadable").ValueKind).IsEqualTo(JsonValueKind.Null);

        // Whether the app has it switched on, and what RegisterAI says of the app.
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

        using var said = JsonDocument.Parse(await File.ReadAllTextAsync(unanswered));

        await Assert.That(said.RootElement.GetProperty("clients").GetArrayLength()).IsEqualTo(0);
        await Assert.That(said.RootElement.GetProperty("unanswered").GetString()).IsEqualTo("RegisterAI could not be asked.");
        await Assert.That(said.RootElement.GetProperty("status").GetString()).IsEqualTo("RegisterAI could not be asked.");
    }

    /// <summary>
    /// An app without a name is no app, so such settings cannot be used. The report, which a person makes when something
    /// is wrong, is written all the same and says so.
    /// </summary>
    [Test]
    public async Task SettingsThatNameAnAppWithoutANameAreReportedAsUnreadable()
    {
        using var data = await ScratchDirectory.CreateAsync("app-report-no-name");

        var file = RegistrationSettingsFile.In(data.Path);
        await File.WriteAllTextAsync(file.Where, """{"schemaVersion":1,"setUpIn":{"codex":false,"":false}}""");

        var state = StateFor(data.Path, "server", null, RegistrationOwnership.Absent) with { Settings = await file.ReadAsync() };

        using var report = JsonDocument.Parse(StatusReport.ToUtf8(state, ApartmentState.STA));
        var settings = report.RootElement.GetProperty("settings");

        await Assert.That(settings.TryGetProperty("setUpIn", out _)).IsFalse();
        await Assert.That(settings.GetProperty("unreadable").GetString()).Contains("without a name");
    }

    /// <summary>
    /// A state with the given registration for Claude Code and an unregistered Codex beside it. Two apps, so that
    /// no test passes against a state with one.
    /// </summary>
    private static AppState StateFor(string installRoot, string server, string? registered, RegistrationOwnership ownership) =>
        StateFor(
            installRoot,
            server,
            [
                ClientFor(TestApps.ClaudeCode, registered, ownership),
                ClientFor(TestApps.Codex, null, RegistrationOwnership.Absent),
            ]);

    /// <summary>A state with exactly the given apps.</summary>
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

    /// <summary>One app's state, made here and not read.</summary>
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

    private static ClientState Claude(AppState state) => state.For(TestApps.ClaudeCode.Key);

    private static ClientState Codex(AppState state) => state.For(TestApps.Codex.Key);
}
