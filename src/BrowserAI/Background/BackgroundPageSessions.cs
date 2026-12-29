// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Page;
using BrowserAI.Proxy;
using BrowserAI.Updates;

namespace BrowserAI.Background;

/// <summary>
/// The page's sessions and connections, read from the background's own memory.
/// </summary>
/// <param name="host">The sessions.</param>
/// <param name="roster">The relays.</param>
/// <param name="clock">The clock the snapshot is stamped with.</param>
internal sealed class BackgroundPageSessions(SessionHost host, RelayRoster roster, TimeProvider clock) : IPageSessions
{
    /// <summary>Each session's traces as they were last listed, which a peek answers with.</summary>
    private IReadOnlyDictionary<string, IReadOnlyList<TraceEntry>> _traces = new Dictionary<string, IReadOnlyList<TraceEntry>>(StringComparer.Ordinal);

    /// <summary>Whether a listing a peek asked for runs.</summary>
    private int _listing;

    /// <inheritdoc />
    public async Task<SessionsSnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        // Named, so the page shows each conversation as the person sees it.
        var named = await roster.NamedAsync().ConfigureAwait(false);
        var held = host.Sessions.Held();

        await ListTracesAsync(held).ConfigureAwait(false);

        return Compose(held, named.Select(static relay => (relay.Greeting, relay.CallInFlight, (ConversationName?)relay.Reading.Name)));
    }

    /// <inheritdoc />
    /// <remarks>
    /// The page's watch asks this once a second, so it reads no client's records and waits for no
    /// listing: a walk over every session folder can be ahead of it on the file-system thread. It answers
    /// with the traces last listed and has them listed again behind it.
    /// </remarks>
    public Task<SessionsSnapshot> PeekAsync()
    {
        var held = host.Sessions.Held();
        var peeked = Compose(held, roster.Read().Select(static relay => (relay.Greeting, relay.CallInFlight, (ConversationName?)null)));

        if (Interlocked.Exchange(ref _listing, 1) is 0)
        {
            _ = ListBehindAsync(held);
        }

        return Task.FromResult(peeked);
    }

    private async Task ListBehindAsync(IReadOnlyList<HeldSession> held)
    {
        try
        {
            await ListTracesAsync(held).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A listing that failed leaves the last one standing, and the next peek asks for another.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
        finally
        {
            Volatile.Write(ref _listing, 0);
        }
    }

    private async Task ListTracesAsync(IReadOnlyList<HeldSession> held)
    {
        var listed = await SessionTraces.OfAsync([.. held.Select(static session => session.Directory)]).ConfigureAwait(false);

        Volatile.Write(ref _traces, listed);
    }

    /// <summary>The page's snapshot from the sessions and the relays given, and the traces last listed.</summary>
    /// <param name="held">The sessions held.</param>
    /// <param name="relays">Each relay's greeting, whether a call of its client runs, and its conversation's name when it was read.</param>
    private SessionsSnapshot Compose(IReadOnlyList<HeldSession> held, IEnumerable<(RelayGreeting Greeting, bool CallInFlight, ConversationName? Name)> relays)
    {
        // With its creation time a relay is told from a later one that Windows gave the same pid. The connection's
        // number would do that too, but it changes when a relay dials again, and the page would lose the choice of
        // its card.
        var created = new Dictionary<int, long>();

        foreach (var process in roster.Processes())
        {
            created[process.ProcessId] = process.CreatedFileTime;
        }

        var traces = Volatile.Read(ref _traces);
        var connections = relays.Select(relay => new ConnectionEntry(
            relay.Greeting.Id,
            relay.Greeting.RelayPid,
            created.GetValueOrDefault(relay.Greeting.RelayPid),
            relay.Greeting.ClientName,
            relay.Greeting.ClientVersion,
            relay.Greeting.Folder ?? string.Empty,
            relay.CallInFlight)
        {
            Conversation = relay.Name,
            Window = relay.Greeting.Window is { Length: > 0 } key ? new ClientWindow(key, relay.Greeting.Folder) : null,
            Reconnect = relay.Greeting.Reconnect,
        });

        // A relay that lost its connection and dialled again is on the roster twice until the lost one has ended. It is
        // one conversation, and the later connection is the one it speaks through. A relay whose process could not be
        // held is told from no other, so it stands by itself.
        return new SessionsSnapshot(
            clock.GetUtcNow(),
            Environment.ProcessId,
            [.. held.Select(session => SessionEntry.Of(session, traces))],
            [.. connections.GroupBy(static connection => connection.CreatedFileTime is 0 ? connection.RelayId : connection.Id, StringComparer.Ordinal).Select(static same => same.Last())]);
    }
}
