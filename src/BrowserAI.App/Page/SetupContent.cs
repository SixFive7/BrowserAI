// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.Proxy;
using BrowserAI.Registration;

namespace BrowserAI.App.Page;

/// <summary>
/// The page behind the home's <i>Claude Code and Codex</i> card: how each app is set up, the
/// buttons that change it, and what a person troubleshooting needs, folded.
/// </summary>
/// <remarks>
/// <para>
/// <b>The status page's registration, moved behind its card</b> (40 a). <b>Every button names
/// its app</b>, the maintainer's words of 2026-09-24 verbatim: <i>"I easy I want separate
/// control over system level registration between codex and claude."</i> No action here
/// applies to both at once, one runs at a time, and a state offers only what it allows.
/// </para>
/// <para>
/// <b>42 a</b>: an app is <i>set up</i>, never <i>registered</i>, on the page. <b>45 a</b>:
/// where each app was found and what its entry starts are folded under <i>Details for
/// troubleshooting</i>.
/// </para>
/// <para>
/// <b>The words about scope are OutlookAI's</b>, <i>"for all my ... projects"</i>, because two
/// products in one estate describing one mechanism differently is how a person learns it
/// twice. <i>Its words for one project were here as well until 2026-12-25, when the setup in
/// one project went (the maintainer's 235).</i>
/// </para>
/// <para>
/// <b>BrowserAI's settings are here since 2026-12-21</b>, the maintainer's 229, 231 b and 232 b:
/// each app's card has its switch, which every start of BrowserAI follows, and what its entry
/// reads about asking; one switch above the cards says whether apps may use every BrowserAI tool
/// without asking, and what it covers. A removal for all of an app's projects is that app's
/// switch turned off, so no button does it any more, and a set-up button is offered while the
/// switch is on. The build's design and wording, for his review.
/// </para>
/// </remarks>
internal static class SetupContent
{
    /// <summary>The setup page's main part.</summary>
    /// <param name="view">What is true now.</param>
    /// <returns>The HTML.</returns>
    public static string Render(PageView view)
    {
        ArgumentNullException.ThrowIfNull(view);

        var html = new StringBuilder()
            .Append(PageContent.Crumbs(view.Tab, "Claude Code and Codex"))
            .Append(PageContent.Title(
                "Claude Code and Codex",
                "Your agents reach BrowserAI through these apps, and each is set up on its own. Setting one up for all your projects writes one entry in that app's own settings."));

        PageContent.AppendNote(html, view.Note);

        if (view.Registering is { Length: > 0 } working)
        {
            _ = html.Append("<p class=\"working-line\" role=\"status\">").Append(PageContent.Text(working)).Append("</p>\n");
        }

        switch (view.Registration)
        {
            case null:
                _ = html.Append("<p class=\"small\">Reading how BrowserAI is set up in Claude Code and Codex.</p>\n");
                break;

            case { State: null } failed:
                _ = html.Append("<p>BrowserAI could not read how it is set up.</p>\n");
                PageContent.AppendDetails(html, "d-read", failed.Failure);
                _ = html.Append("<p>").Append(PageContent.Button("b-read-registration", "read-registration", "Read it again")).Append("</p>\n");
                break;

            case { State: { } state } read:
                _ = html.Append("<p class=\"small read-at\">").Append(PageContent.Text($"Read at {PageWords.ClockToTheSecond(read.ReadAt)}."))
                    .Append(' ').Append(PageContent.Button("b-read-registration", "read-registration", "Read again", "btn quiet", "refresh")).Append("</p>\n");

                var settings = read.Settings?.Settings;

                _ = html.Append(SettingsCard(read.Settings, view.Followed, offerActions: view.Registering is null));

                foreach (var client in state.Clients)
                {
                    _ = html.Append(AppCard(client, settings, view.Followed, offerActions: view.Registering is null));
                }

                break;
        }

        return html.ToString();
    }

