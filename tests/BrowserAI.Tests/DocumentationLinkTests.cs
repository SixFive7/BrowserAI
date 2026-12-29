// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.RegularExpressions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// Every relative Markdown link in the repository leads to a file that exists, and to a heading that
/// exists where it names one: in the documents, in the scripts and in the comments of the code.
/// </summary>
/// <remarks>
/// <para>
/// The scan reads the raw text of a file. <see cref="RepositoryLayout.ReadCodeAsync"/> leaves comments
/// out, and in code a link stands in a comment and nowhere else.
/// </para>
/// <para>
/// The sections of released versions in the changelog are left out. Their links are right at the tag
/// of the release, which is where the page of the program sends a reader.
/// </para>
/// </remarks>
internal sealed partial class DocumentationLinkTests
{
    private const char Bang = '!';
    private const char Quote = '"';

    /// <summary>
    /// The kinds of file that a page shows or offers and that hold no text. They stand under
    /// <c>assets/</c>, and <see cref="EveryAssetReferenceInTheProseResolvesToTheFileItNames"/> looks
    /// after them.
    /// </summary>
    private static readonly string[] AssetKinds =
        [".png", ".jpg", ".jpeg", ".gif", ".svg", ".ico", ".bmp", ".webp", ".zip", ".exe", ".dll", ".pdf"];

    /// <summary>One link: where it stands, and the two halves of its target.</summary>
    private sealed record Link(FileInfo File, int Number, string Line, string Path, string Fragment)
    {
        /// <summary>The file it leads to; its own file when the target is a heading alone.</summary>
        public string Target => Path.Length is 0
            ? File.FullName
            : System.IO.Path.GetFullPath(System.IO.Path.Combine(File.DirectoryName!, Path.Replace('/', System.IO.Path.DirectorySeparatorChar)));

        public string Offence(string complaint) =>
            $"{System.IO.Path.GetRelativePath(RepositoryLayout.Root.FullName, File.FullName)}:{Number}: {complaint} -- {Line.Trim()}";
    }

    [Test]
    public async Task EveryRelativeLinkResolvesToSomethingThatExists()
    {
        var links = (await LinksAsync()).Where(link => !IsAsset(link.Path)).ToList();
        var offenders = links
            .Where(link => !File.Exists(link.Target) && !Directory.Exists(link.Target))
            .Select(link => link.Offence($"'{link.Path}' does not exist"));

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();
        await Assert.That(links.Count(link => link.Path.Length > 0)).IsGreaterThan(200);
    }

    /// <summary>Windows opens a file whatever the case of its name, and GitHub does not. So a link that works here can be dead there.</summary>
    [Test]
    public async Task EveryRelativeLinkIsSpelledAsItsFileIs()
    {
        var names = NamesOnDisk();
        var offenders = (await LinksAsync())
            .Where(static link => link.Path.Length > 0)
            .Select(link => (Link: link, Name: Path.GetRelativePath(RepositoryLayout.Root.FullName, link.Target).Replace('\\', '/').TrimEnd('/')))
            .Where(entry => names.TryGetValue(entry.Name, out var spelled) && !string.Equals(spelled, entry.Name, StringComparison.Ordinal))
            .Select(entry => entry.Link.Offence($"it is '{names[entry.Name]}'"));

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();
        await Assert.That(names["readme.MD"]).IsEqualTo("README.md");
        await Assert.That(names["INTERNALS/facts"]).IsEqualTo("internals/facts");
    }

