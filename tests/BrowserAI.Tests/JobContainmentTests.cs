// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.TestProbe;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// Nothing leaks: a real tree of descendants, every member proven to be in the job, the launcher killed
/// from outside, and nothing left alive.
/// </summary>
/// <remarks>
/// <para>
/// The launcher is a separate process and is terminated from outside, because containment has to hold
/// when BrowserAI dies without running any code.
/// </para>
/// <para>
/// The launcher answers whether a pid is in the job, because the job has no name and its handle is
/// never duplicated. It writes what it found to a file, and the test reads that.
/// </para>
/// <para>
/// Two lists have to agree in both directions: the kernel's own member list, and a walk of descendants
/// seeded from an I/O completion port on the job. A process whose parent has exited is invisible to a
/// walk alone. The launcher holds each member from its join message, because by the time of the walk a
/// bare pid may name another process.
/// </para>
/// <para>
/// Nothing here finds a process by its image name. A pid is checked against its recorded creation time
/// before anything acts on it.
/// </para>
/// </remarks>
internal sealed class JobContainmentTests
{
    private static readonly string ProbePath = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");

    /// <summary>
    /// How long the launcher gets to bring a tree up and report on it. A tight bound would report a slow
    /// machine as a containment failure.
    /// </summary>
    private static readonly TimeSpan ReportPatience = TestDefaults.ProcessHang;

    /// <summary>
    /// How long every member of the tree gets to be gone after the launcher is terminated.
    /// </summary>
    private static readonly TimeSpan TeardownPatience = TestDefaults.ProcessHang;

    /// <summary>
    /// A node child that starts two of its own and then reports the tree. An ordinary
    /// <c>child_process.spawn</c> puts them in libuv's permissive job, which is the configuration that
    /// leaks when the outer job is wrong.
    /// </summary>
    private const string NodeTreeScript =
        "const cp=require('child_process');const fs=require('fs');" +
        "const kids=[];" +
        "for(let i=0;i<2;i++){kids.push(cp.spawn(process.execPath,['-e','setInterval(()=>{},1e9)'],{stdio:'ignore'}).pid);}" +
        "fs.writeFileSync(process.argv[1],JSON.stringify({childPid:process.pid,grandchildPids:kids}));" +
        "setInterval(()=>{},1e9);";

    [Test]
    public async Task ADescendantTreeIsContainedAndNothingSurvivesTheLauncher()
    {
        // The probe child puts libuv's kind of job around itself before it spawns anything, so this covers the
        // nested permissive job on a machine with no payload built.
        var report = await RunAsync("job-probe-tree", ProbePath, ["job-child", "{ready}", "3"], expectedMinimumProcesses: 4);
        var child = report["childReport"]!;

        // 5 is ERROR_ACCESS_DENIED: without a permissive job in the chain, a job that grants no breakaway
        // turns an escape into a failed launch, and no process is created.
        await Assert.That((int)child["breakawayFromOurJobAlone"]!["error"]!).IsEqualTo(5);
        await Assert.That((int)child["breakawayFromOurJobAlone"]!["pid"]!).IsEqualTo(0);

        // With libuv's permissive job inside ours the launch succeeds, because the inner job grants the
        // request. The child still cannot leave ours: a breakaway goes up the hierarchy and stops at the first
        // job that does not permit it. So what counts is that the child is in the walk, where every row is
        // held to be in our job.
        var escaper = (int)child["breakawayInsideNestedJob"]!["pid"]!;

        await Assert.That((int)child["breakawayInsideNestedJob"]!["error"]!).IsEqualTo(0);
        await Assert.That(escaper).IsNotEqualTo(0);
        await Assert.That(report["walk"]!.AsArray().Select(row => (int)row!["pid"]!)).Contains(escaper);
    }

