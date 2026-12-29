// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace BrowserAI.Storage;

/// <summary>One open SQLite connection. It closes when this object is disposed and at no other time.</summary>
/// <remarks>
/// The library is built serialized (<see cref="Sqlite.RequireASupportedBuild"/>), so single calls from
/// several threads are safe. A sequence of prepare, bind and step is not kept together here: the caller
/// keeps other callers out.
/// </remarks>
internal sealed class SqliteDatabase : IDisposable
{
    private readonly SqliteDatabaseHandle _handle;

    private SqliteDatabase(SqliteDatabaseHandle handle, string path)
    {
        _handle = handle;
        Path = path;
    }

    /// <summary>What this connection was opened against, for messages.</summary>
    public string Path { get; }

    /// <summary>The rowid of the most recent successful insert on this connection.</summary>
    public long LastInsertRowId => Sqlite.LastInsertRowId(_handle);

    /// <summary>How many rows the most recent statement changed.</summary>
    public int Changes => Sqlite.Changes(_handle);

    /// <summary>Opens a database in memory, for questions about the library and not about a file.</summary>
    public static SqliteDatabase OpenInMemory() =>
        Open(":memory:", Sqlite.OpenReadWrite | Sqlite.OpenCreate);

    /// <summary>Opens a database for writing, creating it if it is not there.</summary>
    public static SqliteDatabase OpenForWriting(string path) =>
        Open(path, Sqlite.OpenReadWrite | Sqlite.OpenCreate);

    /// <summary>
    /// Opens an existing database for writing and never makes one, so that a session destroyed while
    /// somebody read it does not come back as an empty database.
    /// </summary>
    public static SqliteDatabase OpenExistingForWriting(string path) =>
        Open(path, Sqlite.OpenReadWrite);

    /// <summary>Opens an existing database for reading, and never creates it.</summary>
    /// <remarks>
    /// Read-only covers the database file and not its directory: this open can still create the shared-memory
    /// file that a write-ahead log needs, and it is refused only where it may not. See <see cref="SessionStore"/>.
    /// </remarks>
    public static SqliteDatabase OpenForReading(string path) =>
        Open(path, Sqlite.OpenReadOnly);

    /// <summary>Opens an existing database for reading as a file that nobody writes: without a lock and without another file.</summary>
    /// <remarks>
    /// SQLite does not look whether that is so, and it does not read a write-ahead log. So the caller has to
    /// know both: that nothing writes the file meanwhile, and that no row is still in the log.
    /// </remarks>
    public static SqliteDatabase OpenImmutable(string path) =>
        Open(ImmutableUri(path), Sqlite.OpenReadOnly | Sqlite.OpenUri);

    /// <summary>A path as a <c>file:</c> URI that opens the database immutable.</summary>
    /// <remarks>Percent-encoded, so that a <c>?</c>, <c>#</c> or <c>%</c> in a folder's name stays part of the path.</remarks>
    internal static string ImmutableUri(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var slashed = path.Replace('\\', '/');
        var uri = new StringBuilder("file://", slashed.Length + 32);

        if (!slashed.StartsWith('/', StringComparison.Ordinal))
        {
            _ = uri.Append('/');
        }

        foreach (var value in Encoding.UTF8.GetBytes(slashed))
        {
            _ = value is (>= (byte)'a' and <= (byte)'z') or (>= (byte)'A' and <= (byte)'Z') or (>= (byte)'0' and <= (byte)'9')
                or (byte)'-' or (byte)'.' or (byte)'_' or (byte)'~' or (byte)'/' or (byte)':'
                ? uri.Append((char)value)
                : uri.Append('%').Append(value.ToString("X2", CultureInfo.InvariantCulture));
        }

        return uri.Append("?immutable=1").ToString();
    }

