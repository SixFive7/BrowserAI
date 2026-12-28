// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// Guards the <c>Automated by</c> column of the re-verification index in
/// <c>internals/kb/re-verification.md</c>, and the marker count that index reports about
/// itself.
/// </summary>
/// <remarks>
/// <para>
/// The index lists the measured facts a version bump can silently invalidate.
/// A row naming a test is answered by the suite; a row marked <i>manual</i>
/// must be answered by name in the <c>upstream-review.json</c> entry. The rule
/// this class enforces is the one the index states about itself: <b>naming a
/// test that does not exist is worse than leaving a row manual, because it
/// reads as covered.</b>
/// </para>
/// <para>
/// It is a real failure and not a hypothetical one. Wiring the <c>Automated by</c>
/// column found eight rows naming test types that no build had ever produced --
/// written from spike work that never reached the suite -- and a planning
/// document asserting those tests already existed.
/// </para>
/// <para>
/// <b>The index moved out of <c>internals/kb/README.md</c> on 2026-08-17</b>, because it
/// was 74% of a file whose job is to be an article index. The anchor sentence
/// it is read by is byte-identical across that move except for the marker
/// count, which is the point: rewording the anchor is what would unhook this
/// check, so it was not reworded.
/// </para>
/// <para>
/// <b>The count is scoped to the articles, and that is a fix and not a
/// convenience.</b> It used to sweep every tracked <c>.md</c> in the
/// repository, which meant five sentences of prose <i>about</i> the convention --
/// in <c>AGENTS.md</c>, <c>TODO.md</c> and the plan -- were counted as if they
/// stamped facts, and the recorded number was 195 for 190 stamped facts. The
/// counter now reads <c>internals/kb/</c> and nothing else, minus the two pages whose job
/// is to discuss the convention. A real marker added anywhere in an article is
/// still red.
/// </para>
/// </remarks>
internal sealed partial class ReVerificationIndexTests
{
    private static readonly string[] IgnoredDirectories = [".git", ".work", "payload", "bin", "obj", "node_modules"];

    /// <summary>
    /// The two pages under <c>internals/kb/</c> that are not articles: they discuss the
    /// convention instead of stamping facts with it, so their occurrences of
    /// the token are mentions and must not be counted.
    /// </summary>
    private static readonly string[] NotArticles = ["README.md", "re-verification.md"];

    [Test]
    public async Task EveryRowIsEitherManualOrNamesSomethingThatExists()
    {
        await Assert.That(string.Join(Environment.NewLine, Offenders(await RowsAsync()))).IsEmpty();

        // ⚠️ BOTH DIRECTIONS over the clause, off synthetic rows and not by
        // doctoring the index: a name inside a `previously "..."` clause is a
        // record of what a row USED to name, and a name outside one is a claim.
        // Only the second is this gate's business.
        var superseded = Offenders([("9", "`ReVerificationIndexTests.TheIndexReportsItsOwnSizeCorrectly`, *previously \"`GoneTests.Vanished`\"*", "")]);
        var claimed = Offenders([("9", "`GoneTests.Vanished`", "")]);

        await Assert.That(string.Join(Environment.NewLine, superseded)).IsEmpty();
        await Assert.That(claimed.Count).IsEqualTo(1);

        // And a cell whose only name is inside the clause names nothing now,
        // which is a different offence from naming something that is gone.
        var emptied = Offenders([("9", "*previously \"`GoneTests.Vanished`\"*", "")]);

        await Assert.That(emptied.Count).IsEqualTo(1);
        await Assert.That(emptied[0]).Contains("names neither a test nor manual");

        // The word is a claim too, so inside the clause it is what the row used
        // to say: such a row is judged by the test it names now. A name with a
        // bracket is a log event, which no type or member can be called.
        var formerlyManual = Offenders([("9", "`GoneTests.Vanished`, *previously \"manual: nothing reads it\"*", "")]);
        var logEvent = Offenders([("9", "`ReVerificationIndexTests` reads `Startup[9]`", "")]);

        await Assert.That(formerlyManual.Count).IsEqualTo(1);
        await Assert.That(string.Join(Environment.NewLine, logEvent)).IsEmpty();

        // A test named anywhere in a row is a claim that it is there, in a manual
        // row as much as in one a test answers.
        var besideManual = Offenders([("9", "*manual*; the rest is held", "run `GoneTests.Vanished`, then `GoneTests`, and read `extension.js`")]);
        var besideManualFormerly = Offenders([("9", "*manual*", "`ReVerificationIndexTests` *(previously \"`GoneTests.Vanished`\")*")]);

        await Assert.That(besideManual.Count).IsEqualTo(2);
        await Assert.That(string.Join(Environment.NewLine, besideManualFormerly)).IsEmpty();
    }

