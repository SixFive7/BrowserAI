// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using BrowserAI.Interop;
using BrowserAI.Registration;
using BrowserAI.Runtime;
using BrowserAI.Sessions;

namespace BrowserAI.Updates;

/// <summary>A program that keeps the program folder from being replaced.</summary>
/// <param name="Program">Its file name, such as <c>cmd.exe</c>.</param>
/// <param name="Held">The file or folder it has open, by full path.</param>
internal sealed record ProgramInTheWay(string Program, string Held);

/// <summary>What one look over the program folder found.</summary>
/// <param name="Program">The first program found in the way, or <see langword="null"/>.</param>
/// <param name="Session">The folder of a session inside the program folder, or <see langword="null"/>.</param>
/// <param name="Finished">Whether the whole folder was looked at. One that was not says nothing about the rest.</param>
internal sealed record InstallFolderReading(ProgramInTheWay? Program, string? Session, bool Finished)
{
    /// <summary>A whole look that found nothing.</summary>
    public static InstallFolderReading Clear { get; } = new(null, null, Finished: true);

    /// <summary>A look that did not get to its end and found nothing until then.</summary>
    public static InstallFolderReading Unfinished { get; } = new(null, null, Finished: false);
}

/// <summary>Looks whether something would keep an update from being installed, or would be lost with it.</summary>
/// <remarks>
/// Two looks, because they weigh differently. A program that was not seen makes the installer fail, and the update is
/// tried again. A session that was not seen is deleted, because nothing holds a closed one.
/// </remarks>
internal interface IInstallFolderLook
{
    /// <summary>Looks once for a session, which an install would delete. It opens no file, so it is quick.</summary>
    Task<InstallFolderReading> LookForASessionAsync(CancellationToken cancellationToken);

    /// <summary>Looks once for a program that has something open.</summary>
    Task<InstallFolderReading> LookForAProgramAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The look over <c>current\</c>, the folder the installer renames away and replaces. It ends
/// nothing, and it comes before any relay or browser is closed for an install that cannot succeed.
/// </summary>
/// <remarks>
/// <para>
/// BrowserAI's own processes do not count, because an install ends them: every program under the
/// install root, or under the data root, where its browsers are.
/// </para>
/// <para>
/// Windows does not let BrowserAI open a process of a service, such as a virus scanner, so where that
/// one runs from stays unknown. It counts when it still has the path open at a second question, because a
/// scanner looks at most files for a moment only, and it is named by its file name.
/// </para>
/// <para>
/// Asking Windows who has a path open takes about 0.25 s, so each entry is first opened with no
/// sharing, and the question is asked only where that is refused. A program's own file is asked
/// about straight away: opened that way it cannot be started in that instant, and a chat may be
/// starting BrowserAI. More in <c>internals/facts/windows.md</c>.
/// </para>
/// </remarks>
/// <param name="installRoot">The folder that holds <c>current\</c>, or <see langword="null"/> when this BrowserAI is not installed.</param>
/// <param name="dataRoot">The folder BrowserAI keeps its data and its browsers in.</param>
internal sealed class InstallFolderLook(string? installRoot, string dataRoot) : IInstallFolderLook
{
    /// <summary>The process that Windows itself runs in, which has files open for others.</summary>
    private const int SystemProcess = 4;

    /// <summary>The files that show a session. Each of them counts by itself.</summary>
    /// <remarks>
    /// A session can be without its lock, when somebody copied only its record, and one of the old format has a
    /// record of another name. The names are enough, because a folder that is no session only keeps the update waiting.
    /// No file of an install has one of them: it would keep every update away.
    /// </remarks>
    private static readonly string[] FilesOfASession = [SessionLayout.LockFileName, SessionLayout.DataFileName, SessionLayout.LegacyRecordFileName];

    /// <inheritdoc />
    public Task<InstallFolderReading> LookForASessionAsync(CancellationToken cancellationToken) =>
        installRoot is null
            ? Task.FromResult(InstallFolderReading.Clear)
            : FileSystemThread.RunAsync(() => LookForASession(Path.Combine(installRoot, RegistrationTarget.CurrentDirectoryName), cancellationToken));

    /// <inheritdoc />
    public Task<InstallFolderReading> LookForAProgramAsync(CancellationToken cancellationToken) =>
        installRoot is null
            ? Task.FromResult(InstallFolderReading.Clear)
            : FileSystemThread.RunAsync(() => LookForAProgram(Path.Combine(installRoot, RegistrationTarget.CurrentDirectoryName), [installRoot, dataRoot], cancellationToken));

    private static InstallFolderReading LookForASession(string top, CancellationToken cancellationToken) =>
        SessionsUnder(top, cancellationToken) switch
        {
            { Sessions: [var first, ..] } => new InstallFolderReading(Program: null, first, Finished: false),
            { Unread: [] } => InstallFolderReading.Clear,
            _ => InstallFolderReading.Unfinished,
        };

