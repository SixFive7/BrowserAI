// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Text;
using BrowserAI.Background;
using BrowserAI.Interop;
using BrowserAI.Page;
using BrowserAI.Page.Start;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// The start Windows makes for a folder link: it asks the background over the pipe, opens the folder
/// itself, and with no background writes one line and does nothing.
/// </summary>
/// <remarks>
/// The tests drive <see cref="LinkStart"/> against the product's own background server on a pipe of
/// their own (<see cref="BackgroundServerRig"/>). The verbs and the desktop are stood in for, so none
/// of them opens Explorer.
/// </remarks>
internal sealed class LinkStartTests
{
    /// <summary>The scheme these links carry: the test pack's.</summary>
    private const string Scheme = "browserai-test";

    /// <summary>The line names what the link asked for and never its token.</summary>
    [Test]
    public async Task ALinkWhileNoBackgroundAnswersWritesOneLineAndOpensNothing()
    {
        using var logs = new CapturingLoggerProvider();

        var desktop = new RecordingDesktop();
        var token = PageGate.NewToken();
        var exit = await LinkStart.RunAsync($"{Scheme}:open-folder?folder=data&t={token}", Scheme, PublishedBackground.NewPipeName(), desktop.AsDesktop(), logs.CreateLogger("link"));

        await Assert.That(exit).IsEqualTo(1);
        await Assert.That(desktop.Opened).IsEmpty();
        await Assert.That(desktop.Told).IsEmpty().Because("any web page can show such a link");
        await Assert.That(logs.Records.Count).IsEqualTo(1);
        await Assert.That(logs.Records[0].Message).Contains("no background answered");
        await Assert.That(logs.Records[0].Message).Contains("open-folder 'data'");
        await Assert.That(logs.Records[0].Message).DoesNotContain(token);
    }

    /// <summary>A background of another build answers a person's start and a link's too, so a member of its answer can be missing or odd.</summary>
    [Test]
    [Arguments("""{"open":"C:\\x"}""", @"C:\x")]
    [Arguments("""{"open":7,"open":"last"}""", "last")]
    [Arguments("""{"open":7}""", "(none)")]
    [Arguments("""{"open":null}""", "(none)")]
    [Arguments("""{"open":["x"]}""", "(none)")]
    [Arguments("{}", "(none)")]
    [Arguments("\"open\"", "(none)")]
    [Arguments("null", "(none)")]
    [Arguments(null, "(none)")]
    [Arguments("""{"open":"\ud83d"}""", nameof(InvalidOperationException))]
    public async Task AnOddMemberOfTheBackgroundsAnswerIsNotThere(string? result, string reads) =>
        await Assert.That(await Json.ReadingAsync(() => new BackgroundAnswer(BackgroundAnswerOutcome.Answered, result, null, null).ResultMember("open"))).IsEqualTo(reads);

    /// <summary>The link's token is worth something to whoever reads it, so another account's pipe is sent nothing.</summary>
    [Test]
    [NotInParallel(AnotherAccountsPipe.OneAtATime)]
    public async Task ALinkThatMeetsAnotherAccountsPipeAsksNothingAndSaysWhoseItIs()
    {
        using var logs = new CapturingLoggerProvider();

        var desktop = new RecordingDesktop();
        var token = PageGate.NewToken();
        var exit = await LinkStart.RunAsync($"{Scheme}:open-folder?folder=data&t={token}", Scheme, AnotherAccountsPipe.Name, desktop.AsDesktop(), logs.CreateLogger("link"), TestDefaults.InProcessHang);

        await Assert.That(exit).IsEqualTo(1);
        await Assert.That(desktop.Opened).IsEmpty();
        await Assert.That(desktop.Told).IsEmpty().Because("any web page can show such a link");
        await Assert.That(logs.Records.Count).IsEqualTo(1);
        await Assert.That(logs.Records[0].Message).Contains(BackgroundPipe.TakenBy(await AnotherAccountsPipe.OwnerAsync()));
        await Assert.That(logs.Records[0].Message).DoesNotContain(token);
    }

