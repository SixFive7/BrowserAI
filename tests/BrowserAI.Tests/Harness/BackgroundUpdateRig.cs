// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using BrowserAI.Sessions;
using BrowserAI.Updates;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The background's update core with every seam a double and the clock a <see cref="ManualClock"/>:
/// nothing is started, nothing touches Velopack, and nothing waits on real time.
/// </summary>
/// <remarks>
/// Every double writes what it was asked into one ordered record, <see cref="Events"/>, so a test
/// can assert the order of the steps too. A step the core schedules runs when the clock moves, and
/// <see cref="Settle"/> runs everything that is due now.
/// </remarks>
internal sealed class BackgroundUpdateRig : IDisposable
{
    /// <summary>The pack id of the rig's install.</summary>
    public const string PackId = "BrowserAI.app";

    /// <summary>A pack id the rig's install does not have: the suite's own test pack.</summary>
    public const string OtherPackId = "BrowserAI.app.test";

    private readonly List<BackgroundUpdates> _built = [];

    public BackgroundUpdateRig()
    {
        // A day in, so that a moment before now lies after the epoch and times in a failure message
        // read as times.
        Clock.Advance(TimeSpan.FromDays(1));

        Client = new ScriptedBackgroundClient(Events);
        Relays = new ScriptedRelays(Events);
        Sessions = new ScriptedSessions(Events);
        Toasts = new RecordedToasts(Events);
    }

    /// <summary>The clock of every core this rig builds.</summary>
    public ManualClock Clock { get; } = new();

    /// <summary>What every double was asked, in order.</summary>
    public ConcurrentQueue<string> Events { get; } = new();

    public ScriptedBackgroundClient Client { get; }

    public ScriptedRelays Relays { get; }

    public ScriptedSessions Sessions { get; }

    /// <summary>
    /// The look for a program in the way, which finds nobody unless a test says otherwise.
    /// </summary>
    public ScriptedFolderLook Folder { get; } = new();

    public RecordedToasts Toasts { get; }

    public CapturingLoggerProvider Log { get; } = new();

    /// <summary>What the request to exit throws, if anything.</summary>
    public Exception? ExitFailure { get; set; }

    public int ExitRequests => Events.Count(entry => entry is "exit");

    public int ClientsBuilt { get; private set; }

    /// <summary>The install a core is built for: a release of the rig's pack.</summary>
    public UpdateInstall Install { get; set; } = new(true, PackId, "1.1.0");

    /// <summary>The source a core is built with: a folder, unless a test says otherwise.</summary>
    public UpdateSourceReading Source { get; set; } = UpdateSource.Read(ReleaseLayout.TestPackId, [UpdateSource.Argument, @"C:\BrowserAI-feed"]);

    /// <summary>The record of the last check: in memory, unless a test hands a file.</summary>
    public IUpdateCheckStamp Stamp { get; set; } = new MemoryCheckStamp();

    /// <summary>
    /// The record of the last try to install: in memory, unless a test hands a file. Every core
    /// this rig builds reads it, as every background of one data root does.
    /// </summary>
    public IUpdateTries Tries { get; set; } = new MemoryTries();

    /// <summary>A candidate of the rig's own pack.</summary>
    public static UpdateCandidate Candidate(string version, string? packId = PackId) => new()
    {
        Version = version,
        DeltaCount = 0,
        FullPackageSize = 1,
        PackId = packId,
    };

    /// <summary>Builds a core and starts it, then runs what is due now.</summary>
    /// <remarks>
    /// <paramref name="toasts"/> replaces <see cref="Toasts"/>, for a test that reads what Windows
    /// would have been asked. <paramref name="afterAnUpdate"/> is the start that Velopack makes
    /// after an update. <paramref name="relays"/> replaces <see cref="Relays"/>, for a test over the
    /// background's own roster.
    /// </remarks>
    public async Task<BackgroundUpdates> StartAsync(IUpdateToasts? toasts = null, bool afterAnUpdate = false, IUpdateRelays? relays = null)
    {
        var updates = Build(toasts, relays);
        await updates.StartAsync(afterAnUpdate);
        Settle();
        return updates;
    }

