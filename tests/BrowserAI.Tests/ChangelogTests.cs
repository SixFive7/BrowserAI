// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The changelog keeps the shape the release scripts read, and those scripts refuse what they cannot turn
/// into a release body. They run from here, so that a fault in them shows before a release is cut.
/// </summary>
internal sealed partial class ChangelogTests
{
    private static string Changelog { get; } = Path.Combine(RepositoryLayout.Root.FullName, "CHANGELOG.md");

    private static string Script { get; } = RepositoryLayout.Script("Get-ReleaseNotes.ps1");

    /// <summary>The generator that turns one section into a release body.</summary>
    private static string NotesScript { get; } = RepositoryLayout.Script("New-ReleaseNotes.ps1");

    /// <summary>
    /// Stamping a release empties the unreleased section, so an empty one is right while that release is being
    /// cut and wrong at any other time. Without git there is no exemption, which is the strict side.
    /// </summary>
    [Test]
    public async Task TheChangelogHasAnUnreleasedSectionWithEntriesInIt()
    {
        await Assert.That(File.Exists(Changelog)).IsTrue();

        // The controls run on every run, outside the branches they describe: the tree is in only one of these
        // states at a time, so a control inside a branch would hardly ever run.
        const string Emptied = """
            # Changelog

            ## [Unreleased]

            ## [1.0.0] - 2026-09-15

            - Everything that went into the release.
            """;

        // Stamped, and tagged at that version.
        await Assert.That(IsTheCommitThatEmptiedIt(Emptied, "v1.0.0", codeLandedSince: true)).IsTrue();

        // Untagged, and product or test code has landed since the changelog was last written.
        await Assert.That(IsTheCommitThatEmptiedIt(Emptied, null, codeLandedSince: true)).IsFalse();

        // Untagged, and nothing under src/ or tests/ has landed since: a release between its stamp and its tag.
        await Assert.That(IsTheCommitThatEmptiedIt(Emptied, null, codeLandedSince: false)).IsTrue();

        // Git could not answer: no exemption.
        await Assert.That(IsTheCommitThatEmptiedIt(Emptied, null, codeLandedSince: null)).IsFalse();

        // Tagged at another version than the newest section's: a disagreement, not an exemption.
        await Assert.That(IsTheCommitThatEmptiedIt(Emptied, "v0.9.0", codeLandedSince: true)).IsFalse();

        // The tag needs its leading v; the heading is bare.
        await Assert.That(IsTheCommitThatEmptiedIt(Emptied, "1.0.0", codeLandedSince: true)).IsFalse();

        // No dated section at all is never exempt.
        await Assert.That(IsTheCommitThatEmptiedIt("# Changelog\n\n## [Unreleased]\n", "v1.0.0", codeLandedSince: false)).IsFalse();

        // The tree itself.
        var text = await File.ReadAllTextAsync(Changelog);
        var tag = await GitOracle.TagExactlyAtHeadAsync();
        var landed = await GitOracle.AnythingChangedSinceTheLastCommitTouchingAsync("CHANGELOG.md", "src", "tests");
        var run = await RunAsync(Changelog);

        if (run.ExitCode is 0)
        {
            await Assert.That(EntryLine().Count(run.StandardOutput)).IsGreaterThan(0);

            return;
        }

        // The one accepted refusal: it has to be the refusal about the empty section and no other failure, and
        // the entries have to stand in the section the stamp moved them to.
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
    /// Whether an empty unreleased section is what the release being cut left behind.
    /// </summary>
    /// <remarks>
    /// A release is a stamp, then a test run, then a tag, and the section is empty all that time. The tag
    /// covers only the end of it. Before the tag stands, the question is whether anything under <c>src/</c> or
    /// <c>tests/</c> has changed after the last commit that touched <c>CHANGELOG.md</c>.
    /// </remarks>
    /// <param name="changelog">The changelog's text.</param>
    /// <param name="tagAtHead">The tag exactly at HEAD, or <see langword="null"/>.</param>
    /// <param name="codeLandedSince">
    /// Whether <c>src/</c> or <c>tests/</c> changed after the last commit that touched the changelog, or
    /// <see langword="null"/> when git could not say.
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

    /// <summary>The bare version of the newest dated section, or <see langword="null"/> when there is none.</summary>
    private static string? NewestDatedVersion(string changelog) =>
        DatedHeading().Match(changelog) is { Success: true } heading ? heading.Groups["version"].Value : null;

    /// <summary>The newest dated section's body, up to the next heading, or the empty string.</summary>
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
    /// The icons a changelog entry may open with, in the order the legend lists them. One test holds the
    /// legend to this list; entries are read against the legend.
    /// </summary>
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

    /// <summary>The groups of the Keep a Changelog format, in its fixed order.</summary>
    private static readonly string[] Groups =
    [
        "Added", "Changed", "Deprecated", "Removed", "Fixed", "Security",
    ];

    /// <summary>
    /// The most characters a headline may have, its full stop included. It is chosen for reading, about the
    /// width of one bold line on a release page.
    /// </summary>
    private const int HeadlineBudget = 100;

    /// <summary>
    /// <c>build/release/New-ReleaseNotes.ps1</c> reads this shape and refuses an entry that does not have it. This
    /// test finds such an entry on the day it is written and not on the day of a release.
    /// </summary>
    [Test]
    public async Task EveryEntryOpensWithOnePaletteIconAndABoldOneSentenceHeadline()
    {
        var icons = LegendIcons(await File.ReadAllTextAsync(Changelog));

        await Assert.That(icons).IsNotEmpty();

        var wrong = Malformed(await File.ReadAllTextAsync(Changelog), icons);

        await Assert.That(string.Join(Environment.NewLine, wrong)).IsEmpty();

        // The controls, over text the changelog does not contain.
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

        // The right shape passes, so the five above fail for their own reason.
        await Assert.That(Malformed(
            $"# C\n\n{control}\n## [9.9.9] - 2026-01-01\n\n### Added\n\n- ✨ **A headline of exactly the right shape.** The detail.\n", icons))
            .IsEmpty();
    }

    /// <summary>
    /// The release body carries this legend as the changelog has it. A legend written as one paragraph renders
    /// as one unbroken line in a browser, so it is a table with two icons to a row.
    /// </summary>
    [Test]
    public async Task TheLegendAtTheTopIsATableListingExactlyTheApprovedPalette()
    {
        var text = await File.ReadAllTextAsync(Changelog);

        await Assert.That(string.Join(" | ", LegendPairs(text)))
            .IsEqualTo(string.Join(" | ", Palette.Select(entry => $"{entry.Icon} {entry.Means}")));

        // Two pairs to a row and six rows.
        var rows = LegendTableRows(text);

        await Assert.That(rows.Count).IsEqualTo(6);
        await Assert.That(rows.TrueForAll(row => row.Count is 4)).IsTrue();

        // The controls: a legend in one paragraph is not read.
        var oneLine = "# C\n\n"
            + string.Join(" · ", Palette.Select(entry => $"{entry.Icon} {entry.Means}"))
            + "\n\n## [9.9.9] - 2026-01-01\n";

        await Assert.That(LegendPairs(oneLine)).IsEmpty();
        await Assert.That(LegendTableRows(oneLine)).IsEmpty();

        // A table with the right cells is read, so the two above fail for their own reason.
        var table = "# C\n\n| Icon | Meaning |\n|---|---|\n| ✨ | new capability |\n\n## [9.9.9] - 2026-01-01\n";

        await Assert.That(string.Join(" | ", LegendPairs(table))).IsEqualTo("✨ new capability");
    }

    /// <summary>The legend table's body rows, each split into its cells, or nothing when there is no table.</summary>
    private static List<List<string>> LegendTableRows(string changelog)
    {
        var head = changelog.Replace("\r\n", "\n", StringComparison.Ordinal);
        var firstHeading = head.IndexOf("\n## ", StringComparison.Ordinal);

        if (firstHeading > 0)
        {
            head = head[..firstHeading];
        }

        // The last block before the first version heading of which every line is a table row. A scan line by
        // line would also take prose that mentions pipes.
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
                    // Past the heading row and the delimiter row.
                    .Skip(2)
                    .Select(line => (List<string>)[.. line.Trim('|').Split('|').Select(cell => cell.Trim())]),
            ];
    }

