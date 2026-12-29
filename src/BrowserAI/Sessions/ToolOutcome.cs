// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Proxy;

namespace BrowserAI.Sessions;

/// <summary>What one of BrowserAI's own tools produced.</summary>
/// <param name="Text">What to tell the caller.</param>
/// <param name="IsError">Whether this is a refusal or a failure and not an answer.</param>
internal sealed record ToolOutcome(string Text, bool IsError)
{
    /// <summary>
    /// Told in the moment before the answer goes out: <see cref="Proxy.CallAnswer.GoesOut"/>.
    /// </summary>
    public Action<CallerConnection>? GoesOut { get; init; }

    /// <summary>
    /// Whether the call was refused for its arguments, before it wrote a row into the log of the
    /// session it names.
    /// </summary>
    public bool IsUnrecorded { get; init; }
}
