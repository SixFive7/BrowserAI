// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;
using BrowserAI.Registration;
using BrowserAI.Runtime;

namespace BrowserAI.Updates;

/// <summary>A program that keeps the program folder from being replaced.</summary>
/// <param name="Program">Its file name, such as <c>cmd.exe</c>.</param>
/// <param name="Held">The file or folder it has open, by full path.</param>
internal sealed record ProgramInTheWay(string Program, string Held);

/// <summary>Looks whether another program would keep an update from being installed.</summary>
internal interface IInstallFolderLook
{
    /// <summary>Looks once.</summary>
    /// <param name="cancellationToken">Ends a look nobody waits for any more.</param>
    /// <returns>The first program found in the way, or <see langword="null"/> when none was.</returns>
    Task<ProgramInTheWay?> LookAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The look over <c>current\</c>, the folder the installer renames away and replaces.
/// </summary>
/// <remarks>
/// <para>
/// <b>His question 260 of 2026-12-28, in his words verbatim: <i>"Why do we need to interrupt
/// all browserai sessions if 1 blocks the results anyway?"</i></b> A program that has a file
/// or a folder of <c>current\</c> open makes the install fail, and that showed only after every
/// relay had ended and every browser had closed. This looks first, and ends nothing.
/// </para>
/// <para>
/// <b>BrowserAI's own processes do not count</b>, found by where their program is: under the
/// install root, or under the data root, where the browsers it downloaded are. An install ends
/// all of them. <b>What cannot be read does not count either</b>: a process of another user, or
/// a file Windows will say nothing about, is met by the try as it always was.
/// </para>
/// <para>
/// <b>Every entry is first asked for alone, and Windows is asked who has it only where that is
/// refused</b>, because the exact question takes about 0.25 s for each path
/// ([kb](../../../internals/kb/windows/processes.md#what-keeps-a-folder-from-being-renamed-and-who-holds-it----measured-2026-12-28)).
/// A program's own file is the exception and is asked about straight away: a file that is asked
/// for alone cannot be started in that instant, and a chat may be starting BrowserAI.
/// </para>
/// </remarks>
/// <param name="installRoot">The folder that holds <c>current\</c>, or <see langword="null"/> when this BrowserAI is not installed.</param>
/// <param name="dataRoot">The folder BrowserAI keeps its data and its browsers in.</param>
internal sealed class InstallFolderLook(string? installRoot, string dataRoot) : IInstallFolderLook
{
    /// <inheritdoc />
    public Task<ProgramInTheWay?> LookAsync(CancellationToken cancellationToken) =>
        installRoot is null
            ? Task.FromResult<ProgramInTheWay?>(null)
            : FileSystemThread.RunAsync(() => Look(Path.Combine(installRoot, RegistrationTarget.CurrentDirectoryName), [installRoot, dataRoot], cancellationToken));

    private static ProgramInTheWay? Look(string top, string[] ownRoots, CancellationToken cancellationToken)
    {
        string[] own = [.. ownRoots
            .SelectMany(static root => ImageSpellings.OfDirectory(root).Matched)
            .Select(static spelling => Path.TrimEndingDirectorySeparator(spelling) + Path.DirectorySeparatorChar)];

        // The folder itself is renamed and not deleted, so whoever shares its deletion, as an
        // Explorer window does, is not in the way. Of what is inside it, everybody is.
        if (FileUsers.IsHeldInPlace(top) && OtherProgramWith(top, own) is { } atTheTop)
        {
            return atTheTop;
        }

        var folders = new Stack<string>([top]);

        while (folders.TryPop(out var folder))
        {
            IReadOnlyList<FileSystemInfo> entries;

            try
            {
                entries = FileSystemThread.Here.Entries(folder, int.MaxValue);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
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
                    return found;
                }

                if (entry is DirectoryInfo)
                {
                    folders.Push(entry.FullName);
                }
            }
        }

        return null;
    }

    private static ProgramInTheWay? OtherProgramWith(string path, string[] own)
    {
        var users = FileUsers.Of(path);
        var asked = DateTime.UtcNow.ToFileTimeUtc();

        foreach (var user in users)
        {
            if (BrowserProcesses.ImageOf(user, asked) is { } image
                && !Array.Exists(own, root => image.StartsWith(root, StringComparison.OrdinalIgnoreCase)))
            {
                return new ProgramInTheWay(Path.GetFileName(image), path);
            }
        }

        return null;
    }
}