    /// <summary>
    /// The folders of the sessions under a folder, and the folders that could not be looked at. It does not look inside a
    /// session's own folder. Only on the file system's thread.
    /// </summary>
    internal static (IReadOnlyList<string> Sessions, IReadOnlyList<(string Folder, Exception Why)> Unread) SessionsUnder(string top, CancellationToken cancellationToken)
    {
        var folders = new Stack<string>([top]);
        var sessions = new List<string>();
        var unread = new List<(string Folder, Exception Why)>();

        while (folders.TryPop(out var folder))
        {
            cancellationToken.ThrowIfCancellationRequested();

            IReadOnlyList<FileSystemInfo> entries;

            try
            {
                entries = FileSystemThread.Here.Entries(folder, int.MaxValue);
            }
            catch (DirectoryNotFoundException)
            {
                // Gone since it was listed, or BrowserAI has no program folder at all.
                continue;
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // A session can be in it. A folder that is refused now can be open again when the update is installed.
                unread.Add((folder, failure));
                continue;
            }

            if (entries.Any(static entry => entry is FileInfo && FilesOfASession.Contains(entry.Name, StringComparer.OrdinalIgnoreCase)))
            {
                sessions.Add(folder);
                continue;
            }

            foreach (var entry in entries.Where(static entry => entry is DirectoryInfo && !entry.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            {
                folders.Push(entry.FullName);
            }
        }

        return (sessions, unread);
    }

    /// <summary>Whether a folder is a session's own. No when Windows refuses to answer.</summary>
    internal static bool IsASession(string folder) => FilesOfASession.Any(name => File.Exists(Path.Combine(folder, name)));

    private static InstallFolderReading LookForAProgram(string top, string[] ownRoots, CancellationToken cancellationToken)
    {
        string[] own = [.. ownRoots
            .SelectMany(static root => ImageSpellings.OfDirectory(root).Matched)
            .Select(static spelling => Path.TrimEndingDirectorySeparator(spelling) + Path.DirectorySeparatorChar)];

        // The folder itself is renamed and not deleted, so whoever shares its deletion, as an Explorer
        // window does, is not in the way. Whoever has something inside it open is.
        if (FileUsers.IsHeldInPlace(top) && OtherProgramWith(top, own) is { } atTheTop)
        {
            return new InstallFolderReading(atTheTop, Session: null, Finished: false);
        }

        var folders = new Stack<string>([top]);
        var finished = true;

        while (folders.TryPop(out var folder))
        {
            IReadOnlyList<FileSystemInfo> entries;

            try
            {
                entries = FileSystemThread.Here.Entries(folder, int.MaxValue);
            }
            catch (DirectoryNotFoundException)
            {
                // Gone since it was listed, or BrowserAI has no program folder at all.
                continue;
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                finished = false;
                continue;
            }

            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    continue;
                }

                var isProgram = entry is FileInfo && string.Equals(entry.Extension, ".exe", StringComparison.OrdinalIgnoreCase);

                if ((isProgram || FileUsers.IsOpenElsewhere(entry.FullName)) && OtherProgramWith(entry.FullName, own) is { } found)
                {
                    return new InstallFolderReading(found, Session: null, Finished: false);
                }

                if (entry is DirectoryInfo)
                {
                    folders.Push(entry.FullName);
                }
            }
        }

        return finished ? InstallFolderReading.Clear : InstallFolderReading.Unfinished;
    }

    /// <summary>
    /// The program that has a path open and is not BrowserAI's own. One that Windows does not let this
    /// process open comes after every other one, and counts when a second question names it too.
    /// </summary>
    /// <param name="path">The file or the folder.</param>
    /// <param name="own">The folders of BrowserAI's own programs, each with a separator at the end.</param>
    /// <param name="usersOf">Who has a path open, for the test of the second question; by default <see cref="FileUsers.Of"/>.</param>
    internal static ProgramInTheWay? OtherProgramWith(string path, string[] own, Func<string, IReadOnlyList<int>>? usersOf = null)
    {
        usersOf ??= FileUsers.Of;

        var users = usersOf(path);
        var asked = DateTime.UtcNow.ToFileTimeUtc();
        var unopened = new List<int>();

        foreach (var user in users)
        {
            if (BrowserProcesses.ImageOf(user, asked) is { } image)
            {
                if (!Array.Exists(own, root => image.StartsWith(root, StringComparison.OrdinalIgnoreCase)))
                {
                    return new ProgramInTheWay(Path.GetFileName(image), path);
                }
            }
            else if (user is not SystemProcess && !RunsTheFile(user, path))
            {
                unopened.Add(user);
            }
        }

        return unopened.Count > 0 && unopened.Intersect(usersOf(path)).Select(NameOf).FirstOrDefault(static name => name is not null) is { } still
            ? new ProgramInTheWay(still, path)
            : null;
    }

    /// <summary>
    /// Whether a process runs this very file, which does not keep the folder from being renamed. Another account can
    /// run it, and Windows does not let this process open that one.
    /// </summary>
    private static bool RunsTheFile(int processId, string path) =>
        BrowserProcesses.KernelPathOf(processId) is { } program
        && program.EndsWith(path[2..], StringComparison.OrdinalIgnoreCase); // The kernel names a device for the drive letter.

    /// <summary>
    /// The file name of a program, which Windows also gives of a process it does not let this one open,
    /// or <see langword="null"/> when the process has ended. For a person to read only.
    /// </summary>
    private static string? NameOf(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);

            return process.ProcessName + ".exe";
        }
        catch (Exception ended) when (ended is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}
