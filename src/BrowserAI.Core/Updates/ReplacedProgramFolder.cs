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

    /// <summary>The highest number that a name beside a taken one gets.</summary>
    private const int HighestNumber = 100;

    /// <summary>
    /// Moves every session back to the same place in the new folder, or beside it when something is there already. It tries
    /// once, and what Windows refuses again until the patience is over.
    /// </summary>
    /// <param name="intent">Which hook is running.</param>
    /// <param name="installRoot">The install.</param>
    /// <param name="patience">How long it goes on trying.</param>
    /// <param name="logger">Where each session that is moved is named.</param>
    /// <param name="index">
    /// The folder of the list of sessions (<see cref="Hosting.IAppPaths.IndexDirectory"/>), for a session on it that gets
    /// another place, or <see langword="null"/> to list none.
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
                foreach (var (place, session) in beside)
                {
                    await ListAsync(index, place, session, logger).ConfigureAwait(false);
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
    /// Puts a session that has another place than before on the list of sessions, when its old place is on it. Nobody would
    /// tell an agent where it is.
    /// </summary>
    /// <remarks>
    /// A place on the list is one that was opened here, and an agent that resumes a session there is not warned that it
    /// comes from elsewhere. So a session whose old place is not on the list is named in the log only.
    /// </remarks>
    private static async Task ListAsync(string index, string place, string session, ILogger logger)
    {
        try
        {
            var listed = SessionPath.For(session);

            if (File.Exists(Path.Combine(index, SessionPath.For(place).IndexKey)))
            {
                await File.WriteAllTextAsync(Path.Combine(index, listed.IndexKey), listed.FullPath).ConfigureAwait(false);
            }
        }
        catch (ArgumentException tooLong)
        {
            // The number behind its name can be what makes the path too long.
            RegistrationHookLog.CannotBeOpenedThere(logger, session, tooLong.Message);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            RegistrationHookLog.NotListed(logger, session, failure);
        }
    }

    /// <summary>
    /// One try: what it left behind, and the old and the new place of each session that could not have its own. Only on the
    /// file system's thread.
    /// </summary>
    private static (List<Left> Left, List<(string Place, string Session)> Beside) PutBackHere(RegistrationIntent intent, string installRoot, ILogger logger)
    {
        // An update replaces the program folder, and an installer the whole install folder.
        var isUpdate = intent is RegistrationIntent.Update;
        var replaced = isUpdate ? Path.Combine(installRoot, RegistrationTarget.CurrentDirectoryName) : installRoot;
        var aside = isUpdate ? Path.Combine(installRoot, Aside) : Path.GetDirectoryName(installRoot) ?? installRoot;
        var left = new List<Left>();
        var beside = new List<(string Place, string Session)>();
        var olds = new List<string>();
        var unknown = new List<string>();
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

        // All of them are known before the first session moves, because the sessions in the others need their places too.
        foreach (var old in found)
        {
            try
            {
                if (isUpdate || IsTheOldInstall(old, installRoot))
                {
                    olds.Add(old);
                }
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // It has the name, and what is in it is not known.
                left.Add(new Left(replaced, failure));
                unknown.Add(old);
            }
        }

        foreach (var old in olds)
        {
            var (sessions, unread) = InstallFolderLook.SessionsUnder(old, CancellationToken.None);

            left.AddRange(unread.Select(one => new Left(placeOf(one.Folder), one.Why)));

            foreach (var session in sessions)
            {
                var place = placeOf(session);

                try
                {
                    var free = FreeFrom(place, replaced, [.. olds, .. unknown]);

                    _ = FileSystemThread.Here.CreateDirectory(Path.GetDirectoryName(free)!);
                    FileSystemThread.Here.MoveDirectory(session, free);

                    if (free == place)
                    {
                        RegistrationHookLog.SessionPutBack(logger, place);
                    }
                    else
                    {
                        RegistrationHookLog.SessionPutBeside(logger, place, free);
                        beside.Add((place, free));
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
    /// The place itself, or one beside it that is free: <c>one (2)</c>, <c>one (3)</c>. The new version can have a folder of
    /// that name, and two old installs can each have a session there, of which nobody can tell which one a person wants.
    /// </summary>
    /// <remarks>
    /// A folder on the way to the place gets such a name when a file or a session has its own: no folder can be made in a
    /// file, and what lies in a session's folder is deleted with that session.
    /// </remarks>
    private static string FreeFrom(string place, string replaced, IReadOnlyList<string> olds)
    {
        var at = Path.GetDirectoryName(replaced) ?? replaced;
        var names = Path.GetRelativePath(at, place).Split(Path.DirectorySeparatorChar);

        foreach (var (index, name) in names.Index())
        {
            var wanted = Path.Combine(at, name);
            Func<string, bool> isTaken = index == names.Length - 1
                ? Path.Exists
                : static folder => File.Exists(folder) || InstallFolderLook.IsASession(folder);

            at = isTaken(wanted) ? BesideIt(wanted, isTaken, replaced, olds) : wanted;
        }

        return at;
    }

    /// <summary>
    /// The first numbered name that is free in the new folder and in every old one. What has that name in an old folder can
    /// be another session, or a folder that holds one, which is put back later.
    /// </summary>
    private static string BesideIt(string wanted, Func<string, bool> isTaken, string replaced, IReadOnlyList<string> olds)
    {
        for (var number = 2; number <= HighestNumber; number++)
        {
            var name = string.Create(CultureInfo.InvariantCulture, $"{wanted} ({number})");
            var inside = Path.GetRelativePath(replaced, name);

            if (!isTaken(name) && olds.All(old => IsKnownToBeFree(Path.GetFullPath(inside, old))))
            {
                return name;
            }
        }

        throw new IOException($"No name beside '{wanted}' is known to be free.");
    }

    /// <summary>
    /// Whether Windows says that nothing is there. By the attributes, because <c>Path.Exists</c> also says no when Windows
    /// refuses to answer.
    /// </summary>
    private static bool IsKnownToBeFree(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return false;
        }
        catch (Exception missing) when (missing is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            return false;
        }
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
