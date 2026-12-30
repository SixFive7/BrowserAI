// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;

namespace BrowserAI.Tests;

/// <summary>
/// Finds the repository root from the running test assembly, and lists the files the tests read as
/// text.
/// </summary>
/// <remarks>
/// The root is where <c>Directory.Packages.props</c> is, and not where <c>.git</c> is, because the
/// suite also runs on an export with no git in it.
/// </remarks>
internal static class RepositoryLayout
{
    private const string RootMarker = "Directory.Packages.props";

    /// <summary>
    /// Directory names that never hold this repository's own hand-written files, wherever in the tree
    /// they appear.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Skipped during the walk and not filtered afterwards, because a <c>node_modules</c> holds tens of
    /// thousands of files.
    /// </para>
    /// <para>
    /// This field has to stay above every member that reads it. Static field initializers run in
    /// textual order, so below <see cref="AllFiles"/> it would still be empty when that walk
    /// runs, and every scan would read <c>.work\</c> too without a word.
    /// </para>
    /// </remarks>
    private static readonly string[] NotOursAnywhere =
        [".git", ".vs", ".work", "bin", "obj", "node_modules"];

    /// <summary>Build output that exists at the repository root and only there.</summary>
    /// <remarks>
    /// A list of its own, because a name in <see cref="NotOursAnywhere"/> matches at any depth and in
    /// any case: <c>artifacts</c> there would also skip <c>src\BrowserAI\Artifacts\</c>, which is
    /// product source, and <c>payload</c> would skip <c>upstream\payload\</c>, which is in git.
    /// </remarks>
    private static readonly string[] NotOursAtTheRoot =
        ["artifacts", "payload", "Releases", "TestResults"];

    /// <summary>The repository root directory.</summary>
    public static DirectoryInfo Root { get; } = FindRoot();

    /// <summary>
    /// The files with the sections of released versions, from the root. They are a history by nature, and their
    /// links lead to the files of their day.
    /// </summary>
    public static IReadOnlyList<string> Changelogs { get; } = ["CHANGELOG.md", "changelog/1.x.md"];

    /// <summary>The full path of a file under <c>build</c>, in whichever folder there it stands.</summary>
    /// <param name="name">The name of the file, which no other file under <c>build</c> has.</param>
    public static string Script(string name) =>
        Directory.EnumerateFiles(Path.Combine(Root.FullName, "build"), name, SearchOption.AllDirectories).Single();

    /// <summary>The path of a file under <c>build</c> from the root, for a tree that a test makes in the same shape.</summary>
    /// <param name="name">The name of the file.</param>
    public static string ScriptPath(string name) => Path.GetRelativePath(Root.FullName, Script(name));

    /// <summary>
    /// The place of a file under <c>build</c> in a tree that a test makes. Its folder is made, so that the test can
    /// write there.
    /// </summary>
    /// <param name="tree">The root of that tree.</param>
    /// <param name="name">The name of the file.</param>
    public static string ScriptIn(string tree, string name)
    {
        var path = Path.Combine(tree, ScriptPath(name));

        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        return path;
    }