    /// <summary>
    /// A pid that vanishes between the walk and the query is exited, and a query that fails for any other
    /// reason is still a failure.
    /// </summary>
    /// <remarks>
    /// An exited process is neither a survivor nor an escapee, so it must not fail a containment test. The
    /// error number that means it is measured here, against a process that has gone and one that is alive.
    /// </remarks>
    [Test]
    public async Task AWalkedPidThatVanishedBeforeTheQueryIsExitedAndAnyOtherFailureIsStillAFailure()
    {
        // What Windows says about a pid that has gone. Nothing holds a handle to this process once its Process
        // object is disposed.
        int gonePid;

        using (var transient = Process.Start(new ProcessStartInfo(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
            "/c exit")
        {
            UseShellExecute = false,

            // Redirecting the streams does not suppress the console, so without this a window would flash on the
            // screen.
            CreateNoWindow = true,
        })!)
        {
            gonePid = transient.Id;
            await transient.WaitForExitAsync();
        }

        // The pid is released when the last handle closes.
        var goneError = 0;

        _ = await WaitForAsync(() => (goneError = ProcessIdentity.OpenProcessErrorFor(gonePid)) is not 0, TestDefaults.ProcessHang);

        await Assert.That(goneError)
            .IsEqualTo(ProcessQueryVerdict.InvalidParameter)
            .Because("the classification below keys on this number and it must be the one Windows actually returns");

        // The control: a pid that is alive opens, so the failed open above is a real reading.
        await Assert.That(ProcessIdentity.OpenProcessErrorFor(Environment.ProcessId))
            .IsEqualTo(0)
            .Because("a probe that can only ever fail proves nothing about the failing case");

        // The classification, over that measured number and its sibling.
        await Assert.That(ProcessQueryVerdict.ForFailedOpen(goneError))
            .IsEqualTo(ProcessQueryVerdict.Verdict.Exited);

        await Assert.That(ProcessQueryVerdict.ForFailedOpen(ProcessQueryVerdict.AccessDenied))
            .IsEqualTo(ProcessQueryVerdict.Verdict.Exited)
            .Because("PROCESS_QUERY_LIMITED_INFORMATION is granted over every same-user unprotected process, so a denial means the pid was recycled and the process we walked has gone");

        // Real Win32 errors that do not mean a vanished pid. Each must stay a failure.
        foreach (var unrelated in new[]
        {
            6,    // ERROR_INVALID_HANDLE
            8,    // ERROR_NOT_ENOUGH_MEMORY
            50,   // ERROR_NOT_SUPPORTED
            1450, // ERROR_NO_SYSTEM_RESOURCES
        })
        {
            await Assert.That(ProcessQueryVerdict.ForFailedOpen(unrelated))
                .IsEqualTo(ProcessQueryVerdict.Verdict.Unreadable)
                .Because($"{unrelated} is not a pid that vanished and nothing here may absorb it");
        }

        // A pid that opens is the walked process when its creation time is the same. A walk that could not read that time
        // knows nothing, and a live process must not pass for one that has gone.
        await Assert.That(ProcessQueryVerdict.ForCreationTime(walked: 500, now: 500)).IsEqualTo(ProcessQueryVerdict.Verdict.Queried);
        await Assert.That(ProcessQueryVerdict.ForCreationTime(walked: 500, now: 600)).IsEqualTo(ProcessQueryVerdict.Verdict.Exited);
        await Assert.That(ProcessQueryVerdict.ForCreationTime(walked: 0, now: 600)).IsEqualTo(ProcessQueryVerdict.Verdict.Unreadable);
    }

    /// <summary>
    /// A process of somebody else whose parent's pid belongs to a member of this tree by now is not walked, also when it
    /// ends between the snapshot and the look at its creation time. A live child outside the job still is.
    /// </summary>
    /// <remarks>
    /// Neither job list has such a process, so the tests above and below would call it one that escaped. The pids and
    /// times here are made up, because no test can bring about that order of a start and an end.
    /// </remarks>
    [Test]
    public async Task AStrangerThatEndsBeforeItsAgeIsReadIsNotWalked()
    {
        const long Taken = 1_000;
        const int Root = 100;
        const int Escaped = 104;
        const int Unreadable = 108;
        const int Held = 112;
        const int Gone = 200;
        const int ChildOfTheGone = 204;
        const int PidGivenAway = 208;
        const int ChildOfTheGivenAway = 212;
        const int Refused = 216;

        (int ProcessId, int ParentProcessId)[] listed =
        [
            (Root, 4), (Escaped, Root), (Unreadable, Root), (Held, 900),
            (Gone, Root), (ChildOfTheGone, Gone), (PidGivenAway, Root), (ChildOfTheGivenAway, PidGivenAway), (Refused, Root),
        ];

        var opened = new Dictionary<int, (long Created, int Error)>
        {
            [Root] = (500, 0),
            [Escaped] = (600, 0),
            [Unreadable] = (0, 1450), // ERROR_NO_SYSTEM_RESOURCES, which says nothing about the process.
            [Gone] = (0, ProcessQueryVerdict.InvalidParameter),
            [ChildOfTheGone] = (300, 0),
            [PidGivenAway] = (Taken + 1, 0),
            [ChildOfTheGivenAway] = (300, 0),
            [Refused] = (0, ProcessQueryVerdict.AccessDenied),
        };

        // The held member is not opened, so it has no entry here and an open of it would throw.
        var entries = JobProbe.ToWalk(listed, new Dictionary<int, long> { [Held] = 700 }, processId => opened[processId], Taken);
        var walked = JobProbe.Walk(Root, [Held], entries).Select(static entry => entry.ProcessId);

        await Assert.That(walked).IsEquivalentTo([Root, Held, Escaped, Unreadable]);
    }

