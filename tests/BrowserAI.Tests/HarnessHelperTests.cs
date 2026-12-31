// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The small helpers that many tests go through. A fault in one of them shows as a red test of something else, or not at
/// all.
/// </summary>
internal sealed class HarnessHelperTests
{
    /// <summary>Playwright writes a link with the path as it is, so a folder with parentheses in its name is in it whole.</summary>
    [Test]
    [Arguments("page (2).png")]
    [Arguments("page.png")]
    public async Task ThePathOfAnArtifactIsReadWithTheParenthesesInItsFolder(string name)
    {
        const string Root = @"C:\checkout (copy)\output";

        var file = Path.Combine(Root, name);
        var link = "[Screenshot of viewport]" + $"({file})";
        var answer = Answer($"### Result\n- {link}\n### Page\n- Page URL: about:blank (idle)");

        await Assert.That(SliceRun.ArtifactPathIn(answer, Root)).IsEqualTo(file);
    }

    /// <summary>
    /// The wait for a report ends with the probe that has to write it, and the failure has the probe's own words. A report
    /// that is there counts, also from a probe that has ended.
    /// </summary>
    [Test]
    public async Task AProbeThatEndedWithoutItsReportIsNotWaitedFor()
    {
        using var scratch = await ScratchDirectory.CreateAsync("probe-report");

        var path = Path.Combine(scratch.Path, "report.json");

        static Task<string?> endedAsync() => Task.FromResult<string?>("It ended with exit code 3 and said: the disk was full");

        var failure = await Assert.That(async () => { _ = await ProbeReport.ReadAsync(path, TestDefaults.ProcessHang, endedAsync); }).Throws<InvalidOperationException>();

        await Assert.That(failure!.Message).Contains(path).And.Contains("exit code 3").And.Contains("the disk was full");

        await File.WriteAllTextAsync(path, """{"written":true}""");

        await Assert.That((bool?)(await ProbeReport.ReadAsync(path, TestDefaults.ProcessHang, endedAsync))["written"]).IsTrue();
    }

    /// <summary>
    /// A question of one test host leaves the folder of another one alone while that host lives, or while its record cannot
    /// be read, and removes it once the host is gone.
    /// </summary>
    [Test]
    public async Task AQuestionTakesOnlyTheFoldersOfAHostThatIsGone()
    {
        var first = await ScratchRoot.CreateForAQuestionAsync("helper-first");
        var gone = Path.Combine(ScratchRoot.QuestionScratch, $"helper-gone-{Guid.NewGuid():N}");
        var left = Path.Combine(gone, "left.txt");
        var made = new List<string> { first };

        // What a question could not take is no leak of an earlier run, and a test may be going through the list of those.
        _ = await ScratchRoot.PathAsync();

        FileStream? open = null;

        try
        {
            // The folder before its record: another host of the suite takes a record that has no folder.
            _ = Directory.CreateDirectory(gone);

            // Nobody else can read the record while it is open here, as while its owner writes it.
            await using (var record = new FileStream(gone + ScratchRoot.OwnerSuffix, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 4096, FileOptions.Asynchronous))
            {
                // This process id with another start time, as a process has that is gone.
                await record.WriteAsync(Encoding.UTF8.GetBytes(ScratchRoot.OwnerRecord(new InstallerLockHolder(Environment.ProcessId, 1))));
                await record.FlushAsync();

                await File.WriteAllTextAsync(left, "left behind");

                made.Add(await ScratchRoot.CreateForAQuestionAsync("helper-while-held"));

                await Assert.That(File.Exists(left)).IsTrue();

                // Opened before the record can be read, because any other process of the suite can ask right after that.
                open = new FileStream(left, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.Asynchronous);
            }

            await using (open)
            {
                made.Add(await ScratchRoot.CreateForAQuestionAsync("helper-while-open"));

                await Assert.That(File.Exists(left)).IsTrue();
                await Assert.That(ScratchRoot.LastPassSurvivors.Where(survivor => survivor.Contains(gone, StringComparison.OrdinalIgnoreCase))).IsEmpty();
            }

            // A virus scanner can have the record or the file open at one question, and the next one takes the folder.
            await WaitUntilAsync(
                async () =>
                {
                    made.Add(await ScratchRoot.CreateForAQuestionAsync("helper-next"));

                    return !Directory.Exists(gone) && !File.Exists(gone + ScratchRoot.OwnerSuffix);
                },
                "no question took the folder of a host that is gone");

            await Assert.That(made.Where(static folder => !Directory.Exists(folder))).IsEmpty();

            await TestFiles.WaitUntilOthersLetGoAsync(first + ScratchRoot.OwnerSuffix);
            await Assert.That(ScratchRoot.RemoveOwned(first)).IsEmpty();
            await Assert.That(File.Exists(first + ScratchRoot.OwnerSuffix)).IsFalse();
        }
        finally
        {
            foreach (var folder in made.Append(gone).Where(Directory.Exists))
            {
                _ = ScratchRoot.RemoveOwned(folder);
            }
        }
    }

