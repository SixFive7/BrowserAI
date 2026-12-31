// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using BrowserAI.Interop;
using BrowserAI.Registration;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Updates;

/// <summary>
/// The folder that an update or an installer has just replaced: the sessions in it go back to where they were, before
/// Velopack deletes it.
/// </summary>
/// <remarks>
/// This version installs no update while a session lies there (<see cref="InstallFolderLook"/>). BrowserAI 2.1.0 and
/// older do not look, and nobody looks when a person runs the installer over what is there. But Velopack only moves the
/// old folder aside, and deletes it after the hook of the new version. More in <c>internals/facts/installer.md</c>.
/// </remarks>
internal static class ReplacedProgramFolder
{
    /// <summary>Where an update moves the old program folder to, each time under another name, inside the install root.</summary>
    public static string Aside { get; } = Path.Combine("packages", "VelopackTemp");

    /// <summary>How long the extension is that an installer gives the old install folder, with its dot.</summary>
    private const int LengthOfTheNewExtension = 17;

    /// <summary>What Velopack writes beside the program about the version that is there.</summary>
    private const string VersionFileName = "sq.version";

    /// <summary>
    /// Moves every session back to the same place in the new folder, or beside it when something is there already. It tries
    /// once, and what Windows refuses again until the patience is over.
    /// </summary>
    /// <param name="intent">Which hook is running.</param>
    /// <param name="installRoot">The install.</param>
    /// <param name="patience">How long it goes on trying.</param>
    /// <param name="logger">Where each session that is moved is named.</param>
    /// <param name="index">
    /// The folder of the list of sessions (<see cref="Hosting.IAppPaths.IndexDirectory"/>), for a session that gets another
    /// place, or <see langword="null"/> to list none.
    /// </param>
    /// <returns>
    /// What is not back. Another call can still put it back, until the hook ends. One that makes none says it in the log
    /// (<see cref="SayWhatIsLost"/>).
    /// </returns>
    public static async Task<IReadOnlyList<Left>> PutSessionsBackAsync(RegistrationIntent intent, string installRoot, TimeSpan patience, ILogger logger, string? index = null)
    {
        var began = Stopwatch.GetTimestamp();
        var delay = SessionTimes.RenameRetryFirstDelayMilliseconds;

        while (true)
        {
            var (left, beside) = await FileSystemThread.RunAsync(() => PutBackHere(intent, installRoot, logger)).ConfigureAwait(false);

            if (index is not null)
            {
                foreach (var session in beside)
                {
                    await ListAsync(index, session, logger).ConfigureAwait(false);
                }
            }

            if (left.Count is 0 || Stopwatch.GetElapsedTime(began) >= patience)
            {
                return left;
            }

            await Task.Delay(delay).ConfigureAwait(false);
            delay = Math.Min(delay * 2, SessionTimes.RenameRetryLongestDelayMilliseconds);
        }
    }

    /// <summary>Names in the log what is not back when nobody tries it again, because Velopack deletes it after the hook.</summary>
    public static void SayWhatIsLost(IReadOnlyList<Left> left, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(left);

        foreach (var (place, why) in left)
        {
            RegistrationHookLog.NotPutBack(logger, place, why);
        }
    }

