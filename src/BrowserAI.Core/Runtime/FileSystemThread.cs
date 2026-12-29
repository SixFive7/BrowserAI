// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.IO.Enumeration;
using BrowserAI.Sessions;

namespace BrowserAI.Runtime;

/// <summary>
/// The process's one file-system thread: it runs every walk over many files, and every listing,
/// creation, deletion and rename the product makes.
/// </summary>
/// <remarks>
/// <para>
/// Neither Win32 nor .NET has an asynchronous form of these calls, so each runs here and the
/// caller awaits it. A walk over a profile of nine thousand files then holds this thread and no
/// pool worker. <c>src/BrowserAI/BannedSymbols.txt</c> bans the calls everywhere but in
/// <see cref="Here"/>.
/// </para>
/// <para>
/// One thread, so the walks of the whole process run one after another, and a long one delays the
/// next. A walk is one item handed to <see cref="RunAsync{T}(Func{T})"/>; a single change is one
/// of the asynchronous members below.
/// </para>
/// </remarks>
internal static class FileSystemThread
{
    private static readonly DedicatedThread Thread = new("BrowserAI file system");

    /// <summary>Whether the calling code runs on the file-system thread.</summary>
    public static bool IsCurrent => Thread.IsCurrent;

    /// <summary>Runs <paramref name="work"/>, written against <see cref="Here"/>, on the file-system thread.</summary>
    public static Task<T> RunAsync<T>(Func<T> work) => Thread.RunAsync(work);

    /// <summary>Runs <paramref name="work"/>, written against <see cref="Here"/>, on the file-system thread.</summary>
    public static Task RunAsync(Action work) => Thread.RunAsync(work);

    /// <summary>Deletes a file. A file that is not there is no failure.</summary>
    public static Task DeleteFileAsync(string path) => RunAsync(() => Here.DeleteFile(path));

    /// <summary>Deletes an empty directory.</summary>
    public static Task DeleteEmptyDirectoryAsync(string path) => RunAsync(() => Here.DeleteEmptyDirectory(path));

    /// <summary>Renames a file.</summary>
    public static Task MoveFileAsync(string from, string to, bool overwrite) => RunAsync(() => Here.MoveFile(from, to, overwrite));

    /// <summary>
    /// Moves a file, written in full beside the one it replaces, over that one, and tries again while
    /// something holds that file open.
    /// </summary>
    /// <remarks>
    /// Windows refuses a rename over a file that any process has open, whatever its share mode, so
    /// without the retry one reader passing through makes the write fail. A refusal of another kind
    /// is answered at once.
    /// </remarks>
    /// <param name="from">The file written beside the one it replaces.</param>
    /// <param name="to">The file it replaces.</param>
    /// <param name="budget">How long a holder is waited out, or <see langword="null"/> for <see cref="SessionTimes.RenameBudget"/>.</param>
    /// <exception cref="UnauthorizedAccessException">The destination was still held when the budget ran out.</exception>
    /// <exception cref="IOException">The move failed for another reason, or a sharing violation outlasted the budget.</exception>
    public static Task ReplaceFileAsync(string from, string to, TimeSpan? budget = null) =>
        WaitOutABusyDestinationAsync(() => MoveFileAsync(from, to, overwrite: true), budget);

    /// <summary>
    /// Makes a move, and makes it again after each refusal that a held file gives, until it goes
    /// through or the budget runs out: <see cref="SessionTimes.RenameBudget"/> when
    /// <paramref name="budget"/> is <see langword="null"/>.
    /// </summary>
    internal static async Task WaitOutABusyDestinationAsync(Func<Task> move, TimeSpan? budget = null)
    {
        ArgumentNullException.ThrowIfNull(move);

        var patience = budget ?? SessionTimes.RenameBudget;
        var clock = Stopwatch.StartNew();
        var delay = SessionTimes.RenameRetryFirstDelayMilliseconds;

        while (true)
        {
            try
            {
                await move().ConfigureAwait(false);
                return;
            }
            catch (UnauthorizedAccessException) when (clock.Elapsed < patience)
            {
            }
            catch (IOException failure) when (failure.IsSharingViolation && clock.Elapsed < patience)
            {
            }

            await Task.Delay(delay).ConfigureAwait(false);
            delay = Math.Min(delay * 2, SessionTimes.RenameRetryLongestDelayMilliseconds);
        }
    }

    /// <summary>Renames a directory.</summary>
    public static Task MoveDirectoryAsync(string from, string to) => RunAsync(() => Here.MoveDirectory(from, to));

