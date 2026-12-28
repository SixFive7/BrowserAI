// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// <c>tool-verdicts.json</c> against the golden snapshot, in both directions,
/// and every shape of that file this build refuses to serve on.
/// </summary>
/// <remarks>
/// <para>
/// <b>This is the drift anchor, and it is the half the golden snapshot cannot
/// do.</b> <c>upstream-snapshots/tools-list.json</c> is regenerated from the
/// resolved payload and byte-diffed on every build, so it already says <i>a tool
/// appeared</i>. What it cannot say is <i>and nobody has decided whether we
/// forward it</i> -- a snapshot is a record of upstream and a verdict is a
/// statement about this product. The comparison below is what makes the second
/// question a red build and not a thing somebody remembers to ask.
/// </para>
/// <para>
/// <b>The comparison runs on every build; the ADJUDICATION is release-gated.</b>
/// Those are different things and putting the comparison behind the release gate
/// would be a downgrade -- <c>internals/RELEASING.md</c> item 4 is where a human writes down
/// what verdict a new tool got and why, and this is where the build refuses to be
/// green until one exists.
/// </para>
/// <para>
/// <b>Both directions, and the second one is not symmetry for its own sake.</b> A
/// row naming a tool the snapshot does not carry is a tool upstream <i>removed</i>
/// -- the row is then a judgement about nothing, and the build should say so while
/// somebody still remembers what it was for.
/// </para>
/// </remarks>
internal sealed class ToolVerdictTests
{
    /// <summary>
    /// A tool name no payload will ever carry, for the arms that need one.
    /// </summary>
    /// <remarks>
    /// Spelled to be obviously synthetic in a failure message: an arm that
    /// accidentally asserted against it would read as a defect and not as a
    /// plausible upstream name.
    /// </remarks>
    private const string NeverATool = "browser_a_tool_no_payload_carries";

    /// <summary>
    /// The two upstreams a verdict is judged against, and the two the snapshot
    /// records its own provenance from.
    /// </summary>
    private static readonly string[] TheTwoPackages = ["@playwright/mcp", "playwright-core"];

    [Test]
    public async Task EveryToolInTheSnapshotHasAVerdictAndEveryVerdictNamesAToolInTheSnapshot()
    {
        var disagreements = Coverage(RepositoryVerdicts.Committed, await SnapshotAsync());

        await Assert.That(string.Join(Environment.NewLine, disagreements)).IsEmpty();

        // Not vacuous. A snapshot read that came back empty would agree with
        // everything, and a verdicts file that failed to parse would never have
        // reached this line -- so the denominator is stated, not trusted.
        await Assert.That((await SnapshotAsync()).Count).IsEqualTo(RepositoryVerdicts.Committed.Upstream.Count);
        await Assert.That((await SnapshotAsync()).Count).IsGreaterThan(40);
    }

    /// <summary>
    /// The same comparison, against a file doctored each way, so the arm above
    /// cannot pass by asking nothing.
    /// </summary>
    /// <remarks>
    /// <b>A search that returns zero needs a positive control</b>, and a coverage
    /// check that returns zero disagreements is exactly that shape: it reads
    /// identically whether the file is complete or the comparison is broken. The
    /// two controls below are the same method, over the same snapshot, with one
    /// row removed and one row invented -- and they assert on the <i>text</i> of
    /// the disagreement, because a message that does not name the tool is one
    /// nobody can act on.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheCoverageComparisonFailsInBothDirectionsAgainstADoctoredFile()
    {
        var snapshot = await SnapshotAsync();
        var judged = snapshot[0];

        // Direction one: an upstream tool nobody judged. This is the Playwright
        // bump that adds a tool, in miniature.
        var unjudged = Coverage(await RepositoryVerdicts.WithoutAsync(judged), snapshot);

        await Assert.That(unjudged.Count).IsEqualTo(1);
        await Assert.That(unjudged[0]).Contains(judged);
        await Assert.That(unjudged[0]).Contains("internals/UPSTREAM-REVIEW.md");

        // Direction two: a verdict about a tool that is not there. This is the
        // Playwright bump that REMOVES one, and it is the direction a
        // one-directional check would miss for ever.
        var document = await RepositoryVerdicts.DocumentAsync();
        document["upstream"]![NeverATool] = new JsonObject { ["verdict"] = "allow" };

        var stale = Coverage(RepositoryVerdicts.Parse(document), snapshot);

        await Assert.That(stale.Count).IsEqualTo(1);
        await Assert.That(stale[0]).Contains(NeverATool);
        await Assert.That(stale[0]).Contains("internals/UPSTREAM-REVIEW.md");
    }

