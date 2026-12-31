// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Protocol;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.TestProbe;

/// <summary>The launcher, child and grandchild processes of the job-containment tests.</summary>
/// <remarks>
/// <para>
/// The launcher is a process of its own because the test is about what happens when the process that holds
/// the job handle is killed from outside, and a test host cannot be that process. It also does the
/// enumeration: <c>IsProcessInJob</c> needs a handle to the job, which is unnamed and never duplicated. The
/// host reads the report and acts only on the pids and creation times in it.
/// </para>
/// <para>
/// Nothing here matches a process by image name. The toolhelp walk declares <c>szExeFile</c> as an opaque
/// buffer and never reads it, and the image path in a report row is only printed.
/// </para>
/// <para>
/// A process is known by a handle or by its pid with its creation time, never by a pid alone, because
/// Windows gives a pid away again. Every member the job's port reports is opened at its join message and
/// held until the report is written.
/// </para>
/// </remarks>
internal static partial class JobProbe
{
    private const uint JobObjectMessageNewProcess = 6;
    private const int JobObjectAssociateCompletionPortClass = 7;
    private const nuint CompletionKey = 0x4242;
    private const uint SnapshotProcesses = 0x00000002;
    private const uint ProcessQueryLimitedInformation = 0x00001000;
    private const uint ProcessTerminate = 0x00000001;

    /// <summary>
    /// Needed to ask a process handle whether it is signalled;
    /// <see cref="ProcessQueryLimitedInformation"/> does not include it.
    /// </summary>
    private const uint Synchronize = 0x00100000;
    private const uint CreateBreakawayFromJob = 0x01000000;
    private const uint CreateNoWindow = 0x08000000;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;
    private const int JobObjectExtendedLimitInformationClass = 9;

    // The files the launcher writes into its output directory. The host names none of them: it prints every
    // small file it finds there when it reports a failure.
    private const string ChildStandardOutputFile = "child-stdout.log";
    private const string ChildStandardErrorFile = "child-stderr.log";
    private const string LauncherErrorFile = "launcher-error.txt";

    private const uint WaitObject0 = 0x00000000;
    private const uint WaitTimeout = 0x00000102;