    /// <summary>The background is asked with the link's own token and what the link names.</summary>
    [Test]
    public async Task ALinkTheBackgroundRefusesWritesOneLineAndOpensNothing()
    {
        await using var background = await BackgroundServerRig.StartAsync();
        using var logs = new CapturingLoggerProvider();

        var desktop = new RecordingDesktop();
        var token = PageGate.NewToken();
        var checkout = new string('a', 16);

        var exit = await LinkStart.RunAsync($"{Scheme}:open-session?session={checkout}&t={token}", Scheme, background.Identity.PipeName, desktop.AsDesktop(), logs.CreateLogger("link"), TestDefaults.InProcessHang);

        await Assert.That(exit).IsEqualTo(1);
        await Assert.That(desktop.Opened).IsEmpty();
        await Assert.That(desktop.Told).IsEmpty().Because("any web page can show such a link");
        await Assert.That(background.Verbs.Links.Count).IsEqualTo(1);
        await Assert.That(background.Verbs.Links[0]).IsEqualTo(new LinkAsk(LinkVerb.OpenSession, token, Session: checkout));
        await Assert.That(logs.Records.Count).IsEqualTo(1);
        await Assert.That(logs.Records[0].Message).Contains("The suite's background refuses every folder link.");
        await Assert.That(logs.Records[0].Message).DoesNotContain(token);
    }

    /// <summary>
    /// The process that the browser had Windows start opens the folder, and not the background.
    /// </summary>
    [Test]
    public async Task ALinkTheBackgroundAnswersIsOpenedByTheLinkStartItself()
    {
        var folder = @"C:\Users\sam\AppData\Local\BrowserAI\logs";
        var verbs = new FakeBackgroundVerbs
        {
            Link = static _ => Task.FromResult<LinkAnswer>(new LinkAnswer.Open(@"C:\Users\sam\AppData\Local\BrowserAI\logs")),
        };

        await using var background = await BackgroundServerRig.StartAsync(verbs: verbs);
        using var logs = new CapturingLoggerProvider();

        var desktop = new RecordingDesktop();
        var exit = await LinkStart.RunAsync($"{Scheme}:open-folder?folder=logs&t={PageGate.NewToken()}", Scheme, background.Identity.PipeName, desktop.AsDesktop(), logs.CreateLogger("link"), TestDefaults.InProcessHang);

        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(desktop.Opened.ToList()).IsEquivalentTo([folder]);
        await Assert.That(logs.Logged($"opened {folder} in Explorer")).IsTrue();
    }

    /// <summary>
    /// A background that is only slow still has its folder opened. One tick before the end its answer counts. At the end the
    /// start gives up and says so in one box, and a folder that is answered after that is not opened.
    /// </summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ALinkIsWaitedForAsLongAsItsOwnBoundAndNoLonger(bool answersInTime)
    {
        const string Folder = @"C:\Users\sam\AppData\Local\BrowserAI\logs";

        var answer = new TaskCompletionSource<LinkAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = new ManualClock();
        var desktop = new RecordingDesktop();

        await using var background = await BackgroundServerRig.StartAsync(verbs: new FakeBackgroundVerbs { Link = _ => answer.Task });
        using var logs = new CapturingLoggerProvider();

        try
        {
            var start = LinkStart.RunAsync($"{Scheme}:open-folder?folder=logs&t={PageGate.NewToken()}", Scheme, background.Identity.PipeName, desktop.AsDesktop(), logs.CreateLogger("link"), clock: clock);

            // The question has its bound before it is sent.
            await WaitUntilAsync(
                () =>
                {
                    _ = clock.FireTheNextWithin(ProcessBounds.PipeBusyRetry);
                    return background.Verbs.Links.Count is 1;
                },
                "the link's start never asked the background");

            clock.Advance(ProcessBounds.LinkStartBound - TimeSpan.FromTicks(ManualClock.OneTick) - TimeSpan.FromTicks(clock.GetTimestamp()));

            if (answersInTime)
            {
                answer.SetResult(new LinkAnswer.Open(Folder));
            }
            else
            {
                clock.Advance(TimeSpan.FromTicks(ManualClock.OneTick));
            }

            await Assert.That(await start.WaitAsync(TestDefaults.InProcessHang)).IsEqualTo(answersInTime ? 0 : 1);
            await Assert.That(desktop.Opened.ToList()).IsEquivalentTo(answersInTime ? [Folder] : Array.Empty<string>());
            await Assert.That(string.Join(" | ", desktop.Told)).IsEqualTo(answersInTime
                ? string.Empty
                : "BrowserAI could not open the folder: BrowserAI did not answer, so no folder was opened. A busy PC can cause that.\n\nChoose the folder on BrowserAI's page again.");
            await Assert.That(logs.Records.Count).IsEqualTo(1);
        }
        finally
        {
            _ = answer.TrySetResult(new LinkAnswer.Refused("The test is over."));
        }
    }

