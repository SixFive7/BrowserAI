// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace BrowserAI.Runtime;

/// <summary>
/// What a site can see of the person's Windows in their own browser and a session's browser
/// would otherwise answer differently: the size of their main monitor and their theme.
/// </summary>
/// <remarks>
/// <para>
/// <b>The maintainer's 253 a, 2026-12-28, in his words verbatim:</b> <i>"253*"</i>, for the
/// choice that read: <i>"The real screen size, light or dark like your Windows, and pop-ups
/// blocked as in a normal browser. Three settings when the browser starts. Screenshots turn
/// dark if your Windows is dark, unless the AI asks for light."</i> His requirement behind it
/// is of 2026-12-25: <i>"I would like the web servers to not see the difference."</i>
/// </para>
/// <para>
/// <b>Read each time a session's browser is about to be started, and kept nowhere.</b> It is
/// the person's machine and not the session's, so it is no setting of the session's record: a
/// theme changed at noon is what the next start has, and a resume is never held back over it.
/// </para>
/// </remarks>
/// <param name="Monitor">The main monitor in physical pixels, or <see langword="null"/> where there is none to read.</param>
/// <param name="Dark">Whether Windows shows apps in its dark theme.</param>
internal sealed record WindowsLook(ViewportSize? Monitor, bool Dark)
{
    /// <summary>Where Windows keeps the theme it shows apps in.</summary>
    private const string ThemeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    /// <summary>The value: 0 is dark, and anything else, and none at all, is light.</summary>
    /// <remarks>
    /// The one Chromium and Firefox read themselves for <c>prefers-color-scheme</c>, seen in both
    /// answering the page what it said here (measured 2026-12-28). <c>SystemUsesLightTheme</c>
    /// beside it is the taskbar's.
    /// </remarks>
    private const string ThemeValue = "AppsUseLightTheme";

    /// <summary>The theme as Playwright names it in a context's <c>colorScheme</c>.</summary>
    public string ColorScheme => Dark ? "dark" : "light";

    /// <summary>Reads both from Windows.</summary>
    /// <returns>What it said.</returns>
    public static WindowsLook Read()
    {
        using var theme = Registry.CurrentUser.OpenSubKey(ThemeKey);

        return new WindowsLook(
            MainMonitor.Size() is var (width, height) ? new ViewportSize(width, height) : null,
            theme?.GetValue(ThemeValue) is 0);
    }
}

/// <summary>What a session's log says of its browser's screen and theme.</summary>
internal static partial class WindowsLookLog
{
    /// <summary>Says what a browser that is about to start is told of the person's Windows.</summary>
    /// <param name="logger">The session's own logger.</param>
    /// <param name="look">What was read.</param>
    /// <param name="browser">The family, as upstream names it.</param>
    /// <param name="headed">Whether this launch has a window.</param>
    /// <param name="run">The launch's own settings: its page's size, or the device that brings one.</param>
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

    /// <summary>The screen and the theme a browser is started with.</summary>
    /// <param name="logger">The session's own logger.</param>
    /// <param name="theme">The theme.</param>
    /// <param name="monitor">The main monitor's size, or words for none.</param>
    /// <param name="screen">The screen a page is told, or words for who answers instead.</param>
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "Windows shows apps in its {Theme} theme and the main monitor is {Monitor}, so this browser starts with that theme. The screen its pages are told: {Screen}.")]
    private static partial void StartsWith(ILogger logger, string theme, string monitor, string screen);
}
