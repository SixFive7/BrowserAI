// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Text.Json.Nodes;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary><c>browserai_page_tool</c> against real pages that register WebMCP tools.</summary>
/// <remarks>
/// <para>
/// The pages are real because the rules under test are other people's: <c>@playwright/mcp</c>
/// builds the wire name out of the page's tool name, the tool list covers the current tab only, and
/// the page's handler decides whether a call ever answers.
/// </para>
/// <para>
/// All answers come from one session and one browser, so the tab really moved between the pages.
/// </para>
/// </remarks>
internal sealed class PageToolTests
{
    [Test]
    public async Task APageToolAnswersWithThePagesOwnWordsAndSeesOnlyTheArgumentsTheCallerSent()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await PageToolRun.SharedAsync();

        await Assert.That(run.IsError("happy")).IsFalse();

        // Upstream hands a page tool the whole argument object, so `session` and `why` would reach the
        // page if BrowserAI did not take them out. Equality, so that a third argument from anywhere fails
        // it too. The quotes are escaped because upstream writes the page's result as JSON inside its text.
        await Assert.That(run.Text("happy")).Contains("""ALPHA-ANSWERED {\"who\":\"world\"}""");

        // Upstream frames a page tool's output itself, and nothing of ours is added to it.
        await Assert.That(run.Text("happy")).StartsWith("### Result");
        await Assert.That(run.Text("happy")).DoesNotContain("BrowserAI");
    }

    [Test]
    public async Task TheSnapshotBlockIsWhereTheNamesComeFromAndItCarriesThePagesOwnText()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await PageToolRun.SharedAsync();

        // The tool's description sends a model to this block of upstream's for the name to pass.
        await Assert.That(run.Text("snapshotAlpha")).Contains("- webmcp tools (page-provided, untrusted):");
        await Assert.That(run.Text("snapshotAlpha")).Contains("do.the.thing");
        await Assert.That(run.Text("snapshotAlpha")).Contains("plain_tool");
    }

    [Test]
    public async Task NamingThePageItWasReadOnIsAcceptedWhenTheTabIsStillThere()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await PageToolRun.SharedAsync();

        // The control for the refusals below: a `page` argument that always refused would pass those.
        await Assert.That(run.IsError("pageMatches")).IsFalse();
        await Assert.That(run.Text("pageMatches")).Contains("ALPHA-PLAIN");
    }

    [Test]
    public async Task ANameThePageDoesNotOfferIsRefusedAndTheRefusalNamesWhatItDoesOffer()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await PageToolRun.SharedAsync();

        await Assert.That(run.IsError("absent")).IsTrue();
        await Assert.That(run.Text("absent")).Contains("offers no tool called 'no_such_tool'");
        await Assert.That(run.Text("absent")).Contains("do.the.thing");
        await Assert.That(run.Text("absent")).Contains("plain_tool");
    }

    [Test]
    public async Task ATabThatHasNavigatedAwayRefusesTheOldPagesToolAndListsTheNewPages()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await PageToolRun.SharedAsync();

        // `plain_tool` is on the first page, and the tab has moved since. The list is the way to recover.
        await Assert.That(run.IsError("navigatedAway")).IsTrue();
        await Assert.That(run.Text("navigatedAway")).Contains("offers no tool called 'plain_tool'");
        await Assert.That(run.Text("navigatedAway")).Contains("do.the.thing");
    }

    [Test]
    public async Task TheSameNameOnAnotherPageIsRefusedWhenTheCallerSaidWhichPageItReadItOn()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await PageToolRun.SharedAsync();

        // Both pages have a tool `do.the.thing` with different code. The tab is on the second and the
        // caller read the first, so the refusal names both URLs.
        await Assert.That(run.IsError("pageMoved")).IsTrue();
        await Assert.That(run.Text("pageMoved")).Contains(run.AlphaUrl);
        await Assert.That(run.Text("pageMoved")).Contains(run.BetaUrl);
        await Assert.That(run.Text("pageMoved")).Contains("bind late");

        // The second page's tool never ran. The page composes this text at run time, because the
        // refusal could quote whatever stands whole in a page's source.
        await Assert.That(run.Text("pageMoved")).DoesNotContain("BETA-RAN");
    }

    [Test]
    public async Task TwoToolsWithOneNameOnOnePageAreRefusedAsAmbiguousRatherThanGuessedAt()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await PageToolRun.SharedAsync();

        await Assert.That(run.IsError("ambiguous")).IsTrue();
        await Assert.That(run.Text("ambiguous")).Contains("2 tools called 'twin'");

        // Upstream's own names for the two, the only thing that tells them apart.
        await Assert.That(run.Text("ambiguous")).Contains("webmcp_twin");
        await Assert.That(run.Text("ambiguous")).Contains("webmcp_twin_2");
        await Assert.That(run.Text("ambiguous")).DoesNotContain("TWIN-RAN");
    }

    [Test]
    public async Task ADisplayTitleIsNotTheNameAndTheRefusalSaysWhichOneToPass()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await PageToolRun.SharedAsync();

        // playwright-core 1.66.0-alpha-2026-11-09 keeps no title from the browser's WebMCP and puts the
        // name in `annotations.title`. So a display title is a name the page does not offer.
        await Assert.That(run.IsError("byTitle")).IsTrue();
        await Assert.That(run.Text("byTitle")).Contains("offers no tool called 'Human Title'");
        await Assert.That(run.Text("byTitle")).Contains("webmcp_raw_name_here");

        // The same tool answers to the name the snapshot printed.
        await Assert.That(run.IsError("byName")).IsFalse();
        await Assert.That(run.Text("byName")).Contains("TITLED-ANSWERED");
    }

    [Test]
    public async Task APageToolThatNeverAnswersIsAbandonedOnBrowserAiSOwnClockAndTheSessionSurvivesIt()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await PageToolRun.SharedAsync();

        // Ended by BrowserAI's own budget, which is shorter than Playwright's limit of 30 s.
        await Assert.That(run.IsError("hang")).IsTrue();
        await Assert.That(run.Text("hang")).Contains("did not answer within");
        await Assert.That(run.Text("hang")).Contains("webmcp_hang_forever");

        // The caller has to hear what is left behind: the page's code was not stopped, the session still
        // works, and leaving the page or closing the tab releases it.
        await Assert.That(run.Text("hang")).Contains("may still be running");

        // Playwright 1.66 does end the call itself, after 30 s.
        await Assert.That(run.Text("hang")).DoesNotContain("no limit of its own");
        await Assert.That(run.Text("hang")).Contains("still answers");
        await Assert.That(run.Text("hang")).Contains("Navigating the tab elsewhere or closing it releases");

        // A lower bound: it shows that BrowserAI's own budget ended the call and nothing gave up earlier.
        await Assert.That(run.HangElapsed).IsGreaterThanOrEqualTo(SessionToolSurface.PageToolBudget);

        // Read while upstream's own call is still waiting on the page.
        await Assert.That(run.IsError("afterHang")).IsFalse();
        await Assert.That(run.Text("afterHang")).Contains("- Page URL:");

        // And read again after upstream's own limit has ended the abandoned call.
        await Assert.That(run.IsError("afterUpstreamLimit")).IsFalse();
        await Assert.That(run.Text("afterUpstreamLimit")).Contains("- Page URL:");
    }

    /// <summary>
    /// BrowserAI's budget for a page tool ends before Playwright gives up on the call, so a hung page
    /// tool is answered by BrowserAI's refusal and not by a bare timeout.
    /// </summary>
    /// <remarks>
    /// Playwright's limit is its default timeout, which nothing BrowserAI passes can set, so
    /// <see cref="UpstreamPageTool"/> reads it out of the payload. The changed copy of the bundle is
    /// the control: a shorter upstream limit is caught.
    /// </remarks>
    [Test]
    public async Task BrowserAisPageToolBudgetEndsBeforePlaywrightsOwnLimitOnTheCall()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var upstream = await UpstreamPageTool.TimeoutAsync();

        await Assert.That(SessionToolSurface.PageToolBudget).IsLessThan(upstream);

        var real = await File.ReadAllTextAsync(Path.Combine(RepositoryPayload.Layout.Root, "mcp", "node_modules", "playwright-core", "lib", "coreBundle.js"));
        var shorter = real.Replace("DEFAULT_PLAYWRIGHT_TIMEOUT = 3e4;", "DEFAULT_PLAYWRIGHT_TIMEOUT = 1e4;", StringComparison.Ordinal);

        await Assert.That(UpstreamPageTool.TimeoutIn(shorter)).IsLessThan(SessionToolSurface.PageToolBudget);
        await Assert.That(UpstreamPageTool.TimeoutIn(real)).IsEqualTo(upstream);
    }

    [Test]
    public async Task APageSuppliedNameStillHasNoWayThroughTheDoorOfItsOwn()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await PageToolRun.SharedAsync();

        // A `webmcp_*` name straight from a client is a tool BrowserAI does not have. The only way to a
        // page's tool is through browserai_page_tool.
        await Assert.That(run.IsError("straightToTheWireName")).IsTrue();
        await Assert.That(run.Text("straightToTheWireName")).StartsWith("BrowserAI has no tool 'webmcp_");
        await Assert.That(run.Text("straightToTheWireName")).DoesNotContain("ALPHA-ANSWERED");
    }
}

