// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Storage;

/// <summary>A SQLite call that failed: the result code for the caller, the message for the reader.</summary>
internal sealed class SqliteException : Exception
{
    /// <summary>Creates an exception with no result code and no message of its own.</summary>
    public SqliteException()
    {
    }

    /// <summary>Creates an exception with a message and no result code.</summary>
    public SqliteException(string message)
        : base(message)
    {
    }

    /// <summary>Creates an exception wrapping another.</summary>
    public SqliteException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates an exception naming the <c>SQLITE_*</c> code SQLite answered with.</summary>
    public SqliteException(int result, string message)
        : base(message) => Result = result;

    /// <summary>The <c>SQLITE_*</c> code, or <see cref="Sqlite.Ok"/> when there was none.</summary>
    public int Result { get; }

    /// <summary>Whether the file is a record of another version than this build reads. Its <see cref="Result"/> is that of a file that is no database, and a session can still be behind it.</summary>
    public bool IsOfAnotherVersion { get; init; }
}
