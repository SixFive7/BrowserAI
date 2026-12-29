// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Runtime;

/// <summary>What the files under a folder weigh together, for a number that is told or compared and never enforced.</summary>
/// <remarks>
/// A folder that is not there weighs nothing. A weight that could not be taken is <see langword="null"/>
/// and no number, because each caller has an answer of its own for it. Both run on the file-system
/// thread (<see cref="FileSystemThread.Here"/>).
/// </remarks>
internal static class FolderWeight
{
    /// <summary>
    /// Every file that can be read, hidden ones too, and nothing behind a link, which could lead into
    /// another tree or in a circle. For a folder that another process writes in meanwhile, or that a
    /// person can have put anything in.
    /// </summary>
    public static long? OfWhatCanBeReadHere(string directory) => Weigh(directory, ignoreInaccessible: true, FileAttributes.ReparsePoint);

    /// <summary>Every file, also behind a link, and <see langword="null"/> when a part of it cannot be read.</summary>
    public static long? OfAllHere(string directory) => Weigh(directory, ignoreInaccessible: false, FileAttributes.None);

    private static long? Weigh(string directory, bool ignoreInaccessible, FileAttributes skip)
    {
        try
        {
            return Directory.Exists(directory)
                ? FileSystemThread.Here.FilesWithSizes(directory, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = ignoreInaccessible,
                    AttributesToSkip = skip,
                }).Sum(static file => file.Length)
                : 0;
        }
#pragma warning disable CA1031 // A weight that cannot be taken must not fail the install, the delete or the refusal it is told with.
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }
}
