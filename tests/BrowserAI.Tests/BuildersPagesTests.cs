// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.IO.Enumeration;
using System.Reflection;
using System.Text.RegularExpressions;
using BrowserAI.Proxy;
using BrowserAI.Registration;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The pages for whoever builds BrowserAI leave nothing out of the lists they give: what makes a publish old,
/// the arguments of the program, the calls that are held back, and the variables, scripts and rules of the tests. The
/// commands and limits they show are those of the code, and none is too long to be read whole.
/// </summary>
/// <remarks>
/// <see cref="DocumentedSymbolTests"/> looks the other way: whether what a page names is there. No test sees
/// whether a sentence is true.
/// </remarks>
internal sealed partial class BuildersPagesTests
{
    /// <summary>A variable that a test makes up to show that the program does not pass it on.</summary>
    private const string MadeUp = "BROWSERAI_UNLISTED_VARIABLE";

    /// <summary>The most lines a page for builders may have. Whoever changes something reads the page about it first, and skims a longer one.</summary>
    private const int PageLines = 400;

    /// <summary>The most lines for a page that is a table: a reader looks one row up in it.</summary>
    private const int TableLines = 600;

    /// <summary>The folder whose rules hold for the folders of the same names in the other projects.</summary>
    private const string RulesBesideTheCode = "src/BrowserAI/";

    /// <summary>Where BrowserAI's own part of <c>.gitignore</c> begins. What stands above it is a template.</summary>
    private const string OwnPartOfTheIgnoreFile = "\n# BrowserAI\n";

    [Test]
    public async Task ThePageAboutBuildingNamesEverythingThatMakesAPublishOld()
    {
        var section = SectionOf(await PageAsync("internals/getting-started.md"), "### When to publish again");

        // What the tests look for in the record of a publish, and what the program's project writes into it by name.
        var recorded = PublishInput().Matches(await PageAsync("src/BrowserAI/BrowserAI.csproj")).Select(static match => match.Groups["file"].Value.Replace('\\', '/')).ToList();
        var makesItOld = PublishedSlice.FreshnessInputs.Select(Relative)
            .Concat(recorded)
            .Select(HowThePageNames)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        await Assert.That(string.Join(", ", recorded)).Contains("assets/BrowserAI.ico");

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
        var shown = page.Split('\n').SingleOrDefault(static line => line.StartsWith($"{AppVariables.ClaudeConfigDir}=", StringComparison.Ordinal)) ?? string.Empty;
        var homes = AppHomes.InInstallerValue(shown);

        await Assert.That(homes.Problem).IsNull();
        await Assert.That(string.Join(", ", AppVariables.KnownToday.Concat(AppHomes.ProfileVariables).Where(name => !homes.Folders.ContainsKey(name)))).IsEmpty();
        await Assert.That(AppHomes.In([.. homes.Arguments])).IsEqualTo(homes);
        await Assert.That(page).Contains($"`{AppHomes.Argument}`");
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
        await Assert.That(string.Join(", ", WrongPagesIn("$reason = @'\nRead src/BrowserAI.Core/Updates/AGENTS.md.\n'@\n"))).IsEqualTo("src/BrowserAI.Core/Updates/AGENTS.md");
        await Assert.That(WrongPagesIn("# The rules stand in AGENTS.md.\n$reason = @'\nRead src/BrowserAI/Interop/AGENTS.md.\n'@\n")).IsEmpty();
        await Assert.That(WrongPagesIn("$reason = 'nothing to read'\n")).IsNotEmpty();
    }