    /// <summary>Builds a core without starting it. The rig disposes it.</summary>
    public BackgroundUpdates Build(IUpdateToasts? toasts = null, IUpdateRelays? relays = null)
    {
        var updates = new BackgroundUpdates(
            Install,
            Source,
            _ =>
            {
                ClientsBuilt++;
                return Client;
            },
            Tries,
            relays ?? Relays,
            Sessions,
            Folder,
            toasts ?? Toasts,
            Stamp,
            begun => Events.Enqueue(begun ? "install begins" : "install came to nothing"),
            () =>
            {
                Events.Enqueue("exit");
                return ExitFailure is { } failure ? Task.FromException(failure) : Task.CompletedTask;
            },
            Clock,
            Log.CreateLogger("BrowserAI.Updates"));

        _built.Add(updates);
        return updates;
    }

    /// <summary>Runs everything the cores have made due by now.</summary>
    public void Settle() => Clock.Advance(TimeSpan.Zero);

    /// <summary>The recorded events that start with a prefix, in order.</summary>
    public List<string> EventsStartingWith(string prefix) =>
        [.. Events.Where(entry => entry.StartsWith(prefix, StringComparison.Ordinal))];

    /// <summary>Where an event first appears in the record, or -1.</summary>
    public int IndexOf(string entry) => Events.ToList().IndexOf(entry);

    public bool Logged(int eventId) => Log.Records.Any(record => record.EventId.Id == eventId);

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var updates in _built)
        {
            updates.Dispose();
        }

        Log.Dispose();
    }
}

/// <summary>
/// A Velopack client that offers what a test scripts and records what it is asked.
/// </summary>
internal sealed class ScriptedBackgroundClient(ConcurrentQueue<string> events) : IBackgroundUpdateClient
{
    /// <inheritdoc />
    public string ManifestUrl => @"C:\BrowserAI-feed\releases.win.json";

    /// <summary>What the next check offers.</summary>
    public UpdateCandidate? Offer { get; set; }

    /// <summary>What the packages directory holds that is above the installed version.</summary>
    public UpdateCandidate? StagedCandidate { get; set; }

    /// <summary>What a hand-over throws, if anything.</summary>
    public Exception? ApplyFailure { get; set; }

    /// <summary>What the deletion of a package throws, if anything; the package then stays.</summary>
    public Exception? DropFailure { get; set; }

    /// <summary>What a download throws, if anything; a download that throws leaves the packages directory as it was.</summary>
    public Exception? DownloadFailure { get; set; }

    public int Checks => events.Count(entry => entry is "check");