    /// <summary>The legend's pairs in reading order, each an icon, a space and its meaning.</summary>
    private static List<string> LegendPairs(string changelog) =>
    [
        .. LegendTableRows(changelog).SelectMany(row => row
            .Chunk(2)
            .Where(pair => pair.Length is 2 && pair[0].Length > 0)
            .Select(pair => $"{pair[0]} {pair[1]}")),
    ];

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

    [Test]
    public async Task TheNewestReleasedSectionOpensWithAPreamble()
    {
        var text = await File.ReadAllTextAsync(Changelog);

        await Assert.That(Preamble(NewestDatedSection(text))).IsNotEmpty();

        // The control: a section that goes straight into its groups.
        await Assert.That(Preamble("\n\n### Added\n\n- ✨ **A thing.**\n")).IsEmpty();
    }

    /// <summary>
    /// What reaches a release body is each section's preamble, each entry's headline, the legend and the
    /// generator's own text, so only those are read. A code span is exempt, because it quotes something that
    /// exists. The characters are listed one by one as refused: a list of allowed ones would refuse the next
    /// icon.
    /// </summary>
    [Test]
    public async Task NothingThatReachesAReleaseBodyCarriesACharacterAPersonWouldNotType()
    {
        var text = await File.ReadAllTextAsync(Changelog);
        var offences = new List<string>();

        foreach (var (what, body) in ReleaseBodyText(text))
        {
            offences.AddRange(Generated(body).Select(offence => $"CHANGELOG.md {what}: {offence}"));
        }

        // The generator's own text, read from a body it generates: the script holds many strings that never
        // reach a reader.
        using var scratch = await ScratchDirectory.CreateAsync("release-notes-characters");
        var fixture = await WriteAsync(scratch, "CHANGELOG.md", Fixture);
        var generated = Path.Combine(scratch.Path, "body.md");

        var run = await RunScriptAsync(NotesScript, "-Path", fixture, "-Version", "9.9.9", "-Destination", generated);

        await Assert.That(run.ExitCode).IsEqualTo(0).Because(run.Said);

        offences.AddRange(Generated(await File.ReadAllTextAsync(generated))
            .Select(offence => $"the generated body: {offence}"));

        await Assert.That(string.Join(Environment.NewLine, offences)).IsEmpty();

        // The controls: one for each refused character, so that a search that stopped matching fails here.
        foreach (var (character, _) in NotTyped)
        {
            await Assert.That(Generated($"a headline{character}with one in it")).IsNotEmpty();
        }

        // The palette, the arrow, and an ellipsis inside a code span are left alone.
        await Assert.That(Generated(string.Join(" ", Palette.Select(entry => $"{entry.Icon} {entry.Means}")))).IsEmpty();
        await Assert.That(Generated("TUnit moved 1.67.0 → 1.68.4.")).IsEmpty();
        // Built from its code point, so that a sweep of these characters over the source cannot empty this
        // control.
        var ellipsis = ((char)0x2026).ToString();

        await Assert.That(Generated($"reads around a `previously \"{ellipsis}\"` clause")).IsEmpty();
        await Assert.That(Generated($"reads around a previously \"{ellipsis}\" clause")).IsNotEmpty();

        // The scan reads every section and every entry.
        await Assert.That(ReleaseBodyText(text).Count).IsGreaterThan(100);
    }