    /// <summary>
    /// Creates a job with the product's own code, starts a child in it, reports what is inside it, and then
    /// waits to be killed.
    /// </summary>
    /// <remarks>
    /// <paramref name="readyPatience"/> is the host's whole budget. A shorter one of its own here would silently
    /// become the real limit, while the failure would be reported under the host's number.
    /// </remarks>
    public static async Task<int> LauncherAsync(
        string outputDirectory,
        string readyFile,
        TimeSpan readyPatience,
        string command,
        IReadOnlyList<string> arguments,
        LauncherPlant plant)
    {
        _ = Directory.CreateDirectory(outputDirectory);

        // Product code, not a copy of it.
        using var job = JobObject.CreateKillOnClose();

        // Associated before the child exists, so that the first join message is captured. The walk below is
        // seeded with every member the port reported, so it also reaches a process whose parent has exited.
        var port = AssociateCompletionPort(job);

        // Each member is opened as its join message arrives and held until the report is written, because
        // Windows does not reuse a pid while a handle to it is open. A bare pid could name a process outside
        // the job by the time of the walk, and be counted as an escapee. The drain has a thread of its own: its
        // dequeue is a kernel wait.
        using var members = new HeldMembers(job);
        var drain = new Thread(() => DrainCompletionPort(port, members)) { IsBackground = true };
        drain.Start();

        if (plant.ReportedStranger is not 0)
        {
            // One more join message, of the shape the job's own have, that names a live process outside the job:
            // what the port says of a member that exited and whose pid Windows has given away.
            PostJoin(port, plant.ReportedStranger);
        }

        using var process = await JobLauncher.Start(job, command, arguments, outputDirectory, ChildEnvironment.Build());

        // Recorded and not only drained: when the child never comes up, these files are the only evidence.
        Drain(process.StandardOutput, Path.Combine(outputDirectory, ChildStandardOutputFile));
        Drain(process.StandardError, Path.Combine(outputDirectory, ChildStandardErrorFile));

        // Measured on every run: the runs that failed cannot say on their own whether the patience is too short.
        var readyClock = Stopwatch.StartNew();
        JsonNode childReport;

        try
        {
            childReport = await WaitForChildReportAsync(readyFile, readyPatience);
        }
        catch (TimeoutException failure)
        {
            // Written before the throw: the throw ends this process, KILL_ON_JOB_CLOSE ends the whole tree with
            // it, and nothing can say afterwards what happened.
            await File.WriteAllTextAsync(
                Path.Combine(outputDirectory, LauncherErrorFile),
                $"{failure.Message}{Environment.NewLine}"
                + $"The child had{(process.HasExited ? string.Empty : " not")} exited"
                + (process.HasExited ? $" with code {process.TryReadExitCode()?.ToString(CultureInfo.InvariantCulture) ?? "<unreadable>"}" : string.Empty)
                + $". Job members at the timeout: {string.Join(", ", job.ProcessIds())}",
                new UTF8Encoding(false));

            throw;
        }
        finally
        {
            readyClock.Stop();
        }

        // Renderers, the GPU process and crashpad appear after the child reports ready.
        await WaitUntilTheTreeStopsGrowingAsync(job, readyPatience);

        // The job's membership is read before and after the walk, because a browser starts and retires helpers
        // all the time. A row is checked against both lists together, so a process born during the walk counts
        // as a member. What the walk missed is judged by the members in both lists, or a process born during
        // the walk would read as missed.
        var jobBefore = job.ProcessIds();
        var held = members.Held();
        var walk = Walk(process.Id, held.Keys, Snapshot(held));
        var jobAfter = job.ProcessIds();

        var jobProcessIds = jobAfter;
        var jobProcessIdSet = jobBefore.Concat(jobAfter).ToHashSet();
        var stableJobMembers = jobBefore.Where(jobAfter.Contains).ToList();

        // One member of the walk, ended between the second membership list and its row and held open past its
        // exit, as a Chromium helper is that retires during the walk while its parent still holds it.
        using var ended = plant.EndsOneMember ? await EndOneMemberAsync(job, walk, childReport, readyPatience) : null;

        var rows = new JsonArray();
        var escapees = 0;

        foreach (var entry in walk)
        {
            var reading = Query(entry, held, job);

            if (reading is { Verdict: ProcessQueryVerdict.Verdict.Queried, InOurJob: false })
            {
                escapees++;
            }

            rows.Add(new JsonObject
            {
                ["pid"] = entry.ProcessId,
                ["parentPid"] = entry.ParentProcessId,
                ["createdFileTime"] = entry.CreatedFileTime,
                ["depth"] = entry.Depth,
                ["held"] = entry.Held,
                ["imagePath"] = reading.ImagePath,
                ["inOurJob"] = reading.InOurJob,
                ["inAnyJob"] = reading.InAnyJob,
                ["inJobProcessIdList"] = jobProcessIdSet.Contains(entry.ProcessId),
                ["verdict"] = reading.Verdict.ToString(),
                ["note"] = reading.Note,
            });
        }

        var walked = walk.Select(entry => entry.ProcessId).ToHashSet();

        var report = new JsonObject
        {
            ["launcherPid"] = Environment.ProcessId,
            ["rootChildPid"] = process.Id,
            ["readyMilliseconds"] = readyClock.Elapsed.TotalMilliseconds,
            ["readyPatienceMilliseconds"] = readyPatience.TotalMilliseconds,
            ["limitFlags"] = job.LimitFlags,
            ["uiRestrictions"] = job.UiRestrictions,
            ["handleIsInheritable"] = job.HandleIsInheritable,
            ["jobProcessIds"] = new JsonArray([.. jobProcessIds.Select(id => JsonValue.Create(id))]),
            ["jobMembersTheWalkMissed"] = new JsonArray(
                [.. stableJobMembers.Where(id => !walked.Contains(id)).Select(id => JsonValue.Create(id))]),
            ["escapees"] = escapees,
            ["membersHeld"] = held.Count,
            ["joinsNotHeld"] = members.NotHeld(),
            ["walk"] = rows,
            ["endedMember"] = ended is null
                ? null
                : new JsonObject
                {
                    ["pid"] = ended.ProcessId,
                    ["createdFileTime"] = ended.CreatedFileTime,
                },
            ["childReport"] = childReport,
        };

        await File.WriteAllTextAsync(Path.Combine(outputDirectory, "report.json"), report.ToJsonString(), new UTF8Encoding(false));

        // Held until the report is written and no longer; the drain ends with its next message or its next
        // half second.
        members.Release();

        // Written last, and what the test waits for, so that a half-written report is never read.
        await File.WriteAllTextAsync(Path.Combine(outputDirectory, "done"), "ok", new UTF8Encoding(false));

        // The kill from outside is the event the test is about.
        await Task.Delay(Timeout.Infinite);
        return 0;
    }

    /// <summary>
    /// Stands in for <c>node</c>: puts a permissive job like libuv's around itself, starts grandchildren in it,
    /// and tries to break away.
    /// </summary>
    /// <remarks>
    /// libuv creates a job with <c>BREAKAWAY_OK</c> and <c>SILENT_BREAKAWAY_OK</c> and assigns every child that
    /// is not detached to it, and Playwright starts the browser with <c>detached: false</c> on Windows. So that
    /// job always sits between BrowserAI's job and a real browser, and this proves the containment without a
    /// payload. The grandchildren are started with no job call, because a member inherits its job.
    /// </remarks>
    public static async Task<int> ChildAsync(string readyFile, int grandchildCount)
    {
        // First, while the only jobs above this process are BrowserAI's and the suite's, and neither permits a
        // breakaway.
        var (aloneError, alonePid) = AttemptBreakaway();

#pragma warning disable CA2000 // Held for the life of the process: closing this handle would end the grandchildren.
        var libuvShaped = CreateJobObjectW(nint.Zero, null);
#pragma warning restore CA2000

        if (libuvShaped.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "The probe could not create its libuv-shaped job.");
        }

