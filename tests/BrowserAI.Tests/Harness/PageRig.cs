// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using BrowserAI.Page;
using BrowserAI.Page.Start;
using BrowserAI.Registration;
using BrowserAI.Relay;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests.Harness;

/// <summary>The page over scripted stand-ins and a manual clock, with its real listener.</summary>
internal sealed class PageRig : IAsyncDisposable
{
    private readonly ScratchDirectory _scratch;

    public static async Task<PageRig> CreateAsync(
        CapturingLoggerProvider? logs = null,
        IPageRegistration? registration = null,
        Occasion occasion = Occasion.Ordinary,
        IUpdateHolds? holds = null,
        ChangelogSection? changelog = null,
        BrokenInstallNotice? install = null,
        bool installed = true,
        Func<PageFacts, PageFacts>? facts = null,
        IPageListenerMemory? memory = null,
        IReadOnlyList<ChangelogSection>? releases = null,
        Func<PageRig, TraceViewers>? traces = null,
        Func<TimeZoneInfo>? zone = null,
        Func<PageRig, TraceEntry, Task<string?>>? opensTrace = null,
        bool prepared = true,
        TimeSpan? stopBound = null)
    {
        var rig = new PageRig(await ScratchDirectory.CreateAsync("page-rig"), logs, registration, occasion, holds, changelog, install, installed, facts, memory, releases, traces, zone, opensTrace, stopBound);

        // The background prepares the page before it hands out any tab, so the rig does too, unless a test does it.
        await (prepared ? rig.Page.PrepareAsync() : Task.CompletedTask);
        return rig;
    }

    private PageRig(
        ScratchDirectory scratch,
        CapturingLoggerProvider? logs = null,
        IPageRegistration? registration = null,
        Occasion occasion = Occasion.Ordinary,
        IUpdateHolds? holds = null,
        ChangelogSection? changelog = null,
        BrokenInstallNotice? install = null,
        bool installed = true,
        Func<PageFacts, PageFacts>? facts = null,
        IPageListenerMemory? memory = null,
        IReadOnlyList<ChangelogSection>? releases = null,
        Func<PageRig, TraceViewers>? traces = null,
        Func<TimeZoneInfo>? zone = null,
        Func<PageRig, TraceEntry, Task<string?>>? opensTrace = null,
        TimeSpan? stopBound = null)
    {
        _scratch = scratch;
        Registration = registration ?? new FakeRegistration();

        var made = new PageFacts
        {
            Version = "9.0.0",
            InstallRoot = installed ? Directory.CreateDirectory(Path.Combine(_scratch.Path, "install")).FullName : null,
            DataRoot = Directory.CreateDirectory(Path.Combine(_scratch.Path, "data")).FullName,
            LogDirectory = Path.Combine(_scratch.Path, "data", "logs"),
            ServerCommand = Path.Combine(_scratch.Path, "install", "current", "BrowserAI.exe"),
            ServerRefusal = null,
            StartedAt = DateTimeOffset.UnixEpoch,
            StartedHow = BackgroundStart.SignIn,
            RelayHold = RelayConstants.IdleCountdown,
        };

        Facts = facts is null ? made : facts(made);

        Page = new PageService(
            Facts,
            occasion,
            Sessions,
            Registration,
            Host,
            Clock,
            logs?.CreateLogger("page") ?? NullLogger.Instance)
        {
            // The product's page always has the update core behind it, so a test that sets no
            // holds gets one where nothing waits.
            Holds = holds ?? new NothingHolds(),
            Folders = Folders,
            Usage = Usage,
            Changelog = changelog,
            Releases = releases ?? [],
            Install = install,
            Memory = memory ?? new PageListenerMemoryInProcess(),
            OwnCode = OwnCodeSwitch.In(Facts.DataRoot),
            Traces = (traces ?? NoViewer)(this),
            OpensTrace = opensTrace is null ? null : trace => opensTrace(this, trace),
            Zone = zone ?? LocalZone.Read,
            StopBound = stopBound,
        };
    }

    /// <summary>A trace viewer that is not there, for a test that is not about it.</summary>
    private static TraceViewers NoViewer(PageRig rig) => new(Path.Combine(rig.Folder, "no-viewer"), rig.Clock, NullLogger.Instance);

    public PageFacts Facts { get; }

