// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.Registration;

namespace BrowserAI.App.Page;

/// <summary>The pieces that more than one page draws: a session's browser in three lengths, and an app's state.</summary>
internal static class PageParts
{
    /// <summary>The style class of a session's browser state: <c>w</c> for a window, <c>h</c> for hidden, <c>c</c> for not open.</summary>
    public static string ClassOf(SessionEntry session) => PageBoard.StateOf(session) switch
    {
        BrowserState.Window => "w",
        BrowserState.Hidden => "h",
        _ => "c",
    };

    public static string IconOf(SessionEntry session) => PageBoard.StateOf(session) switch
    {
        BrowserState.Window => "window",
        BrowserState.Hidden => "hidden",
        _ => "closed",
    };

    public static string Chip(SessionEntry session, DateTimeOffset now) => PageBoard.StateOf(session) switch
    {
        BrowserState.Window => "<span class=\"chip window\">" + PageIcons.Of("window") + "Window on your screen</span>",
        BrowserState.Hidden => "<span class=\"chip hidden\">" + PageIcons.Of("hidden")
            + (session.IdleCloseAt is { } at && at > now ? "Hidden browser, closes in " + PageContent.Countdown(at, now) : "Hidden browser") + "</span>",
        _ => "<span class=\"chip\">" + PageIcons.Of("closed") + "No browser open</span>",
    };

    /// <summary>
    /// A session's browser in a few words, for a card on the map. No countdown means one of three
    /// things: a call is running, the session is set never to close, or it is closing right now.
    /// </summary>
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

    /// <summary>A session's browser in a sentence, for the inspector and the list.</summary>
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

    /// <summary>
    /// How an app is set up, in a few words, with a style class and an icon. The caller says whether a set-up
    /// failed (<see cref="SetupFailed"/>) and whether the person switched the app off (<see cref="SwitchedOff"/>).
    /// </summary>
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

    public static string SetupLine(ClientState client, RegistrationSettings? settings, AppSaid? last)
    {
        var (words, style, icon) = SetupOf(client, SetupFailed(client, settings, last), SwitchedOff(client, settings));

        return "<span class=\"state " + style + "\">" + PageIcons.Of(icon) + PageContent.Text(words) + "</span>";
    }

    /// <summary>
    /// Whether a person has to act on an app's state: an entry of ours that is wrong, another install's,
    /// or one that could not be read. Another install's entry in an app that is switched off here is
    /// what was asked for, so it does not count, and neither does what the person set in the app itself.
    /// </summary>
    public static bool NeedsYou(ClientState client, RegistrationSettings? settings)
    {
        ArgumentNullException.ThrowIfNull(client);

        return client.ClientFound
            && (client.UserScope.Unreadable is not null
                || client.UserScope.Ownership is RegistrationOwnership.OursAndStale
                || (client.UserScope.Ownership is RegistrationOwnership.Foreign && !SwitchedOff(client, settings)));
    }

    /// <summary>Whether the person switched an app off in BrowserAI. Without readable settings nobody knows, and this says no.</summary>
    public static bool SwitchedOff(ClientState client, RegistrationSettings? settings)
    {
        ArgumentNullException.ThrowIfNull(client);

        return settings?.IsSetUpIn(client.Client.Key) is false;
    }

    /// <summary>
    /// Whether BrowserAI tried to set itself up in an app and could not: the app is here, is to have
    /// BrowserAI and has no entry for it. An approval that did not take is not a failure, because the app
    /// reaches BrowserAI all the same.
    /// </summary>
    public static bool SetupFailed(ClientState client, RegistrationSettings? settings, AppSaid? last)
    {
        ArgumentNullException.ThrowIfNull(client);

        return last is { Report.Status: RegistrationStatus.Failed }
            && client.ClientFound
            && client.UserScope is { Unreadable: null, Ownership: RegistrationOwnership.Absent }
            && settings?.IsSetUpIn(client.Client.Key) is true;
    }

    /// <summary>A session's countdown, or <see langword="null"/> when it has none or it has run out.</summary>
    private static string? Remaining(SessionEntry session, DateTimeOffset now) =>
        session.IdleCloseAt is { } at && at > now ? PageContent.Countdown(at, now) : null;

    /// <summary>Words joined the way a sentence lists them. <paramref name="by"/> stands before the last one.</summary>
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
