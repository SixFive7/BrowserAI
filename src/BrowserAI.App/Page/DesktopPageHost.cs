// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.App.Interop;
using Microsoft.Extensions.Logging;

namespace BrowserAI.App.Page;

/// <summary>
/// The page's desktop in the product. Every call opens something on the person's screen, so the
/// suite replaces this type.
/// </summary>
internal sealed partial class DesktopPageHost(ILogger logger) : IPageHost
{
    /// <inheritdoc />
    public void OpenFolder(string directory) =>
        _ = ShellInterop.OnAShellThreadAsync(() => ShellInterop.OpenInExplorer(directory), "the page's Explorer").ContinueWith(
            opened => DesktopLog.Failed(logger, opened.Exception!),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);

    private static partial class DesktopLog
    {
        [LoggerMessage(EventId = 7021, Level = LogLevel.Warning, Message = "Something the page asked the desktop for threw, and nothing else was affected.")]
        public static partial void Failed(ILogger logger, Exception failure);
    }
}
