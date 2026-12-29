// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using BrowserAI.Runtime;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Writes Playwright's <c>INSTALLATION_COMPLETE</c> marker, also when several writers do so at the
/// same time.
/// </summary>
/// <remarks>
/// A test that sets up a complete tree and the fake installer can write the same marker at the same
/// moment, and <c>File.WriteAllText</c> would refuse the second writer. The file is empty, so the
/// writers can share it. The loop waits out a holder that does not share.
/// </remarks>
internal static class InstallationMarker
{
    private static readonly TimeSpan Budget = TestDefaults.ProcessHang;

    /// <summary>
    /// Marks the two helpers that every install brings beside the browser, <c>ffmpeg</c> and
    /// <c>winldd</c>.
    /// </summary>
    public static async Task WriteHelpersAsync(string browsersRoot)
    {
        foreach (var directory in BrowserAiPaths.SharedComponentDirectoriesIn(browsersRoot))
        {
            await WriteAsync(directory);
        }
    }

    /// <summary>
    /// Writes the marker into a browser's revision folder, which is created when it is not there.
    /// </summary>
    public static async Task WriteAsync(string directory)
    {
        _ = Directory.CreateDirectory(directory);

        var path = Path.Combine(directory, BrowsersManifest.InstallationCompleteMarker);
        var clock = Stopwatch.StartNew();

        while (true)
        {
            try
            {
                // Shared for deleting too, so that a tree delete at the same moment is not refused.
                await using var stream = new FileStream(
                    path,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);

                return;
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                if (clock.Elapsed >= Budget)
                {
                    throw;
                }

                await Task.Delay(5);
            }
        }
    }
}
