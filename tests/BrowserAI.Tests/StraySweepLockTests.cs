// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// A stray sweep whose machine-wide lock cannot be made. The pass is not run and nothing is thrown, so
/// BrowserAI starts and its sessions work, and the log says that lost browsers are not looked for.
/// </summary>
/// <remarks>
/// The sweep gets a lock name of the test's own, so this does not touch the real one that every
/// BrowserAI on the machine uses.
/// </remarks>
internal sealed class StraySweepLockTests
{
    [Test]
    public async Task ASweepWhoseLockCannotBeMadeDoesNotRunAndSaysSo()
    {
        using var logs = new CapturingLoggerProvider();

        var gate = $@"Global\BrowserAI-Test-{Guid.NewGuid():N}";
        var sweep = new StraySweep([], index: null, logs.CreateLogger("the stray sweep"));

        // The name belongs to an event, and Windows then refuses a mutex of that name.
        using (new EventWaitHandle(initialState: false, EventResetMode.ManualReset, gate))
        {
            var refused = await sweep.RunAsync(LockScopes.NeverWaits, gate);

            await Assert.That(refused.Outcome).IsEqualTo(StraySweepOutcome.NoLock);
        }

        var logged = logs.Records.Where(static record => record.Message.Contains("The stray sweep did not run", StringComparison.Ordinal)).ToList();

        await Assert.That(logged.Count).IsEqualTo(1);
        await Assert.That(logged[0].Message).Contains(gate);
        await Assert.That(logged[0].Level).IsEqualTo(LogLevel.Warning);
        await Assert.That(logged[0].Exception).IsTypeOf<WaitHandleCannotBeOpenedException>();

        // The control: once the name is free, the same sweep runs.
        var ran = await sweep.RunAsync(LockScopes.NeverWaits, gate);

        await Assert.That(ran.Outcome).IsEqualTo(StraySweepOutcome.Ran);
    }
}