    /// <summary>The characters a person writing a release note does not type, with what to write in their place.</summary>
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

    /// <summary>Every refused character in a text, named and with the words around it.</summary>
    private static List<string> Generated(string text)
    {
        // A code span is blanked and not removed, so that the excerpt points at the right part of the text.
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

    /// <summary>Every piece of the changelog that reaches a release body, with where it came from.</summary>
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

    /// <summary>The icons the legend lists, in order.</summary>
    private static List<string> LegendIcons(string changelog) =>
        [.. LegendPairs(changelog).Select(pair => pair.Split(' ')[0])];

    /// <summary>Every entry that is not in the shape a release body is generated from, with what is wrong with it.</summary>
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

    /// <summary>
    /// Every entry, joined into one line with its 1-based line number. The file is wrapped at 80 columns, so a
    /// headline often runs over two lines and a scan line by line would find no shape. The generator joins the
    /// lines the same way.
    /// </summary>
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
    private static string Excerpt(string line) =>
        line.Length <= 80 ? line : line[..80] + "...";

    /// <summary>Group headings that repeat, stand out of order, or are not groups of the format.</summary>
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

    /// <summary>The prose a section opens with, before its first group, or the empty string.</summary>
    private static string Preamble(string section)
    {
        var body = section.Replace("\r\n", "\n", StringComparison.Ordinal);
        var firstGroup = body.IndexOf("\n### ", StringComparison.Ordinal);

        return (firstGroup < 0 ? body : body[..firstGroup]).Trim();
    }

    [Test]
    public async Task EveryVersionHeadingIsTheBareVersionRatherThanTheTag()
    {
        // The tag carries the v and the heading does not, because the stamp writes this line from a version
        // without a prefix.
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

        await Assert.That(run.ExitCode).IsEqualTo(1).Because(run.Said);

        // Subheads and prose are not entries, and the message says what to do.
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

        await Assert.That(run.ExitCode).IsEqualTo(0).Because(run.Said);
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

        await Assert.That(stamped.ExitCode).IsEqualTo(0).Because(stamped.Said);

        // The heading is inserted below the unreleased one and nothing is moved, so no entry can be lost.
        var after = (await File.ReadAllTextAsync(file)).ReplaceLineEndings("\n");

        await Assert.That(after).Contains("## [Unreleased]\n\n## [0.2.0] - 2026-08-16\n\n- The one entry.");
        await Assert.That(after).Contains("## [0.1.0] - 2026-08-16");

        // The next release is refused until somebody writes down what changed.
        var next = await RunAsync(file);

        await Assert.That(next.ExitCode).IsEqualTo(1).Because(next.Said);
        await Assert.That(next.StandardError).Contains("no entries under");
    }

    /// <summary>
    /// A stamp that is committed is taken back with <c>git revert</c>. After that the same version is stamped again with
    /// another day, and every entry is still there once.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task AStampThatIsRevertedCanBeMadeAgainOnAnotherDay()
    {
        await SuiteEnvironment.RequireGitAsync();

        const string Unstamped = "# Changelog\n\n## [Unreleased]\n\n- The one entry.\n\n## [0.1.0] - 2026-08-16\n\n- The first one.\n";

        using var scratch = await ScratchDirectory.CreateAsync("changelog-stamp-again");
        var file = await WriteAsync(scratch, "CHANGELOG.md", Unstamped);

        _ = await gitAsync("init", "-q", ".");
        _ = await gitAsync("config", "user.email", "suite@invalid");
        _ = await gitAsync("config", "user.name", "suite");
        _ = await gitAsync("config", "commit.gpgsign", "false");
        _ = await gitAsync("config", "core.autocrlf", "false");
        _ = await gitAsync("add", "CHANGELOG.md");
        _ = await gitAsync("commit", "-q", "-m", "the changelog");

        await stampAsync("2026-08-17");

        _ = await gitAsync("commit", "-q", "-a", "-m", "the stamp");
        _ = await gitAsync("tag", "v0.2.0");

        // Without taking it back there is nothing to stamp.
        var second = await RunAsync(file, "-StampVersion", "0.2.0", "-Date", "2026-08-18");

        await Assert.That(second.ExitCode).IsEqualTo(1).Because(second.Said);

        _ = await gitAsync("revert", "--no-edit", "v0.2.0");

        await Assert.That(await File.ReadAllTextAsync(file)).IsEqualTo(Unstamped);

        await stampAsync("2026-08-18");

        await Assert.That(await File.ReadAllTextAsync(file)).IsEqualTo(Unstamped.Replace("## [Unreleased]\n", "## [Unreleased]\n\n## [0.2.0] - 2026-08-18\n", StringComparison.Ordinal));

        async Task stampAsync(string day)
        {
            var stamp = await RunAsync(file, "-StampVersion", "0.2.0", "-Date", day);

            await Assert.That(stamp.ExitCode).IsEqualTo(0).Because(stamp.Said);
        }

        async Task<string> gitAsync(params string[] arguments)
        {
            var (exitCode, output) = await RunGitAsync(scratch.Path, arguments);

            await Assert.That(exitCode).IsEqualTo(0).Because($"git {string.Join(' ', arguments)}: {output}");

            return output;
        }
    }

    /// <summary>
    /// <c>CHANGELOG.md</c> is an LF file by <c>.gitattributes</c>, and BrowserAI compiles it in for the What is
    /// new page. A carriage return the stamp wrote would leave with the commit, so the build would carry
    /// another changelog than the committed one. The bytes are read, because <c>ReplaceLineEndings</c> hides
    /// the difference.
    /// </summary>
    [Test]
    public async Task TheStampWritesLineFeedsAndNoCarriageReturn()
    {
        // Every line end is spelled out, so the fixture does not depend on how the checkout wrote this file.
        const string Unstamped = "# Changelog\n\n## [Unreleased]\n\n- The one entry.\n\n## [0.1.0] - 2026-08-16\n\n- The first one.\n";
        const string Stamped = "# Changelog\n\n## [Unreleased]\n\n## [0.2.0] - 2026-08-16\n\n- The one entry.\n\n## [0.1.0] - 2026-08-16\n\n- The first one.\n";

        using var scratch = await ScratchDirectory.CreateAsync("changelog-stamp-lf");
        var file = await WriteAsync(scratch, "stamp.md", Unstamped);

        // The control: the count finds a carriage return where one is.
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

        // vpk refuses a version of four parts.
        var fourPart = await RunAsync(file, "-StampVersion", "1.2.3.4");

        await Assert.That(fourPart.ExitCode).IsEqualTo(1).Because(fourPart.Said);
        await Assert.That(fourPart.StandardError).Contains("four-part");

        // This version means that no git tag was found, so the binary does not know what it is.
        var noTag = await RunAsync(file, "-StampVersion", "0.0.0-alpha.0.5");

        await Assert.That(noTag.ExitCode).IsEqualTo(1).Because(noTag.Said);
        await Assert.That(noTag.StandardError).Contains("derived from no git tag");

        // A refusal leaves the file as it was, so that somebody can still fix it.
        await Assert.That(await HashAsync(file)).IsEqualTo(before);
    }

    /// <summary>
    /// The ranges are line numbers in the whole file and not in the section, because that is what a link
    /// resolves. The first entry's range proves that a blank line inside an entry is kept and the one after it
    /// is not. The body is compared whole, because what goes wrong here is its shape.
    /// </summary>
    [Test]
    public async Task AVersionSectionBecomesHeadlinesEachLinkedToItsOwnLineRange()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-notes");
        var changelog = await WriteAsync(scratch, "CHANGELOG.md", Fixture);
        var body = Path.Combine(scratch.Path, "body.md");

        var run = await RunScriptAsync(NotesScript, "-Path", changelog, "-Version", "9.9.9", "-Destination", body);

        await Assert.That(run.ExitCode).IsEqualTo(0).Because(run.Said);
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
    /// GitHub refuses a release body over 125,000 characters. A small limit drives the fallback through the
    /// same code; <c>internals/facts/toolchain.md</c> says how to check GitHub's number again.
    /// </summary>
    [Test]
    public async Task ABodyThatDoesNotFitFallsBackToHeadlinesAndSaysSo()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-notes-limit");
        var changelog = await WriteAsync(scratch, "CHANGELOG.md", Fixture);
        var body = Path.Combine(scratch.Path, "body.md");

        var run = await RunScriptAsync(NotesScript, "-Path", changelog, "-Version", "9.9.9", "-Destination", body, "-Limit", "400");

        await Assert.That(run.ExitCode).IsEqualTo(0).Because(run.Said);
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

        // Neither the detail nor a link to it is in the body, and that is why the script says which shape it made.
        await Assert.That(await File.ReadAllTextAsync(body)).DoesNotContain("second paragraph");
        await Assert.That(await File.ReadAllTextAsync(body)).DoesNotContain("read more");
        await Assert.That(await File.ReadAllTextAsync(body)).DoesNotContain("plain=1");

        // Headlines that are too long as well are refused, and what stands at the destination stays.
        var before = await File.ReadAllTextAsync(body);
        var tooLong = await RunScriptAsync(NotesScript, "-Path", changelog, "-Version", "9.9.9", "-Destination", body, "-Limit", "100");

        await Assert.That(tooLong.ExitCode).IsNotEqualTo(0).Because(tooLong.StandardOutput);
        await Assert.That(tooLong.StandardError).Contains($"is {before.Length} characters with the headlines alone, and 100 is the limit").Because(tooLong.StandardError);
        await Assert.That(await File.ReadAllTextAsync(body)).IsEqualTo(before);
    }

