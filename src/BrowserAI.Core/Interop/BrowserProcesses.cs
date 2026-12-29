// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Interop;

/// <summary>
/// Finds the live processes that run an executable BrowserAI owns, by full image path and never by
/// image name.
/// </summary>
/// <remarks>
/// <para>
/// <c>chrome.exe</c> also names the user's own Chrome. The full path under BrowserAI's browsers
/// folder names only what BrowserAI installed.
/// </para>
/// <para>
/// Every answer carries the creation time, because Windows reuses a pid as soon as its process is
/// gone. The two together are the identity.
/// </para>
/// <para>
/// Windows does not let this process open every other one: not one that another account runs, for
/// example. A question asked to end or to hold a process leaves such a process out, because it could
/// do neither. <see cref="RunningFrom"/> does not leave it out, because a folder is deleted on its
/// answer.
/// </para>
/// </remarks>
internal static partial class BrowserProcesses
{
    private const uint ProcessQueryLimitedInformation = 0x00001000;
    private const uint ProcessTerminate = 0x00000001;

    /// <summary>
    /// Needed to wait on a process handle. <see cref="ProcessQueryLimitedInformation"/> does not
    /// include it.
    /// </summary>
    private const uint Synchronize = 0x00100000;

    /// <summary><c>SystemProcessIdInformation</c>: the program of one process, by its pid.</summary>
    private const int SystemProcessIdInformation = 88;

    /// <summary><c>STATUS_INVALID_CID</c>: no process has the pid.</summary>
    private const int StatusInvalidCid = unchecked((int)0xC000000B);

    /// <summary>The longest text a <c>UNICODE_STRING</c> holds, whose length in bytes is a USHORT.</summary>
    private const int LongestUnicodeString = ushort.MaxValue / sizeof(char);

    /// <summary>
    /// Every live process whose executable lies under <paramref name="root"/>, in every spelling of
    /// that root Windows could report, and every process whose executable cannot be found out.
    /// </summary>
    /// <remarks>
    /// Callers delete the folder when this list is empty. So a process this token may not open is asked
    /// about in another way, and one that stays unknown is in the list, as
    /// <see cref="RunningImage.UnknownProgram"/>.
    /// </remarks>
    public static IReadOnlyList<RunningImage> RunningFrom(string root)
    {
        ArgumentNullException.ThrowIfNull(root);

        return RunningAmong(ProcessIds(), root);
    }

