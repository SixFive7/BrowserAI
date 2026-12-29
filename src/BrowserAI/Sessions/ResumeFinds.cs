// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>Where a held-back resume finds the session it names.</summary>
internal enum ResumeFinds
{
    /// <summary>Not open in this BrowserAI, or open with its browser closed or its browser server gone.</summary>
    NotLive,

    /// <summary>Live in this BrowserAI, and its browser has not started yet.</summary>
    LiveWithNoBrowserYet,

    /// <summary>Live in this BrowserAI, with its browser up.</summary>
    LiveWithItsBrowserUp,
}
