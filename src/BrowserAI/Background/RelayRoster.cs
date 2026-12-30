// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Clients;
using BrowserAI.Interop;
using BrowserAI.Protocol;
using BrowserAI.Relay;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Background;

/// <summary>What the roster asks of one relay's connection.</summary>
internal interface IRelayLink
{
    /// <summary>Whether a call of the client's is in flight, or was answered with <c>still_running</c> and still runs.</summary>
    bool CallInFlight { get; }

    /// <summary>Completes when the relay has gone.</summary>
    Task Closed { get; }

    /// <summary>Asks the relay something of BrowserAI's own and waits for its answer.</summary>
    Task<JsonRpcMessage> AskAsync(string method, JsonNode? parameters, CancellationToken cancellationToken);

    /// <summary>Tells the relay something of BrowserAI's own; completes once the frame is written.</summary>
    Task TellAsync(string method, JsonNode? parameters, CancellationToken cancellationToken);
}

/// <summary>One relay connected to the background, as its greeting introduced it.</summary>
/// <param name="Id">The background's name for it: the relay's pid and the connection's number.</param>
/// <param name="RelayPid">The relay's pid.</param>
/// <param name="ClientPid">Its client's pid, or <see langword="null"/>.</param>
/// <param name="ClientName">The client's <c>clientInfo.name</c>, or <see langword="null"/>.</param>
/// <param name="ClientVersion">The client's <c>clientInfo.version</c>, or <see langword="null"/>.</param>
/// <param name="Folder">The folder the client runs in.</param>
/// <param name="Reconnect">What the client needs once an update has ended the relay, as the relay judged it.</param>
/// <param name="Conversation">
/// Where the client keeps the conversation it serves, or <see langword="null"/>. It is the place and
/// not the conversation, because Claude Code moves to another one at <c>/clear</c> without telling the relay.
/// </param>
/// <param name="Window">The VS Code window the client is a tab of, as the relay read it, or <see langword="null"/>.</param>
internal sealed record RelayGreeting(
    string Id,
    int RelayPid,
    int? ClientPid,
    string? ClientName,
    string? ClientVersion,
    string? Folder,
    RelayReconnect Reconnect,
    ConversationFacts? Conversation = null,
    string? Window = null);

/// <summary>One relay as a page or a toast draws it: one conversation, however many connections it has.</summary>
/// <param name="Key">The background's name for it, which stays the same when the relay dials again.</param>
/// <param name="Greeting">What the relay said about itself on its latest connection.</param>
/// <param name="IdleAt">When its countdown runs out: the last one, when it has more than one connection.</param>
/// <param name="CallInFlight">Whether a call of its client is running.</param>
/// <param name="Reading">Which conversation it serves and what the person sees it called, or <see cref="ConversationReading.Unread"/> where that was not asked.</param>
internal sealed record NamedRelay(string Key, RelayGreeting Greeting, DateTimeOffset IdleAt, bool CallInFlight, ConversationReading Reading)
{
    /// <summary>The VS Code window its client is a tab of, or <see langword="null"/>.</summary>
    public ClientWindow? Window => Greeting.Window is { Length: > 0 } key ? new ClientWindow(key, Greeting.Folder) : null;
}

/// <summary>Every relay connected to the background: its countdown, whether a call is in flight, and how to ask it to end.</summary>
/// <remarks>
/// A relay holds an update back while its countdown runs or a call is in flight, and the relay itself
/// answers whether it may end. Every change is told to the update core at once. A relay's conversation is
/// read from its client's files only when somebody draws it, by <see cref="ConnectedWithNamesAsync"/>
/// and <see cref="NamedAsync"/>. The log says where a conversation and its name were found, never what
/// they are.
/// </remarks>
internal sealed class RelayRoster : IUpdateRelays
{
    private readonly Lock _gate = new();

    /// <summary>The relays in the order they connected, so that a relay's later connection stands behind its earlier one.</summary>
    private readonly OrderedDictionary<string, Entry> _entries = [with(StringComparer.Ordinal)];

