// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.Registration;

namespace BrowserAI.App.Page;

/// <summary>
/// The page behind the home's <i>Your AI apps</i> card: how each app is set up, the
/// buttons that change it, what RegisterAI said about it, and what a person troubleshooting
/// needs, folded.
/// </summary>
/// <remarks>
/// <para>
/// <b>The status page's registration, moved behind its card</b> (40 a). <b>Every button names
/// its app</b>, the maintainer's decision of 2026-09-24 that each app is controlled on its own.
/// No set-up here applies to two apps at once, one runs at a time, and a state offers only what it
/// allows.
/// </para>
/// <para>
/// ⚠️ <b>One card per app RegisterAI answered about, and no app is named in this file</b>, since
/// 2026-12-26, the maintainer's words verbatim: <i>"If at a later date we add more providers and
/// harnesses to registerai I do not want to have to change the code of browserai or outlookai other
/// than including the latest registerai."</i> The page's title was <i>Claude Code and Codex</i> until
/// then. <b>What RegisterAI says about an app stands on its card, not folded</b>: its error, each
/// advice, and the line that makes a failed change by hand. When it gives no answer there are no
/// cards, and the page says so once. <b>Its sentences can name RegisterAI</b>, so the page says once,
/// under its title, what that is; the build's wording, for his review.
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
            .Append(PageContent.Crumbs(view.Tab, PageContent.AppsTitle))
            .Append(PageContent.Title(
                PageContent.AppsTitle,
                "Your agents reach BrowserAI through these apps, and each is set up on its own. Setting one up for all your projects writes one entry in that app's own settings. BrowserAI writes those entries with RegisterAI, a small program that comes with it."));

        PageContent.AppendNote(html, view.Note);

        if (view.Registering is { Length: > 0 } working)
        {
            _ = html.Append("<p class=\"working-line\" role=\"status\">").Append(PageContent.Text(working)).Append("</p>\n");
        }

        switch (view.Registration)
        {
            case null:
                _ = html.Append("<p class=\"small\">Reading how BrowserAI is set up in your AI apps.</p>\n");
                break;

            case { State: null } failed:
                _ = html.Append("<p>BrowserAI could not read how it is set up.</p>\n");
                PageContent.AppendDetails(html, "d-read", failed.Failure);
                _ = html.Append("<p>").Append(PageContent.Button("b-read-registration", "read-registration", "Read it again")).Append("</p>\n");
                break;

            case { State: { } state } read:
                _ = html.Append("<p class=\"small read-at\">").Append(PageContent.Text($"Read at {PageWords.ClockToTheSecond(read.ReadAt)}."))
                    .Append(' ').Append(PageContent.Button("b-read-registration", "read-registration", "Read again", "btn quiet", "refresh")).Append("</p>\n");

                _ = html.Append(SettingsCard(read.Settings, view, state));

                if (state.Unanswered is { } unanswered)
                {
                    _ = html.Append("<section class=\"card settings-card\" id=\"no-answer\"><h2>Your AI apps are not shown</h2>\n<p>")
                        .Append(PageContent.Text(NoAnswer)).Append("</p>");
                    PageContent.AppendDetails(html, "d-unanswered", unanswered);
                    _ = html.Append("</section>\n");
                }

                foreach (var client in state.Clients)
                {
                    _ = html.Append(AppCard(client, read.Settings?.Settings, view.SaidOf(client.Client.Key), view.Now, offerActions: view.Registering is null));
                }

                break;
        }

        return html.ToString();
    }

    /// <summary>What the page says where RegisterAI gave no answer about any app.</summary>
    /// <remarks>
    /// <b>Said once, with the reason folded under it</b>, since there is no app to say it of. Added
    /// 2026-12-26; the build's wording, for his review.
    /// </remarks>
    public const string NoAnswer =
        "BrowserAI could not find out which AI apps are on this PC and how it is set up in them. That does not mean it is not set up. The next start of BrowserAI tries again.";

    /// <summary>The one sentence about how an app is set up, in the page's words.</summary>
    /// <remarks>
    /// <b>The same reading as the line under the home's card</b>, <see cref="PageParts.SetupOf"/>,
    /// in the same order: an app that is not on this PC first, then what its own settings say.
    /// A reason RegisterAI gave stands under it on the card, in RegisterAI's words. An app it could
    /// not read has that reason alone, because every one of them says that what is registered there
    /// is not known.
    /// </remarks>
    /// <param name="client">The app's state.</param>
    /// <param name="told">What RegisterAI's own words on the card say already, which this leaves to them.</param>
    /// <param name="switchedOff">Whether the person switched the app off here, where the card offers no repair.</param>
    /// <returns>The sentence, or <see langword="null"/> where RegisterAI's words say all of it.</returns>
    public static string? Sentence(ClientState client, Told told = default, bool switchedOff = false)
    {
        ArgumentNullException.ThrowIfNull(client);

        var app = client.Client.DisplayName;

        if (!client.ClientFound)
        {
            return $"{app} was not found on this PC, so BrowserAI is not set up in it.";
        }

        if (client.UserScope.Unreadable is not null)
        {
            return told.Unread ? null : $"BrowserAI cannot tell how {app} is set up.";
        }

        return client.UserScope.Ownership switch
        {
            RegistrationOwnership.OursAndPresent when (client.UserScope.Enabled is false && told.SwitchedOff) || (client.UserScope.Enabled is not false && client.UserScope.ToolApproval is ApprovalWords.Deny && told.Approval) => $"BrowserAI is set up for all your {app} projects.",
            RegistrationOwnership.OursAndPresent when client.UserScope.Enabled is false => $"BrowserAI is set up for all your {app} projects, but its entry is switched off in {app}, so {app} does not start it.",
            RegistrationOwnership.OursAndPresent when client.UserScope.ToolApproval is ApprovalWords.Deny => $"BrowserAI is set up for all your {app} projects, but {app} offers none of its tools.",
            RegistrationOwnership.OursAndPresent => $"Every new {app} conversation can use BrowserAI, in any folder.",
            RegistrationOwnership.OursAndStale when switchedOff => $"{app} still has an entry for BrowserAI that starts a file that is not this install's. BrowserAI is switched off for {app}, so its next start tries again to remove that entry.",
            RegistrationOwnership.OursAndStale => $"{app} is set up to start a file that is not this install's BrowserAI, so it cannot reach BrowserAI. Repair it to point it at this install.",
            RegistrationOwnership.Foreign when !told.Foreign => $"Another BrowserAI is set up in {app}, at {client.UserScope.Command}. Nothing here changes it.",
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

    /// <summary>What resetting settings that stay unreadable does, said before the click.</summary>
    /// <remarks>
    /// <b>A button that resets and keeps the file</b>, the maintainer's words of 2026-12-28, verbatim:
    /// <i>"260.5 would it not be better to offer the user to reset to defaults? we are talking about
    /// browserai settings right? what settings even are there?"</i> <i>Corrected that day (previously
    /// "Words and the folder, and no button that deletes", the build's choice of the same day, whose
    /// text sent the person to the folder to delete the file)</i>. The defaults are said in full,
    /// because they undo what a person had switched off. The button is there only while the file
    /// cannot be read; settings that can be read have their switches.
    /// </remarks>
    public const string StartOver =
        "If reading them again does not help, reset them to the defaults. BrowserAI then sets itself up right away in every AI app it finds, also one you had switched off, and those apps may use its tools without asking you. The file it cannot read is kept: it stays in BrowserAI's data folder under a new name with the date and time. After that you can switch off here what you do not want.";

    /// <summary>What an app's entry reads about asking before BrowserAI's tools are used, or <see langword="null"/> where it has no entry of this install's.</summary>
    /// <param name="client">The app's state.</param>
    /// <param name="settings">BrowserAI's settings, or <see langword="null"/> when they could not be read.</param>
    /// <param name="told">What RegisterAI's own words on the card say already, which this leaves to them.</param>
    /// <returns>The sentence.</returns>
    /// <remarks>
    /// <b>RegisterAI's reading, in the page's words</b>: <c>approve</c>, no setting at all, another
    /// word the app itself uses, or nothing reported. The build's wording, for his review.
    /// ⚠️ <i>Added 2026-12-21 by addition</i>: <c>deny</c>, which RegisterAI
    /// reads where a deny rule in the person's settings covers the server, and
    /// which a register leaves as it is, is said to be a rule of theirs that refuses every tool.
    /// ⚠️ <i>Added 2026-12-25 by addition, for RegisterAI 1.0.0</i>: <c>ask</c> is a rule of theirs as
    /// well, and nothing reported means the app's settings could not be read.
    /// ⚠️ <i>Corrected 2026-12-26 (previously it also said that BrowserAI could not set its approval
    /// or take it out, and that the details said why)</i>: why is RegisterAI's sentence, which stands
    /// under this one (<see cref="Said"/>). An app that uses the tools without asking while the switch
    /// is off is said to do so: one that has no setting for it always does.
    /// ⚠️ <i>Added 2026-12-26 by addition</i>: where RegisterAI's words on the card say why the app asks,
    /// refuses, goes on without asking or could not be read, this says nothing, because theirs name the
    /// rule and its file, and the rule can be an organisation's. What no approval means for the person
    /// is not in their words, and stays.
    /// </remarks>
    public static string? ApprovalSentence(ClientState client, RegistrationSettings? settings, Told told = default)
    {
        ArgumentNullException.ThrowIfNull(client);

        if (!client.ClientFound || client.UserScope.Ownership is not (RegistrationOwnership.OursAndPresent or RegistrationOwnership.OursAndStale))
        {
            return null;
        }

        var app = client.Client.DisplayName;
        var off = settings?.ToolsWithoutAsking is ToolsWithoutAsking.Off;

        return client.UserScope.ToolApproval switch
        {
            ApprovalWords.Approve when off && told.Approval => null,
            ApprovalWords.Ask or ApprovalWords.Deny or null when told.Approval => null,
            ApprovalWords.Approve when off => $"{app} still uses every BrowserAI tool without asking, although that is switched off here.",
            ApprovalWords.Approve => $"{app} may use every BrowserAI tool without asking.",
            ApprovalWords.None => $"{app}'s settings give BrowserAI no approval, so {app} asks as its own settings say.",
            ApprovalWords.Ask => $"A rule in {app}'s own settings makes {app} ask before every BrowserAI tool.{(off ? string.Empty : " Take it out there to use them without asking.")}",
            ApprovalWords.Deny => $"A rule in {app}'s own settings refuses every BrowserAI tool. BrowserAI never takes such a rule out, so take it out there to use BrowserAI in {app}.",
            { Length: > 0 } word => $"{app}'s entry for BrowserAI sets its approval to '{word}', a word of {app}'s own.",
            _ => $"BrowserAI could not read whether {app} asks before it uses a BrowserAI tool.",
        };
    }

    /// <summary>
    /// Whether an app is as BrowserAI's settings ask, by what was read last: what a pass before that
    /// reading could not do is then no longer so, and is not said any more. An app without an entry that
    /// BrowserAI still has to be taken out of is not (<see cref="RegistrationSettings.ToTakeOut"/>): what
    /// a reading finds says nothing of an approval left behind, so why stands until a start has made it so.
    /// </summary>
    /// <param name="client">The app's state.</param>
    /// <param name="settings">BrowserAI's settings, or <see langword="null"/> when they could not be read.</param>
    /// <returns>Whether it is.</returns>
    private static bool IsAsAsked(ClientState client, RegistrationSettings? settings) =>
        settings is not null
        && client.ClientFound
        && client.Error is null
        && client.UserScope.Unreadable is null
        && (settings.IsSetUpIn(client.Client.Key)
            ? client.UserScope.Ownership is RegistrationOwnership.OursAndPresent && settings.ApprovalIsAsAsked(client.UserScope.ToolApproval)
            : client.UserScope.Ownership is RegistrationOwnership.Foreign
                || (client.UserScope.Ownership is RegistrationOwnership.Absent && !settings.ToTakeOut.Contains(client.Client.Key)));

    /// <summary>
    /// Whether RegisterAI's line for a change that failed still does what was asked and no more, by what
    /// was read last: the line that adds is for an app without an entry, and the one that removes for
    /// an entry of ours, or one that may be. Added 2026-12-27.
    /// </summary>
    private static bool LineFits(ClientState client, RegistrationSettings? settings) =>
        settings is not null
        && (settings.IsSetUpIn(client.Client.Key)
            ? client.UserScope is { Unreadable: null, Ownership: RegistrationOwnership.Absent }
            : client.UserScope.Unreadable is not null || client.UserScope.Ownership is RegistrationOwnership.OursAndPresent or RegistrationOwnership.OursAndStale);

    /// <summary>What RegisterAI's own words on an app's card say already, so that the card does not say it in ours beside them.</summary>
    /// <param name="Unread">That what the app has could not be read, and why.</param>
    /// <param name="Foreign">Whose entry it is and what it starts.</param>
    /// <param name="SwitchedOff">That the entry is switched off in the app.</param>
    /// <param name="Approval">Why the approval is not as asked, or could not be read.</param>
    internal readonly record struct Told(bool Unread, bool Foreign, bool SwitchedOff, bool Approval);

    /// <summary>Which of the card's facts stand there in RegisterAI's words.</summary>
    /// <remarks>
    /// <b>Added 2026-12-26, when RegisterAI began to write its sentences for the person who reads
    /// them</b>: an app that could not be read, an entry of another program, one that is switched off
    /// and a rule that wins then stood twice on a card, in two wordings. By the codes, and never by the words, which are its own to
    /// change.
    /// </remarks>
    /// <param name="client">The app's state.</param>
    /// <param name="settings">BrowserAI's settings, or <see langword="null"/> when they could not be read.</param>
    /// <param name="last">What was concluded last for the app, or <see langword="null"/>.</param>
    /// <returns>What is said.</returns>
    internal static Told ToldOn(ClientState client, RegistrationSettings? settings, AppSaid? last)
    {
        ArgumentNullException.ThrowIfNull(client);

        var stands = !IsAsAsked(client, settings);
        var error = stands && last?.Report.Error is { Length: > 0 };

        return new Told(
            Unread: (client.Error ?? client.UserScope.Unreadable) is { Length: > 0 },
            Foreign: client.UserScope.Ownership is RegistrationOwnership.Foreign && error && last!.Report.Status is RegistrationStatus.Refused,
            SwitchedOff: says(AdviceCodes.EntryDisabled),
            Approval: (client.Error is not null && client.UserScope.ToolApproval is null)
                || says(AdviceCodes.ApprovalOverridden)
                || (says(AdviceCodes.SettingsNotSet) && settings?.ApprovalIsAsAsked(client.UserScope.ToolApproval) is not true));

        bool says(string code) =>
            client.Advice.Any(item => string.Equals(item.Code, code, StringComparison.Ordinal))
            || last?.Report.Advice?.Any(item => string.Equals(item.Code, code, StringComparison.Ordinal)) is true;
    }

    /// <summary>
    /// What RegisterAI says about an app, a line each: what it found when the app was read, and what
    /// it said in the last pass or set-up, with when that was.
    /// </summary>
    /// <param name="client">The app's state.</param>
    /// <param name="settings">BrowserAI's settings, or <see langword="null"/> when they could not be read.</param>
    /// <param name="last">What was concluded last for the app, or <see langword="null"/>.</param>
    /// <param name="now">The moment the page is drawn at.</param>
    /// <returns>Each line, with the icon it is drawn with and the command it ends in, if any.</returns>
    /// <remarks>
    /// <para>
    /// <b>In RegisterAI's words, whatever the app</b>: an advice of a code this build has never met is
    /// its text. One is said otherwise, the maintainer's 42 a: that what is open in the app does not
    /// see the change is <see cref="RegistrationNotes.ConversationHint"/>, and it stands here after a
    /// start, whose pass has no note; a click's note says it.
    /// </para>
    /// <para>
    /// <b>Nothing twice, and nothing that is over.</b> A text another one holds already is left out,
    /// and one that holds an earlier one takes its place: RegisterAI refuses a change in the words it
    /// reads the entry in, with <i>Nothing was changed.</i> after them. An error of a pass goes once
    /// the app reads as asked, and what a pass said about the approval once that reads as asked.
    /// </para>
    /// </remarks>
    internal static IReadOnlyList<(string Icon, string Text, string? Command)> Said(ClientState client, RegistrationSettings? settings, AppSaid? last, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(client);

        var lines = new List<(string Icon, string Text, string? Command)>();

        if (client.ClientFound)
        {
            add("warn", client.Error ?? client.UserScope.Unreadable, null);

            foreach (var advice in client.Advice.Where(static item => item.Code is not AdviceCodes.RestartSession))
            {
                add("info", advice.Text, null);
            }
        }

        if (last is not { Report: { } report })
        {
            return lines;
        }

        var at = PageWords.When(last.At, now);
        var stands = !IsAsAsked(client, settings);

        if (stands)
        {
            add("warn", report.Error, at);
        }

        foreach (var advice in report.AdviceToShow)
        {
            if (advice.Code is not AdviceCodes.SettingsNotSet || settings?.ApprovalIsAsAsked(client.UserScope.ToolApproval) is not true)
            {
                add("info", advice.Text, at);
            }
        }

        if (stands && report.Manual is { Length: > 0 } manual && LineFits(client, settings))
        {
            lines.Add(("info", "To make that change by hand, run:", manual));
        }

        if (last.Intent is RegistrationIntent.Start && report.NeedsANewConversation)
        {
            add("info", $"This start of BrowserAI changed its entry in {client.Client.DisplayName}. {RegistrationNotes.ConversationHint([client.Client.DisplayName])}", at);
        }

        return lines;

        void add(string icon, string? text, string? when)
        {
            if (text is not { Length: > 0 } || lines.Exists(line => line.Text.Contains(text, StringComparison.Ordinal)))
            {
                return;
            }

            var said = when is null ? text : $"At {when}: {text}";
            var held = lines.FindIndex(line => text.Contains(line.Text, StringComparison.Ordinal));

            if (held < 0)
            {
                lines.Add((icon, said, null));
            }
            else
            {
                lines[held] = (lines[held].Icon, said, null);
            }
        }
    }

    /// <summary>The switch for using every BrowserAI tool without asking, and what the last pass that followed the settings could not do.</summary>
    private static string SettingsCard(RegistrationSettingsReading? reading, PageView view, AppState state)
    {
        var followed = view.Followed;
        var offerActions = view.Registering is null;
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

            // The way out, since 2026-12-28 (previously the page named none): no start writes over
            // a file that cannot be read and the page offers no switch, so without it the apps
            // stayed as they were for good.
            if (reading is { Unreadable: not null })
            {
                _ = html.Append("<p>").Append(PageContent.Text(StartOver)).Append("</p>\n<div class=\"btn-row\">")
                    .Append(offerActions ? PageContent.Button("b-reset-settings", "reset-settings", "Reset to defaults", "btn primary") : string.Empty)
                    .Append(PageContent.Button("b-open-folder-data", "open-folder", "Open the data folder", "btn", "folder", ("folder", "data"))).Append("</div>\n");
            }
        }

        if (followed is not null)
        {
            // With the date on another day, since 2026-12-28 (previously the time alone, to the second).
            var at = PageWords.When(followed.At, view.Now);
            var failed = followed.Clients.Where(client => !client.Report.IsWhatWasAskedFor
                && !state.Clients.Any(read => string.Equals(read.Client.Key, client.Key, StringComparison.Ordinal) && IsAsAsked(read, reading?.Settings))).ToList();

            if (followed.NotFollowed is { } why)
            {
                _ = html.Append("<p class=\"small\">").Append(PageContent.Text($"At {at}, BrowserAI did not make the apps follow these settings.")).Append("</p>");
                PageContent.AppendDetails(html, "d-followed", why);
            }
            else if (failed.Count > 0)
            {
                _ = html.Append("<p class=\"small\">").Append(PageContent.Text($"At {at}, BrowserAI could not make {PageParts.Listed([.. failed.Select(static client => client.DisplayName)])} follow these settings.")).Append("</p>");
                PageContent.AppendDetails(html, "d-followed", string.Join("\n", failed.Select(static client => client.Report.Detail)));
            }

            // Where RegisterAI gives no answer now either, the page says so below, once.
            if (followed.Problem is { } problem && state.Unanswered is null)
            {
                _ = html.Append("<p class=\"small\">").Append(PageContent.Text($"At {at}, BrowserAI could not make {(followed.Clients.Count is 0 ? "your apps" : "every app")} follow these settings.")).Append("</p>");
                PageContent.AppendDetails(html, "d-problem", problem);
            }
        }

        return html.Append("</section>\n").ToString();
    }

    /// <summary>One app's card: its state, its switch, its button and its details.</summary>
    /// <param name="client">The app's state.</param>
    /// <param name="settings">BrowserAI's settings, or <see langword="null"/> when they could not be read.</param>
    /// <param name="last">What was concluded last for the app, or <see langword="null"/>.</param>
    /// <param name="now">The moment the page is drawn at.</param>
    /// <param name="offerActions">Whether its controls are offered.</param>
    /// <returns>The HTML.</returns>
    internal static string AppCard(ClientState client, RegistrationSettings? settings, AppSaid? last, DateTimeOffset now, bool offerActions)
    {
        ArgumentNullException.ThrowIfNull(client);

        var who = client.Client;
        var name = who.DisplayName;
        var told = ToldOn(client, settings, last);
        var html = new StringBuilder("<article class=\"card app-card\" id=\"client-").Append(PageContent.Text(who.Key)).Append("\">")
            .Append("<div class=\"head\">").Append(PageContent.AppBadge(name))
            .Append("<h2>").Append(PageContent.Text(name)).Append("</h2>").Append(PageParts.SetupLine(client, settings, last)).Append("</div>\n")
            .Append(Sentence(client, told, PageParts.SwitchedOff(client, settings)) is { } sentence ? $"<p>{PageContent.Text(sentence)}</p>\n" : string.Empty);

        if (ApprovalSentence(client, settings, told) is { } approval)
        {
            _ = html.Append("<p class=\"approval-line\">").Append(PageContent.Text(approval)).Append("</p>\n");
        }

        foreach (var (icon, text, command) in Said(client, settings, last, now))
        {
            _ = html.Append("<div class=\"app-said ").Append(icon).Append("\">").Append(PageIcons.Of(icon)).Append("<p>").Append(PageContent.Text(text))
                .Append(command is null ? string.Empty : " <code>" + PageContent.Text(command) + "</code>").Append("</p></div>\n");
        }

        if (settings is not null)
        {
            var on = settings.IsSetUpIn(who.Key);
            var label = $"Keep BrowserAI set up for all my {name} projects";
            var what = on
                ? $"Each start of BrowserAI sets it up again when its own entry is missing or out of date. Switch it off to remove BrowserAI's entry from {name}."
                : $"Each start of BrowserAI leaves it out of {name}, and removes an entry of its own there. Switch it on to set it up.";

            _ = html.Append("<div class=\"setting\">")
                .Append(offerActions ? PageContent.Switch("b-set-up-in-" + who.Key, "set-up-in", label, on, ("client", who.Key)) : "<p>" + PageContent.Text(label + (on ? ": on." : ": off.")) + "</p>")
                .Append("<p class=\"small\">").Append(PageContent.Text(what)).Append("</p></div>\n");
        }

        // Offered while the app's switch is on: switched off, the switch is how it is set up.
        if (offerActions && client.MayRegister && settings?.IsSetUpIn(who.Key) is true)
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

        return html.Append(Trouble(client)).Append("</article>\n").ToString();
    }

    private static string Action(string action, string client, string label, string what, string style) =>
        "<p class=\"action\">" + PageContent.Button("b-" + action + "-" + client, action, label, style, null, ("client", client))
        + " <span class=\"small\">" + PageContent.Text(what) + "</span></p>";

    /// <summary>Where the app was found and what its entry starts, folded (45 a).</summary>
    private static string Trouble(ClientState client)
    {
        var lines = new List<string>
        {
            client.ClientPath is { Length: > 0 } found ? $"{client.Client.DisplayName} found at: {found}" : $"{client.Client.DisplayName} was not found on this PC.",
            $"Its settings: {client.UserScope.File}",
            client.UserScope.Command is { Length: > 0 } command ? $"Its entry for BrowserAI starts: {command}"
                : client.UserScope.Unreadable is not null ? "BrowserAI could not read whether its settings have an entry for BrowserAI."
                : "Its settings have no entry for BrowserAI.",
        };

        var id = "d-trouble-" + client.Client.Key;

        return "<details class=\"trouble\" id=\"" + id + "\"><summary id=\"" + id + "-s\">Details for troubleshooting</summary><pre>"
            + PageContent.Lines(string.Join('\n', lines)) + "</pre></details>\n";
    }
}
