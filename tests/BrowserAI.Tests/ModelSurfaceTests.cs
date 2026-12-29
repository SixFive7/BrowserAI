// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// Everything a model reads before it acts: the server instructions, the tool and argument
/// descriptions, and the schemas.
/// </summary>
/// <remarks>
/// A text that no longer describes the product breaks nothing. The model is told something untrue and
/// the symptom arrives somewhere else. So each fact a text has to carry is written down here, and what
/// the product says is held against it.
/// </remarks>
internal sealed class ModelSurfaceTests
{
    /// <summary>
    /// Every authored tool's arguments and which of them are required, written here and not read from the
    /// class under test.
    /// </summary>
    private static readonly (string Tool, string[] Properties, string[] Required)[] TheAuthoredSignatures =
    [
        (SessionToolSurface.Init,
            ["directory", "purpose", "headed", "browser", "transcript", "captureNetwork", "viewport", "device", "locale", "timezone", "ignoreHTTPSErrors", "debug", "idleMinutes"],
            ["directory", "purpose", "headed", "transcript", "captureNetwork", "idleMinutes"]),
        (SessionToolSurface.Resume,
            ["directory", "purpose", "why", "headed", "debug", "transcript", "captureNetwork", "viewport", "device", "locale", "timezone", "ignoreHTTPSErrors", "idleMinutes"],
            ["directory", "why", "headed", "transcript", "captureNetwork", "idleMinutes"]),
        (SessionToolSurface.Close, ["session", "why"], ["session", "why"]),
        (SessionToolSurface.CatchUp, ["session", "page", "why"], ["session", "why"]),
        (SessionToolSurface.List, ["directory"], ["directory"]),
        (SessionToolSurface.Destroy, ["directory", "why"], ["directory", "why"]),
        (SessionToolSurface.ChangePurpose, ["session", "purpose", "why"], ["session", "purpose", "why"]),
        (SessionToolSurface.ReinstallBrowser, ["browser"], ["browser"]),
        (SessionToolSurface.PageTool,
            ["session", "name", "arguments", "page", "why"],
            ["session", "name", "arguments", "why"]),
        (SessionToolSurface.WaitForResult, ["call"], ["call"]),
    ];

    /// <summary>
    /// Phrases of upstream's descriptions that a model acts on: what a tool costs, what it refuses, that it
    /// is dangerous. Each has to survive our rewrite of the surface.
    /// </summary>
    private static readonly (string Tool, string Phrase)[] LoadBearingUpstreamPhrases =
    [
        // These tell a model that this is not an ordinary tool.
        ("browser_run_code_unsafe", "RCE-equivalent"),
        ("browser_run_code_unsafe", "executes arbitrary JavaScript in the Playwright server process"),

        // Names the tool the number comes from. Without it the number cannot be guessed.
        ("browser_network_request", "Use the number from browser_network_requests"),

        // Says that the config is the resolved one, which is why one calls it and does not read the file.
        ("browser_get_config", "after merging CLI options, environment variables and config file"),

        ("browser_storage_state", "cookies, local storage"),
    ];

    /// <summary>What <c>browserai_init</c>'s description must say beside what its arguments mean.</summary>
    /// <remarks>
    /// It is what a model reads as it makes a session, so what the session does to the directory stands
    /// there, and how long it is kept. Phrases and not whole sentences, so that the text can be reworded
    /// and the facts stay.
    /// </remarks>
    private static readonly string[] RequiredInitPhrases =
    [
        // The directory can be any path, a browser profile in use among them, so the text says what that does.
        "real Chrome profile",

        // What the directory already holds is counted and held back once, and is deleted with the session.
        "One that already holds files is held back once",
        "live cookies and logins",
        SessionToolSurface.Destroy + " deletes every other file in it too",

        // How long a session is kept, with the tool that ends it: without the name a model cannot act on it.
        "Nothing here expires",
        "never deletes a session directory",
        SessionToolSurface.Destroy,
    ];

    /// <summary>
    /// The ten tools that the <c>network</c>, <c>pdf</c> and <c>testing</c> capabilities bring, written
    /// here as well as in the product.
    /// </summary>
    /// <remarks>
    /// Read from <see cref="SessionToolSurface.NewlyGrantedTools"/>, the list would agree with the product
    /// by itself and could never fail.
    /// </remarks>
    private static readonly string[] TheNewlyGrantedTen =
    [
        "browser_route",
        "browser_route_list",
        "browser_unroute",
        "browser_network_state_set",
        "browser_pdf_save",
        "browser_generate_locator",
        "browser_verify_element_visible",
        "browser_verify_text_visible",
        "browser_verify_list_visible",
        "browser_verify_value",
    ];

    /// <summary>
    /// The five of them that help to write tests. They are denied: granted to the child and kept out of the
    /// list.
    /// </summary>
    private static readonly string[] TheTestHelpersDropped =
    [
        "browser_generate_locator",
        "browser_verify_element_visible",
        "browser_verify_text_visible",
        "browser_verify_list_visible",
        "browser_verify_value",
    ];

    /// <summary>
    /// Every capability is granted to every session, and the tools that come with them are in the surface a
    /// model reads, except the five that are denied.
    /// </summary>
    [Test]
    public async Task EverySessionGetsEveryCapabilityAndTheNewlyGrantedTenAreInTheSurface()
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(
            toolsList: await UpstreamSurface.SnapshotToolsListResultAsync());

        var advertised = Advertised(rig.ToolsList);
        var missing = new List<string>();

        // 1. The two lists agree, in both directions.
        missing.AddRange(TheNewlyGrantedTen
            .Where(tool => !SessionToolSurface.NewlyGrantedTools.Contains(tool, StringComparer.Ordinal))
            .Select(tool => $"'{tool}' is expected to be a newly-granted tool and the product does not list it"));

        missing.AddRange(SessionToolSurface.NewlyGrantedTools
            .Where(tool => !TheNewlyGrantedTen.Contains(tool, StringComparer.Ordinal))
            .Select(tool => $"the product lists '{tool}' as newly granted and this test does not expect it"));

        // 2. Each of the ten is in the surface by name, or is one of the five that are denied and is not. A
        // count would be satisfied by a wrong tool as well.
        missing.AddRange(TheNewlyGrantedTen
            .Where(tool => !TheTestHelpersDropped.Contains(tool, StringComparer.Ordinal) && !advertised.ContainsKey(tool))
            .Select(tool => $"'{tool}' is not in the advertised surface"));

        missing.AddRange(TheTestHelpersDropped
            .Where(advertised.ContainsKey)
            .Select(tool => $"'{tool}' is denied and is still in the advertised surface"));

        // 3. Each exists in a child that is launched with the granted capabilities. A tool in `tools/list`
        // whose capability the session's config does not name is answered with "unknown tool".
        var reachable = await UpstreamSurface.ForAsync(BrowserConfiguration.GrantedCapabilities);

        missing.AddRange(TheNewlyGrantedTen
            .Where(tool => !reachable.Contains(tool, StringComparer.Ordinal))
            .Select(tool => $"'{tool}' does not exist in a child launched with the granted capabilities"));

        // 4. Every capability of upstream's that carries a tool is unconditional or is named in the generated
        // config.
        foreach (var capability in await UpstreamSurface.CapabilitiesCarryingToolsAsync())
        {
            if (!(await UpstreamSurface.UnconditionalCapabilitiesAsync()).Contains(capability, StringComparer.Ordinal)
                && !BrowserConfiguration.GrantedCapabilities.Contains(capability, StringComparer.Ordinal))
            {
                missing.Add($"upstream's '{capability}' capability carries tools and no session is granted it");
            }
        }

        // 5. `browser_run_code_unsafe` is none of the ten: it is `core`, so every session has it whatever is
        // granted.
        if (SessionToolSurface.NewlyGrantedTools.Contains("browser_run_code_unsafe", StringComparer.Ordinal))
        {
            missing.Add("browser_run_code_unsafe is listed as newly granted; it is core and always was");
        }

