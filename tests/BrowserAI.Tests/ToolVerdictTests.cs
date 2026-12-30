// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// <c>tool-verdicts.json</c> compared with the committed list of upstream's tools, in both directions,
/// and every shape of that file this build refuses.
/// </summary>
/// <remarks>
/// The snapshot shows that a tool appeared or went. Only a verdict says whether BrowserAI forwards it.
/// A tool without a row is a tool nobody judged, and a row without a tool judges nothing.
/// </remarks>
internal sealed class ToolVerdictTests
{
    /// <summary>A tool name that no payload has.</summary>
    private const string NeverATool = "browser_a_tool_no_payload_carries";

    /// <summary>The two packages a verdict is judged against.</summary>
    private static readonly string[] TheTwoPackages = ["@playwright/mcp", "playwright-core"];

    [Test]
    public async Task EveryToolInTheSnapshotHasAVerdictAndEveryVerdictNamesAToolInTheSnapshot()
    {
        var disagreements = Coverage(RepositoryVerdicts.Committed, await SnapshotAsync());

        await Assert.That(string.Join(Environment.NewLine, disagreements)).IsEmpty();

        // Both files were read: an empty snapshot would agree with everything.
        await Assert.That((await SnapshotAsync()).Count).IsEqualTo(RepositoryVerdicts.Committed.Upstream.Count);
        await Assert.That((await SnapshotAsync()).Count).IsGreaterThan(40);
    }

    /// <summary>
    /// The same comparison against a file with one row taken out and against one with a row added, so that
    /// the test above cannot pass by comparing nothing.
    /// </summary>
    [Test]
    public async Task TheCoverageComparisonFailsInBothDirectionsAgainstADoctoredFile()
    {
        var snapshot = await SnapshotAsync();
        var judged = snapshot[0];

        // An upstream tool nobody judged, as after an update that adds one.
        var unjudged = Coverage(await RepositoryVerdicts.WithoutAsync(judged), snapshot);

        await Assert.That(unjudged.Count).IsEqualTo(1);
        await Assert.That(unjudged[0]).Contains(judged);
        await Assert.That(unjudged[0]).Contains("internals/upstream-review.md");

        // A verdict about a tool that is not there, as after an update that removes one.
        var document = await RepositoryVerdicts.DocumentAsync();
        document["upstream"]![NeverATool] = new JsonObject { ["verdict"] = "allow" };

        var stale = Coverage(RepositoryVerdicts.Parse(document), snapshot);

        await Assert.That(stale.Count).IsEqualTo(1);
        await Assert.That(stale[0]).Contains(NeverATool);
        await Assert.That(stale[0]).Contains("internals/upstream-review.md");
    }

    /// <summary>
    /// The <c>answer</c> rows are exactly the tools BrowserAI answers itself.
    /// </summary>
    /// <remarks>
    /// Nothing reads an <c>answer</c> row while BrowserAI runs: a tool of BrowserAI's own never reaches
    /// <c>ToolVerdicts.Decide</c>, and the tool list takes these tools from
    /// <c>SessionToolSurface.Names</c>. Only this test notices a row that is missing.
    /// </remarks>
    [Test]
    public async Task TheAuthoredRowsAreExactlyTheToolsBrowserAiAnswersItself()
    {
        var authored = RepositoryVerdicts.Committed.Authored.Select(row => row.Name).ToList();

        // Both directions and not a count, which the wrong names would satisfy as well.
        await Assert.That(string.Join(", ", authored.Except(SessionToolSurface.Names, StringComparer.Ordinal))).IsEmpty();
        await Assert.That(string.Join(", ", SessionToolSurface.Names.Except(authored, StringComparer.Ordinal))).IsEmpty();

        // Every one of them is an `answer`.
        await Assert.That(RepositoryVerdicts.Committed.Authored.All(row => row.Kind is ToolVerdictKind.Answer)).IsTrue();

        // Two empty sets would agree.
        await Assert.That(authored.Count).IsEqualTo(SessionToolSurface.Names.Count);
        await Assert.That(authored.Count).IsEqualTo(10);
    }

