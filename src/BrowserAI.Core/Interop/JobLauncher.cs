// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Interop;

/// <summary>
/// Starts a child process that is in a job object from the instant it exists, with its three
/// standard streams redirected.
/// </summary>
/// <remarks>
/// <para>
/// .NET cannot do this. <c>Process.Start</c> followed by <c>AssignProcessToJobObject</c> leaks:
/// what the child starts before the assignment stays outside the job.
/// <c>PROC_THREAD_ATTRIBUTE_JOB_LIST</c> makes the job part of the creation. Starting suspended,
/// assigning and resuming leaves a suspended process behind when BrowserAI dies in between.
/// </para>
/// <para>
/// An app execution alias, such as the Microsoft Store's PowerShell, is still started suspended,
/// because Windows refuses the job list for a packaged program with <c>ERROR_ACCESS_DENIED</c>. It
/// also gets the desktop-app policy, or everything it starts would leave the job
/// (<c>internals/kb/windows.md</c>).
/// </para>
/// <para>
/// Redirection needs <c>bInheritHandles=TRUE</c>, which passes on every inheritable handle of the
/// process. So each launch names the exact three it passes on; see
/// <see cref="ProcessAttributeList"/>.
/// </para>
/// <para>
/// Every start first reads the file it is to start and refuses one that is not a Windows program;
/// see <see cref="WhyNotAProgramAsync"/>.
/// </para>
/// </remarks>
internal static partial class JobLauncher
{
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const uint CreateNoWindow = 0x08000000;
    private const uint CreateSuspended = 0x00000004;
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const uint DesktopAppBreakawayDisableProcessTree = 0x00000002;
    private const uint FileAttributeReparsePoint = 0x00000400;
    private const uint InvalidFileAttributes = 0xFFFFFFFF;
    private const uint IoReparseTagAppExecLink = 0x8000001B;
    private const uint FileReadAttributes = 0x00000080;
    private const uint FileShareAll = 0x00000007;
    private const uint OpenExisting = 3;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const int FileAttributeTagInformation = 9;
    private const uint StartFUseStdHandles = 0x00000100;
    private const uint StartFUseShowWindow = 0x00000001;
    private const ushort ShowNoActivate = 4;
    private const int ErrorInsufficientBuffer = 122;

    // ERROR_BAD_EXE_FORMAT, the code CreateProcessW itself gives for a file that is not a valid Windows
    // program.
    private const int ErrorBadExeFormat = 193;

    // ProcThreadAttributeJobList = 13, marked as a thread-creation attribute: 13 |
    // PROC_THREAD_ATTRIBUTE_INPUT (0x00020000).
    private static readonly nuint ProcThreadAttributeJobList = 0x0002000D;

    // ProcThreadAttributeHandleList = 2 | 0x00020000.
    private static readonly nuint ProcThreadAttributeHandleList = 0x00020002;

    // ProcThreadAttributeDesktopAppPolicy = 18 | 0x00020000. For an app execution alias only.
    private static readonly nuint ProcThreadAttributeDesktopAppPolicy = 0x00020012;

    /// <summary>Starts <paramref name="command"/> inside <paramref name="job"/>.</summary>
    /// <param name="job">The job the child is created in.</param>
    /// <param name="command">The executable's absolute path. Nothing resolves it, and no shell sees it.</param>
    /// <param name="arguments">The arguments, unquoted.</param>
    /// <param name="workingDirectory">The child's working directory. Never inherited.</param>
    /// <param name="environment">The child's whole environment. It replaces this process's own.</param>
    /// <param name="desktop">
    /// The desktop the child is created on, as <c>station\desktop</c>, or <see langword="null"/> for
    /// this process's own. The product never names one, because the stray sweep finds a browser's
    /// window on its own desktop only. The suite does, to keep a test's window off the screen:
    /// <c>CREATE_NO_WINDOW</c> hides a console and no other window.
    /// </param>
    /// <returns>The running child, with its three streams.</returns>
    public static async Task<LaunchedProcess> Start(
        JobObject job,
        string command,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string> environment,
        string? desktop = null)
    {
        ArgumentNullException.ThrowIfNull(job);

        return await StartCore(job, command, arguments, workingDirectory, environment, desktop).ConfigureAwait(false);
    }

