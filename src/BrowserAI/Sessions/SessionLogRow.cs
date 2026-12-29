// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Storage;

namespace BrowserAI.Sessions;

/// <summary>One row of the log, with its times parsed and its failure payload as text.</summary>
/// <param name="Id">The row's id, which is also its order and the basis of its page number.</param>
/// <param name="At">When the call was made, before it was forwarded.</param>
/// <param name="Tool">The tool name as the caller spelled it, whether or not there is such a tool, on one line.</param>
/// <param name="Why">What the caller said it was for.</param>
/// <param name="Outcome">One of the outcomes <see cref="SessionStore"/> spells.</param>
/// <param name="SettledAt">When the answer arrived, or <see langword="null"/> while it has not.</param>
/// <param name="Failure">Why it failed, or <see langword="null"/>.</param>
/// <param name="Look">For a look into the session, who looked and what they read; <see langword="null"/> for every other call, and for a look BrowserAI 2.0.0 recorded.</param>
internal sealed record SessionLogRow(
    long Id,
    DateTimeOffset At,
    string Tool,
    string Why,
    string Outcome,
    DateTimeOffset? SettledAt,
    string? Failure,
    SessionLook? Look = null);
