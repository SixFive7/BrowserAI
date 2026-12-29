// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;

namespace BrowserAI.Interop;

/// <summary>
/// The message-only windows that Chromium publishes for its own single-instance logic. Their titles tie a
/// running browser to its profile directory.
/// </summary>
/// <remarks>
/// <para>
/// This only answers which directory; <see cref="BrowserProcesses"/> decides which processes are BrowserAI's,
/// by full image path. When the answer here is empty, the sweep does not kill.
/// </para>
/// <para>
/// The titles rest on undocumented behaviour. These windows have no caption, so by its documentation
/// <c>GetWindowTextW</c> returns nothing for them. In fact it reads the name the kernel keeps and sends no
/// message, so a hung or suspended owner cannot block it. <see cref="InternalWindowText"/> is the documented
/// way to the same name and the fallback for the day <c>GetWindowTextW</c> follows its documentation.
/// internals/facts/windows.md says how to check it.
/// </para>
/// <para>
/// Never use <c>SendMessageTimeoutW(WM_GETTEXT)</c> here: a hung browser, which is what the sweep looks for,
/// answers it with nothing or makes it wait out its timeout. <c>SMTO_ABORTIFHUNG</c> does not end it early.
/// </para>
/// </remarks>
internal static partial class MessageWindows
{
    /// <summary>The window class of Chromium's <c>ProcessSingleton</c>.</summary>
    /// <remarks>
    /// The class alone proves nothing: Chromium has other windows of it, every Electron app has some, and any
    /// program can register the name. The title has to match too, and ownership is decided elsewhere.
    /// </remarks>
    public const string ChromiumSingletonClass = "Chrome_MessageWindow";

    /// <summary>How many times the walk restarts before it reports itself truncated.</summary>
    /// <remarks>A window that dies between two steps forces a restart, which is normal while browsers exit.</remarks>
    public const int RestartBudget = 5;

    /// <summary>What Windows answers when the window to go on from has gone.</summary>
    public const int ErrorInvalidWindowHandle = 1400;

    private const int MaximumTitleLength = 32768;

    // HWND_MESSAGE: the message-only windows of this window station and desktop. A sweep in session 0 would
    // therefore find nothing and call that success; it has to run in the person's session.
    private static readonly nint HwndMessage = -3;

    /// <summary>Every message-only window of one class, with the process that owns it.</summary>
    /// <param name="className">
    /// The class to walk. Windows returns no message-only window at all without one, and neither
    /// <c>EnumChildWindows(HWND_MESSAGE, ...)</c> nor <c>EnumWindows</c> finds them.
    /// </param>
    /// <returns>The windows, and whether the walk had to restart.</returns>
    public static MessageWindowWalk Walk(string className)
    {
        ArgumentException.ThrowIfNullOrEmpty(className);

        return Walk(previous => Next(className, previous));
    }

    /// <summary>The walk itself, over what <paramref name="next"/> answers. Only a test gives another one than <see cref="Next"/>.</summary>
    /// <param name="next">The window behind the one it is given, or the first one for zero, with the last error of that question.</param>
    /// <returns>The windows, and whether the walk had to restart.</returns>
    public static MessageWindowWalk Walk(Func<nint, (nint Window, int Error)> next)
    {
        ArgumentNullException.ThrowIfNull(next);

        for (var attempt = 0; attempt <= RestartBudget; attempt++)
        {
            var windows = new List<MessageWindow>();
            var previous = nint.Zero;
            bool restart;

            while (true)
            {
                var (window, error) = next(previous);

                if (window == nint.Zero)
                {
                    // Null with last error 0 is the end of the list. Null with ERROR_INVALID_WINDOW_HANDLE means that
                    // `previous` was destroyed, and the list would be short exactly when browsers are exiting.
                    restart = error is ErrorInvalidWindowHandle;
                    break;
                }

                windows.Add(new MessageWindow(window, ProcessIdOf(window)));
                previous = window;
            }

            if (!restart)
            {
                return new MessageWindowWalk(windows, attempt, Truncated: false);
            }
        }

        return new MessageWindowWalk([], RestartBudget, Truncated: true);
    }