    /// <summary>
    /// Waits until this many checks have run, up to the suite's hang detector. A pass writes its
    /// record of the last check before it checks, so with a real file the check comes after the
    /// clock's advance has returned.
    /// </summary>
    public async Task ChecksReachAsync(int count)
    {
        using var deadline = new CancellationTokenSource(TestDefaults.InProcessHang);

        while (Checks < count)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(10), deadline.Token);
        }
    }

    public int Downloads => events.Count(entry => entry.StartsWith("download ", StringComparison.Ordinal));

    /// <summary>What a check throws, as a feed that is down does, or <see langword="null"/>.</summary>
    public Exception? CheckFailure { get; set; }

    /// <summary>
    /// Whether a check never answers and ignores its token, as Velopack's own check
    /// does once it has started.
    /// </summary>
    public bool CheckHangs { get; set; }

    /// <summary>
    /// Whether a download waits for the test: it reports through <see cref="ReportProgress"/> and
    /// ends at <see cref="FinishDownload"/> or when its token fires.
    /// </summary>
    public bool DownloadWaits { get; set; }

    private Action<int>? _progress;
    private TaskCompletionSource? _download;

    /// <summary>Reports progress, in percent, for the download that waits.</summary>
    public void ReportProgress(int percent) =>
        (_progress ?? throw new InvalidOperationException("No download is waiting."))(percent);

    /// <summary>Lets the download that waits finish.</summary>
    public void FinishDownload() =>
        _ = (_download ?? throw new InvalidOperationException("No download is waiting.")).TrySetResult();

    /// <summary>What happens while a check is made, if anything.</summary>
    public Action? DuringACheck { get; set; }

    /// <summary>The answer of the next checks, for a test that gives it later, or <see langword="null"/>.</summary>
    public TaskCompletionSource<UpdateCandidate?>? CheckWaits { get; set; }

    /// <inheritdoc />
    public Task<UpdateCandidate?> CheckAsync(CancellationToken cancellationToken)
    {
        events.Enqueue("check");
        DuringACheck?.Invoke();

        if (CheckFailure is { } failure)
        {
            return Task.FromException<UpdateCandidate?>(failure);
        }

        return CheckHangs ? new TaskCompletionSource<UpdateCandidate?>().Task : CheckWaits?.Task ?? Task.FromResult(Offer);
    }

    /// <inheritdoc />
    public Task DownloadAsync(UpdateCandidate candidate, Action<int> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(progress);

        events.Enqueue($"download {candidate.Version}");

        if (DownloadFailure is { } failure)
        {
            return Task.FromException(failure);
        }

        if (DownloadWaits)
        {
            return WaitForTheArmAsync(candidate, progress, cancellationToken);
        }

        progress(100);
        StagedCandidate = candidate;
        return Task.CompletedTask;
    }

    /// <summary>
    /// A download that moves only when the test says so. It ends cancelled when its token fires
    /// first.
    /// </summary>
    private async Task WaitForTheArmAsync(UpdateCandidate candidate, Action<int> progress, CancellationToken cancellationToken)
    {
        var finished = new TaskCompletionSource();
        _progress = progress;
        _download = finished;

        using (cancellationToken.Register(() => finished.TrySetCanceled(cancellationToken)))
        {
            await finished.Task;
        }

        StagedCandidate = candidate;
    }

    /// <summary>What a look at the packages directory throws, if anything.</summary>
    public Exception? StagedFailure { get; set; }

    /// <inheritdoc />
    public UpdateCandidate? Staged() => StagedFailure is { } failure ? throw failure : StagedCandidate;

    /// <inheritdoc />
    public void ApplyAndRestartAfterThisProcessExits(UpdateCandidate candidate, IReadOnlyList<string> restartArguments)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(restartArguments);

        if (ApplyFailure is { } failure)
        {
            throw failure;
        }

        events.Enqueue($"apply {candidate.Version} with [{string.Join(' ', restartArguments)}]");
    }

    /// <inheritdoc />
    public Task DropAsync(UpdateCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        events.Enqueue($"drop {candidate.Version}");

        if (DropFailure is { } failure)
        {
            return Task.FromException(failure);
        }

        StagedCandidate = null;
        return Task.CompletedTask;
    }
}

/// <summary>Relays that a test lists and answers for, which record what they are told.</summary>
internal sealed class ScriptedRelays(ConcurrentQueue<string> events) : IUpdateRelays
{
    private readonly Lock _gate = new();
    private readonly List<RelayState> _listed = [];
    private readonly Dictionary<string, TaskCompletionSource<RelayReadiness>> _waiting = [with(StringComparer.Ordinal)];
    private int _namedReads;

    /// <summary>
    /// How a relay answers whether it is ready to end: at once, or <see langword="null"/> for no
    /// answer until <see cref="AnswerLater"/>.
    /// </summary>
    public Func<string, RelayReadiness?> Answer { get; set; } = _ => null;

    /// <summary>Whether an app is connecting: its greeting is being answered and nobody can ask it anything yet.</summary>
    public bool Connecting { get; set; }

