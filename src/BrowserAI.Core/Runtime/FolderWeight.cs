// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Sessions;

namespace BrowserAI.Runtime;

/// <summary>What the files under a folder weigh together, for a number that is told or compared and never enforced.</summary>
/// <remarks>
/// A folder that is not there weighs nothing. A hidden file counts, and what lies behind a link does
/// not, because it is no part of the folder and could lead in a circle. A weight that could not be
/// taken is <see langword="null"/> and no number, because each caller has an answer of its own for it.
/// They run on the file-system thread (<see cref="FileSystemThread.Here"/>).
/// </remarks>
internal static class FolderWeight
{
    /// <summary>
    /// Every file that can be read. For a folder that another process writes in meanwhile, or that a
    /// person can have put anything in.
    /// </summary>
    public static long? OfWhatCanBeReadHere(string directory) => Weigh(directory, ignoreInaccessible: true);

    /// <summary>
    /// Every file that can be read and that no session wrote. For whether an install gets on: a session that is used in
    /// one of BrowserAI's own folders would make an install that stands still look busy.
    /// </summary>
    /// <remarks>
    /// Of a session's folder only the files directly in it and the session's own folders are left out, because an installer
    /// can work in that same folder.
    /// </remarks>
    public static long? WithoutSessionsHere(string directory) => Weigh(directory, ignoreInaccessible: true, static files =>
    {
        var sessions = files.Where(static file => SessionLayout.IsAtASessionsRoot(file.Name)).Select(static file => file.DirectoryName!).Distinct().ToList();

        return sessions.Count is 0 ? files : files.Where(file => !sessions.Any(session => IsASessionsOwn(file.FullName, session)));
    });

    private static bool IsASessionsOwn(string file, string session) =>
        file.StartsWith($@"{session}\", StringComparison.OrdinalIgnoreCase)
        && file[(session.Length + 1)..].Split('\\', 2) is var parts
        && (parts.Length is 1 || SessionLayout.OwnFolderNames.Contains(parts[0], StringComparer.OrdinalIgnoreCase));

    /// <summary>Every file, and <see langword="null"/> when a part of the folder cannot be read.</summary>
    public static long? OfAllHere(string directory) => Weigh(directory, ignoreInaccessible: false);

    private static long? Weigh(string directory, bool ignoreInaccessible, Func<IReadOnlyList<FileInfo>, IEnumerable<FileInfo>>? those = null)
    {
        try
        {
            if (!Directory.Exists(directory))
            {
                return 0;
            }

            var files = FileSystemThread.Here.FilesWithSizes(directory, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = ignoreInaccessible,
                AttributesToSkip = FileAttributes.ReparsePoint,
            });

            return (those is null ? files : those(files)).Sum(static file => file.Length);
        }
#pragma warning disable CA1031 // A weight that cannot be taken must not fail the install, the delete or the refusal it is told with.
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }
}