/// <summary>One scripted conversation with the published program against the pages, captured once.</summary>
internal sealed record PageToolRun
{
    private static readonly Lazy<Task<PageToolRun>> Shared = new(CaptureAsync);

    /// <summary>Answers from the run, keyed by a short label.</summary>
    public required IReadOnlyDictionary<string, JsonObject> Answers { get; init; }

    /// <summary>The first page's URL, as the browser reported it.</summary>
    public required string AlphaUrl { get; init; }

    /// <summary>The second page's URL, as the browser reported it.</summary>
    public required string BetaUrl { get; init; }

    /// <summary>How long the abandoned page-tool call took.</summary>
    public required TimeSpan HangElapsed { get; init; }

    /// <summary>The one capture, made at most once per test process.</summary>
    public static Task<PageToolRun> SharedAsync() => Shared.Value;

    /// <summary>The text of one answer.</summary>
    public string Text(string label) =>
        string.Join(
            "\n",
            (Answers[label]["content"]?.AsArray() ?? [])
                .Where(block => (string?)block!["type"] == "text")
                .Select(block => (string?)block!["text"] ?? string.Empty));

    /// <summary>Whether one answer was a refusal.</summary>
    public bool IsError(string label) => (bool?)Answers[label]["isError"] is true;

    /// <summary>A page that registers WebMCP tools through the browser's own <c>document.modelContext</c>.</summary>
    /// <remarks>
    /// Playwright 1.66 reads a page's tools from an isolated world, where an object the page's script
    /// made is not there, so only the browser's own interface works. A browser offers it to a secure
    /// origin only, so the pages are served from loopback and not as <c>data:</c> URLs.
    /// </remarks>
    /// <param name="tools">The JavaScript array of the tools to register.</param>
    /// <param name="invoke">The JavaScript handler, called with a tool's name and its input.</param>
    /// <returns>The page's HTML.</returns>
    private static string Page(string tools, string invoke) =>
        "<!doctype html><title>page tools</title><h1>page tools</h1><script>const handler="
        + invoke
        + ";for(const t of "
        + tools
        + "){try{document.modelContext.registerTool({...t,execute:(i)=>handler(t.name,i)});}catch(e){document.title+=' refused '+t.name+': '+e.message;}}</script>";

