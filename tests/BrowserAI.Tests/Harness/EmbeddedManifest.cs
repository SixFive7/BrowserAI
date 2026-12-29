// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;
using System.Text;

namespace BrowserAI.Tests.Harness;

/// <summary>The <c>RT_MANIFEST</c> resource of a built binary, as text.</summary>
/// <remarks>
/// <para>
/// <c>TaskDialogIndirect</c> is only in version 6 of <c>comctl32</c>, which a process gets through
/// the <c>Microsoft.Windows.Common-Controls</c> dependency in its manifest. Without it the call
/// fails at run time and the app shows nothing. The manifest is read from the built file, because
/// <c>app.manifest</c> in the tree says nothing about what was embedded.
/// </para>
/// <para>
/// <c>LOAD_LIBRARY_AS_IMAGE_RESOURCE</c> maps the file for its resources only: nothing in it runs,
/// and it works on a binary for another architecture.
/// </para>
/// </remarks>
internal static partial class EmbeddedManifest
{
    private const int ManifestType = 24;

    /// <summary>The id that an executable's own manifest is written under.</summary>
    private const int ExecutableManifestId = 1;

    /// <summary>Map it for resources; do not relocate it and do not run it.</summary>
    private const uint LoadLibraryAsImageResource = 0x0000_0020;

    /// <summary>Do not call <c>DllMain</c> and do not resolve imports.</summary>
    private const uint LoadLibraryAsDatafileExclusive = 0x0000_0040;

    /// <summary>The manifest of a binary, or <see langword="null"/> when it has none.</summary>
    public static string? Of(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var module = LoadLibraryExW(path, 0, LoadLibraryAsImageResource | LoadLibraryAsDatafileExclusive);

        if (module == nint.Zero)
        {
            throw new InvalidOperationException(
                $"'{path}' could not be mapped for its resources: {Marshal.GetLastPInvokeError()}. "
                + "That is a file that is not there or is not a PE image, either of which is a defect rather than a reason to skip.");
        }

        try
        {
            var found = FindResourceW(module, ExecutableManifestId, ManifestType);

            if (found == nint.Zero)
            {
                return null;
            }

            var size = SizeofResource(module, found);
            var loaded = LoadResource(module, found);

            if (size is 0 || loaded == nint.Zero)
            {
                return null;
            }

            var bytes = LockResource(loaded);

            if (bytes == nint.Zero)
            {
                return null;
            }

            var copy = new byte[size];

            Marshal.Copy(bytes, copy, 0, (int)size);

            // A manifest is UTF-8 and may carry a BOM; both are ordinary.
            return Encoding.UTF8.GetString(copy).TrimStart('﻿');
        }
        finally
        {
            _ = FreeLibrary(module);
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "LoadLibraryExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint LoadLibraryExW(string fileName, nint file, uint flags);

    [LibraryImport("kernel32.dll", EntryPoint = "FindResourceW", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint FindResourceW(nint module, nint name, nint type);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint SizeofResource(nint module, nint resource);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint LoadResource(nint module, nint resource);

    [LibraryImport("kernel32.dll", SetLastError = false)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint LockResource(nint resourceData);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FreeLibrary(nint module);
}