    /// <summary>
    /// The <c>answer</c> rows and the authored surface are the same seven names,
    /// in both directions -- which is the whole of what those rows do.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>This test IS the <c>answer</c> half's role, and saying so is the
    /// point of these remarks (2026-08-26).</b> Nothing at run time reads an
    /// <c>answer</c> row: every <c>browserai_</c> name skips
    /// <c>ToolVerdicts.Decide</c> -- seven of the eight are answered before it is
    /// reached and <c>browserai_page_tool</c> is let past it explicitly, because
    /// it takes the forwarding path --
    /// and <c>SessionToolSurface.Rewrite</c> advertises the authored tools from
    /// <c>SessionToolSurface.Names</c> and not from the file -- so deleting an
    /// <c>answer</c> row changes nothing a caller can observe, and only this arm
    /// would notice. That makes the rows <b>build-and-test-time data</b>, and it
    /// is stated in <c>tool-verdicts.json</c> itself, in <c>ToolVerdicts</c>'
    /// remarks and in <c>Sessions/AGENTS.md</c> and not left for a reader to
    /// infer from a file whose other half is load-bearing at the door.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheAuthoredRowsAreExactlyTheToolsBrowserAiAnswersItself()
    {
        var authored = RepositoryVerdicts.Committed.Authored.Select(row => row.Name).ToList();

        // Both directions and not a count: a file that named seven of the
        // wrong seven would satisfy any arithmetic.
        await Assert.That(string.Join(", ", authored.Except(SessionToolSurface.Names, StringComparer.Ordinal))).IsEmpty();
        await Assert.That(string.Join(", ", SessionToolSurface.Names.Except(authored, StringComparer.Ordinal))).IsEmpty();

        // And every one of them is an `answer`, which is the whole reason they
        // share the file: the record's tool field is drawn from one set whichever
        // branch wrote it.
        await Assert.That(RepositoryVerdicts.Committed.Authored.All(row => row.Kind is ToolVerdictKind.Answer)).IsTrue();

        // Not vacuous: two empty sets agree in both directions. The denominator
        // is stated, and it is the number the surface publishes.
        await Assert.That(authored.Count).IsEqualTo(SessionToolSurface.Names.Count);
        // ⚠️ *Corrected 2026-09-21 to 8 (previously 7)*, with
        // `browserai_page_tool`.
        // ⚠️ *Corrected 2026-10-08 to 9 (previously 8)*, with `browserai_close`,
        // the maintainer's F1 a.
        // *Corrected 2026-12-28 to 10 (previously 9)*, with
        // `browserai_wait_for_result`, the maintainer's 250 and 269.
        await Assert.That(authored.Count).IsEqualTo(10);
    }

    /// <summary>
    /// One tool name written twice inside <b>one</b> half of the file is a named
    /// refusal, not a crash and not a silent last-wins read.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>The loader checked for a name in BOTH halves and not for a name
    /// twice in ONE, and the two failure modes are different (2026-08-26).</b>
    /// Measured that day on .NET 10: <c>JsonDocument</c> keeps both properties,
    /// so <c>Rows()</c> returned two <c>ToolVerdict</c>s and the constructor's
    /// <c>ToFrozenDictionary</c> threw a bare <c>ArgumentException</c> -- which
    /// reached <c>Program</c>'s process boundary and exited 1 with a message
    /// naming <b>neither the file nor the row</b>, against this type's own
    /// promise that every refusal names both.
    /// </para>
    /// <para>
    /// <b>The quieter half is the worse one.</b> <c>TryGetProperty</c> answers
    /// the <b>last</b> duplicate, so any doctored row that does not reach the
    /// frozen dictionary first would be read silently -- one tool carrying
    /// <c>allow</c> and <c>deny</c>, with the reader picking one and saying
    /// nothing.
    /// </para>
    /// <para>
    /// <b>Planted in the TEXT, because it cannot be planted anywhere else.</b> A
    /// <c>JsonObject</c> cannot hold two properties under one name, so the
    /// doctoring machinery every other malformed arm uses is structurally unable
    /// to express this shape -- which is part of why it went unnoticed.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // ⚠️ THE FIXTURE'S OWN CONTROL. `JsonDocument` really does keep both
        // properties -- if a future runtime started collapsing them, every
        // assertion below would pass by asking nothing.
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

