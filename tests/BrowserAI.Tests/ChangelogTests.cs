// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The changelog exists, has an unreleased section with real entries in it, and
/// a release attempt with that section empty is refused.
/// </summary>
/// <remarks>
/// <para>
/// [Release checklist item 10](../../internals/RELEASING.md) refuses a release whose
/// unreleased section is empty, and until build-order step 18 there was no file
/// for it to be empty <i>of</i>. The refusal lives in
/// <c>build/Get-ReleaseNotes.ps1</c> and not in the product, because it is
/// release machinery and BrowserAI is a proxy -- but it is driven from here, so
/// it is exercised on every run and not on the day someone cuts a release.
/// </para>
/// <para>
/// <b>Empty means no list items, not no characters.</b> A section holding
/// nothing but its <c>### Added</c> subheads is precisely what a changelog
/// nobody wrote looks like, and it would satisfy a non-empty-text check.
/// </para>
/// <para>
/// ⚠️ <b>There is exactly one state in which an empty unreleased section is
/// correct, and since 2026-09-15 this class knows it</b> --
/// <see cref="TheChangelogHasAnUnreleasedSectionWithEntriesInIt"/>. Stamping a
/// release empties the section by construction, so the check that guards against
/// a changelog nobody wrote was firing on the output of the step that writes one.
/// </para>
/// </remarks>
internal sealed partial class ChangelogTests
{
    private static string Changelog { get; } = Path.Combine(RepositoryLayout.Root.FullName, "CHANGELOG.md");

    private static string Script { get; } = Path.Combine(RepositoryLayout.Root.FullName, "build", "Get-ReleaseNotes.ps1");

    /// <summary>The generator that turns one section into a release body.</summary>
    private static string NotesScript { get; } = Path.Combine(RepositoryLayout.Root.FullName, "build", "New-ReleaseNotes.ps1");

    /// <summary>
    /// The unreleased section has entries in it -- unless this commit <i>is</i>
    /// the release that emptied it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>The exemption is one state wide, and it was added 2026-09-15 at the
    /// maintainer's decision (Q183a).</b> Stamping a release moves every entry
    /// under the new version's heading and leaves <c>## [Unreleased]</c> empty
    /// <i>by construction</i> -- so on the release commit itself this arm was red,
    /// and stayed red on <c>master</c> until somebody landed the next change.
    /// That is the check firing on the one arrangement where an empty section is
    /// not a defect but the correct output of the step before it.
    /// </para>
    /// <para>
    /// <b>The condition is narrow on purpose and both halves are load-bearing:
    /// the newest dated section's version, and the tag EXACTLY at HEAD.</b>
    /// <c>git describe --tags --exact-match</c> semantics -- distance zero -- so a
    /// single commit past the release loses the exemption and the section must be
    /// written again. The tag must be that version and no other: the shapes are
    /// <c>## [1.0.0] - 2026-09-15</c> and <c>v1.0.0</c>, the heading bare and the
    /// tag carrying the <c>v</c>, which is
    /// <see cref="EveryVersionHeadingIsTheBareVersionRatherThanTheTag"/>'s rule
    /// read from the other end. A tag at HEAD naming some other version is not an
    /// exemption, it is a disagreement, and it stays red.
    /// </para>
    /// <para>
    /// <b>Without git there is no exemption, and that is the safe direction.</b>
    /// <see cref="GitOracle.TagExactlyAtHeadAsync"/> answers
    /// <see langword="null"/> when git cannot be reached at all, so an export
    /// makes exactly the demand this arm made before 2026-09-15. This one does
    /// not skip: the primary claim needs no git, and only the relaxation does.
    /// </para>
    /// <para>
    /// <b>Planted red in both directions, 2026-09-15</b>, against synthetic
    /// changelogs and not against the tree -- tagged-and-empty passes,
    /// untagged-and-empty fails, and tagged-at-the-wrong-version fails -- because
    /// the tree can only ever be in one of those states at a time and a control
    /// that can only be read one way is not one.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheChangelogHasAnUnreleasedSectionWithEntriesInIt()
    {
        await Assert.That(File.Exists(Changelog)).IsTrue();

        // ⚠️ THE CONTROLS FIRST, and unconditionally. The tree is in exactly one
        // of these states at a time, so controls placed inside the branch they
        // describe would run on the one day a year the exemption applies and
        // never otherwise -- which is a control that cannot fail.
        const string Emptied = """
            # Changelog

            ## [Unreleased]

            ## [1.0.0] - 2026-09-15

            - Everything that went into the release.
            """;

        // The arrangement being permitted: stamped, and tagged at that version.
        await Assert.That(IsTheCommitThatEmptiedIt(Emptied, "v1.0.0", codeLandedSince: true)).IsTrue();

        // Untagged, with product or test code landed since the changelog was
        // last written. This is the state the exemption must NOT reach, and it
        // is the state of this tree on all but a handful of commits in its life.
        await Assert.That(IsTheCommitThatEmptiedIt(Emptied, null, codeLandedSince: true)).IsFalse();

        // ⚠️ AND THE SECOND WAY IN, added 2026-09-15: untagged, and nothing
        // under src/ or tests/ has landed since the changelog was last written.
        // That is a release mid-cut -- stamped, gate running, tag not placed --
        // and it is the state the tag-at-HEAD clause could never describe.
        await Assert.That(IsTheCommitThatEmptiedIt(Emptied, null, codeLandedSince: false)).IsTrue();

        // Git absent, or unable to answer: no exemption, which is the safe
        // direction and the same answer this arm gave before 2026-09-15.
        await Assert.That(IsTheCommitThatEmptiedIt(Emptied, null, codeLandedSince: null)).IsFalse();

        // Tagged at a version that is not the newest section's. A disagreement
        // and not an exemption -- the release stamped one version and the
        // tag names another.
        await Assert.That(IsTheCommitThatEmptiedIt(Emptied, "v0.9.0", codeLandedSince: true)).IsFalse();

        // And the leading `v` is required, not tolerated, because the
        // heading is bare by this file's own other rule.
        await Assert.That(IsTheCommitThatEmptiedIt(Emptied, "1.0.0", codeLandedSince: true)).IsFalse();

        // A file with no dated section at all -- the state before the first
        // release -- is never exempt, whatever tag is standing and whatever git
        // says has landed.
        await Assert.That(IsTheCommitThatEmptiedIt("# Changelog\n\n## [Unreleased]\n", "v1.0.0", codeLandedSince: false)).IsFalse();

        // ---- And now the tree ---------------------------------------------------
        var text = await File.ReadAllTextAsync(Changelog);
        var tag = await GitOracle.TagExactlyAtHeadAsync();
        var landed = await GitOracle.AnythingChangedSinceTheLastCommitTouchingAsync("CHANGELOG.md", "src", "tests");
        var run = await RunAsync(Changelog);

        if (run.ExitCode is 0)
        {
            // The notes it hands a release are the unreleased section, and there
            // is something in them. TODO.md is explicit that reconstructing
            // entries at release time is the failure this check exists to catch,
            // so the file being present is not the property -- the file being
            // written is.
            await Assert.That(EntryLine().Count(run.StandardOutput)).IsGreaterThan(0);

            return;
        }

        // ⚠️ THE ONE ACCEPTED REFUSAL. Everything else about it still has to
        // hold: it has to be the empty-section refusal and not some other
        // failure of the script, and the entries have to have MOVED, not
        // vanished -- so the section they went to is required to hold some.
        await Assert.That(IsTheCommitThatEmptiedIt(text, tag, landed))
            .IsTrue()
            .Because(
                $"'## [Unreleased]' holds no entries and this is not the release that emptied it (the tag exactly at HEAD is '{tag ?? "none"}',"
                + $" the newest dated section is '{NewestDatedVersion(text) ?? "none"}', and src/ or tests/ moved since the changelog was last written:"
                + $" {landed?.ToString() ?? "git could not say"}), so this is a change nobody wrote down: {run.StandardError.Trim()}");

        await Assert.That(run.StandardError).Contains("no entries under");
        await Assert.That(EntryLine().Count(NewestDatedSection(text))).IsGreaterThan(0);
    }

    /// <summary>
    /// Whether an empty unreleased section is what the release this commit is
    /// part of left behind.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Two ways in, and the second was added 2026-09-15 because the first
    /// one covers the wrong instant.</b> A release is not a commit: it is a
    /// stamp, then a gate, then a tag, and the section is empty for all of it.
    /// The tag-at-HEAD clause is true only at the end of that, so the arm was
    /// red through every step before it -- which is exactly where a release
    /// stands when somebody is running the six-run gate, and exactly when a red
    /// suite costs the most.
    /// </para>
    /// <para>
    /// <b>The second clause is the rule the first was standing in for:</b>
    /// <i>nothing has landed that the changelog has not been written for</i>.
    /// Read from git as <c>src/</c> and <c>tests/</c> against the last commit
    /// that touched <c>CHANGELOG.md</c> -- so a docs-only or release-machinery
    /// commit during a cut leaves the exemption standing, and the first product
    /// or test change after it takes the exemption away and demands an entry
    /// again. That is the demand the whole check exists to make.
    /// </para>
    /// <para>
    /// <b>Without git there is no exemption</b>, which is the safe direction:
    /// <see langword="null"/> from either oracle leaves the stricter claim
    /// standing, and no arrangement in which git cannot be reached turns a red
    /// into a green.
    /// </para>
    /// </remarks>
    /// <param name="changelog">The changelog's text.</param>
    /// <param name="tagAtHead">The tag exactly at HEAD, or <see langword="null"/>.</param>
    /// <param name="codeLandedSince">
    /// Whether anything under <c>src/</c> or <c>tests/</c> has changed since the
    /// last commit that touched the changelog. <see langword="null"/> when git
    /// could not be asked.
    /// </param>
    /// <returns><see langword="true"/> when the emptiness is the release's doing.</returns>
    private static bool IsTheCommitThatEmptiedIt(string changelog, string? tagAtHead, bool? codeLandedSince)
    {
        if (NewestDatedVersion(changelog) is not { } version)
        {
            return false;
        }

        return (tagAtHead is not null && string.Equals(tagAtHead, "v" + version, StringComparison.Ordinal))
            || codeLandedSince is false;
    }

