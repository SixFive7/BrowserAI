// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Clients;
using BrowserAI.Runtime;
using BrowserAI.Sessions;

namespace BrowserAI.Storage;

/// <summary>One session's record: what the session says about itself, and every tool call it has logged.</summary>
/// <remarks>
/// <para>
/// The store does not decide who owns the session; <see cref="LockFile"/> does. SQLite cannot be both the
/// lock and the record: a reader sees only committed work, and committing ends the transaction that would
/// be the lock.
/// </para>
/// <para>
/// Only the holder of the lock writes here, and nothing checks that. The one exception is the row of a
/// look (<see cref="RecordLookAsync"/>), which whoever answered <c>browserai_catch_up</c> adds; SQLite takes
/// the two writers in turn.
/// </para>
/// <para>
/// The journal is a write-ahead log, so that a reader is never refused by a live writer. A holder that died
/// leaves rows in that log, and even a read-only open recovers them: it creates a <c>-shm</c> file beside
/// the store, in a directory it was only asked to look at. That is why the stray sweep, which visits every
/// session of the machine, never opens a store. Where the file may not be created, the
/// open fails with <c>SQLITE_CANTOPEN</c> until somebody opens the session for writing. That is intended:
/// a reader that ignored the log would answer from an old state and say nothing about it.
/// </para>
/// <para>
/// SQLite has no asynchronous calls, and a statement can wait for the disk or for another connection. So
/// each store has a thread of its own, on which the open, every statement and the close run, and callers
/// await them. <see cref="SessionStoreConnection"/> refuses every other thread.
/// </para>
/// <para>Nothing is capped: no text, no number of rows, no failure payload.</para>
/// </remarks>
internal sealed class SessionStore : IAsyncDisposable
{
    /// <summary>The store's file name inside a session directory.</summary>
    public const string DataFileName = Sessions.SessionLayout.DataFileName;

    /// <summary>The schema this build writes and the only one it reads. There is no converter; the refusal says what to do.</summary>
    public const int SchemaVersion = 1;

    /// <summary>The <c>outcome</c> of a call that has been forwarded and not yet answered.</summary>
    public const string InFlight = "in-flight";

    /// <summary>The <c>outcome</c> of a call that was answered.</summary>
    public const string Successful = "successful";

    /// <summary>The <c>outcome</c> of a call that failed.</summary>
    public const string Failed = "failed";

    /// <summary>The <c>outcome</c> of a call BrowserAI held back once: the client got an error, but the call was valid and nothing failed.</summary>
    /// <remarks>A build that does not know this value lists the row as having no answer recorded.</remarks>
    public const string HeldBack = "held-back";

    private readonly DedicatedThread _thread;
    private readonly SessionStoreConnection _connection;
    private readonly Lock _closing = new();
    private Task? _closed;

    private SessionStore(DedicatedThread thread, SessionStoreConnection connection)
    {
        _thread = thread;
        _connection = connection;
    }

    /// <summary>Whether this store may write.</summary>
    public bool IsWritable => _connection.IsWritable;

    /// <summary>The file this store was opened against.</summary>
    public string Path => _connection.Path;

    /// <summary>How long a contended statement retries before it answers <see cref="Sqlite.Busy"/>.</summary>
    /// <remarks>The same as the per-directory gate, so that a caller admitted by the one is not refused by the other.</remarks>
    public static TimeSpan BusyTimeout => LockScopes.PerDirectoryGate;

    /// <summary>Opens a session's store for writing, creating it when it is not there. Only the holder of the lock may call this.</summary>
    /// <exception cref="SqliteException">SQLite refused, or the schema is not this build's.</exception>
    public static Task<SessionStore> OpenForWritingAsync(string path) => OpenAsync(path, StoreAccess.Write, first: null);

    /// <summary>Opens a session's store for writing and makes the first statements in the same work item on its thread.</summary>
    /// <remarks>
    /// An acquisition uses this. The lock is held from before the open, and a peer that finds it held reads
    /// this record to tell who has the session. In two work items, that peer could find a record that does not
    /// say so yet. When the first statements throw, the store is closed again.
    /// </remarks>
    /// <exception cref="SqliteException">SQLite refused the open, the schema or the first statements.</exception>
    public static Task<SessionStore> OpenForWritingAsync(string path, Action<SessionStoreConnection> first)
    {
        ArgumentNullException.ThrowIfNull(first);

        return OpenAsync(path, StoreAccess.Write, first);
    }