    /// <summary>The one sentence about how an app is set up, in the page's words.</summary>
    /// <remarks>
    /// <b>The same reading as the line under the home's card</b>, <see cref="PageParts.SetupOf"/>,
    /// in the same order: an app that is not on this PC first, then what its own settings say.
    /// A reason RegisterAI or the reader gave is folded under the details, since it is theirs.
    /// </remarks>
    /// <param name="client">The app's state.</param>
    /// <returns>The sentence.</returns>
    public static string Sentence(ClientState client)
    {
        ArgumentNullException.ThrowIfNull(client);

        var app = client.Client.DisplayName;

        if (client.Unanswered is not null || (client.ClientFound && client.UserScope.Unreadable is not null))
        {
            return $"BrowserAI cannot tell how {app} is set up. The details below say why.";
        }

        if (!client.ClientFound)
        {
            return $"{app} was not found on this PC, so BrowserAI is not set up in it.";
        }

        return client.UserScope.Ownership switch
        {
            RegistrationOwnership.OursAndPresent when client.UserScope.ToolApproval is ApprovalWords.Deny => $"BrowserAI is set up for all your {app} projects, but {app} offers none of its tools.",
            RegistrationOwnership.OursAndPresent => $"Every new {app} conversation can use BrowserAI, in any folder.",
            RegistrationOwnership.OursAndStale => $"{app} is set up to start a file that is not this install's BrowserAI, so it cannot reach BrowserAI. Repair it to point it at this install.",
            RegistrationOwnership.Foreign => $"Another BrowserAI is set up in {app}, at {client.UserScope.Command}. Nothing here changes it.",
            _ => $"BrowserAI is not set up for your {app} projects.",
        };
    }

    /// <summary>The sentence under the approval switch, which says what it covers.</summary>
    /// <remarks>
    /// <b>It names no app and no app's own setting</b> (231 b and 232 b): RegisterAI sets the
    /// approval in every app, and each card says what its settings say. <i>Corrected 2026-12-25
    /// (previously "..., wherever RegisterAI can set it. Switched off, BrowserAI takes back the
    /// approval it gave."), for RegisterAI 1.0.0</i>, which sets it in Claude Code too, and which
    /// takes out an approval of the whole server that a person wrote as well.
    /// </remarks>
    public const string ApprovalCovers =
        "It covers every BrowserAI tool, in every app BrowserAI is set up in, for all your projects. A rule of your own in an app's settings can still refuse them or make the app ask. Switched off, BrowserAI takes the approval out of each app's settings, also one you wrote there.";

    /// <summary>What an app's entry reads about asking before BrowserAI's tools are used, or <see langword="null"/> where it has no entry of this install's.</summary>
    /// <param name="client">The app's state.</param>
    /// <param name="settings">BrowserAI's settings, or <see langword="null"/> when they could not be read.</param>
    /// <param name="report">What the last pass that followed the settings concluded for the app, or <see langword="null"/>.</param>
    /// <returns>The sentence.</returns>
    /// <remarks>
    /// <b>RegisterAI's reading, in the page's words</b>: <c>approve</c>, no setting at all, another
    /// word the app itself uses, or nothing reported. The build's wording, for his review.
    /// ⚠️ <i>Added 2026-12-21 by addition</i>: <c>deny</c>, which RegisterAI's candidate of 0.5.0
    /// reads for Claude Code where a deny rule in the person's settings covers the server, and
    /// which a register leaves as it is, is said to be a rule of theirs that refuses every tool.
    /// ⚠️ <i>Added 2026-12-25 by addition, for RegisterAI 1.0.0</i>: <c>ask</c> is a rule of theirs as
    /// well, nothing reported means the app's settings could not be read, and where the last pass
    /// could not set the approval or take it out, the sentence says that and points at the details,
    /// which carry RegisterAI's own words (<see cref="NotAsAsked"/>).
    /// </remarks>
    public static string? ApprovalSentence(ClientState client, RegistrationSettings? settings, RegistrationReport? report)
    {
        ArgumentNullException.ThrowIfNull(client);

        if (!client.ClientFound || client.UserScope.Ownership is not (RegistrationOwnership.OursAndPresent or RegistrationOwnership.OursAndStale))
        {
            return null;
        }

        var app = client.Client.DisplayName;
        var below = NotAsAsked(client, settings, report) is not null;
        const string Why = " The details below say why.";

        return client.UserScope.ToolApproval switch
        {
            ApprovalWords.Approve when below => $"{app} still uses every BrowserAI tool without asking, because BrowserAI could not take its approval out of {app}'s settings.{Why}",
            ApprovalWords.Approve => $"{app} may use every BrowserAI tool without asking.",
            ApprovalWords.None when below => $"BrowserAI could not set its approval in {app}'s settings, so {app} asks as its own settings say.{Why}",
            ApprovalWords.None => $"{app}'s settings give BrowserAI no approval, so {app} asks as its own settings say.",
            ApprovalWords.Ask => $"A rule in {app}'s own settings makes {app} ask before every BrowserAI tool.{(settings?.ToolsWithoutAsking is ToolsWithoutAsking.Off ? string.Empty : " Take it out there to use them without asking.")}",
            ApprovalWords.Deny => $"A rule in {app}'s own settings refuses every BrowserAI tool. BrowserAI never takes such a rule out, so take it out there to use BrowserAI in {app}.",
            { Length: > 0 } word => $"{app}'s entry for BrowserAI sets its approval to '{word}', a word of {app}'s own.",
            _ => $"BrowserAI could not read whether {app} asks before it uses a BrowserAI tool.{(below ? Why : string.Empty)}",
        };
    }

