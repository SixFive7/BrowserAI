// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Text.RegularExpressions;

namespace BrowserAI.App.Page;

/// <summary>One version's section of the changelog in the build, without its heading. The changes not yet released have no version.</summary>
internal sealed record ChangelogSection(string? Version, string? Date, string Markdown);

/// <summary>
/// A file that a released section links by a later name, and that the release's tag holds as <see cref="Was"/>.
/// <see cref="On"/> is the last day, <c>yyyy-MM-dd</c>, on which a release still held it so.
/// </summary>
internal sealed record RenamedFile(string Path, string Was, string On);

/// <summary>Where a section's links into the repository open: at one ref, for a release the one of its tag, with the day of that release.</summary>
internal sealed record LinkRef(string Ref, string? Dated)
{
    /// <summary>The name under which this ref holds a file.</summary>
    public string NameOf(string path) =>
        Dated is { } day && ChangelogPageContent.Renamed.FirstOrDefault(renamed => string.Equals(renamed.Path, path, StringComparison.Ordinal) && string.CompareOrdinal(day, renamed.On) <= 0) is { } older
            ? older.Was
            : path;
}

/// <summary>The page that shows the changelog inside the build: the installed version's section, with every other release beside it.</summary>
/// <remarks>
/// <para>
/// A release shows its own section. Any other build shows the unreleased one, because no heading
/// carries its version. Only the Markdown that the changelog uses is read: paragraphs, the entry
/// list, bold, italics, code and links.
/// </para>
/// <para>
/// A link to a file of the repository opens that file on GitHub, at the tag of the section's
/// release, because the section speaks of the files as they were then. What is not yet released
/// opens at the build's ref.
/// </para>
/// </remarks>
internal static partial class ChangelogPageContent
{
    public const string Unreleased = "Unreleased";

    public const string UnreleasedKey = "unreleased";

    /// <summary>What stands in for a code span while the rest of a line is read. No entry writes it.</summary>
    private const string SpanToken = "QzxcodespanzxQ";

    public const string RepositoryFiles = "https://github.com/SixFive7/BrowserAI/blob/";

    /// <summary>The ref for a build that is no release: it has no tag and carries no commit, so its branch.</summary>
    public const string PreReleaseRef = "master";

    /// <summary>
    /// The files that a released section links by another name than its tag has for them. A test holds
    /// the list to git: every link has to open a file of its tag, and every row has to be needed. A file
    /// that is renamed or deleted now needs no row, because a released section keeps the names of its day.
    /// </summary>
    public static IReadOnlyList<RenamedFile> Renamed { get; } =
    [
        new("AGENTS.md", "CLAUDE.md", "2026-09-29"),

        // One day before the move, because the release dated the day of the move was cut after it.
        new("internals/ARCHITECTURE.md", "ARCHITECTURE.md", "2026-12-27"),
        new("internals/DECISIONS.md", "DECISIONS.md", "2026-12-27"),
        new("internals/HAZARDS.md", "HAZARDS.md", "2026-12-27"),
        new("internals/QUESTIONS.md", "QUESTIONS.md", "2026-12-27"),
        new("internals/RELEASING.md", "RELEASING.md", "2026-12-27"),
        new("internals/TESTING.md", "TESTING.md", "2026-12-27"),
        new("internals/evidence/2026-09-17-resume-wedge/README.md", "docs/evidence/2026-09-17-resume-wedge/README.md", "2026-12-27"),
        new("internals/kb/README.md", "kb/README.md", "2026-12-27"),
        new("internals/kb/chromium/profiles.md", "kb/chromium/profiles.md", "2026-12-27"),
        new("internals/kb/mcp/protocol.md", "kb/mcp/protocol.md", "2026-12-27"),
        new("internals/kb/packaging/velopack.md", "kb/packaging/velopack.md", "2026-12-27"),
        new("internals/kb/playwright/configuration.md", "kb/playwright/configuration.md", "2026-12-27"),
        new("internals/kb/playwright/provisioning-and-timings.md", "kb/playwright/provisioning-and-timings.md", "2026-12-27"),
        new("internals/kb/playwright/tools-and-artifacts.md", "kb/playwright/tools-and-artifacts.md", "2026-12-27"),
        new("internals/kb/re-verification.md", "kb/re-verification.md", "2026-12-27"),
        new("internals/kb/toolchain.md", "kb/toolchain.md", "2026-12-27"),
        new("internals/kb/windows/detection.md", "kb/windows/detection.md", "2026-12-27"),
        new("internals/kb/windows/processes.md", "kb/windows/processes.md", "2026-12-27"),
        new("internals/probes/README.md", "docs/probes/README.md", "2026-12-27"),
        new("internals/reviews/2026-08-18-adversarial-locking.md", "docs/reviews/2026-08-18-adversarial-locking.md", "2026-12-27"),
        new("internals/reviews/2026-08-18-adversarial-processes.md", "docs/reviews/2026-08-18-adversarial-processes.md", "2026-12-27"),
        new("internals/reviews/2026-08-24-adversarial-since-the-mode-drop.md", "docs/reviews/2026-08-24-adversarial-since-the-mode-drop.md", "2026-12-27"),
    ];