    /// <summary>
    /// A <c>read more</c> link is a line range in the tagged file. Made from another changelog it still
    /// resolves, and highlights the wrong lines on a page that is already published.
    /// </summary>
    [Test]
    public async Task ABodyIsGeneratedOnlyFromTheChangelogTheTagCarries()
    {
        await SuiteEnvironment.RequireGitAsync();

        using var scratch = await ScratchDirectory.CreateAsync("release-notes-tag");

        // A repository of its own, nested under the ignored scratch root: git takes the innermost one.
        var repository = Directory.CreateDirectory(Path.Combine(scratch.Path, "repo")).FullName;
        var changelog = Path.Combine(repository, "CHANGELOG.md");
        var body = Path.Combine(scratch.Path, "body.md");

        await File.WriteAllTextAsync(changelog, Lf(Fixture));

        _ = await GitAsync(repository, "init", "-q", ".");
        _ = await GitAsync(repository, "add", "CHANGELOG.md");
        _ = await GitAsync(repository, "-c", "user.email=suite@invalid", "-c", "user.name=suite", "commit", "-q", "-m", "the changelog");
        _ = await GitAsync(repository, "tag", "v9.9.9");

        var head = (await GitAsync(repository, "rev-parse", "HEAD")).Trim();

        // Committed and tagged at HEAD: the state a release is cut in.
        var tagged = await RunScriptAsync(NotesScript, "-Path", changelog, "-Version", "9.9.9", "-Destination", body);

        await Assert.That(tagged.ExitCode).IsEqualTo(0).Because(tagged.Said);
        await Assert.That(tagged.StandardOutput).Contains("at v9.9.9");
        await Assert.That(tagged.StandardOutput).Contains(head);

        // The changelog edited after the commit.
        await File.AppendAllTextAsync(changelog, "\nA line nobody committed.\n");

        var edited = await RunScriptAsync(NotesScript, "-Path", changelog, "-Version", "9.9.9", "-Destination", body);

        await Assert.That(edited.ExitCode).IsEqualTo(1).Because(edited.Said);
        await Assert.That(edited.StandardError).Contains("differs from HEAD");
        await Assert.That(edited.StandardError).Contains(head);
        await Assert.That(edited.StandardError).Contains("is at " + head);

        // The tag left behind on an older commit.
        _ = await GitAsync(repository, "checkout", "-q", "--", "CHANGELOG.md");
        await File.AppendAllTextAsync(changelog, "\nA line that was committed.\n");
        _ = await GitAsync(repository, "add", "CHANGELOG.md");
        _ = await GitAsync(repository, "-c", "user.email=suite@invalid", "-c", "user.name=suite", "commit", "-q", "-m", "one more");

        var moved = (await GitAsync(repository, "rev-parse", "HEAD")).Trim();
        var behind = await RunScriptAsync(NotesScript, "-Path", changelog, "-Version", "9.9.9", "-Destination", body);

        await Assert.That(behind.ExitCode).IsEqualTo(1).Because(behind.Said);
        await Assert.That(behind.StandardError).Contains(head);
        await Assert.That(behind.StandardError).Contains(moved);
        await Assert.That(behind.StandardError).Contains("Move the tag");
        await Assert.That(behind.StandardError).Contains("only when it was never pushed");

        // The control: a changelog git knows nothing about is accepted, so the script does not refuse everything.
        var loose = Path.Combine(scratch.Path, "CHANGELOG.md");

        await File.WriteAllTextAsync(loose, Lf(Fixture));

        var unpinned = await RunScriptAsync(NotesScript, "-Path", loose, "-Version", "9.9.9", "-Destination", body);

        await Assert.That(unpinned.ExitCode).IsEqualTo(0).Because(unpinned.Said);
        await Assert.That(unpinned.StandardOutput).Contains("pins these line numbers to a tag");
    }