    /// <summary>
    /// Starts <paramref name="command"/> in no job, with the same three pipes as <see cref="Start"/>.
    /// </summary>
    /// <remarks>
    /// What the child starts keeps running after it has gone, which a job's close would prevent:
    /// RegisterAI starts a client's own updater, and ending that halfway through a write would break
    /// the client.
    /// </remarks>
    public static Task<LaunchedProcess> StartOutsideAnyJob(
        string command,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string> environment) =>
        StartCore(null, command, arguments, workingDirectory, environment, desktop: null);

    private static async Task<LaunchedProcess> StartCore(
        JobObject? job,
        string command,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string> environment,
        string? desktop)
    {
        ArgumentNullException.ThrowIfNull(command);

        // First of all, so that a file that is no program can never reach CreateProcessW, whatever else is
        // wrong with the call.
        await RefuseWhatIsNotAProgramAsync(command).ConfigureAwait(false);

        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(workingDirectory);
        ArgumentNullException.ThrowIfNull(environment);

        // An app execution alias cannot be given the job list. It is started suspended and assigned below.
        var packaged = job is not null && IsAppExecutionAlias(command);

        var pipes = ChildPipes.Create();

        // On the native heap, because STARTUPINFO carries a pointer that CreateProcessW reads during the
        // call.
        var desktopName = desktop is null ? nint.Zero : Marshal.StringToHGlobalUni(desktop);

        try
        {
            // The attribute list requires the three handles that STARTUPINFO names below.
            using var attributes = ProcessAttributeList.For(
                packaged ? null : job,
                [pipes.ChildStandardInput, pipes.ChildStandardOutput, pipes.ChildStandardError],
                keepDescendantsInThePackage: packaged);

            var commandLine = BuildCommandLine(command, arguments);
            var environmentBlock = BuildEnvironmentBlock(environment);

            var startupInfo = default(StartupInfoEx);
            startupInfo.StartupInfo.Cb = Unsafe.SizeOf<StartupInfoEx>();

            // A STARTUPINFO field does nothing without the flag that makes Windows read it, so each field below
            // has its flag here.
            startupInfo.StartupInfo.Flags = StartFUseStdHandles | StartFUseShowWindow;
            startupInfo.StartupInfo.StdInput = pipes.ChildStandardInput;
            startupInfo.StartupInfo.StdOutput = pipes.ChildStandardOutput;
            startupInfo.StartupInfo.StdError = pipes.ChildStandardError;

            // Keeps a headed Chromium from taking the focus from the person at the computer. CREATE_NO_WINDOW
            // below covers a console only.
            // Chromium 1247 stays in the background with this flag and takes the foreground without it; Firefox
            // 1553 takes it either way (internals/kb/windows.md). To check that again, the foreground
            // window must belong to an ancestor of the launching process: Windows otherwise refuses every
            // change of foreground, and both cases look the same.
            // A private desktop is no way out, because the stray sweep would no longer find any browser's
            // window.
            startupInfo.StartupInfo.ShowWindow = ShowNoActivate;

            // The one field without a flag: CreateProcessW reads it whenever it is not NULL, and NULL means
            // this process's own desktop.
            startupInfo.StartupInfo.Desktop = desktopName;

            startupInfo.AttributeList = attributes.Pointer;

            // The executable is named here as well as in the command line, so that Windows never looks it up on
            // the PATH and never splits the path at a space.
            if (!CreateProcessW(
                    command,
                    commandLine,
                    nint.Zero,
                    nint.Zero,
                    bInheritHandles: true,
                    ExtendedStartupInfoPresent | CreateUnicodeEnvironment | CreateNoWindow | (packaged ? CreateSuspended : 0u),
                    environmentBlock,
                    workingDirectory,
                    ref startupInfo,
                    out var information))
            {
                throw new Win32Exception(
                    Marshal.GetLastPInvokeError(),
                    $"CreateProcessW could not start '{command}' in '{workingDirectory}'.");
            }

            // After the call: nothing else uses `job` here, so without this it could be collected while
            // CreateProcessW still reads its handle.
            GC.KeepAlive(job);

            // Before the launch returns, because what the child starts inherits its disk priority from this
            // moment on.
            job?.LowerTheDiskOf(information.Process, (int)information.ProcessId);

            if (packaged)
            {
                // Before its first instruction runs, so that it cannot start anything outside the job.
                JoinAndResume(job!, information, command);
            }

            // Nothing needs the thread handle: the child is running.
            _ = CloseHandle(information.Thread);

            // Disposing the pipes below closes the child's ends, which must not stay open here, or a read of its
            // output never sees the end of it and hangs without an error.
            var (standardInput, standardOutput, standardError) = pipes.ReleaseParentEnds();

#pragma warning disable CA2000 // LaunchedProcess takes ownership of the handle and the three streams.
            return new LaunchedProcess(
                new SafeProcessHandle(information.Process, ownsHandle: true),
                (int)information.ProcessId,
                standardInput,
                standardOutput,
                standardError);
#pragma warning restore CA2000
        }
        finally
        {
            pipes.Dispose();

            if (desktopName != nint.Zero)
            {
                Marshal.FreeHGlobal(desktopName);
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="path"/> is an app execution alias: the reparse point a packaged (MSIX)
    /// app puts on the search path, under <c>%LOCALAPPDATA%\Microsoft\WindowsApps</c>.
    /// </summary>
    /// <remarks>
    /// Read from the file's own reparse tag, so a junction or a symbolic link is not mistaken for one.
    /// What it cannot read answers <see langword="false"/>, and the launch then fails with the error
    /// <c>CreateProcessW</c> gives.
    /// </remarks>
    internal static bool IsAppExecutionAlias(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var attributes = GetFileAttributesW(path);

        if (attributes == InvalidFileAttributes || (attributes & FileAttributeReparsePoint) == 0)
        {
            return false;
        }

        using var handle = CreateFileW(
            path,
            FileReadAttributes,
            FileShareAll,
            nint.Zero,
            OpenExisting,
            FileFlagOpenReparsePoint | FileFlagBackupSemantics,
            nint.Zero);

        return !handle.IsInvalid
            && GetFileInformationByHandleEx(handle, FileAttributeTagInformation, out var tag, (uint)Unsafe.SizeOf<FileAttributeTagInfo>())
            && (tag.FileAttributes & FileAttributeReparsePoint) != 0
            && tag.ReparseTag == IoReparseTagAppExecLink;
    }

    /// <summary>
    /// Why the file at <paramref name="command"/> may not be started, or <see langword="null"/> when it
    /// may.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Handed a text file named <c>.exe</c>, <c>CreateProcessW</c> shows Windows' dialog "Unsupported
    /// 16-Bit Application" to the person at the computer and returns only when it is closed
    /// (<c>internals/kb/windows.md</c>). So the PE header is read first, and only the Windows
    /// subsystem (2) and the console subsystem (3) are started.
    /// </para>
    /// <para>
    /// A file that is not there and an app execution alias are left to <c>CreateProcessW</c>. A file
    /// that is replaced between this read and the start is started as it is then.
    /// </para>
    /// </remarks>
    internal static async Task<string?> WhyNotAProgramAsync(string command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);

        var subsystem = await Runtime.PeSubsystem.OfAsync(command).ConfigureAwait(false);

        if (subsystem is Runtime.PeSubsystem.WindowsGui or Runtime.PeSubsystem.WindowsCui)
        {
            return null;
        }

        if (subsystem is null && (!File.Exists(command) || IsAppExecutionAlias(command)))
        {
            return null;
        }

        var found = subsystem is { } declared
            ? $"its PE header declares subsystem {declared.ToString(System.Globalization.CultureInfo.InvariantCulture)}"
            : "no PE header could be read from it";

        return $"'{command}' was not started, because {found}: only a Windows program, whose header declares subsystem 2 or 3, is started.";
    }

    /// <summary>
    /// Refuses a file that is not a Windows program with <c>ERROR_BAD_EXE_FORMAT</c>, before anything
    /// is created.
    /// </summary>
    private static async Task RefuseWhatIsNotAProgramAsync(string command)
    {
        if (await WhyNotAProgramAsync(command).ConfigureAwait(false) is { } why)
        {
            throw new Win32Exception(ErrorBadExeFormat, why);
        }
    }

    /// <summary>
    /// Puts a suspended packaged child in its job and lets it run, or ends it when either step is
    /// refused.
    /// </summary>
    /// <remarks>
    /// A parent that dies between the creation and the assignment leaves a suspended child behind. It
    /// has run nothing and started nothing.
    /// </remarks>
    private static void JoinAndResume(JobObject job, ProcessInformation information, string command)
    {
        if (!AssignProcessToJobObject(job.Handle, information.Process))
        {
            var error = Marshal.GetLastPInvokeError();
            EndBeforeItRan(information);
            throw new Win32Exception(error, $"AssignProcessToJobObject could not put '{command}' in its job, so it was ended before it ran.");
        }

        if (ResumeThread(information.Thread) == uint.MaxValue)
        {
            var error = Marshal.GetLastPInvokeError();
            EndBeforeItRan(information);
            throw new Win32Exception(error, $"ResumeThread could not start '{command}' after it joined its job, so it was ended.");
        }
    }

    /// <summary>Ends a child this launch created and closes both of its handles.</summary>
    private static void EndBeforeItRan(ProcessInformation information)
    {
        _ = TerminateProcess(information.Process, 1);
        _ = CloseHandle(information.Thread);
        _ = CloseHandle(information.Process);
    }

    /// <summary>
    /// Starts <paramref name="command"/> inside <paramref name="job"/>, inheriting no handle and with
    /// no redirected stream.
    /// </summary>
    /// <remarks>
    /// For a child that lives for hours and must hold none of its parent's handles. Its output goes to
    /// a console without a window that nothing reads. A pipe that nobody drains would stop the child as
    /// soon as it is full.
    /// </remarks>
    public static async Task<JobMember> StartInJob(
        JobObject job,
        string command,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string> environment)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(command);

        // Before the other arguments are read, for the reason StartCore gives.
        await RefuseWhatIsNotAProgramAsync(command).ConfigureAwait(false);

        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(workingDirectory);
        ArgumentNullException.ThrowIfNull(environment);

        using var attributes = ProcessAttributeList.For(job, []);

        var commandLine = BuildCommandLine(command, arguments);
        var environmentBlock = BuildEnvironmentBlock(environment);

        var startup = default(StartupInfoEx);
        startup.StartupInfo.Cb = Unsafe.SizeOf<StartupInfoEx>();
        startup.AttributeList = attributes.Pointer;

        if (!CreateProcessW(
                command,
                commandLine,
                nint.Zero,
                nint.Zero,
                bInheritHandles: false,
                ExtendedStartupInfoPresent | CreateUnicodeEnvironment | CreateNoWindow,
                environmentBlock,
                workingDirectory,
                ref startup,
                out var information))
        {
            throw new Win32Exception(
                Marshal.GetLastPInvokeError(),
                $"CreateProcessW could not start '{command}' in '{workingDirectory}'.");
        }

        // After the call, for the reason StartCore gives.
        GC.KeepAlive(job);

        job.LowerTheDiskOf(information.Process, (int)information.ProcessId);

        _ = CloseHandle(information.Thread);

        var created = ProcessLiveness.TryCreationTimeOf(information.Process, out var creationFileTime) ? creationFileTime : 0;

#pragma warning disable CA2000 // JobMember takes ownership of the handle, and the caller owns the member.
        return new JobMember(new SafeProcessHandle(information.Process, ownsHandle: true), (int)information.ProcessId, created);
#pragma warning restore CA2000
    }

    /// <summary>
    /// Quotes an argument list the way <c>CommandLineToArgvW</c> unquotes it, into a buffer that
    /// <c>CreateProcessW</c> may write into. The buffer is never empty and ends in NUL.
    /// </summary>
    internal static char[] BuildCommandLine(string command, IReadOnlyList<string> arguments)
    {
        var builder = new StringBuilder();
        AppendArgument(builder, command);

        foreach (var argument in arguments)
        {
            AppendArgument(builder, argument);
        }

        // The buffer is passed as a pointer, so it needs the NUL at its end.
        var buffer = new char[builder.Length + 1];
        builder.CopyTo(0, buffer, 0, builder.Length);
        return buffer;
    }

    private static void AppendArgument(StringBuilder builder, string argument)
    {
        if (builder.Length is not 0)
        {
            _ = builder.Append(' ');
        }

        if (argument.Length is not 0 && argument.AsSpan().IndexOfAny(" \t\n\v\"") < 0)
        {
            _ = builder.Append(argument);
            return;
        }

        _ = builder.Append('"');

        for (var i = 0; i < argument.Length; i++)
        {
            var backslashes = 0;

            while (i < argument.Length && argument[i] is '\\')
            {
                i++;
                backslashes++;
            }

            if (i == argument.Length)
            {
                // Doubled, or they would escape the closing quote.
                _ = builder.Append('\\', backslashes * 2);
                break;
            }

            _ = argument[i] is '"'
                ? builder.Append('\\', (backslashes * 2) + 1).Append('"')
                : builder.Append('\\', backslashes).Append(argument[i]);
        }

        _ = builder.Append('"');
    }

    /// <summary>
    /// Builds the <c>name=value\0...\0\0</c> block that <c>CREATE_UNICODE_ENVIRONMENT</c> expects,
    /// sorted as Windows expects it.
    /// </summary>
    /// <remarks>
    /// An empty environment still gives one NUL. A buffer of length zero would reach Windows as
    /// <see langword="null"/>, which means that the child inherits the parent's environment.
    /// </remarks>
    internal static char[] BuildEnvironmentBlock(IReadOnlyDictionary<string, string> environment)
    {
        var builder = new StringBuilder();

        foreach (var (name, value) in environment.OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase))
        {
            _ = builder.Append(name).Append('=').Append(value).Append('\0');
        }

        _ = builder.Append('\0');

        var buffer = new char[builder.Length];
        builder.CopyTo(0, buffer, 0, builder.Length);
        return buffer;
    }

#pragma warning disable CS0649 // Filled in by the kernel; several fields exist only to make the struct the size Windows expects.
    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Cb;
        public nint Reserved;
        public nint Desktop;
        public nint Title;
        public int X;
        public int Y;
        public int XSize;
        public int YSize;
        public int XCountChars;
        public int YCountChars;
        public int FillAttribute;
        public uint Flags;
        public ushort ShowWindow;
        public ushort Reserved2Length;
        public nint Reserved2;
        public nint StdInput;
        public nint StdOutput;
        public nint StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public StartupInfo StartupInfo;
        public nint AttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process;
        public nint Thread;
        public uint ProcessId;
        public uint ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileAttributeTagInfo
    {
        public uint FileAttributes;
        public uint ReparseTag;
    }

#pragma warning restore CS0649

