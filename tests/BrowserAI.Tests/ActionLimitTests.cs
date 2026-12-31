// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// What an agent gets when an action takes long: the action itself while there is time, and else Playwright's own
/// reason, in the call's first answer.
/// </summary>
/// <remarks>
/// The page makes the time here, so the tests need no busy PC. Each limit is met in real time, in both browsers, because
/// the limit is Playwright's and only a running one can show that it took BrowserAI's setting.
/// </remarks>
internal sealed class ActionLimitTests
{
    private const string Click = "browser_click";

    /// <summary>
    /// A page with four buttons. The first can be pressed a while after it was asked to wait, longer than Playwright's own
    /// five seconds. Something lies over the second. The third keeps the page busy, for longer than BrowserAI's limit, as
    /// soon as it is pressed, and the fourth a moment after that, when the click itself is over.
    /// </summary>
    private static string Page { get; } =
        "data:text/html,<title>limits</title><button id=late disabled onclick=\"document.title='late pressed'\">late</button>"
        + "<div style=\"position:relative;width:200px\"><button id=covered onclick=\"document.title='covered pressed'\">covered</button>"
        + "<div id=lid style=\"position:absolute;inset:0;background:red\"></div></div>"
        + $"<script>const work=()=>{{const until=Date.now()+{(int)(SessionTimes.ActionLimit * 1.5).TotalMilliseconds};while(Date.now()<until);}}</script>"
        + "<button id=busy onclick=\"document.title='busy pressed';work()\">busy</button>"
        + "<button id=after onclick=\"document.title='after pressed';setTimeout(work,100)\">after</button>";

    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task AClickWaitsForAButtonThatNeedsLongerThanPlaywrightsFiveSeconds(string browser)
    {
        await using var open = await OpenAsync(browser, "late");

        _ = await CallOkAsync(open.Client, "browser_evaluate", open.With(new JsonObject
        {
            ["function"] = "() => { setTimeout(() => { document.getElementById('late').disabled = false; }, 8000); return 'waits'; }",
        }));

        var pressed = await CallAsync(open.Client, Click, open.With(new JsonObject { ["target"] = "#late" }));

        await Assert.That((bool?)pressed["isError"]).IsNotEqualTo(true).Because(LinesOf(pressed));
        await Assert.That(await open.TitleAsync()).Contains("late pressed");
    }

    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task AButtonThatStaysCoveredIsExplainedAndNotSaidToHaveBeenPressed(string browser)
    {
        await using var open = await OpenAsync(browser, "covered");

        var refused = await CallAsync(open.Client, Click, open.With(new JsonObject { ["target"] = "#covered" }));
        var said = LinesOf(refused);

        await Assert.That((bool?)refused["isError"]).IsTrue().Because(said);
        await Assert.That(said).Contains("intercepts pointer events");

        // Nothing was pressed, and the answer does not say that something may have been.
        await Assert.That(said).DoesNotContain(UnfinishedAction.Text);
        await Assert.That(await open.TitleAsync()).DoesNotContain("pressed");
    }

    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium, "busy")]
    [Arguments(ProvisionedBrowsers.Chromium, "after")]
    [Arguments(ProvisionedBrowsers.Firefox, "busy")]
    [Arguments(ProvisionedBrowsers.Firefox, "after")]
    public async Task AClickThatReachedThePageAndRanOutOfTimeSaysThatItMayHaveBeenDone(string browser, string button)
    {
        await using var open = await OpenAsync(browser, button);

        var late = await CallAsync(open.Client, Click, open.With(new JsonObject { ["target"] = $"#{button}" }));
        var said = LinesOf(late);

        await Assert.That((bool?)late["isError"]).IsTrue().Because(said);
        await Assert.That(said).StartsWith("### Error\nTimeoutError: ");
        await Assert.That(said).EndsWith(UnfinishedAction.Text);
        await Assert.That(await open.TitleAsync()).Contains($"{button} pressed");
    }

    /// <summary>The note alone, over answers as Playwright writes them.</summary>
    [Test]
    public async Task OnlyAnActionThatMayHaveBeenDoneGetsTheNote()
    {
        const string RanOut = "### Error\nTimeoutError: browserBackend.callTool: Timeout 30000ms exceeded.\nCall log:\n";
        const string Reached = RanOut + "  - waiting for locator('#busy')\n    - attempting click action\n      - performing click action\n";
        const string Twice = RanOut + "    - attempting click action\n      2 \u00D7 performing click action\n        - <div id=lid></div> intercepts pointer events\n";
        const string Covered = RanOut + "    - attempting click action\n      2 \u00D7 waiting for element to be visible, enabled and stable\n        - <div id=lid></div> intercepts pointer events\n      - retrying click action\n";

        (string Tool, string Said, bool IsError, bool Noted)[] answers =
        [
            (Click, Reached, true, true),
            (Click, Reached.Replace("\n", "\r\n", StringComparison.Ordinal), true, true),
            (Click, Twice, true, true),
            ("browser_drag", Reached.Replace("click", "move and up", StringComparison.Ordinal), true, true),
            (Click, Covered, true, false),
            (Click, RanOut + "  - waiting for locator('#gone')\n", true, false),

            // As Playwright writes them, each line of the log dimmed for a terminal.
            (Click, Dimmed(Reached), true, true),
            (Click, Dimmed(Twice), true, true),
            (Click, Dimmed(Covered), true, false),
            (Click, Dimmed(RanOut + "  - waiting for locator('#gone')\n"), true, false),

            // The click was over, and reading the page after it was not.
            (Click, RanOut, true, true),
            (Click, "### Error\nTimeoutError: browserBackend.callTool: Timeout 30000ms exceeded.", true, true),
            ("browser_type", RanOut + "  - waiting for locator('#name')\n", true, true),
            ("browser_fill_form", RanOut, true, true),

            // Nothing that a repeat could do twice.
            ("browser_take_screenshot", RanOut, true, false),
            ("browser_hover", Reached.Replace("click", "hover", StringComparison.Ordinal), true, false),

            // Another error, a page that quotes one, and an answer that is no error.
            (Click, "### Error\nError: Ref e12 not found in the current page snapshot. Try capturing new snapshot.", true, false),
            (Click, "### Error\nError: something\n" + Reached, true, false),
            (Click, Reached, false, false),
        ];

        foreach (var (tool, said, isError, noted) in answers)
        {
            var answer = new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = said }),
                ["isError"] = isError,
            };

            await Assert.That(UnfinishedAction.NoteBehind(tool, answer)).IsEqualTo(noted ? UnfinishedAction.Text : null).Because($"{tool}: {said}");
        }

        await Assert.That(UnfinishedAction.NoteBehind(Click, null)).IsNull();
        await Assert.That(UnfinishedAction.NoteBehind(Click, new JsonObject { ["isError"] = true })).IsNull();
        await Assert.That(UnfinishedAction.NoteBehind(Click, new JsonObject { ["isError"] = true, ["content"] = new JsonArray() })).IsNull();
    }

    /// <summary>The same answer with the codes in which Playwright writes every line of its log.</summary>
    private static string Dimmed(string answer) =>
        string.Join('\n', answer.Split('\n').Select(static line => line.StartsWith(' ') ? $"\u001B[2m{line}\u001B[22m" : line));

    /// <summary>A name that upstream or the verdicts drop would leave a click without its note.</summary>
    [Test]
    public async Task EveryToolThatCanGetTheNoteIsOneOfPlaywrights()
    {
        var surface = await UpstreamSurface.DefaultSurfaceAsync();

        foreach (var tool in UnfinishedAction.Mouse.Concat(UnfinishedAction.Fields))
        {
            await Assert.That(surface).Contains(tool);
            await Assert.That(RepositoryVerdicts.Committed.Decide(tool).IsAllowed).IsTrue().Because(tool);
        }
    }

    private static async Task<OpenPage> OpenAsync(string browser, string name)
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await (browser is ProvisionedBrowsers.Firefox ? SuiteEnvironment.RequireProvisionedFirefoxAsync() : SuiteEnvironment.RequireProvisionedChromiumAsync());

        var scratch = await ScratchDirectory.CreateAsync($"limit-{name}-{browser}");
        var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, PublishedSlice.Mcp, scratch.Path, PublishedSlice.InheritedEnvironment());
        var open = new OpenPage(scratch, client, Path.Combine(scratch.Path, "session"));

        try
        {
            _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

            _ = await CallOkAsync(client, SessionToolSurface.Init, new JsonObject
            {
                ["directory"] = open.Session,
                ["purpose"] = "seeing what an action gets that takes long",
                ["browser"] = browser,
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            });

            _ = await CallOkAsync(client, "browser_navigate", open.With(new JsonObject { ["url"] = Page }));

            return open;
        }
        catch
        {
            await open.DisposeAsync();
            throw;
        }
    }

    private sealed class OpenPage(ScratchDirectory scratch, RawStdioClient client, string session) : IAsyncDisposable
    {
        public RawStdioClient Client { get; } = client;

        public string Session { get; } = session;

        public JsonObject With(JsonObject arguments)
        {
            arguments[SessionToolSurface.SessionParameter] = Session;
            arguments[SessionToolSurface.WhyParameter] = "the suite exercising this call";

            return arguments;
        }

        /// <summary>The page's title, once the page answers again.</summary>
        public async Task<string> TitleAsync() =>
            TextOf(await CallOkAsync(Client, "browser_evaluate", With(new JsonObject { ["function"] = "() => document.title" })));

        public async ValueTask DisposeAsync()
        {
            await Client.DisposeAsync();
            scratch.Dispose();
        }
    }
}
