// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>How and when a session's browser was closed.</summary>
/// <param name="Cause">Who or what closed it.</param>
/// <param name="At">When.</param>
/// <param name="IdlePeriod">
/// The session's idle period, which the refusal names after an idle close.
/// </param>
internal sealed record SessionClosure(SessionCloseCause Cause, DateTimeOffset At, TimeSpan? IdlePeriod)
{
    /// <summary>The connection whose call closed it. Known in this process only.</summary>
    public Proxy.CallerConnection? ClosedBy { get; init; }

    /// <summary>That client in words, which the record keeps.</summary>
    public string? By { get; init; }

    /// <summary>What the closing call gave as its reason.</summary>
    public string? Why { get; init; }

    /// <summary>The browser's exit code, when it ended with nobody asking.</summary>
    public int? ExitCode { get; init; }

    /// <summary>A clause of BrowserAI's own, for a cause that has one.</summary>
    public string? Detail { get; init; }

    /// <summary>
    /// Whether the browser was asked to close and did not say that it had.
    /// </summary>
    public bool Unconfirmed { get; init; }

    /// <summary>The close as the record keeps it.</summary>
    public RecordedClose Recorded => new(Cause, By, Why, ExitCode, OpenedAt: null, Detail, Unconfirmed);
}