        SetLimitFlags(libuvShaped, JobObjectLimitKillOnJobClose | JobReadings.BreakawayOk | JobReadings.SilentBreakawayOk);

        if (!AssignProcessToJobObject(libuvShaped, GetCurrentProcess()))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "The probe could not join its own libuv-shaped job.");
        }

        var grandchildren = new JsonArray();

        for (var i = 0; i < grandchildCount; i++)
        {
            var grandchild = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(readyFile)!,
                ArgumentList = { "job-grandchild" },
            })!;

            grandchildren.Add(grandchild.Id);
        }

        // Second, with a permissive job between this process and BrowserAI's, as in production.
        var (nestedError, nestedPid) = AttemptBreakaway();

        var report = new JsonObject
        {
            ["childPid"] = Environment.ProcessId,
            ["grandchildPids"] = grandchildren,
            ["breakawayFromOurJobAlone"] = new JsonObject
            {
                ["error"] = aloneError,
                ["pid"] = alonePid,
            },
            ["breakawayInsideNestedJob"] = new JsonObject
            {
                ["error"] = nestedError,
                ["pid"] = nestedPid,
            },
        };

        await File.WriteAllTextAsync(readyFile, report.ToJsonString(), new UTF8Encoding(false));

        await Task.Delay(Timeout.Infinite);
        return 0;
    }

    public static async Task<int> GrandchildAsync()
    {
        await Task.Delay(Timeout.Infinite);
        return 0;
    }

    /// <summary>
    /// Tries to start a process that asks to leave the job, and reports the Win32 error and the pid.
    /// </summary>
    /// <remarks>
    /// With no permissive job in the chain the launch fails with <c>ERROR_ACCESS_DENIED</c> (5). With one inside
    /// ours, as libuv's is in production, the launch succeeds and the new process stops at the first job that
    /// does not permit a breakaway, which is ours. So a launch that succeeds is no failure by itself: the pid is
    /// reported so that the test can see where the process ended up.
    /// </remarks>
    private static (int Error, int ProcessId) AttemptBreakaway()
    {
        var commandLine = new char[Environment.ProcessPath!.Length + " job-grandchild".Length + 3];
        var text = $"\"{Environment.ProcessPath}\" job-grandchild";
        text.CopyTo(0, commandLine, 0, text.Length);

        var startupInfo = default(StartupInfo);
        startupInfo.Cb = Unsafe.SizeOf<StartupInfo>();

        if (!CreateProcessW(
                Environment.ProcessPath,
                ref commandLine[0],
                nint.Zero,
                nint.Zero,
                bInheritHandles: false,
                CreateBreakawayFromJob | CreateNoWindow,
                nint.Zero,
                null,
                ref startupInfo,
                out var information))
        {
            return (Marshal.GetLastPInvokeError(), 0);
        }

        // Left running, so that the walk reaches it and says where it ended up.
        _ = CloseHandle(information.Thread);
        _ = CloseHandle(information.Process);
        return (0, (int)information.ProcessId);
    }

    /// <summary>
    /// Drains one of the child's pipes into a file, so that a chatty child does not block on a full pipe and a
    /// launch that never came up leaves something to read.
    /// </summary>
    private static void Drain(Stream stream, string path) =>
        _ = Task.Run(async () =>
        {
            var buffer = new byte[4096];

            await using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite, bufferSize: 0, FileOptions.Asynchronous);

            int read;

            while ((read = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);

                // Flushed per chunk: this process is killed from outside, and what is still buffered is lost.
                await file.FlushAsync().ConfigureAwait(false);
            }
        });

    /// <summary>Waits until the job's membership has stopped changing.</summary>
    /// <remarks>
    /// A fixed wait fails silently: it walks a tree that is still coming up, and "every process is in our job"
    /// is then said of fewer processes than there are. Running out of <paramref name="patience"/> is no error
    /// here, because the host's own assertions decide and have the evidence.
    /// </remarks>
    private static async Task WaitUntilTheTreeStopsGrowingAsync(JobObject job, TimeSpan patience)
    {
        // Ten equal readings, 100 ms apart.
        const int StillReadings = 10;

        var deadline = Stopwatch.StartNew();
        var previous = new HashSet<int>();
        var still = 0;

        while (deadline.Elapsed < patience)
        {
            var members = job.ProcessIds().ToHashSet();

            still = members.SetEquals(previous) ? still + 1 : 0;
            previous = members;

            if (still >= StillReadings)
            {
                return;
            }

            await Task.Delay(100);
        }
    }

    /// <summary>
    /// Ends the child's first grandchild, waits for its exit, and answers it still held open: a walked member
    /// that has gone by the time its row is read while a handle still holds it.
    /// </summary>
    /// <remarks>
    /// The handle it ends the process through has to name the process the walk listed, by creation time, and be
    /// in this launcher's job. While it stays open, <c>OpenProcess</c> on the pid still succeeds and
    /// <c>IsProcessInJob</c> says yes, though neither the job's own list nor a toolhelp snapshot names it.
    /// </remarks>
    private static async Task<EndedMember> EndOneMemberAsync(JobObject job, List<ProcessEntry> walk, JsonNode childReport, TimeSpan patience)
    {
        var named = childReport["grandchildPids"]?.AsArray().FirstOrDefault()
            ?? throw new InvalidOperationException($"The child's report names no grandchild, so the plant has nothing to end: {childReport.ToJsonString()}");
        var processId = (int)named;
        var victim = walk.Find(entry => entry.ProcessId == processId);

        if (victim.ProcessId != processId)
        {
            throw new InvalidOperationException($"The walk did not reach the child's first grandchild, pid {processId.ToString(CultureInfo.InvariantCulture)}, so the plant has nothing to end.");
        }

        var handle = OpenProcessToEnd(ProcessTerminate | Synchronize | ProcessQueryLimitedInformation, bInheritHandle: false, (uint)processId);

        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw new Win32Exception(error, $"Could not open the child's first grandchild, pid {processId.ToString(CultureInfo.InvariantCulture)}, to end it.");
        }

        var ended = new EndedMember(processId, victim.CreatedFileTime, handle);

        try
        {
            if (!GetProcessTimes(handle, out var created, out _, out _, out _) || created != victim.CreatedFileTime)
            {
                throw new InvalidOperationException($"Pid {processId.ToString(CultureInfo.InvariantCulture)} no longer names the grandchild the walk listed, so the plant ends nothing.");
            }

            if (!IsProcessInJob(handle, job.Handle, out var member) || !member)
            {
                throw new InvalidOperationException($"Pid {processId.ToString(CultureInfo.InvariantCulture)} is not in this launcher's job, so the plant ends nothing.");
            }

            if (!TerminateProcess(handle, 1))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), $"Could not end the child's first grandchild, pid {processId.ToString(CultureInfo.InvariantCulture)}.");
            }

            return await HandleWaits.WhenSignaledAsync(ended, patience)
                ? ended
                : throw new TimeoutException($"The child's first grandchild, pid {processId.ToString(CultureInfo.InvariantCulture)}, was still running {patience.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)} s after it was ended.");
        }
        catch
        {
            ended.Dispose();
            throw;
        }
    }

    /// <summary>Waits for the report the child writes once its own tree is up, and reads it.</summary>
    /// <remarks>
    /// It waits for a report that reads, and not for the file: a file exists before its writer has written it.
    /// PowerShell's <c>Set-Content</c> is refused while any reader has the file open, however it is shared, so
    /// a child must not write its report with that.
    /// </remarks>
    private static async Task<JsonNode> WaitForChildReportAsync(string path, TimeSpan patience)
    {
        var deadline = Stopwatch.StartNew();
        string? unread = null;

        while (deadline.Elapsed < patience)
        {
            if (File.Exists(path))
            {
                try
                {
                    // Shared for writing, because the child may be about to write it.
                    await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
                    using var reader = new StreamReader(stream);

                    if (JsonNode.Parse(await reader.ReadToEndAsync()) is { } report)
                    {
                        return report;
                    }

                    unread = "it holds a JSON null";
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or JsonException)
                {
                    unread = failure.Message;
                }
            }

            await Task.Delay(25);
        }

        throw new TimeoutException(unread is null
            ? $"The child never wrote '{path}'."
            : $"The child made '{path}', and it never read as a report: {unread}");
    }

    private static nint AssociateCompletionPort(JobObject job)
    {
        var port = CreateIoCompletionPort(-1, nint.Zero, nuint.Zero, 1);

        if (port == nint.Zero)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not create the completion port for the job.");
        }

        var association = new JobObjectAssociateCompletionPort
        {
            CompletionKey = CompletionKey,
            CompletionPort = port,
        };

        return SetInformationJobObject(
            job.Handle,
            JobObjectAssociateCompletionPortClass,
            ref association,
            (uint)Unsafe.SizeOf<JobObjectAssociateCompletionPort>())
            ? port
            : throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not associate a completion port with the job.");
    }

    /// <summary>
    /// Posts one join message to the job's port, of the shape the job's own have: its number where a transfer's
    /// byte count would be, the port's key, and the pid where an <c>OVERLAPPED</c> pointer would be.
    /// </summary>
    private static void PostJoin(nint port, int processId)
    {
        if (!PostQueuedCompletionStatus(port, JobObjectMessageNewProcess, CompletionKey, processId))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not post the planted join message to the job's port.");
        }
    }

    private static void DrainCompletionPort(nint port, HeldMembers members)
    {
        while (!members.Released)
        {
            if (GetQueuedCompletionStatus(port, out var message, out _, out var overlapped, 500) && message == JobObjectMessageNewProcess)
            {
                // The "overlapped" pointer is the pid for job messages.
                members.Joined((int)overlapped);
            }
        }
    }

    private static void SetLimitFlags(SafeJobHandle job, uint limitFlags)
    {
        var information = default(JobObjectExtendedLimitInformation);
        information.BasicLimitInformation.LimitFlags = limitFlags;

        if (!SetInformationJobObject(
                job,
                JobObjectExtendedLimitInformationClass,
                ref information,
                (uint)Unsafe.SizeOf<JobObjectExtendedLimitInformation>()))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "The probe could not configure its libuv-shaped job.");
        }
    }

    /// <summary>
    /// A toolhelp walk of the descendants of the root child and of every member the launcher holds, shallowest
    /// first.
    /// </summary>
    /// <remarks>
    /// A process whose parent has exited cannot be reached from the root, so the held members are seeds too.
    /// Each seed's pid is pinned by an open handle, so the snapshot's entry under that pid is that process. A
    /// held member that has exited is in no snapshot and seeds nothing.
    /// </remarks>
    /// <param name="rootProcessId">The root child.</param>
    /// <param name="held">The pids of the members that the launcher holds.</param>
    /// <param name="all">The snapshot's entries, as <see cref="ToWalk"/> gives them.</param>
    internal static List<ProcessEntry> Walk(int rootProcessId, IEnumerable<int> held, IReadOnlyList<ProcessEntry> all)
    {
        var byProcessId = all.ToDictionary(entry => entry.ProcessId);
        var children = all.GroupBy(entry => entry.ParentProcessId).ToDictionary(group => group.Key, group => group.ToList());

        var seeds = new List<int> { rootProcessId };
        seeds.AddRange(held.Where(id => id != rootProcessId));

        var result = new List<ProcessEntry>();
        var seen = new HashSet<int>();
        var pending = new Stack<ProcessEntry>();

        foreach (var seed in seeds.Where(byProcessId.ContainsKey))
        {
            pending.Push(byProcessId[seed] with { Depth = 0 });
        }

        while (pending.Count > 0)
        {
            var entry = pending.Pop();

            if (!seen.Add(entry.ProcessId))
            {
                continue;
            }

            result.Add(entry);

            if (!children.TryGetValue(entry.ProcessId, out var descendants))
            {
                continue;
            }

            foreach (var descendant in descendants.Where(candidate => candidate.ProcessId != entry.ProcessId))
            {
                if (descendant.CreatedFileTime is not 0 && entry.CreatedFileTime is not 0 && descendant.CreatedFileTime < entry.CreatedFileTime)
                {
                    // A pid the kernel reused: a child cannot be older than its parent.
                    continue;
                }

                pending.Push(descendant with { Depth = entry.Depth + 1 });
            }
        }

        return [.. result.OrderBy(entry => entry.Depth).ThenBy(entry => entry.ProcessId)];
    }

    /// <summary>Every process on the PC that a walk may follow, each with its parent and its creation time.</summary>
    private static List<ProcessEntry> Snapshot(Dictionary<int, HeldMember> held)
    {
        var listed = new List<(int ProcessId, int ParentProcessId)>();

        using var snapshot = CreateToolhelp32Snapshot(SnapshotProcesses, 0);

        if (snapshot.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not take a process snapshot.");
        }

        // Read once the snapshot exists, and compared with every creation time read after it.
        var taken = DateTime.UtcNow.ToFileTimeUtc();

        var entry = default(ProcessEntry32);
        entry.Size = (uint)Unsafe.SizeOf<ProcessEntry32>();

        if (!Process32FirstW(snapshot, ref entry))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not read the first process in the snapshot.");
        }

        do
        {
            listed.Add(((int)entry.ProcessId, (int)entry.ParentProcessId));
        }
        while (Process32NextW(snapshot, ref entry));

        return ToWalk(listed, held.ToDictionary(static member => member.Key, static member => member.Value.CreatedFileTime), CreationTimeOf, taken);
    }

    /// <summary>The processes of a snapshot that a walk may follow, each with its creation time.</summary>
    /// <remarks>
    /// <para>
    /// A held member's creation time comes from the launcher's own handle. Any other is read by opening its pid
    /// after the snapshot. A process that has gone by then is left out: its open is refused, or it lands on another
    /// process that got the pid since and was created after the snapshot.
    /// </para>
    /// <para>
    /// Such a process can be a stranger's. Its parent can be gone, and Windows can have given that pid to a member of this
    /// tree since. Without a creation time the walk would take the stranger for that member's child, and the stranger's
    /// own children for processes outside the job. One that Windows refuses to open is another account's, and is left out
    /// for the same reason.
    /// </para>
    /// <para>
    /// Nothing of this tree is lost by it, because the launcher holds its members and opens none of them here. A process
    /// that cannot be read for another reason stays in with the time 0, and its query says why.
    /// </para>
    /// </remarks>
    /// <param name="listed">The snapshot's pids, each with its parent's.</param>
    /// <param name="held">The creation times of the members that the launcher holds, by pid.</param>
    /// <param name="open">Reads the creation time of a pid, or says with which error its open failed.</param>
    /// <param name="taken">When the snapshot was taken.</param>
    internal static List<ProcessEntry> ToWalk(
        IEnumerable<(int ProcessId, int ParentProcessId)> listed,
        IReadOnlyDictionary<int, long> held,
        Func<int, (long Created, int Error)> open,
        long taken)
    {
        var entries = new List<ProcessEntry>();

        foreach (var (processId, parentProcessId) in listed)
        {
            if (held.TryGetValue(processId, out var pinned))
            {
                entries.Add(new ProcessEntry(processId, parentProcessId, pinned, 0, Held: true));
                continue;
            }

            var (created, error) = open(processId);

            if (created > taken || (error is not 0 && ProcessQueryVerdict.ForFailedOpen(error) is ProcessQueryVerdict.Verdict.Exited))
            {
                continue;
            }

            entries.Add(new ProcessEntry(processId, parentProcessId, created, 0, Held: false));
        }

        return entries;
    }

    /// <summary>When a process was created, or 0 when that cannot be read, and the error of an open that failed.</summary>
    private static (long Created, int Error) CreationTimeOf(int processId)
    {
        using var handle = OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, (uint)processId);

        return handle.IsInvalid
            ? (0, Marshal.GetLastPInvokeError())
            : (GetProcessTimes(handle, out var creation, out _, out _, out _) ? creation : 0, 0);
    }

    /// <summary>
    /// Asks Windows about one walked process: whether it is still there first, and only then whether it is in
    /// the job.
    /// </summary>
    /// <remarks>
    /// The order matters. While anything holds a handle to an exited member, <c>IsProcessInJob</c> says it is in
    /// the job although the job's own list leaves it out, so the other way round a helper that retired during the
    /// walk reads as a live member that the list misses. A process the launcher does not hold is asked about only
    /// when its creation time matches the walk's, or a reused pid would read as a process outside the job.
    /// </remarks>
    private static Reading Query(ProcessEntry entry, Dictionary<int, HeldMember> held, JobObject job)
    {
        if (held.TryGetValue(entry.ProcessId, out var member))
        {
            return Read(member.Handle, job);
        }

        using var handle = OpenProcess(Synchronize | ProcessQueryLimitedInformation, bInheritHandle: false, (uint)entry.ProcessId);

        if (handle.IsInvalid)
        {
            // The tree is live, so the process may have gone since the walk. ProcessQueryVerdict decides that
            // from the error, once; any other error stays Unreadable and fails the run.
            var lastError = Marshal.GetLastPInvokeError();
            var note = $"OpenProcess failed with {lastError.ToString(CultureInfo.InvariantCulture)}";

            return ProcessQueryVerdict.ForFailedOpen(lastError) is ProcessQueryVerdict.Verdict.Exited
                ? Reading.Exited(note + ", so this process had exited between the walk and the query")
                : Reading.Unreadable(note);
        }

        if (!GetProcessTimes(handle, out var created, out _, out _, out _))
        {
            return Reading.Unreadable($"GetProcessTimes failed with {Marshal.GetLastPInvokeError().ToString(CultureInfo.InvariantCulture)}");
        }

        return ProcessQueryVerdict.ForCreationTime(entry.CreatedFileTime, created) switch
        {
            ProcessQueryVerdict.Verdict.Queried => Read(handle, job),
            ProcessQueryVerdict.Verdict.Exited => Reading.Exited(
                $"its pid now names a process created at {created.ToString(CultureInfo.InvariantCulture)}, and not the one the walk listed, so that one had exited between the walk and the query"),
            _ => Reading.Unreadable("the walk could not read when this process was created, so nothing says whether its pid still names the same one"),
        };
    }

    /// <summary>
    /// Reads one process through a handle with <c>SYNCHRONIZE</c> that is known to name it. The wait has a zero
    /// timeout, so it only asks whether the handle is signalled and blocks nothing.
    /// </summary>
    private static Reading Read(SafeProcessHandle handle, JobObject job)
    {
        var answer = WaitForSingleObject(handle, 0);

        return answer switch
        {
            WaitObject0 => Reading.Exited("it had exited between the walk and the query"),
            WaitTimeout => new Reading(ProcessQueryVerdict.Verdict.Queried, job.Contains(handle), JobReadings.IsInAnyJob(handle), ImagePathOf(handle), string.Empty),
            _ => Reading.Unreadable(
                $"WaitForSingleObject answered 0x{answer.ToString("X8", CultureInfo.InvariantCulture)} with error {Marshal.GetLastPInvokeError().ToString(CultureInfo.InvariantCulture)}"),
        };
    }

    /// <summary>
    /// What the query of one walked process established. The two memberships are null when they were not asked,
    /// the image path is printed and never compared, and the note says why a row is not a plain read.
    /// </summary>
    private readonly record struct Reading(ProcessQueryVerdict.Verdict Verdict, bool? InOurJob, bool? InAnyJob, string? ImagePath, string Note)
    {
        /// <summary>A process that had gone by its query: counted neither in the job nor out of it.</summary>
        public static Reading Exited(string note) => new(ProcessQueryVerdict.Verdict.Exited, null, null, null, note);

        /// <summary>A process nothing could be read about, which fails the run.</summary>
        public static Reading Unreadable(string note) => new(ProcessQueryVerdict.Verdict.Unreadable, null, null, null, note);
    }

    /// <summary>
    /// Every member of the job that its port reported, held open from its join message until the report is
    /// written, and every join message that held nothing, with the reason.
    /// </summary>
    /// <remarks>
    /// Between a member's creation and this open, the member can exit and its pid can go to another process.
    /// That process is not in the job, <c>IsProcessInJob</c> says so, and the message holds nothing. A member
    /// that exited while something still holds it opens, and is held for what it is.
    /// </remarks>
    private sealed class HeldMembers(JobObject job) : IDisposable
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<int, HeldMember> _held = [];
        private readonly List<(int ProcessId, string Reason)> _notHeld = [];
        private bool _released;

        /// <summary>Whether the report is written and every handle let go.</summary>
        public bool Released
        {
            get
            {
                lock (_gate)
                {
                    return _released;
                }
            }
        }

        /// <summary>Holds the process a join message names, when it is this job's.</summary>
        public void Joined(int processId)
        {
            var handle = OpenProcess(Synchronize | ProcessQueryLimitedInformation, bInheritHandle: false, (uint)processId);
            string? reason;

            try
            {
                if (handle.IsInvalid)
                {
                    reason = $"OpenProcess failed with {Marshal.GetLastPInvokeError().ToString(CultureInfo.InvariantCulture)}, so the member had exited and nothing held it";
                }
                else
                {
                    reason = ReasonNotToHold(handle, out var created);

                    if (reason is null)
                    {
                        lock (_gate)
                        {
                            // A message that arrives after the report holds nothing, and a second message for a member already
                            // held needs no second handle. The held handle prevents another process under the same pid; the
                            // report says so if it ever happens.
                            if (!_released)
                            {
                                if (!_held.TryGetValue(processId, out var already))
                                {
                                    _held[processId] = new HeldMember(processId, created, handle);
                                    handle = null;
                                }
                                else if (already.CreatedFileTime != created)
                                {
                                    reason = $"a second process under a pid already held, created at {created.ToString(CultureInfo.InvariantCulture)}, which a held handle is measured to prevent";
                                }
                            }
                        }
                    }
                }
            }
            finally
            {
                handle?.Dispose();
            }

            if (reason is not null)
            {
                Refuse(processId, reason);
            }
        }

        /// <summary>A copy of the members held now, by pid. The handles stay this object's.</summary>
        public Dictionary<int, HeldMember> Held()
        {
            lock (_gate)
            {
                return [with(_held)];
            }
        }

        public JsonArray NotHeld()
        {
            lock (_gate)
            {
                return [.. _notHeld.Select(entry => new JsonObject { ["pid"] = entry.ProcessId, ["reason"] = entry.Reason })];
            }
        }

        public void Release()
        {
            lock (_gate)
            {
                _released = true;

                foreach (var member in _held.Values)
                {
                    member.Dispose();
                }

                _held.Clear();
            }
        }

        /// <inheritdoc />
        public void Dispose() => Release();

        private string? ReasonNotToHold(SafeProcessHandle handle, out long created)
        {
            created = 0;

            try
            {
                if (!job.Contains(handle))
                {
                    return "its pid names a process outside the job, so the member had exited and Windows had given the pid away before it was opened";
                }
            }
            catch (Win32Exception failure)
            {
                return $"IsProcessInJob failed with {failure.NativeErrorCode.ToString(CultureInfo.InvariantCulture)}";
            }

            return GetProcessTimes(handle, out created, out _, out _, out _)
                ? null
                : $"GetProcessTimes failed with {Marshal.GetLastPInvokeError().ToString(CultureInfo.InvariantCulture)}";
        }

        private void Refuse(int processId, string reason)
        {
            lock (_gate)
            {
                _notHeld.Add((processId, reason));
            }
        }
    }

    /// <summary>One member held open from its join message. The handle pins its pid.</summary>
    private sealed class HeldMember(int processId, long createdFileTime, SafeProcessHandle handle) : IDisposable
    {
        public int ProcessId { get; } = processId;

        public long CreatedFileTime { get; } = createdFileTime;

        public SafeProcessHandle Handle { get; } = handle;

        /// <inheritdoc />
        public void Dispose() => Handle.Dispose();
    }

    /// <summary>
    /// A process's full image path, for a person who reads the report, or null when Windows does not give it. It
    /// refuses the read for an exited process with error 31.
    /// </summary>
    private static string? ImagePathOf(SafeProcessHandle handle)
    {
        // Sized for the extended limit, as the product's own read is.
        var buffer = new char[32768];
        var length = (uint)buffer.Length;

        return QueryFullProcessImageNameW(handle, 0, ref buffer[0], ref length)
            ? new string(buffer, 0, (int)length)
            : null;
    }

    /// <summary>
    /// One process in the snapshot: identity only, never a name. The creation time is 0 when it could not be
    /// read as the snapshot's, the depth counts from a seed, and <paramref name="Held"/> says that the launcher
    /// has held it since its join message.
    /// </summary>
    internal readonly record struct ProcessEntry(int ProcessId, int ParentProcessId, long CreatedFileTime, int Depth, bool Held);

    /// <summary>The member that was ended on purpose, held open past its exit until the launcher ends.</summary>
    private sealed class EndedMember : WaitHandle
    {
        /// <summary>Takes over the open handle the member was ended through.</summary>
        public EndedMember(int processId, long createdFileTime, SafeWaitHandle handle)
        {
            ProcessId = processId;
            CreatedFileTime = createdFileTime;
            SafeWaitHandle = handle;
        }

        public int ProcessId { get; }

        public long CreatedFileTime { get; }
    }

    /// <summary>
    /// The 260-character image-name field: declared so that the structure has the size Windows expects, and
    /// never read, because a process is never matched by image name.
    /// </summary>
    /// <remarks>
    /// <see cref="ushort"/> and not <see cref="char"/>, which is not blittable under runtime marshalling and is
    /// refused by the generator with SYSLIB1051.
    /// </remarks>
    [InlineArray(260)]
    private struct ImageNameWeDoNotRead
    {
        private ushort _element0;
    }

