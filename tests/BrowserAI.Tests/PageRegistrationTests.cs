// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Immutable;
using System.Text.RegularExpressions;
using BrowserAI.App;
using BrowserAI.App.Page;
using BrowserAI.Interop;
using BrowserAI.Registration;
using BrowserAI.Relay;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// The page that says how each AI app is set up: what it says about each app RegisterAI answers
/// about, which buttons it offers, and what each button does.
/// </summary>
/// <remarks>
/// <para>
/// <b>Q315 a and Q319 b, the maintainer's words verbatim: <i>"Q315 a"</i> and
/// <i>"Q319 b"</i></b>: the tab replaces the configuration window, and no release is
/// cut until it has. This is the window's registration, moved: the per-client state
/// and its actions, and Q309 b's errors. <i>Its set-up in one project, with Q289 b's and
/// Q311's folder picker and Q314 b's sentence about a Codex that predates the install, went
/// on 2026-12-25 (235).</i>
/// </para>
/// <para>
/// <b>The registrar is the product's</b> wherever an arm is about what a click does:
/// <see cref="RegisterAiPageRegistration"/> over <see cref="FakeRegisterAi"/>, a
/// scratch install and a state the arm built, which is the seam the window's session
/// had. Every request goes through the page's own listener and gate over raw HTTP.
/// </para>
/// <para>
/// <i>Corrected 2026-10-11 throughout, by the maintainer's 40 a and 42 a (previously the
/// status page's registration section, in the words "registered" and "Register")</i>: the
/// section is the page behind the home's <i>Your AI apps</i> card, an app is set up,
/// and what the registrar concluded is under <i>Show details</i> beside the page's own
/// sentence. The arms' names keep the registration they are about.
/// </para>
/// <para>
/// <i>Corrected 2026-12-26 throughout (previously one card for each of two apps BrowserAI named)</i>:
/// the apps are RegisterAI's answer, the maintainer's words verbatim: <i>"Registerai then registers
/// everything it supports and reports it if there is any issue. If at a later date we add more
/// providers and harnesses to registerai I do not want to have to change the code of browserai or
/// outlookai other than including the latest registerai."</i> <see cref="TestApps.Unheard"/> stands
/// for one of them.
/// </para>
/// </remarks>
internal sealed partial class PageRegistrationTests
{
    /// <summary>
    /// Each client's section says what that client has, every button names its
    /// client and carries its key, and a state offers only what it allows.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The maintainer's words of 2026-09-24 verbatim: <i>"I easy I want separate
    /// control over system level registration between codex and claude."</i></b> No
    /// button applies to both clients, and the label of the register button follows
    /// the state, as the window's link did.
    /// </para>
    /// <para>
    /// <b>The first run claims the install and nothing else.</b> The 2026-09-24
    /// rendering found the window's first run saying every client had been
    /// registered whatever had happened; the tab says what each client has, read.
    /// </para>
    /// <para>
    /// <i>Added 2026-12-21 by addition, the maintainer's 229:</i> each app's card carries its
    /// switch. Red against a page without it: the card carried none.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EachClientSaysWhatItHasAndEveryButtonNamesItsClient()
    {
        using var install = await ScratchDirectory.CreateAsync("page-registration-state");

        _ = await InstalledLayout.CreateAsync(install.Path);

        var server = InstalledLayout.ServerIn(install.Path);
        var claude = ClientFor(
            TestApps.ClaudeCode,
            server,
            RegistrationOwnership.OursAndPresent,
            toolApproval: ApprovalWords.Approve);
        var registration = new FakeRegistration { State = StateFor(install.Path, server, [claude, ClientFor(TestApps.Codex, null, RegistrationOwnership.Absent), ClientFor(TestApps.Unheard, null, RegistrationOwnership.Absent)]) };

        var apps = registration.State.Clients.Select(client => client.Client).ToList();

        await using var rig = await PageRig.CreateAsync(registration: registration, occasion: Occasion.FirstRun);

        var address = await rig.HandOutAsync();

        // The tab the installer opens is the home, which says the apps were set up and
        // leads to the page that says how.
        var page = await PageRig.GetAsync(address);

        await Assert.That(page.Status).IsEqualTo(200).Because(page.Raw);
        await Assert.That(page.Body).Contains(PageContent.Text(PageContent.FirstRunSentence));
        await Assert.That(page.Body).Contains("href=\"setup?tab=1\"");
        await Assert.That(page.Body).DoesNotContain("has registered itself");

        using var stream = await rig.StreamAsync(address, 1, "setup");

        var html = await StateContainingAsync(stream, "Every new Claude Code conversation can use BrowserAI, in any folder.");

        await Assert.That(html).IsNotNull();
        await Assert.That(html!).Contains("BrowserAI is not set up for your Codex projects.");

        // The set-up button's label follows the state, and each names its app.
        await Assert.That(html).Contains(Button("register", "claude-code", "Set up again for all my Claude Code projects"));

        // ⚠️ Each app's switch, and the one for asking, since 2026-12-21 (229, 231 b, 232 b):
        // removing BrowserAI from all of an app's projects is that app's switch turned off, so no
        // button does it, and what an entry reads about asking is on its app's card. Planted red
        // against the page without the switches.
        await Assert.That(html).Contains(SwitchOf("set-up-in", "Keep BrowserAI set up for all my Claude Code projects", on: true, "claude-code"));
        await Assert.That(html).Contains(SwitchOf("set-up-in", "Keep BrowserAI set up for all my Codex projects", on: true, "codex"));
        await Assert.That(html).Contains(SwitchOf("tools-without-asking", "Let apps use every BrowserAI tool without asking", on: true, client: null));
        await Assert.That(html).Contains(PageContent.Text(SetupContent.ApprovalCovers));
        await Assert.That(html).Contains(PageContent.Text("Claude Code may use every BrowserAI tool without asking."));
        await Assert.That(html).DoesNotContain("Codex may use every BrowserAI tool");
        await Assert.That(html).DoesNotContain("data-action=\"unregister\"");
        await Assert.That(html).Contains(Button("register", "codex", "Set up for all my Codex projects"));
        await Assert.That(html).DoesNotContain("data-action=\"unregister\" data-client=\"codex\"");

        // An app nobody has heard of gets the same card, by its own name and id.
        await Assert.That(html).Contains($"id=\"client-{TestApps.Unheard.Key}\"");
        await Assert.That(html).Contains(SwitchOf("set-up-in", $"Keep BrowserAI set up for all my {TestApps.Unheard.DisplayName} projects", on: true, TestApps.Unheard.Key));
        await Assert.That(html).Contains(Button("register", TestApps.Unheard.Key, $"Set up for all my {TestApps.Unheard.DisplayName} projects"));
        await Assert.That(html).DoesNotContain("id=\"client-deepseek-harness\"").Because("RegisterAI's answer in this arm has no such app");

        // Every registration button carries exactly one client's key, and its label names that client.
        foreach (var (action, client, label) in Buttons(html))
        {
            var named = apps.Single(each => string.Equals(each.Key, client, StringComparison.Ordinal));

            await Assert.That(label).Contains(named.DisplayName).Because($"{action} for {client}");
            await Assert.That(apps.Count(each => label.Contains(each.DisplayName, StringComparison.Ordinal))).IsEqualTo(1);
        }

        // And every app's switch, while the one for asking names none.
        var switches = Switches(html).ToList();

        await Assert.That(switches.Count).IsEqualTo(apps.Count + 1);

        foreach (var (action, client, label) in switches)
        {
            if (action is "tools-without-asking")
            {
                await Assert.That(client).IsEmpty();
                await Assert.That(apps.Count(each => label.Contains(each.DisplayName, StringComparison.Ordinal))).IsEqualTo(0);
                continue;
            }

            var named = apps.Single(each => string.Equals(each.Key, client, StringComparison.Ordinal));

            await Assert.That(label).Contains(named.DisplayName).Because($"{action} for {client}");
            await Assert.That(apps.Count(each => label.Contains(each.DisplayName, StringComparison.Ordinal))).IsEqualTo(1);
        }

        // An app switched off offers no set-up for all its projects, and its switch shows off.
        registration.Settings = new RegistrationSettingsReading(RegistrationSettings.Defaults.With("codex", on: false), null);

        await Assert.That((await rig.ActAsync("""{"action":"read-registration"}""")).Status).IsEqualTo(204);

        html = await StateContainingAsync(stream, "Each start of BrowserAI leaves it out of Codex");

        await Assert.That(html).IsNotNull();
        await Assert.That(html!).Contains(SwitchOf("set-up-in", "Keep BrowserAI set up for all my Codex projects", on: false, "codex"));
        await Assert.That(html).DoesNotContain("data-action=\"register\" data-client=\"codex\"");
        await Assert.That(html).Contains(Button("register", "claude-code", "Set up again for all my Claude Code projects"));

        registration.Settings = new RegistrationSettingsReading(RegistrationSettings.Defaults, null);

        // A foreign entry and an unreadable one offer nothing for that client.
        registration.State = StateFor(
            install.Path,
            server,
            [
                ClientFor(TestApps.ClaudeCode, @"D:\<script>alert(1)</script>\current\BrowserAI.Server.exe", RegistrationOwnership.Foreign),
                ClientFor(TestApps.Codex, server, RegistrationOwnership.OursAndPresent) with
                {
                    UserScope = new RegistrationView("<constructed>", null, RegistrationOwnership.Absent, "What Codex has registered is not known: 'codex mcp list --json' exited 1, saying: unclosed array."),
                },
            ]);

        await Assert.That((await rig.ActAsync("""{"action":"read-registration"}""")).Status).IsEqualTo(204);

        html = await StateContainingAsync(stream, "Another BrowserAI is set up in Claude Code");

        await Assert.That(html).IsNotNull();
        await Assert.That(html!).Contains("exited 1, saying: unclosed array.");

        // What an app's own settings say is text.
        await Assert.That(html).Contains("&lt;script&gt;alert(1)&lt;/script&gt;");
        await Assert.That(html).DoesNotContain("<script>alert(1)</script>");
        await Assert.That(html).DoesNotContain("data-action=\"register\" data-client=");
        await Assert.That(html).DoesNotContain("data-action=\"unregister\" data-client=");

        // A read that fails is one sentence with the raw text under Show details, Q309 b.
        registration.State = null;

        await Assert.That((await rig.ActAsync("""{"action":"read-registration"}""")).Status).IsEqualTo(204);

        html = await StateContainingAsync(stream, "BrowserAI could not read how it is set up.");

        await Assert.That(html).IsNotNull();
        await Assert.That(html!).Contains("<summary id=\"d-read-s\">Show details</summary><pre>The registration could not be read.</pre></details>");
    }