    /// <summary>
    /// A tool name that stands twice in one half of the file is refused, with the file and the name in the
    /// message.
    /// </summary>
    /// <remarks>
    /// <c>JsonDocument</c> keeps both properties and <c>TryGetProperty</c> answers the last one, so a tool
    /// could carry <c>allow</c> and <c>deny</c> and one of them would silently win. The shape is written as
    /// text, because a <c>JsonObject</c> cannot hold two properties with one name.
    /// </remarks>
    [Test]
    public async Task OneNameWrittenTwiceInsideOneHalfIsRefusedByNameRatherThanThrownFromADictionary()
    {
        const string TwiceInUpstream = """
            {"schemaVersion":1,
             "judgedAgainst":{"@playwright/mcp":"0.0.0"},
             "upstream":{"browser_close":{"verdict":"allow"},
                         "browser_close":{"verdict":"deny","why":"planted","since":"2026-08-26"}},
             "authored":{}}
            """;

        const string TwiceInAuthored = """
            {"schemaVersion":1,
             "judgedAgainst":{"@playwright/mcp":"0.0.0"},
             "upstream":{"browser_close":{"verdict":"allow"}},
             "authored":{"browserai_list":{"verdict":"answer"},
                         "browserai_list":{"verdict":"answer"}}}
            """;

        // `JsonDocument` does keep both. If it ever merged them, everything below would pass by asking
        // nothing.
        using (var raw = System.Text.Json.JsonDocument.Parse(TwiceInUpstream))
        {
            await Assert.That(raw.RootElement.GetProperty("upstream").EnumerateObject()
                .Count(property => string.Equals(property.Name, "browser_close", StringComparison.Ordinal)))
                .IsEqualTo(2);
        }

        var upstream = Assert.Throws<InvalidOperationException>(
            () => _ = ToolVerdicts.Parse(Encoding.UTF8.GetBytes(TwiceInUpstream), "twice-in-upstream.json"));

        await Assert.That(upstream!.Message).Contains("twice-in-upstream.json");
        await Assert.That(upstream.Message).Contains("browser_close");
        await Assert.That(upstream.Message).Contains("upstream");

        var authored = Assert.Throws<InvalidOperationException>(
            () => _ = ToolVerdicts.Parse(Encoding.UTF8.GetBytes(TwiceInAuthored), "twice-in-authored.json"));

        await Assert.That(authored!.Message).Contains("twice-in-authored.json");
        await Assert.That(authored.Message).Contains("browserai_list");
        await Assert.That(authored.Message).Contains("authored");

        // The same shape with one of each pair loads, so the refusals are about the double name.
        const string OnceEach = """
            {"schemaVersion":1,
             "judgedAgainst":{"@playwright/mcp":"0.0.0"},
             "upstream":{"browser_close":{"verdict":"allow"}},
             "authored":{"browserai_list":{"verdict":"answer"}}}
            """;

        var loaded = ToolVerdicts.Parse(Encoding.UTF8.GetBytes(OnceEach), "once-each.json");

        await Assert.That(loaded.Upstream.Count).IsEqualTo(1);
        await Assert.That(loaded.Authored.Count).IsEqualTo(1);
    }

