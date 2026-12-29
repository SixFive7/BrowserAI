// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Updates;

namespace BrowserAI.Background;

/// <summary>The update core's holds, handed to the toasts before the core exists.</summary>
/// <remarks>
/// The two need each other: the core raises the toasts, and the ready toast reads the core's holds once
/// a second for its countdown. Until <see cref="Target"/> is set, nothing reads as held.
/// </remarks>
internal sealed class DeferredUpdateHolds : IUpdateHoldsReader
{
    public IUpdateHoldsReader? Target { get; set; }

    /// <inheritdoc />
    public Task<UpdateHoldSnapshot> ReadAsync() => Target?.ReadAsync() ?? Task.FromResult(UpdateHoldSnapshot.Nothing(TimeProvider.System.GetUtcNow()));

    /// <inheritdoc />
    public UpdateHoldSnapshot ReadCountdown() => Target?.ReadCountdown() ?? UpdateHoldSnapshot.Nothing(TimeProvider.System.GetUtcNow());
}
