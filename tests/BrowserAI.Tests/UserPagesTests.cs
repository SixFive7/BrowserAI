// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrowserAI.Logging;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// The pages for users, which are <c>README.md</c>, everything under <c>docs/</c> and <c>llms.txt</c>: they are
/// short, say what is so today, lead nobody to a page for builders, can all be found, and list what the program
/// really has.
/// </summary>
/// <remarks>
/// No test sees whether a sentence is true or clear. The tables of tools, arguments and devices are compared with
/// the program; every other number on a page has to be read beside the code.
/// </remarks>
internal sealed partial class UserPagesTests
{
    /// <summary>The most lines the front page may have.</summary>
    private const int FrontPageLines = 150;

    /// <summary>The most lines any other page may have.</summary>
    private const int PageLines = 250;

    /// <summary>The one page for builders that the front page links to. No other page does.</summary>
    private const string BuildersIndex = "internals/README.md";

    /// <summary>
    /// The middle of a Markdown link, in two halves, so that <see cref="DocumentationLinkTests"/> does not read the
    /// examples below as links of this file.
    /// </summary>
    private const string To = "]" + "(";

    /// <summary>What a page for users may link to besides another such page and a picture.</summary>
    private static readonly string[] AlsoForUsers = ["CHANGELOG.md", "CONTRIBUTING.md", "LICENSE", "SECURITY.md", "THIRD-PARTY-NOTICES.txt", "llms.txt"];

    /// <summary>What the front page says under "Before you install".</summary>
    private static readonly string[] BeforeAnInstall =
    [
        "runs in the background",
        "without asking you first",
        "off until you switch it on",
        "deletes its whole folder",
        "not signed",
        "Copy-protected video",
        "Windows 11 only",
    ];

    /// <summary>The two ways a page gives a size in MB: whole, and with one decimal.</summary>
    private static readonly string[] SizeFormats = ["F0", "F1"];

    /// <summary>
    /// A page for users is short, has no correction note, and links only to pages for users. <c>docs/</c> holds
    /// nothing else, and only the front page has a link for builders.
    /// </summary>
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