    /// <summary>Every project file that ships or proves the product.</summary>
    public static IReadOnlyList<FileInfo> ProjectFiles { get; } =
    [
        .. new[] { "src", "tests" }
            .Select(name => new DirectoryInfo(Path.Combine(Root.FullName, name)))
            .Where(directory => directory.Exists)
            .SelectMany(directory => directory.EnumerateFiles("*.csproj", SearchOption.AllDirectories))
            .OrderBy(file => file.FullName, StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>
    /// The build files that reach every project, whether or not that project asks for them.
    /// </summary>
    /// <remarks>
    /// <c>Directory.Build.targets</c> is named although it does not exist, so that the scans read it on
    /// the day somebody adds it.
    /// </remarks>
    public static IReadOnlyList<FileInfo> RepositoryWideBuildFiles { get; } =
    [
        .. new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props" }
            .Select(name => new FileInfo(Path.Combine(Root.FullName, name)))
            .Where(file => file.Exists),
    ];

    /// <summary>
    /// Every file that can change how the compiler treats a diagnostic: the project files, the shared
    /// property files at the root, and the MSBuild files under <c>build/</c> that projects import.
    /// </summary>
    public static IReadOnlyList<FileInfo> BuildFiles { get; } =
    [
        .. ProjectFiles,
        .. RepositoryWideBuildFiles,
        .. new[] { "*.props", "*.targets" }
            .SelectMany(pattern => new DirectoryInfo(Path.Combine(Root.FullName, "build")) is { Exists: true } build
                ? build.EnumerateFiles(pattern, SearchOption.AllDirectories)
                : [])
            .OrderBy(file => file.FullName, StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>Every C# file the product ships.</summary>
    public static IReadOnlyList<FileInfo> ProductSourceFiles { get; } = SourceFilesUnder(["src"], ["*.cs"]);

    /// <summary>
    /// Every file this repository vendors from somebody else and compiles into the product, whatever
    /// its extension.
    /// </summary>
    /// <remarks>
    /// <c>third-party/sqlite</c> is C that <c>build/Sqlite.targets</c> links into <c>BrowserAI.exe</c>. A
    /// freshness check that looked at <c>.cs</c> files only would call a binary fresh after the
    /// amalgamation was swapped.
    /// </remarks>
    public static IReadOnlyList<FileInfo> VendoredSourceFiles { get; } = SourceFilesUnder(["third-party"], ["*"]);

    /// <summary>
    /// Every hand-written source and script file in the repository, product and suite alike.
    /// </summary>
    /// <remarks>
    /// The scan for processes ended by image name reads this list. Scripts are in it because no
    /// analyzer sees a command line inside a <c>.ps1</c>.
    /// </remarks>
    public static IReadOnlyList<FileInfo> SourceAndScriptFiles { get; } =
        SourceFilesUnder(["src", "tests", "build"], ["*.cs", "*.ps1", "*.psm1", "*.mjs", "*.cjs", "*.js", "*.sh"]);

    /// <summary>Every file the walk reaches, of every kind.</summary>
    /// <remarks>
    /// For rules about bytes, such as
    /// <see cref="HouseRuleTests.NoTextFileInTheTreeCarriesAControlByte"/>. Every file git holds is here.
    /// A file git does not hold can be here too when it is of another kind than those of
    /// <see cref="IsLinkBearing"/>.
    /// </remarks>
    public static IReadOnlyList<FileInfo> AllFiles { get; } =
    [
        .. Walk(Root, atRoot: true)
            .OrderBy(file => file.FullName, StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>
    /// Every hand-written file in the repository that can carry a Markdown link: the prose, the
    /// scripts, and the code whose doc comments are prose.
    /// </summary>
    /// <remarks>
    /// The whole tree is walked and not a list of directory names, or a scan would silently stop
    /// seeing a file that moved. The list is not taken from git, because the suite has to run on an
    /// export without it. <see cref="HouseRuleTests.TheScannedCorpusIsExactlyWhatGitSaysTheRepositoryHolds"/>
    /// compares the two where git is there.
    /// </remarks>
    public static IReadOnlyList<FileInfo> LinkBearingFiles { get; } =
        [.. AllFiles.Where(file => IsLinkBearing(file.Name))];

    /// <summary>
    /// Whether a path names one of the file kinds <see cref="LinkBearingFiles"/> is made of.
    /// </summary>
    /// <remarks>
    /// Public, so that the comparison with git filters its side with this same method.
    /// </remarks>
    public static bool IsLinkBearing(string path) =>
        Path.GetExtension(path) is ".cs" or ".ps1" or ".psm1" or ".mjs" or ".js" or ".css" or ".sh" or ".md";

    /// <summary>
    /// A product source file, found in whichever of the product's projects holds it. It throws when
    /// none does.
    /// </summary>
    /// <param name="segments">The path relative to the project directory.</param>
    /// <returns>The file.</returns>
    public static FileInfo ProductFile(params string[] segments)
    {
        ArgumentNullException.ThrowIfNull(segments);

        var candidates = ProductProjectDirectories
            .Select(project => new FileInfo(Path.Combine([Root.FullName, "src", project, .. segments])))
            .ToList();

        return candidates.FirstOrDefault(candidate => candidate.Exists)
            ?? throw new FileNotFoundException(
                $"No product project holds '{Path.Combine(segments)}'. Looked in "
                + string.Join(", ", ProductProjectDirectories)
                + ". Either the file was renamed, in which case update the caller, or it was deleted, "
                + "in which case delete what asserts about it.",
                candidates[0].FullName);
    }

    /// <summary>The product's project directories under <c>src\</c>.</summary>
    private static readonly string[] ProductProjectDirectories =
        ["BrowserAI", "BrowserAI.Core", "BrowserAI.Page"];

    /// <summary>
    /// A file's text without its whole-line comments, so that a scan for a forbidden construct reads
    /// code and not the prose that explains the ban.
    /// </summary>
    /// <remarks>
    /// A comment at the end of a line of code stays, because a suppression would stand there. Dozens of rules
    /// read all of the same files, which do not change during a run, so each of those files is read once.
    /// </remarks>
    public static Task<string> ReadCodeAsync(FileInfo file)
    {
        ArgumentNullException.ThrowIfNull(file);

        return Path.GetRelativePath(Root.FullName, file.FullName).Split(Path.DirectorySeparatorChar)[0] is "src" or "tests" or "build"
            ? Code.GetOrAdd(file.FullName, ReadWithoutCommentsAsync)
            : ReadWithoutCommentsAsync(file.FullName);
    }

    private static readonly ConcurrentDictionary<string, Task<string>> Code = new(StringComparer.OrdinalIgnoreCase);

    private static async Task<string> ReadWithoutCommentsAsync(string file)
    {
        var lines = await File.ReadAllLinesAsync(file);

        return string.Join(
            '\n',
            lines.Where(line =>
            {
                var trimmed = line.TrimStart();

                // C#, PowerShell and JavaScript comment openers, plus the continuation and closing lines of
                // a block comment.
                return !trimmed.StartsWith("//", StringComparison.Ordinal)
                    && !trimmed.StartsWith("/*", StringComparison.Ordinal)
                    && !trimmed.StartsWith('*', StringComparison.Ordinal)
                    && !trimmed.StartsWith('#', StringComparison.Ordinal);
            }));
    }

    /// <summary>
    /// Every file of the given kinds beneath the given directories, build output excluded, in path
    /// order.
    /// </summary>
    /// <param name="directories">Repository-relative directory names.</param>
    /// <param name="patterns">File patterns, such as <c>*.cs</c>.</param>
    /// <returns>The files.</returns>
    public static IReadOnlyList<FileInfo> SourceFilesUnder(string[] directories, string[] patterns) =>
    [
        .. directories
            .Select(name => new DirectoryInfo(Path.Combine(Root.FullName, name)))
            .Where(directory => directory.Exists)
            .SelectMany(directory => patterns.SelectMany(pattern => directory.EnumerateFiles(pattern, SearchOption.AllDirectories)))
            // A generated file under obj\ depends on the last build's configuration, so a scan that read
            // it would too.
            .Where(file => !Path.GetRelativePath(Root.FullName, file.FullName)
                .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(segment => segment is "bin" or "obj" or "node_modules"))
            .OrderBy(file => file.FullName, StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>
    /// Every file beneath a directory, skipping the trees in <see cref="NotOursAnywhere"/> and, at the
    /// root, those in <see cref="NotOursAtTheRoot"/>.
    /// </summary>
    private static IEnumerable<FileInfo> Walk(DirectoryInfo directory, bool atRoot)
    {
        foreach (var file in directory.EnumerateFiles())
        {
            yield return file;
        }

        foreach (var child in directory.EnumerateDirectories())
        {
            if (NotOursAnywhere.Contains(child.Name, StringComparer.OrdinalIgnoreCase)
                || (atRoot && NotOursAtTheRoot.Contains(child.Name, StringComparer.OrdinalIgnoreCase)))
            {
                continue;
            }

            foreach (var file in Walk(child, atRoot: false))
            {
                yield return file;
            }
        }
    }

    private static DirectoryInfo FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, RootMarker)))
            {
                return directory;
            }
        }

        throw new InvalidOperationException(
            $"No '{RootMarker}' found in any ancestor of '{AppContext.BaseDirectory}', so the repository root cannot be located.");
    }
}