    /// <summary>Opens a session's store for reading. It never creates the store, but it can create a <c>-shm</c> file beside it.</summary>
    /// <exception cref="SqliteException">SQLite refused, or the schema is not this build's.</exception>
    public static Task<SessionStore> OpenForReadingAsync(string path) => OpenAsync(path, StoreAccess.Read, first: null);

    /// <summary>Opens a session's store for reading where no file can be created beside it, such as on a full volume.</summary>
    /// <remarks>
    /// <para>
    /// The ordinary open is tried first, because only that one sees a write-ahead log. It needs a <c>-shm</c>
    /// file of 32 KB, which a full volume refuses. The second open is SQLite's <c>immutable=1</c>, which takes
    /// no lock and opens no other file. It does not read the log either, so it is used only when the log is
    /// empty or absent; otherwise it would answer from the last checkpoint and say nothing.
    /// </para>
    /// <para>
    /// Only the session's holder may call this, because <c>immutable</c> promises SQLite that nobody writes the
    /// file meanwhile. A look's row can still arrive; it costs a refused read or one row unseen.
    /// </para>
    /// </remarks>
    /// <exception cref="SqliteException">SQLite refused, or the schema is not this build's.</exception>
    public static async Task<SessionStore> OpenAsItStandsAsync(string path)
    {
        try
        {
            return await OpenForReadingAsync(path).ConfigureAwait(false);
        }
        catch (SqliteException) when (HasAnEmptyLog(path))
        {
            return await OpenAsync(path, StoreAccess.Immutable, first: null).ConfigureAwait(false);
        }
    }

    /// <summary>Whether the store's file is the whole of it. A refused open for reading leaves an empty log behind, which counts as none.</summary>
    private static bool HasAnEmptyLog(string path)
    {
        var log = new FileInfo(path + "-wal");

        return !log.Exists || log.Length is 0;
    }

    /// <summary>Adds the row of one look to a session's log, whoever holds the session and also when nobody does.</summary>
    /// <remarks>
    /// It takes neither the session's lock nor the gate, so it delays nobody who opens the session. It waits
    /// only <see cref="SessionTimes.LookRecordPatience"/> for another writer, because the answer waits for it.
    /// It never makes a store, so a session removed meanwhile stays removed.
    /// </remarks>
    /// <exception cref="SqliteException">SQLite refused, the schema is not this build's, or there is no store.</exception>
    public static async Task RecordLookAsync(string path, StoredLook look)
    {
        ArgumentNullException.ThrowIfNull(look);

        var store = await OpenAsync(path, StoreAccess.OneRow, first: null).ConfigureAwait(false);

        await using (store.ConfigureAwait(false))
        {
            await store.RunAsync(opened => opened.AppendLook(look)).ConfigureAwait(false);
        }
    }

    /// <summary>Runs statements on this store's thread, after everything handed over before them.</summary>
    /// <exception cref="ObjectDisposedException">The store is closed.</exception>
    public Task<T> RunAsync<T>(Func<SessionStoreConnection, T> work)
    {
        ArgumentNullException.ThrowIfNull(work);

        return _thread.RunAsync(() => work(_connection));
    }

    /// <summary>Runs statements on this store's thread, after everything handed over before them.</summary>
    /// <exception cref="ObjectDisposedException">The store is closed.</exception>
    public Task RunAsync(Action<SessionStoreConnection> work)
    {
        ArgumentNullException.ThrowIfNull(work);

        return _thread.RunAsync(() => work(_connection));
    }

    /// <summary>Closes the connection after everything handed over before it, and ends the thread. A second call answers with the same close.</summary>
    /// <remarks>Closing the last connection writes the write-ahead log into the file and removes it, so it is disk work like any statement.</remarks>
    public Task CloseAsync()
    {
        lock (_closing)
        {
            if (_closed is null)
            {
                _closed = _thread.RunAsync(_connection.Close);
                _thread.Complete();
            }

            return _closed;
        }
    }

    /// <summary>The same as <see cref="CloseAsync"/>.</summary>
    public ValueTask DisposeAsync() => new(CloseAsync());

