// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Reflection;
using System.Text.RegularExpressions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// What the building documents name in this repository exists: a type and its member, a test class, a
/// file. A page that names something that is gone sends its reader looking for nothing.
/// </summary>
internal sealed partial class DocumentedSymbolTests
{
    private const BindingFlags Any =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;

    private static ILookup<string, Type> OurTypes { get; } = new[]
    {
        typeof(DocumentedSymbolTests).Assembly,
        typeof(BrowserAI.Protocol.StdioChannel).Assembly,
        typeof(BrowserAI.Registration.RegistrationTarget).Assembly,
        typeof(BrowserAI.App.AppState).Assembly,
    }.SelectMany(assembly => assembly.GetTypes()).ToLookup(type => type.Name.Split('`')[0], StringComparer.Ordinal);

    private static HashSet<string> OurMembers { get; } = OurTypes
        .SelectMany(types => types)
        .SelectMany(type => type.GetMembers(Any).Select(member => member.Name).Append(type.Name))
        .ToHashSet(StringComparer.Ordinal);

    [Test]
    public async Task EverythingADocumentNamesInThisRepositoryExists()
    {
        var offences = new List<string>();
        var checkedNames = 0;

        foreach (var file in RepositoryLayout.AllFiles)
        {
            var name = Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName).Replace('\\', '/');

            if (!IsABuildersPage(name))
            {
                continue;
            }

            foreach (var span in SpansIn(await File.ReadAllTextAsync(file.FullName)))
            {
                checkedNames += IsOurs(span) ? 1 : 0;

                if (IsGone(span))
                {
                    offences.Add($"{name}: `{span}` does not exist");
                }
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offences.Distinct())).IsEmpty();
        await Assert.That(checkedNames).IsGreaterThan(100);
    }

    /// <summary>
    /// A type that is gone looks like the type of another program, so the test above passes over it. Here every name with
    /// small and capital letters has to be somewhere in the code. The pages with facts are about other programs, and only what
    /// relies on a fact is ours.
    /// </summary>
    [Test]
    public async Task EveryNameOfOurOwnOnAPageIsInTheCode()
    {
        var code = new HashSet<string>(StringComparer.Ordinal);

        foreach (var file in RepositoryLayout.SourceAndScriptFiles.Concat(RepositoryLayout.BuildFiles))
        {
            code.UnionWith(Name().Matches(await RepositoryLayout.ReadCodeAsync(file)).Select(static match => match.Value));

            // A part of a class in a file of its own is called by the name of that file.
            code.UnionWith(Path.GetFileNameWithoutExtension(file.Name).Split('.'));
        }

        var offences = new List<string>();
        var named = 0;

        foreach (var file in RepositoryLayout.AllFiles)
        {
            var name = Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName).Replace('\\', '/');

            if (!IsABuildersPage(name))
            {
                continue;
            }

            var names = OurNamesIn(name, await File.ReadAllTextAsync(file.FullName)).ToList();

            named += names.Count;
            offences.AddRange(names.Where(type => !code.Contains(type)).Select(type => $"{name}: `{type}` is nowhere in the code"));
        }

        await Assert.That(string.Join(Environment.NewLine, offences.Distinct())).IsEmpty();
        await Assert.That(named).IsGreaterThan(500);

        const string Page = "Windows has `SetThreadDpiAwarenessContext`.\n- **Relied on by:** `NobodyWroteThis.Member`, `browser_tabs`\n";

        await Assert.That(string.Join(", ", OurNamesIn("internals/facts/windows.md", Page))).IsEqualTo("NobodyWroteThis");
        await Assert.That(string.Join(", ", OurNamesIn("internals/architecture.md", Page))).IsEqualTo("SetThreadDpiAwarenessContext, NobodyWroteThis");
        await Assert.That(code.Contains("Nobody" + "WroteThisEither")).IsFalse();
    }

    /// <summary>
    /// A comment or a script that sends somebody to a page names one that is there, in the case it has. In a source
    /// file only the comments count, because a text in the code can be an example. The record of a release names the
    /// pages of its day.
    /// </summary>
    [Test]
    public async Task EveryPageThatACommentOrAScriptNamesIsThere()
    {
        var pages = RepositoryLayout.AllFiles.Select(static file => Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName).Replace('\\', '/')).ToHashSet(StringComparer.Ordinal);
        var offences = new List<string>();
        var named = 0;

        foreach (var file in RepositoryLayout.AllFiles)
        {
            var name = Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName).Replace('\\', '/');
            var suffix = Path.GetExtension(name);

            if (name.StartsWith("internals/releases/", StringComparison.Ordinal) || suffix is not (".cs" or ".ps1" or ".sh" or ".mjs" or ".json" or ".csproj" or ".props" or ".targets" or ".gitattributes" or ".gitignore"))
            {
                continue;
            }

            var text = await File.ReadAllTextAsync(file.FullName);

            foreach (var page in PagesIn(suffix is ".cs" ? Commentary.Of(text, suffix) : text))
            {
                named++;

                if (!pages.Contains(page))
                {
                    offences.Add($"{name}: {page}");
                }
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offences.Distinct())).IsEmpty();
        await Assert.That(named).IsGreaterThan(80);
        await Assert.That(string.Join("|", PagesIn("See <c>internals/facts/windows.md</c>, (docs/README.md) and tests/a/internals/b.md."))).IsEqualTo("internals/facts/windows.md|docs/README.md");
    }

    [Test]
    [Arguments("DocumentedSymbolTests.NobodyWroteThis", true)]
    [Arguments("NobodyWroteThisTests", true)]
    [Arguments("NobodyWroteThisTests.EveryRow", true)]
    [Arguments("tests/BrowserAI.Tests/NobodyWroteThis.cs", true)]
    [Arguments("ATestThatNobodyWroteStandsOnAPageAllTheSame", true)]
    [Arguments("DocumentedSymbolTests.EverythingADocumentNamesInThisRepositoryExists", false)]
    [Arguments("DocumentedSymbolTests", false)]
    [Arguments("EverythingADocumentNamesInThisRepositoryExists", false)]
    [Arguments("IncludeSourceRevisionInInformationalVersion", false)]
    [Arguments("tests/BrowserAI.Tests/DocumentedSymbolTests.cs", false)]
    [Arguments("tests/BrowserAI.Tests", false)]
    [Arguments("Thread.Sleep", false)]
    [Arguments("dotnet test", false)]
    public async Task ANameThatIsGoneIsFoundAndAnotherProgramsNameIsLeftAlone(string span, bool gone) =>
        await Assert.That(IsGone(span)).IsEqualTo(gone);

    private static bool IsABuildersPage(string name) =>
        name.EndsWith(".md", StringComparison.Ordinal)
        && (name is "AGENTS.md" or "CONTRIBUTING.md" or "TODO.md"
            || name.StartsWith("internals/", StringComparison.Ordinal)
            || name.StartsWith("src/", StringComparison.Ordinal));

    private static IEnumerable<string> PagesIn(string text) =>
        NamedPage().Matches(text).Select(static match => match.Value);

    private static IEnumerable<string> SpansIn(string page) =>
        CodeSpan().Matches(FencedBlock().Replace(page, string.Empty)).Select(match => match.Groups["code"].Value.Trim());

    /// <summary>The types and members that a page says are ours, without what stands behind the dot.</summary>
    private static IEnumerable<string> OurNamesIn(string page, string text)
    {
        var isAboutAnotherProgram = page.StartsWith("internals/facts/", StringComparison.Ordinal);

        return FencedBlock().Replace(text, string.Empty).Split('\n')
            .Where(line => !isAboutAnotherProgram || line.Contains("**Relied on by:**", StringComparison.Ordinal))
            .SelectMany(SpansIn)
            .Select(static span => NameWithSmallLetters().Match(span).Groups["type"].Value)
            .Where(static type => type.Length > 0);
    }

    private static bool IsOurs(string span) =>
        RepositoryPath().IsMatch(span) || TestClass().IsMatch(span) || LongName().IsMatch(span)
        || (Member().Match(span) is { Success: true } member && OurTypes.Contains(member.Groups["type"].Value));

    private static bool IsGone(string span)
    {
        if (RepositoryPath().IsMatch(span))
        {
            var path = Path.Combine(RepositoryLayout.Root.FullName, span);

            return !File.Exists(path) && !Directory.Exists(path);
        }

        if (TestClass().Match(span) is { Success: true } test && !OurTypes.Contains(test.Groups["type"].Value))
        {
            return true;
        }

        if (LongName().IsMatch(span))
        {
            return !OurMembers.Contains(span);
        }

        return Member().Match(span) is { Success: true } named
            && OurTypes.Contains(named.Groups["type"].Value)
            && OurTypes[named.Groups["type"].Value].All(type => type.GetMember(named.Groups["member"].Value, Any).Length is 0);
    }

    /// <summary>A page of ours by its path from the root.</summary>
    [GeneratedRegex(@"(?<![\w./\\-])(?:internals|docs|changelog)/(?:[\w.-]+/)*[\w.-]+\.md\b")]
    private static partial Regex NamedPage();

    [GeneratedRegex(@"`(?<code>[^`\n]+)`")]
    private static partial Regex CodeSpan();

    [GeneratedRegex(@"(?ms)^\s*```.*?^\s*```")]
    private static partial Regex FencedBlock();

    [GeneratedRegex(@"^(?:src|tests|build|docs|internals|changelog|assets|third-party|upstream-snapshots)/[\w./\-]*$")]
    private static partial Regex RepositoryPath();

    [GeneratedRegex(@"^(?<type>[A-Z]\w*Tests)(?:\.\w+)?$")]
    private static partial Regex TestClass();

    /// <summary>A name of eight words or more without its class. Only a test of ours is called like that.</summary>
    [GeneratedRegex(@"^(?:[A-Z][a-z0-9]+|A){8,}$")]
    private static partial Regex LongName();

    [GeneratedRegex(@"^(?<type>[A-Z]\w*)\.(?<member>[A-Z]\w*)(?:\(\))?$")]
    private static partial Regex Member();

    [GeneratedRegex(@"\b[A-Z]\w*")]
    private static partial Regex Name();

    /// <summary>A name in capitals only is one of Windows or of a variable.</summary>
    [GeneratedRegex(@"^(?<type>[A-Z]\w*[a-z]\w*)(?:\.[A-Z]\w*)?(?:\(\))?$")]
    private static partial Regex NameWithSmallLetters();
}
