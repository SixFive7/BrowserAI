// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.App.Page;
using BrowserAI.Coordination;
using BrowserAI.Interop;
using BrowserAI.Proxy;
using BrowserAI.Updates;

namespace BrowserAI.Background;

/// <summary>
/// The page's sessions and connections, read from the background's own memory.
/// </summary>
/// <remarks>
/// The page's model is a list of servers with their sessions. The background is the one server that
/// holds every session, and each relay is one with its client's name and folder and no session
/// (<see cref="ServerDescription.Roles.Relay"/>).
/// </remarks>
/// <param name="host">The sessions.</param>
/// <param name="roster">The relays.</param>
/// <param name="clock">The clock the snapshot is stamped with.</param>
internal sealed class BackgroundPageSessions(SessionHost host, RelayRoster roster, TimeProvider clock) : IPageSessions
{
    /// <summary>The marker the background's own entry carries.</summary>
    public const string BackgroundMarker = "background";

    /// <summary>What every relay entry's marker begins with.</summary>
    public const string RelayMarkerPrefix = "relay:";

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

        return Compose(held, [.. named.Select(static relay => (relay.Greeting, relay.CallInFlight, (ConversationName?)relay.Reading.Name))]);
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
        var peeked = Compose(held, [.. roster.Read().Select(static relay => (relay.Greeting, relay.CallInFlight, (ConversationName?)null))]);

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
        var listed = await CensusPageSessions.TracesOfAsync([.. held.Select(static session => session.Directory)]).ConfigureAwait(false);

        Volatile.Write(ref _traces, listed);
    }

    /// <summary>The page's snapshot from the sessions and the relays given, and the traces last listed.</summary>
    /// <param name="held">The sessions held.</param>
    /// <param name="relays">Each relay's greeting, whether a call of its client runs, and its conversation's name when it was read.</param>
    private SessionsSnapshot Compose(IReadOnlyList<HeldSession> held, IReadOnlyList<(RelayGreeting Greeting, bool CallInFlight, ConversationName? Name)> relays)
    {
        var background = new ServerDescription(
            Environment.ProcessId,
            ProcessLiveness.CreationTimeOfThisProcess(),
            Client: null,
            Environment.CurrentDirectory,
            LastToolCall: null,
            CallsInFlight: 0,
            held,
            ServerDescription.Roles.Host);

        var answered = new List<(string Marker, ServerDescription Description)> { (BackgroundMarker, background) };

        // With its creation time a relay is told from a later one that Windows gave the same pid. The connection's
        // number would do that too, but it changes when a relay dials again, and the page would lose the choice of
        // its card.
        var created = new Dictionary<int, long>();

        foreach (var process in roster.Processes())
        {
            created[process.ProcessId] = process.CreatedFileTime;
        }

        foreach (var (greeting, callInFlight, _) in relays)
        {
            answered.Add((RelayMarkerPrefix + greeting.Id, new ServerDescription(
                greeting.RelayPid,
                created.GetValueOrDefault(greeting.RelayPid),
                new ClientIdentity(greeting.ClientName, Title: null, greeting.ClientVersion),
                greeting.Folder ?? string.Empty,
                LastToolCall: null,
                callInFlight ? 1 : 0,
                [],
                ServerDescription.Roles.Relay)));
        }

        var byMarker = relays.ToDictionary(relay => RelayMarkerPrefix + relay.Greeting.Id, StringComparer.Ordinal);
        var composed = CensusPageSessions.Compose(clock.GetUtcNow(), answered, [], Volatile.Read(ref _traces));

        return composed with
        {
            Servers =
            [
                .. composed.Servers.Select(server => byMarker.TryGetValue(server.Marker, out var relay)
                    ? server with
                    {
                        Conversation = relay.Name,
                        Window = relay.Greeting.Window is { Length: > 0 } key ? new ClientWindow(key, relay.Greeting.Folder) : null,
                        Reconnect = relay.Greeting.Reconnect,
                    }
                    : server),
            ],
        };
    }
}
