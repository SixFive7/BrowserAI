// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>One setting a call asks for that differs from what the session's last run used.</summary>
/// <param name="Name">The setting, as a call spells it.</param>
/// <param name="LastRun">What the last run used, as a call would write it.</param>
/// <param name="Asked">What this call asks for, as a call would write it.</param>
/// <param name="LeftOut">Whether the call left the setting out, so that it counts as its default.</param>
internal sealed record SettingDifference(string Name, string LastRun, string Asked, bool LeftOut);