    /// <summary>
    /// A hook waits for files with a certain name, and starts a script by its path. When no file has that name any
    /// more, the hook stays silent and nothing turns red.
    /// </summary>
    [Test]
    public async Task EveryFileThatAHookNamesIsThere()
    {
        var files = RepositoryLayout.AllFiles.Select(Relative).ToList();
        var settings = FilesOfTheHooks().Matches(await PageAsync(".claude/settings.json")).Select(static match => match.Groups["file"].Value).ToList();
        var offences = settings.Where(file => !IsThere(file, files)).Select(static file => $".claude/settings.json: {file}").ToList();
        var named = 0;

        foreach (var hook in files.Where(static file => file.StartsWith(".claude/hooks/", StringComparison.Ordinal)))
        {
            var names = NameOfAFile().Matches(await PageAsync(hook)).Select(static match => match.Value).ToList();

            named += names.Count;
            offences.AddRange(names.Where(file => !IsThere(file, files)).Select(file => $"{hook}: {file}"));
        }

        await Assert.That(string.Join(Environment.NewLine, offences.Distinct())).IsEmpty();
        await Assert.That(settings.Count).IsGreaterThan(10);
        await Assert.That(named).IsGreaterThan(10);

        // A name alone, a name with any folder before it, a pattern with a folder, and each of them when nothing fits.
        string[] some = ["one/review.json", "src/Sessions/Lock.cs"];
        string[] fitting = ["review.json", "*review.json", "one/review.json", @"*\\Sessions\\\\*.cs"];
        string[] strange = ["view.json", "*view.json", "two/review.json", @"*\\Interop\\\\*.cs"];

        await Assert.That(fitting.All(file => IsThere(file, some))).IsTrue();
        await Assert.That(strange.Any(file => IsThere(file, some))).IsFalse();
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

        // A slash in front ties the line to the root, and the names from git have none.
        var exceptions = ignore[begins..].Split('\n').Where(static line => line.StartsWith('!', StringComparison.Ordinal)).Select(static line => line[1..].TrimStart('/')).ToList();

        await Assert.That(string.Join(", ", exceptions.Where(path => !IsHeld(path, held)))).IsEmpty();
        await Assert.That(exceptions.Count).IsGreaterThan(1);
        await Assert.That(IsHeld(".vscode/mcp.json", held)).IsFalse();
    }

    /// <summary>
    /// The ignore file has rules for names such as <c>Release</c>, at any depth. In a folder of the
    /// repository with such a name the files that git holds stay, and a new one is left out of every commit
    /// without a word.
    /// </summary>
    [Test]
    public async Task NoFileInGitIsCoveredByARuleOfTheIgnoreFile()
    {
        await SuiteEnvironment.RequireGitAsync();

        await Assert.That(string.Join(", ", await GitOracle.HeldAndIgnoredAsync())).IsEmpty();
        await Assert.That(await GitOracle.HeldAndIgnoredAsync("LICENSE")).Contains("LICENSE");
    }

    /// <summary>
    /// A session can lie in a folder of this checkout. What it leaves can hold logins and typed passwords, so no commit may
    /// take any of it along, also not a file to which an agent gave a name of its own.
    /// </summary>
    [Test]
    public async Task NothingThatASessionLeavesInThisCheckoutGoesIntoACommit()
    {
        await SuiteEnvironment.RequireGitAsync();

        const string Session = "tests/some session/";

        string[] left =
        [
            .. from name in (string[])
               [
                   SessionLayout.LockFileName,
                   SessionLayout.NewLockFilePattern.Replace("*", "1a2b", StringComparison.Ordinal),
                   SessionLayout.DataFileName,
                   .. SessionLayout.DataCompanionFileNames,
                   SessionLayout.LegacyRecordFileName,
                   $"{SessionLayout.ProfileFolderName}/Default/Network/Cookies",
                   $"{SessionLayout.DownloadsFolderName}/invoice.pdf",
                   $"{SessionLayout.TemporaryFolderName}/a page.tmp",
                   $"{SessionLayout.OutputFolderName}/session-1767000000000/session.md",
                   $"{SessionLayout.OutputFolderName}/{BrowserConfiguration.NewHarName(DateTimeOffset.UnixEpoch)}",
                   $"{SessionLayout.OutputFolderName}/console-2027-01-01T00-00-00-000Z.log",
                   $"{SessionLayout.OutputFolderName}/a name of the agent's own.txt",
               ]
               select Session + name,
        ];

        await Assert.That(string.Join(", ", left.Except(await GitOracle.IgnoredAsync(left), StringComparer.Ordinal))).IsEmpty();

        // What belongs in a commit stays visible.
        await Assert.That(string.Join(", ", await GitOracle.IgnoredAsync("src/BrowserAI/Sessions/SessionLock.cs", "src/BrowserAI/packages.lock.json", "upstream/payload/package-lock.json", "docs/a new page.md"))).IsEmpty();
    }

    /// <summary>
    /// A first build takes the versions that its commit was made and reviewed with. Without <c>-FromLock</c> the script
    /// takes the newest, writes them into the tree, and the build after it can stop on the difference.
    /// </summary>
    [Test]
    [Arguments("internals/getting-started.md", true)]
    [Arguments("internals/testing.md", true)]
    [Arguments("internals/upstream-review.md", false)]
    [Arguments("internals/releasing.md", false)]
    public async Task APageSaysWhetherThePayloadIsThatOfTheCommitOrTheNewest(string page, bool ofTheCommit)
    {
        var commands = PayloadCommand().Matches(await PageAsync(page)).Select(static match => match.Value).ToList();

        await Assert.That(commands).IsNotEmpty();
        await Assert.That(string.Join(", ", commands.Where(command => command.EndsWith(" -FromLock", StringComparison.Ordinal) != ofTheCommit))).IsEmpty();
    }

