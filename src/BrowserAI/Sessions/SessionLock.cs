// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Hosting;
using BrowserAI.Runtime;
using BrowserAI.Storage;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Sessions;

/// <summary>Ownership of one session directory: the open handle on <c>browserai.lock</c>, and the <c>browserai.data</c> store that says what the session has done.</summary>
/// <remarks>
/// <para>
/// Taking a directory never waits for its holder. It answers at once who has it and what for, because only
/// the calling model knows whether waiting is worth it.
/// </para>
/// <para>
/// A probe in front of the per-directory gate may answer "held", because a sharing violation is Windows' own
/// answer. It may never answer "free": everything else goes through the gate. Without the gate two processes
/// that both retry the rename of the lock file would decide between them who owns the directory.
/// </para>
/// <para>
/// Tool calls on one session arrive at the same time, and nothing above this class puts them in a row. Every
/// writer and both ways of releasing take <see cref="_inProcess"/>, only to read <see cref="_disposed"/> and
/// to hand their work to the store's thread. They await it outside, so a statement that waits for the disk
/// holds nobody else up.
/// </para>
/// </remarks>
internal sealed class SessionLock : IAsyncDisposable
{
    /// <summary>Orders writers and the release. <see cref="TryHandOver"/> reads <see cref="_disposed"/> and hands a writer's work to the store's thread inside this lock.</summary>
    /// <remarks>
    /// So a writer that saw the session open is in the queue ahead of the store's close, and one that comes later
    /// is refused. Checking <see cref="_disposed"/> outside the lock would let the close come between the check
    /// and the write.
    /// </remarks>
    private readonly Lock _inProcess = new();

    private readonly MachineMutex _gate;
    private readonly LockFileHold _hold;
    private readonly SessionStore _store;
    private readonly IDisposable? _logScope;
    private IDisposable? _callerScope;
    private long _opening;
    private int _disposed;
    private volatile SessionRecord _record;

    private SessionLock(
        SessionPath location,
        MachineMutex gate,
        LockFileHold hold,
        SessionStore store,
        SessionRecord record,
        long opening,
        bool gateWasAbandoned,
        ILogger logger)
    {
        _opening = opening;
        Location = location;
        _gate = gate;
        _hold = hold;
        _store = store;
        _record = record;
        GateWasAbandoned = gateWasAbandoned;
        Logger = logger;

        // Covers the records of the acquisition itself; the caller begins a scope of its own.
        _logScope = logger.BeginScope($"session={location.FullPath}");
    }

    /// <summary>Puts this session on every log record the calling flow writes until the lock is let go. A second call does nothing.</summary>
    /// <remarks>The scope of the constructor does not reach the caller: it lives in an <c>AsyncLocal</c>, and what an asynchronous method sets there is gone when it returns.</remarks>
    public void ScopeTheCallersRecords()
    {
        var scope = Logger.BeginScope($"session={Location.FullPath}");

        if (Interlocked.CompareExchange(ref _callerScope, scope, null) is not null)
        {
            scope?.Dispose();
        }
    }

    /// <summary>The directory this lock owns.</summary>
    public SessionPath Location { get; }

    /// <summary>The logger this lock's own records go to. For a writer without a caller, such as the idle close, which runs on a timer.</summary>
    public ILogger Logger { get; }

    /// <summary>The record as it stood when this lock last wrote a statement. A log row does not refresh it.</summary>
    public SessionRecord Record => _record;

    /// <summary>Whether a previous process died while it was taking this directory, so that what it wrote may be incomplete.</summary>
    public bool GateWasAbandoned { get; }

    /// <summary>Takes the directory, or says who has it, immediately either way.</summary>
    /// <param name="location">The session directory.</param>
    /// <param name="request">Browser and purpose for the new record.</param>
    /// <param name="logger">Where the acquisition is recorded.</param>
    /// <returns>The outcome, and the lock or a sentence for the caller.</returns>
    public static async Task<SessionLockResult> TryAcquireAsync(SessionPath location, SessionLockRequest request, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(logger);

        if (!Directory.Exists(location.FullPath))
        {
            return new SessionLockResult(
                SessionLockOutcome.DirectoryMissing,
                $"'{location.FullPath}' does not exist. A session directory is created by BrowserAI, never assumed: create the directory, or name one that is already a session.");
        }

        // Before anything is written: a directory of the old format must not get a second lock file beside its own.
        if (SessionLayout.OldFormatRefusal(location) is { } notThisFormat)
        {
            return new SessionLockResult(SessionLockOutcome.NotThisFormat, notThisFormat);
        }

        // In front of the gate and never instead of it.
        if (await ProbeForHolderAsync(location, logger).ConfigureAwait(false) is { } refusal)
        {
            return refusal;
        }

        return await InsideTheGateAsync(
            location,
            logger,
            (gate, gateWasAbandoned) => TakeOrReportAsync(location, request, logger, gate, gateWasAbandoned)).ConfigureAwait(false);
    }

    /// <summary>Takes a directory that holds a session without writing into it, so that <c>browserai_destroy</c> can free room on a full volume.</summary>
    /// <remarks>
    /// <para>
    /// Only for a destroy: a session that is opened to be used has to be recorded. The checks are the same as in
    /// <see cref="TryAcquireAsync"/>: it runs inside the gate, holds the lock file, and reads the whole record,
    /// so a directory that only looks like a session is never handed to a delete.
    /// </para>
    /// <para>While it is held, the lock file still names the previous holder, and no row can be added.</para>
    /// </remarks>
    /// <param name="location">The session directory.</param>
    /// <param name="logger">Where the take is recorded.</param>
    /// <param name="origin">The <see cref="SessionRecord.Origin"/> of the session the caller means, as in <see cref="SessionLockRequest.Origin"/>. Empty for a record in which nothing was recorded.</param>
    /// <param name="file">The <see cref="SessionRecord.FileId"/> the caller means, or <see langword="null"/> when it means whatever is there. It can be known of a record that cannot be read.</param>
    /// <returns>The outcome, and the lock or a sentence for the caller.</returns>
    public static async Task<SessionLockResult> TryTakeWithoutWritingAsync(SessionPath location, ILogger logger, string? origin = null, string? file = null)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(logger);

        if (SessionLayout.OldFormatRefusal(location) is { } notThisFormat)
        {
            return new SessionLockResult(SessionLockOutcome.NotThisFormat, notThisFormat);
        }