    /// <summary>The link start exits with 1, and the line for an opened folder is not written.</summary>
    [Test]
    public async Task AFolderTheShellDoesNotOpenIsLoggedAsNotOpenedOnALineOfItsOwn()
    {
        var folder = @"C:\Users\sam\AppData\Local\BrowserAI\logs";
        var verbs = new FakeBackgroundVerbs
        {
            Link = static _ => Task.FromResult<LinkAnswer>(new LinkAnswer.Open(@"C:\Users\sam\AppData\Local\BrowserAI\logs")),
        };

        await using var background = await BackgroundServerRig.StartAsync(verbs: verbs);
        using var logs = new CapturingLoggerProvider();

        var desktop = new RecordingDesktop { Opens = false };
        var exit = await LinkStart.RunAsync($"{Scheme}:open-folder?folder=logs&t={PageGate.NewToken()}", Scheme, background.Identity.PipeName, desktop.AsDesktop(), logs.CreateLogger("link"), TestDefaults.InProcessHang);

        await Assert.That(exit).IsEqualTo(1);
        await Assert.That(desktop.Opened.ToList()).IsEquivalentTo([folder]);
        await Assert.That(logs.Records.Count).IsEqualTo(1);
        await Assert.That(logs.Records[0].EventId.Id).IsEqualTo(6);
        await Assert.That(logs.Records[0].Level).IsEqualTo(LogLevel.Warning);
        await Assert.That(logs.Records[0].Message).Contains($"Explorer did not open {folder}");
        await Assert.That(logs.Logged($"opened {folder} in Explorer")).IsFalse();
        await Assert.That(string.Join(" | ", desktop.Told)).IsEqualTo(NotOpened(folder));
    }

    /// <summary>A shell that throws is a folder that did not open: the person is told, and the log has the failure.</summary>
    [Test]
    public async Task AShellThatThrowsIsAFolderThatDidNotOpen()
    {
        const string Folder = @"C:\Users\sam\AppData\Local\BrowserAI\logs";

        await using var background = await BackgroundServerRig.StartAsync(verbs: new FakeBackgroundVerbs { Link = static _ => Task.FromResult<LinkAnswer>(new LinkAnswer.Open(Folder)) });
        using var logs = new CapturingLoggerProvider();

        var desktop = new RecordingDesktop { Failure = new InvalidOperationException("no shell") };
        var exit = await LinkStart.RunAsync($"{Scheme}:open-folder?folder=logs&t={PageGate.NewToken()}", Scheme, background.Identity.PipeName, desktop.AsDesktop(), logs.CreateLogger("link"), TestDefaults.InProcessHang);

        await Assert.That(exit).IsEqualTo(1);
        await Assert.That(logs.Records.Count).IsEqualTo(1);
        await Assert.That(logs.Records[0].EventId.Id).IsEqualTo(8);
        await Assert.That(logs.Records[0].Message).Contains($"Explorer did not open {Folder}");
        await Assert.That(string.Join(" | ", desktop.Told)).IsEqualTo(NotOpened(Folder));
    }

    /// <summary>The box for a folder that did not open, which the person who clicked reads.</summary>
    private static string NotOpened(string folder) =>
        $"BrowserAI could not open the folder: Windows did not open this folder:\n\n{folder}\n\nLook whether it is still there: open Explorer and type its path in the address bar.";

