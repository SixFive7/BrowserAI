// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>One timestamped thing a session said about itself.</summary>
/// <param name="At">When it was said, by the clock of the PC, for a reader.</param>
/// <param name="Value">What was said.</param>
/// <param name="Order">Its place in the record. Ask this for what came first: a clock can be set back between two statements.</param>
internal sealed record Statement<T>(DateTimeOffset At, T Value, int Order);
