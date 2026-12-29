// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Runtime;

namespace BrowserAI.Sessions;

/// <summary>
/// What a folder already holds when <c>browserai_init</c> is asked to make it a session.
/// </summary>
/// <remarks>
/// <c>browserai_destroy</c> deletes the whole folder, so an init of one that holds anything is held
/// back once and says this. What an interrupted init left behind does not count: empty folders of
/// the session's layout and files of its record.
/// </remarks>
/// <param name="Files">How many files it holds, in every folder under it.</param>
/// <param name="Folders">
/// How many folders it holds. A link counts as one and is not followed.
/// </param>
/// <param name="More">
/// Whether the count stopped at <see cref="CountedAtMost"/> with more to count.
/// </param>
internal sealed record FolderContents(int Files, int Folders, bool More)
{
    /// <summary>How many files and folders are counted together before the count stops.</summary>
    public const int CountedAtMost = 1000;

    /// <summary>
    /// What Windows said when the folder is there and cannot be listed, or <c>null</c> for a folder
    /// that was counted.
    /// </summary>
    public string? CannotBeListed { get; init; }

    /// <summary>Whether Windows did not list a folder in it, so that both numbers are lower bounds.</summary>
    public bool Partly { get; init; }

    /// <summary>Whether it holds nothing but what BrowserAI itself left.</summary>
    public bool IsEmpty => Files is 0 && Folders is 0 && CannotBeListed is null;

    /// <summary>
    /// Counts what a folder holds. A folder that is not there holds nothing; one that cannot be
    /// listed says so, because an account can be allowed to write there and not to look.
    /// </summary>
    public static Task<FolderContents> OfAsync(SessionPath location)
    {
        ArgumentNullException.ThrowIfNull(location);

        return FileSystemThread.RunAsync(() => Count(location.FullPath));
    }

    /// <summary>The count in words, for example <c>12 files and 3 folders</c>.</summary>
    public string Describe()
    {
        if (More)
        {
            return $"more than {CountedAtMost.ToString("N0", CultureInfo.InvariantCulture)} files and folders";
        }

        var files = $"{Files.ToString("N0", CultureInfo.InvariantCulture)} {(Files is 1 ? "file" : "files")}";
        var folders = $"{Folders.ToString("N0", CultureInfo.InvariantCulture)} {(Folders is 1 ? "folder" : "folders")}";

        return SessionAnswers.AtLeast(Partly) + (Files, Folders) switch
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
        var partly = false;
        var waiting = new Stack<string>([root]);

        while (waiting.TryPop(out var directory))
        {
            // One more than may still be counted, so that "more" is seen and not guessed. The
            // session's own names lie only directly in the folder.
            var entries = EntriesOf(directory, CountedAtMost - files - folders + 1 + (directory == root ? OwnNamesAtMost : 0));

            // The folder itself was looked at above, and is no folder in it.
            partly |= entries is null && directory != root;

            foreach (var entry in entries ?? [])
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

        return new FolderContents(files, folders, More: false) { Partly = partly };
    }

    /// <summary>
    /// The folders an init makes before the session's record, and the one its child's start makes.
    /// </summary>
    public static IReadOnlyList<string> OwnFolders { get; } =
    [
        SessionLayout.ProfileFolderName,
        SessionLayout.OutputFolderName,
        SessionLayout.DownloadsFolderName,
        SessionLayout.TemporaryFolderName,
    ];

    /// <summary>More than the record's files and those folders together.</summary>
    private const int OwnNamesAtMost = 32;

    private static bool IsAnInitsOwn(FileSystemInfo entry) =>
        entry is DirectoryInfo
            ? OwnFolders.Contains(entry.Name, StringComparer.OrdinalIgnoreCase)
                && !entry.Attributes.HasFlag(FileAttributes.ReparsePoint)
                && EntriesOf(entry.FullName, 1) is { Count: 0 }
            : SessionLayout.IsOwnRecordFile(entry.Name);

    /// <summary>
    /// What Windows says when a folder that is there cannot be listed, or <c>null</c>.
    /// </summary>
    private static string? WhyItCannotBeListed(string directory)
    {
        try
        {
            _ = FileSystemThread.Here.Entries(directory, 1);
            return null;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // A folder that is not there, and a file of that name, are left for the init to answer.
            return Directory.Exists(directory) ? failure.Message : null;
        }
    }

    /// <summary>What a folder holds, or <c>null</c> when it cannot be listed.</summary>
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
