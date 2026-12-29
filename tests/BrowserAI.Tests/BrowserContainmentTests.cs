// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Runtime;
using BrowserAI.TestProbe;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The job object holds a real browser, Chromium and Firefox: every descendant is in the job, nothing is
/// alive after the launcher is killed from outside, and the profile folder deletes cleanly afterwards.
/// </summary>
/// <remarks>
/// <para>
/// On Windows every descendant started with <c>CreateProcess</c> inherits the job, and a process leaves it only
/// when the job allows that. The chain holds jobs that do allow it: libuv makes one with
/// <c>JOB_OBJECT_LIMIT_SILENT_BREAKAWAY_OK</c>, and Firefox's launcher adds a second, so a wrong flag on
/// BrowserAI's job would leak here first.
/// </para>
/// <para>
/// No process is matched by image name. Every pid is recorded when it starts and checked against its creation
/// time before anything acts on it, and a browser is recognised by the full path of its image.
/// </para>
/// </remarks>
internal sealed class BrowserContainmentTests
{
    private static readonly string ProbePath = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");

    /// <summary>
    /// How long the launcher gets to bring a browser up and report on it. A cold Chromium on a busy PC is slow, and
    /// a tight limit would read as a containment failure.
    /// </summary>
    private static readonly TimeSpan ReportPatience = TestDefaults.BrowserHang;

    /// <summary>
    /// How long every member of the tree gets to be gone. The kernel ends them, so this covers scheduling and not a
    /// shutdown sequence.
    /// </summary>
    private static readonly TimeSpan TeardownPatience = TestDefaults.ProcessHang;

    [Test]
    public async Task AChromiumTreeIsContainedAndItsProfileDeletesCleanly() =>
        await RunAsync("chromium", BrowserAiPaths.ExpectedChromiumExecutable);

    [Test]
    public async Task AFirefoxTreeIsContainedAndItsProfileDeletesCleanly() =>
        await RunAsync("firefox", BrowserAiPaths.FirefoxExecutable);

    /// <summary>
    /// The driver lets go of <c>cli-stderr.log</c> when the child whose stderr it writes there ends. No browser
    /// starts: the child is a few lines of JavaScript that answer two frames and leave.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The log is read with <c>File.ReadAllTextAsync</c>, which a file with a live writer refuses, so a read that
    /// succeeds shows that nothing holds the file. <see cref="LauncherWait.EvidenceAsync"/> shares everything and
    /// could not tell the two apart.
    /// </para>
    /// <para>
    /// A driver that had died would release the file as well, so the test asserts, after the wait, that it is alive.
    /// </para>
    /// </remarks>
    [Test]
    public async Task TheDriversStderrTeeIsClosedOnceTheChildItWasTeeingIsGone()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var scratch = await ScratchDirectory.CreateAsync("containment-driver-tee");

        var readyFile = Path.Combine(scratch.Path, "ready.json");
        var driver = Path.Combine(scratch.Path, "drive-a-browser.js");
        var child = Path.Combine(scratch.Path, "a-child-that-answers-and-leaves.js");
        var tee = Path.Combine(scratch.Path, "cli-stderr.log");

        await File.WriteAllTextAsync(driver, DriverScript);
        await File.WriteAllTextAsync(child, ChildThatAnswersAndLeaves);

        using var scope = new JobObjectScope();

        var launched = await scope.LaunchAsync(
            RepositoryPayload.Layout.NodeExecutable,
            scratch.Path,
            driver,
            readyFile,
            child,
            // The child ignores both, and they are passed because the driver's arguments are part of what is tested.
            Path.Combine(scratch.Path, "playwright-mcp.config.json"),
            BrowserAiPaths.BrowsersDirectory);

        var created = ProcessIdentity.CreationTimeOf(launched.Id);

        // The driver writes this once it has an answer, so reaching it shows that the child started and answered.
        await LauncherWait.ForDoneAsync(readyFile, TeardownPatience, scratch.Path, launched.Id, created);

        var waited = Stopwatch.StartNew();
        string? teed = null;

        while (waited.Elapsed < TeardownPatience)
        {
            try
            {
                teed = await File.ReadAllTextAsync(tee);
                break;
            }
            catch (IOException)
            {
                await Task.Delay(100);
            }
        }