    /// <summary>The scratch folder that holds the install root, the data root and the logs.</summary>
    public string Folder => _scratch.Path;

    public ManualClock Clock { get; } = new();

    public FakeSessions Sessions { get; } = new();

    public FakeFolders Folders => field ??= new FakeFolders(Clock);

    public FakeUsage Usage { get; } = new();

    public RecordingHost Host { get; } = new();

    public IPageRegistration Registration { get; }

    public PageService Page { get; }

    public PageGate Gate => Page.Gate ?? throw new InvalidOperationException("Nothing has been handed out yet.");

    public string Root => Gate.Root;

    /// <summary>The path of <see cref="Root"/>: the token and the listener's name, with their slashes.</summary>
    public string RootPath => new Uri(Root).AbsolutePath;

    public async Task<string> HandOutAsync(PageKind kind = PageKind.Status) =>
        await Page.HandOutAsync(kind) ?? throw new InvalidOperationException("The page handed out nothing.");

    /// <summary>
    /// Opens an address the way a browser does. An address that carries the token is answered
    /// with a cookie and the address without the token, and this follows that answer. A test
    /// about that first answer uses <see cref="RawHttp"/>.
    /// </summary>
    public static Task<RawHttpAnswer> GetAsync(string address) => RawHttp.OpenPageAsync(address);

    public Task<RawHttpAnswer> ActAsync(string body) =>
        RawHttp.SendAsync(Gate.Port, RawHttp.Post(
            RootPath + "action",
            body,
            $"Host: {Gate.Host}",
            $"Origin: {Gate.Origin}",
            "Sec-Fetch-Site: same-origin",
            "Content-Type: application/json"));

    public async Task<RawEventStream> StreamAsync(string address, int tab, string page = "status", string? extra = null)
    {
        var uri = new Uri(address);
        var stream = await RawEventStream.OpenAsync(uri.Port, RootPath.Trim('/'), tab, page, extra);

        await Assert.That(stream.Status).IsEqualTo(101);
        return stream;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await Page.DisposeAsync();
        _scratch.Dispose();
    }
}

/// <summary>
/// No update waits, and an install-now is refused the way the update core refuses one
/// with nothing waiting.
/// </summary>
internal sealed class NothingHolds : IUpdateHolds
{
    /// <summary>Where the updates come from and when BrowserAI last checked.</summary>
    public UpdateWatch Watching { get; set; } = new(UpdateChecks.Checking, UpdateSourceKind.GitHubReleases, null, null, DateTimeOffset.UnixEpoch);

    /// <summary>What a read of <see cref="Watch"/> throws, or <see langword="null"/> for <see cref="Watching"/>.</summary>
    public Exception? WatchFailure { get; set; }

    public Task<UpdateHoldSnapshot> ReadAsync() => Task.FromResult(UpdateHoldSnapshot.Nothing(DateTimeOffset.UnixEpoch));

    public UpdateHoldSnapshot ReadCountdown() => UpdateHoldSnapshot.Nothing(DateTimeOffset.UnixEpoch);

    public Task<string?> InstallNowAsync(string version, CancellationToken cancellationToken) =>
        Task.FromResult<string?>("No update is downloaded and waiting, so there is nothing to install.");

    public UpdateWatch Watch() => WatchFailure is { } failure ? throw failure : Watching;
}

/// <summary>
/// The running servers, scripted. A peek leaves every conversation's name out, as the
/// background's own does, so a test that only renames a conversation sends the watch
/// nothing new.
/// </summary>
internal sealed class FakeSessions : IPageSessions
{
    public SessionsSnapshot Snapshot { get; set; } = SessionsSnapshot.Empty;

    /// <summary>How many named reads were asked for.</summary>
    public int Reads => Volatile.Read(ref _reads);

    public int Peeks => Volatile.Read(ref _peeks);

    /// <summary>While it is set, every named read waits on it. A peek never does.</summary>
    public TaskCompletionSource? Hold { get; set; }

    /// <summary>What a named read throws, or <see langword="null"/> for <see cref="Snapshot"/>.</summary>
    public Exception? Failure { get; set; }

    private int _reads;
    private int _peeks;

    public async Task<SessionsSnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        _ = Interlocked.Increment(ref _reads);

        if (Hold is { } hold)
        {
            await hold.Task;
        }

