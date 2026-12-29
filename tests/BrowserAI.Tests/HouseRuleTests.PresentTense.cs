// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.RegularExpressions;

namespace BrowserAI.Tests;

/// <summary>
/// The house rule on time: comments and documents say what is true now, and git keeps the history.
/// </summary>
internal sealed partial class HouseRuleTests
{
    private const string Months = "January|February|March|April|May|June|July|August|September|October|November|December";

    /// <summary>What tells that a text looks back, and what a reader of the failure does about it.</summary>
    private static (Regex Sign, string Says)[] LooksBack { get; } =
    [
        (IsoDay(), "a date"),
        (WrittenDay(), "a date"),
        (HistoryWord(), "a word that tells history or who decided"),
    ];

    /// <summary>
    /// The signs for one file. A user has one version and need not know since when something is so. The
    /// page about updates is the one that speaks of two.
    /// </summary>
    private static (Regex Sign, string Says)[] LooksBackIn(string name) =>
        name.StartsWith("docs/", StringComparison.Ordinal) && name is not "docs/guide/updates.md"
            ? [.. LooksBack, (SinceAVersion(), "since which version it is so")]
            : LooksBack;

    [Test]
    public async Task NoCommentOrDocumentTellsItsHistory()
    {
        var offences = new List<string>();
        var scanned = 0;

        foreach (var file in RepositoryLayout.AllFiles)
        {
            var name = Relative(file).Replace('\\', '/');

            if (!SaysWhatIsTrueNow(name) || await IsBinaryAsync(file))
            {
                continue;
            }

            scanned++;
            offences.AddRange(HistoryIn(name, await File.ReadAllTextAsync(file.FullName)));
        }

        await Assert.That(string.Join(Environment.NewLine, offences)).IsEmpty()
            .Because("a comment or document says what is true now and why; git keeps the history");
        await Assert.That(scanned).IsGreaterThan(300);
    }

    [Test]
    [Arguments("a.md", "Checked 2026-10-03 with version 2.")]
    [Arguments("a.md", "It works since 3 October 2026.")]
    [Arguments("a.md", "It works since October 3, 2026.")]
    [Arguments("a.md", "It works since October 2026.")]
    [Arguments("a.md", "The limit is 5 seconds, previously 3.")]
    [Arguments("a.md", "Corrected: the limit is 5 seconds.")]
    [Arguments("a.cs", "// The maintainer chose this.")]
    [Arguments("a.cs", "/// <summary>Added 2026-10-03.</summary>")]
    [Arguments("a.ps1", "# Added 2026-10-03.")]
    [Arguments("a.csproj", "<!-- Added 2026-10-03. -->")]
    [Arguments("a.json", "{ \"note\": \"looked at on 2026-10-03\" }")]
    [Arguments("docs/guide/a.md", "Since version 2.1.0 BrowserAI reminds it.")]
    public async Task ATextThatLooksBackIsFound(string name, string text) =>
        await Assert.That(HistoryIn(name, text).Count).IsEqualTo(1);

    [Test]
    [Arguments("a.md", "Playwright 1.67.0-alpha-2026-12-17 brings it.")]
    [Arguments("a.md", "The tag `records-2026-10-03` holds it.")]
    [Arguments("a.cs", "// The app opens at 2026-07-28.")]
    [Arguments("a.md", "It may take 5 seconds, and in May too.")]
    [Arguments("a.md", "- **Holds for:** GitHub's REST API, December 2026")]
    [Arguments("a.cs", "var day = \"2026-10-03\";")]
    [Arguments("a.cs", "/// <summary>A day is written as <c>2026-10-03</c>.</summary>")]
    [Arguments("a.json", "{ \"date\": \"2026-10-03\" }")]
    [Arguments("docs/guide/updates.md", "Since version 2.1.0 there is a switch.")]
    [Arguments("internals/a.md", "Codex does so since version 0.160.")]
    public async Task AVersionAnExampleAndADateThatAProgramReadsPass(string name, string text) =>
        await Assert.That(string.Join(Environment.NewLine, HistoryIn(name, text))).IsEmpty();