    /// <summary>
    /// A join message whose pid names a process outside the job seeds nothing, and the walk neither reaches
    /// that process nor counts it.
    /// </summary>
    /// <remarks>
    /// The pid of a helper that Chromium has retired can belong to a process outside the job by the time of
    /// the walk. The launcher's <c>job-launcher-told-of</c> mode posts such a join message by hand, naming
    /// this test host, which is outside the launcher's job. A launcher that seeds its walk with bare pids
    /// counts the test host and everything it started.
    /// </remarks>
    [Test]
    public async Task APidThePortReportedThatNamesAProcessOutsideTheJobIsNeitherWalkedNorCounted()
    {
        var stranger = Environment.ProcessId;

        var report = await RunAsync(
            "job-probe-told-of",
            ProbePath,
            ["job-child", "{ready}", "3"],
            expectedMinimumProcesses: 4,
            mode: ["job-launcher-told-of", stranger.ToString(CultureInfo.InvariantCulture)]);

        var said = report.ToJsonString();

        await Assert.That(report["walk"]!.AsArray().Select(row => (int)row!["pid"]!)).DoesNotContain(stranger).Because(said);
        await Assert.That(report["joinsNotHeld"]?.AsArray().Select(entry => (int)entry!["pid"]!) ?? []).Contains(stranger).Because(said);
    }

    /// <summary>
    /// A walked member that has exited by the time its row is read is <c>Exited</c>, counted neither in the
    /// job nor out of it, while a handle still holds it.
    /// </summary>
    /// <remarks>
    /// Windows still answers for an exited process that somebody holds a handle to: <c>OpenProcess</c> on
    /// its pid succeeds and <c>IsProcessInJob</c> says that it is in the job, while neither the job's own
    /// list nor a toolhelp snapshot names it. A query that asks the job first reads it as a live member.
    /// The launcher's <c>job-launcher-ending-one</c> mode ends one member between the walk and its row and
    /// keeps the handle.
    /// </remarks>
    [Test]
    public async Task AWalkedMemberThatHadExitedByItsQueryIsExitedAndCountedNeitherWay()
    {
        var report = await RunAsync(
            "job-probe-ending-one",
            ProbePath,
            ["job-child", "{ready}", "3"],
            expectedMinimumProcesses: 4,
            mode: ["job-launcher-ending-one"]);

        var ended = report["endedMember"]!;
        var said = report.ToJsonString();

        var row = report["walk"]!.AsArray().Single(candidate =>
            (int)candidate!["pid"]! == (int)ended["pid"]! && (long)candidate["createdFileTime"]! == (long)ended["createdFileTime"]!)!;

        await Assert.That((string)row["verdict"]!).IsEqualTo(nameof(ProcessQueryVerdict.Verdict.Exited)).Because(said);
        await Assert.That((bool?)row["inOurJob"]).IsNull().Because(said);
        await Assert.That((bool?)row["inAnyJob"]).IsNull().Because(said);
    }

    [Test]
    public async Task TheBundledNodeAndItsDescendantsAreContained()
    {
        // A missing payload skips this test loudly, so that a run that never started the bundled node does not
        // pass for one that did.
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var node = RepositoryPayload.Layout.NodeExecutable;

        _ = await RunAsync("job-node-tree", node, ["-e", NodeTreeScript, "{ready}"], expectedMinimumProcesses: 3);
    }

