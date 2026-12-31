// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Protocol;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// Three of the product's waits finish on a thread pool of one worker, because none of them holds a thread
/// while it waits.
/// </summary>
/// <remarks>
/// Each path runs in a child process whose pool has one worker (<c>StarvedPoolProbe</c>). A path that holds its
/// thread takes that worker, and what it waits for never runs. The path's own limit is
/// <see cref="TestDefaults.InProcessHang"/> and the test waits <see cref="TestDefaults.ProcessHang"/>, so only a
/// path that holds its thread runs into the second.
/// </remarks>
internal sealed class StarvedPoolTests
{
    /// <summary>The program that runs the paths and the stand-ins.</summary>
    private static readonly string ProbePath = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");

    /// <summary>
    /// The read of the answer ends through an I/O completion on the pool. A person's start and the uninstall hook
    /// both ask the background this way.
    /// </summary>
    [Test]
    public async Task ThePipeClientGetsItsAnswerOnAPoolOfOneWorker()
    {
        using var work = await ScratchDirectory.CreateAsync("starved-ask");
        using var scope = new JobObjectScope();

        var pipe = $@"\\.\pipe\BrowserAI-Tests-starved-{Guid.NewGuid():N}";
        var ready = Path.Combine(work.Path, "ready.txt");
        var standIn = await scope.LaunchAsync(ProbePath, work.Path, "answering-background", pipe, ready);

        await Assert.That(await AppearsAsync(ready)).IsTrue()
            .Because($"the answering stand-in never wrote '{ready}'. It said: {await scope.SaidByAsync(standIn.Id)}");

        await StarvedPathFinishesAsync(scope, work.Path, "ask", pipe);
    }

    /// <summary>A timer on the same pool lets go of the file, so the retry may not hold the worker.</summary>
    [Test]
    public async Task TheLockRetryWaitsOutAHeldFileOnAPoolOfOneWorker()
    {
        using var work = await ScratchDirectory.CreateAsync("starved-rename");
        using var scope = new JobObjectScope();

        await StarvedPathFinishesAsync(scope, work.Path, "rename-window", Path.Combine(work.Path, "held.lock"));
    }

    /// <summary>One child writes at once while the read of another child's output is still waiting.</summary>
    [Test]
    public async Task AChildsOutputIsReadOnAPoolOfOneWorker()
    {
        using var work = await ScratchDirectory.CreateAsync("starved-pipes");
        using var scope = new JobObjectScope();

        await StarvedPathFinishesAsync(scope, work.Path, "child-pipes", "-");
    }

    /// <summary>Runs one path in a child whose pool has one worker, and checks how it ended.</summary>
    private static async Task StarvedPathFinishesAsync(JobObjectScope scope, string workingDirectory, string scenario, string argument)
    {
        var environment = ChildEnvironment.Build([new("DOTNET_PROCESSOR_COUNT", "1")]);
        var bound = TestDefaults.InProcessHang.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture);
        var starved = await scope.LaunchWithAsync(ProbePath, workingDirectory, environment, "starved", scenario, argument, bound);

        var finished = await starved.WaitForExitAsync(TestDefaults.ProcessHang);
        var said = await scope.SaidByAsync(starved.Id);

        // Its last line is in the pipe once it has ended, and this process may need long to get to it. A path that failed is
        // judged by its exit code, whatever was read by then.
        _ = await WaitForAsync(async () => starved.TryReadExitCode() is not 0 || (said = await scope.SaidByAsync(starved.Id)).Contains("ok: ", StringComparison.Ordinal));

        await Assert.That(finished).IsTrue()
            .Because($"the '{scenario}' path had not finished {TestDefaults.ProcessHang.TotalMinutes:F0} minutes after it started on a pool of one worker, which is a path that holds its thread while it waits. It said: {said}");

        // The pool really had one worker, or finishing proves nothing.
        await Assert.That(said).Contains("workers=1 ").Because($"the child's pool was not capped at one worker. It said: {said}");

        await Assert.That(starved.TryReadExitCode()).IsEqualTo(0).Because(said);
        await Assert.That(said).Contains("ok: ");
    }

    /// <summary>Whether a file appears before the hang limit.</summary>
    private static async Task<bool> AppearsAsync(string path)
    {
        using var deadline = new CancellationTokenSource(TestDefaults.ProcessHang);

        while (!File.Exists(path))
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50), deadline.Token);
            }
            catch (OperationCanceledException)
            {
                return File.Exists(path);
            }
        }

        return true;
    }
}
