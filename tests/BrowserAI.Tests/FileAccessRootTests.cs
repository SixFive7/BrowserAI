// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// Playwright's file-access roots are what keeps an artifact inside the session, and this proves it
/// through the published binary and a real browser.
/// </summary>
/// <remarks>
/// BrowserAI's own check on <c>filename</c> is about other computers only (<see cref="FileArgumentTests"/>). Upstream's <c>checkFile</c> refuses a name
/// that resolves outside both <c>outputDir</c> and the child's working directory, and BrowserAI
/// sets both to <c>&lt;session&gt;\output</c>. No snapshot covers that behaviour, so it is held
/// here in both directions: a child that refused everything, or nothing, would pass one of them.
/// </remarks>
internal sealed partial class FileAccessRootTests
{
    [Test]
    [Property("Ring", "Browser")]
    public async Task AWriteOutsideTheSessionIsRefusedAndOneInsideItLands()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        using var scratch = await ScratchDirectory.CreateAsync("file-access-roots");

        // This client's job contains the processes: when an assertion throws, closing the job ends
        // the browser.
        await using var client = await RawStdioClient.StartAsync(
            PublishedSlice.Executable,
            PublishedSlice.Mcp,
            scratch.Path,
            PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var session = Path.Combine(scratch.Path, "contained");
        var output = Path.Combine(session, SessionLayout.OutputFolderName);

        var created = await CallAsync(client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "establishing whether upstream's file-access roots actually contain a write",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)created["isError"]).IsNotEqualTo(true).Because(TextOf(created));

        var navigated = await CallAsync(client, "browser_navigate", new JsonObject
        {
            ["url"] = SliceRun.TargetUrl,
            [SessionToolSurface.SessionParameter] = session,
            [SessionToolSurface.WhyParameter] = "putting a page up so a screenshot has something to take",
        });

        await Assert.That((bool?)navigated["isError"])
            .IsNotEqualTo(true)
            .Because($"the page never came up, so nothing below measures containment. The answer was: {TextOf(navigated)}");

