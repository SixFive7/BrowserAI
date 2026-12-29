// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using System.Text.Json;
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
    private string? _holdsSignature;

    /// <summary>Whether a second of the watch is running, so that a slow one is not overtaken by the next.</summary>
    private int _watching;

    /// <summary>The words the watch last found for the moments a page names (<see cref="AgingWords"/>).</summary>
    private string? _agingWords;

    /// <summary>The last of the page's own records being written, each after the one before it (<see cref="WriteBehind"/>).</summary>
    private Task _written = Task.CompletedTask;

    /// <summary>The sessions held when the watch last looked. When they change, the folders are measured again.</summary>
    private string? _heldFolders;

    /// <summary>Where the listener's port, name and last tab number are kept across restarts: a file under the data root in the product.</summary>
    internal IPageListenerMemory Memory { get; init; } = new PageListenerMemoryInProcess();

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

    private static string? String(JsonElement request, string name) =>
        request.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String ? value.GetString() : null;

    private static bool Run(Task work)
    {
        _ = work;
        return true;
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
}
