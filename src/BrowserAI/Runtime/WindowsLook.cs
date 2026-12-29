// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security;
using BrowserAI.Interop;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace BrowserAI.Runtime;

/// <summary>
/// What a site can see of the person's Windows in their own browser: the size of the main monitor
/// and the theme.
/// </summary>
/// <remarks>
/// Read each time a browser is about to start and stored nowhere, because it belongs to the machine
/// and not to the session.
/// </remarks>
/// <param name="Monitor">
/// The main monitor in physical pixels, or <c>null</c> where there is none to read.
/// </param>
/// <param name="Dark">Whether Windows shows apps in its dark theme.</param>
internal sealed record WindowsLook(ViewportSize? Monitor, bool Dark)
{
    private const string ThemeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    /// <summary>0 is dark; anything else, and no value at all, is light.</summary>
    /// <remarks>
    /// Chromium and Firefox read this value themselves for <c>prefers-color-scheme</c>.
    /// <c>SystemUsesLightTheme</c> beside it is the taskbar's.
    /// </remarks>
    private const string ThemeValue = "AppsUseLightTheme";

    /// <summary>The theme as Playwright names it in a context's <c>colorScheme</c>.</summary>
    public string ColorScheme => Dark ? "dark" : "light";

    public static WindowsLook Read() =>
        new(MainMonitor.Size() is var (width, height) ? new ViewportSize(width, height) : null, IsDark(ThemeKey));

    /// <summary>
    /// Whether a key of this user says dark. One that is not there, or that Windows does not let this
    /// account read, says light, as Windows does: no session may fail to open over a theme.
    /// </summary>
    internal static bool IsDark(string key)
    {
        try
        {
            using var theme = Registry.CurrentUser.OpenSubKey(key);

            return theme?.GetValue(ThemeValue) is 0;
        }
        catch (Exception failure) when (failure is SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }
}

/// <summary>What a session's log says of its browser's screen and theme.</summary>
internal static partial class WindowsLookLog
{
    /// <summary>
    /// Says what a browser that is about to start is told of the person's Windows.
    /// </summary>
    public static void Starting(ILogger logger, WindowsLook look, string browser, bool headed, RunOptions run)
    {
        if (!logger.IsEnabled(LogLevel.Information))
        {
            return;
        }

        var screen = run.Device is { } device
            ? $"the {device}'s, which the session acts as"
            : BrowserConfiguration.ScreenFor(browser, headed, run.Viewport, look.Monitor)?.ToString()
                ?? (BrowserConfiguration.IsFirefox(browser) ? "whatever Firefox reads from Windows itself" : $"{run.Viewport}, the page's own size");

        var theme = look.ColorScheme;
        var monitor = look.Monitor?.ToString() ?? "not one that can be read";

        StartsWith(logger, theme, monitor, screen);
    }

    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "Windows shows apps in its {Theme} theme and the main monitor is {Monitor}, so this browser starts with that theme. The screen its pages are told: {Screen}.")]
    private static partial void StartsWith(ILogger logger, string theme, string monitor, string screen);
}