    /// <summary>An answer that cannot be given ends that answer only, and the server goes on with the next request.</summary>
    [Test]
    public async Task AServerWhoseAnswerIsRefusedByWindowsAnswersTheNextRequest()
    {
        var asked = 0;

        await using var server = LocalServer.Start(async (_, stream, stopping) =>
        {
            if (Interlocked.Increment(ref asked) is 1)
            {
                throw new UnauthorizedAccessException("the suite's own refusal");
            }

            await stream.WriteAsync("there"u8.ToArray(), stopping);
        });

        await Assert.That(await askAsync()).IsEmpty();
        await Assert.That(await askAsync()).IsEqualTo("there");

        // Not an HttpClient, which asks again by itself when it gets no answer.
        async Task<string> askAsync()
        {
            using var client = new TcpClient();

            await client.ConnectAsync(IPAddress.Loopback, server.Address.Port);
            await client.GetStream().WriteAsync("GET / HTTP/1.1\r\n\r\n"u8.ToArray());

            using var answer = new StreamReader(client.GetStream());

            return await answer.ReadToEndAsync().WaitAsync(TestDefaults.InProcessHang);
        }
    }

    /// <summary>An answer with an error of the protocol has no result, and the failure shows that error.</summary>
    [Test]
    public async Task AnAnswerWithoutAResultFailsWithWhatItSaid()
    {
        var refused = await AskedAgain.WhileUpstreamsTimeRunsOutAsync("a stand-in", static () => Task.FromResult(new JsonObject { ["error"] = new JsonObject { ["message"] = "the pipe is gone" } }));
        var failure = await Assert.That(() => _ = refused.Result).Throws<InvalidOperationException>();

        await Assert.That(failure!.Message).Contains("the pipe is gone");

        var answered = await AskedAgain.WhileUpstreamsTimeRunsOutAsync("a stand-in", static () => Task.FromResult(Answer("It is there.")));

        await Assert.That(answered.Result["content"]!.AsArray().Count).IsEqualTo(1);
    }

    /// <summary>
    /// The probe that leaves a process behind ends that process when it cannot write down which one it is, because then no
    /// test can.
    /// </summary>
    [Test]
    public async Task AProbeThatCannotNameTheProcessItLeavesBehindLeavesNone()
    {
        using var scratch = await ScratchDirectory.CreateAsync("holder-refused");
        using var scope = new JobObjectScope();

        var document = Path.Combine(scratch.Path, "document.txt");

        await File.WriteAllTextAsync(document, "a document");

        var probe = await scope.LaunchAsync(
            OutputHolder.Program,
            scratch.Path,
            "output-holder", document, TestDefaults.ProcessHang.TotalSeconds.ToString("F0", System.Globalization.CultureInfo.InvariantCulture), Path.Combine(scratch.Path, "not there", "holder.txt"));

        await Assert.That(await probe.WaitForExitAsync(TestDefaults.ProcessHang)).IsTrue();

        // Before the streams are read: the holder would live longer than this waits, and end before that read gives up.
        await Waits.WaitUntilAsync(() => scope.ProcessIds().Count is 0, "the process that the probe left behind still runs");

        var said = await scope.SaidByAsync(probe.Id, TestDefaults.ProcessHang);

        await Assert.That(probe.TryReadExitCode()).IsNotEqualTo(0).Because(said);
        await Assert.That(said).Contains("a document").And.Contains("holder.txt");
    }

    /// <summary>
    /// A file that another program has open for a moment is removed once it lets go, and one that is not there, or whose
    /// folder is not there, is no failure.
    /// </summary>
    [Test]
    public async Task AFileIsRemovedOnceItIsLetGo()
    {
        _ = Patience.KeepApart();

        using var scratch = await ScratchDirectory.CreateAsync("remove-held");

        var file = Path.Combine(scratch.Path, "held.txt");

        await File.WriteAllTextAsync(file, "held");

        Task removing;

        await using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, FileOptions.Asynchronous))
        {
            removing = TestFiles.RemoveAsync(file);

            await Assert.That(removing.IsCompleted).IsFalse();
            await Assert.That(File.Exists(file)).IsTrue();
        }

        await removing;
        await Assert.That(File.Exists(file)).IsFalse();

        await TestFiles.RemoveAsync(file);
        await TestFiles.RemoveAsync(Path.Combine(scratch.Path, "no folder", "none.txt"));
    }

    private static JsonObject Answer(string text) => new()
    {
        ["result"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) },
    };
}