    /// <summary>
    /// The attribute list that carries the job and the exact set of handles the child may inherit. It
    /// must live until <c>CreateProcessW</c> has returned.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Without the exact set a child inherits the pipe ends of every launch that is under way on
    /// another thread. It then holds a sibling's output open for its whole life, so that sibling's
    /// reads never end and it never closes cleanly, and it holds this process's own standard output,
    /// which carries the protocol.
    /// </para>
    /// <para>
    /// Every handle in the list must be valid and inheritable, <c>bInheritHandles</c> must be
    /// <c>TRUE</c>, and the standard handles that <c>STARTUPINFO</c> names must be in it.
    /// </para>
    /// </remarks>
    private sealed class ProcessAttributeList : IDisposable
    {
        private readonly SafeJobHandle? _job;
        private readonly nint _jobHandleStorage;
        private readonly nint _handleListStorage;
        private readonly nint _policyStorage;

        private ProcessAttributeList(nint list, SafeJobHandle? job, nint jobHandleStorage, nint handleListStorage, nint policyStorage)
        {
            Pointer = list;
            _job = job;
            _jobHandleStorage = jobHandleStorage;
            _handleListStorage = handleListStorage;
            _policyStorage = policyStorage;
        }

        public nint Pointer { get; }

        public static ProcessAttributeList For(JobObject? job, IReadOnlyList<nint> inheritable, bool keepDescendantsInThePackage = false)
        {
            // Windows accepts no empty handle list, so a launch that passes nothing on has none. An app
            // execution alias gets the policy in place of a job.
            var attributes = (job is null ? 0 : 1) + (keepDescendantsInThePackage ? 1 : 0) + (inheritable.Count is 0 ? 0 : 1);

            // The first call always fails with ERROR_INSUFFICIENT_BUFFER and reports the size.
            var size = nuint.Zero;

            if (InitializeProcThreadAttributeList(nint.Zero, attributes, 0, ref size))
            {
                throw new Win32Exception("InitializeProcThreadAttributeList unexpectedly succeeded while sizing the buffer.");
            }

            var error = Marshal.GetLastPInvokeError();

            if (error is not ErrorInsufficientBuffer)
            {
                throw new Win32Exception(error, "Could not size the process attribute list.");
            }

            var list = Marshal.AllocHGlobal((nint)size);
            var jobStorage = nint.Zero;
            var handleStorage = nint.Zero;
            var policyStorage = nint.Zero;
            var counted = false;

            try
            {
                if (!InitializeProcThreadAttributeList(list, attributes, 0, ref size))
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not initialise the process attribute list.");
                }

                // A reference on the job's handle, taken before its raw value is read and given back in Dispose,
                // after CreateProcessW. Without it a teardown on another thread could close the handle, and Windows
                // reuses handle values, so the child could be created in another session's job.
                if (job is not null)
                {
                    job.Handle.DangerousAddRef(ref counted);

                    // On the native heap, because the attribute list keeps pointers and not copies.
                    jobStorage = Marshal.AllocHGlobal(nint.Size);
                    Marshal.WriteIntPtr(jobStorage, job.Handle.DangerousGetHandle());

                    if (!UpdateProcThreadAttribute(list, 0, ProcThreadAttributeJobList, jobStorage, (nuint)nint.Size, nint.Zero, nint.Zero))
                    {
                        throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not put the job object on the process attribute list.");
                    }
                }

                if (keepDescendantsInThePackage)
                {
                    policyStorage = Marshal.AllocHGlobal(sizeof(uint));
                    Marshal.WriteInt32(policyStorage, (int)DesktopAppBreakawayDisableProcessTree);

                    if (!UpdateProcThreadAttribute(list, 0, ProcThreadAttributeDesktopAppPolicy, policyStorage, sizeof(uint), nint.Zero, nint.Zero))
                    {
                        throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not put the desktop-app policy on the process attribute list.");
                    }
                }

                if (inheritable.Count is 0)
                {
                    return new ProcessAttributeList(list, job?.Handle, jobStorage, handleStorage, policyStorage);
                }

                var handleListBytes = nint.Size * inheritable.Count;
                handleStorage = Marshal.AllocHGlobal(handleListBytes);

                for (var i = 0; i < inheritable.Count; i++)
                {
                    Marshal.WriteIntPtr(handleStorage, i * nint.Size, inheritable[i]);
                }

                if (!UpdateProcThreadAttribute(list, 0, ProcThreadAttributeHandleList, handleStorage, (nuint)handleListBytes, nint.Zero, nint.Zero))
                {
                    throw new Win32Exception(
                        Marshal.GetLastPInvokeError(),
                        "Could not restrict the child's inherited handles to this launch's own three. Every handle in the list must be inheritable and valid.");
                }

                return new ProcessAttributeList(list, job?.Handle, jobStorage, handleStorage, policyStorage);
            }
            catch
            {
                if (counted)
                {
                    job!.Handle.DangerousRelease();
                }

                Free(jobStorage);
                Free(handleStorage);
                Free(policyStorage);
                DeleteProcThreadAttributeList(list);
                Marshal.FreeHGlobal(list);
                throw;
            }
        }

