// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The pages for whoever uses BrowserAI, which are <c>README.md</c>, everything under
/// <c>docs/</c> and <c>llms.txt</c>: they are short, they say what is so today, they steer
/// nobody to a record, each can be found, what they list is what the program has, and the front
/// page says what has to be known before an install.
/// </summary>
/// <remarks>
/// <para>
/// <b>The maintainer's words of 2026-12-28, verbatim:</b> <i>"take a large pass over all the
/// documentation. Make it human and ai readable. So no super long page."</i> And of the pages
/// for whoever builds BrowserAI, the same day: <i>"If there are pages that are clearly meant for
/// AI agent than these can be very long. But maybe they should not be part of the official
/// documentation that humans can easily find or a re steered to from the readme and documentation
/// pages?"</i> Until that day one README of 330 KB was both, and the correction notes of its
/// guide stood between a new user and the install.
/// </para>
/// <para>
/// <b>What no test here sees</b>: whether a sentence is true, clear or kind to read. The tables
/// of tools, arguments and devices are held to the program, and every other number on a page
/// still needs somebody who reads it beside the code.
/// </para>
/// </remarks>
internal sealed partial class UserPagesTests
{
    /// <summary>The front page's budget, in lines.</summary>
    private const int FrontPageLines = 150;

    /// <summary>Any other page's budget, in lines.</summary>
    private const int PageLines = 250;

    /// <summary>The one page for builders that the front page names, and nothing else does.</summary>
    private const string BuildersIndex = "internals/README.md";

    /// <summary>The middle of a Markdown link, in two halves so that <see cref="DocumentationLinkTests"/> does not read the plants below as links of this file.</summary>
    private const string To = "]" + "(";

    /// <summary>What a page for users may lead to, beside another such page: a picture, or a file at the root that is written for users.</summary>
    private static readonly string[] AlsoForUsers = ["CHANGELOG.md", "LICENSE", "THIRD-PARTY-NOTICES.txt", "llms.txt"];

    /// <summary>What the front page says under <i>Before you install</i>, each by words that stand there once.</summary>
    private static readonly string[] BeforeAnInstall =
    [
        "runs in the background",
        "without asking you first",
        "deletes its whole folder",
        "not signed",
        "Copy-protected video",
        "Windows 11 only",
    ];

    /// <summary>
    /// A page for users is short, carries no correction note, and leads only to pages for
    /// users; <c>docs/</c> holds nothing else; and the front page alone has one link for whoever
    /// builds BrowserAI.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task APageForUsersIsShortSaysWhatIsSoTodayAndSteersNobodyToARecord()
    {
        var offenders = new List<string>();
        var links = 0;
        var toBuilders = 0;

        foreach (var (page, text) in await PagesAsync())
        {
            offenders.AddRange(Offences(page, text));

            foreach (var target in Targets(page, text))
            {
                links++;
                toBuilders += string.Equals(page, "README.md", StringComparison.Ordinal) && string.Equals(target, BuildersIndex, StringComparison.Ordinal) ? 1 : 0;
            }
        }

        var strangers = Directory.EnumerateFiles(Path.Combine(RepositoryLayout.Root.FullName, "docs"), "*", SearchOption.AllDirectories)
            .Select(static file => Path.GetRelativePath(RepositoryLayout.Root.FullName, file).Replace('\\', '/'))
            .Where(static name => !UsersPage().IsMatch(name))
            .Order(StringComparer.Ordinal)
            .ToList();

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();
        await Assert.That(strangers.Count).IsEqualTo(0).Because("docs/ holds only the pages for users, and a record belongs in internals/: " + string.Join(", ", strangers.Take(5)));
        await Assert.That(toBuilders).IsEqualTo(1).Because("the front page has one line that leads whoever builds BrowserAI to " + BuildersIndex);
        await Assert.That(links).IsGreaterThan(100).Because("the positive control: the pages link one another more than a hundred times");

        // The controls: one plant for each offence, and a page that commits none.
        await Assert.That(Offences("docs/guide/planted.md", string.Concat(Enumerable.Repeat("a line\n", PageLines + 1)))).IsNotEmpty();
        await Assert.That(Offences("README.md", string.Concat(Enumerable.Repeat("a line\n", FrontPageLines + 1)))).IsNotEmpty();
        await Assert.That(Offences("docs/guide/planted.md", "It takes a minute. *Corrected 2026-12-28 (previously \"an hour\").*\n")).IsNotEmpty();
        await Assert.That(Offences("docs/guide/planted.md", $"See [the hazards{To}../../internals/HAZARDS.md).\n")).IsNotEmpty();
        await Assert.That(Offences("docs/guide/planted.md", $"See [the index{To}../../{BuildersIndex}).\n")).IsNotEmpty();
        await Assert.That(Offences("docs/guide/planted.md", $"See [limits{To}../reference/limits.md#times), [the licence{To}../../LICENSE) and [a site{To}https://example.invalid/).\n")).IsEmpty();
    }

