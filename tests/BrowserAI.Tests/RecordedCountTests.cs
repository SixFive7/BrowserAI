// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.RegularExpressions;
using BrowserAI.Runtime;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// Every count a surviving document publishes about this repository, checked
/// against a live scan.
/// </summary>
/// <remarks>
/// <para>
/// <b>The pattern is <c>ReVerificationIndexTests</c>', generalised.</b> That
/// class reads one sentence in <c>internals/kb/re-verification.md</c> and asserts the
/// three numbers in it against a re-count. It caught nothing on 2026-08-18
/// because it was the only place the pattern had been applied -- and four counts
/// in prose were wrong at the same moment, one of them because a "correction"
/// had replaced a right number with a wrong one by measuring a different
/// predicate over the same table.
/// </para>
/// <para>
/// <b>Two rules, and the second is what makes the first worth having.</b>
/// </para>
/// <list type="number">
/// <item>
/// <b>The published number and its check derive from ONE implementation.</b>
/// The hazard tally reads <see cref="HazardIndex"/>, which is also what
/// <c>HazardIndexTests</c> reads; the fragment count calls
/// <c>DocumentationLinkTests.FragmentCountAsync</c>, which is the scan that
/// produces the figure in the first place; the marker corpus is
/// <c>ReVerificationIndexTests.ArticleFiles</c>. Nothing here re-implements a
/// scan, because a second implementation of "what counts as a row" is a second
/// answer waiting to happen.
/// </item>
/// <item>
/// <b>Where a count is per-category, the CATEGORY BREAKDOWN is asserted and not
/// just the total.</b> A wrong total is only visible against the sum of its
/// parts, which is precisely how the earlier error survived: the total moved,
/// the categories did not, and neither was checked against the table.
/// </item>
/// </list>
/// <para>
/// <b>The sentence is the anchor, and rewording it fails the build.</b> That is
/// deliberate and it is the same trade the re-verification index takes: a check
/// keyed on prose can be unhooked by editing the prose, so the unhooking is made
/// loud, not silent. Every regex below is asserted to have matched before
/// its numbers are read.
/// </para>
/// <para>
/// <b>What is deliberately NOT here, and why</b> -- a count nobody can re-derive
/// inside the suite must not be given a test that pretends otherwise:
/// </para>
/// <list type="bullet">
/// <item>
/// <c>internals/status/count.md</c>'s <i>"N test cases"</i>, which
/// <c>README.md</c> carried until 2026-12-28, counts <b>executed
/// test cases</b>, which includes every <c>[Arguments]</c> and
/// <c>[MethodDataSource]</c> expansion. Reflecting over <c>[Test]</c>-attributed
/// <i>methods</i> is a different predicate and would be the exact mistake this
/// file exists to prevent. Re-measure it from a run.
/// </item>
/// <item>
/// <c>AGENTS.md</c>'s <i>"kept by 222 files out of 224"</i> is a measurement of a
/// past moment -- the day before the rule became a test -- and is now false by
/// construction, because <c>HouseRuleTests</c> holds it at 100%.
/// </item>
/// <item>
/// <c>internals/TESTING.md</c>'s <i>"tools/list → 24 tools"</i> is a reproduction of the
/// founding bug against upstream's default surface, not a claim about this
/// build's surface.
/// </item>
/// <item>
/// <c>internals/RELEASING.md</c>'s publish-directory table and <c>internals/DECISIONS.md</c>'s
/// installer size need a <c>vpk pack</c> artifact, and <c>Releases/</c> is
/// gitignored -- a test would be red on every clean clone and on CI.
/// </item>
/// </list>
/// </remarks>
internal sealed partial class RecordedCountTests
{
    /// <summary>
    /// The tally the hazard index publishes about itself is what the index
    /// holds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Corrected 2026-08-19 (previously
    /// <c>TheHazardTallyInTodoIsWhatTheIndexHolds</c>, reading the same sentence
    /// out of <c>TODO.md</c>).</b> It was written there because the number was a
    /// <i>backlog</i> -- 55 rows that were <c>open</c> and carried <c>--</c>,
    /// nobody having adjudicated them either way -- and a backlog is work not yet
    /// done, which is what that file is for. The backlog was cleared on
    /// 2026-08-19 and the item deleted, and the sentence had to go somewhere or
    /// the check went with it.
    /// </para>
    /// <para>
    /// <b>At zero it is a stronger mechanism than it was as a backlog</b>, which
    /// is why it moved instead of being deleted. Counting down, it said
    /// <i>somebody should decide these</i>. At zero it says <b>a row that
    /// arrives <c>open</c> with <c>--</c> fails the build</b>, so a hazard has to
    /// be adjudicated when it is written down instead of accumulating for a
    /// later pass.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheHazardTallyIsWhatTheIndexHolds()
    {
        var index = await File.ReadAllTextAsync(HazardIndex.Path);

        // Whitespace is normalised because the sentence wraps, and a reflow must
        // not be able to unhook the check that a reword deliberately does.
        var recorded = HazardTally().Match(Whitespace().Replace(index, " "));

        await Assert.That(recorded.Success).IsTrue();

        var rows = await HazardIndex.RowsAsync();
        var unadjudicated = rows.Where(row => row.IsOpenAndUnadjudicated).ToList();
        var disagreements = new List<string>();

        Check(
            disagreements,
            "rows that are open AND carry -- for evidence",
            recorded,
            "unadjudicated",
            unadjudicated.Count);

        Check(
            disagreements,
            "rows that are open while carrying evidence",
            recorded,
            "withEvidence",
            rows.Count(row => row.State is HazardIndex.Open) - unadjudicated.Count);

        Check(disagreements, "rows that are open", recorded, "open", rows.Count(row => row.State is HazardIndex.Open));
        Check(disagreements, "rows that are closed", recorded, "closed", rows.Count(row => row.State is HazardIndex.Closed));

        // ⚠️ THE CATEGORY BREAKDOWN, not just the total. The total is the only
        // number an eye checks, and it is the one a wrong total hides behind: the
        // categories still summed to something plausible while the total had
        // drifted. Read from the index's OWN `Area` cells, so the sentence must
        // spell them the way the table does and a renamed area is a red build
        // and not a category that silently stops being counted.
        var byArea = unadjudicated
            .GroupBy(row => row.Area, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);

        var published = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var entry in CategoryTally().Matches(recorded.Groups["categories"].Value).Cast<Match>())
        {
            published[entry.Groups["area"].Value.Trim()] = int.Parse(entry.Groups["count"].Value, CultureInfo.InvariantCulture);
        }

