// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;
using System.Text;

namespace BrowserAI.Storage;

/// <summary>One compiled statement: bind, step, read, finalize. It is used once.</summary>
/// <remarks>
/// There is no <c>reset</c> and no <c>clear_bindings</c>, so a statement's bindings are always exactly
/// what this caller put there. Every bind is checked, because a bind that silently did nothing writes
/// a readable row that says something else than what happened.
/// </remarks>
internal sealed class SqliteStatement : IDisposable
{
    private readonly SqliteDatabase _database;
    private readonly SqliteStatementHandle _handle;
    private readonly string _sql;

    internal SqliteStatement(SqliteDatabase database, SqliteStatementHandle handle, string sql)
    {
        _database = database;
        _handle = handle;
        _sql = sql;
    }

    /// <summary>Binds text to a one-based parameter.</summary>
    /// <remarks>
    /// The length is passed explicitly. With <c>-1</c> SQLite reads to the first zero byte, and a value
    /// that carries U+0000 is silently cut there. The buffer has a terminator that is not counted, because
    /// a zero-length array marshals to a pointer SQLite reads as <c>NULL</c> and not as the empty string.
    /// </remarks>
    public SqliteStatement BindText(int index, string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var byteCount = Encoding.UTF8.GetByteCount(value);
        var buffer = new byte[byteCount + 1];

        _ = Encoding.UTF8.GetBytes(value, buffer);

        return Checked(Sqlite.BindText(_handle, index, buffer, byteCount, Sqlite.Transient), index);
    }

    /// <summary>Binds an integer to a one-based parameter.</summary>
    public SqliteStatement BindInt64(int index, long value) =>
        Checked(Sqlite.BindInt64(_handle, index, value), index);

    /// <summary>Binds bytes, or SQL <c>NULL</c> for a null reference, to a one-based parameter.</summary>
    /// <remarks>
    /// An empty array is a zero-length blob and not <c>NULL</c>. Its pointer must not be null for that,
    /// because <c>sqlite3_bind_blob</c> reads a null pointer as <c>NULL</c> whatever the length says; hence
    /// the buffer of one byte.
    /// </remarks>
    public SqliteStatement BindBlob(int index, byte[]? value)
    {
        if (value is null)
        {
            return Checked(Sqlite.BindNull(_handle, index), index);
        }

        var buffer = value.Length is 0 ? new byte[1] : value;

        return Checked(Sqlite.BindBlob(_handle, index, buffer, value.Length, Sqlite.Transient), index);
    }

    /// <summary>Runs the statement one row further.</summary>
    /// <returns><see langword="true"/> when a row arrived, <see langword="false"/> when the statement finished.</returns>
    /// <exception cref="SqliteException">SQLite refused, which includes <c>SQLITE_BUSY</c> after the timeout.</exception>
    public bool Step()
    {
        var result = Sqlite.Step(_handle);

        return result switch
        {
            Sqlite.Row => true,
            Sqlite.Done => false,
            _ => throw _database.Failure(result, _sql),
        };
    }

    /// <summary>Runs a statement whose rows nobody wants.</summary>
    /// <remarks>Rows are passed over and not refused: <c>INSERT ... RETURNING</c> and some pragmas answer with one.</remarks>
    public void Run()
    {
        while (Step())
        {
            // Stopping at the first row would leave a write half done.
        }
    }

    /// <summary>Whether a zero-based column of the current row is SQL <c>NULL</c>.</summary>
    public bool IsNullAt(int index) => Sqlite.ColumnType(_handle, index) is Sqlite.TypeNull;

    /// <summary>Reads a zero-based column of the current row as text, or <see langword="null"/> for SQL <c>NULL</c>.</summary>
    /// <remarks>
    /// The length comes from <c>sqlite3_column_bytes</c>, because the value may carry U+0000. It is asked
    /// after the text: SQLite converts in place on the first typed accessor, and the length is the length
    /// after that.
    /// </remarks>
    public string? TextAt(int index)
    {
        if (IsNullAt(index))
        {
            return null;
        }

        var pointer = Sqlite.ColumnText(_handle, index);
        var length = Sqlite.ColumnBytes(_handle, index);

        if (pointer == IntPtr.Zero || length <= 0)
        {
            return string.Empty;
        }

        var bytes = new byte[length];

        Marshal.Copy(pointer, bytes, 0, length);

        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>Reads a zero-based column of the current row as an integer. SQL <c>NULL</c> reads as zero, so ask <see cref="IsNullAt"/> where that matters.</summary>
    public long Int64At(int index) => Sqlite.ColumnInt64(_handle, index);

    /// <summary>Reads a zero-based column of the current row as bytes, or <see langword="null"/> for SQL <c>NULL</c>.</summary>
    /// <remarks>The type is asked first, because a zero-length blob answers with a null pointer as well.</remarks>
    public byte[]? BlobAt(int index)
    {
        if (IsNullAt(index))
        {
            return null;
        }

        var pointer = Sqlite.ColumnBlob(_handle, index);
        var length = Sqlite.ColumnBytes(_handle, index);

        if (pointer == IntPtr.Zero || length <= 0)
        {
            return [];
        }

        var bytes = new byte[length];

        Marshal.Copy(pointer, bytes, 0, length);

        return bytes;
    }

    /// <inheritdoc />
    public void Dispose() => _handle.Dispose();

    private SqliteStatement Checked(int result, int index)
    {
        if (result is not Sqlite.Ok)
        {
            throw _database.Failure(result, $"binding parameter {index} of \"{_sql}\"");
        }

        return this;
    }
}
