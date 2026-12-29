// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Interop;

/// <summary>
/// Opens a log file for many processes at once, and takes the lock under which one of them at a
/// time appends to it.
/// </summary>
/// <remarks>
/// <para>
/// Never use <c>FileMode.Append</c> for a shared file: .NET looks for the end once, at the open,
/// and then keeps its own position, so two writers overwrite each other's records and every write
/// reports success.
/// </para>
/// <para>
/// A file lock and not a named semaphore, because the kernel releases it however its holder dies. A
/// semaphore keeps the count of a crashed writer, and every other BrowserAI would wait until the
/// next restart of the computer.
/// </para>
/// <para>
/// The locked byte lies beyond any possible end of the file. Windows enforces a byte lock against
/// reads too, so a lock on the content would keep people from reading the log.
/// </para>
/// </remarks>
internal static partial class NativeFile
{
    /// <summary>
    /// The byte the lock is taken on: past the largest offset a file can have, so that it never covers
    /// a record.
    /// </summary>
    private const long GateOffset = long.MaxValue;

    private const uint LockfileExclusiveLock = 0x00000002;

    /// <summary>Opens or creates a log file for appending under <see cref="TakeGate"/>.</summary>
    /// <param name="path">The file.</param>
    /// <param name="shareDelete">
    /// Whether others may delete or rename the file while this handle is open. With it, writes after a
    /// deletion succeed and are lost; without it, nobody can delete the file while any handle is open.
    /// </param>
    /// <returns>The handle. The caller owns it.</returns>
    /// <remarks>
    /// Opened for writing and not for appending only, because <c>LockFileEx</c> refuses an append-only
    /// handle.
    /// </remarks>
    public static SafeFileHandle OpenForLockedAppend(string path, bool shareDelete) =>
        File.OpenHandle(
            path,
            FileMode.OpenOrCreate,
            FileAccess.Write,
            shareDelete
                ? FileShare.Read | FileShare.Write | FileShare.Delete
                : FileShare.Read | FileShare.Write);

    /// <summary>Takes the write lock on a log file, waiting for it. Dispose the claim to release it.</summary>
    /// <remarks>
    /// <para>
    /// A writer reads the length, takes the time and writes under one claim, so the records stand in
    /// the order of their times. The wait is short, one write of a few hundred bytes, and the kernel
    /// releases the claim of a writer that dies.
    /// </para>
    /// <para>
    /// <c>LockFileEx</c> waits. <c>LockFile</c> and <see cref="FileStream"/>'s <c>Lock</c> fail at once
    /// when somebody holds the lock.
    /// </para>
    /// </remarks>
    public static WriteGate TakeGate(SafeFileHandle handle) => new(handle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool LockFileEx(
        SafeFileHandle hFile,
        uint dwFlags,
        uint dwReserved,
        uint nNumberOfBytesToLockLow,
        uint nNumberOfBytesToLockHigh,
        ref Overlapped lpOverlapped);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnlockFile(
        SafeFileHandle hFile,
        uint dwFileOffsetLow,
        uint dwFileOffsetHigh,
        uint nNumberOfBytesToUnlockLow,
        uint nNumberOfBytesToUnlockHigh);

    /// <summary><c>OVERLAPPED</c>, for the offset of the locked byte only.</summary>
    /// <remarks>
    /// Written by hand, because <c>LibraryImport</c> takes the framework's
    /// <see cref="NativeOverlapped"/> only with runtime marshalling switched off for the whole assembly.
    /// <c>InteropLayoutTests</c> checks it against Microsoft's metadata.
    /// </remarks>
    [StructLayout(LayoutKind.Sequential)]
    private struct Overlapped
    {
        /// <summary>Reserved; the status, when Windows uses it.</summary>
        public nuint Internal;

        /// <summary>Reserved; the byte count, when Windows uses it.</summary>
        public nuint InternalHigh;

        /// <summary>The low half of the offset the operation applies to.</summary>
        public uint Offset;

        /// <summary>The high half of that offset.</summary>
        public uint OffsetHigh;

        /// <summary>The completion event. Zero here: the handle is synchronous.</summary>
        public nint EventHandle;
    }

    /// <summary>One held write lock.</summary>
    /// <remarks>
    /// A <see langword="ref"/> struct, so that it cannot outlive the <c>using</c> that took it, or be
    /// released on another thread.
    /// </remarks>
    internal readonly ref struct WriteGate
    {
        private readonly SafeFileHandle _handle;

        /// <summary>Takes the lock, waiting for whoever holds it.</summary>
        public WriteGate(SafeFileHandle handle)
        {
            _handle = handle;

            var overlapped = default(Overlapped);
            overlapped.Offset = unchecked((uint)GateOffset);
            overlapped.OffsetHigh = unchecked((uint)(GateOffset >> 32));

            if (!LockFileEx(handle, LockfileExclusiveLock, 0, 1, 0, ref overlapped))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not take the log file's write gate.");
            }
        }

        /// <summary>Releases the lock.</summary>
        public void Dispose()
        {
            if (!UnlockFile(
                _handle,
                unchecked((uint)GateOffset),
                unchecked((uint)(GateOffset >> 32)),
                1,
                0))
            {
                // Never swallowed: a lock that was not released stalls every other BrowserAI at its next record.
                // The caller closes the handle on this exception, which does release it.
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not release the log file's write gate.");
            }
        }
    }
}
