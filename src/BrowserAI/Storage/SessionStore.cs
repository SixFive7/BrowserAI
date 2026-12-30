// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BrowserAI.Interop;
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
/// <para>
/// Nothing is cut: no text, no number of rows, no failure payload. A folder can come from somebody else,
/// though, so every open checks that the file holds BrowserAI's own two tables and nothing that runs by
/// itself, and a read stops with a refusal at sizes that no session reaches.
/// </para>
/// </remarks>
internal sealed class SessionStore : IAsyncDisposable
{
    /// <summary>The store's file name inside a session directory.</summary>
    public const string DataFileName = Sessions.SessionLayout.DataFileName;

    /// <summary>The schema this build writes and the only one it reads. There is no converter; the refusal says what to do.</summary>
    public const int SchemaVersion = 1;

    /// <summary>The most statements a record may hold. An opening writes a handful, so a session does not come near it.</summary>
    /// <remarks>A small file can hold a table without an end, because its pages can name each other in a ring. Every read of a whole table therefore counts.</remarks>
    public const int MostStatements = 1_000_000;

    /// <summary>The most log rows a record may hold: a call every second for three years.</summary>
    public const long MostLogRows = 100_000_000;

    /// <summary>The longest value, and the most text that one read of a table or of a page of it returns. Far more than the longest answer of a failed call.</summary>
    public const int MostReadAtOnce = 256 * 1024 * 1024;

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
    /// say so yet. For a new store the tables and the first statements are one transaction, so a full volume or
    /// a stop leaves either a whole record or a store with nothing in it, which the next acquisition makes anew.
    /// When the first statements throw, the store is closed again.
    /// </remarks>
    /// <exception cref="SqliteException">SQLite refused the open, the schema or the first statements.</exception>
    public static Task<SessionStore> OpenForWritingAsync(string path, Action<SessionStoreConnection> first)
    {
        ArgumentNullException.ThrowIfNull(first);

        return OpenAsync(path, StoreAccess.Write, first);
    }

    /// <summary>Opens a session's store for reading. It never creates the store, but it can create a <c>-shm</c> file beside it.</summary>
    /// <param name="path">The store.</param>
    /// <param name="busy">How long one statement waits inside SQLite for another connection, or <see langword="null"/> for <see cref="BusyTimeout"/>. A caller with a deadline of its own passes zero and asks again itself.</param>
    /// <returns>The open store.</returns>
    /// <exception cref="SqliteException">SQLite refused, or the schema is not this build's.</exception>
    public static Task<SessionStore> OpenForReadingAsync(string path, TimeSpan? busy = null) => OpenAsync(path, StoreAccess.Read, first: null, busy);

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
    /// It never makes a store, so a session removed meanwhile stays removed. It writes nothing into a session
    /// that was made there since the look began, and while this connection is open Windows lets nobody delete
    /// the file, so the answer holds until the row is written.
    /// </remarks>
    /// <param name="path">The store.</param>
    /// <param name="look">The row.</param>
    /// <param name="origin">The <see cref="SessionRecord.Origin"/> of the session that was looked into.</param>
    /// <returns>Whether that session is still the one there, and has the row.</returns>
    /// <exception cref="SqliteException">SQLite refused, the schema is not this build's, or there is no store.</exception>
    public static async Task<bool> RecordLookAsync(string path, StoredLook look, string origin)
    {
        ArgumentNullException.ThrowIfNull(look);

        var store = await OpenAsync(path, StoreAccess.OneRow, first: null).ConfigureAwait(false);

        await using (store.ConfigureAwait(false))
        {
            return await store.RunAsync(opened =>
            {
                if (!string.Equals(opened.Origin(), origin, StringComparison.Ordinal))
                {
                    return false;
                }

                opened.AppendLook(look);
                return true;
            }).ConfigureAwait(false);
        }
    }

    /// <summary>Runs statements on this store's thread, after everything handed over before them.</summary>
    /// <exception cref="ObjectDisposedException">The store is closed.</exception>
    public Task<T> RunAsync<T>(Func<SessionStoreConnection, T> work)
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