    /// <summary>The same for the processes with these pids, of which some can have ended since they were listed.</summary>
    internal static IReadOnlyList<RunningImage> RunningAmong(IReadOnlyList<int> processIds, string root)
    {
        // Every spelling, because a junction above the root would otherwise leave this list empty, and an
        // empty list is what lets a browser folder be deleted. The separator at the end keeps
        // `...\browsers` from matching `...\browsers-backup`.
        var spelling = ImageSpellings.OfDirectory(root);
        var prefixes = spelling.Matched.Select(WithSeparator).ToArray();
        var folder = FolderToTheKernel.Of(spelling.Each[0].Reported);

        var found = new List<RunningImage>();

        foreach (var processId in processIds)
        {
            using var handle = OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, (uint)processId);

            if ((handle.IsInvalid ? null : ImagePathOf(handle)) is { } path)
            {
                if (Array.Exists(prefixes, prefix => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                {
                    found.Add(new RunningImage(processId, GetProcessTimes(handle, out var created, out _, out _, out _) ? created : 0, path));
                }

                continue;
            }

            // A process that has ended runs nothing, but the kernel names its program for as long as somebody
            // keeps a handle to it.
            if (!handle.IsInvalid && GetExitCodeProcess(handle, out var code) && code is not HeldProcess.StillActive)
            {
                continue;
            }

            if (UnreadProgramIn(folder, KernelPathOf(processId)) is { } program)
            {
                found.Add(new RunningImage(processId, 0, program));
            }
        }

        return found;
    }

    /// <summary>
    /// What to say of a process that could not be read, or <see langword="null"/> when it runs nothing in
    /// the folder.
    /// </summary>
    /// <param name="folder">The folder, or <see langword="null"/> when there is no such folder.</param>
    /// <param name="program">What <see cref="KernelPathOf"/> answered.</param>
    internal static string? UnreadProgramIn(FolderToTheKernel? folder, string? program) =>
        folder is null ? null
        : program is null ? RunningImage.UnknownProgram
        : folder.PathOf(program);

    /// <summary>
    /// The program of a process, which the kernel names without the process being opened:
    /// <c>\Device\HarddiskVolume3\...</c>. Empty when no process has the pid or it runs no file, and
    /// <see langword="null"/> when the kernel would not say.
    /// </summary>
    /// <remarks>
    /// Microsoft does not document this question. Windows 11 26300 answers it for every process, also
    /// for one that no user may open.
    /// </remarks>
    internal static unsafe string? KernelPathOf(int processId)
    {
        var characters = new char[LongestUnicodeString];

        fixed (char* text = characters)
        {
            // SYSTEM_PROCESS_ID_INFORMATION: the pid as a HANDLE, and a UNICODE_STRING, which is two USHORTs
            // for the length and the room in bytes, and from the next pointer on the address of the text.
            var asked = stackalloc nuint[3];
            asked[0] = (uint)processId;
            asked[1] = (nuint)(LongestUnicodeString * sizeof(char)) << 16;
            asked[2] = (nuint)text;

            return NtQuerySystemInformation(SystemProcessIdInformation, asked, (uint)(3 * sizeof(nuint)), null) switch
            {
                StatusInvalidCid => string.Empty,
                < 0 => null,
                _ => new string(text, 0, (ushort)asked[1] / sizeof(char)),
            };
        }
    }

    private static string WithSeparator(string folder) =>
        folder.EndsWith(Path.DirectorySeparatorChar, StringComparison.Ordinal) ? folder : folder + Path.DirectorySeparatorChar;

    /// <summary>One folder as the kernel names it in the path of a program.</summary>
    /// <param name="Folder">The folder in Windows' own spelling, with a separator at the end.</param>
    /// <param name="Device">The same with the volume's device for the drive letter, with a separator at the end.</param>
    internal sealed record FolderToTheKernel(string Folder, string Device)
    {
        /// <summary>
        /// The folder's two names, or <see langword="null"/> when it is not there, or on a network, where no
        /// folder of BrowserAI's may be.
        /// </summary>
        public static FolderToTheKernel? Of(string? reported) =>
            reported is not null && VolumeIdentity.DeviceNameOf(reported) is { } device
                ? new FolderToTheKernel(WithSeparator(reported), WithSeparator(device))
                : null;

        /// <summary>The path of a program with its drive letter, or <see langword="null"/> when it is not in the folder.</summary>
        public string? PathOf(string program) =>
            program.StartsWith(Device, StringComparison.OrdinalIgnoreCase) ? string.Concat(Folder, program.AsSpan(Device.Length)) : null;
    }

    /// <summary>
    /// The program a process runs, or <see langword="null"/> when it has gone, when this token may not
    /// ask, or when it started after <paramref name="thereAt"/> and so is another process with the same
    /// pid.
    /// </summary>
    public static string? ImageOf(int processId, long thereAt)
    {
        using var handle = OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, (uint)processId);

        return !handle.IsInvalid && GetProcessTimes(handle, out var created, out _, out _, out _) && created <= thereAt
            ? ImagePathOf(handle)
            : null;
    }