        // ⚠️ THE POSITIVE CONTROL, and it is what makes the two refusals about
        // the DUPLICATE and not about anything else in these fixtures: the
        // same shape with one of each pair removed loads, both halves.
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

    /// <summary>
    /// Every <c>deny</c> row carries the reason it was judged and the day.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Renamed 2026-10-04 (previously
    /// <c>EveryDenialCarriesTheRefusalItsCallerReadsAndTheDateItWasJudged</c>).</b>
    /// Since that day a call naming a denied tool is answered the way a call naming
    /// a tool BrowserAI does not have is answered, so a row's <c>why</c> is the
    /// record of the judgement for whoever reads the file, and no caller reads it.
    /// It is still required: a deny with no reason is a judgement nobody can
    /// re-examine.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // Not vacuous, and this is also the count internals/DECISIONS.md publishes about
        // the surface: exactly two tools are withheld, and that is asserted here
        // against the FILE and not against a C# constant, because the file
        // is now what decides.
        //
        // ⚠️ ONE AGAIN since 2026-09-21 (previously two since 2026-09-15,
        // and one before that). `browser_webmcp_call` was NOT un-denied:
        // @playwright/mcp 0.0.82 marked it `skillOnly`, so it is on no wire in
        // any configuration and a row naming it would be a judgement about
        // nothing -- which is the direction `Coverage` refuses on purpose. The
        // liveness reasoning is preserved in tool-verdicts.json's
        // `_rows_removed_because_upstream_withdrew_the_tool` and in
        // upstream-review.json, because the tool can come back and the judgement
        // would then be owed again; re-read in the 0.0.82 bundle, the call path
        // is still unbounded and the new 5 s frame timeout covers only the
        // listing. The number is written here and not derived so that a
        // denial withdrawn in the file is a red build and not a quiet
        // reversal -- and this move went through a snapshot diff and a review
        // first, which is what separates the two.
        //
        // ⚠️ TWO since 2026-10-03 (previously one), and this time somebody
        // decided it: the maintainer removed `browser_resume` from the surface,
        // in his words "I am leaning to remove playwrights own browser_resume and
        // pause and similar from the tool list (and not pass them through). I do
        // not see the utility and I do see a lot of possible confusion with our
        // own resumtion tech", and then "P6 a" (only browser_resume goes). It is
        // Playwright's debugger control and its name differs from BrowserAI's own
        // `browserai_resume` by two letters. Planted red 2026-10-03 against the
        // file as it stood, where the row was still `allow`.
        //
        // ⚠️ SEVEN since 2026-10-04 (previously two): the maintainer's Q365.2 a,
        // in his words, "Drop browser_verify_element_visible,
        // browser_verify_text_visiblem, browser_verify_list_visible,
        // browser_verify_value and browser_generate_locator per your
        // recommendation." Five test-writing helpers, each a deny with the same
        // one-line reason and that day's date. Planted red against the file as it
        // stood, with the five still `allow`.
        //
        // ⚠️ EIGHT since 2026-10-04 a second time (previously seven): the
        // maintainer's Q365.1 a, in his words, "Q365.1 a", and Q365.3, "no
        // further changes besides what I already told you".
        // browser_set_storage_state clears the profile's cookies and site
        // storage before it loads a saved file, so an old file replaces a newer
        // login, and the profile already keeps logins. Planted red against the
        // file as it stood, with the row still `allow`.
        //
        // ⚠️ NINE since 2026-10-08 (previously eight): the maintainer's F1 a, in
        // his words, "f1 a". browser_close is replaced by BrowserAI's own
        // browserai_close. Planted red against the file as it stood, with the row
        // still `allow`.
        await Assert.That(denied.Count).IsEqualTo(9);