    private static async Task<SessionStore> OpenAsync(string path, StoreAccess access, Action<SessionStoreConnection>? first, TimeSpan? busy = null)
    {
        ArgumentNullException.ThrowIfNull(path);

        var thread = new DedicatedThread("BrowserAI session store");

        try
        {
            var connection = await thread.RunAsync(() => SessionStoreConnection.Open(path, access, thread, first, busy ?? BusyTimeout)).ConfigureAwait(false);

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
internal sealed partial class SessionStoreConnection
{
    /// <summary>The table of statements as SQLite keeps its text, without its last bracket and with <see cref="Tight"/> applied.</summary>
    private const string StatementsTable = "CREATE TABLE statements(field TEXT NOT NULL,at TEXT NOT NULL,value TEXT NOT NULL";

    /// <summary>The log, in the same form and without <c>look</c>, which a record made by BrowserAI 2.0.0 lacks until the first look at it.</summary>
    private const string LogTable = "CREATE TABLE log(id INTEGER PRIMARY KEY,at TEXT NOT NULL,tool TEXT NOT NULL,why TEXT NOT NULL,outcome TEXT NOT NULL,settled_at TEXT,failure BLOB";

    private readonly SqliteDatabase _database;
    private readonly DedicatedThread _thread;

    /// <summary>The path of the store. <see cref="Path"/> is what SQLite was given, which can be an address made from it.</summary>
    private readonly string _file;

    /// <summary>Whether the store has no tables that can be read: its creation was cut off, or is not committed yet. It reads as a record without a row.</summary>
    private readonly bool _isUnfinished;

    private bool _inTransaction;

    private SessionStoreConnection(SqliteDatabase database, string file, DedicatedThread thread, bool isUnfinished = false)
    {
        _database = database;
        _file = file;
        _thread = thread;
        _isUnfinished = isUnfinished;
    }

    /// <summary>The file this connection was opened against.</summary>
    public string Path => _database.Path;

    /// <summary>Opens a connection and makes the first statements, which only an open for writing has. The caller is on the store's thread.</summary>
    /// <exception cref="SqliteException">SQLite refused, or the schema is not this build's.</exception>
    internal static SessionStoreConnection Open(string path, StoreAccess access, DedicatedThread thread, Action<SessionStoreConnection>? first, TimeSpan busy)
    {
        if (!thread.IsCurrent)
        {
            throw OffItsThread();
        }

        Sqlite.RequireASupportedBuild();

        return access switch
        {
            StoreAccess.Write => OpenForWriting(path, thread, first),
            StoreAccess.OneRow => OpenAsItIs(SqliteDatabase.OpenExistingForWriting(path), path, SessionTimes.LookRecordPatience, writable: true, thread),
            StoreAccess.Immutable => OpenAsItIs(SqliteDatabase.OpenImmutable(path), path, SessionStore.BusyTimeout, writable: false, thread),
            _ => OpenAsItIs(SqliteDatabase.OpenForReading(path), path, busy, writable: false, thread),
        };
    }

    /// <summary>Opens for writing. The busy timeout comes before the first statement that contention can refuse, and the journal mode before the schema.</summary>
    private static SessionStoreConnection OpenForWriting(string path, DedicatedThread thread, Action<SessionStoreConnection>? first)
    {
        // Asked before the open, which makes the file.
        var isNew = new FileInfo(path) is not { Exists: true, Length: > 0 };
        var database = SqliteDatabase.OpenForWriting(path);

        try
        {
            database.SetBusyTimeout(SessionStore.BusyTimeout);
            database.SetLongestValue(SessionStore.MostReadAtOnce);

            // A new file has nothing to go back to, and SQLite would still write a rollback journal beside it before the
            // switch to the log. One that is left there, because this process is ended at that moment, makes every later
            // read refuse the folder. And its name is longer than SessionPath leaves room for.
            if (isNew)
            {
                _ = database.Query("PRAGMA journal_mode=OFF;");
            }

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

            // A commit does not wait for the disk: a power cut can lose the last calls and never the record. The library
            // in the program does this by itself (build/Sqlite.targets); the one of a test host waits at every commit.
            database.Execute("PRAGMA synchronous=NORMAL;");

            var version = CheckedVersionOf(database);
            var opened = new SessionStoreConnection(database, path, thread);

            if (version is 0)
            {
                _ = opened.InOneTransaction(() =>
                {
                    Create(database);
                    first?.Invoke(opened);
                    return true;
                });
            }
            else
            {
                first?.Invoke(opened);
            }

            return opened;
        }
        catch
        {
            database.Dispose();
            throw;
        }
    }

    /// <summary>Opens a store as it is: it creates nothing and accepts only this build's schema, or a store that has none yet. It closes the database when it cannot be used.</summary>
    private static SessionStoreConnection OpenAsItIs(SqliteDatabase database, string file, TimeSpan patience, bool writable, DedicatedThread thread)
    {
        try
        {
            database.SetBusyTimeout(patience);
            database.SetLongestValue(SessionStore.MostReadAtOnce);

            var unfinished = CheckedVersionOf(database) is 0;

            return unfinished && writable
                ? throw new SqliteException(Sqlite.NotADatabase, $"'{database.Path}' has no record in it yet, so nothing can be added to it.")
                : new SessionStoreConnection(database, file, thread, unfinished);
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

        _ = InOneTransaction(() =>
        {
            foreach (var statement in statements)
            {
                Insert(statement);
            }

            return true;
        });
    }

    /// <summary>Does work that belongs together, all of it or nothing. <c>IMMEDIATE</c> takes the write lock first, so a refusal comes before any row.</summary>
    /// <remarks>
    /// Inside a transaction already, the work joins that one. A writer that reads the record again does both in here,
    /// because a record that was written and cannot be read any more has lost its session.
    /// </remarks>
    /// <typeparam name="T">What the work gives back.</typeparam>
    /// <param name="work">The work. What it wrote is undone when it throws.</param>
    /// <returns>What it gave back, once all of it is committed.</returns>
    /// <exception cref="SqliteException">SQLite refused; nothing was written.</exception>
    public T InOneTransaction<T>(Func<T> work)
    {
        Require();
        ArgumentNullException.ThrowIfNull(work);

        if (_inTransaction)
        {
            return work();
        }

        _database.Execute("BEGIN IMMEDIATE;");
        _inTransaction = true;

        try
        {
            var done = work();

            _database.Execute("COMMIT;");

            return done;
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
        finally
        {
            _inTransaction = false;
        }
    }

    /// <summary>Reads that belong together, all from the same moment. Other connections can go on writing.</summary>
    private T InOneSnapshot<T>(Func<T> read)
    {
        if (_inTransaction)
        {
            return read();
        }

        _database.Execute("BEGIN;");
        _inTransaction = true;

        try
        {
            return read();
        }
        finally
        {
            _inTransaction = false;

            // Nothing was written, so there is nothing to keep. A failed read can have ended the transaction itself.
            try
            {
                _database.Execute("ROLLBACK;");
            }
            catch (SqliteException)
            {
            }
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
    /// <remarks>
    /// It is written before the call is forwarded, so a call that never comes back has still left its row. The id is what
    /// <see cref="Settle"/> needs. The question whether there is room is asked inside the write lock, because a look
    /// writes through a connection of its own.
    /// </remarks>
    /// <param name="at">When the call was made.</param>
    /// <param name="tool">The tool.</param>
    /// <param name="why">What the caller said it was for.</param>
    /// <param name="outcome">How it stands.</param>
    /// <param name="most">How many rows the log may hold. Only a test gives another number.</param>
    /// <returns>The row's id.</returns>
    /// <exception cref="SqliteException">SQLite refused, or the log is full.</exception>
    public long AppendLog(string at, string tool, string why, string outcome, long most = SessionStore.MostLogRows)
    {
        return InOneTransaction(() =>
        {
            RefuseAFullLog(most);
            SayWhenTheClockIsBehind(at);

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
        });
    }

    /// <summary>Settles a log row that was written before its call was forwarded, and answers whether there was such a row.</summary>
    /// <remarks>The end of a call is a use of the session too, and the clock can have been set back while it ran.</remarks>
    /// <exception cref="SqliteException">SQLite refused.</exception>
    public bool Settle(long id, string outcome, string settledAt, byte[]? failure) =>
        InOneTransaction(() =>
        {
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

            if (_database.Changes is 0)
            {
                return false;
            }

            SayWhenTheClockIsBehind(settledAt);

            return true;
        });

    /// <summary>Adds <see cref="RecordFields.ClockSetBack"/> when the newest statement is later than this moment of a call.</summary>
    private void SayWhenTheClockIsBehind(string at)
    {
        // Asked of the times as moments, because their text also holds the PC's distance from UTC.
        if (SessionRecordReader.Moment(NewestStatementAt()) > SessionRecordReader.Moment(at)
            && new StoredStatement(RecordFields.ClockSetBack, at, string.Empty) is var mark
            && HasRoomFor(mark))
        {
            Insert(mark);
        }
    }

    /// <summary>Adds the row of one look to the log, already settled, with who looked and what they read.</summary>
    /// <remarks>
    /// A record that BrowserAI 2.0.0 made has no <c>look</c> column, and gets it here. The schema version stays,
    /// because 2.0.0 names every column it uses and refuses any other version, so it can go on using the
    /// record. The questions for the column and for room are asked inside the write lock: of two looks at once
    /// the second <c>ALTER</c> would be refused, and of two rows at once both would take the last place.
    /// </remarks>
    /// <param name="look">The look.</param>
    /// <param name="between">What happens before the write lock is asked for. Only a test gives one.</param>
    /// <param name="most">How many rows the log may hold. Only a test gives another number.</param>
    /// <exception cref="SqliteException">SQLite refused, or the log is full.</exception>
    public void AppendLook(StoredLook look, Action? between = null, long most = SessionStore.MostLogRows)
    {
        Require();
        ArgumentNullException.ThrowIfNull(look);

        between?.Invoke();

        _ = InOneTransaction(() =>
        {
            if (!KeepsLooks())
            {
                _database.Execute("ALTER TABLE log ADD COLUMN look TEXT;");
            }

            RefuseAFullLog(most);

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

            return true;
        });
    }

    /// <summary>Refuses a row that would make the log longer than a reader accepts, because its session could then not be opened any more.</summary>
    /// <remarks>
    /// The highest id is asked first, which costs nothing however long the log is. It is the number of rows, as rows are
    /// never removed, and only a log that somebody prepared can have a high one with few rows. So the count decides.
    /// </remarks>
    /// <exception cref="SqliteException">The log is full, or SQLite refused.</exception>
    private void RefuseAFullLog(long most)
    {
        if (_database.QueryInt64("SELECT MAX(id) FROM log;") is not { } highest || highest < most)
        {
            return;
        }

        using var statement = _database.Prepare("SELECT COUNT(*) FROM (SELECT 1 FROM log LIMIT ?);");

        if (statement.BindInt64(1, most).Step() && statement.Int64At(0) >= most)
        {
            throw new SqliteException(
                Sqlite.GenericError,
                $"the log in '{Path}' is full: it holds {most.ToString("N0", CultureInfo.InvariantCulture)} calls, and BrowserAI reads no longer one. Start a new session directory.");
        }
    }

    /// <summary>Every statement, oldest first.</summary>
    /// <remarks>The table has no key of its own, so <c>ORDER BY rowid</c> has to be said: the newest statement of a field is the one that counts.</remarks>
    /// <param name="most">How many there may be. Only a test gives another number.</param>
    /// <param name="mostText">How much text they may hold together. Only a test gives another number.</param>
    /// <returns>The statements.</returns>
    /// <exception cref="SqliteException">SQLite refused, or there are more than <paramref name="most"/>.</exception>
    public IReadOnlyList<StoredStatement> Statements(int most = SessionStore.MostStatements, long mostText = SessionStore.MostReadAtOnce)
    {
        Require();

        var rows = new List<StoredStatement>();

        if (_isUnfinished)
        {
            return rows;
        }

        using var statement = _database.Prepare("SELECT field, at, value FROM statements ORDER BY rowid;");

        while (statement.Step())
        {
            var row = new StoredStatement(
                statement.TextAt(0) ?? string.Empty,
                statement.TextAt(1) ?? string.Empty,
                statement.TextAt(2) ?? string.Empty);

            mostText -= row.Field.Length + row.At.Length + row.Value.Length;

            if (rows.Count == most || mostText < 0)
            {
                throw NotOurRecord(Path, "it holds more statements about its session than any session makes");
            }

            rows.Add(row);
        }

        return rows;
    }

    /// <summary>Whether anything was ever recorded in it.</summary>
    /// <remarks>It asks for one row and reads nothing, so it answers for a record as well that is longer than anybody reads.</remarks>
    /// <exception cref="SqliteException">SQLite refused.</exception>
    public bool HoldsAnything()
    {
        Require();

        return !_isUnfinished && _database.QueryInt64("SELECT EXISTS (SELECT 1 FROM statements) OR EXISTS (SELECT 1 FROM log);") is 1;
    }

    /// <summary>Which file this is, as <see cref="FileIdentity"/> says it. While it is open here Windows neither deletes it nor moves a folder around it.</summary>
    public string FileId => field ??= FileIdentity.Of(_file);

    /// <summary><see cref="SessionRecord.Origin"/> of a store whose first statement was made at <paramref name="first"/>, as that is stored.</summary>
    public string OriginOf(string first) => $"{first} in {FileId}";

    /// <summary>The <see cref="SessionRecord.Origin"/> of the record, or an empty text when it has no statement.</summary>
    /// <exception cref="SqliteException">SQLite refused.</exception>
    public string Origin()
    {
        Require();

        if (_isUnfinished)
        {
            return string.Empty;
        }

        using var statement = _database.Prepare("SELECT at FROM statements ORDER BY rowid LIMIT 1;");

        return statement.Step() ? OriginOf(statement.TextAt(0) ?? string.Empty) : string.Empty;
    }

    /// <summary>Whether a record can still be read with one statement more, by the two limits of <see cref="Statements"/>.</summary>
    /// <remarks>For a statement that nobody asked for. Any other is written, and refused when the record cannot be read back.</remarks>
    private bool HasRoomFor(StoredStatement statement)
    {
        // The bytes of a text are never fewer than its characters.
        using var held = _database.Prepare("SELECT COUNT(*), SUM(OCTET_LENGTH(field) + OCTET_LENGTH(at) + OCTET_LENGTH(value)) FROM statements;");

        return held.Step()
            && held.Int64At(0) < SessionStore.MostStatements
            && held.Int64At(1) + statement.Field.Length + statement.At.Length + statement.Value.Length <= SessionStore.MostReadAtOnce;
    }

    private string? NewestStatementAt()
    {
        using var statement = _database.Prepare("SELECT at FROM statements ORDER BY rowid DESC LIMIT 1;");

        return statement.Step() ? statement.TextAt(0) : null;
    }

    /// <summary>Log rows, oldest first. A negative <paramref name="take"/> means all of them.</summary>
    /// <remarks>Counted from the oldest end, because the log grows at the newest: a new row then changes only the last page.</remarks>
    /// <param name="skip">How many rows to pass over.</param>
    /// <param name="take">How many rows to return.</param>
    /// <param name="mostText">How much text they may hold together. Only a test gives another number.</param>
    /// <param name="between">What happens between the question for the column and the rows. Only a test gives one.</param>
    /// <returns>The rows.</returns>
    /// <exception cref="SqliteException">SQLite refused, or the rows hold more than <paramref name="mostText"/>.</exception>
    public IReadOnlyList<StoredLogEntry> Log(long skip = 0, long take = -1, long mostText = SessionStore.MostReadAtOnce, Action? between = null)
    {
        Require();

        // One transaction, so that the question and the rows are about the same moment. Without it a look of
        // somebody else can add the column and a row in between, and that row is then read without who looked.
        return _isUnfinished ? [] : InOneSnapshot(() => LogNow(skip, take, mostText, between));
    }

    private List<StoredLogEntry> LogNow(long skip, long take, long mostText, Action? between)
    {
        var rows = new List<StoredLogEntry>();

        // A record made by BrowserAI 2.0.0 has no such column until the first look at it, and a reader does not add it.
        var look = KeepsLooks() ? "look" : "NULL";

        between?.Invoke();

        using var statement = _database.Prepare(
            $"SELECT id, at, tool, why, outcome, settled_at, failure, {look} FROM log ORDER BY id LIMIT ? OFFSET ?;");

        _ = statement.BindInt64(1, take).BindInt64(2, skip);

        while (statement.Step())
        {
            var row = new StoredLogEntry(
                statement.Int64At(0),
                statement.TextAt(1) ?? string.Empty,
                statement.TextAt(2) ?? string.Empty,
                statement.TextAt(3) ?? string.Empty,
                statement.TextAt(4) ?? string.Empty,
                statement.TextAt(5),
                statement.BlobAt(6),
                statement.TextAt(7));

            // A row counts for one more than its text, so that rows without any end too.
            mostText -= 1L + row.At.Length + row.Tool.Length + row.Why.Length + row.Outcome.Length + (row.SettledAt?.Length ?? 0) + (row.Failure?.Length ?? 0) + (row.Look?.Length ?? 0);

            if (mostText < 0)
            {
                throw NotOurRecord(Path, "this part of its log holds more text than any session writes");
            }

            rows.Add(row);
        }

        return rows;
    }

    /// <summary>How many log rows there are.</summary>
    /// <remarks>The limit stands inside the count, so that the count of a log without an end stops as well.</remarks>
    /// <param name="most">How many there may be. Only a test gives another number.</param>
    /// <returns>The number of rows.</returns>
    /// <exception cref="SqliteException">SQLite refused, or there are more than <paramref name="most"/>.</exception>
    public long LogLength(long most = SessionStore.MostLogRows)
    {
        Require();

        if (_isUnfinished)
        {
            return 0;
        }

        using var statement = _database.Prepare("SELECT COUNT(*) FROM (SELECT 1 FROM log LIMIT ?);");

        var counted = statement.BindInt64(1, most + 1).Step() ? statement.Int64At(0) : 0;

        return counted <= most ? counted : throw NotOurRecord(Path, "its log holds more calls than any session makes");
    }

    /// <summary>When the newest call that used the session ended, or was made while it has not, as it is stored. <see langword="null"/> when there is none.</summary>
    /// <remarks>
    /// Its end, because a clock that is set back while it runs leaves its beginning in the future.
    /// Rows of <c>browserai_catch_up</c> are passed over: every look leaves one, and reading an old session must
    /// not make it look used today. The order is the row's id and not its time, because a clock can be moved.
    /// </remarks>
    /// <param name="most">How many rows are looked at. Only a test gives another number.</param>
    /// <returns>The time of that call.</returns>
    /// <exception cref="SqliteException">SQLite refused.</exception>
    public string? NewestUseAt(long most = SessionStore.MostLogRows)
    {
        Require();

        if (_isUnfinished)
        {
            return null;
        }

        using var statement = _database.Prepare(
            "SELECT COALESCE(settled_at, at) FROM (SELECT at, settled_at, tool FROM log ORDER BY id DESC LIMIT ?) WHERE tool <> ? LIMIT 1;");

        return statement.BindInt64(1, most).BindText(2, SessionToolSurface.CatchUp).Step() ? statement.TextAt(0) : null;
    }

    /// <summary>The busy timeout this connection carries, in milliseconds.</summary>
    /// <exception cref="SqliteException">SQLite refused.</exception>
    public long BusyTimeoutInMilliseconds()
    {
        Require();

        return _database.QueryInt64("PRAGMA busy_timeout;") ?? 0;
    }

    /// <summary>Closes the connection. The store's thread ends after it.</summary>
    internal void Close()
    {
        Require();
        _database.Dispose();
    }

    /// <summary>How far a commit of this connection waits for the disk, as SQLite numbers it: 1 is <c>NORMAL</c>, 2 is <c>FULL</c>.</summary>
    /// <exception cref="SqliteException">SQLite refused.</exception>
    public long SynchronousLevel()
    {
        Require();

        return _database.QueryInt64("PRAGMA synchronous;") ?? 0;
    }

    /// <summary>The recorded schema version, or zero for a database nothing has stamped.</summary>
    private static long SchemaVersionOf(SqliteDatabase database) =>
        database.QueryInt64("PRAGMA user_version;") ?? 0;

    /// <summary>The recorded schema version, zero for a store whose creation was cut off, after a look at what the file holds.</summary>
    /// <remarks>
    /// The look is at the text SQLite made each object from, which is what it acts on; the names beside it can
    /// say anything in a file somebody prepared. A view in place of a table can be a query without an end, and
    /// a trigger or an index runs at every write. A later build may add tables, and columns at the end of these
    /// two, without a new version.
    /// </remarks>
    /// <exception cref="SqliteException">The version is not this build's, or the file is no record of BrowserAI's.</exception>
    private static long CheckedVersionOf(SqliteDatabase database)
    {
        var version = SchemaVersionOf(database);

        if (version is not 0 and not SessionStore.SchemaVersion)
        {
            throw NotThisSchema(database.Path, version);
        }

        var statements = false;
        var log = false;

        using var objects = database.Prepare("SELECT sql FROM sqlite_schema;");

        while (objects.Step())
        {
            // SQLite's own index for a key of a table has no text, and these two tables have no such key.
            if (objects.TextAt(0) is not { } text)
            {
                continue;
            }

            var made = Tight(text);

            if (IsTheTable(made, StatementsTable))
            {
                statements = true;
            }
            else if (IsTheTable(made, LogTable))
            {
                log = true;
            }
            else if (version is 0 || !made.StartsWith("CREATE TABLE ", StringComparison.Ordinal))
            {
                throw NotOurRecord(database.Path, $"it holds something BrowserAI does not make, '{Beginning(made)}'");
            }
        }

        return version is 0 || (statements && log)
            ? version
            : throw NotOurRecord(database.Path, $"its table '{(statements ? "log" : "statements")}' is missing, or is not the one BrowserAI makes");
    }

    /// <summary>Whether an object is this table, with nothing but plain columns behind the ones this build knows.</summary>
    private static bool IsTheTable(string made, string table) =>
        made.StartsWith(table, StringComparison.Ordinal) && LaterColumns().IsMatch(made.AsSpan(table.Length));

    /// <summary>Columns with a name, a type and at most <c>NOT NULL</c>. A default, a check or a computed column would run something.</summary>
    [GeneratedRegex(@"\A(,[a-z_]+ (TEXT|BLOB|INTEGER)( NOT NULL)?)*\)\z", RegexOptions.CultureInvariant)]
    private static partial Regex LaterColumns();

    /// <summary>The text of an object with every run of white space as one space, and none beside a bracket or a comma. Each build has laid its tables out in its own way.</summary>
    private static string Tight(string sql)
    {
        var tight = new StringBuilder(sql.Length);
        var gap = false;

        foreach (var character in sql)
        {
            if (character is ' ' or '\t' or '\r' or '\n')
            {
                gap = tight.Length > 0;
                continue;
            }

            if (gap && character is not ('(' or ')' or ',') && tight[^1] is not ('(' or ')' or ','))
            {
                _ = tight.Append(' ');
            }

            gap = false;
            _ = tight.Append(character);
        }

        return tight.ToString();
    }

    /// <summary>The first words of a text somebody else wrote, short and without anything a reader acts on.</summary>
    private static string Beginning(string text) =>
        RecordText.Escape(text.Length > 60 ? text[..60] : text);

    /// <summary>Writes the schema into a database that has none, inside the caller's transaction.</summary>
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
            + "There is no converter: use a build of BrowserAI that reads that version, or start a new session directory.")
        {
            IsOfAnotherVersion = true,
        };

    /// <summary>The refusal of a file that has the name of a record and is none, or was prepared to look like one.</summary>
    private static SqliteException NotOurRecord(string path, string because) =>
        new(
            Sqlite.NotADatabase,
            $"'{path}' is not a record that BrowserAI made: {because}. BrowserAI does not use it, because reading what somebody else put there can take for ever. Use another directory.");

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