        // One example of each offence, and a page without any.
        await Assert.That(Offences("docs/guide/planted.md", string.Concat(Enumerable.Repeat("a line\n", PageLines + 1)))).IsNotEmpty();
        await Assert.That(Offences("README.md", string.Concat(Enumerable.Repeat("a line\n", FrontPageLines + 1)))).IsNotEmpty();
        await Assert.That(Offences("docs/guide/planted.md", "It takes a minute. *Corrected 2026-12-28 (previously \"an hour\").*\n")).IsNotEmpty();
        await Assert.That(Offences("docs/guide/planted.md", $"See [the hazards{To}../../internals/hazards.md).\n")).IsNotEmpty();
        await Assert.That(Offences("docs/guide/planted.md", $"See [the index{To}../../{BuildersIndex}).\n")).IsNotEmpty();
        await Assert.That(Offences("docs/guide/planted.md", $"See [limits{To}../reference/limits.md#times), [the licence{To}../../LICENSE) and [a site{To}https://example.invalid/).\n")).IsEmpty();
    }

    /// <summary>
    /// Every page is on the home of the documentation and in the index for an AI, and every page in that index
    /// exists.
    /// </summary>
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
    /// The reference lists exactly the tools, arguments and devices the program has, and marks an argument that a call
    /// must have.
    /// </summary>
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

        // The other way round: a tool the page has and the program does not, and a tool left out without a word.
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

        // The numbers the pages give.
        var upstream = served.Count - SessionToolSurface.Names.Count;

        await Assert.That(pages["README.md"]).Contains(string.Create(CultureInfo.InvariantCulture, $"It offers {served.Count}. Of those, {upstream} are the tools of Playwright"));
        await Assert.That(browserTools).Contains(string.Create(CultureInfo.InvariantCulture, $"the {upstream} tools of Playwright"));
        await Assert.That(devices).Contains(string.Create(CultureInfo.InvariantCulture, $"the {known.Count} names"));

        // A tool that is not there is not found.
        await Assert.That(RowOf(browserTools, "browser_a_tool_no_payload_carries")).IsNull();
        await Assert.That(SectionOf(ownTools, "browserai_a_tool_nobody_wrote")).IsNull();
    }

    /// <summary>
    /// The front page says before an install what a person would otherwise find out afterwards: each of
    /// <see cref="BeforeAnInstall"/>.
    /// </summary>
    [Test]
    public async Task TheFrontPageSaysWhatAPersonHasToKnowBeforeAnInstall()
    {
        var front = (await PagesAsync()).Single(static page => string.Equals(page.Page, "README.md", StringComparison.Ordinal)).Text;
        var section = SectionOf(front, "Before you install") ?? string.Empty;

        await Assert.That(string.Join(", ", Unsaid(section))).IsEmpty();

        // With any one of them taken out, that one is missed and no other.
        foreach (var words in BeforeAnInstall)
        {
            await Assert.That(string.Join(", ", Unsaid(section.Replace(words, string.Empty, StringComparison.Ordinal)))).IsEqualTo(words);
        }
    }

    /// <summary>
    /// What a person loses by when a page leaves it out: a session that goes with a folder that is deleted, a call that runs
    /// twice, a login that others can read or that ends up in a commit, and the way in for another AI app.
    /// </summary>
    [Test]
    [Arguments("docs/reference/files.md", "| `browsers\\` |", "Let [a reinstall]")]
    [Arguments("docs/reference/files.md", "**Look for sessions before you delete a folder", "move it out first")]
    [Arguments("docs/reference/files.md", "You can delete a session's folder in Explorer", "Move out any other session")]
    [Arguments("docs/guide/sessions.md", "You can also delete the folder yourself in Explorer", "Explorer deletes that one too")]
    [Arguments("docs/guide/page.md", "Every session folder that BrowserAI knows", "that one goes too")]
    [Arguments("docs/guide/page.md", "Every session folder that BrowserAI knows", "its conversation has ended and its browser is closed")]
    [Arguments("docs/guide/slow-calls.md", "**The same call sent again", "over the same connection")]
    [Arguments("docs/guide/slow-calls.md", "**The same call sent again", "is no other call")]
    [Arguments("docs/reference/for-agents.md", "| `still_running` with a value", "is no other call")]
    [Arguments("docs/guide/remove.md", "| Data that could not be deleted", "ends in `- Copy`")]
    [Arguments("docs/guide/remove.md", "| Its place on your PATH", "ends in `\\BrowserAI.app\\current`")]
    [Arguments("docs/guide/ai-apps.md", "**Such a file keeps working.**", "is on your PATH")]
    [Arguments("docs/reference/session-tools.md", "It returns the call's own result", "do not send the original call again")]
    [Arguments("docs/reference/session-tools.md", "- The answer says whether the session still exists", "leave the folder as it is when the answer names another session in it")]
    [Arguments("docs/reference/files.md", "| `profile\\` |", "was there already")]
    [Arguments("docs/reference/limits.md", "- **BrowserAI's own folders**", "`browsers` and `instances`")]
    [Arguments("docs/reference/limits.md", "- **BrowserAI's own folders**", "still opens")]
    [Arguments("docs/reference/session-tools.md", "- A folder inside BrowserAI's own", "`browsers` and `instances`")]
    [Arguments("docs/guide/privacy.md", "**The logins are in the folder `profile`", "was there already")]
    [Arguments("docs/guide/sign-in.md", "**Take a new, empty folder", "your own user folder")]
    [Arguments("docs/guide/first-session.md", "**In a project under git", ".gitignore")]
    [Arguments("docs/reference/for-agents.md", "- Do not make a session inside", "the inner one")]
    [Arguments("docs/reference/for-agents.md", "| `Held back once, and the call is valid:`", "a second time")]
    [Arguments("README.md", "- **It runs in the background**", "unless you disabled or deleted its task")]
    [Arguments("docs/reference/browser-tools.md", "| `browser_tabs` |", "with `\"default\"`, the tab is an ordinary one")]
    [Arguments("docs/reference/browser-tools.md", "| `browser_tabs` |", "is kept in the session's profile. A trace")]
    [Arguments("README.md", "You need ", "(docs/guide/ai-apps.md#set-up-another-app)")]
    public async Task ALineOnAPageSaysWhatAPersonWouldLoseBy(string page, string line, string words)
    {
        var text = (await PagesAsync()).Single(candidate => string.Equals(candidate.Page, page, StringComparison.Ordinal)).Text;
        var found = text.Split('\n').Where(candidate => candidate.StartsWith(line, StringComparison.Ordinal)).ToList();

        await Assert.That(found.Count).IsEqualTo(1).Because($"{page} has one line that begins with '{line}'");
        await Assert.That(found.Single()).Contains(words);
    }

    /// <summary>The front page leads to the way to report a security hole, and to the way to help.</summary>
    [Test]
    [Arguments("SECURITY.md")]
    [Arguments("CONTRIBUTING.md")]
    public async Task TheFrontPageLeadsToThePagesThatGitHubShowsBesideIt(string page)
    {
        var front = (await PagesAsync()).Single(static candidate => string.Equals(candidate.Page, "README.md", StringComparison.Ordinal)).Text;

        await Assert.That(Targets("README.md", front)).Contains(page);
        await Assert.That(File.Exists(Path.Combine(RepositoryLayout.Root.FullName, page))).IsTrue();
    }

    /// <summary>
    /// Every size in MB that a page gives beside the name of a browser is what the program downloads for it, and the
    /// four pages that say what the first use costs do give it. A new Playwright changes both sizes.
    /// </summary>
    [Test]
    public async Task EveryDownloadSizeOnAPageIsTheProgramsOwn()
    {
        var known = BrowserProvisioner.FirstRunDownloadBytes.Values
            .SelectMany(static bytes => SizeFormats.Select(format => (bytes / 1_000_000d).ToString(format, CultureInfo.InvariantCulture)))
            .ToHashSet(StringComparer.Ordinal);

        var pages = await PagesAsync();
        var sizes = pages.SelectMany(static page => SizesBesideABrowser(page.Text).Select(size => (page.Page, Size: size))).ToList();

        await Assert.That(string.Join(", ", sizes.Where(found => !known.Contains(found.Size)).Select(static found => $"{found.Page}: {found.Size} MB"))).IsEmpty();
        await Assert.That(sizes.Select(static found => found.Page).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            .IsEquivalentTo(["README.md", "docs/guide/first-session.md", "docs/guide/updates.md", "docs/reference/session-tools.md"]);

        await Assert.That(string.Join(", ", SizesBesideABrowser("It downloads Chromium, 203.8 MB.\nThe log has files of 8 MB.\n"))).IsEqualTo("203.8");
    }

    /// <summary>Whoever looks for a moment in the log goes by the names of its files.</summary>
    [Test]
    public async Task TheNameOfALogFileOnThePageIsOneThatTheLogGives()
    {
        using var scratch = await ScratchDirectory.CreateAsync("log-name");
        using var writer = new RollingFileWriter(scratch.Path);

        writer.Write(LogLevel.Information, "a record");
        await writer.Swept;

        var given = Path.GetFileName(writer.CurrentFile) ?? string.Empty;
        var page = await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "docs", "reference", "files.md"));
        var shown = CodeSpan().Matches(page).Select(static span => span.Groups["text"].Value).Where(static text => text.StartsWith("browserai-", StringComparison.Ordinal)).ToList();

        await Assert.That(shown.Count).IsEqualTo(1);
        await Assert.That(Digit().Replace(shown[0], "0")).IsEqualTo(Digit().Replace(given, "0"));
    }

    private static IEnumerable<string> SizesBesideABrowser(string text) =>
        text.Split('\n')
            .Where(static line => line.Contains("Chromium", StringComparison.Ordinal) || line.Contains("Firefox", StringComparison.Ordinal))
            .SelectMany(static line => Megabytes().Matches(line))
            .Select(static match => match.Groups["size"].Value);

    /// <summary>Which of <see cref="BeforeAnInstall"/> a section does not say.</summary>
    private static IEnumerable<string> Unsaid(string section) =>
        BeforeAnInstall.Where(words => !section.Contains(words, StringComparison.Ordinal));

    /// <summary>What is wrong with one page for users, one message for each offence.</summary>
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

    /// <summary>Every file a page links to, as a path from the repository's root and without its anchor.</summary>
    private static IEnumerable<string> Targets(string page, string text)
    {
        var folder = Path.GetDirectoryName(Path.Combine(RepositoryLayout.Root.FullName, page))!;

        return RelativeLink().Matches(text)
            .Select(static match => match.Groups["target"].Value.Split('#')[0])
            .Where(static target => target.Length is not 0 && !Uri.TryCreate(target, UriKind.Absolute, out _))
            .Select(target => Path.GetRelativePath(RepositoryLayout.Root.FullName, Path.GetFullPath(Path.Combine(folder, target))).Replace('\\', '/'));
    }

    /// <summary>The front page and every page for users under <c>docs/</c>, by path from the root.</summary>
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
    private static async Task<Dictionary<string, Dictionary<string, bool>>> ServedAsync()
    {
        var snapshot = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "upstream", "snapshots", "tools-list.json")))!;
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

    /// <summary>The table row that begins with a tool's name.</summary>
    private static string? RowOf(string page, string tool) =>
        page.Split('\n').FirstOrDefault(line => line.StartsWith($"| `{tool}` |", StringComparison.Ordinal));

    /// <summary>The section under a heading, up to the next heading of its rank.</summary>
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

    [GeneratedRegex(@"\b(?<size>\d+(?:\.\d+)?) MB\b")]
    private static partial Regex Megabytes();

    [GeneratedRegex("[0-9]")]
    private static partial Regex Digit();

    [GeneratedRegex(@"`(?<text>[^`]+)`")]
    private static partial Regex CodeSpan();

    [GeneratedRegex(@"`(?<name>browser_[a-z_]+)`")]
    private static partial Regex ToolName();
}
