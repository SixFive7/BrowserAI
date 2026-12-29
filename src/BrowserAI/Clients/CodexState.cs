// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.Runtime;
using BrowserAI.Storage;

namespace BrowserAI.Clients;

/// <summary>The first message of a Codex thread, from the <c>threads</c> table of Codex's state database.</summary>
/// <remarks>
/// <para>
/// Codex 0.162.0 keeps the message in the column <c>title</c>. Its desktop app at 0.159 alpha has no such
/// database, which is why <see cref="CodexThreads.FirstMessage"/> exists too.
/// </para>
/// <para>
/// The read must leave no file behind in Codex's home. A read-only open of a database in write-ahead-log mode
/// without a <c>-wal</c> beside it, which is how a clean close leaves it, creates a <c>-wal</c> and a
/// <c>-shm</c> and keeps both (SQLite 3.55.0). So the files that are there decide the open:
/// </para>
/// <list type="bullet">
/// <item>No <c>-wal</c>: opened with <c>immutable=1</c>, which takes no lock and opens no other file.</item>
/// <item>A <c>-wal</c> and a <c>-shm</c>: opened read-only, as any second reader. <c>immutable=1</c> would
/// skip the log, where every row can still be.</item>
/// <item>A <c>-wal</c> and no <c>-shm</c>: not opened, because that would create the <c>-shm</c>.</item>
/// </list>
/// <para>
/// The database is open for one statement only, because SQLite does not share delete and Codex can neither
/// delete nor rename the file meanwhile.
/// </para>
/// </remarks>
internal static class CodexState
{
    /// <summary>The state database's name in Codex's home, as Codex 0.162.0 names it.</summary>
    public const string FileName = "state_5.sqlite";

    /// <summary>The thread's first message, or <see langword="null"/> when there is no database, no such thread, or no read.</summary>
    /// <remarks>SQLite has no asynchronous read, so it runs on a thread of its own and blocks no pool worker.</remarks>
    public static async Task<string?> TitleOfAsync(string database, string threadId)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(threadId);

        using var thread = new DedicatedThread("BrowserAI Codex state");

        return await thread.RunAsync(() => ReadTitle(database, threadId)).ConfigureAwait(false);
    }

    /// <summary>The read itself. Call it on a thread that may block.</summary>
    private static string? ReadTitle(string database, string threadId)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (!File.Exists(database))
            {
                return null;
            }

            var logged = File.Exists(database + "-wal");

            if (logged && !File.Exists(database + "-shm"))
            {
                return null;
            }

            try
            {
                using var connection = logged
                    ? SqliteDatabase.Open(database, Sqlite.OpenReadOnly)
                    : SqliteDatabase.Open(Immutable(database), Sqlite.OpenReadOnly | Sqlite.OpenUri);
                using var statement = connection.Prepare("SELECT title FROM threads WHERE id = ?1");

                return statement.BindText(1, threadId).Step() ? statement.TextAt(0) : null;
            }
            catch (SqliteException)
            {
                // Busy, torn or not Codex's: the loop tries once more, then gives up.
            }
        }

        return null;
    }

    /// <summary>A path as a <c>file:</c> URI that opens the database immutable.</summary>
    /// <remarks>Percent-encoded, so that a <c>?</c>, <c>#</c> or <c>%</c> in a folder's name stays part of the path.</remarks>
    internal static string Immutable(string path)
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
                : uri.Append('%').Append(value.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
        }

        return uri.Append("?immutable=1").ToString();
    }
}
