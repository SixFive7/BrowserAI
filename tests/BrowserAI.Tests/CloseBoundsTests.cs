// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Protocol;
using BrowserAI.Sessions;

namespace BrowserAI.Tests;

/// <summary>
/// Every bound a clean close gets comes from one cap, and the cap comes from how long Chromium may take to
/// write a cookie. That each close waits for the cap is held by <see cref="BrowserIdleTimerTests"/>,
/// <see cref="SessionCloseTests"/> and <see cref="CloseOrderingTests"/>.
/// </summary>
internal sealed class CloseBoundsTests
{
    /// <summary>A wait on a child's exit with its duration written on the spot, split so that this file cannot match itself.</summary>
    private const string InlineExitWait = "WaitForExitAsync(TimeSpan" + ".From";

    [Test]
    public async Task EveryCleanCloseTakesOneCapOfTwiceTheLongestCommitWindowMeasured()
    {
        await Assert.That(SessionTimes.ChromiumCookieCommitInterval).IsEqualTo(TimeSpan.FromSeconds(30))
            .Because("a Chromium cookie was lost in every run killed less than 30 s after the write and kept from 30 s at chromium-1246 and from 31.1 s at chromium-1247, measured 2026-10-03, and the interval is a constant in sqlite_persistent_cookie_store.cc: a Chromium that changes it changes this");
        await Assert.That(SessionTimes.BrowserCloseCap).IsEqualTo(SessionTimes.ChromiumCookieCommitInterval * 2);
        await Assert.That(SessionTimes.BrowserCloseCap).IsEqualTo(TimeSpan.FromMinutes(1))
            .Because("D4.1, the maintainer's words: \"Make it a roomy 1 min.\"");
    }

    [Test]
    public async Task ATeardownWaitsOutTheCapAndTheChildsOwnEnd()
    {
        await Assert.That(BrowserIdleTimer.CloseBudget).IsEqualTo(SessionTimes.BrowserCloseCap + ChildProcessOptions.DefaultShutdownTimeout + ChildProcessOptions.DefaultTreeEndTimeout);

        await Assert.That(ChildProcessOptions.DefaultShutdownTimeout).IsEqualTo(TimeSpan.FromSeconds(5))
            .Because("measured 2026-10-03 at @playwright/mcp 0.0.82, the slowest a child took to exit after its stdin closed was 1.5 s, parked on a debugger pause, and five seconds is the hang detector over it");

        var launch = new ChildProcessOptions
        {
            Command = "node.exe",
            WorkingDirectory = Environment.CurrentDirectory,
            Environment = new Dictionary<string, string>(),
        };

        await Assert.That(launch.ShutdownTimeout).IsEqualTo(ChildProcessOptions.DefaultShutdownTimeout);
        await Assert.That(launch.TreeEndTimeout).IsEqualTo(SessionTimes.ChildTreeEnd);
    }

    /// <summary>Read as text, because the wait after the job closes is inside a private method.</summary>
    [Test]
    public async Task EveryWaitOnAChildsExitIsTheChildsOwnShutdownTimeout()
    {
        var file = RepositoryLayout.ProductSourceFiles.Single(candidate => candidate.Name is "ChildProcessSession.cs");
        var code = await RepositoryLayout.ReadCodeAsync(file);

        await Assert.That(code).DoesNotContain(InlineExitWait)
            .Because("every wait on the child's exit is the child's own shutdown timeout, which ChildProcessOptions names");
        await Assert.That(code).Contains("WaitForExitAsync(_shutdownTimeout)");

        // The control: the search finds such a wait.
        await Assert.That("        _ = await _process.WaitForExitAsync(TimeSpan" + ".FromSeconds(5)).ConfigureAwait(false);")
            .Contains(InlineExitWait);
    }
}
