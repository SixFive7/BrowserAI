// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.RegularExpressions;

namespace BrowserAI.Tests;

/// <summary>
/// The house rule on names: one thing has one name on every page, so that whoever searches for the word they
/// just learned finds all of it.
/// </summary>
internal sealed partial class HouseRuleTests
{
    /// <summary>
    /// The words that a page may not use, with the one to use. A word that can mean something else, such as
    /// notice, client or child, is not here, because a page may need it for that.
    /// </summary>
    private static readonly (Regex Word, string Instead)[] OtherNames =
    [
        (Toast(), "notification"),
        (TheCoordinator(), "the background"),
        (Dashboard(), "the page; the dashboard is Playwright's"),
        (SettingsPage(), "*Your AI apps*"),
        (HarnessAlone(), "AI app, or the test class by its name"),
        (PlaywrightsServer(), "the browser server"),
        (KnowledgeBase(), "the facts"),
    ];

    [Test]
    public async Task EveryPageCallsAThingByItsOneName()
    {
        var offences = new List<string>();
        var pages = 0;

        foreach (var file in RepositoryLayout.AllFiles)
        {
            var name = Relative(file).Replace('\\', '/');

            if (Path.GetExtension(name) is not ".md" || !SaysWhatIsTrueNow(name))
            {
                continue;
            }

            pages++;
            offences.AddRange(OtherNamesIn(await File.ReadAllTextAsync(file.FullName)).Select(offence => $"{name}: {offence}"));
        }

        await Assert.That(string.Join(Environment.NewLine, offences)).IsEmpty()
            .Because("the list of words in internals/README.md says how each thing is called");
        await Assert.That(pages).IsGreaterThan(50);
    }

    [Test]
    [Arguments("A toast says that an update is ready.")]
    [Arguments("The coordinator holds the sessions.")]
    [Arguments("Open the dashboard from the Start Menu.")]
    [Arguments("Switch it off on the settings page.")]
    [Arguments("The setup page lists the apps.")]
    [Arguments("Each harness starts a relay.")]
    [Arguments("Playwright's server answers.")]
    [Arguments("It is in the knowledge base.")]
    [Arguments("See [the kb](https://example.invalid/kb).")]
    public async Task AWordThatIsNotTheOneNameIsFound(string text) =>
        await Assert.That(OtherNamesIn(text).Count).IsEqualTo(1);

    [Test]
    [Arguments("`Toast` is its name in the code, and `UpdateToastContent` writes it.")]
    [Arguments("DeepSeek Harness gives a call up after 60 seconds.")]
    [Arguments("Playwright's dashboard is not offered.")]
    [Arguments("Chromium's own settings page writes it.")]
    [Arguments("Playwright's MCP server is `@playwright/mcp`.")]
    [Arguments("See [the file](https://example.invalid/toast.cs), 48 KB of it.")]
    [Arguments("```\ndashboard\n```")]
    public async Task AWordOfSomebodyElseOrOfTheCodePasses(string text) =>
        await Assert.That(string.Join(Environment.NewLine, OtherNamesIn(text))).IsEmpty();

    private static List<string> OtherNamesIn(string text)
    {
        var body = LinkTarget().Replace(CodeSpan().Replace(FencedBlock().Replace(text, string.Empty), "``"), "]()");

        return
        [
            .. from other in OtherNames
               from Match hit in other.Word.Matches(body)
               select $"'{hit.Value}' is {other.Instead} -- {Excerpt(body, hit.Index)}",
        ];
    }

    [GeneratedRegex(@"(?i:\btoasts?\b)")]
    private static partial Regex Toast();

    [GeneratedRegex(@"(?i:\bcoordinators?\b)")]
    private static partial Regex TheCoordinator();

    /// <summary>The word stands for BrowserAI's page unless its line speaks of Playwright.</summary>
    [GeneratedRegex(@"(?i:(?<!Playwright.*)\bdashboards?\b(?!.*Playwright))")]
    private static partial Regex Dashboard();

    [GeneratedRegex(@"(?i:\bset-?up page\b|(?<!\bown )\bsettings page\b)")]
    private static partial Regex SettingsPage();

    [GeneratedRegex(@"(?i:(?<!\bDeepSeek )\bharness(?:es)?\b)")]
    private static partial Regex HarnessAlone();

    [GeneratedRegex(@"(?i:\b(?:Playwright|session)'s server\b)")]
    private static partial Regex PlaywrightsServer();

    /// <summary>In small letters, because KB is a size.</summary>
    [GeneratedRegex(@"(?i:\bknowledge base\b)|\bkb\b")]
    private static partial Regex KnowledgeBase();

    /// <summary>Where a link leads. The words that a reader sees stand before it.</summary>
    [GeneratedRegex(@"\]\([^)\s]*\)")]
    private static partial Regex LinkTarget();
}
