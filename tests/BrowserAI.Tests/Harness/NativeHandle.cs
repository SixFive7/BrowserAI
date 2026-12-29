// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Asks whether a raw handle that another process duplicated into this one is still open, and
/// closes it.
/// </summary>
/// <remarks>
/// A raw handle and not a <c>SafeHandle</c>. The test about a client that is gone has to show that
/// this process still holds the write end of BrowserAI's stdin. Only Windows can say that: a
/// <c>SafeHandle</c> only knows about its own object.
/// </remarks>
internal static partial class NativeHandle
{
    /// <summary>Whether Windows still knows this handle in this process.</summary>
    public static bool IsValid(nint handle) => handle != nint.Zero && GetHandleInformation(handle, out _);

    public static void Close(nint handle)
    {
        if (handle != nint.Zero)
        {
            _ = CloseHandle(handle);
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetHandleInformation(nint hObject, out uint lpdwFlags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint hObject);
}