    /// <summary>Whether a new relay is refused, because an update installs.</summary>
    public bool ClosedToNewcomers { get; private set; }

    /// <summary>What happens right before new relays are refused, if anything.</summary>
    public Action? BeforeItCloses { get; set; }

    /// <summary>Lists a relay as connected, in place of one with the same id.</summary>
    public void Connect(RelayState relay)
    {
        lock (_gate)
        {
            _ = _listed.RemoveAll(listed => listed.Id == relay.Id);
            _listed.Add(relay);
        }
    }

    public void Disconnect(string id)
    {
        lock (_gate)
        {
            _ = _listed.RemoveAll(listed => listed.Id == id);
        }
    }

    /// <summary>Answers a question a relay left waiting, and returns whether one was.</summary>
    public bool AnswerLater(string id, RelayReadiness answer)
    {
        TaskCompletionSource<RelayReadiness>? waiting;

        lock (_gate)
        {
            _ = _waiting.Remove(id, out waiting);
        }

        return waiting?.TrySetResult(answer) ?? false;
    }

    /// <summary>What a read of the relays throws, if anything.</summary>
    public Exception? ConnectedFailure { get; set; }

    /// <summary>What a call off throws, if anything.</summary>
    public Exception? CallOffFailure { get; set; }

    /// <summary>What ending the relays throws, if anything.</summary>
    public Exception? EndFailure { get; set; }

    /// <summary>What ending the relays waits for, if anything.</summary>
    public TaskCompletionSource? EndWaits { get; set; }

    /// <inheritdoc />
    public IReadOnlyList<RelayState> Connected()
    {
        if (ConnectedFailure is { } failure)
        {
            throw failure;
        }

        lock (_gate)
        {
            return [.. _listed];
        }
    }

    /// <summary>
    /// What <see cref="Conversations"/> gives, or <see langword="null"/> for every relay listed. A relay that dials
    /// again is listed once for each connection, and is one conversation.
    /// </summary>
    public IReadOnlyList<RelayState>? OnceEach { get; set; }

    /// <inheritdoc />
    public IReadOnlyList<RelayState> Conversations() => OnceEach ?? Connected();

    /// <summary>
    /// What <see cref="ConnectedWithNamesAsync"/> gives a relay, by its id, as a background
    /// that read its client's records would: its conversation, its name and its window.
    /// </summary>
    public ConcurrentDictionary<string, (string? Conversation, ConversationName? Label, ClientWindow? Window)> Names { get; } = new(StringComparer.Ordinal);

    /// <summary>How many times the core asked for the relays with their names, which is a read of every client's records.</summary>
    public int NamedReads => Volatile.Read(ref _namedReads);

    /// <inheritdoc />
    /// <remarks>
    /// The interface has a default for this member. Under another name this would implement
    /// nothing, and the core would read relays without names.
    /// </remarks>
    public Task<IReadOnlyList<RelayState>> ConnectedWithNamesAsync()
    {
        _ = Interlocked.Increment(ref _namedReads);

        lock (_gate)
        {
            IReadOnlyList<RelayState> named =
            [
                .. _listed.Select(relay => Names.TryGetValue(relay.Id, out var name)
                    ? relay with { Conversation = name.Conversation, Label = name.Label, Window = name.Window }
                    : relay),
            ];

            return Task.FromResult(named);
        }
    }

    /// <inheritdoc />
    public Task<RelayReadiness> AskReadyToEndAsync(string relay, string version, CancellationToken cancellationToken)
    {
        events.Enqueue($"ask {relay} {version}");

        if (Answer(relay) is { } now)
        {
            return Task.FromResult(now);
        }

        var later = new TaskCompletionSource<RelayReadiness>();

        lock (_gate)
        {
            _waiting[relay] = later;
        }

        return later.Task;
    }

    /// <inheritdoc />
    public bool TryCloseToNewcomers(IReadOnlyCollection<string>? agreed)
    {
        BeforeItCloses?.Invoke();

        lock (_gate)
        {
            if (agreed is not null && (Connecting || _listed.Any(relay => !agreed.Contains(relay.Id))))
            {
                return false;
            }

            return ClosedToNewcomers = true;
        }
    }

