// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using BrowserAI.Sessions;
using BrowserAI.Storage;

namespace BrowserAI.Tests.Harness;

/// <summary>Takes a lock file with the program's own write and its own open, for a test that needs a live holder.</summary>
internal static class LockFiles
{
    /// <summary>Writes the holder record into place and holds the file until the answer is disposed.</summary>
    /// <remarks>
    /// The file names this process, so nobody else can own it. An open that is refused met a probe passing
    /// through, and that is waited out.
    /// </remarks>
    /// <param name="path">The lock file.</param>
    /// <param name="holder">Who the file has to name.</param>
    /// <returns>The hold.</returns>
    public static async Task<LockFileHold> TakeAsync(string path, LockFileHolder holder)
    {
        await LockFile.WriteAsync(path, holder);

        var waited = Stopwatch.StartNew();
        var hold = await RenameWindow.WaitOutWhereNoOwnerIsPossibleAsync(() => LockFile.Hold(path));

        Patience.WaitedFor($"'{Path.GetFileName(path)}', which somebody passing through held", waited.Elapsed);
        return hold;
    }
}
