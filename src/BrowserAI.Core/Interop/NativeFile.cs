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
/// <para>
/// The lock has a handle of its own. A wait for a lock can be given an end only on a handle that was
/// opened for overlapped I/O, and the records are written through one that was not.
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

    /// <summary>What <c>LockFileEx</c> answers on an overlapped handle while somebody else has the lock.</summary>
    private const int ErrorIoPending = 997;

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

    /// <summary>Opens the handle that <see cref="TakeGate"/> locks, on the file that <paramref name="file"/> has open.</summary>
    /// <param name="file">What <see cref="OpenForLockedAppend"/> opened.</param>
    /// <returns>The handle. The caller owns it, and uses it for nothing else.</returns>
    /// <remarks>
    /// Opened by Windows and not by .NET, which ties every handle for overlapped I/O to its thread pool as it
    /// opens it. The pool would be told of each lock and would read the <c>OVERLAPPED</c> of it as one of its
    /// own, after this thread's stack no longer holds it (.NET 11.0.1, <c>SafeFileHandle.Windows.cs</c>).
    /// </remarks>
    public static SafeFileHandle OpenForTheGate(SafeFileHandle file)
    {
        var handle = ReOpenFile(file, NamedPipes.GenericWrite, (uint)(FileShare.Read | FileShare.Write), NamedPipes.FileFlagOverlapped);

        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();

            handle.Dispose();
            throw new IOException("Could not open the log file's write gate.", new Win32Exception(error));
        }

        return handle;
    }

    /// <summary>
    /// Takes the write lock on a log file, and waits for it no longer than <paramref name="patience"/>.
    /// <see cref="WriteGate.Taken"/> says whether it did. Dispose the claim to release it.
    /// </summary>
    /// <param name="handle">What <see cref="OpenForTheGate"/> opened.</param>
    /// <param name="patience">How long to wait for whoever has the lock.</param>
    /// <remarks>
    /// A writer reads the length, takes the time and writes under one claim, so the records stand in the
    /// order of their times. The wait is short, one write of a few hundred bytes, and the kernel releases
    /// the claim of a writer that dies. It does not release that of a writer that is suspended, by a
    /// debugger for one, so the wait has an end: every other BrowserAI would stand still with it.
    /// </remarks>
    public static WriteGate TakeGate(SafeFileHandle handle, TimeSpan patience) => new(handle, patience);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeFileHandle ReOpenFile(
        SafeFileHandle hOriginalFile,
        uint dwDesiredAccess,
        uint dwShareMode,
        uint dwFlagsAndAttributes);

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
    private static partial bool GetOverlappedResultEx(
        SafeFileHandle hFile,
        ref Overlapped lpOverlapped,
        out uint lpNumberOfBytesTransferred,
        uint dwMilliseconds,
        [MarshalAs(UnmanagedType.Bool)] bool bAlertable);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetOverlappedResult(
        SafeFileHandle hFile,
        ref Overlapped lpOverlapped,
        out uint lpNumberOfBytesTransferred,
        [MarshalAs(UnmanagedType.Bool)] bool bWait);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CancelIoEx(SafeFileHandle hFile, ref Overlapped lpOverlapped);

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

        /// <summary>
        /// The completion event. Zero here: the handle itself is waited on, which is enough because it never
        /// has more than one request open.
        /// </summary>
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

        /// <summary>Takes the lock, waiting for whoever holds it until <paramref name="patience"/> has passed.</summary>
        public WriteGate(SafeFileHandle handle, TimeSpan patience)
        {
            _handle = handle;

            var overlapped = default(Overlapped);
            overlapped.Offset = unchecked((uint)GateOffset);
            overlapped.OffsetHigh = unchecked((uint)(GateOffset >> 32));

            if (LockFileEx(handle, LockfileExclusiveLock, 0, 1, 0, ref overlapped))
            {
                Taken = true;
                return;
            }

            if (Marshal.GetLastPInvokeError() is var error and not ErrorIoPending)
            {
                throw new Win32Exception(error, "Could not take the log file's write gate.");
            }

            if (GetOverlappedResultEx(handle, ref overlapped, out _, (uint)patience.TotalMilliseconds, bAlertable: false))
            {
                Taken = true;
                return;
            }

            // The request is taken back, and Windows is waited for until it has let go of the OVERLAPPED, which
            // lies on this thread's stack. The lock can still have been granted just before that.
            _ = CancelIoEx(handle, ref overlapped);
            Taken = GetOverlappedResult(handle, ref overlapped, out _, bWait: true);
        }

        /// <summary>Whether this is the lock. If not, somebody else has it still, and nothing may be written.</summary>
        public bool Taken { get; }

        /// <summary>Releases the lock.</summary>
        public void Dispose()
        {
            if (Taken && !UnlockFile(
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
