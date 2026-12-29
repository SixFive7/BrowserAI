// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Text.RegularExpressions;
using BrowserAI.App.Page;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The dashboard's changelog page: a release shows its own section of the changelog shipped inside the
/// build, any other build the unreleased one, and each entry is folded under its headline.
/// </summary>
internal sealed partial class ChangelogPageTests
{
    /// <summary>
    /// What opens a Markdown link's target. The fixtures spell it through this constant, because
    /// <see cref="DocumentationLinkTests"/> would read a plain link in this file as the file's own.
    /// </summary>
    private const string To = "](";

    private const string Sample = """
        # Changelog

        Everything notable.

        ## [Unreleased]

        ### Added

        - ✨ **Toasts with a countdown.**
          The ready toast counts down.

        ## [1.2.0] - 2026-10-10

        ### Fixed

        - 🐛 **A fix.** It also says more on the same line.
          A detail with `code`, *a quotation*, **bold**, [a page](https://example.invalid/x?a=1&b=2) and [a file](../../internals/facts/README.md).

          A second paragraph with <script>alert(1)</script> in it.

        - 📝 **Only a headline.**

        ## [1.1.0] - 2026-09-23

        ### Added

        - ✨ **Old.**
        """;

    [Test]
    public async Task AReleaseReadsItsOwnSectionAndAnyOtherBuildTheUnreleasedOne()
    {
        var release = ChangelogPageContent.SectionFor(Sample, "1.2.0");

        await Assert.That(release).IsNotNull();
        await Assert.That(release!.Version).IsEqualTo("1.2.0");
        await Assert.That(release.Date).IsEqualTo("2026-10-10");
        await Assert.That(release.Markdown).Contains("A fix.");
        await Assert.That(release.Markdown).DoesNotContain("Old.");
        await Assert.That(release.Markdown).DoesNotContain("Toasts with a countdown.");

        await Assert.That(ChangelogPageContent.SectionFor(Sample, "1.2.0+3f2a1b")?.Version).IsEqualTo("1.2.0");

        var development = ChangelogPageContent.SectionFor(Sample, "1.2.1-alpha.0.7");

        await Assert.That(development).IsNotNull();
        await Assert.That(development!.Version).IsNull();
        await Assert.That(development.Markdown).Contains("Toasts with a countdown.");
        await Assert.That(development.Markdown).DoesNotContain("A fix.");

        await Assert.That(ChangelogPageContent.SectionFor("# Changelog\n\n## [1.0.0] - 2026-09-17\n\n- x\n", "2.0.0")).IsNull();
    }

    [Test]
    public async Task EachEntryIsFoldedUnderItsHeadlineAndWrittenAsText()
    {
        var html = new StringBuilder();

        ChangelogPageContent.AppendBody(html, ChangelogPageContent.SectionFor(Sample, "1.2.0")!.Markdown);

        var text = html.ToString();

        await Assert.That(text).Contains("<h2>Fixed</h2>");
        await Assert.That(text).Contains($"<details class=\"entry\" id=\"d-entry-1\"><summary id=\"d-entry-1-s\">{PageContent.Text("🐛")} <strong>A fix.</strong></summary>");
        await Assert.That(text).Contains("<p>It also says more on the same line. A detail with <code>code</code>, <em>a quotation</em>, <strong>bold</strong>, ");
        await Assert.That(text).Contains($"<a href=\"{PageContent.Text("https://example.invalid/x?a=1&b=2")}\" target=\"_blank\" rel=\"noopener noreferrer\">a page</a> and a file.</p>");
        await Assert.That(text).Contains("<p>A second paragraph with &lt;script&gt;alert(1)&lt;/script&gt; in it.</p>");
        await Assert.That(text).Contains($"<p class=\"entry\">{PageContent.Text("📝")} <strong>Only a headline.</strong></p>");
        await Assert.That(text).DoesNotContain("<script>");
        await Assert.That(text).DoesNotContain("facts/README.md");
    }

    [Test]
    public async Task ThePageNamesWhatItShowsAndIsServedAtItsOwnRoute()
    {
        await using var rig = await PageRig.CreateAsync(changelog: ChangelogPageContent.SectionFor(Sample, "1.2.0"));

        var page = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Changelog));