    /// <summary>
    /// The product's background never answers so, so the background here is a stand-in that answers with an
    /// empty result.
    /// </summary>
    [Test]
    public async Task AnAnswerNamingNoFolderIsLoggedAsAnAnswerAndNotAsARefusal()
    {
        var pipe = PublishedBackground.NewPipeName();

        using var served = NamedPipes.CreateStreamServer(pipe);

        var answering = Task.Run(async () =>
        {
            using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);

            if (!await NamedPipes.WaitForClientAsync(served, hang.Token))
            {
                return;
            }

            await using var stream = new FileStream(served, FileAccess.ReadWrite, bufferSize: 0, isAsync: true);

            var one = new byte[1];

            while (await stream.ReadAsync(one, hang.Token) is 1 && one[0] is not (byte)'\n')
            {
            }

            var empty = """{"jsonrpc":"2.0","id":"browserai-start-1","result":{}}""" + "\n";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(empty), hang.Token);
            await stream.FlushAsync(hang.Token);
        });

        using var logs = new CapturingLoggerProvider();

        var desktop = new RecordingDesktop();
        var exit = await LinkStart.RunAsync($"{Scheme}:open-folder?folder=data&t={PageGate.NewToken()}", Scheme, pipe, desktop.AsDesktop(), logs.CreateLogger("link"), TestDefaults.InProcessHang);

        await answering.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(exit).IsEqualTo(1);
        await Assert.That(desktop.Opened).IsEmpty();
        await Assert.That(desktop.Told).IsEmpty().Because("any web page can show such a link");
        await Assert.That(logs.Records.Count).IsEqualTo(1);
        await Assert.That(logs.Records[0].EventId.Id).IsEqualTo(7);
        await Assert.That(logs.Records[0].Message).Contains("answered a folder link with no folder to open");
        await Assert.That(logs.Records[0].Message).DoesNotContain("refused");
    }

    /// <summary>
    /// A link that is not one of the page's, or of another scheme than the install's, is refused before
    /// anything is asked.
    /// </summary>
    [Test]
    public async Task AMalformedOrForeignLinkIsRefusedWithOneLineAndNothingIsAsked()
    {
        await using var background = await BackgroundServerRig.StartAsync();

        var token = PageGate.NewToken();

        string[] links =
        [
            $"browserai:open-folder?folder=data&t={token}",
            $"{Scheme}:open-folder?folder=C:\\Windows&t={token}",
            $"{Scheme}:open-folder?folder=data",
            $"{Scheme}:remove?folder=data&t={token}",
            "https://attacker.example/",
            string.Empty,
        ];

        foreach (var link in links)
        {
            using var logs = new CapturingLoggerProvider();

            var desktop = new RecordingDesktop();

            await Assert.That(await LinkStart.RunAsync(link, Scheme, background.Identity.PipeName, desktop.AsDesktop(), logs.CreateLogger("link"))).IsEqualTo(1).Because(link);
            await Assert.That(logs.Records.Count).IsEqualTo(1).Because(link);
            await Assert.That(logs.Records[0].Message).Contains("is not one of its folder links").Because(link);
            await Assert.That(desktop.Opened).IsEmpty();
            await Assert.That(desktop.Told).IsEmpty().Because("any web page can show such a link");
        }

        await Assert.That(background.Verbs.Links).IsEmpty();

        // A build that is not installed reads a link of any scheme BrowserAI could have
        // registered, and of no other.
        await Assert.That(LinkStart.Read($"browserai-test:open-folder?folder=data&t={token}", null)?.Verb).IsEqualTo(LinkVerb.OpenFolder);
        await Assert.That(LinkStart.Read($"browserai:open-folder?folder=data&t={token}", null)?.Verb).IsEqualTo(LinkVerb.OpenFolder);
        await Assert.That(LinkStart.Read($"other:open-folder?folder=data&t={token}", null)).IsNull();
    }

    /// <summary>
    /// What a quote in a link writes behind it is dropped, so that a stranger's link cannot make the start
    /// a background with an update address of its own, a relay, or a hook of the installer.
    /// </summary>
    /// <param name="given">The command line, with a space between two arguments.</param>
    /// <param name="kept">What is left of it.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments("--link browserai:x", "--link browserai:x")]
    [Arguments("--link browserai:x --data-root D:\\data", "--link browserai:x --data-root D:\\data")]
    [Arguments("--link browserai:x --pipe \\\\.\\pipe\\BrowserAI-Background-p --data-root D:\\data", "--link browserai:x --pipe \\\\.\\pipe\\BrowserAI-Background-p --data-root D:\\data")]
    [Arguments("--link browserai:x --pipe \\\\other-pc\\pipe\\p", "--link browserai:x")]
    [Arguments("--link browserai:x --background --pipe p --update-source https://example.invalid/feed", "--link browserai:x")]
    [Arguments("--link browserai:x --pipe \\\\.\\pipe\\BrowserAI-Background-p --background --update-source https://example.invalid/feed", "--link browserai:x --pipe \\\\.\\pipe\\BrowserAI-Background-p")]
    [Arguments("--link browserai:x --mcp", "--link browserai:x")]
    [Arguments("--link browserai:x --veloapp-uninstall 9.9.9", "--link browserai:x")]
    [Arguments("--link --background", "--link --background")]
    [Arguments("--link", "--link")]
    [Arguments("--background --pipe p", "--background --pipe p")]
    [Arguments("--mcp --link", "--mcp --link")]
    public async Task ALinksStartKeepsOnlyTheLinkAndWhatAnInstallWritesBehindIt(string given, string kept) =>
        await Assert.That(string.Join(' ', LinkStart.WithNothingAddedToALink(given.Split(' ')))).IsEqualTo(kept);

    /// <summary>The published binary, started with a link that carries a background's arguments, starts no background.</summary>
    /// <returns>The assertion task.</returns>
    [Test]
    [Property("Ring", "Program")]
    public async Task ThePublishedBinaryStartedForALinkThatCarriesArgumentsStartsNoBackground()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        using var root = await ScratchDirectory.CreateAsync("link-start-arguments");

        var pipe = PublishedBackground.NewPipeName();
        List<string> arguments =
        [
            BrowserAI.Registration.LinkScheme.LinkArgument, $"browserai:open-folder?folder=data&t={PageGate.NewToken()}",
            BackgroundPipe.PipeArgument, pipe, BrowserAI.Page.Start.Program.DataRootArgument, root.Path,
            "--background",
        ];

        using var job = JobObject.CreateKillOnClose();
        using var process = await JobLauncher.Start(job, PublishedSlice.Executable, arguments, root.Path, PublishedSlice.InheritedEnvironment());

        // A background would go on running; the link's start ends by itself.
        await Assert.That(await process.WaitForExitAsync(TestDefaults.ProcessHang)).IsTrue();
        await Assert.That(process.TryReadExitCode()).IsEqualTo(1);
        await Assert.That(File.Exists(BackgroundRecord.PathFor(root.Path, pipe))).IsFalse();
    }

    /// <summary>
    /// Any web page can show such a link, so it must not start BrowserAI. The window watch fails the run on
    /// any window.
    /// </summary>
    [Test]
    [Property("Ring", "Program")]
    public async Task ThePublishedBinaryStartedForALinkWithNoBackgroundWritesOneLineAndExits()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        using var root = await ScratchDirectory.CreateAsync("link-start-published");

        var pipe = PublishedBackground.NewPipeName();
        var token = PageGate.NewToken();
        List<string> arguments = [BrowserAI.Registration.LinkScheme.LinkArgument, $"browserai:open-folder?folder=data&t={token}", BackgroundPipe.PipeArgument, pipe, BrowserAI.Page.Start.Program.DataRootArgument, root.Path];

        using var job = JobObject.CreateKillOnClose();
        using var process = await JobLauncher.Start(job, PublishedSlice.Executable, arguments, root.Path, PublishedSlice.InheritedEnvironment());

        await Assert.That(await process.WaitForExitAsync(TestDefaults.ProcessHang)).IsTrue();
        await Assert.That(process.TryReadExitCode()).IsEqualTo(1);

        var logs = Path.Combine(root.Path, "logs");
        var said = Directory.Exists(logs)
            ? string.Join(Environment.NewLine, await Task.WhenAll(Directory.EnumerateFiles(logs).Select(TestFiles.ReadSharedAsync)))
            : string.Empty;

        await Assert.That(said).Contains("A folder link reached BrowserAI while no background answered, so nothing was opened (open-folder 'data').");
        await Assert.That(said).DoesNotContain(token);
        await Assert.That(File.Exists(BackgroundRecord.PathFor(root.Path, pipe))).IsFalse()
            .Because("a link with no background starts none");
    }

    /// <summary>A desktop that records what it was asked to open, and opens nothing.</summary>
    private sealed class RecordingDesktop
    {
        public ConcurrentQueue<string> Opened { get; } = new();

        /// <summary>What the shell answers when it is asked to open a folder.</summary>
        public bool Opens { get; set; } = true;

        /// <summary>What the shell throws when it is asked to open a folder, or <see langword="null"/>.</summary>
        public Exception? Failure { get; set; }

        /// <summary>Every box the person was shown, as <c>title: text</c>.</summary>
        public ConcurrentQueue<string> Told { get; } = new();

        public LinkDesktop AsDesktop() => new(
            directory =>
            {
                Opened.Enqueue(directory);
                return Failure is { } failure ? Task.FromException<bool>(failure) : Task.FromResult(Opens);
            },
            (title, message) =>
            {
                Told.Enqueue($"{title}: {message}");
                return Task.CompletedTask;
            });
    }
}