    /// <summary>
    /// Runs git in the given directory for a step that has to succeed, and returns what it said. A step that git refused
    /// would show later as a wrong body.
    /// </summary>
    private static async Task<string> GitAsync(string directory, params string[] arguments)
    {
        var (exitCode, output) = await RunGitAsync(directory, arguments);

        await Assert.That(exitCode).IsEqualTo(0).Because($"git {string.Join(' ', arguments)} said: {output}");

        return output;
    }

    /// <summary>
    /// Runs git in the given directory and returns its exit code and what it said. <see cref="GitOracle"/> always
    /// asks this repository.
    /// </summary>
    private static async Task<(int ExitCode, string Output)> RunGitAsync(string directory, params string[] arguments)
    {
        var git = await ChildRunner.RunAsync("git", ["-C", directory, .. arguments], directory, TestDefaults.ProcessHang);

        return (git.ExitCode ?? -1, git.StandardOutput + git.StandardError);
    }

    /// <summary>
    /// The generator is PowerShell and <see cref="MarkdownAnchor.Slug"/> is C#, so the rule for an anchor stands
    /// twice. The headings here carry what tells such rules apart: dots, dashes between spaces, a code span and
    /// an underscore, which GitHub keeps.
    /// </summary>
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

        await Assert.That(run.ExitCode).IsEqualTo(0).Because(run.Said);