    /// <summary>
    /// The PowerShell the gate drivers run under, the Microsoft Store's packaged one included, is in the
    /// job with everything it starts, and nothing it started survives the launcher.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The Store's PowerShell 7.7 is an app execution alias, for which Windows refuses the job list. So
    /// <c>JobLauncher</c> starts it suspended, with the desktop-app policy that keeps its descendants in
    /// its package's environment, assigns it and resumes it. Without the policy the process PowerShell
    /// starts is created outside the job and outlives it; internals/facts/windows-processes.md says how to
    /// check it again.
    /// </para>
    /// <para>
    /// PowerShell makes the ready file empty before it starts its child and fills it 3 seconds later, so
    /// every run meets a report that exists before it is written. It writes with <c>WriteAllText</c>, which
    /// works beside a reader that shares the file for writing. <c>Set-Content</c> is refused beside any
    /// reader, and the report would never be written.
    /// </para>
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    [Arguments("process-start")]
    [Arguments("start-process")]
    public async Task ThePowerShellOfTheGateDriversAndEverythingItStartsAreContained(string how)
    {
        ArgumentNullException.ThrowIfNull(how);

        var shell = Shells.PowerShell;

        await Assert.That(shell).IsNotNull().Because("no pwsh.exe is on the search path, and every PowerShell driver runs under it");

        var hold = (TestDefaults.ProcessHang * 2).TotalSeconds.ToString("F0", CultureInfo.InvariantCulture);
        var start = how is "process-start"
            ? $"$psi = [System.Diagnostics.ProcessStartInfo]::new({Shells.Quoted(ProbePath)}); $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true; $psi.ArgumentList.Add('registerai-holder'); $psi.ArgumentList.Add('{hold}'); $p = [System.Diagnostics.Process]::Start($psi)"
            : $"$p = Start-Process -FilePath {Shells.Quoted(ProbePath)} -ArgumentList 'registerai-holder','{hold}' -NoNewWindow -PassThru";
        var script = $"[System.IO.File]::WriteAllText('{{ready}}', ''); {start}; Start-Sleep -Seconds 3; [System.IO.File]::WriteAllText('{{ready}}', (@{{ pwshPid = $PID; childPid = $p.Id }} | ConvertTo-Json -Compress)); $p.WaitForExit()";

        var report = await RunAsync($"job-pwsh-o'{how}", shell!, ["-NoProfile", "-NonInteractive", "-Command", script], expectedMinimumProcesses: 3);
        var child = report["childReport"]!;

        await Assert.That((int)child["pwshPid"]!).IsEqualTo((int)report["rootChildPid"]!).Because(report.ToJsonString());
        await Assert.That(report["walk"]!.AsArray().Select(row => (int)row!["pid"]!)).Contains((int)child["childPid"]!)
            .Because($"the process PowerShell started is not in the walk of the job's tree, so it was outside the job. The launcher reported: {report.ToJsonString()}");
    }

    /// <summary>Only an app execution alias takes the packaged launch.</summary>
    /// <remarks>
    /// Windows puts the aliases of packaged apps under <c>%LOCALAPPDATA%\Microsoft\WindowsApps</c>. A
    /// junction is a reparse point too, so it shows that the reparse tag is read and not only the
    /// attribute.
    /// </remarks>
    [Test]
    public async Task OnlyAnAppExecutionAliasTakesThePackagedLaunch()
    {
        var shell = Shells.PowerShell;

        await Assert.That(shell).IsNotNull().Because("no pwsh.exe is on the search path, and every PowerShell driver runs under it");

        var aliases = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps") + Path.DirectorySeparatorChar;
        var isAlias = shell!.StartsWith(aliases, StringComparison.OrdinalIgnoreCase);

        await Assert.That(JobLauncher.IsAppExecutionAlias(shell)).IsEqualTo(isAlias).Because($"'{shell}' is {(isAlias ? string.Empty : "not ")}under '{aliases}'");
        await Assert.That(JobLauncher.IsAppExecutionAlias(ProbePath)).IsFalse();
        await Assert.That(JobLauncher.IsAppExecutionAlias(Path.Combine(Environment.SystemDirectory, "cmd.exe"))).IsFalse();

        using var scratch = await ScratchDirectory.CreateAsync("alias-check");

        var target = Directory.CreateDirectory(Path.Combine(scratch.Path, "target")).FullName;
        var link = Path.Combine(scratch.Path, "link");

        await PathAliases.JunctionAsync(link, target);

        await Assert.That(JobLauncher.IsAppExecutionAlias(link)).IsFalse().Because("a junction is a reparse point and not an app execution alias");
        await Assert.That(JobLauncher.IsAppExecutionAlias(target)).IsFalse();
        await Assert.That(JobLauncher.IsAppExecutionAlias(Path.Combine(scratch.Path, "absent.exe"))).IsFalse();
    }

