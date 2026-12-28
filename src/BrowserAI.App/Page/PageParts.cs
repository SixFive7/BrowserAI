// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.Registration;

namespace BrowserAI.App.Page;

/// <summary>The pieces more than one page draws: a session's browser in its three lengths, and an app's state.</summary>
internal static class PageParts
{
    /// <summary>The class a session's browser state is drawn with: <c>w</c>, <c>h</c> or <c>c</c>.</summary>
    /// <param name="session">The session.</param>
    /// <returns>The class.</returns>
    public static string ClassOf(SessionEntry session) => PageBoard.StateOf(session) switch
    {
        BrowserState.Window => "w",
        BrowserState.Hidden => "h",
        _ => "c",
    };

    /// <summary>The icon a session's browser state is drawn with.</summary>
    /// <param name="session">The session.</param>
    /// <returns>The icon's name.</returns>
    public static string IconOf(SessionEntry session) => PageBoard.StateOf(session) switch
    {
        BrowserState.Window => "window",
        BrowserState.Hidden => "hidden",
        _ => "closed",
    };

    /// <summary>A session's browser as a chip on the home's rows.</summary>
    /// <param name="session">The session.</param>
    /// <param name="now">The moment the page is drawn at.</param>
    /// <returns>The HTML.</returns>
    public static string Chip(SessionEntry session, DateTimeOffset now) => PageBoard.StateOf(session) switch
    {
        BrowserState.Window => "<span class=\"chip window\">" + PageIcons.Of("window") + "Window on your screen</span>",
        BrowserState.Hidden => "<span class=\"chip hidden\">" + PageIcons.Of("hidden")
            + (session.IdleCloseAt is { } at && at > now ? "Hidden browser, closes in " + PageContent.Countdown(at, now) : "Hidden browser") + "</span>",
        _ => "<span class=\"chip\">" + PageIcons.Of("closed") + "No browser open</span>",
    };

    /// <summary>A session's browser in a few words, as the map's card says it.</summary>
    /// <remarks>
    /// <b>With no countdown and no call it is closing now</b>, unless the agent set it never to
    /// close, since 2026-12-28 (previously every one without a countdown was said never to
    /// close): the countdown is empty while the idle close runs, too
    /// (<see cref="SessionEntry.NeverCloses"/>).
    /// </remarks>
    /// <param name="session">The session.</param>
    /// <param name="working">Whether a call of the conversation that uses it runs now.</param>
    /// <param name="now">The moment the page is drawn at.</param>
    /// <returns>The HTML.</returns>
    public static string Short(SessionEntry session, bool working, DateTimeOffset now)
    {
        var countdown = Remaining(session, now);

        return PageBoard.StateOf(session) switch
        {
            BrowserState.Window => "Window on your screen, " + (countdown is { } left ? "closes in " + left : working ? "in use" : session.NeverCloses ? "never closes" : "closing now"),
            BrowserState.Hidden => countdown is { } left ? "Hidden, closes in " + left : working ? "Hidden, in use" : session.NeverCloses ? "Hidden, never closes" : "Hidden, closing now",
            _ => "No browser open",
        };
    }

    /// <summary>A session's browser in a sentence, as a list's row and a session's page say it.</summary>
    /// <param name="session">The session.</param>
    /// <param name="working">Whether a call of the conversation that uses it runs now.</param>
    /// <param name="now">The moment the page is drawn at.</param>
    /// <returns>The HTML.</returns>
    public static string Line(SessionEntry session, bool working, DateTimeOffset now)
    {
        var countdown = Remaining(session, now);

        return PageBoard.StateOf(session) switch
        {
            BrowserState.Window => countdown is { } left
                ? "A window on your screen. It closes by itself in " + left + " if nobody uses it."
                : working ? "A window on your screen, in use now."
                : session.NeverCloses ? "A window on your screen, set never to close by itself." : "A window on your screen, closing now.",
            BrowserState.Hidden => countdown is { } left
                ? "A hidden browser. It closes in " + left + " if no call uses it."
                : working ? "A hidden browser, in use now."
                : session.NeverCloses ? "A hidden browser, set never to close by itself." : "A hidden browser, closing now.",
            _ => "No browser open. An agent can open it again.",
        };
    }

    /// <summary>How an app is set up, in a few words, with the class its icon is drawn with.</summary>
    /// <remarks>
    /// <b>An entry whose tools a rule in the app's own settings refuses reads as refused</b>, added
    /// 2026-12-21 for <c>deny</c>, which RegisterAI reads
    /// where a deny rule of the person's covers the server. It is the person's rule, so it does
    /// not count as needing them (<see cref="NeedsYou"/>), and neither does an entry the person
    /// switched off in the app itself, added 2026-12-26. The build's wording, for his review.
    /// </remarks>
    /// <param name="client">The app's state as the last read found it.</param>
    /// <param name="failed">Whether BrowserAI tried to set itself up in it and could not (<see cref="SetupFailed"/>).</param>
    /// <param name="switchedOff">Whether the person switched it off here (<see cref="SwitchedOff"/>).</param>
    /// <returns>The words, the state's class and its icon.</returns>
    public static (string Words, string Class, string Icon) SetupOf(ClientState client, bool failed = false, bool switchedOff = false)
    {
        ArgumentNullException.ThrowIfNull(client);

        return !client.ClientFound ? ("Not found on this PC", "missing", "minus")
            : client.UserScope.Unreadable is not null ? ("Setup unknown", "warn", "warn")
            : client.UserScope.Ownership switch
            {
                RegistrationOwnership.OursAndPresent when client.UserScope.Enabled is false => ("Set up, switched off in the app", "warn", "warn"),
                RegistrationOwnership.OursAndPresent when client.UserScope.ToolApproval is ApprovalWords.Deny => ("Set up, its tools refused", "warn", "warn"),
                RegistrationOwnership.OursAndPresent => ("Set up for all your projects", "ok", "checkCircle"),
                RegistrationOwnership.OursAndStale when switchedOff => ("Not removed yet", "warn", "warn"),
                RegistrationOwnership.OursAndStale => ("Needs repair", "warn", "warn"),
                RegistrationOwnership.Foreign => ("Another BrowserAI is set up", "warn", "warn"),
                _ when failed => ("Setup failed", "warn", "warn"),
                _ => ("Not set up", "missing", "minus"),
            };
    }

