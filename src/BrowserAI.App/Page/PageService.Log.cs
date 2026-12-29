// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.App.Page;

/// <summary>The page's log messages.</summary>
internal sealed partial class PageService
{
    private static partial class PageServiceLog
    {
        [LoggerMessage(EventId = 7011, Level = LogLevel.Information, Message = "The page listener on port {Port} stopped with the background.")]
        public static partial void Stopped(ILogger logger, int port);

        [LoggerMessage(EventId = 7012, Level = LogLevel.Information, Message = "The page asked for '{Action}'.")]
        public static partial void Action(ILogger logger, string action);

        [LoggerMessage(EventId = 7014, Level = LogLevel.Warning, Message = "What holds the update could not be read for the page.")]
        public static partial void HoldsUnread(ILogger logger, Exception failure);

        [LoggerMessage(EventId = 7015, Level = LogLevel.Warning, Message = "The page's watch could not read the sessions, so it reads them again a second later.")]
        public static partial void SessionsUnpeeked(ILogger logger, Exception failure);

        [LoggerMessage(EventId = 7016, Level = LogLevel.Warning, Message = "The session folders could not be measured for the page, so it shows the last measurement.")]
        public static partial void FoldersUnmeasured(ILogger logger, Exception failure);

        [LoggerMessage(EventId = 7017, Level = LogLevel.Warning, Message = "Where the updates come from could not be read for the page, so it says nothing about them.")]
        public static partial void WatchUnread(ILogger logger, Exception failure);

        [LoggerMessage(EventId = 7018, Level = LogLevel.Warning, Message = "The page's last port could not be read, so its listener takes a port Windows picks.")]
        public static partial void MemoryUnread(ILogger logger, Exception failure);

        [LoggerMessage(EventId = 7023, Level = LogLevel.Warning, Message = "The page's last port was not read within {Seconds} seconds, so its listener takes a port Windows picks.")]
        public static partial void MemorySlow(ILogger logger, double seconds);

        [LoggerMessage(EventId = 7019, Level = LogLevel.Warning, Message = "The page's port could not be written down, so the next background may listen on another port, where a browser asks again before opening BrowserAI.")]
        public static partial void MemoryUnwritten(ILogger logger, Exception failure);

        [LoggerMessage(EventId = 7020, Level = LogLevel.Warning, Message = "What BrowserAI's processes use could not be read for the page, so it shows the last reading.")]
        public static partial void UsageUnread(ILogger logger, Exception failure);

        [LoggerMessage(EventId = 7022, Level = LogLevel.Warning, Message = "The after-update notice's record could not be written, so the next start may not know whether the notice was seen.")]
        public static partial void NoticeUnwritten(ILogger logger, Exception failure);
    }
}