    /// <summary>The ref a build's links are drawn at: <c>v</c> and its version for a release, <see cref="PreReleaseRef"/> for anything else.</summary>
    public static string RefFor(string version)
    {
        ArgumentNullException.ThrowIfNull(version);

        var plain = version.Split('+')[0];

        return BrowserAI.Hosting.BuildVersion.HasPreReleaseSuffix(plain) ? PreReleaseRef : "v" + plain;
    }

    /// <summary>
    /// The GitHub address of a link's target, or <see langword="null"/> for anything but a relative path
    /// that stays inside this repository. Paths are read from the root, where the changelog is, and an
    /// anchor alone points into the changelog itself.
    /// </summary>
    internal static string? InRepository(string target, LinkRef links)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(links);

        var hash = target.IndexOf('#', StringComparison.Ordinal);
        var path = hash < 0 ? target : target[..hash];
        var anchor = hash < 0 ? string.Empty : target[(hash + 1)..];

        if (path.Contains(':', StringComparison.Ordinal) || path.Contains('?', StringComparison.Ordinal) || path.Contains('\\', StringComparison.Ordinal)
            || path.StartsWith('/', StringComparison.Ordinal) || anchor.Contains('#', StringComparison.Ordinal))
        {
            return null;
        }

        var segments = new List<string>();
        var parts = (path.Length is 0 ? "CHANGELOG.md" : path).Split('/');

        for (var index = 0; index < parts.Length; index++)
        {
            var part = parts[index];

            if (part is "." || (part.Length is 0 && index < parts.Length - 1))
            {
                continue;
            }

            if (part is "..")
            {
                if (segments.Count is 0)
                {
                    return null;
                }

                segments.RemoveAt(segments.Count - 1);
                continue;
            }

            segments.Add(Uri.UnescapeDataString(part));
        }

        if (segments.Count is 0 || segments.All(static segment => segment.Length is 0))
        {
            return null;
        }

        var file = links.NameOf(string.Join('/', segments));

