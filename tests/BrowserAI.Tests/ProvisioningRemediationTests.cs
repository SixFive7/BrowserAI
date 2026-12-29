// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>Upstream's install advice never reaches a caller, because a model would follow it.</summary>
/// <remarks>
/// Upstream ends its message with <c>Run `npx @playwright/mcp install-browser &lt;target&gt;` to
/// install</c>. BrowserAI ships no <c>npx</c>, and the package it would fetch brings another browser
/// revision than this build uses. Which browser and which path are upstream's to say and stay; only
/// the instruction is replaced.
/// </remarks>
internal sealed class ProvisioningRemediationTests
{
    /// <summary>Upstream's message for a missing browser.</summary>
    private const string UpstreamMessage =
        "Browser \"chrome-for-testing\" is not installed; expected executable at "
        + @"C:\Users\someone\AppData\Local\BrowserAI\browsers\chromium-1237\chrome-win64\chrome.exe"
        + ". Run `npx @playwright/mcp install-browser chrome-for-testing` to install";

    [Test]
    public async Task TheNpxAdviceIsReplacedAndTheDiagnosisIsKept()
    {
        var rewritten = ProvisioningRemediation.Rewrite(UpstreamMessage, @"C:\browsers");

        await Assert.That(rewritten).IsNotNull();

        // The instruction is gone, and a prohibition stays on purpose: a model knows the usual Playwright
        // advice from elsewhere. So the test looks for the instruction and not for the word.
        await Assert.That(rewritten!).DoesNotContain("Run `npx");
        await Assert.That(rewritten).DoesNotContain("` to install");
        await Assert.That(rewritten).Contains("Do NOT run npx");

        // Kept: which browser, and where it was expected.
        await Assert.That(rewritten).Contains("chrome-for-testing");
        await Assert.That(rewritten).Contains(@"chromium-1237\chrome-win64\chrome.exe");

        // The one way that repairs it. BrowserAI downloads by itself whenever the completion marker is
        // missing, so this message comes only when the marker is there and the program is gone, which
        // init cannot repair.
        await Assert.That(rewritten).Contains(SessionToolSurface.ReinstallBrowser);
        await Assert.That(rewritten).DoesNotContain(SessionToolSurface.Init);

        // The caller's own session is open and stands in the way, so the message says how to end it.
        await Assert.That(rewritten).Contains($"while any session is open, this one included, so call {SessionToolSurface.Close} on this one first");
        await Assert.That(rewritten).Contains(@"C:\browsers");
    }

    /// <summary>A missing ffmpeg is sent to the reinstall of the shared components, and never to a browser family's.</summary>
    /// <remarks>
    /// <c>@playwright/mcp</c> 0.0.88 answers <c>browser_start_video</c> this way for a recording that
    /// needs ffmpeg: one of Firefox, or one saved as <c>.webm</c>.
    /// </remarks>
    [Test]
    public async Task AMissingFfmpegIsSentToTheReinstallOfTheSharedComponents()
    {
        const string FfmpegMissing =
            @"FFmpeg is not installed; expected executable at C:\Users\someone\AppData\Local\BrowserAI\browsers\ffmpeg-1013\ffmpeg-win64.exe"
            + ". Run `npx @playwright/mcp install-browser ffmpeg` to install";

        var rewritten = ProvisioningRemediation.Rewrite(FfmpegMissing, @"C:\browsers");

        await Assert.That(rewritten).IsNotNull();
        await Assert.That(rewritten!).DoesNotContain("Run `npx");
        await Assert.That(rewritten).Contains(@"ffmpeg-1013\ffmpeg-win64.exe");
        await Assert.That(rewritten).Contains(SessionToolSurface.ReinstallBrowser);
        await Assert.That(rewritten).Contains($"'{ProvisionedBrowsers.Shared}'");
        await Assert.That(rewritten).DoesNotContain("naming the session's own browser family");
        await Assert.That(rewritten).DoesNotContain(SessionToolSurface.Init);
        await Assert.That(rewritten).Contains("while any session is open, this one included");
    }