        return await InsideTheGateAsync(
            location,
            logger,
            (gate, gateWasAbandoned) => TakeAsItStandsAsync(location, logger, origin, file, gate, gateWasAbandoned)).ConfigureAwait(false);
    }

    /// <summary>Runs one way of taking a directory inside its gate.</summary>
    /// <param name="location">The session directory.</param>
    /// <param name="logger">Where the acquisition is recorded.</param>
    /// <param name="take">The take, handed the gate and whether it was found abandoned. A lock it returns owns the gate from then on.</param>
    /// <returns>What <paramref name="take"/> answered, or why it was never asked.</returns>
    private static async Task<SessionLockResult> InsideTheGateAsync(SessionPath location, ILogger logger, Func<MachineMutex, bool, Task<SessionLockResult>> take)
    {
        MachineMutex? gate = null;

        try
        {
            if (!MachineMutex.TryCreate(location.MutexName, out gate, out var refused))
            {
                // No fallback to a "Local\" mutex: that one succeeds and protects nothing between two logon sessions, so
                // two BrowserAIs could open one browser profile and never notice.
                SessionLog.NoMachineWideLock(logger, location.MutexName, refused);

                return new SessionLockResult(
                    SessionLockOutcome.Refused,
                    refused is LockNotOursException
                        ? SessionErrors.LockNotOurs(location.FullPath, location.MutexName, refused.Message)
                        : SessionErrors.NoMachineWideLock(location.FullPath, location.MutexName, refused.Message));
            }

            var held = await gate.HoldAsync(LockScopes.PerDirectoryGate).ConfigureAwait(false);

            try
            {
                if (held.Acquisition is MutexAcquisition.NotAcquired)
                {
                    return new SessionLockResult(
                        SessionLockOutcome.Busy,
                        $"'{location.FullPath}' is being opened or closed by another BrowserAI, and the queue for it did not clear within {LockScopes.PerDirectoryGate.TotalSeconds.ToString(CultureInfo.InvariantCulture)} seconds. " +
                        "Only processes trying to TAKE this directory queue here -- one that merely wanted to know who holds it would already have been told -- so either a process is wedged inside create-or-take, or more BrowserAI processes are opening this one directory at once than the queue can serve. Nothing was changed. " +
                        "One of them has to finish or end first. Call again after that, or give this session a directory of its own, which is the arrangement this design expects and which never queues at all.");
                }

                if (held.Acquisition is MutexAcquisition.AcquiredAbandoned)
                {
                    // The mutex was acquired. A previous holder died while taking this directory; refusing over that would
                    // block the directory for good.
                    SessionLog.GateWasAbandoned(logger, location.MutexName, location.FullPath);
                }

                var result = await take(gate, held.Acquisition is MutexAcquisition.AcquiredAbandoned).ConfigureAwait(false);

                if (result.Taken)
                {
                    // The lock owns the gate from here on, and disposes it.
                    gate = null;
                }

                return result;
            }
            finally
            {
                // Held only while the directory is taken, a few milliseconds.
                await held.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            gate?.Dispose();
        }
    }

    /// <summary>Appends one <c>in-flight</c> row and answers with its id.</summary>
    /// <remarks>
    /// Call it before the call is forwarded, so that a call that hangs or kills the process has left its row. When
    /// the row cannot be written the call must not be forwarded: a gap in the log that nobody is told about is
    /// worse than a refusal.
    /// </remarks>
    /// <exception cref="SqliteException">The row could not be written.</exception>
    /// <exception cref="ObjectDisposedException">This lock has been released.</exception>
    public async Task<long> AppendAsync(string tool, string why)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(why);

        var at = SessionRecordReader.Stamp(DateTimeOffset.Now);
        var named = RecordText.Sanitise(tool);
        var said = RecordText.Sanitise(why);

        return await WriteAsync(store => store.AppendLog(at, named, said, SessionStore.InFlight)).ConfigureAwait(false);
    }

    /// <summary>Settles a row that was written before its call was forwarded. It never fails, or bookkeeping would replace the answer the caller is waiting for.</summary>
    /// <remarks>Dropped when the session has gone meanwhile, as a destroy during a call does.</remarks>
    /// <param name="id">The row from <see cref="AppendAsync"/>.</param>
    /// <param name="outcome"><see cref="SessionStore.Successful"/>, <see cref="SessionStore.Failed"/> or <see cref="SessionStore.HeldBack"/>.</param>
    /// <param name="failure">Why it failed, or what a held-back call was told. <see langword="null"/> for a success: the answer itself is not kept.</param>
    /// <returns>The settle.</returns>
    public async Task SettleAsync(long id, string outcome, byte[]? failure)
    {
        var at = SessionRecordReader.Stamp(DateTimeOffset.Now);

        if (TryHandOver(store => store.Settle(id, outcome, at, failure)) is not { } settled)
        {
            return;
        }

        try
        {
            if (!await settled.ConfigureAwait(false))
            {
                SessionLog.OutcomeLanded(Logger, id, Location.FullPath);
            }
        }
        catch (SqliteException refused)
        {
            // The answer is already on its way. The row will read as "no answer was recorded".
            SessionLog.OutcomeNotRecorded(Logger, id, Location.FullPath, refused);
        }
    }

    /// <summary>Settles the row the acquisition itself wrote, once, whichever way the opening call ended. It never fails.</summary>
    /// <remarks>That row is written before the browser starts, so without this a session whose browser never started would read as a call still running.</remarks>
    public Task SettleOpeningAsync(string outcome, byte[]? failure)
    {
        var id = Interlocked.Exchange(ref _opening, 0);

        return id is 0 ? Task.CompletedTask : SettleAsync(id, outcome, failure);
    }

    /// <summary>Says what this session is now for, by adding a statement. The newest one holds.</summary>
    /// <param name="purpose">What the session is for, sanitised by the caller.</param>
    /// <returns>The purpose it took the place of.</returns>
    /// <exception cref="SqliteException">The statement could not be written.</exception>
    /// <exception cref="ObjectDisposedException">This lock has been released.</exception>
    public async Task<string> AppendPurposeAsync(string purpose)
    {
        ArgumentNullException.ThrowIfNull(purpose);

        var statement = new StoredStatement(RecordFields.Purpose, SessionRecordReader.Stamp(DateTimeOffset.Now), purpose);

        return await WriteAsync(store =>
        {
            // Read in the work item itself: another change can have been handed over before this one.
            var before = _record.Purpose;

            _record = WrittenAndRead(store, opened => opened.Append(statement));

            return before;
        }).ConfigureAwait(false);
    }

    /// <summary>Reads the record again, for an answer that tells of the calls since the last statement: <see cref="Record"/> knows nothing of those.</summary>
    /// <exception cref="SqliteException">The record could not be read.</exception>
    /// <exception cref="ObjectDisposedException">This lock has been released.</exception>
    public Task ReadAgainAsync() => WriteAsync(store => _record = SessionRecordReader.Read(store));

    /// <summary>Adds one <c>opened</c>, <c>closed</c> or <c>destroyBegun</c> statement, also when it says the same as the last.</summary>
    /// <exception cref="SqliteException">The statement could not be written.</exception>
    /// <exception cref="ObjectDisposedException">This lock has been released.</exception>
    public Task AppendLifecycleAsync(string field, string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (field is not (RecordFields.Opened or RecordFields.Closed or RecordFields.DestroyBegun))
        {
            throw new ArgumentException($"'{field}' is not a lifecycle field.", nameof(field));
        }

        return AppendStatementAsync(new StoredStatement(field, SessionRecordReader.Stamp(DateTimeOffset.Now), value));
    }

    /// <summary>Records a close: the statement, and a settled log row when <paramref name="why"/> is given.</summary>
    /// <remarks>One work item, handed over before this returns its task. So a caller that cannot await it, such as the end of a browser, still has it in the queue ahead of the release.</remarks>
    /// <param name="closed">The <c>closed</c> statement's value.</param>
    /// <param name="why">The log row's <c>why</c>, or <see langword="null"/> for a close that a call of its own already stands for.</param>
    /// <returns>The close, written and read back.</returns>
    /// <exception cref="SqliteException">The close could not be written.</exception>
    /// <exception cref="ObjectDisposedException">This lock has been released.</exception>
    public async Task RecordCloseAsync(string closed, string? why)
    {
        ArgumentNullException.ThrowIfNull(closed);

        var at = SessionRecordReader.Stamp(DateTimeOffset.Now);
        var said = why is null ? null : RecordText.Sanitise(why);

        await WriteAndReadAsync(store =>
        {
            store.Append(new StoredStatement(RecordFields.Closed, at, closed));

            if (said is not null)
            {
                var row = store.AppendLog(at, CloseReasons.LogRowTool, said, SessionStore.InFlight);

                _ = store.Settle(row, SessionStore.Successful, at, failure: null);
            }
        }).ConfigureAwait(false);
    }

    /// <summary>Records the settings this run uses, when they differ from the newest ones recorded.</summary>
    /// <remarks>The comparison is in the same work item as the statement, so two of these cannot both write it.</remarks>
    /// <param name="value">The JSON of the run's <see cref="SessionRunSettings"/>.</param>
    /// <returns>Whether a statement was added.</returns>
    /// <exception cref="SqliteException">The statement could not be written.</exception>
    /// <exception cref="ObjectDisposedException">This lock has been released.</exception>
    public async Task<bool> AppendSettingsAsync(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var at = SessionRecordReader.Stamp(DateTimeOffset.Now);

        return await WriteAsync(store =>
        {
            if (_record.SettingsHistory is [.., var newest] && string.Equals(newest.Value, value, StringComparison.Ordinal))
            {
                return false;
            }

            _record = WrittenAndRead(store, opened => opened.Append(new StoredStatement(RecordFields.Settings, at, value)));

            return true;
        }).ConfigureAwait(false);
    }

    /// <summary>Writes one statement and reads the record again after it.</summary>
    private Task<SessionRecord> AppendStatementAsync(StoredStatement statement) =>
        WriteAndReadAsync(store => store.Append(statement));

    /// <summary>Writes into the record and reads it again.</summary>
    private Task<SessionRecord> WriteAndReadAsync(Action<SessionStoreConnection> write) =>
        WriteAsync(store => _record = WrittenAndRead(store, write));

    /// <summary>The record after a write, or an exception and the record as it was.</summary>
    /// <remarks>
    /// One transaction, so that a write whose record cannot be read again is undone. The caller hears that nothing
    /// was changed, and a record past the sizes a reader accepts could not even be destroyed.
    /// </remarks>
    private static SessionRecord WrittenAndRead(SessionStoreConnection store, Action<SessionStoreConnection> write) =>
        store.InOneTransaction(() =>
        {
            write(store);

            return SessionRecordReader.Read(store);
        });

    /// <summary>Hands one writer's work to the store's thread before this returns its task, and awaits it outside <see cref="_inProcess"/>.</summary>
    /// <exception cref="SqliteException">The work could not be written.</exception>
    /// <exception cref="ObjectDisposedException">This lock has been released.</exception>
    private async Task<T> WriteAsync<T>(Func<SessionStoreConnection, T> work)
    {
        var handedOver = TryHandOver(work);

        ObjectDisposedException.ThrowIf(handedOver is null, this);

        return await handedOver.ConfigureAwait(false);
    }

    /// <summary>The one place where work goes to the store's thread, or <see langword="null"/> once this lock is being released. See <see cref="_inProcess"/>.</summary>
    private Task<T>? TryHandOver<T>(Func<SessionStoreConnection, T> work)
    {
        lock (_inProcess)
        {
            return _disposed is 0 ? _store.RunAsync(work) : null;
        }
    }

    /// <summary>Releases the directory and deletes what is left of it, inside one hold of the per-directory gate.</summary>
    /// <remarks>
    /// <para>
    /// Windows does not delete a file this process holds open, so the lock file can go only after the release.
    /// Without the gate another BrowserAI could take the directory in between and start a browser in a folder
    /// that is about to be deleted. So when the gate cannot be had, nothing is deleted: the directory is let go
    /// with its record in it, and another destroy can finish it.
    /// </para>
    /// <para>
    /// The order matters. <see cref="_disposed"/> is set first, so later writers are refused. The store closes
    /// behind everything handed over before that, and only then is the directory let go.
    /// </para>
    /// </remarks>
    /// <param name="delete">Removes what is left, after the handles are closed and before the gate is released.</param>
    /// <param name="patience">How long to wait for the gate. Only a test gives another time.</param>
    /// <returns>Whether <paramref name="delete"/> was run. The directory is let go either way.</returns>
    /// <exception cref="ObjectDisposedException">This lock has already been released.</exception>
    public async Task<bool> ReleaseAndDeleteAsync(Func<Task> delete, TimeSpan? patience = null)
    {
        ArgumentNullException.ThrowIfNull(delete);

        // DisposeAsync sets the same field, so whichever comes first does the release.
        ObjectDisposedException.ThrowIf(Interlocked.CompareExchange(ref _disposed, Releasing, 0) is not 0, this);

        MutexHold? held = null;

        try
        {
            try
            {
                held = await _gate.HoldAsync(patience ?? LockScopes.PerDirectoryGate).ConfigureAwait(false);
            }
            finally
            {
                // Also when the wait for the gate failed: nobody else releases this lock any more.
                Task closing;

                lock (_inProcess)
                {
                    SessionLog.Released(Logger, Location.FullPath);

                    // The store first: closing its last connection removes the write-ahead log, so the delete meets one file.
                    closing = _store.CloseAsync();
                }

                await closing.ConfigureAwait(false);
                _hold.Dispose();
            }

            if (!held.Held)
            {
                return false;
            }

            await delete().ConfigureAwait(false);

            return true;
        }
        finally
        {
            if (held is not null)
            {
                await held.DisposeAsync().ConfigureAwait(false);
            }

            Interlocked.Exchange(ref _callerScope, null)?.Dispose();
            _logScope?.Dispose();
            _gate.Dispose();
        }
    }

    /// <summary>The value of <see cref="_disposed"/> while <see cref="ReleaseAndDeleteAsync"/> does the release.</summary>
    private const int Releasing = 2;

    /// <summary>Releases the directory, which is free once this completes. Both files stay: the lock file says who had it and the record what was done.</summary>
    public async ValueTask DisposeAsync()
    {
        // The close is handed over inside the lock, behind every write handed over before it, and awaited outside.
        Task closing;

        lock (_inProcess)
        {
            if (Interlocked.CompareExchange(ref _disposed, 1, 0) is not 0)
            {
                return;
            }

            SessionLog.Released(Logger, Location.FullPath);

            closing = _store.CloseAsync();
        }

        try
        {
            await closing.ConfigureAwait(false);
        }
        finally
        {
            _hold.Dispose();
            Interlocked.Exchange(ref _callerScope, null)?.Dispose();
            _logScope?.Dispose();
            _gate.Dispose();
        }
    }

    /// <summary>Holds a session directory without writing anything into it, or says why it could not.</summary>
    /// <remarks>
    /// <para>
    /// This is the stray sweep's test: it may end a browser only while it holds that session's lock, or it could
    /// end one that another process is just opening. It must not use <see cref="TryAcquireAsync"/>, which would
    /// write the sweeper into the crashed session's history. It does not open the store either, because that
    /// leaves files in the directory.
    /// </para>
    /// <para>
    /// The gate is held only around the open, and the file handle keeps the directory after that. Every doubt is
    /// a refusal, which means that nothing is ended.
    /// </para>
    /// </remarks>
    /// <param name="location">The session directory.</param>
    /// <returns>Why it could not be held, or the hold.</returns>
    public static async Task<(string? Refusal, SessionDirectoryHold? Hold)> TryHoldUnownedAsync(SessionPath location)
    {
        ArgumentNullException.ThrowIfNull(location);

        if (!MachineMutex.TryCreate(location.MutexName, out var gate, out var refused))
        {
            return ($"the machine-wide lock '{location.MutexName}' could not be created ({refused.Message})", null);
        }

        using (gate)
        {
            // An abandoned mutex was acquired too.
            var section = await gate.HoldAsync(LockScopes.PerDirectoryGate).ConfigureAwait(false);
            LockFileHold? held = null;

            try
            {
                if (!section.Held)
                {
                    return ($"another BrowserAI is inside create-or-take on '{location.FullPath}'", null);
                }

                try
                {
                    held = LockFile.Hold(location.LockFile);
                }
                catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException)
                {
                    return ($"'{location.FullPath}' holds no '{SessionLayout.LockFileName}', so it is not a BrowserAI session", null);
                }
                catch (IOException failure) when (RenameWindow.IsSharingViolation(failure))
                {
                    return (GuardOpenInAModeTheSweepCannotShare(location), null);
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
                {
                    return ($"'{location.LockFile}' could not be opened ({failure.Message})", null);
                }

                // Ownership moves into the returned hold, which the rule's dataflow cannot see.
#pragma warning disable CA2000
                var hold = new SessionDirectoryHold(location, held);
#pragma warning restore CA2000
                held = null;
                return (null, hold);
            }
            finally
            {
                held?.Dispose();
                await section.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Why <see cref="TryHoldUnownedAsync"/> left a directory alone after a sharing violation.</summary>
    /// <remarks>
    /// Windows does not say whose handle refused the open. It can be the session, or any other program that has the
    /// file open without sharing it, so the sentence names both. Tests recognise this refusal by it.
    /// </remarks>
    internal static string GuardOpenInAModeTheSweepCannotShare(SessionPath location)
    {
        ArgumentNullException.ThrowIfNull(location);

        return $"'{location.LockFile}' is open in a mode the sweep cannot share: a session holds '{location.FullPath}', or another program has the file open";
    }

    /// <summary>Reads a session's record without taking the session, or <see langword="null"/> when there is no store, or one in which nothing was ever recorded.</summary>
    /// <remarks>
    /// The second is what an <c>init</c> leaves that was cut off while it made the store. Another <c>init</c>
    /// takes the directory as if nothing were there.
    /// It can leave a <c>-shm</c> file in the directory; <see cref="SessionStore"/> says why. It says nothing about
    /// whether anybody holds the session: that is <see cref="ProbeLiveness"/>.
    /// </remarks>
    /// <param name="location">The session directory.</param>
    /// <param name="patience">How long a refusal that passes is waited out. <see cref="TimeSpan.Zero"/> asks once.</param>
    /// <param name="clock">What that wait runs on, or the PC's own clock.</param>
    /// <returns>The record, or <see langword="null"/>.</returns>
    /// <exception cref="SessionRecordException">There is a record and it cannot be used.</exception>
    public static async Task<SessionRecord?> ReadRecordAsync(SessionPath location, TimeSpan? patience = null, TimeProvider? clock = null) =>
        (await LookForRecordAsync(location, patience, clock).ConfigureAwait(false)).Record;

    /// <summary>The same read, for a caller that has to say why there is no record.</summary>
    /// <param name="location">The session directory.</param>
    /// <param name="patience">How long a refusal that passes is waited out. <see cref="TimeSpan.Zero"/> asks once.</param>
    /// <param name="clock">What that wait runs on, or the PC's own clock.</param>
    /// <returns>The record, or whether its file is there without one.</returns>
    /// <exception cref="SessionRecordException">There is a record and it cannot be used.</exception>
    public static async Task<FoundRecord> LookForRecordAsync(SessionPath location, TimeSpan? patience = null, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(location);

        if (SessionLayout.OldFormatRefusal(location) is { } notThisFormat)
        {
            throw new SessionRecordException(notThisFormat);
        }

        if (!File.Exists(location.DataFile))
        {
            // SQLite would only say that it cannot open it. A record that Windows does not show for a moment is not a
            // missing one, or an init would be advised over a session.
            return Directory.Exists(location.DataFile)
                ? throw new SessionRecordException($"'{location.DataFile}' is there and BrowserAI could not read it: it is a directory and not a file.")
                : InstalledRevisions.IsMissing(location.DataFile)
                    ? new FoundRecord(Record: null, FileIsThere: false)
                    : throw new SessionRecordException($"'{location.DataFile}' is there, or it can be, and Windows does not let BrowserAI look at it. Try again, and if it stays so, ask the person to give this Windows account access to that folder.");
        }

        try
        {
            var record = await ReadStoreAsync(location, SessionRecordReader.Read, patience ?? RenameWindow.Budget, clock).ConfigureAwait(false);

            return new FoundRecord(record.IsEmpty ? null : record, FileIsThere: true);
        }
        catch (SqliteException refused)
        {
            // A destroy can delete the record between the check above and the open. Then there is no record.
            if (InstalledRevisions.IsMissing(location.DataFile))
            {
                return new FoundRecord(Record: null, FileIsThere: false);
            }

            // These two codes are what a full volume answers with, and they do not say so.
            var room = refused.Result is Sqlite.IoError or Sqlite.CannotOpen
                ? " Reading it makes a small file beside it, so check that the volume has space and that this account may create files in the directory."
                : string.Empty;

            throw new SessionRecordException(
                $"'{location.DataFile}' is there and BrowserAI could not read it: {refused.Message}{room}",
                refused);
        }
    }

    /// <summary>Reads something out of a session's store without taking the session. It asks again while the refusal is one that passes and the store is there.</summary>
    /// <remarks>The time counts from the first refusal and not from the call, so on a very busy machine it still asks a second time.</remarks>
    /// <typeparam name="T">What is read.</typeparam>
    /// <param name="location">The session directory.</param>
    /// <param name="read">The statements, made through the connection it is handed.</param>
    /// <param name="patience">How long a refusal that passes is waited out. <see cref="TimeSpan.Zero"/> asks once.</param>
    /// <param name="clock">What that wait runs on, or the PC's own clock.</param>
    /// <returns>What <paramref name="read"/> returned.</returns>
    /// <exception cref="SqliteException">SQLite refused it. The store may have gone, which the caller has to check.</exception>
    internal static async Task<T> ReadStoreAsync<T>(SessionPath location, Func<SessionStoreConnection, T> read, TimeSpan patience, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(read);

        clock ??= TimeProvider.System;

        long? refusedAt = null;
        var delay = SessionTimes.RecordReadRetryFirstDelayMilliseconds;

        while (true)
        {
            try
            {
                // Without a wait inside SQLite, which would hold a thread and go on past this caller's time.
                var store = await SessionStore.OpenForReadingAsync(location.DataFile, busy: TimeSpan.Zero).ConfigureAwait(false);

                await using (store.ConfigureAwait(false))
                {
                    return await store.RunAsync(read).ConfigureAwait(false);
                }
            }
            catch (SqliteException refused)
            {
                var allowed = PatienceWith(refused, patience);

                if (allowed == TimeSpan.Zero || (refusedAt is { } first && clock.GetElapsedTime(first) >= allowed) || !File.Exists(location.DataFile))
                {
                    throw;
                }

                refusedAt ??= clock.GetTimestamp();
                await Task.Delay(TimeSpan.FromMilliseconds(delay), clock).ConfigureAwait(false);
                delay = Math.Min(delay * 2, SessionTimes.RecordReadRetryLongestDelayMilliseconds);
            }
        }
    }

    /// <summary>How long a reader waits out one refusal of SQLite's. Zero for a refusal that is an answer.</summary>
    /// <remarks>
    /// <c>SQLITE_BUSY</c> and <c>SQLITE_IOERR</c> are what a reader meets while a holder is dying, and they pass.
    /// <c>SQLITE_CANTOPEN</c> and <c>SQLITE_READONLY</c> come from two things. A destroy that has a file of the
    /// record open for an instant passes. A directory in which this process may not create files does not, so
    /// these two get a short time only.
    /// </remarks>
    private static TimeSpan PatienceWith(SqliteException refused, TimeSpan patience) => refused.Result switch
    {
        Sqlite.Busy or Sqlite.IoError => patience,
        Sqlite.CannotOpen or Sqlite.ReadOnly => patience < SessionTimes.RecordReopenPatience ? patience : SessionTimes.RecordReopenPatience,
        _ => TimeSpan.Zero,
    };

    /// <summary>Whether anything holds a session directory at this moment. It takes nothing and opens only the lock file.</summary>
    /// <remarks>
    /// <para>
    /// It must not ask the store: that is much slower, can create files in the directory, and does not know
    /// whether the last holder is still there.
    /// </para>
    /// <para>
    /// <see cref="SessionLiveness.NotHeld"/> is a snapshot and no permission to take the directory. It is also the
    /// answer for a moment about a directory that somebody is just taking.
    /// </para>
    /// </remarks>
    /// <param name="location">The session directory.</param>
    /// <returns>The state, with a reason when it could not be settled.</returns>
    public static SessionLivenessAnswer ProbeLiveness(SessionPath location)
    {
        ArgumentNullException.ThrowIfNull(location);

        var answer = LockFile.Probe(location.LockFile);

        return answer.State switch
        {
            LockFileState.Held => new SessionLivenessAnswer(SessionLiveness.Held, null),
            LockFileState.Released => new SessionLivenessAnswer(SessionLiveness.NotHeld, null),
            LockFileState.Free => new SessionLivenessAnswer(SessionLiveness.NotHeld, null),
            _ => new SessionLivenessAnswer(SessionLiveness.Undetermined, answer.Why),
        };
    }

    /// <summary>Answers who holds this directory without taking the gate, or <see langword="null"/> when the gate has to settle it.</summary>
    /// <remarks>
    /// <para>
    /// It is there for speed. When every loser queues at the gate only to learn a name, a hundred of them take
    /// seconds.
    /// </para>
    /// <para>
    /// A winner holds the lock file before it has written its record. So this answers only when the newest holder
    /// in the record is the one the lock file names; otherwise it would tell the purpose of the session before,
    /// or none. A process that takes back its own directory looks the same in both, and then the old purpose can
    /// still be told.
    /// </para>
    /// </remarks>
    public static async Task<SessionLockResult?> ProbeForHolderAsync(SessionPath location, ILogger logger)
    {
        if (ProbeLiveness(location).State is not SessionLiveness.Held)
        {
            return null;
        }

        LockFileHolder? holder;

        try
        {
            holder = await LockFile.ReadAsync(location.LockFile).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            // The gated path reports a damaged lock file better, because it holds the gate while it looks.
            return null;
        }

        if (holder is null)
        {
            return null;
        }

        // A record that is missing, unreadable or names somebody else can belong to a winner that is still inside
        // the gate, so the gate settles it.
        if (await RecordForARefusalAsync(location).ConfigureAwait(false) is not { Holder: { } recorded } record
            || recorded.ProcessId != holder.ProcessId
            || recorded.ProcessCreatedFileTime != holder.ProcessCreatedFileTime)
        {
            return null;
        }

        SessionLog.Contended(logger, location.FullPath, holder.ProcessId);

        return HeldBy(location, holder, record.Purpose);
    }

    /// <summary>A held session's record for the text of a refusal, or <see langword="null"/>. Never for deciding who owns the directory.</summary>
    private static async Task<SessionRecord?> RecordForARefusalAsync(SessionPath location)
    {
        try
        {
            // No patience: this runs for every refusal in front of the gate, which has to stay fast.
            return await ReadRecordAsync(location, TimeSpan.Zero).ConfigureAwait(false);
        }
        catch (SessionRecordException)
        {
            return null;
        }
    }

    private static async Task<SessionLockResult> TakeOrReportAsync(
        SessionPath location,
        SessionLockRequest request,
        ILogger logger,
        MachineMutex gate,
        bool gateWasAbandoned)
    {
        // The ownership test. Reading the lock file cannot be it, because a live holder does not refuse a reader.
        var probe = LockFile.Probe(location.LockFile);

        if (probe.State is LockFileState.Held)
        {
            return await ContendedAsync(location, logger).ConfigureAwait(false);
        }

        if (probe.State is LockFileState.Undetermined)
        {
            SessionLog.UnreadableLockFile(logger, location.LockFile, new IOException(probe.Why));

            return new SessionLockResult(
                SessionLockOutcome.Unreadable,
                SessionErrors.LockFileCannotBeOpened(location.FullPath, location.LockFile, probe.Why ?? "the open failed", RenameWindow.Budget));
        }

        LockFileHolder? previousHolder;

        try
        {
            previousHolder = await LockFile.ReadAsync(location.LockFile).ConfigureAwait(false);
        }
        catch (InvalidDataException failure)
        {
            // A lock file this build does not understand is refused and never overwritten.
            SessionLog.UnreadableLockFile(logger, location.LockFile, failure);
            return new SessionLockResult(SessionLockOutcome.Unreadable, failure.Message);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            SessionLog.UnreadableLockFile(logger, location.LockFile, failure);

            return new SessionLockResult(
                SessionLockOutcome.Unreadable,
                SessionErrors.LockFileCannotBeOpened(location.FullPath, location.LockFile, failure.Message, RenameWindow.Budget));
        }

        SessionRecord? previous;

        try
        {
            previous = await ReadRecordAsync(location).ConfigureAwait(false);
        }
        catch (SessionRecordException failure)
        {
            SessionLog.UnreadableLockFile(logger, location.DataFile, failure);
            return new SessionLockResult(SessionLockOutcome.Unreadable, failure.Message);
        }

        // Asked under the gate, where no peer can be taking the directory. Nothing has been written yet.
        if (request.Origin is { } looked && !string.Equals(previous?.Origin, looked, StringComparison.Ordinal))
        {
            return NotTheSession(location, previous);
        }

        if (previous is not null && request.RefuseAnExistingRecord)
        {
            return new SessionLockResult(
                SessionLockOutcome.AlreadyASession,
                SessionErrors.SessionAlreadyExists(
                    location.FullPath,
                    previous.Browser,
                    previous.Created,
                    previous.LastUsed,
                    previous.Purpose),
                holder: previous);
        }

        var previousRunning = previousHolder is not null && previousHolder.IsAlive();

        var now = DateTimeOffset.Now;
        var holder = LockFileHolder.ForThisProcess();

        LockFileHold? hold = null;
        SessionStore? store = null;
        SessionLock? taken = null;

        try
        {
            try
            {
                // The only write this lock file gets for the whole session.
                await LockFile.WriteAsync(location.LockFile, holder).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                SessionLog.CouldNotWriteLockFile(logger, location.LockFile, failure);

                return new SessionLockResult(
                    SessionLockOutcome.Unreadable,
                    $"BrowserAI could not write '{location.LockFile}' ({failure.Message}), so the directory was not taken and nothing was changed in that file. Check that the volume has space and that the directory is writable.");
            }

            // A catch of its own, because from here on "nothing was changed" is false: the lock file names this
            // process. The write is not undone, because undoing takes the same path that just refused, and could
            // half succeed.
            try
            {
                hold = await RenameWindow.WaitOutWhereNoOwnerIsPossibleAsync(() => LockFile.Hold(location.LockFile), request.Clock).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                SessionLog.CouldNotWriteLockFile(logger, location.LockFile, failure);

                return new SessionLockResult(
                    SessionLockOutcome.Unreadable,
                    $"BrowserAI replaced '{location.LockFile}' and could not then hold it ({failure.Message}), so the directory was NOT taken -- but the record WAS written, and it now names this process as the holder. "
                    + $"Nothing holds '{location.FullPath}', so call again. "
                    + $"A peer that merely looked at the file is already waited out for {RenameWindow.Budget.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)}s before this is said, so if the call fails the same way, something on this machine is denying that file or holding it open for longer than that.");
            }

            // The row is written as in-flight and settled by the caller: the directory is taken, but the browser has
            // not started.
            var opening = 0L;
            SessionRecord record;

            try
            {
                // In the same work item as the open, so that a peer that finds the lock held meets a record without its
                // holder for as short as possible.
                var statements = Compose(location, request, previous, holder, now);
                SessionRecord? written = null;

#pragma warning disable CA2000 // The finally below awaits its disposal, which the rule's dataflow does not follow into an await.
                store = await SessionStore.OpenForWritingAsync(
                    location.DataFile,
                    opened => written = WrittenAndRead(opened, writing =>
                    {
                        writing.RecordAcquisition(statements);

                        if (request.Entry is { } entry)
                        {
                            opening = writing.AppendLog(
                                SessionRecordReader.Stamp(now),
                                RecordText.Sanitise(entry.Tool),
                                RecordText.Sanitise(entry.Why),
                                SessionStore.InFlight);
                        }
                    })).ConfigureAwait(false);
#pragma warning restore CA2000

                record = written!;
            }
            catch (SqliteException refused)
            {
                // The lock file names this process already, so the message must not say that nothing was changed.
                SessionLog.CouldNotWriteLockFile(logger, location.DataFile, refused);

                return new SessionLockResult(
                    SessionLockOutcome.Unreadable,
                    $"BrowserAI took '{location.LockFile}' and could not then write '{location.DataFile}' ({refused.Message}), so the session was NOT opened. "
                    + $"Nothing holds '{location.FullPath}', so call again. "
                    + "Check that the volume has space, that the directory is writable, and that it is not on a filesystem without shared memory -- a network share is the usual cause.");
            }

            // Ownership moves into the returned result, which the rule's dataflow cannot see.
#pragma warning disable CA2000
            taken = new SessionLock(location, gate, hold, store, record, opening, gateWasAbandoned, logger);
#pragma warning restore CA2000

            hold = null;
            store = null;

            var result = previous is null && previousHolder is null
                ? Fresh(location, logger, taken)
                : Reclaimed(location, logger, taken, previousHolder, previous, previousRunning, holder);

            taken = null;
            return result;
        }
        finally
        {
            // The store closes before the hold goes, as in a normal release.
            if (store is not null)
            {
                await store.DisposeAsync().ConfigureAwait(false);
            }

            hold?.Dispose();

            if (taken is not null)
            {
                await taken.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>The refusal of a directory whose session is not the one the caller looked at before it waited.</summary>
    /// <param name="location">The session directory.</param>
    /// <param name="there">The record that is there now, or <see langword="null"/>.</param>
    private static SessionLockResult NotTheSession(SessionPath location, SessionRecord? there) =>
        new(SessionLockOutcome.NotTheSession, SessionErrors.SessionWasDeletedWhileTheCallWaited(location.FullPath, another: there is { IsEmpty: false }), holder: there);

    /// <summary>The body of <see cref="TryTakeWithoutWritingAsync"/>, inside the gate.</summary>
    private static async Task<SessionLockResult> TakeAsItStandsAsync(SessionPath location, ILogger logger, string? origin, string? file, MachineMutex gate, bool gateWasAbandoned)
    {
        if (LockFile.Probe(location.LockFile).State is LockFileState.Held)
        {
            return await ContendedAsync(location, logger).ConfigureAwait(false);
        }

        LockFileHold? hold = null;
        SessionStore? store = null;

        try
        {
            SessionRecord record;

            try
            {
                // The lock file is held before the record is opened, so that nobody else can be this session's holder by then.
                _ = await LockFile.ReadAsync(location.LockFile).ConfigureAwait(false);
                hold = LockFile.Hold(location.LockFile);

#pragma warning disable CA2000 // The finally below awaits its disposal, which the rule's dataflow does not follow into an await.
                store = await SessionStore.OpenAsItStandsAsync(location.DataFile).ConfigureAwait(false);
#pragma warning restore CA2000
                record = await store.RunAsync(SessionRecordReader.Read).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is SqliteException or InvalidDataException or IOException or UnauthorizedAccessException)
            {
                SessionLog.UnreadableLockFile(logger, location.FullPath, failure);

                return new SessionLockResult(SessionLockOutcome.Unreadable, $"'{location.FullPath}' could not be taken without writing into it ({failure.Message}).");
            }

            if ((origin is not null && !string.Equals(record.Origin, origin, StringComparison.Ordinal))
                || (file is not null && !string.Equals(record.FileId, file, StringComparison.Ordinal)))
            {
                return NotTheSession(location, record);
            }

            SessionLog.TakenWithoutWriting(logger, location.FullPath);

#pragma warning disable CA2000 // Ownership moves into the returned result, which the rule's dataflow cannot see.
            var taken = new SessionLock(location, gate, hold, store, record, opening: 0, gateWasAbandoned, logger);
#pragma warning restore CA2000

            hold = null;
            store = null;

            return new SessionLockResult(SessionLockOutcome.Reclaimed, taken, record);
        }
        finally
        {
            // The store closes before the hold goes, as in a normal release.
            if (store is not null)
            {
                await store.DisposeAsync().ConfigureAwait(false);
            }

            hold?.Dispose();
        }
    }

    /// <summary>The statements one acquisition makes: one for every field whose value has changed, and a holder row every time.</summary>
    private static List<StoredStatement> Compose(
        SessionPath location,
        SessionLockRequest request,
        SessionRecord? previous,
        LockFileHolder holder,
        DateTimeOffset now)
    {
        var at = SessionRecordReader.Stamp(now);
        var statements = new List<StoredStatement>();

        add(RecordFields.Directory, location.FullPath, previous?.Directory);
        add(RecordFields.Browser, request.Browser, previous?.Browser);

        if (request.Purpose is { } purpose)
        {
            add(RecordFields.Purpose, RecordText.Sanitise(purpose), previous?.Purpose);
        }

        add(RecordFields.BrowserAiVersion, BuildVersion.Current, previous?.BrowserAiVersion);

        statements.Add(new StoredStatement(RecordFields.Holder, at, SessionRecordReader.WriteHolder(holder)));

        return statements;

        void add(string field, string value, string? current)
        {
            if (!string.Equals(value, current, StringComparison.Ordinal))
            {
                statements.Add(new StoredStatement(field, at, value));
            }
        }
    }

    private static SessionLockResult Fresh(SessionPath location, ILogger logger, SessionLock taken)
    {
        SessionLog.Acquired(logger, location.FullPath, location.MutexName);
        return new SessionLockResult(SessionLockOutcome.Acquired, taken);
    }

    /// <summary>The answer for a directory that already had a lock file, a record, or both.</summary>
    /// <remarks>
    /// Most often the previous holder is this process itself, because a destroy and a change of purpose release
    /// the session and take it again. The log says so in another line, or it would read as if a live stranger's
    /// directory was taken. The two are compared by process id and creation time, because Windows reuses process
    /// ids. The outcome is the same for both.
    /// </remarks>
    private static SessionLockResult Reclaimed(
        SessionPath location,
        ILogger logger,
        SessionLock taken,
        LockFileHolder? previousHolder,
        SessionRecord? previous,
        bool previousRunning,
        LockFileHolder holder)
    {
        var pid = previousHolder?.ProcessId ?? previous?.Holder?.ProcessId ?? 0;

        var ourOwn = previousHolder is not null
            && previousHolder.ProcessId == holder.ProcessId
            && previousHolder.ProcessCreatedFileTime == holder.ProcessCreatedFileTime;

        if (ourOwn)
        {
            SessionLog.ReacquiredOurOwnGuard(logger, location.FullPath, pid);
        }
        else
        {
            SessionLog.Reclaimed(logger, location.FullPath, pid, previousRunning);
        }

        return new SessionLockResult(SessionLockOutcome.Reclaimed, taken, previous);
    }

    private static async Task<SessionLockResult> ContendedAsync(SessionPath location, ILogger logger)
    {
        LockFileHolder? holder;

        try
        {
            holder = await LockFile.ReadAsync(location.LockFile).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            SessionLog.UnreadableLockFile(logger, location.LockFile, failure);

            return new SessionLockResult(
                SessionLockOutcome.Held,
                $"'{location.FullPath}' is held by another process, and its '{SessionLayout.LockFileName}' cannot be read to say which: {failure.Message}");
        }

        SessionLog.Contended(logger, location.FullPath, holder?.ProcessId ?? 0);

        return holder is null
            ? new SessionLockResult(
                SessionLockOutcome.Held,
                $"'{location.FullPath}' is held by another process, which removed its '{SessionLayout.LockFileName}' between the refusal and the read. Nothing was changed. That process has to let the directory go first. Call again after that, or choose another directory.")
            : HeldBy(location, holder, (await RecordForARefusalAsync(location).ConfigureAwait(false))?.Purpose);
    }

    /// <summary>The one refusal that names the holder, for the probe and for the gated path.</summary>
    /// <remarks>
    /// Something holds the file: Windows has just refused the open. When the process the file names has ended,
    /// that is the stray sweep, which holds a session without writing into it while it ends the browser that
    /// process left.
    /// </remarks>
    private static SessionLockResult HeldBy(SessionPath location, LockFileHolder holder, string? purpose)
    {
        var since = DateTimeOffset.FromFileTime(holder.ProcessCreatedFileTime);

        return new(
            SessionLockOutcome.Held,
            holder.IsAlive()
                ? SessionErrors.LockHeld(
                    location.FullPath,
                    holder.ProcessId,
                    since,

                    // The lock file is written once, so its last write time is when the directory was taken.
                    TakenAt(location),
                    purpose ?? string.Empty)
                : SessionErrors.LockHeldAfterItsHolderEnded(location.FullPath, holder.ProcessId, since, purpose ?? string.Empty),
            guard: holder);
    }

    /// <summary>When the directory was taken, or now when that cannot be read.</summary>
    private static DateTimeOffset TakenAt(SessionPath location)
    {
        try
        {
            return new DateTimeOffset(File.GetLastWriteTime(location.LockFile));
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return DateTimeOffset.Now;
        }
    }
}

/// <summary>A session directory held for the length of one operation, with nothing written into it.</summary>
internal sealed class SessionDirectoryHold(SessionPath location, LockFileHold held) : IDisposable
{
    /// <summary>The directory this hold owns.</summary>
    public SessionPath Location { get; } = location;

    /// <inheritdoc />
    public void Dispose() => held.Dispose();
}

/// <summary>What a caller asked for when taking a directory.</summary>
internal sealed record SessionLockRequest
{
    /// <summary>The browser family.</summary>
    public required string Browser { get; init; }

    /// <summary>What the session is for, as the calling model wrote it. It is sanitised before it is stored.</summary>
    /// <remarks><see langword="null"/> keeps what the record says when the directory is taken. A purpose read before the wait for the directory would undo a change that somebody made meanwhile.</remarks>
    public required string? Purpose { get; init; }

    /// <summary>The <see cref="SessionRecord.Origin"/> of the session the caller looked at, or <see langword="null"/> when it means whatever is there.</summary>
    /// <remarks>
    /// Taking a directory can wait for minutes, and meanwhile another call can delete the session and make a new
    /// one there. Every call about a session that exists therefore says which one it means, and a directory that
    /// holds another by then, or none, is refused before anything is written.
    /// </remarks>
    public string? Origin { get; init; }

    /// <summary>What to record about the call that took the directory. <see langword="null"/> records nothing, which is for <c>browserai_destroy</c> only.</summary>
    public SessionCall? Entry { get; init; }

    /// <summary>Whether a record that is already there is a refusal. Only <c>browserai_init</c> sets it.</summary>
    /// <remarks>
    /// An <c>init</c> over an existing session could give its profile to another browser. It is asked under the
    /// gate, because the look <c>init</c> takes before that can miss a session that is just being made.
    /// </remarks>
    public bool RefuseAnExistingRecord { get; init; }

    /// <summary>What <see cref="RenameWindow.Budget"/> is counted on. Only a test gives another clock.</summary>
    internal TimeProvider Clock { get; init; } = TimeProvider.System;
}

/// <summary>One call, as it is recorded before anything is done about it.</summary>
/// <param name="Tool">The tool name, verbatim, whatever the caller said.</param>
/// <param name="Why">What the caller said it was for. For <c>browserai_init</c>, which has no <c>why</c>, this is the purpose.</param>
internal sealed record SessionCall(string Tool, string Why);

/// <summary>Whether a session directory is in use right now, as <see cref="SessionLock.ProbeLiveness"/> answers it.</summary>
internal enum SessionLiveness
{
    /// <summary>Nothing held it at that moment. No permission to take it: <see cref="SessionLock.TryAcquireAsync"/> settles that.</summary>
    NotHeld,

    /// <summary>A live process holds it. This does not say which one: the lock file can still name a previous holder.</summary>
    Held,

    /// <summary>It could not be established; <see cref="SessionLivenessAnswer.Why"/> says why. Never report this as free.</summary>
    Undetermined,
}

/// <summary>What <see cref="SessionLock.ProbeLiveness"/> found, with a reason only for <see cref="SessionLiveness.Undetermined"/>.</summary>
internal readonly record struct SessionLivenessAnswer(SessionLiveness State, string? Why);

/// <summary>How an attempt on a session directory ended.</summary>
internal enum SessionLockOutcome
{
    /// <summary>Taken, and nothing was there before.</summary>
    Acquired,

    /// <summary>Taken, and a previous holder's lock file or record was found.</summary>
    Reclaimed,

    /// <summary>Somebody else holds it right now. The message names who.</summary>
    Held,

    /// <summary>A record was already there and the request said that is a refusal. Nothing was taken or written.</summary>
    AlreadyASession,

    /// <summary>The session the caller looked at has gone, and another may be there. Nothing was taken or written.</summary>
    NotTheSession,

    /// <summary>The queue at the gate did not clear in time.</summary>
    Busy,

    /// <summary>The directory does not exist.</summary>
    DirectoryMissing,

    /// <summary>There is a lock file or a record that cannot be used, or one cannot be written.</summary>
    Unreadable,

    /// <summary>The directory holds a session in a format this build does not read. It is not damaged, and the message says so, or a caller tries to repair it.</summary>
    NotThisFormat,

    /// <summary>The machine-wide lock could not be created, so there is no session.</summary>
    Refused,
}

/// <summary>The outcome of one attempt: the lock, or a sentence for the model that asked.</summary>
internal sealed class SessionLockResult
{
    /// <summary>An attempt that took nothing.</summary>
    /// <param name="outcome">Why not.</param>
    /// <param name="message">What to tell the caller. Every refusal names a way out.</param>
    /// <param name="holder">The record that was found, when one was read.</param>
    /// <param name="guard">Who the lock file names, when it could be read.</param>
    public SessionLockResult(SessionLockOutcome outcome, string message, SessionRecord? holder = null, LockFileHolder? guard = null)
    {
        Outcome = outcome;
        Message = message;
        Holder = holder;
        Guard = guard;
    }

    /// <summary>An attempt that took the directory.</summary>
    /// <param name="outcome">Whether something was there before.</param>
    /// <param name="acquired">The lock.</param>
    /// <param name="holder">The record that was found, when there was one.</param>
    public SessionLockResult(SessionLockOutcome outcome, SessionLock acquired, SessionRecord? holder = null)
    {
        Outcome = outcome;
        Acquired = acquired;
        Holder = holder;
    }

    /// <summary>What happened.</summary>
    public SessionLockOutcome Outcome { get; }

    /// <summary>What to tell the caller when nothing was taken. Empty otherwise: whom a lock was taken over from is for the log.</summary>
    public string Message { get; } = string.Empty;

    /// <summary>The lock, when one was taken.</summary>
    public SessionLock? Acquired { get; }

    /// <summary>The record that was found, when one was.</summary>
    public SessionRecord? Holder { get; }

    /// <summary>Who <c>browserai.lock</c> names, when it could be read. Not the same file as <see cref="Holder"/>, which a contended attempt may not be able to read.</summary>
    public LockFileHolder? Guard { get; }

    /// <summary>Whether the directory was taken.</summary>
    public bool Taken => Acquired is not null;
}

/// <summary>The log messages of the locking path.</summary>
internal static partial class SessionLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Session lock acquired for {Directory} under {Mutex}.")]
    public static partial void Acquired(ILogger logger, string directory, string mutex);

    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Information,
        Message = "Session lock reclaimed for {Directory}; previous holder was PID {PreviousProcessId}, still running: {PreviousStillRunning}.")]
    public static partial void Reclaimed(ILogger logger, string directory, int previousProcessId, bool previousStillRunning);

    /// <summary>This process took back a directory it already had, as every destroy and change of purpose does. Not a <see cref="Reclaimed"/>, which reads as an alarm.</summary>
    [LoggerMessage(
        EventId = 12,
        Level = LogLevel.Information,
        Message = "Session lock re-acquired for {Directory} by the process that already held its guard, PID {ProcessId} -- this process. Nothing was taken from anybody.")]
    public static partial void ReacquiredOurOwnGuard(ILogger logger, string directory, int processId);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "Session lock for {Directory} is held by PID {HolderProcessId}; returning immediately.")]
    public static partial void Contended(ILogger logger, string directory, int holderProcessId);

    [LoggerMessage(
        EventId = 4,
        Level = LogLevel.Warning,
        Message = "{Mutex} was abandoned by a process that died holding it; it is now acquired and {Directory} is being taken. Whatever that process was writing may be incomplete.")]
    public static partial void GateWasAbandoned(ILogger logger, string mutex, string directory);

    [LoggerMessage(
        EventId = 5,
        Level = LogLevel.Error,
        Message = "Could not create the machine-wide lock {Mutex}. No session was created; BrowserAI does not fall back to a logon-session-scoped lock.")]
    public static partial void NoMachineWideLock(ILogger logger, string mutex, Exception? failure);

    [LoggerMessage(EventId = 15, Level = LogLevel.Information, Message = "Session lock taken for {Directory} without writing into it, so that it can be deleted; its guard still names the holder before this one.")]
    public static partial void TakenWithoutWriting(ILogger logger, string directory);

    [LoggerMessage(EventId = 6, Level = LogLevel.Error, Message = "{Path} could not be read and the session was not taken.")]
    public static partial void UnreadableLockFile(ILogger logger, string path, Exception failure);

    [LoggerMessage(EventId = 7, Level = LogLevel.Error, Message = "{Path} could not be written and the session was not taken.")]
    public static partial void CouldNotWriteLockFile(ILogger logger, string path, Exception failure);

    [LoggerMessage(EventId = 8, Level = LogLevel.Information, Message = "Session lock released for {Directory}; the guard stays so a later reader can say who had it.")]
    public static partial void Released(ILogger logger, string directory);

    [LoggerMessage(
        EventId = 9,
        Level = LogLevel.Warning,
        Message = "The outcome of log row {Id} in {Directory} matched no row, so that call will read as never answered.")]
    public static partial void OutcomeLanded(ILogger logger, long id, string directory);

    [LoggerMessage(
        EventId = 10,
        Level = LogLevel.Warning,
        Message = "The outcome of log row {Id} in {Directory} could not be written; the call itself was answered.")]
    public static partial void OutcomeNotRecorded(ILogger logger, long id, string directory, Exception failure);

    /// <summary>A close that BrowserAI makes itself could not write its row. It goes on, because refusing it would leave the browser open for as long as the session lives.</summary>
    [LoggerMessage(
        EventId = 11,
        Level = LogLevel.Warning,
        Message = "BrowserAI's own close of the browser for {Directory} could not be recorded; the browser was closed anyway, so the log will not show it.")]
    public static partial void IdleCloseNotRecorded(ILogger logger, string directory, Exception failure);

    /// <summary>A destroy could not record that it had begun, and goes on: a full volume causes this, and the destroy is what frees the room.</summary>
    [LoggerMessage(
        EventId = 16,
        Level = LogLevel.Warning,
        Message = "The start of the destroy of {Directory} could not be recorded; the destroy went on, and if it is cut off the record will not say so.")]
    public static partial void DestroyNotRecorded(ILogger logger, string directory, Exception failure);

    /// <summary>A close's reason could not be recorded. That stops no close.</summary>
    [LoggerMessage(
        EventId = 13,
        Level = LogLevel.Warning,
        Message = "The reason the browser of {Directory} was closed ({Cause}) could not be recorded; the close happened anyway, and the record will not say why.")]
    public static partial void CloseNotRecorded(ILogger logger, string directory, string cause, Exception failure);

    /// <summary>A session's browser ended during a call and BrowserAI had not asked it to, as after a crash, a kill or a person closing the window. Written once per browser.</summary>
    [LoggerMessage(
        EventId = 14,
        Level = LogLevel.Warning,
        Message = "The browser of {Directory} ended with exit code {ExitCode} while {Calls}; BrowserAI had not asked it to close.")]
    public static partial void BrowserEndedDuringACall(ILogger logger, string directory, string exitCode, string calls);
}
