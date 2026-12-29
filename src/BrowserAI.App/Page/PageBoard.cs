// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.App.Page;

/// <summary>A session's browser as the page draws it.</summary>
internal enum BrowserState
{
    Window,

    /// <summary>An open browser with no window.</summary>
    Hidden,

    /// <summary>No browser is open; the session's folder is still there.</summary>
    Closed,
}

/// <summary>One conversation: its app's connection, and the sessions it drives now.</summary>
internal sealed record Conversation(ConnectionEntry Connection, IReadOnlyList<SessionEntry> Sessions)
{
    /// <summary>The opaque key the page names it by.</summary>
    public string Key => "c-" + Connection.Id;

    public string? ClientName => Connection.ClientName;

    /// <summary>Whether a call of its app is running now.</summary>
    public bool Working => Connection.CallRuns;

    public string Name => PageWords.ConversationOf(Connection.Conversation, ClientName, Connection.Folder);

    public string Place => PageWords.PlaceOf(ClientName, Connection.Window, Connection.Reconnect);
}

/// <summary>
/// What every page draws from one snapshot of the sessions. Each session is there once: under the
/// conversation that uses it, or apart when none does. That is a session its conversation left, and
/// for a moment also one whose relay is just gone.
/// </summary>
internal sealed class PageBoard
{
    private PageBoard(IReadOnlyList<Conversation> conversations, IReadOnlyList<SessionEntry> unlinked, IReadOnlyList<SessionEntry> all)
    {
        Conversations = conversations;
        Unlinked = unlinked;
        All = all;
    }

    public IReadOnlyList<Conversation> Conversations { get; }

    /// <summary>Every session that no connected conversation drives.</summary>
    public IReadOnlyList<SessionEntry> Unlinked { get; }

    public IReadOnlyList<SessionEntry> All { get; }

    public int OnScreen => All.Count(session => StateOf(session) is BrowserState.Window);

    public int HiddenBrowsers => All.Count(session => StateOf(session) is BrowserState.Hidden);

    public int OpenBrowsers => All.Count(session => session.BrowserOpen);

    /// <summary>How many sessions BrowserAI keeps for a conversation to pick up again.</summary>
    public int Kept => Unlinked.Count;

    public static PageBoard Of(SessionsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var driven = snapshot.Sessions.ToLookup(static session => session.DrivenThrough);
        var conversations = snapshot.Connections.Select(connection => new Conversation(connection, [.. driven[connection.ProcessId]])).ToList();
        var relays = snapshot.Connections.Select(static connection => (int?)connection.ProcessId).ToHashSet();

        return new PageBoard(conversations, [.. snapshot.Sessions.Where(session => !relays.Contains(session.DrivenThrough))], snapshot.Sessions);
    }

    public static BrowserState StateOf(SessionEntry session)
    {
        ArgumentNullException.ThrowIfNull(session);

        return !session.BrowserOpen ? BrowserState.Closed : session.Headed ? BrowserState.Window : BrowserState.Hidden;
    }

    public Conversation? UsedBy(SessionEntry session) =>
        Conversations.FirstOrDefault(conversation => conversation.Sessions.Any(each => string.Equals(each.Id, session.Id, StringComparison.Ordinal)));

    /// <summary>The held session that an opaque id names, or <see langword="null"/>.</summary>
    public SessionEntry? SessionById(string? id) =>
        id is null ? null : All.FirstOrDefault(session => string.Equals(session.Id, id, StringComparison.Ordinal));
}
