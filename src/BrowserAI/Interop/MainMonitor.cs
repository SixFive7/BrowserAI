// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace BrowserAI.Interop;

/// <summary>The size of the person's main monitor, in physical pixels.</summary>
/// <remarks>
/// <c>GetSystemMetrics(SM_CXSCREEN)</c> does not serve here: it answers the scaled size to a process that is not
/// aware of display scaling, and the background is not. <c>EnumDisplaySettingsW</c> answers every process the
/// same. With no device named it answers for the display the calling thread runs on, which was the main
/// monitor on a PC with three (internals/kb/chromium/fingerprinting.md).
/// </remarks>
internal static partial class MainMonitor
{
    /// <summary><c>ENUM_CURRENT_SETTINGS</c>: the mode the display is in now.</summary>
    private const uint CurrentSettings = 0xFFFFFFFF;

    /// <summary><c>SM_REMOTESESSION</c>.</summary>
    private const int RemoteSession = 0x1000;

    /// <summary>
    /// The size, or <see langword="null"/> when Windows does not answer or in a remote session, whose display is a
    /// drawing on another machine.
    /// </summary>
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

    // DEVMODEW. Windows refuses the call unless the size is set first. InteropLayoutTests holds the
    // size and the three offsets against Microsoft's metadata.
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

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int nIndex);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDisplaySettingsW(string? lpszDeviceName, uint iModeNum, ref DevMode lpDevMode);
}