    /// <summary>
    /// The relays whose greeting is being answered: they count for an update, and nothing else sees them yet.
    /// </summary>
    private readonly Dictionary<string, Arriving> _arriving = [with(StringComparer.Ordinal)];

    private readonly TimeProvider _clock;
    private readonly ConversationReader _reader;
    private readonly ILogger _logger;
    private bool _closedToNewcomers;

    /// <summary>The update that is ending the relays, for one whose greeting was being answered when the others were told. <see langword="null"/> while none is.</summary>
    private UpdateEnd? _ending;

    private Action _changed = static () => { };
    private Action<string> _withdrew = static _ => { };

    /// <summary>Creates an empty roster.</summary>
    /// <param name="clock">The clock.</param>
    /// <param name="reader">Reads each relay's conversation from its client's records; <see langword="null"/> reads the files themselves.</param>
    /// <param name="logger">Where the roster says where a conversation was found, or <see langword="null"/> for nowhere.</param>
    public RelayRoster(TimeProvider clock, ConversationReader? reader = null, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
        _reader = reader ?? ConversationReader.Files;
        _logger = logger ?? NullLogger.Instance;
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>Wires the roster to the update core, once both exist.</summary>
    /// <param name="changed">Told of every change.</param>
    /// <param name="withdrew">Told of a relay that took back its yes.</param>
    public void TellUpdatesThrough(Action changed, Action<string> withdrew)
    {
        ArgumentNullException.ThrowIfNull(changed);
        ArgumentNullException.ThrowIfNull(withdrew);

        _changed = changed;
        _withdrew = withdrew;
    }

    /// <summary>
    /// Keeps a place for a relay, before its greeting is answered. From then on an update that asks nobody
    /// waits for it.
    /// </summary>
    /// <param name="greeting">What the relay said about itself.</param>
    /// <param name="idleAt">When its countdown runs out, from its greeting.</param>
    /// <returns>Whether it may connect: not while an update installs.</returns>
    public bool TryReserve(RelayGreeting greeting, DateTimeOffset idleAt)
    {
        ArgumentNullException.ThrowIfNull(greeting);

        lock (_gate)
        {
            return !_closedToNewcomers && _arriving.TryAdd(greeting.Id, new Arriving(greeting, idleAt));
        }
    }

    /// <summary>
    /// Gives up the place of a relay that has gone: one that never came to <see cref="Add"/>, or that an update ended
    /// there. Nothing for one that was served.
    /// </summary>
    public void Release(string id)
    {
        Arriving? place;

        lock (_gate)
        {
            _ = _arriving.Remove(id, out place);
        }

        if (place is not null)
        {
            place.IsOver.SetResult();
            _changed();
        }
    }

    /// <inheritdoc />
    public bool TryCloseToNewcomers(IReadOnlyCollection<string>? agreed)
    {
        lock (_gate)
        {
            if (agreed is not null && (_arriving.Count > 0 || _entries.Keys.Any(id => !agreed.Contains(id))))
            {
                return false;
            }

            _closedToNewcomers = true;
            return true;
        }
    }

    /// <inheritdoc />
    public void OpenToNewcomers()
    {
        lock (_gate)
        {
            _closedToNewcomers = false;
            _ending = null;
        }
    }

    /// <summary>Adds a relay whose greeting the background accepted.</summary>
    /// <param name="greeting">What the relay said about itself.</param>
    /// <param name="link">Its connection.</param>
    /// <param name="idleAt">When its countdown runs out, from its greeting.</param>
    /// <param name="process">
    /// The relay's process, for the page's CPU and memory reading; the roster closes it when the relay is
    /// removed. <see langword="null"/> where it could not be held.
    /// </param>
    /// <param name="cancellationToken">Ends the wait for a relay that is told to end.</param>
    /// <returns>
    /// <see langword="null"/> for a relay that is to be served. An update that a person installs can have ended the
    /// relays after this one's place was kept; then this one is told to end as well, is not to be served, and the task
    /// completes once it has gone.
    /// </returns>
    public Task? Add(RelayGreeting greeting, IRelayLink link, DateTimeOffset idleAt, HeldProcess? process = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(greeting);
        ArgumentNullException.ThrowIfNull(link);

        Entry? replaced;
        Entry added;
        UpdateEnd? ending;

        lock (_gate)
        {
            ending = _ending;
            added = new Entry(greeting, link) { Idle = new IdleMoment(_clock, idleAt), Process = process, ToldToEnd = ending is not null };

            // One that is told to end keeps its place until it has gone, because the update waits for that.
            if (ending is null && _arriving.Remove(greeting.Id, out var place))
            {
                place.IsOver.SetResult();
            }

            _ = _entries.TryGetValue(greeting.Id, out replaced);
            _entries[greeting.Id] = added;
        }

        replaced?.Process?.Dispose();
        _changed();

        return ending is null ? null : EndAsync([added], arriving: [], ending, cancellationToken);
    }

    /// <summary>Every relay's process the roster holds, for the page's CPU and memory reading.</summary>
    /// <remarks>
    /// A relay removed while a reading uses its process has the handle closed under it; the reading has
    /// to expect that and leave the relay out.
    /// </remarks>
    public IReadOnlyList<HeldProcess> Processes()
    {
        lock (_gate)
        {
            return [.. _entries.Values.Select(static entry => entry.Process).OfType<HeldProcess>()];
        }
    }

    /// <summary>Whether the update told this relay to end, so that its sessions record the update as the reason and not a client that went away.</summary>
    public bool WasToldToEnd(string id)
    {
        lock (_gate)
        {
            return _entries.TryGetValue(id, out var entry) && entry.ToldToEnd;
        }
    }

    /// <summary>Removes a relay whose connection has closed.</summary>
    public void Remove(string id)
    {
        Entry? removed;

        lock (_gate)
        {
            _ = _entries.Remove(id, out removed);
        }

        removed?.Process?.Dispose();
        _changed();
    }

    /// <summary>Takes in what a relay's connection reported.</summary>
    public void Heard(string id, RelayNotice notice)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(id, out var entry))
            {
                if (notice.IdleAt is { } idleAt)
                {
                    entry.Idle = new IdleMoment(_clock, idleAt);
                }

                // The first thread named stays for the relay's life: one Codex server serves one thread.
                if (notice.Kind is RelayNoticeKind.Conversation && notice.Thread is { Length: > 0 } thread)
                {
                    entry.ThreadId ??= thread;
                }
            }
        }

        if (notice.Kind is RelayNoticeKind.Withdrew)
        {
            _withdrew(id);
        }

        _changed();
    }

    /// <summary>Every relay as a person counts them, from memory and without its conversation's name: who it is and how long it holds the update.</summary>
    public IReadOnlyList<NamedRelay> Read()
    {
        lock (_gate)
        {
            return [.. ByConversation().Select(static each => each.Relay)];
        }
    }

    /// <summary>The connected relays, each once, with its latest connection.</summary>
    /// <remarks>
    /// A relay that lost its connection and dialled again has two entries until the lost one has ended. It is one
    /// conversation, it speaks through the later one, and it holds an update for as long as either does. Everything
    /// that shows or counts conversations reads them here, under the gate, because a relay that has gone meanwhile
    /// is told from no other.
    /// </remarks>
    private IEnumerable<(NamedRelay Relay, Entry Latest)> ByConversation() =>
        _entries.Values.GroupBy(static entry => entry.Key, StringComparer.Ordinal).Select(static same =>
        {
            var latest = same.Last();

            return (new NamedRelay(same.Key, latest.Greeting, same.Max(static entry => entry.IdleAt), same.Any(static entry => entry.Link.CallInFlight), ConversationReading.Unread), latest);
        });

    /// <inheritdoc />
    /// <remarks>Reads no file: the update core decides by this, and a conversation's name decides nothing.</remarks>
    public IReadOnlyList<RelayState> Connected()
    {
        lock (_gate)
        {
            return
            [
                .. _entries.Values.Select(static entry => new RelayState(
                    entry.Greeting.Id,
                    entry.Greeting.ClientName,
                    entry.Greeting.ClientVersion,
                    entry.Greeting.Folder,
                    entry.IdleAt,
                    entry.Link.CallInFlight)
                {
                    Reconnect = entry.Greeting.Reconnect,
                }),
            ];
        }
    }

    /// <inheritdoc />
    /// <remarks>With those whose greeting is being answered, because an update ends them too. One that dials again is in the list already.</remarks>
    public IReadOnlyList<RelayState> Conversations()
    {
        lock (_gate)
        {
            var connected = Read();

            return
            [
                .. connected.Select(StateOf),
                .. _arriving.Values
                    .Where(arriving => !connected.Any(relay => relay.Greeting.Id == arriving.Greeting.Id || (relay.Greeting.RelayPid is not 0 and var pid && pid == arriving.Greeting.RelayPid)))
                    .Select(static arriving => StateOf(new NamedRelay(arriving.Greeting.Id, arriving.Greeting, arriving.IdleAt, CallInFlight: false, ConversationReading.Unread))),
            ];
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RelayState>> ConnectedWithNamesAsync() => [.. (await NamedAsync().ConfigureAwait(false)).Select(StateOf)];

    private static RelayState StateOf(NamedRelay relay) => new(
        relay.Key,
        relay.Greeting.ClientName,
        relay.Greeting.ClientVersion,
        relay.Greeting.Folder,
        relay.IdleAt,
        relay.CallInFlight)
    {
        Reconnect = relay.Greeting.Reconnect,
        Conversation = relay.Reading.Conversation,
        Label = relay.Reading.Name,
        Window = relay.Window,
    };

    /// <summary>Every relay with its conversation and what the person sees it called, read from its client's records now.</summary>
    /// <remarks>
    /// The files are read outside the lock, so a slow one never holds up a relay that connects or goes. A
    /// relay that went during the read is drawn one last time.
    /// </remarks>
    public async Task<IReadOnlyList<NamedRelay>> NamedAsync()
    {
        List<(NamedRelay Relay, string? ThreadId, ConversationMemo Memo)> entries;

        lock (_gate)
        {
            entries = [.. ByConversation().Select(static each => (each.Relay, each.Latest.ThreadId, each.Latest.Memo))];
        }

        var named = new List<NamedRelay>(entries.Count);

        foreach (var (relay, threadId, memo) in entries)
        {
            var greeting = relay.Greeting;
            var reading = await _reader.ReadAsync(greeting.ClientName, greeting.Conversation, greeting.ClientPid, threadId, greeting.Folder, memo).ConfigureAwait(false);

            // Logged each time the place moves; never what the conversation is.
            if (reading.Name is not null && memo.Moved(reading.Source, reading.NameSource))
            {
                var found = FoundIn(reading.Source);
                var by = NamedBy(reading.NameSource);

                RelayRosterLog.ConversationFound(_logger, greeting.Id, found, by);
            }

            named.Add(relay with { Reading = reading });
        }

        return named;
    }

    /// <summary>Where a conversation was found, as a clause that follows "was" in the log line.</summary>
    internal static string FoundIn(ConversationSource source) => source switch
    {
        ConversationSource.ProcessFile => "found in the file Claude Code keeps for its process",
        ConversationSource.Environment => "found in CLAUDE_CODE_SESSION_ID, as the relay read it",
        ConversationSource.CommandLine => "found in --resume or --session-id on the client's command line",
        ConversationSource.CodexCall => "found in the thread id of Codex's first call that carried one",
        _ => "not found",
    };

    /// <summary>Where a conversation's name was found, as a clause of the log line.</summary>
    internal static string NamedBy(NameSource name) => name switch
    {
        NameSource.CustomTitle => "its name is the title the person gave it",
        NameSource.AiTitle => "its name is the title the model gave it",
        NameSource.LastPrompt => "its name is the last prompt Claude Code recorded",
        NameSource.Summary => "its name is a summary Claude Code wrote",
        NameSource.FirstPrompt => "its name is its first real prompt",
        NameSource.CodexIndex => "its name is from Codex's index of named threads",
        NameSource.CodexState => "its name is the thread's first message, from Codex's state database",
        NameSource.CodexRollout => "its name is the thread's first message, from its rollout",
        NameSource.NoRecordYet => "it has no record yet, so it is called an unnamed conversation in its folder",
        NameSource.ClientAndFolder => "BrowserAI has no name for it, so it is called by its client and folder",
        NameSource.WholeApp => "one connection serves its whole app, so it is called by the app",
        _ => "it has no name",
    };

    /// <inheritdoc />
    public async Task<RelayReadiness> AskReadyToEndAsync(string relay, string version, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested || Find(relay) is not { } entry)
        {
            return new RelayReadiness(false, _clock.GetUtcNow(), CallInFlight: false);
        }

        var answer = await entry.Link.AskAsync(
            RelayProtocol.ReadyToEnd,
            new JsonObject { ["version"] = version },
            cancellationToken).ConfigureAwait(false);

        if (answer is not JsonRpcResponse { Result: { } result })
        {
            return new RelayReadiness(false, entry.IdleAt, entry.Link.CallInFlight);
        }

        var ready = WireJson.Value<bool>(result["ready"]) is true;
        var idleAt = RelayWire.Instant(WireJson.TextMember(result, "idleAt")) is { } at ? new IdleMoment(_clock, at).At : entry.IdleAt;
        var callInFlight = WireJson.Value<bool>(result["callInFlight"]) is true;

        // The relay holds no call that was answered with still_running, or that it answered itself
        // because the background was silent. Either may still run here, so the link is asked too.
        return new RelayReadiness(ready, idleAt, callInFlight || entry.Link.CallInFlight);
    }

    /// <inheritdoc />
    public void CallOff(string version)
    {
        foreach (var entry in Snapshot())
        {
            _ = TellAsync(entry, RelayProtocol.CalledOff, new JsonObject { ["version"] = version }, CancellationToken.None);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// A relay that cannot be told costs that relay alone; the ones after it are still told. Only the
    /// caller's token ends the loop early, and the install then goes ahead without the rest.
    /// </remarks>
    public Task EndAllAsync(string version, bool now, CancellationToken cancellationToken)
    {
        var ending = new UpdateEnd(version, now);
        List<Entry> entries;
        List<Task> arriving;

        lock (_gate)
        {
            // For a relay whose greeting is being answered: it is in no list yet, and is told once it is.
            _ending = ending;
            entries = [.. _entries.Values];
            arriving = [.. _arriving.Values.Select(static place => place.IsOver.Task)];

            // Marked before any is told, so a connection that closes on the notice is always read as the
            // update's end.
            foreach (var entry in entries)
            {
                entry.ToldToEnd = true;
            }
        }

        return EndAsync(entries, arriving, ending, cancellationToken);
    }

    /// <summary>Tells relays to end for an update, and completes once they have gone, and those whose greeting is being answered with them.</summary>
    private async Task EndAsync(List<Entry> entries, List<Task> arriving, UpdateEnd ending, CancellationToken cancellationToken)
    {
        // All at once: a relay that has stopped reading its pipe holds up its own notice for as long as this waits.
        await Task.WhenAll(entries.Select(entry => TellAsync(entry, RelayProtocol.End, new JsonObject { ["now"] = ending.Now, ["version"] = ending.Version }, cancellationToken))).ConfigureAwait(false);

        // Each relay answers what it holds and then closes its end.
        await Task.WhenAll(entries.Select(Gone).Concat(arriving)).WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Tells one relay something, and logs a failure unless the relay has simply gone. Throws only when the caller's token fires.</summary>
    private async Task TellAsync(Entry entry, string method, JsonNode parameters, CancellationToken cancellationToken)
    {
        try
        {
            await entry.Link.TellAsync(method, parameters, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (IOException)
        {
            // The relay has gone already, which is what an end asks and what a call-off no longer needs to reach.
        }
#pragma warning disable CA1031 // One relay that cannot be told costs that relay alone, never the relays after it.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            var told = Told(method);

            RelayRosterLog.NotTold(_logger, entry.Greeting.Id, told, failure);
        }
    }

    /// <summary>Completes once the relay's connection has ended, and never faults.</summary>
    private async Task Gone(Entry entry)
    {
        try
        {
            await entry.Link.Closed.ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A connection that faulted as it went has gone all the same.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            RelayRosterLog.EndedWithAFault(_logger, entry.Greeting.Id, failure);
        }
    }

    /// <summary>What a relay was to be told, as words that follow "could not be told" in the log line.</summary>
    internal static string Told(string method) => method switch
    {
        RelayProtocol.CalledOff => "that the update was called off",
        RelayProtocol.End => "to end for the update",
        _ => $"'{method}'",
    };

    private Entry? Find(string id)
    {
        lock (_gate)
        {
            return _entries.GetValueOrDefault(id);
        }
    }

    private List<Entry> Snapshot()
    {
        lock (_gate)
        {
            return [.. _entries.Values];
        }
    }

    /// <summary>The update that ends the relays.</summary>
    /// <param name="Version">What it installs.</param>
    /// <param name="Now">Whether a person chose Install now, so that calls in flight are cut off.</param>
    private sealed record UpdateEnd(string Version, bool Now);

    /// <summary>A relay whose greeting is being answered.</summary>
    private sealed record Arriving(RelayGreeting Greeting, DateTimeOffset IdleAt)
    {
        /// <summary>Completes once the relay is served, or has gone when an update ended it before that.</summary>
        public TaskCompletionSource IsOver { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Entry(RelayGreeting greeting, IRelayLink link)
    {
        public RelayGreeting Greeting { get; } = greeting;

        public IRelayLink Link { get; } = link;

        /// <summary>
        /// What tells its relay from every other: the pid with the moment the process was created, because Windows gives
        /// a pid to a later process again. The connection's number changes when a relay dials again, so it stands in
        /// only where Windows named no pid.
        /// </summary>
        public string Key => Greeting.RelayPid is 0
            ? Greeting.Id
            : string.Create(CultureInfo.InvariantCulture, $"{Greeting.RelayPid}-{Process?.CreatedFileTime ?? 0}");

        /// <summary>When its countdown runs out, as it was last told.</summary>
        public required IdleMoment Idle { get; set; }

        public DateTimeOffset IdleAt => Idle.At;

        /// <summary>The thread of Codex's first call that named one, or <see langword="null"/>.</summary>
        public string? ThreadId { get; set; }

        /// <summary>Whether the update told this relay to end. Read and written under the roster's gate.</summary>
        public bool ToldToEnd { get; set; }

        /// <summary>What the reader keeps of this relay between two draws.</summary>
        public ConversationMemo Memo { get; } = new();

        /// <summary>The relay's process, held from its connection, or <see langword="null"/>.</summary>
        public HeldProcess? Process { get; init; }
    }
}

/// <summary>Log messages for <see cref="RelayRoster"/>.</summary>
/// <remarks>The ids start at 30, because the roster writes under the background's logger and shares its category with <c>BackgroundLog</c>.</remarks>
internal static partial class RelayRosterLog
{
    [LoggerMessage(EventId = 30, Level = LogLevel.Information, Message = "Relay {Relay}'s conversation was {Found}, and {Named}.")]
    public static partial void ConversationFound(ILogger logger, string relay, string found, string named);

    [LoggerMessage(EventId = 31, Level = LogLevel.Warning, Message = "Relay {Relay} could not be told {What}; every other relay is still told.")]
    public static partial void NotTold(ILogger logger, string relay, string what, Exception failure);

    [LoggerMessage(EventId = 32, Level = LogLevel.Warning, Message = "Relay {Relay}'s connection ended with a fault, and the relay is counted as gone.")]
    public static partial void EndedWithAFault(ILogger logger, string relay, Exception failure);
}
