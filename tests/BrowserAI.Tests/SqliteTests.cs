// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The SQLite that is compiled from the source in this repository and linked into the published binary: its
/// version is the pinned one, its flags are the intended ones, and the binary says so itself.
/// </summary>
/// <remarks>
/// No package manager and no lock file watches this version. This test host loads another build of SQLite, so
/// what the binary has is read from the binary's own log. The checks that need only the repository are tests of
/// their own, so that a PC without a published binary still runs them.
/// </remarks>
internal sealed partial class SqliteTests
{
    /// <summary>
    /// The daily drift check compares <c>drift-check.json</c> with sqlite.org, and <c>cl.exe</c> compiles
    /// <c>sqlite3.c</c>. If the two differ, that check watches a version that nobody links. The hashes catch an
    /// edit of the source, which nobody would see in 9 MB of C.
    /// </summary>
    [Test]
    public async Task ThePinnedVersionIsTheVersionOfTheVendoredSource()
    {
        var pin = await PinnedRowAsync();
        var pinned = pin.GetProperty("pinned").GetString();

        // A pattern that found nothing would make every comparison below true.
        await Assert.That(pinned).IsNotNull();
        await Assert.That(pinned!).Matches(ThreePartVersion());

        var inTheCompiledFile = await VersionDefinedInAsync("sqlite3.c");
        var inTheHeader = await VersionDefinedInAsync("sqlite3.h");

        await Assert.That(inTheCompiledFile)
            .IsEqualTo(pinned)
            .Because("drift-check.json pins a SQLite version and third-party/sqlite/sqlite3.c is the file cl.exe compiles. A disagreement means the drift check is watching a release nobody linked.");

        // sqlite3.c has its own copy of the header, so an old sqlite3.h beside it compiles and links without an
        // error and misleads whoever reads it.
        await Assert.That(inTheHeader).IsEqualTo(inTheCompiledFile);

        var wrong = new List<string>();

        foreach (var entry in pin.GetProperty("files").EnumerateObject())
        {
            if (entry.Name is "note")
            {
                continue;
            }

            var file = Path.Combine(RepositoryLayout.Root.FullName, entry.Name.Replace('/', Path.DirectorySeparatorChar));

            if (!File.Exists(file))
            {
                wrong.Add($"{entry.Name}: recorded in drift-check.json and not in the tree");
                continue;
            }

            // Lower case, as the recorded hashes are.
            var actual = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(file)));

