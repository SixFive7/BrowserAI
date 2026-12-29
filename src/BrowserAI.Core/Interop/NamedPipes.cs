// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Interop;

/// <summary>
/// The named-pipe calls BrowserAI's processes talk to each other through, and the security
/// descriptor every pipe is created with.
/// </summary>
/// <remarks>
/// <para>
/// Not <c>System.IO.Pipes</c>, because its server stream cannot refuse clients on other machines,
/// and it adds about 120 KB to the program.
/// </para>
/// <para>
/// Every pipe is created with <c>PIPE_REJECT_REMOTE_CLIENTS</c> and with an access list whose one
/// entry is the current user: the default list also lets everyone read. A first instance is created
/// with <c>FILE_FLAG_FIRST_PIPE_INSTANCE</c>, so that this process never joins a pipe somebody else
/// made under the same name. The client end looks the other way: <see cref="OpenClient"/> hands out no
/// connection to a pipe that another account made.
/// </para>
/// </remarks>
internal static partial class NamedPipes
{
    /// <summary>Server and client both read and write.</summary>
    public const uint PipeAccessDuplex = 0x00000003;

    /// <summary>Refuse the creation when an instance of the name already exists, whoever created it.</summary>
    public const uint FileFlagFirstPipeInstance = 0x00080000;

    /// <summary>The handle is opened for overlapped I/O.</summary>
    public const uint FileFlagOverlapped = 0x40000000;

    /// <summary>
    /// Refuse a client on another machine. Byte mode and blocking mode are zero, so this is the whole
    /// pipe mode.
    /// </summary>
    public const uint PipeRejectRemoteClients = 0x00000008;

    /// <summary>Read access, for the client end.</summary>
    public const uint GenericRead = 0x80000000;

    /// <summary>Write access, for the client end.</summary>
    public const uint GenericWrite = 0x40000000;

    /// <summary><c>CreateFileW</c>'s disposition for a pipe: it has to exist.</summary>
    public const uint OpenExisting = 3;

    /// <summary>
    /// The client end says what the server may do with who the client is. Without it a server may act as
    /// the client.
    /// </summary>
    private const uint SecuritySqosPresent = 0x00100000;

    /// <summary>The server may see who the client is, and may not act as him.</summary>
    private const uint SecurityIdentification = 0x00010000;

    /// <summary>No pipe of that name exists: nobody serves it.</summary>
    public const int ErrorFileNotFound = 2;

    /// <summary>
    /// What <c>CreateNamedPipeW</c> answers with <c>FILE_FLAG_FIRST_PIPE_INSTANCE</c> when somebody
    /// already serves the name, and <see cref="OpenClient"/> for a pipe that is not this user's.
    /// </summary>
    public const int ErrorAccessDenied = 5;

    /// <summary>The wait for a free instance ran out.</summary>
    public const int ErrorSemaphoreTimeout = 121;

    /// <summary>Every instance of the name is busy with another client.</summary>
    public const int ErrorPipeBusy = 231;

    /// <summary>A client connected between the pipe's creation and the wait for one.</summary>
    public const int ErrorPipeConnected = 535;

    /// <summary>
    /// A client connected before the wait for one began, and has closed its end already. What it wrote
    /// is still there to read.
    /// </summary>
    public const int ErrorNoData = 232;

    /// <summary>An overlapped operation was started and has not finished yet.</summary>
    public const int ErrorIoPending = 997;

    /// <summary>An overlapped operation was cancelled before it finished.</summary>
    public const int ErrorOperationAborted = 995;

    /// <summary>
    /// How much of a reply the pipe buffers before a server's write waits for its client to read. A
    /// description of twenty sessions is about 5 KB.
    /// </summary>
    public const int OutBufferBytes = 64 * 1024;

    /// <summary>How much of a request the pipe buffers. A request is one short line.</summary>
    public const int InBufferBytes = 4 * 1024;

    /// <summary>
    /// <c>PIPE_UNLIMITED_INSTANCES</c>: the number 255 means that only the system's resources limit the
    /// instances of a name.
    /// </summary>
    /// <remarks>Every instance of one name has to be created with the same number.</remarks>
    public const uint UnlimitedInstances = 255;

    private const uint TokenQuery = 0x0008;
    private const int TokenUserClass = 1;
    private const int ErrorInsufficientBuffer = 122;
    private const uint SddlRevision1 = 1;

    /// <summary>
    /// How much a stream pipe buffers in each direction. A larger write waits until the reader has
    /// drained enough, which is what a long conversation needs.
    /// </summary>
    public static int StreamBufferBytes { get; } = OutBufferBytes;

