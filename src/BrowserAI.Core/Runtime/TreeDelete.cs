// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Sessions;

namespace BrowserAI.Runtime;

/// <summary>
/// The one recursive delete in this product: it goes on past what it cannot remove and names
/// every node that is left.
/// </summary>
/// <remarks>
/// <para>
/// <c>Directory.Delete(path, recursive: true)</c> on .NET 10 removes as much, but names only one
/// node that would not go. The answer of <c>browserai_destroy</c> is the full list, and a
/// directory that just held a browser often has files still in use.
/// </para>
/// <para>
/// A junction, a directory symlink or a mount point is removed as a link and never entered.
/// <c>Directory.EnumerateDirectories</c> returns it as an ordinary directory, and browser
/// profiles hold them, for example a <c>downloads</c> junction to the real Downloads folder:
/// entering one deletes files outside the tree.
/// </para>
/// <para>
/// A session stays with its whole folder wherever the walk meets one, and is named like everything else that stays.
/// BrowserAI empties folders of its own, a person can move a session into any of them, and a look before the walk
/// misses one that comes after it. Two callers can delete a session, and they say so by the name of the call:
/// <c>browserai_destroy</c> through <see cref="RemoveAroundHere"/>, which asks it about each folder, and an uninstall
/// through <see cref="RemoveWithSessionsAsync"/>. <c>HouseRuleTests.OnlyADestroyAndAnUninstallMayDeleteASession</c>
/// holds that there is no third.
/// </para>
/// </remarks>
internal static class TreeDelete
{
    /// <summary>
    /// Deletes a directory and everything under it but a session, as one item on the file-system thread.
    /// A path that does not exist is no failure.
    /// </summary>
    /// <param name="directory">The directory to remove.</param>
    /// <param name="failures">
    /// Every node that could not be deleted, one indented line each. Appended to, never cleared, and
    /// complete once the returned task is.
    /// </param>
    /// <returns>The walk.</returns>
    public static Task RemoveAsync(string directory, List<string> failures)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(failures);

