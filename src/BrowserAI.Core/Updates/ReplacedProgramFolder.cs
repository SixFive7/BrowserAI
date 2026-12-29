// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Registration;
using BrowserAI.Runtime;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Updates;

/// <summary>
/// The program folder that an update has just replaced: the sessions in it go back to where they were, before the
/// installer deletes it.
/// </summary>
/// <remarks>
/// This version installs no update while a session lies there (<see cref="InstallFolderLook"/>). BrowserAI 2.1.0 and
/// older do not look, and nothing of this version runs before they hand over. But the installer only moves the old
/// folder aside, and deletes it after the hook of the new version. More in <c>internals/facts/installer.md</c>.
/// </remarks>
internal static class ReplacedProgramFolder
{
    /// <summary>Where the installer moves the old folder to, each time under another name, inside the install root.</summary>
    public static string Aside { get; } = Path.Combine("packages", "VelopackTemp");

    /// <summary>
    /// Moves every session back to the same place in the new program folder. One that cannot be moved is a line in the
    /// log, and the hook goes on.
    /// </summary>
    public static Task PutSessionsBackAsync(string installRoot, ILogger logger) =>
        FileSystemThread.RunAsync(() =>
        {
            var aside = Path.Combine(installRoot, Aside);

            foreach (var session in InstallFolderLook.SessionsUnder(aside, CancellationToken.None).Sessions)
            {
                var old = Path.Combine(aside, Path.GetRelativePath(aside, session).Split(Path.DirectorySeparatorChar)[0]);
                var place = Path.GetFullPath(Path.GetRelativePath(old, session), Path.Combine(installRoot, RegistrationTarget.CurrentDirectoryName));

                try
                {
                    _ = FileSystemThread.Here.CreateDirectory(Path.GetDirectoryName(place)!);
                    FileSystemThread.Here.MoveDirectory(session, place);
                    RegistrationHookLog.SessionPutBack(logger, place);
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
                {
                    RegistrationHookLog.SessionNotPutBack(logger, place, failure);
                }
            }
        });
}
