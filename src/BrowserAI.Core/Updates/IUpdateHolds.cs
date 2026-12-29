// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Updates;

/// <summary>
/// What the update toast reads: what holds the update, and nothing that installs it. A toast's
/// <i>Install now</i> opens the page, and only the page installs.
/// </summary>
internal interface IUpdateHoldsReader
{
    /// <summary>Reads what holds the downloaded update now, with each relay's conversation named from its client's own records.</summary>
    Task<UpdateHoldSnapshot> ReadAsync();

    /// <summary>
    /// The same from memory alone, with no conversation named. The ready toast's countdown reads it
    /// once a second for hours, so it may not read a client's files.
    /// </summary>
    UpdateHoldSnapshot ReadCountdown();
}

/// <summary>What the page's update view reads and acts on: what holds the update, and the person's <i>Install now</i>.</summary>
internal interface IUpdateHolds : IUpdateHoldsReader
{
    /// <summary>
    /// The person's <i>Install now</i>: every session is closed cleanly, every relay ends, and the
    /// update installs at once.
    /// </summary>
    /// <param name="version">The version the page showed, which must still be the one waiting.</param>
    /// <param name="cancellationToken">Ends the wait for the hand-over.</param>
    /// <returns><see langword="null"/> once the install has started, and otherwise why it did not, as one sentence.</returns>
    Task<string?> InstallNowAsync(string version, CancellationToken cancellationToken);

    /// <summary>
    /// Where the updates come from, whether the background asks there, and when it last did, from
    /// memory. <see cref="UpdateWatch.Unreported"/> makes the page say nothing about it.
    /// </summary>
    UpdateWatch Watch() => UpdateWatch.Unreported;
}
