// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Updates;

/// <summary>The update toasts' records.</summary>
internal static partial class UpdateToastsLog
{
    [LoggerMessage(EventId = 7101, Level = LogLevel.Information, Message = "Raised the update toast '{Tag}' (no banner: {Silent}).")]
    public static partial void Shown(ILogger logger, string tag, bool silent);

    [LoggerMessage(EventId = 7102, Level = LogLevel.Warning, Message = "Windows did not show the update toast '{Tag}'.")]
    public static partial void ShowThrew(ILogger logger, string tag, Exception failure);

    [LoggerMessage(EventId = 7103, Level = LogLevel.Warning, Message = "Windows did not remove the update toast '{Tag}'.")]
    public static partial void RemoveThrew(ILogger logger, string tag, Exception failure);

    [LoggerMessage(EventId = 7104, Level = LogLevel.Warning, Message = "A second of the ready toast's countdown failed.")]
    public static partial void UpdateThrew(ILogger logger, Exception failure);

    [LoggerMessage(EventId = 7105, Level = LogLevel.Warning, Message = "Windows refused update {Sequence} of the ready toast's countdown.")]
    public static partial void UpdateFailed(ILogger logger, uint sequence);

    [LoggerMessage(EventId = 7106, Level = LogLevel.Information, Message = "The ready toast for {Version} is gone, so its countdown stopped.")]
    public static partial void Gone(ILogger logger, string version);

    [LoggerMessage(EventId = 7107, Level = LogLevel.Information, Message = "{Version} no longer waits to install, so its ready toast was removed.")]
    public static partial void NoLongerWaiting(ILogger logger, string version);

    [LoggerMessage(EventId = 7108, Level = LogLevel.Warning, Message = "What holds the update could not be read for the ready toast.")]
    public static partial void ReadFailed(ILogger logger, Exception failure);

    [LoggerMessage(EventId = 7109, Level = LogLevel.Warning, Message = "The record of which update the person chose to wait for, or of what the ended relays need, could not be read, written or cleared.")]
    public static partial void MemoryFailed(ILogger logger, Exception failure);
}