    /// <summary>
    /// Runs one launcher end to end, holds its tree to the containment claims, and returns its report.
    /// </summary>
    /// <remarks>
    /// A literal <c>{ready}</c> in the arguments is replaced by the path of the ready file. Without a mode
    /// the launcher runs as <c>job-launcher</c>.
    /// </remarks>
    private static async Task<JsonObject> RunAsync(
        string label,
        string command,
        string[] arguments,
        int expectedMinimumProcesses,
        string[]? mode = null)
    {
        using var scratch = await ScratchDirectory.CreateAsync(label);

        var readyFile = Path.Combine(scratch.Path, "ready.json");
        var donePath = Path.Combine(scratch.Path, "done");
        var reportPath = Path.Combine(scratch.Path, "report.json");

        // The suite's own job, so an assertion that throws below leaves neither the launcher nor anything
        // under it running.
        using var scope = new JobObjectScope();

        var launcher = await scope.LaunchAsync(
            ProbePath,
            scratch.Path,
            [
                .. mode ?? ["job-launcher"],
                scratch.Path,
                readyFile,
                ReportPatience.TotalSeconds.ToString(CultureInfo.InvariantCulture),
                command,
                .. arguments.Select(argument => argument.Replace("'{ready}'", Shells.Quoted(readyFile), StringComparison.Ordinal).Replace("{ready}", readyFile, StringComparison.Ordinal)),
            ]);

        // Recorded now, while the process is certainly the one we started. The pid and the creation time
        // together are its identity from here on.
        var launcherCreated = ProcessIdentity.CreationTimeOf(launcher.Id);

        // The launcher has that patience for each of its waits, and there are up to three: for the ready file, for the tree,
        // and for the member that it ends. This wait is longer than all of them, so the launcher's own account of what it
        // waited for comes first.
        await LauncherWait.ForDoneAsync(donePath, (ReportPatience * 3) + TestDefaults.InProcessHang, scratch.Path, launcher.Id, launcherCreated);

        var report = (JsonObject)JsonNode.Parse(await File.ReadAllTextAsync(reportPath))!;
        var walk = report["walk"]!.AsArray();

        // A failure names the rows it is about and keeps the report, which the scratch directory would take
        // with it.
        var kept = ContainmentReport.KeptPathFor(label);

        try
        {
            // The flags, read back inside the launcher from the job that contained this tree.
            await Assert.That((uint)report["limitFlags"]!).IsEqualTo(0x00002000u);
            await Assert.That((uint)report["uiRestrictions"]!).IsEqualTo(0u);
            await Assert.That((bool)report["handleIsInheritable"]!).IsFalse();

            // A tree that never came up would satisfy "no escapees" vacuously.
            await Assert.That(walk.Count).IsGreaterThanOrEqualTo(expectedMinimumProcesses).Because(ContainmentReport.Kept(kept));
            await Assert.That((int)report["escapees"]!).IsEqualTo(0).Because(ContainmentReport.EscapeesIn(walk, kept));

            foreach (var row in walk)
            {
                var pid = (int)row!["pid"]!;
                var verdict = (string)row["verdict"]!;
                var said = row.ToJsonString() + Environment.NewLine + ContainmentReport.Kept(kept);

                await Assert.That(pid).IsNotEqualTo(0).Because(said);

                // Asserted for every row, whatever the query of that row managed: a process the walk reached was in
                // the job's own member list.
                await Assert.That((bool)row["inJobProcessIdList"]!).IsTrue().Because(said);

                if (verdict is nameof(ProcessQueryVerdict.Verdict.Exited))
                {
                    // It was gone before its row was queried, so it is neither a survivor nor an escapee. The note says so
                    // in the report.
                    await Assert.That((string)row["note"]!).Contains("between the walk and the query").Because(said);
                    continue;
                }

                // IsProcessInJob and the kernel's own member list, for the same pid. Either alone can be incomplete.
                await Assert.That(verdict).IsEqualTo(nameof(ProcessQueryVerdict.Verdict.Queried)).Because(said);
                await Assert.That((bool?)row["inOurJob"] is true).IsTrue().Because(said);
                await Assert.That((string)row["note"]!).IsEmpty().Because(said);
            }

            // The other direction: a job member the walk never reached means that the seeding failed.
            await Assert.That(report["jobMembersTheWalkMissed"]!.AsArray().Count).IsEqualTo(0).Because(ContainmentReport.Kept(kept));

            var recorded = walk
                .Select(row => ((int)row!["pid"]!, (long)row["createdFileTime"]!))
                .ToList();

            // TerminateProcess, not a graceful stop: the launcher runs no code after this, so only the kernel
            // closing its last job handle can clean up.
            ProcessIdentity.Terminate(launcher.Id, launcherCreated);

            // The launcher is in the same list, because TerminateProcess returns before the process has gone, and
            // a check on the next line races the kernel.
            recorded.Add((launcher.Id, launcherCreated));

            var survivors = await WaitForNoneAliveAsync(recorded, TeardownPatience);

            await Assert.That(string.Join(", ", survivors)).IsEmpty().Because(ContainmentReport.Kept(kept));

            return report;
        }
        catch
        {
            await ContainmentReport.KeepAsync(reportPath, kept);
            throw;
        }
    }