    /// <summary>
    /// A registration button runs the registrar for its own client and says what
    /// happened, an action the page did not offer is refused, and a failure is one
    /// sentence with the registrar's text under Show details.
    /// </summary>
    /// <remarks>
    /// <b>Q309 b, the maintainer's words verbatim: <i>"Q309 b"</i></b>, put to him as
    /// <i>"One plain sentence, with the raw text, or Codex's own first error line,
    /// under "Show details"."</i> The registrar's text carries RegisterAI's error, what
    /// the client printed and the command to run by hand.
    /// <i>Added 2026-12-21 by addition, the maintainer's 229:</i> a set-up for all the projects of
    /// an app switched off is refused. Red against a page that ran it: the request was taken.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AButtonRunsTheRegistrarForItsClientAndAFailureIsOneSentenceWithDetails()
    {
        using var install = await ScratchDirectory.CreateAsync("page-registration-click");
        using var data = await ScratchDirectory.CreateAsync("page-registration-click-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var tool = new FakeRegisterAi();

        tool.Register("claude-code", server);

        var state = StateFor(
            install.Path,
            server,
            [
                ClientFor(TestApps.ClaudeCode, server, RegistrationOwnership.OursAndPresent),
                ClientFor(TestApps.Codex, null, RegistrationOwnership.Absent),
            ]);

        await using var following = FollowerFor(tool, image, data.Path);
        await using var rig = await PageRig.CreateAsync(registration: RegistrarFor(tool, image, state, following));

        var address = await rig.HandOutAsync(PageKind.Setup);

        using var stream = await rig.StreamAsync(address, 1, "setup");

        _ = await PageRig.GetAsync(address);
        await Assert.That(await StateContainingAsync(stream, "Every new Claude Code conversation can use BrowserAI, in any folder.")).IsNotNull();

        // Nothing runs until a button is clicked.
        await Assert.That(tool.Calls.Where(call => call[0] is "register" or "unregister")).IsEmpty();

        // Codex, registered for all projects: RegisterAI is asked about Codex alone,
        // with the explicit flag that rewrites an entry of ours (Q347 a).
        await Assert.That((await rig.ActAsync("""{"action":"register","client":"codex"}""")).Status).IsEqualTo(204);

        var html = await StateContainingAsync(stream, "BrowserAI is set up for all your Codex projects.");

        await Assert.That(html).IsNotNull();
        await Assert.That(html!).Contains(PageContent.Text("A conversation already open in Codex does not see this change. Start a new one."));
        // What the registrar said is under Show details, beside the page's own sentence.
        await Assert.That(html).Contains(PageContent.Text("Registered 'browserai' with Codex"));

        var register = tool.Calls.Single(call => call[0] is "register");

        await Assert.That(FakeRegisterAi.Named(register)).IsEqualTo("codex");
        await Assert.That(register).Contains("--replace");
        await Assert.That(tool.UserEntry("codex")).IsEqualTo(server);
        await Assert.That(tool.UserEntry("claude-code")).IsEqualTo(server);

        // Claude Code, switched off: its entry is removed, Codex's is not touched, and the
        // switch is kept in BrowserAI's settings for every start after it.
        await Assert.That((await rig.ActAsync("""{"action":"set-up-in","client":"claude-code","on":"false"}""")).Status).IsEqualTo(204);
        await Assert.That(await StateContainingAsync(stream, "BrowserAI is no longer set up in Claude Code, and no start of BrowserAI sets it up again.")).IsNotNull();
        await Assert.That(tool.UserEntry("claude-code")).IsNull();
        await Assert.That(tool.UserEntry("codex")).IsEqualTo(server);
        await Assert.That((await following.Settings.ReadAsync()).Settings!.IsSetUpIn("claude-code")).IsFalse();

        // A failure: one sentence, and the registrar's text under Show details.
        tool.Failing.Add("codex");

        await Assert.That((await rig.ActAsync("""{"action":"register","client":"codex"}""")).Status).IsEqualTo(204);

        html = await StateContainingAsync(stream, "BrowserAI could not set itself up in Codex.");

        // A person's press on one app names that app and leaves none out, also with another switched off.
        await Assert.That(FakeRegisterAi.Named(tool.Calls[^1])).IsEqualTo("codex");
        await Assert.That(FakeRegisterAi.LeftOutOf(tool.Calls[^1])).IsEmpty();

        await Assert.That(html).IsNotNull();
        await Assert.That(html!).Contains("<summary id=\"d-note-s\">Show details</summary><pre>");
        await Assert.That(html).Contains(PageContent.Text("codex.exe exited 1 while writing the entry"));

        // Its entry still stands, so the line that adds one is not offered: it would write over it.
        await Assert.That(html).DoesNotContain("mcp add");

        // Where the old entry went before the new one could not be written, the line stands.
        tool.LosingTheEntry.Add("codex");

        await Assert.That((await rig.ActAsync("""{"action":"register","client":"codex"}""")).Status).IsEqualTo(204);

        html = await StateContainingAsync(stream, "codex mcp add browserai");

        await Assert.That(html).IsNotNull();

        // A client the page was not shown, an action the state does not offer, and a
        // request with no client are refused like an unknown action, and run nothing.
        var calls = tool.Calls.Count;

        // A removal for all of an app's projects is its switch, so "unregister" is no action any
        // more (2026-12-21), and a set-up for an app switched off is not offered.
        string[] refused =
        [
            """{"action":"register","client":"cursor"}""",
            """{"action":"unregister","client":"codex"}""",
            """{"action":"register"}""",
            """{"action":"register","client":"claude-code"}""",
            """{"action":"set-up-in","client":"cursor","on":"true"}""",
            """{"action":"set-up-in","client":"codex","on":"maybe"}""",
            """{"action":"tools-without-asking"}""",
            """{"action":"register","client":"codex","command":"calc.exe"}""",
        ];

        foreach (var body in refused[..^1])
        {
            var answer = await rig.ActAsync(body);

            await Assert.That(answer.Status).IsEqualTo(404).Because(body);
            await Assert.That(answer.Body).IsEmpty();
        }

        await Assert.That(tool.Calls.Count).IsEqualTo(calls);

        // A command sent with a register is not read: the registrar composes the one it writes.
        tool.Failing.Clear();

        await Assert.That((await rig.ActAsync(refused[^1])).Status).IsEqualTo(204);
        await Assert.That(await StateContainingAsync(stream, "BrowserAI is set up for all your Codex projects.")).IsNotNull();
        await Assert.That(FakeRegisterAi.Command(tool.Calls[^1])).IsEqualTo(server);
    }

    /// <summary>What a setup page with a setup in one project says or draws, none of which it may.</summary>
    private static readonly string[] SaidOfOneProject = ["in-project", "from-project", "from-a-project", ":pick?", "In one project", "in a project", "folder picker", ".mcp.json"];

    /// <summary>The actions the setup in one project had.</summary>
    private static readonly string[] ActionsOfOneProject = ["register-in-project", "unregister-from-project", "unregister-from-a-project"];

    /// <summary>
    /// The setup page offers no setup in one project: it draws no control for it, takes none of
    /// the three actions it had, reads no link to a folder picker, and says nothing of a project.
    /// </summary>
    /// <remarks>
    /// <b>Removed 2026-12-25, the maintainer's words verbatim:</b> <i>"I'd like to simplyfy
    /// registerai and remove the capability to configure individual projects."</i>, and
    /// <i>"235*"</i>. Every fault is collected before the assertion, so that a red names each
    /// part that came back. <b>Red against the page as it was</b>, drawn with buttons and with
    /// links: it carried every one of the words below, answered 204 to a set-up in one project
    /// and to a removal from one, and read both links to the folder picker.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheSetupPageOffersNoSetupInOneProject()
    {
        const string Scheme = "browserai-test";

        using var install = await ScratchDirectory.CreateAsync("page-registration-no-project");

        _ = await InstalledLayout.CreateAsync(install.Path);

        var server = InstalledLayout.ServerIn(install.Path);
        var state = StateFor(
            install.Path,
            server,
            [
                ClientFor(TestApps.ClaudeCode, server, RegistrationOwnership.OursAndPresent),
                ClientFor(TestApps.Codex, null, RegistrationOwnership.Absent),
            ]);

        // Drawn with buttons, and drawn with links, as an install's page is.
        List<string> faults =
        [
            .. await OneProjectFaultsAsync(state, scheme: null),
            .. await OneProjectFaultsAsync(state, Scheme),
            .. ActionsOfOneProject
                .Where(action => PageLinks.Parse($"{Scheme}:pick?action={action}&client=codex&t={PageGate.NewToken()}", Scheme) is not null)
                .Select(action => $"a link to the folder picker for {action} is read as one"),
        ];

        await Assert.That(string.Join("; ", faults)).IsEmpty();
    }

    /// <summary>What one setup page has of a setup in one project.</summary>
    /// <param name="state">What every app has set up.</param>
    /// <param name="scheme">The link scheme the page is drawn with, or <see langword="null"/> for buttons.</param>
    /// <returns>One sentence per fault.</returns>
    private static async Task<IReadOnlyList<string>> OneProjectFaultsAsync(AppState state, string? scheme)
    {
        await using var rig = await PageRig.CreateAsync(registration: new FakeRegistration { State = state }, facts: facts => facts with { LinkScheme = scheme });

        var address = await rig.HandOutAsync(PageKind.Setup);

        using var stream = await rig.StreamAsync(address, 1, "setup");

        _ = await PageRig.GetAsync(address);

        var html = await StateContainingAsync(stream, "Every new Claude Code conversation can use BrowserAI, in any folder.");

        await Assert.That(html).IsNotNull();

        // The control: the page did draw what it offers, for all projects.
        await Assert.That(html!).Contains(Button("register", "codex", "Set up for all my Codex projects"));

        var drawn = scheme is null ? "buttons" : "links";
        var faults = SaidOfOneProject
            .Where(gone => html!.Contains(gone, StringComparison.OrdinalIgnoreCase))
            .Select(gone => $"the page drawn with {drawn} carries '{gone}'")
            .ToList();

        foreach (var action in ActionsOfOneProject)
        {
            foreach (var client in TestApps.All)
            {
                var status = (await rig.ActAsync($$"""{"action":"{{action}}","client":"{{client.Key}}"}""")).Status;

                if (status is not 404)
                {
                    faults.Add($"{action} for {client.Key} answered {status} on the page drawn with {drawn}");
                }
            }
        }

        return faults;
    }

    /// <summary>
    /// While one set-up runs the page says so and offers no other, and a click it no longer
    /// shows, for either client, is taken and runs nothing.
    /// </summary>
    /// <remarks>
    /// <i>Previously <c>WhileThePickerIsOpenThePageSaysSoAndRunsNoOtherRegistration</c></i>,
    /// which held a set-up in one project at Windows' folder picker until 2026-12-25, when
    /// both went (235). The refusal is the page's own, so a set-up held at the registrar
    /// shows it too.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task WhileOneSetUpRunsThePageSaysSoAndRunsNoOther()
    {
        using var install = await ScratchDirectory.CreateAsync("page-registration-held");

        _ = await InstalledLayout.CreateAsync(install.Path);

        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = new FakeRegistration
        {
            State = StateFor(
                install.Path,
                InstalledLayout.ServerIn(install.Path),
                [
                    ClientFor(TestApps.ClaudeCode, null, RegistrationOwnership.Absent),
                    ClientFor(TestApps.Codex, null, RegistrationOwnership.Absent),
                ]),
            Held = held,
        };

        await using var rig = await PageRig.CreateAsync(registration: registration);

        var address = await rig.HandOutAsync(PageKind.Setup);

        using var stream = await rig.StreamAsync(address, 1, "setup");

        _ = await PageRig.GetAsync(address);
        await Assert.That(await StateContainingAsync(stream, "Set up for all my Claude Code projects")).IsNotNull();

        await Assert.That((await rig.ActAsync("""{"action":"register","client":"claude-code"}""")).Status).IsEqualTo(204);

        var waiting = await StateContainingAsync(stream, "Setting up BrowserAI in Claude Code.");

        await Assert.That(waiting).IsNotNull();
        await Assert.That(waiting!).DoesNotContain("data-action=\"register");

        // The registrar is asked from the set-up's own task, a moment after the page says so.
        await Assert.That(await WaitForAsync(() => registration.Actions.Count is 1)).IsTrue();

        foreach (var client in registration.State!.Clients.Select(client => client.Client))
        {
            await Assert.That((await rig.ActAsync($$"""{"action":"register","client":"{{client.Key}}"}""")).Status).IsEqualTo(204);
        }

        await Assert.That(registration.Actions.Count).IsEqualTo(1);

        // Let go, the set-up that was running ends, and it alone.
        registration.Held = null;
        held.SetResult();

        await Assert.That(await StateContainingAsync(stream, "BrowserAI is set up for all your Claude Code projects.")).IsNotNull();

        // One more click once nothing is running, so that anything the refused clicks had
        // started would have finished by the time the actions are read.
        await Assert.That((await rig.ActAsync("""{"action":"register","client":"codex"}""")).Status).IsEqualTo(204);
        await Assert.That(await StateContainingAsync(stream, "BrowserAI is set up for all your Codex projects.")).IsNotNull();
        await Assert.That(string.Join("; ", registration.Actions.Select(action => $"{action.Verb} {action.Client}"))).IsEqualTo("register claude-code; register codex");
    }

    /// <summary>
    /// Each switch is followed at once: the one for asking takes back or asks for the approval in
    /// every app whose entry differs; an app's own switch removes or sets up its entry, and a start after it keeps that.
    /// </summary>
    /// <remarks>
    /// <b>The maintainer's words of 2026-12-21, verbatim:</b> <i>"231 I want this true for
    /// everything RegisterAI registers. All mcp servers all tools, all projects."</i>
    /// <i>Previously <c>TheSwitchesAreFollowedAtOnceAndAProjectSetUpCarriesTheApproval</c></i>,
    /// which also held the approval of a project set up from the page, until that setup went on
    /// 2026-12-25 (235).
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheSwitchesAreFollowedAtOnceAndAStartKeepsThem()
    {
        using var install = await ScratchDirectory.CreateAsync("page-registration-switches");
        using var data = await ScratchDirectory.CreateAsync("page-registration-switches-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var tool = new FakeRegisterAi();

        tool.Register("claude-code", server);
        tool.Register("codex", server);
        tool.Approvals["codex"] = ApprovalWords.Approve;
        tool.Claude.Allows = true;

        var state = StateFor(
            install.Path,
            server,
            [
                ClientFor(TestApps.ClaudeCode, server, RegistrationOwnership.OursAndPresent, toolApproval: ApprovalWords.Approve),
                ClientFor(TestApps.Codex, server, RegistrationOwnership.OursAndPresent, toolApproval: ApprovalWords.Approve),
            ]);

        await using var following = FollowerFor(tool, image, data.Path);
        await using var rig = await PageRig.CreateAsync(registration: RegistrarFor(tool, image, state, following));

        var address = await rig.HandOutAsync(PageKind.Setup);

        using var stream = await rig.StreamAsync(address, 1, "setup");

        _ = await PageRig.GetAsync(address);
        await Assert.That(await StateContainingAsync(stream, "Codex may use every BrowserAI tool without asking.")).IsNotNull();

        // Switched off: the approval is taken out of both apps' settings, in one run.
        await Assert.That((await rig.ActAsync("""{"action":"tools-without-asking","on":"false"}""")).Status).IsEqualTo(204);

        var html = await StateContainingAsync(stream, "BrowserAI took its approval out of every app's settings that had one.");

        await Assert.That(html).IsNotNull();
        await Assert.That(html!).Contains(SwitchOf("tools-without-asking", "Let apps use every BrowserAI tool without asking", on: false, client: null));

        var taken = Changes(tool);

        await Assert.That(taken.Count).IsEqualTo(1);
        await Assert.That(FakeRegisterAi.Named(taken[0])).IsEmpty();
        await Assert.That(FakeRegisterAi.Option(taken[0], ApprovalWords.Option)).IsEqualTo(ApprovalWords.Unset);
        await Assert.That(tool.Approvals.ContainsKey("codex")).IsFalse();
        await Assert.That(tool.Claude.Allows).IsFalse();
        await Assert.That(await File.ReadAllTextAsync(following.Settings.Where)).Contains("\"toolsWithoutAsking\": \"off\"");

        // Switched on: asked for again where the entry differs.
        await Assert.That((await rig.ActAsync("""{"action":"tools-without-asking","on":"true"}""")).Status).IsEqualTo(204);
        await Assert.That(await StateContainingAsync(stream, "Every app BrowserAI is set up in may use its tools without asking, unless a rule in that app's own settings says otherwise.")).IsNotNull();
        await Assert.That(FakeRegisterAi.Named(Changes(tool)[^1])).IsEmpty();
        await Assert.That(FakeRegisterAi.Option(Changes(tool)[^1], ApprovalWords.Option)).IsEqualTo(ApprovalWords.Approve);
        await Assert.That(tool.Approvals.GetValueOrDefault("codex")).IsEqualTo(ApprovalWords.Approve);
        await Assert.That(tool.Claude.Word).IsEqualTo(ApprovalWords.Approve);

        // An app switched off loses its entry, a start after it leaves it out, and switched on
        // again it is set up with the approval.
        await Assert.That((await rig.ActAsync("""{"action":"set-up-in","client":"codex","on":"false"}""")).Status).IsEqualTo(204);
        await Assert.That(await StateContainingAsync(stream, "BrowserAI is no longer set up in Codex, and no start of BrowserAI sets it up again.")).IsNotNull();
        await Assert.That(tool.UserEntry("codex")).IsNull();

        var changes = Changes(tool).Count;
        var start = await following.FollowAsync(RegistrationIntent.Start);

        await Assert.That(start.Wrote).IsFalse();
        await Assert.That(Changes(tool).Count).IsEqualTo(changes + 1).Because("a start registers every app but the one that is off, in one run");
        await Assert.That(FakeRegisterAi.Named(Changes(tool)[^1])).IsEmpty();
        await Assert.That(FakeRegisterAi.LeftOutOf(Changes(tool)[^1])).IsEqualTo("codex");
        await Assert.That(tool.UserEntry("codex")).IsNull();

        await Assert.That((await rig.ActAsync("""{"action":"set-up-in","client":"codex","on":"true"}""")).Status).IsEqualTo(204);
        await Assert.That(await StateContainingAsync(stream, "BrowserAI is set up for all your Codex projects, and each start of BrowserAI keeps it that way.")).IsNotNull();
        await Assert.That(tool.UserEntry("codex")).IsEqualTo(server);
        await Assert.That(FakeRegisterAi.Option(Changes(tool)[^1], ApprovalWords.Option)).IsEqualTo(ApprovalWords.Approve);
    }

    /// <summary>
    /// The state that says what a switch did shows the switch turned, also when the entries had
    /// nothing to change.
    /// </summary>
    /// <remarks>
    /// Red against a page that said it before it read the settings again: the state with the
    /// sentence still showed the switch as it was.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheStateThatSaysWhatASwitchDidShowsItTurned()
    {
        using var install = await ScratchDirectory.CreateAsync("page-registration-turned");
        using var data = await ScratchDirectory.CreateAsync("page-registration-turned-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var tool = new FakeRegisterAi();

        // No app has an entry, and every app but Codex is switched off, so no switch has anything to change.
        await RegistrationSettingsFile.In(data.Path).WriteAsync(RegistrationSettings.Defaults.With("claude-code", on: false).With("deepseek-harness", on: false) with { ToTakeOut = [] });

        var state = StateFor(
            install.Path,
            server,
            [
                ClientFor(TestApps.ClaudeCode, null, RegistrationOwnership.Absent),
                ClientFor(TestApps.Codex, null, RegistrationOwnership.Absent),
            ]);

        await using var following = FollowerFor(tool, image, data.Path);
        await using var rig = await PageRig.CreateAsync(registration: RegistrarFor(tool, image, state, following));

        var address = await rig.HandOutAsync(PageKind.Setup);

        using var stream = await rig.StreamAsync(address, 1, "setup");

        _ = await PageRig.GetAsync(address);
        await Assert.That(await StateContainingAsync(stream, "Keep BrowserAI set up for all my Codex projects")).IsNotNull();

        // Codex switched off, with no entry to remove.
        await Assert.That((await rig.ActAsync("""{"action":"set-up-in","client":"codex","on":"false"}""")).Status).IsEqualTo(204);

        var html = await StateContainingAsync(stream, "BrowserAI was not set up in Codex, and no start of BrowserAI sets it up now.");

        await Assert.That(html).IsNotNull();
        await Assert.That(html!).Contains(SwitchOf("set-up-in", "Keep BrowserAI set up for all my Codex projects", on: false, "codex"));

        // The approval switched off, with no approval to take back.
        await Assert.That((await rig.ActAsync("""{"action":"tools-without-asking","on":"false"}""")).Status).IsEqualTo(204);

        html = await StateContainingAsync(stream, "BrowserAI took its approval out of every app's settings that had one.");

        await Assert.That(html).IsNotNull();
        await Assert.That(html!).Contains(SwitchOf("tools-without-asking", "Let apps use every BrowserAI tool without asking", on: false, client: null));

        // One register each, which left every app out, and one unregister for the app just switched off
        // and no other. None wrote an entry.
        await Assert.That(string.Join(" | ", Changes(tool).Select(static call => $"{call[0]} {FakeRegisterAi.LeftOutOf(call)}{FakeRegisterAi.Named(call)}")))
            .IsEqualTo("register claude-code codex deepseek-harness | unregister codex | register claude-code codex deepseek-harness");
        await Assert.That(TestApps.All.All(app => tool.UserEntry(app.Key) is null)).IsTrue();
    }

    /// <summary>
    /// A switch turned while the apps are being read ends in the state after the change: the read
    /// under way answers what was there before it, and another follows.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> Red against a page that dropped a read asked for during another: the
    /// answer from before the change stood as the newest, with the app set up and its switch on.
    /// The page's clock is moved before the held read is let go, so the arm knows by the moment a
    /// read ended which one the page shows.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AReadUnderWayWhenASwitchIsTurnedIsNotWhatThePageEndsWith()
    {
        using var install = await ScratchDirectory.CreateAsync("page-registration-overtaken");

        var server = InstalledLayout.ServerIn(install.Path);
        var before = StateFor(install.Path, server, [ClientFor(TestApps.Codex, server, RegistrationOwnership.OursAndPresent)]);
        var after = StateFor(install.Path, server, [ClientFor(TestApps.Codex, null, RegistrationOwnership.Absent)]);
        var registration = new FakeRegistration { State = before };

        // The change is made in Codex while the read is held, and then its pass is over.
        registration.Follow = _ =>
        {
            registration.State = after;
            return Followed(DateTimeOffset.UnixEpoch, new RegistrationReport(RegistrationStatus.Unregistered, "Removed from Codex.", null, null), TestApps.Codex);
        };

        await using var rig = await PageRig.CreateAsync(registration: registration);

        var address = await rig.HandOutAsync(PageKind.Setup);

        using var stream = await rig.StreamAsync(address, 1, "setup");

        _ = await PageRig.GetAsync(address);
        await Assert.That(await StateContainingAsync(stream, "Every new Codex conversation can use BrowserAI, in any folder.")).IsNotNull();

        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        registration.ReadHeld = held;
        await Assert.That((await rig.ActAsync("""{"action":"read-registration"}""")).Status).IsEqualTo(204);
        await Assert.That(await WaitForAsync(() => registration.ReadsHeld is not 0)).IsTrue();
        registration.ReadHeld = null;

        await Assert.That((await rig.ActAsync("""{"action":"set-up-in","client":"codex","on":"false"}""")).Status).IsEqualTo(204);
        await Assert.That(await StateContainingAsync(stream, "BrowserAI is no longer set up in Codex, and no start of BrowserAI sets it up again.")).IsNotNull();

        rig.Clock.Advance(TimeSpan.FromMilliseconds(1));

        var now = rig.Clock.GetUtcNow();

        held.SetResult();
        await Assert.That(await WaitForAsync(() => rig.Page.View(PageKind.Setup).Registration?.ReadAt == now)).IsTrue();

        var shown = rig.Page.View(PageKind.Setup).Registration!;

        await Assert.That(shown.State!.Clients.Single().UserScope.Ownership).IsEqualTo(RegistrationOwnership.Absent)
            .Because("the page ended with what a read from before the change answered");
        await Assert.That(shown.Settings!.Value.Settings!.IsSetUpIn("codex")).IsFalse();
        await Assert.That(await StateContainingAsync(stream, "BrowserAI is not set up for your Codex projects.")).IsNotNull();
    }

    /// <summary>
    /// A start's pass that changes an entry while the page's very first read is under way is
    /// followed by another read.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> A person's start opens the page beside the background's own first
    /// pass, so the two meet there. Red against a page that read again after a pass only where a
    /// read had ended before: the app showed as it was before the pass.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task APassThatChangesAnEntryDuringTheFirstReadIsReadAgain()
    {
        using var install = await ScratchDirectory.CreateAsync("page-registration-first-read");

        var server = InstalledLayout.ServerIn(install.Path);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = new FakeRegistration
        {
            State = StateFor(install.Path, server, [ClientFor(TestApps.Codex, null, RegistrationOwnership.Absent)]),
            ReadHeld = held,
        };

        await using var rig = await PageRig.CreateAsync(registration: registration);

        _ = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Setup));
        await Assert.That(await WaitForAsync(() => registration.ReadsHeld is not 0)).IsTrue();
        registration.ReadHeld = null;

        // The pass sets Codex up after the read has asked about it.
        registration.State = StateFor(install.Path, server, [ClientFor(TestApps.Codex, server, RegistrationOwnership.OursAndPresent)]);
        registration.RaiseFollowed(Followed(DateTimeOffset.UnixEpoch, new RegistrationReport(RegistrationStatus.Registered, "Registered with Codex.", null, null), TestApps.Codex));

        held.SetResult();
        await Assert.That(await WaitForAsync(() => rig.Page.View(PageKind.Setup).Registration is not null)).IsTrue();
        await Assert.That(rig.Page.View(PageKind.Setup).Registration!.State!.Clients.Single().UserScope.Ownership).IsEqualTo(RegistrationOwnership.OursAndPresent)
            .Because("the page ended with what a read from before the pass answered");
    }

    /// <summary>
    /// A removal that failed when a switch was turned off is said at once, stands on that app's card
    /// in RegisterAI's words with the line that makes it by hand, and is gone from the card once a
    /// start has made it.
    /// </summary>
    /// <remarks>
    /// <b>The maintainer's 16 b of 2026-12-27</b>: BrowserAI takes the entry out itself, so what keeps
    /// it from doing so is BrowserAI's to say. Red against runs that made no <c>unregister</c> after a
    /// register that left the app out: the note said the entry was not removed and no card said why.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ARemovalThatFailedStandsOnTheAppsCardUntilAStartHasMadeIt()
    {
        const string Why = "codex.exe exited 1 while removing the entry, saying: the fake client failed.";

        using var install = await ScratchDirectory.CreateAsync("page-registration-removal");
        using var data = await ScratchDirectory.CreateAsync("page-registration-removal-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var tool = new FakeRegisterAi { Failing = { "codex" } };

        foreach (var app in TestApps.All)
        {
            tool.Register(app.Key, server);
        }

        await using var following = FollowerFor(tool, image, data.Path);
        await using var rig = await PageRig.CreateAsync(registration: new RegisterAiPageRegistration(tool, image, () => Task.FromResult(readNow()), NullLogger.Instance, following));

        var address = await rig.HandOutAsync(PageKind.Setup);

        using var stream = await rig.StreamAsync(address, 1, "setup");

        _ = await PageRig.GetAsync(address);
        await Assert.That(await StateContainingAsync(stream, "Keep BrowserAI set up for all my Codex projects")).IsNotNull();
        await Assert.That((await rig.ActAsync("{\"action\":\"set-up-in\",\"client\":\"codex\",\"on\":\"false\"}")).Status).IsEqualTo(204);

        var html = await StateContainingAsync(stream, "BrowserAI could not remove itself from Codex.");

        await Assert.That(html).IsNotNull();

        var card = CardOf(html!, "codex");

        await Assert.That(card).Contains(PageContent.Text(Why));
        await Assert.That(card).Contains("<code>codex mcp remove browserai</code>");
        await Assert.That(card).Contains(SwitchOf("set-up-in", "Keep BrowserAI set up for all my Codex projects", on: false, "codex"));
        await Assert.That(CardOf(html!, "claude-code")).DoesNotContain("app-said warn");

        // A start that can: the entry goes, and so does what was said.
        tool.Failing.Clear();

        _ = await following.FollowAsync(RegistrationIntent.Start);
        html = await StateContainingAsync(stream, "BrowserAI is not set up for your Codex projects.");

        await Assert.That(html).IsNotNull();
        await Assert.That(CardOf(html!, "codex")).DoesNotContain(PageContent.Text(Why));
        await Assert.That(tool.UserEntry("codex")).IsNull();
        await Assert.That(tool.UserEntry("claude-code")).IsEqualTo(server);

        // Each app as its entry reads at that moment.
        AppState readNow() => StateFor(
            install.Path,
            server,
            [.. TestApps.All.Select(app => ClientFor(app, tool.UserEntry(app.Key), tool.UserEntry(app.Key) is null ? RegistrationOwnership.Absent : RegistrationOwnership.OursAndPresent))]);
    }

    /// <summary>
    /// An approval that could not be taken out stands on the app's card, in RegisterAI's words, while
    /// the app reads as having no entry: until a start has taken it out, and not only until the app
    /// is read again. The line to run by hand stands only while the app reads as it needs.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-27</b>, for the exit code 6 of an <c>unregister</c>. Red against the card that
    /// judged a switched-off app by its entry alone, which said nothing once the entry was gone, and
    /// against the card that offered the line whatever the app read.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnApprovalThatStayedBehindStandsOnTheCardUntilAStartHasTakenItOut()
    {
        const string Why = "While it is there, Claude Code runs the tools of a server named 'browserai' without asking.";

        using var install = await ScratchDirectory.CreateAsync("page-registration-approval-stays");
        using var data = await ScratchDirectory.CreateAsync("page-registration-approval-stays-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var tool = new FakeRegisterAi();

        tool.Register("claude-code", server);
        (tool.Claude.Allows, tool.Claude.WriteProblem) = (true, "it is read-only");

        await using var following = FollowerFor(tool, image, data.Path);
        await using var rig = await PageRig.CreateAsync(registration: new RegisterAiPageRegistration(tool, image, () => Task.FromResult(readNow()), NullLogger.Instance, following));

        var address = await rig.HandOutAsync(PageKind.Setup);

        using var stream = await rig.StreamAsync(address, 1, "setup");

        _ = await PageRig.GetAsync(address);
        await Assert.That(await StateContainingAsync(stream, "Every new Claude Code conversation can use BrowserAI, in any folder.")).IsNotNull();
        await Assert.That((await rig.ActAsync("{\"action\":\"set-up-in\",\"client\":\"claude-code\",\"on\":\"false\"}")).Status).IsEqualTo(204);

        var html = await StateContainingAsync(stream, "BrowserAI is not set up for your Claude Code projects.");

        await Assert.That(html).IsNotNull();
        await Assert.That(tool.UserEntry("claude-code")).IsNull();
        await Assert.That(CardOf(html!, "claude-code")).Contains(PageContent.Text(Why));

        // A start that cannot either: it asked again, and it still stands there.
        _ = await following.FollowAsync(RegistrationIntent.Start);

        await Assert.That(tool.Verbs[^1]).IsEqualTo("unregister");
        await Assert.That(following.Last!.For("claude-code")!.Report.Status).IsEqualTo(RegistrationStatus.NothingToUnregister);
        await Assert.That(SetupContent.AppCard(readNow().Clients[0], (await following.Settings.ReadAsync()).Settings, new AppSaid(following.Last!.At, RegistrationIntent.Start, following.Last!.For("claude-code")!.Report), following.Last!.At, offerActions: true)).Contains(PageContent.Text(Why));

        // One that can: the approval goes, and so does what was said.
        tool.Claude.WriteProblem = null;

        var done = await following.FollowAsync(RegistrationIntent.Start);

        await Assert.That(done.Wrote).IsTrue();
        await Assert.That(tool.Claude.Allows).IsFalse();

        do
        {
            html = await StateContainingAsync(stream, "BrowserAI is not set up for your Claude Code projects.");
        }
        while (html is not null && CardOf(html, "claude-code").Contains(PageContent.Text(Why), StringComparison.Ordinal));

        await Assert.That(html).IsNotNull();

        // The line of a change that failed, by what the app reads now.
        var at = new DateTimeOffset(2026, 12, 27, 14, 3, 22, TimeSpan.Zero);
        var failed = new AppSaid(at, RegistrationIntent.Settings, new RegistrationReport(RegistrationStatus.Failed, "All of it.", null, server, Error: "It failed.", Manual: "the line"));
        var on = RegistrationSettings.Defaults;
        var off = on.With("codex", on: false);

        foreach (var (what, client, settings, offered) in new (string, ClientState, RegistrationSettings?, bool)[]
        {
            ("no entry, and it is to be set up", ClientFor(TestApps.Codex, null, RegistrationOwnership.Absent), on, true),
            ("an entry of ours that is to be repaired", ClientFor(TestApps.Codex, server, RegistrationOwnership.OursAndStale), on, false),
            ("another program's entry", ClientFor(TestApps.Codex, server, RegistrationOwnership.Foreign), on, false),
            ("not readable, and it is to be set up", unread(), on, false),
            ("an entry of ours that is to go", ClientFor(TestApps.Codex, server, RegistrationOwnership.OursAndPresent), off, true),
            ("not readable, and it is to go", unread(), off, true),
            ("no entry any more, and it is to go", ClientFor(TestApps.Codex, null, RegistrationOwnership.Absent), off, false),
            ("settings that cannot be read", ClientFor(TestApps.Codex, null, RegistrationOwnership.Absent), null, false),
        })
        {
            await Assert.That(SetupContent.Said(client, settings, failed, at).Any(static said => said.Command is "the line")).IsEqualTo(offered).Because(what);
        }

        ClientState unread()
        {
            var client = ClientFor(TestApps.Codex, null, RegistrationOwnership.Absent);

            return client with { UserScope = client.UserScope with { Unreadable = "It is not readable." } };
        }

        AppState readNow() => StateFor(
            install.Path,
            server,
            [ClientFor(TestApps.ClaudeCode, tool.UserEntry("claude-code"), tool.UserEntry("claude-code") is null ? RegistrationOwnership.Absent : RegistrationOwnership.OursAndPresent, toolApproval: ApprovalWords.Approve)]);
    }

    /// <summary>One app's card out of a page.</summary>
    private static string CardOf(string html, string key)
    {
        var start = html.IndexOf($"id=\"client-{key}\"", StringComparison.Ordinal);

        return html[start..html.IndexOf("</article>", start, StringComparison.Ordinal)];
    }

    /// <summary>
    /// A start's pass that could not make the apps follow the settings is said on the page, as
    /// it ends, with its reason under Show details; a pass that could is not.
    /// </summary>
    /// <remarks>
    /// <b>A start is never held up by its pass</b>, so what it could not do is a page state and a
    /// line in the log. Red against a page that did not listen for the pass's end: the state
    /// streamed after it carried no sentence about it.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AStartsPassThatCouldNotFollowTheSettingsIsSaidOnThePage()
    {
        using var install = await ScratchDirectory.CreateAsync("page-registration-followed");

        _ = await InstalledLayout.CreateAsync(install.Path);

        var server = InstalledLayout.ServerIn(install.Path);
        var registration = new FakeRegistration
        {
            State = StateFor(
                install.Path,
                server,
                [
                    ClientFor(TestApps.ClaudeCode, server, RegistrationOwnership.OursAndPresent),
                    ClientFor(TestApps.Codex, server, RegistrationOwnership.OursAndPresent, toolApproval: ApprovalWords.None),
                ]),
        };

        await using var rig = await PageRig.CreateAsync(registration: registration);

        var address = await rig.HandOutAsync(PageKind.Setup);

        using var stream = await rig.StreamAsync(address, 1, "setup");

        _ = await PageRig.GetAsync(address);

        var html = await StateContainingAsync(stream, "Codex's settings give BrowserAI no approval, so Codex asks as its own settings say.");

        await Assert.That(html).IsNotNull();
        await Assert.That(html!).Contains(PageContent.Text("BrowserAI could not read whether Claude Code asks before it uses a BrowserAI tool."));
        await Assert.That(html).DoesNotContain("did not make the apps follow these settings");

        registration.RaiseFollowed(new FollowOutcome(RegistrationIntent.Start, DateTimeOffset.Now, "BrowserAI is stopping, so nothing was set up or removed.", [], Wrote: false));

        html = await StateContainingAsync(stream, "BrowserAI did not make the apps follow these settings.");

        await Assert.That(html).IsNotNull();
        await Assert.That(html!).Contains("<summary id=\"d-followed-s\">Show details</summary><pre>BrowserAI is stopping, so nothing was set up or removed.</pre>");

        // A pass that could not do all of it for one app names that app, and RegisterAI's words stand
        // on its card, not folded (2026-12-26; previously the card pointed at its folded details).
        registration.RaiseFollowed(Followed(DateTimeOffset.Now, NotSet(RegistrationStatus.AlreadyRegistered, null, "RegisterAI's own words.")));

        html = await StateContainingAsync(stream, ": RegisterAI's own words.");

        await Assert.That(html).IsNotNull();
        await Assert.That(html!).Contains("BrowserAI could not make Claude Code follow these settings.");
        await Assert.That(html).DoesNotContain("could not make Claude Code and Codex");

        // And one that says nothing of any app says why once.
        registration.RaiseFollowed(new FollowOutcome(RegistrationIntent.Start, DateTimeOffset.Now, null, [], Wrote: true, "RegisterAI gave no answer: it did not start."));

        html = await StateContainingAsync(stream, "BrowserAI could not make your apps follow these settings.");

        await Assert.That(html).IsNotNull();
        await Assert.That(html!).Contains("<summary id=\"d-problem-s\">Show details</summary><pre>RegisterAI gave no answer: it did not start.</pre>");
    }

    /// <summary>
    /// What an app's entry reads about asking is one sentence on its card for an entry of this
    /// install's, and none for an app with no such entry or none found.
    /// </summary>
    /// <remarks>
    /// The readings are RegisterAI 1.0.0's, and the same words mean the same in both apps:
    /// <c>approve</c>, <c>none</c>, <c>ask</c>, <c>deny</c>, another word of the app's own, and
    /// nothing where the app's settings could not be read. Red against a sentence that took any
    /// word for an approval. <i>Corrected 2026-12-25 (previously "The four readings are RegisterAI
    /// 0.4.0's", nothing being what it said of Claude Code, whose approval it did not read)</i>:
    /// red against the card of that day, which called <c>ask</c> a word of Claude Code's own and
    /// said RegisterAI does not report whether it asks.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnEntrysApprovalReadingIsOneSentenceOnItsCard()
    {
        const string Server = @"C:\Users\someone\AppData\Local\BrowserAI.app\current\BrowserAI.exe";

        var off = RegistrationSettings.Defaults with { ToolsWithoutAsking = ToolsWithoutAsking.Off };

        // Each at once, so that a red run names every sentence that reads wrong.
        using (Assert.Multiple())
        {
            foreach (var who in TestApps.All.Append(TestApps.Unheard))
            {
                var app = who.DisplayName;

                foreach (var (word, sentence) in new (string? Word, string Sentence)[]
                {
                    (ApprovalWords.Approve, $"{app} may use every BrowserAI tool without asking."),
                    (ApprovalWords.None, $"{app}'s settings give BrowserAI no approval, so {app} asks as its own settings say."),
                    (ApprovalWords.Ask, $"A rule in {app}'s own settings makes {app} ask before every BrowserAI tool. Take it out there to use them without asking."),
                    ("prompt", $"{app}'s entry for BrowserAI sets its approval to 'prompt', a word of {app}'s own."),
                    (null, $"BrowserAI could not read whether {app} asks before it uses a BrowserAI tool."),
                })
                {
                    await Assert.That(SetupContent.ApprovalSentence(ClientFor(who, Server, RegistrationOwnership.OursAndPresent, toolApproval: word), RegistrationSettings.Defaults)).IsEqualTo(sentence);
                    await Assert.That(SetupContent.ApprovalSentence(ClientFor(who, Server, RegistrationOwnership.OursAndStale, toolApproval: word), settings: null)).IsEqualTo(sentence);
                }

                // Under the switch off, asking is what the person asked for, so nothing is to be taken out.
                await Assert.That(SetupContent.ApprovalSentence(ClientFor(who, Server, RegistrationOwnership.OursAndPresent, toolApproval: ApprovalWords.Ask), off))
                    .IsEqualTo($"A rule in {app}'s own settings makes {app} ask before every BrowserAI tool.");

                // And an app that uses the tools without asking then is said to: DeepSeek Harness has no
                // setting for it and always does. Added 2026-12-26; red against the sentence that said it
                // "may", as though the switch allowed it.
                await Assert.That(SetupContent.ApprovalSentence(ClientFor(who, Server, RegistrationOwnership.OursAndPresent, toolApproval: ApprovalWords.Approve), off))
                    .IsEqualTo($"{app} still uses every BrowserAI tool without asking, although that is switched off here.");
            }
        }

        await Assert.That(SetupContent.ApprovalSentence(ClientFor(TestApps.Codex, null, RegistrationOwnership.Absent, toolApproval: ApprovalWords.Approve), RegistrationSettings.Defaults)).IsNull();
        await Assert.That(SetupContent.ApprovalSentence(ClientFor(TestApps.Codex, @"D:\else\current\BrowserAI.exe", RegistrationOwnership.Foreign, toolApproval: ApprovalWords.Approve), RegistrationSettings.Defaults)).IsNull();
        await Assert.That(SetupContent.ApprovalSentence(ClientFor(TestApps.Codex, Server, RegistrationOwnership.OursAndPresent, clientPath: null, toolApproval: ApprovalWords.Approve), RegistrationSettings.Defaults)).IsNull();
    }

    /// <summary>
    /// An approval the last pass could not set, take out or read is said on the app's card in
    /// RegisterAI's own words with the time, not folded; an approval that reads as the switch says
    /// is not, whatever that pass said.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-25 for RegisterAI 1.0.0</b>, whose advice <c>settings-not-set</c> says
    /// why Claude Code's settings.json could not be read or written. Red against the card that read
    /// only the entry's word: it gave no reason. <i>Corrected 2026-12-26 (previously the words stood
    /// under the card's details)</i>: red against that card, whose words were inside its
    /// <c>details</c>.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnApprovalThatCouldNotBeSetOrTakenOutIsSaidOnTheCardWithRegisterAisWords()
    {
        const string Server = @"C:\Users\someone\AppData\Local\BrowserAI.app\current\BrowserAI.exe";
        const string Why = "Claude Code's approval of this server's tools was not written: another program held the file for 2 s. The server's entry is not affected by that.";

        var at = new DateTimeOffset(2026, 12, 25, 14, 3, 22, TimeSpan.Zero);
        var on = RegistrationSettings.Defaults;
        var off = on with { ToolsWithoutAsking = ToolsWithoutAsking.Off };

        foreach (var (settings, word, said) in new[]
        {
            (on, ApprovalWords.None, true),
            (off, ApprovalWords.Approve, true),
            (on, null, true),
            (on, ApprovalWords.Approve, false),
            (off, ApprovalWords.None, false),
        })
        {
            var client = ClientFor(TestApps.ClaudeCode, Server, RegistrationOwnership.OursAndPresent, toolApproval: word);
            var html = SetupContent.AppCard(client, settings, SaidAt(at, NotSet(RegistrationStatus.AlreadyRegistered, word, Why)), at, offerActions: true);
            var line = PageContent.Text($"At {PageWords.Clock(at)}: {Why}");
            var because = $"{word ?? "nothing"} with the switch {(settings == off ? "off" : "on")}";

            using (Assert.Multiple())
            {
                await Assert.That(html.Contains(line, StringComparison.Ordinal)).IsEqualTo(said).Because(because);

                // The error and the advice hold the same words, which are said once.
                await Assert.That(html.Split(PageContent.Text(Why)).Length - 1).IsEqualTo(said ? 1 : 0).Because(because);

                if (said)
                {
                    await Assert.That(html.IndexOf(line, StringComparison.Ordinal)).IsLessThan(html.IndexOf("<details", StringComparison.Ordinal)).Because("it is not folded");
                }
            }
        }
    }

    /// <summary>
    /// What RegisterAI says about an app stands on that app's card, whatever the app and the code:
    /// its error, each advice, and the line that makes a failed change by hand. Nothing stands there
    /// twice, and what a pass said goes once the app reads as asked.
    /// </summary>
    /// <remarks>
    /// <b>The maintainer's words of 2026-12-26, verbatim:</b> <i>"Registerai then registers everything
    /// it supports and reports it if there is any issue."</i> Red against the card that knew two codes
    /// and folded their words: an advice of another code was on no card, open or folded.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task WhatRegisterAiSaysOfAnyAppStandsOnItsCard()
    {
        const string Server = @"C:\Users\someone\AppData\Local\BrowserAI.app\current\BrowserAI.exe";

        var at = new DateTimeOffset(2026, 12, 25, 14, 3, 22, TimeSpan.Zero);
        var clock = PageWords.Clock(at);
        var settings = RegistrationSettings.Defaults;
        var app = TestApps.Unheard;
        var fine = ClientFor(app, Server, RegistrationOwnership.OursAndPresent, toolApproval: ApprovalWords.Approve);

        using (Assert.Multiple())
        {
            // Read now: the error first, then each advice, of a code this build has never met too.
            await Assert.That(string.Join('\n', Lines(fine with { Error = "It read half.", Advice = [new ToolAdvice("of-a-later-registerai", "Do this."), new ToolAdvice("entry-disabled", "It is switched off.")] }, settings, null, at)))
                .IsEqualTo("warn It read half.\ninfo Do this.\ninfo It is switched off.");

            // An entry nobody could read says so in RegisterAI's words.
            await Assert.That(string.Join('\n', Lines(fine with { UserScope = new RegistrationView("<constructed>", null, RegistrationOwnership.Absent, "'x' is not readable.") }, settings, null, at)))
                .IsEqualTo("warn 'x' is not readable.");

            // A failed change: the error, and the line to run by hand as a command of its own.
            var failed = new RegistrationReport(RegistrationStatus.Failed, "All of it.", @"C:\quietly.exe", Server, Advice: [new ToolAdvice("another", "Close it first.")], Error: "It said no.", Manual: "quietly add browserai");
            var absent = ClientFor(app, null, RegistrationOwnership.Absent);

            await Assert.That(string.Join('\n', Lines(absent, settings, SaidAt(at, failed), at)))
                .IsEqualTo($"warn At {clock}: It said no.\ninfo At {clock}: Close it first.\ninfo To make that change by hand, run: quietly add browserai");
            await Assert.That(SetupContent.AppCard(absent, settings, SaidAt(at, failed), at, offerActions: true)).Contains("run: <code>quietly add browserai</code></p>");

            // No line to run where the app has no command for it.
            await Assert.That(Lines(absent, settings, SaidAt(at, failed with { Manual = null }), at).Count).IsEqualTo(2);

            // Once the app reads as asked, what failed before is over.
            await Assert.That(string.Join('\n', Lines(fine, settings, SaidAt(at, failed), at))).IsEqualTo($"info At {clock}: Close it first.");

            // The same words from the reading and from the pass stand there once.
            await Assert.That(Lines(absent with { Error = "It said no." }, settings, SaidAt(at, failed with { Advice = [], Manual = null }), at).Count).IsEqualTo(1);

            // The pass's words that begin with the reading's stand there once, whole.
            await Assert.That(string.Join('\n', Lines(absent with { Error = "'x' is not readable." }, settings, SaidAt(at, failed with { Error = "'x' is not readable. Nothing was changed.", Advice = [], Manual = null }), at)))
                .IsEqualTo($"warn At {clock}: 'x' is not readable. Nothing was changed.");

            // On another day the date stands before the time.
            await Assert.That(Lines(absent, settings, SaidAt(at, failed with { Advice = [], Manual = null }), at.AddDays(2)).Single()).Contains($" {clock}: It said no.");

            // A start that changed an entry says when it is seen, in the page's words, and a click does
            // not: its own note does.
            var written = new RegistrationReport(RegistrationStatus.Registered, "Registered.", null, null, ApprovalWords.Approve, [new ToolAdvice(AdviceCodes.RestartSession, "Start a new thread to use it.")]);

            await Assert.That(string.Join('\n', Lines(fine, settings, SaidAt(at, written, RegistrationIntent.Start), at)))
                .IsEqualTo($"info At {clock}: This start of BrowserAI changed its entry in {app.DisplayName}. A conversation already open in {app.DisplayName} does not see this change. Start a new one.");
            await Assert.That(Lines(fine, settings, SaidAt(at, written), at)).IsEmpty();

            // An app without a setting for asking says so while the switch is off, and it is no problem.
            var always = ClientFor(TestApps.DeepSeek, Server, RegistrationOwnership.OursAndPresent, toolApproval: ApprovalWords.Approve);
            var off = settings with { ToolsWithoutAsking = ToolsWithoutAsking.Off };
            var unset = NotSet(RegistrationStatus.AlreadyRegistered, ApprovalWords.Approve, "DeepSeek Harness has no setting for that.", problem: false);

            await Assert.That(string.Join('\n', Lines(always, off, SaidAt(at, unset), at))).IsEqualTo($"info At {clock}: DeepSeek Harness has no setting for that.");
            await Assert.That(SetupContent.AppCard(always, off, SaidAt(at, unset), at, offerActions: true)).DoesNotContain("still uses every BrowserAI tool");
            await Assert.That(SetupContent.AppCard(always, off, null, at, offerActions: true)).Contains("DeepSeek Harness still uses every BrowserAI tool without asking, although that is switched off here.");
        }
    }

    /// <summary>
    /// What RegisterAI's sentences on a card say already is not said in BrowserAI's own beside them:
    /// whose entry it is, that it is switched off, which rule asks or refuses, and that the app could
    /// not be read. What theirs do not say stays.
    /// </summary>
    /// <remarks>
    /// Red against the card of the morning of 2026-12-26, which said each of these twice once
    /// RegisterAI wrote its sentences for the person who reads them.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task WhatRegisterAiSaysOnACardIsNotSaidInOursAsWell()
    {
        const string Server = @"C:\Users\someone\AppData\Local\BrowserAI.app\current\BrowserAI.exe";
        const string Other = @"D:\another\BrowserAI.app\current\BrowserAI.exe";
        const string Theirs = "RegisterAI's own words.";

        var at = new DateTimeOffset(2026, 12, 26, 14, 3, 22, TimeSpan.Zero);
        var app = TestApps.Unheard;
        var name = app.DisplayName;
        var on = RegistrationSettings.Defaults;
        var off = on with { ToolsWithoutAsking = ToolsWithoutAsking.Off };
        var refused = new RegistrationReport(RegistrationStatus.Refused, "All of it.", null, null, Error: Theirs);
        var notSet = NotSet(RegistrationStatus.AlreadyRegistered, null, Theirs, problem: false);
        var problem = NotSet(RegistrationStatus.AlreadyRegistered, null, Theirs);
        var foreign = ClientFor(app, Other, RegistrationOwnership.Foreign);
        var setUp = $"BrowserAI is set up for all your {name} projects.";
        var works = $"Every new {name} conversation can use BrowserAI, in any folder.";
        var faults = new List<string>();

        (string What, ClientState Client, RegistrationSettings Settings, RegistrationReport? Last, string? Sentence, string? Approval)[] cases =
        [
            ("an app whose settings could not be read, which the reading says", unread(Theirs), on, null, null, null),
            ("an app whose settings could not be read, and a start that changed nothing for it", unread(Theirs), on, new RegistrationReport(RegistrationStatus.Refused, "All of it.", null, null, Error: Theirs + " Nothing was changed."), null, null),
            ("an app whose settings could not be read, no reason given", unread(string.Empty), on, null, $"BrowserAI cannot tell how {name} is set up.", null),
            ("another program's entry, refused by the last start", foreign, on, refused, $"BrowserAI is not set up for your {name} projects.", null),
            ("another program's entry, nothing said of it", foreign, on, null, $"Another BrowserAI is set up in {name}, at {Other}. Nothing here changes it.", null),
            ("another program's entry, in an app that is switched off", foreign, on.With(app.Key, on: false), refused, $"Another BrowserAI is set up in {name}, at {Other}. Nothing here changes it.", null),
            ("an entry that is switched off, which the reading says", advised(ours(ApprovalWords.Approve, enabled: false), AdviceCodes.EntryDisabled), on, null, setUp, $"{name} may use every BrowserAI tool without asking."),
            ("an entry that is switched off, nothing said of it", ours(ApprovalWords.Approve, enabled: false), on, null, $"BrowserAI is set up for all your {name} projects, but its entry is switched off in {name}, so {name} does not start it.", $"{name} may use every BrowserAI tool without asking."),
            ("a rule that refuses, which the last set-up says", ours(ApprovalWords.Deny), on, notSet, setUp, null),
            ("an organisation's rule that refuses, which the reading says", advised(ours(ApprovalWords.Deny), AdviceCodes.ApprovalOverridden), on, null, setUp, null),
            ("a rule that refuses, nothing said of it", ours(ApprovalWords.Deny), on, null, $"BrowserAI is set up for all your {name} projects, but {name} offers none of its tools.", $"A rule in {name}'s own settings refuses every BrowserAI tool. BrowserAI never takes such a rule out, so take it out there to use BrowserAI in {name}."),
            ("a rule that asks, which the last set-up says", ours(ApprovalWords.Ask), on, notSet, works, null),
            ("an approval that could not be read, which the reading says", ours(null) with { Error = Theirs }, on, null, works, null),
            ("an approval that could not be read, nothing said of it", ours(null), on, null, works, $"BrowserAI could not read whether {name} asks before it uses a BrowserAI tool."),
            ("no approval, which the last set-up says", ours(ApprovalWords.None), on, problem, works, $"{name}'s settings give BrowserAI no approval, so {name} asks as its own settings say."),
            ("an app that never asks, which the last start says", ours(ApprovalWords.Approve), off, notSet, works, null),
            ("an app that never asks, nothing said of it", ours(ApprovalWords.Approve), off, null, works, $"{name} still uses every BrowserAI tool without asking, although that is switched off here."),
            ("a project's rule that wins there, which the reading says", advised(ours(ApprovalWords.Approve), AdviceCodes.ApprovalOverridden), on, null, works, $"{name} may use every BrowserAI tool without asking."),
        ];

        foreach (var (what, client, settings, last, sentence, approval) in cases)
        {
            var card = SetupContent.AppCard(client, settings, last is null ? null : SaidAt(at, last), at, offerActions: false);
            var expected = $"</div>\n{(sentence is null ? string.Empty : $"<p>{PageContent.Text(sentence)}</p>\n")}{(approval is null ? string.Empty : $"<p class=\"approval-line\">{PageContent.Text(approval)}</p>\n")}";
            var theirs = (last is not null && settings.IsSetUpIn(app.Key)) || client.Error is not null || client.Advice.Count > 0 || client.UserScope.Unreadable is { Length: > 0 };

            if (!card.Contains(expected + (theirs ? "<div class=\"app-said" : string.Empty), StringComparison.Ordinal) || card.Contains(PageContent.Text(Theirs), StringComparison.Ordinal) != theirs)
            {
                faults.Add($"{what}: {card[..Math.Min(card.Length, 900)]}");
            }
        }

        await Assert.That(faults).IsEmpty().Because(string.Join(Environment.NewLine, faults));

        ClientState ours(string? approval, bool? enabled = null)
        {
            var client = ClientFor(app, Server, RegistrationOwnership.OursAndPresent, toolApproval: approval);

            return client with { UserScope = client.UserScope with { Enabled = enabled } };
        }

        static ClientState advised(ClientState client, string code) => client with { Advice = [new ToolAdvice(code, Theirs)] };

        ClientState unread(string why)
        {
            var client = ClientFor(app, null, RegistrationOwnership.Absent);

            return client with { UserScope = client.UserScope with { Unreadable = why } };
        }
    }

    /// <summary>
    /// The page says what RegisterAI is, once, where its name can stand in a sentence; and what
    /// RegisterAI says of a call it did not understand, which names its options, stands folded under
    /// the details and nowhere else on any page.
    /// </summary>
    /// <remarks>
    /// RegisterAI's exit code 2 is for the program that calls it. Red against a page that wrote the
    /// reason into the sentence, and against the title without its last sentence.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ACallRegisterAiDidNotUnderstandStandsUnderTheDetailsAndNowhereElse()
    {
        const string Usage = "no-such-option is not an option of this command.";

        using var install = await ScratchDirectory.CreateAsync("page-registration-usage");
        using var data = await ScratchDirectory.CreateAsync("page-registration-usage-data");

        var at = new DateTimeOffset(2026, 12, 26, 14, 3, 22, TimeSpan.Zero);
        var image = await InstalledLayout.CreateAsync(install.Path);
        var well = new FakeRegisterAi();
        var usage = new FakeRegisterAi
        {
            Answer = new ToolRun(2, $$"""{"tool":"registerai","version":"1.0.0","schema":1,"verb":null,"dryRun":false,"exitCode":2,"error":"{{Usage}}","server":null,"results":[]}""", string.Empty, TimedOut: false, null),
        };
        var followed = await SettingsRegistration.FollowAsync(RegistrationIntent.Start, image, usage, data.Path, ScratchLogonTasks.AppId, "9.9.9", NullLogger.Instance);
        var note = RegistrationNotes.For(await McpRegistrar.ApplyAsync(apps: null, RegistrationIntent.Settings, image, usage, NullLogger.Instance), TestApps.Codex);

        await Assert.That(followed.Problem).Contains(Usage);
        await Assert.That(note.Details).Contains(Usage);

        foreach (var (reads, kept) in new[] { (await AppState.ReadAsync(usage, data.Path), "d-unanswered"), (await AppState.ReadAsync(well, data.Path), "d-problem") })
        {
            var view = ViewOf(ClientFor(TestApps.Codex, null, RegistrationOwnership.Absent), new RegistrationSettingsReading(RegistrationSettings.Defaults, null), at) with
            {
                Followed = followed,
                Note = note,
                Registration = new RegistrationSnapshot(at, reads, Settings: new RegistrationSettingsReading(RegistrationSettings.Defaults, null)),
            };

            foreach (var kind in Enum.GetValues<PageKind>())
            {
                var html = PageContent.Fragment(view, kind, 1, Occasion.Ordinary, at);

                await Assert.That(WithoutDetails().Replace(html, string.Empty)).DoesNotContain("no-such-option").Because($"{kind}, {kept}");

                if (kind is PageKind.Setup)
                {
                    await Assert.That(html).Contains($"id=\"{kept}\"");
                    await Assert.That(html).Contains("no-such-option");
                    await Assert.That(html.Split("BrowserAI writes those entries with RegisterAI, a small program that comes with it.").Length - 1).IsEqualTo(1);
                }
            }
        }
    }

    /// <summary>
    /// When RegisterAI gives no answer the setup page has no card, says so once, with the reason
    /// folded, and keeps the settings that name no app; the home's card says the same.
    /// </summary>
    /// <remarks>Red against a page that drew a card for each app of a list of its own, all of them unknown.</remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task WithNoAnswerFromRegisterAiThePageHasNoCardsAndSaysSoOnce()
    {
        const string Why = "BrowserAI could not ask RegisterAI at 'C:\\x\\RegisterAI.exe' what is registered: it did not start.";

        using var install = await ScratchDirectory.CreateAsync("page-registration-unanswered");

        _ = await InstalledLayout.CreateAsync(install.Path);

        var state = StateFor(install.Path, InstalledLayout.ServerIn(install.Path), []) with { Unanswered = Why };

        await using var rig = await PageRig.CreateAsync(registration: new FakeRegistration { State = state });

        var address = await rig.HandOutAsync(PageKind.Setup);

        using var stream = await rig.StreamAsync(address, 1, "setup");

        _ = await PageRig.GetAsync(address);

        var html = await StateContainingAsync(stream, SetupContent.NoAnswer);

        await Assert.That(html).IsNotNull();
        await Assert.That(html!.Split(PageContent.Text(SetupContent.NoAnswer)).Length - 1).IsEqualTo(1);
        await Assert.That(html).Contains($"<summary id=\"d-unanswered-s\">Show details</summary><pre>{PageContent.Text(Why)}</pre>");
        await Assert.That(html).DoesNotContain("app-card");
        await Assert.That(html).DoesNotContain("data-action=\"register\"");
        await Assert.That(html).Contains("data-action=\"tools-without-asking\"");

        using var home = await rig.StreamAsync(await rig.HandOutAsync(), 2);

        await Assert.That(await StateContainingAsync(home, "BrowserAI could not read how your AI apps are set up.")).IsNotNull();
    }

    /// <summary>
    /// Settings that cannot be read are said on the setup page with the way out: a button that puts
    /// them back to their defaults, what the defaults are, that the file is kept, and the folder it
    /// is in; and settings that can be read bring none of it.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> No start writes over such a file and the page offers no switch
    /// while it stands, so a page that named no way out left the apps as they were for good. Red
    /// against that page: it named neither the file nor its folder. <i>Corrected the same day
    /// (previously the page said which file to delete, and had no button)</i>, by the maintainer's
    /// words on <see cref="SetupContent.StartOver"/>.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task SettingsThatCannotBeReadAreSaidWithTheWayOut()
    {
        const string Why = @"'C:\data\settings.json' cannot be used as BrowserAI's settings: it is not JSON.";
        const string Folder = " data-action=\"open-folder\" data-folder=\"data\">";
        const string Reset = " data-action=\"reset-settings\">Reset to defaults</button>";

        var at = new DateTimeOffset(2026, 12, 28, 9, 30, 0, TimeSpan.Zero);
        var client = ClientFor(TestApps.Codex, null, RegistrationOwnership.Absent);
        var unread = ViewOf(client, new RegistrationSettingsReading(null, Why), at);

        var broken = PageContent.Fragment(unread, PageKind.Setup, 1, Occasion.Ordinary, at);

        await Assert.That(broken).Contains(PageContent.Text(Why));
        await Assert.That(broken).DoesNotContain("data-action=\"tools-without-asking\"");
        await Assert.That(broken).Contains(PageContent.Text(SetupContent.StartOver));
        await Assert.That(broken).Contains(Folder);
        await Assert.That(broken).Contains(Reset);

        // The words themselves, read before the click: what the defaults are, and what becomes of the file.
        await Assert.That(SetupContent.StartOver).Contains("sets itself up right away in every AI app it finds, also one you had switched off, and those apps may use its tools without asking you");
        await Assert.That(SetupContent.StartOver).Contains("The file it cannot read is kept");

        // One change at a time, as with every other control of the page.
        await Assert.That(PageContent.Fragment(unread with { Registering = "Setting BrowserAI up." }, PageKind.Setup, 1, Occasion.Ordinary, at)).DoesNotContain(Reset);

        var well = PageContent.Fragment(ViewOf(client, new RegistrationSettingsReading(RegistrationSettings.Defaults, null), at), PageKind.Setup, 1, Occasion.Ordinary, at);

        await Assert.That(well).DoesNotContain(PageContent.Text(SetupContent.StartOver));
        await Assert.That(well).DoesNotContain(Folder);
        await Assert.That(well).DoesNotContain(Reset);
    }

    /// <summary>
    /// A click on <i>Reset to defaults</i> keeps the file that could not be read under a name with
    /// the date and time, sets every app up at once by the defaults, and says what happened and
    /// where the file is; and with settings that can be read there is no reset to ask for.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28</b>, the maintainer's words verbatim: <i>"260.5 would it not be better to
    /// offer the user to reset to defaults? we are talking about browserai settings right? what
    /// settings even are there?"</i> Red without the pass that follows the reset: no RegisterAI ran,
    /// and the apps stayed as they were until BrowserAI's next start.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AResetKeepsTheUnreadableFileAndSetsEveryAppUpAtOnce()
    {
        const string Broken = "{ \"schemaVersion\": 1, \"toolsWithoutAsking\": \"off\", \"setUpIn\": { \"codex\": \"off\"";

        using var install = await ScratchDirectory.CreateAsync("page-registration-reset");
        using var data = await ScratchDirectory.CreateAsync("page-registration-reset-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var tool = new FakeRegisterAi();

        tool.Register("claude-code", server);

        var state = StateFor(
            install.Path,
            server,
            [
                ClientFor(TestApps.ClaudeCode, server, RegistrationOwnership.OursAndPresent),
                ClientFor(TestApps.Codex, null, RegistrationOwnership.Absent),
            ]);

        await using var following = FollowerFor(tool, image, data.Path);

        await File.WriteAllTextAsync(following.Settings.Where, Broken);

        await using var rig = await PageRig.CreateAsync(registration: RegistrarFor(tool, image, state, following));

        var address = await rig.HandOutAsync(PageKind.Setup);

        using var stream = await rig.StreamAsync(address, 1, "setup");

        _ = await PageRig.GetAsync(address);
        await Assert.That(await StateContainingAsync(stream, SetupContent.StartOver)).IsNotNull();
        await Assert.That(Changes(tool)).IsEmpty();

        await Assert.That((await rig.ActAsync("""{"action":"reset-settings"}""")).Status).IsEqualTo(204);

        var html = await StateContainingAsync(stream, "BrowserAI's settings are back to their defaults.");

        await Assert.That(html).IsNotNull();

        // Kept, whole, under a name that says what it is and when; and nothing in its old place.
        var kept = Directory.GetFiles(data.Path, "settings*");

        await Assert.That(kept.Length).IsEqualTo(1);
        await Assert.That(KeptName().IsMatch(Path.GetFileName(kept[0]))).IsTrue().Because(kept[0]);
        await Assert.That(await File.ReadAllTextAsync(kept[0])).IsEqualTo(Broken);
        await Assert.That(html!).Contains(PageContent.Text($"The file it could not read is kept as {kept[0]}."));

        // Every app, the one the file had switched off as well, in one run and with the approval.
        var changes = Changes(tool);

        await Assert.That(changes.Count).IsEqualTo(1);
        await Assert.That(changes[0][0]).IsEqualTo("register");
        await Assert.That(FakeRegisterAi.Named(changes[0])).IsEmpty();
        await Assert.That(FakeRegisterAi.LeftOutOf(changes[0])).IsEmpty();
        await Assert.That(tool.UserEntry("codex")).IsEqualTo(server);
        await Assert.That(tool.Approvals.GetValueOrDefault("codex")).IsEqualTo(ApprovalWords.Approve);
        await Assert.That(html!).Contains(PageContent.Text("BrowserAI is set up in Claude Code, Codex and DeepSeek Harness."));

        // The switches are back, on, and the way out is gone.
        await Assert.That(html!).Contains(SwitchOf("tools-without-asking", "Let apps use every BrowserAI tool without asking", on: true, client: null));
        await Assert.That(html!).DoesNotContain("data-action=\"reset-settings\"");

        await Assert.That((await rig.ActAsync("""{"action":"reset-settings"}""")).Status).IsEqualTo(404)
            .Because("settings that can be read are changed by their switches");
        await Assert.That(Directory.GetFiles(data.Path, "settings*").Length).IsEqualTo(1);
        await Assert.That(Changes(tool).Count).IsEqualTo(1);
    }

    /// <summary>
    /// A file that a program holds open, or that this account may not move, stays where it is with
    /// a sentence on the page that says so and no app changed; and one that can be read again by
    /// the time of the click is a person's settings, and stays theirs.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> Red for the second half against a reset that did not read the file
    /// again: it moved settings that were good and set up the app they switch off.
    /// </remarks>
    /// <param name="stopped">What keeps the file from being moved: <c>held</c> or <c>denied</c>.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments("held")]
    [Arguments("denied")]
    public async Task AResetThatCannotMoveTheFileSaysSoAndOneThatCanBeReadAgainIsLeftAlone(string stopped)
    {
        const string Broken = "{ \"schemaVersion\": 1, \"setUpIn\": { \"codex\": \"maybe\" } }\n";

        using var install = await ScratchDirectory.CreateAsync("page-registration-no-reset");
        using var data = await ScratchDirectory.CreateAsync("page-registration-no-reset-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var tool = new FakeRegisterAi();
        var state = StateFor(install.Path, server, [ClientFor(TestApps.Codex, null, RegistrationOwnership.Absent)]);

        await using var following = FollowerFor(tool, image, data.Path);

        var settings = following.Settings;

        await File.WriteAllTextAsync(settings.Where, Broken);

        await using var rig = await PageRig.CreateAsync(registration: RegistrarFor(tool, image, state, following));

        var address = await rig.HandOutAsync(PageKind.Setup);

        using var stream = await rig.StreamAsync(address, 1, "setup");

        _ = await PageRig.GetAsync(address);
        await Assert.That(await StateContainingAsync(stream, SetupContent.StartOver)).IsNotNull();

        using (stopped is "held"
            ? (IDisposable)new FileStream(settings.Where, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 0, FileOptions.Asynchronous)
            : DirectoryDenial.Apply(data.Path, System.Security.AccessControl.FileSystemRights.CreateFiles, System.Security.AccessControl.InheritanceFlags.None, System.Security.AccessControl.PropagationFlags.None))
        {
            await Assert.That((await rig.ActAsync("""{"action":"reset-settings"}""")).Status).IsEqualTo(204);

            var html = await StateContainingAsync(stream, "BrowserAI could not move the file settings.json out of the way, so nothing was reset. Another program may have it open, or your Windows account may not move it.");

            await Assert.That(html).IsNotNull();
            await Assert.That(html!).Contains("data-action=\"reset-settings\"").Because("it can be tried again");
        }

        await Assert.That(await File.ReadAllTextAsync(settings.Where)).IsEqualTo(Broken);
        await Assert.That(Directory.GetFiles(data.Path, "settings*").Length).IsEqualTo(1);
        await Assert.That(Changes(tool)).IsEmpty();

        // Put right by hand, with the page still showing the read before that.
        await settings.WriteAsync(RegistrationSettings.Defaults.With("codex", on: false));

        await Assert.That((await rig.ActAsync("""{"action":"reset-settings"}""")).Status).IsEqualTo(204);

        var readable = await StateContainingAsync(stream, "BrowserAI can read its settings again, so it reset nothing. What you chose still holds.");

        await Assert.That(readable).IsNotNull();
        await Assert.That(readable!).DoesNotContain("data-action=\"reset-settings\"");
        await Assert.That((await settings.ReadAsync()).Settings?.IsSetUpIn("codex")).IsFalse();
        await Assert.That(Directory.GetFiles(data.Path, "settings*").Length).IsEqualTo(1);
        await Assert.That(Changes(tool)).IsEmpty();
    }

    /// <summary>
    /// What the last pass could not do is said with its date once the day it ran on has gone by, and
    /// with the time alone on that day.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> BrowserAI runs for days, and a bare time reads as today. Red against
    /// the time alone.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task WhatAPassCouldNotDoOnAnotherDayIsSaidWithItsDate()
    {
        var now = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
        var client = ClientFor(TestApps.Codex, null, RegistrationOwnership.Absent);

        foreach (var at in new[] { now, now.AddDays(-2) })
        {
            var view = ViewOf(client, new RegistrationSettingsReading(RegistrationSettings.Defaults, null), now) with
            {
                Followed = new FollowOutcome(RegistrationIntent.Start, at, "It was in the way.", [], Wrote: false),
            };
            var html = PageContent.Fragment(view, PageKind.Setup, 1, Occasion.Ordinary, now);
            var local = at.ToLocalTime();
            var when = local.ToString(at == now ? "HH:mm" : "yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

            await Assert.That(html).Contains($"At {when}, BrowserAI did not make the apps follow these settings.");
        }
    }

    /// <summary>
    /// The folded details of an app whose settings could not be read do not say that they have no
    /// entry for BrowserAI, which nobody knows.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> Red against details that said so of every app without a command read.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheDetailsOfAnAppNobodyCouldReadDoNotSayItHasNoEntry()
    {
        const string None = "Its settings have no entry for BrowserAI.";
        const string Unknown = "BrowserAI could not read whether its settings have an entry for BrowserAI.";

        var at = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
        var absent = ClientFor(TestApps.Codex, null, RegistrationOwnership.Absent);

        foreach (var (client, said, unsaid) in new[] { (absent, None, Unknown), (absent with { UserScope = absent.UserScope with { Unreadable = "Not JSON." } }, Unknown, None) })
        {
            var card = CardOf(PageContent.Fragment(ViewOf(client, new RegistrationSettingsReading(RegistrationSettings.Defaults, null), at), PageKind.Setup, 1, Occasion.Ordinary, at), "codex");

            await Assert.That(card).Contains(said);
            await Assert.That(card).DoesNotContain(unsaid);
        }
    }

    /// <summary>
    /// A set-up that failed is one notice on the home page, with the way to the app's card, and a
    /// warning on the app's line there and on its card; and nothing else is: not an app that has
    /// its entry by now, an approval that did not take, a rule of the person's, an app they
    /// switched off, one that is not on this PC, or one nothing was tried for.
    /// </summary>
    /// <remarks>
    /// Red against the home that read "Not set up" for it and counted nothing, seen 2026-12-26 on a
    /// page drawn with four apps; and each direction with its condition taken out. <i>Added
    /// 2026-12-28 by addition:</i> an app that is switched off and holds another install's entry, which
    /// the home counted as needing the person, and one that is switched off and still holds an old
    /// entry of ours, whose notice offered a repair the setup page does not have.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ASetUpThatFailedIsANoticeOnTheHomePageAndNothingElseIs()
    {
        const string Server = @"C:\Users\someone\AppData\Local\BrowserAI.app\current\BrowserAI.exe";

        var at = new DateTimeOffset(2026, 12, 26, 14, 3, 22, TimeSpan.Zero);
        var app = TestApps.Unheard;
        var name = app.DisplayName;
        var failed = new RegistrationReport(RegistrationStatus.Failed, "All of it.", @"C:\quietly.exe", Server, Error: "It said no.");
        var refused = NotSet(RegistrationStatus.Updated, ApprovalWords.None, "It did not keep it.");
        var absent = ClientFor(app, null, RegistrationOwnership.Absent);
        var foreign = ClientFor(app, @"C:\elsewhere\BrowserAI.exe", RegistrationOwnership.Foreign);
        var stale = ClientFor(app, @"C:\gone\BrowserAI.exe", RegistrationOwnership.OursAndStale);
        var on = RegistrationSettings.Defaults;
        var off = on.With(app.Key, on: false);
        var faults = new List<string>();

        (string What, ClientState Client, RegistrationSettings? Settings, FollowOutcome? Pass, AppSaid? SetUp, string? Line)[] cases =
        [
            ("a pass that failed", absent, on, Followed(at, failed, app), null, "Setup failed"),
            ("a set-up on its card that failed after a pass", absent, on, Followed(at, refused, app), SaidAt(at.AddMinutes(1), failed), "Setup failed"),
            ("a set-up on its card that worked after a failed pass, not read back yet", absent, on, Followed(at, failed, app), SaidAt(at.AddMinutes(1), new RegistrationReport(RegistrationStatus.Registered, "Registered.", null, null)), null),
            ("an entry that is there by now", ClientFor(app, Server, RegistrationOwnership.OursAndPresent, toolApproval: ApprovalWords.Approve), on, Followed(at, failed, app), null, null),
            ("an approval that did not take", ClientFor(app, Server, RegistrationOwnership.OursAndPresent, toolApproval: ApprovalWords.None), on, Followed(at, refused, app), null, null),
            ("a rule of the person's that refuses the tools", ClientFor(app, Server, RegistrationOwnership.OursAndPresent, toolApproval: ApprovalWords.Deny), on, Followed(at, refused, app), null, null),
            ("an app that is switched off", absent, off, Followed(at, failed, app), null, null),
            ("another install's entry in an app that is switched off", foreign, off, Followed(at, refused, app), null, null),
            ("settings nobody could read", absent, null, Followed(at, failed, app), null, null),
            ("an app that is not on this PC", ClientFor(app, null, RegistrationOwnership.Absent, clientPath: null), on, Followed(at, failed, app), null, null),
            ("an app nothing was tried for", absent, on, null, null, null),
        ];

        foreach (var (what, client, settings, pass, setUp, line) in cases)
        {
            var view = ViewOf(client, new RegistrationSettingsReading(settings, settings is null ? "Not JSON." : null), at) with
            {
                Followed = pass,
                SetUps = setUp is null ? [] : ImmutableDictionary<string, AppSaid>.Empty.Add(app.Key, setUp),
                Tab = 1,
            };
            var home = PageContent.Fragment(view, PageKind.Status, view.Tab, Occasion.Ordinary, at);
            var card = PageContent.Fragment(view, PageKind.Setup, view.Tab, Occasion.Ordinary, at);
            var notices = OverviewContent.NeedsYou(view);

            if (line is null)
            {
                if (notices.Count is not 0 || home.Contains("Setup failed", StringComparison.Ordinal) || card.Contains("Setup failed", StringComparison.Ordinal))
                {
                    faults.Add($"{what}: said to have failed");
                }

                continue;
            }

            var state = $"<span class=\"state warn\">{PageIcons.Of("warn")}{line}</span>";
            var expected = PageContent.Notice(
                "warn",
                $"BrowserAI could not set itself up in {name}",
                $"{name} cannot use BrowserAI until it is set up. The next start of BrowserAI tries again.",
                PageContent.LinkButton("l-notice-" + app.Key, PageContent.Route(PageKind.Setup, view.Tab), "See the setup"),
                alert: true);

            if (notices.Count is not 1 || notices[0] != expected || !home.Contains(expected, StringComparison.Ordinal))
            {
                faults.Add($"{what}: no such notice on the home page");
            }

            if (!home.Contains("1 thing needs you", StringComparison.Ordinal))
            {
                faults.Add($"{what}: not counted in the headline");
            }

            if (!home.Contains(state, StringComparison.Ordinal))
            {
                faults.Add($"{what}: its line on the home page does not say so");
            }

            if (!card.Contains(state, StringComparison.Ordinal))
            {
                faults.Add($"{what}: its card does not say so");
            }
        }

        // Settings of the app's that nobody can read keep the notice they had: whether there is an
        // entry is what is not known.
        var unreadable = absent with { UserScope = absent.UserScope with { Unreadable = "Not JSON." } };
        var kept = OverviewContent.NeedsYou(ViewOf(unreadable, new RegistrationSettingsReading(on, null), at) with { Followed = Followed(at, failed, app) });

        if (kept.Count is not 1 || !kept[0].Contains($"BrowserAI cannot tell how {name} is set up", StringComparison.Ordinal))
        {
            faults.Add("an app whose settings nobody can read: not the notice that says so");
        }

        // Another install's entry needs the person while the app is to have BrowserAI, or while
        // nobody can read whether it is.
        foreach (var settings in new[] { on, null })
        {
            if (OverviewContent.NeedsYou(ViewOf(foreign, new RegistrationSettingsReading(settings, settings is null ? "Not JSON." : null), at)) is not [var other]
                || !other.Contains($"Another BrowserAI is set up in {name}", StringComparison.Ordinal))
            {
                faults.Add($"another install's entry with the switch {(settings is null ? "unread" : "on")}: not the notice that says so");
            }
        }

        // An old entry of ours is repaired where the app is switched on, and where it is off it is
        // said to be still there, in every place, and nothing offers a repair.
        var repair = OverviewContent.NeedsYou(ViewOf(stale, new RegistrationSettingsReading(on, null), at));

        if (repair is not [var wrong] || !wrong.Contains($"{name} needs repair", StringComparison.Ordinal) || !wrong.Contains(">Repair</a>", StringComparison.Ordinal))
        {
            faults.Add("an old entry in an app that is switched on: not the notice that offers the repair");
        }

        var left = ViewOf(stale, new RegistrationSettingsReading(off, null), at);

        if (OverviewContent.NeedsYou(left) is not [var stays] || !stays.Contains($"BrowserAI could not be removed from {name} yet", StringComparison.Ordinal) || !stays.Contains(">See the setup</a>", StringComparison.Ordinal))
        {
            faults.Add("an old entry in an app that is switched off: not the notice that says it is still there");
        }

        foreach (var kind in new[] { PageKind.Status, PageKind.Setup })
        {
            var html = PageContent.Fragment(left, kind, 1, Occasion.Ordinary, at);

            if (html.Contains("repair", StringComparison.OrdinalIgnoreCase)
                || !html.Contains("Not removed yet", StringComparison.Ordinal)
                || !html.Contains($"BrowserAI is switched off for {name}, so its next start tries again to remove that entry.", StringComparison.Ordinal))
            {
                faults.Add($"an old entry in an app that is switched off: the {kind} page speaks of a repair, or does not say it is still there");
            }
        }

        await Assert.That(faults).IsEmpty().Because(string.Join(Environment.NewLine, faults));
    }

    /// <summary>An app nobody has heard of has a badge: its initials, or an icon where its name has no letter or digit.</summary>
    /// <remarks>Red against the badge that knew two apps and drew every other as a conversation.</remarks>
    /// <param name="name">The app's name.</param>
    /// <param name="initials">What its badge reads, or <see langword="null"/> for the icon.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments("Claude Code", "CC")]
    [Arguments("Codex", "CX")]
    [Arguments("DeepSeek Harness", "DH")]
    [Arguments("The Quietly Orchestrated Assistant for Everyday Desktop Work", "TQ")]
    [Arguments("quill", "QU")]
    [Arguments("4 (beta)", "4B")]
    [Arguments("<b>", "B")]
    [Arguments("***", null)]
    public async Task AnyAppHasABadge(string name, string? initials)
    {
        var badge = PageContent.AppBadge(name);

        await Assert.That(badge).StartsWith("<span class=\"app ").And.EndsWith("</span>");
        await Assert.That(badge.Contains("<svg", StringComparison.Ordinal)).IsEqualTo(initials is null);

        if (initials is not null)
        {
            await Assert.That(badge).EndsWith($"\" aria-hidden=\"true\">{initials}</span>");
        }
    }

    /// <summary>
    /// The note after a switch names an app whose approval is not as the switch says, says that one
    /// general sentence about open conversations only for an app RegisterAI says it of, and points
    /// at the card where not everything is as asked.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-25 for RegisterAI 1.0.0</b>. An open Claude Code session reads a changed
    /// rule at its next turn, by RegisterAI's contract, so a kept entry whose approval was written
    /// asks for no new conversation there, while Codex takes it in a new thread. Red against the notes that
    /// named no app and told every changed app to be restarted. <i>Corrected 2026-12-26 (previously a
    /// sentence of its own per app about what is open in it, and per reason why the approval was not
    /// set)</i>: one sentence for every app, and the reason is RegisterAI's, on the card.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheNoteAfterASwitchSaysWhereTheApprovalIsNotAsAsked()
    {
        const string Why = "RegisterAI's own words.";
        const string On = "Every app BrowserAI is set up in may use its tools without asking, unless a rule in that app's own settings says otherwise.";
        const string Off = "BrowserAI took its approval out of every app's settings that had one.";
        const string Cards = " Each app's card says what holds there now.";
        const string SeeTheCard = " Not everything is as asked: Claude Code's card says what.";
        const string Open = " A conversation already open in Claude Code does not see this change. Start a new one.";

        var at = DateTimeOffset.UnixEpoch;
        var claude = TestApps.ClaudeCode;
        var restart = new ToolAdvice(AdviceCodes.RestartSession, "Sessions already open do not see this change.");
        var notSet = NotSet(RegistrationStatus.Registered, ApprovalWords.None, Why);

        using (Assert.Multiple())
        {
            foreach (var (on, word, aside) in new[]
            {
                (true, ApprovalWords.None, " BrowserAI could not change it in Claude Code."),
                (true, null, " BrowserAI could not change it in Claude Code."),
                (true, ApprovalWords.Ask, " Claude Code asks: a rule in its own settings wins."),
                (true, ApprovalWords.Deny, " Claude Code refuses them: a rule in its own settings wins."),
                (false, ApprovalWords.Approve, " Claude Code still uses every BrowserAI tool without asking."),
                (false, null, " BrowserAI could not change it in Claude Code."),
            })
            {
                var note = RegistrationNotes.ForApproval(Followed(at, NotSet(RegistrationStatus.AlreadyRegistered, word, Why)), on);

                await Assert.That(note.Sentence).IsEqualTo((on ? On : Off) + aside + Cards);
                await Assert.That(note.Details).Contains(Why);
            }

            // The control: nothing left undone says nothing more.
            await Assert.That(RegistrationNotes.ForApproval(Followed(at, new RegistrationReport(RegistrationStatus.Updated, "Kept.", null, null, ApprovalWords.Approve)), on: true).Sentence).IsEqualTo(On + Cards);

            // Every app that has to be left and opened again, in one sentence.
            var all = new FollowOutcome(
                RegistrationIntent.Settings,
                at,
                null,
                [.. TestApps.All.Select(app => new ClientRegistration(app.Key, app.DisplayName, new RegistrationReport(RegistrationStatus.Updated, "Kept.", null, null, ApprovalWords.Approve, app == claude ? [] : [restart])))],
                Wrote: true);

            await Assert.That(RegistrationNotes.ForApproval(all, on: true).Sentence)
                .IsEqualTo(On + " A conversation already open in Codex or DeepSeek Harness does not see this change. Start a new one." + Cards);

            // An app switched on whose approval was not set, and one switched off whose rule stayed behind.
            await Assert.That(RegistrationNotes.ForSwitch(Followed(at, notSet with { Advice = [restart, .. notSet.Advice!] }), claude, on: true).Sentence)
                .IsEqualTo($"BrowserAI is set up for all your Claude Code projects, and each start of BrowserAI keeps it that way.{Open}{SeeTheCard}");
            await Assert.That(RegistrationNotes.ForSwitch(Followed(at, NotSet(RegistrationStatus.Unregistered, null, Why)), claude, on: false).Sentence)
                .IsEqualTo($"BrowserAI is no longer set up in Claude Code, and no start of BrowserAI sets it up again.{SeeTheCard}");
            await Assert.That(RegistrationNotes.For(PassOf(claude, NotSet(RegistrationStatus.Registered, ApprovalWords.Deny, Why, problem: false)), claude).Sentence)
                .IsEqualTo($"BrowserAI is set up for all your Claude Code projects.{SeeTheCard}");

            // A kept entry whose approval was written: RegisterAI says nothing of what is open, and nor does the note.
            await Assert.That(RegistrationNotes.ForSwitch(Followed(at, new RegistrationReport(RegistrationStatus.Updated, "Kept.", null, null, ApprovalWords.Approve, [])), claude, on: true).Sentence)
                .IsEqualTo("BrowserAI is set up for all your Claude Code projects, and each start of BrowserAI keeps it that way.");
            await Assert.That(RegistrationNotes.ForSwitch(Followed(at, new RegistrationReport(RegistrationStatus.Updated, "Kept.", null, null, ApprovalWords.Approve, [restart]), TestApps.Unheard), TestApps.Unheard, on: true).Sentence)
                .IsEqualTo($"BrowserAI is set up for all your {TestApps.Unheard.DisplayName} projects, and each start of BrowserAI keeps it that way. A conversation already open in {TestApps.Unheard.DisplayName} does not see this change. Start a new one.");

            // A run that says nothing of the app is no success, and says why under the details.
            var nothing = RegistrationNotes.For(RegistrationPass.NotDone(Why), claude);

            await Assert.That(nothing.Sentence).IsEqualTo("BrowserAI could not set itself up in Claude Code.");
            await Assert.That(nothing.Details).IsEqualTo(Why);
            await Assert.That(RegistrationNotes.ForSwitch(new FollowOutcome(RegistrationIntent.Settings, at, null, [], Wrote: true, Why), claude, on: true))
                .IsEqualTo(new PageNote("BrowserAI got no answer about Claude Code, so it cannot say whether Claude Code's setup changed.", Why));
            await Assert.That(RegistrationNotes.ForApproval(new FollowOutcome(RegistrationIntent.Settings, at, null, [], Wrote: true, Why), on: true))
                .IsEqualTo(new PageNote("BrowserAI got no answer about your apps, so it cannot say whether their setup changed.", Why));

            // And where no RegisterAI was started, nothing changed, and that can be said.
            await Assert.That(RegistrationNotes.ForSwitch(new FollowOutcome(RegistrationIntent.Settings, at, Why, [], Wrote: false), claude, on: true))
                .IsEqualTo(new PageNote("BrowserAI has not changed how Claude Code is set up.", Why));
            await Assert.That(RegistrationNotes.ForApproval(new FollowOutcome(RegistrationIntent.Settings, at, Why, [], Wrote: false), on: true))
                .IsEqualTo(new PageNote("BrowserAI has not changed any app's setup.", Why));
        }
    }

    /// <summary>
    /// An entry of this install's whose tools a rule in the app's own settings refuses is said to
    /// offer none of them, in the card's head, its sentence and its approval line, and the rule is
    /// said to be the person's to take out.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-21, from RegisterAI's candidate of 0.5.0</b>, which reads <c>deny</c> for
    /// Claude Code when a deny rule in the person's settings covers the server, and advises that
    /// the rule is a person's and stays. Red against the card that read it as set up, said every
    /// new conversation could use BrowserAI, and called the word one of the app's own.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnEntryWhoseToolsARuleOfThePersonsRefusesIsSaidToOfferNoneOfThem()
    {
        const string Server = @"C:\Users\someone\AppData\Local\BrowserAI.app\current\BrowserAI.exe";

        var refused = ClientFor(TestApps.ClaudeCode, Server, RegistrationOwnership.OursAndPresent, toolApproval: ApprovalWords.Deny);

        // All three at once, so that a red run names each part that reads it wrong.
        using (Assert.Multiple())
        {
            await Assert.That(PageParts.SetupOf(refused)).IsEqualTo(("Set up, its tools refused", "warn", "warn"));
            await Assert.That(SetupContent.Sentence(refused))
                .IsEqualTo("BrowserAI is set up for all your Claude Code projects, but Claude Code offers none of its tools.");
            await Assert.That(SetupContent.ApprovalSentence(refused, RegistrationSettings.Defaults))
                .IsEqualTo("A rule in Claude Code's own settings refuses every BrowserAI tool. BrowserAI never takes such a rule out, so take it out there to use BrowserAI in Claude Code.");
        }

        // Any other word leaves the card as it was.
        var asking = ClientFor(TestApps.ClaudeCode, Server, RegistrationOwnership.OursAndPresent, toolApproval: ApprovalWords.Ask);

        await Assert.That(PageParts.SetupOf(asking)).IsEqualTo(("Set up for all your projects", "ok", "checkCircle"));
        await Assert.That(SetupContent.Sentence(asking)).IsEqualTo("Every new Claude Code conversation can use BrowserAI, in any folder.");

        // An entry the person switched off in the app is not one its conversations can use either,
        // since 2026-12-26: red against the card that said every new conversation could.
        var switchedOff = asking with { UserScope = asking.UserScope with { Enabled = false } };

        await Assert.That(PageParts.SetupOf(switchedOff)).IsEqualTo(("Set up, switched off in the app", "warn", "warn"));
        await Assert.That(SetupContent.Sentence(switchedOff))
            .IsEqualTo("BrowserAI is set up for all your Claude Code projects, but its entry is switched off in Claude Code, so Claude Code does not start it.");
    }

    /// <summary>
    /// Register and Repair write the arguments the install itself registers with: the
    /// data root an install made with <c>BROWSERAI_ROOT</c> names, read from the
    /// definition its hooks saved, so a repair keeps it; an install that named none
    /// registers <c>--mcp</c> alone.
    /// </summary>
    /// <remarks>
    /// <b>Found by the texts review of 2026-10-10</b>: the page registered <c>--mcp</c>
    /// alone, so a Repair rewrote a hook's <c>--mcp --data-root</c> entry without its
    /// root, and the client then started a relay that no background serves.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task RegisterAndRepairKeepTheDataRootTheInstallRegistersWith()
    {
        using var install = await ScratchDirectory.CreateAsync("page-registration-root");
        using var data = await ScratchDirectory.CreateAsync("page-registration-root-data");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var root = Path.Combine(install.Path, "a data root");
        var tool = new FakeRegisterAi();

        tool.Register("claude-code", server);

        var state = StateFor(
            install.Path,
            server,
            [
                ClientFor(TestApps.ClaudeCode, server, RegistrationOwnership.OursAndStale),
                ClientFor(TestApps.Codex, null, RegistrationOwnership.Absent),
            ]);

        await using var following = FollowerFor(tool, image, data.Path);
        await using var rig = await PageRig.CreateAsync(registration: RegistrarFor(tool, image, state, following));

        var address = await rig.HandOutAsync(PageKind.Setup);

        using var stream = await rig.StreamAsync(address, 1, "setup");

        _ = await PageRig.GetAsync(address);

        // ⚠️ Waited for since 2026-10-13, as the arms above wait: the page reads the
        // registration on the thread pool and offers its buttons through the stream, and a
        // click the page has not offered yet is refused like an unknown one. The sixth
        // release run of 2.0.0's fourth attempt, at 25508550, clicked before the read had
        // landed and was answered 404.
        await Assert.That(await StateContainingAsync(stream, "Set up for all my Codex projects")).IsNotNull();

        // An install whose hooks named no data root: --mcp alone.
        await Assert.That((await rig.ActAsync("""{"action":"register","client":"codex"}""")).Status).IsEqualTo(204);
        await Assert.That(await StateContainingAsync(stream, "BrowserAI is set up for all your Codex projects.")).IsNotNull();
        await Assert.That(string.Join(" ", AfterTheCommand(Changes(tool)[^1]))).IsEqualTo("--mcp");

        // The hooks saved a definition naming the data root: the Repair keeps it.
        await File.WriteAllTextAsync(
            Path.Combine(install.Path, SignInTask.SavedDefinitionFileName),
            SignInTask.DefinitionFor(server, NamedPipes.CurrentUserSid(), install.Path, SignInTask.ArgumentsFor(root, null)));

        await Assert.That((await rig.ActAsync("""{"action":"register","client":"claude-code"}""")).Status).IsEqualTo(204);
        await Assert.That(await StateContainingAsync(stream, "BrowserAI is set up for all your Claude Code projects.")).IsNotNull();
        await Assert.That(string.Join(" ", AfterTheCommand(Changes(tool)[^1]))).IsEqualTo($"--mcp --data-root {root}");
    }

    /// <summary>
    /// The install page names the whole command the AI apps start: BrowserAI.exe
    /// with <c>--mcp</c>, and the install's data root when it names one, as every setup
    /// writes it. Started with no argument the same file opens the page.
    /// </summary>
    /// <remarks>
    /// <b>#67 of the texts review, 2026-10-10</b>: the page named the file alone, while
    /// the sentence after a Codex project registration says the entry names it with
    /// <c>--mcp</c>. <i>Corrected 2026-10-11 (previously TheStatusPageNamesTheWholeCommandAClientStarts,
    /// over the status page's "The server a client starts")</i>: the maintainer's 45 a folds
    /// the command line under the install page's <i>Details for troubleshooting</i>.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheInstallPageNamesTheWholeCommandAnAppStarts()
    {
        const string Server = @"C:\Users\someone\AppData\Local\BrowserAI.app\current\BrowserAI.exe";

        await Assert.That(Where(Server, [RegistrationTarget.McpArgument]))
            .Contains("Your AI apps start: &quot;C:\\Users\\someone\\AppData\\Local\\BrowserAI.app\\current\\BrowserAI.exe&quot; --mcp\n");

        await Assert.That(Where(Server, [RegistrationTarget.McpArgument, SignInTask.DataRootArgument, @"C:\Users\someone\BrowserAI data"]))
            .Contains("&quot;C:\\Users\\someone\\AppData\\Local\\BrowserAI.app\\current\\BrowserAI.exe&quot; --mcp --data-root &quot;C:\\Users\\someone\\BrowserAI data&quot;\n");

        // ⚠️ AND A DATA ROOT WITH NO SPACE IN IT IS QUOTED TOO, round 2 of the texts
        // review, 2026-10-10, #89: the line a person runs by hand on the same page
        // quoted every value then, so the page's own line takes that rule.
        // Planted red against the quoting of a value with a space alone.
        await Assert.That(Where(Server, [RegistrationTarget.McpArgument, SignInTask.DataRootArgument, @"C:\Users\someone\data"]))
            .Contains("&quot;C:\\Users\\someone\\AppData\\Local\\BrowserAI.app\\current\\BrowserAI.exe&quot; --mcp --data-root &quot;C:\\Users\\someone\\data&quot;\n");

        // Folded, and nowhere else on the page (45 a).
        var page = Where(Server, [RegistrationTarget.McpArgument]);

        await Assert.That(page.Split("BrowserAI.exe&quot; --mcp").Length - 1).IsEqualTo(1);
        await Assert.That(page.IndexOf("<summary id=\"d-trouble-install-s\">Details for troubleshooting</summary>", StringComparison.Ordinal))
            .IsLessThan(page.IndexOf("BrowserAI.exe&quot; --mcp", StringComparison.Ordinal));
    }

    /// <summary>The install page's main part for a server command and its arguments.</summary>
    private static string Where(string server, IReadOnlyList<string> arguments) =>
        PageContent.Fragment(
            new PageView(
                new PageFacts
                {
                    Version = "9.0.0",
                    InstallRoot = @"C:\Users\someone\AppData\Local\BrowserAI.app",
                    DataRoot = @"C:\data",
                    LogDirectory = @"C:\data\logs",
                    ServerCommand = server,
                    ServerArguments = arguments,
                    ServerRefusal = null,
                    RelayHold = RelayConstants.IdleCountdown,
                },
                SessionsSnapshot.Empty,
                null),
            PageKind.Install,
            1,
            Occasion.Ordinary,
            DateTimeOffset.UnixEpoch);

    /// <summary>What a registration passes after the command it names.</summary>
    private static IEnumerable<string> AfterTheCommand(IReadOnlyList<string> call) =>
        call.SkipWhile(argument => argument is not "--").Skip(2);

    /// <summary>Every call that asked RegisterAI to change an entry, in order.</summary>
    private static List<IReadOnlyList<string>> Changes(FakeRegisterAi tool) =>
        [.. tool.Calls.Where(call => call[0] is "register" or "unregister")];

    /// <summary>The end of one registration button as <see cref="PageContent"/> writes it: its action, its app's key and its label.</summary>
    /// <remarks>
    /// <i>Corrected 2026-10-11 (previously the whole button, which had no id and no
    /// class)</i>: every control carries an id now, for the focus a new state keeps (46 a),
    /// and a class for its look, which this arm does not hold.
    /// </remarks>
    private static string Button(string action, string client, string label) =>
        $" data-action=\"{action}\" data-client=\"{client}\">{PageContent.Text(label)}</button>";

    /// <summary>Every registration button in a fragment: its action, its app's key and its label.</summary>
    private static IEnumerable<(string Action, string Client, string Label)> Buttons(string html) =>
        System.Text.RegularExpressions.Regex.Matches(html, "<button type=\"button\" id=\"[^\"]*\" class=\"[^\"]*\" data-action=\"(?<action>[a-z-]+)\" data-client=\"(?<client>[a-z-]+)\">(?<label>[^<]*)</button>")
            .Select(match => (match.Groups["action"].Value, match.Groups["client"].Value, match.Groups["label"].Value));

    /// <summary>The end of one switch as <see cref="PageContent.Switch"/> writes it: whether it shows on, its action, its app's key, the state a click asks for and its label.</summary>
    private static string SwitchOf(string action, string label, bool on, string? client) =>
        $" aria-checked=\"{(on ? "true" : "false")}\" data-action=\"{action}\"{(client is null ? string.Empty : $" data-client=\"{client}\"")} data-on=\"{(on ? "false" : "true")}\">"
        + $"<span class=\"knob\" aria-hidden=\"true\"></span><span class=\"switch-label\">{PageContent.Text(label)}</span></button>";

    /// <summary>Every switch in a fragment: its action, its app's key or nothing, and its label.</summary>
    private static IEnumerable<(string Action, string Client, string Label)> Switches(string html) =>
        System.Text.RegularExpressions.Regex.Matches(html, "<button type=\"button\" id=\"[^\"]*\" class=\"switch\" role=\"switch\" aria-checked=\"(true|false)\" data-action=\"(?<action>[a-z-]+)\"( data-client=\"(?<client>[a-z-]+)\")? data-on=\"(true|false)\"><span class=\"knob\" aria-hidden=\"true\"></span><span class=\"switch-label\">(?<label>[^<]*)</span></button>")
            .Select(match => (match.Groups["action"].Value, match.Groups["client"].Value, match.Groups["label"].Value));

    /// <summary>The background's follower of the settings, over a fake RegisterAI and a scratch data root.</summary>
    private static SettingsFollower FollowerFor(FakeRegisterAi tool, string image, string dataRoot) =>
        new(image, tool, dataRoot, ScratchLogonTasks.AppId, "9.9.9", NullLogger.Instance);

    /// <summary>The product's registrar over a fake RegisterAI, reading a state the arm built, with every change through the follower.</summary>
    private static RegisterAiPageRegistration RegistrarFor(FakeRegisterAi tool, string image, AppState state, SettingsFollower following) =>
        new(tool, image, () => Task.FromResult(state), NullLogger.Instance, following);

    /// <summary>What a pass concluded for one app.</summary>
    private static FollowOutcome Followed(DateTimeOffset at, RegistrationReport report, AiApp? who = null) =>
        new(RegistrationIntent.Settings, at, null, [new ClientRegistration((who ?? TestApps.ClaudeCode).Key, (who ?? TestApps.ClaudeCode).DisplayName, report)], Wrote: true);

    /// <summary>A report whose approval is not as asked, with RegisterAI's advice about it and, where it is a problem, the same words as its error.</summary>
    private static RegistrationReport NotSet(RegistrationStatus status, string? reads, string why, bool problem = true) =>
        new(status, $"What the registrar did. {why}", null, null, reads, [new ToolAdvice(AdviceCodes.SettingsNotSet, why)], problem ? why : null);

    /// <summary>A pass that concluded one thing for one app.</summary>
    private static RegistrationPass PassOf(AiApp app, RegistrationReport report) =>
        new([new ClientRegistration(app.Key, app.DisplayName, report)], null, ChangedNothing: false);

    /// <summary>What a card says of a pass that ran at a moment.</summary>
    private static AppSaid SaidAt(DateTimeOffset at, RegistrationReport report, RegistrationIntent intent = RegistrationIntent.Settings) => new(at, intent, report);

    /// <summary>The texts of the lines a card draws from RegisterAI's words.</summary>
    private static List<string> Lines(ClientState client, RegistrationSettings? settings, AppSaid? last, DateTimeOffset now) =>
        [.. SetupContent.Said(client, settings, last, now).Select(line => line.Command is null ? $"{line.Icon} {line.Text}" : $"{line.Icon} {line.Text} {line.Command}")];

    /// <summary>Reads states off a stream until one carries the text.</summary>
    private static async Task<string?> StateContainingAsync(RawEventStream stream, string text)
    {
        while (await stream.NextNamedAsync(PageEvents.State) is { } state)
        {
            var html = state.Member("html");

            if (html.Contains(PageContent.Text(text), StringComparison.Ordinal) || html.Contains(text, StringComparison.Ordinal))
            {
                return html;
            }
        }

        return null;
    }

    /// <summary>Polls a condition until it holds or the hang detector runs out.</summary>
    private static async Task<bool> WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TestDefaults.InProcessHang;

        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                return false;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }

        return true;
    }

