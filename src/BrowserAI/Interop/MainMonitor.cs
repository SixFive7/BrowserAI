// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace BrowserAI.Interop;

/// <summary>The size of the person's main monitor, in physical pixels.</summary>
/// <remarks>
/// <para>
/// <b><c>EnumDisplaySettingsW</c> and not <c>GetSystemMetrics(SM_CXSCREEN)</c></b>, which
/// answers a process that has not declared itself aware of display scaling with the scaled
/// size, and the background has not. The mode of the display device is the same number for
/// every process
/// (<see href="https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-enumdisplaysettingsw">EnumDisplaySettingsW</see>).
/// </para>
/// <para>
/// <b>With no device named it answers for the display the calling thread runs on</b>, which
/// was the main monitor on a PC with three, measured 2026-12-28
/// ([kb](../../../internals/kb/chromium/fingerprinting.md#the-screen-the-theme-and-the-pop-ups-of-a-session----measured-2026-12-28)).
/// </para>
/// </remarks>
internal static partial class MainMonitor
{
    /// <summary><c>ENUM_CURRENT_SETTINGS</c>: the mode the display is in now.</summary>
    private const uint CurrentSettings = 0xFFFFFFFF;

    /// <summary><c>SM_REMOTESESSION</c>.</summary>
    private const int RemoteSession = 0x1000;

    /// <summary>Reads the size.</summary>
    /// <returns>
    /// It, or <see langword="null"/> where there is no monitor of a person's to read: in a
    /// remote session, whose display is a drawing on another machine, and where Windows answers
    /// nothing.
    /// </returns>
    public static (int Width, int Height)? Size()
    {
        if (GetSystemMetrics(RemoteSession) is not 0)
        {
            return null;
        }

        var mode = new DevMode { Size = (ushort)Unsafe.SizeOf<DevMode>() };

        return EnumDisplaySettingsW(null, CurrentSettings, ref mode) && mode is { Width: > 0 and <= int.MaxValue, Height: > 0 and <= int.MaxValue }
            ? ((int)mode.Width, (int)mode.Height)
            : null;
    }

    // DEVMODEW, of which three fields are read or set. Windows refuses the call unless the
    // size is set first. InteropLayoutTests holds the size and the three offsets against
    // Microsoft's metadata.
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private struct DevMode
    {
        [FieldOffset(68)]
        public ushort Size;

        [FieldOffset(172)]
        public uint Width;

        [FieldOffset(176)]
        public uint Height;
    }

    // System32 only, on every P/Invoke in this repository (CA5392).
    //
    // No SetLastError on either: neither page documents an error.
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int nIndex);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDisplaySettingsW(string? lpszDeviceName, uint iModeNum, ref DevMode lpDevMode);
}
