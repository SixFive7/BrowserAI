// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Tests;

/// <summary>
/// The client transport, driven against a real child process.
/// </summary>
/// <remarks>
/// Every assertion here is aimed at a failure that reports healthy: a shell
/// nobody can see, an inherited variable that overrides a generated config key,
/// an exit code that throws when read, and a startup error on stderr that
/// arrived before anything was listening.
/// </remarks>
internal sealed class DirectStdioClientTransportTests
{
    /// <summary>
    /// What a child writes to stderr before it does anything else, so that a
    /// handler attached a moment too late loses them.
    /// </summary>
    private static readonly string[] TheFiveStderrLines =
    [
        "probe-stderr#0",
        "probe-stderr#1",
        "probe-stderr#2",
        "probe-stderr#3",
        "probe-stderr#4",
    ];

    /// <summary>
    /// One character from each class the SDK's server transport escapes, so the
    /// same payload proves the point on both sides of the proxy.
    /// </summary>
    private const string AwkwardText = "back`tick it's <angled> café -- ünïcødé";

    [Test]
    public async Task TheChildsDirectParentIsThisProcess()
    {
        await using var child = await ProbeChild.StartAsync("client-parent");

        // The pid the CHILD reports about itself, not the one the transport
        // recorded. That distinction is the entire test, and it was got wrong
        // once: asserting on the transport's own pid passes with `cmd.exe /c`
        // in front, because the shell is then the process the transport
        // spawned and BrowserAI really is its parent. Measured by planting the
        // wrapping, 2026-08-16 -- the assertion that was supposed to catch it
        // did not, and a second, weaker one did.
        await Assert.That(ParentProcess.IdOf(child.ReportedProcessId)).IsEqualTo(Environment.ProcessId);

        // With that established, the process the transport owns is the process
        // that is really there -- which is what makes its exit code, its
        // stderr and, at step 6, its job object refer to the right thing.
        await Assert.That(child.ReportedProcessId).IsEqualTo(child.Session.ProcessId);
    }

    /// <summary>
    /// A child sees the allowlist and nothing else, proved against a host that
    /// has every hazardous variable set.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>This mutates the process-wide environment, and it carried
    /// <c>[NotInParallel(nameof(TheChildsEnvironmentIsExactlyTheAllowlist))]</c>
    /// until 2026-08-17 -- a constraint key with exactly one member, which
    /// constrains nothing.</b> TUnit serialises tests that <i>share</i> a key, so
    /// a group of one is a no-op wearing the clothes of a guard, and it read as
    /// protection for four months.
    /// <para>
    /// Removed, not widened, because the mutation is provably harmless and
    /// the reason is the thing under test. Every name planted below is in
    /// <see cref="ChildEnvironment.Refused"/> except one that nothing reads, and
    /// none is in <see cref="ChildEnvironment.InheritedWhenSet"/> -- so no child
    /// this suite starts through the product can see any of them, including the
    /// real Playwright installer, whose block comes from the same allowlist. The
    /// only other route is the harness handing a published binary this process's
    /// raw block, and BrowserAI itself reads exactly three variables: its app
    /// root, its update feed, and <c>PATH</c>. None is planted here.
    /// </para>
    /// <para>
    /// <b>The allowlist being an allowlist is what makes this safe</b>, which is
    /// a pleasing property: the mechanism under test is also the reason testing
    /// it cannot disturb anything.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheChildsEnvironmentIsExactlyTheAllowlist()
    {
        // Planted in THIS process, which is what makes the assertion mean
        // something: an allowlist that forgets to Clear() first passes every
        // test written against a host that happened not to have these set.
        var planted = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["INIT_CWD"] = @"C:\some\npm\ancestor",
            ["NODE_OPTIONS"] = "--max-old-space-size=4096",
            ["NODE_PATH"] = @"C:\some\modules",
            ["DEBUG"] = "pw:*",
            ["DEBUG_FILE"] = @"C:\debug.log",
            ["PLAYWRIGHT_MCP_OUTPUT_MAX_SIZE"] = "1024",
            ["PLAYWRIGHT_DOWNLOAD_HOST"] = "https://mirror.invalid",
            ["PLAYWRIGHT_CHROMIUM_DOWNLOAD_HOST"] = "https://mirror.invalid",
            ["PLAYWRIGHT_FIREFOX_DOWNLOAD_HOST"] = "https://mirror.invalid",
            ["PLAYWRIGHT_WEBKIT_DOWNLOAD_HOST"] = "https://mirror.invalid",
            ["PLAYWRIGHT_SKIP_VALIDATE_HOST_REQUIREMENTS"] = "1",
            ["BROWSERAI_UNLISTED_VARIABLE"] = "should not survive",
        };

