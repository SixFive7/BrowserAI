// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.App.Page;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The home page in a real Chromium and Firefox: a new reading changes its figure in place,
/// and the notice after an update folds away before the page is drawn without it.
/// </summary>
/// <remarks>
/// The page's own script does both, so raw HTTP cannot show them. The fold is held and not
/// timed: the test pauses the transition, sends what has to arrive meanwhile, and finishes the
/// transition itself.
/// </remarks>
internal sealed class HomeBrowserTests
{
    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task InARealBrowserEachReadingIsWrittenWhereItsFigureStandsAndTheDismissFoldsTheNoticeAway(string browser)
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        if (browser is ProvisionedBrowsers.Firefox)
        {
            await SuiteEnvironment.RequireProvisionedFirefoxAsync();
        }
        else
        {
            await SuiteEnvironment.RequireProvisionedChromiumAsync();
        }

        PublishedSlice.EnsureFresh();

        await using var rig = await PageRig.CreateAsync(occasion: Occasion.AfterUpdate);
        using var scratch = await ScratchDirectory.CreateAsync($"home-browser-{browser}");

        rig.Usage.Reading = new UsageReading(new ProcessCounters(0, 46 * 1024 * 1024, 30 * 1024 * 1024), [], [], 4);

        var address = await rig.HandOutAsync();
        var session = Path.Combine(scratch.Path, "home-session");

        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, PublishedSlice.Mcp, scratch.Path, PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        _ = await CallAsync(client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "the suite opening BrowserAI's own home in a headless browser",
            ["browser"] = browser,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        try
        {
            async Task<string> evaluateAsync(string function) =>
                TextOf(await CallAsync(client, "browser_evaluate", new JsonObject
                {
                    ["function"] = function,
                    [SessionToolSurface.SessionParameter] = session,
                    [SessionToolSurface.WhyParameter] = "the suite reading what BrowserAI's own home shows",
                }));

            _ = await CallAsync(client, "browser_navigate", new JsonObject
            {
                ["url"] = address,
                [SessionToolSurface.SessionParameter] = session,
                [SessionToolSurface.WhyParameter] = "the suite opening BrowserAI's home the way a Start Menu click does",
            });

            await Assert.That(await WaitForAsync(() => rig.Page.Tabs?.Connected is 1)).IsTrue();
            await Assert.That(await evaluateAsync("() => document.querySelector('[data-usage=\"own\"]').textContent")).Contains("46 MB");

            // The draw also starts a measurement of the folders, and its result draws the page again.
            // It has to be in before the mark below, or the test sees a redraw that no reading caused.
            await Assert.That(await WaitForAsync(async () =>
                (await evaluateAsync("() => document.getElementById('card-storage').textContent")).Contains("No session folder yet", StringComparison.Ordinal))).IsTrue();

            // The page's first check of the update and the sessions, a second in, also sends a new
            // state. That one has to be drawn too before the mark.
            _ = await evaluateAsync("() => { document.querySelector('#main > *').dataset.first = 'yes'; return 'marked'; }");

            rig.Clock.Advance(PageService.UsageInterval);

            await Assert.That(await WaitForAsync(async () =>
                (await evaluateAsync("() => document.querySelector('[data-first]') ? 'old' : 'replaced'")).Contains("replaced", StringComparison.Ordinal))).IsTrue();

            // 0.4 s of CPU in two seconds on four processors. The figure changes and the page is not
            // drawn again.
            _ = await evaluateAsync("() => { document.querySelector('#main > *').dataset.old = 'yes'; return 'marked'; }");

            rig.Usage.Reading = new UsageReading(new ProcessCounters(4_000_000, 52 * 1024 * 1024, 30 * 1024 * 1024), [], [], 4);
            rig.Clock.Advance(PageService.UsageInterval);

            await Assert.That(await WaitForAsync(async () =>
                (await evaluateAsync("() => document.querySelector('[data-usage=\"cpu\"]').textContent + ' ' + document.querySelector('[data-usage=\"own\"]').textContent"))
                    .Contains("5.0% 52 MB", StringComparison.Ordinal))).IsTrue();
            await Assert.That(await evaluateAsync("() => document.querySelector('[data-old]') ? 'kept' : 'replaced'")).Contains("kept");
            await Assert.That(await evaluateAsync("() => 'paths=' + document.querySelectorAll('[data-usage-chart=\"cpu\"] svg path').length")).DoesNotContain("paths=0");

            // A reading that Windows would not give takes the place of the figures and of the card's sentence, and the
            // next one that it gives puts them back.
            foreach (var (reading, shown) in new[]
            {
                (new UsageReading(new ProcessCounters(0, 0, 0), [], [], 4) { Unreadable = true }, "Not measured Windows on this PC does not say"),
                (new UsageReading(new ProcessCounters(4_000_000, 53 * 1024 * 1024, 30 * 1024 * 1024), [], [], 4), "53 MB What BrowserAI's own processes use"),
            })
            {
                rig.Usage.Reading = reading;
                rig.Clock.Advance(PageService.UsageInterval);

                await Assert.That(await WaitForAsync(async () =>
                    (await evaluateAsync("() => document.querySelector('[data-usage=\"own\"]').textContent + ' ' + document.getElementById('usage-caption').textContent"))
                        .Contains(shown, StringComparison.Ordinal), TestDefaults.InProcessHang)).IsTrue().Because("the figure and the card's sentence follow a reading at once, and this one says: " + shown);
            }

            await Assert.That(await evaluateAsync("() => document.querySelector('[data-old]') ? 'kept' : 'replaced'")).Contains("kept");

            // The notice folds and its action is sent. The fold is paused, so the new state arrives
            // while it still folds.
            await Assert.That(await evaluateAsync("() => document.getElementById('fold-updated') ? 'notice' : 'none'")).Contains("notice");
            await Assert.That(await evaluateAsync("() => { document.getElementById('b-dismiss-updated').click(); const folding = document.getElementById('fold-updated').getAnimations(); folding.forEach((animation) => animation.pause()); return 'folding=' + folding.length; }"))
                .DoesNotContain("folding=0").Because("the notice folds away with a transition, which a reduced-motion setting would switch off");

            // The record is written after the state went to every tab, so a reading sent after this
            // arrives after that state. Read through the product's reader: the record is moved into
            // place, and a plain read that meets the move throws.
            await Assert.That(await WaitForAsync(async () => await UpdateNoticeFile.ReadAsync(rig.Facts.DataRoot) is { Version: "9.0.0", Seen: true })).IsTrue();

            rig.Usage.Reading = new UsageReading(new ProcessCounters(8_000_000, 61 * 1024 * 1024, 30 * 1024 * 1024), [], [], 4);
            rig.Clock.Advance(PageService.UsageInterval);

            await Assert.That(await WaitForAsync(async () =>
                (await evaluateAsync("() => document.querySelector('[data-usage=\"own\"]').textContent")).Contains("61 MB", StringComparison.Ordinal))).IsTrue();
            await Assert.That(await evaluateAsync("() => document.getElementById('fold-updated') ? 'notice' : 'none'"))
                .Contains("notice").Because("a state that arrives while the notice folds waits for the fold to finish");

            _ = await evaluateAsync("() => { document.getElementById('fold-updated').getAnimations().forEach((animation) => animation.finish()); return 'finished'; }");

            await Assert.That(await WaitForAsync(async () =>
                (await evaluateAsync("() => document.getElementById('fold-updated') ? 'notice' : 'none'")).Contains("none", StringComparison.Ordinal))).IsTrue();
            await Assert.That(await evaluateAsync("() => document.getElementById('banner').hidden ? 'quiet' : document.getElementById('banner').textContent")).Contains("quiet");
        }
        finally
        {
            _ = await CallAsync(client, SessionToolSurface.Destroy, new JsonObject
            {
                ["directory"] = session,
                [SessionToolSurface.WhyParameter] = "the home suite finished with its session",
            });
        }
    }

    private static async Task<bool> WaitForAsync(Func<bool> condition) =>
        await WaitForAsync(() => Task.FromResult(condition()));

    /// <summary>Waits for a condition for <paramref name="bound"/>, or for as long as a whole conversation with a browser may take.</summary>
    private static async Task<bool> WaitForAsync(Func<Task<bool>> condition, TimeSpan? bound = null)
    {
        var deadline = DateTime.UtcNow + (bound ?? TestDefaults.BrowserHang);

        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                return false;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100));
        }

        return true;
    }

    private static string TextOf(JsonObject result) =>
        string.Join(
            "\n",
            (result["content"]?.AsArray() ?? [])
                .Where(block => (string?)block!["type"] == "text")
                .Select(block => (string?)block!["text"] ?? string.Empty));

    private static async Task<JsonObject> CallAsync(RawStdioClient client, string tool, JsonObject arguments)
    {
        var envelope = await client.EnvelopeAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        });

        return envelope["result"]?.AsObject()
            ?? throw new InvalidOperationException(
                $"'{tool}' answered with a JSON-RPC error and no result: {envelope.ToJsonString()}");
    }
}
