// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Sessions;

namespace BrowserAI.Runtime;

/// <summary>The times an install runs against, in one place so that a test can shorten them.</summary>
/// <remarks>
/// Upstream's own timeout per socket is not among them, because BrowserAI leaves it as it is; see
/// <see cref="BrowserProvisioner.UpstreamStallTimeout"/>.
/// </remarks>
internal sealed record ProvisioningTimers
{
    /// <summary>How long an install may write nothing at all under the browsers root before it is stopped.</summary>
    /// <remarks>
    /// <para>
    /// A cap on standing still and not on the total, because a total stops only a slow link that works. A
    /// download that has died is ended by upstream's own timeout long before this.
    /// </para>
    /// <para>
    /// It must stay above 470 seconds. Upstream has a lock of its own on the browsers root, and an installer
    /// that meets it waits that long without writing anything and then fails. BrowserAI never starts two
    /// installers over one root, but a BrowserAI of before that rule can still have one running there. The
    /// download is counted too, because it goes into
    /// <see cref="BrowserProvisioner.DownloadDirectoryName"/> inside the root (internals/facts/playwright-files.md).
    /// </para>
    /// </remarks>
    public TimeSpan StallCap { get; init; } = SessionTimes.ProvisioningStallCap;

    /// <summary>How long everything after the browser's own folder first appears may take: unpacking it, and the small helpers after it.</summary>
    /// <remarks>
    /// Upstream makes that folder when it starts to unpack. Generous, because the installer runs at low
    /// disk priority, and Windows may serve it only once in 500 ms while other programs keep the disk
    /// busy. Past the cap an incomplete browser is thrown away, so a cap that is too short would never let
    /// such a machine have one. An unpacking that stands still is ended by <see cref="StallCap"/>; this one
    /// is for an unpacking that never ends.
    /// </remarks>
    public TimeSpan ExtractionCap { get; init; } = SessionTimes.ProvisioningExtractionCap;

    /// <summary>How often a running install is looked at.</summary>
    public TimeSpan Poll { get; init; } = SessionTimes.ProvisioningPoll;

    /// <summary>The most time that counts for <see cref="StallCap"/> and <see cref="ExtractionCap"/> between two looks, however long it was.</summary>
    /// <remarks>
    /// The clock goes on while the computer sleeps and the installer does not, so without this the first
    /// look after a night would stop a working install.
    /// </remarks>
    public TimeSpan LongestLook { get; init; } = SessionTimes.ProvisioningLongestLook;

    /// <summary>How long after an install that failed the next one may start, so that an agent that keeps calling does not download again and again.</summary>
    public TimeSpan RetryPause { get; init; } = SessionTimes.ProvisioningRetryPause;

    /// <summary>The clock behind every time above and behind the wait between two looks, so that a test can drive both.</summary>
    /// <remarks>
    /// The caps look at the bytes on disk as well, so a test that replaces the clock replaces
    /// <see cref="BrowserProvisioner.WeighBrowsersRoot"/> too.
    /// </remarks>
    public TimeProvider Clock { get; init; } = TimeProvider.System;
}