    /// <summary>
    /// Every live process that runs one of the given executables, each with a handle held open from
    /// this moment.
    /// </summary>
    /// <remarks>
    /// The held handle keeps Windows from giving the pid to another process before the sweep acts on
    /// it.
    /// </remarks>
    public static StrayScan ScanFor(IReadOnlyCollection<string> images)
    {
        ArgumentNullException.ThrowIfNull(images);

        // Exact matches against paths BrowserAI composed itself, in the spelling Windows reports them in as
        // well.
        var spellings = ImageSpellings.Of(images);
        var wanted = spellings.Matched;
        var candidates = new List<StrayCandidate>();
        var enumerated = 0;
        var opened = 0;

        try
        {
            foreach (var processId in ProcessIds())
            {
                enumerated++;

                // The right to terminate is asked for here and not after the decision, because a second open could
                // reach another process with the same pid.
                var handle = OpenProcess(ProcessQueryLimitedInformation | ProcessTerminate, bInheritHandle: false, (uint)processId);

                if (handle.IsInvalid)
                {
                    handle.Dispose();
                    continue;
                }

                opened++;
                var path = ImagePathOf(handle);

                if (path is null || !wanted.Contains(path) || !GetProcessTimes(handle, out var created, out _, out _, out _))
                {
                    handle.Dispose();
                    continue;
                }

                candidates.Add(new StrayCandidate(processId, created, path, handle));
            }
        }
        catch
        {
            foreach (var candidate in candidates)
            {
                candidate.Dispose();
            }

            throw;
        }

        return new StrayScan(candidates, enumerated, opened, spellings);
    }

    /// <summary>The file name of Velopack's updater, directly under the install root.</summary>
    public const string UpdaterFileName = "Update.exe";

    /// <summary>
    /// The updater of one install, or <see langword="null"/> when it does not run. The caller disposes
    /// it.
    /// </summary>
    public static WatchedProcess? RunningUpdaterOf(string installRoot) => FirstRunning(Path.Combine(installRoot, UpdaterFileName));

    /// <summary>
    /// The first live process that runs exactly one executable, or <see langword="null"/>. The caller
    /// disposes it.
    /// </summary>
    /// <remarks>Opened without the right to terminate, because this only looks.</remarks>
    public static WatchedProcess? FirstRunning(string image)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(image);

        var wanted = ImageSpellings.Of([image]).Matched;

        foreach (var processId in ProcessIds())
        {
            var handle = OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, (uint)processId);

            if (handle.IsInvalid)
            {
                handle.Dispose();
                continue;
            }

            var path = ImagePathOf(handle);

            if (path is null || !wanted.Contains(path) || !GetProcessTimes(handle, out var created, out _, out _, out _))
            {
                handle.Dispose();
                continue;
            }

