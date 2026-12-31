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
/// A hidden Chromium sends the same user agent as a visible one of the same build. Without
/// this it would name <c>HeadlessChrome</c>, which sites can refuse. Every test but the ones
/// against a real Chromium uses a stand-in or no browser.
/// </summary>
internal sealed class HeadedUserAgentTests
{
    /// <summary>What Chrome for Testing 155 sends when it is hidden. An input for the tests, not an expectation.</summary>
    private const string Hidden = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) HeadlessChrome/155.0.0.0 Safari/537.36";

    /// <summary>Anything that is not a hidden Chromium's user agent gives none.</summary>
    [Test]
    public async Task TheHeadedUserAgentIsTheHiddenOneWithItsOneProductTokenReplaced()
    {
        await Assert.That(HeadedUserAgent.Headed(Hidden))
            .IsEqualTo("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/155.0.0.0 Safari/537.36");

        // Already headed, a Firefox one, two product names, a quote, and nothing.
        await Assert.That(HeadedUserAgent.Headed(HeadedUserAgent.Headed(Hidden))).IsNull();
        await Assert.That(HeadedUserAgent.Headed("Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:156.0) Gecko/20100101 Firefox/156.0")).IsNull();
        await Assert.That(HeadedUserAgent.Headed(Hidden + " HeadlessChrome/1.0")).IsNull();
        await Assert.That(HeadedUserAgent.Headed(Hidden + " \"")).IsNull();
        await Assert.That(HeadedUserAgent.Headed(null)).IsNull();
        await Assert.That(HeadedUserAgent.Headed(string.Empty)).IsNull();
    }

    [Test]
    public async Task TheAnswerIsTheBodyOfThePageTheBrowserDumped()
    {
        var dumped = $"<html><head><title>ua</title><script>document.write(navigator.userAgent)</script></head><body>{Hidden}</body></html>\n";

        await Assert.That(HeadedUserAgent.BodyOf(dumped)).IsEqualTo(Hidden);
        await Assert.That(HeadedUserAgent.BodyOf("<html><head></head></html>")).IsNull();
        await Assert.That(HeadedUserAgent.BodyOf(string.Empty)).IsNull();
    }

    /// <summary>The switch stands after BrowserAI's own arguments. A visible Chromium and a Firefox get none.</summary>
    [Test]
    public async Task OnlyAHiddenChromiumConfigCarriesTheSwitch()
    {
        var session = SessionPath.For(Path.Combine(await ScratchRoot.PathAsync(), $"ua-config-{Guid.NewGuid():N}"));
        var headed = HeadedUserAgent.Headed(Hidden)!;

        // Joined, so that the order is compared too.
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
    /// The executable here is a file that is no program, so an ask that should not happen shows
    /// up as a failed start and a <see langword="null"/>.
    /// </summary>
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

        // Another build: the kept answer does not fit, and the ask meets a file that is no program.
        await File.AppendAllTextAsync(executable, " any more");

        await Assert.That(await HeadedUserAgent.ForAsync(executable, revision, NullLogger.Instance, CancellationToken.None)).IsNull();
    }

    /// <summary>
    /// The background can run for weeks. If one slow ask counted as the browser's answer, every
    /// hidden session until its end would name <c>HeadlessChrome</c>.
    /// </summary>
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
    /// The same for an ask that could not start, for example because a virus scanner held the new
    /// file, and for one that ended without an answer. The file that does not start has the
    /// stand-in's length and time, so that both asks are of the same build.
    /// </summary>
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
            await overwriteAsync(new byte[program.Length]);
        }

        await Assert.That(await HeadedUserAgent.ForAsync(standIn, scratch.Path, logger, CancellationToken.None, TestDefaults.ProcessHang)).IsNull();
        await Assert.That(log.Records.Count(record => record.Message.Contains(starts ? "could not read one from its answer" : "for its user agent failed", StringComparison.Ordinal))).IsEqualTo(1);

        await File.WriteAllTextAsync(answer, Hidden);

        if (!starts)
        {
            await overwriteAsync(program);
        }

        await Assert.That(HeadedUserAgent.StampOf(standIn)).IsEqualTo(stamp);
        await Assert.That(await HeadedUserAgent.ForAsync(standIn, scratch.Path, logger, CancellationToken.None, TestDefaults.ProcessHang))
            .IsEqualTo(HeadedUserAgent.Headed(Hidden))
            .Because("one failed ask was held against the browser");

        // The start is tried once, and a virus scanner that has the new file open would refuse it.
        async Task overwriteAsync(byte[] bytes)
        {
            await using (var file = await TestFiles.OpenAloneAsync(standIn, FileAccess.Write))
            {
                await file.WriteAsync(bytes);
            }

            File.SetLastWriteTimeUtc(standIn, written);
            await TestFiles.WaitUntilOthersLetGoAsync(standIn);
        }
    }

    /// <summary>
    /// Three failed asks in a row are the last, so that a browser that always hangs does not slow
    /// every hidden launch.
    /// </summary>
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
    /// Launches that come during an ask wait for it and take its result. One after the other,
    /// several asks of <see cref="HeadedUserAgent.AskBound"/> could outlast the time an AI app
    /// gives a call.
    /// </summary>
    [Test]
    public async Task LaunchesThatWaitForAnAskTakeItsOutcome()
    {
        using var scratch = await ScratchDirectory.CreateAsync("ua-together");
        using var log = new CapturingLoggerProvider();
        using var loggers = LoggerFactory.Create(builder => builder.AddProvider(log));
        var logger = loggers.CreateLogger("ua-together");
        var standIn = await ProbeImage.CopyIntoAsync(Path.Combine(scratch.Path, "chromium", "chrome-win64"));

        var launches = Enumerable.Range(0, 3)
            .Select(_ => HeadedUserAgent.ForAsync(standIn, scratch.Path, logger, CancellationToken.None, TestDefaults.ProcessHang))
            .ToArray();

        // Each launch has joined by now, and the one ask ends only when this is there: an answer that is no user agent.
        await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(standIn)!, "answer.txt"), string.Empty);

        foreach (var launch in launches)
        {
            await Assert.That(await launch).IsNull();
        }

        await Assert.That(log.Records.Count(record => record.Message.Contains("could not read one from its answer", StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(log.Records.Count(record => record.Message.Contains("this launch waited for it", StringComparison.Ordinal))).IsEqualTo(2);
    }

    /// <summary>What a page and its server see, with a real Chromium. The client hints name the same build.</summary>
    [Test]
    [Property("Ring", "Browser")]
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
    /// The user agent for when the browser cannot be asked: Playwright's for a desktop Chromium,
    /// with the version shortened as Chromium does it.
    /// </summary>
    [Test]
    public async Task TheExpectedUserAgentIsPlaywrightsForADesktopWithItsVersionCut()
    {
        var major = BrowserAiPaths.BrowserVersionOf(ProvisionedBrowsers.Chromium).Split('.')[0];

        await Assert.That(HeadedUserAgent.Expected())
            .IsEqualTo($"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{major}.0.0.0 Safari/537.36");

        // Already shortened, a hidden one, a Firefox one, a version that is no number, and one
        // without the rest.
        await Assert.That(HeadedUserAgent.Reduced(HeadedUserAgent.Expected()!)).IsEqualTo(HeadedUserAgent.Expected());
        await Assert.That(HeadedUserAgent.Reduced(Hidden)).IsNull();
        await Assert.That(HeadedUserAgent.Reduced("Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:156.0) Gecko/20100101 Firefox/156.0")).IsNull();
        await Assert.That(HeadedUserAgent.Reduced("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/next.0 Safari/537.36")).IsNull();
        await Assert.That(HeadedUserAgent.Reduced("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/160.0.8195.19")).IsNull();
    }

    /// <summary>
    /// The browser server reads its config once, when the session opens. On a new PC, and after an
    /// update with another Chromium, that is before the browser is there, so what is written then
    /// has to be right.
    /// </summary>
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
    /// Only this test sees that a new Chromium words its user agent in another way than what
    /// BrowserAI expects. When it fails, <see cref="HeadedUserAgent.Expected"/> needs a new look.
    /// </summary>
    [Test]
    [Property("Ring", "Browser")]
    public async Task AgainstARealChromiumTheExpectedUserAgentIsTheOneItSends()
    {
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        using var log = new CapturingLoggerProvider();

        var asked = await HeadedUserAgent.ForAsync(BrowserAiPaths.ExpectedChromiumExecutable, await ScratchRoot.PathAsync(), log.CreateLogger("ua-real"), CancellationToken.None, TestDefaults.ProcessHang);

        await Assert.That(asked).IsNotNull()
            .Because($"the provisioned Chromium has to answer for this arm to compare anything; the log says: {string.Join(" | ", log.Records.Select(static record => $"{record.Message} {record.Exception?.Message}"))}");
        await Assert.That(HeadedUserAgent.Expected()).IsEqualTo(asked);
    }
}
