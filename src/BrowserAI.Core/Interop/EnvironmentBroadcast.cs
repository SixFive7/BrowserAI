// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;

namespace BrowserAI.Interop;

/// <summary>Tells every top-level window that the user's environment changed.</summary>
/// <remarks>
/// <para>
/// Writing an environment value to the registry changes no running program. <c>WM_SETTINGCHANGE</c>
/// with the string <c>Environment</c> is the documented way to publish it, and the shell acts on
/// it. A program that ignores it keeps its old environment, and so does everything it starts.
/// </para>
/// <para>
/// Each window gets the message in turn, and the installer's hooks run under Velopack's timeout, 15
/// seconds for the update hook. So a hung window is skipped, and no other window gets more than
/// <see cref="PerWindowBound"/>.
/// </para>
/// </remarks>
internal static partial class EnvironmentBroadcast
{
    private const nint BroadcastWindow = 0xFFFF;
    private const uint SettingChange = 0x001A;
    private const uint AbortIfHung = 0x0002;

    /// <summary>The most one window may take to handle the message, in milliseconds.</summary>
    private const uint PerWindowBound = 1000;

    /// <summary>Broadcasts the change, and answers whether it was sent.</summary>
    public static bool Announce() =>
        SendMessageTimeoutW(BroadcastWindow, SettingChange, 0, "Environment", AbortIfHung, PerWindowBound, out _) != 0;

    // System32 only, on every P/Invoke in this repository (CA5392).
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint SendMessageTimeoutW(
        nint hWnd,
        uint msg,
        nuint wParam,
        string lParam,
        uint fuFlags,
        uint uTimeout,
        out nuint lpdwResult);
}