            return new WatchedProcess(processId, created, path, handle);
        }

        return null;
    }

    /// <summary>
    /// Holds the process that has a pid now, or <see langword="null"/> when it cannot be opened. For the
    /// process at the other end of a connected pipe, and for one that is checked once it is held.
    /// </summary>
    /// <remarks>
    /// While a connection stands, the pid Windows names for it cannot have been reused, so the
    /// creation time read here belongs to that process. The handle can wait and read the exit code, and
    /// cannot end anything.
    /// </remarks>
    public static HeldProcess? HoldConnected(int processId)
    {
        var handle = OpenProcessToWaitOn(ProcessQueryLimitedInformation | Synchronize, bInheritHandle: false, (uint)processId);

        if (handle.IsInvalid || !GetProcessTimes(handle, out var created, out _, out _, out _))
        {
            handle.Dispose();
            return null;
        }

        return new HeldProcess(processId, created, ImagePathOf(handle) ?? string.Empty, handle);
    }

    /// <summary>
    /// Every live process that runs exactly one executable, each held open to be waited on and never to
    /// be ended. The caller disposes them; one that Windows does not let this process open is left out.
    /// </summary>
    public static IReadOnlyList<HeldProcess> HoldRunning(string image)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(image);

        var wanted = ImageSpellings.Of([image]).Matched;
        var held = new List<HeldProcess>();

        foreach (var processId in ProcessIds())
        {
            var handle = OpenProcessToWaitOn(ProcessQueryLimitedInformation | Synchronize, bInheritHandle: false, (uint)processId);

            if (handle.IsInvalid
                || ImagePathOf(handle) is not { } path
                || !wanted.Contains(path)
                || !GetProcessTimes(handle, out var created, out _, out _, out _))
            {
                handle.Dispose();
                continue;
            }

            held.Add(new HeldProcess(processId, created, path, handle));
        }

        return held;
    }

    /// <summary>
    /// Every process a job holds at this moment, each held open to be waited on and never to be ended.
    /// The caller disposes them; one that Windows does not let this process open is left out.
    /// </summary>
    /// <remarks>
    /// The job is asked about each handle once more, because a member can end between the list and the
    /// open, and its pid can go to a stranger.
    /// </remarks>
    public static IReadOnlyList<HeldProcess> HoldMembersOf(JobObject job)
    {
        ArgumentNullException.ThrowIfNull(job);

        var held = new List<HeldProcess>();

        foreach (var processId in job.ProcessIds())
        {
            var handle = OpenProcessToWaitOn(ProcessQueryLimitedInformation | Synchronize, bInheritHandle: false, (uint)processId);

            if (handle.IsInvalid
                || !job.Holds(handle)
                || !GetProcessTimes(handle, out var created, out _, out _, out _))
            {
                handle.Dispose();
                continue;
            }

            held.Add(new HeldProcess(processId, created, ImagePathOf(handle) ?? string.Empty, handle));
        }

        return held;
    }

    /// <summary>
    /// Opens a process to end it, when its pid, its creation time and an image under a root BrowserAI
    /// owns all agree.
    /// </summary>
    /// <param name="processId">The pid the record names.</param>
    /// <param name="createdFileTime">The creation time the record names.</param>
    /// <param name="root">The folder its image must lie under.</param>
    /// <param name="refusal">Why it was not opened, when it was not.</param>
    /// <returns>The process, held with the right to end it, or <see langword="null"/>.</returns>
    public static StrayCandidate? OpenToEnd(int processId, long createdFileTime, string root, out string? refusal)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);

        var prefixes = ImageSpellings.OfDirectory(root).Matched.Select(WithSeparator).ToArray();

        var handle = OpenProcess(ProcessQueryLimitedInformation | ProcessTerminate, bInheritHandle: false, (uint)processId);

        if (handle.IsInvalid)
        {
            refusal = $"pid {processId} could not be opened: {new Win32Exception(Marshal.GetLastPInvokeError()).Message}";
            handle.Dispose();
            return null;
        }

        if (!GetProcessTimes(handle, out var created, out _, out _, out _) || created != createdFileTime)
        {
            refusal = $"pid {processId} is not the process the record names: its creation time differs, so the pid has been reused";
            handle.Dispose();
            return null;
        }

        var path = ImagePathOf(handle);

        if (path is null)
        {
            refusal = $"the image pid {processId} runs could not be read, so it is not known to be under '{root}'";
            handle.Dispose();
            return null;
        }

        if (!Array.Exists(prefixes, prefix => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            refusal = $"pid {processId} runs '{path}', which is not under '{root}'";
            handle.Dispose();
            return null;
        }

        refusal = null;
        return new StrayCandidate(processId, created, path, handle);
    }

    /// <summary>
    /// Holds one process by its pid and creation time, or <see langword="null"/> when it has gone and
    /// the pid is somebody else's.
    /// </summary>
    public static HeldProcess? Hold(int processId, long createdFileTime)
    {
        var handle = OpenProcessToWaitOn(ProcessQueryLimitedInformation | Synchronize, bInheritHandle: false, (uint)processId);

        if (handle.IsInvalid
            || !GetProcessTimes(handle, out var created, out _, out _, out _)
            || created != createdFileTime)
        {
            handle.Dispose();
            return null;
        }

        return new HeldProcess(processId, created, ImagePathOf(handle) ?? string.Empty, handle);
    }

    /// <summary>Whether a process is in a job and runs exactly one program.</summary>
    /// <param name="job">The job.</param>
    /// <param name="processId">The pid.</param>
    /// <param name="image">The program's full path as Windows reported it, for another process of the same program.</param>
    /// <returns><see langword="false"/> also when Windows would not say.</returns>
    /// <remarks>
    /// The process is held open while it is asked about, so that its pid cannot go to another one in
    /// between.
    /// </remarks>
    public static bool RunsIn(JobObject job, int processId, string image)
    {
        ArgumentNullException.ThrowIfNull(job);

        using var process = HoldConnected(processId);

        return process is not null
            && job.Holds(process.SafeWaitHandle)
            && string.Equals(process.ImagePath, image, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The process in a job that runs <paramref name="image"/> and was started by <paramref name="parent"/>:
    /// in a session's job, the browser that its Node started, whose end is the end of the browser.
    /// <see langword="null"/> when there is none, and also when there are two, because nothing says then which
    /// one it is.
    /// </summary>
    /// <param name="job">The job.</param>
    /// <param name="parent">The pid of a process that runs, so that nobody else has the number.</param>
    /// <param name="image">The program's full path.</param>
    /// <remarks>
    /// <para>
    /// A browser's helpers run the same program and the browser starts them, so none of them is ever taken
    /// for it, also not when Windows does not let the browser itself be read.
    /// </para>
    /// <para>
    /// In Chromium it is the main process, which owns the windows. In Firefox it is the launcher, which starts
    /// the main process from the same program, waits for it and ends with its exit code; the windows belong to
    /// the main process.
    /// </para>
    /// </remarks>
    public static HeldProcess? HoldStartedBy(JobObject job, int parent, string image)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(image);

        var wanted = ImageSpellings.Of([image]).Matched;
        var found = new List<HeldProcess>();

        foreach (var member in HoldMembersOf(job))
        {
            if (wanted.Contains(member.ImagePath) && ProcessLiveness.ParentProcessIdOf(member.SafeWaitHandle.DangerousGetHandle()) == parent)
            {
                found.Add(member);
            }
            else
            {
                member.Dispose();
            }
        }

        if (found is [var only])
        {
            return only;
        }

        found.ForEach(static process => process.Dispose());
        return null;
    }

    /// <summary>Every pid on the machine.</summary>
    /// <remarks>
    /// <c>K32EnumProcesses</c> is the kernel32 name of <c>EnumProcesses</c>. Never take the list from
    /// <c>NtQuerySystemInformation</c>: it names each process by its file name alone, and matching on
    /// that is what this class exists to avoid.
    /// </remarks>
    private static int[] ProcessIds()
    {
        var buffer = new uint[1024];

        while (true)
        {
            if (!K32EnumProcesses(buffer, (uint)(buffer.Length * sizeof(uint)), out var bytesReturned))
            {
                throw new Win32Exception(
                    Marshal.GetLastPInvokeError(),
                    "Could not read the machine's process list, so BrowserAI cannot tell whether a browser of its own is running.");
            }

            var returned = (int)(bytesReturned / sizeof(uint));

            // A full buffer may be a list that was cut off, and that would hide processes without a word. Grow
            // and ask again.
            if (returned == buffer.Length)
            {
                buffer = new uint[buffer.Length * 2];
                continue;
            }

            // Pid 0 is the idle process.
            return [.. buffer.Take(returned).Where(id => id is not 0).Select(id => (int)id)];
        }
    }

    private static unsafe string? ImagePathOf(SafeProcessHandle handle)
    {
        // Sized for long paths and not for MAX_PATH: the browsers folder can lie arbitrarily deep.
        var buffer = new char[32768];
        var length = (uint)buffer.Length;

        fixed (char* start = buffer)
        {
            return QueryFullProcessImageNameW(handle, 0, start, ref length)
                ? new string(buffer, 0, (int)length)
                : null;
        }
    }

    private static unsafe string? ImagePathOf(SafeWaitHandle handle)
    {
        var buffer = new char[32768];
        var length = (uint)buffer.Length;

        fixed (char* start = buffer)
        {
            return QueryFullProcessImageNameW(handle, 0, start, ref length)
                ? new string(buffer, 0, (int)length)
                : null;
        }
    }

    /// <summary>
    /// <c>OpenProcess</c> with a handle that a <see cref="WaitHandle"/> can own, so that the process
    /// can be waited on without its raw handle value leaving a <c>SafeHandle</c>.
    /// </summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", EntryPoint = "OpenProcess", SetLastError = true)]
    private static partial SafeWaitHandle OpenProcessToWaitOn(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        uint dwProcessId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageNameW(
        SafeWaitHandle hProcess,
        uint dwFlags,
        char* lpExeName,
        ref uint lpdwSize);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", EntryPoint = "GetProcessTimes", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(
        SafeWaitHandle hProcess,
        out long lpCreationTime,
        out long lpExitTime,
        out long lpKernelTime,
        out long lpUserTime);

    // System32 only, on every P/Invoke in this repository (CA5392).
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool K32EnumProcesses([Out] uint[] lpidProcess, uint cb, out uint lpcbNeeded);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetExitCodeProcess(SafeWaitHandle hProcess, out uint lpExitCode);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetExitCodeProcess(SafeProcessHandle hProcess, out uint lpExitCode);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ntdll.dll")]
    private static unsafe partial int NtQuerySystemInformation(
        int systemInformationClass,
        void* systemInformation,
        uint systemInformationLength,
        uint* returnLength);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        uint dwProcessId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageNameW(
        SafeProcessHandle hProcess,
        uint dwFlags,
        char* lpExeName,
        ref uint lpdwSize);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(
        SafeProcessHandle hProcess,
        out long lpCreationTime,
        out long lpExitTime,
        out long lpKernelTime,
        out long lpUserTime);
}

