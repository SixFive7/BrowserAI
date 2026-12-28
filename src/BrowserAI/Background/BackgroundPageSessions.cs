// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.App.Page;
using BrowserAI.Coordination;
using BrowserAI.Interop;
using BrowserAI.Proxy;
using BrowserAI.Updates;

namespace BrowserAI.Background;

/// <summary>
/// The sessions page, read from the background's own memory: the sessions it holds
/// and the relays connected to it.
/// </summary>
/// <remarks>
/// <para>
/// <b>The design's "What moves", 2026-10-08</b>: the tab reads sessions and
/// connections in memory, so no process needs a pipe of its own to be described. The
/// page's model is kept as it was, a list of servers with their sessions: the
/// background stands where the session host stood, holding every session, and each
/// relay stands where a front stood, with its client's name and folder and no
/// session of its own (<see cref="ServerDescription.Roles.Relay"/>). So the page
/// draws them the way it drew option c's host and fronts.
/// </para>
/// <para>
/// <b>The page closes nothing</b>: a relay ends with its client, or for an update
/// through the agreement, and the background has no message that ends one relay
/// alone. <i>Corrected 2026-10-10 (previously "The page's close answers with a sentence
/// that says so")</i>: the maintainer's 17 a took the page's close away, and with it the
/// refusal this answered every close with.
/// </para>
/// <para>
/// <b>Each relay carries its conversation's name and its VS Code window</b>, added
/// 2026-10-10 by the maintainer's 1.2 a and 1.5 a, read from the client's own records
/// each time the page is read (<see cref="RelayRoster.NamedAsync"/>).
/// </para>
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
        // Named, so the page shows each conversation as the person sees it, read from the
        // client's records now (1.2 a, 1.3 c, 2026-10-10).
        var named = await roster.NamedAsync().ConfigureAwait(false);
        var held = host.Sessions.Held();

        // Each held session's traces, listed on the file-system thread (80 b).
        await ListTracesAsync(held).ConfigureAwait(false);

        return Compose(held, [.. named.Select(static relay => (relay.Greeting, relay.CallInFlight, (ConversationName?)relay.Reading.Name))]);
    }

    /// <inheritdoc />
    /// <remarks>
    /// <b>Reads no client's records</b>, 46 a, 2026-10-11: the watch asks this once a
    /// second while a tab is open, and a conversation's name is read when a state is drawn.
    /// <b>And waits for no listing</b>, since 2026-12-28 (previously it listed every held
    /// session's traces first, on the file-system thread, where a walk over every session folder
    /// or the delete of a large one can be ahead of it): it answers with the traces last listed
    /// and has them listed again behind it, so a new trace is seen a peek later.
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
    /// <returns>The snapshot.</returns>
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

        foreach (var (greeting, callInFlight, _) in relays)
        {
            answered.Add((RelayMarkerPrefix + greeting.Id, new ServerDescription(
                greeting.RelayPid,
                CreatedFileTime: 0,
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
