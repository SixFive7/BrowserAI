// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using BrowserAI.Protocol;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Updates;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Page;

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
/// Pipe calls, page requests and timers come in on different threads. Each part of the page guards what it shows
/// with a lock of its own, and a page is drawn from what each has at that moment. No lock is held across an await or
/// while another part is called.
/// </para>
/// </remarks>
internal sealed partial class PageService : IPageRoutes, IAsyncDisposable
{
    private readonly Lock _gate = new();

    /// <summary>Held by a hand-out while it may start a listener, so that a second one finds the first one's.</summary>
    private readonly SemaphoreSlim _starting = new(1, 1);

    /// <summary>Ended once the background is going, so that a listener that waits for its record does not hold up a stop.</summary>
    private readonly TaskCompletionSource _going = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _disposed;
    private readonly PageFacts _facts;
    private readonly IPageRegistration _registrar;
    private readonly IPageHost _host;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;

    private readonly PagePatience _patience;
    private readonly WritesInTurn _writes = new();
    private readonly ShownSessions _sessions;
    private readonly PageSetup _setup;
    private readonly PageOwnCode _ownCode;
    private readonly AfterUpdateNotice _notice;
    private readonly TraceOpenings _openings;
    private readonly ShownHolds _holds;
    private readonly InstallButton _install;
    private readonly ShownFolders _folders;
    private readonly ShownFigures _figures;

    private ServedPage? _current;
    private readonly Occasion _firstOccasion;
    private (ServedPage Listener, int Tab)? _occasionTab;
    private bool _stopping;

    /// <summary>Whether a second of the watch is running, so that a slow one is not overtaken by the next.</summary>
    private int _watching;

    /// <summary>What held the update when the watch last looked. Only the watch reads and writes this and the next two, one second at a time.</summary>
    private string? _holdsSignature;

    /// <summary>The words the watch last found for the moments a page names (<see cref="AgingWords"/>).</summary>
    private string? _agingWords;

    /// <summary>The sessions held when the watch last looked. When they change, the folders are measured again.</summary>
    private string? _heldFolders;

    /// <summary>What holds a downloaded update, and the person's install-now: the background's update core.</summary>
    internal required IUpdateHolds Holds
    {
        [MemberNotNull(nameof(_holds), nameof(_install))]
        init
        {
            _holds = new ShownHolds(value, _patience, _logger);
            _install = new InstallButton(value, _clock, () => Push());
        }
    }

    internal required IPageFolders Folders
    {
        [MemberNotNull(nameof(_folders))]
        init => _folders = new ShownFolders(value, _logger, Push);
    }

    internal required IPageUsage Usage
    {
        [MemberNotNull(nameof(_figures))]
        init => _figures = new ShownFigures(value, _clock, _logger, figures => Tabs?.Broadcast(stream => ShownFigures.AreOn(stream.Page) ? figures : null));
    }

    /// <summary>The person's switch for code of an agent's own.</summary>
    internal required OwnCodeSwitch OwnCode
    {
        [MemberNotNull(nameof(_ownCode))]
        init => _ownCode = new PageOwnCode(value, _patience, _logger, _setup.Say, () => Push());
    }

    internal required TraceViewers Traces { get; init; }

    /// <summary>How long the open tabs get to end when the page stops, or <see langword="null"/> for the listener's own time. Only a test sets it.</summary>
    internal TimeSpan? StopBound { get; init; }

    /// <summary>Opens a trace and gives its address. Only a test sets it; the product uses <see cref="TraceViewers.AddressOfAsync"/>.</summary>
    internal Func<TraceEntry, Task<string?>>? OpensTrace { get; init; }

    /// <summary>Where the listener's port, name and last tab number are kept across restarts.</summary>
    internal required IPageListenerMemory Memory { get; init; }