    /// <summary>The name a reset keeps the old file under.</summary>
    [GeneratedRegex(@"^settings-unreadable-\d{4}-\d{2}-\d{2}-\d{6}\.json$", RegexOptions.CultureInvariant)]
    private static partial Regex KeptName();

    [GeneratedRegex("<details.*?</details>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex WithoutDetails();

    /// <summary>What the page shows of one app, read at a moment.</summary>
    private static PageView ViewOf(ClientState client, RegistrationSettingsReading settings, DateTimeOffset at) =>
        new(
            new PageFacts
            {
                Version = "9.0.0",
                InstallRoot = @"C:\Users\someone\AppData\Local\BrowserAI.app",
                DataRoot = @"C:\data",
                LogDirectory = @"C:\data\logs",
                ServerCommand = null,
                ServerArguments = [],
                ServerRefusal = null,
                RelayHold = RelayConstants.IdleCountdown,
            },
            SessionsSnapshot.Empty,
            null)
        {
            Registration = new RegistrationSnapshot(at, StateFor(@"C:\Users\someone\AppData\Local\BrowserAI.app", "BrowserAI.exe", [client]), Settings: settings),
            Now = at,
        };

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
        string? clientPath = @"C:\double\client.exe",
        string? toolApproval = null) =>
        new()
        {
            Client = who,
            ClientPath = clientPath,
            ServerComposed = true,
            UserScope = new RegistrationView("<constructed>", registered, ownership, null, ToolApproval: toolApproval),
        };
}