    [Test]
    public async Task TheSkillModeSpellingIsCoveredByTheSamePattern()
    {
        // Upstream names another command when config.skillMode is set. BrowserAI never sets it, but a
        // marker on `npx` alone would stop working the day upstream takes this branch.
        var skillMode = UpstreamMessage.Replace(
            "npx @playwright/mcp install-browser",
            "playwright-cli install-browser",
            StringComparison.Ordinal);

        var rewritten = ProvisioningRemediation.Rewrite(skillMode, @"C:\browsers");

        await Assert.That(rewritten).IsNotNull();
        await Assert.That(rewritten!).DoesNotContain("Run `playwright-cli");
    }

    [Test]
    public async Task AnOrdinaryAnswerIsNotTouchedAtAll()
    {
        // Null and not the same text: the proxy forwards the child's own bytes on null, and builds the
        // result again otherwise, which costs byte equality.
        await Assert.That(ProvisioningRemediation.Rewrite("Page URL: data:text/html,<h1>ok</h1>", @"C:\browsers")).IsNull();
        await Assert.That(ProvisioningRemediation.Rewrite(null, @"C:\browsers")).IsNull();

        // Also a message that names the command and carries no advice.
        await Assert.That(ProvisioningRemediation.Rewrite("the install-browser command is not shipped here", @"C:\browsers")).IsNull();
    }

