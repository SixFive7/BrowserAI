// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.Collections.Immutable;
using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using BrowserAI.Registration;
using BrowserAI.Runtime;
using BrowserAI.Updates;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace BrowserAI.App.Page;

/// <summary>What the page does on the person's screen. The suite replaces it, so that no test opens anything there.</summary>
internal interface IPageHost
{
    /// <summary>Opens a folder, and says whether it opened. It never faults.</summary>
    Task<bool> OpenFolderAsync(string directory);
}

/// <summary>What the page reads of the background's sessions and the apps connected to it.</summary>
internal interface IPageSessions
{
    /// <summary>Reads the background, every app connected to it and the sessions it holds.</summary>
    Task<SessionsSnapshot> ReadAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The same without the conversations' names, so that no app's own records are read: for the watch,
    /// which looks once a second.
    /// </summary>
    Task<SessionsSnapshot> PeekAsync();
}

/// <summary>What the page reads of the session folders BrowserAI knows of.</summary>
internal interface IPageFolders
{
    /// <summary>
    /// The newest measurement that ended, or <see langword="null"/> before the first. <c>browserai_list</c> has the
    /// folders measured as well, so it can be newer than the page's own last one.
    /// </summary>
    FolderMeasure? Latest { get; }

    /// <summary>Finds every session folder and measures its size. This walks every folder, so it can take minutes.</summary>
    Task<FolderMeasure> MeasureAsync();
}

/// <summary>The page that the background serves: its listener, its tabs, what it shows and what its buttons do.</summary>
/// <remarks>
/// <para>
/// The first address handed out starts the listener, and only the background's end stops it. A browser
/// remembers <i>Always allow</i> for opening BrowserAI per address, so the address and its token have
/// to last as long as the background, and the next background takes the same port when it is free
/// (<see cref="IPageListenerMemory"/>).
/// </para>
/// <para>
/// Pipe calls, page requests and the background's loop come in on different threads. One lock guards
/// the fields and is never held across an await; a page is drawn from a snapshot taken under it.
/// </para>
/// </remarks>
internal sealed partial class PageService : IPageRoutes, IAsyncDisposable
{
    private readonly Lock _gate = new();

    /// <summary>Held by a hand-out while it may start a listener, so that a second one finds the first one's.</summary>
    private readonly SemaphoreSlim _starting = new(1, 1);

    /// <summary>Held by a push while it draws and sends, so that the tabs get their states in the order they were drawn.</summary>
    private readonly SemaphoreSlim _pushing = new(1, 1);
    private int _disposed;
    private readonly PageFacts _facts;
    private readonly IPageSessions _sessions;
    private readonly IPageRegistration _registrar;
    private readonly IPageHost _host;
    private readonly Action _wake;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _linger;
    private readonly ILogger _logger;
    private readonly Dictionary<PageKind, PageNote?> _notes = NoNotes();

    private Served? _current;
    private readonly Occasion _firstOccasion;
    private (Served Listener, int Tab)? _occasionTab;
    private bool _stopping;
    private SessionsSnapshot _snapshot = SessionsSnapshot.Empty;
    private RegistrationSnapshot? _registration;
    private string? _registering;
    private ImmutableDictionary<string, AppSaid> _setUps = [];

    /// <summary>Whether a read of the apps' entries is running, and whether another was asked for while it ran.</summary>
    private bool _readingRegistration;

    private bool _readRegistrationAgain;
    private bool _installingNow;
    private string? _holdsSignature;

    /// <summary>
    /// What holds the update, with every conversation named, as it was last read; <see langword="null"/>
    /// where the read failed or before the first.
    /// </summary>
    private UpdateHoldSnapshot? _holds;

    /// <summary>How many reads of what holds the update have begun, and which of them <see cref="_holds"/> is from.</summary>
    private long _holdsReads;

    private long _holdsKept;

    /// <summary>Whether a second of the watch is running, so that a slow one is not overtaken by the next.</summary>
    private int _watching;

    /// <summary>A read of the holds' names that took longer than the page waits, and has not ended yet.</summary>
    private Task? _lateHolds;

    /// <summary>
    /// The relays as the last read of their names gave them, however late that was. Where every such read takes
    /// longer than the page waits, this is where its names come from.
    /// </summary>
    private IReadOnlyList<HoldingRelay> _namedRelays = [];

    /// <summary>
    /// The traces being opened in the viewer, by file, so that a tab that asks again waits for the same opening.
    /// One that has ended stays until a tab takes it, or for <see cref="ProcessBounds.PageOpeningKept"/>.
    /// </summary>
    private readonly Dictionary<string, Task<string?>> _openingTraces = [with(StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// What the watch compares the sessions with, without the names: what it last saw itself, or what the page
    /// shows since a later read. Without the second, a call that ran during that read only would stay on the page.
    /// </summary>
    private string? _sessionsSignature;

    /// <summary>The words the watch last found for the moments a page names (<see cref="AgingWords"/>).</summary>
    private string? _agingWords;

    /// <summary>The read of the sessions that runs now, awaited by everyone who asks while it does, or <see langword="null"/>.</summary>
    private TaskCompletionSource? _sessionsRead;

    /// <summary>When the last read of the sessions with their conversations' names began, on the page's clock.</summary>
    private long _namesReadAt;

    /// <summary>Whether the sessions were asked for again while a read of them ran.</summary>
    private bool _sessionsAgain;

    /// <summary>The last of the page's own records being written, each after the one before it (<see cref="WriteBehind"/>).</summary>
    private Task _written = Task.CompletedTask;

    /// <summary>The sessions held when the watch last looked. When they change, the folders are measured again.</summary>
    private string? _heldFolders;

    private FolderMeasure? _folders;

    /// <summary>Whether a measurement is running, and whether another was asked for while it ran.</summary>
    private bool _measureRunning;

    private bool _measureAgain;

    /// <summary>Whether the person asked for the running measurement, which the storage page then says.</summary>
    private bool _measuring;

    private PageUsage? _usage;

    private readonly UsageWatch _usageWatch;

    /// <summary>Whether a reading is running, so that a slow one is not overtaken by the next.</summary>
    private int _reading;

    private UpdateNotice? _notice;

    /// <summary>The one read of the notice's record, and its write after an update.</summary>
    private TaskCompletionSource? _noticeLoaded;

    /// <summary>What holds a downloaded update, and the person's install-now: the background's update core.</summary>
    internal required IUpdateHolds Holds { get; init; }

    internal required IPageFolders Folders { get; init; }

    /// <summary>Where the listener's port, name and last tab number are kept across restarts: a file under the data root in the product.</summary>
    internal IPageListenerMemory Memory { get; init; } = new PageListenerMemoryInProcess();

    internal required IPageUsage Usage { get; init; }

    internal required TraceViewers Traces { get; init; }

    /// <summary>Opens a trace and gives its address. Only a test sets it; the product uses <see cref="TraceViewers.AddressOfAsync"/>.</summary>
    internal Func<TraceEntry, Task<string?>>? OpensTrace { get; init; }

    /// <summary>
    /// Reads this PC's time zone, in which every time on the page is written. It is asked before each draw
    /// and once a second, because .NET keeps the zone it read first, also after the PC has moved.
    /// </summary>
    internal Func<TimeZoneInfo> Zone { get; init; } = LocalZone.Read;

    /// <summary>
    /// What the tab of a trace's link says when the trace cannot be opened. Its files can still be there:
    /// a trace is opened through the session it is listed under, and that session may have closed.
    /// </summary>
    internal const string TraceIsGone = "BrowserAI cannot open this trace any more. It was deleted or renamed, or its session has closed since the page listed it. A closed session's traces are still in its folder. You can close this tab.";

    /// <summary>
    /// What that tab shows while other work on the file-system thread is ahead of the trace. The browser
    /// asks again by itself, until the answer is the trace.
    /// </summary>
    internal static string TraceIsOpening { get; } = string.Create(CultureInfo.InvariantCulture, $"""
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <meta name="color-scheme" content="light dark">
        <meta http-equiv="refresh" content="{(int)ProcessBounds.PageHoldsWatchPeriod.TotalSeconds}">
        <title>Opening the trace</title>
        </head>
        <body>
        <p>BrowserAI is still busy with other files. This tab opens the trace as soon as BrowserAI gets to it.</p>
        </body>
        </html>

        """);

    internal const string ViewerIsMissing = "Playwright's trace viewer is missing from this BrowserAI, so a trace cannot be opened from here. Reinstalling BrowserAI puts it back. You can close this tab.";

    internal ChangelogSection? Changelog { get; init; }

    internal IReadOnlyList<ChangelogSection> Releases { get; init; } = [];

    /// <summary>Whether the install is broken, which every page says first while it stands; <see langword="null"/> where nothing reports it.</summary>
    internal BrokenInstallNotice? Install { get; init; }

    public PageService(
        PageFacts facts,
        Occasion firstOccasion,
        IPageSessions sessions,
        IPageRegistration registrar,
        IPageHost host,
        Action wake,
        TimeProvider clock,
        TimeSpan linger,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(registrar);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(wake);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);

        _facts = facts;
        _firstOccasion = firstOccasion;
        _sessions = sessions;
        _registrar = registrar;
        _host = host;
        _wake = wake;
        _clock = clock;
        _linger = linger;
        _logger = logger;

        _usageWatch = new UsageWatch(clock, UsageInterval, () => _ = ReadUsageAsync());

        // Every pass, a start's included, is on the setup page when it ends.
        _registrar.Followed += OnFollowed;
    }

    public bool IsServing
    {
        get
        {
            lock (_gate)
            {
                return _current is not null;
            }
        }
    }

    internal PageTabs? Tabs
    {
        get
        {
            lock (_gate)
            {
                return _current?.Tabs;
            }
        }
    }

    internal PageGate? Gate
    {
        get
        {
            lock (_gate)
            {
                return _current?.Listener.Gate;
            }
        }
    }

    /// <summary>
    /// Hands out the address of a new tab, and starts a listener when none is up;
    /// <see langword="null"/> once the background is stopping. The listener is started outside the lock.
    /// Hand-outs take <see cref="_starting"/> in turn, so a second one finds the first one's listener.
    /// </summary>
    public async Task<string?> HandOutAsync(PageKind kind)
    {
        if (Volatile.Read(ref _disposed) is not 0)
        {
            return null;
        }

        await _starting.WaitAsync().ConfigureAwait(false);

        try
        {
            while (true)
            {
                (PageGate Gate, int Tab)? handed = null;

                lock (_gate)
                {
                    if (_stopping)
                    {
                        return null;
                    }

                    if (_current is { Tabs.Closing: false } current)
                    {
                        handed = (current.Listener.Gate, current.Tabs.HandOut()!.Value);
                        _occasionTab ??= (current, handed.Value.Tab);
                    }
                }

                if (handed is { } given)
                {
                    // The next background goes on numbering from here. The wait is short, because the record is
                    // moved into place on the file-system thread, which can be busy for minutes with a large
                    // session folder. A start left unanswered for ProcessBounds.PersonStartHungBound ends the
                    // background with every browser.
                    _ = await InPatienceAsync(WriteBehind(() => RememberAsync(given.Gate, given.Tab))).ConfigureAwait(false);

                    var route = PageNames.RouteOf(kind);

                    return string.Create(CultureInfo.InvariantCulture, $"{given.Gate.Root}{route}?tab={given.Tab}");
                }

                var recall = await RecallAsync().ConfigureAwait(false);

#pragma warning disable CA2000 // The service keeps the listener it takes and stops it; the finally stops one it does not take.
                var started = await Served.StartAsync(this, _clock, _linger, _wake, _logger, recall).ConfigureAwait(false);
#pragma warning restore CA2000
                var taken = false;

                try
                {
                    // While a listener is up, the watch looks once a second and sends every tab a new state when
                    // something it shows has changed.
                    started.HoldsWatch = _clock.CreateTimer(_ => _ = WatchAsync(), null, HoldsWatchPeriod, HoldsWatchPeriod);

                    lock (_gate)
                    {
                        if (!_stopping && _current is null or { Tabs.Closing: true })
                        {
                            _current = started;
                            taken = true;
                        }
                    }
                }
                finally
                {
                    if (!taken)
                    {
                        await started.DisposeAsync().ConfigureAwait(false);
                    }
                }
            }
        }
        finally
        {
            _ = _starting.Release();
        }
    }

    /// <summary>Ends the listener when the background ends, and never while it runs. Says whether no listener is up now.</summary>
    /// <param name="final">Whether the background stops with it, after which nothing is handed out; <see langword="false"/> for its loop, which asks on every wake.</param>
    public async Task<bool> TryStopAsync(bool final)
    {
        Served? ending;

        lock (_gate)
        {
            if (_current is not null && !final)
            {
                return false;
            }

            ending = _current;
            _current = null;
            _stopping |= final;
        }

        if (ending is not null)
        {
            await ending.DisposeAsync().ConfigureAwait(false);
            PageServiceLog.Stopped(_logger, ending.Listener.Gate.Port);
        }

        return true;
    }

    /// <summary>Says one last thing to every tab, ends their streams, and hands out nothing from then on: the background is going.</summary>
    public void Tell(string sentence)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sentence);