        foreach (var (area, count) in byArea.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            if (!published.TryGetValue(area, out var stated))
            {
                disagreements.Add($"internals/HAZARDS.md's breakdown does not mention '{area}', which the index holds {count} of");
            }
            else if (stated != count)
            {
                disagreements.Add($"internals/HAZARDS.md says '{area} {stated}'; the index holds {count}");
            }
        }

        foreach (var (area, stated) in published.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            if (!byArea.ContainsKey(area))
            {
                disagreements.Add($"internals/HAZARDS.md says '{area} {stated}', and the index has no unadjudicated row in an area of that name");
            }
        }

        // The sum, asserted separately from the parts. A breakdown that agrees
        // cell for cell with a total nobody added up is the shape that produced
        // the original defect.
        if (published.Values.Sum() != unadjudicated.Count)
        {
            disagreements.Add(
                $"internals/HAZARDS.md's categories sum to {published.Values.Sum()} and its total says {unadjudicated.Count}; the index holds {unadjudicated.Count}");
        }

        await Assert.That(string.Join(Environment.NewLine, disagreements)).IsEmpty();

        // Not vacuous: a parser that stopped matching rows would make every
        // count zero and every comparison trivially satisfiable once the
        // sentence was edited to say zero.
        //
        // ⚠️ Corrected 2026-08-19 (previously `published.Count > 4` and
        // `unadjudicated.Count > 20`). Both were floors placed under the very
        // thing they were watching be counted DOWN: adjudicating the
        // unadjudicated backlog empties one category at a time and drives that
        // count towards zero, so the original pair would have gone red on the
        // third category -- a test failing because the work it watches got done,
        // which is worse than no guard because the fix looks like weakening it.
        // What they were really protecting against is a parser that has stopped
        // finding rows, and that is what is asserted now: the corpus is still a
        // corpus, every row still lands in exactly one of the two states, and
        // both states are populated. None of the three can be satisfied by an
        // empty read, and none of them moves when a row is adjudicated.
        await Assert.That(rows.Count).IsGreaterThan(130);
        await Assert.That(rows.Count(row => row.State is HazardIndex.Open) + rows.Count(row => row.State is HazardIndex.Closed)).IsEqualTo(rows.Count);
        await Assert.That(rows.Count(row => row.State is HazardIndex.Closed)).IsGreaterThan(50);
    }

    [Test]
    public async Task TheFragmentCountInClaudeMdIsWhatTheScanFinds()
    {
        var claude = await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "AGENTS.md"));
        var recorded = FragmentCount().Match(Whitespace().Replace(claude, " "));

        await Assert.That(recorded.Success).IsTrue();

        // The same scan that produces the number, called, not copied. The
        // figure in AGENTS.md is a stamp on THIS count and on nothing else.
        var live = await DocumentationLinkTests.FragmentCountAsync();
        var stated = int.Parse(recorded.Groups["fragments"].Value, CultureInfo.InvariantCulture);

        await Assert.That(stated)
            .IsEqualTo(live)
            .Because($"AGENTS.md publishes {stated} `#fragment` links and the scan finds {live}. Re-measure and stamp it -- never adjust it by counting the links in a diff.");
    }

    /// <summary>
    /// <b>The <c>PLAYWRIGHT_MCP_*</c> count in <c>ChildEnvironment</c>'s doc
    /// comment is the one re-verification row 17 carries.</b>
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Two records, two numbers, for two days.</b> The comment said
    /// <b>43</b> variables with <b>two</b> outside the config mapping, stamped
    /// at <c>playwright-core</c> 1.63.0-alpha-2026-08-31; row 17 said <b>45</b>
    /// with <b>three</b>, re-measured 2026-09-15 at the version that actually
    /// ships. Neither was wrong when it was written and the comment was simply
    /// not carried forward -- which is the failure mode this whole class exists
    /// for, arriving in a place nothing was watching.
    /// </para>
    /// <para>
    /// ⚠️ <b>Row 17 is the anchor and the comment is what is held to it</b>,
    /// deliberately in that direction. The row names the bundle it was measured
    /// against and the positive control it used; the comment is prose beside the
    /// allowlist. So this arm cannot tell you the number is <i>right</i> -- only
    /// <c>UpstreamReviewTests</c> and a re-measurement against the resolved
    /// bundle can do that -- and it does close the one gap a review cannot: two
    /// places publishing different figures for the same predicate, neither of
    /// them noticing.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheUpstreamVariableCountInTheDocCommentIsWhatRowSeventeenSays()
    {
        var comment = await File.ReadAllTextAsync(
            Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI", "Protocol", "ChildEnvironment.cs"));

        var rows = await File.ReadAllTextAsync(
            Path.Combine(RepositoryLayout.Root.FullName, "internals", "kb", "re-verification.md"));

        // The `///` markers go first: the sentence is a doc comment split over
        // two lines, so collapsing whitespace alone leaves a `///` in the middle
        // of it and the reader below matches nothing while looking correct.
        var prose = Whitespace().Replace(DocCommentMarker().Replace(comment, string.Empty), " ");

        var stated = VariableCountInComment().Match(prose);
        var recorded = VariableCountInRow().Match(Whitespace().Replace(rows, " "));

        await Assert.That(stated.Success)
            .IsTrue()
            .Because("ChildEnvironment's opening paragraph no longer says how many PLAYWRIGHT_MCP_* variables upstream reads, so nothing can be held to row 17");

        await Assert.That(recorded.Success)
            .IsTrue()
            .Because("re-verification row 17 no longer states the count in the shape this reads, so the anchor is gone");

        await Assert.That(stated.Groups["total"].Value)
            .IsEqualTo(recorded.Groups["total"].Value)
            .Because("the doc comment beside the allowlist and re-verification row 17 publish the same predicate and must publish the same number");

        await Assert.That(stated.Groups["outside"].Value)
            .IsEqualTo(recorded.Groups["outside"].Value)
            .Because("how many of them sit OUTSIDE upstream's own config mapping is the half that decides whether the allowlist can see them at all");
    }

    /// <summary>
    /// The count <c>internals/kb/README.md</c> publishes about how many articles carry a
    /// <c>[STALE]</c> stamp is what the articles hold.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Corrected 2026-08-27 (previously
    /// <c>NoKnowledgeBaseArticleCarriesAStaleMarker</c>, which matched the bare
    /// token anywhere under <c>internals/kb/</c> and asserted that nothing carried it).</b>
    /// It had two defects and the name carried the second one.
    /// </para>
    /// <list type="number">
    /// <item>
    /// <b>It could not tell a stamp from a mention.</b> An article that merely
    /// <i>discussed</i> the marker turned the suite red, so the entry in
    /// <c>internals/kb/packaging/velopack.md</c> recording an owed re-check had to avoid
    /// spelling the token at all, and a writer who spelled it in prose reddened a
    /// run for a tree that was correct.
    /// </item>
    /// <item>
    /// <b>It was unconditional</b>, so the kb rule's own escape hatch -- re-run the
    /// measurement, or mark the entry -- would itself fail the build. Its failure
    /// message said the sentence in <c>internals/kb/README.md</c> is what has to change, and
    /// changing that sentence could not have satisfied the assertion: <b>the
    /// message described a resolution the mechanism did not permit.</b>
    /// </item>
    /// </list>
    /// <para>
    /// <b>The fix is the one the re-verification index already took for the floats
    /// marker, applied on the axis this claim actually needs.</b> That gate met the
    /// same trap and answered it by <i>scope</i> -- the two pages under <c>internals/kb/</c>
    /// whose job is to discuss the convention are excluded, and every other file
    /// there stamps facts. <b>Scope cannot answer it here</b>, because the article
    /// that has to discuss this marker is a real article carrying real
    /// measurements, and excluding it would exclude the facts too. So the
    /// narrowing is by <i>shape</i>: the corpus is unchanged and the match is the
    /// stamp and not the token.
    /// </para>
    /// <para>
    /// <b>The stamp is the marker in backticks, and that is measured, not
    /// asserted.</b> It is how <c>internals/kb/README.md</c>'s conventions table spells
    /// every one of the five markers, and on 2026-08-27 all 487 marker
    /// occurrences under <c>internals/kb/</c> -- 240 <c>[FLOATS]</c>, 106 <c>[STABLE]</c>,
    /// 108 <c>[MACHINE]</c>, 33 <c>[UNVERIFIED]</c> -- were written that way,
    /// without exception. The bracketed token written any other way is prose
    /// <i>about</i> the convention and stamps nothing.
    /// </para>
    /// <para>
    /// <b>The published claim is the anchor and the two move together.</b> A real
    /// stamp is now resolvable exactly as the old message claimed: stamp the entry
    /// and move the sentence, and the pair passes. Neither half passes alone -- a
    /// stamp with the sentence unmoved fails, and a sentence claiming a stamp no
    /// article carries fails too.
    /// </para>
    /// <para>
    /// <b>What this still cannot see</b>, said here and not implied: a stamp
    /// and a quotation of one are the same characters, so an article that wants to
    /// quote the <i>backticked</i> form in prose is still red and still has to say
    /// it in words. That is the older workaround, narrowed to one shape instead of
    /// standing over every mention of the marker.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheStaleMarkerCountInTheArticleIndexIsWhatTheArticlesHold()
    {
        // internals/kb/README.md's own claim, in the conventions table: "That no article
        // carries one today is the healthy state, not evidence the marker is
        // dead." Read as the anchor, not assumed, so the number it
        // publishes is what the articles are held against -- and so a stamp is
        // resolvable by moving it.
        var definition = Path.Combine(RepositoryLayout.Root.FullName, "internals", "kb", "README.md");
        var recorded = StaleClaim().Match(Whitespace().Replace(await File.ReadAllTextAsync(definition), " "));

        await Assert.That(recorded.Success)
            .IsTrue()
            .Because(
                "internals/kb/README.md's [STALE] row is this check's anchor and no longer carries the clause it is read by. "
                + "The forms it takes are 'That no article carries one today' and 'That N articles carry one today'. "
                + "Rewording it is what would unhook the check, so the reword fails the build instead of silencing it.");

        var published = recorded.Groups["carriers"].Value is "no"
            ? 0
            : int.Parse(recorded.Groups["carriers"].Value, CultureInfo.InvariantCulture);

        var articles = await TestFiles.ReadAllTextAsync(ReVerificationIndexTests.ArticleFiles());

        var carriers = StampedArticles(ReVerificationIndexTests.ArticleFiles()
            .Select(file => (Path.GetRelativePath(RepositoryLayout.Root.FullName, file), articles[file])));

        await Assert.That(carriers.Count)
            .IsEqualTo(published)
            .Because(
                $"internals/kb/README.md says {published} articles under internals/kb/ carry a backticked [STALE] stamp; "
                + $"{carriers.Count} do{(carriers.Count is 0 ? string.Empty : ": " + string.Join(", ", carriers))}. "
                + "The marker is sanctioned and the article is not the defect -- stamp the entry AND move that "
                + "sentence to the number, and the pair passes. Neither half passes alone: a stamp with the "
                + "sentence unmoved fails here, and so does a sentence claiming a stamp no article carries.");

        // ⚠️ BOTH DIRECTIONS over the shape, off synthetic articles and not by
        // doctoring the tree -- which is what the corpus check below could not
        // tell apart, and what the whole correction is about. Driven through the
        // same predicate the live count above is, so a narrowing that went too far
        // or not far enough is red here and not silently true of the tree.
        await Assert.That(StampedArticles([("stamped.md", "Not re-run. `[STALE]` -- owed since 2026-08-27.")]).Count).IsEqualTo(1);
        await Assert.That(StampedArticles([("prose.md", "The guard used to match [STALE] anywhere, so discussing it turned the suite red.")]).Count).IsEqualTo(0);

        // ⚠️ THE POSITIVE CONTROL, because a search that returns zero is
        // indistinguishable from a search that cannot match. AGENTS.md states the
        // rule in as many words: prove the search can find something before
        // believing that it found nothing. internals/kb/README.md is outside the article
        // corpus and spells the marker the way an article stamps it, twice, so it
        // must match -- and it is the file the anchor was just read out of.
        await Assert.That(StaleStamp().Count(await File.ReadAllTextAsync(definition))).IsGreaterThan(0);
        await Assert.That(ReVerificationIndexTests.ArticleFiles().Count()).IsGreaterThan(10);
    }

    /// <summary>
    /// The per-article breakdown in the re-verification index's "Where the holes
    /// are" table is what the articles and the rows hold.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-08-19, and it was already wrong.</b> The table was stamped
    /// <i>Counted 2026-08-17</i> and published 28 numbers; <b>19 of them had
    /// drifted</b> -- 9 of the 14 marker counts and 10 of the 14 row counts --
    /// while the three totals in the anchor sentence a few lines above it stayed
    /// asserted and correct the whole time. It drifted in <b>both</b> directions
    /// (<c>tools-and-artifacts.md</c> said 30 against 39,
    /// <c>windows/processes.md</c> said 17 against 7), which is why "it will
    /// only ever undercount" was not available as a defence.
    /// </para>
    /// <para>
    /// <b>Three assertions, and the second and third are what make the first
    /// worth having.</b> Cell by cell, both columns. Then the marker column must
    /// <b>sum to</b> the corpus-wide total the anchor sentence publishes -- the
    /// check the earlier defect walked straight past, because a breakdown
    /// answerable to nothing can be individually plausible and collectively
    /// impossible. Then the table must name <b>every</b> article in the corpus,
    /// because a map of the holes that silently omits a file is not a map: one
    /// article was in fact missing from it.
    /// </para>
    /// <para>
    /// <b>Both predicates come from <c>ReVerificationIndexTests</c> and are not
    /// re-implemented here</b>, per this class's first rule.
    /// <c>MarkersIn</c> is the same token count, over the same corpus, that
    /// produces the total; <c>Rows</c> is the same row parser the
    /// <c>Automated by</c> gate reads. A row is counted for an article when any
    /// of its cells links to it, so a row citing two articles counts once for
    /// each and the column deliberately does not sum to the row count.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheHolesTableIsWhatTheArticlesAndTheRowsHold()
    {
        var index = Path.Combine(RepositoryLayout.Root.FullName, "internals", "kb", "re-verification.md");
        var articles = Path.Combine(RepositoryLayout.Root.FullName, "internals", "kb");
        var published = new List<(string Article, int Markers, int Rows)>();

        foreach (var line in await File.ReadAllLinesAsync(index))
        {
            // Six cells, against the numbered table's seven: an empty before the
            // first pipe and after the last, with Article, Markers, Rows and the
            // prose between them. The article cell is a link, which is what
            // separates this table from any other four-column one.
            var cells = line.Split('|', StringSplitOptions.None);

            if (cells.Length is not 6 || HolesRow().Match(cells[1].Trim()) is not { Success: true } article)
            {
                continue;
            }

            published.Add((
                article.Groups["article"].Value,
                int.Parse(cells[2].Trim(), CultureInfo.InvariantCulture),
                int.Parse(cells[3].Trim(), CultureInfo.InvariantCulture)));
        }

        var rows = await ReVerificationIndexTests.RowsAsync();
        var disagreements = new List<string>();

        foreach (var (article, markers, cited) in published)
        {
            var file = Path.Combine(articles, article.Replace('/', Path.DirectorySeparatorChar));

            if (!File.Exists(file))
            {
                disagreements.Add($"the holes table names '{article}', which is not a file under internals/kb/");
                continue;
            }

            var live = await ReVerificationIndexTests.MarkersInAsync(file);

            if (markers != live)
            {
                disagreements.Add($"the holes table says {markers} [FLOATS] markers in '{article}'; the article carries {live}");
            }

            var citing = rows.Count(row => Cites(row.Content, article));

            if (cited != citing)
            {
                disagreements.Add($"the holes table says {cited} numbered rows cite '{article}'; {citing} of them link to it");
            }
        }

        // The corpus, against the map. Reading the article set off the same
        // helper the counts come from, so an article added under internals/kb/ is a red
        // build and not a row nobody wrote.
        var corpus = ReVerificationIndexTests.ArticleFiles()
            .Select(file => Path.GetRelativePath(articles, file).Replace(Path.DirectorySeparatorChar, '/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        disagreements.AddRange(corpus
            .Where(article => !published.Any(entry => string.Equals(entry.Article, article, StringComparison.OrdinalIgnoreCase)))
            .Order(StringComparer.Ordinal)
            .Select(article => $"'{article}' is an article and the holes table does not list it"));

        disagreements.AddRange(published
            .Where(entry => !corpus.Contains(entry.Article))
            .Select(entry => $"the holes table lists '{entry.Article}', which is not in the article corpus"));

        // The sum, asserted separately from the parts, against the number the
        // anchor sentence already answers for. A breakdown nobody adds up is the
        // shape that produced this defect.
        if (published.Sum(entry => entry.Markers) != await ReVerificationIndexTests.MarkersAcrossTheArticlesAsync())
        {
            disagreements.Add(
                $"the holes table's marker column sums to {published.Sum(entry => entry.Markers)} and the corpus holds "
                + $"{(await ReVerificationIndexTests.MarkersAcrossTheArticlesAsync()).ToString(CultureInfo.InvariantCulture)}");
        }

        await Assert.That(string.Join(Environment.NewLine, disagreements)).IsEmpty();

        // Not vacuous. A parser that stopped matching the table would publish
        // nothing, agree with everything, and sum to a zero that the corpus check
        // above would then have to catch on its own.
        await Assert.That(published.Count).IsGreaterThan(10);
        await Assert.That(published.Count(entry => entry.Rows > 0)).IsGreaterThan(10);
    }

    [Test]
    public async Task TheToolSurfaceNumbersInDecisionsAreWhatTheSnapshotHolds()
    {
        var decisions = await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "internals", "DECISIONS.md"));
        var normalised = Whitespace().Replace(decisions, " ");

        var whole = SnapshotToolCount().Match(normalised);
        var advertised = AdvertisedToolCount().Match(normalised);

        await Assert.That(whole.Success).IsTrue();
        await Assert.That(advertised.Success).IsTrue();

        // Every figure below comes from the golden snapshot, which the build
        // regenerates from the resolved payload and diffs on every run -- so an
        // upstream change reaches these sentences as a snapshot diff first and a
        // red count second, which is the right order.
        var granted = await UpstreamSurface.ForAsync(BrowserConfiguration.GrantedCapabilities);
        var everything = await UpstreamSurface.SnapshotToolCountAsync();
        var withheld = granted.Count(RepositoryVerdicts.Committed.IsWithheldFromTheSurface);

        await Assert.That(int.Parse(whole.Groups["tools"].Value, CultureInfo.InvariantCulture))
            .IsEqualTo(everything)
            .Because("internals/DECISIONS.md states how many tools the tools-list.json snapshot carries.");

        // ⚠️ Corrected 2026-08-20 (previously StorageToolCount, over "those 17
        // tools do not exist in that process" -- how many tools vanished from a
        // child launched without the storage capability). There is no such
        // child: session modes are gone and every session is granted every
        // capability, so that difference is structurally zero and the assertion
        // would have been vacuous, not wrong. What replaced it is the
        // figure the same paragraph now publishes and the one a caller acts on:
        // how many tools BrowserAI's own tools/list carries.
        await Assert.That(int.Parse(advertised.Groups["tools"].Value, CultureInfo.InvariantCulture))
            .IsEqualTo(granted.Count - withheld)
            .Because("internals/DECISIONS.md states how many tools BrowserAI advertises, which is what a fully-capable child exposes minus what BrowserAI withholds.");

        // Not vacuous, and the relationship is asserted and not the numbers:
        // a snapshot that had lost its capability map would make the granted
        // surface the default 26, and a policy that stopped withholding anything
        // would make the two counts equal.
        //
        // ⚠️ `withheld` is 1 again since 2026-09-21 (previously 2, and 1 before
        // 2026-09-15 when browser_webmcp_call joined browser_annotate). NOBODY
        // DECIDED THAT, which is why it is stamped and not just changed:
        // @playwright/mcp 0.0.82 marked browser_webmcp_call `skillOnly`, so it
        // left the exposed surface and its row was deleted as a judgement about
        // nothing. The reasoning behind the deny is preserved in
        // tool-verdicts.json and upstream-review.json, because the tool can come
        // back. The number is spelled here because the sentence in internals/DECISIONS.md
        // publishes the DIFFERENCE and a difference is satisfied by both halves
        // moving together.
        //
        // ⚠️ `withheld` is 2 since 2026-10-03 (previously 1), and this time the
        // maintainer decided it: `browser_resume` is denied beside
        // `browser_annotate`, because it is Playwright's debugger control and its
        // name is two letters from BrowserAI's own `browserai_resume`.
        //
        // ⚠️ `withheld` is 8 since 2026-10-04 (previously 2), and the
        // maintainer decided both moves: Q365.2 a, of 2026-10-03, denied the five
        // test-writing helpers, and Q365.1 a, of 2026-10-04, denied
        // `browser_set_storage_state`, which clears the profile's cookies and site
        // storage before it loads a saved file.
        //
        // ⚠️ `withheld` is 9 since 2026-10-08 (previously 8), and the maintainer
        // decided it: F1 a denies `browser_close`, which BrowserAI's own
        // `browserai_close` replaces.
        await Assert.That(everything).IsGreaterThanOrEqualTo(granted.Count);
        await Assert.That(granted.Count).IsGreaterThan((await UpstreamSurface.DefaultSurfaceAsync()).Count);
        await Assert.That(withheld).IsEqualTo(9);
    }

    /// <summary>
    /// Whether one numbered row of the index links to one article.
    /// </summary>
    /// <remarks>
    /// The links are relative to <c>internals/kb/</c>, so the article's own relative path
    /// is what appears inside the brackets, optionally followed by a
    /// <c>#anchor</c>. Matched as <c>(path)</c> or <c>(path#...)</c> and not by
    /// containment, because <c>mcp/sdk.md</c> is a substring of nothing here
    /// today and would be the day somebody adds <c>mcp/sdk.md.old</c>.
    /// </remarks>
    /// <param name="row">Everything the row says.</param>
    /// <param name="article">The article's path relative to <c>internals/kb/</c>.</param>
    /// <returns>Whether the row cites it.</returns>


    private static bool Cites(string row, string article) =>
        row.Contains($"({article})", StringComparison.Ordinal)
        || row.Contains($"({article}#", StringComparison.Ordinal);

    /// <summary>
    /// Which of a set of articles carry a <c>[STALE]</c> stamp.
    /// </summary>
    /// <remarks>
    /// <b>The whole per-article judgement, so the controls can drive both
    /// directions through it</b> -- the shape of
    /// <c>ReVerificationIndexTests.Offenders</c>, and for the same reason: a
    /// control that re-implements the predicate it is controlling proves only that
    /// two copies agree. The corpus is not this method's business and is passed
    /// in, because the one definition of what an article is lives beside the
    /// floats count.
    /// </remarks>
    /// <param name="articles">Each article's name, and everything it says.</param>
    /// <returns>The names that carry a stamp, in ordinal order.</returns>
    private static List<string> StampedArticles(IEnumerable<(string Article, string Text)> articles) =>
    [
        .. articles
            .Where(article => StaleStamp().IsMatch(article.Text))
            .Select(article => article.Article)
            .Order(StringComparer.Ordinal),
    ];

    /// <summary>Compares one named group against a live count.</summary>
    /// <param name="disagreements">Where a mismatch is recorded.</param>
    /// <param name="predicate">The predicate, quoted before the number as AGENTS.md requires.</param>
    /// <param name="recorded">The matched sentence.</param>
    /// <param name="group">The capture group holding the published figure.</param>
    /// <param name="live">What the scan found.</param>
    private static void Check(List<string> disagreements, string predicate, Match recorded, string group, int live)
    {
        var stated = int.Parse(recorded.Groups[group].Value, CultureInfo.InvariantCulture);

        if (stated != live)
        {
            disagreements.Add($"internals/HAZARDS.md says {stated} {predicate}; the index holds {live}");
        }
    }

    /// <summary>
    /// The tally sentence the hazard index publishes about itself, which is the
    /// anchor for four totals and a per-category breakdown.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Corrected 2026-08-19 (previously <c>rows of the</c> followed by a
    /// Markdown link to the hazard index, matched against <c>TODO.md</c>).</b>
    /// The sentence moved into the file it describes when the backlog it
    /// counted reached zero, so that link became a self-link and the wording
    /// went with it. Nothing else about the shape changed: four named totals and
    /// a category clause with no full stop in it. The superseded text is
    /// paraphrased and not quoted here for one reason --
    /// <c>DocumentationLinkTests</c> reads every relative link in every
    /// <c>.cs</c> file, and a quoted one resolves against this directory and
    /// not against the repository root, so quoting it verbatim fails that gate.
    /// </remarks>
    [GeneratedRegex(
        @"\*\*(?<unadjudicated>\d+) rows of this index are `open` and carry `-` for evidence\.\*\*" +
        @".*?By category, using the index's own `Area` cells verbatim: (?<categories>[^.]+)\." +
        @" (?<withEvidence>\d+) more are `open` while carrying evidence, so (?<open>\d+) are `open` in total, against (?<closed>\d+) `closed`\.")]
    private static partial Regex HazardTally();

    /// <summary>One <c>Area name N</c> pair inside the breakdown.</summary>
    /// <remarks>
    /// The area half is greedy up to the count, so a name carrying spaces or
    /// brackets -- every one of them does -- is captured whole.
    /// </remarks>
    [GeneratedRegex(@"(?<area>[^,]+?)\s+(?<count>\d+)(?:,|$)")]
    private static partial Regex CategoryTally();

    /// <summary>The fragment count published in <c>AGENTS.md</c>'s mechanism table.</summary>
    [GeneratedRegex(@"`DocumentationLinkTests` -- (?<fragments>\d+) fragments as of \d{4}-\d{2}-\d{2}")]
    private static partial Regex FragmentCount();

    /// <summary>
    /// What <c>ChildEnvironment</c>'s opening paragraph says upstream reads.
    /// </summary>
    /// <remarks>
    /// Read off the sentence and not off a constant, because there is no
    /// constant: the figure is prose, which is exactly why it went stale.
    /// </remarks>
    /// <returns>The reader.</returns>
    [GeneratedRegex(
        @"Upstream reads <b>(?<total>\d+)</b> <c>PLAYWRIGHT_MCP_\*</c> variables, (?<outside>\w+) of them outside",
        RegexOptions.CultureInvariant)]
    private static partial Regex VariableCountInComment();

    /// <summary>The <c>///</c> a doc comment opens each of its lines with.</summary>
    /// <returns>The reader.</returns>
    [GeneratedRegex(@"(?m)^\s*///\s?", RegexOptions.CultureInvariant)]
    private static partial Regex DocCommentMarker();

    /// <summary>What re-verification row 17 says the same count is.</summary>
    /// <returns>The reader.</returns>
    [GeneratedRegex(
        @"\| 17 \| `PLAYWRIGHT_MCP_\*` count is \*\*(?<total>\d+)\*\*, \*\*(?<outside>\w+)\*\* of them outside",
        RegexOptions.CultureInvariant)]
    private static partial Regex VariableCountInRow();

    /// <summary>The snapshot's tool count, as <c>internals/DECISIONS.md</c> states it.</summary>
    [GeneratedRegex(@"`tools-list\.json` carrying all (?<tools>\d+) tools")]
    private static partial Regex SnapshotToolCount();

    /// <summary>
    /// The advertised tool count, as <c>internals/DECISIONS.md</c> states it.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Corrected 2026-08-20 (previously <c>StorageToolCount</c>, matching
    /// "those N tools do not exist in that process").</b> That sentence was
    /// about a child launched without the <c>storage</c> capability, and there
    /// is no longer one.
    /// </remarks>
    [GeneratedRegex(@"BrowserAI's `tools/list` now carries (?<tools>\d+) tools")]
    private static partial Regex AdvertisedToolCount();

    /// <summary>
    /// The <c>Article</c> cell of a "Where the holes are" row: a backticked path
    /// inside a Markdown link to the same path.
    /// </summary>
    [GeneratedRegex(@"^\[`(?<article>[^`]+)`\]\(\k<article>\)$")]
    private static partial Regex HolesRow();

    /// <summary>
    /// The <c>[STALE]</c> marker as the kb convention stamps an entry with it:
    /// in backticks, the way <c>internals/kb/README.md</c>'s conventions table spells every
    /// marker and the way all 487 marker occurrences under <c>internals/kb/</c> were
    /// written when this was narrowed on 2026-08-27.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Deliberately narrower than
    /// <c>ReVerificationIndexTests.Floats</c></b>, which is still the bare token.
    /// That counter is kept honest by its scope -- it excludes the two pages whose
    /// job is to discuss the convention -- and every remaining file under
    /// <c>internals/kb/</c> only ever stamps with it. This one cannot take that answer: the
    /// article that has to discuss <i>this</i> marker is an article full of real
    /// measurements, so the narrowing had to be on shape instead.
    /// </remarks>
    [GeneratedRegex("`\\[STALE\\]`")]
    private static partial Regex StaleStamp();

    /// <summary>
    /// The count <c>internals/kb/README.md</c>'s conventions table publishes about how many
    /// articles carry the marker, which is the anchor a real stamp moves.
    /// </summary>
    /// <remarks>
    /// The clause is matched and not the whole sentence, because the rest of
    /// it -- <i>"is the healthy state, not evidence the marker is dead"</i> -- is
    /// true of zero and false of anything else, and a writer stamping an entry has
    /// to be free to finish the sentence honestly. <c>no</c> is spelled out
    /// because that is how the tree reads today; the numeric branch is what a
    /// stamp moves it to.
    /// </remarks>
    [GeneratedRegex(@"That (?:\*\*)?(?<carriers>no|\d+)(?:\*\*)? articles? carr(?:ies|y) one today")]
    private static partial Regex StaleClaim();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    /// <summary>
    /// Nothing in the tree carries an <c>[ASSUM</c><c>ED]</c> marker, and the
    /// count <c>TODO.md</c> publishes is what the scan finds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The maintainer's instruction, 2026-09-23, verbatim:</b> <i>"tag
    /// everything ASSUMED now and then start measuring and researching to get the
    /// number to 0. I want the rule to be that this number needs to remain zero.
    /// Add a test to check if it is zero."</i>
    /// </para>
    /// <para>
    /// ⚠️ <b>SO THIS ARM IS RED ON PURPOSE UNTIL EVERY ONE OF THEM IS SETTLED, and
    /// it was planted red by the twenty-seven themselves.</b> That is the one thing
    /// about it a reader has to know first: a red here is not a regression and not
    /// a broken test. It is the backlog, made unignorable, which is what the
    /// instruction asked for. The number falls only when a claim is measured, cited
    /// to a source, or deleted -- never when somebody rewrites the sentence so the
    /// marker looks unnecessary.
    /// </para>
    /// <para>
    /// <b>The corpus is the whole repository, minus the three files whose job is to
    /// DISCUSS the marker.</b> <c>TODO.md</c> publishes the count and names every
    /// claim; <c>AGENTS.md</c> states the rule; this file implements it. A scan
    /// that read those would count the prohibition as a violation, which is the
    /// shape the <c>[FLOATS]</c> counter is scoped away from for the same reason.
    /// <b>Both directions are asserted</b>, so a fourth file cannot quietly join
    /// the exempt set.
    /// </para>
    /// <para>
    /// <b>What a marker means is in the marker.</b> Each one names what is assumed,
    /// why it is load-bearing, and what would settle it -- so the work is
    /// enumerable from the tree and not only from a list. The shape is
    /// <c>internals/kb/</c>'s <c>[STALE]</c>: a stamp beside the claim, never a separate
    /// file, because a claim and its status kept in two places is how one of them
    /// goes stale.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task NoClaimInTheTreeIsStillMarkedAssumed()
    {
        var carried = await AssumedMarkersAsync();
        var live = carried.Sum(entry => entry.Count);

        // ⚠️ THE PUBLISHED NUMBER FIRST, so a stale figure in TODO.md is caught
        // even on the day the last marker goes. It is re-derived from this scan and
        // never counted out of a diff.
        var recorded = AssumedCount().Match(
            await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "TODO.md")));

        await Assert.That(recorded.Success)
            .IsTrue()
            .Because("TODO.md's justification-sweep item is the anchor: it publishes the count, and rewording it past this pattern unhooks the check");

        await Assert.That(int.Parse(recorded.Groups["count"].Value, CultureInfo.InvariantCulture))
            .IsEqualTo(live)
            .Because($"TODO.md publishes {recorded.Groups["count"].Value} and the scan finds {live.ToString(CultureInfo.InvariantCulture)}. Re-derive it from the scan; never decrement it");

        // Both directions on the exempt set, which is the only part of the corpus
        // rule that can rot.
        var silent = new List<string>();

        foreach (var file in DiscussesTheMarker)
        {
            if (!await MentionsTheMarkerAsync(file))
            {
                silent.Add(file);
            }
        }

        await Assert.That(string.Join(", ", silent.Order(StringComparer.Ordinal)))
            .IsEmpty()
            .Because("a file exempted from this scan that does not mention the marker at all is an exemption nobody needs");

        // And the rule.
        await Assert.That(string.Join(
            Environment.NewLine,
            carried.Select(entry => $"{entry.File}: {entry.Count.ToString(CultureInfo.InvariantCulture)} assumed justification(s) still unsettled")))
            .IsEmpty()
            .Because("the maintainer's rule is that this number stays at zero: measure the claim, cite it to a source, or delete it -- see TODO.md");
    }

    /// <summary>Every file carrying a marker, and how many.</summary>
    /// <returns>One entry per file that carries at least one, in path order.</returns>
    private static async Task<List<(string File, int Count)>> AssumedMarkersAsync()
    {
        var names = RepositoryLayout.AllFiles
            .Select(file => Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName).Replace('\\', '/'))
            .Where(name => !name.StartsWith("internals/evidence/", StringComparison.Ordinal)
                && !name.StartsWith("third-party/", StringComparison.Ordinal)
                && !name.Contains("/TestResults/", StringComparison.Ordinal)
                && !NotText.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase)
                && !DiscussesTheMarker.Contains(name, StringComparer.Ordinal))
            .ToList();

        var texts = await TestFiles.ReadAllTextAsync(names.Select(name => Path.Combine(RepositoryLayout.Root.FullName, name)));

        return
        [
            .. names
                .Select(name => (File: name, Count: Assumed().Count(texts[Path.Combine(RepositoryLayout.Root.FullName, name)])))
                .Where(entry => entry.Count > 0)
                .OrderBy(entry => entry.File, StringComparer.Ordinal),
        ];
    }

    /// <summary>Whether an exempt file really does discuss the marker.</summary>
    /// <param name="file">The repository-relative path, with forward slashes.</param>
    /// <returns>Whether the token appears in it at all.</returns>
    private static async Task<bool> MentionsTheMarkerAsync(string file) =>
        Assumed().IsMatch(await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, file)))
        || (await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, file))).Contains("ASSUM" + "ED", StringComparison.Ordinal);

    /// <summary>
    /// The three files whose job is to discuss the marker instead of carrying one.
    /// </summary>
    private static string[] DiscussesTheMarker { get; } =
    [
        "TODO.md",
        "AGENTS.md",
        "tests/BrowserAI.Tests/RecordedCountTests.cs",
    ];

    /// <summary>Extensions the walk reaches that hold no prose.</summary>
    private static string[] NotText { get; } = [".png", ".ico", ".zip", ".nupkg", ".exe", ".dll", ".pdb"];

    /// <summary>The bare marker, spelled in halves so this file carries none.</summary>
    [GeneratedRegex(@"\[ASSUM" + @"ED\]")]
    private static partial Regex Assumed();

    /// <summary>The count <c>TODO.md</c> publishes about itself.</summary>
    [GeneratedRegex(@"(?<count>\d+) assumed justifications named and")]
    private static partial Regex AssumedCount();
}