    /// <summary>Opens a database with an explicit set of <c>SQLITE_OPEN_*</c> flags.</summary>
    /// <remarks>
    /// <c>sqlite3_open_v2</c> normally yields a handle on failure too, and only that handle can say what went
    /// wrong. So the message is read from it first, and then it is closed, or the connection leaks. There is
    /// no handle only when the allocation itself failed; <see cref="Sqlite.Describe"/> is for that case.
    /// </remarks>
    private static SqliteDatabase Open(string path, int flags)
    {
        Sqlite.EnsureInitialized();

        var result = Sqlite.OpenV2(path, out var handle, flags, vfs: null);

        if (result is Sqlite.Ok && !handle.IsInvalid)
        {
            return new SqliteDatabase(handle, path);
        }

        var message = handle.IsInvalid ? Sqlite.Describe(result) : MessageOn(handle, result);

        handle.Dispose();

        throw new SqliteException(
            result,
            $"SQLite could not open '{path}': {message} (result {result.ToString(CultureInfo.InvariantCulture)}).");
    }

    /// <summary>Runs one or more statements that produce no rows: schema, setting pragmas, transaction control.</summary>
    /// <remarks>Text with more than one statement belongs here, because <see cref="Prepare"/> compiles the first and silently ignores the rest.</remarks>
    public void Execute(string sql)
    {
        var result = Sqlite.Exec(_handle, sql, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

        if (result is not Sqlite.Ok)
        {
            throw Failure(result, sql);
        }
    }

    /// <summary>Compiles exactly one statement, which the caller disposes.</summary>
    public SqliteStatement Prepare(string sql)
    {
        // A byte count of -1 reads to the terminator. With no tail pointer, a second statement is dropped without a warning.
        var result = Sqlite.PrepareV2(_handle, sql, byteCount: -1, out var statement, tail: IntPtr.Zero);

        if (result is Sqlite.Ok && !statement.IsInvalid)
        {
            return new SqliteStatement(this, statement, sql);
        }

        var failure = Failure(result, sql);

        statement.Dispose();

        throw failure;
    }

    /// <summary>Runs one statement and answers the first column of every row, as text.</summary>
    public IReadOnlyList<string> Query(string sql)
    {
        var answers = new List<string>();

        using var statement = Prepare(sql);

        while (statement.Step())
        {
            answers.Add(statement.TextAt(0) ?? string.Empty);
        }

        return answers;
    }

    /// <summary>Runs one statement and answers the first column of the first row, or <see langword="null"/> when there is none.</summary>
    public long? QueryInt64(string sql)
    {
        using var statement = Prepare(sql);

        return statement.Step() ? statement.Int64At(0) : null;
    }

    /// <summary>How long a statement blocked by another connection retries before it answers <see cref="Sqlite.Busy"/>.</summary>
    /// <remarks>Not through <c>PRAGMA busy_timeout</c>: that is a statement, which the contention it is meant for can refuse.</remarks>
    public void SetBusyTimeout(TimeSpan patience)
    {
        var result = Sqlite.BusyTimeout(_handle, (int)patience.TotalMilliseconds);

        if (result is not Sqlite.Ok)
        {
            throw Failure(result, "sqlite3_busy_timeout");
        }
    }

    /// <summary>Sets the longest value or row that this connection reads or writes. A longer one is refused with <c>SQLITE_TOOBIG</c>.</summary>
    public void SetLongestValue(int bytes) => _ = Sqlite.Limit(_handle, Sqlite.LimitLength, bytes);

    /// <summary>Builds the exception for a failed call on this connection, for the caller to throw.</summary>
    public SqliteException Failure(int result, string sql) =>
        new(
            result,
            $"SQLite refused '{sql}' on '{Path}': {MessageOn(_handle, result)} (result {result.ToString(CultureInfo.InvariantCulture)}).");

    /// <inheritdoc />
    public void Dispose() => _handle.Dispose();

    private static string MessageOn(SqliteDatabaseHandle handle, int result) =>
        Marshal.PtrToStringUTF8(Sqlite.ErrorMessage(handle)) ?? Sqlite.Describe(result);
}