/// <summary>One path BrowserAI composed, and what Windows calls it.</summary>
/// <param name="Composed">The path as <c>Path.Combine</c> made it.</param>
/// <param name="Reported">
/// The same object in the spelling Windows reports, or <see langword="null"/> when that could not
/// be established.
/// </param>
/// <param name="Why">Why it could not be established, when it could not.</param>
internal sealed record PathSpelling(string Composed, string? Reported, string? Why)
{
    /// <summary>Whether Windows spells this path differently.</summary>
    public bool IsAliased =>
        Reported is not null && !string.Equals(Composed, Reported, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Every spelling of a set of BrowserAI's own paths that Windows could report, and why where one
/// could not be established.
/// </summary>
/// <remarks>
/// <para>
/// BrowserAI composes its paths without resolving a link, and Windows reports a process's image
/// with every link resolved. With a junction, a <c>subst</c> drive or an 8.3 name above the root
/// the two differ for every process, and an exact comparison never matches.
/// </para>
/// <para>
/// Only paths BrowserAI composed are resolved here, never one a foreign process reported: such a
/// path could lie on a share that takes 22 s to answer.
/// </para>
/// <para>
/// For an executable only its folder is resolved, and the file name goes back on. Opening a file
/// that is running is refused in a way that ends the walk of
/// <see cref="VolumeIdentity.DeepestExistingFinalName"/> without an answer. So an executable that is
/// itself a link is not matched.
/// </para>
/// </remarks>
internal sealed class ImageSpellings
{
    /// <summary>
    /// How many levels the walk climbs to find a directory that exists. Each level costs one directory
    /// open.
    /// </summary>
    public const int AncestorWalkLimit = 64;

    private ImageSpellings(IReadOnlyList<PathSpelling> each)
    {
        Each = each;
        Matched = new HashSet<string>(
            each.SelectMany(spelling => spelling.Reported is null
                ? (IEnumerable<string>)[spelling.Composed]
                : [spelling.Composed, spelling.Reported]),
            StringComparer.OrdinalIgnoreCase);

        Unresolved = [.. each
            .Where(spelling => spelling.Why is not null)
            .Select(spelling => $"'{spelling.Composed}' could not be matched against what Windows reports, because {spelling.Why} Anything running out of it is invisible to this pass.")];
    }

    /// <summary>One entry per path asked about, in the order they were given.</summary>
    public IReadOnlyList<PathSpelling> Each { get; }

    /// <summary>
    /// Every spelling a match may be made against: each composed path, and Windows' own name for it
    /// where that differs.
    /// </summary>
    public IReadOnlySet<string> Matched { get; }

    /// <summary>How many paths were asked about.</summary>
    public int Watched => Each.Count;

    /// <summary>How many of them Windows spells differently.</summary>
    public int Aliased => Each.Count(spelling => spelling.IsAliased);

    /// <summary>Every path whose spelling could not be established, one sentence each.</summary>
    public IReadOnlyList<string> Unresolved { get; }

    /// <summary>Resolves a set of executable paths, each through its folder.</summary>
    public static ImageSpellings Of(IReadOnlyCollection<string> imagePaths)
    {
        ArgumentNullException.ThrowIfNull(imagePaths);

        return new ImageSpellings([.. imagePaths.Select(ResolveImage)]);
    }

    /// <summary>
    /// Resolves one directory. Its last part is resolved too, because the folder itself may be the
    /// junction.
    /// </summary>
    public static ImageSpellings OfDirectory(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        var (spelling, why) = VolumeIdentity.DosSpellingOf(directory, AncestorWalkLimit);

        return new ImageSpellings([new PathSpelling(directory, spelling, why)]);
    }

    private static PathSpelling ResolveImage(string path)
    {
        if (Path.GetDirectoryName(path) is not { Length: > 0 } directory)
        {
            // No folder above it, so the path is asked about whole.
            var (whole, wholeWhy) = VolumeIdentity.DosSpellingOf(path, AncestorWalkLimit);
            return new PathSpelling(path, whole, wholeWhy);
        }

        var (spelling, why) = VolumeIdentity.DosSpellingOf(directory, AncestorWalkLimit);

        return spelling is null
            ? new PathSpelling(path, null, why)
            : new PathSpelling(path, Path.Combine(spelling, Path.GetFileName(path)), null);
    }
}

/// <summary>One live process that runs an image BrowserAI owns.</summary>
/// <param name="ProcessId">
/// Its pid, which says something only together with <paramref name="CreatedFileTime"/>.
/// </param>
/// <param name="CreatedFileTime">Its creation time, or 0 when Windows would not say.</param>
/// <param name="ImagePath">
/// The full path of its executable, or <see cref="UnknownProgram"/>. For a person to read, and never to
/// act on a process by.
/// </param>
internal sealed record RunningImage(int ProcessId, long CreatedFileTime, string ImagePath)
{
    /// <summary>What stands in the place of a path that Windows would not give.</summary>
    public const string UnknownProgram = "a program that Windows would not name, so it may be one of this folder";
}

/// <summary>
/// One pass over the machine's process list, and the candidates it found. It owns their handles.
/// </summary>
internal sealed class StrayScan(
    IReadOnlyList<StrayCandidate> candidates,
    int enumerated,
    int opened,
    ImageSpellings spellings) : IDisposable
{
    /// <summary>Every process that runs one of BrowserAI's executables.</summary>
    public IReadOnlyList<StrayCandidate> Candidates { get; } = candidates;

    /// <summary>How many pids the machine reported.</summary>
    public int Enumerated { get; } = enumerated;

    /// <summary>How many of them could be opened. The rest are protected or belong to SYSTEM.</summary>
    public int Opened { get; } = opened;

    /// <summary>How many executables this pass counted as BrowserAI's.</summary>
    public int ImagesWatched => spellings.Watched;

    /// <summary>
    /// How many of them Windows spells differently. No fault: it says that the path runs through a
    /// link.
    /// </summary>
    public int ImagesAliased => spellings.Aliased;

    /// <summary>
    /// Every executable whose spelling could not be established, one sentence each. A pass that lists
    /// any may have missed a process, so its empty result does not mean that none runs.
    /// </summary>
    public IReadOnlyList<string> ImagesUnresolved => spellings.Unresolved;

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var candidate in Candidates)
        {
            candidate.Dispose();
        }
    }
}

