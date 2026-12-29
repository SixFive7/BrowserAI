// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Xml.Linq;
using BrowserAI.Hosting;

namespace BrowserAI.Tests.Harness;

/// <summary>Whether the published binary belongs to the source tree the run reads.</summary>
internal enum PublishFreshnessVerdict
{
    /// <summary>There is no published binary to compare.</summary>
    NotEstablished,

    /// <summary>The binary is at least as new as every input that goes into it.</summary>
    Fresh,

    /// <summary>An input is newer than the binary, or the versions differ.</summary>
    Stale,
}

/// <summary>
/// One reading of the published binary against its inputs. The refusal of
/// <see cref="PublishedSlice.EnsureFresh"/> and the run's coverage row are both made from it,
/// so they cannot disagree.
/// </summary>
/// <param name="Published">When the binary was last written.</param>
/// <param name="Newest">When the newest input was last written.</param>
/// <param name="NewestInput">That input's path from the repository's root.</param>
/// <param name="Inputs">How many inputs were compared.</param>
/// <param name="Newer">Every input newer than the binary, ordered.</param>
/// <param name="Absence">Why nothing could be compared, or <see langword="null"/>.</param>
/// <param name="PublishedVersion">The version in the binary, or <see langword="null"/> when not read.</param>
/// <param name="TreeVersion">The version the test host was built with, or <see langword="null"/> when not read.</param>
internal sealed record PublishFreshnessReading(
    DateTime? Published,
    DateTime? Newest,
    string? NewestInput,
    int Inputs,
    IReadOnlyList<string> Newer,
    string? Absence,
    string? PublishedVersion = null,
    string? TreeVersion = null)
{
    /// <summary>
    /// Whether the binary was built at another version than the tree. The file times cannot show
    /// it: the version comes from the number of commits, so a commit that touches no input moves
    /// it. A reading without versions compares nothing here.
    /// </summary>
    public bool VersionsDisagree =>
        TreeVersion is not null
        && !string.Equals(PublishedVersion, TreeVersion, StringComparison.Ordinal);

    /// <summary>A reading that compared nothing, and why.</summary>
    public static PublishFreshnessReading Establishing(string why) => new(null, null, null, 0, [], why);

    /// <summary>How much newer the binary is than the newest input, negative when it is older.</summary>
    public TimeSpan? Margin =>
        Published is { } published && Newest is { } newest ? published - newest : null;
}

/// <summary>
/// The published NativeAOT binary and the payload beside it. Tests drive this binary because
/// native compilation can break what works under the JIT: P/Invoke, serialization, JSON.
/// </summary>
/// <remarks>
/// Nothing publishes it again by itself, since that takes a minute, so
/// <see cref="EnsureFresh"/> refuses a binary older than its source and names the command.
/// </remarks>
internal static class PublishedSlice
{
    /// <summary>Where <see cref="PublishCommand"/> puts it.</summary>
    public static string Directory { get; } = Path.Combine(
        RepositoryLayout.Root.FullName,
        "src", "BrowserAI", "bin", "Release", "net11.0-windows", "win-x64", "publish");

    /// <summary>
    /// The published binary. A test that speaks MCP passes <see cref="Mcp"/>: a start without
    /// arguments is a person's and opens a browser tab.
    /// </summary>
    public static string Executable { get; } = Path.Combine(Directory, "BrowserAI.exe");

    /// <summary>The arguments an AI app's registration starts the executable with.</summary>
    public static IReadOnlyList<string> Mcp { get; } = [Program.McpArgument];

    /// <summary>The same file as <see cref="Executable"/>, for tests of the configuration app's modes.</summary>
    public static string AppExecutable => Executable;

    /// <summary>The payload that has to be beside the binary for a child to start.</summary>
    public static string PayloadMarker { get; } = Path.Combine(Directory, "payload", "payload.json");

    /// <summary>The command that makes both.</summary>
    public const string PublishCommand =
        "dotnet publish src/BrowserAI/BrowserAI.csproj -c Release -r win-x64 --self-contained";

