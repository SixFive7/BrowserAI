// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

internal static class SessionLocks
{
    /// <summary>Releases the lock when there is one. The directory is free when this returns.</summary>
    public static async Task DisposeIfTakenAsync(this SessionLock? held)
    {
        if (held is not null)
        {
            await held.DisposeAsync();
        }
    }
}
