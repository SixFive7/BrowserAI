// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>What one sweep of the index did.</summary>
internal sealed record SessionIndexSweep
{
    /// <summary>How many entries were followed.</summary>
    public required int Followed { get; init; }

    /// <summary>The entries that were removed, with the reason on each.</summary>
    public required IReadOnlyList<SessionIndexEntry> Removed { get; init; }

    /// <summary>The entries that stayed.</summary>
    public required IReadOnlyList<SessionIndexEntry> Kept { get; init; }

    /// <summary>How many leftover temporary files were removed.</summary>
    public int LitterRemoved { get; init; }
}
