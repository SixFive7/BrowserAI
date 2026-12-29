// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Text;
using BrowserAI.App;
using BrowserAI.App.Page;
using BrowserAI.Coordination;
using BrowserAI.Interop;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// The start Windows makes for a folder link: it asks the background over the pipe, opens the
/// folder itself, and with no background writes one line and does nothing.
/// </summary>
/// <remarks>
/// <para>
/// <b>55 a and 71 a, the maintainer's words of 2026-10-11 verbatim: <i>"55 a"</i> and
/// <i>"71 a"</i>.</b> The in-process arms drive <see cref="LinkStart"/>
/// against the product's own <see cref="BrowserAI.Background.BackgroundServer"/> on a pipe of the arm's
/// (<see cref="BackgroundServerRig"/>), with the verbs and the desktop stood in for: no arm opens
/// Explorer, which is <c>LinkDesktop.Windows</c> in the product and banned in the suite. The last arm starts the published binary for a link with no background, which
/// opens nothing by design.
/// </para>
/// </remarks>
internal sealed class LinkStartTests
{
    /// <summary>The scheme the arms' links carry: the test pack's.</summary>
    private const string Scheme = "browserai-test";

    /// <summary>
    /// A link clicked while no background answers writes one line, names what the link asked
    /// for and never its token, and opens nothing.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ALinkWhileNoBackgroundAnswersWritesOneLineAndOpensNothing()
    {
        using var logs = new CapturingLoggerProvider();

        var desktop = new RecordingDesktop();
        var token = PageGate.NewToken();
        var exit = await LinkStart.RunAsync($"{Scheme}:open-folder?folder=data&t={token}", Scheme, PublishedBackground.NewPipeName(), desktop.AsDesktop(), logs.CreateLogger("link"));

        await Assert.That(exit).IsEqualTo(1);
        await Assert.That(desktop.Opened).IsEmpty();
        await Assert.That(logs.Records.Count).IsEqualTo(1);
        await Assert.That(logs.Records[0].Message).Contains("no background answered");
        await Assert.That(logs.Records[0].Message).Contains("open-folder 'data'");
        await Assert.That(logs.Records[0].Message).DoesNotContain(token);
    }

    /// <summary>
    /// A link the background refuses writes one line with the background's reason and opens
    /// nothing; the background was asked with the link's own token and what it names.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ALinkTheBackgroundRefusesWritesOneLineAndOpensNothing()
    {
        await using var background = await BackgroundServerRig.StartAsync();
        using var logs = new CapturingLoggerProvider();

        var desktop = new RecordingDesktop();
        var token = PageGate.NewToken();
        var checkout = new string('a', 16);

        var exit = await LinkStart.RunAsync($"{Scheme}:open-session?session={checkout}&t={token}", Scheme, background.Identity.PipeName, desktop.AsDesktop(), logs.CreateLogger("link"));

        await Assert.That(exit).IsEqualTo(1);
        await Assert.That(desktop.Opened).IsEmpty();
        await Assert.That(background.Verbs.Links.Count).IsEqualTo(1);
        await Assert.That(background.Verbs.Links[0]).IsEqualTo(new LinkAsk(LinkVerb.OpenSession, token, Session: checkout));
        await Assert.That(logs.Records.Count).IsEqualTo(1);
        await Assert.That(logs.Records[0].Message).Contains("The suite's background refuses every folder link.");
        await Assert.That(logs.Records[0].Message).DoesNotContain(token);
    }