    /// <summary>The version of the newest dated section, which is the one a release just wrote.</summary>
    /// <param name="changelog">The changelog's text.</param>
    /// <returns>The bare version, or <see langword="null"/> when there is no dated section.</returns>
    private static string? NewestDatedVersion(string changelog) =>
        DatedHeading().Match(changelog) is { Success: true } heading ? heading.Groups["version"].Value : null;

    /// <summary>The newest dated section's body, for the entries the stamp moved into it.</summary>
    /// <param name="changelog">The changelog's text.</param>
    /// <returns>Everything from that heading to the next one, or the empty string.</returns>
    private static string NewestDatedSection(string changelog)
    {
        if (DatedHeading().Match(changelog) is not { Success: true } heading)
        {
            return string.Empty;
        }

        var body = changelog[(heading.Index + heading.Length)..];
        var next = VersionHeading().Match(body);

        return next.Success ? body[..next.Index] : body;
    }

    /// <summary>
    /// The palette a changelog entry may open with, in the order the legend
    /// lists it -- the maintainer's own words, approved 2026-09-15 (Q192b).
    /// </summary>
    /// <remarks>
    /// <b>This array is the DECISION and the legend in the file is the
    /// PUBLICATION</b>, which is why one arm holds them identical and the other
    /// reads entries against the legend and not against this. A palette that
    /// grew an icon nobody approved would otherwise pass by being written twice.
    /// </remarks>
    private static readonly (string Icon, string Means)[] Palette =
    [
        ("✨", "new capability"),
        ("🐛", "fix"),
        ("🔧", "behaviour or configuration change"),
        ("🔒", "security or permissions"),
        ("🗑️", "removal or deprecation"),
        ("💥", "breaking, or the reader must act"),
        ("📝", "documentation"),
        ("✅", "tests and the gate"),
        ("📦", "packaging, installer, release pipeline"),
        ("⚡", "performance"),
        ("♻️", "refactor with no behaviour change"),
        ("⬆️", "dependency move"),
    ];

    /// <summary>
    /// The Keep a Changelog group set, in the order that format fixes them in.
    /// </summary>
    private static readonly string[] Groups =
    [
        "Added", "Changed", "Deprecated", "Removed", "Fixed", "Security",
    ];

    /// <summary>
    /// How long a headline may be, including its full stop.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Chosen, not measured, and that is said out loud.</b> One hundred
    /// characters is a readability budget: it is about the width of the bold
    /// line a reader scans on a release page, and it is short enough that a
    /// headline cannot become the entry. <b>Nothing here measured where GitHub
    /// wraps</b> -- that is a question about a browser's layout at a font size
    /// and a column width, and the markdown API returns HTML and not a line
    /// box, so the honest statement is that the number is a budget and not a
    /// wrap point.
    /// </para>
    /// <para>
    /// <b>It is an upper bound on a written sentence, not on a measured
    /// quantity</b>, so it is not the kind of number
    /// <c>HouseRuleTests.NoAssertionBoundsAMeasuredDurationWithANumberItInvented</c>
    /// exists to catch -- nothing about a clock or a size the machine produced is
    /// being bounded here.
    /// </para>
    /// </remarks>
    private const int HeadlineBudget = 100;

    /// <summary>
    /// Every entry opens with exactly one palette icon and a bold one-sentence
    /// headline that fits the budget.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The shape is what the release-notes generator reads</b>, so a
    /// malformed entry is not an untidy line -- it is a release body that cannot
    /// be produced, and `build/New-ReleaseNotes.ps1` refuses instead of
    /// guessing. Asserted here as well, because the changelog is edited every
    /// working day and a release is cut rarely.
    /// </para>
    /// <para>
    /// <b>The controls are synthetic and there are five of them</b>, because
    /// the tree can only ever be in the passing state: an entry with no icon, an
    /// entry with an icon that is not in the palette, a headline with no bold, a
    /// headline that runs to two sentences, and one that is a character over
    /// budget. Each is the exact mistake a person writing an entry by hand
    /// makes.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryEntryOpensWithOnePaletteIconAndABoldOneSentenceHeadline()
    {
        var icons = LegendIcons(await File.ReadAllTextAsync(Changelog));

        await Assert.That(icons).IsNotEmpty();

        var wrong = Malformed(await File.ReadAllTextAsync(Changelog), icons);

        await Assert.That(string.Join(Environment.NewLine, wrong)).IsEmpty();

        // ---- The controls, over text this file will never contain -----------
        var control = "| Icon | Meaning |\n|---|---|\n"
            + string.Join("\n", Palette.Select(entry => $"| {entry.Icon} | {entry.Means} |")) + "\n";

        await Assert.That(Malformed(
            $"# C\n\n{control}\n## [9.9.9] - 2026-01-01\n\n### Added\n\n- An entry nobody gave an icon.\n", icons))
            .IsNotEmpty();

        await Assert.That(Malformed(
            $"# C\n\n{control}\n## [9.9.9] - 2026-01-01\n\n### Added\n\n- 🎉 **An icon that is not in the palette.**\n", icons))
            .IsNotEmpty();

        await Assert.That(Malformed(
            $"# C\n\n{control}\n## [9.9.9] - 2026-01-01\n\n### Added\n\n- ✨ A headline nobody made bold.\n", icons))
            .IsNotEmpty();

        await Assert.That(Malformed(
            $"# C\n\n{control}\n## [9.9.9] - 2026-01-01\n\n### Added\n\n- ✨ **Two sentences. That is one too many.**\n", icons))
            .IsNotEmpty();

        var overlong = new string('x', HeadlineBudget) + ".";

        await Assert.That(Malformed(
            $"# C\n\n{control}\n## [9.9.9] - 2026-01-01\n\n### Added\n\n- ✨ **{overlong}**\n", icons))
            .IsNotEmpty();

        // And the shape they are each one mutation away from, so the five above
        // fail for their own reason and not because nothing passes.
        await Assert.That(Malformed(
            $"# C\n\n{control}\n## [9.9.9] - 2026-01-01\n\n### Added\n\n- ✨ **A headline of exactly the right shape.** The detail.\n", icons))
            .IsEmpty();
    }

    /// <summary>
    /// The legend is a compact table that lists the approved palette, all of it,
    /// in order, and nothing else.
    /// </summary>
    /// <remarks>
    /// <para>
    /// WARNING: A TABLE SINCE 2026-09-17, at the maintainer's instruction:
    /// <i>"The legend at the bottom of the release notes that explains the icons
    /// is missing newlines. Give it a nice yet compact layout."</i> The release
    /// body's footer carries the changelog's own legend, read out of the file
    /// and not written twice, and a paragraph of twelve entries separated by
    /// an interpunct renders as one unbroken line in a browser column.
    /// <i>Previously the legend was that paragraph, and this arm split it on the
    /// interpunct.</i>
    /// </para>
    /// <para>
    /// <b>Two pairs per row, six rows, a one-word heading row.</b> The shape is
    /// asserted and not the rendering: twelve icons in palette order, read
    /// left to right and then down, so the reading order of the table is the
    /// order the palette declares. The rendering itself was checked once against
    /// GitHub's own renderer, which is
    /// <see href="https://github.com/SixFive7/BrowserAI">the only thing that can
    /// answer it</see>.
    /// </para>
    /// <para>
    /// <b>The control is the shape this replaced</b>, which is the one mistake
    /// available here: a single-line legend must be refused, or the change would
    /// be a preference, not a rule.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheLegendAtTheTopIsATableListingExactlyTheApprovedPalette()
    {
        var text = await File.ReadAllTextAsync(Changelog);

        await Assert.That(string.Join(" | ", LegendPairs(text)))
            .IsEqualTo(string.Join(" | ", Palette.Select(entry => $"{entry.Icon} {entry.Means}")));

        // Two pairs per row and six rows, which is what "compact" means here and
        // is the half a palette comparison cannot see.
        var rows = LegendTableRows(text);

        await Assert.That(rows.Count).IsEqualTo(6);
        await Assert.That(rows.TrueForAll(row => row.Count is 4)).IsTrue();

        // ---- The controls, over text this file will never contain -----------
        // The shape this replaced: one paragraph, twelve entries, no newlines.
        var oneLine = "# C\n\n"
            + string.Join(" · ", Palette.Select(entry => $"{entry.Icon} {entry.Means}"))
            + "\n\n## [9.9.9] - 2026-01-01\n";

        await Assert.That(LegendPairs(oneLine)).IsEmpty();
        await Assert.That(LegendTableRows(oneLine)).IsEmpty();

        // And a table with the right cells is read, so the two controls above
        // fail for their own reason and not because nothing is read at all.
        var table = "# C\n\n| Icon | Meaning |\n|---|---|\n| ✨ | new capability |\n\n## [9.9.9] - 2026-01-01\n";

        await Assert.That(string.Join(" | ", LegendPairs(table))).IsEqualTo("✨ new capability");
    }

