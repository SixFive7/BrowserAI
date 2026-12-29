// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Runtime;
using BrowserAI.Storage;
using static BrowserAI.Sessions.SessionAnswers;

namespace BrowserAI.Sessions;

/// <summary>The other sessions that lie in a folder, and the one the folder lies in.</summary>
/// <remarks>
/// A session is its whole folder, so a destroy deletes every session inside it as well. Both the index
/// and the disk are asked, because either can miss one: a session that another install made or that came
/// back from a backup is in no index, and the look at the disk before an <c>init</c> stops in a large
/// folder.
/// </remarks>
/// <param name="Inside">The folders of the sessions inside it, in order. A session inside one of those is named only when the index knows it.</param>
/// <param name="Around">The nearest folder above it that is a session, or <c>null</c>.</param>
/// <param name="More">Whether the look at the disk stopped before the end.</param>
/// <param name="Unlisted">Whether Windows would not list a folder that the look came to.</param>
internal sealed record NestedSessions(IReadOnlyList<string> Inside, string? Around, bool More, bool Unlisted = false)
{
    /// <summary>
    /// How many files and folders an <c>init</c> looks at on the disk, those nearest the top first.
    /// Counted and not timed, so that the same call finds the same sessions again.
    /// </summary>
    public const int LookedAtMost = 10_000;

    /// <summary>How many sessions a refusal names one by one.</summary>
    private const int NamedAtMost = 20;

    /// <summary>Whether there is any.</summary>
    public bool Any => Inside.Count > 0 || Around is not null;

    /// <summary>What an <c>init</c> has to say about a folder. An empty one is asked only for a session around it.</summary>
    /// <param name="location">The folder.</param>
    /// <param name="index">The sessions this install knows.</param>
    /// <param name="isEmpty">Whether the folder holds nothing.</param>
    /// <param name="most">How many files and folders are looked at. Only a test gives another number.</param>
    /// <returns>The sessions.</returns>
    public static async Task<NestedSessions> OfAsync(SessionPath location, SessionIndex index, bool isEmpty, long most = LookedAtMost)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(index);

        var around = await AroundItAsync(location.FullPath).ConfigureAwait(false);

        if (isEmpty)
        {
            return new NestedSessions([], around, More: false);
        }

        var seen = await FileSystemThread.RunAsync(() => Walk(location.FullPath, most)).ConfigureAwait(false);

        await SettleTheUnsureAsync(seen).ConfigureAwait(false);