        public void Dispose()
        {
            DeleteProcThreadAttributeList(Pointer);
            Marshal.FreeHGlobal(Pointer);
            Free(_jobHandleStorage);
            Free(_handleListStorage);
            Free(_policyStorage);

            // The other half of the DangerousAddRef in For. The caller's `using` puts this after the launch.
            _job?.DangerousRelease();
        }

        private static void Free(nint storage)
        {
            if (storage != nint.Zero)
            {
                Marshal.FreeHGlobal(storage);
            }
        }
    }

    /// <summary>
    /// The three pipe pairs. The child's ends are inheritable and synchronous; the parent's are
    /// neither, so a read that waits on a quiet child blocks no thread.
    /// </summary>
    internal sealed class ChildPipes : IDisposable
    {
        private SafeFileHandle? _parentStandardInput;
        private SafeFileHandle? _parentStandardOutput;
        private SafeFileHandle? _parentStandardError;
        private Stream? _standardInput;
        private Stream? _standardOutput;
        private Stream? _standardError;
        private nint _childStandardInput;
        private nint _childStandardOutput;
        private nint _childStandardError;

        public nint ChildStandardInput => _childStandardInput;

        public nint ChildStandardOutput => _childStandardOutput;

        public nint ChildStandardError => _childStandardError;

        /// <summary>Makes the three pipes, and the stream of each of the parent's ends.</summary>
        /// <remarks>
        /// The streams are made here, before there is a child: one that cannot be made after the launch would
        /// leave a child running that nobody holds, and in no job nobody could end it.
        /// </remarks>
        /// <param name="streamOf">Makes a stream of one of the parent's ends. Only a test gives another.</param>
        public static ChildPipes Create(Func<SafeFileHandle, FileAccess, Stream>? streamOf = null)
        {
            var pipes = new ChildPipes();

            streamOf ??= static (end, access) => new FileStream(end, access, bufferSize: 0, isAsync: true);

            try
            {
                (pipes._parentStandardInput, pipes._childStandardInput) = NamedPipes.CreateChildPipe(childReads: true);
                (pipes._parentStandardOutput, pipes._childStandardOutput) = NamedPipes.CreateChildPipe(childReads: false);
                (pipes._parentStandardError, pipes._childStandardError) = NamedPipes.CreateChildPipe(childReads: false);

                pipes._standardInput = streamOf(pipes._parentStandardInput, FileAccess.Write);
                pipes._standardOutput = streamOf(pipes._parentStandardOutput, FileAccess.Read);
                pipes._standardError = streamOf(pipes._parentStandardError, FileAccess.Read);

                return pipes;
            }
            catch
            {
                pipes.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Hands the parent's three ends to the caller, so that <see cref="Dispose"/> closes only the
        /// child's.
        /// </summary>
        public (Stream StandardInput, Stream StandardOutput, Stream StandardError) ReleaseParentEnds()
        {
            var released = (_standardInput!, _standardOutput!, _standardError!);

            (_standardInput, _standardOutput, _standardError) = (null, null, null);
            (_parentStandardInput, _parentStandardOutput, _parentStandardError) = (null, null, null);

            return released;
        }

        public void Dispose()
        {
            _standardInput?.Dispose();
            _standardOutput?.Dispose();
            _standardError?.Dispose();
            _parentStandardInput?.Dispose();
            _parentStandardOutput?.Dispose();
            _parentStandardError?.Dispose();
            Close(ref _childStandardInput);
            Close(ref _childStandardOutput);
            Close(ref _childStandardError);
        }

        private static void Close(ref nint handle)
        {
            if (handle != nint.Zero)
            {
                _ = CloseHandle(handle);
                handle = nint.Zero;
            }
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcessW(
        string? lpApplicationName,
        Span<char> lpCommandLine,
        nint lpProcessAttributes,
        nint lpThreadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
        uint dwCreationFlags,
        ReadOnlySpan<char> lpEnvironment,
        string? lpCurrentDirectory,
        ref StartupInfoEx lpStartupInfo,
        out ProcessInformation lpProcessInformation);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InitializeProcThreadAttributeList(
        nint lpAttributeList,
        int dwAttributeCount,
        int dwFlags,
        ref nuint lpSize);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UpdateProcThreadAttribute(
        nint lpAttributeList,
        uint dwFlags,
        nuint attribute,
        nint lpValue,
        nuint cbSize,
        nint lpPreviousValue,
        nint lpReturnSize);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial void DeleteProcThreadAttributeList(nint lpAttributeList);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint hObject);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(SafeJobHandle hJob, nint hProcess);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint ResumeThread(nint hThread);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(nint hProcess, uint uExitCode);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetFileAttributesW(string lpFileName);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        nint lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        nint hTemplateFile);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(
        SafeFileHandle hFile,
        int fileInformationClass,
        out FileAttributeTagInfo lpFileInformation,
        uint dwBufferSize);
}

/// <summary>
/// A process <see cref="JobLauncher.StartInJob"/> started, with its handle held open to be waited
/// on.
/// </summary>
/// <param name="handle">The process handle. This object owns it.</param>
/// <param name="processId">The pid.</param>
/// <param name="createdFileTime">
/// Its creation time, which with the pid is its identity; zero when it could not be read.
/// </param>
internal sealed class JobMember(SafeProcessHandle handle, int processId, long createdFileTime) : IDisposable
{
    /// <summary>The process handle, which signals when the process exits.</summary>
    public SafeProcessHandle Handle { get; } = handle;

    public int ProcessId { get; } = processId;

    public long CreatedFileTime { get; } = createdFileTime;

    /// <inheritdoc />
    public void Dispose() => Handle.Dispose();
}