    /// <summary>
    /// What RegisterAI said in the last pass about an app's approval that is still not as the
    /// switch says, or <see langword="null"/> when it said nothing or the app follows it now.
    /// </summary>
    /// <param name="client">The app's state, read after that pass or before it.</param>
    /// <param name="settings">BrowserAI's settings, or <see langword="null"/> when they could not be read.</param>
    /// <param name="report">What the pass concluded for the app, or <see langword="null"/>.</param>
    /// <returns>RegisterAI's words.</returns>
    private static string? NotAsAsked(ClientState client, RegistrationSettings? settings, RegistrationReport? report) =>
        settings?.ApprovalDiffers(client.UserScope.ToolApproval) is true ? report?.ApprovalAdvice : null;

    /// <summary>The switch for using every BrowserAI tool without asking, and what the last pass that followed the settings could not do.</summary>
    private static string SettingsCard(RegistrationSettingsReading? reading, FollowOutcome? followed, bool offerActions)
    {
        var html = new StringBuilder("<section class=\"card settings-card\" id=\"settings\"><h2>Using BrowserAI's tools</h2>\n");

        if (reading is { Settings: { } settings })
        {
            var on = settings.ToolsWithoutAsking is not ToolsWithoutAsking.Off;
            var label = "Let apps use every BrowserAI tool without asking";

            _ = html.Append("<div class=\"setting\">")
                .Append(offerActions ? PageContent.Switch("b-tools-without-asking", "tools-without-asking", label, on) : "<p>" + PageContent.Text(label + (on ? ": on." : ": off.")) + "</p>")
                .Append("<p class=\"small\">").Append(PageContent.Text(ApprovalCovers)).Append("</p></div>\n");
        }
        else
        {
            _ = html.Append("<p>BrowserAI's settings could not be read, so they cannot be changed here, and no start of BrowserAI sets anything up or removes anything until they can.</p>\n");
            PageContent.AppendDetails(html, "d-settings", reading?.Unreadable);
        }

        if (followed is not null)
        {
            var at = PageWords.ClockToTheSecond(followed.At);
            var failed = followed.Clients.Where(client => !client.Report.IsWhatWasAskedFor).ToList();

            if (followed.NotFollowed is { } why)
            {
                _ = html.Append("<p class=\"small\">").Append(PageContent.Text($"At {at}, BrowserAI did not make the apps follow these settings.")).Append("</p>");
                PageContent.AppendDetails(html, "d-followed", why);
            }
            else if (failed.Count > 0)
            {
                _ = html.Append("<p class=\"small\">").Append(PageContent.Text($"At {at}, BrowserAI could not make {string.Join(" and ", failed.Select(client => client.DisplayName))} follow these settings.")).Append("</p>");
                PageContent.AppendDetails(html, "d-followed", string.Join("\n", failed.Select(client => client.Report.Detail)));
            }
        }

        return html.Append("</section>\n").ToString();
    }

