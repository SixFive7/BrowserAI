// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Runtime.InteropServices;
using static BrowserAI.Interop.Kernel32;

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
    /// <summary>What a process is opened with that is waited on and never ended.</summary>
    private const uint ToWaitOn = ProcessQueryLimitedInformation | Synchronize;

    /// <summary>
    /// What a process is opened with that may be ended. The right is asked for at the first open and not
    /// after the decision, because a second open could reach another process with the same pid.
    /// </summary>
    private const uint ToEnd = ProcessQueryLimitedInformation | ProcessTerminate;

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
    /// <exception cref="Win32Exception">
    /// Windows would not list the processes, or would not say which folder this is. Whether it is in use is
    /// not known then.
    /// </exception>
    public static IReadOnlyList<RunningImage> RunningFrom(string root)
    {
        ArgumentNullException.ThrowIfNull(root);

        return RunningAmong(ProcessIds(), root);
    }

    /// <summary>The same for the processes with these pids, of which some can have ended since they were listed.</summary>
    /// <param name="processIds">The pids.</param>
    /// <param name="root">The folder.</param>
    /// <param name="deviceNameOf">What the kernel calls a folder, for a test of one it will not name; by default <see cref="VolumeIdentity.DeviceNameOf"/>.</param>
    internal static IReadOnlyList<RunningImage> RunningAmong(IReadOnlyList<int> processIds, string root, Func<string, string?>? deviceNameOf = null)
    {
        // Every spelling, because a junction above the root would otherwise leave this list empty, and an
        // empty list is what lets a browser folder be deleted. The separator at the end keeps
        // `...\browsers` from matching `...\browsers-backup`.
        var spelling = ImageSpellings.OfDirectory(root);
        var prefixes = spelling.Matched.Select(WithSeparator).ToArray();
        var folder = FolderToTheKernel.Of(spelling.Each[0].Reported, deviceNameOf ?? VolumeIdentity.DeviceNameOf);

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
            if (!handle.IsInvalid && GetExitCodeProcess(handle, out var code) && code is not StillActive)
            {
                continue;
            }

            if (UnreadProgramIn(folder, KernelPathOf(processId)) is { } program)
            {
                found.Add(new RunningImage(processId, 0, program));
            }
        }

        // Without the folder's name for the kernel, a process that could not be read was passed over, and there is
        // always one. So an empty list says nothing of a folder that is there.
        return found.Count is 0 && folder is null && IsThereOnThisPc(root)
            ? throw new Win32Exception($"Windows would not say which folder '{root}' is, and a program that BrowserAI may not look at can be running from it.")
            : found;
    }

    /// <summary>Whether a folder is there, on a drive of this PC. A network drive is not asked, because it can take long to answer.</summary>
    private static bool IsThereOnThisPc(string folder) =>
        VolumeIdentity.Through(folder).Kind is not VolumeKind.Network && Directory.Exists(folder);

    /// <summary>
    /// What to say of a process that could not be read, or <see langword="null"/> when it runs nothing in
    /// the folder.
    /// </summary>
    /// <param name="folder">The folder, or <see langword="null"/> when there is no such folder or it has no name.</param>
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
    /// <param name="processId">The pid.</param>
    /// <param name="room">
    /// <see cref="LongestUnicodeString"/> characters to read into, for a caller that asks about many, or
    /// <see langword="null"/>.
    /// </param>
    internal static unsafe string? KernelPathOf(int processId, char[]? room = null)
    {
        var characters = room ?? new char[LongestUnicodeString];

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
        /// The folder's two names, or <see langword="null"/> when it is not there, when Windows would not name
        /// it, or when it is on a network, where no folder of BrowserAI's may be.
        /// </summary>
        public static FolderToTheKernel? Of(string? reported, Func<string, string?> deviceNameOf) =>
            reported is not null && deviceNameOf(reported) is { } device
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
        var processIds = ProcessIds();
        var opened = 0;

        var candidates = HoldEach(processIds, static processId => Open(processId, ToEnd), process =>
        {
            opened++;
            return wanted.Contains(process.ImagePath);
        });

        return new StrayScan(candidates, processIds.Length, opened, spellings);
    }

    /// <summary>The file name of Velopack's updater, directly under the install root.</summary>
    public const string UpdaterFileName = "Update.exe";

    /// <summary>
    /// The updater of one install, or <see langword="null"/> when it does not run. The caller disposes
    /// it.
    /// </summary>
    public static HeldProcess? RunningUpdaterOf(string installRoot) => FirstRunning(Path.Combine(installRoot, UpdaterFileName));

    /// <summary>
    /// The first live process that runs exactly one executable, or <see langword="null"/>. The caller
    /// disposes it.
    /// </summary>
    /// <remarks>Opened to be named and for nothing else, because this only looks.</remarks>
    public static HeldProcess? FirstRunning(string image)
    {
        var runsIt = Runs(image);

        return ThatMayRun(image)
            .Select(processId => OpenWhere(processId, static id => Open(id, ProcessQueryLimitedInformation), runsIt))
            .FirstOrDefault(static process => process is not null);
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
    public static HeldProcess? HoldConnected(int processId) => Open(processId, ToWaitOn);

    /// <summary>
    /// Every live process that runs exactly one executable, each held open to be waited on and never to
    /// be ended. The caller disposes them; one that Windows does not let this process open is left out.
    /// </summary>
    /// <param name="image">The executable's full path.</param>
    /// <param name="open">What opens a process, for the test that sees which ones are opened, or <see langword="null"/>.</param>
    public static IReadOnlyList<HeldProcess> HoldRunning(string image, Func<int, HeldProcess?>? open = null) =>
        HoldEach(ThatMayRun(image), open ?? HoldConnected, Runs(image));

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

        return HoldEach(job.ProcessIds(), HoldConnected, process => job.Holds(process.SafeWaitHandle));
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
    public static HeldProcess? OpenToEnd(int processId, long createdFileTime, string root, out string? refusal)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);

        var prefixes = ImageSpellings.OfDirectory(root).Matched.Select(WithSeparator).ToArray();

        var handle = OpenProcess(ToEnd, bInheritHandle: false, (uint)processId);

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
        return new HeldProcess(processId, created, path, handle);
    }

    /// <summary>
    /// Holds one process by its pid and creation time, or <see langword="null"/> when it has gone and
    /// the pid is somebody else's.
    /// </summary>
    public static HeldProcess? Hold(int processId, long createdFileTime) =>
        OpenWhere(processId, HoldConnected, process => process.CreatedFileTime == createdFileTime);

    /// <summary>Whether a process is in a job and runs exactly one program.</summary>
    /// <param name="job">The job.</param>
    /// <param name="processId">The pid.</param>
    /// <param name="image">The program's full path as Windows reported it, for another process of the same program.</param>
    /// <returns><see langword="false"/> also when Windows would not say, and when the job is closed.</returns>
    /// <remarks>
    /// The process is held open while it is asked about, so that its pid cannot go to another one in
    /// between.
    /// </remarks>
    public static bool RunsIn(JobObject job, int processId, string image)
    {
        ArgumentNullException.ThrowIfNull(job);

        using var process = HoldConnected(processId);

        try
        {
            return process is not null
                && job.Holds(process.SafeWaitHandle)
                && string.Equals(process.ImagePath, image, StringComparison.OrdinalIgnoreCase);
        }
        catch (ObjectDisposedException)
        {
            // Closing the job ended all that was in it.
            return false;
        }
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
            if (wanted.Contains(member.ImagePath) && ProcessLiveness.ParentProcessIdOf(member.SafeWaitHandle) == parent)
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

    /// <summary>The processes that run a file of the same name as <paramref name="image"/>, and those whose program is not known.</summary>
    /// <remarks>
    /// Windows gives the path of a program with its drive letter to one caller at a time on the whole PC, so a look
    /// that asks it of every process gets slower with each other program that asks. The kernel's own name of the
    /// program costs next to nothing and nobody waits for it. It only rules out the processes that run a file of
    /// another name; what counts is the full path, as everywhere here.
    /// </remarks>
    private static IEnumerable<int> ThatMayRun(string image)
    {
        var fileName = Path.GetFileName(image);
        var room = new char[LongestUnicodeString];

        return ProcessIds().Where(processId =>
            KernelPathOf(processId, room) is not { } program || string.Equals(Path.GetFileName(program), fileName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Whether a process runs exactly one executable.</summary>
    private static Func<HeldProcess, bool> Runs(string image)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(image);

        var wanted = ImageSpellings.Of([image]).Matched;
        return process => wanted.Contains(process.ImagePath);
    }

    /// <summary>
    /// Holds each of these processes that <paramref name="wanted"/> says yes to. When the question fails, all
    /// that was held is let go.
    /// </summary>
    private static List<HeldProcess> HoldEach(IEnumerable<int> processIds, Func<int, HeldProcess?> open, Func<HeldProcess, bool> wanted)
    {
        var held = new List<HeldProcess>();

        try
        {
            held.AddRange(processIds.Select(processId => OpenWhere(processId, open, wanted)).OfType<HeldProcess>());
            return held;
        }
        catch
        {
            held.ForEach(static process => process.Dispose());
            throw;
        }
    }

    /// <summary>
    /// Opens a process, or answers <see langword="null"/> when Windows does not allow it or does not say when
    /// it was created. A program it would not name is the empty text, which is no program's path.
    /// </summary>
    private static HeldProcess? Open(int processId, uint rights)
    {
        var handle = OpenProcess(rights, bInheritHandle: false, (uint)processId);

        if (handle.IsInvalid || !GetProcessTimes(handle, out var created, out _, out _, out _))
        {
            handle.Dispose();
            return null;
        }

        return new HeldProcess(processId, created, ImagePathOf(handle) ?? string.Empty, handle);
    }

    /// <summary>
    /// Opens a process and hands it on only when <paramref name="wanted"/> says yes. Any other is let go at
    /// once, also when the question fails.
    /// </summary>
    private static HeldProcess? OpenWhere(int processId, Func<int, HeldProcess?> open, Func<HeldProcess, bool> wanted)
    {
        var process = open(processId);

        try
        {
            if (process is null || !wanted(process))
            {
                return null;
            }

            var kept = process;
            process = null;
            return kept;
        }
        finally
        {
            process?.Dispose();
        }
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

    // System32 only, on every P/Invoke in this repository (CA5392).
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool K32EnumProcesses([Out] uint[] lpidProcess, uint cb, out uint lpcbNeeded);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ntdll.dll")]
    private static unsafe partial int NtQuerySystemInformation(
        int systemInformationClass,
        void* systemInformation,
        uint systemInformationLength,
        uint* returnLength);
}
