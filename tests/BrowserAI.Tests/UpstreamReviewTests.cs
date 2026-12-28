// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BrowserAI.Tests;

/// <summary>
/// The marker test: the version the build resolved equals the version a human
/// reviewed, for every upstream in <c>upstream-review.json</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>A red test here is never fixed by editing that file.</b> It means the
/// build resolved a version nobody has reviewed, and the fix is
/// <c>internals/UPSTREAM-REVIEW.md</c>: diff upstream's tests, diff <c>config.d.ts</c>,
/// check <c>browsers.json</c> and the CLI surface, then record what changed,
/// what was adopted, and what was declined and why. Bumping the number to make
/// this green defeats the only mechanism that catches a behaviour change
/// behind an identical schema.
/// </para>
/// <para>
/// This is the half the four snapshots cannot do. They catch a surface that
/// moved; this catches a version that moved whether or not its surface did.
/// </para>
/// </remarks>
internal sealed partial class UpstreamReviewTests
{
    /// <summary>
    /// Upstreams that are reviewed but that nothing in the build references
    /// yet, so there is no resolved version to compare against.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Named, not skipped. A missing comparison that reports nothing is
    /// the failure this project exists to eliminate, so the day an upstream
    /// enters the build this list stops matching and the suite says so.
    /// </para>
    /// <para>
    /// <b>It worked.</b> <c>ModelContextProtocol</c> left this list on
    /// 2026-08-16 at build-order step 5, one step earlier than the note here
    /// predicted, because the two custom transports need the SDK's
    /// <c>TransportBase</c> and <c>IClientTransport</c>. Adding the package
    /// turned this test red on its own, with no other change; it resolved
    /// <b>2.2.0</b>, which is the version <c>upstream-review.json</c> records
    /// as reviewed, so no review was owed and the marker test was already
    /// green.
    /// </para>
    /// <para>
    /// <b>It worked a second time.</b> <c>Velopack</c> left the list on
    /// 2026-08-16, when the update path was built --
    /// exactly where this note predicted -- and again the only change was adding
    /// the package: this test went red on its own. It resolved <b>1.2.0</b>,
    /// which is what <c>upstream-review.json</c> records as reviewed, so no
    /// review was owed. <b>The list is now empty, and an empty list is the
    /// state this test is most useful in</b> -- every reviewed upstream is in
    /// the build, so any unresolved one is a defect and not a plan.
    /// </para>
    /// </remarks>
    private static readonly string[] NotReferencedByAnyProjectYet = [];

    [Test]
    public async Task EveryReviewedVersionEqualsTheVersionTheBuildResolved()
    {
        var mismatches = new List<string>();

        foreach (var (name, reviewed, _, _) in await UpstreamsAsync())
        {
            if (await ResolveAsync(name) is { } resolved && resolved != reviewed)
            {
                mismatches.Add($"{name}: reviewed {reviewed}, resolved {resolved}");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, mismatches)).IsEmpty();
    }

    [Test]
    public async Task TheUpstreamsWithNothingResolvedAreExactlyTheOnesNotInTheBuildYet()
    {
        var unresolved = new List<string>();

        foreach (var (name, _, _, _) in await UpstreamsAsync())
        {
            if (await ResolveAsync(name) is null)
            {
                unresolved.Add(name);
            }
        }

        await Assert.That(string.Join(", ", unresolved.Except(NotReferencedByAnyProjectYet, StringComparer.Ordinal))).IsEmpty();
        await Assert.That(string.Join(", ", NotReferencedByAnyProjectYet.Except(unresolved, StringComparer.Ordinal))).IsEmpty();
    }

