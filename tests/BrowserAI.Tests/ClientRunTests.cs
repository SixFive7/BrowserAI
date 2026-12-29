// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// What a test starts for a real client leaves no process behind, and what the client said can be read
/// afterwards.
/// </summary>
/// <remarks>
/// A client can leave a child behind that holds the test host's standard output, and then the whole run hangs.
/// The client here is the test probe: it starts a process that inherits its standard output and outlives it,
/// writes that process's pid and creation time, and exits.
/// </remarks>
internal sealed class ClientRunTests
{
    /// <summary>The test probe, which plays the client.</summary>
    private static readonly string ProbePath = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");

    [Test]
    public async Task AClientAnArmStartedLeavesNoProcessBehindOnceTheArmEnds()
    {
        using var work = await ScratchDirectory.CreateAsync("client-run");

        var document = Path.Combine(work.Path, "document.txt");
        var report = Path.Combine(work.Path, "holder.txt");
        var hold = (TestDefaults.ProcessHang * 2).TotalSeconds.ToString("F0", CultureInfo.InvariantCulture);

        await File.WriteAllTextAsync(document, "the client's output\n");

        using (var client = await ClientRun.StartAsync(ProbePath, work.Path, new Dictionary<string, string>(StringComparer.Ordinal), ["output-holder", document, hold, report]))
        {
            await Assert.That(await client.WaitForExitAsync(TestDefaults.ProcessHang)).IsTrue()
                .Because("the stand-in client writes one line, starts its child and exits at once");
        }

        // The run is disposed here, as every test's is on its way out.
        await Assert.That(File.Exists(report)).IsTrue()
            .Because("the stand-in client writes its child's identity before it exits, and without it this arm is about nothing");

        var parts = (await File.ReadAllTextAsync(report)).Trim().Split(' ');
        var pid = int.Parse(parts[0], CultureInfo.InvariantCulture);
        var created = long.Parse(parts[1], CultureInfo.InvariantCulture);

        try
        {
            var gone = await GoneWithinAsync(pid, created, TestDefaults.ProcessHang);

            await Assert.That(gone).IsTrue()
                .Because($"the child the client started, pid {pid}, was still running {TestDefaults.ProcessHang.TotalMinutes:F0} minutes after the arm that started the client had ended, holding every handle it inherited");
        }
        finally
        {
            // Ended by the identity the probe wrote and never by a bare pid, so that a failed run leaves nothing
            // for the next one.
            if (ProcessIdentity.IsAlive(pid, created))
            {
                ProcessIdentity.Terminate(pid, created);
            }
        }
    }

    /// <summary>
    /// The client runs in a folder below the test's own, as a real one does, and its files are looked for beside
    /// that folder. An empty stream has to read differently from a missing file.
    /// </summary>
    [Test]
    public async Task WhatAClientSaidIsReadFromTheFilesItsRunKept()
    {
        using var work = await ScratchDirectory.CreateAsync("client-run-said");

        var project = Directory.CreateDirectory(Path.Combine(work.Path, "proj")).FullName;
        var words = $"the stand-in client's own words, {Guid.NewGuid():N}";
        string said;

        using (var client = await ClientRun.StartAsync(ProbePath, project, new Dictionary<string, string>(StringComparer.Ordinal), ["say", words]))
        {
            await Assert.That(await client.WaitForExitAsync(TestDefaults.ProcessHang)).IsTrue()
                .Because("the stand-in client says one line and exits");

            // The copying of what the client wrote can still be busy for a moment after the client's exit.
            await Assert.That(await HoldsWithinAsync(client.StandardOutputFile, words, TestDefaults.ProcessHang)).IsTrue()
                .Because($"the run keeps the client's standard output in {client.StandardOutputFile}, and the line never arrived there");

            said = await client.SaidAsync();
        }

        await Assert.That(said).Contains(words).Because(said);
        await Assert.That(said).Contains("<empty>").Because($"standard error was opened and left empty, which is not a missing file: {said}");
        await Assert.That(said).DoesNotContain("<no file>").Because(said);
    }

    /// <summary>Whether a file holds a text within a bound, read without taking it from its writer.</summary>
    private static async Task<bool> HoldsWithinAsync(string file, string text, TimeSpan patience)
    {
        using var deadline = new CancellationTokenSource(patience);

        while (true)
        {
            if (File.Exists(file))
            {
                await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
                using var reader = new StreamReader(stream);

                if ((await reader.ReadToEndAsync()).Contains(text, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100), deadline.Token);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }
    }

    /// <summary>Whether a process has gone within a bound.</summary>
    private static async Task<bool> GoneWithinAsync(int pid, long created, TimeSpan patience)
    {
        using var deadline = new CancellationTokenSource(patience);

        while (ProcessIdentity.IsAlive(pid, created))
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100), deadline.Token);
            }
            catch (OperationCanceledException)
            {
                return !ProcessIdentity.IsAlive(pid, created);
            }
        }

        return true;
    }
}
