// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using BrowserAI.Interop;

namespace BrowserAI.Tests;

/// <summary>What Windows answers about the sign-in this process runs in.</summary>
internal sealed class WindowsSessionTests
{
    /// <summary>
    /// The sign-in is one moment between the start of Windows and the start of this process, and every reading gives
    /// the same one, so two processes of one sign-in can compare theirs for equality.
    /// </summary>
    /// <remarks>
    /// The two bounds are what a wrong field would miss: the time after the sign-in in the same structure is the time
    /// now. A service's session has no sign-in, and a suite that runs in one has to read none.
    /// </remarks>
    [Test]
    public async Task TheSignInIsOneMomentBetweenTheStartOfWindowsAndThisProcess()
    {
        using var self = Process.GetCurrentProcess();

        var signedInAt = WindowsSession.SignedInAt();

        if (self.SessionId is 0)
        {
            await Assert.That(signedInAt).IsNull();
            return;
        }

        await Assert.That(signedInAt).IsNotNull();
        await Assert.That(signedInAt!.Value).IsGreaterThan(WindowsSession.StartedAt().ToFileTime());
        await Assert.That(signedInAt.Value).IsLessThan(ProcessLiveness.CreationTimeOfThisProcess());
        await Assert.That(WindowsSession.SignedInAt()).IsEqualTo(signedInAt);
    }
}
