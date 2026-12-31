// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.Updates;

namespace BrowserAI.Page;

/// <summary>The update page: what still uses BrowserAI while an update waits, and what installing it now does.</summary>
/// <remarks>
/// <para>
/// The <i>Install now</i> button of the toast leads here. The page lists the windows on the person's
/// screen, the hidden browsers and the conversations, each with its countdown.
/// </para>
/// <para>
/// A countdown is the moment it ends, in <c>data-ends-at</c>, and the page's script counts it down. The
/// background sends a new state only when what holds the update has changed, which
/// <see cref="Signature"/> says.
/// </para>
/// </remarks>
internal static class UpdatePageContent
{
    /// <summary>
    /// What installing now does, one sentence per line. The last line names the version that is installed,
    /// because it is not always the newest one. It does not say that BrowserAI starts again: it does not when the
    /// person has disabled or deleted its task.
    /// </summary>
    public static IReadOnlyList<string> InstallNowEffects(string version) =>
    [
        "Every browser closes, windows included, and gets up to a minute to save what is open in it. Each session comes back when its agent resumes it.",
        "Every conversation loses BrowserAI. Claude Code in VS Code reconnects by itself; in a terminal, run /mcp there, choose BrowserAI, then Reconnect. A Codex conversation gets BrowserAI back only in a new conversation. DeepSeek Harness tries to reconnect by itself for about two and a half minutes; if BrowserAI is not back in it by then, restart it.",
        $"BrowserAI installs once every session is closed. When one is still closing after {UpdateBudgets.SessionsCloseBound.TotalMinutes:0} minutes, it installs nothing and this page names that session. A notification says when {version} is installed.",
    ];

    /// <summary>
    /// Says that reading what holds the update failed, and where the log is. The page always has the update
    /// core, so a missing snapshot is a read that threw, and that is in the log.
    /// </summary>
    internal static void AppendUnread(StringBuilder html, PageFacts facts)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(facts);