            if (!string.Equals(actual, entry.Value.GetString(), StringComparison.Ordinal))
            {
                wrong.Add($"{entry.Name}: is {actual} and drift-check.json records {entry.Value.GetString()}");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, wrong))
            .IsEmpty()
            .Because("the vendored amalgamation is upstream's bytes or it is not upstream's. Re-download the archive named in the row, check its SHA3-256 against sqlite.org's own PRODUCT line, and re-extract -- never edit the recorded hash to match the file.");

        // An empty list of files would pass the check above.
        await Assert.That(pin.GetProperty("files").EnumerateObject().Count(entry => entry.Name is not "note")).IsEqualTo(2);
    }

    /// <summary>
    /// Only the published binary shows that the static link happened: outside a publish the build items for it do
    /// nothing. A binary without it would fail with a <c>DllNotFoundException</c> at the first session.
    /// </summary>
    /// <remarks>
    /// The version is read from the process log and not from stderr. <see cref="SliceRun"/> ends the binary from
    /// outside, and stderr loses what the console logger had not written yet.
    /// </remarks>
    [Test]
    [Property("Ring", "Program")]
    public async Task ThePublishedBinaryReportsTheStaticallyLinkedSqliteVersion()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var expected = await VersionDefinedInAsync("sqlite3.c");
        var run = await SliceRun.SharedAsync();

        await Assert.That(run.ProcessLog)
            .Contains($"sqlite={expected}")
            .Because($"BrowserAI ran as pid {run.BrowserAiProcessId} and wrote {run.ProcessLog.Split('\n').Length} record(s) to the shared process log");
    }

    /// <summary>
    /// The SQLite source is no <c>.cs</c> file and no build file. If the check left it out, a new SQLite would
    /// leave the old binary counted as fresh, and nothing would say so.
    /// </summary>
    [Test]
    public async Task TheFreshnessCheckWatchesTheVendoredAmalgamation()
    {
        var watched = PublishedSlice.FreshnessInputs
            .Select(file => Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName).Replace('\\', '/'))
            .ToList();

        // Two files that are always in the list, so that a broken list cannot pass.
        await Assert.That(watched).Contains("src/BrowserAI/Program.cs");
        await Assert.That(watched).Contains("build/Sqlite.targets");

        await Assert.That(watched)
            .Contains("third-party/sqlite/sqlite3.c")
            .Because("build/Sqlite.targets compiles that file with cl.exe and ILC links the archive into BrowserAI.exe, so it is product source by every meaning that matters and a swapped copy must make the publish stale");

        await Assert.That(watched).Contains("third-party/sqlite/sqlite3.h");
    }

    /// <summary>
    /// The build writes compiler switches and the product writes what <c>PRAGMA compile_options</c> reports. SQLite
    /// reports some options with their value and some without, <c>SQLITE_STRICT_SUBTYPE=1</c> as
    /// <c>STRICT_SUBTYPE</c> and <c>SQLITE_DQS=0</c> as <c>DQS=0</c>, so only the names are compared.
    /// </summary>
    [Test]
    public async Task TheIntendedCompileOptionsAreTheOnesTheBuildPasses()
    {
        var targets = await File.ReadAllTextAsync(
            Path.Combine(RepositoryLayout.Root.FullName, "build", "Sqlite.targets"));

        var passed = CompileDefinition().Matches(targets)
            .Select(match => match.Groups["name"].Value)
            .Order(StringComparer.Ordinal)
            .ToList();

        // A pattern that found nothing would compare two empty lists.
        await Assert.That(passed.Count).IsGreaterThan(0);
        await Assert.That(passed).Contains("OMIT_AUTOINIT");

        var intended = Sqlite.IntendedCompileOptions
            .Select(option => option.Split('=', 2)[0])
            .Order(StringComparer.Ordinal)
            .ToList();

        await Assert.That(string.Join(", ", intended))
            .IsEqualTo(string.Join(", ", passed))
            .Because("build/Sqlite.targets is what cl.exe is handed and Sqlite.IntendedCompileOptions is what a test asserts the published binary reports. A name in one and not the other is either a flag nothing checks or a check no flag can satisfy.");

        // THREADSAFE is in neither. sqlite.org recommends SQLITE_THREADSAFE=0, which is wrong for BrowserAI, and
        // the product checks at run time that the library has its mutexes.
        await Assert.That(passed).DoesNotContain("THREADSAFE");
        await Assert.That(targets).DoesNotContain("/DSQLITE_THREADSAFE");
    }

    /// <summary>
    /// Only the binary itself can say with which flags its SQLite was built, and it does so in its process log.
    /// </summary>
    /// <remarks>
    /// It also shows that the product calls <c>sqlite3_initialize</c> first. The flags have
    /// <c>SQLITE_OMIT_AUTOINIT</c>, so without that call the first <c>sqlite3_open_v2</c> ends the process with an
    /// access violation, exit code -1073741819, and no value is logged at all (checked at SQLite 3.53.4, see
    /// <c>internals/facts/toolchain.md</c>). The library of the test host is built without that flag and cannot show
    /// this.
    /// </remarks>
    [Test]
    [Property("Ring", "Program")]
    public async Task TheStaticallyLinkedLibraryReportsTheIntendedBuild()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SliceRun.SharedAsync();

        await Assert.That(run.ProcessLog)
            .Contains("sqliteBuild=intended")
            .Because($"BrowserAI ran as pid {run.BrowserAiProcessId}; anything other than 'intended' names the options the linked archive is missing -- 'missing STRICT_SUBTYPE=1' is what this printed when the intended list carried a value SQLite reports without one -- and '<unavailable' means the library was reachable and refused");
    }

    private static async Task<JsonElement> PinnedRowAsync()
    {
        using var drift = JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "drift-check.json")));

        return drift.RootElement.GetProperty("vendored").GetProperty("sqlite-amalgamation").Clone();
    }

    /// <summary>The <c>SQLITE_VERSION</c> that a file under <c>third-party/sqlite</c> defines.</summary>
    private static async Task<string?> VersionDefinedInAsync(string name)
    {
        var text = await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "third-party", "sqlite", name));
        var matches = SqliteVersionDefine().Matches(text);

        // Exactly one: a second definition means that two parts of the file disagree.
        return matches.Count is 1 ? matches[0].Groups["version"].Value : null;
    }

    [GeneratedRegex(@"^#define SQLITE_VERSION\s+""(?<version>[^""]+)""", RegexOptions.Multiline)]
    private static partial Regex SqliteVersionDefine();

    [GeneratedRegex(@"^\d+\.\d+\.\d+$")]
    private static partial Regex ThreePartVersion();

    /// <summary>
    /// One option in the compiler's command line. The <c>SQLITE_</c> prefix is what tells an option from any other
    /// switch, and <c>PRAGMA compile_options</c> reports the name without it.
    /// </summary>
    [GeneratedRegex(@"/DSQLITE_(?<name>[A-Z0-9_]+)")]
    private static partial Regex CompileDefinition();
}
