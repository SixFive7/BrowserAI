// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Background;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Page;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using BrowserAI.Storage;
using Microsoft.Extensions.Logging;
using static BrowserAI.Sessions.CallArguments;
using static BrowserAI.Sessions.CatchUpText;
using static BrowserAI.Sessions.SessionAnswers;
using static BrowserAI.Sessions.SessionStanding;

namespace BrowserAI.Sessions;

/// <summary>The session tools, and the live sessions they create.</summary>
/// <remarks>
/// The folder is a session's identity. There is no token, because a model that is compacted forgets
/// a token, while a path can always be found again. Every refusal names a way out that is not the
/// call that just failed, or a caller would repeat it for ever.
/// </remarks>
internal sealed class SessionManager : IAsyncDisposable
{
    /// <summary>The browser <c>browserai_init</c> uses when the caller names none.</summary>
    /// <remarks>
    /// Chromium, because it is the most widely used. <c>browserai_reinstall_browser</c> has no
    /// default on purpose: a family chosen by omission there would delete a working browser.
    /// </remarks>
    public const string DefaultBrowser = ProvisionedBrowsers.Chromium;

    /// <summary>
    /// Every session this process has open, by its key. The parts below share it, because a session is
    /// claimed, let go and deleted as the very object that is in it.
    /// </summary>
    private readonly ConcurrentDictionary<string, LiveSession> _live = new(StringComparer.Ordinal);

    /// <summary>Guards <see cref="_closing"/>, and the step in which a session goes into it out of <see cref="_live"/>.</summary>
    private readonly Lock _closingGate = new();

    /// <summary>The sessions that <see cref="CloseEverySessionAsync"/> closes now, each with what ends once it is closed.</summary>
    private readonly Dictionary<LiveSession, TaskCompletionSource> _closing = [];

    private readonly OpeningsUnderWay _openings;
    private readonly SessionEnvironment _environment;
    private readonly SessionIndex _index;
    private readonly ILogger _logger;
    private readonly BackgroundPageFolders _folders;
    private readonly SessionClaims _claims;
    private readonly SessionStanding _standing;
    private readonly SessionOpening _opening;
    private readonly CatchUpTool _catchUp;
    private readonly DestroyTool _destroy;
    private readonly ReinstallTool _reinstall;
    private int _disposed;
    /// <summary>What <see cref="_shutdownCause"/> holds before anything was declared.</summary>
    private const int Undeclared = -1;

    private int _shutdownCause = Undeclared;

    /// <summary>Whether this manager made the input check, and so disposes it.</summary>
    private readonly bool _ownsTheInputWatch;

    /// <summary>Creates the manager over one process's environment.</summary>
    public SessionManager(
        SessionEnvironment environment,
        ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        // One input check for the whole process. It starts nothing until a visible session joins
        // it.
        _ownsTheInputWatch = environment.InputWatch is null;
        _environment = _ownsTheInputWatch
            ? environment with { InputWatch = VisibleInputWatch.ForThisDesktop(loggerFactory.CreateLogger<VisibleInputWatch>()) }
            : environment;
        _logger = loggerFactory.CreateLogger<SessionManager>();
        _index = new SessionIndex(environment.Paths, _logger);

        // The one measurement of the session folders, which the page and browserai_list both read.
        _folders = new BackgroundPageFolders(_index, () => Held().Select(static session => session.Directory), _environment.Clock);

        _claims = new SessionClaims(_live, _logger, () => Declared, () => WhenAnIdleCountdownIsOver());
        _standing = new SessionStanding(_live);
        Browsers = new BrowserReadiness(_environment, _logger, _claims);
        _openings = new OpeningsUnderWay(_live, _closingGate);
        _opening = new SessionOpening(_environment, _live, _index, _logger, _claims, Browsers, _openings);
        _catchUp = new CatchUpTool(_live, _logger, _standing);
        _destroy = new DestroyTool(_environment, _live, _index, _logger, _claims, _standing);
        _reinstall = new ReinstallTool(_environment, _live, _index, _logger, _claims);
    }

    /// <summary>Whether the browser that a call needs is installed, and the wait until it is.</summary>
    public BrowserReadiness Browsers { get; }

    /// <summary>
    /// The measured sizes of the session folders, for <c>browserai_list</c> and the page.
    /// </summary>
    public IPageFolders Folders => _folders;

    /// <summary>The browsers root, so that a refusal can name the folder.</summary>
    public string BrowsersDirectory => _environment.Paths.BrowsersDirectory;

    /// <summary>The session that drives a folder in this process, if there is one.</summary>
    /// <remarks>
    /// Every forwarded call comes through here, so it does not resolve the path. A spelling that is
    /// not canonical misses, and <see cref="SessionErrors.SessionSpelledAnotherWay"/> then names the right one.
    /// </remarks>
    public LiveSession? Find(string? directory) =>
        Located(directory) is { } location && _live.TryGetValue(location.Key, out var session) ? session : null;

    /// <summary>The open session that a call names in any spelling that BrowserAI's own tools take, if there is one.</summary>
    /// <remarks>
    /// For what is done with a call before its tool has it: its session's countdown starts again, and
    /// a refusal goes into that session's log. Only a spelling that <see cref="Find"/> misses is
    /// resolved, and only while a session is open.
    /// </remarks>
    public LiveSession? FindNamed(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || _live.IsEmpty)
        {
            return null;
        }

        if (Find(directory) is { } found)
        {
            return found;
        }