    /// <summary>
    /// A stamp is taken back for a red test and for a new day, and both ways have to do all of it: the changelog, the tag,
    /// the package and the six runs. So the checklist has it once, and leads there from both.
    /// </summary>
    [Test]
    public async Task ARedRunAndANewDayLeadToTheSameWayBack()
    {
        var checklist = await PageAsync("internals/releasing.md");
        var back = partOf(checklist, "Start again after the stamp");

        foreach (var from in (string[])["6. Get the owner's go", "When something is red"])
        {
            await Assert.That(partOf(checklist, from)).Contains("(#start-again-after-the-stamp)").Because(from);
        }

        foreach (var step in (string[])["git revert", "git tag -f", "[Step 1]", "[Step 2]", "[Step 4]", "[Step 5]"])
        {
            await Assert.That(back).Contains(step);
        }

        static string partOf(string page, string heading)
        {
            var start = page.IndexOf($"\n## {heading}\n", StringComparison.Ordinal);

            return start < 0 ? string.Empty : page[start..].Split("\n## ", 3) is [_, var part, ..] ? part : string.Empty;
        }
    }

    [Test]
    public async Task NoPageForBuildersIsTooLongToBeReadWhole()
    {
        var pages = BuildersPages().ToList();
        var offences = new List<string>();

        foreach (var page in pages)
        {
            offences.AddRange(TooLong(page, await PageAsync(page)));
        }

        await Assert.That(string.Join(Environment.NewLine, offences)).IsEmpty();
        await Assert.That(pages.Count).IsGreaterThan(30);

        // A page over the limit, a table that may be longer, and a table over its own limit.
        static string lines(string line, int count) => string.Concat(Enumerable.Repeat(line + "\n", count));

        await Assert.That(TooLong("a.md", lines("a line", PageLines))).IsEmpty();
        await Assert.That(TooLong("a.md", lines("a line", PageLines + 1))).IsNotEmpty();
        await Assert.That(TooLong("a.md", lines("| a | row |", PageLines + 1))).IsEmpty();
        await Assert.That(TooLong("a.md", lines("| a | row |", TableLines + 1))).IsNotEmpty();
        await Assert.That(TooLong("a.md", lines("| a | row |", PageLines / 2) + lines("a line", (PageLines / 2) + 1))).IsNotEmpty();
    }

    /// <summary>What was looked for and not found is lost when no page has it, and the next builder takes the silence for an answer.</summary>
    [Test]
    public async Task EveryPageWithFactsEndsWithWhatIsNotKnown()
    {
        var pages = BuildersPages().Where(static page => page.StartsWith("internals/facts/", StringComparison.Ordinal) && page is not ("internals/facts/README.md" or "internals/facts/numbers.md")).ToList();
        var offences = new List<string>();

        foreach (var page in pages)
        {
            if (LastSection().Match(await PageAsync(page)).Groups["title"].Value is not "Not known")
            {
                offences.Add(page);
            }
        }

        await Assert.That(string.Join(", ", offences)).IsEmpty().Because("the last part of a page with facts is '## Not known'");
        await Assert.That(pages.Count).IsGreaterThan(8);
        await Assert.That(LastSection().Match("# A\n\n## Not known\n\n- x\n\n## More\n\nb\n").Groups["title"].Value).IsEqualTo("More");
    }

    /// <summary>The rules of a folder hold for the folders of its name in the other projects too, and whoever works there does not know that.</summary>
    [Test]
    public async Task EveryFolderWithRulesElsewhereLeadsToThem()
    {
        var source = Path.Combine(RepositoryLayout.Root.FullName, "src");
        var withRules = Directory.EnumerateFiles(Path.Combine(source, "BrowserAI"), "AGENTS.md", SearchOption.AllDirectories)
            .Select(static file => Path.GetFileName(Path.GetDirectoryName(file)!))
            .ToHashSet(StringComparer.Ordinal);

        var others = Directory.EnumerateDirectories(source)
            .Where(static project => Path.GetFileName(project) is not "BrowserAI")
            .SelectMany(Directory.EnumerateDirectories)
            .Where(folder => withRules.Contains(Path.GetFileName(folder)))
            .Select(static folder => Path.GetRelativePath(RepositoryLayout.Root.FullName, folder).Replace('\\', '/'))
            .ToList();

        foreach (var folder in others)
        {
            await Assert.That(File.Exists(Path.Combine(RepositoryLayout.Root.FullName, folder, "AGENTS.md"))).IsTrue().Because(folder);
            await Assert.That(await PageAsync(folder + "/AGENTS.md")).Contains($"`{RulesBesideTheCode}{Path.GetFileName(folder)}/AGENTS.md`");
        }

        await Assert.That(withRules.Count).IsGreaterThan(3);
        await Assert.That(others.Count).IsGreaterThan(3);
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
        _ when file.StartsWith("src/", StringComparison.Ordinal) => "a file under `src/`",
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
        return string.Join('\n', await Task.WhenAll(BuildersPages().Select(PageAsync)));
    }

