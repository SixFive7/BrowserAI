// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using BrowserAI.Interop;

namespace BrowserAI.Tests;

/// <summary>
/// How the answers of Windows' Restart Manager are read. <c>FirefoxTests</c> asks it about real profiles.
/// </summary>
internal sealed class RestartManagerTests
{
    /// <summary><c>ERROR_SUCCESS</c> and <c>ERROR_MORE_DATA</c>, the two answers.</summary>
    private const int Success = 0;

    private const int MoreData = 234;

    /// <summary><c>ERROR_SEM_TIMEOUT</c>, with which the Restart Manager gives up when a registry write takes too long.</summary>
    private const int SemaphoreTimeout = 121;

    /// <summary>
    /// A refusal is not the answer that nobody holds the file. It comes with a count of zero, and a caller
    /// starts a browser on that answer.
    /// </summary>
    [Test]
    public async Task ARefusalIsNeverReadAsNobody()
    {
        const string Locked = @"C:\session\profile\parent.lock";

        await Assert.That(RestartManager.NobodyHolds(Success, Locked)).IsTrue();
        await Assert.That(RestartManager.NobodyHolds(MoreData, Locked)).IsFalse();

        var refused = Assert.Throws<Win32Exception>(() => _ = RestartManager.NobodyHolds(SemaphoreTimeout, Locked));

        await Assert.That(refused.NativeErrorCode).IsEqualTo(SemaphoreTimeout);
        await Assert.That(refused.Message).Contains(Locked);
    }
}