        await Assert.That(page.Status).IsEqualTo(200).Because(page.Raw);
        await Assert.That(page.Body).Contains("<title>What is new - BrowserAI</title>");
        await Assert.That(page.Body).Contains(DashboardTests.Crumbs(1));
        await Assert.That(page.Body).Contains("<span aria-current=\"page\">What is new in 1.2.0</span>");
        await Assert.That(page.Body).Contains("<h1 class=\"page-title\">What is new in BrowserAI 1.2.0</h1>");
        await Assert.That(page.Body).Contains("<p class=\"lede\">Released 2026-10-10. Open a line to read more.</p>");

        await using var development = await PageRig.CreateAsync(changelog: ChangelogPageContent.SectionFor(Sample, "9.0.1-alpha.0.3"));

        var unreleased = await PageRig.GetAsync(await development.HandOutAsync(PageKind.Changelog));

        await Assert.That(unreleased.Body).Contains("<h1 class=\"page-title\">What is new since the last release</h1>");
        await Assert.That(unreleased.Body).Contains("This is a development build, 9.0.0. Below is what the changelog lists as not yet released.");
        await Assert.That(unreleased.Body).Contains("Toasts with a countdown.");

        await using var none = await PageRig.CreateAsync();

        var empty = await PageRig.GetAsync(await none.HandOutAsync(PageKind.Changelog));

