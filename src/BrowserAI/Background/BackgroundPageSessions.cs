// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Page;
using BrowserAI.Proxy;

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

        return Compose(held, named);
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
        var peeked = Compose(held, roster.Read());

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
    /// <param name="relays">The relays, with their conversations' names when those were read.</param>
    private SessionsSnapshot Compose(IReadOnlyList<HeldSession> held, IReadOnlyList<NamedRelay> relays)
    {
        var traces = Volatile.Read(ref _traces);

        return new SessionsSnapshot(
            clock.GetUtcNow(),
            Environment.ProcessId,
            [.. held.Select(session => SessionEntry.Of(session, traces))],
            [
                .. relays.Select(static relay => new ConnectionEntry(
                    relay.Key,
                    relay.Greeting.RelayPid,
                    relay.Greeting.ClientName,
                    relay.Greeting.ClientVersion,
                    relay.Greeting.Folder ?? string.Empty,
                    relay.CallInFlight)
                {
                    Conversation = relay.Reading.Name,
                    Window = relay.Window,
                    Reconnect = relay.Greeting.Reconnect,
                }),
            ]);
    }
}