        return Failure is { } failure ? throw failure : Snapshot;
    }

    public Task<SessionsSnapshot> PeekAsync()
    {
        _ = Interlocked.Increment(ref _peeks);
        return Task.FromResult(Snapshot with { Connections = [.. Snapshot.Connections.Select(static connection => connection with { Conversation = null })] });
    }
}

/// <summary>The session folders, scripted.</summary>
/// <param name="clock">The clock of the page. A measurement is as long ago as <see cref="At"/> is when it is made.</param>
internal sealed class FakeFolders(ManualClock clock) : IPageFolders
{
    public IReadOnlyList<SessionFolder> Folders { get; set; } = [];

    /// <summary>When a measurement says it was taken.</summary>
    public DateTimeOffset At { get; set; } = DateTimeOffset.UnixEpoch;

    /// <summary>What a measurement throws, or <see langword="null"/> for <see cref="Folders"/>.</summary>
    public Exception? Failure { get; set; }

    /// <summary>While it is set, every measurement waits on it.</summary>
    public TaskCompletionSource? Hold { get; set; }

    /// <inheritdoc />
    /// <remarks>A test sets it to stand for a measurement that somebody else asked for.</remarks>
    public FolderMeasure? Latest { get; set; }

    /// <summary>How many measurements were asked for.</summary>
    public int Measured => Volatile.Read(ref _measured);

    private int _measured;

    public async Task<FolderMeasure> MeasureAsync()
    {
        _ = Interlocked.Increment(ref _measured);

        if (Hold is { } hold)
        {
            await hold.Task;
        }

        return Failure is { } failure ? throw failure : Latest = new FolderMeasure(At, [.. Folders.OrderByDescending(static folder => folder.Bytes ?? -1)])
        {
            Timestamp = clock.GetTimestamp() - (clock.GetUtcNow() - At).Ticks,
        };
    }
}

/// <summary>What BrowserAI's processes use, scripted.</summary>
internal sealed class FakeUsage : IPageUsage
{
    public UsageReading Reading { get; set; } = new(new ProcessCounters(0, 0, 0), [], [], 4);

    /// <summary>What a reading throws, or <see langword="null"/> for <see cref="Reading"/>.</summary>
    public Exception? Failure { get; set; }

    /// <summary>While it is set, every reading waits on it.</summary>
    public TaskCompletionSource? Hold { get; set; }

    public int Reads => Volatile.Read(ref _reads);

    private int _reads;

    public async Task<UsageReading> ReadAsync()
    {
        _ = Interlocked.Increment(ref _reads);

        if (Hold is { } hold)
        {
            await hold.Task;
        }

        return Failure is { } failure ? throw failure : Reading;
    }
}

/// <summary>A desktop that records what it was asked to open, opens nothing, and answers as a test says.</summary>
internal sealed class RecordingHost : IPageHost
{
    public ConcurrentQueue<string> Opened { get; } = new();

    /// <summary>Whether every folder is said to have opened.</summary>
    public bool Opens { get; set; } = true;

    /// <summary>What answers each folder in place of <see cref="Opens"/>, where a test ends the answers itself.</summary>
    public Func<Task<bool>>? Answers { get; set; }

    public Task<bool> OpenFolderAsync(string directory)
    {
        // The answer first: a test that sees this folder goes on to the next one, which would take the answer.
        var answer = Answers?.Invoke() ?? Task.FromResult(Opens);

        Opened.Enqueue(directory);
        return answer;
    }
}

/// <summary>Every client's registration, scripted, with every action recorded.</summary>
internal sealed class FakeRegistration : IPageRegistration
{
    /// <summary>What a read answers; <see langword="null"/> makes the read throw.</summary>
    public AppState? State { get; set; }

    public int Reads => Volatile.Read(ref _reads);

    private int _reads;

    /// <summary>Every action, as its verb and the client's key.</summary>
    public ConcurrentQueue<(string Verb, string Client)> Actions { get; } = new();

    /// <summary>While it is set, every set-up and every change of the settings waits on it.</summary>
    public TaskCompletionSource? Held { get; set; }

    /// <summary>What every action concludes for the app it was asked for.</summary>
    public Func<AiApp, RegistrationReport> Report { get; set; } =
        who => new RegistrationReport(RegistrationStatus.Registered, $"Registered with {who.DisplayName}.", null, null);