    /// <summary>The legend table's body rows, each already split into its cells.</summary>
    /// <param name="changelog">The changelog's text.</param>
    /// <returns>One list of cells per body row, or nothing when there is no table.</returns>
    private static List<List<string>> LegendTableRows(string changelog)
    {
        var head = changelog.Replace("\r\n", "\n", StringComparison.Ordinal);
        var firstHeading = head.IndexOf("\n## ", StringComparison.Ordinal);

        if (firstHeading > 0)
        {
            head = head[..firstHeading];
        }

        // The last block before the first version heading every one of whose
        // lines is a table row -- a block and not a line scan, because the
        // head also carries prose that mentions pipes.
        var block = head.Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .LastOrDefault(paragraph => paragraph
                .Split('\n')
                .Where(line => line.Trim().Length > 0)
                .All(line => line.TrimStart().StartsWith('|', StringComparison.Ordinal)));

        return block is null
            ? []
            :
            [
                .. block.Split('\n')
                    .Select(line => line.Trim())
                    .Where(line => line.Length > 0)
                    // The heading row and the delimiter row are the table's
                    // frame and not its content.
                    .Skip(2)
                    .Select(line => (List<string>)[.. line.Trim('|').Split('|').Select(cell => cell.Trim())]),
            ];
    }

    /// <summary>The icon-and-meaning pairs the legend table publishes, in reading order.</summary>
    /// <param name="changelog">The changelog's text.</param>
    /// <returns>Each pair as the icon, a space, and its meaning.</returns>
    private static List<string> LegendPairs(string changelog) =>
    [
        .. LegendTableRows(changelog).SelectMany(row => row
            .Chunk(2)
            .Where(pair => pair.Length is 2 && pair[0].Length > 0)
            .Select(pair => $"{pair[0]} {pair[1]}")),
    ];

    /// <summary>
    /// Every section's groups are the Keep a Changelog set, each at most once
    /// and in that format's fixed order.
    /// </summary>
    /// <remarks>
    /// <b>Repeats are the failure this actually caught.</b> Before 2026-09-15
    /// the 1.0.0 section carried <c>Changed</c> four times, <c>Added</c> three,
    /// <c>Fixed</c> three and <c>Removed</c> three -- one run per batch of work
    /// that landed -- so the section read as a diary and not as a release,
    /// and a reader looking for what was removed had to find three lists of it.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EverySectionsGroupsAreTheKeepAChangelogSetInItsFixedOrder()
    {
        await Assert.That(string.Join(Environment.NewLine, OutOfOrder(await File.ReadAllTextAsync(Changelog)))).IsEmpty();

        // Repeated, out of order, and a group the format does not have.
        await Assert.That(OutOfOrder("## [9.9.9] - 2026-01-01\n\n### Added\n\n### Fixed\n\n### Added\n")).IsNotEmpty();
        await Assert.That(OutOfOrder("## [9.9.9] - 2026-01-01\n\n### Fixed\n\n### Added\n")).IsNotEmpty();
        await Assert.That(OutOfOrder("## [9.9.9] - 2026-01-01\n\n### Improved\n")).IsNotEmpty();
        await Assert.That(OutOfOrder("## [9.9.9] - 2026-01-01\n\n### Added\n\n### Fixed\n")).IsEmpty();
    }

    /// <summary>
    /// The newest released section opens with a paragraph, before its groups.
    /// </summary>
    /// <remarks>
    /// <b>A release page opens with the entry list unless somebody writes
    /// something first</b>, and what the maintainer met on the published v1.0.0
    /// was four warning icons and the middle of an argument about Velopack. The
    /// preamble is the one part of the body written for somebody who has never
    /// seen the project.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheNewestReleasedSectionOpensWithAPreamble()
    {
        var text = await File.ReadAllTextAsync(Changelog);

        await Assert.That(Preamble(NewestDatedSection(text))).IsNotEmpty();

        // The control: a section that goes straight into its groups.
        await Assert.That(Preamble("\n\n### Added\n\n- ✨ **A thing.**\n")).IsEmpty();
    }

    /// <summary>
    /// Nothing that reaches a GitHub release body carries a character a person
    /// typing it would not have typed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The maintainer's release directive, 2026-09-17, in his words:</b>
    /// <i>"Ensure there is no trace of AI both in wording and character use."</i>
    /// He added it after reading the published <c>v1.0.0</c> body: <i>"the intro
    /// text of the release post is very much reading like AI."</i>
    /// </para>
    /// <para>
    /// <b>This is the CHARACTER half and only that half.</b> An em dash between
    /// clauses, a curly quote, a single-character ellipsis and a non-breaking
    /// space are what a generator emits and a person typing into a text box does
    /// not, so they are mechanisable. Whether a sentence READS generated is a
    /// reading and stays one; [`RELEASING.md`](../../internals/RELEASING.md) says so beside
    /// this rule instead of implying the test closed it.
    /// </para>
    /// <para>
    /// <b>The scope is exactly what a release body is made of, which is narrower
    /// than this file and is said out loud, not implied.</b> Since
    /// 2026-09-16 the body is one shape: each section's preamble, one line per
    /// entry carrying its icon and its bold headline, the legend, and the
    /// footer. An entry's DETAIL never reaches it -- a <c>read more</c> link
    /// points at the changelog instead of copying it -- so the 674 em dashes in
    /// the details of this file are outside this rule by construction, and
    /// widening it to cover them would be rewriting a 310,000-character record
    /// that a human has read and likes. The generator's own fixed text is
    /// covered by generating a body from the fixture and scanning the whole of
    /// it: the fixture is ASCII apart from two icons, so anything else in the
    /// output came from the script.
    /// </para>
    /// <para>
    /// <b>A deny list of eight code points and not an allowlist of
    /// permitted ones</b>, because the palette is twelve emoji, each with an
    /// optional variation selector, and an allowlist would refuse the next
    /// legitimate symbol and not the next generated one. <b>What is
    /// therefore allowed, enumerated so a reader can see it:</b> the twelve
    /// palette icons and <c>U+FE0F</c>; <c>U+2192</c>, the arrow one headline
    /// uses for <i>moved to</i>; and every other non-ASCII character this file
    /// does not ban. Those three are the whole of what the covered text carries
    /// today.
    /// </para>
    /// <para>
    /// <b>A backticked code span is exempt, in both directions.</b> A span
    /// quotes something that exists instead of choosing a style, and the live
    /// case is this repository's own correction token, <c>previously "..."</c>,
    /// which is spelled with <c>U+2026</c> and would be a different token
    /// respelled. The same character outside a span is an offence, and both
    /// halves are controlled below.
    /// </para>
    /// <para>
    /// <b>Watched red 2026-09-17 against the <c>1.0.0</c> preamble</b>, which
    /// carried three em dashes -- a pair around <i>Chromium or Firefox</i> and
    /// one before the two executables.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task NothingThatReachesAReleaseBodyCarriesACharacterAPersonWouldNotType()
    {
        var text = await File.ReadAllTextAsync(Changelog);
        var offences = new List<string>();

        foreach (var (what, body) in ReleaseBodyText(text))
        {
            offences.AddRange(Generated(body).Select(offence => $"CHANGELOG.md {what}: {offence}"));
        }

        // The generator's own fixed text, read by generating a body and not
        // by scanning the script: what the script SAYS and what it EMITS are two
        // different sets of strings, and only one of them reaches a reader.
        using var scratch = await ScratchDirectory.CreateAsync("release-notes-characters");
        var fixture = await WriteAsync(scratch, "CHANGELOG.md", Fixture);
        var generated = Path.Combine(scratch.Path, "body.md");

        var run = await RunScriptAsync(NotesScript, "-Path", fixture, "-Version", "9.9.9", "-Destination", generated);

        await Assert.That(run.ExitCode).IsEqualTo(0);

        offences.AddRange(Generated(await File.ReadAllTextAsync(generated))
            .Select(offence => $"the generated body: {offence}"));

        await Assert.That(string.Join(Environment.NewLine, offences)).IsEmpty();

        // ---- The controls, over text this file will never contain -----------
        // One per banned code point, so a needle that stopped matching is a red
        // build and not a clean report.
        foreach (var (character, _) in NotTyped)
        {
            await Assert.That(Generated($"a headline{character}with one in it")).IsNotEmpty();
        }

        // And the other direction: the palette, the arrow, and an ellipsis
        // inside a code span are all left alone.
        await Assert.That(Generated(string.Join(" ", Palette.Select(entry => $"{entry.Icon} {entry.Means}")))).IsEmpty();
        await Assert.That(Generated("TUnit moved 1.67.0 → 1.68.4.")).IsEmpty();
        // ⚠️ BUILT FROM ITS CODE POINT, because the 2026-09-23 character sweep
        // replaced the literal one here with three full stops and left these two
        // controls asserting nothing -- which is exactly the shape a control is
        // for, and it went red on its own scan the same hour.
        var ellipsis = ((char)0x2026).ToString();

        await Assert.That(Generated($"reads around a `previously \"{ellipsis}\"` clause")).IsEmpty();
        await Assert.That(Generated($"reads around a previously \"{ellipsis}\" clause")).IsNotEmpty();

        // Not vacuous over the tree: every section and every entry is read.
        await Assert.That(ReleaseBodyText(text).Count).IsGreaterThan(200);
    }