        var expected = MarkdownAnchor.Slug(heading["## ".Length..]);

        await Assert.That(await File.ReadAllTextAsync(body))
            .Contains($"/blob/v{version}/CHANGELOG.md#{expected})");
    }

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

        await Assert.That(run.ExitCode).IsNotEqualTo(0).Because(run.Said);
        await Assert.That(run.StandardError).Contains("An entry nobody gave a headline.");

        // The control: the unchanged fixture is accepted.
        var good = await WriteAsync(scratch, "GOOD.md", Fixture);
        var accepted = await RunScriptAsync(NotesScript, "-Path", good, "-Version", "9.9.9", "-Destination", body);

        await Assert.That(accepted.ExitCode).IsEqualTo(0).Because(accepted.Said);
    }

    /// <summary>
    /// A release body has no place for either one. Left to itself the script would fail on a null value for the
    /// first and drop the second without a word.
    /// </summary>
    [Test]
    public async Task AnEntryAboveTheFirstGroupAndAParagraphInsideOneAreBothRefused()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-notes-shapes");
        var body = Path.Combine(scratch.Path, "body.md");

        // An entry above the first group heading.
        var loose = await WriteAsync(
            scratch,
            "LOOSE.md",
            Fixture.Replace(
                "### Added",
                "- ✨ **A loose entry nobody grouped.**\n\n### Added",
                StringComparison.Ordinal));

        var looseRun = await RunScriptAsync(NotesScript, "-Path", loose, "-Version", "9.9.9", "-Destination", body);

        await Assert.That(looseRun.ExitCode).IsNotEqualTo(0).Because(looseRun.Said);
        await Assert.That(looseRun.StandardError).Contains("A loose entry nobody grouped.");
        await Assert.That(looseRun.StandardError).Contains("group heading");

        // The script's own words, and not PowerShell's about a null-valued expression.
        await Assert.That(looseRun.StandardError.Contains("null-valued", StringComparison.OrdinalIgnoreCase)).IsFalse();

        // A paragraph under a group heading.
        var prose = await WriteAsync(
            scratch,
            "PROSE.md",
            Fixture.Replace(
                "### Fixed",
                "### Fixed\n\nA paragraph that belongs in the preamble.",
                StringComparison.Ordinal));

        var proseRun = await RunScriptAsync(NotesScript, "-Path", prose, "-Version", "9.9.9", "-Destination", body);

        await Assert.That(proseRun.ExitCode).IsNotEqualTo(0).Because(proseRun.Said);
        await Assert.That(proseRun.StandardError).Contains("A paragraph that belongs in the preamble.");
        await Assert.That(proseRun.StandardError).Contains("preamble");

        // The same paragraph after an entry, with and without a blank line between the two.
        foreach (var gap in (string[])["\n", "\n\n"])
        {
            var after = await WriteAsync(
                scratch,
                "AFTER.md",
                Lf(Fixture).Replace(
                    "- 🐛 **An old thing was wrong.**",
                    $"- 🐛 **An old thing was wrong.**{gap}A paragraph that is no part of the entry.",
                    StringComparison.Ordinal));

            var afterRun = await RunScriptAsync(NotesScript, "-Path", after, "-Version", "9.9.9", "-Destination", body);

            await Assert.That(afterRun.ExitCode).IsNotEqualTo(0);
            await Assert.That(afterRun.StandardError).Contains("A paragraph that is no part of the entry.");
        }

        // The control: the unchanged fixture has a preamble and an entry with a second paragraph, and is
        // accepted.
        var good = await WriteAsync(scratch, "GOOD.md", Fixture);
        var accepted = await RunScriptAsync(NotesScript, "-Path", good, "-Version", "9.9.9", "-Destination", body);

        await Assert.That(accepted.ExitCode).IsEqualTo(0).Because(accepted.Said);
    }

    [Test]
    public async Task AVersionWithNoSectionRefusesRatherThanWritingAnEmptyBody()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-notes-missing");
        var changelog = await WriteAsync(scratch, "CHANGELOG.md", Fixture);
        var body = Path.Combine(scratch.Path, "body.md");

        var run = await RunScriptAsync(NotesScript, "-Path", changelog, "-Version", "8.8.8", "-Destination", body);

        await Assert.That(run.ExitCode).IsNotEqualTo(0).Because(run.Said);
        await Assert.That(run.StandardError).Contains("8.8.8");
        await Assert.That(File.Exists(body)).IsFalse();
    }

    [Test]
    public async Task ALegendThatIsNotATableRefusesTheBody()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-notes-legend");

        // A legend in one paragraph, in a fixture that is otherwise the accepted one.
        var oneLine = Fixture.Replace(
            "| Icon | Meaning | Icon | Meaning |\n|---|---|---|---|\n| ✨ | new capability | 🐛 | fix |",
            "✨ new capability · 🐛 fix",
            StringComparison.Ordinal);

        await Assert.That(oneLine).IsNotEqualTo(Fixture);

        var changelog = await WriteAsync(scratch, "CHANGELOG.md", oneLine);
        var body = Path.Combine(scratch.Path, "body.md");

        var run = await RunScriptAsync(NotesScript, "-Path", changelog, "-Version", "9.9.9", "-Destination", body);

        await Assert.That(run.ExitCode).IsNotEqualTo(0).Because(run.Said);
        await Assert.That(run.StandardError).Contains("table");
        await Assert.That(File.Exists(body)).IsFalse();

        // The control: the same fixture with the table is accepted.
        var accepted = await WriteAsync(scratch, "ACCEPTED.md", Fixture);
        var second = Path.Combine(scratch.Path, "accepted.md");

        await Assert.That((await RunScriptAsync(NotesScript, "-Path", accepted, "-Version", "9.9.9", "-Destination", second)).ExitCode)
            .IsEqualTo(0);
    }

    /// <summary>
    /// A changelog in the shape the generator reads. One entry has a detail wrapped over lines and a second
    /// paragraph, and one has no detail at all.
    /// </summary>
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

    /// <summary>
    /// The text with LF line ends. A raw string in this file has the line ends of the checkout, and the
    /// generator always writes LF.
    /// </summary>
    private static string Lf(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static async Task<string> WriteAsync(ScratchDirectory scratch, string name, string content)
    {
        var file = Path.Combine(scratch.Path, name);
        await File.WriteAllTextAsync(file, content);

        return file;
    }

    private static async Task<string> HashAsync(string file) =>
        Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(file)));

    /// <summary>How many carriage-return bytes there are.</summary>
    private static int CarriageReturns(byte[] bytes) => bytes.Count(static value => value == (byte)'\r');

    private static async Task<ScriptRun> RunAsync(string changelog, params string[] arguments) =>
        await RunScriptAsync(Script, [.. new[] { "-Path", changelog }, .. arguments]);

    /// <summary>
    /// Runs one of the release-notes scripts, in the PowerShell that all tests of scripts share. An exit code
    /// other than zero is a refusal.
    /// </summary>
    private static Task<ScriptRun> RunScriptAsync(string script, params string[] arguments) =>
        ScriptShell.RunAsync(script, arguments);

    /// <summary>A changelog list item at the start of a line.</summary>
    [GeneratedRegex(@"(?m)^[ \t]*[-*][ \t]+\S")]
    private static partial Regex EntryLine();

    /// <summary>A section heading, capturing what is inside its brackets.</summary>
    [GeneratedRegex(@"(?m)^\#\#[ \t]+\[(?<version>[^\]]+)\]")]
    private static partial Regex VersionHeading();

    /// <summary>
    /// A dated section heading, such as <c>## [1.0.0] - 2026-09-15</c>. The date tells a released section from
    /// <c>## [Unreleased]</c>, so the first match is the newest release.
    /// </summary>
    [GeneratedRegex(@"(?m)^\#\#[ \t]+\[(?<version>\d+\.\d+\.\d+(?:-[0-9A-Za-z][0-9A-Za-z.\-]*)?)\][ \t]+-[ \t]+\d{4}-\d{2}-\d{2}[ \t]*$")]
    private static partial Regex DatedHeading();

    /// <summary>
    /// An entry: an icon, a bold headline, and what the entry has to say. The icon matches any word, so that an
    /// entry with a wrong one fails on the palette with that word quoted.
    /// </summary>
    [GeneratedRegex(@"^-\s+(?<icon>\S+)\s+\*\*(?<headline>.+?)\*\*")]
    private static partial Regex EntryShape();

    /// <summary>
    /// The end of a sentence inside a headline. A full stop in a version or a file name has no space after it.
    /// </summary>
    [GeneratedRegex(@"[.!?]\s")]
    private static partial Regex SentenceBreak();

    /// <summary>A run of whitespace, for unwrapping an entry.</summary>
    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    /// <summary>
    /// Only the opening is compared: a detail may return to the headline's subject later. Both sides are read as
    /// words, without emphasis, code spans or punctuation.
    /// </summary>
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

        // The scan read the entries of the file.
        await Assert.That(read).IsGreaterThan(100);

        // The control: a restatement is found.
        await Assert.That(SharedOpening(
            "The packer's own asset list no longer disagrees with what a release publishes.",
            " The packer's own asset list no longer disagrees with what a release publishes, because `vpk` writes it."))
            .IsGreaterThan(RestatementBudget);

        // A detail that starts somewhere else and reaches the subject later passes.
        await Assert.That(SharedOpening(
            "The packer's own asset list no longer disagrees with what a release publishes.",
            " `vpk pack` writes that list naming everything it produced, and `vpk upload` uploads every file in it."))
            .IsLessThanOrEqualTo(RestatementBudget);

        // A short shared subject is ordinary English.
        await Assert.That(SharedOpening("The upload set is data.", " The upload set was a judgement until today."))
            .IsLessThanOrEqualTo(RestatementBudget);
    }

    /// <summary>How many opening words a detail shares with its headline.</summary>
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

    /// <summary>The words of a text, all in one case. Upper case, because CA1308 refuses the other.</summary>
    private static List<string> Words(string text) =>
    [
        .. WordRun().Matches(text.Replace("`", string.Empty, StringComparison.Ordinal)
                .Replace("*", string.Empty, StringComparison.Ordinal))
            .Select(word => word.Value.ToUpperInvariant()),
    ];

    /// <summary>
    /// How many of a headline's opening words a detail may repeat: an entry about a named thing opens with that
    /// name.
    /// </summary>
    private const int RestatementBudget = 4;

    /// <summary>A run of letters, digits or apostrophes.</summary>
    [GeneratedRegex(@"[A-Za-z0-9']+")]
    private static partial Regex WordRun();

    /// <summary>Three parts and an optional pre-release suffix, with no leading <c>v</c>.</summary>
    [GeneratedRegex(@"^\d+\.\d+\.\d+(-[0-9A-Za-z][0-9A-Za-z.\-]*)?$")]
    private static partial Regex BareVersion();
}
