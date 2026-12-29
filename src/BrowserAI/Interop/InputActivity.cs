// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace BrowserAI.Interop;

/// <summary>
/// The four reads behind a visible session's input check: the window in front, the process that owns it, the
/// tick of the last keyboard or mouse input, and the tick now.
/// </summary>
/// <remarks>
/// <para>
/// These read state Windows keeps anyway. A keyboard or mouse hook would put BrowserAI on the input path, and
/// every input event on the PC would wait for it. One check is four reads however many visible sessions there
/// are: the caller compares the foreground window's owner with every session's browser in memory.
/// </para>
/// <para>
/// Both ticks are 32 bits and wrap to zero after 49.7 days, and the last-input tick can go back, because
/// <c>SendInput</c> supplies its own. Compare them as unsigned 32-bit differences against
/// <see cref="TickCount"/>, never against <c>GetTickCount64</c>.
/// </para>
/// </remarks>
internal static partial class InputActivity
{
    /// <summary>The window in front, or zero, which Windows answers while a window is losing activation. Zero means unknown.</summary>
    public static nint ForegroundWindow() => GetForegroundWindow();

    /// <summary>The thread that created a window, and the process that owns it. Both are zero when the window has gone.</summary>
    public static uint WindowThread(nint window, out int processId)
    {
        var thread = GetWindowThreadProcessId(window, out var owner);

        // A failed call leaves the out parameter as it was, which is whatever was on the stack.
        processId = thread is 0 ? 0 : unchecked((int)owner);

        return thread;
    }

    /// <summary>The tick of the last keyboard or mouse input in this process's Windows session; <see langword="false"/> when Windows did not answer.</summary>
    public static bool LastInput(out uint tick)
    {
        var info = new LastInputInfo { Size = (uint)Unsafe.SizeOf<LastInputInfo>() };

        if (!GetLastInputInfo(ref info))
        {
            tick = 0;
            return false;
        }

        tick = info.Time;
        return true;
    }

    /// <summary>The milliseconds since Windows started, in 32 bits.</summary>
    public static uint TickCount() => GetTickCount();

    // LASTINPUTINFO. Windows refuses the call unless the size is set first.
    // InteropLayoutTests holds the layout against Microsoft's metadata.
    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLastInputInfo(ref LastInputInfo plii);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial uint GetTickCount();
}
