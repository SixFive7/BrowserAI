// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using BrowserAI.Tests.Harness;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Tests;

/// <summary>
/// The kinds of standard handle the clients hand a stdio server, rebuilt the way each
/// client's source makes them, and what <c>ReOpenFile</c> with <c>FILE_FLAG_OVERLAPPED</c>
/// answers for each.
/// </summary>
/// <remarks>
/// <para>
/// <b>Added 2026-10-12 for the maintainer's 78 c</b>, in his words verbatim:
/// <i>"78-82 your recommendation"</i>, which is a test that rebuilds both clients' pipe kinds
/// and fails the day <c>ReOpenFile</c> with <c>FILE_FLAG_OVERLAPPED</c> stops refusing them.
/// That refusal is why <c>Protocol/StdioChannel</c> keeps a thread for each direction (78 a):
/// the day it fails, the relay's input and output could be read and written overlapped, and
/// the two kept waits are worth looking at again.
/// </para>
/// <para>
/// <b>The two kinds, as measured 2026-10-11</b> (kb, windows/processes.md): Claude Code's is
/// the client end of a libuv named pipe, one instance, duplex, 64 KiB each way, opened
/// without <c>FILE_FLAG_OVERLAPPED</c>; Codex's is the client end of an unnamed pipe Rust's
/// <c>child_pipe</c> makes, one instance, one way, opened <c>FILE_SYNCHRONOUS_IO_NONALERT</c>.
/// A disk file shared for reading and writing is the positive control: it reopens, so a
/// refusal here is the call's answer and not an arm that cannot see a success.
/// </para>
/// <para>
/// <b>Two kinds more since 2026-12-26</b>, because both clients had moved when their handles
/// were read again on 2026-12-25, at Claude Code 2.1.358 and codex-cli 0.180.0-alpha.5.1; the
/// two of 2026-10-11 stay, because older clients stay in use. Claude Code's is the client end
/// of an unnamed duplex pipe now, which Bun's <c>create_pipe_pair</c> makes
/// (<c>src/sys/windows/pipe.rs</c>, read 2026-12-26 on <c>main</c>; which version of Bun Claude
/// Code carries was not established). Codex's is one way and named <c>codex-mcp-</c> and 32
/// hexadecimal digits now, from <c>rmcp-client/src/local_stdio_io/windows.rs</c>, read the same
/// day at the measured version's tag. Its pipe is made here without its access list, which
/// lets only its owner and the system open it.
/// </para>
/// <para>
/// ⚠️ <b>Every kind is asked what it is before it is reopened</b>, and answers what the
/// client's own handle answered: its mode, its access, its pipe type, direction, instances
/// and quotas, which end it is, and whether it has a name. Without that an arm that built
/// some other pipe would read as a client's. <b>Codex's pipe is a byte pipe that refuses
/// remote clients, whose type reads 2</b>, as its source makes it, and not a message pipe,
/// whose type reads 1: the reading of 2026-12-25 told only 0 from the rest and called the
/// rest message pipes.
/// </para>
/// </remarks>
internal sealed partial class StdioPipeKindsTests
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint Synchronize = 0x00100000;
    private const uint WriteDac = 0x00040000;
    private const uint FileReadAttributes = 0x80;
    private const uint FileShareRead = 1;
    private const uint FileShareWrite = 2;
    private const uint OpenExisting = 3;
    private const uint FileFlagOverlapped = 0x40000000;
    private const uint FileFlagFirstPipeInstance = 0x00080000;
    private const uint PipeAccessDuplex = 3;
    private const uint FileCreate = 2;
    private const uint FileSynchronousIoNonAlert = 0x20;
    private const uint FileNonDirectoryFile = 0x40;
    private const uint PipeAccessInbound = 1;
    private const uint PipeAccessOutbound = 2;
    private const uint PipeRejectRemoteClients = 8;
    private const uint SecurityIdentification = 0x00010000;
    private const uint SecuritySqosPresent = 0x00100000;
    private const uint FileWriteAttributes = 0x100;
    private const uint FileShareDelete = 4;
    private const uint Inbound = 0;
    private const uint Outbound = 1;
    private const uint Duplex = 2;
    private const uint ByteType = 0;
    private const uint ByteTypeRefusingRemoteClients = 2;
    private const int FileNameInformation = 9;
    private const int FileAccessInformation = 8;
    private const int FileModeInformation = 16;
    private const int FilePipeLocalInformation = 24;
    private const int ErrorPipeBusy = 231;

    /// <summary>
    /// <c>ReOpenFile</c> with <c>FILE_FLAG_OVERLAPPED</c> refuses Claude Code's and Codex's
    /// standard handle kinds, for reading and for writing, with <c>ERROR_PIPE_BUSY</c>, and
    /// reopens a disk file.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ReOpenFileStillRefusesBothClientsPipeKindsOverlapped()
    {
        using var scratch = await ScratchDirectory.CreateAsync("stdio-pipe-kinds");

        var file = Path.Combine(scratch.Path, "a-disk-file.txt");
        await File.WriteAllTextAsync(file, "the positive control");

        using (var control = CreateFile(file, GenericRead, FileShareRead | FileShareWrite, nint.Zero, OpenExisting, 0, nint.Zero))
        {
            await Assert.That(control.IsInvalid).IsFalse();

            using var reopened = ReOpenFile(control, GenericRead, FileShareRead | FileShareWrite, FileFlagOverlapped);

            await Assert.That(reopened.IsInvalid).IsFalse().Because("a disk file did not reopen overlapped, so this arm cannot see a reopen that works");
        }

        var wrong = new List<string>();

        foreach (var kind in Kinds())
        {
            var (server, client) = kind.Make();

            using (server)
            using (client)
            {
                var made = KindOf(client);

                if (made != kind.Measured)
                {
                    wrong.Add($"{kind.Name} is {made} here, and the client's own is {kind.Measured}");
                }

                if (RefusalOf(client, kind.Reads ? GenericRead : GenericWrite) is var refusal and not ErrorPipeBusy)
                {
                    wrong.Add(Changed(kind.Name, refusal));
                }
            }
        }

        await Assert.That(string.Join(Environment.NewLine, wrong)).IsEmpty();
    }

    /// <summary>Every kind a client's standard input and output were measured to be, and how each is made.</summary>
    private static IEnumerable<ClientPipe> Kinds()
    {
        yield return new("Claude Code 2.1.296's standard input, a libuv named pipe's client end", true, LibuvPipe, new(FileSynchronousIoNonAlert, 0x16019F, ByteType, Duplex, 1, 65536, 65536, IsClientEnd: true, "uv"));
        yield return new("Claude Code 2.1.296's standard output, a libuv named pipe's client end", false, LibuvPipe, new(FileSynchronousIoNonAlert, 0x16019F, ByteType, Duplex, 1, 65536, 65536, IsClientEnd: true, "uv"));
        yield return new("codex-mcp-client 0.162.0-alpha.17.2's standard input, a Rust child pipe's end", true, static () => RustChildPipe(oursReadable: false), new(FileSynchronousIoNonAlert, 0x120089, ByteType, Outbound, 1, 65536, 65536, IsClientEnd: true, string.Empty));
        yield return new("codex-mcp-client 0.162.0-alpha.17.2's standard output, a Rust child pipe's end", false, static () => RustChildPipe(oursReadable: true), new(FileSynchronousIoNonAlert, 0x120196, ByteType, Inbound, 1, 65536, 65536, IsClientEnd: true, string.Empty));
        yield return new("Claude Code 2.1.358's standard input, a Bun pipe pair's end", true, BunPipePair, new(FileSynchronousIoNonAlert, 0x12019F, ByteType, Duplex, 1, 65536, 65536, IsClientEnd: true, string.Empty));
        yield return new("Claude Code 2.1.358's standard output, a Bun pipe pair's end", false, BunPipePair, new(FileSynchronousIoNonAlert, 0x12019F, ByteType, Duplex, 1, 65536, 65536, IsClientEnd: true, string.Empty));
        yield return new("codex-cli 0.180.0-alpha.5.1's standard input, a named pipe's client end", true, static () => CodexPipe(childReads: true), new(FileSynchronousIoNonAlert, 0x120089, ByteTypeRefusingRemoteClients, Outbound, 1, 65536, 65536, IsClientEnd: true, "codex-mcp-"));
        yield return new("codex-cli 0.180.0-alpha.5.1's standard output, a named pipe's client end", false, static () => CodexPipe(childReads: false), new(FileSynchronousIoNonAlert, 0x120196, ByteTypeRefusingRemoteClients, Inbound, 1, 65536, 65536, IsClientEnd: true, "codex-mcp-"));
    }

    /// <summary>What a reopen failing for a pipe kind means, for the failure message.</summary>
    private static string Changed(string kind, int answered) =>
        $"{kind} no longer answers a reopen with FILE_FLAG_OVERLAPPED by ERROR_PIPE_BUSY but by {answered.ToString(CultureInfo.InvariantCulture)}, 0 being a reopen. If it reopened, the relay's standard input and output "
        + "could be read and written overlapped, and Protocol/StdioChannel's two kept threads are worth looking at again (the maintainer's 78 a and c)";

    /// <summary>
    /// The error <c>ReOpenFile</c> with <c>FILE_FLAG_OVERLAPPED</c> answers for a handle, or
    /// zero when it reopened it.
    /// </summary>
    private static int RefusalOf(SafeFileHandle handle, uint access)
    {
        using var reopened = ReOpenFile(handle, access, FileShareRead | FileShareWrite, FileFlagOverlapped);

        return reopened.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
    }

    /// <summary>What a handle says it is, in the terms the clients' own handles were read in.</summary>
    /// <param name="handle">A pipe's end, before anything reads or writes it.</param>
    private static PipeKind KindOf(SafeFileHandle handle)
    {
        Require(NtQueryInformationFile(handle, out _, out uint mode, sizeof(uint), FileModeInformation), "the mode");
        Require(NtQueryInformationFile(handle, out _, out uint access, sizeof(uint), FileAccessInformation), "the access");
        Require(NtQueryInformationFile(handle, out _, out PipeLocalInformation pipe, Marshal.SizeOf<PipeLocalInformation>(), FilePipeLocalInformation), "what the pipe is");

        var name = new byte[1024];
        Require(NtQueryInformationFile(handle, out _, name, name.Length, FileNameInformation), "the name");
        var spelled = Encoding.Unicode.GetString(name, sizeof(int), BitConverter.ToInt32(name, 0)).TrimStart('\\');

        return new PipeKind(
            mode,
            access,
            pipe.Type,
            pipe.Configuration,
            pipe.MaximumInstances,
            pipe.InboundQuota,
            pipe.OutboundQuota,
            pipe.End is 0,
            spelled.StartsWith("codex-mcp-", StringComparison.Ordinal) ? "codex-mcp-" : spelled.Split('\\')[0]);
    }

    /// <summary>
    /// A named pipe made the way libuv's <c>uv__create_pipe_pair</c> makes a child's
    /// standard handle under Bun's flags for descriptors 0 to 2: an overlapped server end
    /// with one instance and a client end opened with no <c>FILE_FLAG_OVERLAPPED</c>.
    /// </summary>
    private static (SafeFileHandle Server, SafeFileHandle Client) LibuvPipe() => NamedPipe(
        string.Create(CultureInfo.InvariantCulture, $@"\\?\pipe\uv\{Guid.NewGuid():N}-{Environment.ProcessId}"),
        PipeAccessDuplex | FileFlagOverlapped | WriteDac | FileFlagFirstPipeInstance,
        0,
        GenericRead | GenericWrite | WriteDac,
        0,
        0);

    /// <summary>A named byte pipe with one instance and 64 KiB each way, and its client end opened by name.</summary>
    private static (SafeFileHandle Server, SafeFileHandle Client) NamedPipe(string name, uint openMode, uint pipeMode, uint clientAccess, uint clientShare, uint clientFlags)
    {
        var server = CreateNamedPipe(name, openMode, pipeMode, 1, 65536, 65536, 0, nint.Zero);

        if (server.IsInvalid)
        {
            throw new IOException($"the server end of '{name}' could not be made: error {Marshal.GetLastPInvokeError().ToString(CultureInfo.InvariantCulture)}");
        }

        var client = CreateFile(name, clientAccess, clientShare, nint.Zero, OpenExisting, clientFlags, nint.Zero);

        if (client.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            server.Dispose();

            throw new IOException($"the client end of '{name}' could not be opened: error {error.ToString(CultureInfo.InvariantCulture)}");
        }

        return (server, client);
    }

    /// <summary>
    /// An unnamed pipe made the way Rust's <c>child_pipe</c> makes a child's standard handle:
    /// <c>NtCreateNamedPipeFile</c> under the named-pipe device with an empty name, its own
    /// end overlapped, and the child's end opened relative to it
    /// <c>FILE_SYNCHRONOUS_IO_NONALERT</c>.
    /// </summary>
    /// <param name="oursReadable">Whether the parent's end reads, which makes the child's end its standard output.</param>
    private static (SafeFileHandle Ours, SafeFileHandle Theirs) RustChildPipe(bool oursReadable) => UnnamedPipe(
        ours: Synchronize | (oursReadable ? GenericRead : GenericWrite),
        oursShare: oursReadable ? FileShareWrite : FileShareRead,
        theirs: Synchronize | (oursReadable ? GenericWrite | FileReadAttributes : GenericRead),
        theirsShare: 0);

    /// <summary>
    /// An unnamed pipe made the way Bun's <c>create_pipe_pair</c> makes a child's standard
    /// handle, duplex: the same two calls as Rust's, with both ends reading and writing.
    /// </summary>
    private static (SafeFileHandle Ours, SafeFileHandle Theirs) BunPipePair()
    {
        const uint ReadAndWrite = GenericRead | GenericWrite | FileReadAttributes | FileWriteAttributes | Synchronize;

        return UnnamedPipe(ReadAndWrite, FileShareRead | FileShareWrite, ReadAndWrite, FileShareRead | FileShareWrite);
    }

    /// <summary>
    /// A pipe made the way Codex's <c>connected_pipe</c> makes a server's standard handle: a
    /// named byte pipe with one instance and one direction that refuses remote clients, its
    /// own end overlapped, and the server's end opened by name with no <c>FILE_FLAG_OVERLAPPED</c>.
    /// </summary>
    /// <param name="childReads">Whether the server reads its end, which makes it its standard input.</param>
    private static (SafeFileHandle Ours, SafeFileHandle Theirs) CodexPipe(bool childReads) => NamedPipe(
        $@"\\.\pipe\codex-mcp-{Guid.NewGuid():N}",
        (childReads ? PipeAccessOutbound : PipeAccessInbound) | FileFlagOverlapped | FileFlagFirstPipeInstance,
        PipeRejectRemoteClients,
        childReads ? GenericRead : GenericWrite | FileReadAttributes,
        FileShareRead | FileShareWrite | FileShareDelete,
        SecurityIdentification | SecuritySqosPresent);

    /// <summary>An unnamed pipe with one instance and 64 KiB each way: the parent's end overlapped, the child's opened relative to it and synchronous.</summary>
    private static (SafeFileHandle Ours, SafeFileHandle Theirs) UnnamedPipe(uint ours, uint oursShare, uint theirs, uint theirsShare)
    {
        var device = Marshal.StringToHGlobalUni(@"\Device\NamedPipe\");
        var deviceName = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());
        var emptyName = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());

        try
        {
            Marshal.StructureToPtr(new UnicodeString { Length = (ushort)(@"\Device\NamedPipe\".Length * 2), MaximumLength = (ushort)(@"\Device\NamedPipe\".Length * 2), Buffer = device }, deviceName, fDeleteOld: false);
            Marshal.StructureToPtr(default(UnicodeString), emptyName, fDeleteOld: false);

            var root = new ObjectAttributes { Length = Marshal.SizeOf<ObjectAttributes>(), ObjectName = deviceName };
            Require(NtOpenFile(out var rootHandle, Synchronize | GenericRead, ref root, out _, FileShareRead | FileShareWrite, FileSynchronousIoNonAlert), "the named-pipe device");

            using var pipes = new SafeFileHandle(rootHandle, ownsHandle: true);

            var created = new ObjectAttributes { Length = Marshal.SizeOf<ObjectAttributes>(), RootDirectory = rootHandle, ObjectName = emptyName };
            var timeout = -50L * 10_000;
            Require(
                NtCreateNamedPipeFile(out var oursHandle, ours, ref created, out _, oursShare, FileCreate, 0, 0, 0, 0, 1, 65536, 65536, ref timeout),
                "the parent's end");

            var parents = new SafeFileHandle(oursHandle, ownsHandle: true);

            try
            {
                var relative = new ObjectAttributes { Length = Marshal.SizeOf<ObjectAttributes>(), RootDirectory = oursHandle, ObjectName = emptyName };
                Require(
                    NtOpenFile(out var theirsHandle, theirs, ref relative, out _, theirsShare, FileNonDirectoryFile | FileSynchronousIoNonAlert),
                    "the child's end");

                return (parents, new SafeFileHandle(theirsHandle, ownsHandle: true));
            }
            catch
            {
                parents.Dispose();
                throw;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(emptyName);
            Marshal.FreeHGlobal(deviceName);
            Marshal.FreeHGlobal(device);
        }
    }

    /// <summary>Throws naming what could not be made or read when an NT call did not succeed.</summary>
    private static void Require(int status, string what)
    {
        if (status is not 0)
        {
            throw new IOException($"{what} could not be made or read: NTSTATUS 0x{status.ToString("X8", CultureInfo.InvariantCulture)}");
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", EntryPoint = "CreateNamedPipeW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateNamedPipe(string name, uint openMode, uint pipeMode, uint maxInstances, uint outBufferSize, uint inBufferSize, uint defaultTimeout, nint securityAttributes);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint securityAttributes, uint disposition, uint flags, nint template);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeFileHandle ReOpenFile(SafeFileHandle original, uint access, uint share, uint flags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ntdll.dll")]
    private static partial int NtOpenFile(out nint handle, uint access, ref ObjectAttributes attributes, out IoStatusBlock status, uint share, uint options);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ntdll.dll")]
    private static partial int NtCreateNamedPipeFile(
        out nint handle,
        uint access,
        ref ObjectAttributes attributes,
        out IoStatusBlock status,
        uint share,
        uint disposition,
        uint options,
        uint pipeType,
        uint readMode,
        uint completionMode,
        uint maxInstances,
        uint inboundQuota,
        uint outboundQuota,
        ref long defaultTimeout);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ntdll.dll")]
    private static partial int NtQueryInformationFile(SafeFileHandle handle, out IoStatusBlock status, out uint information, int length, int informationClass);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ntdll.dll")]
    private static partial int NtQueryInformationFile(SafeFileHandle handle, out IoStatusBlock status, out PipeLocalInformation information, int length, int informationClass);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ntdll.dll")]
    private static partial int NtQueryInformationFile(SafeFileHandle handle, out IoStatusBlock status, [Out] byte[] information, int length, int informationClass);

    /// <summary>One client's standard handle: which it is, how it is made, and what the client's own answered.</summary>
    private sealed record ClientPipe(string Name, bool Reads, Func<(SafeFileHandle Server, SafeFileHandle Client)> Make, PipeKind Measured);

    /// <summary>What a pipe's end says it is.</summary>
    /// <param name="Mode">Its mode, <c>FILE_SYNCHRONOUS_IO_NONALERT</c> on every client's handle.</param>
    /// <param name="Access">Its access mask.</param>
    /// <param name="Type">The pipe's type: 0 bytes, 1 messages, 2 bytes with remote clients refused.</param>
    /// <param name="Configuration">Which way it goes: 0 to the parent, 1 to the server, 2 both.</param>
    /// <param name="MaximumInstances">How many instances its name may have.</param>
    /// <param name="InboundQuota">The buffer towards the parent, in bytes.</param>
    /// <param name="OutboundQuota">The buffer towards the server, in bytes.</param>
    /// <param name="IsClientEnd">Whether it is the pipe's client end.</param>
    /// <param name="NamedAs">How its name begins, or nothing when it has none.</param>
    private sealed record PipeKind(uint Mode, uint Access, uint Type, uint Configuration, uint MaximumInstances, uint InboundQuota, uint OutboundQuota, bool IsClientEnd, string NamedAs)
    {
        /// <summary>The kind as a failure says it, its mode and its access in hexadecimal.</summary>
        /// <returns>The words.</returns>
        public override string ToString() => string.Create(
            CultureInfo.InvariantCulture,
            $"mode 0x{Mode:X}, access 0x{Access:X}, type {Type}, configuration {Configuration}, instances {MaximumInstances}, quotas {InboundQuota}/{OutboundQuota}, {(IsClientEnd ? "client" : "server")} end, name '{NamedAs}'");
    }


    /// <summary><c>FILE_PIPE_LOCAL_INFORMATION</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct PipeLocalInformation
    {
        public uint Type;
        public uint Configuration;
        public uint MaximumInstances;
        public uint CurrentInstances;
        public uint InboundQuota;
        public uint ReadDataAvailable;
        public uint OutboundQuota;
        public uint WriteQuotaAvailable;
        public uint State;
        public uint End;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        public nint Status;
        public nint Information;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public nint Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        public int Length;
        public nint RootDirectory;
        public nint ObjectName;
        public uint Attributes;
        public nint SecurityDescriptor;
        public nint SecurityQualityOfService;
    }
}