    /// <summary>One app's card: its state, its switch, its button and its details.</summary>
    /// <param name="client">The app's state.</param>
    /// <param name="settings">BrowserAI's settings, or <see langword="null"/> when they could not be read.</param>
    /// <param name="followed">The last pass that followed the settings, or <see langword="null"/>.</param>
    /// <param name="offerActions">Whether its controls are offered.</param>
    /// <returns>The HTML.</returns>
    internal static string AppCard(ClientState client, RegistrationSettings? settings, FollowOutcome? followed, bool offerActions)
    {
        ArgumentNullException.ThrowIfNull(client);

        var who = client.Client;
        var report = followed?.For(who.Key)?.Report;
        var name = who.DisplayName;
        var html = new StringBuilder("<article class=\"card app-card\" id=\"client-").Append(PageContent.Text(who.Key)).Append("\">")
            .Append("<div class=\"head\">").Append(PageContent.Badge(who.Key is "codex" ? KnownClients.Codex : KnownClients.ClaudeCode))
            .Append("<h2>").Append(PageContent.Text(name)).Append("</h2>").Append(PageParts.SetupLine(client)).Append("</div>\n")
            .Append("<p>").Append(PageContent.Text(Sentence(client))).Append("</p>\n");

        if (ApprovalSentence(client, settings, report) is { } approval)
        {
            _ = html.Append("<p class=\"approval-line\">").Append(PageContent.Text(approval)).Append("</p>\n");
        }

        if (settings is not null)
        {
            var on = settings.IsSetUpIn(who);
            var label = $"Keep BrowserAI set up for all my {name} projects";
            var what = on
                ? $"Each start of BrowserAI sets it up again when its own entry is missing or out of date. Switch it off to remove BrowserAI's entry from {name}."
                : $"Each start of BrowserAI leaves it out of {name}, and removes an entry of its own there. Switch it on to set it up.";

            _ = html.Append("<div class=\"setting\">")
                .Append(offerActions ? PageContent.Switch("b-set-up-in-" + who.Key, "set-up-in", label, on, ("client", who.Key)) : "<p>" + PageContent.Text(label + (on ? ": on." : ": off.")) + "</p>")
                .Append("<p class=\"small\">").Append(PageContent.Text(what)).Append("</p></div>\n");
        }

        // Offered while the app's switch is on: switched off, the switch is how it is set up.
        if (offerActions && client.MayRegister && settings?.IsSetUpIn(who) is true)
        {
            var (label, what) = client.UserScope.Ownership switch
            {
                RegistrationOwnership.OursAndStale => ($"Repair the {name} setup", "Points that entry at this install."),
                RegistrationOwnership.OursAndPresent => ($"Set up again for all my {name} projects", "Rewrites the entry as BrowserAI writes it, which undoes your own edits to it."),
                _ => ($"Set up for all my {name} projects", $"Writes one entry in your own {name} settings."),
            };

            _ = html.Append("<div class=\"actions\">")
                .Append(Action("register", who.Key, label, what, client.UserScope.Ownership is RegistrationOwnership.OursAndStale or RegistrationOwnership.Absent ? "btn primary" : "btn"))
                .Append("</div>\n");
        }

        var said = NotAsAsked(client, settings, report) is { } words
            ? $"RegisterAI said at {PageWords.ClockToTheSecond(followed!.At)}: {words}"
            : null;

        return html.Append(Trouble(client, said)).Append("</article>\n").ToString();
    }

    private static string Action(string action, string client, string label, string what, string style) =>
        "<p class=\"action\">" + PageContent.Button("b-" + action + "-" + client, action, label, style, null, ("client", client))
        + " <span class=\"small\">" + PageContent.Text(what) + "</span></p>";

    /// <summary>Where the app was found, what its entry starts, and what RegisterAI said about its approval, folded (45 a).</summary>
    private static string Trouble(ClientState client, string? approval)
    {
        var lines = new List<string>
        {
            client.ClientPath is { Length: > 0 } found ? $"{client.Client.DisplayName} found at: {found}" : $"{client.Client.DisplayName} was not found on this PC.",
            $"Its settings: {client.UserScope.File}",
            client.UserScope.Command is { Length: > 0 } command ? $"Its entry for BrowserAI starts: {command}" : "Its settings have no entry for BrowserAI.",
        };

        if (approval is not null)
        {
            lines.Add(approval);
        }

        if (client.UserScope.Unreadable is { Length: > 0 } unreadable)
        {
            lines.Add(unreadable);
        }

        if (client.Unanswered is { Length: > 0 } unanswered)
        {
            lines.Add(unanswered);
        }

        var id = "d-trouble-" + client.Client.Key;

        return "<details class=\"trouble\" id=\"" + id + "\"><summary id=\"" + id + "-s\">Details for troubleshooting</summary><pre>"
            + PageContent.Lines(string.Join('\n', lines)) + "</pre></details>\n";
    }
}