    /// <summary>
    /// Every page is named on the documentation's home and in the index for an AI, and every
    /// page that index names is there.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryPageForUsersIsOnTheHomeAndInTheIndexForAnAgent()
    {
        var pages = (await PagesAsync()).ToDictionary(static page => page.Page, static page => page.Text, StringComparer.Ordinal);
        var home = Targets("docs/README.md", pages["docs/README.md"]).ToHashSet(StringComparer.Ordinal);
        var index = RawAddress().Matches(await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "llms.txt")))
            .Select(static match => match.Groups["path"].Value)
            .ToHashSet(StringComparer.Ordinal);

        var inner = pages.Keys.Where(static page => page.Count(static letter => letter is '/') is 2).ToList();
        var missing = inner.Where(page => !home.Contains(page)).Select(static page => page + ": not on docs/README.md")
            .Concat(inner.Where(page => !index.Contains(page)).Select(static page => page + ": not in llms.txt"))
            .Concat(index.Where(static path => !File.Exists(Path.Combine(RepositoryLayout.Root.FullName, path))).Select(static path => path + ": named by llms.txt and not there"));

        await Assert.That(string.Join(Environment.NewLine, missing)).IsEmpty();
        await Assert.That(inner.Count).IsGreaterThan(15).Because("the positive control: the guide and the reference hold more than fifteen pages");
    }

    /// <summary>
    /// The reference lists the tools and the arguments that the program serves, and the devices
    /// it takes: none is missing, none is one the program does not have, and an argument
    /// that a call must have is marked as one.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheReferenceListsTheToolsArgumentsAndDevicesThatTheProgramHas()
    {
        var pages = (await PagesAsync()).ToDictionary(static page => page.Page, static page => page.Text, StringComparer.Ordinal);
        var browserTools = pages["docs/reference/browser-tools.md"];
        var ownTools = pages["docs/reference/session-tools.md"];
        var devices = pages["docs/reference/devices.md"];
        var served = await ServedAsync();
        var wrong = new List<string>();

        foreach (var (name, arguments) in served)
        {
            var own = SessionToolSurface.Names.Contains(name, StringComparer.Ordinal);
            var place = own ? SectionOf(ownTools, name) : RowOf(browserTools, name);

            if (place is null)
            {
                wrong.Add($"{name}: served, and not in {(own ? "session-tools.md" : "browser-tools.md")}");
                continue;
            }

            foreach (var (argument, required) in arguments)
            {
                // Every tool of Playwright takes these two, and the page says so once.
                if (!own && argument is "session" or "why")
                {
                    continue;
                }

                var marked = place.Contains($"**`{argument}`**", StringComparison.Ordinal);

                if (!marked && !place.Contains($"`{argument}`", StringComparison.Ordinal))
                {
                    wrong.Add($"{name}: its argument {argument} is not on its page");
                }
                else if (marked != required)
                {
                    wrong.Add($"{name}: {argument} is {(required ? "required and not marked" : "optional and marked as required")}");
                }
            }

            wrong.AddRange(own ? [] : CodeSpan().Matches(place.Split('|')[^2])
                .Select(static span => span.Groups["text"].Value)
                .Where(span => !arguments.ContainsKey(span))
                .Select(span => $"{name}: the page gives it an argument {span}, which it does not take"));
        }

        // A tool the page has and the program does not, and the other way round for what is left out.
        wrong.AddRange(ToolName().Matches(browserTools).Select(static match => match.Groups["name"].Value).Distinct(StringComparer.Ordinal)
            .Where(name => !served.ContainsKey(name) && !RepositoryVerdicts.TheDenials.Any(denied => string.Equals(denied.Name, name, StringComparison.Ordinal)))
            .Select(static name => $"{name}: on the page, and no tool of this program"));
        wrong.AddRange(RepositoryVerdicts.TheDenials.Where(denied => !browserTools.Contains($"`{denied.Name}`", StringComparison.Ordinal))
            .Select(static denied => $"{denied.Name}: left out, and the page does not say so"));

        var known = DeviceCatalogue.All.Keys.Where(static name => !name.EndsWith(DeviceCatalogue.OnItsSide, StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
        var listed = devices.Split('\n').Where(static line => line.StartsWith("| ", StringComparison.Ordinal))
            .SelectMany(static line => CodeSpan().Matches(line)).Select(static span => span.Groups["text"].Value).ToHashSet(StringComparer.Ordinal);

        wrong.AddRange(known.Except(listed, StringComparer.Ordinal).Select(static name => $"{name}: a device, and not on its page"));
        wrong.AddRange(listed.Except(known, StringComparer.Ordinal).Select(static name => $"{name}: on the page, and no device"));

        await Assert.That(string.Join(Environment.NewLine, wrong)).IsEmpty();

        // The numbers the pages give of them.
        var upstream = served.Count - SessionToolSurface.Names.Count;

        await Assert.That(pages["README.md"]).Contains(string.Create(CultureInfo.InvariantCulture, $"It offers {served.Count}. Of those, {upstream} are the tools of Playwright"));
        await Assert.That(browserTools).Contains(string.Create(CultureInfo.InvariantCulture, $"the {upstream} tools of Playwright"));
        await Assert.That(devices).Contains(string.Create(CultureInfo.InvariantCulture, $"the {known.Count} names"));

        // The positive control of the two that look a tool up: what is not there is not found.
        await Assert.That(RowOf(browserTools, "browser_a_tool_no_payload_carries")).IsNull();
        await Assert.That(SectionOf(ownTools, "browserai_a_tool_nobody_wrote")).IsNull();
    }

    /// <summary>
    /// The front page says, before anybody installs, what a person would otherwise find out
    /// afterwards: each of <see cref="BeforeAnInstall"/> stands in its section for that.
    /// </summary>
    /// <remarks>
    /// The words about protected video are what closed a row of the table of hazards on
    /// 2026-12-28, and only this arm keeps a later rewrite of the page from dropping them.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheFrontPageSaysWhatAPersonHasToKnowBeforeAnInstall()
    {
        var front = (await PagesAsync()).Single(static page => string.Equals(page.Page, "README.md", StringComparison.Ordinal)).Text;
        var section = SectionOf(front, "Before you install") ?? string.Empty;

        await Assert.That(string.Join(", ", Unsaid(section))).IsEmpty();

        // The control: with any one of them taken out, that one is missed and no other.
        foreach (var words in BeforeAnInstall)
        {
            await Assert.That(string.Join(", ", Unsaid(section.Replace(words, string.Empty, StringComparison.Ordinal)))).IsEqualTo(words);
        }
    }

    /// <summary>Which of <see cref="BeforeAnInstall"/> a section does not say.</summary>
    /// <param name="section">The section's text.</param>
    /// <returns>The words that are not there.</returns>
    private static IEnumerable<string> Unsaid(string section) =>
        BeforeAnInstall.Where(words => !section.Contains(words, StringComparison.Ordinal));

    /// <summary>What is wrong with one page for users.</summary>
    /// <param name="page">Its path from the root.</param>
    /// <param name="text">Its text.</param>
    /// <returns>One message for each offence.</returns>
    private static List<string> Offences(string page, string text)
    {
        var found = new List<string>();
        var lines = text.Count(static letter => letter is '\n');
        var budget = string.Equals(page, "README.md", StringComparison.Ordinal) ? FrontPageLines : PageLines;

        if (lines > budget)
        {
            found.Add(string.Create(CultureInfo.InvariantCulture, $"{page}: {lines} lines, over its budget of {budget}. Cut it into two pages, or move what is not for users into internals/"));
        }

        found.AddRange(CorrectionNote().Matches(text).Select(match => $"{page}: '{match.Value}' -- a page for users says what is so today, and the note belongs in internals/"));
        found.AddRange(Targets(page, text)
            .Where(target => !UsersPage().IsMatch(target)
                && !target.StartsWith("assets/", StringComparison.Ordinal)
                && !AlsoForUsers.Contains(target, StringComparer.Ordinal)
                && !(string.Equals(page, "README.md", StringComparison.Ordinal) && string.Equals(target, BuildersIndex, StringComparison.Ordinal)))
            .Select(target => $"{page}: leads a user to {target}"));

        return found;
    }

    /// <summary>Every file in the repository that a page links to, as a path from the root.</summary>
    /// <param name="page">The page's path from the root.</param>
    /// <param name="text">Its text.</param>
    /// <returns>The paths, without their fragments.</returns>
    private static IEnumerable<string> Targets(string page, string text)
    {
        var folder = Path.GetDirectoryName(Path.Combine(RepositoryLayout.Root.FullName, page))!;

        return RelativeLink().Matches(text)
            .Select(static match => match.Groups["target"].Value.Split('#')[0])
            .Where(static target => target.Length is not 0 && !Uri.TryCreate(target, UriKind.Absolute, out _))
            .Select(target => Path.GetRelativePath(RepositoryLayout.Root.FullName, Path.GetFullPath(Path.Combine(folder, target))).Replace('\\', '/'));
    }

    /// <summary>The front page and every page for users under <c>docs/</c>, with its text.</summary>
    /// <returns>The pages, by path from the root.</returns>
    private static async Task<List<(string Page, string Text)>> PagesAsync()
    {
        var pages = new List<(string, string)>();

        foreach (var file in RepositoryLayout.LinkBearingFiles)
        {
            var name = Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName).Replace('\\', '/');

            if (UsersPage().IsMatch(name))
            {
                pages.Add((name, (await File.ReadAllTextAsync(file.FullName)).ReplaceLineEndings("\n")));
            }
        }

        return pages;
    }

    /// <summary>Every tool as an app is given it, with its arguments and whether each is required.</summary>
    /// <returns>The arguments, by tool.</returns>
    private static async Task<Dictionary<string, Dictionary<string, bool>>> ServedAsync()
    {
        var snapshot = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "upstream-snapshots", "tools-list.json")))!;
        var answer = SessionToolSurface.Rewrite(new JsonObject { ["tools"] = snapshot["tools"]!.DeepClone() }, RepositoryVerdicts.Committed);

        return answer["tools"]!.AsArray().ToDictionary(
            static tool => tool!["name"]!.GetValue<string>(),
            static tool =>
            {
                var schema = tool!["inputSchema"]!;
                var required = (schema["required"] as JsonArray)?.Select(static name => name!.GetValue<string>()).ToHashSet(StringComparer.Ordinal) ?? [];

                return (schema["properties"] as JsonObject)?.ToDictionary(static argument => argument.Key, argument => required.Contains(argument.Key), StringComparer.Ordinal) ?? [];
            },
            StringComparer.Ordinal);
    }

    /// <summary>The table row that begins with one tool's name.</summary>
    private static string? RowOf(string page, string tool) =>
        page.Split('\n').FirstOrDefault(line => line.StartsWith($"| `{tool}` |", StringComparison.Ordinal));

    /// <summary>The section under one tool's heading, up to the next heading of its rank.</summary>
    private static string? SectionOf(string page, string tool)
    {
        var start = page.IndexOf($"\n## {tool}\n", StringComparison.Ordinal);

        if (start < 0)
        {
            return null;
        }

        var end = page.IndexOf("\n## ", start + 4, StringComparison.Ordinal);

        return end < 0 ? page[start..] : page[start..end];
    }

    [GeneratedRegex(@"^(?:README\.md|docs/README\.md|docs/(?:guide|reference)/[a-z-]+\.md)$")]
    private static partial Regex UsersPage();

    [GeneratedRegex(@"\*\*?(?:Corrected|Added|Narrowed) \d{4}-|\(previously |\*\(?previously", RegexOptions.IgnoreCase)]
    private static partial Regex CorrectionNote();

    [GeneratedRegex(@"(?:\]\(|(?:src|srcset|href)="")(?<target>[^)""\s]+)")]
    private static partial Regex RelativeLink();

    [GeneratedRegex(@"https://raw\.githubusercontent\.com/SixFive7/BrowserAI/master/(?<path>[^)\s]+)")]
    private static partial Regex RawAddress();

    [GeneratedRegex(@"`(?<text>[^`]+)`")]
    private static partial Regex CodeSpan();

    [GeneratedRegex(@"`(?<name>browser_[a-z_]+)`")]
    private static partial Regex ToolName();
}
