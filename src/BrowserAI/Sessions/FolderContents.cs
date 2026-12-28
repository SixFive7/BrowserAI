// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Runtime;

namespace BrowserAI.Sessions;

/// <summary>
/// What a folder already holds when <c>browserai_init</c> is asked to make it a session.
/// </summary>
/// <remarks>
/// <para>
/// <b>The maintainer's 258 a.</b> <c>browserai_init</c> takes any local folder, and
/// <c>browserai_destroy</c> deletes all of it, so a person's folder that was made a session
/// went with everything in it. An init of a folder that holds anything is held back once, and
/// this is what the hold says of it.
/// </para>
/// <para>
/// <b>What an init of BrowserAI's own left is not counted.</b> An init makes the folder and
/// three empty ones in it before it writes the session's record. One that is ended between the
/// two, or cannot take the folder's lock, leaves those, and at most the lock's file; one that
/// got further left a record, and the next init is told to resume it. So a file of the record
/// and an empty folder of the session's layout, directly in the folder, count as nothing.
/// </para>
/// </remarks>
/// <param name="Files">How many files it holds, in every folder under it.</param>
/// <param name="Folders">How many folders it holds, a link counted as one and not followed.</param>
/// <param name="More">Whether the count stopped at <see cref="CountedAtMost"/> with more to count.</param>
internal sealed record FolderContents(int Files, int Folders, bool More)
{
    /// <summary>
    /// How many files and folders are counted together before the count stops: 1,000. A row of
    /// <c>internals/kb/numbers.md</c>.
    /// </summary>
    public const int CountedAtMost = 1000;

    /// <summary>
    /// What Windows said when the folder itself is there and could not be listed, so nothing is
    /// known of what it holds; <see langword="null"/> for a folder that was counted.
    /// </summary>
    public string? CannotBeListed { get; init; }

    /// <summary>Whether there is nothing in it that is not BrowserAI's own.</summary>
    public bool IsEmpty => Files is 0 && Folders is 0 && CannotBeListed is null;

    /// <summary>Counts what a folder holds, on the file-system thread.</summary>
    /// <remarks>
    /// <para>
    /// A folder that is not there holds nothing. A link is counted and never followed, as
    /// <see cref="TreeDelete"/> takes a link away and leaves what it points at.
    /// </para>
    /// <para>
    /// ⚠️ <b>One that is there and cannot be listed says so, since 2026-12-28</b>, the
    /// maintainer's 260.13. <i>Previously "Nor, for this question, does one that cannot be
    /// listed: what cannot be listed cannot be deleted either, and the init that follows answers
    /// for a folder it cannot write to."</i> The second half was wrong for an account that may
    /// write there and not look: the init went through without a word. A folder <i>in</i> it
    /// that cannot be listed counts as one folder, whatever it is called, so the init is held
    /// back for it.
    /// </para>
    /// </remarks>
    /// <param name="location">The folder.</param>
    /// <returns>The count.</returns>
    public static Task<FolderContents> OfAsync(SessionPath location)
    {
        ArgumentNullException.ThrowIfNull(location);

        return FileSystemThread.RunAsync(() => Count(location.FullPath));
    }

    /// <summary>The count as the hold's answer says it.</summary>
    /// <returns>For example <c>12 files and 3 folders</c>, or <c>more than 1,000 files and folders</c>.</returns>
    public string Describe()
    {
        if (More)
        {
            return $"more than {CountedAtMost.ToString("N0", CultureInfo.InvariantCulture)} files and folders";
        }

        var files = $"{Files.ToString("N0", CultureInfo.InvariantCulture)} {(Files is 1 ? "file" : "files")}";
        var folders = $"{Folders.ToString("N0", CultureInfo.InvariantCulture)} {(Folders is 1 ? "folder" : "folders")}";

        return (Files, Folders) switch
        {
            (_, 0) => files,
            (0, _) => folders,
            _ => $"{files} and {folders}",
        };
    }

    private static FolderContents Count(string root)
    {
        if (WhyItCannotBeListed(root) is { } said)
        {
            return new FolderContents(Files: 0, Folders: 0, More: false) { CannotBeListed = said };
        }

        var files = 0;
        var folders = 0;
        var waiting = new Stack<string>([root]);

        while (waiting.TryPop(out var directory))
        {
            // One more than may still be counted, so "more" is seen and not guessed. The
            // session's own names are at most a handful, and only directly in the folder.
            foreach (var entry in EntriesOf(directory, CountedAtMost - files - folders + 1 + (directory == root ? OwnNamesAtMost : 0)) ?? [])
            {
                if (directory == root && IsAnInitsOwn(entry))
                {
                    continue;
                }

                if (files + folders == CountedAtMost)
                {
                    return new FolderContents(files, folders, More: true);
                }

                if (entry is not DirectoryInfo)
                {
                    files++;
                    continue;
                }

                folders++;

                if (!entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    waiting.Push(entry.FullName);
                }
            }
        }

        return new FolderContents(files, folders, More: false);
    }

    /// <summary>The folders an <c>init</c> makes before the session's record, and the one its child's start makes.</summary>
    private static readonly string[] OwnFolders =
    [
        SessionLayout.ProfileFolderName,
        SessionLayout.OutputFolderName,
        SessionLayout.DownloadsFolderName,
        SessionLayout.TemporaryFolderName,
    ];

    /// <summary>More than the record's files and those folders together, new-lock leftovers included.</summary>
    private const int OwnNamesAtMost = 32;

    private static bool IsAnInitsOwn(FileSystemInfo entry) =>
        entry is DirectoryInfo
            ? OwnFolders.Contains(entry.Name, StringComparer.OrdinalIgnoreCase)
                && !entry.Attributes.HasFlag(FileAttributes.ReparsePoint)
                && EntriesOf(entry.FullName, 1) is { Count: 0 }
            : SessionLayout.IsOwnRecordFile(entry.Name);

    /// <summary>What Windows says when a folder that is there cannot be listed, or <see langword="null"/>.</summary>
    private static string? WhyItCannotBeListed(string directory)
    {
        try
        {
            _ = FileSystemThread.Here.Entries(directory, 1);
            return null;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // A folder that is not there, and a file of that name, are the init's own to answer.
            return Directory.Exists(directory) ? failure.Message : null;
        }
    }

    /// <summary>What a folder holds, or <see langword="null"/> when it cannot be listed.</summary>
    private static IReadOnlyList<FileSystemInfo>? EntriesOf(string directory, int most)
    {
        try
        {
            return FileSystemThread.Here.Entries(directory, most);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
