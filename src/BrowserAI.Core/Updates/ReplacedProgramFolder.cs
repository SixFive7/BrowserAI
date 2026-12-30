// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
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
    /// Moves every session back to the same place in the new folder. What Windows refuses is tried again until the
    /// patience is over. What stays then is a line in the log, and the hook goes on.
    /// </summary>
    /// <returns>What the tries after the first took, which is never more than the patience.</returns>
    public static async Task<TimeSpan> PutSessionsBackAsync(RegistrationIntent intent, string installRoot, TimeSpan patience, ILogger logger)
    {
        var left = await FileSystemThread.RunAsync(() => PutBackHere(intent, installRoot, logger)).ConfigureAwait(false);
        var began = Stopwatch.GetTimestamp();
        var spent = TimeSpan.Zero;
        var delay = SessionTimes.RenameRetryFirstDelayMilliseconds;

        while (left.Exists(static one => one.IsTriedAgain) && spent < patience)
        {
            await Task.Delay(delay).ConfigureAwait(false);
            delay = Math.Min(delay * 2, SessionTimes.RenameRetryLongestDelayMilliseconds);
            left = await FileSystemThread.RunAsync(() => PutBackHere(intent, installRoot, logger)).ConfigureAwait(false);
            spent = Stopwatch.GetElapsedTime(began);
        }

        foreach (var (place, why, _) in left)
        {
            RegistrationHookLog.NotPutBack(logger, place, why);
        }

        return spent < patience ? spent : patience;
    }

    /// <summary>One try, and what it left behind. Only on the file system's thread.</summary>
    private static List<Left> PutBackHere(RegistrationIntent intent, string installRoot, ILogger logger)
    {
        // An update replaces the program folder, and an installer the whole install folder.
        var isUpdate = intent is RegistrationIntent.Update;
        var replaced = isUpdate ? Path.Combine(installRoot, RegistrationTarget.CurrentDirectoryName) : installRoot;
        var aside = isUpdate ? Path.Combine(installRoot, Aside) : Path.GetDirectoryName(installRoot) ?? installRoot;
        var left = new List<Left>();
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
            left.Add(new Left(replaced, failure, IsTriedAgain: true));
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
                left.Add(new Left(replaced, failure, IsTriedAgain: true));
                continue;
            }

            var (sessions, unread) = InstallFolderLook.SessionsUnder(old, CancellationToken.None);

            left.AddRange(unread.Select(one => new Left(placeOf(one.Folder), one.Why, IsTriedAgain: true)));

            foreach (var session in sessions)
            {
                var place = placeOf(session);

                try
                {
                    _ = FileSystemThread.Here.CreateDirectory(Path.GetDirectoryName(place)!);
                    FileSystemThread.Here.MoveDirectory(session, place);
                    RegistrationHookLog.SessionPutBack(logger, place);
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
                {
                    // A place that the new version has something in stays taken.
                    left.Add(new Left(place, failure, IsTriedAgain: !Path.Exists(place)));
                }
            }

            string placeOf(string folder) => Path.GetFullPath(Path.GetRelativePath(old, folder), replaced);
        }

        return left;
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
    /// <param name="IsTriedAgain">Whether another try can end otherwise.</param>
    private readonly record struct Left(string Place, Exception Why, bool IsTriedAgain);
}