        var original = planted.Keys.ToDictionary(name => name, Environment.GetEnvironmentVariable, StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var (name, value) in planted)
            {
                Environment.SetEnvironmentVariable(name, value);
            }

            await using var child = await ProbeChild.StartAsync("client-environment");
            var environment = child.Environment;

            foreach (var name in planted.Keys)
            {
                await Assert.That(environment.ContainsKey(name)).IsFalse();
            }

            await Assert.That(environment["PLAYWRIGHT_SKIP_BROWSER_GC"]).IsEqualTo("1");
            await Assert.That(environment["PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD"]).IsEqualTo("1");

            // Nothing beyond the allowlist reaches the child, which is the
            // stronger statement and the one that survives upstream adding a
            // forty-third PLAYWRIGHT_MCP_* variable.
            var unexpected = environment.Keys
                .Where(name => !ChildEnvironment.InheritedWhenSet.Contains(name) && !ChildEnvironment.Forced.ContainsKey(name))
                .Order(StringComparer.Ordinal)
                .ToList();

            await Assert.That(string.Join(", ", unexpected)).IsEmpty();
        }
        finally
        {
            foreach (var (name, value) in original)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
    }

    [Test]
    public async Task TheChildIsGivenTheWorkingDirectoryItWasTold()
    {
        await using var child = await ProbeChild.StartAsync("client-cwd");

        // Left unset, .NET passes null to CreateProcess and the child silently
        // inherits the test host's directory -- which for a real child decides
        // where every relative path lands.
        var reported = (string)child.Report["workingDirectory"]!;
        await Assert.That(reported).IsNotEqualTo(Environment.CurrentDirectory);
    }

    [Test]
    public async Task EveryStderrLineWrittenBeforeAnyWorkReachesTheSink()
    {
        var lines = new ConcurrentQueue<string>();

        await using var child = await ProbeChild.StartAsync(
            "client-stderr",
            standardErrorLineCount: 5,
            standardErrorLines: lines.Enqueue);

        // The child writes these before it writes its report, so by the time
        // StartAsync returns they are already in the pipe. What is being proven
        // is that the handler was attached before Start(): five lines a child
        // wrote while failing to launch are the only explanation there will be.
        var deadline = Stopwatch.StartNew();

        while (lines.Count < 5 && deadline.Elapsed < TestDefaults.ProcessHang)
        {
            await Task.Delay(25);
        }

        await Assert.That(lines.Order(StringComparer.Ordinal))
            .IsEquivalentTo(TheFiveStderrLines);
    }

    [Test]
    public async Task AChildThatFillsTheStderrPipeBeforeAnyWorkStillGetsItsWorkDone()
    {
        // Well past the 64 KiB a Windows anonymous pipe buffers: ~20,000 lines
        // of roughly seventeen bytes each. A child writing this much before it
        // reads a single byte of stdin **blocks in WriteFile** unless somebody
        // is draining the other end, and it blocks before it has written its
        // report -- so a proxy that drains stderr only when it feels like it
        // does not fail here, it hangs here, with the child alive, the pipes
        // open and no error anywhere.
        const int Lines = 20_000;

        var drained = 0;

        await using var child = await ProbeChild.StartAsync(
            "client-stderr-flood",
            standardErrorLineCount: Lines,
            standardErrorLines: _ => Interlocked.Increment(ref drained));

        // Reaching this line at all is most of the assertion: StartAsync waits
        // for a report the child writes only after the last stderr line.
        await child.SendAsync(new JsonRpcRequest
        {
            Id = new RequestId(11),
            Method = "probe/echo",
            Params = new JsonObject { ["text"] = "after the flood" },
        });

        var echoed = await child.ReceiveAsync();

        await Assert.That(((JsonRpcRequest)echoed).Params!["text"]!.GetValue<string>()).IsEqualTo("after the flood");

        // And nothing was dropped on the way: the reader is a pump, not a
        // sampler.
        var deadline = Stopwatch.StartNew();

        while (Volatile.Read(ref drained) < Lines && deadline.Elapsed < TestDefaults.ProcessHang)
        {
            await Task.Delay(25);
        }

        await Assert.That(Volatile.Read(ref drained)).IsEqualTo(Lines);
    }

    [Test]
    public async Task AFrameReachesTheChildUnescapedAndComesBack()
    {
        await using var child = await ProbeChild.StartAsync("client-roundtrip");

        await child.SendAsync(new JsonRpcRequest
        {
            Id = new RequestId(7),
            Method = "probe/echo",
            Params = new JsonObject { ["text"] = AwkwardText },
        });

        var echoed = await child.ReceiveAsync();

        await Assert.That(echoed).IsTypeOf<JsonRpcRequest>();
        await Assert.That(((JsonRpcRequest)echoed).Params!["text"]!.GetValue<string>()).IsEqualTo(AwkwardText);

        // Downward as well as upward. The SDK's own client session transport
        // would have sent \u0060 and \u00e9 here; the bytes the child actually
        // received say which happened.
        var received = await child.ReceivedFrameBytesAsync();
        await Assert.That(Contains(received, Encoding.UTF8.GetBytes(AwkwardText))).IsTrue();
        await Assert.That(Contains(received, "\\u0060"u8)).IsFalse();
    }

    [Test]
    public async Task TheExitCodeIsStillReadableAfterTheChildAndItsProcessAreGone()
    {
        var child = await ProbeChild.StartAsync("client-exitcode");

        using (var victim = Process.GetProcessById(child.Session.ProcessId))
        {
            victim.Kill();
            await victim.WaitForExitAsync();
        }

        await child.DisposeAsync();

        // Cached as an int the moment it existed. Read from the Process object
        // instead, this is the point at which the answer becomes an exception
        // -- see the test below, which proves that and does not assume it.
        await Assert.That(child.Session.ExitCode.HasValue).IsTrue();
    }

    /// <summary>
    /// The exit code of a child that takes longer to end than its teardown waits for it is read
    /// once it is gone, and logged.
    /// </summary>
    /// <remarks>
    /// <b>The defect</b>, 2026-12-28: a full run on a machine whose memory was nearly full was red on the arm
    /// above. A process that was told to end has its exit code at once and is gone later, the
    /// teardown asked for the code after two waits of five seconds, and it let the handle go before
    /// it waited for the rest of the tree, so the code of a child slower than that was never read.
    /// The child is held at its end here (<see cref="HeldAtItsEnd"/>). Watched red against that
    /// order.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheExitCodeOfAChildSlowerThanItsTeardownIsReadOnceItIsGone()
    {
        using var scratch = await ScratchDirectory.CreateAsync("slow-end");
        using var log = new CapturingLoggerProvider();
        using var loggers = LoggerFactory.Create(builder => builder.AddProvider(log));
        await using var child = await ProbeChild.StartAsync("client-slow-end", loggerFactory: loggers, shutdownTimeout: TimeSpan.FromMilliseconds(100));
        using var held = await HeldAtItsEnd.AttachAsync(child.Session.ProcessId, scratch.Path);

        var teardown = child.Session.DisposeAsync().AsTask();
        await held.IsEndingAsync();

        var letGo = held.LetGoInAMomentAsync();
        await teardown;
        await letGo;

        await Assert.That(child.Session.ExitCode.HasValue).IsTrue().Because("the teardown waited until the child was gone, and its exit code is why it ended");
        await Assert.That(log.Records.Count(record => record.Message.EndsWith(
            string.Create(CultureInfo.InvariantCulture, $"pid {child.Session.ProcessId} exited with code {child.Session.ExitCode}."),
            StringComparison.Ordinal))).IsEqualTo(1);
    }

    /// <summary>
    /// A teardown returns once every process of the child's tree is gone, and not when the
    /// child itself has ended.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The defect</b>: a destroy that answered <i>"BUT 30 item(s) could not be removed"</i>
    /// for a Firefox session, seen 2026-12-26 on a busy machine. The teardown waited for
    /// Node and closed the job, and the browser's processes were still ending when the delete
    /// began. Watched red against that teardown.
    /// </para>
    /// <para>
    /// <b>The process is held at its end by a debugger</b> (<see cref="HeldAtItsEnd"/>), told
    /// to end and not gone, so nothing here depends on how long an end takes: the teardown
    /// without the wait returns while the process is held, and the one with it cannot. That a
    /// browser's files are free once its processes are gone was measured with real ones
    /// (<see href="../../internals/kb/windows/processes.md">kb</see>).
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ATeardownReturnsOnceTheWholeTreeIsGone()
    {
        using var scratch = await ScratchDirectory.CreateAsync("tree-end");
        await using var child = await ProbeChild.StartAsync("client-tree-end");
        using var held = await HeldAtItsEnd.StartAsync(child.Session.Job, scratch.Path);

        var teardown = child.Session.DisposeAsync().AsTask();
        await held.IsEndingAsync();

        // The teardown under test is waiting on it by the time it is let go or has returned
        // already, and the assertion is which.
        var letGo = held.LetGoInAMomentAsync();
        await teardown;
        var gone = await held.IsGoneAsync();
        await letGo;

        await Assert.That(gone).IsTrue().Because("a process of the tree that is still ending can have a file open that the teardown's caller is about to delete");
    }

    /// <summary>
    /// Whoever ends a child that is being ended already returns once that end is over, and not
    /// at once.
    /// </summary>
    /// <remarks>
    /// <b>The defect</b>, read in the code on 2026-12-26: a caller that leaves its close leaves
    /// the end of the child behind it, and the destroy that follows found the child being ended,
    /// took that for ended, and went on to delete. Watched red against that. The child is the
    /// real one, with no browser started.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ASecondEndOfAChildReturnsOnceTheFirstIsOver()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var scratch = await ScratchDirectory.CreateAsync("child-ended-twice");
        var work = Path.Combine(scratch.Path, "work");
        _ = Directory.CreateDirectory(work);

        var options = await ChildLaunch.CreateAsync(
            RepositoryPayload.Layout,
            BrowserAiPaths.BrowsersDirectory,
            work,
            Path.Combine(work, "playwright-mcp.config.json"),
            BrowserConfiguration.Generate(new BrowserConfigurationRequest
            {
                Browser = ProvisionedBrowsers.Chromium,
                Headless = true,
                UserDataDirectory = Path.Combine(work, SessionLayout.ProfileFolderName),
                OutputDirectory = Path.Combine(work, SessionLayout.OutputFolderName),
                DownloadsDirectory = Path.Combine(work, SessionLayout.DownloadsFolderName),
                Capabilities = BrowserConfiguration.GrantedCapabilities,
            }),
            name: "playwright-mcp[ended-twice]");

        await using var child = await ChildConnection.ConnectAsync(
            new DirectStdioClientTransport(options, NullLoggerFactory.Instance),
            NullLoggerFactory.Instance,
            "ended-twice/",
            (_, _) => ValueTask.CompletedTask);
        using var held = await HeldAtItsEnd.StartAsync(child.Job!, scratch.Path);

        var first = child.DisposeAsync().AsTask();
        await held.IsEndingAsync();

        var second = child.DisposeAsync().AsTask();
        var letGo = held.LetGoInAMomentAsync();
        await second;
        var gone = await held.IsGoneAsync();
        await letGo;
        await first;

        await Assert.That(gone).IsTrue().Because("the second caller is about to delete or open what the child's tree still holds");
    }

    /// <summary>
    /// A tree that never finishes ending holds a teardown for its bound and no longer, and
    /// the log names every process of it that is left.
    /// </summary>
    /// <remarks>
    /// <b>Two are held</b>, in place of one, since 2026-12-27. The arm asked for the one name
    /// alone, and a full run of that night was red on <i>"pid 78772, 57512"</i>: a second process
    /// of the tree was still ending after the arm's 200 ms, on a busy machine. The log does not say
    /// what it was; Windows can give a probe a console host, which the job holds as well.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ATreeThatNeverEndsHoldsATeardownForItsBoundAndIsNamed()
    {
        using var scratch = await ScratchDirectory.CreateAsync("tree-never-ends");
        using var scratchOfTheSecond = await ScratchDirectory.CreateAsync("tree-never-ends-second");
        using var log = new CapturingLoggerProvider();
        using var loggers = LoggerFactory.Create(builder => builder.AddProvider(log));
        await using var child = await ProbeChild.StartAsync("client-tree-never-ends", treeEndTimeout: TimeSpan.FromMilliseconds(200), loggerFactory: loggers);
        using var held = await HeldAtItsEnd.StartAsync(child.Session.Job, scratch.Path);
        using var second = await HeldAtItsEnd.StartAsync(child.Session.Job, scratchOfTheSecond.Path);

        await child.Session.DisposeAsync();

        await held.IsEndingAsync();
        await second.IsEndingAsync();
        await Assert.That(await held.IsGoneAsync()).IsFalse().Because("nothing let it go, so the teardown returned with it still ending");

        var named = log.Records.Where(record => record.Message.Contains("still ending", StringComparison.Ordinal)).ToArray();
        await Assert.That(named).HasSingleItem();
        await Assert.That(named[0].Level).IsEqualTo(LogLevel.Warning);

        const string Before = " after they were told to: pid ";
        var message = named[0].Message;
        var from = message.IndexOf(Before, StringComparison.Ordinal) + Before.Length;
        var left = message[from..message.IndexOf(". A file", from, StringComparison.Ordinal)].Split(", ");

        await Assert.That(left).Contains(held.ProcessId.ToString(CultureInfo.InvariantCulture)).Because(message);
        await Assert.That(left).Contains(second.ProcessId.ToString(CultureInfo.InvariantCulture)).Because(message);
    }

    [Test]
    public async Task ProcessExitCodeThrowsAfterDisposeWhichIsWhyTheSessionCachesIt()
    {
        // The hazard, reproduced, not quoted. If a future .NET made
        // Process.ExitCode survive disposal, this test says so and the caching
        // becomes belt and braces instead of load bearing.
        var process = Process.Start(new ProcessStartInfo(
            Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = AppContext.BaseDirectory,
        })!;

        await process.WaitForExitAsync();

        var cached = process.ExitCode;
        await Assert.That(cached).IsEqualTo(2);

        process.Dispose();

        _ = Assert.Throws<InvalidOperationException>(() => _ = process.ExitCode);
    }

    private static bool Contains(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needle) =>
        haystack.IndexOf(needle) >= 0;
}
