// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using BrowserAI.Proxy;
using BrowserAI.Registration;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The pages for whoever builds BrowserAI leave nothing out of the lists they give: what makes a publish old,
/// the arguments of the program, the calls that are held back, and the variables, scripts and rules of the tests. The
/// commands and limits they show are those of the code.
/// </summary>
/// <remarks>
/// <see cref="DocumentedSymbolTests"/> looks the other way: whether what a page names is there. No test sees
/// whether a sentence is true.
/// </remarks>
internal sealed partial class BuildersPagesTests
{
    /// <summary>A variable that a test makes up to show that the program does not pass it on.</summary>
    private const string MadeUp = "BROWSERAI_UNLISTED_VARIABLE";

    /// <summary>Where BrowserAI's own part of <c>.gitignore</c> begins. What stands above it is a template.</summary>
    private const string OwnPartOfTheIgnoreFile = "\n# BrowserAI\n";

    [Test]
    public async Task ThePageAboutBuildingNamesEverythingThatMakesAPublishOld()
    {
        var section = SectionOf(await PageAsync("internals/getting-started.md"), "### When to publish again");

        // The version counts the commits, so a commit makes a publish old without a file that changed.
        var makesItOld = PublishedSlice.FreshnessInputs.Select(file => HowThePageNames(Relative(file)))
            .Append("every commit")
            .Distinct(StringComparer.Ordinal)
            .ToList();

        await Assert.That(Unnamed(makesItOld, section)).IsEmpty();
        await Assert.That(makesItOld.Count).IsGreaterThan(5);

        // One kind taken out of the page is missed, and a kind that nobody thought of is asked for by its name.
        await Assert.That(Unnamed(makesItOld, section.Replace("`third-party/`", string.Empty, StringComparison.Ordinal))).IsEqualTo("`third-party/`");
        await Assert.That(HowThePageNames("some/other.file")).IsEqualTo("`some/other.file`");
    }

    /// <summary>A program that is not installed has no task that starts its background, so whoever built it has to know the two starts.</summary>
    [Test]
    public async Task ThePageAboutBuildingStartsTheProgramThatIsPublished()
    {
        var page = await PageAsync("internals/getting-started.md");
        var published = Path.GetRelativePath(RepositoryLayout.Root.FullName, PublishedSlice.Executable).Replace('\\', '/');

        await Assert.That(Unnamed([PublishedSlice.PublishCommand, published], page)).IsEmpty();
        await Assert.That(page).Contains($"\"{Program.BackgroundArgument} {Program.DataRootArgument} ");
        await Assert.That(page).Contains($"\"{Program.DataRootArgument} ");
    }

    /// <summary>A list with a mistake in it, or without the folders of the profile, makes a test copy that sets up nothing.</summary>
    [Test]
    public async Task TheListOfFoldersThatThePageAboutBuildingShowsIsOneThatTheInstallerTakes()
    {
        var page = await PageAsync("internals/getting-started.md");
        var shown = page.Split('\n').SingleOrDefault(static line => line.StartsWith($"{HarnessVariables.ClaudeConfigDir}=", StringComparison.Ordinal)) ?? string.Empty;
        var homes = HarnessHomes.InInstallerValue(shown);

        await Assert.That(homes.Problem).IsNull();
        await Assert.That(string.Join(", ", HarnessVariables.KnownToday.Concat(HarnessHomes.ProfileVariables).Where(name => !homes.Folders.ContainsKey(name)))).IsEmpty();
        await Assert.That(HarnessHomes.In([.. homes.Arguments])).IsEqualTo(homes);
        await Assert.That(page).Contains($"`{HarnessHomes.Argument}`");
    }

    /// <summary>One limit for every text would have a refusal cut short that has to carry a tool's whole definition.</summary>
    [Test]
    [Arguments("AGENTS.md")]
    [Arguments("internals/decisions/tools.md")]
    public async Task APageThatSaysHowLongATextForAnAiMayBeNamesBothLimits(string page)
    {
        var descriptions = ClientTruncationBudget.Characters.ToString("N0", CultureInfo.InvariantCulture);
        var errors = ClientTruncationBudget.ErrorResultCharacters.ToString("N0", CultureInfo.InvariantCulture);
        var lines = (await PageAsync(page)).Split('\n').Where(line => line.Contains($"{descriptions} characters", StringComparison.Ordinal)).ToList();

        await Assert.That(lines.Count).IsGreaterThan(0);
        await Assert.That(string.Join('\n', lines.Where(line => !line.Contains($"an error in {errors}", StringComparison.Ordinal)))).IsEmpty();
    }

