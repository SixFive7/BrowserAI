// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A tab that a resume brings back to a Chromium session asks its server in the session's own
/// language.
/// </summary>
/// <remarks>
/// Playwright gives a page the session's locale once it has attached to it, and Chromium's own
/// session restore opens its tabs before that. At Chrome for Testing 160.0.8195.19 the restored
/// tab's request carried the machine's language in 14 of 15 resumes.
/// <see cref="BrowserConfiguration.AcceptLanguageSwitch"/> gives the browser itself the session's
/// locale from its first request on.
/// </remarks>
internal sealed class RestoredTabLanguageTests
{
    /// <summary>How often the test below closes and resumes its session.</summary>
    /// <remarks>
    /// Three, because about one resume in fifteen is right without the switch, so a single one would
    /// sometimes pass on the defect.
    /// </remarks>
    private const int Resumes = 3;

    /// <summary>
    /// Every Chromium config ends its arguments with the switch and the session's locale, after
    /// whatever else it carries, and a Firefox config carries no arguments at all.
    /// </summary>
    [Test]
    public async Task EveryChromiumConfigCarriesTheSessionsLocaleAsTheBrowsersOwnLanguage()
    {
        var session = SessionPath.For(Path.Combine(await ScratchRoot.PathAsync(), $"language-config-{Guid.NewGuid():N}"));

        string? lastArgumentOf(bool headed, string browser, RunOptions run, string? userAgent) =>
            JsonNode.Parse(BrowserConfiguration.ForSession(session, headed, browser, transcript: false, run, userAgent).Json)!["browser"]!["launchOptions"]!["args"] is JsonArray arguments
                ? (string?)arguments[^1]
                : null;

        var japanese = RunOptions.Default with { Locale = "ja-JP" };

        await Assert.That(lastArgumentOf(headed: false, ProvisionedBrowsers.Chromium, japanese, "a user agent")).IsEqualTo($"{BrowserConfiguration.AcceptLanguageSwitch}ja-JP");
        await Assert.That(lastArgumentOf(headed: true, ProvisionedBrowsers.Chromium, japanese, null)).IsEqualTo($"{BrowserConfiguration.AcceptLanguageSwitch}ja-JP");
        await Assert.That(lastArgumentOf(headed: true, ProvisionedBrowsers.Chromium, RunOptions.Default, null)).IsEqualTo($"{BrowserConfiguration.AcceptLanguageSwitch}{BrowserConfiguration.HostLocale}");
        await Assert.That(lastArgumentOf(headed: false, ProvisionedBrowsers.Firefox, japanese, null)).IsNull();
    }

    /// <summary>
    /// A session with a locale of its own is closed and resumed <see cref="Resumes"/> times, and every
    /// time the tab the resume brings back asks its server for its page in that language.
    /// </summary>
    /// <remarks>
    /// The page may not be cached, because a restored tab whose page comes from the cache sends no
    /// request. Only the start of the header is compared: the switch gives <c>ja-JP,ja;q=0.9</c>, and a
    /// tab Playwright attached to in time sends <c>ja-JP</c>.
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    public async Task AgainstARealChromiumATabAResumeBringsBackAsksItsServerInTheSessionsLanguage()
    {
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        // A language that is not this machine's own, or the test would pass without the switch.
        var locale = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName is "ja" ? "pt-BR" : "ja-JP";

        using var site = LoopbackSite.Start(noStore: true);

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, realSessionChildren: true);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "restored-tab-language");

        await AnsweredAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session whose restored tab the suite reads the language of",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
            ["locale"] = locale,
        });

        await AnsweredAsync(rig, "browser_navigate", new JsonObject
        {
            [SessionToolSurface.SessionParameter] = directory,
            [SessionToolSurface.WhyParameter] = "the suite opening the page a resume brings back",
            ["url"] = site.Url("restored"),
        });

        var sent = LanguagesOf(site);

        await Assert.That(sent).IsNotEmpty();

        for (var resume = 1; resume <= Resumes; resume++)
        {
            var before = LanguagesOf(site).Count;

            await AnsweredAsync(rig, SessionToolSurface.Close, new JsonObject
            {
                [SessionToolSurface.SessionParameter] = directory,
                [SessionToolSurface.WhyParameter] = "the suite closing the browser so a resume can bring the tab back",
            });

            await AnsweredAsync(rig, SessionToolSurface.Resume, new JsonObject
            {
                ["directory"] = directory,
                [SessionToolSurface.WhyParameter] = "the suite resuming the session to read what its restored tab asks for",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
                ["locale"] = locale,
            });

            // The first browser call starts the browser, and Chromium's own restore asks for the page.
            // Nothing here navigates, so the next request for it is the tab's.
            await AnsweredAsync(rig, "browser_tabs", new JsonObject
            {
                [SessionToolSurface.SessionParameter] = directory,
                [SessionToolSurface.WhyParameter] = "the suite starting the resumed session's browser",
                ["action"] = "list",
            });

            var waited = Stopwatch.StartNew();

            while (LanguagesOf(site).Count == before)
            {
                if (waited.Elapsed > TestDefaults.BrowserHang)
                {
                    throw new TimeoutException($"the tab that resume {resume.ToString(CultureInfo.InvariantCulture)} should have brought back never asked for its page");
                }

                await Task.Delay(TimeSpan.FromMilliseconds(20));
            }
        }

        sent = LanguagesOf(site);

        await Assert.That(sent.Where(language => !language.StartsWith(locale, StringComparison.Ordinal))).IsEmpty()
            .Because($"the page was asked for in: {string.Join(" | ", sent)}");
    }

    /// <summary>The <c>Accept-Language</c> header of every request for the page, in order.</summary>
    private static List<string> LanguagesOf(LoopbackSite site) =>
        [.. site.Requests.Where(entry => entry.Name == "restored").Select(entry => entry.Headers.GetValueOrDefault("Accept-Language", "none"))];

    private static async Task AnsweredAsync(McpTestHarness rig, string tool, JsonObject arguments)
    {
        var result = await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        });

        await Assert.That((bool?)result["isError"]).IsNotEqualTo(true)
            .Because($"{tool}: {string.Concat((result["content"]?.AsArray() ?? []).Select(block => (string?)block?["text"] ?? string.Empty))}");
    }
}