    /// <summary>An app's state in a few words, with its icon, as a line.</summary>
    /// <param name="client">The app's state.</param>
    /// <param name="settings">BrowserAI's settings, or <see langword="null"/> when they could not be read.</param>
    /// <param name="last">What was concluded last for it, or <see langword="null"/>.</param>
    /// <returns>The HTML.</returns>
    public static string SetupLine(ClientState client, RegistrationSettings? settings, AppSaid? last)
    {
        var (words, style, icon) = SetupOf(client, SetupFailed(client, settings, last), SwitchedOff(client, settings));

        return "<span class=\"state " + style + "\">" + PageIcons.Of(icon) + PageContent.Text(words) + "</span>";
    }

    /// <summary>Whether an app's state is one a person has to act on: an entry of ours that is wrong, another install's, or one nobody could read.</summary>
    /// <remarks>
    /// <b>Another install's entry in an app the person switched off is not one of these</b>, since
    /// 2026-12-28 (previously the home counted it): that app starts another BrowserAI and not this
    /// one, which is what was asked, and nothing here changes another's entry. An entry of ours that
    /// is still there after the switch went off is one, in words of its own.
    /// </remarks>
    /// <param name="client">The app's state.</param>
    /// <param name="settings">BrowserAI's settings, or <see langword="null"/> when they could not be read.</param>
    /// <returns><see langword="true"/> when it needs the person.</returns>
    public static bool NeedsYou(ClientState client, RegistrationSettings? settings)
    {
        ArgumentNullException.ThrowIfNull(client);

        return client.ClientFound
            && (client.UserScope.Unreadable is not null
                || client.UserScope.Ownership is RegistrationOwnership.OursAndStale
                || (client.UserScope.Ownership is RegistrationOwnership.Foreign && !SwitchedOff(client, settings)));
    }

    /// <summary>Whether the person switched an app off in BrowserAI.</summary>
    /// <param name="client">The app's state.</param>
    /// <param name="settings">BrowserAI's settings, or <see langword="null"/> when they could not be read, and then nobody knows.</param>
    /// <returns><see langword="true"/> when they did.</returns>
    public static bool SwitchedOff(ClientState client, RegistrationSettings? settings)
    {
        ArgumentNullException.ThrowIfNull(client);

        return settings?.IsSetUpIn(client.Client.Key) is false;
    }

    /// <summary>
    /// Whether BrowserAI tried to set itself up in an app and could not, so that the app is here,
    /// is to have BrowserAI and has no entry for it.
    /// </summary>
    /// <remarks>
    /// <b>The maintainer's words of 2026-12-26, verbatim:</b> <i>"Registerai then registers everything
    /// it supports and reports it if there is any issue."</i> An approval that did not take is not one
    /// of these, because the app reaches BrowserAI all the same, and neither is a rule of the
    /// person's or an app they switched off: the app's own card says those.
    /// </remarks>
    /// <param name="client">The app's state as the last read found it.</param>
    /// <param name="settings">BrowserAI's settings, or <see langword="null"/> when they could not be read, and then nothing sets anything up.</param>
    /// <param name="last">What was concluded last for the app, by a pass or by a set-up on its card, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the set-up failed and has not been made since.</returns>
    public static bool SetupFailed(ClientState client, RegistrationSettings? settings, AppSaid? last)
    {
        ArgumentNullException.ThrowIfNull(client);

        return last is { Report.Status: RegistrationStatus.Failed }
            && client.ClientFound
            && client.UserScope is { Unreadable: null, Ownership: RegistrationOwnership.Absent }
            && settings?.IsSetUpIn(client.Client.Key) is true;
    }

    /// <summary>A session's countdown, when it has one that has not run out.</summary>
    private static string? Remaining(SessionEntry session, DateTimeOffset now) =>
        session.IdleCloseAt is { } at && at > now ? PageContent.Countdown(at, now) : null;

    /// <summary>A list of words joined the way a sentence lists them.</summary>
    /// <param name="words">The words.</param>
    /// <param name="by">What stands before the last one.</param>
    /// <returns>One, two joined by <i>and</i>, or a list with <i>and</i> before the last.</returns>
    public static string Listed(IReadOnlyList<string> words, string by = "and")
    {
        ArgumentNullException.ThrowIfNull(words);

        return words.Count switch
        {
            0 => string.Empty,
            1 => words[0],
            2 => $"{words[0]} {by} {words[1]}",
            _ => new StringBuilder(string.Join(", ", words.Take(words.Count - 1))).Append(' ').Append(by).Append(' ').Append(words[^1]).ToString(),
        };
    }
}