#pragma warning disable CS0649 // Filled in by the kernel; several fields exist only to give the struct the size Windows expects.
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessEntry32
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public nuint DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        public ImageNameWeDoNotRead ImageName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectAssociateCompletionPort
    {
        public nuint CompletionKey;
        public nint CompletionPort;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation
    {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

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
    private struct ProcessInformation
    {
        public nint Process;
        public nint Thread;
        public uint ProcessId;
        public uint ThreadId;
    }
#pragma warning restore CS0649

    // System32 only, on every P/Invoke in this repository (CA5392).
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint CreateIoCompletionPort(nint fileHandle, nint existingCompletionPort, nuint completionKey, uint numberOfConcurrentThreads);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetQueuedCompletionStatus(
        nint completionPort,
        out uint lpNumberOfBytesTransferred,
        out nuint lpCompletionKey,
        out nint lpOverlapped,
        uint dwMilliseconds);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostQueuedCompletionStatus(
        nint completionPort,
        uint dwNumberOfBytesTransferred,
        nuint dwCompletionKey,
        nint lpOverlapped);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(
        SafeJobHandle hJob,
        int jobObjectInformationClass,
        ref JobObjectAssociateCompletionPort lpJobObjectInformation,
        uint cbJobObjectInformationLength);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "SetInformationJobObject")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(
        SafeJobHandle hJob,
        int jobObjectInformationClass,
        ref JobObjectExtendedLimitInformation lpJobObjectInformation,
        uint cbJobObjectInformationLength);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeJobHandle CreateJobObjectW(nint lpJobAttributes, string? lpName);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(SafeJobHandle hJob, nint hProcess);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeSnapshotHandle CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32FirstW(SafeSnapshotHandle hSnapshot, ref ProcessEntry32 lppe);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32NextW(SafeSnapshotHandle hSnapshot, ref ProcessEntry32 lppe);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        uint dwProcessId);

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
    private static partial uint WaitForSingleObject(SafeProcessHandle hHandle, uint dwMilliseconds);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageNameW(
        SafeProcessHandle hProcess,
        uint dwFlags,
        ref char lpExeName,
        ref uint lpdwSize);

    /// <summary>
    /// <c>OpenProcess</c> with a handle a <see cref="WaitHandle"/> can own, so that the product's
    /// <c>HandleWaits</c> can wait for the process.
    /// </summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", EntryPoint = "OpenProcess", SetLastError = true)]
    private static partial SafeWaitHandle OpenProcessToEnd(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        uint dwProcessId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(
        SafeWaitHandle hProcess,
        out long lpCreationTime,
        out long lpExitTime,
        out long lpKernelTime,
        out long lpUserTime);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsProcessInJob(
        SafeWaitHandle processHandle,
        SafeJobHandle jobHandle,
        [MarshalAs(UnmanagedType.Bool)] out bool result);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(SafeWaitHandle hProcess, uint uExitCode);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcessW(
        string? lpApplicationName,
        ref char lpCommandLine,
        nint lpProcessAttributes,
        nint lpThreadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
        uint dwCreationFlags,
        nint lpEnvironment,
        string? lpCurrentDirectory,
        ref StartupInfo lpStartupInfo,
        out ProcessInformation lpProcessInformation);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint hObject);
}

/// <summary>
/// What a run of the launcher adds to an ordinary one. <paramref name="ReportedStranger"/> is a pid posted to
/// the job's port as one more join message before the child starts, or 0 for none.
/// <paramref name="EndsOneMember"/> ends the child's first grandchild between the walk and its rows and holds
/// it open past its exit.
/// </summary>
internal readonly record struct LauncherPlant(int ReportedStranger, bool EndsOneMember)
{
    /// <summary>The ordinary run.</summary>
    public static LauncherPlant None => default;
}

/// <summary>A toolhelp snapshot handle that closes itself.</summary>
internal sealed partial class SafeSnapshotHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    /// <summary>Creates an invalid handle for the marshaller to fill in.</summary>
    public SafeSnapshotHandle()
        : base(ownsHandle: true)
    {
    }

    /// <inheritdoc />
    protected override bool ReleaseHandle() => CloseHandle(handle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint hObject);
}