    [Test]
    public async Task NoClaimInTheTreeIsMarkedAssumed()
    {
        const string Marker = "[ASSUM" + "ED]";
        var offences = new List<string>();

        foreach (var file in RepositoryLayout.AllFiles)
        {
            var name = Relative(file).Replace('\\', '/');

            if (!IsSwept(name) || await IsBinaryAsync(file))
            {
                continue;
            }

            if (CodeSpan().Replace(await File.ReadAllTextAsync(file.FullName), string.Empty).Contains(Marker, StringComparison.Ordinal))
            {
                offences.Add(name);
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offences)).IsEmpty()
            .Because("a claim marked as assumed is checked, given its source, or taken out before the change is done");
        await Assert.That(CodeSpan().Replace($"It holds 5 rows. {Marker}", string.Empty)).Contains(Marker);
    }

    /// <summary>
    /// Whether a file is held to the rule. The changelog is a history by nature, a licence is
    /// somebody's text, a snapshot is another program's output, a lock file is written by a tool, and the
    /// record of a release holds the files as they were that day.
    /// </summary>
    private static bool SaysWhatIsTrueNow(string name) =>
        IsSwept(name)
        && !RepositoryLayout.Changelogs.Contains(name, StringComparer.Ordinal)
        && !name.StartsWith("upstream/snapshots/", StringComparison.Ordinal)
        && !name.StartsWith("internals/releases/", StringComparison.Ordinal)
        && !name.EndsWith("packages.lock.json", StringComparison.Ordinal)
        && !name.EndsWith("package-lock.json", StringComparison.Ordinal);

    private static List<string> HistoryIn(string name, string text)
    {
        var suffix = Path.GetExtension(name);
        var body = Harness.Commentary.Of(text, suffix);

        body = suffix is ".json" ? WholeValueDay().Replace(body, "\"\"") : FencedBlock().Replace(body, string.Empty);
        body = CodeSpan().Replace(body, "``");
        body = DocElement().Replace(body, "<c/>");
        body = CheckedWith().Replace(body, string.Empty);

        return
        [
            .. from sign in LooksBackIn(name)
               from Match hit in sign.Sign.Matches(body)
               select string.Create(CultureInfo.InvariantCulture, $"{name}: {sign.Says}, '{hit.Value}' -- {Excerpt(body, hit.Index)}"),
        ];
    }

    /// <summary>
    /// A day as programs write it. Inside a version number it stands behind a hyphen, and the five that
    /// are let through are the names of MCP's revisions.
    /// </summary>
    [GeneratedRegex(@"(?<![\w.\-])(?!2024-11-05|2025-03-26|2025-06-18|2025-11-25|2026-07-28)20\d\d-\d\d-\d\d")]
    private static partial Regex IsoDay();

    [GeneratedRegex(@"\b(?:\d{1,2} (?:" + Months + @")\b|(?:" + Months + @") (?:\d{1,2}, )?20\d\d\b)")]
    private static partial Regex WrittenDay();

    [GeneratedRegex(@"(?i:\b(?:previously|corrected|the maintainer)\b)")]
    private static partial Regex HistoryWord();

    [GeneratedRegex(@"(?i:\b(?:since|as of) version \d)")]
    private static partial Regex SinceAVersion();

    /// <summary>The line of a fact that says what it was checked with. An online service has no version, so its line has the month.</summary>
    [GeneratedRegex(@"^- \*\*Holds for:\*\*.*$", RegexOptions.Multiline)]
    private static partial Regex CheckedWith();

    /// <summary>A JSON value that is a date and nothing else, which some program reads.</summary>
    [GeneratedRegex("\"20\\d\\d-\\d\\d-\\d\\d(?:T[^\"]*)?\"")]
    private static partial Regex WholeValueDay();
}
