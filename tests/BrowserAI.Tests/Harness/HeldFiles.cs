// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

/// <summary>Waits for other programs that have a file of a session open, before a destroy that has to delete all of it.</summary>
internal static class HeldFiles
{
    /// <summary>
    /// Waits until no other program holds a file in a session's folder. A destroy waits for whoever reads the session's
    /// record, and tries every other file only as often as that wait lasts. A virus scanner can have one open that was just
    /// written, and then the answer is an error that names it.
    /// </summary>
    /// <remarks>
    /// File by file, so that the session may be open here: <see cref="KeptOnRed.WaitUntilOthersLetGoAsync"/> moves the
    /// folder, which Windows refuses then. The files at the session's root that BrowserAI keeps for itself are left out,
    /// because it can have them open and a destroy waits for them itself.
    /// </remarks>
    /// <param name="session">The session's folder.</param>
    public static async Task WaitUntilOthersLetGoAsync(string session)
    {
        ArgumentNullException.ThrowIfNull(session);

        var everyFile = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };

        foreach (var file in Directory.GetFiles(session, "*", everyFile))
        {
            if (!SessionLayout.IsOwnRecordFile(Path.GetRelativePath(session, file)))
            {
                await (await TestFiles.OpenAloneAsync(file, FileAccess.Read)).DisposeAsync();
            }
        }
    }
}
