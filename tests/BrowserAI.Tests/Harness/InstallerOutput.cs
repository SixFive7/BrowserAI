// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using BrowserAI.Runtime;
using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

/// <summary>Reads everything that a script in the installer's place wrote.</summary>
internal static class InstallerOutput
{
    /// <summary>
    /// Waits until the script has gone and everything it wrote is in <see cref="IInstallerRun.Output"/>.
    /// </summary>
    /// <remarks>
    /// BrowserAI gives the reading a limit and says nothing when that runs out, and on a busy PC it can run out with
    /// part of the output still to come. So a call that took about that long is made again. Half the limit tells the
    /// two apart, because a timer can fire a moment early.
    /// </remarks>
    /// <param name="run">The run.</param>
    public static async Task ReadToTheEndAsync(IInstallerRun run)
    {
        await WaitUntilAsync(() => run.HasExited, "the script in the installer's place never ended");
        await WaitUntilAsync(
            async () =>
            {
                var began = Stopwatch.GetTimestamp();

                await run.OutputEndedAsync();
                return Stopwatch.GetElapsedTime(began) < SessionTimes.ChildStandardErrorDrain / 2;
            },
            "the output of the script in the installer's place never ended");
    }
}