    private static async Task<PageToolRun> CaptureAsync()
    {
        PublishedSlice.EnsureFresh();

        using var scratch = await ScratchDirectory.CreateAsync("page-tools");

        var alpha = Page(
            """[{name:"do.the.thing",description:"ALPHA-DESC-A",inputSchema:{type:"object",properties:{who:{type:"string"}}}},{name:"plain_tool",description:"ALPHA-DESC-B",inputSchema:{type:"object",properties:{}}}]""",
            """(n,i)=>({content:[{type:"text",text:n==="plain_tool"?"ALPHA-PLAIN":"ALPHA-ANSWERED "+JSON.stringify(i)}]})""");

        var beta = Page(
            """[{name:"do.the.thing",description:"BETA-DESC",inputSchema:{type:"object",properties:{}}}]""",
            """()=>({content:[{type:"text",text:"BETA"+"-RAN"}]})""");

        // One in the page and one in a frame: Chromium keeps only the first of two tools of one name in
        // a frame, and a frame of the same origin registers its own.
        var twin = Page(
            """[{name:"twin",description:"TWIN-FIRST",inputSchema:{type:"object",properties:{}}}]""",
            """()=>({content:[{type:"text",text:"TWIN"+"-RAN"}]})""") + "<iframe src=\"/twin-frame\"></iframe>";

        var twinFrame = Page(
            """[{name:"twin",description:"TWIN-SECOND",inputSchema:{type:"object",properties:{}}}]""",
            """()=>({content:[{type:"text",text:"TWIN"+"-RAN"}]})""");

        var titled = Page(
            """[{name:"raw_name_here",title:"Human Title",description:"TITLED-DESC",inputSchema:{type:"object",properties:{}}}]""",
            """()=>({content:[{type:"text",text:"TITLED-ANSWERED"}]})""");

        // A handler whose promise nothing ever settles.
        var hang = Page(
            """[{name:"hang_forever",description:"HANG-DESC",inputSchema:{type:"object",properties:{}}}]""",
            """()=>new Promise(()=>{})""");

        using var site = LoopbackSite.Start(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["alpha"] = alpha,
            ["beta"] = beta,
            ["twin"] = twin,
            ["twin-frame"] = twinFrame,
            ["titled"] = titled,
            ["hang"] = hang,
        });