    private static async Task<SessionStore> OpenAsync(string path, StoreAccess access, Action<SessionStoreConnection>? first)
    {
        ArgumentNullException.ThrowIfNull(path);

        var thread = new DedicatedThread("BrowserAI session store");

        try
        {
            var connection = await thread.RunAsync(() =>
            {
                var opened = SessionStoreConnection.Open(path, access, thread);

                if (first is not null)
                {
                    try
                    {
                        first(opened);
                    }
                    catch
                    {
                        opened.Close();
                        throw;
                    }
                }

                return opened;
            }).ConfigureAwait(false);

            return new SessionStore(thread, connection);
        }
        catch
        {
            thread.Complete();
            throw;
        }
    }
}

/// <summary>What a session's store is opened for.</summary>
internal enum StoreAccess
{
    /// <summary>To read it, changing nothing in the file.</summary>
    Read,

    /// <summary>To write everything a holder writes, making the store when it is not there.</summary>
    Write,

    /// <summary>To add one row to a store that is there, by whoever looked into it.</summary>
    OneRow,

    /// <summary>To read it without a lock and without another file, when it has no write-ahead log.</summary>
    Immutable,
}

/// <summary>A session store's connection and every statement the store makes, on the store's own thread only.</summary>
/// <remarks>
/// One thread runs the work items in the order they arrive, so nothing comes between an <c>INSERT</c> and
/// the <c>last_insert_rowid</c> after it.
/// </remarks>
internal sealed class SessionStoreConnection
{
    private readonly SqliteDatabase _database;
    private readonly DedicatedThread _thread;

    private SessionStoreConnection(SqliteDatabase database, bool writable, DedicatedThread thread)
    {
        _database = database;
        _thread = thread;
        IsWritable = writable;
    }

    /// <summary>Whether this connection may write.</summary>
    public bool IsWritable { get; }

    /// <summary>The file this connection was opened against.</summary>
    public string Path => _database.Path;

    /// <summary>Opens a connection. The caller is on the store's thread.</summary>
    /// <exception cref="SqliteException">SQLite refused, or the schema is not this build's.</exception>
    internal static SessionStoreConnection Open(string path, StoreAccess access, DedicatedThread thread)
    {
        if (!thread.IsCurrent)
        {
            throw OffItsThread();
        }

        Sqlite.RequireASupportedBuild();

        return access switch
        {
            StoreAccess.Write => OpenForWriting(path, thread),
            StoreAccess.OneRow => OpenAsItIs(SqliteDatabase.OpenExistingForWriting(path), SessionTimes.LookRecordPatience, writable: true, thread),
            StoreAccess.Immutable => OpenAsItIs(SqliteDatabase.Open(CodexState.Immutable(path), Sqlite.OpenReadOnly | Sqlite.OpenUri), SessionStore.BusyTimeout, writable: false, thread),
            _ => OpenAsItIs(SqliteDatabase.OpenForReading(path), SessionStore.BusyTimeout, writable: false, thread),
        };
    }

    /// <summary>Opens for writing. The busy timeout comes before the first statement that contention can refuse, and the journal mode before the schema.</summary>
    private static SessionStoreConnection OpenForWriting(string path, DedicatedThread thread)
    {
        var database = SqliteDatabase.OpenForWriting(path);

        try
        {
            database.SetBusyTimeout(SessionStore.BusyTimeout);

            // The pragma answers with the mode the database ended up in, which can be another one without an error: on
            // a file system without shared memory it keeps the old mode, and then every commit would block the readers.
            var mode = database.Query("PRAGMA journal_mode=WAL;");

            if (mode.Count is not 1 || !string.Equals(mode[0], "wal", StringComparison.OrdinalIgnoreCase))
            {
                throw new SqliteException(
                    Sqlite.GenericError,
                    $"'{path}' could not be put into write-ahead logging mode; SQLite answered '{string.Join(",", mode)}'. "
                    + "BrowserAI needs WAL because a session's record is read by other processes while its holder is writing to it, "
                    + "and every other journal mode blocks those readers at each commit. A session directory on a network share is the usual cause.");
            }

            var version = SchemaVersionOf(database);

            if (version is 0)
            {
                Create(database);
            }
            else if (version != SessionStore.SchemaVersion)
            {
                throw NotThisSchema(path, version);
            }

            return new SessionStoreConnection(database, writable: true, thread);
        }
        catch
        {
            database.Dispose();
            throw;
        }
    }

