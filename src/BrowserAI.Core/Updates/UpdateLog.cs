// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Updates;

/// <summary>
/// The records of Velopack's startup, of the install, and of clearing away old live markers. The
/// background's own update records are in <see cref="BackgroundUpdateLog"/>.
/// </summary>
internal static partial class UpdateLog
{
    /// <summary>What Velopack said.</summary>
    [LoggerMessage(
        EventId = 15,
        Level = LogLevel.Debug,
        Message = "velopack: {Message}")]
    public static partial void Velopack(ILogger logger, string message);

    /// <summary>A problem Velopack reported.</summary>
    [LoggerMessage(
        EventId = 16,
        Level = LogLevel.Warning,
        Message = "velopack: {Message}")]
    public static partial void VelopackProblem(ILogger logger, string message, Exception? failure);

    /// <summary>The install root, the channel and the versions of this install.</summary>
    /// <remarks>
    /// Both versions are logged because they come from two places, <c>vpk</c>'s manifest and MinVer's
    /// assembly attribute. An install in which they differ downloads for ever the version it already
    /// runs.
    /// </remarks>
    [LoggerMessage(
        EventId = 17,
        Level = LogLevel.Information,
        Message = "Installed at {RootAppDir}. channel={Channel} manifestVersion={ManifestVersion} assemblyVersion={AssemblyVersion}")]
    public static partial void Installed(ILogger logger, string rootAppDir, string channel, string manifestVersion, string assemblyVersion);

    /// <summary>
    /// One clearing of the live-marker folder, on one line. A <c>reclaimed=</c> that keeps growing is an
    /// install that keeps being killed from outside, and an <c>undetermined=</c> above zero is a
    /// problem with permissions.
    /// </summary>
    [LoggerMessage(
        EventId = 18,
        Level = LogLevel.Debug,
        Message = "live-marker reclaim: {Summary}")]
    public static partial void ReclaimedLiveMarkers(ILogger logger, string summary);

    /// <summary>Another process holds the gate, so it is walking the same folder and nothing is missed here.</summary>
    [LoggerMessage(
        EventId = 19,
        Level = LogLevel.Debug,
        Message = "Another process holds {Mutex} and is reclaiming live markers; this one skipped instead of waiting.")]
    public static partial void LiveMarkerReclaimSkipped(ILogger logger, string mutex);

    [LoggerMessage(
        EventId = 20,
        Level = LogLevel.Warning,
        Message = "Could not reclaim stale live-instance markers under {Directory}. Nothing was removed; BrowserAI is unaffected and the next pass tries again.")]
    public static partial void CouldNotReclaimLiveMarkers(ILogger logger, string directory, Exception failure);

    // ProxyLogTests reads this line. Builds up to 1.1.0 wrote these ids for other events, and a saved
    // query over an old log still finds them, so none may be taken again.
    //
    // RETIRED-EVENT-IDS: 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 21
}
