// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>A session's browser: the process that is waited on, and whose windows are the browser's.</summary>
/// <remarks>
/// The pid is safe to compare because the implementation holds the process open: Windows gives the
/// number to no other process while a handle is held.
/// </remarks>
internal interface IWatchedBrowser
{
    /// <summary>The process that is waited on. For a Chromium it is the main process.</summary>
    int ProcessId { get; }

    /// <summary>
    /// Whether a window of this process is a window of the browser. The process that owns the window need
    /// not be the one that is waited on.
    /// </summary>
    bool HasAWindowOf(int processId);

    /// <summary>
    /// Whether the browser has ended, asked without waiting. The exit code is <c>null</c> while it
    /// runs and when it cannot be read.
    /// </summary>
    bool HasEnded(out int? exitCode);
}