/// <summary>
/// One process that runs one of BrowserAI's executables, with a handle that pins its pid for as
/// long as this object lives.
/// </summary>
/// <remarks>
/// A candidate is not yet a stray. The sweep ends it only when it can itself take the lock on the
/// <c>browserai.lock</c> of the session directory the process belongs to.
/// </remarks>
internal sealed partial class StrayCandidate : IDisposable
{
    private readonly SafeProcessHandle _handle;

    internal StrayCandidate(int processId, long createdFileTime, string imagePath, SafeProcessHandle handle)
    {
        ProcessId = processId;
        CreatedFileTime = createdFileTime;
        ImagePath = imagePath;
        _handle = handle;
    }

    /// <summary>Its pid.</summary>
    public int ProcessId { get; }

    /// <summary>Its creation time, read when it was found.</summary>
    public long CreatedFileTime { get; }

    /// <summary>The full path of its executable.</summary>
    public string ImagePath { get; }

    /// <summary>Whether the handle still names the process that was found, by its creation time.</summary>
    public bool IsStillTheProcessThatWasFound() =>
        GetProcessTimes(_handle, out var created, out _, out _, out _) && created == CreatedFileTime;

    /// <summary>Ends the process, after one more check that it is still the one that was found.</summary>
    /// <param name="refusal">Why nothing was ended, when nothing was.</param>
    /// <returns>Whether the process was ended.</returns>
    public bool TryTerminate(out string? refusal)
    {
        if (!IsStillTheProcessThatWasFound())
        {
            refusal = $"pid {ProcessId} is no longer the process that was found: its creation time has changed, so the pid now names something else. Nothing was ended";
            return false;
        }

        if (!TerminateProcess(_handle, 1))
        {
            refusal = new Win32Exception(Marshal.GetLastPInvokeError()).Message;
            return false;
        }

        refusal = null;
        return true;
    }