        if (!(await UpstreamSurface.DefaultSurfaceAsync()).Contains("browser_run_code_unsafe", StringComparer.Ordinal))
        {
            missing.Add("browser_run_code_unsafe is not in upstream's default surface, so the claim that it is core is stale");
        }

        // 6. The warning about mocked responses is a BrowserAI note on the two tools it is about, behind
        // upstream's own unchanged description, and is not in the server instructions.
        foreach (var (tool, phrases) in new[]
        {
            ("browser_route", (string[])["mocked response", "browser_unroute", "'why'"]),
            ("browser_network_state_set", (string[])["offline", "'why'"]),
        })
        {
            var upstream = (await UpstreamSurface.SnapshotDescriptionsAsync()).Single(entry => entry.Name == tool).Description;
            var description = (string?)advertised[tool]?["description"] ?? string.Empty;

            if (!description.StartsWith(upstream + SessionToolSurface.NoteMarker, StringComparison.Ordinal))
            {
                missing.Add($"{tool}'s description is not upstream's own bytes followed by a BrowserAI note");
            }

            var note = description.Length > upstream.Length ? description[upstream.Length..] : string.Empty;

            missing.AddRange(phrases
                .Where(phrase => !note.Contains(phrase, StringComparison.Ordinal))
                .Select(phrase => $"{tool}'s BrowserAI note does not say '{phrase}'"));
        }

        if (ServerInstructions.Text.Contains("browser_route", StringComparison.Ordinal))
        {
            missing.Add("the server instructions still carry the mocking warning, which moved to the tools it is about");
        }

        // 7. Headed or not changes the window and nothing else: both generated configs carry the same
        // capabilities.
        var headless = await CapabilitiesOfAsync(headed: false);
        var headed = await CapabilitiesOfAsync(headed: true);

        if (headless != headed)
        {
            missing.Add($"a headed session's capabilities ({headed}) differ from a headless one's ({headless})");
        }

        await Assert.That(string.Join(Environment.NewLine, missing)).IsEmpty();