    /// <summary>Opens a store as it is: it creates nothing and accepts only this build's schema. It closes the database when it cannot be used.</summary>
    private static SessionStoreConnection OpenAsItIs(SqliteDatabase database, TimeSpan patience, bool writable, DedicatedThread thread)
    {
        try
        {
            database.SetBusyTimeout(patience);

            var version = SchemaVersionOf(database);

            if (version != SessionStore.SchemaVersion)
            {
                throw NotThisSchema(database.Path, version);
            }

            return new SessionStoreConnection(database, writable, thread);
        }
        catch
        {
            database.Dispose();
            throw;
        }
    }

    /// <summary>Writes the statements of one acquisition, all of them or none, so that no reader sees a holder without its reason or the other way round.</summary>
    /// <exception cref="SqliteException">SQLite refused; nothing was written.</exception>
    public void RecordAcquisition(IReadOnlyList<StoredStatement> statements)
    {
        Require();
        ArgumentNullException.ThrowIfNull(statements);

        InOneTransaction(() =>
        {
            foreach (var statement in statements)
            {
                Insert(statement);
            }
        });
    }

    /// <summary>Makes statements that belong together, all of them or none. <c>IMMEDIATE</c> takes the write lock first, so a refusal comes before any row.</summary>
    private void InOneTransaction(Action work)
    {
        _database.Execute("BEGIN IMMEDIATE;");

        try
        {
            work();

            _database.Execute("COMMIT;");
        }
        catch
        {
            // When the rollback fails, the transaction is over already. The first failure is the one to report.
            try
            {
                _database.Execute("ROLLBACK;");
            }
            catch (SqliteException)
            {
            }

            throw;
        }
    }

    /// <summary>Appends one statement about the session.</summary>
    /// <exception cref="SqliteException">SQLite refused.</exception>
    public void Append(StoredStatement statement)
    {
        Require();
        Insert(statement);
    }

    /// <summary>Appends one log row and answers with its id.</summary>
    /// <remarks>It is written before the call is forwarded, so a call that never comes back has still left its row. The id is what <see cref="Settle"/> needs.</remarks>
    /// <exception cref="SqliteException">SQLite refused.</exception>
    public long AppendLog(string at, string tool, string why, string outcome)
    {
        Require();

        using (var statement = _database.Prepare(
            "INSERT INTO log (at, tool, why, outcome, settled_at, failure) VALUES (?, ?, ?, ?, NULL, NULL);"))
        {
            statement
                .BindText(1, at)
                .BindText(2, tool)
                .BindText(3, why)
                .BindText(4, outcome)
                .Run();
        }

        return _database.LastInsertRowId;
    }

    /// <summary>Settles a log row that was written before its call was forwarded, and answers whether there was such a row.</summary>
    /// <exception cref="SqliteException">SQLite refused.</exception>
    public bool Settle(long id, string outcome, string settledAt, byte[]? failure)
    {
        Require();

        using (var statement = _database.Prepare(
            "UPDATE log SET outcome = ?, settled_at = ?, failure = ? WHERE id = ?;"))
        {
            statement
                .BindText(1, outcome)
                .BindText(2, settledAt)
                .BindBlob(3, failure)
                .BindInt64(4, id)
                .Run();
        }

        return _database.Changes is not 0;
    }

    /// <summary>Adds the row of one look to the log, already settled, with who looked and what they read.</summary>
    /// <remarks>
    /// A record that BrowserAI 2.0.0 made has no <c>look</c> column, and gets it here. The schema version stays,
    /// because 2.0.0 names every column it uses and refuses any other version, so it can go on using the
    /// record. The column is asked for again inside the write lock: two looks at once both find it missing,
    /// and the second <c>ALTER</c> would be refused.
    /// </remarks>
    /// <param name="look">The look.</param>
    /// <param name="between">What happens between the first question for the column and the write lock. Only a test gives one.</param>
    /// <exception cref="SqliteException">SQLite refused.</exception>
    public void AppendLook(StoredLook look, Action? between = null)
    {
        Require();
        ArgumentNullException.ThrowIfNull(look);

        if (!KeepsLooks())
        {
            between?.Invoke();

            InOneTransaction(() =>
            {
                if (!KeepsLooks())
                {
                    _database.Execute("ALTER TABLE log ADD COLUMN look TEXT;");
                }
            });
        }

        using var statement = _database.Prepare(
            "INSERT INTO log (at, tool, why, outcome, settled_at, failure, look) VALUES (?, ?, ?, ?, ?, ?, ?);");

        statement
            .BindText(1, look.At)
            .BindText(2, SessionToolSurface.CatchUp)
            .BindText(3, look.Why)
            .BindText(4, look.Outcome)
            .BindText(5, look.SettledAt)
            .BindBlob(6, look.Failure)
            .BindText(7, look.Who)
            .Run();
    }

