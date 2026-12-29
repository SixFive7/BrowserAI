// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>The four Windows reads one check makes, behind an interface so that a test can count them.</summary>
internal interface IInputProbe
{
    /// <summary><c>GetForegroundWindow</c>: the window in front, or zero.</summary>
    nint ForegroundWindow();

    /// <summary><c>GetWindowThreadProcessId</c>: the thread that created the window, or zero when Windows did not answer.</summary>
    uint WindowThread(nint window, out int processId);

    /// <summary>The tick count of the last input, from <c>GetLastInputInfo</c>. False when Windows did not answer.</summary>
    bool LastInput(out uint tick);

    /// <summary><c>GetTickCount</c>.</summary>
    uint TickCount();
}
