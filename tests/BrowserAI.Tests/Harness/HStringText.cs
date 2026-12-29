// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;
using BrowserAI.Interop;

namespace BrowserAI.Tests.Harness;

/// <summary>Reads the text of an <c>HSTRING</c> that Windows answers. The product only makes them.</summary>
internal static partial class HStringText
{
    /// <summary>The text of an <c>HSTRING</c> the caller owns. The <c>HSTRING</c> is freed.</summary>
    public static string Take(nint value)
    {
        try
        {
            var characters = WindowsGetStringRawBuffer(value, out var length);

            return length is 0 ? string.Empty : Marshal.PtrToStringUni(characters, (int)length);
        }
        finally
        {
            _ = ToastInterop.WindowsDeleteString(value);
        }
    }

    /// <summary>
    /// The characters an <c>HSTRING</c> holds, not copied: valid only while the <c>HSTRING</c> lives.
    /// The length is in UTF-16 code units.
    /// </summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("combase.dll", EntryPoint = "WindowsGetStringRawBuffer", SetLastError = false)]
    private static partial nint WindowsGetStringRawBuffer(nint value, out uint length);
}