        return RepositoryFiles + Uri.EscapeDataString(links.Ref) + "/" + string.Join('/', file.Split('/').Select(Uri.EscapeDataString))
            + (anchor.Length is 0 ? string.Empty : "#" + Uri.EscapeDataString(Uri.UnescapeDataString(anchor)));
    }

    /// <summary>
    /// The section of a version, or the unreleased one when no heading names that version;
    /// <see langword="null"/> when there is neither. Build metadata after <c>+</c> is ignored.
    /// </summary>
    public static ChangelogSection? SectionFor(string changelog, string version)
    {
        ArgumentNullException.ThrowIfNull(changelog);
        ArgumentNullException.ThrowIfNull(version);

        var plain = version.Split('+')[0];
        ChangelogSection? unreleased = null;

        foreach (var (heading, body) in Sections(changelog))
        {
            if (VersionHeading().Match(heading) is { Success: true } match)
            {
                var named = match.Groups["version"].Value;

                if (string.Equals(named, plain, StringComparison.Ordinal))
                {
                    return new ChangelogSection(named, match.Groups["date"].Success ? match.Groups["date"].Value : null, body);
                }

                if (string.Equals(named, Unreleased, StringComparison.OrdinalIgnoreCase))
                {
                    unreleased = new ChangelogSection(null, null, body);
                }
            }
        }

        return unreleased;
    }

    /// <summary>Every release in the changelog, in its order, with what is not yet released first when that has an entry.</summary>
    public static IReadOnlyList<ChangelogSection> Releases(string changelog)
    {
        ArgumentNullException.ThrowIfNull(changelog);

        var releases = new List<ChangelogSection>();

        foreach (var (heading, body) in Sections(changelog))
        {
            if (VersionHeading().Match(heading) is not { Success: true } match)
            {
                continue;
            }

            var named = match.Groups["version"].Value;

            if (!string.Equals(named, Unreleased, StringComparison.OrdinalIgnoreCase))
            {
                releases.Add(new ChangelogSection(named, match.Groups["date"].Success ? match.Groups["date"].Value : null, body));
            }
            else if (body.Split('\n').Any(static line => line.StartsWith("- ", StringComparison.Ordinal)))
            {
                releases.Add(new ChangelogSection(null, null, body));
            }
        }

        return releases;
    }

    public static string KeyOf(ChangelogSection section)
    {
        ArgumentNullException.ThrowIfNull(section);

        return section.Version ?? UnreleasedKey;
    }

    public static string Render(PageView view)
    {
        ArgumentNullException.ThrowIfNull(view);

        var html = new StringBuilder();
        var installed = view.Facts.Version;
        var installedKey = view.Changelog is { } own ? KeyOf(own) : null;
        var asked = view.Subject is { Length: > 0 } named ? view.Releases.FirstOrDefault(release => string.Equals(KeyOf(release), named, StringComparison.Ordinal)) : null;
        var section = asked ?? view.Changelog;

        switch (section)
        {
            case null:
                return html.Append(PageContent.Crumbs(view.Tab, "What is new"))
                    .Append(PageContent.Title("What is new", $"This build of BrowserAI, {installed}, carries no changelog section for its version."))
                    .ToString();

            case { Version: { } version } released:
                _ = html.Append(PageContent.Crumbs(view.Tab, $"What is new in {version}"))
                    .Append(PageContent.Title(
                        $"What is new in BrowserAI {version}",
                        released.Date is { Length: > 0 } date ? $"Released {date}. Open a line to read more." : "Open a line to read more."));
                break;

            default:
                _ = html.Append(PageContent.Crumbs(view.Tab, "What is new"))
                    .Append(PageContent.Title(
                        "What is new since the last release",
                        string.Equals(installedKey, UnreleasedKey, StringComparison.Ordinal)
                            ? $"This is a development build, {installed}. Below is what the changelog lists as not yet released."
                            : "Below is what the changelog lists as not yet released."));
                break;
        }

        // A tab opened before an update can still ask for the unreleased changes, which are listed only
        // when there are any.
        if (view.Subject is { Length: > 0 } unknown && asked is null)
        {
            _ = string.Equals(unknown, UnreleasedKey, StringComparison.Ordinal)
                ? html.Append("<p class=\"small\">This build's changelog lists nothing as not yet released, so the page shows the installed one.</p>\n")
                : html.Append("<p class=\"small\">This build's changelog holds no release ").Append(PageContent.Text(unknown)).Append(", so the page shows the installed one.</p>\n");
        }

        var links = new LinkRef(RefFor(section.Version ?? installed), section.Version is null ? null : section.Date);

        if (view.Releases.Count < 2)
        {
            _ = html.Append("<div class=\"log-group\">\n");
            AppendBody(html, section.Markdown, links);
            return html.Append("</div>\n").ToString();
        }

        _ = html.Append("<div class=\"log-layout\">\n<nav class=\"releases\" aria-label=\"Every release\"><p class=\"rel-head\">Releases</p>");

        foreach (var release in view.Releases)
        {
            var key = KeyOf(release);
            var current = asked is null ? string.Equals(key, installedKey, StringComparison.Ordinal) : ReferenceEquals(release, asked);

            _ = html.Append("<a id=\"l-release-").Append(PageContent.Text(key)).Append("\" href=\"")
                .Append(PageContent.Route(PageKind.Changelog, view.Tab, "version=" + PageContent.Text(Uri.EscapeDataString(key)))).Append('"')
                .Append(current ? " aria-current=\"page\"" : string.Empty)
                .Append("><b>").Append(PageContent.Text(release.Version ?? "Not yet released")).Append("</b>")
                .Append(release.Date is { Length: > 0 } date ? "<span class=\"small\">" + PageContent.Text(date) + "</span>" : string.Empty)
                .Append(string.Equals(key, installedKey, StringComparison.Ordinal) ? "<span class=\"tag installed\">Installed</span>" : string.Empty)
                .Append("</a>");
        }

        _ = html.Append("</nav>\n<div class=\"log-group\">\n");
        AppendBody(html, section.Markdown, links);
        return html.Append("</div>\n</div>\n").ToString();
    }

    /// <summary>
    /// One section's Markdown as HTML: its group headings, and each entry folded under its headline.
    /// Without <paramref name="links"/>, a link into the repository is shown as its label.
    /// </summary>
    internal static void AppendBody(StringBuilder html, string markdown, LinkRef? links = null)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(markdown);

        var paragraph = new List<string>();
        List<string>? entry = null;
        var entries = 0;
        var inList = false;

        void flushParagraph()
        {
            if (paragraph.Count > 0)
            {
                _ = html.Append("<p>").Append(Inline(string.Join(' ', paragraph), links)).Append("</p>\n");
                paragraph.Clear();
            }
        }

        void flushEntry()
        {
            if (entry is null)
            {
                return;
            }

            AppendEntry(html, entry, ++entries, links);
            entry = null;
        }

        void closeList()
        {
            flushEntry();

            if (inList)
            {
                _ = html.Append("</div>\n");
                inList = false;
            }
        }

        foreach (var raw in markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = raw.TrimEnd();

            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                closeList();
                flushParagraph();
                _ = html.Append("<h2>").Append(Inline(line[4..].Trim(), links)).Append("</h2>\n");
            }
            else if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                flushParagraph();
                flushEntry();

                if (!inList)
                {
                    _ = html.Append("<div class=\"entries\">\n");
                    inList = true;
                }

                entry = [line[2..]];
            }
            else if (entry is not null && (line.Length is 0 || line.StartsWith("  ", StringComparison.Ordinal)))
            {
                entry.Add(line.Length is 0 ? string.Empty : line[2..]);
            }
            else if (line.Length is 0)
            {
                flushParagraph();
            }
            else
            {
                closeList();
                paragraph.Add(line.Trim());
            }
        }

        closeList();
        flushParagraph();
    }

    /// <summary>
    /// Escapes text and then reads the inline Markdown that the changelog uses. Without
    /// <paramref name="links"/>, a link into the repository is shown as its label.
    /// </summary>
    internal static string Inline(string text, LinkRef? links = null)
    {
        ArgumentNullException.ThrowIfNull(text);

        // Code spans first, so that nothing inside one is read as markup. Each is replaced by a token of
        // letters and digits, which escaping leaves alone, and put back last, escaped by itself.
        var spans = new List<string>();
        var marked = CodeSpan().Replace(text, match =>
        {
            spans.Add(match.Groups["code"].Value);
            return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{SpanToken}{spans.Count - 1}{SpanToken}");
        });

        var html = PageContent.Text(marked);

        html = Link().Replace(html, match =>
        {
            var label = match.Groups["label"].Value;
            var target = System.Net.WebUtility.HtmlDecode(match.Groups["target"].Value);

            return target.StartsWith("https://", StringComparison.Ordinal)
                ? $"<a href=\"{PageContent.Text(target)}\" target=\"_blank\" rel=\"noopener noreferrer\">{label}</a>"
                : links is not null && InRepository(target, links) is { } file
                    ? $"<a href=\"{PageContent.Text(file)}\" target=\"_blank\" rel=\"noopener noreferrer\">{label}</a>"
                    : label;
        });
        html = Bold().Replace(html, "<strong>$1</strong>");
        html = Italic().Replace(html, "<em>$1</em>");

        return Placeholder().Replace(html, match => "<code>" + PageContent.Text(spans[int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)]) + "</code>");
    }

    /// <summary>
    /// One entry. Its fold and headline have ids from its place in the section, because the page's script finds
    /// an open fold and the focus back by their ids when a new state is drawn.
    /// </summary>
    private static void AppendEntry(StringBuilder html, List<string> lines, int number, LinkRef? links)
    {
        // The headline is the first paragraph: the icon and the bold sentence.
        var headline = new List<string>();
        var index = 0;

        while (index < lines.Count && lines[index].Length > 0)
        {
            headline.Add(lines[index].Trim());
            index++;
        }

        var first = string.Join(' ', headline);
        var detail = new StringBuilder();

        // What follows the bold sentence in that paragraph becomes the first paragraph of the detail.
        var split = HeadlineAndRest().Match(first);
        var summary = split.Success ? split.Groups["headline"].Value : first;

        if (split.Success && split.Groups["rest"].Value.Trim() is { Length: > 0 } rest)
        {
            _ = detail.Append("<p>").Append(Inline(rest, links)).Append("</p>\n");
        }

        var paragraph = new List<string>();

        for (; index < lines.Count; index++)
        {
            if (lines[index].Length is 0)
            {
                if (paragraph.Count > 0)
                {
                    _ = detail.Append("<p>").Append(Inline(string.Join(' ', paragraph), links)).Append("</p>\n");
                    paragraph.Clear();
                }
            }
            else
            {
                paragraph.Add(lines[index].Trim());
            }
        }

        if (paragraph.Count > 0)
        {
            _ = detail.Append("<p>").Append(Inline(string.Join(' ', paragraph), links)).Append("</p>\n");
        }

        var id = "d-entry-" + number.ToString(System.Globalization.CultureInfo.InvariantCulture);

        _ = detail.Length is 0
            ? html.Append("<p class=\"entry\">").Append(Inline(summary, links)).Append("</p>\n")
            : html.Append("<details class=\"entry\" id=\"").Append(id).Append("\"><summary id=\"").Append(id).Append("-s\">").Append(Inline(summary, links)).Append("</summary>\n").Append(detail).Append("</details>\n");
    }

    private static IEnumerable<(string Heading, string Body)> Sections(string changelog)
    {
        string? heading = null;
        var body = new StringBuilder();

        foreach (var raw in changelog.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (raw.StartsWith("## ", StringComparison.Ordinal))
            {
                if (heading is not null)
                {
                    yield return (heading, body.ToString());
                }

                heading = raw[3..].Trim();
                _ = body.Clear();
            }
            else if (heading is not null)
            {
                _ = body.Append(raw).Append('\n');
            }
        }

        if (heading is not null)
        {
            yield return (heading, body.ToString());
        }
    }

    /// <summary>A section heading's version and date, or <c>[Unreleased]</c>.</summary>
    [GeneratedRegex(@"^\[(?<version>[^\]]+)\]\s*(?:-\s*(?<date>\S+))?$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionHeading();

    /// <summary>An entry's headline: everything up to the end of its bold sentence.</summary>
    [GeneratedRegex(@"^(?<headline>.*?\*\*.+?\*\*)(?<rest>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex HeadlineAndRest();

    [GeneratedRegex(@"`(?<code>[^`]+)`", RegexOptions.CultureInvariant)]
    private static partial Regex CodeSpan();

    [GeneratedRegex(SpanToken + @"(\d+)" + SpanToken, RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"\[(?<label>[^\]]+)\]\((?<target>[^)\s]+)\)", RegexOptions.CultureInvariant)]
    private static partial Regex Link();

    [GeneratedRegex(@"\*\*(.+?)\*\*", RegexOptions.CultureInvariant)]
    private static partial Regex Bold();

    [GeneratedRegex(@"(?<![\*\w])\*(?!\s)(.+?)(?<!\s)\*(?![\*\w])", RegexOptions.CultureInvariant)]
    private static partial Regex Italic();
}