    /// <summary>
    /// Reads this PC's time zone, in which every time on the page is written. It is asked before each draw
    /// and once a second, because .NET keeps the zone it read first, also after the PC has moved.
    /// </summary>
    internal Func<TimeZoneInfo> Zone { get; init; } = LocalZone.Read;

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
        TimeProvider clock,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(registrar);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);

        _facts = facts;
        _firstOccasion = firstOccasion;
        _registrar = registrar;
        _host = host;
        _clock = clock;
        _logger = logger;

        _patience = new PagePatience(clock);
        _sessions = new ShownSessions(sessions, clock, _patience, logger, () => Push());
        _setup = new PageSetup(registrar, clock, () => Push());
        _notice = new AfterUpdateNotice(facts, firstOccasion is Occasion.AfterUpdate, _patience, logger, () => Push());
        _openings = new TraceOpenings(clock, _patience);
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

    internal PageGate? Gate => Listener?.Gate;

    internal PageListener? Listener
    {
        get
        {
            lock (_gate)
            {
                return _current?.Listener;
            }
        }
    }

    /// <summary>
    /// Reads the after-update notice's record, and after an update records the new version as one whose notice
    /// waits to be seen. The background calls it as it starts, so that this is written also when no page is
    /// opened before the next start. It waits no longer than <see cref="ProcessBounds.PageReadPatience"/>, because
    /// the background answers nobody before this returns.
    /// </summary>
    public Task PrepareAsync() => _patience.EndsInTimeAsync(_notice.LoadAsync());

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
            if (await ListeningAsync().ConfigureAwait(false) is not { } current)
            {
                return null;
            }

            int tab;

            lock (_gate)
            {
                if (_stopping)
                {
                    return null;
                }

                tab = current.Tabs.HandOut();
                _occasionTab ??= (current, tab);
            }

            var gate = current.Listener.Gate;

            // The next background goes on numbering from here. The wait is short, because the record is
            // moved into place on the file-system thread, which can be busy for minutes with a large
            // session folder. A start that is left without an answer opens no page, after
            // ProcessBounds.PersonStartHungBound.
            _ = await _patience.EndsInTimeAsync(_writes.Add(() => RememberAsync(gate, tab))).ConfigureAwait(false);

            var route = PageNames.RouteOf(kind);

            return string.Create(CultureInfo.InvariantCulture, $"{gate.Root}{route}?tab={tab}");
        }
        finally
        {
            _ = _starting.Release();
        }
    }

    /// <summary>
    /// The listener that is up, or one that starts now; <see langword="null"/> once the background is stopping.
    /// Called with <see cref="_starting"/> held.
    /// </summary>
    private async Task<ServedPage?> ListeningAsync()
    {
        lock (_gate)
        {
            if (_stopping || _current is not null)
            {
                return _stopping ? null : _current;
            }
        }

        if (await RecallAsync().ConfigureAwait(false) is not { } recall)
        {
            return null;
        }

#pragma warning disable CA2000 // The service keeps the listener it takes and stops it; the finally stops one it does not take.
        var started = await ServedPage.StartAsync(this, _clock, _logger, recall, StopBound).ConfigureAwait(false);
#pragma warning restore CA2000
        var taken = false;

        try
        {
            // While a listener is up, the watch looks once a second and sends every tab a new state when
            // something it shows has changed.
            started.HoldsWatch = _clock.CreateTimer(_ => _ = WatchAsync(), null, HoldsWatchPeriod, HoldsWatchPeriod);

            lock (_gate)
            {
                if (!_stopping)
                {
                    _current = started;
                    taken = true;
                }
            }

            return taken ? started : null;
        }
        finally
        {
            if (!taken)
            {
                await started.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Says one last thing to every tab, ends their streams, and hands out nothing from then on: the background is going.</summary>
    public void Tell(string sentence)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sentence);

        lock (_gate)
        {
            _stopping = true;
        }

        _ = _going.TrySetResult();

        Tabs?.CloseAll(Json(writer => writer.WriteString("sentence", sentence)));
    }

    /// <summary>A session was refused because the install is broken, or one matched again, so every tab gets a new state.</summary>
    public void InstallHealthChanged() => Push();

    /// <summary>Everything the page would show now; <paramref name="subject"/> is what its address names (<see cref="SubjectOf"/>).</summary>
    public PageView View(PageKind kind, string? subject = null)
    {
        var (sessions, sessionsNote) = _sessions.Last;
        var (folders, foldersNote, measuring) = _folders.Last;
        var (registration, registering, setUps, setupNote) = _setup.Last;

        // What this page itself says above its section.
        var note = kind switch
        {
            PageKind.Status or PageKind.Sessions => sessionsNote,
            PageKind.Update => _install.Note,
            PageKind.Setup => setupNote,
            PageKind.Storage => foldersNote,
            _ => null,
        };

        return new PageView(_facts, sessions, note, registration, registering, kind is PageKind.Update or PageKind.Status or PageKind.Sessions ? _holds.Last : null, Changelog, Install?.Difference)
        {
            Subject = subject,
            Updates = kind is PageKind.Update or PageKind.Status or PageKind.Sessions or PageKind.Install ? _holds.Watch() : UpdateWatch.Unreported,
            Folders = folders,
            FoldersAge = folders is null ? TimeSpan.Zero : _clock.GetElapsedTime(folders.Timestamp),
            FoldersUnmeasured = foldersNote is not null,
            Measuring = measuring,
            Now = _clock.GetUtcNow(),
            Usage = _figures.Last,
            UpdatedTo = _notice.Waiting,
            Releases = Releases,
            Followed = _registrar.LastFollow,
            OwnCode = _ownCode.Last,
            SetUps = setUps,
            OpensTraces = kind is PageKind.Sessions && Traces.IsThere,
            Links = _facts.LinkScheme is { } scheme && Gate is { } gate ? new PageLinkContext(scheme, gate.Token) : null,
        };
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
                await _openings.AnswerAsync(context, PageGate.QueryValue(query, "id") is { } id ? _sessions.Last.Snapshot.TraceById(id) : null, Traces, OpensTrace ?? Traces.AddressOfAsync).ConfigureAwait(false);
                return true;

            case "action" when !get:
                return await ActAsync(context).ConfigureAwait(false);

            default:
                return false;
        }
    }

    /// <summary>
    /// Completes once the person's last click on the switch for agents' own code is written or has failed, or
    /// <see cref="ProcessBounds.PageSwitchStopBound"/> after the page has stopped. A stop of the page does not wait for it,
    /// because the sessions close after the page, and a file that another program holds must not keep a browser from saving.
    /// </summary>
    public Task SwitchWritten { get; private set; } = Task.CompletedTask;

    /// <inheritdoc />
    /// <remarks>It waits for a hand-out that is starting a listener, so that this listener is stopped too.</remarks>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        _ = _going.TrySetResult();
        _setup.Dispose();

        ServedPage? ending;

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

        // No click comes any more.
        SwitchWritten = _patience.EndsWithinAsync(_ownCode.LastWork, ProcessBounds.PageSwitchStopBound);

        await Traces.DisposeAsync().ConfigureAwait(false);

        // The next background reads what was written last: the port, the tab, the notice and the switch.
        _ = await _patience.EndsWithinAsync(Task.WhenAll(_notice.LastWork, _ownCode.LastWork, _writes.Last), ProcessBounds.PageListenerStopBound).ConfigureAwait(false);

        _figures.Dispose();
        _starting.Dispose();
        _pushing.Dispose();
    }

    /// <summary>How often the watch looks: once a second, the unit the countdowns count in. The countdowns themselves run in the page's script.</summary>
    internal static TimeSpan HoldsWatchPeriod { get; } = ProcessBounds.PageHoldsWatchPeriod;

    /// <summary>How often the figures are read while a tab shows them.</summary>
    internal static TimeSpan UsageInterval { get; } = ProcessBounds.PageUsageInterval;

    /// <summary>How far back the CPU and memory charts reach.</summary>
    internal static TimeSpan UsageWindow { get; } = ProcessBounds.PageUsageWindow;

    internal static int TabOf(string query) =>
        PageGate.QueryValue(query, "tab") is { } text
        && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var tab)
            ? tab
            : 0;

    /// <summary>Answers a request with a text.</summary>
    internal static async Task WriteAsync(HttpContext context, string contentType, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);

        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = contentType;
        context.Response.ContentLength = bytes.Length;

        await context.Response.Body.WriteAsync(bytes, context.RequestAborted).ConfigureAwait(false);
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

        // A page that is loaded again no longer says what came of the last change.
        if (kind is PageKind.Setup)
        {
            _setup.LetGoOfTheNote();
        }
        else if (kind is PageKind.Update)
        {
            _install.LetGoOfTheNote();
        }

        await _ownCode.ReadForAsync(kind).ConfigureAwait(false);

        if (kind is PageKind.Status or PageKind.Setup)
        {
            _ = _setup.StartRead(joins: true);
        }

        // Every What is new link opens this page, so opening it counts as having seen the notice.
        if (kind is PageKind.Changelog)
        {
            _ = await _patience.EndsInTimeAsync(_notice.MarkSeenAsync()).ConfigureAwait(false);
        }
        else
        {
            await _notice.WaitAsync().ConfigureAwait(false);
        }

        // The page is drawn with a reading of now; the next ones come through its tab's stream.
        await FiguresForAsync(kind).ConfigureAwait(false);

        if (kind is PageKind.Status or PageKind.Sessions or PageKind.Storage)
        {
            _folders.Measure(asked: false);
        }

        // Both at once, so that a draw waits once and not twice.
        var sessions = kind is PageKind.Changelog or PageKind.Setup or PageKind.Update ? Task.CompletedTask : _sessions.RefreshAsync();

        if (kind is PageKind.Update or PageKind.Status or PageKind.Sessions)
        {
            await _holds.RefreshAsync().ConfigureAwait(false);
        }

        await sessions.ConfigureAwait(false);
    }

    /// <summary>Has the CPU and memory read for a page that shows them, and waits no longer for it than a draw may.</summary>
    private Task FiguresForAsync(PageKind kind) =>
        ShownFigures.AreOn(kind) ? _patience.EndsInTimeAsync(_figures.ReadForAPageAsync()) : Task.CompletedTask;

    private Occasion OccasionFor(int tab)
    {
        lock (_gate)
        {
            return _occasionTab is { } first && ReferenceEquals(first.Listener, _current) && first.Tab == tab
                ? _firstOccasion
                : Occasion.Ordinary;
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
            action = request.ValueKind is JsonValueKind.Object ? WireJson.TextMember(request, "action") : null;
        }
        catch (JsonException)
        {
            return false;
        }

        PageServiceLog.Action(_logger, action ?? "(none)");

        switch (action)
        {
            case "open-folder":
                return await OpenOwnFolderAsync(context, FolderOf(WireJson.TextMember(request, "folder"))).ConfigureAwait(false);

            case "open-session":
                return await OpenFolderAsync(context, SessionFolderOf(WireJson.TextMember(request, "session"))).ConfigureAwait(false);
        }

        var taken = action switch
        {
            "install-now" => _install.Press(WireJson.TextMember(request, "version")),
            "refresh-sessions" => Run(_sessions.RefreshAsync()),
            "measure-sessions" => Run(() => _folders.Measure(asked: true)),
            "dismiss-notice" => Run(_notice.MarkSeenAsync()),
            // The sentence about the last change goes first, because what is read now can say the opposite.
            "read-registration" => Run(_setup.LetGoOfTheNote) && Run(_ownCode.ReadAgainAsync()) && _setup.StartRead(),
            "register" => _setup.StartRegistration(WireJson.TextMember(request, "client")),
            "set-up-in" => _setup.StartSettingChange(WireJson.TextMember(request, "client"), WireJson.TextMember(request, "on")),
            "tools-without-asking" => _setup.StartSettingChange(null, WireJson.TextMember(request, "on")),
            "reset-settings" => _setup.StartSettingsReset(),
            OwnCodeContent.Action => _ownCode.Press(WireJson.TextMember(request, "on")),
            _ => false,
        };

        if (!taken)
        {
            return false;
        }

        context.Response.StatusCode = StatusCodes.Status204NoContent;
        return true;
    }

    /// <summary>
    /// One second of the watch: a new state for every tab when what it shows has changed, and a new
    /// measurement when other sessions are held. It never faults.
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
        await _holds.RefreshAsync().ConfigureAwait(false);

        var holdsChanged = isNew(ref _holdsSignature, UpdatePageContent.Signature(_holds.Last, _clock.GetUtcNow()));
        var wordsChanged = isNew(ref _agingWords, AgingWords(_clock.GetUtcNow()));
        var (readAgain, held) = await _sessions.LookAsync().ConfigureAwait(false);

        if (held is not null && isNew(ref _heldFolders, held))
        {
            _folders.Measure(asked: false);
        }

        _folders.TakeTheLatest();

        if (readAgain)
        {
            // The read pushes when it is in, and whatever else changed goes along.
            _ = _sessions.RefreshAsync();
        }
        else if (holdsChanged || wordsChanged)
        {
            Push();
        }

        static bool isNew(ref string? last, string now)
        {
            var changed = !string.Equals(last, now, StringComparison.Ordinal);
            last = now;

            return changed;
        }
    }

    /// <summary>
    /// The words for a moment that change while nothing else does: when BrowserAI last checked for an update,
    /// and since when it runs, which gets a date after midnight. They also change with the PC's time zone.
    /// </summary>
    private string AgingWords(DateTimeOffset now) =>
        (_holds.Watch().LastCheck is { } at ? PageWords.When(at, now) : string.Empty) + "|" + PageContent.RunningWords(_facts, now);

    private static bool Run(Task work)
    {
        _ = work;
        return true;
    }

    private static bool Run(Action work)
    {
        work();
        return true;
    }

    /// <summary>
    /// What the listener of this data root last remembered, or nothing where that cannot be read in time.
    /// <see langword="null"/> once the background is going, which needs no listener any more.
    /// </summary>
    /// <remarks>
    /// The read runs on the thread pool, because opening a file holds the thread that asks. It is waited for no
    /// longer than <see cref="ProcessBounds.PageRecallPatience"/>: a start left unanswered for
    /// <see cref="ProcessBounds.PersonStartHungBound"/> opens no page. A listener that starts without the record
    /// writes a new one, so what a late read brings is of no use.
    /// </remarks>
    private async Task<PageListenerRecall?> RecallAsync()
    {
        try
        {
            var read = Task.Run(Memory.ReadAsync, CancellationToken.None);

            if (await _patience.EndsWithinAsync(Task.WhenAny(read, _going.Task), ProcessBounds.PageRecallPatience).ConfigureAwait(false))
            {
                return read.IsCompleted ? await read.ConfigureAwait(false) : null;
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
}
