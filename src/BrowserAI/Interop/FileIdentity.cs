// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using static BrowserAI.Interop.Kernel32;

namespace BrowserAI.Interop;

/// <summary>Which file or folder stands at a path: its volume, and the number the file system gave it there.</summary>
/// <remarks>
/// A path can hold another folder a moment later, because a person moves one away and puts one in its place. A file keeps
/// its number when a folder above it is moved, and a copy gets one of its own. An answer about a path is old as soon as
/// it is given; <see cref="Hold"/> is what makes one last.
/// </remarks>
internal static partial class FileIdentity
{
    // CreateFileW without any access: that is enough to ask, and no other program's share mode refuses it.
    private const uint NoAccess = 0;
    private const uint FileShareAll = FileShareReadAndWrite | 0x00000004;

    // Without FILE_SHARE_DELETE Windows moves no folder that is open. A handle without any access would not count for that.
    private const uint FileListDirectory = 0x00000001;
    private const uint FileShareReadAndWrite = 0x00000001 | 0x00000002;

    private const uint OpenExisting = 3;

    // Without it CreateFileW refuses a folder.
    private const uint FileFlagBackupSemantics = 0x02000000;

    /// <summary>The identity of what is at a path now, to compare with another answer of this method and for nothing else.</summary>
    /// <param name="path">A file or a folder on a local volume.</param>
    /// <returns>The identity, or an empty text when nothing is there or Windows does not say it.</returns>
    public static string Of(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        using var handle = CreateFileW(path, NoAccess, FileShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);

        return Of(handle);
    }

    /// <summary>The identity of what a handle is open on.</summary>
    /// <param name="handle">The handle. One that is invalid is open on nothing.</param>
    /// <returns>As for <see cref="Of(string)"/>.</returns>
    public static string Of(SafeFileHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);

        return !handle.IsInvalid && GetFileInformationByHandle(handle, out var about)
            ? string.Create(CultureInfo.InvariantCulture, $"{about.VolumeSerialNumber:x8}-{about.FileIndexHigh:x8}{about.FileIndexLow:x8}")
            : string.Empty;
    }

    /// <summary>
    /// Opens a folder so that nobody moves or deletes it, or moves a folder above it, until the handle is let go. What is in
    /// it can be read, written and deleted meanwhile.
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <param name="refusal">Windows' code for why it refused. It says nothing when the handle is valid.</param>
    /// <returns>The handle, which is invalid when Windows refused.</returns>
    public static SafeFileHandle Hold(string folder, out int refusal)
    {
        ArgumentNullException.ThrowIfNull(folder);

        var held = CreateFileW(folder, FileListDirectory, FileShareReadAndWrite, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);

        refusal = Marshal.GetLastPInvokeError();

        return held;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(SafeFileHandle hFile, out ByHandleFileInformation lpFileInformation);

    /// <summary><c>BY_HANDLE_FILE_INFORMATION</c>. Each time in it is two halves, because it begins on a multiple of four bytes and not of eight.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }
}