    /// <summary>
    /// Creates the first instance of a stream pipe, which carries one MCP conversation per connection.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Overlapped, because there may be hundreds of connections, and a synchronous handle blocks a
    /// thread in every idle read.
    /// </para>
    /// <para>
    /// <c>FILE_FLAG_FIRST_PIPE_INSTANCE</c> is what keeps a second server off the name: it is refused
    /// with <c>ERROR_ACCESS_DENIED</c>, which the background reads as another background already
    /// serving its roots.
    /// </para>
    /// </remarks>
    public static SafeFileHandle CreateStreamServer(string name) =>
        Create(name, FileFlagFirstPipeInstance | FileFlagOverlapped, UnlimitedInstances, StreamBufferBytes);

    /// <summary>Creates one more instance of a stream pipe this process already serves.</summary>
    /// <remarks>
    /// Call it only while an instance of the name is held open. Without the first-instance flag a
    /// creation joins whatever pipe carries the name, and only a held instance makes sure that this is
    /// ours.
    /// </remarks>
    public static SafeFileHandle CreateStreamInstance(string name) =>
        Create(name, FileFlagOverlapped, UnlimitedInstances, StreamBufferBytes);

    /// <summary>
    /// Waits for a client to connect, or for the token, without blocking a thread. The answer is
    /// <see langword="false"/> when the token came first.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A cancellation cancels the pending connect and then waits for Windows to end it, because Windows
    /// may write into the pinned OVERLAPPED until then. A connect that completed just before still
    /// answers <see langword="true"/>.
    /// </para>
    /// <para>
    /// A client that came and went before this was asked counts as connected. Taken for a failure, one
    /// program that opens the pipe and closes it at the wrong moment would end the listener, and nobody
    /// could connect any more.
    /// </para>
    /// </remarks>
    public static async Task<bool> WaitForClientAsync(SafeFileHandle server, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(server);

        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        var overlapped = GC.AllocateArray<Overlapped>(1, pinned: true);

        using var connected = new ManualResetEvent(initialState: false);

        var signal = connected.SafeWaitHandle;
        var added = false;

        // The event's raw handle stays in the OVERLAPPED while the connect is pending, so a reference holds
        // it open until Windows has finished with it.
        signal.DangerousAddRef(ref added);

        try
        {
            overlapped[0].EventHandle = signal.DangerousGetHandle();

            if (ConnectNamedPipe(server, ref overlapped[0]))
            {
                return true;
            }

            var error = Marshal.GetLastPInvokeError();

            if (error is ErrorPipeConnected or ErrorNoData)
            {
                return true;
            }

            if (error is not ErrorIoPending)
            {
                throw new IOException($"Waiting for a client on a pipe failed: {new Win32Exception(error).Message}", HResultFromWin32(error));
            }

            // The event is set whichever way the connect ends: a client, a failure or the cancel asked for
            // here. The token is not given to the wait, or the OVERLAPPED could go while Windows still uses it.
            await using (cancellationToken.Register(() => _ = CancelIoEx(server, ref overlapped[0])).ConfigureAwait(false))
            {
                _ = await HandleWaits.WhenSignaledAsync(connected, Timeout.InfiniteTimeSpan, CancellationToken.None).ConfigureAwait(false);
            }

            if (GetOverlappedResult(server, ref overlapped[0], out _, bWait: false))
            {
                return true;
            }

            var failed = Marshal.GetLastPInvokeError();

            if (failed is ErrorOperationAborted && cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            throw new IOException($"A client's connect to a pipe failed: {new Win32Exception(failed).Message}", HResultFromWin32(failed));
        }
        finally
        {
            if (added)
            {
                signal.DangerousRelease();
            }
        }
    }

    /// <summary>
    /// Creates one pipe for a child's standard stream: the parent's end overlapped, the child's end
    /// synchronous and inheritable.
    /// </summary>
    /// <param name="childReads">Whether the child reads this pipe: its standard input.</param>
    /// <returns>
    /// The parent's end, which the caller owns, and the child's end as a raw handle that the caller
    /// closes once the child has it.
    /// </returns>
    /// <remarks>
    /// <para>
    /// <c>CreatePipe</c> makes both ends synchronous, and every read of a quiet child then blocks a
    /// thread. The child's end has to be synchronous, because a process uses its standard handles
    /// without an OVERLAPPED.
    /// </para>
    /// <para>
    /// The client end is opened at once, so the one instance is taken before any other process could
    /// connect to it.
    /// </para>
    /// </remarks>
    internal static (SafeFileHandle Parent, nint Child) CreateChildPipe(bool childReads)
    {
        var name = $@"\\.\pipe\BrowserAI-child-{Environment.ProcessId}-{Guid.NewGuid():N}";
        var parent = Create(name, FileFlagFirstPipeInstance | FileFlagOverlapped, maxInstances: 1, ChildPipeBufferBytes, childReads ? PipeAccessOutbound : PipeAccessInbound);

        try
        {
            var inheritable = new SecurityAttributes
            {
                Length = (uint)Unsafe.SizeOf<SecurityAttributes>(),
                SecurityDescriptor = nint.Zero,
                InheritHandle = 1,
            };

            var child = CreateFileW(
                name,
                childReads ? GenericRead | FileWriteAttributes : GenericWrite | FileReadAttributes,
                0,
                ref inheritable,
                OpenExisting,
                0,
                nint.Zero);

            if (child == InvalidHandleValue)
            {
                var error = Marshal.GetLastPInvokeError();

                throw new IOException(
                    $"The child's end of the pipe '{name}' could not be opened: {new Win32Exception(error).Message}",
                    HResultFromWin32(error));
            }

            return (parent, child);
        }
        catch
        {
            parent.Dispose();
            throw;
        }
    }

    /// <summary>How much a child's standard stream buffers, the same as libuv gives a child.</summary>
    private const int ChildPipeBufferBytes = 64 * 1024;

    /// <summary>The server end only reads: the child writes.</summary>
    private const uint PipeAccessInbound = 0x00000001;

    /// <summary>The server end only writes: the child reads.</summary>
    private const uint PipeAccessOutbound = 0x00000002;

    /// <summary>Lets the child read its pipe's state.</summary>
    private const uint FileReadAttributes = 0x00000080;

    /// <summary>Lets the child set its pipe's state.</summary>
    private const uint FileWriteAttributes = 0x00000100;

    /// <summary>What <c>CreateFileW</c> answers when it could not open.</summary>
    private static readonly nint InvalidHandleValue = -1;

    /// <summary>The one place every pipe is created.</summary>
    /// <param name="name">The full pipe name.</param>
    /// <param name="flags">
    /// <see cref="FileFlagFirstPipeInstance"/> for a first instance, and
    /// <see cref="FileFlagOverlapped"/>.
    /// </param>
    /// <param name="maxInstances">How many instances the name may have at once.</param>
    /// <param name="buffers">
    /// How much each direction buffers, or zero for <see cref="OutBufferBytes"/> and
    /// <see cref="InBufferBytes"/>.
    /// </param>
    /// <param name="access">
    /// Which way the server end moves data: both ways, or one for a child's standard stream.
    /// </param>
    private static SafeFileHandle Create(string name, uint flags, uint maxInstances, int buffers = 0, uint access = PipeAccessDuplex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var descriptor = CurrentUserOnlyDescriptor();

        try
        {
            var attributes = new SecurityAttributes
            {
                Length = (uint)Unsafe.SizeOf<SecurityAttributes>(),
                SecurityDescriptor = descriptor,
                InheritHandle = 0,
            };

            var handle = CreateNamedPipeW(
                name,
                access | flags,
                PipeRejectRemoteClients,
                maxInstances,
                (uint)(buffers is 0 ? OutBufferBytes : buffers),
                (uint)(buffers is 0 ? InBufferBytes : buffers),
                nDefaultTimeOut: 0,
                ref attributes);

            if (handle.IsInvalid)
            {
                // Read before Dispose can replace it with its own.
                var error = Marshal.GetLastPInvokeError();

                handle.Dispose();

                throw new IOException(
                    $"The pipe '{name}' could not be created: {new Win32Exception(error).Message}",
                    HResultFromWin32(error));
            }

            return handle;
        }
        finally
        {
            _ = LocalFree(descriptor);
        }
    }

    /// <summary>Ends the current client's connection, so that the instance can serve the next.</summary>
    public static void Disconnect(SafeFileHandle server) => _ = DisconnectNamedPipe(server);

    /// <summary>
    /// Opens the client end of a pipe of this user, overlapped, for reading and writing. A pipe that
    /// another account made is not handed out.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The name of the background's pipe can be worked out by every account on the PC, and Windows gives it
    /// to whoever makes it first. What goes over the pipe holds logins, so its owner is looked at before
    /// anything is sent.
    /// </para>
    /// <para>
    /// A refusal of access counts as another account's pipe too: <see cref="CurrentUserOnlyDescriptor"/>
    /// lets every program of this user in.
    /// </para>
    /// </remarks>
    /// <param name="name">The full pipe name.</param>
    /// <param name="error">
    /// The Win32 error when the open failed, <see cref="ErrorAccessDenied"/> for another account's pipe;
    /// zero when it did not fail.
    /// </param>
    /// <param name="other">The other account when the pipe is not this user's; otherwise <see langword="null"/>.</param>
    /// <returns>The client end, or an invalid handle that the caller must still dispose.</returns>
    public static SafeFileHandle OpenClient(string name, out int error, out OtherAccount? other)
    {
        const uint Flags = FileFlagOverlapped | SecuritySqosPresent | SecurityIdentification;

        var handle = CreateFileW(name, GenericRead | GenericWrite, 0, nint.Zero, OpenExisting, Flags, nint.Zero);

        if (handle.IsInvalid)
        {
            error = Marshal.GetLastPInvokeError();
            other = error is ErrorAccessDenied ? new OtherAccount(null) : null;
            return handle;
        }

        other = ObjectOwner.OtherThanThisUser(handle);

        if (other is null)
        {
            error = 0;
            return handle;
        }

        other = other with { ProcessId = ServerProcessIdOf(handle) };
        handle.Dispose();
        error = ErrorAccessDenied;

        return new SafeFileHandle();
    }

    /// <summary>
    /// Whether a pipe of that name has a free instance at this moment, asked without connecting to it.
    /// To wait for one, ask again after a delay.
    /// </summary>
    public static bool HasFreeInstanceNow(string name) => WaitNamedPipeW(name, ShortestPipeWait);

    /// <summary>
    /// The shortest bound <c>WaitNamedPipeW</c> takes, in milliseconds. Zero would mean the pipe's own
    /// default.
    /// </summary>
    private const uint ShortestPipeWait = 1;

    /// <summary>
    /// The pid of the process that serves the other end of a client handle, or <see langword="null"/>
    /// when Windows would not say.
    /// </summary>
    public static int? ServerProcessIdOf(SafeFileHandle client) =>
        GetNamedPipeServerProcessId(client, out var processId) ? (int)processId : null;

    /// <summary>
    /// The pid of the process on the client end of a connected server handle, or <see langword="null"/>
    /// when Windows would not say.
    /// </summary>
    /// <remarks>
    /// For the record and never for a decision: the pipe's access list already decided who may ask.
    /// </remarks>
    public static int? ClientProcessIdOf(SafeFileHandle server) =>
        GetNamedPipeClientProcessId(server, out var processId) ? (int)processId : null;

    /// <summary>The HRESULT of a Win32 error code.</summary>
    public static int HResultFromWin32(int error) =>
        error <= 0 ? error : unchecked((int)(0x80070000u | (uint)(error & 0xFFFF)));

    /// <summary>
    /// A security descriptor that grants the current user everything and nobody else anything. The
    /// caller frees it with <c>LocalFree</c>.
    /// </summary>
    /// <remarks>
    /// It names the user's own SID and not the owner-rights alias. The owner of what an elevated
    /// process creates is the Administrators group, so with the alias an elevated background would lock
    /// out the same user's ordinary processes.
    /// </remarks>
    private static nint CurrentUserOnlyDescriptor()
    {
        var sddl = $"D:P(A;;GA;;;{CurrentUserSid()})";

        return TryReadDescriptor(sddl, out var descriptor)
            ? descriptor
            : throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not build the security descriptor for BrowserAI's pipe.");
    }

    /// <summary>
    /// Makes a security descriptor out of its text form. The caller frees it with <see cref="LocalFree"/>.
    /// </summary>
    internal static bool TryReadDescriptor(string text, out nint descriptor) =>
        ConvertStringSecurityDescriptorToSecurityDescriptorW(text, SddlRevision1, out descriptor, nint.Zero);

    /// <summary>
    /// The user SID of this process's token, in its string form, such as <c>S-1-5-21-...-1001</c>.
    /// </summary>
    internal static string CurrentUserSid()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out var token))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not open this process's own token.");
        }

        try
        {
            // The first call asks how big the answer is and fails by design.
            if (GetTokenInformation(token, TokenUserClass, [], 0, out var needed)
                || Marshal.GetLastPInvokeError() is not ErrorInsufficientBuffer)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not size this process's token user.");
            }

            // Pinned, because TOKEN_USER holds a pointer into this same buffer. If the collector moved the
            // array, that pointer would point at something else.
            var buffer = GC.AllocateArray<byte>((int)needed, pinned: true);

            if (!GetTokenInformation(token, TokenUserClass, buffer, needed, out _))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not read this process's token user.");
            }

            var sid = SpelledSid(MemoryMarshal.Read<TokenUser>(buffer).Sid)
                ?? throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not spell this process's user SID.");

            // The SID lies in the buffer, which nothing else refers to by now.
            GC.KeepAlive(buffer);
            return sid;
        }
        finally
        {
            _ = CloseHandle(token);
        }
    }

    /// <summary>
    /// A SID in its string form, or <see langword="null"/> when Windows could not spell it, with the reason
    /// as the last error.
    /// </summary>
    internal static string? SpelledSid(nint sid)
    {
        if (!ConvertSidToStringSidW(sid, out var text))
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUni(text);
        }
        finally
        {
            _ = LocalFree(text);
        }
    }

    /// <summary>
    /// <c>SECURITY_ATTRIBUTES</c>. <c>InteropLayoutTests</c> checks every struct here against
    /// Microsoft's metadata.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        /// <summary>The size of this struct, in bytes.</summary>
        public uint Length;

        /// <summary>The descriptor, or zero for the default one.</summary>
        public nint SecurityDescriptor;

        /// <summary>
        /// Whether a child inherits the handle: 1 for a child's end of a pipe, 0 for everything else.
        /// </summary>
        public int InheritHandle;
    }

    /// <summary><c>OVERLAPPED</c>, for the pending connect.</summary>
    /// <remarks>
    /// Written by hand because CsWin32 refuses to generate it. <c>InteropLayoutTests</c> checks it
    /// against <see cref="NativeOverlapped"/>.
    /// </remarks>
    [StructLayout(LayoutKind.Sequential)]
    private struct Overlapped
    {
        /// <summary>Reserved; the status, when Windows uses it.</summary>
        public nuint Internal;

        /// <summary>Reserved; the byte count, when Windows uses it.</summary>
        public nuint InternalHigh;

        /// <summary>The low half of an offset; unused on a pipe.</summary>
        public uint Offset;

        /// <summary>The high half of an offset; unused on a pipe.</summary>
        public uint OffsetHigh;

        /// <summary>The event Windows sets when the operation finishes.</summary>
        public nint EventHandle;
    }

