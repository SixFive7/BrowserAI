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

/// <summary>One conversation: the relay its app connected, and the sessions it drives now.</summary>
internal sealed record Conversation(ServerEntry Relay, IReadOnlyList<SessionEntry> Sessions)
{
    /// <summary>The opaque key the page names it by.</summary>
    public string Key => "c-" + Relay.Id;

    public string? ClientName => Relay.Description.Client?.Name;

    /// <summary>Whether a call of its app is running now.</summary>
    public bool Working => Relay.Description.CallsInFlight > 0;

    public string Name => PageWords.ConversationOf(Relay.Conversation, ClientName, Relay.Description.WorkingDirectory);

    public string Place => PageWords.PlaceOf(ClientName, Relay.Window, Relay.Reconnect);
}

/// <summary>
/// What every page draws from one snapshot of the sessions. Each session is there once: under the
/// conversation that uses it, or apart when none does. That is a session its conversation left, and
/// for a moment also one whose relay is just gone.
/// </summary>
internal sealed class PageBoard
{
    private PageBoard(ServerEntry? host, IReadOnlyList<Conversation> conversations, IReadOnlyList<SessionEntry> unlinked, IReadOnlyList<SessionEntry> all)
    {
        Host = host;
        Conversations = conversations;
        Unlinked = unlinked;
        All = all;
    }

    /// <summary>The background's own entry, or <see langword="null"/> before the first read.</summary>
    public ServerEntry? Host { get; }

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

        var host = snapshot.Servers.FirstOrDefault(server => server.IsHost);
        var all = host?.Sessions ?? [];
        var conversations = snapshot.Servers
            .Where(server => server.IsRelay)
            .Select(relay => new Conversation(relay, relay.Sessions))
            .ToList();
        var linked = conversations.SelectMany(conversation => conversation.Sessions).Select(session => session.Id).ToHashSet(StringComparer.Ordinal);
        var unlinked = all.Where(session => !linked.Contains(session.Id)).ToList();

        return new PageBoard(host, conversations, unlinked, all);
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
