// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.App.Interop;
using Microsoft.Extensions.Logging;

namespace BrowserAI.App.Page;

/// <summary>
/// The page's desktop in the product. Every call opens something on the person's screen, so the
/// suite replaces this type.
/// </summary>
internal sealed class DesktopPageHost(ILogger logger) : IPageHost
{
    /// <inheritdoc />
    public Task<bool> OpenFolderAsync(string directory) => FolderWindow.OpenAsync(directory, ShellInterop.OpenInExplorer, logger);
}