    /// <inheritdoc />
    public void Dispose() => _handle.Dispose();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(
        SafeProcessHandle hProcess,
        out long lpCreationTime,
        out long lpExitTime,
        out long lpKernelTime,
        out long lpUserTime);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(SafeProcessHandle hProcess, uint uExitCode);
}

/// <summary>
/// One live process found by its full image path, with a handle that keeps its pid from being
/// reused.
/// </summary>
internal sealed class WatchedProcess : IDisposable
{
    private readonly SafeProcessHandle _handle;

    internal WatchedProcess(int processId, long createdFileTime, string imagePath, SafeProcessHandle handle)
    {
        ProcessId = processId;
        CreatedFileTime = createdFileTime;
        ImagePath = imagePath;
        _handle = handle;
    }

    /// <summary>Its pid.</summary>
    public int ProcessId { get; }

    /// <summary>Its creation time, which with the pid is its identity.</summary>
    public long CreatedFileTime { get; }

    /// <summary>The full path of its executable.</summary>
    public string ImagePath { get; }

    /// <inheritdoc />
    public void Dispose() => _handle.Dispose();
}

/// <summary>
/// One process held open to be waited on and never to be ended. Wait on it through
/// <see cref="HandleWaits.WhenSignaledAsync(WaitHandle, TimeSpan, CancellationToken)"/>, which blocks no thread.
/// </summary>
internal sealed class HeldProcess : WaitHandle
{
    internal HeldProcess(int processId, long createdFileTime, string imagePath, SafeWaitHandle handle)
    {
        ProcessId = processId;
        CreatedFileTime = createdFileTime;
        ImagePath = imagePath;
        SafeWaitHandle = handle;
    }