    /// <inheritdoc />
    public void OpenToNewcomers() => ClosedToNewcomers = false;

    /// <inheritdoc />
    public void CallOff(string version)
    {
        events.Enqueue($"call off {version}");

        if (CallOffFailure is { } failure)
        {
            throw failure;
        }
    }

    /// <inheritdoc />
    public Task EndAllAsync(string version, bool now, CancellationToken cancellationToken)
    {
        events.Enqueue(now ? $"end relays now {version}" : $"end relays {version}");
        return EndFailure is { } failure ? Task.FromException(failure) : EndWaits?.Task ?? Task.CompletedTask;
    }
}

/// <summary>Sessions that a test lists, which record that they were closed.</summary>
internal sealed class ScriptedSessions(ConcurrentQueue<string> events) : IUpdateSessions
{
    private readonly Lock _gate = new();
    private readonly List<SessionCountdown> _listed = [];

    public void Open(string directory, string? purpose, bool visible, DateTimeOffset? closesAt, bool browserIsOpen = true)
    {
        lock (_gate)
        {
            // The core reads no activity, so none is made up for it.
            _listed.Add(new SessionCountdown(directory, purpose, visible, closesAt, LastActivity: default, browserIsOpen));
        }
    }

    /// <summary>Takes a session whose close is over off the list. The core is not told.</summary>
    public void Closed(string directory)
    {
        lock (_gate)
        {
            _ = _listed.RemoveAll(listed => listed.Directory == directory);
        }
    }

    /// <summary>Says how many calls run.</summary>
    public Func<int> CallsThatRun { get; set; } = static () => 0;

    /// <inheritdoc />
    public int RunningCalls => CallsThatRun();

    /// <summary>What a read of the sessions throws, if anything.</summary>
    public Exception? CountdownsFailure { get; set; }

    /// <summary>What closing the sessions throws, if anything.</summary>
    public Exception? CloseFailure { get; set; }

    /// <summary>Whether a session may open: not from the close of all on, until the core calls the install off.</summary>
    public bool MayOpen { get; private set; } = true;

    /// <summary>What closing the sessions waits for, if anything. Until then they are listed as closing.</summary>
    public TaskCompletionSource? CloseWaits { get; set; }

    /// <inheritdoc />
    public IReadOnlyList<SessionCountdown> Countdowns()
    {
        if (CountdownsFailure is { } failure)
        {
            throw failure;
        }

        lock (_gate)
        {
            return [.. _listed];
        }
    }

    /// <inheritdoc />
    public Task CloseAllAsync(CancellationToken cancellationToken)
    {
        events.Enqueue("close sessions");
        MayOpen = false;

        if (CloseWaits is { Task.IsCompleted: false } waits)
        {
            lock (_gate)
            {
                List<SessionCountdown> closing = [.. _listed.Select(static listed => listed with { Closing = true, BrowserIsOpen = true })];

                _listed.Clear();
                _listed.AddRange(closing);
            }

            return overAsync(waits.Task);
        }

        clear();
        return CloseFailure is { } failure ? Task.FromException(failure) : Task.CompletedTask;

        async Task overAsync(Task close)
        {
            await close;
            clear();
        }

        void clear()
        {
            lock (_gate)
            {
                _listed.Clear();
            }
        }
    }

    /// <inheritdoc />
    public void OpenAgain() => MayOpen = true;
}

/// <summary>Toasts that are recorded and never shown.</summary>
internal sealed class RecordedToasts(ConcurrentQueue<string> events) : IUpdateToasts
{
    /// <inheritdoc />
    public Task HeldAsync(string version) => Record($"toast ready {version}");

    /// <inheritdoc />
    public Task InstallingAsync(string version) => Record($"toast installing {version}");