    /// <summary>
    /// While it is set, a read waits on it and then answers what <see cref="State"/> was when
    /// the read began, as a run of RegisterAI does.
    /// </summary>
    public TaskCompletionSource? ReadHeld { get; set; }

    /// <summary>How many reads have begun to wait on <see cref="ReadHeld"/>.</summary>
    public int ReadsHeld => Volatile.Read(ref _readsHeld);

    private int _readsHeld;

    public async Task<AppState> ReadAsync(CancellationToken cancellationToken)
    {
        var state = State;

        _ = Interlocked.Increment(ref _reads);

        if (ReadHeld is { } held)
        {
            _ = Interlocked.Increment(ref _readsHeld);
            await held.Task;
        }

        return state ?? throw new InvalidOperationException("The registration could not be read.");
    }

    /// <summary>BrowserAI's settings, as a read answers them and as a change leaves them.</summary>
    public RegistrationSettingsReading Settings { get; set; } = new(RegistrationSettings.Defaults, null);

    /// <summary>What a change of the settings concludes. By default every app is in step.</summary>
    public Func<RegistrationSettings, FollowOutcome> Follow { get; set; } =
        _ => new FollowOutcome(RegistrationIntent.Settings, DateTimeOffset.UnixEpoch, null, [], Wrote: false);

    /// <inheritdoc />
    public event Action? Followed;

    /// <summary>What happens when a page that is drawn asks for <see cref="LastFollow"/>. It has taken its figures by then.</summary>
    public Action? AtLastFollow { get; set; }

    /// <inheritdoc />
    public FollowOutcome? LastFollow
    {
        get
        {
            AtLastFollow?.Invoke();
            return field;
        }

        set;
    }

    /// <summary>Raises <see cref="Followed"/>, as a start's pass does when it ends.</summary>
    public void RaiseFollowed(FollowOutcome outcome)
    {
        LastFollow = outcome;
        Followed?.Invoke();
    }

    /// <summary>While it is set, a read of the settings waits on it.</summary>
    public TaskCompletionSource? SettingsHeld { get; set; }

    /// <summary>How many reads of the settings have begun to wait on <see cref="SettingsHeld"/>.</summary>
    public int SettingsReadsHeld => Volatile.Read(ref _settingsReadsHeld);

    private int _settingsReadsHeld;

    public async Task<RegistrationSettingsReading> ReadSettingsAsync(CancellationToken cancellationToken)
    {
        if (SettingsHeld is { } held)
        {
            _ = Interlocked.Increment(ref _settingsReadsHeld);
            await held.Task;
        }

        return Settings;
    }

    public async Task<FollowOutcome> ChangeSettingsAsync(Func<RegistrationSettings, RegistrationSettings> change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);

        if (Settings.Settings is not { } current)
        {
            return new FollowOutcome(RegistrationIntent.Settings, DateTimeOffset.UnixEpoch, Settings.Unreadable, [], Wrote: false);
        }

        var next = change(current);

        Settings = new RegistrationSettingsReading(next, null);
        Actions.Enqueue(("settings", string.Empty));

        if (Held is { } held)
        {
            await held.Task;
        }

        var outcome = Follow(next);

        RaiseFollowed(outcome);
        return outcome;
    }

    /// <summary>Puts unreadable settings back to the defaults. Settings that can be read stay.</summary>
    public Task<SettingsReset> ResetSettingsAsync(CancellationToken cancellationToken)
    {
        if (Settings.Settings is not null)
        {
            return Task.FromResult(new SettingsReset());
        }

        Settings = new RegistrationSettingsReading(RegistrationSettings.Defaults, null);
        Actions.Enqueue(("reset", string.Empty));

        var outcome = Follow(RegistrationSettings.Defaults);

        RaiseFollowed(outcome);
        return Task.FromResult(new SettingsReset { KeptAs = "settings-unreadable.json", Followed = outcome });
    }

    /// <summary>What a whole action answers, where a test needs more than one report for the app.</summary>
    public Func<AiApp, RegistrationPass>? Pass { get; set; }

    public async Task<RegistrationPass> RegisterAsync(AiApp who, CancellationToken cancellationToken)
    {
        Actions.Enqueue(("register", who.Key));

        if (Held is { } held)
        {
            await held.Task;
        }

        return Pass?.Invoke(who) ?? new RegistrationPass([new ClientRegistration(who.Key, who.DisplayName, Report(who))], Problem: null, ChangedNothing: false);
    }
}