    /// <summary>Whether the binary and its payload both exist.</summary>
    public static bool IsPresent => File.Exists(Executable) && File.Exists(PayloadMarker);

    /// <summary>
    /// Whether there is no publish directory at all, as in a clean clone. Not the opposite of
    /// <see cref="IsPresent"/>: a publish without its binary or payload is a defect.
    /// </summary>
    public static bool IsAbsentAsAWhole => !System.IO.Directory.Exists(Directory);

    /// <summary>
    /// The lock file of the payload that is published beside the binary. The payload itself is
    /// ignored by git and its file times say only when it was unpacked; the lock moves exactly
    /// when the payload's versions move. Named by path, because <c>RepositoryLayout</c> skips
    /// every directory called <c>payload</c>.
    /// </summary>
    public static FileInfo PayloadProvenanceStamp { get; } = new(
        Path.Combine(RepositoryLayout.Root.FullName, "build", "payload", "package-lock.json"));

    /// <summary>
    /// What the product projects compile into the binary, and the items that name no file. It has
    /// to stay above <see cref="FreshnessInputs"/>, because static initialisers run in the order
    /// of the text.
    /// </summary>
    private static readonly (IReadOnlyList<FileInfo> Files, IReadOnlyList<string> Problems) CompiledIn = ReadCompiledIn();

    /// <summary>
    /// Every file a product project compiles into the binary as a resource, taken from the
    /// projects' <c>EmbeddedResource</c> items. An edit to one makes a publish stale, as an edit
    /// to a <c>.cs</c> file does.
    /// </summary>
    public static IReadOnlyList<FileInfo> CompiledInFiles => CompiledIn.Files;

    /// <summary>The <c>EmbeddedResource</c> items that could not be resolved. <c>CompiledInFilesTests</c> holds this empty.</summary>
    public static IReadOnlyList<string> CompiledInProblems => CompiledIn.Problems;

    /// <summary>
    /// The files one project's <c>EmbeddedResource</c> items compile in, as paths from the
    /// repository's root with forward slashes, and the items it cannot resolve. It reads a path
    /// relative to the project, several of them joined by <c>;</c>, and one that starts with the
    /// project's directory property. Every other shape is a problem that names the item. An item
    /// without an <c>Include</c> adds no file.
    /// </summary>
    internal static (IReadOnlyList<string> Paths, IReadOnlyList<string> Problems) CompiledInBy(string projectPath, string projectText)
    {
        ArgumentNullException.ThrowIfNull(projectPath);
        ArgumentNullException.ThrowIfNull(projectText);

        var directory = Path.GetDirectoryName(projectPath.Replace('/', Path.DirectorySeparatorChar)) ?? string.Empty;
        var paths = new List<string>();
        var problems = new List<string>();

        foreach (var item in XDocument.Parse(projectText).Descendants().Where(static element => element.Name.LocalName is "EmbeddedResource"))
        {
            if (item.Attribute("Include")?.Value is not { Length: > 0 } include)
            {
                continue;
            }

            foreach (var part in include.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var spelled = part
                    .Replace("$(MSBuildThisFileDirectory)", string.Empty, StringComparison.OrdinalIgnoreCase)
                    .Replace("$(MSBuildProjectDirectory)\\", string.Empty, StringComparison.OrdinalIgnoreCase)
                    .Replace("$(MSBuildProjectDirectory)/", string.Empty, StringComparison.OrdinalIgnoreCase);

                if (spelled.AsSpan().ContainsAny("$@%*?"))
                {
                    problems.Add($"{projectPath}: EmbeddedResource Include=\"{part}\" is a shape PublishedSlice.CompiledInBy does not resolve, so a publish older than the file it names would read as fresh. Resolve it there.");
                    continue;
                }

                var full = Path.GetFullPath(Path.Combine(RepositoryLayout.Root.FullName, directory, spelled.Replace('/', Path.DirectorySeparatorChar)));
                var relative = Path.GetRelativePath(RepositoryLayout.Root.FullName, full).Replace('\\', '/');

                if (relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative))
                {
                    problems.Add($"{projectPath}: EmbeddedResource Include=\"{part}\" names '{full}', outside the repository, which no freshness input can watch.");
                    continue;
                }

                paths.Add(relative);
            }
        }