#pragma warning disable CS0649 // Filled in by Windows: read out of the buffer GetTokenInformation wrote, and never assigned in C#.
    /// <summary><c>TOKEN_USER</c>, which is one <c>SID_AND_ATTRIBUTES</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private readonly struct TokenUser
    {
        /// <summary>The user's SID, inside the buffer this struct was read out of.</summary>
        public readonly nint Sid;

        /// <summary>Always zero for a user SID.</summary>
        public readonly uint Attributes;
    }
#pragma warning restore CS0649

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", EntryPoint = "CreateNamedPipeW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateNamedPipeW(
        string lpName,
        uint dwOpenMode,
        uint dwPipeMode,
        uint nMaxInstances,
        uint nOutBufferSize,
        uint nInBufferSize,
        uint nDefaultTimeOut,
        ref SecurityAttributes lpSecurityAttributes);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", EntryPoint = "ConnectNamedPipe", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ConnectNamedPipe(SafeFileHandle hNamedPipe, ref Overlapped lpOverlapped);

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
    private static partial bool DisconnectNamedPipe(SafeFileHandle hNamedPipe);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        nint lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        nint hTemplateFile);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        ref SecurityAttributes lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        nint hTemplateFile);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", EntryPoint = "WaitNamedPipeW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WaitNamedPipeW(string lpNamedPipeName, uint nTimeOut);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(SafeFileHandle pipe, out uint serverProcessId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeClientProcessId(SafeFileHandle pipe, out uint clientProcessId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint hObject);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial nint LocalFree(nint hMem);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(nint processHandle, uint desiredAccess, out nint tokenHandle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTokenInformation(
        nint tokenHandle,
        int tokenInformationClass,
        [Out] byte[] tokenInformation,
        uint tokenInformationLength,
        out uint returnLength);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", EntryPoint = "ConvertSidToStringSidW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ConvertSidToStringSidW(nint sid, out nint stringSid);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string stringSecurityDescriptor,
        uint stringSdRevision,
        out nint securityDescriptor,
        nint securityDescriptorSize);
}
