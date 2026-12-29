// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Sessions;
using BrowserAI.Storage;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A session store's statements for tests, each handed to the store's own thread and awaited.
/// The members of <see cref="SessionStoreConnection"/> refuse any other thread.
/// </summary>
internal static class SessionStores
{
    /// <summary>Runs work that gives nothing back.</summary>
    public static Task RunAsync(this SessionStore store, Action<SessionStoreConnection> work) =>
        store.RunAsync(connection =>
        {
            work(connection);
            return true;
        });

    public static Task<IReadOnlyList<StoredStatement>> StatementsAsync(this SessionStore store) =>
        store.RunAsync(connection => connection.Statements());

    public static Task<IReadOnlyList<StoredLogEntry>> LogAsync(this SessionStore store, long skip = 0, long take = -1) =>
        store.RunAsync(connection => connection.Log(skip, take));

    public static Task<long> LogLengthAsync(this SessionStore store) =>
        store.RunAsync(connection => connection.LogLength());

    public static Task<long> AppendLogAsync(this SessionStore store, string at, string tool, string why, string outcome) =>
        store.RunAsync(connection => connection.AppendLog(at, tool, why, outcome));

    public static Task<bool> SettleAsync(this SessionStore store, long id, string outcome, string settledAt, byte[]? failure) =>
        store.RunAsync(connection => connection.Settle(id, outcome, settledAt, failure));

    public static Task AppendAsync(this SessionStore store, StoredStatement statement) =>
        store.RunAsync(connection => connection.Append(statement));

    public static Task RecordAcquisitionAsync(this SessionStore store, IReadOnlyList<StoredStatement> statements) =>
        store.RunAsync(connection => connection.RecordAcquisition(statements));

    public static Task<long> BusyTimeoutInMillisecondsAsync(this SessionStore store) =>
        store.RunAsync(connection => connection.BusyTimeoutInMilliseconds());

    public static Task<SessionRecord> RecordAsync(this SessionStore store) =>
        store.RunAsync(SessionRecordReader.Read);

    /// <summary>One page of the log. A negative <paramref name="take"/> means every row.</summary>
    public static Task<IReadOnlyList<SessionLogRow>> LogRowsAsync(this SessionStore store, long skip, long take) =>
        store.RunAsync(connection => SessionRecordReader.Log(connection, skip, take));

    /// <summary>The journal mode a store's file is in, which the file keeps, read by a connection of the test's own.</summary>
    public static string JournalMode(string path)
    {
        using var database = SqliteDatabase.OpenForReading(path);

        return database.Query("PRAGMA journal_mode;").Single();
    }

    /// <summary>The schema version a store's file says, read by a connection of the test's own.</summary>
    public static long? RecordedSchemaVersion(string path)
    {
        using var database = SqliteDatabase.OpenForReading(path);

        return database.QueryInt64("PRAGMA user_version;");
    }
}