        // Not vacuous, by count: 58 tools of upstream's outside the ten that are allowed, plus the ten, minus
        // the five that are denied. The 58 moves when upstream adds or drops a tool and when a verdict
        // changes, so read which it was before changing the number.
        await Assert.That(advertised.Count(entry => !SessionToolSurface.IsAuthored(entry.Key)))
            .IsEqualTo(58 + TheNewlyGrantedTen.Length - TheTestHelpersDropped.Length);
    }

    /// <summary>The generated config's capability list, as JSON, with a window or without one.</summary>
    private static async Task<string> CapabilitiesOfAsync(bool headed) =>
        BrowserConfiguration.ForSession(
            SessionPath.For(Path.Combine(await ScratchRoot.PathAsync(), $"capabilities-{(headed ? "headed" : "headless")}")),
            headed,
            SessionManager.DefaultBrowser,
            transcript: false,
            RunOptions.Default)
        .Opinions.Single(opinion => opinion.Path == "capabilities").Value.ToJsonString();

    [Test]
    public async Task TheInstructionsStringFitsTheClientsSilentTruncationBudget()
    {
        // In characters, because that is what the client counts: Claude Code up to 2.1.295 cuts at 2,048
        // UTF-16 characters and says nothing (internals/kb/ai-apps.md).
        await Assert.That(ServerInstructions.CharacterCount).IsLessThanOrEqualTo(ServerInstructions.MaximumCharacters);

        // Not empty, and really sent.
        await Assert.That(ServerInstructions.CharacterCount).IsGreaterThan(400);

        // The byte count is reported beside it and gates nothing.
        await Assert.That(ServerInstructions.ByteCount).IsGreaterThanOrEqualTo(ServerInstructions.CharacterCount);

        // Off the wire, because a text the server never sends is the same as none.

        await using var rig = await McpTestHarness.ThroughTheProxyAsync();
        var initialize = await rig.Client.RoundTripAsync("initialize", new JsonObject
        {
            ["protocolVersion"] = TestDefaults.CallerProtocolVersion,
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "budget-probe", ["version"] = "0" },
        });

        await Assert.That((string?)initialize["instructions"]).IsEqualTo(ServerInstructions.Text);
    }

    /// <summary>
    /// The server instructions, whole: only rules that span tools. Advice about one tool stands at that
    /// tool.
    /// </summary>
    /// <remarks>
    /// Held as a whole because the text is short and is the first thing a model reads: a change to it is
    /// made on purpose or is red here.
    /// </remarks>
    [Test]
    public async Task TheInstructionsAreTheLeanTextThatKeepsOnlyRulesSpanningTools()
    {
        const string Expected =
            "BrowserAI drives a real browser through sessions. A session is a directory holding the browser profile (logins, cookies), downloads, screenshots and a log of every call. "
            + "Start with browserai_init for a new session or browserai_resume for an existing one; both answer with the session's directory path, which you pass as 'session' to the browser tools.\n\n"
            + "Every call to an existing session takes a 'why': write why you are making it, not what it does. It goes in the session's record, and browserai_catch_up reads it back beside what the directory holds now: "
            + "call it when you arrive at a session you did not create, and before you destroy one.\n\n"
            + "BrowserAI manages its own browsers. If a browser is missing or broken, call browserai_reinstall_browser.\n\n"
            + "Nothing but browserai_destroy deletes a session: destroy yours when the work is done, and promptly if it held a login.";

        await Assert.That(ServerInstructions.Text).IsEqualTo(Expected);
        await Assert.That(ServerInstructions.CharacterCount).IsLessThanOrEqualTo(ServerInstructions.MaximumCharacters);

        // Every tool the text names is one this build has.
        foreach (var tool in new[] { SessionToolSurface.Init, SessionToolSurface.Resume, SessionToolSurface.CatchUp, SessionToolSurface.ReinstallBrowser, SessionToolSurface.Destroy })
        {
            await Assert.That(Expected).Contains(tool);
        }
    }

    /// <summary>The tools that take no <c>why</c> are exactly the ones that are about no existing session, as the instructions say.</summary>
    [Test]
    public async Task EveryToolForAnExistingSessionTakesAWhyAndNoOtherDoes()
    {
        var tools = SessionToolSurface.Rewrite(UpstreamToolList.Compiled.Result(), RepositoryVerdicts.Committed)["tools"]!.AsArray();

        var withoutAWhy = tools
            .Where(tool => tool!["inputSchema"]!["properties"]?[SessionToolSurface.WhyParameter] is null)
            .Select(tool => (string)tool!["name"]!)
            .ToList();

        await Assert.That(withoutAWhy).IsEquivalentTo(
            [SessionToolSurface.Init, SessionToolSurface.List, SessionToolSurface.ReinstallBrowser, SessionToolSurface.WaitForResult]);

        await Assert.That(tools.Count).IsGreaterThan(withoutAWhy.Count);
    }

    [Test]
    public async Task TheDirectoryAndPurposeAdviceIsOnTheArgumentsItIsAbout()
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(
            toolsList: await UpstreamSurface.SnapshotToolsListResultAsync());

        var advertised = Advertised(rig.ToolsList);

        string described(string tool, string argument) =>
            (string?)advertised[tool]?["inputSchema"]?["properties"]?[argument]?["description"] ?? string.Empty;

        var missing = new List<string>();

        foreach (var (tool, argument, phrase) in new[]
        {
            (SessionToolSurface.Init, "directory", "Absolute path"),
            (SessionToolSurface.Init, "directory", "The directory IS the session"),
            (SessionToolSurface.Init, "directory", "name it for the work"),
            (SessionToolSurface.Init, "directory", "Name one that is new or empty"),
            (SessionToolSurface.Init, "directory", "one that already holds files is held back once"),
            (SessionToolSurface.Init, "purpose", "One sentence"),
            (SessionToolSurface.Init, "purpose", "the next agent that meets it"),
            (SessionToolSurface.Resume, "purpose", "the next agent that meets it"),

            // The list shows the newest purpose alone, so half a sentence would be all that the next agent reads.
            (SessionToolSurface.Resume, "purpose", "it REPLACES the recorded purpose"),
        })
        {
            if (!described(tool, argument).Contains(phrase, StringComparison.Ordinal))
            {
                missing.Add($"{tool}'s '{argument}' does not say '{phrase}'");
            }
        }

        if (ServerInstructions.Text.Contains("Supply an absolute directory", StringComparison.Ordinal))
        {
            missing.Add("the server instructions still carry the directory and purpose paragraph, which moved to the arguments");
        }

        await Assert.That(string.Join(Environment.NewLine, missing)).IsEmpty();
    }

    /// <summary>
    /// The model is told, before it calls anything, that BrowserAI manages the browsers and that
    /// <c>browserai_reinstall_browser</c> is the repair.
    /// </summary>
    /// <remarks>
    /// Every published advice about a broken Playwright install is <c>npx playwright install</c>. Here that
    /// fails, or puts a second set of browsers where BrowserAI never looks. The mistake is made instead of
    /// calling a tool, so no tool's description can prevent it. Held as a whole sentence, because each half
    /// is useless without the other.
    /// </remarks>
    [Test]
    public async Task TheBrowserInstallationSentenceIsInTheInstructionsAndInsideTheBudget()
    {
        // The positive sentence: what BrowserAI does and what to call. The npx advice is not repeated in the
        // first text a model reads.
        const string Sentence =
            "BrowserAI manages its own browsers. If a browser is missing or broken, call browserai_reinstall_browser.";

        await Assert.That(ServerInstructions.Text).Contains(Sentence);
        await Assert.That(ServerInstructions.Text).DoesNotContain("npx");

        // The tool that really exists, and not a name somebody typed.
        await Assert.That(Sentence).Contains(SessionToolSurface.ReinstallBrowser);

        // Asserted here as well, because a sentence past the client's cut is read by nobody.
        await Assert.That(ServerInstructions.CharacterCount).IsLessThanOrEqualTo(ServerInstructions.MaximumCharacters);

        // It is on the wire too, and not only in the constant.
        await using var rig = await McpTestHarness.ThroughTheProxyAsync();

        var initialize = await rig.Client.RoundTripAsync("initialize", new JsonObject
        {
            ["protocolVersion"] = TestDefaults.CallerProtocolVersion,
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "install-sentence-probe", ["version"] = "0" },
        });

        await Assert.That((string?)initialize["instructions"]).Contains(Sentence);
    }

    /// <summary>
    /// What <c>fullPage: true</c> costs is a BrowserAI note on the screenshot tool, behind upstream's own
    /// unchanged description, and is not in the server instructions.
    /// </summary>
    /// <remarks>
    /// Nothing scales a picture down on the way back, so a model receives, and pays for, all the page
    /// renders (internals/kb/playwright.md). Upstream's own text does not say that. The
    /// phrases are held and not the sentence.
    /// </remarks>
    [Test]
    public async Task TheFullPageScreenshotCostIsANoteOnTheScreenshotToolAndNotInTheInstructions()
    {
        var missing = new List<string>();

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(
            toolsList: await UpstreamSurface.SnapshotToolsListResultAsync());

        var advertised = Advertised(rig.ToolsList);
        var upstreamScreenshot = (await UpstreamSurface.SnapshotDescriptionsAsync())
            .Single(tool => tool.Name == "browser_take_screenshot").Description;
        var description = (string?)advertised["browser_take_screenshot"]?["description"] ?? string.Empty;

        if (!description.StartsWith(upstreamScreenshot + SessionToolSurface.NoteMarker, StringComparison.Ordinal))
        {
            missing.Add("browser_take_screenshot's description is not upstream's own bytes followed by a BrowserAI note");
        }

        var note = description.Length > upstreamScreenshot.Length ? description[upstreamScreenshot.Length..] : string.Empty;

        foreach (var required in RequiredFullPageCostPhrases)
        {
            if (!note.Contains(required, StringComparison.Ordinal))
            {
                missing.Add($"browser_take_screenshot's BrowserAI note does not say '{required}', so nothing tells a model what a full-page screenshot costs before it takes one");
            }

            if (ServerInstructions.Text.Contains(required, StringComparison.Ordinal))
            {
                missing.Add($"the server instructions still say '{required}', which moved to the tool it is about");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, missing)).IsEmpty();
    }

    /// <summary>
    /// What the note on <c>fullPage</c> has to keep saying, however it is worded: the argument's name, that
    /// the cost has no cap, and the way to pay nothing.
    /// </summary>
    private static readonly string[] RequiredFullPageCostPhrases =
    [
        "'fullPage: true'",
        "grows with the page",
        "'filename'",
    ];

    /// <summary>
    /// Every tool that takes coordinates carries a note to ask <c>browser_snapshot</c> for boxes first, and
    /// both names in that note are real.
    /// </summary>
    /// <remarks>
    /// A session's snapshots carry no boxes, because the generated config leaves them off: they would make
    /// every snapshot far bigger. Without boxes there are no coordinates, and the <c>browser_mouse_*_xy</c>
    /// tools take nothing else. The names are held against upstream's own snapshot, because a model acts on
    /// them and fails when they are gone.
    /// </remarks>
    [Test]
    public async Task EveryCoordinateToolCarriesANoteToAskForBoxesFirst()
    {
        var missing = new List<string>();

        var tools = JsonNode.Parse(await UpstreamSurface.SnapshotToolsListResultAsync())!["tools"]!.AsArray().OfType<JsonObject>().ToList();

        var snapshot = tools.Single(tool => (string?)tool["name"] == "browser_snapshot");

        if ((string?)snapshot["inputSchema"]?["properties"]?["boxes"]?["type"] != "boolean")
        {
            missing.Add("browser_snapshot no longer takes a boolean 'boxes' in upstream's snapshot, so the note names a parameter that is not there");
        }

        var coordinateTools = tools
            .Where(tool => (string?)tool["name"] is { } name
                && name.StartsWith("browser_mouse_", StringComparison.Ordinal)
                && name.EndsWith("_xy", StringComparison.Ordinal))
            .ToList();

        if (coordinateTools.Count is 0)
        {
            missing.Add("no tool in upstream's snapshot matches browser_mouse_*_xy, so the note is on a family of tools that is not there");
        }

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(
            toolsList: await UpstreamSurface.SnapshotToolsListResultAsync());

        var advertised = Advertised(rig.ToolsList);

        foreach (var tool in coordinateTools)
        {
            var name = (string)tool["name"]!;
            var required = (tool["inputSchema"]?["required"]?.AsArray() ?? []).Select(node => (string?)node).ToList();

            if (!required.Contains("x") && !required.Contains("startX"))
            {
                missing.Add($"{name} matches browser_mouse_*_xy and requires no coordinate");
            }

            var upstream = (string?)tool["description"] ?? string.Empty;
            var description = (string?)advertised[name]?["description"] ?? string.Empty;

            if (!description.StartsWith(upstream + SessionToolSurface.NoteMarker, StringComparison.Ordinal))
            {
                missing.Add($"{name}'s description is not upstream's own bytes followed by a BrowserAI note");
                continue;
            }

            missing.AddRange(RequiredBoxesPhrases
                .Where(phrase => !description[upstream.Length..].Contains(phrase, StringComparison.Ordinal))
                .Select(phrase => $"{name}'s BrowserAI note does not say '{phrase}'"));
        }

        if (ServerInstructions.Text.Contains("'boxes: true'", StringComparison.Ordinal))
        {
            missing.Add("the server instructions still carry the boxes line, which moved to the tools it is about");
        }

        await Assert.That(string.Join(Environment.NewLine, missing)).IsEmpty();
    }

    /// <summary>
    /// What the note on boxes has to keep saying, however it is worded: the tool to call and the argument
    /// to pass.
    /// </summary>
    private static readonly string[] RequiredBoxesPhrases =
    [
        "browser_snapshot",
        "'boxes: true'",
    ];

    /// <summary>
    /// The <c>transcript</c> argument says what it writes, upstream's <c>session.md</c> with every browser
    /// call of the run, and that typed passwords land in it, in the same words on both tools that take it.
    /// </summary>
    /// <remarks>
    /// What it switches on is upstream's <c>saveSession</c>, and no Playwright trace. The generator and
    /// upstream's own code are read as well, because the description is only true for as long as both do
    /// what it says. The part that needs the payload comes last, so a machine without one checks the rest
    /// before it skips.
    /// </remarks>
    [Test]
    public async Task TheTranscriptArgumentSaysWhatItWritesAndThatTypedPasswordsLandInIt()
    {
        var missing = new List<string>();

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(
            toolsList: await UpstreamSurface.SnapshotToolsListResultAsync());

        var advertised = Advertised(rig.ToolsList);
        var descriptions = new List<string>();

        foreach (var tool in new[] { SessionToolSurface.Init, SessionToolSurface.Resume })
        {
            var properties = advertised[tool]?["inputSchema"]?["properties"]?.AsObject();
            var description = (string?)properties?["transcript"]?["description"];

            if (description is null)
            {
                missing.Add($"{tool} advertises no 'transcript'");
                continue;
            }

            descriptions.Add(description);

            foreach (var phrase in RequiredTranscriptPhrases)
            {
                if (!description.Contains(phrase, StringComparison.Ordinal))
                {
                    missing.Add($"{tool}'s 'transcript' description does not say '{phrase}'");
                }
            }

            foreach (var phrase in ForbiddenTranscriptPhrases)
            {
                if (description.Contains(phrase, StringComparison.Ordinal))
                {
                    missing.Add($"{tool}'s 'transcript' description still says '{phrase}', which the rename made unnecessary");
                }
            }

            if (properties!.ContainsKey("tracing"))
            {
                missing.Add($"{tool} still advertises 'tracing'");
            }
        }

        if (descriptions.Distinct(StringComparer.Ordinal).Count() > 1)
        {
            missing.Add("browserai_init and browserai_resume describe 'transcript' in two different texts");
        }

        if (ServerInstructions.Text.Contains("tracing", StringComparison.Ordinal)
            || ServerInstructions.Text.Contains("transcript", StringComparison.Ordinal)
            || ServerInstructions.Text.Contains("session.md", StringComparison.Ordinal))
        {
            missing.Add("the server instructions still carry a clause about the transcript, which belongs in the description of the argument");
        }

        var session = SessionPath.For(Path.Combine(await ScratchRoot.PathAsync(), "generator-transcript"));

        foreach (var transcript in new[] { true, false })
        {
            var config = JsonNode.Parse(BrowserConfiguration.ForSession(session, headed: false, ProvisionedBrowsers.Chromium, transcript, RunOptions.Default).Json)!;

            if ((bool?)config["saveSession"] != transcript)
            {
                missing.Add($"'transcript: {(transcript ? "true" : "false")}' generates saveSession {config["saveSession"]?.ToJsonString() ?? "<absent>"}, so the description no longer says what it switches on");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, missing)).IsEmpty();

        // Upstream's half, read out of the code that runs.
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var bundle = await File.ReadAllTextAsync(Path.Combine(
            RepositoryPayload.Layout.Root,
            "mcp",
            "node_modules",
            "playwright-core",
            "lib",
            "coreBundle.js"));

        await Assert.That(bundle).Contains("this._config.saveSession ? await SessionLog.create(", StringComparison.Ordinal);
        await Assert.That(bundle).Contains("`session-${Date.now()}`", StringComparison.Ordinal);
        await Assert.That(bundle).Contains(", \"session.md\");", StringComparison.Ordinal);
    }

    /// <summary>
    /// What the <c>transcript</c> description has to keep saying, however it is worded: the file it writes,
    /// that what is typed into a page is in it, and that every call states it.
    /// </summary>
    private static readonly string[] RequiredTranscriptPhrases =
    [
        "session.md",
        "passwords included",
        "plain text",
        "True or false, required on every call",
    ];

    /// <summary>
    /// What the <c>transcript</c> description must not carry: an explanation of what it is not.
    /// </summary>
    private static readonly string[] ForbiddenTranscriptPhrases =
    [
        "Playwright trace",
        "browser_start_tracing",
        "browser_stop_tracing",
    ];

    [Test]
    public async Task EveryToolDescriptionFitsTheSameBudget()
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(
            toolsList: await UpstreamSurface.SnapshotToolsListResultAsync());

        var advertised = Advertised(rig.ToolsList);
        var oversized = new List<string>();

        foreach (var (name, tool) in advertised)
        {
            var description = (string?)tool?["description"] ?? string.Empty;

            if (description.Length > SessionToolSurface.DescriptionMaximumCharacters)
            {
                oversized.Add(
                    $"{name}: {description.Length} characters ({Encoding.UTF8.GetByteCount(description)} bytes), "
                    + $"over the {SessionToolSurface.DescriptionMaximumCharacters} the client silently truncates at");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, oversized)).IsEmpty();

        // The whole surface and not a sample: the authored tools plus every tool upstream can expose, minus
        // those that are denied. The numbers are read from the committed snapshot and the verdict file, so a
        // new tool upstream needs no edit here.
        var advertisedUpstream = (await UpstreamSurface.SnapshotDescriptionsAsync())
            .Count(entry => !RepositoryVerdicts.Committed.IsWithheldFromTheSurface(entry.Name));

        await Assert.That(advertisedUpstream).IsEqualTo(await UpstreamSurface.SnapshotToolCountAsync() - RepositoryVerdicts.Count);
        await Assert.That(advertised.Count).IsEqualTo(SessionToolSurface.Names.Count + advertisedUpstream);
    }

    [Test]
    public async Task TheCreationToolsDescriptionCarriesTheProfileWarningAndTheRetentionPolicy()
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(
            toolsList: await UpstreamSurface.SnapshotToolsListResultAsync());

        var description = (string?)Advertised(rig.ToolsList)[SessionToolSurface.Init]?["description"] ?? string.Empty;
        var missing = new List<string>();

        foreach (var required in RequiredInitPhrases)
        {
            if (!description.Contains(required, StringComparison.Ordinal))
            {
                missing.Add($"browserai_init's description no longer says '{required}'");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, missing)).IsEmpty();

        // The phrases above stand near the end of the description, which is what a cut takes first.
        await Assert.That(description.Length).IsLessThanOrEqualTo(SessionToolSurface.DescriptionMaximumCharacters);
    }

    [Test]
    public async Task EveryLoadBearingUpstreamPhraseSurvivesOurRewrite()
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(
            toolsList: await UpstreamSurface.SnapshotToolsListResultAsync());

        var advertised = Advertised(rig.ToolsList);
        var lost = new List<string>();

        foreach (var (tool, phrase) in LoadBearingUpstreamPhrases)
        {
            var description = (string?)advertised[tool]?["description"];

            if (description is null)
            {
                lost.Add($"{tool}: not in the advertised surface at all, so its declared phrase cannot be checked");
                continue;
            }

            if (!description.Contains(phrase, StringComparison.Ordinal))
            {
                lost.Add($"{tool}: lost '{phrase}' -- either our rewrite dropped it or upstream reworded it, and both are changes nobody adjudicated");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, lost)).IsEmpty();
    }

    /// <summary>
    /// Who deletes a session is said in all three places a model reads before it can act on it: the agent
    /// that made it.
    /// </summary>
    /// <remarks>
    /// BrowserAI deletes nothing by itself. A model that reads only that nothing expires leaves a signed-in
    /// session on the disk. The <c>instructions</c> arrive before the first call, <c>browserai_init</c>'s
    /// description as a session is made, and <c>browserai_destroy</c>'s as one is ended. The phrases are
    /// held and not the sentences.
    /// </remarks>
    [Test]
    public async Task TheAgentIsToldThatDestroyingTheSessionsItMakesIsItsOwnJob()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SliceRun.SharedAsync();

        await Assert.That(MissingFromTheWire(run, RequiredDeletionResponsibilityPhrases)).IsEmpty();
    }

    /// <summary>Whose job it is to destroy a session, and where that is said.</summary>
    private static readonly (string Surface, string Phrase)[] RequiredDeletionResponsibilityPhrases =
    [
        // The short line, in the text that arrives before the first call.
        ("instructions", "Nothing but browserai_destroy deletes a session"),
        ("instructions", "destroy yours when the work is done"),
        ("instructions", "promptly if it held a login"),

        // Where the session is made, beside how long it is kept.
        (SessionToolSurface.Init, "never deletes a session directory"),
        (SessionToolSurface.Init, "the agent that made a session destroys it"),
        (SessionToolSurface.Init, "promptly when it held a login"),

        // Where it is ended, with the reason a login is urgent: the cookies are in the profile, and not in
        // anything a tool call put there.
        (SessionToolSurface.Destroy, "the agent that created a session destroys it"),
        (SessionToolSurface.Destroy, "cookies and logins live in the profile"),
    ];

    /// <summary>
    /// <c>browser_file_upload</c> reaches a file only inside the session's <c>output</c> folder, and the
    /// model is told so where the session directory is explained.
    /// </summary>
    /// <remarks>
    /// <para>
    /// BrowserAI sets that limit: it writes <c>allowUnrestrictedFileAccess</c> as <see langword="false"/>
    /// and points both of upstream's roots at that folder. A file elsewhere is answered with upstream's
    /// "File access denied" and no reason.
    /// </para>
    /// <para>
    /// The sentence is on <c>browserai_init</c>, and the upstream tool's own description stays upstream's
    /// bytes, which is the second assertion.
    /// </para>
    /// </remarks>
    [Test]
    public async Task TheOnlyFolderAFileCanBeUploadedFromIsNamedWhereTheSessionDirectoryIs()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SliceRun.SharedAsync();
        var missing = MissingFromTheWire(run, RequiredUploadRootPhrases);
        var descriptions = DescriptionsOnTheWire(run);
        var upstream = (await UpstreamSurface.SnapshotDescriptionsAsync())
            .Single(tool => tool.Name == "browser_file_upload").Description;

        if (descriptions.TryGetValue("browser_file_upload", out var advertised) && advertised != upstream)
        {
            missing += $"{Environment.NewLine}browser_file_upload's description is not upstream's own bytes -- the roots sentence belongs on browserai_init, not appended to the tool";
        }

        await Assert.That(missing).IsEmpty();
    }

    /// <summary>What has to say where a file to upload must stand.</summary>
    private static readonly (string Surface, string Phrase)[] RequiredUploadRootPhrases =
    [
        (SessionToolSurface.Init, "browser_file_upload"),
        (SessionToolSurface.Init, "'output' folder"),
        (SessionToolSurface.Init, "copy it in there first"),
        (SessionToolSurface.Init, "the copy goes when the session does"),
    ];

    /// <summary>
    /// That destroying a session takes everything in its directory with it is said before it runs.
    /// </summary>
    /// <remarks>
    /// A model that has made screenshots and downloads reads "deletes the whole directory" as being about
    /// the session and not about its own work, so the text names them.
    /// </remarks>
    [Test]
    public async Task DestroyingASessionIsSaidToTakeTheScreenshotsAndDownloadsWithIt()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SliceRun.SharedAsync();

        await Assert.That(MissingFromTheWire(run, RequiredDestroyScopePhrases)).IsEmpty();
    }

    /// <summary>What has to say what a destroy removes.</summary>
    private static readonly (string Surface, string Phrase)[] RequiredDestroyScopePhrases =
    [
        (SessionToolSurface.Destroy, "deletes the whole directory: profile, output, downloads"),
        (SessionToolSurface.Destroy, "Move out what you want to keep first"),

        // The whole directory, whoever made what is in it.
        (SessionToolSurface.Destroy, "If the session was made in a directory that already held other files, those are deleted too"),

        // Reading the sizes first is the instruction, so the tool that gives them is named.
        (SessionToolSurface.Destroy, SessionToolSurface.CatchUp),

        (SessionToolSurface.Init, "screenshots and downloads included"),
    ];

    /// <summary>
    /// A session directory is moved by hand, and <c>browserai_resume</c> says so, and that a copy
    /// duplicates its logins.
    /// </summary>
    /// <remarks>
    /// There is no tool for it, and a model that finds neither a tool nor a sentence concludes that a
    /// session stays where it was made. Resume finds a copy only afterwards, when a second directory
    /// already holds the same logins.
    /// </remarks>
    [Test]
    public async Task MovingASessionDirectoryByHandIsOnTheResumeDescription()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SliceRun.SharedAsync();

        await Assert.That(MissingFromTheWire(run, RequiredMoveByHandPhrases)).IsEmpty();
    }

    /// <summary>What has to say that a session is moved by hand.</summary>
    private static readonly (string Surface, string Phrase)[] RequiredMoveByHandPhrases =
    [
        (SessionToolSurface.Resume, "no move tool and no copy tool"),
        (SessionToolSurface.Resume, "while no browser is open on it"),
        (SessionToolSurface.Resume, "resume it at its new path"),
        (SessionToolSurface.Resume, "duplicates every login the session holds"),
    ];

    /// <summary>
    /// Every required phrase that is not on the published binary's own wire, one per line.
    /// </summary>
    /// <remarks>
    /// Off the wire and not off the constants: these texts are put together from parts, and one that stands
    /// in the source and never reaches <c>tools/list</c> is the failure to catch. A tool that is not on the
    /// wire is reported as a loss and does not throw, so one renamed tool does not hide the other rows.
    /// </remarks>
    private static string MissingFromTheWire(SliceRun run, (string Surface, string Phrase)[] required)
    {
        var descriptions = DescriptionsOnTheWire(run);
        var missing = new List<string>();

        foreach (var (surface, phrase) in required)
        {
            string? text;

            if (surface == "instructions")
            {
                text = (string?)run.InitializeResult["instructions"];
            }
            else if (!descriptions.TryGetValue(surface, out text))
            {
                missing.Add($"{surface}: not on the wire at all, so '{phrase}' cannot be checked");
                continue;
            }

            if (text?.Contains(phrase, StringComparison.Ordinal) != true)
            {
                missing.Add($"{surface}: no longer says '{phrase}'");
            }
        }

        return string.Join(Environment.NewLine, missing);
    }

    /// <summary>
    /// Every advertised tool's <c>description</c>, as the published binary wrote it on the wire.
    /// </summary>
    private static Dictionary<string, string> DescriptionsOnTheWire(SliceRun run)
    {
        var descriptions = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var tool in run.ToolList)
        {
            if (tool?.AsObject() is { } definition && (string?)definition["name"] is { } name)
            {
                descriptions[name] = (string?)definition["description"] ?? string.Empty;
            }
        }

        return descriptions;
    }

    /// <summary>
    /// Every text for a model that the published binary sends, each argument's description too, is within
    /// what a client passes on to the model whole.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A client cuts a longer text and says nothing (<see cref="ClientTruncationBudget"/>). The texts are
    /// read off the wire of the published binary (<see cref="SliceRun"/>) and not from the source, because
    /// they are put together from parts and a schema rewrite.
    /// </para>
    /// <para>
    /// No tool and no argument is named here, so one that upstream adds is covered. It fails at the limit
    /// and not below it. Each tool's whole entry is reported and not asserted: a client that ever gave each
    /// tool one budget would be judged by it.
    /// </para>
    /// </remarks>
    [Test]
    public async Task EveryModelFacingStringFitsTheClientsSilentTruncationBudget()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SliceRun.SharedAsync();
        var measured = new List<ModelFacingString>();
        var entryTotals = new List<(string Tool, int Characters, int Bytes)>();

        measured.Add(ModelFacingString.Of(
            "instructions",
            "initialize.instructions",
            (string?)run.InitializeResult["instructions"]));

        foreach (var tool in run.ToolList)
        {
            if (tool?.AsObject() is not { } definition || (string?)definition["name"] is not { } name)
            {
                continue;
            }

            measured.Add(ModelFacingString.Of("tool", name, (string?)definition["description"]));

            foreach (var (parameter, schema) in definition["inputSchema"]?["properties"]?.AsObject() ?? [])
            {
                measured.Add(ModelFacingString.Of("parameter", $"{name}.{parameter}", (string?)schema?["description"]));
            }

            // Reported and never asserted. Through this encoder and not a plain ToJsonString(), which escapes
            // every character outside ASCII and so reports more bytes than the server writes.
            var entry = definition.ToJsonString(Unminified);
            entryTotals.Add((name, entry.Length, Encoding.UTF8.GetByteCount(entry)));
        }

        await ReportAsync(measured, entryTotals);

        // Characters are what the client counts, so bytes are printed and gate nothing.
        var oversized = measured
            .Where(entry => entry.Gated > BudgetFor(entry.Surface))
            .OrderByDescending(entry => entry.Gated)
            .Select(entry =>
                $"{entry.Surface} '{entry.Name}' is {entry.Characters} characters / {entry.Bytes} bytes, "
                + $"{entry.Gated - BudgetFor(entry.Surface)} over the {BudgetFor(entry.Surface)} the client silently truncates at. "
                + "Everything past the cut is replaced by an ellipsis and '[truncated]' before the model sees it, so it exists in source, reads correctly in review, and never arrives.");

        await Assert.That(string.Join(Environment.NewLine, oversized)).IsEmpty();

        // Not vacuous, on each surface by itself: a rewrite that stopped adding `session`, or a capture with
        // no tools, would leave the assertion above with nothing to check.
        await Assert.That(measured.Count(entry => entry.Surface is "instructions")).IsEqualTo(1);
        await Assert.That(measured.Count(entry => entry.Surface is "tool")).IsEqualTo(run.ToolNames.Count);
        await Assert.That(measured.Count(entry => entry.Surface is "parameter")).IsGreaterThan(100);

        // Every one is a real text. An empty description would fit any budget.
        await Assert.That(measured.Count(entry => entry.Gated is 0)).IsEqualTo(0);
    }

    /// <summary>
    /// Escapes nothing it does not have to, so a measured size is the size the server wrote.
    /// </summary>
    private static readonly System.Text.Json.JsonSerializerOptions Unminified = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>One text for a model, measured both ways.</summary>
    private sealed record ModelFacingString(string Surface, string Name, int Characters, int Bytes)
    {
        /// <summary>The figure the client counts, which is characters and not bytes.</summary>
        public int Gated => Characters;

        /// <summary>Measures one text, and takes an absent one as empty.</summary>
        public static ModelFacingString Of(string surface, string name, string? text) =>
            new(surface, name, text?.Length ?? 0, text is null ? 0 : Encoding.UTF8.GetByteCount(text));
    }

    /// <summary>The limit one surface is held to, in UTF-16 characters.</summary>
    /// <remarks>
    /// The limit on an argument's description is our own: Claude Code 2.1.234 passes one of 20,000
    /// characters on whole.
    /// </remarks>
    private static int BudgetFor(string surface) => surface switch
    {
        "instructions" => ServerInstructions.MaximumCharacters,
        "tool" => SessionToolSurface.DescriptionMaximumCharacters,
        _ => SessionToolSurface.ParameterDescriptionMaximumCharacters,
    };

    /// <summary>
    /// Writes every measured length, sorted, so that a text near the limit is seen on a run that passes.
    /// </summary>
    private static async Task ReportAsync(
        IReadOnlyList<ModelFacingString> measured,
        IReadOnlyList<(string Tool, int Characters, int Bytes)> entryTotals)
    {
        var report = new StringBuilder();

        _ = report.AppendLine("Model-facing string budget, measured off the published binary's own wire.");
        _ = report.AppendLine(CultureInfo.InvariantCulture, $"Per-string budget: {ServerInstructions.MaximumCharacters} UTF-16 characters, cut at > {ServerInstructions.MaximumCharacters} (Claude Code up to 2.1.295).");
        _ = report.AppendLine("The client does NOT cap parameter descriptions at all; that column is a house limit. Bytes are printed and never gated.");

        foreach (var surface in new[] { "instructions", "tool", "parameter" })
        {
            var rows = measured.Where(entry => entry.Surface == surface).OrderByDescending(entry => entry.Gated).ToList();

            _ = report.AppendLine();
            _ = report.AppendLine(CultureInfo.InvariantCulture, $"--- {surface}: {rows.Count} strings, largest {(rows.Count is 0 ? 0 : rows[0].Gated)} characters ---");

            foreach (var row in rows)
            {
                _ = report.AppendLine(
                    CultureInfo.InvariantCulture,
                    $"  {row.Bytes,6} B  {row.Characters,6} c  {row.Gated * 100 / BudgetFor(surface),3}%  {row.Name}");
            }
        }

        _ = report.AppendLine();
        _ = report.AppendLine("--- UNASSERTED: each tool's WHOLE tools/list entry. Claude Code has no limit for a whole tool, so these are for a person to read and are no budget ---");

        foreach (var (tool, characters, bytes) in entryTotals.OrderByDescending(entry => entry.Bytes))
        {
            _ = report.AppendLine(CultureInfo.InvariantCulture, $"  {bytes,6} B  {characters,6} c  {(bytes > ServerInstructions.MaximumCharacters ? "2KB+" : "    ")}  {tool}");
        }

        await (TestContext.Current?.OutputWriter.WriteLineAsync(report.ToString()) ?? Task.CompletedTask);

        try
        {
            var path = Path.Combine(RepositoryLayout.Root.FullName, ".work", "description-budget.txt");

            _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, report.ToString());
        }
        catch (IOException)
        {
            // The written copy is a convenience, so a folder that cannot be written does not turn a good run red.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Test]
    public async Task EveryUpstreamDescriptionArrivesUnchangedAndTheWithheldToolDoesNotArriveAtAll()
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(
            toolsList: await UpstreamSurface.SnapshotToolsListResultAsync());

        var advertised = Advertised(rig.ToolsList);
        var upstream = await UpstreamSurface.SnapshotDescriptionsAsync();
        var offenders = new List<string>();

        foreach (var (name, original) in upstream)
        {
            // A denied tool must be absent, and every other description must be upstream's own to the byte, with
            // the note behind it where there is one.
            if (RepositoryVerdicts.Committed.IsWithheldFromTheSurface(name))
            {
                if (advertised.ContainsKey(name))
                {
                    offenders.Add($"{name}: withheld from the surface, and still in it");
                }

                continue;
            }

            if (!advertised.ContainsKey(name))
            {
                offenders.Add($"{name}: upstream advertises it and BrowserAI does not");
                continue;
            }

            var rewritten = (string?)advertised[name]?["description"] ?? string.Empty;

            // Equality and not a prefix, because a prefix check passes whatever is appended. The note is the one
            // tool-verdicts.json declares for that tool.
            var expected = RepositoryVerdicts.Committed.Find(name)?.Note is { } note
                ? original + SessionToolSurface.NoteMarker + note
                : original;

            if (!string.Equals(rewritten, expected, StringComparison.Ordinal))
            {
                offenders.Add($"{name}: the advertised description is not upstream's own, byte for byte{(expected.Length == original.Length ? string.Empty : ", followed by the note tool-verdicts.json declares")}");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();

        // Not vacuous: with nothing advertised, none of the checks above would have run. The authored tools
        // are in that dictionary too, so the sum names both.
        await Assert.That(advertised.Count).IsEqualTo(SessionToolSurface.Names.Count + upstream.Count - RepositoryVerdicts.Count);

        foreach (var denial in RepositoryVerdicts.TheDenials)
        {
            await Assert.That(advertised.ContainsKey(denial.Name)).IsFalse();
        }

        // No refusal that BrowserAI does not make, and no denied tool, is named in any description. The
        // control comes first, because a sweep that matches nothing looks like a clean surface.
        var everyDescription = string.Concat(advertised.Values.Select(tool => (string?)tool?["description"] ?? string.Empty));

        await Assert.That(everyDescription).Contains("Take a screenshot of the current page");

        foreach (var gone in (string[])
        [
            "needs a session created in",
            "is not one this build has classified",
            "refuses every browser tool",
            "BrowserAI refuses this",
            .. RepositoryVerdicts.TheDenials.Select(denial => denial.Name),
        ])
        {
            await Assert.That(everyDescription).DoesNotContain(gone);
        }
    }

    [Test]
    public async Task NoConditionalCompilationReachesTheEnforcementPath()
    {
        // The suite tests one build, so a released binary has to decide as that one does: an `#if` here would
        // make the tests above say nothing about what is shipped. These files decide which child a call goes
        // to, which capabilities a session gets and which tool is refused. A named file that is missing is an
        // offence, so the list cannot shrink by accident.
        string[] enforcement =
        [
            "src/BrowserAI/Sessions/ToolVerdicts.cs",
            "src/BrowserAI/Runtime/BrowserConfiguration.cs",
            "src/BrowserAI/Sessions/SessionErrors.cs",
            "src/BrowserAI/Proxy/BrowserProxy.cs",
            "src/BrowserAI/Proxy/ServerInstructions.cs",
        ];

        string[] forbidden = ["#if", "#else", "#elif", "[Conditional", "System.Diagnostics.Conditional"];
        var offenders = new List<string>();

        foreach (var relative in enforcement)
        {
            var file = new FileInfo(Path.Combine(RepositoryLayout.Root.FullName, relative));

            if (!file.Exists)
            {
                offenders.Add($"{relative}: missing, so this scan no longer covers the path it names");
                continue;
            }

            // Comments are taken out, because these files say in words that they carry no `#if`.
            var code = await RepositoryLayout.ReadCodeAsync(file);

            offenders.AddRange(forbidden
                .Where(needle => code.Contains(needle, StringComparison.Ordinal))
                .Select(needle => $"{relative}: carries '{needle}' on the enforcement path"));
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();
    }

    [Test]
    public async Task NoEnvironmentVariableOrLaunchSwitchReachesTheEnforcementPath()
    {
        // The same rule at run time: a variable read here would let one binary take two decisions, and nothing
        // about the second would look different. A variable that dropped a capability would look like upstream
        // not knowing the tool.
        //
        // Whoever wants to see why a call was refused uses `debug` on init or resume, which raises the log
        // level and changes no decision.
        string[] enforcement =
        [
            "src/BrowserAI/Sessions/ToolVerdicts.cs",
            "src/BrowserAI/Runtime/BrowserConfiguration.cs",
            "src/BrowserAI/Sessions/SessionErrors.cs",
            "src/BrowserAI/Proxy/ServerInstructions.cs",
        ];

        string[] forbidden =
        [
            "Environment.GetEnvironmentVariable",
            "Environment.GetEnvironmentVariables",
            "Environment.GetCommandLineArgs",
            "AppContext.TryGetSwitch",
            "Debugger.IsAttached",
            "RuntimeFeature",
        ];

        var offenders = new List<string>();

        foreach (var relative in enforcement)
        {
            var file = new FileInfo(Path.Combine(RepositoryLayout.Root.FullName, relative));

            if (!file.Exists)
            {
                offenders.Add($"{relative}: missing, so this scan no longer covers the path it names");
                continue;
            }

            var code = await RepositoryLayout.ReadCodeAsync(file);

            offenders.AddRange(forbidden
                .Where(needle => code.Contains(needle, StringComparison.Ordinal))
                .Select(needle => $"{relative}: reads '{needle}' on the enforcement path"));
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();

        // BrowserProxy is left out of the list above on purpose: it is also where the process is put together,
        // so it reads the environment for other things. What is held is that the decision it calls is the one
        // in ToolVerdicts.
        var callSite = await RepositoryLayout.ReadCodeAsync(
            new FileInfo(Path.Combine(RepositoryLayout.Root.FullName, "src/BrowserAI/Proxy/BrowserProxy.cs")));

        await Assert.That(callSite).Contains("_verdicts.Decide(tool)");
    }

    private static void Require(List<string> missing, string rendered, string expected, string consumer)
    {
        if (!rendered.Contains(expected, StringComparison.Ordinal))
        {
            missing.Add($"{consumer} does not render '{expected}'");
        }
    }

    /// <summary>
    /// Each authored tool advertises the arguments and the required ones that are written down above.
    /// </summary>
    [Test]
    public async Task EveryAuthoredToolAdvertisesExactlyTheArgumentSetItIsSpecifiedWith()
    {
        // Read out of the advertised surface and not off the class, because the rewrite is what a model
        // receives and could lose a property. A dropped argument shows only as a call that models no longer
        // make.
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(
            toolsList: await UpstreamSurface.SnapshotToolsListResultAsync());

        var advertised = Advertised(rig.ToolsList);
        var wrong = new List<string>();

        foreach (var (tool, expectedProperties, expectedRequired) in TheAuthoredSignatures)
        {
            var schema = advertised[tool]?["inputSchema"]?.AsObject();

            if (schema is null)
            {
                wrong.Add($"{tool}: not advertised at all");
                continue;
            }

            var properties = (schema["properties"]?.AsObject() ?? [])
                .Select(property => property.Key)
                .Order(StringComparer.Ordinal)
                .ToList();

            var required = (schema["required"]?.AsArray() ?? [])
                .Select(entry => (string)entry!)
                .Order(StringComparer.Ordinal)
                .ToList();

            if (!properties.SequenceEqual(expectedProperties.Order(StringComparer.Ordinal), StringComparer.Ordinal))
            {
                wrong.Add($"{tool}: arguments are [{string.Join(", ", properties)}], specified as [{string.Join(", ", expectedProperties.Order(StringComparer.Ordinal))}]");
            }

            if (!required.SequenceEqual(expectedRequired.Order(StringComparer.Ordinal), StringComparer.Ordinal))
            {
                wrong.Add($"{tool}: required are [{string.Join(", ", required)}], specified as [{string.Join(", ", expectedRequired.Order(StringComparer.Ordinal))}]");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, wrong)).IsEmpty();

        // The table covers every authored tool, so a new one cannot arrive unasserted.
        await Assert.That(TheAuthoredSignatures.Select(signature => signature.Tool).Order(StringComparer.Ordinal))
            .IsEquivalentTo(SessionToolSurface.Names.Order(StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// Every number and every condition a description names is the one the code works by.
    /// </summary>
    /// <remarks>
    /// The number is taken from the code and looked for in the text, so a constant that moves away from its
    /// text is red here.
    /// </remarks>
    [Test]
    public async Task EveryNumberADescriptionNamesIsTheOneTheCodeWorksBy()
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(
            toolsList: await UpstreamSurface.SnapshotToolsListResultAsync());

        var advertised = Advertised(rig.ToolsList);
        var hidden = InvariantText(SessionTimes.HiddenIdleMinutes);
        var visible = InvariantText(SessionTimes.VisibleIdleMinutes);
        var missing = new List<string>();

        foreach (var (tool, argument, phrase) in new (string Tool, string? Argument, string Phrase)[]
        {
            (SessionToolSurface.Init, null, $"one that only hides the window, with idleMinutes {hidden} or less, goes through at once"),
            (SessionToolSurface.Resume, null, $"a change that only hides the window, with idleMinutes {hidden} or less, goes through at once"),
            (SessionToolSurface.Init, "idleMinutes", $"The usual values are {hidden} minutes without a window and {visible} with one."),
            (SessionToolSurface.Resume, "idleMinutes", $"The usual values are {hidden} minutes without a window and {visible} with one."),
            (SessionToolSurface.Init, "viewport", $"between {InvariantText(ViewportSize.Smallest)} and {InvariantText(ViewportSize.Largest)} on each side"),
            (SessionToolSurface.Resume, "viewport", $"between {InvariantText(ViewportSize.Smallest)} and {InvariantText(ViewportSize.Largest)} on each side"),
            (SessionToolSurface.CatchUp, null, $"{InvariantText(SessionManager.PageSize)} entries a page"),
            (SessionToolSurface.PageTool, null, $"does not answer within {InvariantText((int)SessionToolSurface.PageToolBudget.TotalSeconds)} seconds"),
            (SessionToolSurface.Close, null, "given up to a minute to write"),
        })
        {
            var described = argument is null
                ? (string?)advertised[tool]?["description"]
                : (string?)advertised[tool]?["inputSchema"]?["properties"]?[argument]?["description"];

            if (described?.Contains(phrase, StringComparison.Ordinal) != true)
            {
                missing.Add($"{tool}{(argument is null ? string.Empty : $"'s '{argument}'")} does not say '{phrase}'");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, missing)).IsEmpty();

        // The minute, which the text writes as a word.
        await Assert.That(SessionTimes.BrowserCloseCap).IsEqualTo(TimeSpan.FromMinutes(1));

        // The condition, on both sides of the number that the two descriptions name.
        var window = new SessionRunSettings(Headed: true, Transcript: false, Debug: false, RunOptions.Default, IdleSetting.DefaultFor(headed: true));

        bool goesThroughAtOnce(IdleSetting idle) =>
            SettingsHoldBack.OnlyHidesTheWindow(window, window with { Headed = false, Idle = idle }, []);

        await Assert.That(goesThroughAtOnce(IdleSetting.Of(SessionTimes.HiddenIdleMinutes))).IsTrue();
        await Assert.That(goesThroughAtOnce(IdleSetting.Of(SessionTimes.HiddenIdleMinutes + 1))).IsFalse();
        await Assert.That(goesThroughAtOnce(IdleSetting.Never)).IsFalse();
    }

    [Test]
    public async Task TheReinstallDescriptionSaysThatAnyOpenSessionRefusesItAndWhatFreesIt()
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(
            toolsList: await UpstreamSurface.SnapshotToolsListResultAsync());

        var description = (string?)Advertised(rig.ToolsList)[SessionToolSurface.ReinstallBrowser]?["description"] ?? string.Empty;

        await Assert.That(description).Contains("REFUSES while any session is open, of either browser");
        await Assert.That(description).Contains($"a session holds these installs until its browser is closed, by {SessionToolSurface.Close}, by its idle time or by the person");
        await Assert.That(description).DoesNotContain("is not enough");
        await Assert.That(description).DoesNotContain("of the family you named is running");
        await Assert.That(description).DoesNotContain("is stricter");
    }

    /// <summary>
    /// <c>debug</c> opens by telling an agent to leave it out unless the person asks for it, on both tools
    /// that take it, and no other text of BrowserAI's own speaks of it.
    /// </summary>
    /// <remarks>
    /// Otherwise an agent takes it for a good default.
    /// </remarks>
    [Test]
    public async Task DebugIsLeftOutUnlessThePersonAsksForIt()
    {
        const string Argument = "debug";

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(
            toolsList: await UpstreamSurface.SnapshotToolsListResultAsync());

        var advertised = Advertised(rig.ToolsList);
        var takes = new List<string>();
        var speaks = new List<string>();

        foreach (var tool in SessionToolSurface.Names)
        {
            if (((string?)advertised[tool]?["description"])?.Contains(Argument, StringComparison.OrdinalIgnoreCase) is true)
            {
                speaks.Add(tool);
            }

            foreach (var (name, schema) in advertised[tool]?["inputSchema"]?["properties"]?.AsObject() ?? [])
            {
                var described = (string?)schema?["description"] ?? string.Empty;

                if (string.Equals(name, Argument, StringComparison.Ordinal))
                {
                    takes.Add(tool);

                    await Assert.That(described).StartsWith("Leave this out unless the person asks for it: it is for finding a fault in BrowserAI itself.").Because(tool);
                    await Assert.That(described).EndsWith("Defaults to false.").Because(tool);
                }
                else if (described.Contains(Argument, StringComparison.OrdinalIgnoreCase))
                {
                    speaks.Add($"{tool}'s '{name}'");
                }
            }
        }

        await Assert.That(takes).IsEquivalentTo([SessionToolSurface.Init, SessionToolSurface.Resume]);
        await Assert.That(string.Join(", ", speaks)).IsEmpty();
        await Assert.That(ServerInstructions.Text.Contains(Argument, StringComparison.OrdinalIgnoreCase)).IsFalse();
    }

    private static string InvariantText(int number) => number.ToString(CultureInfo.InvariantCulture);

    /// <summary>Every schema in the surface says that it takes nothing it does not list.</summary>
    /// <remarks>
    /// BrowserAI refuses a call with an argument it does not know (<c>UnrecognisedArgumentTests</c>), so an
    /// open schema would tell a model it may send what is then refused. The object that
    /// <c>browserai_page_tool</c> hands to a page is open on purpose: its shape is the page's.
    /// </remarks>
    [Test]
    public async Task EverySchemaInTheSurfaceSaysItTakesNothingItDoesNotList()
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(
            toolsList: await UpstreamSurface.SnapshotToolsListResultAsync());

        var advertised = Advertised(rig.ToolsList);
        var open = advertised
            .Where(tool => tool.Value?["inputSchema"]?["additionalProperties"]?.GetValueKind() is not System.Text.Json.JsonValueKind.False)
            .Select(tool => tool.Key)
            .ToList();

        await Assert.That(advertised.Count).IsGreaterThan(SessionToolSurface.Names.Count);
        await Assert.That(string.Join(", ", open)).IsEmpty();
    }

    /// <summary>No tool has an argument that confirms something.</summary>
    /// <remarks>
    /// What such a flag asks can be returned as a fact, and a model that has to guess at a flag passes
    /// <c>true</c>. Where a call is held back once, the same call sent again goes through
    /// (<c>SettingsHoldBack</c>), so that needs no flag either.
    /// </remarks>
    [Test]
    public async Task NoAuthoredToolAsksTheCallerToConfirmAnything()
    {
        // The words such a flag arrives under. Not every word of English, but those the next one would be
        // named after.
        string[] confirmations = ["acknowledge", "confirm", "force", "iamsure", "reallY", "yesireally", "override"];

        static bool asksForConfirmation(string[] words, string property) =>
            words.Any(word => property.Contains(word, StringComparison.OrdinalIgnoreCase));

        // The positive control: a flag of this kind is found, and an ordinary argument is not.
        await Assert.That(asksForConfirmation(confirmations, "acknowledgeCopy")).IsTrue();
        await Assert.That(asksForConfirmation(confirmations, "directory")).IsFalse();

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(
            toolsList: await UpstreamSurface.SnapshotToolsListResultAsync());

        var advertised = Advertised(rig.ToolsList);
        var found = new List<string>();
        var examined = 0;

        foreach (var tool in SessionToolSurface.Names)
        {
            foreach (var property in advertised[tool]?["inputSchema"]?["properties"]?.AsObject() ?? [])
            {
                examined++;

                if (asksForConfirmation(confirmations, property.Key))
                {
                    found.Add($"{tool} takes '{property.Key}'");
                }
            }
        }

        await Assert.That(string.Join(Environment.NewLine, found)).IsEmpty();

        // The sweep looked at something.
        await Assert.That(examined).IsGreaterThan(SessionToolSurface.Names.Count);
    }

    private static Dictionary<string, JsonObject?> Advertised(string childToolsList)
    {
        var rewritten = SessionToolSurface.Rewrite(JsonNode.Parse(childToolsList)!.AsObject(), RepositoryVerdicts.Committed);

        return (rewritten["tools"]?.AsArray() ?? [])
            .ToDictionary(tool => (string)tool!["name"]!, tool => tool?.AsObject(), StringComparer.Ordinal);
    }

    private static async Task<string> TextOfAsync(McpTestHarness rig, string tool, JsonObject arguments)
    {
        var result = await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        });

        return string.Concat((result["content"]?.AsArray() ?? [])
            .Select(block => (string?)block?["text"] ?? string.Empty));
    }
}
