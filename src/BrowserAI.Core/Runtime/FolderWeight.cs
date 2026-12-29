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
    /// Every file that can be read and that no session wrote. For whether an install gets on: a session that is used in
    /// one of BrowserAI's own folders would make an install that stands still look busy.
    /// </summary>
    /// <remarks>
    /// Of a session's folder only the files directly in it and the session's own folders are left out, because an installer
    /// can work in that same folder.
    /// </remarks>
    public static long? WithoutSessionsHere(string directory) => Weigh(directory, static files =>
    {
        var sessions = files.Where(static file => SessionLayout.IsAtASessionsRoot(file.Name)).Select(static file => file.DirectoryName!).Distinct().ToList();

        return sessions.Count is 0 ? files : files.Where(file => !sessions.Any(session => IsASessionsOwn(file.FullName, session)));
    })?.Bytes;

    private static bool IsASessionsOwn(string file, string session) =>
        file.StartsWith($@"{session}\", StringComparison.OrdinalIgnoreCase)
        && file[(session.Length + 1)..].Split('\\', 2) is var parts
        && (parts.Length is 1 || SessionLayout.OwnFolderNames.Contains(parts[0], StringComparer.OrdinalIgnoreCase));

    /// <summary>Every file, and <see langword="null"/> when a part of the folder cannot be read.</summary>
    public static long? OfAllHere(string directory) => Here(directory) is { AreAll: true } whole ? whole.Bytes : null;

    /// <summary>Every file that can be read, and whether that is all of them, for a weight that a person is told.</summary>
    public static (long Bytes, bool AreAll)? Here(string directory) => Weigh(directory, static files => files);

    private static (long Bytes, bool AreAll)? Weigh(string directory, Func<IReadOnlyList<FileInfo>, IEnumerable<FileInfo>> those)
    {
        try
        {
            if (!Directory.Exists(directory))
            {
                return (0, true);
            }

            var (files, areAll) = FileSystemThread.Here.EveryFileWithSizes(directory);

            return (those(files).Sum(static file => file.Length), areAll);
        }
#pragma warning disable CA1031 // A weight that cannot be taken must not fail the install, the delete or the refusal it is told with.
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }
}