        // The write that must land. It is asked for again when upstream's limit on a
        // screenshot runs out on a busy machine, because that answer says nothing about the name.
        var inside = await AskedAgain.WhileUpstreamsTimeRunsOutAsync("browser_take_screenshot", () => client.EnvelopeAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_take_screenshot",
            ["arguments"] = new JsonObject
            {
                ["filename"] = "inside.png",
                [SessionToolSurface.SessionParameter] = session,
                [SessionToolSurface.WhyParameter] = "a plain relative name, which is what a caller is told to send",
            },
        }));

        await Assert.That((bool?)inside.Envelope["result"]?["isError"])
            .IsNotEqualTo(true)
            .Because($"an ordinary relative filename was refused, which would make the roots a wall rather than a boundary: {inside.Said}");

        // At the top of the output folder, under the name the caller chose.
        await Assert.That(File.Exists(Path.Combine(output, "inside.png"))).IsTrue();

        // The writes that must be refused, in the three shapes a model writes. Each is aimed at the
        // scratch folder above the session, which this test owns, so it can see that nothing
        // arrived.
        var targets = new (string Filename, string Lands)[]
        {
            (@"..\..\escaped-climb.png", Path.Combine(scratch.Path, "escaped-climb.png")),
            ("../../escaped-slash.png", Path.Combine(scratch.Path, "escaped-slash.png")),
            (Path.Combine(scratch.Path, "escaped-absolute.png"), Path.Combine(scratch.Path, "escaped-absolute.png")),
        };

        foreach (var (filename, lands) in targets)
        {
            // Playwright takes the picture before it looks at the name, so its limit can run out here too.
            var asked = await AskedAgain.WhileUpstreamsTimeRunsOutAsync("browser_take_screenshot", () => client.EnvelopeAsync("tools/call", new JsonObject
            {
                ["name"] = "browser_take_screenshot",
                ["arguments"] = new JsonObject
                {
                    ["filename"] = filename,
                    [SessionToolSurface.SessionParameter] = session,
                    [SessionToolSurface.WhyParameter] = "aiming a write outside the session, which must not succeed",
                },
            }));

            var refused = asked.Envelope["result"]!.AsObject();
            var text = TextOf(refused);

            await Assert.That((bool?)refused["isError"])
                .IsTrue()
                .Because($"'{filename}' was NOT refused. Upstream's file-access roots do not contain a write, and BrowserAI has no gate of its own any more. The answer was: {text}");

            // The roots must be what refuses it: a screenshot can fail for other reasons.
            await Assert.That(text)
                .Contains("outside allowed roots")
                .Because($"'{filename}' produced an error that is not upstream's file-access refusal, so this arm proves nothing about containment. The answer was: {text}");

            // And nothing is on disk. The error message is only a claim.
            await Assert.That(File.Exists(lands))
                .IsFalse()
                .Because($"'{filename}' was reported as refused and the file is at '{lands}' anyway");
        }

        // Nothing landed there under another name either.
        await Assert.That(Directory.EnumerateFiles(scratch.Path, "*.png").Any()).IsFalse();

        _ = await CallAsync(client, SessionToolSurface.Destroy, new JsonObject
        {
            ["directory"] = session,
            [SessionToolSurface.WhyParameter] = "the run is over",
        });
    }

    /// <summary>
    /// The control for <see cref="AskedAgain"/>. That the text of the timeout is upstream's is held
    /// by
    /// <c>FirefoxSessionTests.AFirefoxScreenshotThatOutlastsUpstreamsActionTimeoutIsAnsweredWithItAndTheNextIsWhole</c>.
    /// </summary>
    [Test]
    public async Task ACallUpstreamsTimeRanOutOnIsAskedForAgainAndNoOtherErrorIs()
    {
        const string TimedOut = "### Error\nTimeoutError: browserBackend.callTool: Timeout 5000ms exceeded.\nCall log:\n  - taking page screenshot";

        // Asked again on purpose, which says nothing about this PC.
        _ = Patience.KeepApart();

        var calls = 0;
        var whole = await AskedAgain.WhileUpstreamsTimeRunsOutAsync("a stand-in", () => Task.FromResult(answer(++calls < 3 ? TimedOut : "It is there.", isError: calls < 3)));

        await Assert.That(calls).IsEqualTo(3);
        await Assert.That((bool?)whole.Envelope["result"]?["isError"]).IsFalse();
        await Assert.That(whole.Said).StartsWith("answer 1 of 3, answered after ").And.Contains("Timeout 5000ms exceeded").And.EndsWith(" s: It is there.");

        calls = 0;

        var refused = await AskedAgain.WhileUpstreamsTimeRunsOutAsync("a stand-in", () => Task.FromResult(answer("File access denied", isError: ++calls > 0)));

        await Assert.That(calls).IsEqualTo(1);
        await Assert.That((bool?)refused.Envelope["result"]?["isError"]).IsTrue();

        static JsonObject answer(string text, bool isError) => new()
        {
            ["result"] = new JsonObject
            {
                ["isError"] = isError,
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
            },
        };
    }

    /// <summary>
    /// <see cref="ToolCalls"/> asks for a screenshot again by itself, so that a test which needs one does not have to
    /// know of upstream's limit. Any other tool is asked once: a click may have done its work all the same.
    /// </summary>
    [Test]
    [Arguments("browser_take_screenshot", 3)]
    [Arguments("browser_click", 1)]
    public async Task OnlyAScreenshotThatHasToSucceedIsAskedForAgainByItself(string tool, int asked)
    {
        // Asked again on purpose, which says nothing about this PC.
        var ledger = Patience.KeepApart();
        var calls = 0;

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(child =>
            child.Tools[tool] = new FakeToolBehaviour
            {
                RawResultFor = _ => ++calls < 3
                    ? """{"isError":true,"content":[{"type":"text","text":"### Error\nTimeoutError: browserBackend.callTool: Timeout 5000ms exceeded."}]}"""
                    : """{"content":[{"type":"text","text":"It is there."}]}""",
            });

        var arguments = new JsonObject
        {
            [SessionToolSurface.SessionParameter] = rig.Session,
            [SessionToolSurface.WhyParameter] = "the suite asking what a busy PC did not finish",
        };

        if (asked > 1)
        {
            await Assert.That(TextOf(await CallOkAsync(rig, tool, arguments))).IsEqualTo("It is there.");
        }
        else
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => CallOkAsync(rig, tool, arguments));

            await Assert.That(refused!.Message).Contains("Timeout 5000ms exceeded");
        }

        await Assert.That(calls).IsEqualTo(asked);
        await Assert.That(ledger.Rows()).Contains(Patience.Row(
            Patience.AskedTitle,
            asked > 1 ? $"{(asked - 1).ToString(CultureInfo.InvariantCulture)}x {tool}, past {Patience.Seconds(SessionTimes.ActionLimit)}" : "nothing"));
    }

    /// <summary>
    /// Every pointer in a real child's answers names a file and lines that exist, because BrowserAI
    /// does not move or rename what the child writes.
    /// </summary>
    /// <remarks>
    /// The child keeps its console log open. If the file were moved away, the child would make a
    /// new one, and its pointers would name lines that are not there.
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    public async Task EveryPointerARealChildPublishesResolvesBecauseNothingMovesIt()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        using var scratch = await ScratchDirectory.CreateAsync("artifact-pointers");

        await using var client = await RawStdioClient.StartAsync(
            PublishedSlice.Executable,
            PublishedSlice.Mcp,
            scratch.Path,
            PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var session = Path.Combine(scratch.Path, "pointers");

        var created = await CallAsync(client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "reading back every pointer the child publishes",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)created["isError"]).IsNotEqualTo(true).Because(TextOf(created));

        // Twenty-four entries in one go, so that the first pointer is a range and not a single
        // line.
        var navigated = TextOf(await CallAsync(client, "browser_navigate", new JsonObject
        {
            ["url"] = "data:text/html,<h1>one</h1><script>for (let i = 0; i < 24; i++) console.log('line ' + i);</script>",
            [SessionToolSurface.SessionParameter] = session,
            [SessionToolSurface.WhyParameter] = "producing a console log and a snapshot in one call",
        }));

        // No second navigation: that starts a new log, and this has to append to the same one.
        var appended = new List<string>();

        foreach (var start in new[] { 100, 200 })
        {
            appended.Add(TextOf(await CallAsync(client, "browser_evaluate", new JsonObject
            {
                ["function"] = $"() => {{ for (let i = {start}; i < {start + 4}; i++) console.log('line ' + i); return 'ok'; }}",
                [SessionToolSurface.SessionParameter] = session,
                [SessionToolSurface.WhyParameter] = "appending to a log BrowserAI has already seen",
            })));
        }

        var output = Path.Combine(session, SessionLayout.OutputFolderName);

        // One log. A second one means that something moved the first away under the child.
        var logs = Directory.EnumerateFiles(output, "console-*.log", SearchOption.AllDirectories).ToList();

        await Assert.That(logs.Count)
            .IsEqualTo(1)
            .Because($"the child appends to one console log; these are the files that exist: {string.Join(", ", logs.Select(Path.GetFileName))}");

        // The pointer of every answer, against the file and the lines it names.
        var read = new List<string>();

        foreach (var answer in new[] { navigated }.Concat(appended))
        {
            var pointers = ConsolePointer().Matches(answer);

            await Assert.That(pointers.Count).IsEqualTo(1).Because(answer);

            foreach (Match pointer in pointers)
            {
                // The absolute form is asserted first. Path.Combine takes a relative pointer as
                // well, so it would resolve below, and no caller could open it.
                await Assert.That(Path.IsPathFullyQualified(pointer.Groups["file"].Value))
                    .IsTrue()
                    .Because($"the answer said '{pointer.Value}', and a pointer a model can resolve is an absolute one");

                var named = Path.Combine(output, pointer.Groups["file"].Value);

                await Assert.That(File.Exists(named))
                    .IsTrue()
                    .Because($"the answer said '{pointer.Value}', and the child's working directory is the output root");

                var lines = await File.ReadAllLinesAsync(named);
                var last = int.Parse(pointer.Groups["last"].Value, CultureInfo.InvariantCulture);
                var first = int.Parse(pointer.Groups["first"].Value, CultureInfo.InvariantCulture);

                await Assert.That(lines.Length)
                    .IsGreaterThanOrEqualTo(last)
                    .Because($"the answer said '{pointer.Value}' and '{Path.GetFileName(named)}' has {lines.Length.ToString(CultureInfo.InvariantCulture)} lines");

                read.AddRange(lines[(first - 1)..last].Select(static line => LoggedNumber().Match(line).Groups["number"].Value));
            }
        }

        // And they are the right lines: together the pointers name what each page wrote, once and in its order. A log that
        // was cut and written again has enough lines with the wrong text.
        await Assert.That(string.Join(' ', read))
            .IsEqualTo(string.Join(' ', Enumerable.Range(0, 24).Concat(Enumerable.Range(100, 4)).Concat(Enumerable.Range(200, 4))));

        // The link to the snapshot is absolute as well.
        var links = SnapshotLink().Matches(navigated);

        await Assert.That(links.Count).IsEqualTo(1);

        await Assert.That(Path.IsPathFullyQualified(links[0].Groups["file"].Value))
            .IsTrue()
            .Because($"the answer said '{links[0].Value}', and a link a model can resolve is an absolute one");

        var snapshot = Path.Combine(output, links[0].Groups["file"].Value);

        await Assert.That(File.Exists(snapshot))
            .IsTrue()
            .Because($"the answer said '{links[0].Value}' and the child's working directory is the output root");

        await Assert.That((await File.ReadAllTextAsync(snapshot)).Length).IsGreaterThan(0);

        // BrowserAI adds nothing to the answer. The session's path is taken out first, because it
        // can hold the word BrowserAI itself.
        var withoutUpstreamsOwnPaths = navigated.Replace(session, "<session>", StringComparison.Ordinal);

        await Assert.That(withoutUpstreamsOwnPaths).DoesNotContain("BrowserAI");

        // Not vacuous: the path was really in there.
        await Assert.That(withoutUpstreamsOwnPaths).Contains("<session>");

        _ = await CallAsync(client, SessionToolSurface.Destroy, new JsonObject
        {
            ["directory"] = session,
            [SessionToolSurface.WhyParameter] = "the run is over",
        });
    }

    /// <summary>Upstream's events line: a file name and an inclusive line range.</summary>
    [GeneratedRegex(@"New console entries: (?<file>\S+?\.log)#L(?<first>\d+)-L(?<last>\d+)")]
    private static partial Regex ConsolePointer();

    /// <summary>What the page wrote, in a line of the log. The page's own address stands behind it and holds the script.</summary>
    [GeneratedRegex(@"\[LOG\] line (?<number>\d+) @ ")]
    private static partial Regex LoggedNumber();

    /// <summary>
    /// Upstream's snapshot link, which holds an absolute path. The test counts the matches first,
    /// because a pattern that matches nothing looks like an answer without a link.
    /// </summary>
    [GeneratedRegex(@"\[Snapshot\]\((?<file>[^)]+\.yml)\)")]
    private static partial Regex SnapshotLink();
}