    /// <summary>
    /// A numbered line of the index that does not split into five cells is a red
    /// build and not a row nobody reads.
    /// </summary>
    /// <remarks>
    /// <see cref="RowsAsync"/> skips a line with any other count, so a row written
    /// without one of its cells, or with a pipe inside one, left every gate over
    /// this table at once, the one that asks for its answer included.
    /// <c>HazardIndexTests.EveryLineOfTheTableSplitsIntoTheFieldsTheParserReads</c>
    /// is the same guard on the other table. <b>Written on 2026-12-26</b>, after a
    /// new row had arrived with its last two cells written as one.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryNumberedLineOfTheIndexSplitsIntoItsFiveCells()
    {
        var lines = await File.ReadAllLinesAsync(IndexPath);

        await Assert.That(string.Join(Environment.NewLine, UnreadableRows(lines))).IsEmpty();

        // Both ways of losing a row, and a line that is one.
        var controls = UnreadableRows(["| 1 | a | b | c | d |", "| 2 | a | b | c |", "| 3b | a `x | y` | b | c | d |", "| What | a |"]);

        await Assert.That(controls.Count).IsEqualTo(2);
        await Assert.That(controls[0]).StartsWith("row 2: 4 cells and not 5");
        await Assert.That(controls[1]).StartsWith("row 3b: 6 cells and not 5");
    }

    /// <summary>The numbered lines the parser passes over.</summary>
    /// <param name="lines">The index's lines.</param>
    /// <returns>One line per row, with the number of cells it has.</returns>
    private static List<string> UnreadableRows(IEnumerable<string> lines) =>
    [
        .. from line in lines
           let cells = line.Split('|', StringSplitOptions.None)
           where line.StartsWith('|', StringComparison.Ordinal) && cells.Length != 7 && RowNumber().IsMatch(cells[1].Trim())
           select $"row {cells[1].Trim()}: {(cells.Length - 2).ToString(CultureInfo.InvariantCulture)} cells and not 5, so no gate over this table reads it",
    ];