    [Test]
    public async Task EveryEntryCarriesNotesAndAnIsoDate()
    {
        // "An empty note is a review that did not happen, and it is visible as
        // such in the diff" (internals/UPSTREAM-REVIEW.md). Visible is not enough on its
        // own, so it is also a failing test.
        var defective = new List<string>();

        foreach (var (name, _, date, notes) in await UpstreamsAsync())
        {
            if (string.IsNullOrWhiteSpace(notes))
            {
                defective.Add($"{name}: empty notes");
            }

            if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                defective.Add($"{name}: date '{date}' is not ISO 8601");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, defective)).IsEmpty();
    }

    [Test]
    public async Task TheReviewedUpstreamsAreTheOnesTheDriftCheckResolves()
    {
        // Renamed 2026-10-03 from TheFiveReviewedUpstreamsAreTheOnesTheDriftCheckResolves,
        // when RegisterAI made the set six and the number in the name false.
        //
        // Two files list the same upstreams for different reasons:
        // upstream-review.json records what was reviewed, drift-check.json
        // records what a lookup last saw. A name in one and not the other is
        // an upstream that either drifts unwatched or is watched and never
        // reviewed.
        var watched = await DriftCheckedUpstreamsAsync();
        var reviewed = (await UpstreamsAsync()).Select(upstream => upstream.Name).ToList();

        await Assert.That(string.Join(", ", watched.Except(reviewed, StringComparer.Ordinal))).IsEmpty();
        await Assert.That(string.Join(", ", reviewed.Except(watched, StringComparer.Ordinal))).IsEmpty();
    }


    /// <summary>
    /// Every review entry adjudicates every golden snapshot by name, and the set
    /// of names is exactly what <c>upstream-snapshots/</c> holds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This is the <c>snapshots</c> half of what
    /// <see href="../../internals/TESTING.md">the marker gate</see> specifies, and it is the half
    /// that could be built.</b> The other half, <c>reverification</c>, is built
    /// since 2026-12-26 and held by
    /// <see cref="EveryManualReVerificationRowIsAnsweredByNameAtTheReviewedVersions"/>.
    /// <i>Corrected that day (previously "is deliberately not built, and the reason
    /// is in <c>TODO.md</c>: there are around forty manual rows, and a test
    /// demanding an outcome for each of them today could only be satisfied by
    /// typing forty outcomes nobody measured").</i>
    /// </para>
    /// <para>
    /// <b>The file list is asserted in BOTH directions, and that is the arm's real
    /// content.</b> A fifth golden snapshot would force every entry to answer for
    /// it, and a deleted one cannot linger as a line nobody re-reads. An entry that
    /// answers three of four is a review that looked at three, and the shape that
    /// hides it is a block that looks complete because every line in it is right.
    /// </para>
    /// <para>
    /// ⚠️ <b>WHAT THIS CANNOT DO, said here so nobody reads it as more than it
    /// is.</b> It cannot tell whether an adjudication is TRUE. <c>unchanged</c> on
    /// a snapshot that moved is a false sentence in a JSON string, and no scan
    /// reaches it; that is what the procedure, the notes and a human reading the
    /// regenerate-and-diff output are for. What this holds is that every snapshot
    /// was ANSWERED, which is the failure that actually happens -- a review that
    /// adjudicates what it noticed and is silent about the rest.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-09-23</b> by deleting one snapshot line from one entry,
    /// and watched naming the entry and the missing file.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryEntryAdjudicatesEveryGoldenSnapshotByName()
    {
        var golden = new DirectoryInfo(Path.Combine(RepositoryLayout.Root.FullName, "upstream-snapshots"))
            .EnumerateFiles()
            .Select(file => file.Name)
            .Order(StringComparer.Ordinal)
            .ToList();

        // ⚠️ THE CORPUS CONTROL. An empty directory would make every entry below
        // vacuously complete, which is what a clean run looks like.
        await Assert.That(golden.Count).IsEqualTo(4);

        var defective = new List<string>();

        foreach (var (name, adjudications) in await SnapshotBlocksAsync())
        {
            foreach (var missing in golden.Except(adjudications.Keys, StringComparer.Ordinal))
            {
                defective.Add($"{name}: says nothing about '{missing}' -- four snapshots, four lines, every entry, every time");
            }

            foreach (var stranger in adjudications.Keys.Except(golden, StringComparer.Ordinal))
            {
                defective.Add($"{name}: adjudicates '{stranger}', which is not a file under upstream-snapshots/");
            }

            foreach (var (file, verdict) in adjudications)
            {
                if (!verdict.StartsWith("unchanged", StringComparison.Ordinal)
                    && !verdict.StartsWith("changed", StringComparison.Ordinal))
                {
                    defective.Add($"{name}/{file}: a verdict opens with 'unchanged' or 'changed' and this one opens '{verdict.Split(' ')[0]}'");
                    continue;
                }

                if (verdict.StartsWith("changed", StringComparison.Ordinal) && verdict.Length < 80)
                {
                    defective.Add($"{name}/{file}: 'changed' with no adjudication behind it -- {verdict.Length} characters");
                }
            }
        }

        await Assert.That(string.Join(Environment.NewLine, defective)).IsEmpty();
    }

    /// <summary>
    /// Every manual row of the re-verification index is answered by name, nothing
    /// else is, and every answer holds for the versions this file says were reviewed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This is the <c>reverification</c> half of what <c>internals/TESTING.md</c>
    /// specifies, built on 2026-12-26</b>, once every manual row had been run or named
    /// as not reached. The rows are asked of
    /// <see cref="ReVerificationIndexTests.IsManual"/>, so this gate and the index's
    /// own cannot disagree about which rows a person answers.
    /// </para>
    /// <para>
    /// <b>One block for the file and not one per upstream.</b> A row can rest on
    /// several upstreams and has one answer; its <c>at</c> names each thing it rests
    /// on with the version the answer was established at. A bump of one upstream
    /// therefore turns red exactly the rows that name it, and one
    /// <c>carried_over</c> line with one proof answers all that it did not move.
    /// </para>
    /// <para>
    /// <b>A row is answered by a run or not at all, and a proof only takes that run
    /// further.</b> There is no outcome <i>carried</i>, because the line in
    /// <c>carried_over</c> is where a proof and the version of the run stand; an
    /// answer that said <i>carried</i> by itself passed with neither, for a day, and
    /// six rows had it. A row nobody reached has no run to carry.
    /// </para>
    /// <para>
    /// <b>A name in <c>at</c> is a reviewed upstream or one of
    /// <see cref="ThingsNoEntryReviews"/>.</b> The comparison is by name, so a
    /// misspelt upstream would be compared with nothing and never go red.
    /// </para>
    /// <para>
    /// ⚠️ <b>What this cannot see.</b> Whether an outcome is true. And nothing here
    /// goes red when Windows, Claude Code, Codex or the .NET SDK moves, because no
    /// entry of this file reviews them: the version stands in the row's <c>at</c>, and
    /// <c>internals/UPSTREAM-REVIEW.md</c> says when a person looks at it. Nor does it see an
    /// upstream a row rests on and its <c>at</c> leaves out.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryManualReVerificationRowIsAnsweredByNameAtTheReviewedVersions()
    {
        var manual = (await ReVerificationIndexTests.RowsAsync())
            .Where(row => ReVerificationIndexTests.IsManual(row.AutomatedBy))
            .Select(row => row.Number)
            .ToList();

        // The corpus control: an index the parser no longer reads would leave
        // nothing to answer.
        await Assert.That(manual.Count).IsGreaterThan(100);

        var reviewed = (await UpstreamsAsync()).ToDictionary(upstream => upstream.Name, upstream => upstream.Reviewed ?? string.Empty, StringComparer.Ordinal);

        using var review = JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(RepositoryLayout.Root.FullName, "upstream-review.json")));

        await Assert.That(review.RootElement.TryGetProperty("reverification", out var block))
            .IsTrue()
            .Because($"{manual.Count.ToString(CultureInfo.InvariantCulture)} rows of internals/kb/re-verification.md are manual and upstream-review.json has no 'reverification' to answer them in");

        await Assert.That(string.Join(Environment.NewLine, ReverificationFaults(manual, reviewed, block))).IsEmpty();
    }

    /// <summary>One fault of each kind, and the answers beside it that carry none.</summary>
    /// <param name="block">The doctored <c>reverification</c> block.</param>
    /// <param name="expected">What the one fault says, or nothing where there is none.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments("""{"rows":{"1":RUN,"2":RUN,"3":MISSED},"carried_over":[]}""", "")]
    [Arguments("""{"rows":{"1":RUN,"2":RUN},"carried_over":[]}""", "row 3: manual in internals/kb/re-verification.md and not answered")]
    [Arguments("""{"rows":{"1":RUN,"2":RUN,"3":MISSED,"4":RUN},"carried_over":[]}""", "row 4: answered, and not a manual row")]
    [Arguments("""{"rows":{"1":RUN,"1":RUN,"2":RUN,"3":MISSED},"carried_over":[]}""", "row 1: answered twice")]
    [Arguments("""{"rows":{"1":{"outcome":"fine","at":{"a":"2"},"says":"SAYS"},"2":RUN,"3":MISSED},"carried_over":[]}""", "row 1: 'fine' is not an outcome")]
    [Arguments("""{"rows":{"1":{"outcome":"run","at":{"a":"2"},"says":"SAYS"},"2":RUN,"3":MISSED},"carried_over":[]}""", "row 1: run, with no date")]
    [Arguments("""{"rows":{"1":RUN,"2":{"outcome":"carried","last":"2026-10-03 @ a 1","at":{"a":"2"},"says":"SAYS"},"3":MISSED},"carried_over":[]}""", "row 2: 'carried' is not an outcome")]
    [Arguments("""{"rows":{"1":RUN,"2":RUN,"3":{"outcome":"not reached","last":"never","at":{"a":"2"},"says":"SAYS"}},"carried_over":[]}""", "row 3: not reached, and 'needs' does not say what it takes")]
    [Arguments("""{"rows":{"1":{"outcome":"run","date":"2026-12-25","at":{"a":"2"},"says":"held"},"2":RUN,"3":MISSED},"carried_over":[]}""", "row 1: 'says' does not say what came out")]
    [Arguments("""{"rows":{"1":{"outcome":"run","date":"2026-12-25","at":{},"says":"SAYS"},"2":RUN,"3":MISSED},"carried_over":[]}""", "row 1: 'at' names nothing it rests on")]
    [Arguments("""{"rows":{"1":{"outcome":"run","date":"2026-12-25","at":{"a":"2","A":"2","Windows":"11"},"says":"SAYS"},"2":RUN,"3":MISSED},"carried_over":[]}""", "row 1: 'A' in 'at' is no upstream this file reviews")]
    [Arguments("""{"rows":{"1":OLD,"2":RUN,"3":MISSED},"carried_over":[]}""", "row 1: answered at a 1, and 2 is reviewed")]
    [Arguments("""{"rows":{"1":{"outcome":"run","date":"2026-12-25","at":{"Chromium":"2"},"says":"SAYS"},"2":RUN,"3":MISSED},"carried_over":[]}""", "row 1: 'at' names Chromium and not playwright-core")]
    [Arguments("""{"rows":{"1":OLD,"2":RUN,"3":MISSED},"carried_over":[{"upstream":"a","from":"1","to":"2","proof":"SAYS","rows":["1"]}]}""", "")]
    [Arguments("""{"rows":{"1":OLD,"2":RUN,"3":MISSED},"carried_over":[{"upstream":"a","from":"1.5","to":"2","proof":"SAYS","rows":["1"]}]}""", "carried_over a 1.5 to 2: row 1 was not answered at 1.5")]
    [Arguments("""{"rows":{"1":RUN,"2":RUN,"3":MISSED},"carried_over":[{"upstream":"a","from":"1","to":"1.5","proof":"SAYS","rows":[]}]}""", "carried_over a 1 to 1.5: 2 is reviewed")]
    [Arguments("""{"rows":{"1":OLD,"2":RUN,"3":MISSED},"carried_over":[{"upstream":"a","from":"1","to":"2","proof":"same","rows":["1"]}]}""", "carried_over a 1 to 2: 'proof' does not say what is the same")]
    [Arguments("""{"rows":{"1":RUN,"2":RUN,"3":{"outcome":"not reached","last":"never","needs":"SAYS","at":{"a":"1"},"says":"SAYS"}},"carried_over":[{"upstream":"a","from":"1","to":"2","proof":"SAYS","rows":["3"]}]}""", "carried_over a 1 to 2: row 3 was not reached")]
    public async Task AReVerificationAnswerThatIsMissingOrIncompleteIsNamed(string block, string expected)
    {
        ArgumentNullException.ThrowIfNull(block);

        const string Says = "what was run and what came out of it, in a whole sentence";
        const string Rest = "\"at\":{\"a\":\"2\"},\"says\":\"SAYS\"";

        using var doctored = JsonDocument.Parse(block
            .Replace("RUN", "{\"outcome\":\"run\",\"date\":\"2026-12-25\"," + Rest + "}", StringComparison.Ordinal)
            .Replace("OLD", "{\"outcome\":\"run\",\"date\":\"2026-12-25\",\"at\":{\"a\":\"1\",\"Windows\":\"11\"},\"says\":\"SAYS\"}", StringComparison.Ordinal)
            .Replace("MISSED", "{\"outcome\":\"not reached\",\"last\":\"never\",\"needs\":\"SAYS\"," + Rest + "}", StringComparison.Ordinal)
            .Replace("SAYS", Says, StringComparison.Ordinal));

        var faults = ReverificationFaults(
            ["1", "2", "3"],
            new Dictionary<string, string>(StringComparer.Ordinal) { ["a"] = "2" },
            doctored.RootElement);

        await Assert.That(faults.Count).IsEqualTo(expected.Length is 0 ? 0 : 1);
        await Assert.That(string.Concat(faults)).StartsWith(expected);
    }

    /// <summary>The whole judgement over the block, so the controls go through the same one.</summary>
    /// <param name="manual">The numbers of the index's manual rows.</param>
    /// <param name="reviewed">Each upstream's reviewed version.</param>
    /// <param name="block">The <c>reverification</c> block.</param>
    /// <returns>One line per fault.</returns>
    private static List<string> ReverificationFaults(
        IReadOnlyList<string> manual,
        Dictionary<string, string> reviewed,
        JsonElement block)
    {
        var faults = new List<string>();
        var rows = block.GetProperty("rows").EnumerateObject().ToList();
        var numbers = rows.Select(row => row.Name).ToList();

        faults.AddRange(manual.Except(numbers, StringComparer.Ordinal)
            .Select(number => $"row {number}: manual in internals/kb/re-verification.md and not answered -- run it or say why it was not reached"));
        faults.AddRange(numbers.Except(manual, StringComparer.Ordinal)
            .Select(number => $"row {number}: answered, and not a manual row of internals/kb/re-verification.md"));
        faults.AddRange(numbers.CountBy(number => number, StringComparer.Ordinal)
            .Where(counted => counted.Value > 1)
            .Select(counted => $"row {counted.Key}: answered twice"));

        var answeredAt = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var notReached = new HashSet<string>(StringComparer.Ordinal);

        foreach (var row in rows)
        {
            var at = row.Value.TryGetProperty("at", out var versions)
                ? versions.EnumerateObject().ToDictionary(thing => thing.Name, thing => thing.Value.GetString() ?? string.Empty, StringComparer.Ordinal)
                : [];

            answeredAt[row.Name] = at;

            if (OutcomeFault(row.Value) is { } fault)
            {
                faults.Add($"row {row.Name}: {fault}");
            }

            if (TextOf(row.Value, "says").Length < 40)
            {
                faults.Add($"row {row.Name}: 'says' does not say what came out");
            }

            if (at.Count is 0)
            {
                faults.Add($"row {row.Name}: 'at' names nothing it rests on");
            }

            faults.AddRange(at.Keys
                .Where(thing => !reviewed.ContainsKey(thing) && !ThingsNoEntryReviews.Contains(thing))
                .Select(thing => $"row {row.Name}: '{thing}' in 'at' is no upstream this file reviews and none of the names beside them, so nothing would compare it"));

            // The provisioned browsers come with playwright-core, so an answer that names
            // one and not that package would stand through every roll that moves them.
            faults.AddRange(at.Keys
                .Where(thing => thing is "Chromium" or "Firefox" && !at.ContainsKey("playwright-core"))
                .Select(thing => $"row {row.Name}: 'at' names {thing} and not playwright-core, whose roll is what moves it"));

            if (TextOf(row.Value, "outcome") is "not reached")
            {
                _ = notReached.Add(row.Name);
            }
        }

        var carried = new HashSet<(string Row, string Upstream)>();

        foreach (var line in block.GetProperty("carried_over").EnumerateArray())
        {
            var (upstream, from, to) = (TextOf(line, "upstream"), TextOf(line, "from"), TextOf(line, "to"));
            var name = $"carried_over {upstream} {from} to {to}";

            if (reviewed.GetValueOrDefault(upstream) is var version && version != to)
            {
                faults.Add($"{name}: {version ?? "no such upstream"} is reviewed");
                continue;
            }

            if (TextOf(line, "proof").Length < 40)
            {
                faults.Add($"{name}: 'proof' does not say what is the same in both versions");
            }

            foreach (var number in line.GetProperty("rows").EnumerateArray().Select(row => row.GetString() ?? string.Empty))
            {
                // Against the version of the run itself, never the last hop: a row
                // carried twice in small steps is a row nobody compared. And a row
                // that was not reached has no run at the versions it names.
                if (notReached.Contains(number))
                {
                    faults.Add($"{name}: row {number} was not reached, so there is no run to carry -- answer it anew");
                }
                else if (answeredAt.GetValueOrDefault(number)?.GetValueOrDefault(upstream) != from)
                {
                    faults.Add($"{name}: row {number} was not answered at {from}");
                }

                _ = carried.Add((number, upstream));
            }
        }

        faults.AddRange(
            from row in answeredAt
            from thing in row.Value
            where reviewed.TryGetValue(thing.Key, out var version)
                && version != thing.Value
                && !carried.Contains((row.Key, thing.Key))
            select $"row {row.Key}: answered at {thing.Key} {thing.Value}, and {reviewed[thing.Key]} is reviewed -- run it again, or list it in carried_over with what shows that it did not move");

        return faults;
    }

    /// <summary>
    /// What a row can rest on that has no entry in this file: a bump of one turns
    /// nothing red, so a name is added here by hand and never by a typing slip.
    /// </summary>
    private static readonly HashSet<string> ThingsNoEntryReviews =
    [
        with(StringComparer.Ordinal),
        ".NET",
        ".NET SDK",
        "BannedApiAnalyzers",
        "BrowserAI",
        "Chromium",
        "Claude Code",
        "codex-cli",
        "CsWin32",
        "DeepSeek Harness",
        "Firefox",
        "Firefox, the installed one",
        "Git for Windows",
        "GitHub",
        "ILC",
        "Microsoft.Testing.Platform",
        "MinVer",
        "NuGet",
        "PowerShell",
        "Serilog.Sinks.Console",
        "SQLite",
        "TUnit",
        "Windows",
    ];

    private static string? OutcomeFault(JsonElement answer) => TextOf(answer, "outcome") switch
    {
        "run" => DateOnly.TryParseExact(TextOf(answer, "date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            ? null
            : "run, with no date",
        "not reached" => TextOf(answer, "needs").Length < 20
            ? "not reached, and 'needs' does not say what it takes"
            : IsoDate().IsMatch(TextOf(answer, "last")) || TextOf(answer, "last") is "never"
                ? null
                : "not reached, and 'last' says neither when it was last run nor 'never'",
        var other => $"'{other}' is not an outcome: run or not reached",
    };

    private static string TextOf(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) ? value.GetString() ?? string.Empty : string.Empty;

    [GeneratedRegex(@"\b\d{4}-\d{2}-\d{2}\b")]
    private static partial Regex IsoDate();

    /// <summary>Each entry's per-snapshot adjudications.</summary>
    /// <returns>One pair per upstream, naming the snapshot and its verdict.</returns>
    private static async Task<List<(string Name, Dictionary<string, string> Adjudications)>> SnapshotBlocksAsync()
    {
        using var review = JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(RepositoryLayout.Root.FullName, "upstream-review.json")));

        return
        [
            .. review.RootElement.GetProperty("upstreams").EnumerateObject()
                .Select(entry => (
                    entry.Name,
                    entry.Value.TryGetProperty("snapshots", out var block)
                        ? block.EnumerateObject().ToDictionary(
                            adjudication => adjudication.Name,
                            adjudication => adjudication.Value.GetString() ?? string.Empty,
                            StringComparer.Ordinal)
                        : [])),
        ];
    }

    private static async Task<string?> ResolveAsync(string upstream) => upstream switch
    {
        "@playwright/mcp" or "playwright-core" => await ResolvedVersions.FromPayloadLockAsync(upstream),
        "node" => await ResolvedVersions.FromSnapshotProvenanceAsync("node"),
        "RegisterAI" => await ResolvedVersions.FromRegisterAiStampAsync(),
        _ => await ResolvedVersions.FromNuGetLocksAsync(upstream),
    };

    private static async Task<List<string>> DriftCheckedUpstreamsAsync()
    {
        using var drift = JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(RepositoryLayout.Root.FullName, "drift-check.json")));

        return [.. drift.RootElement.GetProperty("resolved").EnumerateObject().Select(property => property.Name)];
    }

    private static async Task<List<(string Name, string? Reviewed, string? Date, string? Notes)>> UpstreamsAsync()
    {
        using var review = JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(RepositoryLayout.Root.FullName, "upstream-review.json")));

        return
        [
            .. review.RootElement.GetProperty("upstreams").EnumerateObject()
                .Select(entry => (
                    entry.Name,
                    entry.Value.GetProperty("reviewed").GetString(),
                    entry.Value.GetProperty("date").GetString(),
                    entry.Value.GetProperty("notes").GetString())),
        ];
    }
}
