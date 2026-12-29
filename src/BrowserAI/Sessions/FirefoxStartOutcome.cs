// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>How a resume's start of the browser ended.</summary>
internal enum FirefoxStartOutcome
{
    /// <summary>Tabs of the session's last run came up.</summary>
    Reopened,

    /// <summary>The profile holds no session.</summary>
    NothingToReopen,

    /// <summary>The profile holds a session, and no tab of it came up within the wait.</summary>
    NothingCameUp,

    DidNotStart,
}