    /// <summary>A child inherits this launch's three pipe ends and nothing else in the process.</summary>
    /// <remarks>
    /// <para>
    /// A Windows pipe reaches its end when its last write handle closes. <c>bInheritHandles: true</c>
    /// duplicates every inheritable handle in the process, so a child can hold the write end of another
    /// launch's pipe, and the read of that sibling session never ends.
    /// </para>
    /// <para>
    /// The test makes such a pipe, launches a child through the product's launcher and drops its own copy
    /// of the write end. A child that inherited it keeps the read below from returning.
    /// </para>
    /// </remarks>
    [Test]
    public async Task AChildInheritsThisLaunchsPipesAndNoOtherInheritableHandle()
    {
        using var scope = new JobObjectScope();

        // Created before the launch, so that it is inheritable at the moment CreateProcessW runs, as the pipe
        // ends of a concurrent launch are.
        using var sibling = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);

        // cmd.exe with no arguments reads its stdin forever, and the scope holds
        // the write end, so it stays alive without a timer or a script.
        var child = await scope.LaunchAsync(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
            Path.GetTempPath());

        await Assert.That(ProcessIdentity.IsAlive(child.Id, ProcessIdentity.CreationTimeOf(child.Id))).IsTrue();

        // Every writer is gone now, unless the child has one.
        sibling.DisposeLocalCopyOfClientHandle();

        var read = await ReadOneByteOnAThreadOfItsOwnAsync(sibling).WaitAsync(TestDefaults.ProcessHang);

        await Assert.That(read).IsEqualTo(-1);
    }

    /// <summary>
    /// Reads one byte of an anonymous pipe on a thread of its own, or -1 at its end. An anonymous pipe has
    /// no overlapped read, so the read would block a worker of the pool.
    /// </summary>
    private static Task<int> ReadOneByteOnAThreadOfItsOwnAsync(Stream pipe)
    {
        var read = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() =>
        {
            try
            {
#pragma warning disable RS0030 // An anonymous pipe has no overlapped read, so a thread of its own reads it.
                _ = read.TrySetResult(pipe.ReadByte());
#pragma warning restore RS0030
            }
#pragma warning disable CA1031 // The thread's boundary: the failure goes to the caller, who awaits it.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                _ = read.TrySetException(failure);
            }
        })
        {
            IsBackground = true,
            Name = "BrowserAI suite anonymous pipe read",
        };

        thread.Start();

        return read.Task;
    }

    private static async Task<List<int>> WaitForNoneAliveAsync(List<(int ProcessId, long CreatedFileTime)> recorded, TimeSpan patience)
    {
        var survivors = new List<int>();

        _ = await WaitForAsync(
            () =>
            {
                survivors = [.. recorded.Where(entry => ProcessIdentity.IsAlive(entry.ProcessId, entry.CreatedFileTime)).Select(entry => entry.ProcessId)];
                return survivors.Count is 0;
            },
            patience);

        return survivors;
    }

}