        return (paths, problems);
    }

    /// <summary>Reads what every product project compiles in.</summary>
    private static (IReadOnlyList<FileInfo> Files, IReadOnlyList<string> Problems) ReadCompiledIn()
    {
        var paths = new List<string>();
        var problems = new List<string>();

        foreach (var (path, resource) in RepositoryCopy.ProductProjects())
        {
            var (files, unresolved) = CompiledInBy(path, RepositoryCopy.Text(resource));

            paths.AddRange(files);
            problems.AddRange(unresolved);
        }

        IReadOnlyList<FileInfo> watched =
        [
            .. paths.Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.Ordinal)
                .Select(static path => new FileInfo(Path.Combine(RepositoryLayout.Root.FullName, path.Replace('/', Path.DirectorySeparatorChar)))),
        ];

        return (watched, problems);
    }

    /// <summary>
    /// Every file that goes into the published binary: the product's C#, the build files, the
    /// vendored source, the payload's lock and the files compiled in as resources. A property,
    /// so that a test can assert what the check looks at.
    /// </summary>
    public static IReadOnlyList<FileInfo> FreshnessInputs { get; } =
    [
        .. RepositoryLayout.ProductSourceFiles,
        .. RepositoryLayout.BuildFiles,
        .. RepositoryLayout.VendoredSourceFiles,
        PayloadProvenanceStamp,
        .. CompiledInFiles,
    ];

    /// <summary>Fails when the published binary is older than anything that goes into it.</summary>
    /// <remarks>
    /// It compares file times. A commit's date says nothing here: a commit does not touch the
    /// working tree. A content hash cannot be used, because two publishes of the same source
    /// differ byte for byte.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The publish is stale, or there is none.</exception>
    public static void EnsureFresh()
    {
        var reading = Measure();

        if (Judge(reading) is not PublishFreshnessVerdict.Fresh)
        {
            throw new InvalidOperationException(RefusalFor(reading));
        }
    }

    /// <summary>The same check, for tests of the configuration app's modes: there is one executable.</summary>
    public static void EnsureAppFresh() => EnsureFresh();

    /// <summary>The row's label in the coverage block.</summary>
    public const string FreshnessTitle = "publish freshness";

    /// <summary>The word for a binary newer than everything in it.</summary>
    public const string FreshState = "FRESH";

    /// <summary>The word for a binary with a newer input.</summary>
    public const string StaleState = "STALE";

    /// <summary>The word for nothing to compare.</summary>
    public const string NotEstablishedState = "NOT ESTABLISHED";

    /// <summary>Compares the binary with <see cref="FreshnessInputs"/>, now.</summary>
    /// <remarks>
    /// Only the executable has to exist; a missing payload is the <c>published slice</c> row's to
    /// report. The inputs' times are read once, when <c>RepositoryLayout</c> initialises, so an
    /// edit made while the suite runs is not seen.
    /// </remarks>
    public static PublishFreshnessReading Measure()
    {
        if (!File.Exists(Executable))
        {
            return PublishFreshnessReading.Establishing(
                IsAbsentAsAWhole
                    ? $"nothing has been published: there is no directory at '{Directory}'"
                    : $"the publish directory exists and the binary is not in it: '{Executable}' is missing");
        }

        var published = File.GetLastWriteTimeUtc(Executable);

        FileInfo? newest = null;
        var newer = new List<string>();

        foreach (var file in FreshnessInputs)
        {
            var stamp = file.LastWriteTimeUtc;

            if (newest is null || stamp > newest.LastWriteTimeUtc)
            {
                newest = file;
            }

            if (stamp > published)
            {
                newer.Add(Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName));
            }
        }

        newer.Sort(StringComparer.Ordinal);

        return new PublishFreshnessReading(
            published,
            newest?.LastWriteTimeUtc,
            newest is null ? null : Path.GetRelativePath(RepositoryLayout.Root.FullName, newest.FullName),
            FreshnessInputs.Count,
            newer,
            Absence: null,
            PublishedVersion: BakedVersion(),
            TreeVersion: BuildVersion.Current);
    }

    /// <summary>
    /// The version in the binary, or <c>&lt;none&gt;</c>, which disagrees with every tree. Read
    /// from <c>ProductVersion</c>, because <c>FileVersion</c> has only the four numbers.
    /// </summary>
    public static string BakedVersion() =>
        FileVersionInfo.GetVersionInfo(Executable).ProductVersion is { Length: > 0 } version
            ? version
            : "<none>";

    /// <summary>This run's verdict.</summary>
    public static PublishFreshnessVerdict Verdict => Judge(Measure());

    /// <summary>This run's row in the coverage block.</summary>
    public static string CoverageRow => RowFor(Measure());

    /// <summary>The verdict on a reading, without looking at the disk, so that a test can drive every state.</summary>
    public static PublishFreshnessVerdict Judge(PublishFreshnessReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);

        // Decided by the list of newer files and not by the margin's sign: an input stamped in the
        // same millisecond as the publish is not newer.
        return reading.Absence is not null || reading.Published is null || reading.Newest is null
            ? PublishFreshnessVerdict.NotEstablished
            : reading.Newer.Count is 0 && !reading.VersionsDisagree
                ? PublishFreshnessVerdict.Fresh
                : PublishFreshnessVerdict.Stale;
    }

    /// <summary>The sentence <see cref="EnsureFresh"/> refuses with, naming the command that repairs it.</summary>
    public static string RefusalFor(PublishFreshnessReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);

        if (Judge(reading) is PublishFreshnessVerdict.NotEstablished)
        {
            return $"There is no published binary to test against -- {reading.Absence} -- so this test would prove nothing about the code in the tree. Run: {PublishCommand}";
        }

        if (reading.Newer.Count is 0 && reading.VersionsDisagree)
        {
            return $"The published binary at '{Executable}' was built as {reading.PublishedVersion} and this tree derives {reading.TreeVersion}, so this test would be comparing against a server built at a different commit. Every input's file time agrees -- a commit that touched no input still moves the version. Run: {PublishCommand}";
        }

        return $"The published binary at '{Executable}' is older than {reading.Newer.Count.ToString(CultureInfo.InvariantCulture)} source file(s), so this test would prove nothing about the code in the tree. Run: {PublishCommand}"
            + (reading.VersionsDisagree ? $" It was also built as {reading.PublishedVersion}, and this tree derives {reading.TreeVersion}." : string.Empty)
            + Environment.NewLine + string.Join(Environment.NewLine, reading.Newer);
    }

    /// <summary>
    /// The coverage block's row for a reading, printed when all is well too, so that a doubt
    /// about the binary can be settled from the log. The times are in UTC and to the millisecond.
    /// </summary>
    public static string RowFor(PublishFreshnessReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);

        var verdict = Judge(reading);
        var row = "  " + FreshnessTitle.PadRight(20) + StateWord(verdict) + "  " + Witness(reading, verdict);

        // A stale publish means that every test of the published binary refused, so the row says so.
        if (verdict is not PublishFreshnessVerdict.Stale)
        {
            return row;
        }

        return reading.Newer.Count > 0
            ? row + "\n"
                + "      ⚠️  THE PUBLISHED BINARY IS OLDER THAN THE SOURCE THAT GOES INTO IT, so every\n"
                + "      slice arm in this run refused rather than proving anything about the code in\n"
                + $"      the tree. Run: {PublishCommand}"
            : row + "\n"
                + $"      ⚠️  THE PUBLISHED BINARY WAS BUILT AS {reading.PublishedVersion} AND THIS TREE DERIVES\n"
                + $"      {reading.TreeVersion}, so every slice arm in this run refused. Run: {PublishCommand}";
    }

    /// <summary>The state's word, padded to the width of the other rows.</summary>
    public static string StateWord(PublishFreshnessVerdict verdict) => verdict switch
    {
        PublishFreshnessVerdict.Fresh => FreshState + "    ",
        PublishFreshnessVerdict.Stale => StaleState + "    ",
        _ => NotEstablishedState,
    };

    /// <summary>The sentence beside the state, with the numbers.</summary>
    public static string Witness(PublishFreshnessReading reading, PublishFreshnessVerdict verdict)
    {
        ArgumentNullException.ThrowIfNull(reading);

        if (verdict is PublishFreshnessVerdict.NotEstablished)
        {
            return $"{reading.Absence} -- nothing was compared, so no line in this log says whether a binary matches the tree";
        }

        var inputs = reading.Inputs.ToString(CultureInfo.InvariantCulture);
        var margin = Humanise(reading.Margin!.Value);
        // The word follows the file times and not the verdict: a stale verdict can come from the
        // versions alone, with the binary newer than every input.
        var direction = reading.Newer.Count > 0 ? "OLDER than" : "newer than";

        var sentence =
            $"exe {Stamp(reading.Published)} is {margin} {direction} the newest of {inputs} inputs"
            + $" ({reading.NewestInput}, {Stamp(reading.Newest)})";

        var versions = reading.TreeVersion is null
            ? string.Empty
            : reading.VersionsDisagree
                ? $" · exe built as {reading.PublishedVersion}, tree derives {reading.TreeVersion}"
                : $" · exe and tree both {reading.TreeVersion}";

        return verdict is PublishFreshnessVerdict.Stale
            ? sentence + $" · {reading.Newer.Count.ToString(CultureInfo.InvariantCulture)} of {inputs} are newer" + versions + " · the comparison PublishedSlice.EnsureFresh refused on"
            : sentence + versions + " · the comparison PublishedSlice.EnsureFresh passed silently until 2026-08-30";
    }

    /// <summary>A file time in UTC, to the millisecond.</summary>
    public static string Stamp(DateTime? stamp) =>
        stamp is { } value
            ? value.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)
            : "<none>";

    /// <summary>A length of time without its sign, in the largest unit that fits.</summary>
    public static string Humanise(TimeSpan span)
    {
        var absolute = span.Duration();

        return absolute switch
        {
            { TotalDays: >= 1 } =>
                $"{((int)absolute.TotalDays).ToString(CultureInfo.InvariantCulture)}d{absolute.Hours.ToString("D2", CultureInfo.InvariantCulture)}h{absolute.Minutes.ToString("D2", CultureInfo.InvariantCulture)}m",
            { TotalHours: >= 1 } =>
                $"{((int)absolute.TotalHours).ToString(CultureInfo.InvariantCulture)}h{absolute.Minutes.ToString("D2", CultureInfo.InvariantCulture)}m{absolute.Seconds.ToString("D2", CultureInfo.InvariantCulture)}s",
            { TotalMinutes: >= 1 } =>
                $"{((int)absolute.TotalMinutes).ToString(CultureInfo.InvariantCulture)}m{absolute.Seconds.ToString("D2", CultureInfo.InvariantCulture)}s",
            _ => $"{absolute.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)}s",
        };
    }

    /// <summary>
    /// The environment BrowserAI is started with: this process's own, as an AI app would hand it.
    /// Not <c>ChildEnvironment.Build()</c>, which is what BrowserAI gives its own child: a test
    /// that passed it in would prove nothing about it.
    /// </summary>
    public static Dictionary<string, string> InheritedEnvironment()
    {
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string name && entry.Value is string value)
            {
                environment[name] = value;
            }
        }

        return environment;
    }
}