    /// <summary>The characters a person writing a release note would not type.</summary>
    /// <remarks>
    /// Each is what a generator produces where a keyboard produces something
    /// else: two hyphens, a straight quote, three full stops, an ordinary space.
    /// </remarks>
    private static readonly (char Character, string Name)[] NotTyped =
    [
        ('—', "an em dash (U+2014); write two hyphens, or a comma, or two sentences"),
        ('–', "an en dash (U+2013); write a hyphen, or the word 'to'"),
        ('‘', "a curly opening single quote (U+2018); write a straight apostrophe"),
        ('’', "a curly closing single quote (U+2019); write a straight apostrophe"),
        ('“', "a curly opening double quote (U+201C); write a straight double quote"),
        ('”', "a curly closing double quote (U+201D); write a straight double quote"),
        ('…', "an ellipsis character (U+2026); write three full stops"),
        (' ', "a non-breaking space (U+00A0); write an ordinary space"),
    ];

    /// <summary>Every banned character in one piece of release-body text.</summary>
    /// <param name="text">The text, code spans and all.</param>
    /// <returns>One line per offence, naming the character and quoting around it.</returns>
    private static List<string> Generated(string text)
    {
        // A code span quotes something that exists instead of choosing a style,
        // so it is emptied before anything else looks at the text -- blanked
        // and not removed, so the excerpt below still points at the right
        // part of the sentence.
        var scanned = CodeSpan().Replace(text, match => new string(' ', match.Length));

        return
        [
            .. NotTyped
                .Where(banned => scanned.Contains(banned.Character, StringComparison.Ordinal))
                .Select(banned =>
                {
                    var at = scanned.IndexOf(banned.Character, StringComparison.Ordinal);
                    var from = Math.Max(0, at - 40);

                    return $"{banned.Name} - \"{text[from..Math.Min(text.Length, at + 40)].Replace('\n', ' ')}\"";
                }),
        ];
    }

    /// <summary>
    /// Every piece of this changelog that reaches a release body, each labelled
    /// with where it came from.
    /// </summary>
    /// <param name="changelog">The changelog's text.</param>
    /// <returns>One entry per preamble, per entry headline, and one for the legend.</returns>
    private static List<(string What, string Text)> ReleaseBodyText(string changelog)
    {
        var text = changelog.Replace("\r\n", "\n", StringComparison.Ordinal);
        var parts = new List<(string, string)>();

        foreach (var heading in VersionHeading().Matches(text).Cast<Match>())
        {
            var rest = text[(heading.Index + heading.Length)..];
            var next = rest.IndexOf("\n## ", StringComparison.Ordinal);

            parts.Add(($"[{heading.Groups["version"].Value}]'s preamble", Preamble(next < 0 ? rest : rest[..next])));
        }

        parts.AddRange(EntryBlocks(text)
            .Select(entry => (entry.Number, Shaped: EntryShape().Match(entry.Line)))
            .Where(entry => entry.Shaped.Success)
            .Select(entry => (
                $"line {entry.Number.ToString(CultureInfo.InvariantCulture)}'s headline",
                $"{entry.Shaped.Groups["icon"].Value} {entry.Shaped.Groups["headline"].Value}")));

        parts.AddRange(LegendTableRows(text)
            .SelectMany(row => row)
            .Select(cell => ("the legend", cell)));

        return parts;
    }

    /// <summary>A Markdown code span, backticks included.</summary>
    [GeneratedRegex("`[^`]*`")]
    private static partial Regex CodeSpan();

    /// <summary>The icons the legend publishes, in order.</summary>
    /// <param name="changelog">The changelog's text.</param>
    /// <returns>The icons.</returns>
    private static List<string> LegendIcons(string changelog) =>
        [.. LegendPairs(changelog).Select(pair => pair.Split(' ')[0])];

    /// <summary>
    /// Every entry of a changelog that is not in the shape a release body is
    /// generated from, with what is wrong with it.
    /// </summary>
    /// <param name="changelog">The changelog's text.</param>
    /// <param name="icons">The icons the legend permits.</param>
    /// <returns>One line per offending entry.</returns>
    private static List<string> Malformed(string changelog, List<string> icons)
    {
        var offences = new List<string>();

        foreach (var (number, line) in EntryBlocks(changelog))
        {
            var shaped = EntryShape().Match(line);

            if (!shaped.Success)
            {
                offences.Add($"CHANGELOG.md:{number}: not '- <icon> **Headline.** ...' -- {Excerpt(line)}");
                continue;
            }

            var icon = shaped.Groups["icon"].Value;
            var headline = shaped.Groups["headline"].Value;

            if (!icons.Contains(icon, StringComparer.Ordinal))
            {
                offences.Add($"CHANGELOG.md:{number}: '{icon}' is not in the legend's palette -- {Excerpt(line)}");
            }

            if (!headline.EndsWith('.', StringComparison.Ordinal))
            {
                offences.Add($"CHANGELOG.md:{number}: the headline does not end in a full stop -- {headline}");
            }
            else if (SentenceBreak().IsMatch(headline[..^1]))
            {
                offences.Add($"CHANGELOG.md:{number}: the headline is more than one sentence -- {headline}");
            }

            if (headline.Length > HeadlineBudget)
            {
                offences.Add(
                    $"CHANGELOG.md:{number}: the headline is {headline.Length.ToString(CultureInfo.InvariantCulture)} characters, "
                    + $"over the {HeadlineBudget.ToString(CultureInfo.InvariantCulture)} a headline may be -- {headline}");
            }
        }

        return offences;
    }

    /// <summary>Every entry of a changelog, each joined back into one line.</summary>
    /// <remarks>
    /// ⚠️ <b>THE ENTRY, NOT THE LINE.</b> The file is hard-wrapped at 80
    /// columns, so a headline routinely runs over two of them and a
    /// line-at-a-time scan reports every entry as shapeless. The generator joins
    /// an entry's lines before it reads the shape, and so does this -- which is
    /// the only arrangement in which the two are asking one question.
    /// <i>Extracted 2026-09-17 so the shape check and the character check read
    /// the same entries; it was inline in <see cref="Malformed"/> before that.</i>
    /// </remarks>
    /// <param name="changelog">The changelog's text.</param>
    /// <returns>Each entry's 1-based line number and its whole text on one line.</returns>
    private static List<(int Number, string Line)> EntryBlocks(string changelog)
    {
        var entries = new List<(int, string)>();
        var lines = changelog.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        for (var index = 0; index < lines.Length; index++)
        {
            if (!lines[index].StartsWith("- ", StringComparison.Ordinal))
            {
                continue;
            }

            var block = new StringBuilder(lines[index]);

            for (var next = index + 1; next < lines.Length; next++)
            {
                if (lines[next].Length > 0 && !char.IsWhiteSpace(lines[next][0]))
                {
                    break;
                }

                _ = block.Append(' ').Append(lines[next]);
            }

            entries.Add((index + 1, Whitespace().Replace(block.ToString(), " ").Trim()));
        }

        return entries;
    }

    /// <summary>The first eighty characters of a line, for a failure message.</summary>
    /// <param name="line">The line.</param>
    /// <returns>An excerpt, since an unwrapped entry runs to thousands.</returns>
    private static string Excerpt(string line) =>
        line.Length <= 80 ? line : line[..80] + "...";

    /// <summary>Group headings that repeat, run out of order, or are not groups at all.</summary>
    /// <param name="changelog">The changelog's text.</param>
    /// <returns>One line per offence.</returns>
    private static List<string> OutOfOrder(string changelog)
    {
        var offences = new List<string>();
        var seen = new List<string>();

        foreach (var line in changelog.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                seen.Clear();
                continue;
            }

            if (!line.StartsWith("### ", StringComparison.Ordinal))
            {
                continue;
            }

            var group = line[4..].Trim();

            if (!Groups.Contains(group, StringComparer.Ordinal))
            {
                offences.Add($"'{group}' is not a Keep a Changelog group: {string.Join(", ", Groups)}");
                continue;
            }

            if (seen.Contains(group, StringComparer.Ordinal))
            {
                offences.Add($"'{group}' appears twice under one version -- the entries belong in one list");
                continue;
            }

            if (seen.Count > 0 && Array.IndexOf(Groups, group) < Array.IndexOf(Groups, seen[^1]))
            {
                offences.Add($"'{group}' comes after '{seen[^1]}', which is not the order Keep a Changelog fixes");
            }

            seen.Add(group);
        }