    /// <summary>Creates a directory and every missing parent.</summary>
    public static Task<DirectoryInfo> CreateDirectoryAsync(string path) => RunAsync(() => Here.CreateDirectory(path));

    /// <summary>
    /// Creates a directory that only this user, Windows and the administrators can open
    /// (<see cref="FolderRights.OfThisUserAlone"/>). One that is there keeps the rights it has.
    /// </summary>
    public static Task CreatePrivateDirectoryAsync(string path) => RunAsync(() => Here.CreatePrivateDirectory(path));

    /// <summary>
    /// The calls that may only run on the file-system thread. Each refuses a caller on any other
    /// thread, and each listing is read to its end before it returns, so that no enumeration carries
    /// its I/O off this thread. A listing of every depth has to skip links, or it is refused: two links
    /// that lead up have no end, and this thread would list them until the process ends.
    /// </summary>
    internal static class Here
    {
        /// <summary>Deletes a file. A file that is not there is no failure.</summary>
        public static void DeleteFile(string path)
        {
            Require();
#pragma warning disable RS0030 // The file-system thread is the one place the product deletes a file.
            File.Delete(path);
#pragma warning restore RS0030
        }

        /// <summary>Deletes an empty directory.</summary>
        public static void DeleteEmptyDirectory(string path)
        {
            Require();
#pragma warning disable RS0030 // The file-system thread is the one place the product deletes a directory.
            Directory.Delete(path);
#pragma warning restore RS0030
        }

        /// <summary>Renames a file.</summary>
        public static void MoveFile(string from, string to, bool overwrite)
        {
            Require();
#pragma warning disable RS0030 // The file-system thread is the one place the product renames a file.
            File.Move(from, to, overwrite);
#pragma warning restore RS0030
        }

        /// <summary>Renames a directory.</summary>
        public static void MoveDirectory(string from, string to)
        {
            Require();
#pragma warning disable RS0030 // The file-system thread is the one place the product renames a directory.
            Directory.Move(from, to);
#pragma warning restore RS0030
        }

        /// <summary>Creates a directory and every missing parent.</summary>
        public static DirectoryInfo CreateDirectory(string path)
        {
            Require();
#pragma warning disable RS0030 // The file-system thread is the one place the product creates a directory.
            return Directory.CreateDirectory(path);
#pragma warning restore RS0030
        }

        /// <summary>
        /// Creates a directory with the rights of <see cref="FolderRights.OfThisUserAlone"/>, and every missing
        /// parent with the rights of its own parent. One that is there keeps the rights it has.
        /// </summary>
        /// <remarks>It has these rights from the moment it exists, so nobody can open it in between.</remarks>
        public static void CreatePrivateDirectory(string path)
        {
            Require();

            var directory = new DirectoryInfo(path);

            if (directory.Parent is { } parent)
            {
                _ = CreateDirectory(parent.FullName);
            }

#pragma warning disable RS0030 // The file-system thread is the one place the product creates a directory.
            directory.Create(FolderRights.OfThisUserAlone());
#pragma warning restore RS0030
        }

        /// <summary>The files directly in a directory, by full path.</summary>
        public static IReadOnlyList<string> Files(string directory)
        {
            Require();
#pragma warning disable RS0030 // The file-system thread is the one place the product lists a directory.
            return [.. Directory.EnumerateFiles(directory)];
#pragma warning restore RS0030
        }

        /// <summary>The files directly in a directory that match a pattern, by full path.</summary>
        public static IReadOnlyList<string> Files(string directory, string pattern)
        {
            Require();
#pragma warning disable RS0030 // The file-system thread is the one place the product lists a directory.
            return [.. Directory.EnumerateFiles(directory, pattern)];
#pragma warning restore RS0030
        }

        /// <summary>The files under a directory that match a pattern, by full path. <paramref name="options"/> says how deep, and what to skip.</summary>
        public static IReadOnlyList<string> Files(string directory, string pattern, EnumerationOptions options)
        {
            Require();
            RequireAnEnd(options);
#pragma warning disable RS0030 // The file-system thread is the one place the product lists a directory.
            return [.. Directory.EnumerateFiles(directory, pattern, options)];
#pragma warning restore RS0030
        }

        /// <summary>The first file under a directory that matches a pattern, or <see langword="null"/>. The listing stops there.</summary>
        public static string? FirstFile(string directory, string pattern, EnumerationOptions options)
        {
            Require();
            RequireAnEnd(options);
#pragma warning disable RS0030 // The file-system thread is the one place the product lists a directory.
            return Directory.EnumerateFiles(directory, pattern, options).FirstOrDefault();
#pragma warning restore RS0030
        }

