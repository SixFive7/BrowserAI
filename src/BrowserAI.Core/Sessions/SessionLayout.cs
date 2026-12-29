// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Runtime;

namespace BrowserAI.Sessions;

/// <summary>
/// What a session directory contains. One directory is one session: it is the name, the handle and
/// the lock at once.
/// </summary>
/// <remarks>
/// Only the files that describe the session, <c>browserai.lock</c> and <c>browserai.data</c>, are
/// at its root. What a tool writes goes into <c>output\</c>, under the name upstream chose, and a
/// file of one run, such as the generated Playwright config, into the run's instance directory.
/// </remarks>
internal static class SessionLayout
{
    /// <summary>
    /// The guard: the file whose open handle proves who owns the directory, and nothing else. Apart
    /// from <see cref="DataFileName"/>, because a guard that is rewritten with each record would keep
    /// losing its name to a rename.
    /// </summary>
    public const string LockFileName = "browserai.lock";

    /// <summary>Everything the session has said and done.</summary>
    public const string DataFileName = "browserai.data";

    /// <summary>
    /// The files SQLite keeps beside <see cref="DataFileName"/>: its write-ahead log, the log's index,
    /// and a rollback journal, which exists only around a write the store makes before it switches to
    /// the log.
    /// </summary>
    public static IReadOnlyList<string> DataCompanionFileNames { get; } =
        [DataFileName + "-wal", DataFileName + "-shm", DataFileName + "-journal"];

    /// <summary>
    /// Whether a file at a session's root is one BrowserAI keeps for itself: the guard, a guard being
    /// written, the record, or one of the record's companions.
    /// </summary>
    /// <remarks>
    /// The <i>last file written</i> of <c>browserai_catch_up</c> leaves these out, because its own read
    /// of the record moves the index's write time.
    /// </remarks>
    public static bool IsOwnRecordFile(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);

