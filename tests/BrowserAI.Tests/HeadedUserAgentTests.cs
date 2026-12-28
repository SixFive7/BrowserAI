// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// A hidden Chromium sends the user agent a headed one of the same build sends,
/// read off the browser itself.
/// </summary>
/// <remarks>
/// <para>
/// <b>6 b, decided 2026-10-04 by the maintainer, in his words verbatim: <i>"6
/// b"</i></b>. Measured the same day at Chrome for Testing 155.0.8059.12: hidden it
/// sent <c>HeadlessChrome/155.0.0.0</c>, headed <c>Chrome/155.0.0.0</c>, and
/// <c>Sec-CH-UA</c> was the same in both.
/// </para>
/// <para>
/// <b>The real-browser arm is the one planted red</b>: against the tree before
/// <see cref="HeadedUserAgent"/>, the server read <c>HeadlessChrome</c>. The others
/// hold the derivation, the kept answer and the generated switch without a browser.
/// </para>
/// </remarks>
internal sealed class HeadedUserAgentTests
{
    /// <summary>What Chrome for Testing 155 sent hidden, measured 2026-10-04: an input, never an expectation of the arm below.</summary>
    private const string Hidden = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) HeadlessChrome/155.0.0.0 Safari/537.36";

    /// <summary>
    /// The headed user agent is the hidden one with its product token replaced,
    /// and anything that is not a hidden Chromium's user agent gives none.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheHeadedUserAgentIsTheHiddenOneWithItsOneProductTokenReplaced()
    {
        await Assert.That(HeadedUserAgent.Headed(Hidden))
            .IsEqualTo("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/155.0.0.0 Safari/537.36");

        // Already headed, a Firefox string, two tokens, a quote, and nothing.
        await Assert.That(HeadedUserAgent.Headed(HeadedUserAgent.Headed(Hidden))).IsNull();
        await Assert.That(HeadedUserAgent.Headed("Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:156.0) Gecko/20100101 Firefox/156.0")).IsNull();
        await Assert.That(HeadedUserAgent.Headed(Hidden + " HeadlessChrome/1.0")).IsNull();
        await Assert.That(HeadedUserAgent.Headed(Hidden + " \"")).IsNull();
        await Assert.That(HeadedUserAgent.Headed(null)).IsNull();
        await Assert.That(HeadedUserAgent.Headed(string.Empty)).IsNull();
    }

    /// <summary>The body of the page the browser dumped is what it wrote there.</summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheAnswerIsTheBodyOfThePageTheBrowserDumped()
    {
        var dumped = $"<html><head><title>ua</title><script>document.write(navigator.userAgent)</script></head><body>{Hidden}</body></html>\n";

        await Assert.That(HeadedUserAgent.BodyOf(dumped)).IsEqualTo(Hidden);
        await Assert.That(HeadedUserAgent.BodyOf("<html><head></head></html>")).IsNull();
        await Assert.That(HeadedUserAgent.BodyOf(string.Empty)).IsNull();
    }

    /// <summary>
    /// A hidden Chromium's config carries the switch, after BrowserAI's own six; a
    /// headed one, a Firefox one and a hidden one with nothing to send carry none.
    /// <i>Corrected 2026-10-13 (previously "after BrowserAI's own five"), the maintainer's
    /// 129 a.</i>
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task OnlyAHiddenChromiumConfigCarriesTheSwitch()
    {
        var session = SessionPath.For(Path.Combine(await ScratchRoot.PathAsync(), $"ua-config-{Guid.NewGuid():N}"));
        var headed = HeadedUserAgent.Headed(Hidden)!;

        // Joined, so the order is part of what is compared: the switch comes after
        // BrowserAI's own six (five until 2026-10-13, 129 a), and the session's language
        // after both since 2026-12-26.
        static string? argumentsOf(GeneratedConfig config) =>
            JsonNode.Parse(config.Json)!["browser"]!["launchOptions"]!["args"] is JsonArray arguments
                ? string.Join(" | ", arguments.Select(argument => (string?)argument))
                : null;

        var own = string.Join(" | ", BrowserConfiguration.ChromiumArguments);
        var language = $"{BrowserConfiguration.AcceptLanguageSwitch}{BrowserConfiguration.HostLocale}";

        await Assert.That(argumentsOf(BrowserConfiguration.ForSession(session, headed: false, ProvisionedBrowsers.Chromium, transcript: false, RunOptions.Default, headed)))
            .IsEqualTo($"{own} | {HeadedUserAgent.Switch}{headed} | {language}");

        await Assert.That(argumentsOf(BrowserConfiguration.ForSession(session, headed: true, ProvisionedBrowsers.Chromium, transcript: false, RunOptions.Default, headed)))
            .IsEqualTo($"{own} | {language}");

        await Assert.That(argumentsOf(BrowserConfiguration.ForSession(session, headed: false, ProvisionedBrowsers.Chromium, transcript: false, RunOptions.Default)))
            .IsEqualTo($"{own} | {language}");

        await Assert.That(argumentsOf(BrowserConfiguration.ForSession(session, headed: false, ProvisionedBrowsers.Firefox, transcript: false, RunOptions.Default, headed)))
            .IsNull();
    }

    /// <summary>
    /// A kept answer is used for the build it was asked of and for no other: one
    /// whose executable has changed since is asked again.
    /// </summary>
    /// <remarks>
    /// <b>No browser starts here.</b> The executable is a file of the arm's own that
    /// is no program at all, so an ask that should not happen is visible as a failed
    /// start and a <see langword="null"/>.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AKeptAnswerIsUsedForTheBuildItWasAskedOfAndNoOther()
    {
        var revision = Path.Combine(await ScratchRoot.PathAsync(), $"chromium-ua-{Guid.NewGuid():N}");
        var executable = Path.Combine(revision, "chrome-win64", "chrome.exe");

        _ = Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        await File.WriteAllTextAsync(executable, "not a program");

        var headed = HeadedUserAgent.Headed(Hidden)!;
        var cache = HeadedUserAgent.CacheFileFor(executable);

        await Assert.That(cache).IsEqualTo(Path.Combine(revision, HeadedUserAgent.CacheFileName));

        await File.WriteAllTextAsync(cache, $"{HeadedUserAgent.StampOf(executable)}\n{headed}\n");

        await Assert.That(await HeadedUserAgent.ForAsync(executable, revision, NullLogger.Instance, CancellationToken.None)).IsEqualTo(headed);

        // A different build: the kept answer no longer matches, and the ask that
        // follows meets a file that is no program.
        await File.AppendAllTextAsync(executable, " any more");

        await Assert.That(await HeadedUserAgent.ForAsync(executable, revision, NullLogger.Instance, CancellationToken.None)).IsNull();
    }

    /// <summary>
    /// An ask that ran out of time is not held against the browser: the next hidden launch
    /// asks again, and gets the answer.
    /// </summary>
    /// <remarks>
    /// <b>The defect</b>: the first slow moment cost every hidden session its user agent until
    /// the background ended, which can be weeks, because a build an ask had failed for was not
    /// asked again. Watched red against that. The browser is a stand-in
    /// (<c>UserAgentStandIn</c>) that answers once the arm gives it something to say.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnAskThatRanOutOfTimeIsAskedAgainByTheNextLaunch()
    {
        using var scratch = await ScratchDirectory.CreateAsync("ua-slow");
        var standIn = await ProbeImage.CopyIntoAsync(Path.Combine(scratch.Path, "chromium", "chrome-win64"));

        await Assert.That(await HeadedUserAgent.ForAsync(standIn, scratch.Path, NullLogger.Instance, CancellationToken.None, TimeSpan.FromMilliseconds(200))).IsNull();

        await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(standIn)!, "answer.txt"), Hidden);

        await Assert.That(await HeadedUserAgent.ForAsync(standIn, scratch.Path, NullLogger.Instance, CancellationToken.None, TestDefaults.ProcessHang))
            .IsEqualTo(HeadedUserAgent.Headed(Hidden));
    }

    /// <summary>
    /// An ask that could not start, and one that ended without a user agent, are not held
    /// against the browser either: the next hidden launch asks again, and gets the answer.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> The repair of 2026-12-26 covered an ask that ran out of time and
    /// nothing else, so a virus scanner that held the new <c>chrome.exe</c> for the one second it
    /// was asked in still gave every later hidden session the name HeadlessChrome. The program
    /// that does not start has the stand-in's own length and time, so both asks are of the same
    /// build, which the arm checks.
    /// </remarks>
    /// <param name="starts">Whether the first ask starts and ends without an answer, or does not start.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AnAskThatFailedOnceIsAskedAgainByTheNextLaunch(bool starts)
    {
        using var scratch = await ScratchDirectory.CreateAsync("ua-failed-once");
        using var log = new CapturingLoggerProvider();
        using var loggers = LoggerFactory.Create(builder => builder.AddProvider(log));
        var logger = loggers.CreateLogger("ua-failed-once");
        var standIn = await ProbeImage.CopyIntoAsync(Path.Combine(scratch.Path, "chromium", "chrome-win64"));
        var answer = Path.Combine(Path.GetDirectoryName(standIn)!, "answer.txt");
        var stamp = HeadedUserAgent.StampOf(standIn);
        var program = await File.ReadAllBytesAsync(standIn);
        var written = File.GetLastWriteTimeUtc(standIn);

        await File.WriteAllTextAsync(answer, starts ? string.Empty : Hidden);

        if (!starts)
        {
            await File.WriteAllBytesAsync(standIn, new byte[program.Length]);
            File.SetLastWriteTimeUtc(standIn, written);
        }

        await Assert.That(await HeadedUserAgent.ForAsync(standIn, scratch.Path, logger, CancellationToken.None, TestDefaults.ProcessHang)).IsNull();
        await Assert.That(log.Records.Count(record => record.Message.Contains(starts ? "could not read one from its answer" : "for its user agent failed", StringComparison.Ordinal))).IsEqualTo(1);

        await File.WriteAllTextAsync(answer, Hidden);

        if (!starts)
        {
            await File.WriteAllBytesAsync(standIn, program);
            File.SetLastWriteTimeUtc(standIn, written);
        }

        await Assert.That(HeadedUserAgent.StampOf(standIn)).IsEqualTo(stamp);
        await Assert.That(await HeadedUserAgent.ForAsync(standIn, scratch.Path, logger, CancellationToken.None, TestDefaults.ProcessHang))
            .IsEqualTo(HeadedUserAgent.Headed(Hidden))
            .Because("one failed ask was held against the browser");
    }

    /// <summary>
    /// A browser that hangs on the ask every time is given up on after the third in a row, so
    /// it does not cost every hidden launch the bound for as long as the background runs.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ABrowserThatHangsOnEveryAskIsGivenUpOn()
    {
        using var scratch = await ScratchDirectory.CreateAsync("ua-hangs");
        using var log = new CapturingLoggerProvider();
        using var loggers = LoggerFactory.Create(builder => builder.AddProvider(log));
        var logger = loggers.CreateLogger("ua-hangs");
        var standIn = await ProbeImage.CopyIntoAsync(Path.Combine(scratch.Path, "chromium", "chrome-win64"));

        for (var launch = 0; launch < HeadedUserAgent.FailedAsksInARow + 1; launch++)
        {
            await Assert.That(await HeadedUserAgent.ForAsync(standIn, scratch.Path, logger, CancellationToken.None, TimeSpan.FromMilliseconds(200))).IsNull();
        }

        await Assert.That(log.Records.Count(record => record.Message.Contains("asks again", StringComparison.Ordinal))).IsEqualTo(HeadedUserAgent.FailedAsksInARow - 1);
        await Assert.That(log.Records.Count(record => record.Message.Contains("not asked again", StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(log.Records.Count(record => record.Message.Contains("did not finish in", StringComparison.Ordinal))).IsEqualTo(HeadedUserAgent.FailedAsksInARow);
    }

    /// <summary>
    /// Launches that come while the browser is being asked wait for that ask and take what it
    /// gave: they do not ask one after the other.
    /// </summary>
    /// <remarks>
    /// An ask may take <see cref="HeadedUserAgent.AskBound"/>, two minutes, and Codex gives a
    /// call five, so three sessions opened at once on a browser that never answers would have
    /// the last one given up. Watched red against launches that each asked.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task LaunchesThatWaitForAnAskTakeItsOutcome()
    {
        using var scratch = await ScratchDirectory.CreateAsync("ua-together");
        using var log = new CapturingLoggerProvider();
        using var loggers = LoggerFactory.Create(builder => builder.AddProvider(log));
        var logger = loggers.CreateLogger("ua-together");
        var standIn = await ProbeImage.CopyIntoAsync(Path.Combine(scratch.Path, "chromium", "chrome-win64"));

        // Each has read the count of asks before the call that starts it returns, so all three
        // are there before the first ask can end.
        var launches = Enumerable.Range(0, 3)
            .Select(_ => HeadedUserAgent.ForAsync(standIn, scratch.Path, logger, CancellationToken.None, TimeSpan.FromMilliseconds(500)))
            .ToArray();

        foreach (var launch in launches)
        {
            await Assert.That(await launch).IsNull();
        }

        await Assert.That(log.Records.Count(record => record.Message.Contains("did not finish in", StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(log.Records.Count(record => record.Message.Contains("this launch waited for it", StringComparison.Ordinal))).IsEqualTo(2);
    }

    /// <summary>
    /// Against a <b>real</b> Chromium: a hidden session's requests and its pages
    /// carry the headed user agent of the provisioned build, and the default client
    /// hints still name that build.
    /// </summary>
    /// <remarks>
    /// <b>Planted red against the tree before <see cref="HeadedUserAgent"/></b>: the
    /// server read <c>HeadlessChrome/155.0.0.0</c>.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AgainstARealChromiumAHiddenSessionSendsTheHeadedUserAgent()
    {
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        using var site = LoopbackSite.Start();

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, realSessionChildren: true);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "hidden-user-agent");
        var major = BrowserAiPaths.BrowserVersionOf(ProvisionedBrowsers.Chromium).Split('.')[0];

        var opened = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a hidden session whose user agent the suite reads",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

        var navigated = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            [SessionToolSurface.SessionParameter] = directory,
            [SessionToolSurface.WhyParameter] = "the suite opening a page that records what it was sent",
            ["url"] = site.Url("user-agent"),
        });

        await Assert.That((bool?)navigated["isError"]).IsNotEqualTo(true).Because(TextOf(navigated));

        var (_, headers) = site.Requests.Last(entry => entry.Name == "user-agent");
        var sent = headers["User-Agent"];

        await Assert.That(sent).DoesNotContain(HeadedUserAgent.HeadlessProduct);
        await Assert.That(sent).Contains($" Chrome/{major}.");
        await Assert.That(headers["Sec-CH-UA"]).Contains($"v=\"{major}\"");

        var read = await CallAsync(rig, "browser_evaluate", new JsonObject
        {
            [SessionToolSurface.SessionParameter] = directory,
            [SessionToolSurface.WhyParameter] = "the suite reading what the page itself sees",
            ["function"] = "() => navigator.userAgent",
        });

        await Assert.That(TextOf(read)).Contains(sent);
    }

    /// <summary>
    /// What a hidden launch sends when its browser cannot be asked is Playwright's own user agent
    /// for a Chromium on a desktop computer, with the version cut as Chromium cuts it, and it
    /// names the Chromium this build provisions.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheExpectedUserAgentIsPlaywrightsForADesktopWithItsVersionCut()
    {
        var major = BrowserAiPaths.BrowserVersionOf(ProvisionedBrowsers.Chromium).Split('.')[0];

        await Assert.That(HeadedUserAgent.Expected())
            .IsEqualTo($"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{major}.0.0.0 Safari/537.36");

        // Cut already, a hidden one, a Firefox string, and a version that is none.
        await Assert.That(HeadedUserAgent.Reduced(HeadedUserAgent.Expected()!)).IsEqualTo(HeadedUserAgent.Expected());
        await Assert.That(HeadedUserAgent.Reduced(Hidden)).IsNull();
        await Assert.That(HeadedUserAgent.Reduced("Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:156.0) Gecko/20100101 Firefox/156.0")).IsNull();
        await Assert.That(HeadedUserAgent.Reduced("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/next.0 Safari/537.36")).IsNull();
        await Assert.That(HeadedUserAgent.Reduced("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/160.0.8195.19")).IsNull();
    }

    /// <summary>
    /// A hidden session opened while its Chromium is still being downloaded, and one whose
    /// Chromium cannot be asked, starts it with the user agent a visible one is expected to send,
    /// and never with the browser's own, which names HeadlessChrome.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-12-28.</b> The browser server reads its configuration once, when the session
    /// opens, so what is written then is what the first browser runs with, however long the
    /// download takes. The first session on every new PC is opened that way, and so is the first
    /// after an update that brings another Chromium.
    /// </para>
    /// <para>
    /// Without <c>HeadedUserAgent.Expected()</c> in <c>SessionManager.HiddenUserAgentAsync</c> the
    /// launch carries no <c>--user-agent</c> at all.
    /// </para>
    /// </remarks>
    /// <param name="installed">Whether the browser counts as installed; its program is no file in the rig, so it cannot be asked.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AHiddenSessionWhoseChromiumCannotBeAskedSendsTheExpectedUserAgent(bool installed)
    {
        var neverReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            installer: installed ? null : (_, root) => FakeInstaller.SucceedingWhenReleased(
                Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName),
                neverReleased.Task),
            opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var opened = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = Path.Combine(sessions.Root, "cannot-be-asked"),
            ["purpose"] = "a hidden session whose browser cannot be asked for its user agent",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

        var launched = sessions.Launches.Single().Arguments.ToList();
        var config = JsonNode.Parse(await File.ReadAllTextAsync(launched[launched.IndexOf("--config") + 1]))!;
        var switches = config["browser"]!["launchOptions"]!["args"]!.AsArray()
            .Select(node => (string)node!)
            .Where(argument => argument.StartsWith(HeadedUserAgent.Switch, StringComparison.Ordinal))
            .ToArray();

        await Assert.That(switches).IsEquivalentTo([$"{HeadedUserAgent.Switch}{HeadedUserAgent.Expected()}"]);
    }

    /// <summary>
    /// Against a <b>real</b> Chromium: what a hidden launch sends when the browser cannot be asked
    /// is what the browser says when it can.
    /// </summary>
    /// <remarks>
    /// <b>The one arm that can tell</b> that a Chromium words its user agent in another way than
    /// Playwright's list and its cut version do. Red then, and the fall-back needs another look.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AgainstARealChromiumTheExpectedUserAgentIsTheOneItSends()
    {
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        var asked = await HeadedUserAgent.ForAsync(BrowserAiPaths.ExpectedChromiumExecutable, await ScratchRoot.PathAsync(), NullLogger.Instance, CancellationToken.None);

        await Assert.That(asked).IsNotNull().Because("the provisioned Chromium has to answer for this arm to compare anything");
        await Assert.That(HeadedUserAgent.Expected()).IsEqualTo(asked);
    }

    private static async Task<JsonObject> CallAsync(McpTestHarness rig, string tool, JsonObject arguments) =>
        await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        });

    private static string TextOf(JsonObject result) =>
        string.Concat((result["content"]?.AsArray() ?? [])
            .Select(block => (string?)block?["text"] ?? string.Empty));
}