        return new NestedSessions(await WithTheIndexAsync(location, index, seen.Sessions).ConfigureAwait(false), around, seen.More, seen.Unlisted);
    }

    /// <summary>
    /// Every session inside a folder that is about to be deleted, and the size of the folder. The look
    /// has no limit of its own: the delete that follows reads the same folders, so it costs less than
    /// that.
    /// </summary>
    /// <returns>The sessions, and the size in words.</returns>
    public static async Task<(IReadOnlyList<string> Inside, string Size)> InTheWayOfADestroyAsync(SessionPath location, SessionIndex index)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(index);

        var seen = await FileSystemThread.RunAsync(() => Walk(location.FullPath, long.MaxValue)).ConfigureAwait(false);

        await SettleTheUnsureAsync(seen).ConfigureAwait(false);

        return (await WithTheIndexAsync(location, index, seen.Sessions).ConfigureAwait(false), AtLeast(seen.Unlisted) + Megabytes(seen.Bytes));
    }

    /// <summary>
    /// Whether a folder can be a session, by the names in it alone. For the delete, which asks it of what stands there
    /// as it comes to the folder, and leaves what it is not sure of. <see cref="SettleAsync"/> settles that.
    /// </summary>
    public static bool MayBeOne(string directory) => HasARecord(directory) || IsASession(directory);

    /// <summary>
    /// Whether a folder that <see cref="MayBeOne"/> kept from a delete is a session. In one that is none, the file that
    /// is only named like the record is deleted, after which the delete can come to the folder again.
    /// </summary>
    /// <remarks>
    /// That file is held open from before the record is read until it is deleted. Windows moves no folder in which a
    /// file is open, so what is deleted is what was read. An answer that is kept for later would be about a path, and a
    /// session can stand there by then.
    /// </remarks>
    /// <param name="directory">The folder.</param>
    /// <param name="failures">Takes the file when it would not go. The folder then stays as well.</param>
    /// <returns>Whether it is a session, and if not, whether that file is gone.</returns>
    public static async Task<(bool IsASession, bool IsCleared)> SettleAsync(string directory, List<string> failures)
    {
        ArgumentNullException.ThrowIfNull(failures);

        var file = Path.Combine(directory, SessionLayout.DataFileName);

        try
        {
            var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.Asynchronous);

            await using (held.ConfigureAwait(false))
            {
                if (await IsOneAsync(directory).ConfigureAwait(false))
                {
                    return (IsASession: true, IsCleared: false);
                }

                await FileSystemThread.RunAsync(() =>
                {
                    // Windows deletes no file that is marked read-only.
                    File.SetAttributes(file, FileAttributes.Normal);
                    FileSystemThread.Here.DeleteFile(file);
                }).ConfigureAwait(false);

                return (IsASession: false, IsCleared: true);
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            if (await IsOneAsync(directory).ConfigureAwait(false))
            {
                return (IsASession: true, IsCleared: false);
            }

            if (!File.Exists(file))
            {
                return (IsASession: false, IsCleared: true);
            }

            failures.Add($"  {file}: {failure.Message}");

            return (IsASession: false, IsCleared: false);
        }
    }

    /// <summary>The sessions as lines of a list, each behind a dash.</summary>
    public static string Listed(IReadOnlyList<string> sessions)
    {
        ArgumentNullException.ThrowIfNull(sessions);

        var lines = sessions.Take(NamedAtMost).Select(static session => $"- {session}\n");

        return string.Concat(sessions.Count > NamedAtMost
            ? lines.Append($"- and {(sessions.Count - NamedAtMost).ToString("N0", CultureInfo.InvariantCulture)} more\n")
            : lines);
    }

    /// <summary>The number in words, for example <c>1 other session lies</c>.</summary>
    public static string Counted(int sessions) =>
        $"{sessions.ToString("N0", CultureInfo.InvariantCulture)} other {(sessions is 1 ? "session lies" : "sessions lie")}";

    private static async Task<string?> AroundItAsync(string directory)
    {
        for (var above = Path.GetDirectoryName(directory); above is not null; above = Path.GetDirectoryName(above))
        {
            if (await IsOneAsync(above).ConfigureAwait(false))
            {
                return above;
            }
        }

        return null;
    }

    private static async Task<IReadOnlyList<string>> WithTheIndexAsync(SessionPath location, SessionIndex index, List<string> onTheDisk)
    {
        IReadOnlyList<SessionPath> known;

        try
        {
            known = await index.PresentUnderAsync(CanonicalPath.PrefixOf(location.FullPath)).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // The disk has answered, and an index that cannot be listed must not stop the call.
            known = [];
        }

        return
        [
            .. onTheDisk
                .Concat(known.Where(session => !string.Equals(session.Key, location.Key, StringComparison.Ordinal)).Select(static session => session.FullPath))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase),
        ];
    }

    /// <summary>Asks the record of each folder that has one and no profile. The sessions among them join the others.</summary>
    private static async Task SettleTheUnsureAsync(Seen seen)
    {
        foreach (var directory in seen.Unsure)
        {
            if (await IsRecordedAsync(directory).ConfigureAwait(false))
            {
                seen.Sessions.Add(directory);
            }
        }
    }

    /// <summary>Whether a folder is a session: by the names in it, or by its record when they leave that open.</summary>
    private static async Task<bool> IsOneAsync(string directory) =>
        IsASession(directory) || (HasARecord(directory) && await IsRecordedAsync(directory).ConfigureAwait(false));

    /// <summary>
    /// Whether the record in a folder is one of a session. One that cannot be read just now counts, and one of a later
    /// BrowserAI too, because taking a session for none deletes it. A file that is no record of BrowserAI's does not,
    /// and neither does one that a page put there.
    /// </summary>
    /// <remarks>
    /// It asks the store itself. <see cref="SessionLock.ReadRecordAsync"/> refuses a folder that also holds a file with
    /// the name of the old format before it reads anything, and a page can choose that name as well. And it only asks
    /// whether there is a row: a record with more in it than anybody reads is refused like a file that is none.
    /// </remarks>
    private static async Task<bool> IsRecordedAsync(string directory)
    {
        if (TakesDownloads(directory) && !FolderContents.OwnFolders.Any(name => Directory.Exists(Path.Combine(directory, name))))
        {
            return false;
        }

        try
        {
            return await SessionLock.ReadStoreAsync(SessionPath.For(directory), static opened => opened.HoldsAnything(), TimeSpan.Zero).ConfigureAwait(false);
        }
        catch (SqliteException refused)
        {
            return refused.Result is not Sqlite.NotADatabase || refused.IsOfAnotherVersion;
        }
        catch (ArgumentException)
        {
            // Too deep for a session's path. It can have been moved here from a shorter one.
            return true;
        }
    }

    /// <summary>
    /// Whether a folder is where the browser of a session puts what a page lets it download. A page chooses the name of
    /// such a file and all that is in it, a whole record too. It can make no folder there, so one of a session's own
    /// folders beside the record still shows a session.
    /// </summary>
    private static bool TakesDownloads(string directory) =>
        Path.GetFileName(directory) is { } name
        && (name.Equals(SessionLayout.OutputFolderName, StringComparison.OrdinalIgnoreCase) || name.Equals(SessionLayout.DownloadsFolderName, StringComparison.OrdinalIgnoreCase))
        && Path.GetDirectoryName(directory) is { } session
        && HasARecord(session);

    /// <summary>What a look at the folders under a root found.</summary>
    /// <param name="Sessions">The sessions.</param>
    /// <param name="Unsure">Folders with a record and no profile. Only the record itself says what they are.</param>
    /// <param name="Bytes">The size of the files that were looked at.</param>
    /// <param name="More">Whether it stopped before the end.</param>
    /// <param name="Unlisted">Whether Windows would not list one of them.</param>
    private sealed record Seen(List<string> Sessions, List<string> Unsure, long Bytes, bool More, bool Unlisted);

    /// <summary>
    /// Looks at the folders under a root, a level at a time. It does not go into a session it found, and
    /// not into a link, because a delete removes the link and nothing behind it.
    /// </summary>
    private static Seen Walk(string root, long most)
    {
        var sessions = new List<string>();
        var unsure = new List<string>();
        var bytes = 0L;
        var left = most;
        var unlisted = false;
        var waiting = new Queue<string>([root]);

        while (waiting.TryDequeue(out var directory))
        {
            if (directory != root && IsASession(directory))
            {
                sessions.Add(directory);
                continue;
            }

            if (directory != root && HasARecord(directory))
            {
                unsure.Add(directory);
            }

            IReadOnlyList<FileSystemInfo> entries;

            try
            {
                // One more than may still be looked at, so that "more" is seen and not guessed.
                entries = FileSystemThread.Here.Entries(directory, left < int.MaxValue ? (int)left + 1 : int.MaxValue);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // A delete cannot look into it either, and leaves it. One that went meanwhile hides nothing.
                unlisted |= failure is not DirectoryNotFoundException;
                continue;
            }

            foreach (var entry in entries)
            {
                if (left-- is 0)
                {
                    return new Seen(sessions, unsure, bytes, More: true, unlisted);
                }

                if (entry is FileInfo file)
                {
                    bytes += SizeOf(file);
                }
                else if (!entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    waiting.Enqueue(entry.FullName);
                }
            }
        }

        return new Seen(sessions, unsure, bytes, More: false, unlisted);
    }

    /// <summary>
    /// Whether the names in a folder show that it is a session: it holds the record, of this format or of the old
    /// one, whose sessions have logins to lose as well, and the profile that every session gets.
    /// </summary>
    /// <remarks>
    /// The name of a record alone shows nothing, because a page chooses the name of a file it lets the browser
    /// download. One called like the record, in <c>downloads</c>, would keep a session from ever being
    /// destroyed. No page can make a folder there. A session can be without its profile, when somebody copied only
    /// the files at its top, so then <see cref="IsRecordedAsync"/> reads the record.
    /// </remarks>
    private static bool IsASession(string directory) =>
        (HasARecord(directory) || File.Exists(Path.Combine(directory, SessionLayout.LegacyRecordFileName)))
        && Directory.Exists(Path.Combine(directory, SessionLayout.ProfileFolderName));

    private static bool HasARecord(string directory) => File.Exists(Path.Combine(directory, SessionLayout.DataFileName));

    /// <summary>A file's size, or zero for one that went after it was listed: the size is only told.</summary>
    private static long SizeOf(FileInfo file)
    {
        try
        {
            return file.Length;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