    /// <summary>Every <c>deny</c> row says why it was judged that way and on which day.</summary>
    /// <remarks>
    /// No caller reads the <c>why</c>: a denied tool is answered as a tool BrowserAI does not have. It is for
    /// whoever judges the tool again.
    /// </remarks>
    [Test]
    public async Task EveryDenialCarriesTheReasonItWasJudgedAndTheDate()
    {
        var denied = RepositoryVerdicts.Committed.Upstream
            .Where(row => row.Kind is ToolVerdictKind.Deny)
            .ToList();

        var faults = new List<string>();

        foreach (var row in denied)
        {
            if (row.Why is not { Length: > 0 })
            {
                faults.Add($"{row.Name}: denied with no 'why', so nobody reading the file can tell why it was judged that way");
            }

            if (!DateOnly.TryParseExact(row.Since ?? string.Empty, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                faults.Add($"{row.Name}: 'since' is '{row.Since}', which is not an ISO yyyy-MM-dd date");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, faults)).IsEmpty();

        // Written here and not derived, so that a denial taken out of the file is a red build.
        await Assert.That(denied.Count).IsEqualTo(9);

        // By name as well, because the wrong row satisfies a count.
        await Assert.That(denied.Select(row => row.Name).Order(StringComparer.Ordinal))
            .IsEquivalentTo((string[])
            [
                "browser_annotate",
                "browser_close",
                "browser_generate_locator",
                "browser_resume",
                "browser_set_storage_state",
                "browser_verify_element_visible",
                "browser_verify_list_visible",
                "browser_verify_text_visible",
                "browser_verify_value",
            ]);

        foreach (var helper in denied.Where(row => row.Name is "browser_generate_locator" || row.Name.StartsWith("browser_verify_", StringComparison.Ordinal)))
        {
            await Assert.That(helper.Since).IsEqualTo("2026-10-03");
            await Assert.That(helper.Why!).Contains("tests");
        }

        // The reason says what the tool destroys, and why refusing it loses nothing.
        var loader = denied.Single(row => row.Name == "browser_set_storage_state");

        await Assert.That(loader.Since).IsEqualTo("2026-10-04");
        await Assert.That(loader.Why!).Contains("cookies");
        await Assert.That(loader.Why!).Contains("profile");

        // The reason says what the call waits for. It does not send a caller to browserai_resume: after a
        // pause that tool answers "already open" and changes nothing.
        var resume = denied.Single(row => row.Name == "browser_resume");

        await Assert.That(resume.Why!).Contains("The reason is liveness");
        await Assert.That(resume.Why!).Contains("next pause");
        await Assert.That(resume.Why!).DoesNotContain("browserai_resume");
        await Assert.That(resume.Since).IsEqualTo("2026-10-03");
    }

    /// <summary>
    /// A denied tool is judged as not allowed, and the judgement has no words for the caller.
    /// </summary>
    /// <remarks>
    /// <c>BrowserProxy</c> answers a denied name itself, with the list of tools. Words from here would come
    /// without that list.
    /// </remarks>
    [Test]
    public async Task ADenialIsAJudgementWithNoWordsOfItsOwn()
    {
        foreach (var denial in RepositoryVerdicts.TheDenials)
        {
            var decision = RepositoryVerdicts.Committed.Decide(denial.Name);

            await Assert.That(decision.IsAllowed).IsFalse().Because(denial.Name);
            await Assert.That(decision.Refusal).IsNull().Because($"{denial.Name} is answered by the proxy, with the tool list, and the judgement said: {decision.Refusal}");
        }

        // The two other answers: an allowed tool, and a name with no row.
        await Assert.That(RepositoryVerdicts.Committed.Decide("browser_navigate").IsAllowed).IsTrue();
        await Assert.That(RepositoryVerdicts.Committed.Decide(NeverATool).Refusal).IsEqualTo(SessionErrors.ToolHasNoVerdict());
    }

    /// <summary>
    /// Every BrowserAI note is on an allowed tool that upstream has, and the tools that need one have it.
    /// </summary>
    /// <remarks>
    /// A note is BrowserAI's advice about one tool. It is added after upstream's own description, which
    /// stays as the child sends it.
    /// </remarks>
    [Test]
    public async Task EveryNoteIsOnAnAllowedToolAndTheMovedAdviceHasOne()
    {
        var noted = RepositoryVerdicts.Committed.Upstream.Where(row => row.Note is not null).ToList();

        await Assert.That(noted.Where(row => row.Kind is not ToolVerdictKind.Allow).Select(row => row.Name)).IsEmpty();
        var snapshot = await SnapshotAsync();

        await Assert.That(noted.Where(row => !snapshot.Contains(row.Name, StringComparer.Ordinal)).Select(row => row.Name)).IsEmpty();

        await Assert.That(noted.Select(row => row.Name).Order(StringComparer.Ordinal))
            .IsEquivalentTo((string[])
            [
                "browser_emulate_media",
                "browser_mouse_click_xy",
                "browser_mouse_drag_xy",
                "browser_mouse_move_xy",
                "browser_network_state_set",
                "browser_route",
                "browser_run_code_unsafe",
                "browser_storage_state",
                "browser_tabs",
                "browser_take_screenshot",
            ]);

        // Upstream's description says what the saved file holds, and never that it leaves IndexedDB out.
        await Assert.That(RepositoryVerdicts.Committed.Find("browser_storage_state")!.Note!).Contains("leaves IndexedDB out").And.Contains("the session's own folder keeps it");

        // Where a session behaves like a person's browser and an AI would not expect it, the tool that changes
        // it says so.
        await Assert.That(RepositoryVerdicts.Committed.Find("browser_emulate_media")!.Note!).Contains("the theme Windows has on this PC").And.Contains("colorScheme: \"light\"");
        await Assert.That(RepositoryVerdicts.Committed.Find("browser_tabs")!.Note!).Contains("is stopped, and no answer says so").And.Contains("action: \"new\"");

        // A note loads where it is allowed. The shapes the loader refuses are further down.
        var loaded = ToolVerdicts.Parse(
            Encoding.UTF8.GetBytes((await RepositoryVerdicts.DocumentAsync()).ToJsonString()),
            "the-committed-file.json");

        await Assert.That(loaded.Find("browser_take_screenshot")!.Note).IsNotNull();
    }

    /// <summary>
    /// Every argument refusal names an argument its tool has, carries a date, and is told to the model twice:
    /// in the tool's note and in the description of the switch that turns it on.
    /// </summary>
    /// <remarks>
    /// A refusal the tool list never mentions is a call the model makes and is refused, with no way to have
    /// known. The refusals are listed by name, so one taken out of the file is a red build.
    /// </remarks>
    [Test]
    public async Task EveryArgumentRefusalIsAnArgumentOfItsToolAndIsToldOnTheToolAndOnItsSwitch()
    {
        var refused = RepositoryVerdicts.Committed.Upstream
            .SelectMany(row => (row.Refusals ?? []).Select(refusal => (Row: row, Refusal: refusal)))
            .ToList();

        await Assert.That(refused.Select(pair => $"{pair.Row.Name}.{pair.Refusal.Argument} while {pair.Refusal.Setting}"))
            .IsEquivalentTo((string[])["browser_tabs.isolatedContext while captureNetwork"]);

        var carriers = await UpstreamSurface.ToolsCarryingParameterAsync();
        var described = SwitchDescriptions();
        var faults = new List<string>();

        foreach (var (row, refusal) in refused)
        {
            if (!carriers.TryGetValue(refusal.Argument, out var tools) || !tools.Contains(row.Name, StringComparer.Ordinal))
            {
                faults.Add($"'{row.Name}' refuses '{refusal.Argument}', which upstream/snapshots/tools-list.json does not give it as an argument, so the refusal can never be met");
            }

            if (row.Note is not { } note
                || !note.Contains(refusal.Argument, StringComparison.Ordinal)
                || !note.Contains(refusal.Setting, StringComparison.Ordinal))
            {
                faults.Add($"'{row.Name}' refuses '{refusal.Argument}' while '{refusal.Setting}' is on, and its note does not name both, so a model reading the tool is not told");
            }

            faults.AddRange(refusal.Exempt
                .Where(name => row.Note?.Contains($"\"{name}\"", StringComparison.Ordinal) is not true)
                .Select(name => $"'{row.Name}' takes '{refusal.Argument}' with \"{name}\" also while '{refusal.Setting}' is on, and its note does not say so"));

            if (!described.TryGetValue(refusal.Setting, out var description) || !description.Contains(refusal.Argument, StringComparison.Ordinal))
            {
                faults.Add($"'{refusal.Setting}' turns on the refusal of '{row.Name}' with '{refusal.Argument}', and its description on {SessionToolSurface.Init} does not name the argument, so a model choosing the setting is not told");
            }

            if (!DateOnly.TryParseExact(refusal.Since, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                faults.Add($"'{row.Name}' refuses '{refusal.Argument}' since '{refusal.Since}', which is not an ISO yyyy-MM-dd date");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, faults)).IsEmpty();

        // An argument no tool has is caught.
        var document = await RepositoryVerdicts.DocumentAsync();
        document["upstream"]!["browser_tabs"]!["refuse"]![0]!["argument"] = "anArgumentNoSchemaHas";

        var doctored = ToolVerdicts.Parse(Encoding.UTF8.GetBytes(document.ToJsonString()), "the-doctored-file.json");
        var argument = doctored.Find("browser_tabs")!.Refusals!.Single().Argument;

        await Assert.That(carriers.ContainsKey(argument)).IsFalse();
    }

    /// <summary>A refusal without an <c>until</c> loads, and stands for good.</summary>
    [Test]
    public async Task ARefusalThatNamesNoEndLoadsAndStandsForGood()
    {
        var document = await RepositoryVerdicts.DocumentAsync();
        Refusing(document, new JsonArray(ARefusal("until", null)));

        var loaded = ToolVerdicts.Parse(Encoding.UTF8.GetBytes(document.ToJsonString()), "a-refusal-with-no-end.json");

        await Assert.That(loaded.Find(NeverATool)!.Refusals!.Single().Until).IsNull();
    }

    /// <summary>
    /// The refusal of an isolated context in a capture session has no end, and it and the tool's note send
    /// the model to tracing.
    /// </summary>
    /// <remarks>
    /// Playwright gives an isolated context no network archive of its own, and does not plan to
    /// (microsoft/playwright#44199). Its tracing records each isolated context separately, which
    /// <c>IsolatedContextTracingTests</c> checks.
    /// </remarks>
    [Test]
    public async Task TheIsolatedContextRefusalStandsForGoodAndSendsTheModelToTracing()
    {
        var row = RepositoryVerdicts.Committed.Find("browser_tabs")!;
        var refusal = row.Refusals!.Single();

        await Assert.That(refusal.Until).IsNull();
        await Assert.That(refusal.Refusal).Contains("browser_start_tracing");
        await Assert.That(row.Note!).Contains("browser_start_tracing");
    }

    /// <summary><c>browser_route</c>'s note says what each way of answering a request does.</summary>
    /// <remarks>
    /// <c>upstream</c> fetches the response from another server, <c>abort</c> fails the request, and
    /// <c>bodyFile</c> answers from a file inside the session's output folder
    /// (<c>@playwright/mcp</c> 0.0.88). <c>RouteBodyFileTests</c> checks the last one.
    /// </remarks>
    [Test]
    public async Task TheRouteNoteSaysWhatEachWayOfAnsweringARequestDoes()
    {
        var note = RepositoryVerdicts.Committed.Find("browser_route")!.Note!;

        foreach (var argument in (string[])["upstream", "abort", "bodyFile", "browser_unroute"])
        {
            await Assert.That(note).Contains(argument);
        }

        await Assert.That(note).Contains("output");
    }

    /// <summary>Each per-run switch and its description, as <c>browserai_init</c> gives it to a model.</summary>
    private static Dictionary<string, string> SwitchDescriptions()
    {
        var surface = SessionToolSurface.Rewrite(new JsonObject { ["tools"] = new JsonArray() }, RepositoryVerdicts.Committed);
        var init = surface["tools"]!.AsArray().Single(tool => (string?)tool!["name"] == SessionToolSurface.Init)!;
        var properties = init["inputSchema"]!["properties"]!.AsObject();

        return SessionRunSettings.Switches
            .Where(setting => properties[setting]?["description"] is not null)
            .ToDictionary(setting => setting, setting => (string)properties[setting]!["description"]!, StringComparer.Ordinal);
    }

    [Test]
    public async Task TheJudgementsNameTheUpstreamThisBuildResolved()
    {
        var judged = RepositoryVerdicts.Committed.JudgedAgainst;
        var faults = new List<string>();

        foreach (var package in judged)
        {
            var resolved = await ResolvedVersions.FromPayloadLockAsync(package.Key);

            if (!string.Equals(resolved, package.Value, StringComparison.Ordinal))
            {
                faults.Add(
                    $"tool-verdicts.json says the verdicts were judged against {package.Key} {package.Value}, and the committed payload lock resolves {resolved ?? "nothing"}. "
                    + "The verdicts describe a tool set that is no longer the one shipping. internals/upstream-review.md governs what has to be re-read before the stamp is moved.");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, faults)).IsEmpty();

        // The same two packages the snapshot names.
        await Assert.That(judged.Keys.Order(StringComparer.Ordinal))
            .IsEquivalentTo(TheTwoPackages);
    }

    /// <summary>Every shape of verdicts file this build refuses to start on.</summary>
    /// <remarks>
    /// This file cannot fall back to an empty default: a tool without a verdict is refused, so BrowserAI would
    /// start, list its tools and then refuse every call with a sentence that names no file. Every refusal
    /// therefore names the file.
    /// </remarks>
    [Test]
    public async Task AVerdictsFileThisBuildCannotReadRefusesAndNamesTheFile()
    {
        var faults = new List<string>();

        foreach (var (what, doctor) in Malformed())
        {
            var document = await RepositoryVerdicts.DocumentAsync();
            doctor(document);

            try
            {
                _ = ToolVerdicts.Parse(Encoding.UTF8.GetBytes(document.ToJsonString()), "the-doctored-file.json");
                faults.Add($"{what}: loaded, and it should not have");
            }
            catch (InvalidOperationException refused)
            {
                if (!refused.Message.Contains("the-doctored-file.json", StringComparison.Ordinal))
                {
                    faults.Add($"{what}: refused without naming the file -- {refused.Message}");
                }
            }
        }

        // Not JSON at all: the parser's own message is kept, because it says what to repair.
        var broken = Assert.Throws<InvalidOperationException>(
            () => ToolVerdicts.Parse("{ this is not json"u8, "the-broken-file.json"));

        await Assert.That(broken!.Message).Contains("the-broken-file.json");
        await Assert.That(broken.InnerException).IsNotNull();

        await Assert.That(string.Join(Environment.NewLine, faults)).IsEmpty();

        // The unchanged file loads.
        await Assert.That(RepositoryVerdicts.Parse(await RepositoryVerdicts.DocumentAsync()).Upstream.Count).IsGreaterThan(40);
    }

    /// <summary>
    /// The program carries the committed file byte for byte, and the payload has no copy, which would go
    /// stale.
    /// </summary>
    [Test]
    public async Task TheBinaryCarriesTheCommittedFileByteForByteAndThePayloadNoCopy()
    {
        var committed = await File.ReadAllBytesAsync(RepositoryVerdicts.Path);

        using var stream = typeof(ToolVerdicts).Assembly.GetManifestResourceStream(ToolVerdicts.ResourceName);

        await Assert.That(stream).IsNotNull();

        using var carried = new MemoryStream();
        await stream!.CopyToAsync(carried);

        await Assert.That(carried.ToArray().AsSpan().SequenceEqual(committed)).IsTrue();
        await Assert.That(ToolVerdicts.Compiled.Upstream.Count).IsEqualTo(RepositoryVerdicts.Committed.Upstream.Count);

        if (RepositoryPayload.IsPresent)
        {
            await Assert.That(File.Exists(Path.Combine(RepositoryPayload.Layout.Root, ToolVerdicts.FileName))).IsFalse();
        }
    }

    /// <summary>
    /// The tools the snapshot and the verdicts file disagree about, in both directions, one sentence each.
    /// The real comparison and its controls both use it.
    /// </summary>
    private static List<string> Coverage(ToolVerdicts verdicts, IReadOnlyList<string> snapshot)
    {
        var judged = verdicts.Upstream.Select(row => row.Name).ToList();
        var disagreements = new List<string>();

        disagreements.AddRange(snapshot
            .Except(judged, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(tool =>
                $"'{tool}' is in upstream/snapshots/tools-list.json and has no row in {ToolVerdicts.FileName}. "
                + "A tool arrives unadjudicated when a Playwright bump adds one: nobody has decided whether BrowserAI forwards it, so it is denied at the door until somebody does. "
                + "Follow internals/upstream-review.md, then add a row -- 'allow', or 'deny' with the reason and the date."));

        disagreements.AddRange(judged
            .Except(snapshot, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(tool =>
                $"'{tool}' has a row in {ToolVerdicts.FileName} and is in no upstream/snapshots/tools-list.json. "
                + "Upstream removed it, or it was never spelled the way upstream spells it: either way the row is a judgement about nothing and the capability it describes is gone. "
                + "Follow internals/upstream-review.md and delete the row, recording what went and why, or correct the spelling."));

        return disagreements;
    }

    /// <summary>Every way a verdicts file can be wrong, and how to make it so.</summary>
    private static IReadOnlyList<(string What, Action<JsonObject> Doctor)> Malformed() =>
    [
        ("a schema version this build does not know", file => file["schemaVersion"] = ToolVerdicts.SchemaVersion + 1),
        ("no schema version at all", file => file.Remove("schemaVersion")),
        ("no upstream object", file => file.Remove("upstream")),
        ("no authored object", file => file.Remove("authored")),
        ("no judgedAgainst object", file => file.Remove("judgedAgainst")),
        ("an empty upstream object", file => file["upstream"] = new JsonObject()),
        ("a row that is not an object", file => file["upstream"]![NeverATool] = "allow"),
        ("a row with no verdict", file => file["upstream"]![NeverATool] = new JsonObject()),
        ("a verdict word nobody defined", file => file["upstream"]![NeverATool] = new JsonObject { ["verdict"] = "maybe" }),
        (
            "a denial with no reason",
            file => file["upstream"]![NeverATool] = new JsonObject { ["verdict"] = "deny", ["since"] = "2026-08-26" }),
        (
            "a denial with no date",
            file => file["upstream"]![NeverATool] = new JsonObject { ["verdict"] = "deny", ["why"] = "because" }),
        (
            "an upstream tool marked as one BrowserAI answers",
            file => file["upstream"]![NeverATool] = new JsonObject { ["verdict"] = "answer" }),
        (
            "one of BrowserAI's own tools marked as forwarded",
            file => file["authored"]![SessionToolSurface.Init] = new JsonObject { ["verdict"] = "allow" }),
        (
            "a tool in the authored half that is not one of ours",
            file => file["authored"]![NeverATool] = new JsonObject { ["verdict"] = "answer" }),
        (
            "one name carrying two verdicts",
            file => file["upstream"]![SessionToolSurface.Init] = new JsonObject { ["verdict"] = "allow" }),

        // A note is a string that is not empty, on an `allow` row and nowhere else.
        (
            "a note on a denied tool",
            file => file["upstream"]![NeverATool] = new JsonObject { ["verdict"] = "deny", ["why"] = "because", ["since"] = "2026-10-04", ["note"] = "read this" }),
        (
            "a note on one of BrowserAI's own tools",
            file => file["authored"]![SessionToolSurface.Init] = new JsonObject { ["verdict"] = "answer", ["note"] = "read this" }),
        (
            "a note that is not a string",
            file => file["upstream"]![NeverATool] = new JsonObject { ["verdict"] = "allow", ["note"] = 5 }),
        (
            "an empty note",
            file => file["upstream"]![NeverATool] = new JsonObject { ["verdict"] = "allow", ["note"] = string.Empty }),

        // An argument refusal is on an `allow` row only: an array that is not empty, of objects with exactly
        // the known members. Each is a string that is not empty, except `except`, which is an array of
        // strings, and `while` is one of the per-run switches.
        (
            "an argument refusal on a denied tool",
            file => file["upstream"]![NeverATool] = new JsonObject { ["verdict"] = "deny", ["why"] = "because", ["since"] = "2026-11-18", ["refuse"] = new JsonArray(ARefusal()) }),
        ("argument refusals that are not an array", file => Refusing(file, new JsonObject())),
        ("an empty array of argument refusals", file => Refusing(file, new JsonArray())),
        ("an argument refusal that is not an object", file => Refusing(file, new JsonArray("isolatedContext"))),
        ("an argument refusal with a member nobody defined", file => Refusing(file, new JsonArray(ARefusal("whilst", "captureNetwork")))),
        ("an argument refusal with no argument", file => Refusing(file, new JsonArray(ARefusal("argument", null)))),
        ("an argument refusal turned on by a setting that is not a switch", file => Refusing(file, new JsonArray(ARefusal("while", "viewport")))),
        ("an argument refusal with no words for the caller", file => Refusing(file, new JsonArray(ARefusal("refusal", string.Empty)))),
        ("an argument refusal with no date", file => Refusing(file, new JsonArray(ARefusal("since", null)))),
        ("an argument refusal whose end is an empty string", file => Refusing(file, new JsonArray(ARefusal("until", string.Empty)))),
        ("an argument refusal whose exceptions are not strings", file => Refusing(file, new JsonArray(ARefusal("except", new JsonArray(5))))),

        // The person's switch is on an `allow` row only: an object with exactly the known members, each a string
        // that is not empty. One that loaded wrong would leave the tool open.
        (
            "a switch on a denied tool",
            file => file["upstream"]![NeverATool] = new JsonObject { ["verdict"] = "deny", ["why"] = "because", ["since"] = "2026-11-18", ["switch"] = ASwitch() }),
        ("a switch that is not an object", file => Switched(file, true)),
        ("a switch that is null", file => Switched(file, null)),
        ("a switch with a member nobody defined", file => Switched(file, ASwitch("on", true))),
        ("a switch with no words for the caller", file => Switched(file, ASwitch("instead", null))),
        ("a switch with no reason", file => Switched(file, ASwitch("why", string.Empty))),
        ("a switch with no date", file => Switched(file, ASwitch("since", null))),
    ];

    /// <summary>A switch the loader takes, with one member changed, or taken out when its value is null.</summary>
    private static JsonObject ASwitch(string? member = null, JsonNode? value = null) =>
        Changed(new JsonObject { ["instead"] = "Do it another way.", ["why"] = "because", ["since"] = "2026-11-18" }, member, value);

    /// <summary>Gives the made-up allowed tool this switch.</summary>
    private static void Switched(JsonObject file, JsonNode? written) =>
        file["upstream"]![NeverATool] = new JsonObject { ["verdict"] = "allow", ["switch"] = written };

    /// <summary>A refusal the loader takes, with one member changed, or taken out when its value is null.</summary>
    private static JsonObject ARefusal(string? member = null, JsonNode? value = null) =>
        Changed(
            new JsonObject
            {
                ["argument"] = "isolatedContext",
                ["except"] = new JsonArray("default"),
                ["while"] = "captureNetwork",
                ["refusal"] = "Do it another way.",
                ["why"] = "because",
                ["since"] = "2026-11-18",
                ["until"] = "a fix",
            },
            member,
            value);

    private static JsonObject Changed(JsonObject row, string? member, JsonNode? value)
    {
        if (member is not null)
        {
            if (value is null)
            {
                _ = row.Remove(member);
            }
            else
            {
                row[member] = value;
            }
        }

        return row;
    }

    /// <summary>Gives the made-up allowed tool these refusals.</summary>
    private static void Refusing(JsonObject file, JsonNode refusals) =>
        file["upstream"]![NeverATool] = new JsonObject { ["verdict"] = "allow", ["refuse"] = refusals };

    private static async Task<IReadOnlyList<string>> SnapshotAsync() =>
        [.. (await UpstreamSurface.SnapshotDescriptionsAsync()).Select(entry => entry.Name)];
}