        return FileSystemThread.RunAsync(() => RemoveHere(directory, failures));
    }

    /// <summary>
    /// The same, and every session under the directory goes too. For an uninstall alone, whose question says that they do.
    /// </summary>
    /// <param name="directory">The directory to remove.</param>
    /// <param name="failures">As for <see cref="RemoveAsync"/>.</param>
    /// <returns>The walk.</returns>
    public static Task RemoveWithSessionsAsync(string directory, List<string> failures)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(failures);

        return FileSystemThread.RunAsync(() => Walk(directory, failures, OnTheFileSystemThread.Instance));
    }

    /// <summary>
    /// What <see cref="RemoveAsync"/> does, inside an item already running on the file-system thread, for a walk
    /// that deletes a tree as one step of a larger one.
    /// </summary>
    /// <param name="directory">The directory to remove.</param>
    /// <param name="failures">As for <see cref="RemoveAsync"/>. A session that stays is one line, and the folders above it are none.</param>
    /// <param name="calls">The calls, or <see langword="null"/> for the file-system thread's. A test hands others.</param>
    /// <exception cref="InvalidOperationException">The caller is not on the file-system thread.</exception>
    internal static void RemoveHere(string directory, List<string> failures, ITreeCalls? calls = null)
    {
        ArgumentNullException.ThrowIfNull(failures);

        _ = Walk(directory, failures, calls ?? OnTheFileSystemThread.Instance, (folder, files) =>
        {
            var why = files is null ? "its files could not be listed, so it can be a BrowserAI session and stays"
                : files.Any(static file => SessionLayout.IsAtASessionsRoot(Path.GetFileName(file))) ? "it is a BrowserAI session, so it stays"
                : null;

            if (why is not null)
            {
                failures.Add($"  {folder}\\: {why}.");
            }

            return why is not null;
        });
    }

    /// <summary>
    /// Deletes a directory and everything under it but what is to be kept: what is under it first, and the files
    /// directly in it last, only when no directory was kept.
    /// </summary>
    /// <remarks>
    /// The caller is asked at the moment the walk comes to a directory, so that one which came there after the
    /// caller looked is kept too. Inside an item already running on the file-system thread, as <see cref="RemoveHere"/>.
    /// </remarks>
    /// <param name="directory">The directory to remove. The caller is asked about this one last, when no directory in it was kept.</param>
    /// <param name="failures">As for <see cref="RemoveAsync"/>. A directory that something kept lies in is not among them.</param>
    /// <param name="keep">
    /// Whether a directory stays, with all that is in it. It is not asked about a link, which is removed as one. Of
    /// the files it is asked about those directly in it, each when its turn comes.
    /// </param>
    /// <returns>Whether a directory was kept.</returns>
    /// <exception cref="InvalidOperationException">The caller is not on the file-system thread.</exception>
    internal static bool RemoveAroundHere(string directory, List<string> failures, Func<string, bool> keep)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(failures);
        ArgumentNullException.ThrowIfNull(keep);

        var calls = OnTheFileSystemThread.Instance;

        if (IsReparsePoint(directory))
        {
            RemoveOneDirectory(directory, failures, calls);
            return false;
        }

        var kept = false;

        foreach (var child in SafeEnumerate(() => calls.Directories(directory)) ?? [])
        {
            kept |= Walk(child, failures, calls, (folder, _) => keep(folder));
        }

        if (kept)
        {
            return true;
        }

        foreach (var file in SafeEnumerate(() => calls.Files(directory)) ?? [])
        {
            if (!keep(file))
            {
                RemoveOneFile(file, failures, calls);
            }
        }

        if (keep(directory))
        {
            return true;
        }

        RemoveOneDirectory(directory, failures, calls);
        return false;
    }

    /// <summary>
    /// Deletes a directory that a file in it marks as complete: that file first, and nothing else when it
    /// will not go.
    /// </summary>
    /// <remarks>
    /// A walk that leaves the marker and takes the rest leaves a directory that every later check calls
    /// complete. Inside an item already running on the file-system thread, as <see cref="RemoveHere"/>.
    /// </remarks>
    /// <param name="directory">The directory to remove.</param>
    /// <param name="marker">The name of the file that marks it. One that is not there is no failure.</param>
    /// <param name="failures">As for <see cref="RemoveAsync"/>. The marker alone when that would not go.</param>
    /// <returns><see langword="false"/> when the marker would not go, and the directory is as it was.</returns>
    /// <exception cref="InvalidOperationException">The caller is not on the file-system thread.</exception>
    internal static bool RemoveMarkedHere(string directory, string marker, List<string> failures)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(marker);
        ArgumentNullException.ThrowIfNull(failures);

        var calls = OnTheFileSystemThread.Instance;
        var file = Path.Combine(directory, marker);

        // A link goes in one step, and a marker under it lies in a directory that is not this tree's.
        if (!IsReparsePoint(directory) && File.Exists(file))
        {
            var before = failures.Count;

            RemoveOneFile(file, failures, calls);

            if (failures.Count != before)
            {
                return false;
            }
        }

        RemoveHere(directory, failures);
        return true;
    }

    /// <summary>
    /// The walk itself, on the calling thread, through the calls it is handed. A test hands it calls that need no
    /// file-system thread, and clears its own sessions away with it.
    /// </summary>
    /// <param name="directory">The directory to remove.</param>
    /// <param name="failures">As for <see cref="RemoveAsync"/>.</param>
    /// <param name="calls">The calls.</param>
    /// <param name="keep">
    /// Whether a directory stays, with all that is in it. It is given the files directly in the directory, which are
    /// the ones that go when it answers no, or <see langword="null"/> when they could not be listed.
    /// </param>
    /// <returns>Whether something was kept, which only <paramref name="keep"/> can ask for.</returns>
    internal static bool Walk(string directory, List<string> failures, ITreeCalls calls, Func<string, IReadOnlyList<string>?, bool>? keep = null)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(failures);
        ArgumentNullException.ThrowIfNull(calls);

        if (IsReparsePoint(directory))
        {
            // Entering a link would delete files that are not under the tree this call was given.
            RemoveOneDirectory(directory, failures, calls);
            return false;
        }

        var files = SafeEnumerate(() => calls.Files(directory));

        if (keep is not null && keep(directory, files))
        {
            return true;
        }

        foreach (var file in files ?? [])
        {
            RemoveOneFile(file, failures, calls);
        }

        var kept = false;

        foreach (var child in SafeEnumerate(() => calls.Directories(directory)) ?? [])
        {
            kept |= Walk(child, failures, calls, keep);
        }

        // Last, because a directory cannot be removed while it still holds entries.
        if (!kept)
        {
            RemoveOneDirectory(directory, failures, calls);
        }

        return kept;
    }

    /// <summary>
    /// Whether a directory is a junction, a directory symlink or a mount point, and so has to be
    /// unlinked and not walked.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An attribute that cannot be read answers <see langword="true"/>. Taking an ordinary directory
    /// for a link costs one deletion that fails and is reported; the other way round costs somebody
    /// else's files.
    /// </para>
    /// <para>
    /// Unlinking a mount point leaves its name in the mount manager's database, because
    /// <c>DeleteVolumeMountPoint</c> is not called. That is a stale registry value, no data.
    /// </para>
    /// </remarks>
    private static bool IsReparsePoint(string directory)
    {
        try
        {
            return File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException)
        {
            // Already gone. Not a link, and the delete below will find the same.
            return false;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return true;
        }
    }

    /// <summary>
    /// Clears the read-only attribute and deletes again. Answers with the failure to report, or
    /// <see langword="null"/> when the node is gone.
    /// </summary>
    /// <remarks>
    /// Windows refuses to delete a read-only file with <c>ERROR_ACCESS_DENIED</c>, the code a held
    /// handle gives too, and git writes every loose object read-only. Only after a refused delete, so
    /// a file that is really in use is still reported.
    /// </remarks>
    private static Exception? RetryWithoutTheReadOnlyAttribute(string path, Exception first, ITreeCalls calls)
    {
        try
        {
            var attributes = File.GetAttributes(path);

            if (!attributes.HasFlag(FileAttributes.ReadOnly))
            {
                // Nothing to clear: somebody holds the file.
                return first;
            }

            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return first;
        }

        try
        {
            if (Directory.Exists(path))
            {
                calls.DeleteEmptyDirectory(path);
            }
            else
            {
                calls.DeleteFile(path);
            }

            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return failure;
        }
    }

    /// <summary>Deletes one file, recording it if it will not go.</summary>
    private static void RemoveOneFile(string file, List<string> failures, ITreeCalls calls)
    {
        try
        {
            calls.DeleteFile(file);
        }
        catch (DirectoryNotFoundException)
        {
            // Its folder went after the listing, and the file with it.
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            var second = RetryWithoutTheReadOnlyAttribute(file, failure, calls);

            if (second is not null)
            {
                failures.Add($"  {file}: {second.Message}");
            }
        }
    }

    /// <summary>Removes one directory, recording it if it will not go.</summary>
    private static void RemoveOneDirectory(string directory, List<string> failures, ITreeCalls calls)
    {
        try
        {
            calls.DeleteEmptyDirectory(directory);
        }
        catch (DirectoryNotFoundException)
        {
            // Already gone is what the caller asked for. Reporting it would make an ordinary reinstall look partial.
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            var second = RetryWithoutTheReadOnlyAttribute(directory, failure, calls);

            if (second is not null)
            {
                failures.Add($"  {directory}\\: {second.Message}");
            }
        }
    }

    /// <summary>
    /// One level's entries, none for a folder that is gone, or <see langword="null"/> when the level cannot be
    /// read. A list and not a lazy enumeration, because the walk deletes what it enumerates.
    /// </summary>
    private static IReadOnlyList<string>? SafeEnumerate(Func<IReadOnlyList<string>> enumerate)
    {
        try
        {
            return [.. enumerate()];
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The product's calls: the file-system thread's, which refuse any other thread.</summary>
    private sealed class OnTheFileSystemThread : ITreeCalls
    {
        public static readonly OnTheFileSystemThread Instance = new();

        public IReadOnlyList<string> Files(string directory) => FileSystemThread.Here.Files(directory);

        public IReadOnlyList<string> Directories(string directory) => FileSystemThread.Here.Directories(directory);

        public void DeleteFile(string path) => FileSystemThread.Here.DeleteFile(path);

        public void DeleteEmptyDirectory(string path) => FileSystemThread.Here.DeleteEmptyDirectory(path);
    }
}

/// <summary>The four calls <see cref="TreeDelete"/>'s walk makes. The tests hand it their own, for the scratch they remove.</summary>
internal interface ITreeCalls
{
    /// <summary>The files directly in a directory, by full path, read to the end.</summary>
    IReadOnlyList<string> Files(string directory);

    /// <summary>The directories directly in a directory, by full path, read to the end.</summary>
    IReadOnlyList<string> Directories(string directory);

    /// <summary>Deletes a file.</summary>
    void DeleteFile(string path);

    /// <summary>Deletes an empty directory.</summary>
    void DeleteEmptyDirectory(string path);
}
