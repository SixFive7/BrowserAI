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
    /// <summary>Looks once. Answers with the first program found in the way, or <see langword="null"/>.</summary>
    Task<ProgramInTheWay?> LookAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The look over <c>current\</c>, the folder the installer renames away and replaces. It ends
/// nothing, and it comes before any relay or browser is closed for an install that cannot succeed.
/// </summary>
/// <remarks>
/// <para>
/// BrowserAI's own processes do not count, because an install ends them: every program under the
/// install root, or under the data root, where its browsers are. What cannot be read does not count
/// either.
/// </para>
/// <para>
/// Asking Windows who has a path open takes about 0.25 s, so each entry is first opened with no
/// sharing, and the question is asked only where that is refused. A program's own file is asked
/// about straight away: opened that way it cannot be started in that instant, and a chat may be
/// starting BrowserAI. More in <c>internals/kb/windows/processes.md</c>.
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

        // The folder itself is renamed and not deleted, so whoever shares its deletion, as an Explorer
        // window does, is not in the way. Whoever has something inside it open is.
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