    /// <inheritdoc />
    public Task InstalledAsync(string version) => Record($"toast installed {version}");

    /// <inheritdoc />
    public Task FailedAsync(string version) => Record($"toast failed {version}");

    /// <inheritdoc />
    /// <remarks>
    /// Recorded as <c>reconnects</c> and not as a toast, because nothing is shown for it.
    /// </remarks>
    public Task EndingAsync(string version, IReadOnlyList<RelayReconnect> needs) =>
        Record($"reconnects {version} [{string.Join(' ', needs)}]");

    private Task Record(string line)
    {
        events.Enqueue(line);
        return Task.CompletedTask;
    }
}

/// <summary>
/// A look over the program folder that finds what the test scripts. It writes nothing into the
/// rig's record, because no order depends on it.
/// </summary>
internal sealed class ScriptedFolderLook : IInstallFolderLook
{
    public ProgramInTheWay? InTheWay { get; set; }

    /// <summary>The folder of a session it finds in the program folder, if any.</summary>
    public string? Session { get; set; }

    /// <summary>Whether the look for a program gets to its end.</summary>
    public bool Finishes { get; set; } = true;

    /// <summary>What the look for a program fails with, if anything.</summary>
    public Exception? Failure { get; set; }

    /// <summary>Whether the disk is so slow that neither look gives an answer.</summary>
    public bool NeverAnswers { get; set; }

    /// <summary>
    /// The task of the look for a program, for a test that ends it itself or never, or <see langword="null"/>.
    /// </summary>
    public TaskCompletionSource<InstallFolderReading>? Waits { get; set; }

    /// <summary>What happens while the look for a program is made, if anything.</summary>
    public Action? During { get; set; }

    /// <summary>How often it looked for a program.</summary>
    public int Looks { get; private set; }

    public CancellationToken Token { get; private set; }

    /// <inheritdoc />
    public Task<InstallFolderReading> LookForASessionAsync(CancellationToken cancellationToken) =>
        NeverAnswers ? new TaskCompletionSource<InstallFolderReading>().Task
            : Task.FromResult(Session is null ? InstallFolderReading.Clear : new InstallFolderReading(Program: null, Session, Finished: false));

    /// <inheritdoc />
    public Task<InstallFolderReading> LookForAProgramAsync(CancellationToken cancellationToken)
    {
        Looks++;
        Token = cancellationToken;
        During?.Invoke();

        return NeverAnswers ? new TaskCompletionSource<InstallFolderReading>().Task
            : Failure is { } failure ? Task.FromException<InstallFolderReading>(failure)
            : Waits is { } waits ? waits.Task
            : Task.FromResult(new InstallFolderReading(InTheWay, Session: null, Finishes));
    }
}

internal sealed class MemoryCheckStamp : IUpdateCheckStamp
{
    /// <inheritdoc />
    public string Where => "memory";

    public UpdateCheckStampReading Reading { get; set; }

    /// <inheritdoc />
    public Task<UpdateCheckStampReading> ReadAsync() => Task.FromResult(Reading);

    /// <inheritdoc />
    public Task WriteAsync(DateTimeOffset at)
    {
        Reading = new UpdateCheckStampReading(at, null);
        return Task.CompletedTask;
    }
}

internal sealed class MemoryTries : IUpdateTries
{
    /// <inheritdoc />
    public string Where => "memory";

    public UpdateTriesReading Reading { get; set; }

    /// <summary>What a write throws, if anything. The record then stays as it was.</summary>
    public Exception? WriteFailure { get; set; }

    /// <inheritdoc />
    public Task<UpdateTriesReading> ReadAsync() => Task.FromResult(Reading);

    /// <inheritdoc />
    public Task WriteAsync(UpdateTry made)
    {
        if (WriteFailure is { } failure)
        {
            return Task.FromException(failure);
        }

        Reading = new UpdateTriesReading(made, null);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task ForgetAsync()
    {
        Reading = default;
        return Task.CompletedTask;
    }
}