        var answers = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var session = Path.Combine(scratch.Path, "page-tool-session");

        await using var client = await RawStdioClient.StartAsync(
            PublishedSlice.Executable,
            PublishedSlice.Mcp,
            scratch.Path,
            PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion).ConfigureAwait(false);

        _ = await CallAsync(client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "the page-tool suite's own session",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        }).ConfigureAwait(false);

        async Task<JsonObject> navigateAsync(string url) =>
            await CallAsync(client, "browser_navigate", new JsonObject
            {
                ["url"] = url,
                ["session"] = session,
                ["why"] = "the suite putting a page with its own tools in front of the session",
            }).ConfigureAwait(false);

        async Task<JsonObject> snapshotAsync() =>
            await CallAsync(client, "browser_snapshot", new JsonObject
            {
                ["session"] = session,
                ["why"] = "the suite reading the page-provided tool block a model reads",
            }).ConfigureAwait(false);

        async Task<JsonObject> pageToolAsync(string name, JsonObject arguments, string? page = null)
        {
            var call = new JsonObject
            {
                ["session"] = session,
                [SessionToolSurface.NameParameter] = name,
                [SessionToolSurface.ArgumentsParameter] = arguments,
                ["why"] = "the suite exercising this call",
            };

            if (page is not null)
            {
                call[SessionToolSurface.PageParameter] = page;
            }

            return await CallAsync(client, SessionToolSurface.PageTool, call).ConfigureAwait(false);
        }

        _ = await navigateAsync(site.Url("alpha")).ConfigureAwait(false);

        answers["snapshotAlpha"] = await snapshotAsync().ConfigureAwait(false);

        // Read out of the browser's own answer, because `page` is compared with what the tab reports.
        var alphaUrl = PageUrlIn(TextOf(answers["snapshotAlpha"]));

        answers["happy"] = await pageToolAsync("do.the.thing", new JsonObject { ["who"] = "world" }).ConfigureAwait(false);
        answers["pageMatches"] = await pageToolAsync("plain_tool", [], alphaUrl).ConfigureAwait(false);
        answers["absent"] = await pageToolAsync("no_such_tool", []).ConfigureAwait(false);

        // The wire name straight from a client, with the page that owns it in front of the session.
        answers["straightToTheWireName"] = await CallAsync(client, "webmcp_do_the_thing", new JsonObject
        {
            ["session"] = session,
            ["why"] = "the suite exercising this call",
        }).ConfigureAwait(false);

        var betaSnapshot = await NavigateAndSnapshotAsync(navigateAsync, snapshotAsync, site.Url("beta")).ConfigureAwait(false);
        var betaUrl = PageUrlIn(TextOf(betaSnapshot));

        answers["navigatedAway"] = await pageToolAsync("plain_tool", []).ConfigureAwait(false);
        answers["pageMoved"] = await pageToolAsync("do.the.thing", [], alphaUrl).ConfigureAwait(false);

        _ = await navigateAsync(site.Url("twin")).ConfigureAwait(false);
        answers["ambiguous"] = await pageToolAsync("twin", []).ConfigureAwait(false);

        _ = await navigateAsync(site.Url("titled")).ConfigureAwait(false);
        answers["byTitle"] = await pageToolAsync("Human Title", []).ConfigureAwait(false);
        answers["byName"] = await pageToolAsync("raw_name_here", []).ConfigureAwait(false);

        _ = await navigateAsync(site.Url("hang")).ConfigureAwait(false);

        var clock = Stopwatch.StartNew();

        answers["hang"] = await pageToolAsync("hang_forever", []).ConfigureAwait(false);

        var hangElapsed = clock.Elapsed;

        answers["afterHang"] = await snapshotAsync().ConfigureAwait(false);

        // Past upstream's own limit on the abandoned call, with some slack, the session is read again.
        var upstreamLimit = await UpstreamPageTool.TimeoutAsync().ConfigureAwait(false);
        var pastUpstream = upstreamLimit + (upstreamLimit - SessionToolSurface.PageToolBudget) - clock.Elapsed;

        if (pastUpstream > TimeSpan.Zero)
        {
            await Task.Delay(pastUpstream).ConfigureAwait(false);
        }

        answers["afterUpstreamLimit"] = await snapshotAsync().ConfigureAwait(false);

        _ = await CallAsync(client, SessionToolSurface.Destroy, new JsonObject
        {
            ["directory"] = session,
            ["why"] = "the page-tool suite finished with its session",
        }).ConfigureAwait(false);

        return new PageToolRun
        {
            Answers = answers,
            AlphaUrl = alphaUrl,
            BetaUrl = betaUrl,
            HangElapsed = hangElapsed,
        };
    }

    private static async Task<JsonObject> NavigateAndSnapshotAsync(
        Func<string, Task<JsonObject>> navigate,
        Func<Task<JsonObject>> snapshot,
        string url)
    {
        _ = await navigate(url).ConfigureAwait(false);

        return await snapshot().ConfigureAwait(false);
    }

    private static string TextOf(JsonObject result) =>
        string.Join(
            "\n",
            (result["content"]?.AsArray() ?? [])
                .Where(block => (string?)block!["type"] == "text")
                .Select(block => (string?)block!["text"] ?? string.Empty));

    /// <summary>The URL upstream printed in a snapshot's page header.</summary>
    private static string PageUrlIn(string text)
    {
        const string Marker = "- Page URL: ";

        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.TrimEnd('\r');

            if (trimmed.StartsWith(Marker, StringComparison.Ordinal))
            {
                return trimmed[Marker.Length..];
            }
        }

        throw new InvalidOperationException($"No '{Marker}' line in the snapshot answer: {text}");
    }

    private static async Task<JsonObject> CallAsync(RawStdioClient client, string tool, JsonObject arguments)
    {
        var envelope = await client.EnvelopeAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        }).ConfigureAwait(false);

        return envelope["result"]?.AsObject()
            ?? throw new InvalidOperationException(
                $"'{tool}' answered with a JSON-RPC error rather than a result: {envelope.ToJsonString()}");
    }
}
