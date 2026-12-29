// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>How <c>browserai_close</c> ended.</summary>
internal enum AgentClose
{
    /// <summary>The browser answered its close within the cap.</summary>
    Closed,

    /// <summary>No browser was up, so no close was sent.</summary>
    NothingWasOpen,

    /// <summary>The browser did not answer within the cap, and the child was ended.</summary>
    CapRanOut,

    /// <summary>The browser or its browser server ended before the close was answered.</summary>
    ServerEnded,

    /// <summary>
    /// The browser server answered with an error before it came to the close, and the child was ended.
    /// </summary>
    Failed,

    /// <summary>Another close got there first, and this one did nothing.</summary>
    AlreadyClosed,
}