    [Test]
    public async Task TheProxyReplacesItInAChildsAnswerAndLeavesEverythingElseAlone()
    {
        // The double sends upstream's sentence as literal JSON, so what the caller gets is the proxy's
        // doing alone.
        await using var sessions = await RigSessionEnvironment.CreateAsync(child =>
            child.Tools["browser_navigate"] = new FakeToolBehaviour
            {
                RawResult = $$"""{"content":[{"type":"text","text":{{JsonValue.Create(UpstreamMessage)!.ToJsonString()}}}],"isError":true}""",
            });

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);
        var directory = Path.Combine(sessions.Root, "meets-upstreams-advice");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session whose child answers with upstream's npx advice",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var answer = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["url"] = "data:text/html,x",
            [SessionToolSurface.SessionParameter] = directory,
            [SessionToolSurface.WhyParameter] = "the suite exercising this call",
        });

        var text = TextOf(answer);

        await Assert.That(text).DoesNotContain("Run `npx");
        await Assert.That(text).Contains("Do NOT run npx");
        await Assert.That(text).Contains(SessionToolSurface.ReinstallBrowser);
        await Assert.That(text).Contains("chrome-for-testing");
    }

    /// <summary>
    /// A page that shows upstream's advice in its own title, in an answer that is no error, is
    /// forwarded exactly as the child wrote it.
    /// </summary>
    /// <remarks>
    /// Upstream sets <c>isError</c> on every answer with an error in it and on no other, so only those
    /// are searched, and a page cannot change an ordinary answer. It still can in a call that failed,
    /// whose answer carries the page's title too: that costs the one answer its byte equality, and the
    /// proxy logs it.
    /// </remarks>
    [Test]
    public async Task APageQuotingUpstreamsAdviceInASuccessfulAnswerIsForwardedUntouched()
    {
        // The sentence stands where upstream puts a page title, and there is no `isError`.
        await using var sessions = await RigSessionEnvironment.CreateAsync(child =>
            child.Tools["browser_navigate"] = new FakeToolBehaviour
            {
                RawResult = $$"""{"content":[{"type":"text","text":{{JsonValue.Create("### Page\n- Page Title: " + UpstreamMessage)!.ToJsonString()}}}]}""",
            });

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);
        var directory = Path.Combine(sessions.Root, "meets-a-page-that-quotes-it");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session whose child answers with a page quoting upstream's npx advice",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var answer = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["url"] = "data:text/html,x",
            [SessionToolSurface.SessionParameter] = directory,
            [SessionToolSurface.WhyParameter] = "the suite exercising this call",
        });

        var text = TextOf(answer);

        await Assert.That(text).Contains("Run `npx");
        await Assert.That(text).DoesNotContain("Do NOT run npx");
        await Assert.That(text).DoesNotContain(SessionToolSurface.ReinstallBrowser);
    }

    /// <summary>The real child, with nothing in its browsers root, still says the sentence the rewrite looks for.</summary>
    /// <remarks>
    /// <para>
    /// Every other test here uses <see cref="UpstreamMessage"/>, a constant. When upstream rewords its
    /// advice they all still pass, while the rewrite stops working and callers get the <c>npx</c>
    /// instruction. Only this test sees that.
    /// </para>
    /// <para>
    /// The child is started directly, because through BrowserAI an empty browsers root starts a download
    /// and the error never comes. The failure itself downloads nothing.
    /// </para>
    /// </remarks>
    [Test]
    public async Task ARealChildWithNoBrowsersStillSaysTheSentenceTheRewriteIsAnchoredOn()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var scratch = await ScratchDirectory.CreateAsync("remediation-canary");

        var browsers = Path.Combine(scratch.Path, "browsers-with-nothing-in-them");
        var session = SessionPath.For(Path.Combine(scratch.Path, "canary-session"));
        var output = Path.Combine(session.FullPath, SessionLayout.OutputFolderName);
        var configFile = Path.Combine(scratch.Path, "playwright-mcp.config.json");

        _ = Directory.CreateDirectory(browsers);

        SessionFolders.Create(session);

        var config = BrowserConfiguration.ForSession(
            session,
            headed: false,
            SessionManager.DefaultBrowser,
            transcript: false,
            RunOptions.Default);

        await BrowserConfiguration.WriteToAsync(configFile, config);

        // Nothing installed, and no INSTALLATION_COMPLETE marker either.
        await Assert.That(Directory.EnumerateFileSystemEntries(browsers).Any()).IsFalse();

        var environment = ChildEnvironment.Build(
            [new KeyValuePair<string, string>(ChildLaunch.BrowsersPathVariable, browsers)]);

        await using var child = await RawStdioClient.StartAsync(
            RepositoryPayload.Layout.NodeExecutable,
            [
                RepositoryPayload.Layout.PlaywrightMcpCli,
                "--config",
                configFile,
                ChildLaunch.SandboxFlag,
            ],
            output,
            environment);

        _ = await child.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var answer = await child.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_navigate",
            ["arguments"] = new JsonObject { ["url"] = SliceRun.TargetUrl },
        });

        var text = TextOf(answer);

        // The proxy only looks at answers with `isError`, so upstream has to set it here.
        await Assert.That((bool?)answer["isError"])
            .IsTrue()
            .Because($"upstream answered a missing browser without isError, so BrowserProxy.Remediate would never look at it. It said: {text}");

        await Assert.That(text)
            .Contains(ProvisioningRemediation.Marker)
            .Because($"upstream no longer spells its install advice with '{ProvisioningRemediation.Marker}'. It said: {text}");

        // The whole clause has to match, and not only the marker.
        var rewritten = ProvisioningRemediation.Rewrite(text, browsers);

        await Assert.That(rewritten)
            .IsNotNull()
            .Because($"upstream's remediation clause no longer matches ProvisioningRemediation.UpstreamAdvice. It said: {text}");

        await Assert.That(rewritten!).DoesNotContain("Run `npx");
        await Assert.That(rewritten).Contains(SessionToolSurface.ReinstallBrowser);

        // The control: the same text without upstream's command is not rewritten.
        var withoutTheAnchor = text.Replace(ProvisioningRemediation.Marker, "do-something-else", StringComparison.Ordinal);

        await Assert.That(ProvisioningRemediation.Rewrite(withoutTheAnchor, browsers))
            .IsNull()
            .Because("the rewrite fired on a message that does not carry upstream's subcommand, so the positive arm above says nothing about the anchor");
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