        /// <summary>The directories directly in a directory, by full path.</summary>
        public static IReadOnlyList<string> Directories(string directory)
        {
            Require();
#pragma warning disable RS0030 // The file-system thread is the one place the product lists a directory.
            return [.. Directory.EnumerateDirectories(directory)];
#pragma warning restore RS0030
        }

        /// <summary>
        /// The files under a directory that match a pattern, each with the size and times its directory
        /// entry carries, so reading them asks the disk nothing more.
        /// </summary>
        public static IReadOnlyList<FileInfo> FilesWithSizes(string directory, string pattern, EnumerationOptions options)
        {
            Require();
            RequireAnEnd(options);
#pragma warning disable RS0030 // The file-system thread is the one place the product lists a directory.
            return [.. new DirectoryInfo(directory).EnumerateFiles(pattern, options)];
#pragma warning restore RS0030
        }

        /// <summary>
        /// Every file in and under a directory, with what its directory entry carries, and whether that is all of
        /// them. A folder below it that Windows will not list is passed over, so that it does not cost the caller
        /// all the others. No reparse point is followed.
        /// </summary>
        /// <exception cref="UnauthorizedAccessException">The directory itself may not be listed.</exception>
        /// <exception cref="IOException">The directory itself could not be listed.</exception>
        public static (IReadOnlyList<FileInfo> Files, bool AreAll) EveryFileWithSizes(string directory)
        {
            Require();

            using var walk = new EveryFile(directory);

            return (walk.ToTheEnd(), !walk.PassedSomethingOver);
        }

        /// <summary>The files directly in a directory that match a pattern, each with what its directory entry carries.</summary>
        public static IReadOnlyList<FileInfo> FilesWithSizes(string directory, string pattern)
        {
            Require();
#pragma warning disable RS0030 // The file-system thread is the one place the product lists a directory.
            return [.. new DirectoryInfo(directory).EnumerateFiles(pattern)];
#pragma warning restore RS0030
        }

        /// <summary>
        /// The first files and directories directly in a directory, hidden ones too, at most
        /// <paramref name="most"/>, so a folder of a million files costs no more than that.
        /// </summary>
        public static IReadOnlyList<FileSystemInfo> Entries(string directory, int most)
        {
            Require();
#pragma warning disable RS0030 // The file-system thread is the one place the product lists a directory.
            return [.. new DirectoryInfo(directory).EnumerateFileSystemInfos().Take(most)];
#pragma warning restore RS0030
        }

        private static void RequireAnEnd(EnumerationOptions options)
        {
            if (options is { RecurseSubdirectories: true, MaxRecursionDepth: int.MaxValue } && !options.AttributesToSkip.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new InvalidOperationException(
                    "A listing of every depth follows links, and two that lead up have no end. "
                    + $"Skip {nameof(FileAttributes)}.{nameof(FileAttributes.ReparsePoint)}, or say how deep it goes.");
            }
        }

        private static void Require()
        {
            if (!IsCurrent)
            {
                throw new InvalidOperationException(
                    "A listing, creation, deletion or rename was called off the file-system thread, the one thread the product makes these calls on. "
                    + "Hand it to FileSystemThread.RunAsync.");
            }
        }
    }

    /// <summary>
    /// The files in and under a directory. A folder that Windows will not list is passed over and remembered. .NET's own
    /// listing either passes over it without a word or ends there.
    /// </summary>
    private sealed class EveryFile(string directory) : FileSystemEnumerator<FileInfo>(
        directory,
        new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint })
    {
        /// <summary>Whether the directory itself is open. The base opens it while this is made, and its refusal goes to the caller.</summary>
        private bool _isOpen;

        public bool PassedSomethingOver { get; private set; }

        public List<FileInfo> ToTheEnd()
        {
            var files = new List<FileInfo>();

            _isOpen = true;

            while (MoveNext())
            {
                files.Add(Current);
            }

            return files;
        }

        protected override bool ShouldIncludeEntry(ref FileSystemEntry entry) => !entry.IsDirectory;

        protected override FileInfo TransformEntry(ref FileSystemEntry entry) => (FileInfo)entry.ToFileSystemInfo();

        protected override bool ContinueOnError(int error) => _isOpen && (PassedSomethingOver = true);
    }
}
