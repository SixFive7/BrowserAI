// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Runtime;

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
internal sealed record NestedSessions(IReadOnlyList<string> Inside, string? Around, bool More)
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

        var around = AroundIt(location.FullPath);

        if (isEmpty)
        {
            return new NestedSessions([], around, More: false);
        }

        var (sessions, _, more) = await FileSystemThread.RunAsync(() => Walk(location.FullPath, most)).ConfigureAwait(false);

        return new NestedSessions(await WithTheIndexAsync(location, index, sessions).ConfigureAwait(false), around, more);
    }

    /// <summary>
    /// Every session inside a folder that is about to be deleted, and the size of the folder. The look
    /// has no limit of its own: the delete that follows reads the same folders, so it costs less than
    /// that.
    /// </summary>
    public static async Task<(IReadOnlyList<string> Inside, long Bytes)> InTheWayOfADestroyAsync(SessionPath location, SessionIndex index)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(index);

        var (sessions, bytes, _) = await FileSystemThread.RunAsync(() => Walk(location.FullPath, long.MaxValue)).ConfigureAwait(false);

        return (await WithTheIndexAsync(location, index, sessions).ConfigureAwait(false), bytes);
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

    private static string? AroundIt(string directory)
    {
        for (var above = Path.GetDirectoryName(directory); above is not null; above = Path.GetDirectoryName(above))
        {
            if (IsASession(above))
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

    /// <summary>
    /// Looks at the folders under a root, a level at a time. It does not go into a session it found, and
    /// not into a link, because a delete removes the link and nothing behind it.
    /// </summary>
    private static (List<string> Sessions, long Bytes, bool More) Walk(string root, long most)
    {
        var sessions = new List<string>();
        var bytes = 0L;
        var left = most;
        var waiting = new Queue<string>([root]);

        while (waiting.TryDequeue(out var directory))
        {
            if (directory != root && IsASession(directory))
            {
                sessions.Add(directory);
                continue;
            }

            IReadOnlyList<FileSystemInfo> entries;

            try
            {
                // One more than may still be looked at, so that "more" is seen and not guessed.
                entries = FileSystemThread.Here.Entries(directory, left < int.MaxValue ? (int)left + 1 : int.MaxValue);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // A delete cannot look into it either, and leaves it.
                continue;
            }

            foreach (var entry in entries)
            {
                if (left-- is 0)
                {
                    return (sessions, bytes, More: true);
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

        return (sessions, bytes, More: false);
    }

    /// <summary>
    /// Whether a folder is a session: it holds the record, of this format or of the old one, whose
    /// sessions have logins to lose as well, and the profile that every session has.
    /// </summary>
    /// <remarks>
    /// The profile is asked for because a page chooses the name of a file it lets the browser
    /// download. One called like the record, in <c>downloads</c>, would keep a session from ever being
    /// destroyed. No page can make a folder there.
    /// </remarks>
    private static bool IsASession(string directory) =>
        (File.Exists(Path.Combine(directory, SessionLayout.DataFileName))
            || File.Exists(Path.Combine(directory, SessionLayout.LegacyRecordFileName)))
        && Directory.Exists(Path.Combine(directory, SessionLayout.ProfileFolderName));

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
