// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>A visible session as the input watch sees it.</summary>
internal interface IVisibleWindowOwner
{
    /// <summary>Whether a window of this process is one of the session's browser. <see langword="false"/> while no browser is known.</summary>
    /// <remarks>
    /// It is asked only when a person used the window in front since the previous check. It is asked outside the
    /// watch's lock and must not take a lock of its own.
    /// </remarks>
    bool HasAWindowOf(int processId);

    /// <summary>A person used this session's window since the previous check.</summary>
    /// <remarks>Called outside the watch's lock, on the thread that ran the check. An exception is logged and goes no further.</remarks>
    void PersonWasActive();
}