        try
        {
            return _live.TryGetValue(Resolve(directory, SessionToolSurface.SessionParameter).Key, out var named) ? named : null;
        }
        catch (SessionToolException)
        {
            // It names no folder, and the tool says why.
            return null;
        }
    }

    /// <summary>
    /// The session folder that a call or a record names, or <c>null</c> when this build would not
    /// have written that path. It compares text and asks no disk.
    /// </summary>
    public static SessionPath? Located(string? directory)
    {
        if (CanonicalPath.Of(directory, PathOrigin.Read, SessionToolSurface.SessionParameter).Canonical is not { } canonical)
        {
            return null;
        }

        try
        {
            return SessionPath.For(canonical);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <inheritdoc cref="DestroyTool.WhenDestroyed"/>
    public void WhenDestroyed(Action<SessionPath> destroyed) => _destroy.WhenDestroyed(destroyed);

    /// <inheritdoc cref="SessionClaims.DetachAsync"/>
    public Task DetachAsync(CallerConnection connection) => _claims.DetachAsync(connection);

    /// <summary>
    /// Every session this process holds, by folder. Read from memory without a lock, so that it never
    /// waits on a session.
    /// </summary>
    public IReadOnlyList<Background.HeldSession> Held() =>
        [.. HeldByFolder().Select(static live =>
        {
            var driving = live.AttachedTo;

            return new Background.HeldSession(
                live.Location.FullPath,
                live.Lock.Record.Purpose,
                live.BrowserIsOpen,
                Headed: live.Settings.Headed,
                Kept: live.IsDetached,
                DrivenBy: driving?.ClientName,
                DrivenThrough: driving?.ClientProcessId,
                IdleCloseAt: live.Idle?.ClosesAt,
                LastUsedAt: live.LastActivity,
                NeverCloses: live.Idle is null);
        })];

    /// <summary>
    /// Every held session's folder and its child's job, for the page's CPU and memory reading.
    /// </summary>
    /// <remarks>
    /// The job is <c>null</c> where the child is no process. A session that closes during the
    /// reading closes its job, and the reading leaves it out.
    /// </remarks>
    public IReadOnlyList<(string Directory, Interop.JobObject? Job)> Jobs() =>
        [.. _live.Values.Select(static live => (live.Location.FullPath, live.Child.Job))];

    /// <summary>
    /// Every open session's idle countdown, by folder, for the updater and the page. Read from
    /// memory, because it is asked every second. A session that is closing is listed until that is over
    /// (<see cref="SessionCountdown.Closing"/>), and a closed one is not.
    /// </summary>
    public IReadOnlyList<SessionCountdown> Countdowns()
    {
        LiveSession[] held;
        HashSet<LiveSession> taken;

        lock (_closingGate)
        {
            held = [.. _live.Values];
            taken = [.. _closing.Keys];
        }

        return
        [
            .. held.Concat(taken)
                .OrderBy(static live => live.Location.FullPath, SessionPath.ByFolder)
                .Select(live => live.Countdown() ?? (taken.Contains(live) || live.CloseIsInFlight ? closing(live) : null))
                .OfType<SessionCountdown>(),
        ];

        static SessionCountdown closing(LiveSession live) => new(
            live.Location.FullPath,
            live.Lock.Record.Purpose is { Length: > 0 } purpose ? purpose : null,
            live.Settings.Headed,
            live.Closed?.At ?? live.LastActivity,
            live.LastActivity,
            BrowserIsOpen: true)
        {
            Closing = true,
        };
    }

    /// <summary>
    /// Told each time a session's idle countdown has run out and what came of it is over. An update waits for that, and
    /// nothing else tells it.
    /// </summary>
    public Action WhenAnIdleCountdownIsOver { get; set; } = static () => { };

    /// <summary>The sessions this process holds in the order a reader gets them. The dictionary's own is that of a hash.</summary>
    private IOrderedEnumerable<LiveSession> HeldByFolder() =>
        _live.Values.OrderBy(static live => live.Location.FullPath, SessionPath.ByFolder);

    /// <summary>
    /// A call named a session: when this process has it open, its countdown starts again. Called
    /// before anything can refuse the call.
    /// </summary>
    public void NoteActivity(string? directory) => FindNamed(directory)?.NoteActivity();

    /// <summary>
    /// Whether a session this caller drives has its window on the person's screen.
    /// </summary>
    public bool HasAVisibleWindow(string? directory, CallerConnection connection) =>
        FindNamed(directory) is { WindowIsVisible: true } session && session.IsDrivenBy(connection);

    /// <summary>
    /// Why a <c>session</c> argument led to nothing: no usable path, no session there, or a session
    /// that this process is not driving. Apart, because each has another way out.
    /// </summary>
    /// <returns>The refusal, and whether it names a session that a resume can open.</returns>
    public static async Task<(string Refusal, bool CanBeResumed)> ExplainUnknownSessionAsync(string tool, string session)
    {
        SessionPath location;

        try
        {
            location = Resolve(session, SessionToolSurface.SessionParameter);
        }
        catch (SessionToolException failure)
        {
            return (failure.Message, CanBeResumed: false);
        }

        try
        {
            var found = await SessionLock.LookForRecordAsync(location).ConfigureAwait(false);

            if (found.Record is not { } record)
            {
                return (NoSessionToRunOn(tool, location, found), CanBeResumed: false);
            }

            // Only a session that nobody holds has a last close.
            var lastClose = SessionLock.ProbeLiveness(location).State is SessionLiveness.NotHeld && record.LastClose is { } close
                ? CloseReasons.Of(close)
                : null;

            return (SessionErrors.SessionNotOpen(tool, location.FullPath, lastClose), CanBeResumed: true);
        }
        catch (SessionRecordException failure)
        {
            // What cannot be read can still be a session, or belong to another program. Calling it
            // absent would send the caller to an init over it.
            return ($"'{location.FullPath}' holds no record this build can read, so '{tool}' was not run and nothing was changed. {failure.Message}", CanBeResumed: false);
        }
    }

    /// <summary>What a tool that needs a session answers when the folder it names holds none.</summary>
    private static string NoSessionToRunOn(string tool, SessionPath location, FoundRecord found) =>
        found.WhyNone(location, $"'{tool}' was not run and nothing was changed", SessionErrors.SessionNamesNoSession(tool, location.FullPath));

    /// <summary>Runs one of BrowserAI's own tools.</summary>
    /// <param name="call">
    /// The call, with the connection that a session it opens or takes over is attached to.
    /// </param>
    /// <param name="tool">The tool's name.</param>
    /// <param name="arguments">Its arguments, as they arrived.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    public async Task<ToolOutcome> InvokeAsync(CallInHand call, string tool, JsonObject? arguments, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);

        var connection = call.Connection;

        try
        {
            return tool switch
            {
                SessionToolSurface.Init => await InitAsync(call, arguments, cancellationToken).ConfigureAwait(false),
                SessionToolSurface.Resume => await ResumeAsync(call, arguments, cancellationToken).ConfigureAwait(false),
                SessionToolSurface.Close => await CloseAsync(connection, arguments, cancellationToken).ConfigureAwait(false),
                SessionToolSurface.CatchUp => await _catchUp.CatchUpAsync(connection, arguments).ConfigureAwait(false),
                SessionToolSurface.List => await ListAsync(arguments).ConfigureAwait(false),
                SessionToolSurface.Destroy => await _destroy.DestroyAsync(connection, arguments).ConfigureAwait(false),
                SessionToolSurface.ChangePurpose => await ChangePurposeAsync(connection, arguments).ConfigureAwait(false),
                SessionToolSurface.ReinstallBrowser => await _reinstall.ReinstallBrowserAsync(call, arguments, cancellationToken).ConfigureAwait(false),
                _ => new ToolOutcome(SessionToolSurface.NotOneOfOurs(tool), IsError: true),
            };
        }
        catch (SessionToolException failure)
        {
            // A look writes its own row, also when it is refused, once it has a reason to write in it.
            var hasItsRow = tool is SessionToolSurface.CatchUp && !string.IsNullOrWhiteSpace(WireJson.Text(WireJson.Member(arguments, SessionToolSurface.WhyParameter)));

            return new ToolOutcome(failure.Message, IsError: true) { IsUnrecorded = !hasItsRow };
        }
        catch (SessionRecordException failure)
        {
            return new ToolOutcome(failure.Message, IsError: true);
        }
        catch (SqliteException failure) when ((Optional(arguments, "session") ?? Optional(arguments, "directory")) is { } named)
        {
            // Some tools write a row before they change anything. Without this a row that cannot be
            // written would reach the caller as "An error occurred."
            return new ToolOutcome(
                SessionErrors.SessionLogCouldNotBeWritten(tool, Resolve(named, "session").DataFile, failure.Message),
                IsError: true);
        }
        catch (Exception failure) when (tool is SessionToolSurface.List && failure is IOException or UnauthorizedAccessException)
        {
            // Only the index is listed for it: what cannot be read of a session stands in its own lines.
            return new ToolOutcome(SessionErrors.IndexCannotBeListed(_index.Root, failure.Message), IsError: true);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// All sessions at once and each browser asked to close first, because the client may kill this
    /// process soon: Claude Code 2.1.288 does about a second after it closes the input. A close
    /// that never answers is bounded by <see cref="SessionTimes.BrowserCloseCap"/>.
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        await CloseEverySessionAsync(Declared ?? SessionCloseCause.ServerShutDown).ConfigureAwait(false);

        // The end of this process would end a browser that an update or a sign-out is still closing.
        await WaitForEveryCloseAsync().ConfigureAwait(false);

        // After every session has left it.
        if (_ownsTheInputWatch)
        {
            _environment.InputWatch?.Dispose();
        }
    }

    /// <summary>Closes every session this process holds, at once, and goes on serving.</summary>
    /// <remarks>
    /// <para>
    /// Apart from <see cref="DisposeAsync"/>, because an update that fails to hand over leaves this
    /// process running, and new sessions still need the manager.
    /// </para>
    /// <para>
    /// It waits for the sessions it takes, and not for those that an earlier call is still closing
    /// (<see cref="WaitForEveryCloseAsync"/>).
    /// </para>
    /// </remarks>
    /// <param name="cause">Why they close.</param>
    /// <param name="opensNoOther">Whether no session opens from then on, until <see cref="OpenAgain"/>.</param>
    public async Task CloseEverySessionAsync(SessionCloseCause cause, bool opensNoOther = false)
    {
        var sessions = new List<LiveSession>();

        // In one step, so that a session is always found in one of the two, and one that is being opened is
        // either taken here or not published.
        lock (_closingGate)
        {
            if (opensNoOther)
            {
                _openings.AreRefused = true;
            }

            foreach (var held in _live)
            {
                if (_live.TryRemove(held))
                {
                    _closing.Add(held.Value, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
                    sessions.Add(held.Value);
                }
            }
        }

        await Task.WhenAll(sessions.Select(session => shutDownAsync(session, cause))).ConfigureAwait(false);

        async Task shutDownAsync(LiveSession session, SessionCloseCause cause)
        {
            try
            {
                await session.CloseTheBrowserForShutdownAsync(cause).ConfigureAwait(false);
                await session.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                TaskCompletionSource? over;

                lock (_closingGate)
                {
                    _ = _closing.Remove(session, out over);
                }

                over!.SetResult();
            }
        }
    }

    /// <summary>Waits for every session that <see cref="CloseEverySessionAsync"/> is closing, whoever called it.</summary>
    public Task WaitForEveryCloseAsync()
    {
        lock (_closingGate)
        {
            return Task.WhenAll(_closing.Values.Select(static over => over.Task));
        }
    }

    /// <summary>Waits for every opening that is under way, until its session is published or everything it started has gone.</summary>
    public Task WaitForEveryOpeningAsync() => _openings.WaitForEveryOneAsync();

    /// <summary>Opens sessions again after <see cref="CloseEverySessionAsync"/> was told that no other may open.</summary>
    public void OpenAgain() => _openings.AreRefused = false;

    /// <summary>
    /// Says why this process's shutdown closes its sessions, which each session records. Unsaid, it
    /// is <see cref="SessionCloseCause.ServerShutDown"/>.
    /// </summary>
    public void ShuttingDownBecause(SessionCloseCause cause)
    {
        if (cause is not (SessionCloseCause.Updating or SessionCloseCause.Stopped or SessionCloseCause.Failed or SessionCloseCause.ServerShutDown))
        {
            throw new ArgumentOutOfRangeException(nameof(cause), cause, "A shutdown closes its sessions for an update, a stop, a failure or a client that went away.");
        }

        Volatile.Write(ref _shutdownCause, (int)cause);
    }

    /// <summary>The cause <see cref="ShuttingDownBecause"/> was told, or <c>null</c>.</summary>
    private SessionCloseCause? Declared =>
        Volatile.Read(ref _shutdownCause) is var declared and not Undeclared ? (SessionCloseCause)declared : null;

    /// <summary>How many sessions this process holds right now.</summary>
    public int HeldCount => _live.Count;

    private async Task<ToolOutcome> InitAsync(CallInHand call, JsonObject? arguments, CancellationToken cancellationToken)
    {
        var connection = call.Connection;

        // First, and held until the session's browser is closed: this claim is what keeps a
        // reinstall from deleting the browsers. A call that meets a running reinstall is checked
        // first and then waits for its end.
        var shared = await MaintenanceLock.TakeSharedAsync(_environment.Paths.BrowsersDirectory).ConfigureAwait(false);
        var claim = shared.Lock;
        var (denial, denialDetail) = (shared.Denial, shared.Detail);

        // The claim passes to the session when OpenAsync is reached and the local is set to null
        // there, so that the finally covers every path that does not get that far. CA2000
        // understands only this shape, so a flag would not do.

        try
        {
            if (claim is null && denial is MaintenanceDenial.Unreachable)
            {
                return await _reinstall.TheRootCouldNotBeOpenedAsync(SessionToolSurface.Init, arguments, denialDetail).ConfigureAwait(false);
            }

            var named = Required(arguments, "directory");
            var location = Resolve(named, "directory", out var verdict);
            var purpose = Required(arguments, "purpose");
            var browser = Browser(arguments, "browser", DefaultBrowser, ProvisionedBrowsers.Families);

            var asked = Asked(SessionToolSurface.Init, arguments, _environment.HostRegion);

            // Asked without a lock, and only to give the full answer for a session that exists,
            // open here or not. A record that appears after this look is caught by
            // `RefuseAnExistingRecord` below, under the folder's gate. Moving this look under the
            // gate would answer for a live session with a shorter sentence about who holds the
            // file.
            if (await ExistingAsync(location).ConfigureAwait(false) is { } existing)
            {
                return await _claims.RefuseAsync(SessionToolSurface.Init, arguments, existing).ConfigureAwait(false);
            }

            if (TheOneAround(location, _environment.FoldersWithoutSessions) is { } emptied)
            {
                return new ToolOutcome(SessionErrors.NoSessionInAFolderBrowserAiEmpties(location.FullPath, emptied), IsError: true);
            }

            if (TheOneAround(location, _environment.InstallRoots) is { } program)
            {
                return new ToolOutcome(SessionErrors.NoSessionInTheProgramFolder(location.FullPath, program), IsError: true);
            }

            // A folder that holds anything is held back once, before anything is made in it. One
            // answer carries this and the warning about the idle time, because the same call sent
            // again must go through.
            var holds = await FolderContents.OfAsync(location).ConfigureAwait(false);

            // Refused every time: a second try would tell BrowserAI nothing more.
            if (holds.CannotBeListed is { } said)
            {
                return new ToolOutcome(SessionErrors.FolderCannotBeRead(location.FullPath, said), IsError: true);
            }

            if (SessionLayout.FolderThatIsALink(location) is { } link)
            {
                return new ToolOutcome(SessionErrors.SessionFolderIsALink(link), IsError: true);
            }

            // A session is its whole folder, so one inside another is told of with its path.
            var others = await NestedSessions.OfAsync(location, _index, holds.IsEmpty).ConfigureAwait(false);

            // An init has no last run to compare with, so of the settings only an idle time longer
            // than the default is held back.
            var longerIdle = asked.Idle.IsLongerThanTheDefaultFor(asked.Headed) ? asked : null;
            var regretted = holds.IsEmpty && longerIdle is null && !others.Any
                ? null
                : HeldBackCall.OfAnInit(location.Key, browser, asked, holds, others);

            if (regretted is not null && !connection.HeldBack.WasTold(regretted, call.Place))
            {
                return HoldBack(regretted, others.Any
                    ? SessionErrors.SessionBesideOthersHeldBack(location.FullPath, holds, others, longerIdle)
                    : holds.IsEmpty
                        ? SessionErrors.LongerIdleHeldBack(asked)
                        : SessionErrors.FolderWithFilesHeldBack(location.FullPath, holds, longerIdle, others));
            }

            // After everything that can refuse the call or hold it back, and before anything is
            // made. Then from the start, because the folder can hold something else by then.
            if (claim is null)
            {
                return await _reinstall.OnceTheReinstallIsOverAsync(call, SessionToolSurface.Init, arguments, () => InitAsync(call, arguments, cancellationToken), cancellationToken).ConfigureAwait(false);
            }

            // A folder that was there can hold a profile with tabs, for which the same goes as in a
            // resume.
            if (await Browsers.TheTabsNeedAMissingBrowserAsync(location, browser, asked.Run).ConfigureAwait(false))
            {
                claim.Dispose();
                claim = null;

                return await Browsers.OnceTheBrowserIsThereAsync(call, SessionToolSurface.Init, arguments, location, browser, () => InitAsync(call, arguments, cancellationToken), cancellationToken).ConfigureAwait(false);
            }

            try
            {
                await SessionLayout.CreateAsync(location).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return new ToolOutcome(
                    $"'{location.FullPath}' could not be created ({failure.Message}). Nothing was changed. Name a directory BrowserAI can write to.",
                    IsError: true);
            }

            // The claim now belongs to the session.
            var held = claim;
            claim = null;

            var opened = await _opening.OpenAsync(
                call,
                location,
                new SessionLockRequest
                {
                    Browser = browser,
                    Purpose = purpose,

                    // The purpose is the first row of the log. An init has no `why`, because two
                    // fields for the same reason get one thoughtful answer and one repetition.
                    Entry = new SessionCall(SessionToolSurface.Init, purpose),

                    // The half of the refusal above that the look without a lock cannot guarantee.
                    RefuseAnExistingRecord = true,
                },
                asked,
                createdHere: true,
                SpellingNote(named, location, verdict) is { } note ? [note] : [],
                held,
                cancellationToken).ConfigureAwait(false);

            // One that did not open is not held back again: its caller was told.
            if (!opened.IsError)
            {
                connection.HeldBack.WentThrough(regretted);
            }

            return opened;
        }
        finally
        {
            claim?.Dispose();
        }
    }

    /// <summary>
    /// The first of some folders that a session's folder is or lies in, or <c>null</c>. Both paths have
    /// every link and every other spelling resolved.
    /// </summary>
    private static string? TheOneAround(SessionPath location, IEnumerable<string> folders) =>
        folders.FirstOrDefault(folder =>
            CanonicalPath.PrefixOf(location.FullPath).StartsWith(
                CanonicalPath.PrefixOf(CanonicalPath.Of(folder, PathOrigin.Named, "directory").Canonical ?? folder),
                StringComparison.Ordinal));

    /// <summary>
    /// Holds a call back once. That a connection was told is noted only when the answer goes out, and for the
    /// connection it goes to.
    /// </summary>
    /// <remarks>
    /// It goes into BrowserAI's own log only. A session that is open here has a row of it as well, which its
    /// caller writes. Any other folder is not taken yet, and nothing is written into it: a session from elsewhere
    /// is not accepted before the call comes again, a row would count as a use of a closed session that nobody
    /// opened, and an init has no session to write into.
    /// </remarks>
    private ToolOutcome HoldBack(HeldBackCall held, string text)
    {
        SessionToolLog.CallHeldBack(_logger, held.Tool, held.Session);

        return new(text, IsError: true) { GoesOut = (reader, lastRead) => reader.HeldBack.Tell(held, lastRead) };
    }

    /// <summary><c>browserai_resume</c>: opens a session that exists, or answers for one that is open.</summary>
    /// <param name="call">The call.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <param name="cancellationToken">Ends the caller's wait.</param>
    /// <param name="origin">
    /// For a call that waited and begins again: the <see cref="SessionRecord.Origin"/> of the session it
    /// read before the wait. Another one can stand in the folder by then, and this call does not mean it.
    /// </param>
    private async Task<ToolOutcome> ResumeAsync(CallInHand call, JsonObject? arguments, CancellationToken cancellationToken, string? origin = null)
    {
        var connection = call.Connection;

        // First, as in an init and for the same reason.
        var shared = await MaintenanceLock.TakeSharedAsync(_environment.Paths.BrowsersDirectory).ConfigureAwait(false);
        var claim = shared.Lock;
        var (denial, denialDetail) = (shared.Denial, shared.Detail);
        var hasClosedIt = false;

        // Passed on as in an init.

        try
        {
            if (claim is null && denial is MaintenanceDenial.Unreachable)
            {
                return await _reinstall.TheRootCouldNotBeOpenedAsync(SessionToolSurface.Resume, arguments, denialDetail).ConfigureAwait(false);
            }

            var named = Required(arguments, "directory");
            var location = Resolve(named, "directory", out var verdict);
            var why = Why(arguments, SessionToolSurface.Resume);
            var appended = Optional(arguments, "purpose");

            var requested = Asked(SessionToolSurface.Resume, arguments, _environment.HostRegion);

            if (SessionLayout.FolderThatIsALink(location) is { } link)
            {
                return await _claims.RefuseAsync(SessionToolSurface.Resume, arguments, SessionErrors.SessionFolderIsALink(link)).ConfigureAwait(false);
            }

            var notes = new List<string>();
            var noticeGiven = false;

            // An init there is refused, and a folder can still be moved there. The resume goes on, because it is the way
            // to the logins in it. Said of an open session too: whoever takes one over has not read it.
            if (TheOneAround(location, _environment.InstallRoots) is { } program)
            {
                notes.Add(SessionErrors.SessionLiesInTheProgramFolder(program));
            }

            // What this call changes, when it is one that is held back once.
            HeldBackCall? regretted = null;

            // Who drives it comes first. Another open connection's session is refused, one whose
            // client went is taken over, and one that is being let go is waited for, because this
            // process holds its lock until then.
            var claimed = await _claims.ClaimAsync(SessionToolSurface.Resume, why, location, connection, cutTheCloseShort: false, origin, cancellationToken).ConfigureAwait(false);

            if (claimed.Refusal is { } notToHave)
            {
                return new ToolOutcome(notToHave, IsError: true);
            }

            var already = claimed.Live;

            if (already is not null)
            {
                already.SeeWhetherTheBrowserWent();

                // That this process holds the session does not say that its child lives, or that a
                // browser is up. A child reads its settings once, so they can change only with a
                // new child, which ends a browser that is up. Asked once, because two readings
                // either side of a browser that starts would differ.
                var browserUp = already.BrowserIsOpen;
                var stillLive = already.Closed is null && !already.Child.ChildHasGone;

                // A setting the call left out counts as its default. A call that differs from the
                // last run is held back once.
                var differences = SettingsHoldBack.Differences(already.Settings, requested, arguments);

                // Going back to no window is not held back, because the answers of a visible
                // session ask for exactly that call.
                var onlyHides = SettingsHoldBack.OnlyHidesTheWindow(already.Settings, requested, differences);

                regretted = differences.Count is 0 || onlyHides ? null : HeldBackCall.OfAResume(location.Key, requested, differences);

                if (regretted is not null && !connection.HeldBack.WasTold(regretted, call.Place))
                {
                    SessionToolLog.Why(already.Logger, SessionToolSurface.Resume, why);

                    var heldRow = await already.Lock.AppendAsync(SessionToolSurface.Resume, why).ConfigureAwait(false);
                    var heldBack = SessionErrors.SettingsHeldBack(
                        differences,
                        already.Settings,
                        requested,
                        !stillLive ? ResumeFinds.NotLive : browserUp ? ResumeFinds.LiveWithItsBrowserUp : ResumeFinds.LiveWithNoBrowserYet);

                    // Held back and not failed in the session's record; the client is still told
                    // that it did not go through.
                    await already.Lock.SettleAsync(heldRow, SessionStore.HeldBack, Encoding.UTF8.GetBytes(heldBack)).ConfigureAwait(false);

                    return HoldBack(regretted, heldBack);
                }

                if (stillLive && differences.Count is 0)
                {
                    SessionToolLog.Why(already.Logger, SessionToolSurface.Resume, why);

                    // Written in flight and settled after, as a forwarded call's row is, so that
                    // browserai_catch_up can say "no answer was recorded" without knowing the tool.
                    var row = await already.Lock.AppendAsync(SessionToolSurface.Resume, why).ConfigureAwait(false);

                    if (appended is not null && (await PurposeRefusedAsync(already, row, RecordText.Sanitise(appended)).ConfigureAwait(false)).Refusal is { } unchanged)
                    {
                        return new ToolOutcome(unchanged, IsError: true);
                    }

                    // The answer says when the session was last used. This call has written what it had to by
                    // now, so a read that fails costs the answer that moment and nothing else.
                    try
                    {
                        await already.Lock.ReadAgainAsync().ConfigureAwait(false);
                    }
                    catch (SqliteException)
                    {
                    }

                    // Asked again, because all of that waits for the disk. A session that was closed meanwhile, or whose
                    // browser server ended, is opened again below, as if this call had come a moment later.
                    stillLive = already.Closed is null && !already.Child.ChildHasGone;

                    if (stillLive)
                    {
                        await already.Lock.SettleAsync(row, SessionStore.Successful, failure: null).ConfigureAwait(false);

                        // Only here, where the browser stays as it is. A session that is taken over with other
                        // settings, after its close or after its browser server's end is opened again below, and
                        // the answer then says what that did.
                        if (claimed.TakenOver && browserUp)
                        {
                            notes.Add(KeptWhileItsClientWasAway);
                        }

                        // An entry that could not be written when the session was opened, or was lost since.
                        if (!_index.Knows(location))
                        {
                            await _index.RecordAsync(location).ConfigureAwait(false);
                        }

                        return await _opening.DescribeAsync(already, notes, lead: AlreadyLive(browserUp, purposeChanged: appended is not null, never: already.Settings.Idle.IsNever)).ConfigureAwait(false);
                    }

                    await already.Lock.SettleAsync(row, SessionStore.Failed, Encoding.UTF8.GetBytes(NoLongerLiveWhenItWasWritten)).ConfigureAwait(false);
                }

                // A closed session holds no browsers, so a reinstall can run beside it. Nothing of
                // the session is touched before that has ended.
                if (claim is null)
                {
                    return await _reinstall.OnceTheReinstallIsOverAsync(call, SessionToolSurface.Resume, arguments, () => ResumeAsync(call, arguments, cancellationToken, claimed.Origin), cancellationToken).ConfigureAwait(false);
                }

                // Nothing of the session is touched before the browser that prepares its tabs is
                // there.
                if (await Browsers.TheTabsNeedAMissingBrowserAsync(location, already.Lock.Record.Browser, requested.Run).ConfigureAwait(false))
                {
                    // A reinstall asked for meanwhile would meet this claim, find no session behind
                    // it and report that another reinstall is running.
                    claim.Dispose();
                    claim = null;

                    return await Browsers.OnceTheBrowserIsThereAsync(call, SessionToolSurface.Resume, arguments, location, already.Lock.Record.Browser, () => ResumeAsync(call, arguments, cancellationToken, claimed.Origin), cancellationToken).ConfigureAwait(false);
                }

                // A resume sent again after its settings were held back closes the session itself,
                // cleanly, and the path below opens it with them.
                AgentClose? switched = null;

                if (stillLive)
                {
                    try
                    {
                        switched = await already.CloseForTheAgentAsync(connection, why, cancellationToken, SessionCloseCause.SettingsChanged).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        // Its row comes with the opening, which does not happen now.
                        await SessionClaims.RecordTheRefusalAsync(already.Lock, already.Logger, SessionToolSurface.Resume, why, TheCallerLeftTheClose(hadBegun: already.Closed is not null)).ConfigureAwait(false);
                        throw;
                    }

                    hasClosedIt = switched is not AgentClose.AlreadyClosed;

                    var unsaved = switched switch
                    {
                        AgentClose.CapRanOut => SwitchedWhenTheCapRanOut,
                        AgentClose.ServerEnded => SwitchedWhenTheServerEnded,
                        AgentClose.Failed => SwitchedWhenTheCloseFailed,
                        _ => null,
                    };

                    if (unsaved is not null)
                    {
                        notes.Add(unsaved + AboutTheCapture(already));
                    }
                }

                // The whole session is torn down and opened again. It first waits for a close in
                // flight, because ending the child now would kill a browser that is still saving.
                // The session stays in `_live` meanwhile, so another call is told that it is
                // closed. For an instant the folder is held by nobody, and a process that takes it
                // then is named by the acquisition below.
                if (already.CloseIsInFlight)
                {
                    IdleLog.ReopenWaitsForTheClose(already.Logger, location.FullPath, SessionTimes.BrowserCloseCap);

                    await already.WaitForTheCloseInFlightAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
                }

                notes.Add(switched is AgentClose.NothingWasOpen ? AppliedWithNoBrowserUp
                    : already.Closed is { } closure ? ResumedAfterAClose(closure, connection)
                    : ChildWasRelaunched);

                // Before the teardown ends what is left of the session. A session that is closed has its
                // end recorded, so this is for one whose browser server ended on its own.
                await already.RecordTheServerEndedAsync().ConfigureAwait(false);

                noticeGiven = already.NoticeGiven;

                if (_live.TryRemove(new KeyValuePair<string, LiveSession>(location.Key, already)))
                {
                    await already.TearDownAsync().ConfigureAwait(false);
                }
            }

            var found = await SessionLock.LookForRecordAsync(location).ConfigureAwait(false);

            // The session that was open when this call came is the one it means, or the one it read before
            // it waited.
            if (claimed.Origin is { } meant && !string.Equals(found.Record?.Origin, meant, StringComparison.Ordinal))
            {
                return new ToolOutcome(SessionErrors.SessionWasDeletedWhileTheCallWaited(location.FullPath, another: found.Record is not null), IsError: true);
            }

            var record = found.Record
                ?? throw new SessionToolException(found.WhyNone(
                    location,
                    "there is nothing to resume",
                    $"'{location.FullPath}' has no '{SessionLayout.DataFileName}', so it is not a BrowserAI session and there is nothing to resume. "
                        + $"Call {SessionToolSurface.Init} to create one there, or name the directory of a session that exists -- {SessionToolSurface.List} will show what is under a path."));

            // Asked of the connection. A resume whose open was refused has torn the session down, and
            // the next one would then call it somebody else's.
            var createdHere = connection.HasCreated(location.Key, record.Created);

            // Where the session was at its last opening. A purpose changed since then, or an opening that
            // failed, has already written this folder into the record, and nobody was told.
            var before = record.DirectoryWhenLastOpened;
            var isWhereItWasMade = SamePath(before, location);

            // Refused here and not at the take below: for a session that another call or process
            // holds, a hold-back would promise that the same call opens it. And one that lets go
            // before the take would leave this call with settings that nobody was warned of.
            if (already is null && await SessionLock.ProbeForHolderAsync(location, _logger).ConfigureAwait(false) is { } inUse)
            {
                return new ToolOutcome(inUse.Message, IsError: true);
            }

            // Compared with the last run in the record. Older records have none, and then only a
            // longer idle time is held back.
            if (already is null)
            {
                var madeAt = isWhereItWasMade || IsKnownHere(location, before) ? null : before;
                var opening = madeAt is null ? null : SessionErrors.SessionFromElsewhereHeldBack(location.FullPath, madeAt);
                var lastRun = record.LastRunSettings;
                var differences = lastRun is null ? [] : SettingsHoldBack.Differences(lastRun, requested, arguments);

                // One answer carries every reason, because the same call sent again must go through.
                var told = lastRun is not null && differences.Count > 0 && !SettingsHoldBack.OnlyHidesTheWindow(lastRun, requested, differences)
                    ? SessionErrors.SettingsHeldBack(differences, lastRun, requested, ResumeFinds.NotLive, opening)
                    : lastRun is null && requested.Idle.IsLongerThanTheDefaultFor(requested.Headed)
                        ? SessionErrors.LongerIdleHeldBack(requested, opening)
                        : opening is null ? null : opening + SettingsHoldBack.SendItAgain;

                if (told is not null)
                {
                    regretted = HeldBackCall.OfAResume(location.Key, requested, differences, madeAt);

                    if (!connection.HeldBack.WasTold(regretted, call.Place))
                    {
                        return HoldBack(regretted, told);
                    }
                }
            }

            if (claim is null)
            {
                return await _reinstall.OnceTheReinstallIsOverAsync(call, SessionToolSurface.Resume, arguments, () => ResumeAsync(call, arguments, cancellationToken, record.Origin), cancellationToken).ConfigureAwait(false);
            }

            // After the hold-back, which answers at once: a call that waited first would hear only
            // minutes later that it did not go through.
            if (already is null
                && await Browsers.TheTabsNeedAMissingBrowserAsync(location, record.Browser, requested.Run).ConfigureAwait(false))
            {
                claim.Dispose();
                claim = null;

                return await Browsers.OnceTheBrowserIsThereAsync(call, SessionToolSurface.Resume, arguments, location, record.Browser, () => ResumeAsync(call, arguments, cancellationToken, record.Origin), cancellationToken).ConfigureAwait(false);
            }

            string? movedFrom = null;

            if (SpellingNote(named, location, verdict) is { } spelling)
            {
                notes.Add(spelling);
            }

            // Read before OpenAsync, which writes this build's version into the record. A record
            // without a version is older than that field.
            if (record.BrowserAiVersionWhenLastOpened is { Length: > 0 } stamped
                && !string.Equals(stamped, BuildVersion.Current, StringComparison.Ordinal))
            {
                notes.Add(ServedByADifferentVersion(stamped));
            }

            // The folder is the identity and the recorded path only says where it was. After a copy
            // the original still stands, and after a move it does not, which tells the two apart. A
            // copy is told and not refused: its record keeps the original's path.
            if (!isWhereItWasMade)
            {
                var original = await TheSessionAtAsync(before, record.Created).ConfigureAwait(false);

                notes.Add(original is SessionThere.Stands
                    ? $"This directory is a copy of the session at '{RecordText.Escape(before)}', which still exists. The two are now separate sessions, and the process named in the copied record may still be using the original. Its recorded purpose and history describe the original, not this copy: read them below before acting on them, and call {SessionToolSurface.ChangePurpose} to say what this copy is for."
                    : original is SessionThere.CannotBeAsked or SessionThere.CannotBeRead
                        ? $"This directory was moved, or it is a copy: its record said '{RecordText.Escape(before)}', and {(original is SessionThere.CannotBeRead ? "the record that is there now cannot be read" : "the drive or volume of that path cannot be reached now")}. If the original is still there, the two are now separate sessions, and the recorded purpose and history describe the original, not this copy: read them below before acting on them. The record now says '{location.FullPath}'."
                        : $"This directory was moved or renamed: its record said '{RecordText.Escape(before)}', and {(original is SessionThere.AnotherOne ? "another session is there now" : "there is no session there on this computer")}. The record has been repaired to '{location.FullPath}'.");

                // Told later, because the session's own log exists only once OpenAsync has opened
                // it.
                movedFrom = original is SessionThere.Gone or SessionThere.AnotherOne ? before : null;
            }

            // Why a session this process did not hold was last closed. An opening that no close
            // followed is written down by the open below.
            Statement<RecordedClose>? unrecorded = null;

            // First, because such a session's profile can be empty while its log speaks of a login.
            if (record.DestroyLeftUnfinished is { } unfinished)
            {
                notes.Add(ADestroyHasNotFinished(unfinished));
            }

            if (already is null && record.LastClose is { } lastClose)
            {
                notes.Add(LastClosed(lastClose));

                if (lastClose.Value.Cause is SessionCloseCause.Unrecorded)
                {
                    unrecorded = lastClose;
                }
            }

            // A Firefox, and a Chromium that acts as a phone or a tablet, start on a blank page
            // beside the session's tabs, so the resume starts the browser itself and says what came
            // back. See TabRestore and DeviceTabs.
            var startTheBrowser = BrowserConfiguration.IsFirefox(record.Browser) || DeviceTabs.Concern(record.Browser, requested.Run);

            if (!startTheBrowser)
            {
                notes.Add(WhatTheFirstBrowserCallReopens);
            }

            // Passed on as in an init.
            var held = claim;
            claim = null;

            var opened = await _opening.OpenAsync(
                call,
                location,
                new SessionLockRequest
                {
                    Browser = record.Browser,

                    // A new statement in the record and never added to the old text. Without one the
                    // newest stays, also one that somebody gave while this call waited.
                    Purpose = appended,
                    Entry = new SessionCall(SessionToolSurface.Resume, why),
                    Origin = record.Origin,
                },
                requested,
                createdHere,
                notes,
                held,
                cancellationToken,
                movedFrom,
                why,
                noticeGiven,
                unrecorded,
                startTheBrowser).ConfigureAwait(false);

            if (!opened.IsError)
            {
                connection.HeldBack.WentThrough(regretted);
            }

            return opened.IsError && hasClosedIt ? opened with { Text = opened.Text + ClosedBeforeTheReopening } : opened;
        }
        catch (SessionRecordException unreadable) when (hasClosedIt)
        {
            return new ToolOutcome(unreadable.Message + ClosedBeforeTheReopening, IsError: true);
        }
        finally
        {
            claim?.Dispose();
        }
    }

    /// <summary><c>browserai_close</c>: ends a session's browser and keeps the session.</summary>
    /// <remarks>
    /// Who may drive a session may close it, so one whose client went is taken over first. Nothing
    /// to close is an answer and no refusal. A session that another process holds is refused,
    /// because only its holder can close the browser.
    /// </remarks>
    private async Task<ToolOutcome> CloseAsync(CallerConnection connection, JsonObject? arguments, CancellationToken cancellationToken)
    {
        var location = Resolve(Required(arguments, SessionToolSurface.SessionParameter), SessionToolSurface.SessionParameter);
        var why = Why(arguments, SessionToolSurface.Close);

        var claimed = await _claims.ClaimAsync(SessionToolSurface.Close, why, location, connection, cutTheCloseShort: false, origin: null, cancellationToken).ConfigureAwait(false);

        if (claimed.Refusal is { } refused)
        {
            return new ToolOutcome(refused, IsError: true);
        }

        if (claimed.Live is not { } live)
        {
            return await NothingHereToCloseAsync(location, why).ConfigureAwait(false);
        }

        SessionToolLog.Why(live.Logger, SessionToolSurface.Close, why);

        long? row = null;
        var unrecorded = string.Empty;

        try
        {
            row = await live.Lock.AppendAsync(SessionToolSurface.Close, why).ConfigureAwait(false);
        }
        catch (SqliteException failure)
        {
            // The close goes on, as the idle one does, and its answer says that the log misses it.
            ProxyLog.LogEntryRefused(live.Logger, SessionToolSurface.Close, live.Location.FullPath, failure);
            unrecorded = SessionErrors.CloseIsNotInTheLog(live.Lock.Location.DataFile, failure.Message);
        }
        catch (ObjectDisposedException failure)
        {
            return new ToolOutcome(
                SessionErrors.SessionLogCouldNotBeWritten(SessionToolSurface.Close, live.Lock.Location.DataFile, failure.Message),
                IsError: true);
        }

        var settled = false;

        try
        {
            string answer;

            if (live.Closed is not null)
            {
                answer = await HowItWasClosedAsync(live, connection, cancellationToken).ConfigureAwait(false);
            }
            else if (live.Child.ChildHasGone)
            {
                // Recorded as the close. What is left of its job goes too, so that this session
                // blocks no reinstall.
                await live.RecordTheServerEndedAsync().ConfigureAwait(false);
                await live.EndTheChildAndLetTheBrowsersGoAsync().ConfigureAwait(false);
                answer = ServerHadAlreadyEnded;
            }
            else
            {
                answer = await live.CloseForTheAgentAsync(connection, why, cancellationToken).ConfigureAwait(false) switch
                {
                    AgentClose.Closed => ClosedByTheAgent,
                    AgentClose.NothingWasOpen => ClosedWithNoBrowserUp,
                    AgentClose.CapRanOut => ClosedWhenTheCapRanOut + AboutTheCapture(live),
                    AgentClose.ServerEnded => ClosedWhenTheServerEnded + AboutTheCapture(live),
                    AgentClose.Failed => ClosedWhenTheCloseFailed + AboutTheCapture(live),

                    // Another close got there first.
                    _ => await HowItWasClosedAsync(live, connection, cancellationToken).ConfigureAwait(false),
                };
            }

            if (row is { } written)
            {
                await live.Lock.SettleAsync(written, SessionStore.Successful, failure: null).ConfigureAwait(false);
            }

            settled = true;

            return new ToolOutcome(answer + unrecorded, IsError: false);
        }
        finally
        {
            if (!settled && row is { } left)
            {
                await live.Lock.SettleAsync(
                    left,
                    SessionStore.Failed,
                    Encoding.UTF8.GetBytes(TheCallerLeftTheClose(hadBegun: live.Closed is not null))).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// What <c>browserai_close</c> answers for a session that something else closed, once that close is over.
    /// </summary>
    /// <remarks>
    /// A session counts as closed from the moment its close begins, and only the browser's answer tells
    /// whether a login or the capture is on disk. A caller who was answered before that would read a file that
    /// is still being written.
    /// </remarks>
    private static async Task<string> HowItWasClosedAsync(LiveSession live, CallerConnection connection, CancellationToken cancellationToken)
    {
        if (live.CloseIsInFlight)
        {
            IdleLog.CloseWaitsForTheClose(live.Logger, live.Location.FullPath, SessionTimes.BrowserCloseCap);

            await live.WaitForTheCloseInFlightAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        // Read after the wait, which can have found that nothing confirmed the close. Nothing sets it back to
        // null.
        var closure = live.Closed!;

        return AlreadyClosed(CloseReasons.Of(closure, connection)) + (closure.Unconfirmed ? AboutTheCapture(live) : string.Empty);
    }

    /// <summary>
    /// What <c>browserai_close</c> answers for a session this process does not hold.
    /// </summary>
    private async Task<ToolOutcome> NothingHereToCloseAsync(SessionPath location, string why)
    {
        FoundRecord found;

        try
        {
            found = await SessionLock.LookForRecordAsync(location).ConfigureAwait(false);
        }
        catch (SessionRecordException failure)
        {
            return new ToolOutcome(failure.Message, IsError: true);
        }

        if (found.Record is not { } record)
        {
            return new ToolOutcome(NoSessionToRunOn(SessionToolSurface.Close, location, found), IsError: true);
        }

        var liveness = SessionLock.ProbeLiveness(location).State;

        if (liveness is SessionLiveness.Held)
        {
            return new ToolOutcome(SessionErrors.SessionHeldByAnotherBrowserAi(location.FullPath), IsError: true);
        }

        SessionToolLog.WhyForClosedSession(_logger, SessionToolSurface.Close, location.FullPath, why);

        // Only a session that nobody holds has a last close.
        var last = liveness is SessionLiveness.NotHeld && record.LastClose is { } close ? CloseReasons.Of(close) : null;

        return new ToolOutcome(NotOpenSoNothingToClose(location.FullPath, last), IsError: false);
    }

    private async Task<ToolOutcome> ListAsync(JsonObject? arguments)
    {
        var (root, prefix) = Subtree(Required(arguments, "directory"));
        var lines = new List<string>();
        var found = 0;

        // The index gives them by their key, which is a hash.
        var followed = (await _index.FollowUnderAsync(prefix).ConfigureAwait(false))
            .OrderBy(static entry => entry.Session?.FullPath, SessionPath.ByFolder)
            .ToList();
        var listed = followed
            .Where(static entry => entry.Session is not null && entry.Record is not null)
            .Select(static entry => (Session: entry.Session!, Record: entry.Record!))
            .ToList();

        // The sizes come from the background's measurement of the session folders, and the listing
        // walks nothing. It waits only when no measurement has weighed a session it names, and says
        // how old the sizes are when they are not fresh.
        var measured = listed.Count is 0
            ? null
            : await _folders.ForAsync([.. listed.Select(static item => item.Session)], SessionTimes.FolderSizesFreshFor).ConfigureAwait(false);

        foreach (var (session, record) in listed)
        {
            found++;
            var folder = measured?.ById(OpaqueId.Of(session.FullPath));
            var size = folder?.Bytes is { } bytes ? AtLeast(folder.Partly) + Megabytes(bytes) : "could not be measured";
            var output = folder is { Bytes: not null } ? OutputLine(folder.OutputBytes, folder.OutputFiles, folder.Partly) : "output: could not be measured";

            lines.Add(
                $"{session.FullPath}\n"
                + $"  browser: {record.Browser}   size on disk: {size}\n"
                + $"  created: {Stamp(record.Created)}   last used: {Stamp(record.LastUsed)}\n"
                + $"  {output}\n"
                + $"  {_standing.InUse(session, record)}\n"
                + (record.DestroyLeftUnfinished is { } unfinished && _standing.DestroyOf(session, record) is DestroyStands.CutOff
                    ? $"  NOTE: {ADestroyHasNotFinished(unfinished)}\n"
                    : string.Empty)
                + $"  {SessionErrors.Recorded(record.Purpose)}");
        }

        // A session whose record cannot be read is listed too, with the reason, because its folder
        // can hold a profile with logins. A folder that is gone, or holds no record, is no session
        // and stays out.
        foreach (var entry in followed)
        {
            if (entry is { Session: { } unread, Record: null, IsRemovable: false })
            {
                found++;
                lines.Add(
                    $"{unread.FullPath}\n"
                    + $"  its record could not be read: {entry.Problem}"
                    + (entry.State is SessionIndexEntryState.VolumeMissing ? string.Empty : $"\n  {_standing.InUse(unread, record: null)}"));
            }
        }

        var age = measured is null ? TimeSpan.Zero : _environment.Clock.GetUtcNow() - measured.MeasuredAt;
        var sizesAre = age > SessionTimes.FolderSizesFreshFor
            ? $"Sizes were measured {Age(age)} ago, and are being measured again.\n"
            : string.Empty;

        // An entry that another program has open does not say whose it is, so it can be one under this folder.
        var missed = followed.Count(static entry => entry.State is SessionIndexEntryState.EntryUnreadable);
        var incomplete = missed is 0
            ? string.Empty
            : $"BrowserAI could not read {(missed is 1 ? "1 entry" : $"{missed.ToString(CultureInfo.InvariantCulture)} entries")} of its own list of sessions just now, so a session can be missing here. Call {SessionToolSurface.List} again in a moment.";

        // Asked on the empty answer only, because a listing that found sessions has shown that the
        // folder is there. Nothing here is created, so no other message would tell a caller that
        // the drive letter is wrong. The path is known to be local by now, so this cannot wait on a
        // network.
        if (found is 0 && !Directory.Exists(root))
        {
            return new ToolOutcome(
                $"No BrowserAI sessions under '{root}' -- and there is no directory at '{root}' on this machine, so there could not be. "
                + "Check the path: a drive letter with nothing mounted on it and a directory that was never created both look like this from here. "
                + $"Call {SessionToolSurface.List} with a directory that exists to see the sessions beneath it, or {SessionToolSurface.Init} with an absolute path to create one.",
                IsError: false);
        }

        return found is 0
            ? new ToolOutcome(
                $"No BrowserAI sessions under '{root}'. Sessions live wherever a caller put them, and this tool reports only what is under the path you named.{(missed is 0 ? string.Empty : $" {incomplete}")}",
                IsError: false)
            : new ToolOutcome(
                $"{found.ToString(CultureInfo.InvariantCulture)} session(s) under '{root}':\n{sizesAre}{(missed is 0 ? string.Empty : $"{incomplete}\n")}\n" + string.Join("\n\n", lines),
                IsError: false);
    }

    /// <summary>What to look for when a session's record takes no more writes.</summary>
    private const string WhatStopsARecord =
        "The volume is full, the directory has become read-only, or the record has been damaged, and no call on this session will work until that is fixed.";

    /// <summary>
    /// Writes an open session's new purpose behind the entry of the call that gives it, or says why
    /// it could not.
    /// </summary>
    /// <remarks>
    /// The entry is written first, so when the purpose is refused the call is in the log all the
    /// same. That half of the work was done is why this is an answer and not a refusal in
    /// <c>SessionErrors</c>.
    /// </remarks>
    /// <param name="live">The session.</param>
    /// <param name="row">The call's entry, which is settled as failed when this is refused.</param>
    /// <param name="purpose">The new purpose.</param>
    /// <returns>The answer, or <c>null</c> when the purpose was written, and then the one it took the place of.</returns>
    private static async Task<(string? Refusal, string Previous)> PurposeRefusedAsync(LiveSession live, long row, string purpose)
    {
        try
        {
            return (null, await live.Lock.AppendPurposeAsync(purpose).ConfigureAwait(false));
        }
        catch (SqliteException refused)
        {
            var told = $"The purpose of '{live.Location.FullPath}' was NOT changed. It is still: {RecordText.OneLine(live.Lock.Record.Purpose)}\n"
                + $"This call is in the session's log, but the new purpose could not be written to '{live.Location.DataFile}' ({refused.Message}). {WhatStopsARecord}";

            await live.Lock.SettleAsync(row, SessionStore.Failed, Encoding.UTF8.GetBytes(told)).ConfigureAwait(false);

            return (told, live.Lock.Record.Purpose);
        }
    }

    private async Task<ToolOutcome> ChangePurposeAsync(CallerConnection connection, JsonObject? arguments)
    {
        var location = Resolve(Required(arguments, "session"), "session");
        var purpose = RecordText.Sanitise(Required(arguments, "purpose"));
        var why = Why(arguments, SessionToolSurface.ChangePurpose);

        var claimed = await _claims.ClaimAsync(SessionToolSurface.ChangePurpose, why, location, connection, cutTheCloseShort: false, origin: null, CancellationToken.None).ConfigureAwait(false);

        if (claimed.Refusal is { } refused)
        {
            return new ToolOutcome(refused, IsError: true);
        }

        if (claimed.Live is { } live)
        {
            // The row first and the statement second. A reader that comes between the two finds the
            // explanation before the change, and in the other order it would find a purpose that
            // nothing accounts for.
            var row = await live.Lock.AppendAsync(SessionToolSurface.ChangePurpose, why).ConfigureAwait(false);

            var (unchanged, replaced) = await PurposeRefusedAsync(live, row, purpose).ConfigureAwait(false);

            if (unchanged is not null)
            {
                return new ToolOutcome(unchanged, IsError: true);
            }

            await live.Lock.SettleAsync(row, SessionStore.Successful, failure: null).ConfigureAwait(false);

            var previous = RecordText.OneLine(replaced);

            SessionToolLog.Why(live.Logger, SessionToolSurface.ChangePurpose, why);
            SessionToolLog.PurposeChanged(_logger, location.FullPath, previous, purpose);

            return new ToolOutcome($"Purpose of '{location.FullPath}' is now: {purpose}\nIt was: {previous}", IsError: false);
        }

        var found = await SessionLock.LookForRecordAsync(location).ConfigureAwait(false);
        var recorded = found.Record
            ?? throw new SessionToolException(found.WhyNone(
                location,
                "there is no purpose to set and nothing was changed",
                $"'{location.FullPath}' has no '{SessionLayout.DataFileName}', so it is not a BrowserAI session and has no purpose to set. Nothing was changed."));

        // The new purpose and the call's entry go in together as the folder is taken, or neither does.
        var taken = await SessionLock.TryAcquireAsync(
            location,
            new SessionLockRequest
            {
                Browser = recorded.Browser,
                Purpose = purpose,
                Entry = new SessionCall(SessionToolSurface.ChangePurpose, why),
                Origin = claimed.Origin ?? recorded.Origin,
            },
            _logger).ConfigureAwait(false);

        if (taken.Acquired is not { } held)
        {
            return new ToolOutcome($"The purpose of '{location.FullPath}' was not changed. {taken.Message}", IsError: true);
        }

        held.ScopeTheCallersRecords();
        await held.SettleOpeningAsync(SessionStore.Successful, failure: null).ConfigureAwait(false);
        await held.DisposeAsync().ConfigureAwait(false);

        // The process log, because a closed session has no log of its own open. The line names the
        // folder, because it stands beside those of every other session.
        SessionToolLog.WhyForClosedSession(_logger, SessionToolSurface.ChangePurpose, location.FullPath, why);
        var previously = RecordText.OneLine(taken.Holder?.Purpose ?? recorded.Purpose);

        SessionToolLog.PurposeChanged(_logger, location.FullPath, previously, purpose);

        return new ToolOutcome(
            $"Purpose of '{location.FullPath}' is now: {purpose}\nIt was: {previously}\nThe session was not running, so it was updated in place and left closed.",
            IsError: false);
    }

    private static async Task<string?> ExistingAsync(SessionPath location)
    {
        SessionRecord? record;

        try
        {
            record = await SessionLock.ReadRecordAsync(location).ConfigureAwait(false);
        }
        catch (SessionRecordException failure)
        {
            return $"'{location.FullPath}' already holds something in the place of a session's record, and it cannot be read: {failure.Message} "
                + $"{SessionToolSurface.Init} will not overwrite a session record it does not understand.";
        }

        return record is null
            ? null
            : SessionErrors.SessionAlreadyExists(
                location.FullPath,
                record.Browser,
                record.Created,
                record.LastUsed,
                record.Purpose)
                + (record.DestroyLeftUnfinished is { } unfinished ? $" {ADestroyHasNotFinished(unfinished)}" : string.Empty);
    }

    /// <summary>
    /// Whether a path that a record carries names the folder the record was found in.
    /// </summary>
    /// <remarks>
    /// The record may have been written on another machine. A path this build would not have
    /// written is not this folder, and the caller then decides between a move and a copy.
    /// </remarks>
    private static bool SamePath(string recorded, SessionPath location) =>
        Located(recorded) is { } path && string.Equals(path.Key, location.Key, StringComparison.Ordinal);

    /// <summary>What is at the path a record names.</summary>
    private enum SessionThere
    {
        /// <summary>The same session, so the folder that was asked for is a copy of it.</summary>
        Stands,

        /// <summary>Another session, made or moved there since.</summary>
        AnotherOne,

        /// <summary>No session on this computer.</summary>
        Gone,

        /// <summary>A record that cannot be read or not even looked at, so nobody can say which session it is.</summary>
        CannotBeRead,

        /// <summary>The drive or the mounted volume of that path is away, so nobody can say.</summary>
        CannotBeAsked,
    }

    /// <summary>
    /// Whether the session that began with this origin still stands at the path its record names.
    /// </summary>
    /// <remarks>
    /// Whoever prepared a record chose its path, and a network path would make Windows sign in to
    /// that server. So only a path on a local volume is asked for. A folder there without a record
    /// is not the original.
    /// </remarks>
    private static async Task<SessionThere> TheSessionAtAsync(string recorded, DateTimeOffset created)
    {
        if (Located(recorded) is not { } path)
        {
            return SessionThere.Gone;
        }

        return VolumeIdentity.Of(path.FullPath).Kind switch
        {
            VolumeKind.NoSuchDrive => SessionThere.CannotBeAsked,
            VolumeKind.Local when File.Exists(path.DataFile) => await whoseIsItAsync().ConfigureAwait(false),
            VolumeKind.Local when await SessionIndex.VolumeThatIsAwayAsync(path.FullPath).ConfigureAwait(false) is not null => SessionThere.CannotBeAsked,
            VolumeKind.Local when !InstalledRevisions.IsMissing(path.DataFile) => SessionThere.CannotBeRead,
            _ => SessionThere.Gone,
        };

        async Task<SessionThere> whoseIsItAsync()
        {
            try
            {
                return await SessionLock.ReadRecordAsync(path).ConfigureAwait(false) is not { } there ? SessionThere.Gone
                    : there.Created == created ? SessionThere.Stands
                    : SessionThere.AnotherOne;
            }
            catch (SessionRecordException)
            {
                return SessionThere.CannotBeRead;
            }
        }
    }

    /// <summary>
    /// Whether this install has opened the session in a folder, or the one at the path its record
    /// names, from which a person then moved or copied it.
    /// </summary>
    private bool IsKnownHere(SessionPath location, string recorded) =>
        _index.Knows(location) || (Located(recorded) is { } path && _index.Knows(path));
}