        return offences;
    }

    /// <summary>The prose a section opens with, before its first group.</summary>
    /// <param name="section">A version section's body.</param>
    /// <returns>The preamble, trimmed, or the empty string.</returns>
    private static string Preamble(string section)
    {
        var body = section.Replace("\r\n", "\n", StringComparison.Ordinal);
        var firstGroup = body.IndexOf("\n### ", StringComparison.Ordinal);

        return (firstGroup < 0 ? body : body[..firstGroup]).Trim();
    }

    [Test]
    public async Task EveryVersionHeadingIsTheBareVersionRatherThanTheTag()
    {
        // The house form, shared with four sibling repositories:
        // `## [0.1.0] - 2026-08-16`. The tag carries the `v` and the heading
        // does not, and the two must not drift into each other -- the stamping
        // path composes this line from a version string with no prefix on it.
        var headings = VersionHeading().Matches(await File.ReadAllTextAsync(Changelog))
            .Select(match => match.Groups["version"].Value)
            .ToList();

        await Assert.That(headings).IsNotEmpty();

        var malformed = headings
            .Where(heading => heading is not "Unreleased")
            .Where(heading => !BareVersion().IsMatch(heading))
            .ToList();

        await Assert.That(string.Join(", ", malformed)).IsEmpty();
    }

    [Test]
    public async Task AReleaseIsRefusedWhenTheUnreleasedSectionIsEmpty()
    {
        using var scratch = await ScratchDirectory.CreateAsync("changelog-empty");
        var file = await WriteAsync(scratch, "empty.md", """
            # Changelog

            ## [Unreleased]

            ### Added

            ## [0.1.0] - 2026-08-16

            - Everything that has ever happened.
            """);

        var run = await RunAsync(file);

        await Assert.That(run.ExitCode).IsEqualTo(1);

        // Subheads and prose are not entries, and the message says what to do
        // and does not merely report that it stopped.
        await Assert.That(run.StandardError).Contains("no entries under");
        await Assert.That(run.StandardError).Contains("reconstruction at release time");
        await Assert.That(run.StandardError).Contains(file);
    }

    [Test]
    public async Task TheNotesAreTheUnreleasedSectionAndNothingBelowIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("changelog-extract");
        var file = await WriteAsync(scratch, "full.md", """
            # Changelog

            ## [Unreleased]

            ### Fixed

            - The thing that was broken.

            ## [0.1.0] - 2026-08-16

            - The first one, which must not appear in the notes.
            """);

        var run = await RunAsync(file);

        await Assert.That(run.ExitCode).IsEqualTo(0);
        await Assert.That(run.StandardOutput.ReplaceLineEndings("\n").Trim()).IsEqualTo("### Fixed\n\n- The thing that was broken.");
    }

    [Test]
    public async Task StampingMovesTheEntriesUnderTheVersionAndLeavesAnEmptyUnreleased()
    {
        using var scratch = await ScratchDirectory.CreateAsync("changelog-stamp");
        var file = await WriteAsync(scratch, "stamp.md", """
            # Changelog

            ## [Unreleased]

            - The one entry.

            ## [0.1.0] - 2026-08-16

            - The first one.
            """);

        var stamped = await RunAsync(file, "-StampVersion", "0.2.0", "-Date", "2026-08-16");

        await Assert.That(stamped.ExitCode).IsEqualTo(0);

        // The heading is inserted below the unreleased one and nothing is
        // moved, so the entries become that version's by position. An edit that
        // relocated them could drop one; this cannot.
        var after = (await File.ReadAllTextAsync(file)).ReplaceLineEndings("\n");

        await Assert.That(after).Contains("## [Unreleased]\n\n## [0.2.0] - 2026-08-16\n\n- The one entry.");
        await Assert.That(after).Contains("## [0.1.0] - 2026-08-16");

        // And the next release starts from an empty section, which is the whole
        // mechanism: it refuses until somebody writes down what changed.
        var next = await RunAsync(file);

        await Assert.That(next.ExitCode).IsEqualTo(1);
        await Assert.That(next.StandardError).Contains("no entries under");
    }

    /// <summary>
    /// The stamp writes its line breaks as line feeds, the line end of every other line in the
    /// changelog, and not one carriage return.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>CHANGELOG.md</c> is an LF file by <c>.gitattributes</c>, and BrowserAI compiles it in for
    /// the What is new page. The stamp wrote the two line breaks it adds above a new release's
    /// heading as <c>[Environment]::NewLine</c>, which is a carriage return and a line feed on
    /// Windows. Git takes the two carriage returns out on commit, so until the next checkout the
    /// changelog the build compiles in was not the committed one at those two line ends.
    /// <see cref="StampingMovesTheEntriesUnderTheVersionAndLeavesAnEmptyUnreleased"/> reads the
    /// stamped file through <c>ReplaceLineEndings</c>, which hides the difference, so this arm
    /// reads its bytes.
    /// </para>
    /// <para>
    /// <b>Watched red on 2026-10-14</b> at <c>cdd781bb</c>, against the script as it stood at
    /// <c>df445d33</c>, in a filtered run: expected 0 carriage returns, found 2, with the
    /// fixture's premise and the count's control green before the stamp. Green with the stamp
    /// writing two line feeds.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheStampWritesLineFeedsAndNoCarriageReturn()
    {
        // Every line end is spelled out, so the fixture does not depend on how the checkout
        // wrote this file.
        const string Unstamped = "# Changelog\n\n## [Unreleased]\n\n- The one entry.\n\n## [0.1.0] - 2026-08-16\n\n- The first one.\n";
        const string Stamped = "# Changelog\n\n## [Unreleased]\n\n## [0.2.0] - 2026-08-16\n\n- The one entry.\n\n## [0.1.0] - 2026-08-16\n\n- The first one.\n";

        using var scratch = await ScratchDirectory.CreateAsync("changelog-stamp-lf");
        var file = await WriteAsync(scratch, "stamp.md", Unstamped);

        // The premise, and the positive control: the count finds a carriage return where one is.
        await Assert.That(CarriageReturns(await File.ReadAllBytesAsync(file))).IsEqualTo(0);
        await Assert.That(CarriageReturns(Encoding.UTF8.GetBytes("a\r\nb\r\n"))).IsEqualTo(2);

        var stamp = await RunAsync(file, "-StampVersion", "0.2.0", "-Date", "2026-08-16");

        await Assert.That(stamp.ExitCode).IsEqualTo(0).Because(stamp.StandardError);

        var after = await File.ReadAllBytesAsync(file);

        await Assert.That(CarriageReturns(after))
            .IsEqualTo(0)
            .Because("the stamp wrote a carriage return into a changelog whose every line ends in a line feed alone");
        await Assert.That(Encoding.UTF8.GetString(after)).IsEqualTo(Stamped);
    }

    [Test]
    public async Task AVersionThisProjectCannotCutIsRefusedBeforeTheFileIsTouched()
    {
        using var scratch = await ScratchDirectory.CreateAsync("changelog-version");
        var file = await WriteAsync(scratch, "version.md", """
            # Changelog

            ## [Unreleased]

            - Something worth releasing.
            """);

        var before = await HashAsync(file);

        // Four parts: `vpk` rejects them outright, which is the constraint the
        // whole derivation is shaped by.
        var fourPart = await RunAsync(file, "-StampVersion", "1.2.3.4");

        await Assert.That(fourPart.ExitCode).IsEqualTo(1);
        await Assert.That(fourPart.StandardError).Contains("four-part");

        // And the version that means the derivation found no tag, refused here
        // as well as by the build -- a release script that stamped it would be
        // writing a changelog section for a binary that does not know what it
        // is.
        var noTag = await RunAsync(file, "-StampVersion", "0.0.0-alpha.0.5");

        await Assert.That(noTag.ExitCode).IsEqualTo(1);
        await Assert.That(noTag.StandardError).Contains("derived from no git tag");

        // A refusal changes nothing. Asserted on the bytes, because the point
        // of extracting before stamping is that a rejected release leaves a
        // file somebody can still fix.
        await Assert.That(await HashAsync(file)).IsEqualTo(before);
    }

    /// <summary>
    /// A section becomes a body: the preamble, the groups, and one line per
    /// entry carrying its own line range in the tagged changelog.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Asserted as the whole body and not as things it contains</b>,
    /// because what this generator is for is the document a person meets on a
    /// release page -- and every failure it exists to prevent is a shape failure
    /// and not a missing word. The fixture is small enough to write out in
    /// full, which is the only way an exact assertion is readable.
    /// </para>
    /// <para>
    /// ⚠️ <b>ONE SHAPE SINCE 2026-09-16, the maintainer's choice (Q197 b)</b> --
    /// <i>previously the detail was emitted behind an HTML <c>&lt;details&gt;</c>
    /// fold, and this arm asserted the two spaces and the blank lines that made
    /// GitHub parse the inside of it as Markdown.</i> The fold is gone: a release
    /// body now points AT the record instead of copying it, so there is no
    /// second copy of the detail to get the indentation of wrong.
    /// </para>
    /// <para>
    /// <b>The two ranges are the assertion.</b> The fixture's first entry spans
    /// <b>four</b> lines -- a bullet, a continuation, a blank and a second
    /// paragraph -- and its range is <c>L16-L19</c>, which is the half that
    /// proves the blank line inside an entry is kept and the blank line
    /// <i>after</i> it is not. The second entry is one line and reads
    /// <c>L23-L23</c>. Both are line numbers in the FILE and not in the
    /// section, which is the only thing a reader's browser can resolve.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AVersionSectionBecomesHeadlinesEachLinkedToItsOwnLineRange()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-notes");
        var changelog = await WriteAsync(scratch, "CHANGELOG.md", Fixture);
        var body = Path.Combine(scratch.Path, "body.md");

        var run = await RunScriptAsync(NotesScript, "-Path", changelog, "-Version", "9.9.9", "-Destination", body);

        await Assert.That(run.ExitCode).IsEqualTo(0);
        await Assert.That(run.StandardOutput).Contains("LINKED");

        var expected = """
            A preamble sentence wrapped over two lines.

            ### Added

            - ✨ **A new thing.** [read more](https://github.com/SixFive7/BrowserAI/blob/v9.9.9/CHANGELOG.md?plain=1#L18-L21)

            ### Fixed

            - 🐛 **An old thing was wrong.** [read more](https://github.com/SixFive7/BrowserAI/blob/v9.9.9/CHANGELOG.md?plain=1#L25-L25)

            ---

            | Icon | Meaning | Icon | Meaning |
            |---|---|---|---|
            | ✨ | new capability | 🐛 | fix |

            The full changelog for this release: [CHANGELOG.md](https://github.com/SixFive7/BrowserAI/blob/v9.9.9/CHANGELOG.md#999---2026-01-01)

            """;

        await Assert.That(Lf(await File.ReadAllTextAsync(body))).IsEqualTo(Lf(expected));
    }

    /// <summary>
    /// A body that does not fit falls back to headlines alone, and the script
    /// says which shape it produced.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>GitHub's release body limit is 125,000 characters</b>
    /// ([FLOATS](../../internals/kb/re-verification.md): it is their field and they can
    /// move it).
    /// </para>
    /// <para>
    /// ⚠️ <b>It is a PATHOLOGICAL fallback now and it used to be the branch this
    /// release took</b> -- <i>previously "the 1.0.0 section folded comes to
    /// <b>280,063</b> -- so this is not a defensive branch, it is the branch this
    /// release takes".</i> Re-measured 2026-09-16 over the section as it stands:
    /// the old folded shape is <b>288,437</b> characters and would have fallen
    /// back to <b>19,780</b> -- headlines with nothing to click. The linked shape
    /// is <b>41,288</b>, a third of the limit, with a line range on every one of
    /// the 227 entries. So the release that provoked this guard no longer
    /// reaches it, and reaching it now takes a release several times the size of
    /// anything this project has cut.
    /// </para>
    /// <para>
    /// <b>The fallback is driven by a small limit and not a huge fixture</b>,
    /// which is the same document through the same code and costs nothing to
    /// read. The control is the arm above, which produces the linked shape from
    /// the same fixture -- and what this one asserts is that the links are gone
    /// entirely and not truncated, leaving the footer's section link as the
    /// only way in.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ABodyThatDoesNotFitFallsBackToHeadlinesAndSaysSo()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-notes-limit");
        var changelog = await WriteAsync(scratch, "CHANGELOG.md", Fixture);
        var body = Path.Combine(scratch.Path, "body.md");

        var run = await RunScriptAsync(NotesScript, "-Path", changelog, "-Version", "9.9.9", "-Destination", body, "-Limit", "400");

        await Assert.That(run.ExitCode).IsEqualTo(0);
        await Assert.That(run.StandardOutput).Contains("HEADLINES ONLY");

        var expected = """
            A preamble sentence wrapped over two lines.

            ### Added

            - ✨ **A new thing.**

            ### Fixed

            - 🐛 **An old thing was wrong.**

            ---

            | Icon | Meaning | Icon | Meaning |
            |---|---|---|---|
            | ✨ | new capability | 🐛 | fix |

            The full changelog for this release: [CHANGELOG.md](https://github.com/SixFive7/BrowserAI/blob/v9.9.9/CHANGELOG.md#999---2026-01-01)

            """;

        await Assert.That(Lf(await File.ReadAllTextAsync(body))).IsEqualTo(Lf(expected));

        // The detail is not in the body at all, and neither is a way to reach
        // one entry of it -- which is the whole cost of this shape and is why
        // the script says so out loud instead of quietly producing a different
        // document.
        await Assert.That(await File.ReadAllTextAsync(body)).DoesNotContain("second paragraph");
        await Assert.That(await File.ReadAllTextAsync(body)).DoesNotContain("read more");
        await Assert.That(await File.ReadAllTextAsync(body)).DoesNotContain("plain=1");
    }

    /// <summary>
    /// The changelog the line numbers are computed from has to be the changelog
    /// the tag carries, and anything else is a refusal naming both.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Added 2026-09-16 with the linked body shape, and it is the failure
    /// that shape introduces.</b> A <c>read more</c> link is a LINE RANGE into a
    /// tagged file. Generate the body from a changelog that differs from the one
    /// the tag carries and every link still resolves, still highlights, and
    /// highlights the wrong lines -- in a document nobody re-reads, for a release
    /// that is already published.
    /// </para>
    /// <para>
    /// <b>Over a real repository built in scratch, because the property is about
    /// git and not about text.</b> Four states, and the first is the one the
    /// release takes: committed, tagged at HEAD. Then the two refusals -- a
    /// changelog edited after the commit, and a tag left behind on an older
    /// commit -- each asserted on the sentence and not only on the exit code,
    /// because a refusal that does not name both halves sends somebody looking
    /// in the wrong place. The fourth is the control that keeps the other three
    /// from being a script that refuses everything.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ABodyIsGeneratedOnlyFromTheChangelogTheTagCarries()
    {
        await SuiteEnvironment.RequireGitAsync();

        using var scratch = await ScratchDirectory.CreateAsync("release-notes-tag");

        // A repository of its own, nested under the gitignored scratch root: git
        // resolves the innermost one, so this is a repository whose whole
        // history is what these three commands put in it.
        var repository = Directory.CreateDirectory(Path.Combine(scratch.Path, "repo")).FullName;
        var changelog = Path.Combine(repository, "CHANGELOG.md");
        var body = Path.Combine(scratch.Path, "body.md");

        await File.WriteAllTextAsync(changelog, Lf(Fixture));

        _ = await RunGitAsync(repository, "init", "-q", ".");
        _ = await RunGitAsync(repository, "add", "CHANGELOG.md");
        _ = await RunGitAsync(repository, "-c", "user.email=suite@invalid", "-c", "user.name=suite", "commit", "-q", "-m", "the changelog");
        _ = await RunGitAsync(repository, "tag", "v9.9.9");

        var head = (await RunGitAsync(repository, "rev-parse", "HEAD")).Output.Trim();

        // ---- committed and tagged at HEAD: the state a release is cut in ----
        var tagged = await RunScriptAsync(NotesScript, "-Path", changelog, "-Version", "9.9.9", "-Destination", body);

        await Assert.That(tagged.ExitCode).IsEqualTo(0);
        await Assert.That(tagged.StandardOutput).Contains("at v9.9.9");
        await Assert.That(tagged.StandardOutput).Contains(head);

        // ---- the changelog edited after the commit --------------------------
        await File.AppendAllTextAsync(changelog, "\nA line nobody committed.\n");

        var edited = await RunScriptAsync(NotesScript, "-Path", changelog, "-Version", "9.9.9", "-Destination", body);

        await Assert.That(edited.ExitCode).IsEqualTo(1);
        await Assert.That(edited.StandardError).Contains("differs from HEAD");
        await Assert.That(edited.StandardError).Contains(head);
        await Assert.That(edited.StandardError).Contains("is at " + head);

        // ---- the tag left behind on an older commit -------------------------
        _ = await RunGitAsync(repository, "checkout", "-q", "--", "CHANGELOG.md");
        await File.AppendAllTextAsync(changelog, "\nA line that was committed.\n");
        _ = await RunGitAsync(repository, "add", "CHANGELOG.md");
        _ = await RunGitAsync(repository, "-c", "user.email=suite@invalid", "-c", "user.name=suite", "commit", "-q", "-m", "one more");

        var moved = (await RunGitAsync(repository, "rev-parse", "HEAD")).Output.Trim();
        var behind = await RunScriptAsync(NotesScript, "-Path", changelog, "-Version", "9.9.9", "-Destination", body);

        await Assert.That(behind.ExitCode).IsEqualTo(1);
        await Assert.That(behind.StandardError).Contains(head);
        await Assert.That(behind.StandardError).Contains(moved);
        await Assert.That(behind.StandardError).Contains("Move the tag");

        // ---- THE CONTROL: a changelog git knows nothing about ---------------
        // Without this the three assertions above are satisfied by a script that
        // refuses everything, and the fixture arms in this file -- which write a
        // changelog into a gitignored scratch directory -- would be the thing
        // that discovered it.
        var loose = Path.Combine(scratch.Path, "CHANGELOG.md");

        await File.WriteAllTextAsync(loose, Lf(Fixture));

        var unpinned = await RunScriptAsync(NotesScript, "-Path", loose, "-Version", "9.9.9", "-Destination", body);

        await Assert.That(unpinned.ExitCode).IsEqualTo(0);
        await Assert.That(unpinned.StandardOutput).Contains("pins these line numbers to a tag");
    }

    /// <summary>
    /// Runs git in one directory and waits for it.
    /// </summary>
    /// <remarks>
    /// <b>Its own runner and not <see cref="GitOracle"/>'s</b>, which is
    /// pinned to this repository's root by construction -- the whole point here is
    /// a different repository. <c>CreateNoWindow</c> for the house rule: a
    /// windowless parent puts a terminal on the user's screen without it.
    /// </remarks>
    /// <param name="directory">Where to run it.</param>
    /// <param name="arguments">The git arguments.</param>
    /// <returns>The exit code and what it said.</returns>
    private static async Task<(int ExitCode, string Output)> RunGitAsync(string directory, params string[] arguments)
    {
        var git = await ChildRunner.RunAsync("git", ["-C", directory, .. arguments], directory, TestDefaults.ProcessHang);

        return (git.ExitCode ?? -1, git.StandardOutput + git.StandardError);
    }

    /// <summary>
    /// The anchor the body links to is the one the link checker computes.
    /// </summary>
    /// <remarks>
    /// <b>Two implementations, in two languages, and this is what stops them
    /// drifting.</b> The generator is PowerShell and
    /// <see cref="MarkdownAnchor.Slug"/> is C#, so they cannot be one
    /// implementation; what is mechanised is that they agree on the shapes that
    /// tell slug rules apart -- a version heading's dots, an em dash between two
    /// spaces, a code span, and an underscore, which GitHub keeps and a
    /// hand-written rule usually strips.
    /// </remarks>
    /// <param name="heading">The version heading, as the file carries it.</param>
    /// <param name="version">The version inside it.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments("## [9.9.9] - 2026-01-01", "9.9.9")]
    [Arguments("## [9.9.9] - 2026-01-01 -- the `one_off` release", "9.9.9")]
    [Arguments("## [9.9.9-alpha.1] - 2026-01-01", "9.9.9-alpha.1")]
    public async Task TheReleaseNotesAnchorIsTheOneTheLinkCheckerComputes(string heading, string version)
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-notes-anchor");

        var changelog = await WriteAsync(
            scratch,
            "CHANGELOG.md",
            Fixture.Replace("## [9.9.9] - 2026-01-01", heading, StringComparison.Ordinal));

        var body = Path.Combine(scratch.Path, "body.md");
        var run = await RunScriptAsync(NotesScript, "-Path", changelog, "-Version", version, "-Destination", body);

        await Assert.That(run.ExitCode).IsEqualTo(0);

        var expected = MarkdownAnchor.Slug(heading["## ".Length..]);

        await Assert.That(await File.ReadAllTextAsync(body))
            .Contains($"/blob/v{version}/CHANGELOG.md#{expected})");
    }

    /// <summary>
    /// An entry that is not in the shape is refused, by name, and not
    /// silently left out of the body.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnEntryNotInTheHeadlineShapeRefusesTheBody()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-notes-shape");

        var changelog = await WriteAsync(
            scratch,
            "CHANGELOG.md",
            Fixture.Replace("- 🐛 **An old thing was wrong.**", "- An entry nobody gave a headline.", StringComparison.Ordinal));

        var body = Path.Combine(scratch.Path, "body.md");
        var run = await RunScriptAsync(NotesScript, "-Path", changelog, "-Version", "9.9.9", "-Destination", body);

        await Assert.That(run.ExitCode).IsNotEqualTo(0);
        await Assert.That(run.StandardError).Contains("An entry nobody gave a headline.");

        // And the positive control on the same call: the unmodified fixture is
        // accepted, so the refusal is the shape and not the rig.
        var good = await WriteAsync(scratch, "GOOD.md", Fixture);
        var accepted = await RunScriptAsync(NotesScript, "-Path", good, "-Version", "9.9.9", "-Destination", body);

        await Assert.That(accepted.ExitCode).IsEqualTo(0);
    }

    /// <summary>
    /// The two shapes the generator used to lose or crash on are refused, in
    /// the script's own words.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>An entry above the first <c>### </c> heading crashed with a message
    /// about a null-valued expression</b> -- <c>$group</c> is
    /// <see langword="null"/> there and <c>Set-StrictMode</c> turns
    /// <c>$null.Entries.Add(...)</c> into a stack trace naming a variable nobody
    /// reading a changelog has heard of.
    /// </para>
    /// <para>
    /// ⚠️ <b>A paragraph UNDER a group heading was dropped, silently.</b> It is
    /// not a preamble, it is not an entry, and there is nowhere in a folded body
    /// for it -- so it simply did not appear in the release notes. <b>Refused,
    /// not carried, deliberately</b>: inventing a rendering for a shape
    /// nothing else reads would widen the changelog's format past what
    /// <see cref="EveryEntryOpensWithOnePaletteIconAndABoldOneSentenceHeadline"/>
    /// holds it to, and prose already has a place -- the section preamble, above
    /// the first heading, which the body does render. <i>Both added 2026-09-16.</i>
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnEntryAboveTheFirstGroupAndAParagraphInsideOneAreBothRefused()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-notes-shapes");
        var body = Path.Combine(scratch.Path, "body.md");

        // An entry above the first '### ' heading.
        var loose = await WriteAsync(
            scratch,
            "LOOSE.md",
            Fixture.Replace(
                "### Added",
                "- ✨ **A loose entry nobody grouped.**\n\n### Added",
                StringComparison.Ordinal));

        var looseRun = await RunScriptAsync(NotesScript, "-Path", loose, "-Version", "9.9.9", "-Destination", body);

        await Assert.That(looseRun.ExitCode).IsNotEqualTo(0);
        await Assert.That(looseRun.StandardError).Contains("A loose entry nobody grouped.");
        await Assert.That(looseRun.StandardError).Contains("group heading");

        // Never PowerShell's own words about a null-valued expression, which is
        // what this used to say.
        await Assert.That(looseRun.StandardError.Contains("null-valued", StringComparison.OrdinalIgnoreCase)).IsFalse();

        // A paragraph under a group heading, which used to vanish.
        var prose = await WriteAsync(
            scratch,
            "PROSE.md",
            Fixture.Replace(
                "### Fixed",
                "### Fixed\n\nA paragraph that belongs in the preamble.",
                StringComparison.Ordinal));

        var proseRun = await RunScriptAsync(NotesScript, "-Path", prose, "-Version", "9.9.9", "-Destination", body);

        await Assert.That(proseRun.ExitCode).IsNotEqualTo(0);
        await Assert.That(proseRun.StandardError).Contains("A paragraph that belongs in the preamble.");
        await Assert.That(proseRun.StandardError).Contains("preamble");

        // The positive control on the same call: the unmodified fixture, which
        // carries a preamble AND a second paragraph inside an entry, is still
        // accepted -- so neither refusal is about prose or about blank lines.
        var good = await WriteAsync(scratch, "GOOD.md", Fixture);
        var accepted = await RunScriptAsync(NotesScript, "-Path", good, "-Version", "9.9.9", "-Destination", body);

        await Assert.That(accepted.ExitCode).IsEqualTo(0);
    }

    /// <summary>
    /// A version with no section refuses instead of producing an empty body.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AVersionWithNoSectionRefusesRatherThanWritingAnEmptyBody()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-notes-missing");
        var changelog = await WriteAsync(scratch, "CHANGELOG.md", Fixture);
        var body = Path.Combine(scratch.Path, "body.md");

        var run = await RunScriptAsync(NotesScript, "-Path", changelog, "-Version", "8.8.8", "-Destination", body);

        await Assert.That(run.ExitCode).IsNotEqualTo(0);
        await Assert.That(run.StandardError).Contains("8.8.8");
        await Assert.That(File.Exists(body)).IsFalse();
    }

    /// <summary>
    /// A legend that is not a table is refused, and the refusal says what the
    /// legend is.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The maintainer's instruction of 2026-09-17 was a layout, and a layout
    /// nothing refuses is a preference.</b> <i>"The legend at the bottom of the
    /// release notes that explains the icons is missing newlines. Give it a nice
    /// yet compact layout."</i> The footer legend is read out of the changelog
    /// and not written twice, so the only place the shape can be held is at
    /// the read: a one-paragraph legend now refuses the body instead of being
    /// flattened into one line.
    /// </para>
    /// <para>
    /// <b>Watched red 2026-09-17 against the generator as it stood</b>, which
    /// accepted the paragraph and emitted it as a single line -- which is the
    /// defect the instruction names.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ALegendThatIsNotATableRefusesTheBody()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-notes-legend");

        // The shape this replaced, in a fixture that is otherwise the accepted
        // one -- so the refusal is about the legend and about nothing else.
        var oneLine = Fixture.Replace(
            "| Icon | Meaning | Icon | Meaning |\n|---|---|---|---|\n| ✨ | new capability | 🐛 | fix |",
            "✨ new capability · 🐛 fix",
            StringComparison.Ordinal);

        await Assert.That(oneLine).IsNotEqualTo(Fixture);

        var changelog = await WriteAsync(scratch, "CHANGELOG.md", oneLine);
        var body = Path.Combine(scratch.Path, "body.md");

        var run = await RunScriptAsync(NotesScript, "-Path", changelog, "-Version", "9.9.9", "-Destination", body);

        await Assert.That(run.ExitCode).IsNotEqualTo(0);
        await Assert.That(run.StandardError).Contains("table");
        await Assert.That(File.Exists(body)).IsFalse();

        // The control: the same fixture with the table is accepted, so this
        // refuses a legend and not everything.
        var accepted = await WriteAsync(scratch, "ACCEPTED.md", Fixture);
        var second = Path.Combine(scratch.Path, "accepted.md");

        await Assert.That((await RunScriptAsync(NotesScript, "-Path", accepted, "-Version", "9.9.9", "-Destination", second)).ExitCode)
            .IsEqualTo(0);
    }

    /// <summary>
    /// A changelog written in the shape the generator reads, small enough to
    /// assert the whole output of.
    /// </summary>
    /// <remarks>
    /// It carries the two things a real section has that a naive fixture would
    /// not: a hard-wrapped detail, because the file is wrapped at 80 columns and
    /// a release body is not, and an entry with <b>no</b> detail at all, which
    /// must produce a headline and no empty fold.
    /// </remarks>
    private const string Fixture = """
        # Changelog

        Everything notable, in the house format.

        | Icon | Meaning | Icon | Meaning |
        |---|---|---|---|
        | ✨ | new capability | 🐛 | fix |

        ## [Unreleased]

        ## [9.9.9] - 2026-01-01

        A preamble sentence
        wrapped over two lines.

        ### Added

        - ✨ **A new thing.** It does a thing,
          over two lines.

          And a second paragraph.

        ### Fixed

        - 🐛 **An old thing was wrong.**

        ## [0.0.1] - 2025-12-31

        ### Added

        - ✨ **The first thing.**
        """;

    /// <summary>The same text with LF line endings, whatever the checkout did.</summary>
    /// <remarks>
    /// The generator writes LF because that is what
    /// <c>gh release create --notes-file</c> sends; a raw string literal in this
    /// file carries whatever git checked the source out with, which on this
    /// machine is CRLF. Comparing them without this asserts on
    /// <c>core.autocrlf</c>.
    /// </remarks>
    /// <param name="text">The text.</param>
    /// <returns>It, with LF line endings.</returns>
    private static string Lf(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static async Task<string> WriteAsync(ScratchDirectory scratch, string name, string content)
    {
        var file = Path.Combine(scratch.Path, name);
        await File.WriteAllTextAsync(file, content);

        return file;
    }

    private static async Task<string> HashAsync(string file) =>
        Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(file)));

    /// <summary>How many carriage-return bytes some bytes hold.</summary>
    /// <param name="bytes">The bytes, a file's whole content.</param>
    /// <returns>The count of <c>0x0D</c>.</returns>
    private static int CarriageReturns(byte[] bytes) => bytes.Count(static value => value == (byte)'\r');

    /// <summary>What one run of the release-notes script produced.</summary>
    /// <param name="ExitCode">Its exit code. Non-zero is a refusal.</param>
    /// <param name="StandardOutput">The notes, when it produced any.</param>
    /// <param name="StandardError">The refusal, when it refused.</param>
    private sealed record ScriptRun(int ExitCode, string StandardOutput, string StandardError);

    private static async Task<ScriptRun> RunAsync(string changelog, params string[] arguments) =>
        await RunScriptAsync(Script, [.. new[] { "-Path", changelog }, .. arguments]);

    /// <summary>Runs one of the release-notes scripts and returns what it said.</summary>
    /// <param name="script">The script.</param>
    /// <param name="arguments">Its arguments, in full.</param>
    /// <returns>Its exit code, its stdout and its stderr.</returns>
    private static async Task<ScriptRun> RunScriptAsync(string script, params string[] arguments)
    {
        // PowerShell 7, by name on PATH. Every build script in this repository is pwsh
        // and the snapshot gate already fails the build when it is missing.
        var pwsh = await ChildRunner.RunAsync(
            "pwsh",
            ["-NoProfile", "-NonInteractive", "-File", script, .. arguments],
            RepositoryLayout.Root.FullName,
            TestDefaults.ProcessHang);

        return new ScriptRun(pwsh.ExitCode ?? -1, pwsh.StandardOutput, pwsh.StandardError);
    }

    /// <summary>A changelog list item at the start of a line.</summary>
    [GeneratedRegex(@"(?m)^[ \t]*[-*][ \t]+\S")]
    private static partial Regex EntryLine();

    /// <summary>A section heading, capturing whatever is inside its brackets.</summary>
    [GeneratedRegex(@"(?m)^\#\#[ \t]+\[(?<version>[^\]]+)\]")]
    private static partial Regex VersionHeading();

    /// <summary>
    /// A <b>dated</b> section heading: <c>## [1.0.0] - 2026-09-15</c>.
    /// </summary>
    /// <remarks>
    /// The date is what tells a released section from <c>## [Unreleased]</c>,
    /// which carries none -- so the first match in the file is the newest release
    /// and not the section a stamp is about to fill. A version pattern alone
    /// would work today and would stop working the moment somebody wrote
    /// <c>## [Unreleased]</c> as a version.
    /// </remarks>
    [GeneratedRegex(@"(?m)^\#\#[ \t]+\[(?<version>\d+\.\d+\.\d+(?:-[0-9A-Za-z][0-9A-Za-z.\-]*)?)\][ \t]+-[ \t]+\d{4}-\d{2}-\d{2}[ \t]*$")]
    private static partial Regex DatedHeading();

    /// <summary>
    /// The shape every entry is written in: one icon, a bold headline, and then
    /// whatever the entry has to say.
    /// </summary>
    /// <remarks>
    /// The icon is matched as *whatever is between the dash and the bold run*
    /// and not as an emoji class, so an entry that put a word there fails on
    /// the palette check with the word quoted, which is a better message than a
    /// pattern that simply did not match.
    /// </remarks>
    [GeneratedRegex(@"^-\s+(?<icon>\S+)\s+\*\*(?<headline>.+?)\*\*")]
    private static partial Regex EntryShape();

    /// <summary>
    /// A sentence ending inside a headline: terminal punctuation followed by a
    /// space.
    /// </summary>
    /// <remarks>
    /// <b>A period inside a version number or a filename is not one</b>, because
    /// neither is followed by whitespace -- <c>1.0.0</c>, <c>lock.json</c> and
    /// <c>README.md#status</c> all pass, and they are what a changelog headline
    /// is mostly made of.
    /// </remarks>
    [GeneratedRegex(@"[.!?]\s")]
    private static partial Regex SentenceBreak();

    /// <summary>A run of whitespace, for unwrapping an entry that the file wrapped.</summary>
    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    /// <summary>
    /// No entry's detail opens by restating its own headline.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The shape a wording pass found 103 times in this one file.</b> An
    /// entry is a bold headline and then the whole of what happened; when the
    /// detail opens by saying the headline again in longer words, the reader has
    /// paid for a sentence twice and the second one carries nothing. It reads as
    /// padding because it is padding, and it is the most common tell a generated
    /// changelog has.
    /// </para>
    /// <para>
    /// <b>What is compared is the OPENING, not the whole detail.</b> A detail
    /// that returns to the headline's subject later is a paragraph doing its job;
    /// one that begins with the same four words is a restatement. Both sides are
    /// reduced to lower-case word sequences with emphasis, code spans and
    /// punctuation stripped, so <c>**A tool's own name**</c> and
    /// <c>A tool's own name is</c> compare as the same four words.
    /// </para>
    /// <para>
    /// <b>Four is the budget and it is deliberately generous.</b> An entry about
    /// a named thing legitimately opens with that name, and a two- or three-word
    /// subject shared between a headline and its first sentence is ordinary
    /// English. Five words in a row is somebody saying it twice.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-09-23</b> with a doctored entry whose detail repeats
    /// its headline, and with the shape that must stay green beside it.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task NoEntrysDetailOpensByRestatingItsHeadline()
    {
        var text = await File.ReadAllTextAsync(Changelog);
        var offences = new List<string>();
        var read = 0;

        foreach (var (number, line) in EntryBlocks(text))
        {
            var shaped = EntryShape().Match(line);

            if (!shaped.Success)
            {
                continue;
            }

            read++;
            var shared = SharedOpening(shaped.Groups["headline"].Value, line[(shaped.Index + shaped.Length)..]);

            if (shared > RestatementBudget)
            {
                offences.Add(
                    $"CHANGELOG.md:{number.ToString(CultureInfo.InvariantCulture)}: the detail opens with "
                    + $"{shared.ToString(CultureInfo.InvariantCulture)} of the headline's own words in a row, "
                    + $"which is the headline said twice -- {Excerpt(line)}");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offences)).IsEmpty();

        // The corpus is real: every entry in the file was read.
        await Assert.That(read).IsGreaterThan(200);

        // ⚠️ THE POSITIVE CONTROL. A comparison that stopped comparing would
        // report every entry clean, which is what a clean file looks like.
        await Assert.That(SharedOpening(
            "The packer's own asset list no longer disagrees with what a release publishes.",
            " The packer's own asset list no longer disagrees with what a release publishes, because `vpk` writes it."))
            .IsGreaterThan(RestatementBudget);

        // And the shape that must stay green: a detail that starts somewhere else
        // and reaches the subject in its own time.
        await Assert.That(SharedOpening(
            "The packer's own asset list no longer disagrees with what a release publishes.",
            " `vpk pack` writes that list naming everything it produced, and `vpk upload` uploads every file in it."))
            .IsLessThanOrEqualTo(RestatementBudget);

        // A short shared subject is ordinary English and is not a restatement.
        await Assert.That(SharedOpening("The upload set is data.", " The upload set was a judgement until today."))
            .IsLessThanOrEqualTo(RestatementBudget);
    }

    /// <summary>How many words a detail's opening shares with its headline's.</summary>
    /// <param name="headline">The bold headline, markup and all.</param>
    /// <param name="detail">Everything after it.</param>
    /// <returns>The length of the common opening run.</returns>
    private static int SharedOpening(string headline, string detail)
    {
        var left = Words(headline);
        var right = Words(detail);
        var shared = 0;

        while (shared < left.Count && shared < right.Count
            && string.Equals(left[shared], right[shared], StringComparison.Ordinal))
        {
            shared++;
        }

        return shared;
    }

    /// <summary>One piece of changelog text as case-folded words.</summary>
    /// <remarks>Upper-cased because CA1308 forbids the other direction at error severity; the comparison does not care which.</remarks>
    /// <param name="text">The text, markup and all.</param>
    /// <returns>Its words, in order.</returns>
    private static List<string> Words(string text) =>
    [
        .. WordRun().Matches(text.Replace("`", string.Empty, StringComparison.Ordinal)
                .Replace("*", string.Empty, StringComparison.Ordinal))
            .Select(word => word.Value.ToUpperInvariant()),
    ];

    /// <summary>
    /// How many of a headline's opening words a detail may repeat.
    /// </summary>
    /// <remarks>
    /// Generous on purpose: an entry about a named thing opens with that name,
    /// and a three-word subject shared with the first sentence is ordinary
    /// English. Five in a row is the headline said twice.
    /// </remarks>
    private const int RestatementBudget = 4;

    /// <summary>A run of letters, digits or apostrophes.</summary>
    [GeneratedRegex(@"[A-Za-z0-9']+")]
    private static partial Regex WordRun();

    /// <summary>Three parts and an optional pre-release suffix, with no leading `v`.</summary>
    [GeneratedRegex(@"^\d+\.\d+\.\d+(-[0-9A-Za-z][0-9A-Za-z.\-]*)?$")]
    private static partial Regex BareVersion();
}