    [Test]
    public async Task EveryLinkFragmentResolvesToAHeadingThatExists()
    {
        var offenders = new List<string>();
        var anchorsOf = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var resolved = 0;

        // A file that is not there is the finding of the test above, and has no headings to read.
        foreach (var link in (await LinksAsync()).Where(link => link.Fragment.Length > 0 && IsMarkdown(link.Target) && File.Exists(link.Target)))
        {
            if (!anchorsOf.TryGetValue(link.Target, out var anchors))
            {
                anchors = AnchorsIn(await File.ReadAllLinesAsync(link.Target));
                anchorsOf[link.Target] = anchors;
            }

            resolved++;

            if (!anchors.Contains(link.Fragment))
            {
                var nearest = anchors.Where(anchor => anchor.StartsWith(link.Fragment[..Math.Min(link.Fragment.Length, 12)], StringComparison.Ordinal)).Take(3);

                offenders.Add(link.Offence($"'{Path.GetFileName(link.Target)}#{link.Fragment}' names no heading; nearest: {string.Join(", ", nearest)}"));
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();
        await Assert.That(resolved).IsGreaterThan(50);
    }

    [Test]
    [Arguments("The scope boundary", "the-scope-boundary")]
    [Arguments("Install → update → rollback, end to end", "install--update--rollback-end-to-end")]
    [Arguments("7. `ApplyUpdatesAndRestart(null)` as a bare restart", "7-applyupdatesandrestartnull-as-a-bare-restart")]
    [Arguments("**Bold**, *italic* and `code`", "bold-italic-and-code")]
    [Arguments("A [linked](https://example.invalid) word", "a-linked-word")]
    [Arguments("Under_scores and hyphen-ated", "under_scores-and-hyphen-ated")]
    [Arguments("Trailing spaces   ", "trailing-spaces")]
    [Arguments("<b>Inline HTML</b> vanishes", "inline-html-vanishes")]
    [Arguments("`Setup.exe -- <args>` hangs forever", "setupexe----args-hangs-forever")]
    public async Task TheSlugRuleIsTheOneGitHubApplies(string heading, string expected) =>
        await Assert.That(MarkdownAnchor.Slug(heading)).IsEqualTo(expected);

    [Test]
    public async Task RepeatedHeadingsGetTheSuffixGitHubGivesThem()
    {
        var anchors = AnchorsIn(["## Fixed", "text", "## Fixed", "text", "## Fixed", "```", "## Fenced", "```", "#Nothashheading", "## <a id=\"pinned\"></a>Explicit"]);

        await Assert.That(anchors.Order(StringComparer.Ordinal)).IsEquivalentTo(["explicit", "fixed", "fixed-1", "fixed-2", "pinned"]);
    }

    /// <summary>
    /// A link inside a code span is an example that somebody shows, and leads nowhere. One beside a
    /// code span, or behind a single backtick, is a link.
    /// </summary>
    [Test]
    [Arguments("for example `- [Snapshot](./page-1.yml)`.", 0)]
    [Arguments("see [Shot](example.png) for the rest", 1)]
    [Arguments("the `session` argument is in [Shot](example.png)", 1)]
    [Arguments("a stray ` and then [Shot](example.png)", 1)]
    public async Task ALinkQuotedInsideACodeSpanIsNotOneTheRepositoryMade(string line, int links) =>
        await Assert.That(MarkdownLink().Count(OutsideCodeSpans(line))).IsEqualTo(links);

    [Test]
    public async Task ALinkInAReleasedSectionIsLeftOutAndOneAboveItIsNot()
    {
        string[] changelog = ["## [Unreleased]", "[a](gone-1.png)", "## [2.0.0]", "[b](gone-2.png)"];

        foreach (var name in RepositoryLayout.Changelogs)
        {
            await Assert.That(LinksIn(new FileInfo(Path.Combine(RepositoryLayout.Root.FullName, name)), changelog).Single().Path).IsEqualTo("gone-1.png");
        }

        await Assert.That(LinksIn(new FileInfo(Path.Combine(RepositoryLayout.Root.FullName, "README.md")), changelog).Count).IsEqualTo(2);
    }

    /// <summary>
    /// Every file of a kind that carries links is looked at, and nothing under a folder that is not
    /// this repository's.
    /// </summary>
    [Test]
    public async Task TheScanCoversEveryKindOfFileThatCarriesALink()
    {
        var scanned = RepositoryLayout.LinkBearingFiles.Select(file => Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName).Replace('\\', '/')).ToList();

        foreach (var name in (string[])["README.md", "AGENTS.md", "docs/README.md", "internals/README.md", "src/BrowserAI/Program.cs", "tests/BrowserAI.Tests/DocumentationLinkTests.cs", "build/release/New-Release.ps1"])
        {
            await Assert.That(scanned).Contains(name);
        }

        var missing = RepositoryLayout.SourceAndScriptFiles
            .Where(file => RepositoryLayout.IsLinkBearing(file.Name))
            .Select(file => Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName).Replace('\\', '/'))
            .Except(scanned, StringComparer.OrdinalIgnoreCase);

        await Assert.That(string.Join(Environment.NewLine, missing)).IsEmpty();

        var notOurs = scanned.Where(path => path.StartsWith("payload/", StringComparison.OrdinalIgnoreCase)
            || path.Split('/').Any(segment => segment is ".git" or ".work" or "artifacts" or "bin" or "obj" or "node_modules"));

        await Assert.That(string.Join(Environment.NewLine, notOurs)).IsEmpty();
    }