        // And them by name, because a count is satisfied by the wrong row. The
        // dates are the file's own: `browser_annotate` judged at the 0.0.79
        // surface, `browser_resume` at the 0.0.83 one, the five on 2026-10-03.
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

        // The storage loader's reason names what it destroys and why nothing is
        // lost by refusing it, which is the judgement a reader of the file needs.
        var loader = denied.Single(row => row.Name == "browser_set_storage_state");

        await Assert.That(loader.Since).IsEqualTo("2026-10-04");
        await Assert.That(loader.Why!).Contains("cookies");
        await Assert.That(loader.Why!).Contains("profile");

        // The second denial's reason is the measured one, liveness, and it says
        // what the call waits for. It deliberately does NOT send a caller to
        // browserai_resume: inside the wedge a pause leaves behind, that tool
        // answers "already open" and changes nothing, so the sentence would be
        // wrong exactly where a caller is most likely to read it.
        var resume = denied.Single(row => row.Name == "browser_resume");

        await Assert.That(resume.Why!).Contains("The reason is liveness");
        await Assert.That(resume.Why!).Contains("next pause");
        await Assert.That(resume.Why!).DoesNotContain("browserai_resume");
        await Assert.That(resume.Since).IsEqualTo("2026-10-03");
    }

    /// <summary>
    /// A denied tool is judged not allowed here, and the words it is answered with are
    /// the proxy's, which carry the tool list.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Round 2 of the texts review, 2026-10-10, #49.</b> The judgement built its own
    /// answer, <c>SessionErrors.ToolDoesNotExist</c> with no tool list, which says
    /// <i>listed below</i> over nothing. No product path reached it, because
    /// <c>BrowserProxy</c> answers every denied name at its door, with the list, before it
    /// asks the judgement anything; the suite was its only caller. So a denial is now a
    /// judgement with no words of its own, and the one sentence a denied name gets is the
    /// proxy's.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-10</b> against the judgement that carried the answer.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ADenialIsAJudgementWithNoWordsOfItsOwn()
    {
        foreach (var denial in RepositoryVerdicts.TheDenials)
        {
            var decision = RepositoryVerdicts.Committed.Decide(denial.Name);

            await Assert.That(decision.IsAllowed).IsFalse().Because(denial.Name);
            await Assert.That(decision.Refusal).IsNull().Because($"{denial.Name} is answered by the proxy, with the tool list, and the judgement said: {decision.Refusal}");
        }

        // And the other two answers are unchanged: an allowed tool, and a name with no row.
        await Assert.That(RepositoryVerdicts.Committed.Decide("browser_navigate").IsAllowed).IsTrue();
        await Assert.That(RepositoryVerdicts.Committed.Decide(NeverATool).Refusal).IsEqualTo(SessionErrors.ToolHasNoVerdict());
    }

    /// <summary>
    /// Every BrowserAI note in the shipped file sits on an <c>allow</c> row of a
    /// tool the snapshot carries, and the notes are the ones the instructions
    /// rewrite moved onto tools.
    /// </summary>
    /// <remarks>
    /// <b>Decided 2026-10-03 by the maintainer, in his words:</b> <i>"Rewrite the
    /// instructions according to b."</i> -- a lean text that keeps only rules
    /// spanning tools, with the advice for one tool moved to that tool as a short
    /// note declared beside its verdict. Upstream's own description and schema
    /// stay as the child sends them; the note is appended at run time and marked
    /// as BrowserAI's.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
                "browser_storage_state",
                "browser_tabs",
                "browser_take_screenshot",
            ]);

        // A saved login that leaves IndexedDB out reads like a whole one, 2026-12-28: upstream's
        // description names what the file holds and never what it does not.
        await Assert.That(RepositoryVerdicts.Committed.Find("browser_storage_state")!.Note!).Contains("leaves IndexedDB out").And.Contains("the session's own folder keeps it");

        // 253 a, 2026-12-28: what a session answers like a person's browser and an AI would not
        // expect is told on the tool that changes it, or that gets round it.
        await Assert.That(RepositoryVerdicts.Committed.Find("browser_emulate_media")!.Note!).Contains("the theme Windows has on this PC").And.Contains("colorScheme: \"light\"");
        await Assert.That(RepositoryVerdicts.Committed.Find("browser_tabs")!.Note!).Contains("is stopped, and no answer says so").And.Contains("action: \"new\"");

        // The shape is the loader's to refuse, so a note on a denied row never
        // loads at all; this is the positive control that the field loads where
        // it is allowed.
        var loaded = ToolVerdicts.Parse(
            Encoding.UTF8.GetBytes((await RepositoryVerdicts.DocumentAsync()).ToJsonString()),
            "the-committed-file.json");

        await Assert.That(loaded.Find("browser_take_screenshot")!.Note).IsNotNull();
    }

    /// <summary>
    /// Every argument refusal names an argument its tool's schema has and is dated, and a
    /// model is told of it twice: on the tool and on the switch.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The maintainer's 208 a and b, 2026-11-18, in his words verbatim:</b> <i>"208 a + b
    /// (until the upstream fix comes in)"</i>. b is the refusal, a row of the file; a is
    /// that the model is told, in <c>browser_tabs</c>' note and in one sentence of
    /// <c>captureNetwork</c>'s description. A refusal the tool list never mentions is a
    /// call a model makes, is refused for, and has no way to have known about, so the arm
    /// holds the two together for every refusal the file will ever carry.
    /// </para>
    /// <para>
    /// <b>The rows are listed by name, as the notes are</b>, so a refusal taken out of the
    /// file is a red build and not a check that passes over nothing. The argument is read
    /// off the committed snapshot, so an upstream rename of it is a red build here too.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
                faults.Add($"'{row.Name}' refuses '{refusal.Argument}', which upstream-snapshots/tools-list.json does not give it as an argument, so the refusal can never be met");
            }

            if (row.Note is not { } note
                || !note.Contains(refusal.Argument, StringComparison.Ordinal)
                || !note.Contains(refusal.Setting, StringComparison.Ordinal))
            {
                faults.Add($"'{row.Name}' refuses '{refusal.Argument}' while '{refusal.Setting}' is on, and its note does not name both, so a model reading the tool is not told");
            }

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

        // ⚠️ THE POSITIVE CONTROL, with the same row from a doctored file: an argument no
        // schema has is caught, so the snapshot reading above can find something.
        var document = await RepositoryVerdicts.DocumentAsync();
        document["upstream"]!["browser_tabs"]!["refuse"]![0]!["argument"] = "anArgumentNoSchemaHas";

        var doctored = ToolVerdicts.Parse(Encoding.UTF8.GetBytes(document.ToJsonString()), "the-doctored-file.json");
        var argument = doctored.Find("browser_tabs")!.Refusals!.Single().Argument;

        await Assert.That(carriers.ContainsKey(argument)).IsFalse();
    }

    /// <summary>
    /// A refusal that names nothing to end it loads, and stands for good.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-21 with the maintainer's 228 b</b>, in his words verbatim:
    /// <i>"228*"</i>. Upstream closed microsoft/playwright#44199 as not planned on
    /// 2026-11-20, so the refusal of an isolated context in a capture session has no
    /// release to wait for, and its row carries no <c>until</c>. An <c>until</c> that is
    /// there and empty is still refused, among the malformed shapes.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ARefusalThatNamesNoEndLoadsAndStandsForGood()
    {
        var document = await RepositoryVerdicts.DocumentAsync();
        Refusing(document, new JsonArray(ARefusal("until", null)));

        var loaded = ToolVerdicts.Parse(Encoding.UTF8.GetBytes(document.ToJsonString()), "a-refusal-with-no-end.json");

        await Assert.That(loaded.Find(NeverATool)!.Refusals!.Single().Until).IsNull();
    }

    /// <summary>
    /// The refusal of an isolated context in a capture session stands for good, and its
    /// words and its tool's note send the model to tracing.
    /// </summary>
    /// <remarks>
    /// <b>The maintainer's 228 b, 2026-12-21, in his words verbatim: <i>"228*"</i>.</b>
    /// Playwright will not give an isolated context an archive of its own, and its tracing
    /// records each isolated context into a trace of its own, which
    /// <c>IsolatedContextTracingTests</c> measures through the published server.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheIsolatedContextRefusalStandsForGoodAndSendsTheModelToTracing()
    {
        var row = RepositoryVerdicts.Committed.Find("browser_tabs")!;
        var refusal = row.Refusals!.Single();

        await Assert.That(refusal.Until).IsNull();
        await Assert.That(refusal.Refusal).Contains("browser_start_tracing");
        await Assert.That(row.Note!).Contains("browser_start_tracing");
    }

    /// <summary>
    /// <c>browser_route</c>'s note says what each way of answering a request does,
    /// <c>@playwright/mcp</c> 0.0.88's three included.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-21.</b> 0.0.88 gave the tool <c>upstream</c>, which fetches the
    /// response from another server, <c>abort</c>, which fails the request, and
    /// <c>bodyFile</c>, which answers from a file the child must be allowed to read: one
    /// inside the session's output folder, which <c>RouteBodyFileTests</c> measures
    /// through the published server.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

    /// <summary>Each per-run switch's description, as <c>browserai_init</c> gives it to a model.</summary>
    /// <returns>Setting name to description.</returns>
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
                    + "The verdicts describe a tool set that is no longer the one shipping. internals/UPSTREAM-REVIEW.md governs what has to be re-read before the stamp is moved.");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, faults)).IsEmpty();

        // The same relation UpstreamSnapshotTests already asserts of the
        // snapshot's provenance, over the same two packages, so a bump moves
        // both stamps or neither.
        await Assert.That(judged.Keys.Order(StringComparer.Ordinal))
            .IsEquivalentTo(TheTwoPackages);
    }

    /// <summary>
    /// Every shape of verdicts file this build refuses to start on, and the
    /// positive control that says the loader accepts a good one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>A missing or malformed file must be LOUD, and the reason is
    /// deny-by-default.</b> Any other configuration file could reasonably fall
    /// back to an empty default; this one cannot, because empty means <i>refuse
    /// every browser call</i>. A silent fallback would present as a server that
    /// starts, advertises a full surface, and then refuses everything with a
    /// sentence about verdicts that names no file -- which is a morning lost to
    /// the wrong question.
    /// </para>
    /// <para>
    /// <b>Each shape asserts on the message, not only on the throw.</b> Every one
    /// of these names the file and what was wrong with it, because the reader is
    /// a person holding a broken install.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // Not JSON at all, which is its own path: the parser's own message is
        // carried and not replaced, because "unexpected token at line 4" is
        // the thing a person fixes.
        var broken = Assert.Throws<InvalidOperationException>(
            () => ToolVerdicts.Parse("{ this is not json"u8, "the-broken-file.json"));

        await Assert.That(broken!.Message).Contains("the-broken-file.json");
        await Assert.That(broken.InnerException).IsNotNull();

        // ⚠️ DELETED 2026-10-08: the arm for a file that is not there at all,
        // which read the payload's copy through ToolVerdicts.Read and expected a
        // FileNotFoundException naming Build-Payload.ps1. The file is compiled
        // into the binary since that day, so an absent one is a build that fails
        // naming it and nothing reads one at run time.

        await Assert.That(string.Join(Environment.NewLine, faults)).IsEmpty();

        // ⚠️ THE POSITIVE CONTROL. The undoctored file loads, so a loader that
        // refused everything would pass every assertion above.
        await Assert.That(RepositoryVerdicts.Parse(await RepositoryVerdicts.DocumentAsync()).Upstream.Count).IsGreaterThan(40);
    }

    /// <summary>
    /// The binary carries the committed file byte for byte, and the payload no
    /// copy of it.
    /// </summary>
    /// <remarks>
    /// <b>Changed 2026-10-08 (previously <c>ThePayloadCarriesTheCommittedFileByteForByte</c>,
    /// over the copy a build target put in the payload).</b> The file is compiled into
    /// the binary since that day, so what ships and what is judged are compared there;
    /// and a copy left in the payload would ship beside it and go stale, so the build
    /// removes one and this holds that it is gone.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// Which tools the snapshot and the verdicts file disagree about, in both
    /// directions.
    /// </summary>
    /// <remarks>
    /// <b>One implementation, read by the real comparison and by its controls,
    /// so the two cannot ask different questions.</b> A control that re-derived
    /// the comparison would eventually prove something about itself.
    /// </remarks>
    /// <param name="verdicts">The file under comparison.</param>
    /// <param name="snapshot">The tool names the golden snapshot carries.</param>
    /// <returns>One sentence per disagreement, in name order.</returns>
    private static List<string> Coverage(ToolVerdicts verdicts, IReadOnlyList<string> snapshot)
    {
        var judged = verdicts.Upstream.Select(row => row.Name).ToList();
        var disagreements = new List<string>();

        disagreements.AddRange(snapshot
            .Except(judged, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(tool =>
                $"'{tool}' is in upstream-snapshots/tools-list.json and has no row in {ToolVerdicts.FileName}. "
                + "A tool arrives unadjudicated when a Playwright bump adds one: nobody has decided whether BrowserAI forwards it, so it is denied at the door until somebody does. "
                + "Follow internals/UPSTREAM-REVIEW.md, then add a row -- 'allow', or 'deny' with the reason a caller will read and the date. internals/RELEASING.md item 4 is where the decision is recorded."));

        disagreements.AddRange(judged
            .Except(snapshot, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(tool =>
                $"'{tool}' has a row in {ToolVerdicts.FileName} and is in no upstream-snapshots/tools-list.json. "
                + "Upstream removed it, or it was never spelled the way upstream spells it: either way the row is a judgement about nothing and the capability it describes is gone. "
                + "Follow internals/UPSTREAM-REVIEW.md and delete the row, recording what went and why, or correct the spelling."));

        return disagreements;
    }

    /// <summary>Every way a verdicts file can be wrong, and how to make it so.</summary>
    /// <returns>What each does, paired with the doctoring.</returns>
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

        // ⚠️ THE NOTE, ADDED 2026-10-04 with the field: a BrowserAI note is
        // appended to the description of a tool BrowserAI forwards, so it is a
        // non-empty string on an `allow` row and nowhere else. A note on a denied
        // tool would describe a tool nobody is shown; on one of ours, a tool whose
        // description is ours already.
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

        // ⚠️ THE ARGUMENT REFUSAL, ADDED 2026-11-18 with the field, the maintainer's 208 b: on
        // an `allow` row only, a non-empty array of objects with exactly the seven members,
        // every one a non-empty string but `except`, which is an array of strings, and a
        // `while` that is one of the per-run switches.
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
    ];

    /// <summary>A refusal the loader takes, with one member changed, or taken out when its value is null.</summary>
    /// <param name="member">The member to change, or <see langword="null"/> for none.</param>
    /// <param name="value">Its value, or <see langword="null"/> to take it out.</param>
    /// <returns>The refusal.</returns>
    private static JsonObject ARefusal(string? member = null, JsonNode? value = null)
    {
        var refusal = new JsonObject
        {
            ["argument"] = "isolatedContext",
            ["except"] = new JsonArray("default"),
            ["while"] = "captureNetwork",
            ["refusal"] = "Do it another way.",
            ["why"] = "because",
            ["since"] = "2026-11-18",
            ["until"] = "a fix",
        };

        if (member is not null)
        {
            if (value is null)
            {
                _ = refusal.Remove(member);
            }
            else
            {
                refusal[member] = value;
            }
        }

        return refusal;
    }

    /// <summary>Gives the synthetic allowed tool the refusals given.</summary>
    /// <param name="file">The file.</param>
    /// <param name="refusals">What its <c>refuse</c> member holds.</param>
    private static void Refusing(JsonObject file, JsonNode refusals) =>
        file["upstream"]![NeverATool] = new JsonObject { ["verdict"] = "allow", ["refuse"] = refusals };

    private static async Task<IReadOnlyList<string>> SnapshotAsync() =>
        [.. (await UpstreamSurface.SnapshotDescriptionsAsync()).Select(entry => entry.Name)];
}