        _ = html.Append("<p>BrowserAI could not read what holds an update. Its log, in <code>").Append(PageContent.Text(facts.LogDirectory)).Append("</code>, says why.</p>\n");
    }

    public static string Render(PageView view, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(view);

        var html = new StringBuilder(PageContent.Crumbs(view.Tab, "Update"));

        switch (view.Holds)
        {
            case null:
                _ = html.Append(PageContent.Title("Update", null));
                PageContent.AppendNote(html, view.Note);
                AppendUnread(html, view.Facts);
                break;

            case { State: UpdateHoldState.Installing, Version: { } installing }:
                _ = html.Append(PageContent.Title($"Update {installing} is installing", "This page stops when BrowserAI closes. A notification says when the update is installed."));
                PageContent.AppendNote(html, view.Note);
                break;

            case { State: UpdateHoldState.Held, Version: { } version } holds:
                _ = html.Append(PageContent.Title($"Update {version} is ready to install", "It installs by itself once nothing uses BrowserAI, so no agent is cut off in the middle of its work."));
                PageContent.AppendNote(html, view.Note);
                AppendFailure(html, holds, now);
                AppendInTheWay(html, holds, now);
                AppendHeld(html, view, holds, version, now);
                break;

            // A background that is not installed holds no update, and says so as the home does.
            case { } when view.Facts.InstallRoot is null:
                _ = html.Append(PageContent.Title("Update", PageContent.NotInstalledSentence));
                PageContent.AppendNote(html, view.Note);
                break;

            default:
                _ = html.Append(PageContent.Title("No update is waiting", $"BrowserAI {view.Facts.Version} is installed. {CheckedSentence(view.Updates, now)}".TrimEnd()));
                PageContent.AppendNote(html, view.Note);
                AppendFailure(html, view.Holds, now);
                _ = html.Append(PageContent.Empty("checkCircle", "When an update waits", "This page shows what is still using BrowserAI, with a countdown for each, and a button to install it now."));
                break;
        }

        return html.ToString();
    }

    /// <summary>
    /// What a person would see change on the page. Two snapshots with the same signature differ only in how
    /// far their countdowns are, and the page's script counts those down itself.
    /// </summary>
    public static string Signature(UpdateHoldSnapshot? holds, DateTimeOffset now)
    {
        if (holds is null)
        {
            return "unread";
        }

        var text = new StringBuilder()
            .Append(holds.State).Append('|').Append(holds.Version).Append('|').Append(holds.WaitAt(now).Wait).Append('|').Append(holds.WaitAt(now).Ends?.ToUnixTimeMilliseconds());

        if (holds.LastFailure is { } failed)
        {
            _ = text.Append("|f:").Append(FailedSentence(failed, now));
        }

        if (InTheWaySentence(holds, now) is { } inTheWay)
        {
            _ = text.Append("|w:").Append(inTheWay);
        }

        foreach (var session in holds.HiddenSessions.Concat(holds.VisibleWindows))
        {
            _ = text.Append("|s:").Append(session.Directory).Append(';').Append(session.Purpose).Append(';').Append(session.ClosesAt?.ToUnixTimeMilliseconds());
        }

        foreach (var session in holds.SessionsWithNoBrowser)
        {
            _ = text.Append("|n:").Append(session.Directory).Append(';').Append(session.Purpose).Append(';').Append(session.ClosesAt?.ToUnixTimeMilliseconds());
        }

        foreach (var relay in holds.Relays)
        {
            _ = text.Append("|r:").Append(relay.Client).Append(';').Append(relay.ProjectFolder).Append(';').Append(relay.IdleAt.ToUnixTimeMilliseconds())
                .Append(';').Append(relay.CallInFlight).Append(';').Append(relay.Reconnect).Append(';').Append(relay.CallInFlight || relay.IdleAt > now)
                .Append(';').Append(relay.Label?.Shown()).Append(';').Append(relay.Window?.Key);
        }

        return text.ToString();
    }

    /// <summary>
    /// What is said of the last try to install an update, where it failed. BrowserAI knows why only where it
    /// could not start the installer; what the installer itself met is in its own log, which
    /// <see cref="AppendFailure"/> names.
    /// </summary>
    public static string FailedSentence(FailedUpdateTry failed, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(failed);

        return $"The last try to install {failed.Version}, at {PageWords.When(failed.At, now)}, failed."
            + (failed.Why is { } why ? $" BrowserAI could not start the installer: {why.TrimEnd('.')}." : string.Empty);
    }

    private static void AppendFailure(StringBuilder html, UpdateHoldSnapshot holds, DateTimeOffset now)
    {
        if (holds.LastFailure is not { } failed)
        {
            return;
        }

        _ = html.Append("<p class=\"warning\" id=\"last-try\">").Append(PageContent.Text(FailedSentence(failed, now)));

        if (holds.State is UpdateHoldState.None)
        {
            _ = html.Append(' ').Append(PageContent.Text("It downloads the update again when it next checks."));
        }
        else if (failed.Why is null)
        {
            _ = html.Append(' ').Append(PageContent.Text("The installer does not tell BrowserAI why. One cause is another program that has a file or folder of BrowserAI's open: close it before the next try. The installer's own log is "))
                .Append("<code>").Append(PageContent.Text(failed.InstallerLog)).Append("</code>.");
        }

        _ = html.Append("</p>\n");
    }

    /// <summary>
    /// What keeps the update from being installed, or <see langword="null"/> when BrowserAI knows of
    /// nothing.
    /// </summary>
    public static string? InTheWaySentence(UpdateHoldSnapshot holds, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(holds);

        return holds.InTheWay switch
        {
            null => null,
            var obstacle when obstacle.LooksAgainAt <= now => null,
            { By: { } by } => $"{by.Program} has {by.Held} open, so the update cannot be installed now, and nothing was closed for it. Close it there before BrowserAI looks again.",
            { Session: { } session } => $"The session in {session} is inside BrowserAI's own program folder, and installing the update would delete it. So the update was not installed, and nothing was closed for it. Move that folder to another place once its browser is closed and the conversation that used it has ended, or have an agent destroy the session.",
            _ => "BrowserAI could not find out whether another program is in the way, so the update was not installed, and nothing was closed for it.",
        };
    }

    /// <summary>What is in the way, for the update page and for the home's card.</summary>
    internal static void AppendInTheWay(StringBuilder html, UpdateHoldSnapshot holds, DateTimeOffset now)
    {
        if (InTheWaySentence(holds, now) is { } sentence)
        {
            _ = html.Append("<p class=\"warning\" id=\"in-the-way\">").Append(PageContent.Text(sentence)).Append("</p>\n");
        }
    }

    /// <summary>
    /// What the page says when nothing holds the update. It gives no moment, because a conversation that does not answer
    /// puts the install off until the next check has ended, however long that takes, and nothing tells the page of that.
    /// </summary>
    private const string NothingHolds = "Nothing uses BrowserAI now: it installs once every conversation has confirmed that. When one does not answer, BrowserAI asks again after its next check for an update.";

    /// <summary>How the wait for a held update stands, in one sentence, for the home's card.</summary>
    public static string WaitSentence(UpdateWaitReading wait, DateTimeOffset now) => wait switch
    {
        { Wait: UpdateWait.Counting, Ends: { } ends } =>
            "It installs by itself in " + PageContent.Countdown(ends, now) + ", at about " + PageContent.Text(PageWords.Clock(ends)) + ", if nothing uses BrowserAI before then.",
        { Wait: UpdateWait.WindowNeverCloses } => PageContent.Text("A window set never to close by itself holds it. It installs once you close that window and nothing else uses BrowserAI."),
        { Wait: UpdateWait.SessionNeverCloses } => PageContent.Text("A hidden browser set never to close by itself holds it. It installs once an agent closes that session and nothing else uses BrowserAI."),
        { Wait: UpdateWait.SessionWithNoBrowserNeverCloses } => PageContent.Text("A session set never to close holds it. It installs once an agent closes that session and nothing else uses BrowserAI."),
        { Wait: UpdateWait.ProgramInTheWay, Ends: { } again } =>
            "BrowserAI looks again in " + PageContent.Countdown(again, now) + ", at about " + PageContent.Text(PageWords.Clock(again)) + ", and installs it then if nothing is in the way and nothing uses BrowserAI.",
        { Wait: UpdateWait.CallRunning } => PageContent.Text("Every countdown has run out, and a call is still running: it installs once that call has finished."),
        { Wait: UpdateWait.Closing } => PageContent.Text("Every countdown has run out: it installs once the last browser has closed."),
        _ => PageContent.Text(NothingHolds),
    };

    /// <summary>When BrowserAI last checked for an update, or why it does not check. Empty where the update core reported nothing.</summary>
    public static string CheckedSentence(UpdateWatch watch, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(watch);

        return watch.Checks switch
        {
            UpdateChecks.Checking => watch.LastCheck is { } at
                ? $"BrowserAI last checked {PageWords.CheckedWhere(watch)} at {PageWords.When(at, now)}."
                : $"BrowserAI has not checked {PageWords.CheckedWhere(watch)} yet.",
            UpdateChecks.NotInstalled => "This BrowserAI is not installed, so it does not check for updates.",
            UpdateChecks.SourceRefused => "BrowserAI does not check for updates, because the update source its install named was refused.",
            UpdateChecks.PreReleaseUrl => "This development build does not check for updates, because its install named a web address and it checks only a folder.",
            _ => string.Empty,
        };
    }

    /// <summary>Where the updates come from, in the words that stand beside <i>Updates</i>.</summary>
    public static string SourceWords(UpdateWatch watch, PageFacts facts)
    {
        ArgumentNullException.ThrowIfNull(watch);
        ArgumentNullException.ThrowIfNull(facts);

        return watch.Checks switch
        {
            UpdateChecks.Checking => PageWords.SourceOf(watch) is { } source ? "from " + source : "from its update source",
            UpdateChecks.NotInstalled => "none, because this BrowserAI is not installed",
            UpdateChecks.SourceRefused => "none, because the update source its install named was refused",
            UpdateChecks.PreReleaseUrl => "none, because a development build checks only a folder",
            _ => facts.InstallRoot is null ? "none, because this BrowserAI is not installed" : "not reported",
        };
    }

    private static void AppendHeld(StringBuilder html, PageView view, UpdateHoldSnapshot holds, string version, DateTimeOffset now)
    {
        var wait = holds.WaitAt(now);

        var (clock, title, detail) = wait switch
        {
            { Wait: UpdateWait.Counting, Ends: { } ends } => (
                PageContent.Countdown(ends, now),
                "Installs by itself at about " + PageWords.Clock(ends),
                "if nothing below is used before then. Using anything below starts its countdown again."),
            { Wait: UpdateWait.WindowNeverCloses } => (PageIcons.Of("window"), "Waiting for a window", "A window set never to close by itself holds the update. It installs once you close that window and nothing else uses BrowserAI."),
            { Wait: UpdateWait.SessionNeverCloses } => (PageIcons.Of("hidden"), "Waiting for a session", "A hidden browser set never to close by itself holds the update. It installs once an agent closes that session and nothing else uses BrowserAI."),
            { Wait: UpdateWait.SessionWithNoBrowserNeverCloses } => (PageIcons.Of("closed"), "Waiting for a session", "A session set never to close holds the update. It installs once an agent closes that session and nothing else uses BrowserAI."),
            { Wait: UpdateWait.ProgramInTheWay, Ends: { } again } => (
                PageContent.Countdown(again, now),
                "Looks again at about " + PageWords.Clock(again),
                "and installs it then if nothing is in the way and nothing below is used."),
            { Wait: UpdateWait.CallRunning } => (PageIcons.Of("clock"), "Waiting for a call", "Every countdown has run out, and a call is still running: it installs once that call has finished."),
            { Wait: UpdateWait.Closing } => (PageIcons.Of("clock"), "Waiting for the last browser", "Every countdown has run out: it installs once the last browser has closed."),
            _ => (PageIcons.Of("clock"), "Ready to install", NothingHolds),
        };

        _ = html.Append("<div class=\"card hero\" id=\"hero\"><div class=\"clock\">").Append(clock).Append("</div>")
            .Append("<div class=\"hero-text\"><p><b>").Append(PageContent.Text(title)).Append("</b></p><p class=\"small\">").Append(PageContent.Text(detail)).Append("</p></div>")
            .Append("<div class=\"hero-act\">").Append(InstallButton("b-install-now-top", version))
            .Append("<span class=\"small\">Closes every browser and disconnects every conversation.</span></div></div>\n")
            .Append("<div class=\"grid\">\n");

        AppendSessions(html, "windows", "window", "Windows on your screen", "Each one closes by itself after its idle time, if nobody uses it, unless it is set never to close.", "No window is open.", holds.VisibleWindows, now, visible: true);
        AppendSessions(html, "hidden", "hidden", "Hidden browsers", "Each one closes by itself after its idle time, if no call uses it, unless it is set never to close.", "No hidden browser is open.", holds.HiddenSessions, now, visible: false);
        AppendConversations(html, holds.Relays, now, view.Facts.RelayHold);
        AppendSessionsWithNoBrowser(html, holds.SessionsWithNoBrowser, now);

        _ = html.Append("<section id=\"install-now\" class=\"card span-12\">").Append(PageContent.CardHead("bolt", "If you install it now"));

        // Said here too, because whoever presses the button of this card may not have the top of the page in sight. At the
        // top of the card and not at its button, because the note up there moves the button down, at times out of the window.
        PageContent.AppendNote(html, view.Note, again: true);

        _ = html.Append("<p>").Append(PageContent.Text("Installing now does not wait for any of the above:")).Append("</p>\n<ul class=\"effects\">\n");

        foreach (var effect in InstallNowEffects(version))
        {
            _ = html.Append("<li>").Append(PageContent.Text(effect)).Append("</li>\n");
        }

        _ = html.Append("</ul>\n<p>").Append(InstallButton("b-install-now-bottom", version)).Append("</p>\n</section>\n</div>\n");
    }

    private static string InstallButton(string id, string version) =>
        PageContent.Button(id, "install-now", $"Install BrowserAI {version} now", "btn danger", null, ("version", version));

    private static void AppendSessions(StringBuilder html, string id, string icon, string heading, string caption, string none, IReadOnlyList<HoldingSession> sessions, DateTimeOffset now, bool visible)
    {
        _ = html.Append("<section id=\"").Append(id).Append("\" class=\"card span-4\">").Append(PageContent.CardHead(icon, heading))
            .Append("<p class=\"caption\">").Append(PageContent.Text(caption)).Append("</p>\n");

        if (sessions.Count is 0)
        {
            _ = html.Append("<p class=\"small\">").Append(PageContent.Text(none)).Append("</p>\n</section>\n");
            return;
        }

        _ = html.Append("<div class=\"hold-list\">\n");

        foreach (var session in sessions)
        {
            var side = session.ClosesAt is { } closes
                ? closes > now ? "<span class=\"chip " + (visible ? "window" : "hidden") + "\">" + PageContent.Countdown(closes, now) + "</span>" : "<span class=\"chip\">Countdown over</span>"
                : "<span class=\"chip " + (visible ? "window" : "hidden") + "\">Never closes</span>";

            _ = html.Append("<div class=\"hold-item\"><span class=\"sess-ic ").Append(visible ? "w" : "h").Append("\">").Append(PageIcons.Of(icon)).Append("</span><div>")
                .Append("<b>").Append(PageContent.Text(PageWords.NameOf(session.Directory))).Append("</b>")
                .Append("<p class=\"sub\">").Append(PageContent.Text(session.Purpose is { Length: > 0 } purpose ? purpose : "No purpose recorded")).Append("</p>")
                .Append("<p class=\"sub\">").Append(PageContent.Text(session.ClosesAt <= now ? "BrowserAI closes it by itself. There is nothing you have to do."
                    : visible
                    ? session.ClosesAt is null ? "Set never to close by itself. Close this window to let the update go ahead." : "Close this window to let the update go ahead, or it closes by itself if nobody types or clicks in it and no call names it."
                    : session.ClosesAt is null ? "Set never to close: an agent has to close it." : "Closes by itself if no call names it."))
                .Append("</p></div>").Append(side).Append("</div>\n");
        }

        _ = html.Append("</div>\n</section>\n");
    }

    /// <summary>
    /// The sessions that hold the update with no browser open. They have a list of their own, because there
    /// is nothing on the screen that a person could close.
    /// </summary>
    private static void AppendSessionsWithNoBrowser(StringBuilder html, IReadOnlyList<HoldingSession> sessions, DateTimeOffset now)
    {
        if (sessions.Count is 0)
        {
            return;
        }

        _ = html.Append("<section id=\"no-browser\" class=\"card span-12\">").Append(PageContent.CardHead("closed", "Sessions with no browser open"))
            .Append("<p class=\"caption\">").Append(PageContent.Text("An agent opened each one and can still use it.")).Append("</p>\n<div class=\"hold-list\">\n");

        foreach (var session in sessions)
        {
            _ = html.Append("<div class=\"hold-item\"><span class=\"sess-ic c\">").Append(PageIcons.Of("closed")).Append("</span><div>")
                .Append("<b>").Append(PageContent.Text(PageWords.NameOf(session.Directory))).Append("</b>")
                .Append("<p class=\"sub\">").Append(PageContent.Text(session.Purpose is { Length: > 0 } purpose ? purpose : "No purpose recorded")).Append("</p>")
                .Append("<p class=\"sub\">").Append(PageContent.Text(session.ClosesAt is null
                    ? "No browser is open in it, and it is set never to close: an agent has to close it."
                    : "No browser is open in it. It stops holding the update when its countdown runs out, if no call names it."))
                .Append("</p></div><span class=\"chip\">").Append(session.ClosesAt is { } closes ? PageContent.Countdown(closes, now) : "Never closes").Append("</span></div>\n");
        }

        _ = html.Append("</div>\n</section>\n");
    }

    private static void AppendConversations(StringBuilder html, IReadOnlyList<HoldingRelay> relays, DateTimeOffset now, TimeSpan relayHold)
    {
        _ = html.Append("<section id=\"conversations\" class=\"card span-4\">").Append(PageContent.CardHead("chat", "Conversations"))
            .Append("<p class=\"caption\">").Append(PageContent.Text($"Each holds the update for {PageWords.Minutes(relayHold)} after its app last sent BrowserAI a message. An app's automatic check of the connection does not count. Every conversation loses BrowserAI when the update installs, whether it holds the update or not.")).Append("</p>\n");

        if (relays.Count is 0)
        {
            _ = html.Append("<p class=\"small\">No conversation is connected.</p>\n</section>\n");
            return;
        }

        _ = html.Append("<div class=\"hold-list\">\n");

        // The tabs of one VS Code window stand together under it, where the first of them would stand.
        foreach (var (window, members) in PageContent.ByWindow(relays, relay => relay.Window))
        {
            if (window is not null)
            {
                _ = html.Append("<p class=\"group-label\">").Append(PageIcons.Of("code")).Append(PageContent.Text(window.Label())).Append("</p>\n");
            }

            foreach (var relay in members)
            {
                AppendConversation(html, relay, now);
            }
        }

        _ = html.Append("</div>\n</section>\n");
    }

    private static void AppendConversation(StringBuilder html, HoldingRelay relay, DateTimeOffset now)
    {
        var app = PageWords.AppWithVersion(relay.ClientName, relay.ClientVersion);
        var name = relay.Label?.Shown() ?? PageWords.ConversationOf(null, relay.ClientName, relay.ProjectFolder);
        var side = relay.CallInFlight
            ? "<span class=\"chip live\"><span class=\"pulse\" aria-hidden=\"true\"></span>Working</span>"
            : relay.IdleAt > now ? "<span class=\"chip\">" + PageContent.Countdown(relay.IdleAt, now) + "</span>" : "<span class=\"chip\">Idle</span>";
        var holding = relay.CallInFlight ? "A call is running now, so it holds the update."
            : relay.IdleAt > now ? "Holds the update until its countdown runs out. A message from its app starts the countdown again."
            : "Idle: it no longer holds the update.";

        _ = html.Append("<div class=\"hold-item\"><span class=\"sess-ic\">").Append(PageIcons.Of(relay.Window is not null ? "code" : relay.Reconnect is RelayReconnect.McpReconnect ? "terminal" : "chat")).Append("</span><div>")
            .Append("<b>").Append(PageContent.Text(name)).Append("</b>")
            .Append("<p class=\"sub\">").Append(PageContent.Text(app)).Append("</p>")
            .Append("<p class=\"sub\">").Append(PageContent.Text(holding)).Append("</p>")
            .Append("<p class=\"sub").Append(relay.Reconnect is RelayReconnect.None ? string.Empty : " warning").Append("\">").Append(PageContent.Text(PageWords.Reconnect(relay.Reconnect, relay.ClientName))).Append("</p>")
            .Append("</div>").Append(side).Append("</div>\n");
    }
}
