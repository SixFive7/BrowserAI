// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using BrowserAI.Registration;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <content>
/// What a pass does that cannot read which RegisterAI processes still run, and so cannot see whether an
/// earlier pass left one behind.
/// </content>
internal sealed partial class RegistrationPassLockTests
{
    /// <summary>
    /// The pass holds the lock and goes on, because it met no other pass and a set-up that is not done at
    /// all is worse. The log says what it could not see.
    /// </summary>
    [Test]
    public async Task APassThatCannotReadWhichRunsAreLeftGoesOnAndSaysSo()
    {
        const string Said = "the suite's list of processes cannot be read";

        using var install = await ScratchDirectory.CreateAsync("pass-lock-runs-not-read");
        using var data = await ScratchDirectory.CreateAsync("pass-lock-runs-not-read-data");
        using var log = new CapturingLoggerProvider();

        var asked = new List<string>();

        await using (var taken = await RegistrationPassLock.TakeAsync(
            RegistrationIntent.Start,
            install.Path,
            data.Path,
            TimeSpan.Zero,
            log.CreateLogger("lock"),
            runsOfOthers: (installRoot, _) =>
            {
                asked.Add(installRoot);
                throw new Win32Exception(5, Said);
            }))
        {
            await Assert.That(asked).IsEquivalentTo([install.Path]);
            await Assert.That(taken.Held).IsTrue().Because(taken.NotHeld ?? string.Empty);
            await Assert.That(taken.MetAnother).IsFalse();
            await Assert.That(taken.Waited).IsEqualTo(TimeSpan.Zero);
        }

        var logged = log.Records.Where(static record => record.Message.Contains("could not see whether another RegisterAI of this install still runs", StringComparison.Ordinal)).ToList();

        await Assert.That(logged.Count).IsEqualTo(1);
        await Assert.That(logged[0].Exception?.Message).IsEqualTo(Said);

        // The lock was let go with it: the next pass takes it at once.
        await using var next = await RegistrationPassLock.TakeAsync(RegistrationIntent.Start, install.Path, data.Path, TimeSpan.Zero, log.CreateLogger("next"));

        await Assert.That(next.Held).IsTrue().Because(next.NotHeld ?? string.Empty);
        await Assert.That(next.Waited).IsEqualTo(TimeSpan.Zero);
    }
}
