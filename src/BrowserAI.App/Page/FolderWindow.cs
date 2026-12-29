// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.App.Interop;
using Microsoft.Extensions.Logging;

namespace BrowserAI.App.Page;

/// <summary>Opens a folder that somebody chose on the page. The page has its answer by then, so what goes wrong is a line in the log.</summary>
internal static partial class FolderWindow
{
    /// <summary>Opens one folder on a thread of the shell's kind. It never faults.</summary>
    /// <param name="directory">The folder.</param>
    /// <param name="explorer">Opens it and says whether Explorer took it.</param>
    /// <param name="logger">Where a folder that did not open is written down.</param>
    public static async Task OpenAsync(string directory, Func<string, bool> explorer, ILogger logger)
    {
        try
        {
            if (!await ShellInterop.OnAShellThreadAsync(() => explorer(directory), "the page's Explorer").ConfigureAwait(false))
            {
                FolderWindowLog.NotOpened(logger, directory);
            }
        }
#pragma warning disable CA1031 // Nobody waits for this call: whatever failed here is a line in the log.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            FolderWindowLog.Failed(logger, failure);
        }
    }

    private static partial class FolderWindowLog
    {
        [LoggerMessage(EventId = 7021, Level = LogLevel.Warning, Message = "Something the page asked the desktop for threw, and nothing else was affected.")]
        public static partial void Failed(ILogger logger, Exception failure);

        [LoggerMessage(EventId = 7024, Level = LogLevel.Warning, Message = "Explorer did not open {Folder}, which was chosen on the page.")]
        public static partial void NotOpened(ILogger logger, string folder);
    }
}