    /// <summary>
    /// A link the background answers with a folder is opened by the link start itself, which is
    /// the process the browser had Windows start.
    /// </summary>
    /// <returns>The assertion task.</returns>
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
        var exit = await LinkStart.RunAsync($"{Scheme}:open-folder?folder=logs&t={PageGate.NewToken()}", Scheme, background.Identity.PipeName, desktop.AsDesktop(), logs.CreateLogger("link"));

        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(desktop.Opened.ToList()).IsEquivalentTo([folder]);
        await Assert.That(logs.Logged($"opened {folder} in Explorer")).IsTrue();
    }

    /// <summary>
    /// A folder the shell does not open is logged on a line of its own, as not opened, and the
    /// link start exits with 1; the line for an opened folder is not written.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-12, from the reader's pass over the folder links' texts</b>: the line
    /// for an opened folder was written whatever the shell answered, so a refused open read
    /// <i>"opened ..., and the shell said False."</i>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
        var exit = await LinkStart.RunAsync($"{Scheme}:open-folder?folder=logs&t={PageGate.NewToken()}", Scheme, background.Identity.PipeName, desktop.AsDesktop(), logs.CreateLogger("link"));

        await Assert.That(exit).IsEqualTo(1);
        await Assert.That(desktop.Opened.ToList()).IsEquivalentTo([folder]);
        await Assert.That(logs.Records.Count).IsEqualTo(1);
        await Assert.That(logs.Records[0].EventId.Id).IsEqualTo(6);
        await Assert.That(logs.Records[0].Level).IsEqualTo(LogLevel.Warning);
        await Assert.That(logs.Records[0].Message).Contains($"Explorer did not open {folder}");
        await Assert.That(logs.Logged($"opened {folder} in Explorer")).IsFalse();
    }

    /// <summary>
    /// An answer that names no folder is logged as what it was, an answer, and not as a
    /// refusal; nothing is opened.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-12, from the reader's pass over the folder links' texts.</b> The product's
    /// background never answers so, so the background here is a stand-in on a pipe of the
    /// arm's that answers the question with an empty result.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
        var exit = await LinkStart.RunAsync($"{Scheme}:open-folder?folder=data&t={PageGate.NewToken()}", Scheme, pipe, desktop.AsDesktop(), logs.CreateLogger("link"));

        await answering.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(exit).IsEqualTo(1);
        await Assert.That(desktop.Opened).IsEmpty();
        await Assert.That(logs.Records.Count).IsEqualTo(1);
        await Assert.That(logs.Records[0].EventId.Id).IsEqualTo(7);
        await Assert.That(logs.Records[0].Message).Contains("answered a folder link with no folder to open");
        await Assert.That(logs.Records[0].Message).DoesNotContain("refused");
    }

    /// <summary>
    /// A link that is not one of the page's, or of another scheme than the install's, is
    /// refused with one line before anything is asked.
    /// </summary>
    /// <returns>The assertion task.</returns>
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
    public async Task ThePublishedBinaryStartedForALinkThatCarriesArgumentsStartsNoBackground()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        PublishedSlice.EnsureFresh();

        using var root = await ScratchDirectory.CreateAsync("link-start-arguments");

        var pipe = PublishedBackground.NewPipeName();
        List<string> arguments =
        [
            BrowserAI.Registration.LinkScheme.LinkArgument, $"browserai:open-folder?folder=data&t={PageGate.NewToken()}",
            BackgroundPipe.PipeArgument, pipe, BrowserAI.App.Program.DataRootArgument, root.Path,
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
    /// The published binary started for a link with no background writes one line in its data
    /// root's log, exits with 1, and starts nothing: no background record, no window.
    /// </summary>
    /// <remarks>
    /// <b>71 a</b>, end to end: the start Windows makes for a link is the one executable's
    /// <see cref="BrowserAI.Registration.LinkScheme.LinkArgument"/>, and it must not start BrowserAI, since
    /// any web page can show such a link. The window watch fails the run on any window.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ThePublishedBinaryStartedForALinkWithNoBackgroundWritesOneLineAndExits()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        PublishedSlice.EnsureFresh();

        using var root = await ScratchDirectory.CreateAsync("link-start-published");

        var pipe = PublishedBackground.NewPipeName();
        var token = PageGate.NewToken();
        List<string> arguments = [BrowserAI.Registration.LinkScheme.LinkArgument, $"browserai:open-folder?folder=data&t={token}", BackgroundPipe.PipeArgument, pipe, BrowserAI.App.Program.DataRootArgument, root.Path];

        using var job = JobObject.CreateKillOnClose();
        using var process = await JobLauncher.Start(job, PublishedSlice.Executable, arguments, root.Path, PublishedSlice.InheritedEnvironment());

        await Assert.That(await process.WaitForExitAsync(TestDefaults.ProcessHang)).IsTrue();
        await Assert.That(process.TryReadExitCode()).IsEqualTo(1);

        var logs = Path.Combine(root.Path, "logs");
        var said = Directory.Exists(logs)
            ? string.Join(Environment.NewLine, await Task.WhenAll(Directory.EnumerateFiles(logs).Select(ReadSharedAsync)))
            : string.Empty;

        await Assert.That(said).Contains("A folder link reached BrowserAI while no background answered, so nothing was opened (open-folder 'data').");
        await Assert.That(said).DoesNotContain(token);
        await Assert.That(File.Exists(BackgroundRecord.PathFor(root.Path, pipe))).IsFalse()
            .Because("a link with no background starts none");
    }

    /// <summary>Reads a log file its writer may still hold open.</summary>
    /// <param name="path">The file.</param>
    /// <returns>Its text.</returns>
    private static async Task<string> ReadSharedAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
        using var reader = new StreamReader(stream);

        return await reader.ReadToEndAsync();
    }

    /// <summary>A desktop that records what it was asked to open, and opens nothing.</summary>
    private sealed class RecordingDesktop
    {
        public ConcurrentQueue<string> Opened { get; } = new();

        /// <summary>What the shell answers a folder it is asked to open.</summary>
        public bool Opens { get; set; } = true;

        public LinkDesktop AsDesktop() => new(
            directory =>
            {
                Opened.Enqueue(directory);
                return Task.FromResult(Opens);
            });
    }
}