    /// <summary>Every statement, oldest first.</summary>
    /// <remarks>The table has no key of its own, so <c>ORDER BY rowid</c> has to be said: the newest statement of a field is the one that counts.</remarks>
    /// <exception cref="SqliteException">SQLite refused.</exception>
    public IReadOnlyList<StoredStatement> Statements()
    {
        Require();

        var rows = new List<StoredStatement>();

        using var statement = _database.Prepare("SELECT field, at, value FROM statements ORDER BY rowid;");

        while (statement.Step())
        {
            rows.Add(new StoredStatement(
                statement.TextAt(0) ?? string.Empty,
                statement.TextAt(1) ?? string.Empty,
                statement.TextAt(2) ?? string.Empty));
        }

        return rows;
    }

    /// <summary>Log rows, oldest first. A negative <paramref name="take"/> means all of them.</summary>
    /// <remarks>Counted from the oldest end, because the log grows at the newest: a new row then changes only the last page.</remarks>
    /// <param name="skip">How many rows to pass over.</param>
    /// <param name="take">How many rows to return.</param>
    /// <returns>The rows.</returns>
    /// <exception cref="SqliteException">SQLite refused.</exception>
    public IReadOnlyList<StoredLogEntry> Log(long skip = 0, long take = -1)
    {
        Require();

        var rows = new List<StoredLogEntry>();

        // A record made by BrowserAI 2.0.0 has no such column until the first look at it, and a reader does not add it.
        var look = KeepsLooks() ? "look" : "NULL";

        using var statement = _database.Prepare(
            $"SELECT id, at, tool, why, outcome, settled_at, failure, {look} FROM log ORDER BY id LIMIT ? OFFSET ?;");

        _ = statement.BindInt64(1, take).BindInt64(2, skip);

        while (statement.Step())
        {
            rows.Add(new StoredLogEntry(
                statement.Int64At(0),
                statement.TextAt(1) ?? string.Empty,
                statement.TextAt(2) ?? string.Empty,
                statement.TextAt(3) ?? string.Empty,
                statement.TextAt(4) ?? string.Empty,
                statement.TextAt(5),
                statement.BlobAt(6),
                statement.TextAt(7)));
        }

        return rows;
    }

    /// <summary>How many log rows there are.</summary>
    /// <exception cref="SqliteException">SQLite refused.</exception>
    public long LogLength()
    {
        Require();

        return _database.QueryInt64("SELECT COUNT(*) FROM log;") ?? 0;
    }

    /// <summary>When the newest call that used the session was made, as it is stored, or <see langword="null"/> when there is none.</summary>
    /// <remarks>
    /// Rows of <c>browserai_catch_up</c> are passed over: every look leaves one, and reading an old session must
    /// not make it look used today. The order is the row's id and not its time, because a clock can be moved.
    /// </remarks>
    /// <exception cref="SqliteException">SQLite refused.</exception>
    public string? NewestUseAt()
    {
        Require();

        using var statement = _database.Prepare("SELECT at FROM log WHERE tool <> ? ORDER BY id DESC LIMIT 1;");

        return statement.BindText(1, SessionToolSurface.CatchUp).Step() ? statement.TextAt(0) : null;
    }

    /// <summary>The journal mode this connection's database is in, in lower case.</summary>
    /// <exception cref="SqliteException">SQLite refused.</exception>
    public string JournalMode()
    {
        Require();

        var answer = _database.Query("PRAGMA journal_mode;");

        return answer.Count is 0 ? string.Empty : answer[0];
    }

    /// <summary>The busy timeout this connection carries, in milliseconds.</summary>
    /// <exception cref="SqliteException">SQLite refused.</exception>
    public long BusyTimeoutInMilliseconds()
    {
        Require();

        return _database.QueryInt64("PRAGMA busy_timeout;") ?? 0;
    }

    /// <summary>The schema version recorded in the file.</summary>
    /// <exception cref="SqliteException">SQLite refused.</exception>
    public long RecordedSchemaVersion()
    {
        Require();

        return SchemaVersionOf(_database);
    }

    /// <summary>Closes the connection. The store's thread ends after it.</summary>
    internal void Close()
    {
        Require();
        _database.Dispose();
    }

