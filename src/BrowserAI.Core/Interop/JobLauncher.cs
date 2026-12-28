// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Interop;

/// <summary>
/// Starts a child process that is a member of a job object <b>from the instant
/// it exists</b>, with its three standard streams redirected.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this is a P/Invoke and not <c>Process.Start</c>.</b> The correct
/// pattern cannot be expressed in .NET at all: <c>ProcessStartInfo</c> has no
/// creation-flags surface and the framework exposes no job-object API. The
/// obvious substitute -- start the process, then call
/// <c>AssignProcessToJobObject</c> -- was measured leaking <b>2 escapees</b>,
/// because the child spawns grandchildren in the window before the assignment
/// lands. <c>PROC_THREAD_ATTRIBUTE_JOB_LIST</c> makes membership part of process
/// creation, so that window does not exist and nothing has to close it afterwards.
/// It also beats <c>CREATE_SUSPENDED</c> → assign → <c>ResumeThread</c>, which
/// measured equally clean but leaks a suspended process if the parent dies
/// mid-sequence.
/// </para>
/// <para>
/// ⚠️ <b>One launch takes that shape anyway: an app execution alias</b>, the file a
/// packaged (MSIX) app such as the Microsoft Store's PowerShell puts on the search path
/// -- <i>added 2026-11-18 by addition</i>, the maintainer's 188 a, in his words verbatim:
/// <i>"188 a - only surface this question again after you have verified if that solution
/// works."</i> Windows refuses <c>PROC_THREAD_ATTRIBUTE_JOB_LIST</c> for such a launch
/// with <c>ERROR_ACCESS_DENIED</c>, with or without a desktop-app policy beside it, and
/// a packaged process started by a process already in the job, or with one as its
/// <c>PROC_THREAD_ATTRIBUTE_PARENT_PROCESS</c>, is not in the job at all. So an alias is
/// started suspended with <c>PROC_THREAD_ATTRIBUTE_DESKTOP_APP_POLICY</c> set to
/// <c>PROCESS_CREATION_DESKTOP_APP_BREAKAWAY_DISABLE_PROCESS_TREE</c>, assigned and then
/// resumed. Without the policy what it starts is created outside the job and survives
/// its close; with it every descendant was in the job and gone at the close and when the
/// launcher was ended
/// ([kb](../../../internals/kb/windows/processes.md#a-packaged-executable-is-refused-a-job-list-and-what-it-starts-leaves-the-job-unless-the-desktop-app-policy-keeps-it----measured-2026-11-18)).
/// Every other launch is unchanged and takes the job list.
/// </para>
/// <para>
/// <b>The command line is a <see cref="char"/> buffer, not a string.</b>
/// <c>CreateProcessW</c> mutates the buffer it is given, so passing a managed
/// string is undefined behaviour, and <c>[LibraryImport]</c> does not support
/// <c>StringBuilder</c> -- the usual workaround. A writable array is the only
/// shape that is correct in both directions.
/// </para>
/// <para>
/// ⚠️ <b>And the declaration says <i>buffer</i> and not <i>one char</i>
/// since 2026-08-19 (previously <c>ref char lpCommandLine</c> and
/// <c>ref char lpEnvironment</c>, called as <c>ref commandLine[0]</c>).</b>
/// Microsoft's own Win32 metadata generates a span for this parameter, and
/// <c>ref char</c> was weaker than the vendor's in three ways at once: it
/// carried no length, it made an empty buffer an
/// <see cref="IndexOutOfRangeException"/> at the indexer and not a
/// <see langword="null"/> the API accepts, and it said nothing about which of
/// the two buffers Windows writes back into. <c>Span&lt;char&gt;</c> for the
/// command line and <c>ReadOnlySpan&lt;char&gt;</c> for the environment now say
/// exactly that: the first is mutated in place -- <b>which is our array, because
/// the span is pinned, not copied</b> -- and the second is not.
/// <b>Nothing was known to be wrong with the old shape and nothing changed at
/// the call</b>; it was a signature that presents as a plausible wrong answer
/// and not as an error, which is the class this repository spends the most
/// on. The invariants the old form relied on and never stated are now stated
/// and asserted: <c>BuildCommandLine</c> and <c>BuildEnvironmentBlock</c> both
/// return a NUL-terminated, never-empty buffer, and
/// <c>InteropLayoutTests.TheTwoBuffersHandedToCreateProcessAreTerminatedAndNeverEmpty</c>
/// is red if either stops.
/// </para>
/// <para>
/// <b>Redirection forces <c>bInheritHandles=TRUE</c></b>, which is precisely why
/// <see cref="JobObject"/> is so careful about its own handle: with these three
/// pipes in play, an inheritable job handle would be duplicated into the child
/// and containment would fail silently. Only the three pipe ends the child needs
/// are left inheritable; ours are cleared before the process exists.
/// </para>
/// <para>
/// ⚠️ <b>Corrected 2026-08-18 (previously the paragraph above stood alone, and
/// its last sentence was true of one launch and false of the process).</b>
/// <c>bInheritHandles=TRUE</c> duplicates every inheritable handle <i>in the
/// process</i>, and with several sessions opening at once the pipe ends of a
/// launch in flight on another thread are inheritable too -- so each child got
/// its siblings' stdout and stderr write ends and held them for its whole life.
/// <c>PROC_THREAD_ATTRIBUTE_HANDLE_LIST</c> makes the inherited set exact and
/// not ambient; see <see cref="ProcessAttributeList"/> for what that closed.
/// </para>
/// <para>
/// ⚠️ <b>Every way in reads the file it is to start before it creates anything, since
/// 2026-12-21</b>, and refuses one that is there and is not a Windows program
/// (<see cref="WhyNotAProgramAsync"/>): handed a text file, <c>CreateProcessW</c> put a dialog
/// on the screen of the person at the machine and did not return until it was closed. The
/// read is asynchronous, so the three ways in return a task and keep their names.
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

    // ERROR_BAD_EXE_FORMAT, the code CreateProcessW itself gives a file that is not a
    // valid Windows program, and the one a refusal before it carries.
    private const int ErrorBadExeFormat = 193;

    // ProcThreadAttributeJobList = 13, marked as a thread-creation attribute:
    // 13 | PROC_THREAD_ATTRIBUTE_INPUT (0x00020000).
    private static readonly nuint ProcThreadAttributeJobList = 0x0002000D;

    // ProcThreadAttributeHandleList = 2, same encoding: 2 | 0x00020000. It makes
    // the inherited set EXACT and not "every inheritable handle in the
    // process", which is what bInheritHandles alone means.
    private static readonly nuint ProcThreadAttributeHandleList = 0x00020002;

    // ProcThreadAttributeDesktopAppPolicy = 18, same encoding: 18 | 0x00020000. Set on an
    // app execution alias only, and see the class remarks for why.
    private static readonly nuint ProcThreadAttributeDesktopAppPolicy = 0x00020012;

    /// <summary>
    /// Starts <paramref name="command"/> inside <paramref name="job"/>.
    /// </summary>
    /// <param name="job">The job the child is created in. Not modified.</param>
    /// <param name="command">The executable's absolute path. Nothing resolves it and no shell sees it.</param>
    /// <param name="arguments">Arguments, quoted for <c>CreateProcessW</c> here.</param>
    /// <param name="workingDirectory">The child's working directory. Required, never inherited.</param>
    /// <param name="environment">The child's complete environment block. It replaces ours instead of adding to it.</param>
    /// <param name="desktop">
    /// <para>
    /// The desktop the child is created on, as <c>station\desktop</c>, or
    /// <see langword="null"/> for this process's own. <b>The product never passes
    /// one</b>, for the reason the show-window comment below gives: a private
    /// desktop blinds the stray sweeper, whose message-window search is scoped to
    /// a desktop.
    /// </para>
    /// <para>
    /// <b>The suite does, and that is the whole reason it exists -- 2026-09-24,
    /// Q279.</b> A Windows-subsystem child shows its window whatever
    /// <c>CREATE_NO_WINDOW</c> says, because that flag governs a console and
    /// nothing else; the only thing that keeps a test's dialog off the screen of
    /// the person using the machine is a desktop nobody is looking at. The
    /// maintainer's rule, verbatim: <i>"make sure this focus stealing is not
    /// something that ends up in the testbed."</i>
    /// </para>
    /// </param>
    /// <returns>The running child, with its three streams.</returns>
    /// <exception cref="Win32Exception">
    /// Windows refused some step of the launch, named in the message; or the file is not a
    /// Windows program, <c>ERROR_BAD_EXE_FORMAT</c> naming it, and nothing was created.
    /// </exception>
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
    /// Starts <paramref name="command"/> in <b>no</b> job, with the three pipes
    /// <see cref="Start"/> gives a child and the same exact set of inherited handles.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-11 for RegisterAI</b>, the maintainer's decision 54: its runner read
    /// a <c>Process</c>'s redirected streams, which Windows makes synchronous, so each read
    /// held a thread. A child started here has overlapped pipes at the parent's end, and what
    /// it starts in turn keeps running after it has gone, as it did under
    /// <c>Process.Start</c>: a client's own updater, which a job's close would end mid-write,
    /// is the reason it is no job's.
    /// </remarks>
    /// <param name="command">The executable's absolute path. Nothing resolves it and no shell sees it.</param>
    /// <param name="arguments">Arguments, quoted for <c>CreateProcessW</c> here.</param>
    /// <param name="workingDirectory">The child's working directory. Required, never inherited.</param>
    /// <param name="environment">The child's complete environment block. It replaces ours instead of adding to it.</param>
    /// <returns>The running child, with its three streams.</returns>
    /// <exception cref="Win32Exception">
    /// Windows refused some step of the launch, named in the message; or the file is not a
    /// Windows program, <c>ERROR_BAD_EXE_FORMAT</c> naming it, and nothing was created.
    /// </exception>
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

        // ⚠️ BEFORE THE OTHER ARGUMENTS ARE READ, and before anything is created. A file
        // that is not a program is refused here, and because the checks below come after
        // it, an arm that hands a file and no environment holds the refusal with nothing
        // able to reach CreateProcessW, whichever way the read answers.
        await RefuseWhatIsNotAProgramAsync(command).ConfigureAwait(false);

        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(workingDirectory);
        ArgumentNullException.ThrowIfNull(environment);

        // An app execution alias cannot be given the job list, so it is started
        // suspended, kept with its descendants in its package's environment, and
        // assigned below: see the class remarks. Asked only for a launch into a job.
        var packaged = job is not null && IsAppExecutionAlias(command);

        var pipes = ChildPipes.Create();

        // Native, because STARTUPINFO carries a pointer and CreateProcessW reads it
        // during the call; freed in the finally below, after the call returns.
        var desktopName = desktop is null ? nint.Zero : Marshal.StringToHGlobalUni(desktop);

        try
        {
            // The job AND the exact set of handles this child may inherit. The
            // three named here are the three the STARTUPINFO below points at,
            // which the handle-list attribute requires.
            using var attributes = ProcessAttributeList.For(
                packaged ? null : job,
                [pipes.ChildStandardInput, pipes.ChildStandardOutput, pipes.ChildStandardError],
                keepDescendantsInThePackage: packaged);

            var commandLine = BuildCommandLine(command, arguments);
            var environmentBlock = BuildEnvironmentBlock(environment);

            var startupInfo = default(StartupInfoEx);
            startupInfo.StartupInfo.Cb = Unsafe.SizeOf<StartupInfoEx>();

            // ⚠️ EVERY FIELD BELOW IS PAIRED WITH THE FLAG THAT MAKES WINDOWS
            // READ IT, and a STARTUPINFO field with no flag beside it is not a
            // setting -- it is dead memory that reads like one. That is exactly
            // how the show-window half survived here unnoticed until 2026-08-23:
            // the struct has carried `ShowWindow` since it was written, and
            // without STARTF_USESHOWWINDOW `CreateProcessW` never looked at it.
            // `HouseRuleTests.EveryStartupInfoFieldIsPairedWithTheFlagThatMakesWindowsReadIt`
            // is what keeps the next one from doing the same.
            startupInfo.StartupInfo.Flags = StartFUseStdHandles | StartFUseShowWindow;
            startupInfo.StartupInfo.StdInput = pipes.ChildStandardInput;
            startupInfo.StartupInfo.StdOutput = pipes.ChildStandardOutput;
            startupInfo.StartupInfo.StdError = pipes.ChildStandardError;

            // MEASURED, AND NO LONGER BELT AND BRACES. Corrected 2026-08-24
            // (previously "BELT AND BRACES, AND DELIBERATELY NOT CALLED A FIX",
            // and "WHETHER CHROMIUM BEHAVES LIKE UNITY HERE IS UNMEASURED").
            // CREATE_NO_WINDOW below covers a CONSOLE child and does nothing at
            // all for a GUI child's first window, so this is still the only
            // thing in the launch that speaks to one -- and it is now measured
            // to be what keeps a headed Chromium off the foreground and not
            // a precaution against a guess. It stays a no-op on the path the
            // product normally takes, because nothing it starts headless shows a
            // window; the case it is for is a caller asking for a headed
            // session, which the product grants, and that Chromium is full-size,
            // on the primary monitor, and would otherwise be focused.
            //
            // Measured 2026-08-24, driving CreateProcessW directly against the
            // provisioned browsers with the foreground read from
            // GetForegroundWindow: Chromium (chromium-1237) did NOT take the
            // foreground with the flag and DID take it without; Firefox
            // (firefox-1539) took it in NEITHER arm, with a visible window of
            // its own as the positive control, so Firefox does not do this at
            // all
            // ([kb](../../../internals/kb/windows/processes.md#sw_shownoactivate-keeps-a-headed-chromium-off-the-foreground-and-firefox-never-takes-it----measured-2026-08-24)).
            //
            // ⚠️ Corrected 2026-10-03 @ chromium-1247 and firefox-1553, by
            // addition (previously "Firefox (firefox-1539) took it in NEITHER
            // arm ... so Firefox does not do this at all"). Measured the same
            // way, with an ancestor's window in front: Chromium 1247 still did
            // not take the foreground with the flag and took it without, and
            // Firefox 1553 TOOK it in both arms. So the flag keeps a headed
            // Chromium off the foreground and does not keep a headed Firefox
            // off it; whether a Firefox the product starts through node does
            // the same was not measured.
            //
            // ⚠️ IT IS ONE DISCRIMINATING TRIAL, AND WHOEVER RE-RUNS IT MUST
            // REPRODUCE THE CONDITION AND NOT THE COUNT. Three further trials
            // each way answered "no steal" on BOTH arms and discriminate nothing:
            // SPI_GETFOREGROUNDLOCKTIMEOUT on this machine is 2,147,483,647 ms --
            // about 24.8 days -- so Windows refuses a foreground change in the
            // general case and the two arms look identical. The trial that
            // separated them did so through the lock's own exception: the
            // foreground window belonged to VS Code, an ANCESTOR of the launching
            // process, so the child inherited the right to take the foreground.
            // Arrange that condition or the experiment reproduces the null and
            // reads as "the flag does nothing"
            // ([kb](../../../internals/kb/windows/detection.md#this-machines-foreground-lock-is-effectively-infinite-so-it-cannot-see-a-focus-steal----measured-2026-08-24)).
            //
            // ⚠️ SW_SHOWNOACTIVATE ALONE IS KNOWN NOT TO BE ENOUGH SOMEWHERE
            // ELSE, and that measurement is recorded here and not
            // rediscovered. The StationeersPlus rig measured it stealing focus
            // on 40 samples out of 40, because `wShowWindow` governs only the
            // first ShowWindow(SW_SHOWDEFAULT) and Unity called ShowWindow
            // itself afterwards; a separate desktop stole focus on 0 of 55, and
            // their own comment calls the show flag "belt and braces alongside
            // the desktop, not the mechanism". CHROMIUM DID NOT BEHAVE LIKE UNITY
            // in the trial above -- and one trial does not establish that it
            // never calls ShowWindow itself, so the Unity result stays here as
            // what says the failure mode is real. The desktop half is not
            // available to us regardless: FindWindowExW(HWND_MESSAGE, ...) is
            // scoped to a window station AND a desktop, so a private one blinds
            // the stray sweeper completely -- it would find no message windows,
            // sweep, and report success forever with its tests green (hazard R5),
            // and no split helps, because putting only the browsers there leaves
            // the sweeper on Default with the same blindness.
            startupInfo.StartupInfo.ShowWindow = ShowNoActivate;

            // ⚠️ THE ONE FIELD HERE WITH NO FLAG BESIDE IT, AND THAT IS NOT AN
            // OMISSION. `lpDesktop` has no STARTF_ bit: CreateProcessW reads it
            // whenever it is not NULL, and NULL means this process's own desktop,
            // which is what the product always asks for. The pairing scan knows
            // it as a field Windows reads unconditionally, and refuses a field it
            // does not know at all.
            startupInfo.StartupInfo.Desktop = desktopName;

            startupInfo.AttributeList = attributes.Pointer;

            // lpApplicationName is set as well as argv[0], so the executable is
            // never resolved through PATH and never re-split at a space -- the
            // failure mode that made `C:\Program Files\...` unlaunchable through
            // the SDK's shell-wrapping transport.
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

            // ⚠️ AFTER the call, which is the entire point of it being here and
            // not in ProcessAttributeList.For, where it used to be: For returns
            // before CreateProcessW runs, so a keep-alive inside it covered the
            // wrong window. `job` has no other use after the attribute list is
            // built, so without this the JIT is free to treat the parameter as
            // dead across the one call that reads the handle it names. The
            // ref-count taken in For is what makes the handle safe; this is what
            // makes the object holding it safe, and the two are different
            // problems.
            GC.KeepAlive(job);

            // Straight after the start, and before the launch returns: a child in a job of the
            // product's goes to Low disk priority, and what it starts from here on inherits
            // it. Its own first moment runs at the disk priority it inherited, which is Low
            // too since 2026-12-28, when the BrowserAI that starts it got it. A job of the
            // suite's changes nothing here.
            job?.LowerTheDiskOf(information.Process, (int)information.ProcessId);

            if (packaged)
            {
                // Into the job before its first instruction runs, so nothing it
                // starts can be created before the assignment.
                JoinAndResume(job!, information, command);
            }

            // The thread handle is of no use to anyone: the child is running,
            // not suspended, so there is nothing to resume.
            _ = CloseHandle(information.Thread);

            // Our ends of the child's three pipes stay open; the child's ends
            // must not. A stdout read that never sees EOF because the parent
            // still holds the write end is a hang with no error anywhere.
            var (standardInput, standardOutput, standardError) = pipes.ReleaseParentEnds();

#pragma warning disable CA2000 // LaunchedProcess takes ownership of the handle and the three streams, and closes all four; the caller owns it.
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
    /// Whether <paramref name="path"/> is an app execution alias: the reparse point a
    /// packaged (MSIX) app puts on the search path, such as the Microsoft Store's
    /// PowerShell under <c>%LOCALAPPDATA%\Microsoft\WindowsApps</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Read from the file's own reparse tag, and never from where it is.</b> A path
    /// that is not a reparse point at all costs one attribute query and answers
    /// <see langword="false"/>, which is every launch the product makes: its payload's
    /// <c>node.exe</c>, the browsers and RegisterAI are ordinary files. A reparse point
    /// is opened for its attributes alone, through the point and not to its target, and
    /// answers <see langword="true"/> only for <c>IO_REPARSE_TAG_APPEXECLINK</c>, so a
    /// junction or a symbolic link is not mistaken for one.
    /// </para>
    /// <para>
    /// <b>Anything it cannot read answers <see langword="false"/></b>, and the launch
    /// then goes the ordinary way and fails, if it fails, with the error
    /// <c>CreateProcessW</c> gives it today.
    /// </para>
    /// </remarks>
    /// <param name="path">The executable's absolute path.</param>
    /// <returns>Whether the launch has to take the packaged shape.</returns>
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
    /// Why the file at <paramref name="command"/> may not be started, or
    /// <see langword="null"/> when it may: a file that is there and is not a Windows program
    /// is refused.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Added 2026-12-21.</b> Handed a text file named <c>RegisterAI.exe</c> outside any
    /// job, <c>CreateProcessW</c> put Windows' dialog <i>"Unsupported 16-Bit Application"</i>
    /// on the screen of the person at the machine, owned by the process that made the call,
    /// and did not return until the dialog was closed, 3 min 43 s later
    /// ([kb](../../../internals/kb/windows/processes.md#a-text-file-named-exe-handed-to-createprocessw-puts-a-dialog-on-the-screen-and-holds-the-call-until-the-dialog-is-closed----measured-2026-12-21)).
    /// So the file's own PE header is read first (<see cref="Runtime.PeSubsystem.OfAsync"/>),
    /// and only a header that declares the Windows subsystem (2) or the console subsystem (3)
    /// is started.
    /// </para>
    /// <para>
    /// <b>Two files with no header that can be read are left to <c>CreateProcessW</c></b>,
    /// which answers them as it did before this: a file that is not there, with its own
    /// error, and an app execution alias (<see cref="IsAppExecutionAlias"/>), which cannot be
    /// opened for its contents and starts the packaged program it names.
    /// </para>
    /// <para>
    /// <b>What it leaves open is a swap between the read and the start</b>: a file replaced
    /// after its header was read is started as it is then. A handle that denies writes and
    /// deletes, held from the read to the start, would close it; the hazard index has the row.
    /// </para>
    /// </remarks>
    /// <param name="command">The executable's absolute path.</param>
    /// <returns>The sentence a refusal carries, or <see langword="null"/>.</returns>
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

    /// <summary>Refuses a file that is not a Windows program, before anything is created.</summary>
    /// <param name="command">The executable's absolute path.</param>
    /// <returns>The task.</returns>
    /// <exception cref="Win32Exception"><c>ERROR_BAD_EXE_FORMAT</c>, naming the file.</exception>
    private static async Task RefuseWhatIsNotAProgramAsync(string command)
    {
        if (await WhyNotAProgramAsync(command).ConfigureAwait(false) is { } why)
        {
            throw new Win32Exception(ErrorBadExeFormat, why);
        }
    }

    /// <summary>
    /// Puts a suspended packaged child in its job and lets its first thread run, or ends
    /// it before it ran when either step is refused.
    /// </summary>
    /// <remarks>
    /// <b>The window this shape has and the job list does not</b>, measured 2026-11-18 on
    /// this machine: the process exists inside <c>CreateProcessW</c>, whose packaged
    /// launch took 88 ms to 3.2 s, and outside every job of ours until the assignment,
    /// which took 72 µs to 44 ms. A parent ended inside that window leaves a suspended
    /// child behind, which has run nothing and started nothing. After the assignment the
    /// child and everything it starts end with the job.
    /// </remarks>
    /// <param name="job">The job it joins.</param>
    /// <param name="information">What <c>CreateProcessW</c> answered.</param>
    /// <param name="command">The executable, for the message.</param>
    /// <exception cref="Win32Exception">Windows refused the assignment or the resume; the child was ended.</exception>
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
    /// <param name="information">What <c>CreateProcessW</c> answered.</param>
    private static void EndBeforeItRan(ProcessInformation information)
    {
        _ = TerminateProcess(information.Process, 1);
        _ = CloseHandle(information.Thread);
        _ = CloseHandle(information.Process);
    }

    // ⚠️ DELETED 2026-12-21: `StartDetached`, the launch in no job that inherited
    // nothing and had a console of its own with no window on it, and the
    // `DetachedProcess` it answered with. Its one caller was the server's registry
    // reaper, which started Playwright's own `list()` after every close and never
    // waited for it; @playwright/mcp 0.0.88 writes no descriptor for a browser
    // BrowserAI starts, so the reaper went, and the launch with it.

    /// <summary>
    /// Starts <paramref name="command"/> inside <paramref name="job"/>, inheriting
    /// <b>nothing</b>, with no standard stream named and a console of its own that has
    /// no window on it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>One caller and one purpose: the coordinator starting the session host</b>,
    /// Q366 b, the maintainer's words of 2026-10-03, verbatim: <i>"Q366 b - lets go
    /// with a fully build option c."</i> The host is a member of the coordinator's
    /// kill-on-close job from the instant it exists, through
    /// <c>PROC_THREAD_ATTRIBUTE_JOB_LIST</c> as every child here is, so the
    /// coordinator's death takes it and everything it started; and it inherits
    /// nothing, because a process that lives for hours must hold none of its
    /// parent's handles. <i>Corrected 2026-12-21 (previously "the way
    /// <c>StartDetached</c>'s launch does"): that launch was deleted with the
    /// registry reaper, its one caller.</i>
    /// </para>
    /// <para>
    /// <b>Its output goes to a console nothing reads</b>: no standard handle is
    /// named, so with <c>CREATE_NO_WINDOW</c> a console-subsystem child is given a
    /// new console and writes into its screen buffer, which cannot fill. A pipe
    /// nobody drained would stop the host the first time it filled.
    /// </para>
    /// </remarks>
    /// <param name="job">The job the child is created in. Not modified.</param>
    /// <param name="command">The executable's absolute path. Nothing resolves it and no shell sees it.</param>
    /// <param name="arguments">Arguments, quoted for <c>CreateProcessW</c> here.</param>
    /// <param name="workingDirectory">The child's working directory. Required, never inherited.</param>
    /// <param name="environment">The child's complete environment block. It replaces ours instead of adding to it.</param>
    /// <returns>The running child, held open to be waited on.</returns>
    /// <exception cref="Win32Exception">
    /// Windows refused some step of the launch, named in the message; or the file is not a
    /// Windows program, <c>ERROR_BAD_EXE_FORMAT</c> naming it, and nothing was created.
    /// </exception>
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

        // After the call, for the reason Start gives: the attribute list names the
        // job's handle by value, and this keeps the object holding it alive across
        // the one call that reads it.
        GC.KeepAlive(job);

        // As Start does, for the reason it gives.
        job.LowerTheDiskOf(information.Process, (int)information.ProcessId);

        _ = CloseHandle(information.Thread);

        var created = ProcessLiveness.TryCreationTimeOf(information.Process, out var creationFileTime) ? creationFileTime : 0;

#pragma warning disable CA2000 // JobMember takes ownership of the handle and closes it; the caller owns the member.
        return new JobMember(new SafeProcessHandle(information.Process, ownsHandle: true), (int)information.ProcessId, created);
#pragma warning restore CA2000
    }

    /// <summary>
    /// Quotes an argument list the way <c>CommandLineToArgvW</c> unquotes it,
    /// into a buffer <c>CreateProcessW</c> is allowed to write into.
    /// </summary>
    /// <remarks>
    /// <b>Internal so the two invariants the span signature rests on can be
    /// asserted, not read.</b> The buffer is never empty and its last
    /// character is NUL -- both true by construction here, and neither stated
    /// anywhere until the declaration stopped carrying a length.
    /// </remarks>
    /// <param name="command">The executable, which becomes argv[0].</param>
    /// <param name="arguments">The arguments, quoted here.</param>
    /// <returns>A NUL-terminated buffer Windows may write into.</returns>
    internal static char[] BuildCommandLine(string command, IReadOnlyList<string> arguments)
    {
        var builder = new StringBuilder();
        AppendArgument(builder, command);

        foreach (var argument in arguments)
        {
            AppendArgument(builder, argument);
        }

        // Null-terminated, because the buffer is passed as a pointer and
        // not as a marshalled string.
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
                // Trailing backslashes are doubled so the closing quote is not
                // escaped by them.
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
    /// Builds the <c>name=value\0...\0\0</c> block <c>CREATE_UNICODE_ENVIRONMENT</c>
    /// expects, sorted the way Windows expects to find it.
    /// </summary>
    /// <remarks>
    /// <b>Internal for the same reason as <see cref="BuildCommandLine"/>:</b>
    /// an empty environment still produces one NUL, so the block is never a
    /// zero-length buffer -- which would reach Windows as <see langword="null"/>
    /// and mean <i>inherit the parent's environment</i>, the opposite of what an
    /// explicitly empty environment asks for.
    /// </remarks>
    /// <param name="environment">The child's whole environment.</param>
    /// <returns>A double-NUL-terminated buffer Windows only reads.</returns>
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
    /// The attribute list that carries the job <b>and the exact set of handles
    /// the child may inherit</b>, alive for exactly as long as
    /// <c>CreateProcessW</c> needs to read it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>The handle list was added 2026-08-18; before it there was one
    /// attribute and the inherited set was "everything".</b>
    /// <c>bInheritHandles: true</c> duplicates <b>every inheritable handle in the
    /// process</b> into the child, not just this launch's three -- and
    /// <see cref="ChildPipes.Create"/> makes both ends of all three pipes
    /// inheritable before clearing the parent's, because
    /// <c>SetHandleInformation</c> cannot add inheritance to a handle created
    /// without it. With several sessions in one process and no lock anywhere
    /// between <c>ChildPipes.Create</c> and <c>CreateProcessW</c>, thread B's
    /// <c>node.exe</c> -- and therefore B's whole Chromium tree -- inherited
    /// thread A's stdout and stderr write ends and held them for B's entire life.
    /// </para>
    /// <para>
    /// <b>That is the hang this file already documents, closed for the parent and
    /// left open for a sibling</b>: <i>"a stdout read that never sees EOF because
    /// the parent still holds the write end is a hang with no error anywhere."</i>
    /// It also broke the graceful close -- A's stdin never reaching EOF means
    /// every teardown falls through to the 5 s timeout and the job kill -- and it
    /// put <b>our own stdout handle</b>, the JSON-RPC channel, inside a Chromium
    /// tree, which is a route to stdout no banned-symbol analyzer can see. One
    /// attribute closes all three. Found by
    /// [the adversarial review](../../../internals/reviews/2026-08-18-adversarial-processes.md),
    /// finding 5.
    /// </para>
    /// <para>
    /// <b>The constraints the list imposes are all already met.</b> Every handle
    /// in it must be inheritable and must be valid;
    /// <c>bInheritHandles</c> must stay <c>TRUE</c>; and if
    /// <c>STARTUPINFO</c> names standard handles they must be in the list. The
    /// three passed here are exactly those three.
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

        /// <summary>The attribute list, for the one call that reads it.</summary>
        public nint Pointer { get; }

        public static ProcessAttributeList For(JobObject? job, IReadOnlyList<nint> inheritable, bool keepDescendantsInThePackage = false)
        {
            // ⚠️ NO HANDLE LIST WHEN NOTHING IS INHERITED -- added 2026-10-03 with
            // StartInJob. The list is the exact set a launch with bInheritHandles
            // TRUE may pass on; a launch that passes FALSE inherits nothing, and a
            // list of none is not a list Windows accepts.
            //
            // ⚠️ AND NO JOB FOR A LAUNCH OUTSIDE ANY JOB -- added 2026-10-11 with
            // StartOutsideAnyJob, whose child keeps what it starts running after it
            // has gone, as a process started without a job always has.
            //
            // ⚠️ AND THE DESKTOP-APP POLICY FOR AN APP EXECUTION ALIAS ALONE -- added
            // 2026-11-18 with 188 a. Such a launch is given no job here, because Windows
            // refuses the job list for it, and is assigned after CreateProcessW returns;
            // the policy is what keeps everything it starts in the job it joins.
            var attributes = (job is null ? 0 : 1) + (keepDescendantsInThePackage ? 1 : 0) + (inheritable.Count is 0 ? 0 : 1);

            // The documented two-call shape: the first call fails with
            // ERROR_INSUFFICIENT_BUFFER and reports the size.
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

                // ⚠️ THE REF-COUNT, TAKEN BEFORE THE RAW VALUE IS READ AND
                // RELEASED IN Dispose -- which the caller runs AFTER
                // CreateProcessW. A SafeHandle's protection ends at
                // DangerousGetHandle: what goes into native storage below is a
                // number, and a teardown racing an in-flight launch would close
                // the handle it names. Windows recycles handle values
                // aggressively, so the child would be created either with
                // ERROR_INVALID_HANDLE or -- if the value had been reused -- in
                // ANOTHER SESSION'S JOB, which nothing downstream looks for
                // because Contains and ProcessIds are only ever asked of the job
                // the caller believes it has.
                if (job is not null)
                {
                    job.Handle.DangerousAddRef(ref counted);

                    // Both buffers have to stay at a fixed address until
                    // CreateProcessW returns -- the attribute list stores pointers,
                    // not copies -- so they live on the native heap and not as
                    // pinned managed locals.
                    jobStorage = Marshal.AllocHGlobal(nint.Size);
                    Marshal.WriteIntPtr(jobStorage, job.Handle.DangerousGetHandle());

                    if (!UpdateProcThreadAttribute(list, 0, ProcThreadAttributeJobList, jobStorage, (nuint)nint.Size, nint.Zero, nint.Zero))
                    {
                        throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not put the job object on the process attribute list.");
                    }
                }

                if (keepDescendantsInThePackage)
                {
                    // A DWORD, on the native heap for the reason the job's storage is.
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

            // The other half of the DangerousAddRef in For, and the reason this
            // type holds the SafeHandle and not only the number it named:
            // the reference is what keeps the handle open across CreateProcessW,
            // and the field is what keeps the handle itself from being
            // collected. The `using` in Start puts this after the launch.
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
    /// The three pipe pairs, with the inheritance flags that make redirection
    /// safe and not a containment hole.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>The parent's ends are overlapped since 2026-10-11</b>, the maintainer's decision
    /// 54: <see cref="NamedPipes.CreateChildPipe"/> makes each pair, and the streams handed to
    /// the caller are asynchronous, so a read that waits on a quiet child holds no thread.
    /// <i>Corrected 2026-10-11 (previously three <c>CreatePipe</c> pairs, synchronous at both
    /// ends, with the parent's end made uninheritable by <c>SetHandleInformation</c>).</i> The
    /// child's ends are synchronous and inheritable, and the parent's never were inheritable.
    /// <c>StarvedPoolTests.AChildsOutputIsReadOnAPoolOfOneWorker</c> reads a child here on a pool
    /// of one worker while another child's read is pending.
    /// </remarks>
    private sealed class ChildPipes : IDisposable
    {
        private SafeFileHandle? _parentStandardInput;
        private SafeFileHandle? _parentStandardOutput;
        private SafeFileHandle? _parentStandardError;
        private nint _childStandardInput;
        private nint _childStandardOutput;
        private nint _childStandardError;

        public nint ChildStandardInput => _childStandardInput;

        public nint ChildStandardOutput => _childStandardOutput;

        public nint ChildStandardError => _childStandardError;

        public static ChildPipes Create()
        {
            var pipes = new ChildPipes();

            try
            {
                (pipes._parentStandardInput, pipes._childStandardInput) = NamedPipes.CreateChildPipe(childReads: true);
                (pipes._parentStandardOutput, pipes._childStandardOutput) = NamedPipes.CreateChildPipe(childReads: false);
                (pipes._parentStandardError, pipes._childStandardError) = NamedPipes.CreateChildPipe(childReads: false);

                return pipes;
            }
            catch
            {
                pipes.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Hands the parent's three ends to the caller as asynchronous streams and forgets
        /// them, so <see cref="Dispose"/> closes only the child's.
        /// </summary>
        public (Stream StandardInput, Stream StandardOutput, Stream StandardError) ReleaseParentEnds()
        {
#pragma warning disable CA2000 // The FileStream takes ownership of the SafeFileHandle and closes it; the caller owns the stream.
            var input = new FileStream(_parentStandardInput!, FileAccess.Write, bufferSize: 0, isAsync: true);
            _parentStandardInput = null;

            var output = new FileStream(_parentStandardOutput!, FileAccess.Read, bufferSize: 0, isAsync: true);
            _parentStandardOutput = null;

            var error = new FileStream(_parentStandardError!, FileAccess.Read, bufferSize: 0, isAsync: true);
            _parentStandardError = null;
#pragma warning restore CA2000

            return (input, output, error);
        }

        public void Dispose()
        {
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
/// A process <see cref="JobLauncher.StartInJob"/> started: its handle, held open to be
/// waited on, and its identity.
/// </summary>
/// <param name="handle">The process handle. This object owns it.</param>
/// <param name="processId">The pid.</param>
/// <param name="createdFileTime">Its creation time, which with the pid is its identity; zero when it could not be read.</param>
internal sealed class JobMember(SafeProcessHandle handle, int processId, long createdFileTime) : IDisposable
{
    /// <summary>The process handle, which signals when the process exits.</summary>
    public SafeProcessHandle Handle { get; } = handle;

    /// <summary>The pid.</summary>
    public int ProcessId { get; } = processId;

    /// <summary>The creation time.</summary>
    public long CreatedFileTime { get; } = createdFileTime;

    /// <inheritdoc />
    public void Dispose() => Handle.Dispose();
}
