// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Security.AccessControl;
using System.Text;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The storage layer: the hand-written SQLite interop, the schema, that a reader sees a live writer's work,
/// and what is left to read after a writer crashed.
/// </summary>
/// <remarks>
/// The test host loads the <c>e_sqlite3.dll</c> of the package <c>SourceGear.sqlite3</c>. That is the same
/// SQLite version as the one in the published binary, built with other flags, so nothing here says anything
/// about the flags. <see cref="SqliteTests"/> reads those from the binary.
/// </remarks>
internal sealed class SqliteStorageTests
{
    /// <summary>A timestamp in the form the record uses.</summary>
    private static string Now() => DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture);

    /// <summary>
    /// An empty database made by a reader would turn "this directory has no session" into "this session has no
    /// history".
    /// </summary>
    [Test]
    public async Task AReadOnlyOpenOfAStoreThatIsNotThereIsRefusedAndCreatesNothing()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sqlite-absent");

        var path = Path.Combine(scratch.Path, SessionStore.DataFileName);

        var failure = await Assert.ThrowsAsync<SqliteException>(() => SessionStore.OpenForReadingAsync(path));

        await Assert.That(failure!.Result).IsEqualTo(Sqlite.CannotOpen);
        await Assert.That(failure.Message).Contains(path);
        await Assert.That(File.Exists(path)).IsFalse();
    }

    /// <summary>The layer prepares a dozen statements, so a result code alone does not say which one failed.</summary>
    [Test]
    public async Task AStatementThatDoesNotCompileIsRefusedWithSqlitesOwnComplaintAndTheStatement()
    {
        using var database = SqliteDatabase.OpenInMemory();

        var failure = Assert.Throws<SqliteException>(() => database.Prepare("SELECT * FROM a_table_nobody_made;").Dispose());

        await Assert.That(failure!.Result).IsEqualTo(Sqlite.GenericError);
        await Assert.That(failure.Message).Contains("no such table: a_table_nobody_made");
        await Assert.That(failure.Message).Contains("a_table_nobody_made");

        // A statement that is not SQL at all, so that the test does not depend on one wording of SQLite's.
        var nonsense = Assert.Throws<SqliteException>(() => database.Prepare("THIS IS NOT SQL;").Dispose());

        await Assert.That(nonsense!.Message).Contains("syntax error");
    }

    /// <summary>
    /// SQLite treats a parameter that was never bound as <c>NULL</c>. If the refusal were ignored, the row would
    /// be written and say that the call had no reason.
    /// </summary>
    [Test]
    public async Task ABindOutsideTheStatementsParametersIsRefusedAndNamesTheIndex()
    {
        using var database = SqliteDatabase.OpenInMemory();

        database.Execute("CREATE TABLE one (value TEXT);");

        using var statement = database.Prepare("INSERT INTO one (value) VALUES (?);");

        var failure = Assert.Throws<SqliteException>(() => statement.BindText(2, "there is no second parameter"));

        await Assert.That(failure!.Result).IsEqualTo(Sqlite.Range);
        await Assert.That(failure.Message).Contains("binding parameter 2");
    }

    /// <summary>
    /// SQLite has no asynchronous form, so a statement keeps its thread waiting. That thread is the store's own and
    /// never a pool worker. A connection that is carried out of its work item refuses every statement.
    /// </summary>
    [Test]
    public async Task EveryStatementOnASessionStoreRunsOnTheStoresOwnThreadAndNowhereElse()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sqlite-own-thread");
        await using var store = await SessionStore.OpenForWritingAsync(Path.Combine(scratch.Path, SessionStore.DataFileName));

        var caller = Environment.CurrentManagedThreadId;
        var (id, pooled, name) = await store.RunAsync(_ => (Environment.CurrentManagedThreadId, Thread.CurrentThread.IsThreadPoolThread, Thread.CurrentThread.Name));
        var second = await store.RunAsync(_ => Environment.CurrentManagedThreadId);

        await Assert.That(id).IsNotEqualTo(caller).Because("the store's work ran on the thread that handed it over");
        await Assert.That(pooled).IsFalse().Because("the store's work ran on a pool worker");
        await Assert.That(name).IsEqualTo("BrowserAI session store");
        await Assert.That(second).IsEqualTo(id).Because("two items of one store ran on two threads");

        var escaped = await store.RunAsync(connection => connection);
        var at = Now();
        var statements = new (string Name, Action Make)[]
        {
            (nameof(SessionStoreConnection.Statements), () => _ = escaped.Statements()),
            (nameof(SessionStoreConnection.Log), () => _ = escaped.Log()),
            (nameof(SessionStoreConnection.LogLength), () => _ = escaped.LogLength()),
            (nameof(SessionStoreConnection.NewestUseAt), () => _ = escaped.NewestUseAt()),
            (nameof(SessionStoreConnection.HoldsAnything), () => _ = escaped.HoldsAnything()),
            (nameof(SessionStoreConnection.Origin), () => _ = escaped.Origin()),
            (nameof(SessionStoreConnection.AppendLook), () => escaped.AppendLook(new StoredLook(string.Empty, string.Empty, SessionStore.Successful, string.Empty, null, "{}"))),
            (nameof(SessionStoreConnection.BusyTimeoutInMilliseconds), () => _ = escaped.BusyTimeoutInMilliseconds()),
            (nameof(SessionStoreConnection.Append), () => escaped.Append(new StoredStatement("purpose", at, "made off the store's thread"))),
            (nameof(SessionStoreConnection.AppendLog), () => _ = escaped.AppendLog(at, "browser_click", "made off the store's thread", SessionStore.InFlight)),
            (nameof(SessionStoreConnection.Settle), () => _ = escaped.Settle(1, SessionStore.Successful, at, failure: null)),
            (nameof(SessionStoreConnection.RecordAcquisition), () => escaped.RecordAcquisition([new StoredStatement("purpose", at, "made off the store's thread")])),
            (nameof(SessionStoreConnection.SynchronousLevel), () => _ = escaped.SynchronousLevel()),
        };

        foreach (var (statement, make) in statements)
        {
            var refused = Assert.Throws<InvalidOperationException>(make);

            await Assert.That(refused?.Message).Contains("SessionStore.RunAsync").Because($"{statement} ran on a thread that is not its store's");
        }

        // Nothing that the refused statements were given reached the file, and the same statement goes through on
        // the store's own thread.
        await Assert.That(await store.LogLengthAsync()).IsEqualTo(0);
        await Assert.That((await store.StatementsAsync()).Count).IsEqualTo(0);

        _ = await store.AppendLogAsync(at, "browser_snapshot", "made on the store's thread", SessionStore.InFlight);

        await Assert.That(await store.LogLengthAsync()).IsEqualTo(1);
    }

    /// <summary>
    /// Each of the three can be missing without an error. Without the version the file reads as not ours. Without
    /// WAL mode every commit blocks the readers. Without a busy timeout SQLite answers <c>SQLITE_BUSY</c> at once
    /// and does not wait.
    /// </summary>
    [Test]
    public async Task AFreshStoreIsVersionOneInWalModeWithTheDirectoryGatesPatience()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sqlite-fresh");
        var path = Path.Combine(scratch.Path, SessionStore.DataFileName);
        await using var store = await SessionStore.OpenForWritingAsync(path);

        await Assert.That(SessionStores.RecordedSchemaVersion(path)).IsEqualTo((long)SessionStore.SchemaVersion);
        await Assert.That(SessionStores.JournalMode(path)).IsEqualTo("wal");
        await Assert.That(await store.BusyTimeoutInMillisecondsAsync()).IsEqualTo((long)SessionStore.BusyTimeout.TotalMilliseconds);

        // The mode's name alone does not prove it; the log file beside the store does.
        await Assert.That(File.Exists(path + "-wal")).IsTrue();
    }

    /// <summary>A commit of a store that is written does not wait for the disk, in a new store and in one that was there.</summary>
    /// <remarks>
    /// The library in the program is compiled that way and the one of this test host is not, so without a word from
    /// BrowserAI the two would write in different ways, and every test that writes would wait for the disk.
    /// </remarks>
    [Test]
    public async Task ACommitDoesNotWaitForTheDiskWhicheverLibraryWritesIt()
    {
        const long Normal = 1;

        using var scratch = await ScratchDirectory.CreateAsync("sqlite-synchronous");
        var path = Path.Combine(scratch.Path, SessionStore.DataFileName);

        foreach (var which in new[] { "a new store", "a store that was there" })
        {
            await using var store = await SessionStore.OpenForWritingAsync(path);

            await Assert.That(await store.RunAsync(static connection => connection.SynchronousLevel())).IsEqualTo(Normal).Because(which);
        }

        // The control: the same question to a connection that does wait has another answer.
        using var raw = SqliteDatabase.OpenForWriting(path);

        raw.Execute("PRAGMA synchronous=FULL;");

        await Assert.That(raw.QueryInt64("PRAGMA synchronous;")).IsNotEqualTo(Normal);
    }

    /// <summary>
    /// The version is checked before any statement runs. Otherwise a missing column would be reported as damage to
    /// a file that is intact.
    /// </summary>
    [Test]
    public async Task AStoreFromAnotherSchemaIsRefusedWithTheVersionAsTheReason()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sqlite-version");

        var path = Path.Combine(scratch.Path, SessionStore.DataFileName);

        await using (var store = await SessionStore.OpenForWritingAsync(path))
        {
            await Assert.That(SessionStores.RecordedSchemaVersion(path)).IsEqualTo((long)SessionStore.SchemaVersion);
        }

        using (var raw = SqliteDatabase.OpenForWriting(path))
        {
            raw.Execute("PRAGMA user_version = 7;");
        }

        var writing = await Assert.ThrowsAsync<SqliteException>(() => SessionStore.OpenForWritingAsync(path));
        var reading = await Assert.ThrowsAsync<SqliteException>(() => SessionStore.OpenForReadingAsync(path));

        foreach (var failure in new[] { writing, reading })
        {
            await Assert.That(failure!.Message).Contains("schema version 7");
            await Assert.That(failure.Message).Contains("There is no converter");
        }
    }

    /// <summary>
    /// The holder and what the session now is are one fact: a reader that saw half of it would see a directory held
    /// for no reason, or a reason without a holder.
    /// </summary>
    [Test]
    public async Task AnAcquisitionsStatementsArriveTogetherOrNotAtAll()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sqlite-acquire");

        var path = Path.Combine(scratch.Path, SessionStore.DataFileName);
        await using var store = await SessionStore.OpenForWritingAsync(path);

        var at = Now();

        await store.RecordAcquisitionAsync(
        [
            new StoredStatement("directory", at, scratch.Path),
            new StoredStatement("browser", at, "chromium"),
            new StoredStatement("purpose", at, "read the two properties this test is about"),
        ]);

        await Assert.That((await store.StatementsAsync()).Count).IsEqualTo(3);
        await Assert.That((await store.StatementsAsync())[0].Field).IsEqualTo("directory");
        await Assert.That((await store.StatementsAsync())[2].Value).IsEqualTo("read the two properties this test is about");

        // The refusal has to come from SQLite in the middle of the transaction, or the rollback never runs. So a
        // trigger refuses one value.
        using (var raw = SqliteDatabase.OpenForWriting(path))
        {
            raw.Execute(
                """
                CREATE TRIGGER refuse_that_one AFTER INSERT ON statements
                WHEN NEW.value = 'the value the trigger refuses'
                BEGIN
                    SELECT RAISE(ABORT, 'this row is refused on purpose');
                END;
                """);
        }

        var failure = await Assert.ThrowsAsync<SqliteException>(() => store.RecordAcquisitionAsync(
        [
            new StoredStatement("browserAiVersion", at, "1.0.0"),
            new StoredStatement("directory", at, "the value the trigger refuses"),
        ]));

        await Assert.That(failure).IsNotNull();
        await Assert.That(failure!.Message).Contains("this row is refused on purpose");

        // Nothing of the failed acquisition is left, also not the statement written before the one that failed.
        await Assert.That((await store.StatementsAsync()).Count).IsEqualTo(3);
        await Assert.That((await store.StatementsAsync()).Any(statement => statement.Field is "browserAiVersion")).IsFalse();

        // The store still works. A transaction left open would refuse every append after it.
        await store.AppendAsync(new StoredStatement("purpose", Now(), "and it still works afterwards"));

        await Assert.That((await store.StatementsAsync()).Count).IsEqualTo(4);

        // SQLite refused it, and not a check in this layer that runs before SQLite.
        await Assert.That(failure.Result).IsNotEqualTo(Sqlite.Ok);
    }

    /// <summary>
    /// A full volume or a stop can end the making of a store at any step. What is left has to read as a store
    /// with nothing in it, or the folder can be neither used nor deleted.
    /// </summary>
    [Test]
    [Arguments("an empty file")]
    [Arguments("a journal and no table")]
    [Arguments("tables without a version")]
    public async Task AStoreWhoseMakingWasCutOffReadsAsEmptyAndIsFinishedByTheNextHolder(string cutOff)
    {
        using var scratch = await ScratchDirectory.CreateAsync("sqlite-cut-off");

        var path = Path.Combine(scratch.Path, SessionStore.DataFileName);

        await File.WriteAllBytesAsync(path, []);

        if (cutOff is not "an empty file")
        {
            using var raw = SqliteDatabase.OpenForWriting(path);

            _ = raw.Query("PRAGMA journal_mode=WAL;");

            if (cutOff is "tables without a version")
            {
                raw.Execute("CREATE TABLE IF NOT EXISTS statements (field TEXT NOT NULL, at TEXT NOT NULL, value TEXT NOT NULL);");
            }
        }

        await using (var reader = await SessionStore.OpenForReadingAsync(path))
        {
            await Assert.That((await reader.StatementsAsync()).Count).IsEqualTo(0);
            await Assert.That((await reader.LogAsync()).Count).IsEqualTo(0);
            await Assert.That(await reader.LogLengthAsync()).IsEqualTo(0);
            await Assert.That(await reader.RunAsync(opened => opened.NewestUseAt())).IsNull();
        }

        // A look adds its row to a record that is there, and does not finish one.
        _ = await Assert.ThrowsAsync<SqliteException>(() => SessionStore.RecordLookAsync(path, new StoredLook(Now(), "looking", SessionStore.Successful, Now(), Failure: null, "{}"), origin: string.Empty));

        await using var writer = await SessionStore.OpenForWritingAsync(path);

        await Assert.That(SessionStores.RecordedSchemaVersion(path)).IsEqualTo((long)SessionStore.SchemaVersion);
        await writer.AppendAsync(new StoredStatement("purpose", Now(), "the first statement of a store that was finished later"));
        await Assert.That((await writer.StatementsAsync()).Count).IsEqualTo(1);
    }

    /// <summary>
    /// A new store is made without a rollback journal beside it. One that is left there by a BrowserAI that was ended makes
    /// every read refuse the folder for good, and its name is the longest of all: a folder as deep as a session's may be has
    /// no room for it on a PC without long paths. A folder of that name stands where the file would come.
    /// </summary>
    [Test]
    public async Task ANewStoreIsMadeWithoutARollbackJournal()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sqlite-no-journal");

        var path = Path.Combine(scratch.Path, SessionStore.DataFileName);
        var inTheWay = Directory.CreateDirectory($"{path}-journal");

        // The control: a database that is made in SQLite's own way asks for that file.
        using (var other = SqliteDatabase.OpenForWriting(path))
        {
            _ = Assert.Throws<SqliteException>(() => _ = other.Query("PRAGMA journal_mode=WAL;"));
        }

        await using (var writer = await SessionStore.OpenForWritingAsync(path))
        {
            await writer.AppendAsync(new StoredStatement("purpose", Now(), "the first statement"));
        }

        // The next holder finds the mode in the file, and goes on in it.
        await using (var writer = await SessionStore.OpenForWritingAsync(path))
        {
            await writer.AppendAsync(new StoredStatement("purpose", Now(), "the second statement"));
        }

        inTheWay.Delete();

        await Assert.That(SessionStores.JournalMode(path)).IsEqualTo("wal");

        await using var reader = await SessionStore.OpenForReadingAsync(path);

        await Assert.That((await reader.StatementsAsync()).Count).IsEqualTo(2);
    }

    /// <summary>
    /// A store with its tables and without a holder is a session that nobody made: it cannot be resumed, and an
    /// <c>init</c> finds a session in the way.
    /// </summary>
    [Test]
    public async Task ANewStoreAndItsFirstStatementsArriveTogetherOrNotAtAll()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sqlite-first-statements");

        var path = Path.Combine(scratch.Path, SessionStore.DataFileName);

        var failure = await Assert.ThrowsAsync<SqliteException>(() => SessionStore.OpenForWritingAsync(path, first: opened =>
        {
            opened.RecordAcquisition([new StoredStatement("purpose", Now(), "the statement before the one that fails")]);

            throw new SqliteException(Sqlite.GenericError, "the volume is full");
        }));

        await Assert.That(failure!.Message).Contains("the volume is full");

        using (var raw = SqliteDatabase.OpenForReading(path))
        {
            await Assert.That(raw.QueryInt64("SELECT COUNT(*) FROM sqlite_schema;")).IsEqualTo(0);
            await Assert.That(raw.QueryInt64("PRAGMA user_version;")).IsEqualTo(0);
        }

        // And the next holder makes it.
        await using var store = await SessionStore.OpenForWritingAsync(path, first: opened =>
            opened.RecordAcquisition([new StoredStatement("purpose", Now(), "the second try")]));

        await Assert.That((await store.StatementsAsync()).Single().Value).IsEqualTo("the second try");
    }

    /// <summary>
    /// A session's folder can come from somebody else. A view in place of a table can be a query without an end,
    /// and a trigger, an index or a computed column runs something at every write.
    /// </summary>
    [Test]
    [Arguments("ALTER TABLE statements RENAME TO kept; CREATE VIEW statements AS SELECT field, at, value FROM kept;", "CREATE VIEW statements")]
    [Arguments("DROP TABLE log; CREATE VIEW log AS WITH RECURSIVE n(id) AS (SELECT 1 UNION ALL SELECT id + 1 FROM n) SELECT id, '' AS at, '' AS tool, '' AS why, '' AS outcome, '' AS settled_at, NULL AS failure, '' AS look FROM n;", "CREATE VIEW log")]
    [Arguments("CREATE TRIGGER more AFTER INSERT ON log BEGIN INSERT INTO statements VALUES ('purpose', NEW.at, 'not what the holder said'); END;", "CREATE TRIGGER more")]
    [Arguments("CREATE INDEX slow ON log (length(why));", "CREATE INDEX slow")]
    [Arguments("ALTER TABLE log ADD COLUMN extra TEXT DEFAULT (hex(1));", "its table 'log' is missing, or is not the one BrowserAI makes")]
    [Arguments("DROP TABLE log;", "its table 'log' is missing")]
    public async Task AFileThatRunsSomethingOfItsOwnIsNotReadAsARecord(string prepared, string named)
    {
        using var scratch = await ScratchDirectory.CreateAsync("sqlite-prepared");

        var path = Path.Combine(scratch.Path, SessionStore.DataFileName);

        await (await SessionStore.OpenForWritingAsync(path)).DisposeAsync();

        using (var raw = SqliteDatabase.OpenForWriting(path))
        {
            raw.Execute(prepared);
        }

        var writing = await Assert.ThrowsAsync<SqliteException>(() => SessionStore.OpenForWritingAsync(path));
        var reading = await Assert.ThrowsAsync<SqliteException>(() => SessionStore.OpenForReadingAsync(path));
        var asItStands = await Assert.ThrowsAsync<SqliteException>(() => SessionStore.OpenAsItStandsAsync(path));
        var looking = await Assert.ThrowsAsync<SqliteException>(() => SessionStore.RecordLookAsync(path, new StoredLook(Now(), "looking", SessionStore.Successful, Now(), Failure: null, "{}"), origin: string.Empty));

        foreach (var failure in new[] { writing, reading, asItStands, looking })
        {
            await Assert.That(failure!.Message).Contains("is not a record that BrowserAI made");
            await Assert.That(failure.Message).Contains(named);
        }
    }

    /// <summary>
    /// Each build has laid its tables out in its own way, and a later one may add a table or a plain column. The
    /// check for prepared files must not turn those away.
    /// </summary>
    [Test]
    public async Task ARecordOfAnEarlierOrALaterBuildIsStillReadAndWritten()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sqlite-other-builds");

        var path = Path.Combine(scratch.Path, SessionStore.DataFileName);

        using (var raw = SqliteDatabase.OpenForWriting(path))
        {
            // BrowserAI 2.0.0 kept no `look`, and one line for each table.
            raw.Execute(
                """
                CREATE TABLE statements (field TEXT NOT NULL, at TEXT NOT NULL, value TEXT NOT NULL);
                CREATE TABLE log (id INTEGER PRIMARY KEY, at TEXT NOT NULL, tool TEXT NOT NULL, why TEXT NOT NULL, outcome TEXT NOT NULL, settled_at TEXT, failure BLOB);
                PRAGMA user_version = 1;
                """);
        }

        // The look adds its column, which SQLite writes at the end of the table's text.
        await Assert.That(await SessionStore.RecordLookAsync(path, new StoredLook(Now(), "looking", SessionStore.Successful, Now(), Failure: null, "{}"), origin: string.Empty)).IsTrue();

        using (var raw = SqliteDatabase.OpenForWriting(path))
        {
            raw.Execute("ALTER TABLE statements ADD COLUMN noted_by TEXT; CREATE TABLE notes (id INTEGER PRIMARY KEY, note TEXT);");
        }

        await using var store = await SessionStore.OpenForWritingAsync(path);

        await store.AppendAsync(new StoredStatement("purpose", Now(), "written by this build"));

        await Assert.That((await store.StatementsAsync()).Count).IsEqualTo(1);
        await Assert.That(await store.LogLengthAsync()).IsEqualTo(1);
    }

    /// <summary>
    /// The pages of a table can name each other in a ring, and a read of it then never ends. So every read of a
    /// whole table counts, and stops with a refusal.
    /// </summary>
    [Test]
    public async Task AReadStopsAtTheSizeThatNoSessionReaches()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sqlite-limits");
        await using var store = await SessionStore.OpenForWritingAsync(Path.Combine(scratch.Path, SessionStore.DataFileName));

        for (var index = 0; index < 3; index++)
        {
            await store.AppendAsync(new StoredStatement("purpose", Now(), "a purpose"));
            _ = await store.AppendLogAsync(Now(), index is 0 ? "browser_navigate" : SessionToolSurface.CatchUp, "a call", SessionStore.InFlight);
        }

        await Assert.That((await store.RunAsync(opened => opened.Statements(most: 3))).Count).IsEqualTo(3);
        await Assert.That(await store.RunAsync(opened => opened.LogLength(most: 3))).IsEqualTo(3);
        await Assert.That(await store.RunAsync(opened => opened.NewestUseAt(most: 3))).IsNotNull();

        // The newest use is behind two looks, and a search that may see one row does not find it.
        await Assert.That(await store.RunAsync(opened => opened.NewestUseAt(most: 1))).IsNull();

        Task[] tooMany =
        [
            store.RunAsync(opened => opened.Statements(most: 2)),
            store.RunAsync(opened => opened.Statements(mostText: 40)),
            store.RunAsync(opened => opened.LogLength(most: 2)),
            store.RunAsync(opened => opened.Log(mostText: 40)),
        ];

        foreach (var read in tooMany)
        {
            await Assert.That((await Assert.ThrowsAsync<SqliteException>(() => read))!.Message).Contains("than any session");
        }

        // One value has the same limit, which SQLite holds before it reads the value.
        using var database = SqliteDatabase.OpenInMemory();

        database.SetLongestValue(1_000);

        await Assert.That(database.QueryInt64("SELECT length(zeroblob(1000));")).IsEqualTo(1_000);
        _ = Assert.Throws<SqliteException>(() => database.QueryInt64("SELECT length(zeroblob(1001));"));
    }

    /// <summary>The limit of a read counts every text of a row: when the call ended, what it failed with and who looked too.</summary>
    [Test]
    public async Task TheLimitOfALogReadCountsEveryTextOfARow()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sqlite-log-limit");
        await using var store = await SessionStore.OpenForWritingAsync(Path.Combine(scratch.Path, SessionStore.DataFileName));

        await store.RunAsync(opened =>
        {
            opened.AppendLook(new StoredLook(Now(), "a look", SessionStore.Failed, Now(), [1, 2, 3], "{}"));
            return true;
        });

        var row = (await store.RunAsync(static opened => opened.Log())).Single();
        var size = 1L + row.At.Length + row.Tool.Length + row.Why.Length + row.Outcome.Length + row.SettledAt!.Length + row.Failure!.Length + row.Look!.Length;

        await Assert.That((await store.RunAsync(opened => opened.Log(mostText: size))).Count).IsEqualTo(1);

        _ = await Assert.ThrowsAsync<SqliteException>(() => store.RunAsync(opened => opened.Log(mostText: size - 1)));
    }

    /// <summary>
    /// A call that never got an answer has to stay visible, and it does as a row that still says <c>in-flight</c>.
    /// </summary>
    [Test]
    public async Task ALogRowIsWrittenInFlightAndSettledOnTheSameRow()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sqlite-log");
        await using var store = await SessionStore.OpenForWritingAsync(Path.Combine(scratch.Path, SessionStore.DataFileName));

        var hung = await store.AppendLogAsync(Now(), "browser_navigate", "the one that never came back", SessionStore.InFlight);
        var answered = await store.AppendLogAsync(Now(), "browser_click", "the one that did", SessionStore.InFlight);

        await Assert.That(answered).IsGreaterThan(hung);

        var payload = Encoding.UTF8.GetBytes("{\"error\":{\"code\":-32000,\"message\":\"the child said no\"}}");

        await Assert.That(await store.SettleAsync(answered, SessionStore.Failed, Now(), payload)).IsTrue();
        await Assert.That(await store.SettleAsync(hung + answered + 1_000, SessionStore.Successful, Now(), null)).IsFalse();

        var rows = await store.LogAsync();

        await Assert.That(rows.Count).IsEqualTo(2);

        // The call that hangs: a reader has to be able to say that no answer was recorded.
        await Assert.That(rows[0].Outcome).IsEqualTo(SessionStore.InFlight);
        await Assert.That(rows[0].SettledAt).IsNull();
        await Assert.That(rows[0].Failure).IsNull();

        // The settled one has the outcome, the time and the child's exact bytes.
        await Assert.That(rows[1].Outcome).IsEqualTo(SessionStore.Failed);
        await Assert.That(rows[1].SettledAt).IsNotNull();
        await Assert.That(rows[1].Failure).IsNotNull();
        await Assert.That(Encoding.UTF8.GetString(rows[1].Failure!)).IsEqualTo(Encoding.UTF8.GetString(payload));

        // A call that succeeded stores no payload, which keeps the usual row small.
        await Assert.That(await store.SettleAsync(hung, SessionStore.Successful, Now(), null)).IsTrue();
        await Assert.That((await store.LogAsync())[0].Failure).IsNull();
        await Assert.That((await store.LogAsync())[0].Outcome).IsEqualTo(SessionStore.Successful);
    }

    /// <summary>
    /// A byte count of <c>-1</c>, as most examples write it, makes SQLite read up to the first zero byte. The value
    /// is then cut off without an error. A <c>why</c> is the caller's own text and can hold such a character.
    /// </summary>
    [Test]
    public async Task AStoredValueCarryingAZeroByteComesBackWhole()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sqlite-nul");
        await using var store = await SessionStore.OpenForWritingAsync(Path.Combine(scratch.Path, SessionStore.DataFileName));

        const string Why = "before\0after";

        _ = await store.AppendLogAsync(Now(), "browser_navigate", Why, SessionStore.InFlight);

        var stored = (await store.LogAsync())[0].Why;

        await Assert.That(stored).IsEqualTo(Why);
        await Assert.That(stored.Length).IsEqualTo(Why.Length);

        // The empty string is the other end of it: SQLite reads a null pointer for an empty buffer as NULL, and
        // the record would say that there was no `why` at all.
        _ = await store.AppendLogAsync(Now(), "browser_click", string.Empty, SessionStore.InFlight);

        await Assert.That((await store.LogAsync())[1].Why).IsEqualTo(string.Empty);
        await Assert.That((await store.LogAsync())[1].Why).IsNotNull();
    }

    /// <summary>An append is one <c>INSERT</c>, so nothing needs a limit, and a limit would lose data in silence.</summary>
    [Test]
    public async Task NothingInTheStoreIsCappedByLengthOrByCount()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sqlite-uncapped");
        await using var store = await SessionStore.OpenForWritingAsync(Path.Combine(scratch.Path, SessionStore.DataFileName));

        // Very long texts, so that a limit on their length would show.
        var essay = new string('w', 100_000);

        _ = await store.AppendLogAsync(Now(), "browser_navigate", essay, SessionStore.InFlight);
        await store.AppendAsync(new StoredStatement("purpose", Now(), essay));

        await Assert.That((await store.LogAsync())[0].Why.Length).IsEqualTo(essay.Length);
        await Assert.That((await store.StatementsAsync())[0].Value.Length).IsEqualTo(essay.Length);

        // The number of rows has no limit either.
        for (var index = 0; index < 500; index++)
        {
            _ = await store.AppendLogAsync(Now(), "browser_click", index.ToString(CultureInfo.InvariantCulture), SessionStore.InFlight);
        }

        await Assert.That(await store.LogLengthAsync()).IsEqualTo(501);

        // The first row is still the first one. Paging would shift if old rows were dropped.
        await Assert.That((await store.LogAsync(skip: 0, take: 1))[0].Why.Length).IsEqualTo(essay.Length);
        await Assert.That((await store.LogAsync(skip: 500, take: 1))[0].Why).IsEqualTo("499");
    }

    /// <summary>
    /// Reading a session that another BrowserAI drives is what a reader is for, so the lock file is held for the
    /// whole test. A reader that showed the session as it was when the writer opened it would be wrong without
    /// saying so.
    /// </summary>
    [Test]
    public async Task AReaderSeesWhatALiveWriterHasJustAppended()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sqlite-live-read");

        var lockFile = Path.Combine(scratch.Path, LockFile.FileName);
        var data = Path.Combine(scratch.Path, SessionStore.DataFileName);

        using var hold = await LockFiles.TakeAsync(lockFile, LockFileHolder.ForThisProcess());
        await using var writer = await SessionStore.OpenForWritingAsync(data);

        await writer.RecordAcquisitionAsync([new StoredStatement("purpose", Now(), "be read from while it is being written to")]);

        var first = await writer.AppendLogAsync(Now(), "browser_navigate", "the first call", SessionStore.InFlight);

        await using (var reader = await SessionStore.OpenForReadingAsync(data))
        {
            var refused = await Assert.ThrowsAsync<SqliteException>(() => reader.AppendLogAsync(Now(), "browser_click", "a call written by a reader", SessionStore.InFlight));

            await Assert.That(refused!.Result).IsEqualTo(Sqlite.ReadOnly);
            await Assert.That(await reader.LogLengthAsync()).IsEqualTo(1);
            await Assert.That((await reader.StatementsAsync())[0].Value).IsEqualTo("be read from while it is being written to");
        }

        // More rows, with the guard still held, and a second reader.
        _ = await writer.SettleAsync(first, SessionStore.Successful, Now(), null);
        _ = await writer.AppendLogAsync(Now(), "browser_click", "the second call", SessionStore.InFlight);

        await using (var reader = await SessionStore.OpenForReadingAsync(data))
        {
            await Assert.That(await reader.LogLengthAsync()).IsEqualTo(2);
            await Assert.That((await reader.LogAsync())[0].Outcome).IsEqualTo(SessionStore.Successful);
            await Assert.That((await reader.LogAsync())[1].Why).IsEqualTo("the second call");
        }

        // The guard was held all the time: whoever wants to write is still refused.
        await Assert.That(LockFile.Probe(lockFile).State).IsEqualTo(LockFileState.Held);
    }

    /// <summary>
    /// When a holder dies, its <c>-wal</c> file has rows that the store file does not have. Reading them needs the
    /// <c>-shm</c> index, and a reader that may not create files in the directory cannot make one. It is refused,
    /// because the store file alone would give an old history without saying so. The next open for writing recovers
    /// the log.
    /// </summary>
    /// <remarks>
    /// The crash is made by copying the store and its <c>-wal</c> while a writer has them open. The missing
    /// <c>-shm</c> is right, because that file is never part of what SQLite has to keep.
    /// </remarks>
    [Test]
    public async Task AReadOnlyOpenAgainstAnUncheckpointedWalIsRefusedUntilSomebodyWritesToIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sqlite-hot-wal");

        var live = Path.Combine(scratch.Path, "live");
        var dead = Path.Combine(scratch.Path, "dead");

        _ = Directory.CreateDirectory(live);
        _ = Directory.CreateDirectory(dead);

        var livePath = Path.Combine(live, SessionStore.DataFileName);
        var deadPath = Path.Combine(dead, SessionStore.DataFileName);

        // A clean close first, so that the schema is in the store file. Without it the copy would be refused for
        // having no schema, which looks the same.
        await (await SessionStore.OpenForWritingAsync(livePath)).DisposeAsync();

        await using (var writer = await SessionStore.OpenForWritingAsync(livePath))
        {
            _ = await writer.AppendLogAsync(Now(), "browser_navigate", "committed into the log and never folded back", SessionStore.InFlight);

            await CopyWhileHeldAsync(livePath, deadPath);
            await CopyWhileHeldAsync(livePath + "-wal", deadPath + "-wal");
        }

        // What a killed holder leaves: the store, its log, and no index.
        await Assert.That(File.Exists(deadPath)).IsTrue();
        await Assert.That(new FileInfo(deadPath + "-wal").Length).IsGreaterThan(0);
        await Assert.That(File.Exists(deadPath + "-shm")).IsFalse();

        using (var denial = DirectoryDenial.Apply(dead, FileSystemRights.CreateFiles, InheritanceFlags.None, PropagationFlags.None))
        {
            var refused = await Assert.ThrowsAsync<SqliteException>(() => SessionStore.OpenForReadingAsync(deadPath));

            await Assert.That(refused).IsNotNull();
            await Assert.That(refused!.Message).Contains(deadPath);
            await Assert.That(refused.Result).IsEqualTo(Sqlite.CannotOpen);

            // The refused open created nothing.
            await Assert.That(File.Exists(deadPath + "-shm")).IsFalse();
        }

        // The next acquisition opens for writing, and that recovers the log.
        await using (var recovered = await SessionStore.OpenForWritingAsync(deadPath))
        {
            await Assert.That(await recovered.LogLengthAsync()).IsEqualTo(1);
            await Assert.That((await recovered.LogAsync())[0].Why).IsEqualTo("committed into the log and never folded back");
        }

        // The same read-only open works now, so the refusal was about the index and not about reading only.
        await using var reader = await SessionStore.OpenForReadingAsync(deadPath);

        await Assert.That(await reader.LogLengthAsync()).IsEqualTo(1);
    }

    /// <summary>
    /// SQLite's read-only flag is about the store file and not about the <c>-shm</c> index. So where the directory
    /// can be written, a read-only open recovers the crashed session's newest rows, and leaves a file behind.
    /// </summary>
    /// <remarks>
    /// Without write access it is refused; see
    /// <see cref="AReadOnlyOpenAgainstAnUncheckpointedWalIsRefusedUntilSomebodyWritesToIt"/>.
    /// </remarks>
    [Test]
    public async Task AReadOnlyOpenInAWritableDirectoryRecoversACrashedLogAndLeavesAnIndexBehind()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sqlite-hot-wal-writable");

        var live = Path.Combine(scratch.Path, "live");
        var dead = Path.Combine(scratch.Path, "dead");

        _ = Directory.CreateDirectory(live);
        _ = Directory.CreateDirectory(dead);

        var livePath = Path.Combine(live, SessionStore.DataFileName);
        var deadPath = Path.Combine(dead, SessionStore.DataFileName);

        await (await SessionStore.OpenForWritingAsync(livePath)).DisposeAsync();

        await using (var writer = await SessionStore.OpenForWritingAsync(livePath))
        {
            _ = await writer.AppendLogAsync(Now(), "browser_navigate", "committed by a holder that never closed", SessionStore.InFlight);

            await CopyWhileHeldAsync(livePath, deadPath);
            await CopyWhileHeldAsync(livePath + "-wal", deadPath + "-wal");
        }

        await Assert.That(File.Exists(deadPath + "-shm")).IsFalse();

        await using (var reader = await SessionStore.OpenForReadingAsync(deadPath))
        {
            // The rows from the log are there, and not only those of the store file.
            await Assert.That(await reader.LogLengthAsync()).IsEqualTo(1);
            await Assert.That((await reader.LogAsync())[0].Why).IsEqualTo("committed by a holder that never closed");
        }

        // The price: a file appeared in a directory that was only read.
        await Assert.That(File.Exists(deadPath + "-shm")).IsTrue();
    }

    /// <summary>
    /// sqlite.org recommends <c>SQLITE_THREADSAFE=0</c>, and this project does not follow that: several threads of
    /// BrowserAI use SQLite at once, and a library without mutexes would damage data without an error.
    /// </summary>
    [Test]
    public async Task TheLibraryThisHostLoadedKeptItsMutexes()
    {
        Sqlite.RequireASupportedBuild();

        // The list has options in it at all; an empty one would pass the last check.
        await Assert.That(Sqlite.CompileOptions.Count).IsGreaterThan(0);
        await Assert.That(Sqlite.CompileOptions.Any(option => option.StartsWith("THREADSAFE=", StringComparison.Ordinal))).IsTrue();
        await Assert.That(Sqlite.CompileOptions).DoesNotContain("THREADSAFE=0");

        // A version comes back, so this is a working library.
        await Assert.That(Sqlite.Version).IsNotEqualTo(Sqlite.UnknownVersion);
    }

    /// <summary>
    /// Copies a file that a live SQLite connection has open. <c>File.Copy</c> does not share writing, so Windows
    /// refuses it.
    /// </summary>
    private static async Task CopyWhileHeldAsync(string from, string to)
    {
        await using var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 65_536, FileOptions.Asynchronous);
        await using var destination = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 65_536, FileOptions.Asynchronous);

        await source.CopyToAsync(destination);
    }
}
