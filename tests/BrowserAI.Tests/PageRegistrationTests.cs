// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.App;
using BrowserAI.App.Interop;
using BrowserAI.App.Page;
using BrowserAI.Interop;
using BrowserAI.Registration;
using BrowserAI.Relay;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// The page that says how Claude Code and Codex are set up: what it says about each app,
/// which buttons it offers, and what each button does, both apps at both scopes.
/// </summary>
/// <remarks>
/// <para>
/// <b>Q315 a and Q319 b, the maintainer's words verbatim: <i>"Q315 a"</i> and
/// <i>"Q319 b"</i></b>: the tab replaces the configuration window, and no release is
/// cut until it has. This is the window's registration, moved: the per-client state
/// and the five actions, Q289 b's picker for removing a project entry, Q309 b's
/// errors, Q311's folder picker opened by the coordinator, and Q314 b's sentence
/// about a Codex that predates the install.
/// </para>
/// <para>
/// <b>The registrar is the product's</b> wherever an arm is about what a click does:
/// <see cref="RegisterAiPageRegistration"/> over <see cref="FakeRegisterAi"/>, a
/// scratch install and a state the arm built, which is the seam the window's session
/// had. The picker is a stand-in that opens nothing, and every request goes through
/// the page's own listener and gate over raw HTTP.
/// </para>
/// <para>
/// <i>Corrected 2026-10-11 throughout, by the maintainer's 40 a and 42 a (previously the
/// status page's registration section, in the words "registered" and "Register")</i>: the
/// section is the page behind the home's <i>Claude Code and Codex</i> card, an app is set up,
/// and what the registrar concluded is under <i>Show details</i> beside the page's own
/// sentence. The arms' names keep the registration they are about.
/// </para>
/// </remarks>
internal sealed class PageRegistrationTests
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
        using var project = await ScratchDirectory.CreateAsync("page-registration-project");

        _ = await InstalledLayout.CreateAsync(install.Path);

        var server = InstalledLayout.ServerIn(install.Path);
        var claude = ClientFor(
            RegistrationClient.ClaudeCode,
            server,
            RegistrationOwnership.OursAndPresent,
            toolApproval: ApprovalWords.Approve,
            projectDirectory: project.Path,
            projectScope: new RegistrationView(
                RegistrationScope.Project,
                RegistrationClient.ClaudeCode.ProjectFileIn(project.Path),
                "<script>alert(1)</script>",
                RegistrationOwnership.OursAndPresent,
                null));
        var registration = new FakeRegistration { State = StateFor(install.Path, server, [claude, ClientFor(RegistrationClient.Codex, null, RegistrationOwnership.Absent)]) };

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
        await Assert.That(html).Contains(Button("unregister-from-project", "claude-code", "Remove BrowserAI from that project for Claude Code"));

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
        await Assert.That(html).Contains(PageContent.Text(RegistrationClient.ClaudeCode.ProjectFileIn(project.Path)));
        await Assert.That(html).Contains(Button("register", "codex", "Set up for all my Codex projects"));
        await Assert.That(html).Contains(Button("register-in-project", "codex", "Set up in a project for Codex"));
        await Assert.That(html).Contains(Button("unregister-from-a-project", "codex", "Remove from a project for Codex"));
        await Assert.That(html).DoesNotContain("data-action=\"unregister\" data-client=\"codex\"");
        await Assert.That(html).DoesNotContain("data-action=\"unregister-from-project\" data-client=\"codex\"");

        // What a project file says is text, and Q314 b's sentence is Codex's alone.
        await Assert.That(html).Contains("&lt;script&gt;alert(1)&lt;/script&gt;");
        await Assert.That(html).DoesNotContain("<script>alert(1)</script>");
        await Assert.That(html.Split(PageContent.Text(PageContent.CodexStartedBeforeTheInstall)).Length - 1).IsEqualTo(1);

        // And Claude Code's, since its project entry names the bare name too (the
        // maintainer's 30, 2026-10-10), once and in its own section. Planted red against
        // the page without it.
        await Assert.That(html.Split(PageContent.Text(PageContent.ClaudeStartedBeforeTheInstall)).Length - 1).IsEqualTo(1);
        await Assert.That(html.IndexOf(PageContent.Text(PageContent.ClaudeStartedBeforeTheInstall), StringComparison.Ordinal))
            .IsLessThan(html.IndexOf(PageContent.Text(PageContent.CodexStartedBeforeTheInstall), StringComparison.Ordinal));

        // Every registration button carries exactly one client's key, and its label names that client.
        foreach (var (action, client, label) in Buttons(html))
        {
            var named = RegistrationClient.All.Single(each => string.Equals(each.Key, client, StringComparison.Ordinal));

            await Assert.That(label).Contains(named.DisplayName).Because($"{action} for {client}");
            await Assert.That(RegistrationClient.All.Count(each => label.Contains(each.DisplayName, StringComparison.Ordinal))).IsEqualTo(1);
        }

        // And every app's switch, while the one for asking names none.
        var switches = Switches(html).ToList();

        await Assert.That(switches.Count).IsEqualTo(RegistrationClient.All.Count + 1);

        foreach (var (action, client, label) in switches)
        {
            if (action is "tools-without-asking")
            {
                await Assert.That(client).IsEmpty();
                await Assert.That(RegistrationClient.All.Count(each => label.Contains(each.DisplayName, StringComparison.Ordinal))).IsEqualTo(0);
                continue;
            }

            var named = RegistrationClient.All.Single(each => string.Equals(each.Key, client, StringComparison.Ordinal));

            await Assert.That(label).Contains(named.DisplayName).Because($"{action} for {client}");
            await Assert.That(RegistrationClient.All.Count(each => label.Contains(each.DisplayName, StringComparison.Ordinal))).IsEqualTo(1);
        }

        // An app switched off offers no set-up for all its projects, and its switch shows off.
        registration.Settings = new RegistrationSettingsReading(RegistrationSettings.Defaults.With(RegistrationClient.Codex, on: false), null);

        await Assert.That((await rig.ActAsync("""{"action":"read-registration"}""")).Status).IsEqualTo(204);

        html = await StateContainingAsync(stream, "Each start of BrowserAI leaves it out of Codex");

        await Assert.That(html).IsNotNull();
        await Assert.That(html!).Contains(SwitchOf("set-up-in", "Keep BrowserAI set up for all my Codex projects", on: false, "codex"));
        await Assert.That(html).DoesNotContain("data-action=\"register\" data-client=\"codex\"");
        await Assert.That(html).Contains(Button("register", "claude-code", "Set up again for all my Claude Code projects"));
        await Assert.That(html).Contains(Button("register-in-project", "codex", "Set up in a project for Codex"));

        registration.Settings = new RegistrationSettingsReading(RegistrationSettings.Defaults, null);

        // A foreign entry and an unreadable one offer nothing for that client.
        registration.State = StateFor(
            install.Path,
            server,
            [
                ClientFor(RegistrationClient.ClaudeCode, @"D:\someone\else\current\BrowserAI.Server.exe", RegistrationOwnership.Foreign),
                ClientFor(RegistrationClient.Codex, server, RegistrationOwnership.OursAndPresent) with
                {
                    UserScope = new RegistrationView(RegistrationScope.User, "<constructed>", null, RegistrationOwnership.Absent, "'config.toml' is not readable TOML, so what is registered there is unknown."),
                },
            ]);

        await Assert.That((await rig.ActAsync("""{"action":"read-registration"}""")).Status).IsEqualTo(204);

        html = await StateContainingAsync(stream, "Another BrowserAI is set up in Claude Code");

        await Assert.That(html).IsNotNull();
        await Assert.That(html!).Contains("is not readable TOML");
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
                ClientFor(RegistrationClient.ClaudeCode, server, RegistrationOwnership.OursAndPresent),
                ClientFor(RegistrationClient.Codex, null, RegistrationOwnership.Absent),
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
        await Assert.That(html!).Contains(PageContent.Text(RegistrationClient.Codex.RestartHint));
        // What the registrar said is under Show details, beside the page's own sentence.
        await Assert.That(html).Contains(PageContent.Text("Registered 'browserai' with Codex"));

        var register = tool.Calls.Single(call => call[0] is "register");

        await Assert.That(FakeRegisterAi.Option(register, "--client")).IsEqualTo("codex");
        await Assert.That(FakeRegisterAi.Option(register, "--scope")).IsEqualTo("user");
        await Assert.That(register).Contains("--replace");
        await Assert.That(tool.UserEntry("codex")).IsEqualTo(server);
        await Assert.That(tool.UserEntry("claude-code")).IsEqualTo(server);

        // Claude Code, switched off: its entry is removed, Codex's is not touched, and the
        // switch is kept in BrowserAI's settings for every start after it.
        await Assert.That((await rig.ActAsync("""{"action":"set-up-in","client":"claude-code","on":"false"}""")).Status).IsEqualTo(204);
        await Assert.That(await StateContainingAsync(stream, "BrowserAI is no longer set up in Claude Code, and no start of BrowserAI sets it up again.")).IsNotNull();
        await Assert.That(tool.UserEntry("claude-code")).IsNull();
        await Assert.That(tool.UserEntry("codex")).IsEqualTo(server);
        await Assert.That((await following.Settings.ReadAsync()).Settings!.IsSetUpIn(RegistrationClient.ClaudeCode)).IsFalse();

        // A failure: one sentence, and the registrar's text under Show details.
        tool.Failing.Add("codex");

        await Assert.That((await rig.ActAsync("""{"action":"register","client":"codex"}""")).Status).IsEqualTo(204);

        html = await StateContainingAsync(stream, "BrowserAI could not set itself up in Codex.");

        await Assert.That(html).IsNotNull();
        await Assert.That(html!).Contains("<summary id=\"d-note-s\">Show details</summary><pre>");
        await Assert.That(html).Contains(PageContent.Text("codex mcp add browserai"));

        // A client the page was not shown, an action the state does not offer, and a
        // request with no client are refused like an unknown action, and run nothing.
        var calls = tool.Calls.Count;

        // A removal for all of an app's projects is its switch, so "unregister" is no action any
        // more (2026-12-21), and a set-up for an app switched off is not offered.
        string[] refused =
        [
            """{"action":"register","client":"cursor"}""",
            """{"action":"unregister","client":"codex"}""",
            """{"action":"unregister-from-project","client":"claude-code"}""",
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

    /// <summary>
    /// A project folder comes from Windows' picker, asked only on its button's
    /// click and opened by the coordinator, and never from the page; removing from a
    /// picked folder removes only an entry of ours.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Q311, the maintainer's words verbatim: <i>"Q311 b or c or a signal to the
    /// backend app to open a picker. Whatever is the least amount of complexity and
    /// code."</i></b> The page asks; the coordinator opens the picker. A folder sent in
    /// the request is never read.
    /// </para>
    /// <para>
    /// <b>Q289 b, verbatim: <i>"Q289 b"</i></b>: removing from a picked folder is safe
    /// because only an entry this install wrote is ever removed. Another install's
    /// entry is refused and stays, and for Codex the person's own entry stays too.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AProjectFolderComesFromWindowsPickerAndOnlyOurEntryIsRemovedFromIt()
    {
        using var install = await ScratchDirectory.CreateAsync("page-registration-pick");
        using var data = await ScratchDirectory.CreateAsync("page-registration-pick-data");
        using var project = await ScratchDirectory.CreateAsync("page-registration-pick-repo");
        using var elsewhere = await ScratchDirectory.CreateAsync("page-registration-pick-other");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);

        _ = await InstalledLayout.CreateAsync(elsewhere.Path);

        var theirs = InstalledLayout.ServerIn(elsewhere.Path);
        var tool = new FakeRegisterAi();

        tool.Register("codex", server);
        tool.RegisterIn("codex", project.Path, RegistrationTarget.AppFileName);

        var state = StateFor(
            install.Path,
            server,
            [
                ClientFor(RegistrationClient.ClaudeCode, null, RegistrationOwnership.Absent),
                ClientFor(RegistrationClient.Codex, server, RegistrationOwnership.OursAndPresent),
            ]);

        await using var following = FollowerFor(tool, image, data.Path);
        await using var rig = await PageRig.CreateAsync(registration: RegistrarFor(tool, image, state, following));

        var address = await rig.HandOutAsync(PageKind.Setup);

        using var stream = await rig.StreamAsync(address, 1, "setup");

        _ = await PageRig.GetAsync(address);
        await Assert.That(await StateContainingAsync(stream, "Every new Codex conversation can use BrowserAI, in any folder.")).IsNotNull();

        // Nothing is asked when the page loads.
        await Assert.That(rig.Host.Prompts).IsEmpty();

        // Register in a project for Claude Code: the picker is asked once, naming the
        // client, and RegisterAI writes into the folder picked, not the one sent.
        rig.Host.Pick = FolderPick.Of(project.Path);

        await Assert.That((await rig.ActAsync("""{"action":"register-in-project","client":"claude-code","folder":"C:\\Windows"}""")).Status).IsEqualTo(204);
        await Assert.That(await StateContainingAsync(stream, RegistrationClient.ClaudeCode.ProjectHint)).IsNotNull();
        await Assert.That(rig.Host.Prompts.Count).IsEqualTo(1);
        await Assert.That(rig.Host.Prompts.Single()).Contains("Claude Code");

        var written = tool.Calls[^1];

        await Assert.That(written[0]).IsEqualTo("register");
        await Assert.That(FakeRegisterAi.Option(written, "--client")).IsEqualTo("claude-code");
        await Assert.That(FakeRegisterAi.Option(written, "--scope")).IsEqualTo("project");
        await Assert.That(FakeRegisterAi.Option(written, "--project")).IsEqualTo(project.Path);
        await Assert.That(tool.Entries.ContainsKey(("claude-code", "project", @"C:\Windows"))).IsFalse();

        // Remove from a picked project for Codex: the project's entry goes, and the
        // person's own Codex entry stays.
        await Assert.That((await rig.ActAsync("""{"action":"unregister-from-a-project","client":"codex"}""")).Status).IsEqualTo(204);
        await Assert.That(await StateContainingAsync(stream, "BrowserAI is no longer set up in that project for Codex.")).IsNotNull();

        var removed = tool.Calls[^1];

        await Assert.That(removed[0]).IsEqualTo("unregister");
        await Assert.That(FakeRegisterAi.Option(removed, "--client")).IsEqualTo("codex");
        await Assert.That(FakeRegisterAi.Option(removed, "--project")).IsEqualTo(project.Path);
        await Assert.That(FakeRegisterAi.Option(removed, "--owned-root")).IsEqualTo(install.Path);
        await Assert.That(tool.Entries.ContainsKey(("codex", "project", project.Path))).IsFalse();
        await Assert.That(tool.UserEntry("codex")).IsEqualTo(server);

        // Another install's entry in the picked folder is refused and stays.
        tool.RegisterIn("claude-code", project.Path, theirs);

        await Assert.That((await rig.ActAsync("""{"action":"unregister-from-a-project","client":"claude-code"}""")).Status).IsEqualTo(204);

        var refused = await StateContainingAsync(stream, "BrowserAI changed nothing for Claude Code.");

        await Assert.That(refused).IsNotNull();
        await Assert.That(refused!).Contains("never adopts, overwrites or removes");
        await Assert.That(tool.Entries[("claude-code", "project", project.Path)]).IsEqualTo(theirs);

        // A picker that could not give a path says so and runs nothing; a cancel says
        // nothing new and runs nothing.
        var calls = tool.Calls.Count;

        rig.Host.Pick = FolderPick.Broke("Windows could not give a path for that folder.");

        await Assert.That((await rig.ActAsync("""{"action":"register-in-project","client":"codex"}""")).Status).IsEqualTo(204);
        await Assert.That(await StateContainingAsync(stream, "The folder that was chosen could not be used")).IsNotNull();

        rig.Host.Pick = FolderPick.Cancelled;

        await Assert.That((await rig.ActAsync("""{"action":"register-in-project","client":"codex"}""")).Status).IsEqualTo(204);
        await Assert.That(await WaitForAsync(() => rig.Host.Prompts.Count is 5)).IsTrue();
        await Assert.That(tool.Calls.Count).IsEqualTo(calls);
    }

    /// <summary>
    /// While Windows' folder picker is open the page says so and where it may be, and
    /// runs no other registration, for either client, until the picker is answered.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>What the window's owned picker gave, moved with its deletion on
    /// 2026-10-03.</b> A picker owned by the window disabled it, so nothing under the
    /// picker could be clicked, and
    /// <c>HouseRuleTests.EveryFolderPickerIsOwnedByTheDialogThatOpenedIt</c> held the
    /// owner. The coordinator opens the picker with no owner (Q311) and the page's
    /// buttons stay live in the browser, so the refusal is the page's own.
    /// </para>
    /// <para>
    /// <b>Where the picker opens is not asserted, and cannot be from here</b>: by
    /// Windows' focus rules it may open behind the browser, the page's sentence says
    /// so, and looking at it on the real desktop is in TODO.md.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task WhileThePickerIsOpenThePageSaysSoAndRunsNoOtherRegistration()
    {
        using var install = await ScratchDirectory.CreateAsync("page-registration-open");
        using var data = await ScratchDirectory.CreateAsync("page-registration-open-data");
        using var project = await ScratchDirectory.CreateAsync("page-registration-open-repo");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var tool = new FakeRegisterAi();

        var state = StateFor(
            install.Path,
            server,
            [
                ClientFor(RegistrationClient.ClaudeCode, null, RegistrationOwnership.Absent),
                ClientFor(RegistrationClient.Codex, null, RegistrationOwnership.Absent),
            ]);

        await using var following = FollowerFor(tool, image, data.Path);
        await using var rig = await PageRig.CreateAsync(registration: RegistrarFor(tool, image, state, following));

        var address = await rig.HandOutAsync(PageKind.Setup);

        using var stream = await rig.StreamAsync(address, 1, "setup");

        _ = await PageRig.GetAsync(address);
        await Assert.That(await StateContainingAsync(stream, "Set up in a project for Claude Code")).IsNotNull();

        var open = new TaskCompletionSource<FolderPick>(TaskCreationOptions.RunContinuationsAsynchronously);

        rig.Host.Open = open;

        await Assert.That((await rig.ActAsync("""{"action":"register-in-project","client":"claude-code"}""")).Status).IsEqualTo(204);

        var waiting = await StateContainingAsync(stream, "Windows' folder picker is open for Claude Code. If it is not in front, it is behind this browser window.");

        await Assert.That(waiting).IsNotNull();
        await Assert.That(waiting!).DoesNotContain("data-action=\"register");
        await Assert.That(waiting).DoesNotContain("data-action=\"unregister");

        // The page says so as the registration starts, and the picker is asked from the
        // registration's own task a moment later.
        await Assert.That(await WaitForAsync(() => rig.Host.Prompts.Count is 1)).IsTrue();

        // A click the page no longer shows, for the other client and for this one, is
        // taken and runs nothing: no second picker, and nothing asked of RegisterAI.
        await Assert.That((await rig.ActAsync("""{"action":"register","client":"codex"}""")).Status).IsEqualTo(204);
        await Assert.That((await rig.ActAsync("""{"action":"register-in-project","client":"codex"}""")).Status).IsEqualTo(204);
        await Assert.That((await rig.ActAsync("""{"action":"register","client":"claude-code"}""")).Status).IsEqualTo(204);
        await Assert.That(rig.Host.Prompts.Count).IsEqualTo(1);
        await Assert.That(Changes(tool)).IsEmpty();

        // Answered, the registration it was opened for runs, and it alone.
        rig.Host.Open = null;
        open.SetResult(FolderPick.Of(project.Path));

        await Assert.That(await StateContainingAsync(stream, RegistrationClient.ClaudeCode.ProjectHint)).IsNotNull();

        // One more click once nothing is running, so that anything the refused
        // clicks had started would have finished by the time the count is read.
        await Assert.That((await rig.ActAsync("""{"action":"register","client":"codex"}""")).Status).IsEqualTo(204);
        await Assert.That(await StateContainingAsync(stream, "BrowserAI is set up for all your Codex projects.")).IsNotNull();

        var ran = Changes(tool);

        await Assert.That(rig.Host.Prompts.Count).IsEqualTo(1);
        await Assert.That(ran.Count).IsEqualTo(2);
        await Assert.That(FakeRegisterAi.Option(ran[0], "--client")).IsEqualTo("claude-code");
        await Assert.That(FakeRegisterAi.Option(ran[0], "--project")).IsEqualTo(project.Path);
        await Assert.That(FakeRegisterAi.Option(ran[1], "--client")).IsEqualTo("codex");
        await Assert.That(FakeRegisterAi.Option(ran[1], "--scope")).IsEqualTo("user");
    }

    /// <summary>
    /// Each switch is followed at once: the one for asking takes back or asks for the approval in
    /// every app whose entry differs, and a project set up from the page carries what it says;
    /// an app's own switch removes or sets up its entry, and a start after it keeps that.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The maintainer's words of 2026-12-21, verbatim:</b> <i>"231 I want this true for
    /// everything RegisterAI registers. All mcp servers all tools, all projects."</i> A project
    /// set up from the page is the one place BrowserAI writes a project's entry, so it passes the
    /// approval too; a start changes no project's entry.
    /// </para>
    /// <para>
    /// Red against a registrar whose project setup passed no approval: the project's call
    /// carried no <c>--tool-approval</c>.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheSwitchesAreFollowedAtOnceAndAProjectSetUpCarriesTheApproval()
    {
        using var install = await ScratchDirectory.CreateAsync("page-registration-switches");
        using var data = await ScratchDirectory.CreateAsync("page-registration-switches-data");
        using var project = await ScratchDirectory.CreateAsync("page-registration-switches-repo");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var server = InstalledLayout.ServerIn(install.Path);
        var tool = new FakeRegisterAi();

        tool.Register("claude-code", server);
        tool.Register("codex", server);
        tool.Approvals["codex"] = ApprovalWords.Approve;

        var state = StateFor(
            install.Path,
            server,
            [
                ClientFor(RegistrationClient.ClaudeCode, server, RegistrationOwnership.OursAndPresent),
                ClientFor(RegistrationClient.Codex, server, RegistrationOwnership.OursAndPresent, toolApproval: ApprovalWords.Approve),
            ]);

        await using var following = FollowerFor(tool, image, data.Path);
        await using var rig = await PageRig.CreateAsync(registration: RegistrarFor(tool, image, state, following));

        var address = await rig.HandOutAsync(PageKind.Setup);

        using var stream = await rig.StreamAsync(address, 1, "setup");

        _ = await PageRig.GetAsync(address);
        await Assert.That(await StateContainingAsync(stream, "Codex may use every BrowserAI tool without asking.")).IsNotNull();

        // Switched off: the approval BrowserAI gave is taken back, in the app that reads it, and
        // nothing else is run.
        await Assert.That((await rig.ActAsync("""{"action":"tools-without-asking","on":"false"}""")).Status).IsEqualTo(204);

        var html = await StateContainingAsync(stream, "BrowserAI took back the approval it gave, where it had given one.");

        await Assert.That(html).IsNotNull();
        await Assert.That(html!).Contains(SwitchOf("tools-without-asking", "Let apps use every BrowserAI tool without asking", on: false, client: null));

        var taken = Changes(tool);

        await Assert.That(taken.Count).IsEqualTo(1);
        await Assert.That(FakeRegisterAi.Option(taken[0], "--client")).IsEqualTo("codex");
        await Assert.That(FakeRegisterAi.Option(taken[0], ApprovalWords.Option)).IsEqualTo(ApprovalWords.Unset);
        await Assert.That(tool.Approvals.ContainsKey("codex")).IsFalse();
        await Assert.That(await File.ReadAllTextAsync(following.Settings.Where)).Contains("\"toolsWithoutAsking\": \"off\"");

        // A project set up from the page while it is off carries the word that takes an approval away.
        rig.Host.Pick = FolderPick.Of(project.Path);

        await Assert.That((await rig.ActAsync("""{"action":"register-in-project","client":"codex"}""")).Status).IsEqualTo(204);
        await Assert.That(await StateContainingAsync(stream, RegistrationClient.Codex.ProjectHint)).IsNotNull();
        await Assert.That(FakeRegisterAi.Option(Changes(tool)[^1], "--scope")).IsEqualTo("project");
        await Assert.That(FakeRegisterAi.Option(Changes(tool)[^1], ApprovalWords.Option)).IsEqualTo(ApprovalWords.Unset);

        // Switched on: asked for again where the entry differs, and a project set up after it carries it.
        await Assert.That((await rig.ActAsync("""{"action":"tools-without-asking","on":"true"}""")).Status).IsEqualTo(204);
        await Assert.That(await StateContainingAsync(stream, "Every app BrowserAI is set up in may use its tools without asking")).IsNotNull();
        await Assert.That(FakeRegisterAi.Option(Changes(tool)[^1], "--client")).IsEqualTo("codex");
        await Assert.That(FakeRegisterAi.Option(Changes(tool)[^1], ApprovalWords.Option)).IsEqualTo(ApprovalWords.Approve);
        await Assert.That(tool.Approvals.GetValueOrDefault("codex")).IsEqualTo(ApprovalWords.Approve);

        await Assert.That((await rig.ActAsync("""{"action":"register-in-project","client":"claude-code"}""")).Status).IsEqualTo(204);
        await Assert.That(await StateContainingAsync(stream, RegistrationClient.ClaudeCode.ProjectHint)).IsNotNull();
        await Assert.That(FakeRegisterAi.Option(Changes(tool)[^1], "--client")).IsEqualTo("claude-code");
        await Assert.That(FakeRegisterAi.Option(Changes(tool)[^1], "--scope")).IsEqualTo("project");
        await Assert.That(FakeRegisterAi.Option(Changes(tool)[^1], ApprovalWords.Option)).IsEqualTo(ApprovalWords.Approve);

        // An app switched off loses its entry, a start after it leaves it out, and switched on
        // again it is set up with the approval.
        await Assert.That((await rig.ActAsync("""{"action":"set-up-in","client":"codex","on":"false"}""")).Status).IsEqualTo(204);
        await Assert.That(await StateContainingAsync(stream, "BrowserAI is no longer set up in Codex, and no start of BrowserAI sets it up again.")).IsNotNull();
        await Assert.That(tool.UserEntry("codex")).IsNull();

        var changes = Changes(tool).Count;
        var start = await following.FollowAsync(RegistrationIntent.Start);

        await Assert.That(start.Wrote).IsFalse();
        await Assert.That(Changes(tool).Count).IsEqualTo(changes);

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

        // Claude Code set up, whose approval RegisterAI 0.4.0 does not read, and Codex with no entry.
        tool.Register("claude-code", server);

        var state = StateFor(
            install.Path,
            server,
            [
                ClientFor(RegistrationClient.ClaudeCode, server, RegistrationOwnership.OursAndPresent),
                ClientFor(RegistrationClient.Codex, null, RegistrationOwnership.Absent),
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

        html = await StateContainingAsync(stream, "BrowserAI took back the approval it gave, where it had given one.");

        await Assert.That(html).IsNotNull();
        await Assert.That(html!).Contains(SwitchOf("tools-without-asking", "Let apps use every BrowserAI tool without asking", on: false, client: null));
        await Assert.That(Changes(tool)).IsEmpty();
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
                    ClientFor(RegistrationClient.ClaudeCode, server, RegistrationOwnership.OursAndPresent),
                    ClientFor(RegistrationClient.Codex, server, RegistrationOwnership.OursAndPresent, toolApproval: ApprovalWords.None),
                ]),
        };

        await using var rig = await PageRig.CreateAsync(registration: registration);

        var address = await rig.HandOutAsync(PageKind.Setup);

        using var stream = await rig.StreamAsync(address, 1, "setup");

        _ = await PageRig.GetAsync(address);

        var html = await StateContainingAsync(stream, "Codex's entry for BrowserAI sets no approval, so Codex asks as its own settings say.");

        await Assert.That(html).IsNotNull();
        await Assert.That(html!).Contains(PageContent.Text("RegisterAI does not report whether Claude Code asks before it uses a BrowserAI tool."));
        await Assert.That(html).DoesNotContain("did not make the apps follow these settings");

        registration.RaiseFollowed(new FollowOutcome(RegistrationIntent.Start, DateTimeOffset.Now, "BrowserAI is stopping, so nothing was set up or removed.", [], Wrote: false));

        html = await StateContainingAsync(stream, "BrowserAI did not make the apps follow these settings.");

        await Assert.That(html).IsNotNull();
        await Assert.That(html!).Contains("<summary id=\"d-followed-s\">Show details</summary><pre>BrowserAI is stopping, so nothing was set up or removed.</pre>");
    }

    /// <summary>
    /// What an app's entry reads about asking is one sentence on its card for an entry of this
    /// install's, and none for an app with no such entry or none found.
    /// </summary>
    /// <remarks>
    /// The four readings are RegisterAI 0.4.0's: <c>approve</c>, <c>none</c>, another word of the
    /// app's own, and nothing reported. Red against a sentence that took any word for an approval.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnEntrysApprovalReadingIsOneSentenceOnItsCard()
    {
        const string Server = @"C:\Users\someone\AppData\Local\BrowserAI.app\current\BrowserAI.exe";

        await Assert.That(SetupContent.ApprovalSentence(ClientFor(RegistrationClient.Codex, Server, RegistrationOwnership.OursAndPresent, toolApproval: ApprovalWords.Approve)))
            .IsEqualTo("Codex may use every BrowserAI tool without asking.");
        await Assert.That(SetupContent.ApprovalSentence(ClientFor(RegistrationClient.Codex, Server, RegistrationOwnership.OursAndStale, toolApproval: ApprovalWords.None)))
            .IsEqualTo("Codex's entry for BrowserAI sets no approval, so Codex asks as its own settings say.");
        await Assert.That(SetupContent.ApprovalSentence(ClientFor(RegistrationClient.Codex, Server, RegistrationOwnership.OursAndPresent, toolApproval: "prompt")))
            .IsEqualTo("Codex's entry for BrowserAI sets its approval to 'prompt', a word of Codex's own.");
        await Assert.That(SetupContent.ApprovalSentence(ClientFor(RegistrationClient.ClaudeCode, Server, RegistrationOwnership.OursAndPresent)))
            .IsEqualTo("RegisterAI does not report whether Claude Code asks before it uses a BrowserAI tool.");

        await Assert.That(SetupContent.ApprovalSentence(ClientFor(RegistrationClient.Codex, null, RegistrationOwnership.Absent, toolApproval: ApprovalWords.Approve))).IsNull();
        await Assert.That(SetupContent.ApprovalSentence(ClientFor(RegistrationClient.Codex, @"D:\else\current\BrowserAI.exe", RegistrationOwnership.Foreign, toolApproval: ApprovalWords.Approve))).IsNull();
        await Assert.That(SetupContent.ApprovalSentence(ClientFor(RegistrationClient.Codex, Server, RegistrationOwnership.OursAndPresent, clientPath: null, toolApproval: ApprovalWords.Approve))).IsNull();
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

        var refused = ClientFor(RegistrationClient.ClaudeCode, Server, RegistrationOwnership.OursAndPresent, toolApproval: ApprovalWords.Deny);

        // All three at once, so that a red run names each part that reads it wrong.
        using (Assert.Multiple())
        {
            await Assert.That(PageParts.SetupOf(refused)).IsEqualTo(("Set up, its tools refused", "warn", "warn"));
            await Assert.That(SetupContent.Sentence(refused))
                .IsEqualTo("BrowserAI is set up for all your Claude Code projects, but Claude Code offers none of its tools.");
            await Assert.That(SetupContent.ApprovalSentence(refused))
                .IsEqualTo("A rule in Claude Code's own settings refuses every BrowserAI tool. BrowserAI leaves your own rules as they are, so take it out there to use BrowserAI in Claude Code.");
        }

        // Any other word leaves the card as it was.
        var asking = ClientFor(RegistrationClient.ClaudeCode, Server, RegistrationOwnership.OursAndPresent, toolApproval: "ask");

        await Assert.That(PageParts.SetupOf(asking)).IsEqualTo(("Set up for all your projects", "ok", "checkCircle"));
        await Assert.That(SetupContent.Sentence(asking)).IsEqualTo("Every new Claude Code conversation can use BrowserAI, in any folder.");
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
                ClientFor(RegistrationClient.ClaudeCode, server, RegistrationOwnership.OursAndStale),
                ClientFor(RegistrationClient.Codex, null, RegistrationOwnership.Absent),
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
    /// The install page names the whole command Claude Code and Codex start: BrowserAI.exe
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
            .Contains("Claude Code and Codex start: &quot;C:\\Users\\someone\\AppData\\Local\\BrowserAI.app\\current\\BrowserAI.exe&quot; --mcp\n");

        await Assert.That(Where(Server, [RegistrationTarget.McpArgument, SignInTask.DataRootArgument, @"C:\Users\someone\BrowserAI data"]))
            .Contains("&quot;C:\\Users\\someone\\AppData\\Local\\BrowserAI.app\\current\\BrowserAI.exe&quot; --mcp --data-root &quot;C:\\Users\\someone\\BrowserAI data&quot;\n");

        // ⚠️ AND A DATA ROOT WITH NO SPACE IN IT IS QUOTED TOO, round 2 of the texts
        // review, 2026-10-10, #89: the line a person runs by hand on the same page quotes
        // every value (RegistrationClient.Typed), so the page's own line takes that rule.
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
        RegistrationClient who,
        string? registered,
        RegistrationOwnership ownership,
        string? clientPath = @"C:\double\client.exe",
        string? toolApproval = null,
        string? projectDirectory = null,
        RegistrationView? projectScope = null) =>
        new()
        {
            Client = who,
            ClientPath = clientPath,
            ServerComposed = true,
            UserScope = new RegistrationView(RegistrationScope.User, "<constructed>", registered, ownership, null, ToolApproval: toolApproval),
            ProjectDirectory = projectDirectory,
            ProjectScope = projectScope,
        };
}