    /// <summary>One step of the walk: the message-only window of a class behind another one, and the last error of the question.</summary>
    /// <param name="className">The window class.</param>
    /// <param name="previous">The window to go on from, or zero for the first one.</param>
    /// <returns>The window, or zero at the end of the list and when <paramref name="previous"/> has gone.</returns>
    public static (nint Window, int Error) Next(string className, nint previous)
    {
        var window = FindWindowExW(HwndMessage, previous, className, null);

        return (window, Marshal.GetLastPInvokeError());
    }

    /// <summary>The window of a class that has exactly this title, or zero.</summary>
    /// <remarks>It cannot return a profile the caller did not name, which <see cref="Walk(string)"/> can.</remarks>
    /// <param name="className">The window class.</param>
    /// <param name="title">The title. Windows ignores its case.</param>
    /// <returns>The window handle, or <see cref="nint.Zero"/>.</returns>
    public static nint FindExactly(string className, string title)
    {
        ArgumentException.ThrowIfNullOrEmpty(className);
        ArgumentNullException.ThrowIfNull(title);

        return FindWindowExW(HwndMessage, nint.Zero, className, title);
    }

    /// <summary>The pid of the process that owns a window, or zero when the window has gone.</summary>
    public static int ProcessIdOf(nint window) =>
        GetWindowThreadProcessId(window, out var processId) is 0 ? 0 : (int)processId;

    /// <summary>The window's title as <c>GetWindowTextW</c> reads it, or an empty string for a nameless or dead window.</summary>
    /// <remarks>
    /// A title longer than <see cref="MaximumTitleLength"/> is cut without a word. That is safe, because the title is
    /// only used to find a directory and test its lock, and a cut path fails that test.
    /// </remarks>
    public static unsafe string WindowText(nint window)
    {
        // Skips the nameless windows, which are most of them, before any allocation.
        var length = GetWindowTextLengthW(window);

        if (length <= 0)
        {
            return string.Empty;
        }

        var buffer = new char[Math.Min(length, MaximumTitleLength) + 1];

        fixed (char* start = buffer)
        {
            var copied = GetWindowTextW(window, start, buffer.Length);

            return copied <= 0 ? string.Empty : new string(buffer, 0, copied);
        }
    }

    /// <summary>The same title through <c>InternalGetWindowText</c>, or an empty string.</summary>
    /// <remarks>Separate from <see cref="TitleOf"/>, so that the tests can compare the two APIs on every window.</remarks>
    public static unsafe string InternalWindowText(nint window)
    {
        var length = GetWindowTextLengthW(window);
        var buffer = new char[Math.Min(length <= 0 ? 260 : length, MaximumTitleLength) + 1];

        fixed (char* start = buffer)
        {
            var copied = InternalGetWindowText(window, start, buffer.Length);

            return copied <= 0 ? string.Empty : new string(buffer, 0, copied);
        }
    }

    /// <summary>The window's title, or <see langword="null"/> when both reads came back empty; the sweep then leaves its process alone.</summary>
    public static string? TitleOf(nint window)
    {
        var documented = WindowText(window);

        if (documented.Length is not 0)
        {
            return documented;
        }

        var fallback = InternalWindowText(window);

        return fallback.Length is 0 ? null : fallback;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowExW(nint hWndParent, nint hWndChildAfter, string lpszClass, string? lpszWindow);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial int GetWindowTextLengthW(nint hWnd);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static unsafe partial int GetWindowTextW(nint hWnd, char* lpString, int nMaxCount);

    /// <summary>Reads the name the kernel keeps of a window without sending it a message.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static unsafe partial int InternalGetWindowText(nint hWnd, char* pString, int cchMaxCount);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);
}

/// <summary>One message-only window, and the process that owns it.</summary>
/// <param name="Handle">Its <c>HWND</c>.</param>
/// <param name="ProcessId">The owning pid, or zero if it had already gone.</param>
internal sealed record MessageWindow(nint Handle, int ProcessId);

/// <summary>What one walk of the message-only windows of a class found.</summary>
/// <param name="Windows">Every window of that class, in walk order.</param>
/// <param name="Restarts">How many times a destroyed window forced a restart.</param>
/// <param name="Truncated">Whether the walk gave up. The sweep has to report that, or it names fewer strays than there are.</param>
internal sealed record MessageWindowWalk(IReadOnlyList<MessageWindow> Windows, int Restarts, bool Truncated);
