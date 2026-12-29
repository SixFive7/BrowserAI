// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;

namespace BrowserAI.Interop;

/// <summary>Which live processes hold a file open, asked of Windows' Restart Manager.</summary>
/// <remarks>
/// <para>
/// This is for Firefox. Chromium publishes its profile in a window's title (<see cref="MessageWindows"/>);
/// Firefox publishes nothing, and it never deletes its <c>parent.lock</c>, so only an open handle on that file
/// says which profile a Firefox is on.
/// </para>
/// <para>
/// This follows the documented API. Do not copy Mozilla's own version of it, <c>ProfileUnlockerWin</c>: that is
/// MPL-2.0, which this repository's licence does not allow. A failed query throws and never reads as "nobody",
/// because a caller launches a browser on that answer.
/// </para>
/// </remarks>
internal static partial class RestartManager
{
    /// <summary>The most holders accepted for one file. A profile lock has one; thousands mean that something is wrong with the PC.</summary>
    public const int MaximumHolders = 256;

    private const int ErrorSuccess = 0;
    private const int ErrorMoreData = 234;

    /// <summary><c>CCH_RM_SESSION_KEY</c> + 1, counting the terminator.</summary>
    private const int SessionKeyLength = 33;

    /// <summary><c>CCH_RM_MAX_APP_NAME</c> + 1.</summary>
    private const int AppNameLength = 256;

    /// <summary>Every live process that holds <paramref name="path"/> open. Empty when nothing does or the file does not exist.</summary>
    /// <param name="path">An absolute path.</param>
    /// <returns>The holders.</returns>
    /// <exception cref="Win32Exception">The Restart Manager refused the question.</exception>
    public static unsafe IReadOnlyList<FileHolder> HoldersOf(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        // RmStartSession writes CCH_RM_SESSION_KEY + 1 characters here; a shorter buffer corrupts the stack.
        var key = stackalloc char[SessionKeyLength];
        var started = RmStartSession(out var session, 0, key);

        if (started is not ErrorSuccess)
        {
            throw new Win32Exception(
                started,
                $"The Windows Restart Manager would not start a session, so BrowserAI cannot say which process holds '{path}'.");
        }

        try
        {
            Register(session, path);
            return List(session, path);
        }
        finally
        {
            // A session that is not ended leaves a registry key behind.
            _ = RmEndSession(session);
        }
    }

    private static unsafe void Register(uint session, string path)
    {
        int registered;

        fixed (char* name = path)
        {
            var names = stackalloc char*[1];
            names[0] = name;

            registered = RmRegisterResources(session, 1, names, 0, null, 0, null);
        }

        if (registered is not ErrorSuccess)
        {
            throw new Win32Exception(
                registered,
                $"The Windows Restart Manager would not accept '{path}' as a resource, so BrowserAI cannot say which process holds it.");
        }
    }

    private static unsafe List<FileHolder> List(uint session, string path)
    {
        // The first call has no buffer and gives the count. A process can open the file between the two calls,
        // so ERROR_MORE_DATA is possible on the second one too.
        uint capacity = 0;
        var sized = RmGetList(session, out var needed, ref capacity, null, out _);

        if (NobodyHolds(sized, path))
        {
            return [];
        }

        if (needed > MaximumHolders)
        {
            throw new Win32Exception(
                ErrorMoreData,
                $"The Windows Restart Manager reports {needed.ToString(CultureInfo.InvariantCulture)} processes holding '{path}', which is past the {MaximumHolders.ToString(CultureInfo.InvariantCulture)} this build will accept for one file. Something is wrong with the machine, not with the file.");
        }

        var entries = new RmProcessInfo[needed];
        capacity = needed;

        fixed (RmProcessInfo* first = entries)
        {
            var listed = RmGetList(session, out _, ref capacity, first, out _);

            if (listed is ErrorMoreData)
            {
                // The short list would read as complete.
                throw new Win32Exception(
                    listed,
                    $"The set of processes holding '{path}' grew while it was being read, so the list would have been incomplete. Ask again.");
            }

            if (listed is not ErrorSuccess)
            {
                throw new Win32Exception(
                    listed,
                    $"The Windows Restart Manager would not list the processes holding '{path}'.");
            }
        }

        var holders = new List<FileHolder>((int)capacity);

        for (var index = 0; index < capacity; index++)
        {
            var entry = entries[index];

            holders.Add(new FileHolder(
                (int)entry.Process.ProcessId,
                ((long)entry.Process.StartTimeHigh << 32) | entry.Process.StartTimeLow,
                NameOf(entry)));
        }

        return holders;
    }