        lock (_gate)
        {
            _stopping = true;
        }

        Tabs?.CloseAll(Json(writer => writer.WriteString("sentence", sentence)));
    }

    /// <summary>A session was refused because the install is broken, or one matched again, so every tab gets a new state.</summary>
    public void InstallHealthChanged() => Push();

    /// <summary>Everything the page would show now; <paramref name="subject"/> is what its address names (<see cref="SubjectOf"/>).</summary>
    public PageView View(PageKind kind, string? subject = null)
    {
        // Read outside the lock, so that a page never waits for the background while it holds it.
        var holds = kind is PageKind.Update or PageKind.Status or PageKind.Sessions ? LastHolds() : null;
        var updates = kind is PageKind.Update or PageKind.Status or PageKind.Sessions or PageKind.Install ? ReadWatch() : UpdateWatch.Unreported;
        var opensTraces = kind is PageKind.Sessions && Traces.IsThere;

        lock (_gate)
        {
            return new PageView(_facts, _snapshot, _notes[kind], _registration, _registering, holds, Changelog, Install?.Difference)
            {
                Subject = subject,
                Updates = updates,
                Folders = _folders,
                FoldersUnmeasured = _notes[PageKind.Storage] is not null,
                Measuring = _measuring,
                Now = _clock.GetUtcNow(),
                Usage = _usage,
                UpdatedTo = _notice is { Seen: false } waiting && string.Equals(waiting.Version, _facts.Version, StringComparison.Ordinal) ? waiting.Version : null,
                Releases = Releases,
                Followed = _registrar.LastFollow,
                SetUps = _setUps,
                OpensTraces = opensTraces,

                Links = _facts.LinkScheme is { } scheme && _current is { } served ? new PageLinkContext(scheme, served.Listener.Gate.Token) : null,
            };
        }
    }

    /// <inheritdoc />
    public bool IsPage(string route) => PageNames.OfRoute(route) is not null;

    /// <inheritdoc />
    public async Task<bool> ServeAsync(HttpContext context, string route, string query)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(query);

        var get = string.Equals(context.Request.Method, "GET", StringComparison.Ordinal);

        if (get && PageNames.OfRoute(route) is { } kind)
        {
            await BeforeDrawingAsync(kind).ConfigureAwait(false);
            await WriteAsync(context, "text/html; charset=utf-8", Page(kind, query)).ConfigureAwait(false);
            return true;
        }

        switch (route)
        {
            case "page.css" when get:
                await WriteAsync(context, "text/css; charset=utf-8", PageAssets.Css).ConfigureAwait(false);
                return true;

            case "page.js" when get:
                await WriteAsync(context, "text/javascript; charset=utf-8", PageAssets.Script).ConfigureAwait(false);
                return true;

            case "events" when get:
                await StreamAsync(context, query).ConfigureAwait(false);
                return true;

            case "trace" when get:
                await OpenTraceAsync(context, query).ConfigureAwait(false);
                return true;

            case "action" when !get:
                return await ActAsync(context).ConfigureAwait(false);

            default:
                return false;
        }
    }

    /// <inheritdoc />
    /// <remarks>It waits for a hand-out that is starting a listener, so that this listener is stopped too.</remarks>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        _registrar.Followed -= OnFollowed;

        Served? ending;

        await _starting.WaitAsync().ConfigureAwait(false);

        try
        {
            lock (_gate)
            {
                ending = _current;
                _current = null;
                _stopping = true;
            }
        }
        finally
        {
            _ = _starting.Release();
        }

        if (ending is not null)
        {
            await ending.DisposeAsync().ConfigureAwait(false);
        }

        await Traces.DisposeAsync().ConfigureAwait(false);

        // The next background reads what was written last: the port, the tab and the notice.
        Task written;

        lock (_gate)
        {
            written = _written;
        }

        _ = await WithinAsync(written, ProcessBounds.PageListenerStopBound).ConfigureAwait(false);

        _usageWatch.Dispose();
        _starting.Dispose();
        _pushing.Dispose();
    }

    /// <summary>How often the watch looks: once a second, the unit the countdowns count in. The countdowns themselves run in the page's script.</summary>
    internal static TimeSpan HoldsWatchPeriod { get; } = ProcessBounds.PageHoldsWatchPeriod;

    private static Dictionary<PageKind, PageNote?> NoNotes()
    {
        var notes = new Dictionary<PageKind, PageNote?>();

        foreach (var kind in Enum.GetValues<PageKind>())
        {
            notes[kind] = null;
        }

        return notes;
    }

    internal static int TabOf(string query) =>
        PageGate.QueryValue(query, "tab") is { } text
        && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var tab)
            ? tab
            : 0;

    private static async Task WriteAsync(HttpContext context, string contentType, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);

        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = contentType;
        context.Response.ContentLength = bytes.Length;

        await context.Response.Body.WriteAsync(bytes, context.RequestAborted).ConfigureAwait(false);
    }

    private static string Json(Action<Utf8JsonWriter> members)
    {
        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            members(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>Sends the tab that a trace's link opened on to the viewer, or says what is not there.</summary>
    /// <remarks>
    /// It is a redirect, so that no page carries the viewer's address with its token. The trace's folder is
    /// listed on the file-system thread, where other work can be ahead of it for minutes. After
    /// <see cref="ProcessBounds.PageReadPatience"/> the tab says so, where it would stay blank.
    /// </remarks>
    private async Task OpenTraceAsync(HttpContext context, string query)
    {
        TraceEntry? trace;

        lock (_gate)
        {
            trace = PageGate.QueryValue(query, "id") is { } id ? _snapshot.TraceById(id) : null;
        }

        if (trace is not null)
        {
            var opening = OpeningOf(trace);

            if (!await InPatienceAsync(opening).ConfigureAwait(false))
            {
                await WriteAsync(context, "text/html; charset=utf-8", TraceIsOpening).ConfigureAwait(false);
                return;
            }

            LetGoOf(trace, opening);

            if (await opening.ConfigureAwait(false) is { } address)
            {
                context.Response.StatusCode = StatusCodes.Status303SeeOther;
                context.Response.Headers.Location = address;
                return;
            }
        }

        context.Response.StatusCode = StatusCodes.Status404NotFound;
        context.Response.ContentType = "text/plain; charset=utf-8";
        await context.Response.WriteAsync(Traces.IsThere ? TraceIsGone : ViewerIsMissing, context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>
    /// The opening of a trace that no tab has taken yet, or a new one, so that a tab that asks every second starts
    /// nothing more. One that ends between two of its requests waits for the next: without that, an opening that
    /// always takes a little too long would start again each time and never show the trace.
    /// </summary>
    private Task<string?> OpeningOf(TraceEntry trace)
    {
        Task<string?> opening;

        lock (_gate)
        {
            if (_openingTraces.TryGetValue(trace.Path, out var running))
            {
                return running;
            }

            _openingTraces[trace.Path] = opening = openAsync();
        }

        _ = forgetAsync();
        return opening;

        // Yields first, so that nothing of an opening runs under the lock.
        async Task<string?> openAsync()
        {
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);

            return await (OpensTrace ?? Traces.AddressOfAsync)(trace).ConfigureAwait(false);
        }

        // For a tab that was closed before it asked again: a later click opens the trace as it is then.
        async Task forgetAsync()
        {
            await ((Task)opening).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await Task.Delay(ProcessBounds.PageOpeningKept, _clock).ConfigureAwait(false);
            LetGoOf(trace, opening);
        }
    }

    /// <summary>Takes an opening out of the list, unless the list has a newer one of the same trace.</summary>
    private void LetGoOf(TraceEntry trace, Task<string?> opening)
    {
        lock (_gate)
        {
            if (_openingTraces.TryGetValue(trace.Path, out var listed) && ReferenceEquals(listed, opening))
            {
                _ = _openingTraces.Remove(trace.Path);
            }
        }
    }

    private string Page(PageKind kind, string query)
    {
        var tab = TabOf(query);

        return PageContent.Document(View(kind, SubjectOf(kind, query)), kind, tab, OccasionFor(tab), _clock.GetUtcNow());
    }

    /// <summary>
    /// What a page's address names: the session the conversations page has chosen, or the release the
    /// changelog page shows. A tab's stream sends either in <c>id</c>.
    /// </summary>
    private static string? SubjectOf(PageKind kind, string query) => kind switch
    {
        PageKind.Sessions => PageGate.QueryValue(query, "id"),
        PageKind.Changelog => PageGate.QueryValue(query, "version") ?? PageGate.QueryValue(query, "id"),
        _ => null,
    };

    /// <summary>Reads what a page is drawn from: the sessions with their names, how the apps are set up, and the folders' sizes.</summary>
    /// <remarks>
    /// The apps and the folders arrive through the stream, and the draw does not wait for them. It does
    /// wait for the sessions, because a page without them says that nothing runs, but no longer than
    /// <see cref="ProcessBounds.PageReadPatience"/>: their traces are listed on the file-system thread, and
    /// the browser's tab stays blank until the page is drawn.
    /// </remarks>
    private async Task BeforeDrawingAsync(PageKind kind)
    {
        _ = Zone();
        LetGoOfTheLastNote(kind);

        if (kind is PageKind.Status or PageKind.Setup)
        {
            _ = StartRegistrationRead(joins: true);
        }

        // Every What is new link opens this page, so opening it counts as having seen the notice.
        if (kind is PageKind.Changelog)
        {
            _ = await InPatienceAsync(MarkNoticeSeenAsync()).ConfigureAwait(false);
        }
        else
        {
            await WaitForTheNoticeAsync().ConfigureAwait(false);
        }

        // The page is drawn with a reading of now; the next ones come through its tab's stream. With no such tab open
        // nothing is read, so the last one can be hours old.
        if (ShowsUsage(kind) && (LastUsage() is not { } last || (_clock.GetUtcNow() - last.At).Duration() >= UsageInterval))
        {
            _ = await InPatienceAsync(ReadUsageAsync()).ConfigureAwait(false);
        }

        if (kind is PageKind.Status or PageKind.Sessions or PageKind.Storage)
        {
            StartMeasure(asked: false);
        }

        // Both at once, so that a draw waits once and not twice.
        var sessions = kind is PageKind.Changelog or PageKind.Setup or PageKind.Update ? Task.CompletedTask : RefreshSessionsAsync();

        if (kind is PageKind.Update or PageKind.Status or PageKind.Sessions)
        {
            await RefreshHoldsAsync().ConfigureAwait(false);
        }

        await sessions.ConfigureAwait(false);
    }

    /// <summary>
    /// Takes the sentence about the last change off the setup page, and the one about a refused install off
    /// the update page, when that page is loaded again. Neither says when it was, and it could stand there
    /// for weeks. A change or an install that still runs keeps its sentence.
    /// </summary>
    private void LetGoOfTheLastNote(PageKind kind)
    {
        lock (_gate)
        {
            if ((kind is PageKind.Setup && _registering is null) || (kind is PageKind.Update && !_installingNow))
            {
                _notes[kind] = null;
            }
        }
    }

    /// <summary>
    /// Waits for work that the page can do without, for no longer than
    /// <see cref="ProcessBounds.PageReadPatience"/>, and says whether it ended in time. The work goes on.
    /// </summary>
    private Task<bool> InPatienceAsync(Task work) => WithinAsync(work, ProcessBounds.PageReadPatience);

    private async Task<bool> WithinAsync(Task work, TimeSpan bound)
    {
        if (!work.IsCompleted)
        {
            using var ended = new CancellationTokenSource();

            _ = await Task.WhenAny(work, Task.Delay(bound, _clock, ended.Token)).ConfigureAwait(false);
            await ended.CancelAsync().ConfigureAwait(false);
        }

        return work.IsCompleted;
    }

    /// <summary>
    /// Writes one of the page's own records after the one before it. Nobody waits for a slow write, so
    /// without this order two writes could share one temporary file, and the older could end last.
    /// </summary>
    private Task WriteBehind(Func<Task> write)
    {
        lock (_gate)
        {
            return _written = afterAsync(_written, write);
        }

        // Yields first, so that nothing of a write runs under the lock.
        static async Task afterAsync(Task before, Func<Task> write)
        {
            await before.ConfigureAwait(ConfigureAwaitOptions.ForceYielding | ConfigureAwaitOptions.SuppressThrowing);
            await write().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Reads what holds the update and keeps it, unless a read that began later is kept already. The order
    /// in which they end will not do: the watch compares with what it saw last itself, so an older read
    /// that ended late would stay on the page until the next change.
    /// </summary>
    private async Task RefreshHoldsAsync()
    {
        long began;

        lock (_gate)
        {
            began = ++_holdsReads;
        }

        var read = await ReadHoldsAsync().ConfigureAwait(false);

        lock (_gate)
        {
            if (began > _holdsKept)
            {
                _holdsKept = began;
                _holds = read;
            }
        }
    }

    private UpdateHoldSnapshot? LastHolds()
    {
        lock (_gate)
        {
            return _holds;
        }
    }

    private Occasion OccasionFor(int tab)
    {
        lock (_gate)
        {
            return _occasionTab is { } first && ReferenceEquals(first.Listener, _current) && first.Tab == tab
                ? _firstOccasion
                : Occasion.Ordinary;
        }
    }

    /// <summary>
    /// What a tab shows now: its main part, and the words of the bar above it. The bar is sent too, because
    /// its <c>Running since</c> gets a date after midnight.
    /// </summary>
    private PageEvent StateFor(TabStream stream)
    {
        var now = _clock.GetUtcNow();

        return new(PageEvents.State, Json(writer =>
        {
            writer.WriteString("html", PageContent.Fragment(View(stream.Page, stream.Subject), stream.Page, stream.Tab, OccasionFor(stream.Tab), now));
            writer.WriteString("running", PageContent.RunningWords(_facts, now));
        }));
    }

    /// <summary>
    /// Sends every tab a state drawn now, or only the tabs that <paramref name="only"/> picks. One push
    /// draws and sends at a time (<see cref="_pushing"/>). Two at once could send their states the wrong
    /// way round, and the tab would show the older one until the next change.
    /// </summary>
    private void Push(Func<TabStream, bool>? only = null) => _ = DrawAndSendInTurnAsync(only);

    private async Task DrawAndSendInTurnAsync(Func<TabStream, bool>? only)
    {
        try
        {
            await _pushing.WaitAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // The page is gone, and its tabs with it.
            return;
        }

        try
        {
            Tabs?.Broadcast(stream => only is null || only(stream) ? StateFor(stream) : null);
        }
        finally
        {
            ReleasePushing();
        }
    }

    private void ReleasePushing()
    {
        try
        {
            _ = _pushing.Release();
        }
        catch (ObjectDisposedException)
        {
            // Disposed with the page while this push drew; nothing waits for it now.
        }
    }

    /// <summary>One tab's stream: a WebSocket that carries what the page shows, for as long as the tab is open.</summary>
    /// <remarks>
    /// <para>
    /// It is a WebSocket and not an event stream over HTTP, because a browser opens only six connections to
    /// one address over all its tabs, and six open tabs would leave none for a button. WebSockets are
    /// counted apart: 255 to one address in Chromium and 200 in all in Firefox. The files of both browsers
    /// that say so are in <c>internals/kb/numbers.md</c>.
    /// </para>
    /// <para>
    /// A request without the upgrade is answered with 426. The page's script asks that way before it opens
    /// its stream again, because a WebSocket that fails does not say whether BrowserAI is gone or no longer
    /// knows the tab, which is the gate's 404.
    /// </para>
    /// </remarks>
    private async Task StreamAsync(HttpContext context, string query)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status426UpgradeRequired;
            context.Response.Headers.Upgrade = "websocket";
            return;
        }

        var tabs = Tabs;
        var page = PageNames.Parse(PageGate.QueryValue(query, "page"));

        if (tabs?.Connect(TabOf(query), page, SubjectOf(page, query)) is not { } stream)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (ShowsUsage(page))
        {
            _usageWatch.TabArrived();
        }

        try
        {
            await WaitForTheNoticeAsync().ConfigureAwait(false);

            using var socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);

            // A tab that reconnects after a restart of the background had no draw before its stream, so what
            // holds the update is read here as well.
            if (page is PageKind.Update or PageKind.Status or PageKind.Sessions)
            {
                await RefreshHoldsAsync().ConfigureAwait(false);
            }

            await SendFirstStateAsync(stream).ConfigureAwait(false);
            await SendUntilItGoesAsync(socket, stream, context.RequestAborted).ConfigureAwait(false);

            if (stream.FellBehind.IsCompleted)
            {
                // The tab reads nothing, so what was written to it would keep the connection open.
                context.Abort();
            }
        }
        finally
        {
            // Before the tab is let go, so that no reading comes for a tab that counts as gone.
            if (ShowsUsage(page))
            {
                _usageWatch.TabLeft();
            }

            tabs.Disconnect(stream);
        }
    }

    /// <summary>
    /// Sends a tab its events until the tab goes, falls behind or has had the last one, and then closes. A tab
    /// that went is no failure.
    /// </summary>
    private static async Task SendUntilItGoesAsync(WebSocket socket, TabStream stream, CancellationToken aborted)
    {
        using var gone = CancellationTokenSource.CreateLinkedTokenSource(aborted);

        var going = CancelWhenItGoesAsync(socket, stream, gone.CancelAsync, gone.Token);

        try
        {
            await foreach (var @event in stream.Events.ReadAllAsync(gone.Token).ConfigureAwait(false))
            {
                await socket.SendAsync(Encoding.UTF8.GetBytes($"{{\"event\":\"{@event.Name}\",\"data\":{@event.Data}}}"), WebSocketMessageType.Text, endOfMessage: true, gone.Token).ConfigureAwait(false);
            }

            // Waits for the tab's own goodbye: ending the read early resets the connection, and the last
            // thing the tab was told is lost with it. A tab that never answers holds BrowserAI's end up no
            // longer than ProcessBounds.PageListenerStopBound.
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, gone.Token).ConfigureAwait(false);
            await going.ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is OperationCanceledException or WebSocketException)
        {
            // The tab went, which is how nearly every stream ends.
        }
        finally
        {
            await gone.CancelAsync().ConfigureAwait(false);
            await going.ConfigureAwait(false);
        }
    }

    /// <summary>Calls <paramref name="gone"/> once the tab has gone or has fallen behind, also in the middle of a send. It never faults.</summary>
    /// <remarks>
    /// Kestrel does not notice a tab that takes nothing in. It cuts a connection that goes slower than its
    /// lowest rate, but every write adds to the time it allows, and time that was not needed stays: a tab
    /// that worked for a day would have days. Kestrel's stop ends no read of a WebSocket, so what a tab is
    /// told last still goes out. Both are in the source of ASP.NET Core 11.0.1.
    /// </remarks>
    private static async Task CancelWhenItGoesAsync(WebSocket socket, TabStream stream, Func<Task> gone, CancellationToken ended)
    {
        var reading = ReadUntilItGoesAsync(socket, ended);

        _ = await Task.WhenAny(reading, stream.FellBehind).ConfigureAwait(false);
        await gone().ConfigureAwait(false);
        await reading.ConfigureAwait(false);
    }

    /// <summary>Reads what a tab sends, and drops it, until the tab closes its end or is gone. It never faults.</summary>
    private static async Task ReadUntilItGoesAsync(WebSocket socket, CancellationToken ended)
    {
        var dropped = new byte[128];

        try
        {
            while ((await socket.ReceiveAsync(dropped.AsMemory(), ended).ConfigureAwait(false)).MessageType is not WebSocketMessageType.Close)
            {
            }
        }
        catch (Exception failure) when (failure is OperationCanceledException or WebSocketException)
        {
            // Gone without a word, or this stream has ended already.
        }
    }

    /// <summary>
    /// Sends a stream its first state, in turn with every push. Out of turn, a push could send a newer state
    /// first, and the tab would show the older one until the next change.
    /// </summary>
    private async Task SendFirstStateAsync(TabStream stream)
    {
        try
        {
            await _pushing.WaitAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // The page is gone, and its tabs with it.
            return;
        }

        try
        {
            if (!stream.Superseded)
            {
                stream.Send(StateFor(stream));
            }
        }
        finally
        {
            ReleasePushing();
        }
    }

    private async Task<bool> ActAsync(HttpContext context)
    {
        string? action;
        JsonElement request;

        try
        {
            var body = new byte[(int)(context.Request.ContentLength ?? 0)];

            await context.Request.Body.ReadExactlyAsync(body, context.RequestAborted).ConfigureAwait(false);

            using var document = JsonDocument.Parse(body);

            request = document.RootElement.Clone();
            action = request.ValueKind is JsonValueKind.Object && request.TryGetProperty("action", out var named) && named.ValueKind is JsonValueKind.String
                ? named.GetString()
                : null;
        }
        catch (JsonException)
        {
            return false;
        }

        PageServiceLog.Action(_logger, action ?? "(none)");

        switch (action)
        {
            case "open-folder":
                return await OpenOwnFolderAsync(context, FolderOf(String(request, "folder"))).ConfigureAwait(false);

            case "open-session":
                return await OpenFolderAsync(context, SessionFolderOf(String(request, "session"))).ConfigureAwait(false);
        }

        var taken = action switch
        {
            "install-now" => StartInstallNow(String(request, "version")),
            "refresh-sessions" => Run(RefreshSessionsAsync()),
            "measure-sessions" => MeasureAsked(),
            "dismiss-notice" => Run(MarkNoticeSeenAsync()),
            "read-registration" => StartRegistrationRead(),
            "register" => StartRegistration(String(request, "client")),
            "set-up-in" => StartSettingChange(String(request, "client"), String(request, "on")),
            "tools-without-asking" => StartSettingChange(null, String(request, "on")),
            "reset-settings" => StartSettingsReset(),
            _ => false,
        };

        if (!taken)
        {
            return false;
        }

        context.Response.StatusCode = StatusCodes.Status204NoContent;
        return true;
    }

    /// <summary>Reads what holds the update, or <see langword="null"/> where the read failed.</summary>
    /// <remarks>
    /// The conversations are named only while an update waits, because a name is read from the app's own
    /// records, and without an update the page shows no holder. The names are waited for no longer than
    /// <see cref="ProcessBounds.PageReadPatience"/>; until they are in, the page uses the names of the read before,
    /// or BrowserAI's own words, and no second read starts beside a late one.
    /// </remarks>
    private async Task<UpdateHoldSnapshot?> ReadHoldsAsync()
    {
        try
        {
            var unnamed = Holds.ReadCountdown();

            if (unnamed.State is UpdateHoldState.None)
            {
                return unnamed;
            }

            if (Volatile.Read(ref _lateHolds) is { IsCompleted: false })
            {
                return WithTheLastNames(unnamed);
            }

            var named = readNamesAsync();

            if (await InPatienceAsync(named).ConfigureAwait(false))
            {
                return await named.ConfigureAwait(false);
            }

            Volatile.Write(ref _lateHolds, named);
            return WithTheLastNames(unnamed);
        }
#pragma warning disable CA1031 // A read that failed is a page that says so, never a background that stops.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            PageServiceLog.HoldsUnread(_logger, failure);
            return null;
        }

        async Task<UpdateHoldSnapshot> readNamesAsync()
        {
            var read = await Holds.ReadAsync().ConfigureAwait(false);

            Volatile.Write(ref _namedRelays, read.Relays);
            return read;
        }
    }

    /// <summary>
    /// What holds the update now, with what the last read of the names said of each relay that is still connected.
    /// </summary>
    private UpdateHoldSnapshot WithTheLastNames(UpdateHoldSnapshot unnamed)
    {
        var last = Volatile.Read(ref _namedRelays);

        return unnamed with
        {
            Relays =
            [
                .. unnamed.Relays.Select(relay => last.FirstOrDefault(named => named.Id is not null && string.Equals(named.Id, relay.Id, StringComparison.Ordinal)) is { } named
                    ? relay with { Conversation = named.Conversation, Label = named.Label, Window = named.Window }
                    : relay),
            ],
        };
    }

    /// <summary>Where the updates come from and when BrowserAI last checked, or nothing reported where the read failed.</summary>
    private UpdateWatch ReadWatch()
    {
        try
        {
            return Holds.Watch();
        }
#pragma warning disable CA1031 // A read that failed is a page that says nothing of it, never a background that stops.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            PageServiceLog.WatchUnread(_logger, failure);
            return UpdateWatch.Unreported;
        }
    }

    private async Task<SessionsSnapshot?> PeekSessionsAsync()
    {
        try
        {
            return await _sessions.PeekAsync().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A read that failed changes nothing the watch sends; the next second reads again.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            PageServiceLog.SessionsUnpeeked(_logger, failure);
            return null;
        }
    }

    /// <summary>
    /// One second of the watch: a new state for every tab when what it shows has changed, and a new
    /// measurement when other sessions are held. The sessions are compared without their conversations'
    /// names, so that a second does not read any app's records for them. The names are read again every
    /// <see cref="ProcessBounds.PageNamesInterval"/>, because nothing tells BrowserAI of a new one. It never
    /// faults.
    /// </summary>
    private async Task WatchAsync()
    {
        if (Interlocked.Exchange(ref _watching, 1) is not 0)
        {
            return;
        }

        try
        {
            await WatchOnceAsync().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A timer's second: a failure is a line in the log, and the next second looks again.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            PageServiceLog.HoldsUnread(_logger, failure);
        }
        finally
        {
            Volatile.Write(ref _watching, 0);
        }
    }

    private async Task WatchOnceAsync()
    {
        // With no tab open there is nobody to tell, so nothing is read.
        if (Tabs is not { Connected: > 0 })
        {
            return;
        }

        _ = Zone();
        await RefreshHoldsAsync().ConfigureAwait(false);

        var holds = UpdatePageContent.Signature(LastHolds(), _clock.GetUtcNow());
        var aging = AgingWords(_clock.GetUtcNow());
        var peeked = await PeekSessionsAsync().ConfigureAwait(false);
        var sessions = peeked is null ? null : ConversationsContent.Signature(peeked, _clock.GetUtcNow());
        var held = peeked is null ? null : ConversationsContent.HeldFolders(peeked);
        bool holdsChanged;
        bool wordsChanged;
        bool sessionsChanged;
        bool namesDue;
        bool heldChanged;

        lock (_gate)
        {
            holdsChanged = !string.Equals(holds, _holdsSignature, StringComparison.Ordinal);
            _holdsSignature = holds;
            wordsChanged = !string.Equals(aging, _agingWords, StringComparison.Ordinal);
            _agingWords = aging;
            sessionsChanged = sessions is not null && !string.Equals(sessions, _sessionsSignature, StringComparison.Ordinal);
            _sessionsSignature = sessions ?? _sessionsSignature;
            namesDue = _clock.GetElapsedTime(_namesReadAt) >= ProcessBounds.PageNamesInterval;
            heldChanged = held is not null && !string.Equals(held, _heldFolders, StringComparison.Ordinal);
            _heldFolders = held ?? _heldFolders;
        }

        if (heldChanged)
        {
            StartMeasure(asked: false);
        }

        ShowTheLatestMeasurement();

        if (sessionsChanged || namesDue)
        {
            // The read pushes when it is in, and whatever else changed goes along.
            _ = RefreshSessionsAsync();
        }
        else if (holdsChanged || wordsChanged)
        {
            Push();
        }
    }

    /// <summary>
    /// The words for a moment that change while nothing else does: when BrowserAI last checked for an update,
    /// and since when it runs, which gets a date after midnight. They also change with the PC's time zone.
    /// </summary>
    private string AgingWords(DateTimeOffset now) =>
        (ReadWatch().LastCheck is { } at ? PageWords.When(at, now) : string.Empty) + "|" + PageContent.RunningWords(_facts, now);

    /// <summary>Measures every session folder on the thread pool. A request during a measurement starts one more after it.</summary>
    /// <param name="asked">Whether the person asked, which the storage page says while it runs. Any other measurement sends a new state only when it found something new.</param>
    private void StartMeasure(bool asked)
    {
        lock (_gate)
        {
            _measuring |= asked;

            if (_measureRunning)
            {
                _measureAgain = true;
                return;
            }

            _measureRunning = true;
        }

        if (asked)
        {
            Push();
        }

        _ = Task.Run(RunMeasurementsAsync, CancellationToken.None);
    }

    /// <summary>The storage page's <i>Measure again</i>.</summary>
    private bool MeasureAsked()
    {
        StartMeasure(asked: true);
        return true;
    }

    /// <summary>Measures, and once more when that was asked for meanwhile. It never faults.</summary>
    private async Task RunMeasurementsAsync()
    {
        while (true)
        {
            FolderMeasure? measured;
            PageNote? note = null;

            try
            {
                measured = await Folders.MeasureAsync().ConfigureAwait(false);
            }
#pragma warning disable CA1031 // A measurement that failed leaves the last one standing and is logged; the background keeps running.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                PageServiceLog.FoldersUnmeasured(_logger, failure);
                measured = null;
                note = new PageNote("BrowserAI could not measure the session folders.", failure.Message);
            }

            bool changed;
            bool again;

            lock (_gate)
            {
                changed = _measuring || note != _notes[PageKind.Storage] || (measured is not null && !SameFolders(_folders, measured));
                _folders = measured ?? _folders;
                _notes[PageKind.Storage] = note;
                again = _measureAgain;
                _measureAgain = false;
                _measureRunning = again;
                _measuring &= again;
            }

            if (changed || measured is not null)
            {
                PushMeasurement(changed);
            }

            if (!again)
            {
                return;
            }
        }
    }

    /// <summary>Shows a measurement that the page did not ask for, so that it says no other sizes than an agent is told.</summary>
    private void ShowTheLatestMeasurement()
    {
        if (Folders.Latest is not { } latest)
        {
            return;
        }

        bool changed;

        lock (_gate)
        {
            if (ReferenceEquals(_folders, latest))
            {
                return;
            }

            changed = _notes[PageKind.Storage] is not null || !SameFolders(_folders, latest);
            _folders = latest;
            _notes[PageKind.Storage] = null;
        }

        PushMeasurement(changed);
    }

    /// <summary>Sends every tab a new measurement, or only the storage page, which says when it was, where the sizes are the same.</summary>
    private void PushMeasurement(bool changed) => Push(changed ? null : static stream => stream.Page is PageKind.Storage);

    private static bool SameFolders(FolderMeasure? before, FolderMeasure after) =>
        before is not null
        && before.Folders.Count == after.Folders.Count
        && before.Folders.Zip(after.Folders).All(static pair => pair.First == pair.Second);

    /// <summary>How often the figures are read while a tab shows them.</summary>
    internal static TimeSpan UsageInterval { get; } = ProcessBounds.PageUsageInterval;

    /// <summary>How far back the CPU and memory charts reach.</summary>
    internal static TimeSpan UsageWindow { get; } = ProcessBounds.PageUsageWindow;

    /// <summary>
    /// Reads the after-update notice's record, and after an update records the new version as one whose notice
    /// waits to be seen. The background calls it as it starts, so that this is written also when no page is
    /// opened before the next start. It waits no longer than <see cref="ProcessBounds.PageReadPatience"/>, because
    /// the background answers nobody before this returns.
    /// </summary>
    public Task PrepareAsync() => InPatienceAsync(EnsureNoticeAsync());

    /// <summary>Whether a page shows the CPU and memory figures.</summary>
    private static bool ShowsUsage(PageKind kind) => kind is PageKind.Status or PageKind.Sessions;

    private PageUsage? LastUsage()
    {
        lock (_gate)
        {
            return _usage;
        }
    }

    /// <summary>
    /// One reading of what BrowserAI's processes use now, sent to every tab that shows it. A reading that is
    /// still running when the next is due is not overtaken. After one that fails, the figures stay as they
    /// were. It never faults.
    /// </summary>
    private async Task ReadUsageAsync()
    {
        if (Interlocked.Exchange(ref _reading, 1) is not 0)
        {
            return;
        }

        try
        {
            PageEvent figures;

            try
            {
                var reading = await Usage.ReadAsync().ConfigureAwait(false);
                PageUsage usage;

                lock (_gate)
                {
                    usage = _usage = PageUsage.Next(_usage, reading, _clock.GetUtcNow(), UsageWindow);
                }

                figures = new PageEvent(PageEvents.Usage, UsageContent.EventData(usage, UsageWindow));
            }
            catch (ObjectDisposedException)
            {
                // The background is going, and its reader with it.
                return;
            }
#pragma warning disable CA1031 // A reading that failed is a line in the log, and the figures stay at the last one.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                PageServiceLog.UsageUnread(_logger, failure);
                return;
            }

            Tabs?.Broadcast(stream => ShowsUsage(stream.Page) ? figures : null);
        }
        finally
        {
            Volatile.Write(ref _reading, 0);
        }
    }

    /// <summary>
    /// Waits for the notice's record, for no longer than <see cref="ProcessBounds.PageReadPatience"/>. A page that
    /// is drawn without it gets the notice in a new state once the record is read.
    /// </summary>
    private async Task WaitForTheNoticeAsync()
    {
        var loading = EnsureNoticeAsync();

        if (!await InPatienceAsync(loading).ConfigureAwait(false))
        {
            _ = pushAfterAsync(loading);
        }

        async Task pushAfterAsync(Task loaded)
        {
            await loaded.ConfigureAwait(false);
            Push();
        }
    }

    /// <summary>Reads the notice's record once; every caller awaits the same read.</summary>
    private Task EnsureNoticeAsync()
    {
        var mine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        if (Interlocked.CompareExchange(ref _noticeLoaded, mine, null) is { } loading)
        {
            return loading.Task;
        }

        _ = LoadNoticeAsync(mine);
        return mine.Task;
    }

    private async Task LoadNoticeAsync(TaskCompletionSource loaded)
    {
        // Opening a file holds the thread that asks, and the caller waits for this read only so long.
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);

        try
        {
            var record = await UpdateNoticeFile.ReadAsync(_facts.DataRoot).ConfigureAwait(false);

            // The start after an update. When the record already names this version, its notice was shown.
            if (_firstOccasion is Occasion.AfterUpdate && !string.Equals(record?.Version, _facts.Version, StringComparison.Ordinal))
            {
                record = new UpdateNotice(_facts.Version, Seen: false);

                lock (_gate)
                {
                    _notice = record;
                }

                await WriteNoticeAsync(record).ConfigureAwait(false);
            }

            lock (_gate)
            {
                _notice = record;
            }
        }
        finally
        {
            _ = loaded.TrySetResult();
        }
    }

    /// <summary>The person has seen what is new: the notice goes from every tab, and the record says so. It never faults.</summary>
    private async Task MarkNoticeSeenAsync()
    {
        await EnsureNoticeAsync().ConfigureAwait(false);

        UpdateNotice seen;

        lock (_gate)
        {
            if (_notice is not { Seen: false } waiting)
            {
                return;
            }

            _notice = seen = waiting with { Seen = true };
        }

        Push();

        // The changelog page waits for this.
        _ = await InPatienceAsync(WriteBehind(() => WriteNoticeAsync(seen))).ConfigureAwait(false);
    }

    private async Task WriteNoticeAsync(UpdateNotice notice)
    {
        try
        {
            await UpdateNoticeFile.WriteAsync(_facts.DataRoot, notice).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            PageServiceLog.NoticeUnwritten(_logger, failure);
        }
    }

    /// <summary>The update page's install button, for the version that the page showed.</summary>
    private bool StartInstallNow(string? version)
    {
        if (version is not { Length: > 0 })
        {
            return false;
        }

        lock (_gate)
        {
            if (_installingNow)
            {
                return true;
            }

            _installingNow = true;

            _notes[PageKind.Update] = new PageNote($"Installing BrowserAI {version}: first a look whether another program is in its way, then every browser closes and every conversation is disconnected.");
        }

        Push();
        _ = Task.Run(() => InstallNowAsync(Holds, version), CancellationToken.None);
        return true;
    }

    private async Task InstallNowAsync(IUpdateHolds holds, string version)
    {
        PageNote? refused;

        try
        {
            // Closing every session takes at most a minute for each, and the hand-over comes after that.
            using var bounded = new CancellationTokenSource(UpdateBudgets.CrashTripwire, _clock);

            refused = await holds.InstallNowAsync(version, bounded.Token).ConfigureAwait(false) is { } why
                ? new PageNote(why)
                : null;
        }
#pragma warning disable CA1031 // An install that threw is a sentence on the page; the background keeps running.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            refused = new PageNote($"BrowserAI {version} was not installed.", failure.Message);
        }

        // Nothing is said about an install that started: the background's own stop tells every tab that,
        // and how to get the page back.
        lock (_gate)
        {
            _installingNow = false;
            _notes[PageKind.Update] = refused;
        }

        Push();
    }

    private static string? String(JsonElement request, string name) =>
        request.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String ? value.GetString() : null;

    private static bool Run(Task work)
    {
        _ = work;
        return true;
    }

    /// <summary>Opens one of BrowserAI's own folders for a button on the page, and makes it first when it is not there.</summary>
    private async Task<bool> OpenOwnFolderAsync(HttpContext context, string? directory)
    {
        if (directory is { Length: > 0 })
        {
            await MakeSureOfAsync(directory).ConfigureAwait(false);
        }

        return await OpenFolderAsync(context, directory).ConfigureAwait(false);
    }

    /// <summary>
    /// Opens a folder for a button on the page, and answers with a sentence when it did not open, because the
    /// person who clicked sees nothing else. <see langword="null"/> is a name that the page never gave, and is
    /// refused.
    /// </summary>
    private async Task<bool> OpenFolderAsync(HttpContext context, string? directory)
    {
        if (directory is not { Length: > 0 })
        {
            return false;
        }

        if (await _host.OpenFolderAsync(directory).ConfigureAwait(false))
        {
            context.Response.StatusCode = StatusCodes.Status204NoContent;
        }
        else
        {
            await WriteAsync(context, "text/plain; charset=utf-8", $"Windows did not open the folder {directory}. Check whether it is still there.").ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>
    /// Makes a folder of BrowserAI's that is not there. One that is there is not handed to the file-system
    /// thread, which can be busy for longer than the ten seconds after which a folder link gives up.
    /// </summary>
    private static async Task MakeSureOfAsync(string directory)
    {
        if (!Directory.Exists(directory))
        {
            _ = await FileSystemThread.CreateDirectoryAsync(directory).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The folder of a session by the page's name for it, or <see langword="null"/>. A session that is not open
    /// now is found through the last measurement.
    /// </summary>
    private string? SessionFolderOf(string? id)
    {
        lock (_gate)
        {
            return id is null ? null : _snapshot.SessionById(id)?.Directory ?? _folders?.ById(id)?.Directory;
        }
    }

    /// <summary>
    /// Answers a folder link: whether it carries the token of the listener that is up now, and which folder it
    /// opens. A path is never taken from a link, so a link that another page drew opens nothing without the
    /// token, and only BrowserAI's own folders with it.
    /// </summary>
    public async Task<LinkAnswer> LinkAsync(LinkAsk ask)
    {
        ArgumentNullException.ThrowIfNull(ask);

        PageGate? gate;

        lock (_gate)
        {
            gate = _current?.Listener.Gate;
        }

        if (gate is null || !gate.IsToken(ask.Token))
        {
            return new LinkAnswer.Refused(
                "This link does not carry the key of the page BrowserAI serves now, so it opens nothing: it comes from a tab of a BrowserAI that has stopped since, or from another page.");
        }

        if (ask.Verb is LinkVerb.OpenFolder)
        {
            if (FolderOf(ask.Folder) is not { Length: > 0 } directory)
            {
                return new LinkAnswer.Refused("This link names no folder of BrowserAI's, so it opens nothing.");
            }

            await MakeSureOfAsync(directory).ConfigureAwait(false);
            return new LinkAnswer.Open(directory);
        }

        return SessionFolderOf(ask.Session) is { } folder
            ? new LinkAnswer.Open(folder)
            : new LinkAnswer.Refused("This link names no session BrowserAI knows of now, so it opens nothing.");
    }

    private string? FolderOf(string? folder) => folder switch
    {
        "install" => _facts.InstallRoot,
        "data" => _facts.DataRoot,
        "logs" => _facts.LogDirectory,
        _ => null,
    };

    /// <summary>
    /// Reads every app's entry again: now, or after the read that runs. That read can have passed an app before
    /// the change this request follows, so its answer will not do.
    /// </summary>
    /// <param name="joins">Whether the read that runs will do. It does for a page that is only opened, because nothing changed.</param>
    private bool StartRegistrationRead(bool joins = false)
    {
        lock (_gate)
        {
            if (_readingRegistration)
            {
                _readRegistrationAgain |= !joins;
                return true;
            }

            _readingRegistration = true;
        }

        _ = Task.Run(ReadRegistrationAsync, CancellationToken.None);
        return true;
    }

    /// <summary>
    /// Reads the apps' entries until a read ends during which no other was asked for. Such an earlier read is
    /// not shown: it can hold the state from before a change, and would turn a switch on the page back.
    /// </summary>
    private async Task ReadRegistrationAsync()
    {
        while (true)
        {
            var read = await ReadRegistrationOnceAsync().ConfigureAwait(false);
            bool again;

            lock (_gate)
            {
                again = _readRegistrationAgain;
                _readRegistrationAgain = false;
                _readingRegistration = again;
                _registration = again ? _registration : read;
            }

            if (!again)
            {
                Push();
                return;
            }
        }
    }

    private async Task<RegistrationSnapshot> ReadRegistrationOnceAsync()
    {
        RegistrationSettingsReading? settings = null;

        try
        {
            // The settings first: a file, read without starting anything, and never a throw.
            settings = await _registrar.ReadSettingsAsync(CancellationToken.None).ConfigureAwait(false);

            var state = await _registrar.ReadAsync(CancellationToken.None).ConfigureAwait(false);

            return new RegistrationSnapshot(_clock.GetUtcNow(), state, null, settings);
        }
#pragma warning disable CA1031 // A read that failed is a sentence on the page, never a background that stops.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            return new RegistrationSnapshot(_clock.GetUtcNow(), null, failure.Message, settings);
        }
    }

    /// <summary>
    /// Sets one app up again, when the page offered that in the state it last read; anything else is refused
    /// like an unknown action. One set-up runs at a time (<see cref="TakesTurn"/>), and the page offers no button
    /// meanwhile.
    /// </summary>
    private bool StartRegistration(string? key)
    {
        AiApp who;

        lock (_gate)
        {
            if (_registration?.State is not { } read
                || read.Clients.FirstOrDefault(each => string.Equals(each.Client.Key, key, StringComparison.Ordinal)) is not { MayRegister: true } found
                || _registration.Settings?.Settings?.IsSetUpIn(found.Client.Key) is not true)
            {
                return false;
            }

            who = found.Client;

            if (!TakesTurn($"Setting up BrowserAI in {who.DisplayName}.", out var sameRuns))
            {
                return sameRuns;
            }
        }

        Push();
        _ = Task.Run(() => RegisterAsync(who), CancellationToken.None);
        return true;
    }

    /// <summary>
    /// Whether a set-up or a change of the settings may start now: one runs at a time. A second click for the one
    /// that runs counts as taken. Any other request does not, and its tab says so, because nothing remembers it: a
    /// second tab can still show its buttons for a moment. Called under the lock.
    /// </summary>
    /// <param name="doing">What the page says while it runs.</param>
    /// <param name="sameRuns">Whether the one that runs is this one.</param>
    private bool TakesTurn(string doing, out bool sameRuns)
    {
        sameRuns = string.Equals(_registering, doing, StringComparison.Ordinal);

        if (_registering is not null)
        {
            return false;
        }

        _registering = doing;
        return true;
    }

    /// <summary>
    /// Changes one of BrowserAI's settings: an app's switch, or with no key the one switch for using every tool
    /// without asking. It is refused like an unknown action while the settings cannot be read, for an app the
    /// page did not show, and for a state that is neither <c>true</c> nor <c>false</c>.
    /// </summary>
    private bool StartSettingChange(string? key, string? on)
    {
        if (!bool.TryParse(on, out var turnedOn))
        {
            return false;
        }

        AiApp? who = null;

        lock (_gate)
        {
            if (_registration is not { State: { } read, Settings.Settings: not null })
            {
                return false;
            }

            if (key is not null)
            {
                if (read.Clients.FirstOrDefault(each => string.Equals(each.Client.Key, key, StringComparison.Ordinal)) is not { } found)
                {
                    return false;
                }

                who = found.Client;
            }

            var doing = who is null
                ? "Changing whether apps may use BrowserAI's tools without asking."
                : turnedOn ? $"Setting up BrowserAI in {who.DisplayName}." : $"Removing BrowserAI from {who.DisplayName}.";

            if (!TakesTurn(doing, out var sameRuns))
            {
                return sameRuns;
            }
        }

        Push();
        _ = Task.Run(() => ChangeSettingAsync(who, turnedOn), CancellationToken.None);
        return true;
    }

    private async Task ChangeSettingAsync(AiApp? who, bool on)
    {
        PageNote note;

        try
        {
            var outcome = who is null
                ? await _registrar.ChangeSettingsAsync(settings => settings with { ToolsWithoutAsking = on ? ToolsWithoutAsking.On : ToolsWithoutAsking.Off }, CancellationToken.None).ConfigureAwait(false)
                : await _registrar.ChangeSettingsAsync(settings => settings.With(who.Key, on), CancellationToken.None).ConfigureAwait(false);

            note = who is null ? RegistrationNotes.ForApproval(outcome, on) : RegistrationNotes.ForSwitch(outcome, who, on);
        }
#pragma warning disable CA1031 // A change that threw is a sentence on the page; the background keeps running.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            note = new PageNote("BrowserAI could not change its settings.", failure.Message);
        }

        await SettingsChangedAsync(note).ConfigureAwait(false);
    }

    /// <summary>
    /// Resets settings that cannot be read, when the page offered it. The page's last read decides whether it was
    /// offered, and the file itself whether anything is moved: one that can be read again is left alone.
    /// </summary>
    private bool StartSettingsReset()
    {
        lock (_gate)
        {
            if (_registration is not { State: not null, Settings: { Settings: null, Unreadable: not null } })
            {
                return false;
            }

            if (!TakesTurn("Resetting BrowserAI's settings to the defaults.", out var sameRuns))
            {
                return sameRuns;
            }
        }

        Push();
        _ = Task.Run(ResetSettingsAsync, CancellationToken.None);
        return true;
    }

    private async Task ResetSettingsAsync()
    {
        PageNote note;

        try
        {
            note = RegistrationNotes.ForReset(await _registrar.ResetSettingsAsync(CancellationToken.None).ConfigureAwait(false));
        }
#pragma warning disable CA1031 // A reset that threw is a sentence on the page; the background keeps running.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            note = new PageNote("BrowserAI could not reset its settings.", failure.Message);
        }

        await SettingsChangedAsync(note).ConfigureAwait(false);
    }

    /// <summary>Shows what a change of the settings came to, with the settings as they are now, and reads the apps again.</summary>
    private async Task SettingsChangedAsync(PageNote note)
    {
        // The settings are read again here, so that the sentence and the switch it speaks of reach the page
        // in one state. The apps' entries follow in the read below.
        var settings = await _registrar.ReadSettingsAsync(CancellationToken.None).ConfigureAwait(false);

        lock (_gate)
        {
            _registering = null;
            _notes[PageKind.Setup] = note;

            if (_registration is { } shown)
            {
                _registration = shown with { Settings = settings };
            }
        }

        Push();
        _ = StartRegistrationRead();
    }

    /// <summary>
    /// A pass over the apps ended: the entries are read again when it changed one, also when the first read is still
    /// running, because that read can have passed the app before the change.
    /// </summary>
    private void OnFollowed()
    {
        if (Volatile.Read(ref _disposed) is not 0)
        {
            return;
        }

        bool read;

        lock (_gate)
        {
            read = (_registration is not null || _readingRegistration) && _registrar.LastFollow is { Wrote: true };
        }

        if (read)
        {
            _ = StartRegistrationRead();
        }
        else
        {
            Push();
        }
    }

    private async Task RegisterAsync(AiApp who)
    {
        PageNote note;
        AppSaid? said = null;

        try
        {
            var pass = await _registrar.RegisterAsync(who, CancellationToken.None).ConfigureAwait(false);

            note = RegistrationNotes.For(pass, who);
            said = pass.Clients.FirstOrDefault(client => string.Equals(client.Key, who.Key, StringComparison.Ordinal)) is { } client
                ? new AppSaid(_clock.GetUtcNow(), RegistrationIntent.Settings, client.Report)
                : null;
        }
#pragma warning disable CA1031 // A registration that threw is a sentence on the page; the background keeps running.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            note = new PageNote($"BrowserAI could not finish that request for {who.DisplayName}.", failure.Message);
        }

        lock (_gate)
        {
            _registering = null;

            if (said is not null)
            {
                _setUps = _setUps.SetItem(who.Key, said);
            }

            _notes[PageKind.Setup] = note;
        }

        Push();
        _ = StartRegistrationRead();
    }

    /// <summary>What the listener of this data root last remembered, or nothing where that cannot be read in time.</summary>
    /// <remarks>
    /// The read runs on the thread pool, because opening a file holds the thread that asks. It is waited for no
    /// longer than <see cref="ProcessBounds.PageRecallPatience"/>: a start left unanswered for
    /// <see cref="ProcessBounds.PersonStartHungBound"/> ends the background with every browser. A listener that
    /// starts without the record writes a new one, so what a late read brings is of no use.
    /// </remarks>
    private async Task<PageListenerRecall> RecallAsync()
    {
        try
        {
            var read = Task.Run(Memory.ReadAsync, CancellationToken.None);

            if (await WithinAsync(read, ProcessBounds.PageRecallPatience).ConfigureAwait(false))
            {
                return await read.ConfigureAwait(false);
            }

            PageServiceLog.MemorySlow(_logger, ProcessBounds.PageRecallPatience.TotalSeconds);
            return new PageListenerRecall(null, 0);
        }
#pragma warning disable CA1031 // A memory that cannot be read is a port Windows picks, never a page that does not open.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            PageServiceLog.MemoryUnread(_logger, failure);
            return new PageListenerRecall(null, 0);
        }
    }

    /// <summary>Remembers the listener's port, its name and the last tab number for the next background. It never faults.</summary>
    private async Task RememberAsync(PageGate gate, int tab)
    {
        try
        {
            await Memory.WriteAsync(gate.Port, tab, gate.Name).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A memory that cannot be written costs the next background its port, never this hand-out.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            PageServiceLog.MemoryUnwritten(_logger, failure);
        }
    }

    /// <summary>
    /// Reads the sessions with their names and sends every tab what was read. When that takes longer than
    /// <see cref="ProcessBounds.PageReadPatience"/>, the page shows what the background has in memory, with the
    /// names of the last read, until the read is in.
    /// </summary>
    private async Task RefreshSessionsAsync()
    {
        if (await InPatienceAsync(ReadSessionsInTurnAsync()).ConfigureAwait(false)
            || await PeekSessionsAsync().ConfigureAwait(false) is not { } peeked)
        {
            return;
        }

        lock (_gate)
        {
            Show(peeked with { Servers = [.. peeked.Servers.Select(server => server with { Conversation = nameIn(_snapshot, server) })] });
        }

        Push();

        static ConversationName? nameIn(SessionsSnapshot last, ServerEntry server) =>
            last.Servers.FirstOrDefault(other => string.Equals(other.Marker, server.Marker, StringComparison.Ordinal))?.Conversation;
    }

    /// <summary>Takes a reading of the sessions as what the page shows, and as what the watch compares with. Called under the lock.</summary>
    private void Show(SessionsSnapshot read)
    {
        _snapshot = read;
        _sessionsSignature = ConversationsContent.Signature(read, _clock.GetUtcNow());
    }

    /// <summary>
    /// Reads the sessions, or waits for the read that runs and one more after it. With one read at a time, an older
    /// read cannot end last and stay on the page, and a busy file-system thread does not collect a read a second.
    /// It never faults.
    /// </summary>
    private Task ReadSessionsInTurnAsync()
    {
        TaskCompletionSource mine;

        lock (_gate)
        {
            if (_sessionsRead is { } running)
            {
                _sessionsAgain = true;
                return running.Task;
            }

            _sessionsRead = mine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        _ = ReadSessionsAsync(mine);
        return mine.Task;
    }

    private async Task ReadSessionsAsync(TaskCompletionSource mine)
    {
        bool again;

        do
        {
            SessionsSnapshot? read = null;
            PageNote? note = null;

            lock (_gate)
            {
                _namesReadAt = _clock.GetTimestamp();
            }

            try
            {
                read = await _sessions.ReadAsync(CancellationToken.None).ConfigureAwait(false);
            }
#pragma warning disable CA1031
            catch (Exception failure)
#pragma warning restore CA1031
            {
                note = new PageNote("BrowserAI could not read its conversations and sessions.", failure.Message);
            }

            lock (_gate)
            {
                if (read is not null)
                {
                    Show(read);
                }

                // A read that worked also takes away the sentence of one that failed.
                _notes[PageKind.Sessions] = note;
                _notes[PageKind.Status] = note;

                again = _sessionsAgain;
                _sessionsAgain = false;
                _sessionsRead = again ? mine : null;
            }

            Push();
        }
        while (again);

        _ = mine.TrySetResult();
    }

    /// <summary>One listener and its tabs, started together and stopped together.</summary>
    private sealed class Served : IAsyncDisposable
    {
        private Served(PageTabs tabs, PageListener listener)
        {
            Tabs = tabs;
            Listener = listener;
        }

        public PageListener Listener { get; }

        public PageTabs Tabs { get; }

        public ITimer? HoldsWatch { get; set; }

        public static async Task<Served> StartAsync(IPageRoutes routes, TimeProvider clock, TimeSpan linger, Action wake, ILogger logger, PageListenerRecall recall)
        {
            var tabs = new PageTabs(clock, linger, wake, recall.Tab);

            try
            {
                return new Served(tabs, await PageListener.StartAsync(routes, clock, logger, recall.Port ?? 0, recall.Name).ConfigureAwait(false));
            }
            catch
            {
                tabs.Dispose();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            HoldsWatch?.Dispose();
            await Listener.DisposeAsync().ConfigureAwait(false);
            Tabs.Dispose();
        }
    }

    private static partial class PageServiceLog
    {
        [LoggerMessage(EventId = 7011, Level = LogLevel.Information, Message = "The page listener on port {Port} stopped with the background.")]
        public static partial void Stopped(ILogger logger, int port);

        [LoggerMessage(EventId = 7012, Level = LogLevel.Information, Message = "The page asked for '{Action}'.")]
        public static partial void Action(ILogger logger, string action);

        [LoggerMessage(EventId = 7014, Level = LogLevel.Warning, Message = "What holds the update could not be read for the page.")]
        public static partial void HoldsUnread(ILogger logger, Exception failure);

        [LoggerMessage(EventId = 7015, Level = LogLevel.Warning, Message = "The page's watch could not read the sessions, so it reads them again a second later.")]
        public static partial void SessionsUnpeeked(ILogger logger, Exception failure);

        [LoggerMessage(EventId = 7016, Level = LogLevel.Warning, Message = "The session folders could not be measured for the page, so it shows the last measurement.")]
        public static partial void FoldersUnmeasured(ILogger logger, Exception failure);

        [LoggerMessage(EventId = 7017, Level = LogLevel.Warning, Message = "Where the updates come from could not be read for the page, so it says nothing about them.")]
        public static partial void WatchUnread(ILogger logger, Exception failure);

        [LoggerMessage(EventId = 7018, Level = LogLevel.Warning, Message = "The page's last port could not be read, so its listener takes a port Windows picks.")]
        public static partial void MemoryUnread(ILogger logger, Exception failure);

        [LoggerMessage(EventId = 7023, Level = LogLevel.Warning, Message = "The page's last port was not read within {Seconds} seconds, so its listener takes a port Windows picks.")]
        public static partial void MemorySlow(ILogger logger, double seconds);

        [LoggerMessage(EventId = 7019, Level = LogLevel.Warning, Message = "The page's port could not be written down, so the next background may listen on another port, where a browser asks again before opening BrowserAI.")]
        public static partial void MemoryUnwritten(ILogger logger, Exception failure);

        [LoggerMessage(EventId = 7020, Level = LogLevel.Warning, Message = "What BrowserAI's processes use could not be read for the page, so it shows the last reading.")]
        public static partial void UsageUnread(ILogger logger, Exception failure);

        [LoggerMessage(EventId = 7022, Level = LogLevel.Warning, Message = "The after-update notice's record could not be written, so the next start may not know whether the notice was seen.")]
        public static partial void NoticeUnwritten(ILogger logger, Exception failure);
    }
}