        await Assert.That(ProcessIdentity.IsAlive(launched.Id, created))
            .IsTrue()
            .Because(
                "the driver is gone, so whether it closed the tee is not what this measured"
                + Environment.NewLine + await LauncherWait.EvidenceAsync(scratch.Path));

        await Assert.That(teed)
            .IsNotNull()
            .Because(
                $"the driver was still holding '{tee}' after {waited.Elapsed.TotalSeconds:F1} s, with the child it was teeing long gone"
                + Environment.NewLine + await LauncherWait.EvidenceAsync(scratch.Path));

        await Assert.That(teed).Contains(TeeSentinel).Because(teed);
    }

    private static async Task RunAsync(string browser, string expectedExecutable)
    {
        // A family that was never provisioned here makes the test SKIPPED and not passed, and a release run refuses
        // that.
        if (browser is "firefox")
        {
            await SuiteEnvironment.RequireProvisionedFirefoxAsync();
        }
        else
        {
            await SuiteEnvironment.RequireProvisionedChromiumAsync();
        }

        using var scratch = await ScratchDirectory.CreateAsync($"browser-containment-{browser}");

        var readyFile = Path.Combine(scratch.Path, "ready.json");
        var donePath = Path.Combine(scratch.Path, "done");
        var profile = Path.Combine(scratch.Path, "profile");
        var output = Path.Combine(scratch.Path, "output");
        var downloads = Path.Combine(scratch.Path, "downloads");
        var driver = Path.Combine(scratch.Path, "drive-a-browser.js");
        var configFile = Path.Combine(scratch.Path, "playwright-mcp.config.json");

        _ = Directory.CreateDirectory(profile);
        _ = Directory.CreateDirectory(output);
        _ = Directory.CreateDirectory(downloads);

        await File.WriteAllTextAsync(driver, DriverScript);
        await File.WriteAllBytesAsync(configFile, Config(browser, profile, output, downloads));

        // The suite's own job, so that an assertion that throws below leaves no browser running.
        using var scope = new JobObjectScope();

        var launcher = await scope.LaunchAsync(
            ProbePath,
            scratch.Path,
            [
                "job-launcher",
                scratch.Path,
                readyFile,
                // The launcher waits as long as this test does, so that there is one limit and not a hidden tighter one.
                ReportPatience.TotalSeconds.ToString(CultureInfo.InvariantCulture),
                RepositoryPayload.Layout.NodeExecutable,
                driver,
                readyFile,
                RepositoryPayload.Layout.PlaywrightMcpCli,
                configFile,
                BrowserAiPaths.BrowsersDirectory,
            ]);

        // Read while the process is certainly the one that was started: the pid and this time identify it from
        // here on.
        var launcherCreated = ProcessIdentity.CreationTimeOf(launcher.Id);

        await LauncherWait.ForDoneAsync(donePath, ReportPatience, scratch.Path, launcher.Id, launcherCreated);

        var reportPath = Path.Combine(scratch.Path, "report.json");
        var report = (JsonObject)JsonNode.Parse(await File.ReadAllTextAsync(reportPath))!;
        var walk = report["walk"]!.AsArray();

        // The report is copied out of the scratch folder before a failure removes it, because it names the
        // processes and a count does not.
        var kept = ContainmentReport.KeptPathFor($"browser-containment-{browser}");

        try
        {
            await AssertTheReportAndTheTeardownAsync(browser, scratch.Path, report, walk, kept, launcher.Id, launcherCreated, profile);
        }
        catch
        {
            await ContainmentReport.KeepAsync(reportPath, kept);
            throw;
        }
    }

    /// <summary>
    /// Everything after the launcher's report: the report, the browser under BrowserAI's own root, its restart
    /// registration, the kill from outside and the delete of the profile. A failure names
    /// <paramref name="kept"/>, where the report is copied.
    /// </summary>
    private static async Task AssertTheReportAndTheTeardownAsync(
        string browser,
        string scratchPath,
        JsonObject report,
        JsonArray walk,
        string kept,
        int launcherId,
        long launcherCreated,
        string profile)
    {
        // Read back inside the launcher from the job that held this browser.
        await Assert.That((uint)report["limitFlags"]!).IsEqualTo(0x00002000u);
        await Assert.That((uint)report["uiRestrictions"]!).IsEqualTo(0u);
        await Assert.That((bool)report["handleIsInheritable"]!).IsFalse();

        // A tree that never came up would have no escapees either. A real browser is node, the browser and its
        // helpers, which is more than the two processes of a failed launch.
        await Assert.That(walk.Count).IsGreaterThanOrEqualTo(4).Because(ContainmentReport.Kept(kept));
        await Assert.That((int)report["escapees"]!).IsEqualTo(0).Because(ContainmentReport.EscapeesIn(walk, kept));

        // Every assertion carries its row, or a red would not say which process it was.
        foreach (var row in walk)
        {
            var said = row!.ToJsonString() + Environment.NewLine + ContainmentReport.Kept(kept);
            var verdict = (string)row["verdict"]!;

            // A row that had gone by its query counts neither way. Chromium ends helpers while the walk runs, and one
            // that was born after the first job list and gone before the second is in neither, because the job's list
            // leaves out an exited member even while a handle holds it (internals/kb/windows/job-objects.md). The
            // teardown below still asks that it is not alive. JobContainmentTests has a static tree and is stricter.
            if (verdict is nameof(ProcessQueryVerdict.Verdict.Exited))
            {
                await Assert.That((string)row["note"]!).Contains("between the walk and the query").Because(said);
                continue;
            }

            await Assert.That(verdict).IsEqualTo(nameof(ProcessQueryVerdict.Verdict.Queried)).Because(said);
            await Assert.That((bool?)row["inOurJob"] is true).IsTrue().Because(said);
            await Assert.That((bool)row["inJobProcessIdList"]!).IsTrue().Because(said);
            await Assert.That((string)row["note"]!).IsEmpty().Because(said);
        }

        // The other direction: a job member the walk never reached would mean that the walk started wrong.
        await Assert.That(report["jobMembersTheWalkMissed"]!.AsArray().Count).IsEqualTo(0).Because(ContainmentReport.Kept(kept));

        // And the tree is a browser out of BrowserAI's own root: the driver loaded a page, and at least one process
        // of this walk runs an image under the browsers root.
        var child = report["childReport"]!;

        // The driver's answer holds Playwright's account of a launch that did not happen, and the scratch folder
        // is deleted after the test, so both are in the failure.
        await Assert.That((bool?)child["navigated"])
            .IsTrue()
            .Because(
                $"the driver did not navigate. Its answer was: {(string?)child["answer"] ?? "<none>"}"
                + Environment.NewLine + await LauncherWait.EvidenceAsync(scratchPath));

        // By pid and creation time: the launcher lets its handles go once the report is written, so a pid of the
        // walk can belong to another test's browser by now, out of the same root.
        var walked = walk.Select(row => ((int)row!["pid"]!, (long)row["createdFileTime"]!)).ToHashSet();

        // By the full image path. An image name would find the user's own Chrome as well.
        var fromOurRoot = BrowserProcesses.RunningFrom(BrowserAiPaths.BrowsersDirectory)
            .Where(process => walked.Contains((process.ProcessId, process.CreatedFileTime)))
            .ToList();

        await Assert.That(fromOurRoot.Count).IsGreaterThan(0);
        await Assert.That(fromOurRoot.All(process => process.ImagePath.StartsWith(BrowserAiPaths.BrowsersDirectory, StringComparison.OrdinalIgnoreCase))).IsTrue();

        // Windows restarts a registered process after a reboot or an update, with no session and no lock, so the
        // registration is asked of the live processes (internals/kb/chromium/resurrection.md).
        var registered = fromOurRoot
            .Select(process => (process.ProcessId, process.ImagePath, Result: RestartRegistration.Of(process.ProcessId)))

            // A process of the walk that has exited since is no answer either way.
            .Where(entry => entry.Result is not (RestartRegistration.NotRegistered or RestartRegistration.Gone))
            .ToList();

        if (browser is "chromium")
        {
            // Playwright's command line is longer than the 1023 characters that RegisterApplicationRestart takes, so
            // Chromium's registration fails. A Playwright with a shorter command line would change that, and nothing
            // else would show it.
            var offenders = registered.Select(entry => $"pid {entry.ProcessId} answered 0x{entry.Result:X8} rather than ERROR_NOT_FOUND: {entry.ImagePath}");

            await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();
        }
        else
        {
            // Firefox does register itself, which is `toolkit.winRegisterApplicationRestart`. BrowserAI switches that
            // off in the profile of its own sessions (FirefoxProfile, held by FirefoxTests), and this test starts
            // Firefox without it, so that a Mozilla that no longer registers shows here.
            await Assert.That(registered.Count).IsEqualTo(1);
        }

        var recorded = walk
            .Select(row => ((int)row!["pid"]!, (long)row["createdFileTime"]!))
            .ToList();

        // TerminateProcess: the launcher runs no code after this, so only the kernel, which closes its last job
        // handle, can clean up.
        ProcessIdentity.Terminate(launcherId, launcherCreated);
        recorded.Add((launcherId, launcherCreated));

        var survivors = await WaitForNoneAliveAsync(recorded, TeardownPatience);

        await Assert.That(string.Join(", ", survivors)).IsEmpty();

        // A process that is gone from the table and still holds a mapped file leaves a folder that Windows will not
        // remove, which a count of survivors does not see.
        var failures = await ScratchDirectory.RemoveTreeWhenReleasedAsync(profile, TeardownPatience);

        await Assert.That(string.Join(Environment.NewLine, failures)).IsEmpty();
        await Assert.That(Directory.Exists(profile)).IsFalse();

        // The run's own numbers, for a person who checks internals/kb/windows/job-objects.md again. The assertions
        // above are the gate.
        await RecordAsync(
            browser,
            walk.Count,
            (int)report["escapees"]!,
            survivors.Count,
            fromOurRoot.Count,
            registered.Count,
            (double)report["readyMilliseconds"]!,
            (double)report["readyPatienceMilliseconds"]!,
            (int)report["membersHeld"]!,
            report["joinsNotHeld"]!.AsArray().Count,
            walk.Count(row => (string?)row!["verdict"] is nameof(ProcessQueryVerdict.Verdict.Exited)));
    }

    /// <summary>
    /// Writes the run's numbers to <c>.work</c>, on every run that passes: a limit can only be judged against all
    /// the times it was met, and not against the failures alone. Nothing asserts them.
    /// </summary>
    private static async Task RecordAsync(
        string browser,
        int processes,
        int escapees,
        int survivors,
        int fromOurRoot,
        int restartRegistered,
        double readyMilliseconds,
        double readyPatienceMilliseconds,
        int membersHeld,
        int joinsNotHeld,
        int rowsExited)
    {
        var summary = new JsonObject
        {
            ["browser"] = browser,
            ["processesInTheJob"] = processes,
            ["escapees"] = escapees,
            ["survivorsAfterAnExternalKill"] = survivors,
            ["processesRunningFromOurBrowsersRoot"] = fromOurRoot,
            ["processesRegisteredForRestart"] = restartRegistered,
            ["profileDeletedCleanly"] = true,
            ["readyMilliseconds"] = readyMilliseconds,
            ["readyPatienceMilliseconds"] = readyPatienceMilliseconds,
            ["membersHeldWhenTheWalkBegan"] = membersHeld,
            ["joinMessagesThatHeldNothing"] = joinsNotHeld,
            ["rowsGoneByTheirQuery"] = rowsExited,
            ["utc"] = DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        };

        var path = Path.Combine(RepositoryLayout.Root.FullName, ".work", $"containment-{browser}.json");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, summary.ToJsonString());
    }

    /// <summary>
    /// The script that drives a browser, run by the bundled <c>node</c> inside the launcher's job.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It speaks MCP by hand over a pipe and imports nothing, so the tree is the product's own with one node in
    /// front: launcher, driver, <c>cli.js</c>, browser, helpers.
    /// </para>
    /// <para>
    /// It writes the child's <c>stderr</c> to <c>cli-stderr.log</c> in the scratch folder, where
    /// <see cref="LauncherWait.EvidenceAsync"/> finds it for a failure's message: it is Playwright's only account of
    /// a launch that did not happen. A pipe that nobody reads also fills, and a child that writes into a full pipe
    /// hangs.
    /// </para>
    /// <para>
    /// It closes that file when the child ends. When the launcher is killed no code of the driver runs, so then the
    /// file is still open, and the reader has to share it.
    /// </para>
    /// </remarks>
    private const string DriverScript = """
        const cp = require('child_process');
        const fs = require('fs');
        const path = require('path');

        const [readyFile, cli, configFile, browsersRoot] = process.argv.slice(2);

        // Beside the ready file, which is the scratch directory the host's
        // failure dump walks -- so this needs no wiring on the C# side at all.
        // `dirname(readyFile)` rather than `process.cwd()`: the working
        // directory is the launcher's choice and this is the host's.
        const stderrLog = fs.openSync(path.join(path.dirname(readyFile), 'cli-stderr.log'), 'a');

        // Closing is NOT about flushing -- writeSync below already put every
        // chunk in the OS, which is what makes them another process's to read.
        // What it buys is the handle going away, so the directory entry carries
        // the true size and nothing is holding a file in a tree somebody is
        // about to delete.
        //
        // ⚠️ It cannot cover the path this test is actually about, and that is
        // stated here because it is where the decision was made. The launcher
        // kills this process with TerminateProcess from outside -- that is the
        // event the whole test is about -- and no 'exit' handler, no finally and
        // no signal handler runs then; a browser that stalls and never comes up
        // reaches none of these events either. So on the failure worth
        // diagnosing this file IS still open when the host reads it, which is
        // why LauncherWait.Evidence has to be able to open a file somebody is
        // holding, and why THAT half is the load-bearing one and this is the
        // tidy-up.
        let teeOpen = true;
        function closeTee() {
          if (!teeOpen) return;
          teeOpen = false;
          try { fs.closeSync(stderrLog); } catch { /* a close that fails must no more fail the run than a write that does */ }
        }

        const child = cp.spawn(process.execPath, [cli, '--config', configFile, '--sandbox'], {
          stdio: ['pipe', 'pipe', 'pipe'],
          env: { ...process.env, PLAYWRIGHT_BROWSERS_PATH: browsersRoot, PLAYWRIGHT_SKIP_BROWSER_GC: '1' },
        });

        // writeSync per chunk, deliberately, and not a WriteStream. This process
        // is killed by TerminateProcess from outside -- that is the event the
        // whole test is about -- and a stream's buffered tail dies with it,
        // which would lose exactly the last thing upstream said before it
        // stopped saying anything. A synchronous write is in the OS by the time
        // it returns.
        child.stderr.on('data', (chunk) => {
          // The flag is not belt and braces: a closed fd number is handed
          // straight to the next open, so a late chunk would be written into
          // whatever file inherited it.
          if (!teeOpen) return;
          try { fs.writeSync(stderrLog, chunk); } catch { /* the dump is diagnostics; losing it must never fail the run */ }
        });

        // ⚠️ 'close' and not 'exit'. 'exit' fires while stderr may still have
        // buffered chunks to deliver; 'close' fires once the child is gone AND
        // its stdio streams are done. Closing on 'exit' would drop the last
        // thing upstream said into an EBADF in the catch above -- the one line
        // worth having, lost by the tidy-up meant to preserve it.
        child.on('close', closeTee);

        // Re-thrown rather than swallowed. With no listener at all this event
        // crashes the driver, which is the honest fast failure: the launcher
        // sees the driver gone and says so. A listener that merely returned
        // would trade a loud death for a quiet hang, so this one adds the close
        // and leaves the death exactly where it was.
        child.on('error', (failure) => { closeTee(); throw failure; });

        let buffer = '';
        const pending = new Map();
        child.stdout.on('data', (chunk) => {
          buffer += chunk.toString('utf8');
          let index;
          while ((index = buffer.indexOf('\n')) >= 0) {
            const line = buffer.slice(0, index).trim();
            buffer = buffer.slice(index + 1);
            if (!line) continue;
            try {
              const message = JSON.parse(line);
              if (message.id && pending.has(message.id)) {
                pending.get(message.id)(message);
                pending.delete(message.id);
              }
            } catch { /* not a frame we asked for */ }
          }
        });

        let nextId = 1;
        function send(method, params) {
          const id = nextId++;
          return new Promise((resolve) => {
            pending.set(id, resolve);
            child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
          });
        }

        (async () => {
          await send('initialize', {
            protocolVersion: '2025-11-25',
            capabilities: {},
            clientInfo: { name: 'containment-driver', version: '1' },
          });
          child.stdin.write(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/initialized' }) + '\n');

          const answer = await send('tools/call', {
            name: 'browser_navigate',
            arguments: { url: 'data:text/html,<h1>ok</h1>' },
          });

          const text = JSON.stringify(answer);
          const navigated = !!answer.result && answer.result.isError !== true && text.includes('data:text/html');

          // The driver reports what it did and nothing about the process table.
          // Whether a browser out of BrowserAI's own root is in this job is the
          // HOST's question, answered with the product's own image-path
          // enumeration -- which is also the only version of that question this
          // repository permits.
          fs.writeFileSync(readyFile, JSON.stringify({ navigated, answer: text.slice(0, 400), childPid: child.pid }));
          setInterval(() => {}, 1e9);
        })();
        """;

    /// <summary>
    /// What the stand-in child writes to <c>stderr</c>, and what
    /// <see cref="TheDriversStderrTeeIsClosedOnceTheChildItWasTeeingIsGone"/> looks for.
    /// </summary>
    private const string TeeSentinel = "a child that answers and leaves: the account a stall would have taken with it";

    /// <summary>
    /// A stand-in for <c>cli.js</c> that says one thing on <c>stderr</c>, answers the frames the driver sends, and
    /// leaves. For a double of the MCP server see <see cref="FakePlaywrightChild"/>.
    /// </summary>
    /// <remarks>
    /// <c>process.stderr.write</c> is asynchronous on a pipe and <c>process.exit</c> does not wait for it, so the
    /// text goes out through <c>fs.writeSync</c>. The exit is in the write's callback, so that leaving cannot cut the
    /// answer the driver waits for.
    /// </remarks>
    private const string ChildThatAnswersAndLeaves = $$"""
        const fs = require('fs');

        fs.writeSync(2, '{{TeeSentinel}}\n');

        let buffer = '';
        process.stdin.on('data', (chunk) => {
          buffer += chunk.toString('utf8');
          let index;
          while ((index = buffer.indexOf('\n')) >= 0) {
            const line = buffer.slice(0, index).trim();
            buffer = buffer.slice(index + 1);
            if (!line) continue;
            let message;
            try { message = JSON.parse(line); } catch { continue; }
            if (!message.id) continue;
            const last = message.method === 'tools/call';
            const reply = JSON.stringify({ jsonrpc: '2.0', id: message.id, result: { ok: true } }) + '\n';
            process.stdout.write(reply, () => { if (last) process.exit(0); });
          }
        });
        """;

    /// <summary>
    /// The config of the driven child: for Chromium the product's own, so that the browser is the one BrowserAI
    /// starts, and for Firefox the least that selects it.
    /// </summary>
    private static byte[] Config(string browser, string profile, string output, string downloads)
    {
        if (browser is "chromium")
        {
            return BrowserConfiguration.Generate(new BrowserConfigurationRequest
            {
                Headless = true,
                UserDataDirectory = profile,
                OutputDirectory = output,
                DownloadsDirectory = downloads,
                Capabilities = BrowserConfiguration.GrantedCapabilities,
            }).Json;
        }

        return System.Text.Encoding.UTF8.GetBytes($$"""
                {
                  "browser": {
                    "browserName": "firefox",
                    "userDataDir": {{JsonValue.Create(profile)!.ToJsonString()}},
                    "launchOptions": {
                      "headless": true,
                      "downloadsPath": {{JsonValue.Create(downloads)!.ToJsonString()}}
                    }
                  },
                  "capabilities": ["config", "vision", "devtools"],
                  "outputDir": {{JsonValue.Create(output)!.ToJsonString()}},
                  "saveSession": false,
                  "console": { "level": "info" }
                }
                """);
    }

    private static async Task<List<int>> WaitForNoneAliveAsync(List<(int ProcessId, long CreatedFileTime)> recorded, TimeSpan patience)
    {
        var deadline = Stopwatch.StartNew();

        while (true)
        {
            var survivors = recorded
                .Where(entry => ProcessIdentity.IsAlive(entry.ProcessId, entry.CreatedFileTime))
                .Select(entry => entry.ProcessId)
                .ToList();

            if (survivors.Count is 0 || deadline.Elapsed > patience)
            {
                return survivors;
            }

            await Task.Delay(100);
        }
    }

}