    /// <summary>
    /// Whether the first answer, which was given no room for a list, means that nobody holds the file.
    /// </summary>
    /// <param name="result">What <c>RmGetList</c> returned.</param>
    /// <param name="path">The file, for the message.</param>
    /// <returns><see langword="true"/> for nobody, <see langword="false"/> when there is a list to read.</returns>
    /// <exception cref="Win32Exception">
    /// The question was refused. The count that comes with a refusal is zero, and that is no answer.
    /// </exception>
    internal static bool NobodyHolds(int result, string path) => result switch
    {
        ErrorSuccess => true,
        ErrorMoreData => false,
        _ => throw new Win32Exception(result, $"The Windows Restart Manager would not list the processes holding '{path}'."),
    };

    /// <summary>What Windows calls a holder. Text for a person; never choose a process by it.</summary>
    private static unsafe string NameOf(RmProcessInfo entry)
    {
        var characters = new char[AppNameLength];

        for (var index = 0; index < AppNameLength; index++)
        {
            var value = entry.AppName[index];

            if (value is 0)
            {
                return new string(characters, 0, index);
            }

            characters[index] = (char)value;
        }

        return new string(characters);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("rstrtmgr.dll")]
    private static unsafe partial int RmStartSession(out uint pSessionHandle, uint dwSessionFlags, char* strSessionKey);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("rstrtmgr.dll")]
    private static unsafe partial int RmRegisterResources(
        uint dwSessionHandle,
        uint nFiles,
        char** rgsFileNames,
        uint nApplications,
        void* rgApplications,
        uint nServices,
        char** rgsServiceNames);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("rstrtmgr.dll")]
    private static unsafe partial int RmGetList(
        uint dwSessionHandle,
        out uint pnProcInfoNeeded,
        ref uint pnProcInfo,
        RmProcessInfo* rgAffectedApps,
        out uint lpdwRebootReasons);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("rstrtmgr.dll")]
    private static partial int RmEndSession(uint dwSessionHandle);

    /// <summary><c>RM_UNIQUE_PROCESS</c>: a pid and the <c>FILETIME</c> it started at.</summary>
    /// <remarks>
    /// The start time is two <c>uint</c>s, because a <c>long</c> would align the struct to 8 bytes and put four bytes
    /// of padding after the pid, and every later field would be read from the wrong offset.
    /// </remarks>
    [StructLayout(LayoutKind.Sequential)]
    private struct RmUniqueProcess
    {
        public uint ProcessId;
        public uint StartTimeLow;
        public uint StartTimeHigh;
    }

    /// <summary><c>RM_PROCESS_INFO</c>, 668 bytes.</summary>
    /// <remarks>The names are <c>ushort</c> buffers, because <c>char</c> ones would make the struct not blittable, which <c>[LibraryImport]</c> needs.</remarks>
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct RmProcessInfo
    {
        public RmUniqueProcess Process;
        public fixed ushort AppName[AppNameLength];

        // CCH_RM_MAX_SVC_NAME + 1. Here for its size: the fields after it depend on it.
        public fixed ushort ServiceShortName[64];
        public int ApplicationType;
        public uint AppStatus;
        public uint TerminalServicesSessionId;
        public int Restartable;
    }
}

/// <summary>One live process holding a file open.</summary>
/// <param name="ProcessId">Its pid, meaningful only with <paramref name="StartedFileTime"/>, because Windows reuses pids.</param>
/// <param name="StartedFileTime">When it started, as the <c>FILETIME</c> that <c>GetProcessTimes</c> reports.</param>
/// <param name="Description">What Windows calls it. Never matched on.</param>
internal sealed record FileHolder(int ProcessId, long StartedFileTime, string Description);