    /// <summary>The recorded schema version, or zero for a database nothing has stamped.</summary>
    private static long SchemaVersionOf(SqliteDatabase database) =>
        database.QueryInt64("PRAGMA user_version;") ?? 0;

    /// <summary>Writes the schema into a database that has none.</summary>
    /// <remarks>
    /// No transaction is needed: every statement can be repeated, and <c>user_version</c> is stamped last, so
    /// the next open finishes an interrupted creation.
    /// </remarks>
    private static void Create(SqliteDatabase database) =>
        database.Execute(
            """
            CREATE TABLE IF NOT EXISTS statements (
                field TEXT NOT NULL,
                at    TEXT NOT NULL,
                value TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS log (
                id         INTEGER PRIMARY KEY,
                at         TEXT NOT NULL,
                tool       TEXT NOT NULL,
                why        TEXT NOT NULL,
                outcome    TEXT NOT NULL,
                settled_at TEXT,
                failure    BLOB,
                look       TEXT
            );

            PRAGMA user_version = 1;
            """);

    /// <summary>Whether the log has the column for who looked. A record made by BrowserAI 2.0.0 has not.</summary>
    private bool KeepsLooks() =>
        _database.QueryInt64("SELECT COUNT(*) FROM pragma_table_info('log') WHERE name = 'look';") is > 0;

    private static SqliteException NotThisSchema(string path, long version) =>
        new(
            Sqlite.NotADatabase,
            $"'{path}' records schema version {version.ToString(CultureInfo.InvariantCulture)} and this build of BrowserAI reads version "
            + $"{SessionStore.SchemaVersion.ToString(CultureInfo.InvariantCulture)}. "
            + (version is 0
                ? "A version of zero means the file is a database that BrowserAI never created. Point BrowserAI at a directory of its own."
                : "There is no converter: use a build of BrowserAI that reads that version, or start a new session directory."));

    private void Insert(StoredStatement statement)
    {
        ArgumentNullException.ThrowIfNull(statement);

        using var insert = _database.Prepare("INSERT INTO statements (field, at, value) VALUES (?, ?, ?);");

        insert
            .BindText(1, statement.Field)
            .BindText(2, statement.At)
            .BindText(3, statement.Value)
            .Run();
    }

    private static InvalidOperationException OffItsThread() =>
        new("A statement on a session's store was made off that store's own thread, the one thread its statements run on. "
            + "Hand it to SessionStore.RunAsync.");

    /// <summary>Refuses a caller on any thread but the store's own.</summary>
    private void Require()
    {
        if (!_thread.IsCurrent)
        {
            throw OffItsThread();
        }
    }
}

/// <summary>One timestamped statement a session has made about itself. Statements are only appended; the newest one of a field is what holds.</summary>
internal sealed record StoredStatement(string Field, string At, string Value);

/// <summary>One look into a session: a call of <c>browserai_catch_up</c> that was answered or refused before its row is written.</summary>
/// <param name="At">When the call was made, round-trippable.</param>
/// <param name="Why">What the caller said it was for.</param>
/// <param name="Outcome"><see cref="SessionStore.Successful"/> or <see cref="SessionStore.Failed"/>.</param>
/// <param name="SettledAt">When its answer was ready, round-trippable.</param>
/// <param name="Failure">What a refused call was told, or <see langword="null"/>.</param>
/// <param name="Who">The JSON of <see cref="SessionLook"/>: who looked, who had the session, and what was read.</param>
internal sealed record StoredLook(string At, string Why, string Outcome, string SettledAt, byte[]? Failure, string Who);

/// <summary>One tool call, as the record holds it.</summary>
/// <param name="Id">The row's own id, which is also its order.</param>
/// <param name="At">When the call was made, before it was forwarded.</param>
/// <param name="Tool">The tool name, verbatim.</param>
/// <param name="Why">What the caller said it was for.</param>
/// <param name="Outcome">In flight, successful, failed or held back.</param>
/// <param name="SettledAt">When the answer arrived, or <see langword="null"/> while it has not.</param>
/// <param name="Failure">The failure payload, or <see langword="null"/> when there was none.</param>
/// <param name="Look">For a look into the session, who looked and what they read, as JSON; <see langword="null"/> for every other call.</param>
internal sealed record StoredLogEntry(
    long Id,
    string At,
    string Tool,
    string Why,
    string Outcome,
    string? SettledAt,
    byte[]? Failure,
    string? Look = null);