    /// <summary>The first test skips links to pictures and archives, so none may stand where the next test does not look.</summary>
    [Test]
    public async Task TheAssetExclusionHidesNothing()
    {
        var assets = RepositoryLayout.AllFiles
            .Select(file => Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName).Replace('\\', '/'))
            .Where(IsAsset)
            .ToList();

        await Assert.That(string.Join(Environment.NewLine, assets.Where(path => !path.StartsWith("assets/", StringComparison.OrdinalIgnoreCase)))).IsEmpty();
        await Assert.That(assets.Count).IsGreaterThan(3);
    }

    [Test]
    public async Task EveryAssetReferenceInTheProseResolvesToTheFileItNames()
    {
        using var scratch = await ScratchDirectory.CreateAsync("asset-references");

        await File.WriteAllBytesAsync(Path.Combine(scratch.Path, "there.png"), [0x89, 0x50, 0x4E, 0x47]);

        var control = AssetsIn(
            new FileInfo(Path.Combine(scratch.Path, "prose.md")),
            [
                $"{Bang}[shown](there.png)",
                $"<img src={Quote}there.png{Quote} width={Quote}96{Quote}>",
                "[the master](there.png)",
                $"<a href={Quote}there.png{Quote}>a link</a>",
                $"<source srcset={Quote}dark.png{Quote}>",
                $"{Bang}[missing](gone.png)",
                $"<img src={Quote}https://example.invalid/remote.png{Quote}>",
                $"[prose](RepositoryLayout.cs) and `{Bang}[quoted](quoted.png)` stay out of it",
            ]);

        await Assert.That(control.Select(link => link.Path).Order(StringComparer.Ordinal))
            .IsEquivalentTo(["dark.png", "gone.png", "there.png", "there.png", "there.png", "there.png"]);
        await Assert.That(control.Where(link => !File.Exists(link.Target)).Select(link => link.Path)).IsEquivalentTo(["dark.png", "gone.png"]);

        var found = new List<Link>();

        foreach (var file in RepositoryLayout.LinkBearingFiles.Where(file => IsMarkdown(file.Name)))
        {
            found.AddRange(AssetsIn(file, await File.ReadAllLinesAsync(file.FullName)));
        }

        await Assert.That(string.Join(Environment.NewLine, found.Where(link => !File.Exists(link.Target)).Select(link => link.Offence($"'{link.Path}' names a file that is not there")))).IsEmpty();
        await Assert.That(found.Count).IsGreaterThan(4);
    }

    /// <summary>Every file and folder by its path from the root, whatever the case of the question, with the path as the disk has it.</summary>
    private static Dictionary<string, string> NamesOnDisk()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in RepositoryLayout.AllFiles)
        {
            for (var name = Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName).Replace('\\', '/'); name.Length > 0; name = name[..Math.Max(0, name.LastIndexOf('/', StringComparison.Ordinal))])
            {
                names[name] = name;
            }
        }

        return names;
    }

    private static bool IsAsset(string path) => AssetKinds.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private static bool IsMarkdown(string path) => Path.GetExtension(path).Equals(".md", StringComparison.OrdinalIgnoreCase);

    /// <summary>A line with its code spans blanked, so that every other character keeps its place.</summary>
    private static string OutsideCodeSpans(string line) => InlineCodeSpan().Replace(line, match => new string(' ', match.Length));

    private static async Task<List<Link>> LinksAsync()
    {
        var found = new List<Link>();

        foreach (var file in RepositoryLayout.LinkBearingFiles)
        {
            found.AddRange(LinksIn(file, await File.ReadAllLinesAsync(file.FullName)));
        }

        return found;
    }

    private static List<Link> LinksIn(FileInfo file, IEnumerable<string> lines) =>
        Read(file, lines, line => MarkdownLink().Matches(line).Select(match => match.Groups["target"].Value));

    private static List<Link> AssetsIn(FileInfo file, IEnumerable<string> lines) =>
    [
        .. Read(file, lines, line => MarkdownLink().Matches(line).Concat(HtmlReference().Matches(line)).Select(match => match.Groups["target"].Value))
            .Where(link => IsAsset(link.Path)),
    ];

    private static List<Link> Read(FileInfo file, IEnumerable<string> lines, Func<string, IEnumerable<string>> targetsOf)
    {
        var released = RepositoryLayout.Changelogs.Contains(Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName).Replace('\\', '/'), StringComparer.Ordinal);

        return
        [
            .. from line in lines.TakeWhile(line => !released || !ReleasedHeading().IsMatch(line)).Index()
               from target in targetsOf(OutsideCodeSpans(line.Item))
               where !Uri.TryCreate(target, UriKind.Absolute, out _)
               let halves = target.Split('#', 2)
               select new Link(file, line.Index + 1, line.Item, halves[0], halves.Length is 2 ? halves[1] : string.Empty),
        ];
    }

    /// <summary>
    /// The anchors of a document: the slug of each heading, with a number behind it from the second one
    /// of the same name on, and the anchors written out in HTML. A heading in a fenced block is none.
    /// </summary>
    private static HashSet<string> AnchorsIn(IEnumerable<string> lines)
    {
        var anchors = new HashSet<string>(StringComparer.Ordinal);
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var fenced = false;

        foreach (var line in lines)
        {
            anchors.UnionWith(ExplicitAnchor().Matches(line).Select(match => match.Groups["id"].Value));

            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                fenced = !fenced;
            }
            else if (!fenced && AtxHeading().Match(line) is { Success: true } heading)
            {
                var slug = MarkdownAnchor.Slug(heading.Groups["title"].Value);
                var before = seen.GetValueOrDefault(slug);

                seen[slug] = before + 1;
                _ = anchors.Add(before is 0 ? slug : $"{slug}-{before}");
            }
        }

        return anchors;
    }

    [GeneratedRegex(@"\]\((?<target>[^)\s]+)\)")]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"(?:src|srcset|href)\s*=\s*(?<quote>[\x22\x27])(?<target>[^\x22\x27]+)\k<quote>")]
    private static partial Regex HtmlReference();

    [GeneratedRegex(@"`[^`]*`")]
    private static partial Regex InlineCodeSpan();

    [GeneratedRegex(@"^#{1,6}\s+(?<title>.*?)\s*$")]
    private static partial Regex AtxHeading();

    [GeneratedRegex(@"<a\s+(?:id|name)=""(?<id>[^""]+)""")]
    private static partial Regex ExplicitAnchor();

    [GeneratedRegex(@"^## \[\d")]
    private static partial Regex ReleasedHeading();
}
