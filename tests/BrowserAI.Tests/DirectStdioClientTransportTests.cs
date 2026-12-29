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
/// The transport to a session's browser server, driven against a real child process. It covers what can go wrong
/// without an error: a shell in between, a variable that leaks in, an exit code or a stderr line that is lost, and
/// a teardown that returns while the child's processes are still ending.
/// </summary>
internal sealed class DirectStdioClientTransportTests
{
    /// <summary>What the probe writes to stderr before it does anything else.</summary>
    private static readonly string[] TheFiveStderrLines =
    [
        "probe-stderr#0",
        "probe-stderr#1",
        "probe-stderr#2",
        "probe-stderr#3",
        "probe-stderr#4",
    ];

    /// <summary>One character from each class the MCP SDK's server transport escapes.</summary>
    private const string AwkwardText = "back`tick it's <angled> café -- ünïcødé";

    [Test]
    public async Task TheChildsDirectParentIsThisProcess()
    {
        await using var child = await ProbeChild.StartAsync("client-parent");

        // The pid the child reports about itself. The transport's own record would pass with `cmd.exe /c` in
        // front as well, because the shell is then what the transport started.
        await Assert.That(ParentProcess.IdOf(child.ReportedProcessId)).IsEqualTo(Environment.ProcessId);

        // So the process the transport holds is the child itself, and its exit code, stderr and job are the
        // child's.
        await Assert.That(child.ReportedProcessId).IsEqualTo(child.Session.ProcessId);
    }

    /// <summary>
    /// A child sees the allowlist and nothing else, also when its host has variables set that would change it. Setting
    /// them for the whole test process harms no other test: the allowlist keeps them from every child the product
    /// starts, and BrowserAI itself reads none of them.
    /// </summary>
    [Test]
    public async Task TheChildsEnvironmentIsExactlyTheAllowlist()
    {
        // Set in this process, because an allowlist that forgets to clear the block first passes on a host
        // that has none of them.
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

            // Nothing beyond the allowlist, which also covers a PLAYWRIGHT_MCP_ variable that a later Playwright
            // adds.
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

        // Without a working directory .NET passes null to CreateProcess, and the child silently starts in the
        // test host's directory, where its relative paths would land.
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

        // The child writes these before its report, so they are in the pipe when StartAsync returns. They
        // arrive only when the handler is attached before Start(). For a child that fails to start they are
        // the only explanation there is.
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
        // Well over the 64 KiB a Windows anonymous pipe buffers. A child that writes this much before it reads
        // stdin blocks in WriteFile unless somebody drains the other end, so a proxy that does not would hang
        // here without an error.
        const int Lines = 20_000;

        var drained = 0;

        await using var child = await ProbeChild.StartAsync(
            "client-stderr-flood",
            standardErrorLineCount: Lines,
            standardErrorLines: _ => Interlocked.Increment(ref drained));

        // StartAsync waits for a report that the child writes only after the last stderr line, so getting here
        // is most of the proof.
        await child.SendAsync(new JsonRpcRequest
        {
            Id = new RequestId(11),
            Method = "probe/echo",
            Params = new JsonObject { ["text"] = "after the flood" },
        });

        var echoed = await child.ReceiveAsync();

        await Assert.That(((JsonRpcRequest)echoed).Params!["text"]!.GetValue<string>()).IsEqualTo("after the flood");

        // And no line was dropped.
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

        // The bytes the child received, because an escaped character reads back as the same text.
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

        // Kept as a number the moment it existed. The Process object throws by now, which the last test of
        // this class shows.
        await Assert.That(child.Session.ExitCode.HasValue).IsTrue();
    }

    /// <summary>
    /// A process that was told to end has its exit code at once and is gone later. The handle that reads the code has to
    /// stay open until then. The child is held at its end here (<see cref="HeldAtItsEnd"/>).
    /// </summary>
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
    /// The child itself can be gone while processes it started, a browser's for instance, are still ending with files
    /// open, and a destroy would then fail to delete those. One process of the tree is held at its end by a debugger
    /// (<see cref="HeldAtItsEnd"/>), so nothing here depends on how long an end takes.
    /// </summary>
    [Test]
    public async Task ATeardownReturnsOnceTheWholeTreeIsGone()
    {
        using var scratch = await ScratchDirectory.CreateAsync("tree-end");
        await using var child = await ProbeChild.StartAsync("client-tree-end");
        using var held = await HeldAtItsEnd.StartAsync(child.Session.Job, scratch.Path);

        var teardown = child.Session.DisposeAsync().AsTask();
        await held.IsEndingAsync();

        // By the time it is let go, the teardown is waiting on it or has returned already, and the assertion
        // says which.
        var letGo = held.LetGoInAMomentAsync();
        await teardown;
        var gone = await held.IsGoneAsync();
        await letGo;

        await Assert.That(gone).IsTrue().Because("a process of the tree that is still ending can have a file open that the teardown's caller is about to delete");
    }

    /// <summary>
    /// A close that its caller did not wait for leaves the child ending, and the destroy that follows must not take that
    /// for ended. The child is a real browser server with no browser started.
    /// </summary>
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
    /// Two processes are held, so the log has to name more than one. It is not asked to name only these: another process
    /// of the tree can still be ending, a console host that Windows gave the probe for instance.
    /// </summary>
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
        // If a later .NET lets Process.ExitCode survive disposal, this fails, and the session no longer has to
        // keep the code itself.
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