    /// <summary>
    /// Puts a session that has another place than before on the list of sessions, which has only its old place. An agent
    /// that resumes it there does the same, and nobody would tell the agent where it is.
    /// </summary>
    private static async Task ListAsync(string index, string session, ILogger logger)
    {
        try
        {
            var listed = SessionPath.For(session);

            _ = await FileSystemThread.CreateDirectoryAsync(index).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(index, listed.IndexKey), listed.FullPath).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException)
        {
            RegistrationHookLog.NotListed(logger, session, failure);
        }
    }

    /// <summary>
    /// One try: what it left behind, and the new place of each session that could not have its own. Only on the file
    /// system's thread.
    /// </summary>
    private static (List<Left> Left, List<string> Beside) PutBackHere(RegistrationIntent intent, string installRoot, ILogger logger)
    {
        // An update replaces the program folder, and an installer the whole install folder.
        var isUpdate = intent is RegistrationIntent.Update;
        var replaced = isUpdate ? Path.Combine(installRoot, RegistrationTarget.CurrentDirectoryName) : installRoot;
        var aside = isUpdate ? Path.Combine(installRoot, Aside) : Path.GetDirectoryName(installRoot) ?? installRoot;
        var left = new List<Left>();
        var beside = new List<string>();
        IReadOnlyList<string> found = [];

        try
        {
            found = FileSystemThread.Here.Directories(aside);
        }
        catch (DirectoryNotFoundException)
        {
            // Nothing was moved aside.
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            left.Add(new Left(replaced, failure));
        }

        foreach (var old in found)
        {
            try
            {
                if (!isUpdate && !IsTheOldInstall(old, installRoot))
                {
                    continue;
                }
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // It has the name, and what is in it is not known.
                left.Add(new Left(replaced, failure));
                continue;
            }

            var (sessions, unread) = InstallFolderLook.SessionsUnder(old, CancellationToken.None);

            left.AddRange(unread.Select(one => new Left(placeOf(one.Folder), one.Why)));

            foreach (var session in sessions)
            {
                var place = placeOf(session);

                try
                {
                    _ = FileSystemThread.Here.CreateDirectory(Path.GetDirectoryName(place)!);

                    var free = FreeFrom(place);

                    FileSystemThread.Here.MoveDirectory(session, free);

                    if (free == place)
                    {
                        RegistrationHookLog.SessionPutBack(logger, place);
                    }
                    else
                    {
                        RegistrationHookLog.SessionPutBeside(logger, place, free);
                        beside.Add(free);
                    }
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
                {
                    left.Add(new Left(place, failure));
                }
            }

            string placeOf(string folder) => Path.GetFullPath(Path.GetRelativePath(old, folder), replaced);
        }

        return (left, beside);
    }

    /// <summary>
    /// The place itself, or the first name beside it that nothing has: <c>one (2)</c>, <c>one (3)</c>. The new version can
    /// have a folder of that name, and two old installs can each have a session there, of which nobody can tell which one a
    /// person wants.
    /// </summary>
    private static string FreeFrom(string place)
    {
        var free = place;

        for (var next = 2; Path.Exists(free); next++)
        {
            free = string.Create(CultureInfo.InvariantCulture, $"{place} ({next})");
        }

        return free;
    }

    /// <summary>
    /// Whether a folder beside the install folder is what an installer has moved aside: the same name with an extension
    /// of random letters and digits. A person can give a folder of sessions such a name, so it counts only with a file in
    /// it that nothing but an install has. One is enough, because an install that has lost the others is what a person
    /// repairs with the installer.
    /// </summary>
    private static bool IsTheOldInstall(string folder, string installRoot) =>
        Path.GetExtension(folder) is { Length: LengthOfTheNewExtension } extension
        && extension.Skip(1).All(char.IsAsciiLetterOrDigit)
        && string.Equals(Path.ChangeExtension(installRoot, extension), folder, StringComparison.OrdinalIgnoreCase)
        && (Holds(folder, BrowserProcesses.UpdaterFileName)
            || Holds(Path.Combine(folder, RegistrationTarget.CurrentDirectoryName), RegistrationTarget.AppFileName, VersionFileName));

    /// <summary>
    /// Whether one of these files is in a folder. By its listing, because <c>File.Exists</c> also says no when Windows
    /// refuses to answer, and then nobody would look again.
    /// </summary>
    private static bool Holds(string folder, params string[] names)
    {
        try
        {
            return FileSystemThread.Here.Files(folder).Any(file => names.Contains(Path.GetFileName(file), StringComparer.OrdinalIgnoreCase));
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    /// <summary>A session that is not back, or a folder that could not be looked at and can hold one.</summary>
    /// <param name="Place">Where it was before the folder was replaced.</param>
    /// <param name="Why">What Windows said.</param>
    internal readonly record struct Left(string Place, Exception Why);
}