    /// <summary>
    /// Whether a row leaves something to a person: its <c>Automated by</c> cell
    /// says <i>manual</i>, outside every <c>previously "..."</c> clause.
    /// </summary>
    /// <remarks>
    /// <b>One definition, asked by both gates.</b> <see cref="Offenders"/> passes
    /// such a row without a test, and <c>UpstreamReviewTests</c> requires an
    /// answer for it by name in <c>upstream-review.json</c>. A row a test holds
    /// in part says which half is manual, and that half is what is answered.
    /// Until 2026-12-26 the word counted inside the clause as well, so a row
    /// corrected from <i>manual</i> to a test had that test's name read by
    /// nothing.
    /// </remarks>
    /// <param name="automatedBy">The row's <c>Automated by</c> cell.</param>
    /// <returns>Whether a person has to answer it.</returns>
    internal static bool IsManual(string automatedBy) =>
        CorrectionClause.Strip(automatedBy).Contains("manual", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The whole per-row judgement, so the controls can drive both directions
    /// through it.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>The <c>previously "..."</c> clause is stripped first, and it was not
    /// until 2026-08-26.</b> <c>HazardIndexTests</c> has read around it since
    /// the day that gate provoked its first correction; this one did not, so a
    /// superseded test name quoted the way <c>AGENTS.md</c> requires -- verbatim,
    /// in backticks -- failed here while the identical correction passed there.
    /// The cost was paid in the document: rows 19 and 96 of the index quoted
    /// dead test names <b>without</b> backticks and explained the gate in prose,
    /// which is a document bent around a test. Both now read as corrections, and
    /// the clause has [one definition](Harness/CorrectionClause.cs) that both
    /// gates ask.
    /// <para>
    /// <b>A test named in any cell has to exist, and that includes a manual row's.</b>
    /// Until 2026-12-26 a row that said <i>manual</i> was passed over whole, and seven
    /// such rows named a test that had been renamed, deleted or never written, one of them
    /// as the way to check the row. Only a name that ends in <c>Tests</c>, alone or
    /// with a member, is read there, because those cells name other things in
    /// backticks as well.
    /// </para>
    /// </remarks>
    /// <param name="rows">The rows to judge.</param>
    /// <returns>One complaint per row that names nothing, or names something gone.</returns>
    private static List<string> Offenders(IEnumerable<(string Number, string AutomatedBy, string Content)> rows)
    {
        var offenders = new List<string>();

        foreach (var (number, automatedBy, content) in rows)
        {
            offenders.AddRange(Backticked().Matches(CorrectionClause.Strip(content))
                .Select(match => match.Groups[1].Value)
                .Where(name => TestName().IsMatch(name) && !Exists(name))
                .Select(name => $"row {number}: '{name}' does not exist"));

            if (IsManual(automatedBy))
            {
                continue;
            }

            var claims = CorrectionClause.Strip(automatedBy);

            var named = Backticked().Matches(claims)
                .Select(match => match.Groups[1].Value)
                .Where(name => !name.Contains('[', StringComparison.Ordinal))
                .ToList();
            if (named.Count == 0)
            {
                offenders.Add($"row {number}: '{automatedBy}' names neither a test nor manual");
                continue;
            }

            offenders.AddRange(named
                .Where(name => !Exists(name))
                .Select(name => $"row {number}: '{name}' does not exist"));
        }

        return [.. offenders.Distinct(StringComparer.Ordinal)];
    }

    [Test]
    public async Task TheIndexReportsItsOwnSizeCorrectly()
    {
        var recorded = await RecordedCountsAsync();

        // The sentence this reads is the anchor. If it has been reworded, the
        // counts it carries are no longer checked by anything, which is the
        // exact drift the note in that file exists to complain about.
        await Assert.That(recorded.Success).IsTrue();

        var rows = await RowsAsync();
        await Assert.That(int.Parse(recorded.Groups["lines"].Value, CultureInfo.InvariantCulture)).IsEqualTo(rows.Count);
        await Assert.That(int.Parse(recorded.Groups["rows"].Value, CultureInfo.InvariantCulture))
            .IsEqualTo(rows.Select(row => Digits().Match(row.Number).Value).Distinct(StringComparer.Ordinal).Count());
    }

    [Test]
    public async Task TheRecordedFloatsMarkerCountIsWhatTheTreeHolds()
    {
        // "Across the articles", counted literally: the Markdown under internals/kb/,
        // minus the two pages that are about the convention and not stamped
        // with it. Recorded here and not left as a habit because the note in
        // that file has already been wrong twice, both times by arithmetic
        // and not by counting.
        var acrossTheArticles = await MarkersAcrossTheArticlesAsync();
        var recorded = await RecordedCountsAsync();

        await Assert.That(recorded.Success).IsTrue();
        await Assert.That(acrossTheArticles).IsEqualTo(int.Parse(recorded.Groups["markers"].Value, CultureInfo.InvariantCulture));
    }

    [Test]
    public async Task TheTwoPagesExcludedFromTheCountAreTheOnlyOnesThatDiscussTheConvention()
    {
        // The exclusion list is justified by a fact about the tree, so the fact
        // is asserted, not remembered: both files must exist, and both
        // must really carry the token, or the list is hiding an article.
        var excluded = NotArticles
            .Select(name => Path.Combine(RepositoryLayout.Root.FullName, "internals", "kb", name))
            .ToList();

        foreach (var path in excluded)
        {
            await Assert.That(File.Exists(path)).IsTrue();
            await Assert.That(Floats().Count(await File.ReadAllTextAsync(path))).IsGreaterThan(0);
        }

        // And the scan must find the articles at all -- a narrowing that left
        // the corpus empty would satisfy every assertion above.
        await Assert.That(ArticleFiles().Count()).IsGreaterThan(10);
    }

    private static string IndexPath { get; } = Path.Combine(RepositoryLayout.Root.FullName, "internals", "kb", "re-verification.md");

    private static async Task<Match> RecordedCountsAsync() => RecordedCountsPattern().Match(await File.ReadAllTextAsync(IndexPath));

    /// <summary>
    /// Every <c>[FLOATS]</c> marker in the corpus, which is what the anchor
    /// sentence's first number is checked against.
    /// </summary>
    /// <remarks>
    /// <b>Internal since 2026-08-19, so the per-article column in that file's
    /// "Where the holes are" table can be required to sum to it.</b> A
    /// breakdown that agrees with nothing is how that table drifted 19 of its 28
    /// numbers while the total beside it stayed asserted and correct.
    /// </remarks>
    /// <returns>The count across every article.</returns>
    internal static async Task<int> MarkersAcrossTheArticlesAsync() =>
        (await Task.WhenAll(ArticleFiles().Select(MarkersInAsync))).Sum();

    /// <summary>One article's <c>[FLOATS]</c> markers.</summary>
    /// <remarks>
    /// <b>The corpus-wide count is the sum of this, and not a second scan.</b>
    /// Two implementations of "what is a marker" are two answers waiting to
    /// disagree, and this file already carries the note about a count that swept
    /// the wrong corpus and was wrong by five.
    /// </remarks>
    /// <param name="file">The article, absolute.</param>
    /// <returns>How many markers it carries.</returns>
    internal static async Task<int> MarkersInAsync(string file) => Floats().Count(await File.ReadAllTextAsync(file));

    /// <summary>Every knowledge-base article: the Markdown under <c>internals/kb/</c> that stamps facts.</summary>
    /// <remarks>
    /// <para>
    /// <b>Internal and not private so the marker corpus has one definition.</b>
    /// <c>RecordedCountTests.TheStaleMarkerCountInTheArticleIndexIsWhatTheArticlesHold</c>
    /// checks a second claim about the same corpus -- how many articles carry a
    /// <c>[STALE]</c> stamp, against the number
    /// <c>internals/kb/README.md</c> publishes -- and a scan of its own would be free to
    /// disagree with this one about which files are articles.
    /// </para>
    /// <para>
    /// ⚠️ <b>It shares the corpus and deliberately not the shape.</b> That check
    /// matches the marker <i>in backticks</i> and this one matches the bare token,
    /// because the two claims are kept honest on different axes: the floats count
    /// is scoped away from the pages that discuss the convention, and the stale
    /// claim cannot be, since the article that has to discuss that marker is a
    /// real article. <i>Corrected 2026-08-27 (previously "that no article carries
    /// a <c>[STALE]</c> marker", which was unconditional).</i>
    /// </para>
    /// </remarks>
    internal static IEnumerable<string> ArticleFiles() =>
        MarkdownFiles(Path.Combine(RepositoryLayout.Root.FullName, "internals", "kb"))
            .Where(file => !NotArticles.Contains(
                Path.GetRelativePath(Path.Combine(RepositoryLayout.Root.FullName, "internals", "kb"), file),
                StringComparer.OrdinalIgnoreCase));

    private static IEnumerable<string> MarkdownFiles(string root) =>
        Directory.EnumerateFiles(root, "*.md", SearchOption.AllDirectories)
            .Where(file => !Path.GetRelativePath(RepositoryLayout.Root.FullName, file)
                .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(segment => IgnoredDirectories.Contains(segment, StringComparer.OrdinalIgnoreCase)));

    /// <summary>
    /// Every numbered row of the index: its number, its <c>Automated by</c>
    /// cell, and everything it says.
    /// </summary>
    /// <remarks>
    /// <b>Internal since 2026-08-19, so "what counts as a row" has one
    /// definition.</b> The "Where the holes are" table publishes a per-article
    /// row count, and a second parser for the same table would be free to
    /// disagree with this one -- which is exactly how that table came to be
    /// wrong. <c>Content</c> is the four content cells joined, so a citation is
    /// counted wherever in the row it was written and not only in
    /// <c>Fact</c>.
    /// </remarks>
    /// <returns>The rows, in file order.</returns>
    internal static async Task<List<(string Number, string AutomatedBy, string Content)>> RowsAsync()
    {
        var rows = new List<(string, string, string)>();

        foreach (var line in await File.ReadAllLinesAsync(IndexPath))
        {
            if (!line.StartsWith('|', StringComparison.Ordinal))
            {
                continue;
            }

            // Five cells, with an empty before the first pipe and after the
            // last. A row that does not split into exactly that is not a row
            // of this table.
            var cells = line.Split('|', StringSplitOptions.None);
            if (cells.Length != 7)
            {
                continue;
            }

            var number = cells[1].Trim();
            if (RowNumber().IsMatch(number))
            {
                rows.Add((number, cells[5].Trim(), string.Join(" ", cells[2..6])));
            }
        }

        return rows;
    }

    /// <summary>
    /// Whether a name a row cites resolves: a build script on disk, or a type
    /// this repository owns, optionally with the member that carries the
    /// assertion.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Harmonised with <c>HazardIndexTests.Missing</c> on 2026-08-26, on
    /// the three axes where it had been silently narrower.</b> It searched the
    /// <b>test assembly alone</b>, bound <b>public methods only</b> with no
    /// inherited members, and used <c>GetMethod</c>, which throws
    /// <c>AmbiguousMatchException</c> on an overload set. No live row depended on
    /// any of the three and every row resolved, so this was a <b>false-red
    /// risk</b> and not a hole -- the next person to write a re-verification
    /// row against a private product member, a field or an overload would have
    /// got a red build for a row that was correct. P6's rider L harmonised the
    /// <c>previously "..."</c> clause between these two gates and left this axis
    /// untouched with no note saying why; the note is this one, and the axis is
    /// closed, not described.
    /// </para>
    /// <para>
    /// <b>One axis is deliberately NOT harmonised, and the direction is the
    /// reason.</b> <c>HazardIndexTests.Missing</c> treats a type it cannot find
    /// as <i>not ours to check</i> and passes it, because a hazard row may cite
    /// <c>Directory.Move</c> or a phrase in prose that happens to carry a dot.
    /// This gate's <c>Automated by</c> column names <b>a test that answers the
    /// row</b> or the word <i>manual</i> -- there is no third thing it may name --
    /// so a type that resolves nowhere is a row claiming coverage that does not
    /// exist, which is precisely what this class was written for. Passing it
    /// would restore the eight rows naming test types no build had ever produced.
    /// </para>
    /// </remarks>
    /// <param name="name">The name the row cites.</param>
    /// <returns>Whether it resolves.</returns>
    private static bool Exists(string name)
    {
        // A path is a build script; anything else is a type in one of this
        // repository's two assemblies, optionally with the member that carries
        // the assertion.
        if (name.Contains('/', StringComparison.Ordinal) || name.Contains('\\', StringComparison.Ordinal))
        {
            return File.Exists(Path.Combine(RepositoryLayout.Root.FullName, name));
        }

        var parts = name.Split('.', 2);

        var type = HazardIndexTests.OurAssemblies
            .SelectMany(assembly => assembly.GetTypes())
            .FirstOrDefault(candidate => string.Equals(candidate.Name, parts[0], StringComparison.Ordinal));

        return type is not null
            && (parts.Length == 1
                || type.GetMember(
                    parts[1],
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy).Length is not 0);
    }

    [GeneratedRegex(@"^\d+[a-z]?$")]
    private static partial Regex RowNumber();

    [GeneratedRegex(@"^\d+")]
    private static partial Regex Digits();

    [GeneratedRegex(@"`([^`]+)`")]
    private static partial Regex Backticked();

    [GeneratedRegex(@"^\w+Tests(\.\w+)?$")]
    private static partial Regex TestName();

    [GeneratedRegex(@"\[FLOATS\]")]
    private static partial Regex Floats();

    [GeneratedRegex(
        @"\*\*(?<markers>\d+)\*\*\s+`\[FLOATS\]`\s+markers stand across the articles against the\s+" +
        @"\*\*(?<rows>\d+)\*\*\s+numbered rows\s+below\s+\((?<lines>\d+)\s+lines")]
    private static partial Regex RecordedCountsPattern();
}