        await Assert.That(empty.Body).Contains("<h1 class=\"page-title\">What is new</h1>");
        await Assert.That(empty.Body).Contains("This build of BrowserAI, 9.0.0, carries no changelog section for its version.");
    }

    [Test]
    public async Task TheSidebarListsEveryReleaseWithTheInstalledOneChosenAndEveryOtherOneBrowsable()
    {
        await using var rig = await PageRig.CreateAsync(
            changelog: ChangelogPageContent.SectionFor(Sample, "1.2.0"),
            releases: ChangelogPageContent.Releases(Sample));

        var page = (await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Changelog))).Body;

        await Assert.That(page).Contains("<nav class=\"releases\" aria-label=\"Every release\">");

        var unreleased = page.IndexOf("id=\"l-release-unreleased\"", StringComparison.Ordinal);
        var installed = page.IndexOf("id=\"l-release-1.2.0\"", StringComparison.Ordinal);
        var older = page.IndexOf("id=\"l-release-1.1.0\"", StringComparison.Ordinal);

        await Assert.That(unreleased).IsGreaterThan(-1);
        await Assert.That(unreleased).IsLessThan(installed);
        await Assert.That(installed).IsLessThan(older);

        await Assert.That(page).Contains("<a id=\"l-release-1.2.0\" href=\"changelog?tab=1&amp;version=1.2.0\" aria-current=\"page\"><b>1.2.0</b><span class=\"small\">2026-10-10</span><span class=\"tag installed\">Installed</span></a>");
        await Assert.That(page).Contains("<a id=\"l-release-1.1.0\" href=\"changelog?tab=1&amp;version=1.1.0\"><b>1.1.0</b><span class=\"small\">2026-09-23</span></a>");
        await Assert.That(page).Contains("<a id=\"l-release-unreleased\" href=\"changelog?tab=1&amp;version=unreleased\"><b>Not yet released</b></a>");
        await Assert.That(page).Contains("<h1 class=\"page-title\">What is new in BrowserAI 1.2.0</h1>");

        // Another release, at its own address.
        var other = (await PageRig.GetAsync(rig.Root + "changelog?tab=1&version=1.1.0")).Body;

        await Assert.That(other).Contains("<h1 class=\"page-title\">What is new in BrowserAI 1.1.0</h1>");
        await Assert.That(other).Contains("<p class=\"lede\">Released 2026-09-23. Open a line to read more.</p>");
        await Assert.That(other).Contains("Old.");
        await Assert.That(other).DoesNotContain("A fix.");
        await Assert.That(other).Contains("<a id=\"l-release-1.1.0\" href=\"changelog?tab=1&amp;version=1.1.0\" aria-current=\"page\">");
        await Assert.That(other).Contains("data-subject=\"1.1.0\"");

        // A new state keeps the chosen release: the stream names it the way the page's script does.
        using (var stream = await rig.StreamAsync(rig.Gate.Root, 1, "changelog", "id=1.1.0"))
        {
            var state = await DashboardTests.StateContainingAsync(stream, "What is new in BrowserAI");

            await Assert.That(state).IsNotNull();
            await Assert.That(state!).Contains("What is new in BrowserAI 1.1.0");
        }

        // What is not yet released.
        var next = (await PageRig.GetAsync(rig.Root + "changelog?tab=1&version=unreleased")).Body;

        await Assert.That(next).Contains("<h1 class=\"page-title\">What is new since the last release</h1>");
        await Assert.That(next).Contains("<p class=\"lede\">Below is what the changelog lists as not yet released.</p>");
        await Assert.That(next).Contains("Toasts with a countdown.");

        // A release the changelog does not hold shows the installed one, and says so.
        var none = (await PageRig.GetAsync(rig.Root + "changelog?tab=1&version=7.7.7")).Body;

        await Assert.That(none).Contains("<h1 class=\"page-title\">What is new in BrowserAI 1.2.0</h1>");
        await Assert.That(none).Contains("This build's changelog holds no release 7.7.7, so the page shows the installed one.");

        // A development build: what is not yet released is the installed one.
        await using var development = await PageRig.CreateAsync(
            changelog: ChangelogPageContent.SectionFor(Sample, "9.0.1-alpha.0.3"),
            releases: ChangelogPageContent.Releases(Sample));

        var dev = (await PageRig.GetAsync(await development.HandOutAsync(PageKind.Changelog))).Body;

        await Assert.That(dev).Contains("<a id=\"l-release-unreleased\" href=\"changelog?tab=1&amp;version=unreleased\" aria-current=\"page\"><b>Not yet released</b><span class=\"tag installed\">Installed</span></a>");
        await Assert.That(dev).Contains("<a id=\"l-release-1.2.0\" href=\"changelog?tab=1&amp;version=1.2.0\"><b>1.2.0</b>");
        await Assert.That(dev).Contains("This is a development build, 9.0.0. Below is what the changelog lists as not yet released.");
    }

    /// <summary>
    /// A release build links at its own tag. A pre-release build links at <c>master</c>, because it carries
    /// no commit. A path that leaves the repository or names a scheme stays its label.
    /// </summary>
    [Test]
    public async Task ALinkIntoTheRepositoryOpensThatFileOnGitHubAtTheBuildsRef()
    {
        const string Linked = $$"""
            # Changelog

            ## [Unreleased]

            ### Added

            - ✨ **A change.**
              [The hazard row{{To}}HAZARDS.md#hazard-index).

            ## [1.2.0] - 2026-10-10

            ### Fixed

            - 🐛 **A fix.**
              [The hazard row{{To}}HAZARDS.md#hazard-index), [the kb{{To}}kb/packaging/velopack.md), [a folder{{To}}docs/probes/), [this file{{To}}#unreleased), [a page{{To}}https://example.invalid/x), [outside{{To}}../outside.md), [a script{{To}}javascript:alert) and [a <b>bold</b> label{{To}}DECISIONS.md#the-dashboard-decided-2026-10-11).
            """;

        await using var release = await PageRig.CreateAsync(changelog: ChangelogPageContent.SectionFor(Linked, "1.2.0"), facts: facts => facts with { Version = "1.2.0" });

        var page = (await PageRig.GetAsync(await release.HandOutAsync(PageKind.Changelog))).Body;

        await Assert.That(page).Contains("<a href=\"https://github.com/SixFive7/BrowserAI/blob/v1.2.0/HAZARDS.md#hazard-index\" target=\"_blank\" rel=\"noopener noreferrer\">The hazard row</a>");
        await Assert.That(page).Contains("<a href=\"https://github.com/SixFive7/BrowserAI/blob/v1.2.0/kb/packaging/velopack.md\" target=\"_blank\" rel=\"noopener noreferrer\">the kb</a>");
        await Assert.That(page).Contains("<a href=\"https://github.com/SixFive7/BrowserAI/blob/v1.2.0/docs/probes/\" target=\"_blank\" rel=\"noopener noreferrer\">a folder</a>");
        await Assert.That(page).Contains("<a href=\"https://github.com/SixFive7/BrowserAI/blob/v1.2.0/CHANGELOG.md#unreleased\" target=\"_blank\" rel=\"noopener noreferrer\">this file</a>");
        await Assert.That(page).Contains($"<a href=\"{PageContent.Text("https://example.invalid/x")}\" target=\"_blank\" rel=\"noopener noreferrer\">a page</a>");
        await Assert.That(page).Contains(", outside, a script and ");
        await Assert.That(page).DoesNotContain("outside.md");
        await Assert.That(page).DoesNotContain("javascript:");
        await Assert.That(page).Contains("<a href=\"https://github.com/SixFive7/BrowserAI/blob/v1.2.0/DECISIONS.md#the-dashboard-decided-2026-10-11\" target=\"_blank\" rel=\"noopener noreferrer\">a &lt;b&gt;bold&lt;/b&gt; label</a>");

        await using var development = await PageRig.CreateAsync(changelog: ChangelogPageContent.SectionFor(Linked, "1.2.1-alpha.0.4"), facts: facts => facts with { Version = "1.2.1-alpha.0.4" });

        var dev = (await PageRig.GetAsync(await development.HandOutAsync(PageKind.Changelog))).Body;

        await Assert.That(dev).Contains("<a href=\"https://github.com/SixFive7/BrowserAI/blob/master/HAZARDS.md#hazard-index\" target=\"_blank\" rel=\"noopener noreferrer\">The hazard row</a>");
        await Assert.That(dev).DoesNotContain("/blob/v");
    }

    [Test]
    public async Task EachReleasesLinksPointAtItsOwnTagAndOnlyWhatIsNotYetReleasedAtTheBuilds()
    {
        const string Linked = $$"""
            # Changelog

            ## [Unreleased]

            ### Added

            - ✨ **Next.**
              [The row{{To}}HAZARDS.md#hazard-index).

            ## [1.2.0] - 2026-10-10

            ### Fixed

            - 🐛 **Now.**
              [The row{{To}}HAZARDS.md#hazard-index).

            ## [1.1.0] - 2026-09-23

            ### Added

            - ✨ **Then.**
              [The row{{To}}HAZARDS.md#hazard-index).
            """;

        static string row(string at) =>
            $"<a href=\"https://github.com/SixFive7/BrowserAI/blob/{at}/HAZARDS.md#hazard-index\" target=\"_blank\" rel=\"noopener noreferrer\">The row</a>";

        // A release build, 1.2.0: its own section, an older one, and what is not yet released.
        await using var release = await PageRig.CreateAsync(
            changelog: ChangelogPageContent.SectionFor(Linked, "1.2.0"),
            releases: ChangelogPageContent.Releases(Linked),
            facts: facts => facts with { Version = "1.2.0" });

        _ = await release.HandOutAsync(PageKind.Changelog);

        await Assert.That((await PageRig.GetAsync(release.Root + "changelog?tab=1")).Body).Contains(row("v1.2.0"));
        await Assert.That((await PageRig.GetAsync(release.Root + "changelog?tab=1&version=1.1.0")).Body).Contains(row("v1.1.0"));
        await Assert.That((await PageRig.GetAsync(release.Root + "changelog?tab=1&version=unreleased")).Body).Contains(row("v1.2.0"));

        // A pre-release build: what it has not yet released at master, every release at its tag.
        await using var development = await PageRig.CreateAsync(
            changelog: ChangelogPageContent.SectionFor(Linked, "1.2.1-alpha.0.4"),
            releases: ChangelogPageContent.Releases(Linked),
            facts: facts => facts with { Version = "1.2.1-alpha.0.4" });

        _ = await development.HandOutAsync(PageKind.Changelog);

        await Assert.That((await PageRig.GetAsync(development.Root + "changelog?tab=1")).Body).Contains(row("master"));
        await Assert.That((await PageRig.GetAsync(development.Root + "changelog?tab=1&version=1.2.0")).Body).Contains(row("v1.2.0"));
        await Assert.That((await PageRig.GetAsync(development.Root + "changelog?tab=1&version=1.1.0")).Body).Contains(row("v1.1.0"));
    }

    /// <summary>
    /// A release's tag holds a renamed file under its old name, so the link opens it there under that name.
    /// </summary>
    [Test]
    public async Task AnOlderReleasesLinkToAFileRenamedSinceOpensItUnderTheNameItsTagHas()
    {
        const string Renamed = $$"""
            # Changelog

            ## [Unreleased]

            ### Added

            - ✨ **Next.**
              [The risks{{To}}internals/HAZARDS.md#hazard-index).

            ## [2.1.0] - 2026-12-29

            ### Added

            - ✨ **Now.**
              [The risks{{To}}internals/HAZARDS.md#hazard-index).

            ## [2.0.0] - 2026-10-13

            ### Added

            - ✨ **Then.**
              [The risks{{To}}internals/HAZARDS.md#hazard-index) and [the readme{{To}}README.md).
            """;

        static string link(string at, string path, string label) =>
            $"<a href=\"https://github.com/SixFive7/BrowserAI/blob/{at}/{path}\" target=\"_blank\" rel=\"noopener noreferrer\">{label}</a>";

        await using var rig = await PageRig.CreateAsync(
            changelog: ChangelogPageContent.SectionFor(Renamed, "2.1.1-alpha.0.3"),
            releases: ChangelogPageContent.Releases(Renamed),
            facts: facts => facts with { Version = "2.1.1-alpha.0.3" });

        _ = await rig.HandOutAsync(PageKind.Changelog);

        // The section dated before the rename: the old name for that file, and today's for the other.
        var older = (await PageRig.GetAsync(rig.Root + "changelog?tab=1&version=2.0.0")).Body;

        await Assert.That(older).Contains(link("v2.0.0", "HAZARDS.md#hazard-index", "The risks"));
        await Assert.That(older).Contains(link("v2.0.0", "README.md", "the readme"));
        await Assert.That(older).DoesNotContain("internals/HAZARDS.md");

        // The section dated after it, and what is not yet released: today's name.
        await Assert.That((await PageRig.GetAsync(rig.Root + "changelog?tab=1&version=2.1.0")).Body)
            .Contains(link("v2.1.0", "internals/HAZARDS.md#hazard-index", "The risks"));
        await Assert.That((await PageRig.GetAsync(rig.Root + "changelog?tab=1&version=unreleased")).Body)
            .Contains(link("master", "internals/HAZARDS.md#hazard-index", "The risks"));
    }

    /// <summary>
    /// The build carries the versions from 2.0.0 on. Whoever looks for an older one finds the way to it at the
    /// end of the list, at the ref of the build, and the file there has every version that the list does not.
    /// </summary>
    [Test]
    public async Task TheListOfReleasesEndsWithTheWayToTheVersionsBeforeTheFirstOneItHas()
    {
        static string way(string at) =>
            $"<a id=\"l-release-older\" href=\"https://github.com/SixFive7/BrowserAI/blob/{at}/changelog/1.x.md\" target=\"_blank\" rel=\"noopener noreferrer\"><b>Before 2.0.0</b><span class=\"small\">on GitHub</span></a></nav>";

        await using var release = await PageRig.CreateAsync(
            changelog: ChangelogPageContent.SectionFor(Sample, "1.2.0"),
            releases: ChangelogPageContent.Releases(Sample),
            facts: facts => facts with { Version = "1.2.0" });

        await Assert.That((await PageRig.GetAsync(await release.HandOutAsync(PageKind.Changelog))).Body).Contains(way("v1.2.0"));

        await using var development = await PageRig.CreateAsync(
            changelog: ChangelogPageContent.SectionFor(Sample, "1.2.1-alpha.0.4"),
            releases: ChangelogPageContent.Releases(Sample),
            facts: facts => facts with { Version = "1.2.1-alpha.0.4" });

        await Assert.That((await PageRig.GetAsync(await development.HandOutAsync(PageKind.Changelog))).Body).Contains(way("master"));

        var older = ChangelogPageContent.Releases(await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, ChangelogPageContent.OlderVersions)));

        await Assert.That(string.Join("|", ShippedChangelog.Releases().Select(static release => release.Version).Where(static version => version is not null)))
            .EndsWith("2.1.0|2.0.0");
        await Assert.That(string.Join("|", older.Select(static release => release.Version))).IsEqualTo("1.1.0|1.0.0|0.1.0");
    }

    /// <summary>
    /// Git is the oracle for what a tag holds: every link of a released section is drawn at the section's
    /// own tag and names a file or folder of that tag, and every row of
    /// <see cref="ChangelogPageContent.Renamed"/> is the reason that some link does.
    /// </summary>
    [Test]
    public async Task EveryLinkTheShippedReleasesDrawIntoTheRepositoryOpensAFileItsTagHolds()
    {
        await SuiteEnvironment.RequireGitAsync();

        const string Build = "0.0.0-alpha.0.1";
        var releases = ShippedChangelog.Releases();

        await using var rig = await PageRig.CreateAsync(
            changelog: ChangelogPageContent.SectionFor(ShippedChangelog.Text()!, Build),
            releases: releases,
            facts: facts => facts with { Version = Build });

        _ = await rig.HandOutAsync(PageKind.Changelog);

        var drawn = 0;
        var wrong = new List<string>();
        var older = new HashSet<string>(StringComparer.Ordinal);

        foreach (var release in releases.Where(static release => release.Version is not null))
        {
            var tag = "v" + release.Version;

            if (await GitOracle.PathsAtTagAsync(tag) is not { } held)
            {
                wrong.Add($"{tag}: this checkout holds no such tag; fetch the tags with 'git fetch --tags'");
                continue;
            }

            var page = (await PageRig.GetAsync(rig.Root + "changelog?tab=1&version=" + release.Version)).Body;

            foreach (Match link in RepositoryLink().Matches(page))
            {
                var at = Uri.UnescapeDataString(link.Groups["at"].Value);
                var path = Uri.UnescapeDataString(link.Groups["path"].Value).TrimEnd('/');

                drawn++;

                if (!string.Equals(at, tag, StringComparison.Ordinal))
                {
                    wrong.Add($"[{release.Version}] {path}: drawn at {at}, which is not its release's tag");
                }
                else if (!held.Contains(path))
                {
                    wrong.Add($"[{release.Version}] {path}: {tag} does not hold it");
                }

                _ = older.Add(path);
            }
        }

        foreach (var row in ChangelogPageContent.Renamed.Where(row => !older.Contains(row.Was)))
        {
            wrong.Add($"{row.Was}: no released section links it, so its row in ChangelogPageContent.Renamed can go");
        }

        await Assert.That(drawn).IsGreaterThan(10).Because("the positive control: the sections of 2.0.0 and 2.1.0 have thirteen links into the repository");
        await Assert.That(string.Join(Environment.NewLine, wrong)).IsEmpty();
    }

    /// <summary>
    /// An older tab carries the address <c>version=unreleased</c> across an update to a release build, so
    /// the page has to answer it in words and not with the address's own key.
    /// </summary>
    [Test]
    public async Task AnAddressForWhatIsNotYetReleasedOnABuildThatListsNoneSaysSo()
    {
        const string Released = """
            # Changelog

            ## [Unreleased]

            ## [1.2.0] - 2026-10-10

            ### Fixed

            - 🐛 **Now.**

            ## [1.1.0] - 2026-09-23

            ### Added

            - ✨ **Then.**
            """;

        await using var rig = await PageRig.CreateAsync(
            changelog: ChangelogPageContent.SectionFor(Released, "1.2.0"),
            releases: ChangelogPageContent.Releases(Released),
            facts: facts => facts with { Version = "1.2.0" });

        _ = await rig.HandOutAsync(PageKind.Changelog);

        var page = (await PageRig.GetAsync(rig.Root + "changelog?tab=1&version=unreleased")).Body;

        await Assert.That(page).Contains("<h1 class=\"page-title\">What is new in BrowserAI 1.2.0</h1>");
        await Assert.That(page).Contains("This build's changelog lists nothing as not yet released, so the page shows the installed one.");
        await Assert.That(page).DoesNotContain("holds no release unreleased");
    }

    /// <summary>
    /// What is not yet released comes first when it holds an entry and is left out when it holds none.
    /// The shipped changelog is read both as it stands and as the release stamp leaves it, so a page that
    /// fails only on a stamped changelog fails before the release does.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task EveryReleaseTheChangelogHoldsIsReadInItsOrder()
    {
        var releases = ChangelogPageContent.Releases(Sample);

        await Assert.That(string.Join("|", releases.Select(static release => release.Version ?? "Unreleased"))).IsEqualTo("Unreleased|1.2.0|1.1.0");
        await Assert.That(releases[1].Date).IsEqualTo("2026-10-10");
        await Assert.That(releases[1].Markdown).Contains("A fix.");
        await Assert.That(releases[1].Markdown).DoesNotContain("Old.");

        var empty = ChangelogPageContent.Releases("# Changelog\n\n## [Unreleased]\n\n## [1.0.0] - 2026-09-17\n\n- x\n");

        await Assert.That(string.Join("|", empty.Select(static release => release.Version ?? "Unreleased"))).IsEqualTo("1.0.0");

        // The shipped changelog: every section heading in order, except an [Unreleased] heading whose
        // section holds no entry, which the page leaves out.
        var headings = HeadingsThePageReads(ShippedChangelog.Text()!);

        await Assert.That(headings.Count).IsGreaterThanOrEqualTo(2).Because("the positive control: the shipped changelog holds 2.0.0 and 2.1.0 at least");
        await Assert.That(string.Join("|", ShippedChangelog.Releases().Select(static release => release.Version ?? "Unreleased"))).IsEqualTo(string.Join("|", headings));

        // The scan itself, over one changelog with an entry under [Unreleased] and one with none.
        await Assert.That(string.Join("|", HeadingsThePageReads(Sample))).IsEqualTo("Unreleased|1.2.0|1.1.0");
        await Assert.That(string.Join("|", HeadingsThePageReads("# Changelog\n\n## [Unreleased]\n\n## [1.0.0] - 2026-09-17\n\n- x\n"))).IsEqualTo("1.0.0");

        // The shipped changelog as the stamp leaves it, made on a copy. A tree that is stamped already is
        // in that state, and the script refuses to stamp it a second time.
        var shipped = ShippedChangelog.Text()!;

        if (HeadingsThePageReads(shipped).Contains(ChangelogPageContent.Unreleased))
        {
            using var scratch = await ScratchDirectory.CreateAsync("changelog-page-stamped");
            var copy = Path.Combine(scratch.Path, "CHANGELOG.md");

            await File.WriteAllTextAsync(copy, shipped);

            var run = await ChildRunner.RunAsync(
                "pwsh",
                ["-NoProfile", "-NonInteractive", "-File", StampScript, "-Path", copy, "-StampVersion", "9.9.9", "-Date", "2026-10-13"],
                RepositoryLayout.Root.FullName,
                TestDefaults.ProcessHang);

            await Assert.That(run.ExitCode ?? -1).IsEqualTo(0).Because(run.StandardError);

            var stamped = await File.ReadAllTextAsync(copy);

            await Assert.That(stamped.Replace("\r\n", "\n", StringComparison.Ordinal)).Contains("## [Unreleased]\n\n## [9.9.9] - 2026-10-13\n");
            await Assert.That(HeadingsThePageReads(stamped)).DoesNotContain(ChangelogPageContent.Unreleased);
            await Assert.That(string.Join("|", ChangelogPageContent.Releases(stamped).Select(static release => release.Version ?? "Unreleased")))
                .IsEqualTo(string.Join("|", HeadingsThePageReads(stamped)));
        }
    }

    /// <summary>The release script that stamps the changelog.</summary>
    private static string StampScript { get; } = Path.Combine(RepositoryLayout.Root.FullName, "build", "Get-ReleaseNotes.ps1");

    /// <summary>
    /// Every section heading a changelog holds, in order, except an <c>[Unreleased]</c> heading whose
    /// section holds no entry: a line that opens with <c>- </c>.
    /// </summary>
    private static List<string> HeadingsThePageReads(string changelog)
    {
        var matches = System.Text.RegularExpressions.Regex.Matches(changelog, @"^## \[(?<version>[^\]]+)\]", System.Text.RegularExpressions.RegexOptions.Multiline);

        return [.. matches
            .Select((match, index) => (
                Version: match.Groups["version"].Value,
                Body: changelog[(match.Index + match.Length)..(index + 1 < matches.Count ? matches[index + 1].Index : changelog.Length)]))
            .Where(static section => !string.Equals(section.Version, "Unreleased", StringComparison.OrdinalIgnoreCase)
                || section.Body.Split('\n').Any(static line => line.StartsWith("- ", StringComparison.Ordinal)))
            .Select(static section => section.Version)];
    }

    [Test]
    public async Task TheChangelogShippedInTheBuildIsTheRepositorysOwn()
    {
        var shipped = ShippedChangelog.Text();
        var repository = await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "CHANGELOG.md"));

        await Assert.That(shipped).IsNotNull();
        await Assert.That(shipped).IsEqualTo(repository);
        await Assert.That(ChangelogPageContent.SectionFor(shipped!, "0.0.0-alpha.0.1")).IsNotNull();
        await Assert.That(ChangelogPageContent.SectionFor(shipped!, "0.0.0-alpha.0.1")!.Version).IsNull();
        await Assert.That(ChangelogPageContent.SectionFor(shipped!, "2.0.0")?.Version).IsEqualTo("2.0.0");
    }

    /// <summary>
    /// A link that a section draws to a file of this repository on GitHub: the ref, then the path before any anchor.
    /// The last link in the list of releases stands on every page and belongs to the build, so it is not one.
    /// </summary>
    [GeneratedRegex("""(?<!id="l-release-older" )href="https://github\.com/SixFive7/BrowserAI/blob/(?<at>[^/"]+)/(?<path>[^"#]*)""")]
    private static partial Regex RepositoryLink();
}
