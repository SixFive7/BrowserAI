// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// What an agent gets when an action takes long: the action itself while there is time, and else Playwright's own
/// reason.
/// </summary>
/// <remarks>
/// The page makes the time here, so the tests need no busy PC. Each limit is met in real time, in both browsers, because
/// the limit is Playwright's and only a running one can show that it took BrowserAI's setting.
/// </remarks>
internal sealed partial class ActionLimitTests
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
        // Two thirds of the limit, counted by the page from before the click is sent, so the click has the rest.
        var needed = SessionTimes.ActionLimit / 1.5;

        // With less than this no click below could be sent in time to show anything.
        await Assert.That(needed).IsGreaterThan(PlaywrightsOwnLimit * 3);

        await using var open = await OpenAsync(browser, "late");

        var began = Stopwatch.StartNew();

        while (true)
        {
            var sent = default(DateTimeOffset);

            var pressed = await ClickedInTimeAsync(
                async () =>
                {
                    _ = await CallOkAsync(open.Client, "browser_evaluate", open.With(new JsonObject
                    {
                        ["function"] = $"() => {{ setTimeout(() => {{ window.free = Date.now(); document.getElementById('late').disabled = false; }}, {(int)needed.TotalMilliseconds}); return 'waits'; }}",
                    }));

                    sent = DateTimeOffset.UtcNow;
                    return await CallAsync(open.Client, Click, open.With(new JsonObject { ["target"] = "#late" }));
                },
                () => CallOkAsync(open.Client, "browser_navigate", open.With(new JsonObject { ["url"] = Page })));

            await Assert.That((bool?)pressed["isError"]).IsNotEqualTo(true).Because(LinesOf(pressed));
            await Assert.That(await open.TitleAsync()).Contains("late pressed");

            // The page and this test read the same clock. A click that came when the button was nearly free shows nothing.
            var free = LinesOf(await CallOkAsync(open.Client, "browser_evaluate", open.With(new JsonObject { ["function"] = "() => 'free at ' + window.free" })));
            var waited = DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(FreeAt().Match(free).Groups[1].Value, CultureInfo.InvariantCulture)) - sent;

            await TestContext.Current!.OutputWriter.WriteLineAsync($"the click was sent {waited.TotalSeconds:F1} s before the button could be pressed");

            if (waited > PlaywrightsOwnLimit * 2)
            {
                return;
            }

            await Assert.That(began.Elapsed).IsLessThan(TestDefaults.BrowserHang).Because("no click was sent in time for the button to keep it waiting");
            _ = await CallOkAsync(open.Client, "browser_navigate", open.With(new JsonObject { ["url"] = Page }));
        }
    }

    /// <summary>
    /// Clicks, and on a new page once more while the whole limit runs out, at most five times. On a PC that is very busy
    /// the page's own timer can come that late, and so can the end of a click that did press the button.
    /// </summary>
    /// <param name="click">Clicks once.</param>
    /// <param name="freshPage">Opens the page anew, on which nothing is pressed.</param>
    /// <returns>The first answer that is no such timeout, or the last one.</returns>
    private static async Task<JsonObject> ClickedInTimeAsync(Func<Task<JsonObject>> click, Func<Task> freshPage)
    {
        for (var clicked = 1; ; clicked++)
        {
            var answer = await click();

            if ((bool?)answer["isError"] is not true
                || !LinesOf(answer).Contains($"Timeout {(int)SessionTimes.ActionLimit.TotalMilliseconds}ms exceeded", StringComparison.Ordinal)
                || clicked is 5)
            {
                return answer;
            }

            Patience.AskedAgain("a click on a button that its page frees late", SessionTimes.ActionLimit);
            await freshPage();
        }
    }

    /// <summary>
    /// A click that pressed the button and ran out of time after that is tried on a new page. Any other error is the answer,
    /// and so is a limit that runs out each time.
    /// </summary>
    /// <param name="said">What each click answers, the last one also from then on. An answer without an error is empty.</param>
    /// <param name="clicks">How many clicks there are.</param>
    /// <param name="last">The answer that counts.</param>
    [Test]
    [Arguments(new[] { "Timeout 30000ms exceeded", "" }, 2, "")]
    [Arguments(new[] { "Timeout 30000ms exceeded" }, 5, "Timeout 30000ms exceeded")]
    [Arguments(new[] { "Timeout 5000ms exceeded", "" }, 1, "Timeout 5000ms exceeded")]
    [Arguments(new[] { "Ref e12 not found", "" }, 1, "Ref e12 not found")]
    public async Task OnlyAClickThatUsedUpTheWholeLimitIsTriedOnANewPage(string[] said, int clicks, string last)
    {
        _ = Patience.KeepApart();

        var clicked = 0;
        var pages = 1;
        var pressedOn = 0;

        var answer = await ClickedInTimeAsync(
            () =>
            {
                var text = said[Math.Min(clicked++, said.Length - 1)];

                // Each click presses the button of its page, also one that is answered with an error.
                pressedOn = pages;

                return Task.FromResult(new JsonObject
                {
                    ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
                    ["isError"] = text.Length > 0,
                });
            },
            () =>
            {
                pages++;
                return Task.CompletedTask;
            });

        await Assert.That(clicked).IsEqualTo(clicks);
        await Assert.That(LinesOf(answer)).IsEqualTo(last);

        // No button is pressed twice.
        await Assert.That((pages, pressedOn)).IsEqualTo((clicks, clicks));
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

        // Playwright names the limit that it kept to, which is the one of the file.
        await Assert.That(said).Contains($"Timeout {(int)SessionTimes.ActionLimit.TotalMilliseconds}ms exceeded");

        // Nothing was pressed, and the answer does not say that something may have been.
        await Assert.That(NotesIn(said)).IsEqualTo((0, 0)).Because(said);
        await Assert.That(await open.TitleAsync()).DoesNotContain("pressed");
    }

    /// <summary>
    /// How often an answer says that the action may have been done, and how often to look at the page first. Counted in
    /// words of this test's own, because an agent that misses either one presses "Pay" twice.
    /// </summary>
    private static (int MayBeDone, int LookFirst) NotesIn(string said) =>
        (said.Split("this may have been done all the same").Length - 1, said.Split("Look at the page before you do it again").Length - 1);

    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium, "busy")]
    [Arguments(ProvisionedBrowsers.Chromium, "after")]
    [Arguments(ProvisionedBrowsers.Firefox, "busy")]
    [Arguments(ProvisionedBrowsers.Firefox, "after")]
    public async Task AClickThatReachedThePageAndRanOutOfTimeSaysThatItMayHaveBeenDone(string browser, string button)
    {
        await using var open = await OpenAsync(browser, button);

        var began = Stopwatch.StartNew();

        while (true)
        {
            var late = await CallAsync(open.Client, Click, open.With(new JsonObject { ["target"] = $"#{button}" }));
            var said = LinesOf(late);

            await Assert.That((bool?)late["isError"]).IsTrue().Because(said);
            await Assert.That(said).StartsWith("### Error\nTimeoutError: ");

            var pressed = (await open.TitleAsync()).Contains($"{button} pressed", StringComparison.Ordinal);

            // A PC that is very busy can use up the whole limit before the press. The answer is right to have no note then,
            // and a new page is tried.
            if (NotesIn(said) is (0, 0) && !pressed && began.Elapsed < TestDefaults.BrowserHang)
            {
                Patience.AskedAgain("a click on a button that keeps its page busy", SessionTimes.ActionLimit);
                _ = await CallOkAsync(open.Client, "browser_navigate", open.With(new JsonObject { ["url"] = Page }));
                continue;
            }

            await Assert.That(NotesIn(said)).IsEqualTo((1, 1)).Because(said);
            await Assert.That(said).EndsWith(UnfinishedAction.Text);
            await Assert.That(pressed).IsTrue().Because("the page never said that its button was pressed");
            return;
        }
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
            ("browser_select_option", RanOut, true, true),
            ("browser_drop", Reached.Replace("click", "drop", StringComparison.Ordinal), true, true),
            ("browser_hover", Reached.Replace("click", "hover", StringComparison.Ordinal), true, true),

            // Nothing that a repeat could do twice.
            ("browser_take_screenshot", RanOut, true, false),

            // Another error, a page that quotes one, and an answer that is no error.
            (Click, "### Error\nError: Ref e12 not found in the current page snapshot. Try capturing new snapshot.", true, false),
            (Click, "### Error\nError: something\n" + Reached, true, false),
            (Click, Reached, false, false),
        ];

        // An action that still looked for its target. The log of a mouse tool shows that nothing was pressed, and a field can
        // have its text all the same.
        const string Waiting = RanOut + "  - waiting for locator('#gone')\n";

        string[] mouse = ["browser_click", "browser_drag", "browser_drop", "browser_hover"];
        string[] fields = ["browser_type", "browser_fill_form", "browser_select_option"];

        answers = [.. answers, .. mouse.Select(static tool => (tool, Waiting, true, false)), .. fields.Select(static tool => (tool, Waiting, true, true))];

        // The words, which every answer below is compared with.
        await Assert.That(NotesIn(UnfinishedAction.Text)).IsEqualTo((1, 1));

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

    /// <summary>What Playwright gives an action when nothing is said (<c>@playwright/mcp</c> 0.0.88).</summary>
    private static readonly TimeSpan PlaywrightsOwnLimit = TimeSpan.FromSeconds(5);

    [GeneratedRegex(@"free at (\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex FreeAt();

    /// <summary>The same answer with the codes in which Playwright writes every line of its log.</summary>
    private static string Dimmed(string answer) =>
        string.Join('\n', answer.Split('\n').Select(static line => line.StartsWith(' ', StringComparison.Ordinal) ? $"\u001B[2m{line}\u001B[22m" : line));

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

        var open = new OpenPage();

        try
        {
            await open.StartAsync($"limit-{name}-{browser}");

            _ = await open.Client.InitializeAsync(SliceRun.OfferedProtocolVersion);

            _ = await CallOkAsync(open.Client, SessionToolSurface.Init, new JsonObject
            {
                ["directory"] = open.Session,
                ["purpose"] = "seeing what an action gets that takes long",
                ["browser"] = browser,
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            });

            _ = await CallOkAsync(open.Client, "browser_navigate", open.With(new JsonObject { ["url"] = Page }));

            return open;
        }
        catch
        {
            await open.DisposeAsync();
            throw;
        }
    }

    private sealed class OpenPage : IAsyncDisposable
    {
        private ScratchDirectory? _scratch;
        private RawStdioClient? _client;

        public RawStdioClient Client => _client!;

        public string Session => Path.Combine(_scratch!.Path, "session");

        /// <summary>Starts the published program in a folder of its own.</summary>
        public async Task StartAsync(string label)
        {
            _scratch = await ScratchDirectory.CreateAsync(label);
            _client = await RawStdioClient.StartAsync(PublishedSlice.Executable, PublishedSlice.Mcp, _scratch.Path, PublishedSlice.InheritedEnvironment());
        }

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
            if (_client is not null)
            {
                await _client.DisposeAsync();
            }

            _scratch?.Dispose();
        }
    }
}