    /// <summary>Its pid. The open handle keeps it from being reused.</summary>
    public int ProcessId { get; }

    /// <summary>Its creation time, which with the pid is its identity.</summary>
    public long CreatedFileTime { get; }

    /// <summary>The full path of its executable.</summary>
    public string ImagePath { get; }

    /// <summary>
    /// Its exit code, or <see langword="null"/> when it cannot be read. Ask only once the handle is
    /// signalled.
    /// </summary>
    /// <remarks>
    /// A browser whose window a person closes ends with 0; a crash or a kill leaves another code.
    /// </remarks>
    public int? ExitCodeOnceEnded() =>
        BrowserProcesses.GetExitCodeProcess(SafeWaitHandle, out var code) ? unchecked((int)code) : null;

    /// <summary>
    /// Whether it has ended, asked without waiting, and its exit code when it has.
    /// <see langword="false"/> also when the code cannot be read.
    /// </summary>
    /// <remarks>
    /// A process that ends with the very code <see cref="StillActive"/> reads as running, a limit of
    /// <c>GetExitCodeProcess</c>.
    /// </remarks>
    public bool HasEnded(out int? exitCode)
    {
        if (BrowserProcesses.GetExitCodeProcess(SafeWaitHandle, out var code) && code is not StillActive)
        {
            exitCode = unchecked((int)code);
            return true;
        }

        exitCode = null;
        return false;
    }

    /// <summary><c>STILL_ACTIVE</c>, what <c>GetExitCodeProcess</c> answers while the process runs.</summary>
    internal const uint StillActive = 259;
}