    private static IEnumerable<string> BuildersPages() =>
        RepositoryLayout.LinkBearingFiles.Select(Relative)
            .Where(static name => name.EndsWith(".md", StringComparison.Ordinal))
            .Where(static name => name is "AGENTS.md" or "CONTRIBUTING.md" || name.StartsWith("internals/", StringComparison.Ordinal) || name.StartsWith("src/", StringComparison.Ordinal));

    /// <summary>What to do about a page over its limit, or nothing. It is a table when two thirds of what is written on it are rows.</summary>
    private static IEnumerable<string> TooLong(string page, string text)
    {
        var written = text.Split('\n').Where(static line => line.Length > 0).ToList();
        var limit = written.Count(static line => line.StartsWith('|', StringComparison.Ordinal)) * 3 > written.Count * 2 ? TableLines : PageLines;
        var lines = text.Count(static letter => letter is '\n');

        if (lines > limit)
        {
            yield return string.Create(CultureInfo.InvariantCulture, $"{page}: {lines} lines, and it may have {limit}. Divide it by subject, and let the index name both");
        }
    }

    /// <summary>
    /// Whether one of the files has this name, or fits this pattern. A star at the front stands for the folders, so the name
    /// behind it counts as a whole.
    /// </summary>
    private static bool IsThere(string file, IEnumerable<string> files)
    {
        var pattern = "*/" + Backslashes().Replace(file, "/").TrimStart('*', '/');

        return files.Any(name => FileSystemName.MatchesSimpleExpression(pattern, "/" + name, ignoreCase: false));
    }

    private static string Relative(FileInfo file) =>
        Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName).Replace('\\', '/');

    [GeneratedRegex(@"const string \w*Argument = ""(?<name>--?[A-Za-z][A-Za-z-]*)"";")]
    private static partial Regex ArgumentConstant();

    /// <summary>A file that the program's project names, and not a pattern, among what a publish is made from.</summary>
    [GeneratedRegex(@"(?<=<PublishInput Include=""[^""]*)\$\(PublishInputRoot\)(?<file>[^;""*]+)(?=[;""])")]
    private static partial Regex PublishInput();

    [GeneratedRegex(@"\bBROWSERAI_[A-Z]+(?:_[A-Z]+)*\b")]
    private static partial Regex Variable();

    [GeneratedRegex(@"(?ms)^\$\w+ = @'\r?$.*?^'@")]
    private static partial Regex HereString();

    [GeneratedRegex(@"[\w./-]*\w\.md\b")]
    private static partial Regex PageName();

    /// <summary>The files a hook waits for, as the settings write them, and the script it starts.</summary>
    [GeneratedRegex(@"(?:""if"": ""\w+\(|-File )(?<file>[^\s"")]+)")]
    private static partial Regex FilesOfTheHooks();

    [GeneratedRegex(@"(?<![\w./\\*-])\w[\w./-]*\.(?:json|md|slnx|ps1|cs|txt)\b")]
    private static partial Regex NameOfAFile();

    [GeneratedRegex(@"\\+")]
    private static partial Regex Backslashes();

    [GeneratedRegex(@"(?ms)^ *```.*?^ *```")]
    private static partial Regex CodeBlock();

    [GeneratedRegex(@"\bgit push\b|\bgh (?:api|release (?:create|edit|upload))\b")]
    private static partial Regex Sends();

    /// <summary>The last heading of the second level.</summary>
    [GeneratedRegex(@"\n## (?<title>[^\n]+)(?!.*\n## )", RegexOptions.Singleline)]
    private static partial Regex LastSection();

    [GeneratedRegex(@"pwsh -File build/payload/Build-Payload\.ps1(?: -\w+)*")]
    private static partial Regex PayloadCommand();

    [GeneratedRegex(@"\b(?:Next|Previous): \[[^\]]+\]")]
    private static partial Regex Neighbour();
}