        return string.Equals(fileName, LockFileName, StringComparison.OrdinalIgnoreCase)
            || fileName.StartsWith(NewLockFilePattern[..^1], StringComparison.OrdinalIgnoreCase)
            || string.Equals(fileName, DataFileName, StringComparison.OrdinalIgnoreCase)
            || DataCompanionFileNames.Contains(fileName, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The record of older builds, which this one does not read: a directory that holds one is refused, not taken.</summary>
    public const string LegacyRecordFileName = "browserai.json";

    /// <summary>
    /// What a guard is called while it is written, before it is renamed over <see cref="LockFileName"/>.
    /// Beside an absent guard it means that a session is being taken right now, so <c>SessionIndex</c>
    /// keeps its entry.
    /// </summary>
    public const string NewLockFilePattern = $"{LockFileName}.new-*";

    /// <summary>The guard, the record and its companions, and the record of older builds: every name begins this way.</summary>
    private const string SessionFilePattern = "browserai.*";

    /// <summary>Whether a file has a name that stands at the root of a session and nowhere else, those of older builds included.</summary>
    public static bool IsAtASessionsRoot(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);

        return fileName.StartsWith(SessionFilePattern[..^1], StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Why a directory holding the old record is not a session this build can open, or
    /// <see langword="null"/> when it holds none. The refusal does not send the caller to
    /// <c>browserai_destroy</c>, which refuses such a directory too.
    /// </summary>
    public static string? OldFormatRefusal(SessionPath location)
    {
        ArgumentNullException.ThrowIfNull(location);

        var legacy = Path.Combine(location.FullPath, LegacyRecordFileName);

        return File.Exists(legacy)
            ? $"'{location.FullPath}' holds a '{LegacyRecordFileName}', which is the record format BrowserAI used before {DataFileName} and this build does not read. "
                + $"It is not damaged and nothing was changed. There is no converter: a session in that format cannot be opened, listed, caught up on or destroyed by this build. "
                + $"Delete the directory yourself if you no longer need it, or move '{LegacyRecordFileName}' aside and call browserai_init to start a session here -- the profile beneath it is a browser profile and is not BrowserAI's to read."
            : null;
    }

    /// <summary>The browser's <c>--user-data-dir</c>.</summary>
    public const string ProfileFolderName = "profile";

    /// <summary>The child's <c>--output-dir</c>.</summary>
    public const string OutputFolderName = "output";

    /// <summary>Where the browser puts downloads.</summary>
    public const string DownloadsFolderName = "downloads";

    /// <summary>
    /// The session child's <c>TEMP</c> and <c>TMP</c>. In the session, because a browser's temporary
    /// files can hold what a page served, and <c>browserai_destroy</c> has to remove them too. Made
    /// when the session's child starts.
    /// </summary>
    public const string TemporaryFolderName = "temp";

    /// <summary>The folders at a session's root that the session and its browser write into.</summary>
    public static IReadOnlyList<string> OwnFolderNames { get; } = [ProfileFolderName, OutputFolderName, DownloadsFolderName, TemporaryFolderName];

    /// <summary>Where upstream writes a trace, under <see cref="OutputFolderName"/>.</summary>
    public const string TracesFolderName = "traces";

    /// <summary>
    /// The first of the session's own folders that is a link to another place, or
    /// <see langword="null"/>. Whatever the browser writes would land there, and upstream's file-access
    /// check lets it, because it follows the link for the folder it allows as well.
    /// </summary>
    /// <remarks>
    /// Asked by the link's target and not by the attribute alone, which a folder that a cloud drive
    /// keeps can carry too. A link that cannot be read counts as one.
    /// </remarks>
    public static string? FolderThatIsALink(SessionPath path)
    {
        ArgumentNullException.ThrowIfNull(path);

        return OwnFolderNames
            .Append(Path.Combine(OutputFolderName, TracesFolderName))
            .Select(name => Path.Combine(path.FullPath, name))
            .FirstOrDefault(isALink);

        static bool isALink(string folder)
        {
            try
            {
                return new DirectoryInfo(folder).LinkTarget is not null;
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                return true;
            }
        }
    }

    /// <summary>
    /// Creates the directory and three subfolders, or leaves those that are there. <c>output\</c> has
    /// to exist before the child starts: it is the child's working directory, and the root upstream's
    /// file-access check measures against.
    /// </summary>
    /// <remarks>
    /// <c>profile\</c> holds the logins, so it is open to this user alone. The others have the rights of the
    /// folder the session is made in: an agent may run its commands as another account, as the sandbox of
    /// Codex 0.166 does on Windows, and it has to be able to read what a session saves in <c>output\</c>.
    /// </remarks>
    public static Task CreateAsync(SessionPath path)
    {
        ArgumentNullException.ThrowIfNull(path);

        return FileSystemThread.RunAsync(() =>
        {
            _ = FileSystemThread.Here.CreateDirectory(path.FullPath);
            FileSystemThread.Here.CreatePrivateDirectory(Path.Combine(path.FullPath, ProfileFolderName));
            _ = FileSystemThread.Here.CreateDirectory(Path.Combine(path.FullPath, OutputFolderName));
            _ = FileSystemThread.Here.CreateDirectory(Path.Combine(path.FullPath, DownloadsFolderName));
        });
    }

    /// <summary>
    /// Whether a directory is a session, or has one anywhere beneath it. For a cleanup, which must never
    /// remove one. On the file-system thread.
    /// </summary>
    /// <remarks>
    /// By the names of the files at a session's root, those of older builds included. A directory that
    /// cannot be looked through counts as having one, and one that is not there has none. A link is not
    /// followed, and the delete unlinks it.
    /// </remarks>
    public static bool HoldsASessionHere(string directory)
    {
        try
        {
            return FileSystemThread.Here.FirstFile(
                directory,
                SessionFilePattern,
                new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint }) is not null;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// What a directory tree adds up to, in bytes and in files, out of one walk. A hidden file counts, and what
    /// lies behind a link does not. What cannot be read is skipped: the number is reported and never enforced.
    /// </summary>
    public static Task<(long Bytes, int Files)> SizeAndFilesAsync(string directory) =>
        FileSystemThread.RunAsync(() => SizeAndFilesHere(directory));

    /// <summary>The walk of <see cref="SizeAndFilesAsync"/>, on the file-system thread.</summary>
    internal static (long Bytes, int Files) SizeAndFilesHere(string directory)
    {
        var bytes = 0L;
        var files = 0;

        try
        {
            foreach (var file in FileSystemThread.Here.FilesWithSizes(
                directory, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                bytes += file.Length;
                files++;
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // A session that cannot be sized still answers the call it was asked, and a directory that is not
            // there is zero of both.
            return (0, 0);
        }

        return (bytes, files);
    }
}
