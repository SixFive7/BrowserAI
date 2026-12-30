// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Background;
using BrowserAI.Interop;
using BrowserAI.Page;
using BrowserAI.Protocol;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The background's reading of what BrowserAI's processes use, over real processes in a real job: a session's
/// job is read whole, and its browser told from its server by full image path.
/// </summary>
/// <remarks>
/// The stand-ins are copies of <c>cmd.exe</c>, started with <c>/d /q /k rem</c> so that they stay: one under a
/// scratch browsers root, which has to count as a browser, and the one in <c>System32</c>, which has to count
/// as the browser's server.
/// </remarks>
internal sealed class BackgroundPageUsageTests
{
    [Test]
    public async Task AReadingCountsASessionsWholeJobAndTellsItsBrowserFromItsServerByFullImagePath()
    {
        using var scratch = await ScratchDirectory.CreateAsync("usage-reader");

        var browsers = Path.Combine(scratch.Path, "browsers");
        var browserImage = Path.Combine(browsers, "chromium-0", "chrome-win64", "chrome.exe");
        var system = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");

        _ = Directory.CreateDirectory(Path.GetDirectoryName(browserImage)!);
        await TestFiles.CopyAsync(system, browserImage);

        var directory = Path.Combine(scratch.Path, "session");

        using var job = JobObject.CreateKillOnClose();
        using var server = await JobLauncher.Start(job, system, ["/d", "/q", "/k", "rem", "server"], scratch.Path, ChildEnvironment.Build());
        using var browser = await JobLauncher.Start(job, browserImage, ["/d", "/q", "/k", "rem", "browser"], scratch.Path, ChildEnvironment.Build());
        using var reader = new BackgroundPageUsage(() => [(directory, job)], () => [], browsers);

        var reading = await reader.ReadAsync();
        var session = reading.Sessions.Single();

        await Assert.That(reading.Unreadable).IsFalse();
        await Assert.That(session.Id).IsEqualTo(OpaqueId.Of(directory));
        await Assert.That(session.Job).IsSameReferenceAs(job);
        await Assert.That(session.BrowserBytes).IsGreaterThan(0).Because("the copy under the browsers root is the session's browser");
        await Assert.That(session.ServerBytes).IsGreaterThan(0).Because("the image from System32 is the browser's server");
        await Assert.That(session.SharedBytes).IsGreaterThan(0);
        await Assert.That(session.CpuTicks).IsGreaterThanOrEqualTo(0);

        // The background reads itself, which is this test host.
        await Assert.That(reading.Background.OwnBytes).IsGreaterThan(0);
        await Assert.That(reading.Background.CpuTicks).IsGreaterThan(0);
        await Assert.That(reading.Processors).IsEqualTo(Environment.ProcessorCount);

        // A second reading meets the same processes and keeps their kinds.
        var again = (await reader.ReadAsync()).Sessions.Single();

        await Assert.That(again.BrowserBytes).IsGreaterThan(0);
        await Assert.That(again.ServerBytes).IsGreaterThan(0);

        // The browser ended: its memory leaves the reading, and the job's CPU total keeps what it used.
        _ = browser.TryTerminate();
        await Assert.That(await browser.WaitForExitAsync(TestDefaults.ProcessHang)).IsTrue();

        var ended = (await reader.ReadAsync()).Sessions.Single();

        await Assert.That(ended.BrowserBytes).IsEqualTo(0);
        await Assert.That(ended.CpuTicks).IsGreaterThanOrEqualTo(session.CpuTicks);
    }

    /// <summary>
    /// Windows' refusal to say whether one process is in a session's job leaves that process out, and not
    /// the whole session.
    /// </summary>
    [Test]
    public async Task AMemberThatWindowsWillNotJudgeIsLeftOutAndTheReadingGoesOn()
    {
        using var job = JobObject.CreateKillOnClose();

        // A process of another job is told apart while Windows answers.
        await Assert.That(ProcessUsage.ReadMember(job, Environment.ProcessId, static (_, _) => false)).IsNull();

        // Windows answers nothing through a handle that may only be waited on.
        using var process = Kernel32.OpenProcess(Kernel32.Synchronize, bInheritHandle: false, (uint)Environment.ProcessId);

        await Assert.That(process.IsInvalid).IsFalse();
        await Assert.That(job.Holds(process)).IsFalse();
    }

    /// <summary>
    /// A session that closes between two of its members ends its own reading: the members read before that would be
    /// shown as all it uses. Whoever only asks whether a process is in the job hears no.
    /// </summary>
    [Test]
    public async Task AJobThatClosesDuringItsReadingIsNoSmallerSession()
    {
        var system = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");

        using var job = JobObject.CreateKillOnClose();
        using var elsewhere = JobObject.CreateKillOnClose();
        using var member = await JobLauncher.Start(elsewhere, system, ["/d", "/q", "/k", "rem", "member"], Path.GetTempPath(), ChildEnvironment.Build());

        // It runs on when the job that is asked about closes.
        job.Dispose();

        await Assert.That(() => ProcessUsage.ReadMember(job, member.Id, static (_, _) => false)).Throws<ObjectDisposedException>();
        await Assert.That(BrowserProcesses.RunsIn(job, member.Id, system)).IsFalse();
    }

    [Test]
    public async Task ARelayIsReadThroughTheProcessTheRosterHoldsAndLeftOutOnceItIsClosed()
    {
        using var held = BrowserProcesses.HoldConnected(Environment.ProcessId);

        await Assert.That(held).IsNotNull();

        using var reader = new BackgroundPageUsage(() => [], () => [held!], Path.GetTempPath());

        var reading = await reader.ReadAsync();
        var relay = reading.Relays.Single();

        await Assert.That(relay.ProcessId).IsEqualTo(Environment.ProcessId);
        await Assert.That(relay.CreatedFileTime).IsEqualTo(ProcessLiveness.CreationTimeOfThisProcess());
        await Assert.That(relay.Counters.OwnBytes).IsGreaterThan(0);

        held!.Dispose();

        await Assert.That((await reader.ReadAsync()).Relays.Count).IsEqualTo(0);
    }

    [Test]
    public async Task AReadingRunsOnTheReadersOwnThreadAndNeverOnAPoolWorker()
    {
        Thread? readOn = null;

        using var reader = new BackgroundPageUsage(
            () =>
            {
                readOn = Thread.CurrentThread;
                return [];
            },
            () => [],
            Path.GetTempPath());

        _ = await reader.ReadAsync();

        await Assert.That(readOn).IsNotNull();
        await Assert.That(readOn!.IsThreadPoolThread).IsFalse();
        await Assert.That(readOn.Name).IsEqualTo("BrowserAI usage");
    }
}