    /// <summary>The owner's go comes in step 6, and no command before it may take anything off the PC.</summary>
    [Test]
    public async Task NoCommandOfAReleaseSendsAnythingBeforeTheOwnersGo()
    {
        var page = await PageAsync("internals/releasing.md");
        var go = page.IndexOf("\n## 6. ", StringComparison.Ordinal);

        await Assert.That(go).IsGreaterThan(0);
        await Assert.That(string.Join('\n', SendingIn(page[..go]))).IsEmpty();

        // Publishing comes after it, by commands that this does see.
        await Assert.That(SendingIn(page[go..])).IsNotEmpty();
    }

    [Test]
    public async Task ThePageAboutTheProgramNamesEveryArgumentItHas()
    {
        var declared = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var file in RepositoryLayout.ProductSourceFiles)
        {
            declared.UnionWith(ArgumentConstant().Matches(await File.ReadAllTextAsync(file.FullName)).Select(static match => $"`{match.Groups["name"].Value}`"));
        }

        var page = await PageAsync("internals/architecture.md");

        await Assert.That(Unnamed(declared, page)).IsEmpty();
        await Assert.That(Unnamed(["`--mcp`", "`--nobody-has-this`"], page)).IsEqualTo("`--nobody-has-this`");
        await Assert.That(declared.Count).IsGreaterThan(15);
    }

    /// <summary>A model that reads one of these as an error goes another way, so whoever works on them has to know all of them.</summary>
    [Test]
    [Arguments("internals/architecture.md")]
    [Arguments("src/BrowserAI/Sessions/AGENTS.md")]
    public async Task APageThatSaysWhichCallsAreHeldBackNamesAllOfThem(string page)
    {
        var holdBacks = typeof(SessionErrors)
            .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Select(static method => method.Name)
            .Where(static name => name.EndsWith("HeldBack", StringComparison.Ordinal))
            .Append(nameof(SessionErrors.ToolListPredatesThisServer))
            .Select(static name => $"`{nameof(SessionErrors)}.{name}`")
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var text = await PageAsync(page);

        await Assert.That(Unnamed(holdBacks, text)).IsEmpty();
        await Assert.That(Unnamed(holdBacks, text.Replace(holdBacks[0], string.Empty, StringComparison.Ordinal))).IsEqualTo(holdBacks[0]);
        await Assert.That(holdBacks.Count).IsGreaterThan(3);
    }

    /// <summary>
    /// A hook speaks for files in several folders, so it names a page by its whole path, and that page is there.
    /// </summary>
    [Test]
    public async Task AHookNamesThePageToReadByAPathThatIsThere()
    {
        var hooks = RepositoryLayout.AllFiles.Where(static file => Relative(file).StartsWith(".claude/hooks/", StringComparison.Ordinal)).ToList();
        var offences = new List<string>();

        foreach (var hook in hooks)
        {
            offences.AddRange(WrongPagesIn(await File.ReadAllTextAsync(hook.FullName)).Select(page => $"{Relative(hook)}: {page}"));
        }

        await Assert.That(string.Join(Environment.NewLine, offences)).IsEmpty();
        await Assert.That(hooks.Count).IsGreaterThan(1);

        await Assert.That(string.Join(", ", WrongPagesIn("$reason = @'\nThis directory has its own AGENTS.md. Read it.\n'@\n"))).IsEqualTo("AGENTS.md");
        await Assert.That(string.Join(", ", WrongPagesIn("$reason = @'\nRead src/BrowserAI.Core/Interop/AGENTS.md.\n'@\n"))).IsEqualTo("src/BrowserAI.Core/Interop/AGENTS.md");
        await Assert.That(WrongPagesIn("# The rules stand in AGENTS.md.\n$reason = @'\nRead src/BrowserAI/Interop/AGENTS.md.\n'@\n")).IsEmpty();
        await Assert.That(WrongPagesIn("$reason = 'nothing to read'\n")).IsNotEmpty();
    }

    [Test]
    public async Task EveryVariableOfTheTestsAndScriptsIsOnAPage()
    {
        var read = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var file in RepositoryLayout.SourceAndScriptFiles.Where(static file => !Relative(file).StartsWith("src/", StringComparison.Ordinal)))
        {
            read.UnionWith(Variable().Matches(await File.ReadAllTextAsync(file.FullName)).Select(static match => match.Value));
        }

        await Assert.That(read.Remove(MadeUp)).IsTrue();

        var pages = await EveryPageAsync();

        await Assert.That(Unnamed(read.Select(static name => $"`{name}`"), pages)).IsEmpty();
        await Assert.That(Unnamed([$"`{MadeUp}`"], pages)).IsEqualTo($"`{MadeUp}`");
        await Assert.That(read.Count).IsGreaterThan(8);
    }

    [Test]
    public async Task EveryScriptOfTheBuildIsOnAPage()
    {
        var scripts = RepositoryLayout.SourceAndScriptFiles.Select(Relative).Where(static name => name.StartsWith("build/", StringComparison.Ordinal)).ToList();
        var pages = await EveryPageAsync();

        await Assert.That(Unnamed(scripts, pages)).IsEmpty();
        await Assert.That(Unnamed(["build/No-Such-Script.ps1"], pages)).IsEqualTo("build/No-Such-Script.ps1");
        await Assert.That(scripts.Count).IsGreaterThan(10);
    }

    /// <summary>A rule that only a red test tells is a rule that everybody finds out too late.</summary>
    /// <remarks>A test with arguments is a control of a rule and no rule.</remarks>
    [Test]
    public async Task EveryRuleOfHouseRuleTestsIsOnAPage()
    {
        var rules = typeof(HouseRuleTests)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(static method => Carries(method, "TestAttribute") && !Carries(method, "ArgumentsAttribute"))
            .Select(static method => method.Name)
            .ToList();

        var pages = await EveryPageAsync();

        await Assert.That(Unnamed(rules, pages)).IsEmpty();
        await Assert.That(Unnamed([nameof(EveryRuleOfHouseRuleTestsIsOnAPage)], pages)).IsNotEmpty();
        await Assert.That(rules.Count).IsGreaterThan(20);
    }

    /// <summary>An exception in <c>.gitignore</c> for a file that is gone sends whoever reads it looking for that file.</summary>
    [Test]
    public async Task EveryExceptionInOurPartOfTheIgnoreFileIsForAFileInGit()
    {
        await SuiteEnvironment.RequireGitAsync();

        var ignore = (await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, ".gitignore"))).ReplaceLineEndings("\n");
        var held = await GitOracle.RepositoryFilesAsync();
        var begins = ignore.IndexOf(OwnPartOfTheIgnoreFile, StringComparison.Ordinal);

        await Assert.That(begins).IsGreaterThan(0);

        var exceptions = ignore[begins..].Split('\n').Where(static line => line.StartsWith('!', StringComparison.Ordinal)).Select(static line => line[1..]).ToList();

        await Assert.That(string.Join(", ", exceptions.Where(path => !IsHeld(path, held)))).IsEmpty();
        await Assert.That(exceptions.Count).IsGreaterThan(1);
        await Assert.That(IsHeld(".vscode/mcp.json", held)).IsFalse();
    }

    /// <summary><c>internals</c> is looked things up in and not read from front to back. The index is the one way through it.</summary>
    [Test]
    public async Task NoPageOfInternalsNamesANextOne()
    {
        var pages = RepositoryLayout.LinkBearingFiles.Select(Relative).Where(static name => name.StartsWith("internals/", StringComparison.Ordinal)).ToList();
        var offences = new List<string>();

        foreach (var page in pages)
        {
            offences.AddRange(Neighbour().Matches(await PageAsync(page)).Select(match => $"{page}: {match.Value}"));
        }

        await Assert.That(string.Join(Environment.NewLine, offences)).IsEmpty();
        await Assert.That(pages.Count).IsGreaterThan(15);
        await Assert.That(Neighbour().IsMatch("Previous: [Build and test] | Next: [The scope]")).IsTrue();
    }

    /// <summary>Which of these names a text does not hold.</summary>
    private static string Unnamed(IEnumerable<string> names, string text) =>
        string.Join(", ", names.Where(name => !text.Contains(name, StringComparison.Ordinal)));

    /// <summary>The words by which the page about building covers a file, and its own path for a file of no known kind.</summary>
    private static string HowThePageNames(string file) => Path.GetExtension(file) switch
    {
        ".cs" when file.StartsWith("src/", StringComparison.Ordinal) => "C# file under `src/`",
        ".csproj" => "(`.csproj`)",
        ".props" or ".targets" when file.StartsWith("build/", StringComparison.Ordinal) => "`.targets` file under `build/`",
        _ when file.StartsWith("third-party/", StringComparison.Ordinal) => "`third-party/`",
        _ => $"`{file}`",
    };

    /// <summary>
    /// The pages in a hook's text that are named without a folder or are not there, and a remark when it names none.
    /// Only the text it gives to an agent counts, and not its comments.
    /// </summary>
    private static List<string> WrongPagesIn(string hook)
    {
        var pages = HereString().Matches(hook).SelectMany(static text => PageName().Matches(text.Value)).Select(static match => match.Value).ToList();

        return pages.Count is 0
            ? ["names no page to read"]
            : [.. pages.Where(static page => !page.Contains('/', StringComparison.Ordinal) || !File.Exists(Path.Combine(RepositoryLayout.Root.FullName, page)))];
    }

    /// <summary>The lines in a page's blocks of code that send something to GitHub.</summary>
    private static List<string> SendingIn(string page) =>
        [.. CodeBlock().Matches(page).SelectMany(static block => block.Value.Split('\n')).Where(static line => Sends().IsMatch(line)).Select(static line => line.Trim())];

    private static bool Carries(MethodInfo method, string attribute) =>
        method.CustomAttributes.Any(data => string.Equals(data.AttributeType.Name, attribute, StringComparison.Ordinal));

    private static bool IsHeld(string path, IEnumerable<string> held) =>
        held.Any(file => path.EndsWith('/', StringComparison.Ordinal) ? file.StartsWith(path, StringComparison.Ordinal) : string.Equals(file, path, StringComparison.Ordinal));

    /// <summary>The text under a heading, up to the next heading.</summary>
    private static string SectionOf(string page, string heading)
    {
        var begins = page.IndexOf($"\n{heading}\n", StringComparison.Ordinal);

        if (begins < 0)
        {
            throw new InvalidOperationException($"No page section is called '{heading}' any more.");
        }

        var ends = page.IndexOf("\n#", begins + heading.Length + 1, StringComparison.Ordinal);

        return ends < 0 ? page[begins..] : page[begins..ends];
    }

    private static async Task<string> PageAsync(string page) =>
        (await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, page))).ReplaceLineEndings("\n");

    /// <summary>Every page for builders as one text: those of <c>internals</c>, and the rules beside the code.</summary>
    private static async Task<string> EveryPageAsync()
    {
        var pages = RepositoryLayout.LinkBearingFiles.Select(Relative)
            .Where(static name => name.EndsWith(".md", StringComparison.Ordinal))
            .Where(static name => name is "AGENTS.md" or "CONTRIBUTING.md" || name.StartsWith("internals/", StringComparison.Ordinal) || name.StartsWith("src/", StringComparison.Ordinal));

        return string.Join('\n', await Task.WhenAll(pages.Select(PageAsync)));
    }

    private static string Relative(FileInfo file) =>
        Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName).Replace('\\', '/');

    [GeneratedRegex(@"const string \w*Argument = ""(?<name>--?[A-Za-z][A-Za-z-]*)"";")]
    private static partial Regex ArgumentConstant();

    [GeneratedRegex(@"\bBROWSERAI_[A-Z]+(?:_[A-Z]+)*\b")]
    private static partial Regex Variable();

    [GeneratedRegex(@"(?ms)^\$\w+ = @'\r?$.*?^'@")]
    private static partial Regex HereString();

    [GeneratedRegex(@"[\w./-]*\w\.md\b")]
    private static partial Regex PageName();

    [GeneratedRegex(@"(?ms)^ *```.*?^ *```")]
    private static partial Regex CodeBlock();

    [GeneratedRegex(@"\bgit push\b|\bgh (?:api|release (?:create|edit|upload))\b")]
    private static partial Regex Sends();

    [GeneratedRegex(@"\b(?:Next|Previous): \[[^\]]+\]")]
    private static partial Regex Neighbour();
}
