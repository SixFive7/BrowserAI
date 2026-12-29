// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The top-level windows, from <c>EnumWindows</c>. A message-only window is never among them,
/// because its parent is <c>HWND_MESSAGE</c>. So Chromium's <c>Chrome_MessageWindow</c> cannot
/// be found this way, and a test uses this to show it: a product that searched here would
/// always find nothing.
/// </summary>
internal static partial class TopLevelWindows
{
    private static readonly Lock Gate = new();
    private static List<nint>? _collecting;

    /// <summary>Every top-level window of this desktop.</summary>
    public static unsafe IReadOnlyList<nint> All()
    {
        lock (Gate)
        {
            var collected = new List<nint>();
            _collecting = collected;

            try
            {
                _ = EnumWindows((delegate* unmanaged<nint, nint, int>)&Collect, nint.Zero);
                return collected;
            }
            finally
            {
                _collecting = null;
            }
        }
    }

    /// <summary>
    /// The pid that owns a window, or zero. Windows open and close all the time, so a test about a
    /// browser's windows has to filter on this.
    /// </summary>
    public static int ProcessIdOf(nint window) =>
        GetWindowThreadProcessId(window, out var processId) is 0 ? 0 : (int)processId;

    /// <summary>A window's class name, or an empty string when it cannot be read.</summary>
    public static unsafe string ClassNameOf(nint window)
    {
        var buffer = new char[512];

        fixed (char* start = buffer)
        {
            var copied = GetClassNameW(window, start, buffer.Length);

            return copied <= 0 ? string.Empty : new string(buffer, 0, copied);
        }
    }

    /// <summary>
    /// Whether a window is visible. Every process with windows also owns invisible ones, for
    /// example of the input method.
    /// </summary>
    public static bool IsVisible(nint window) => IsWindowVisible(window);

    /// <summary>
    /// Asks a window to close. The message is posted and not sent, because a send would wait for
    /// the window's own code.
    /// </summary>
    public static bool Close(nint window) => PostMessageW(window, WmClose, nint.Zero, nint.Zero);

    /// <summary>
    /// Tells a window that the user signs out, as Windows does. Only for a window of a process
    /// that the test started.
    /// </summary>
    public static bool SayTheSessionIsEnding(nint window) => PostMessageW(window, WmEndSession, 1, nint.Zero);

    private const uint WmClose = 0x0010;

    private const uint WmEndSession = 0x0016;

    [UnmanagedCallersOnly]
    private static int Collect(nint window, nint parameter)
    {
        _collecting?.Add(window);
        return 1;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool EnumWindows(delegate* unmanaged<nint, nint, int> callback, nint parameter);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    private static unsafe partial int GetClassNameW(nint window, char* className, int maxCount);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint window);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint window, uint message, nint wParam, nint lParam);
}
