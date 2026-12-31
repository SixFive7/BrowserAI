// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Hosting;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// How long each test of a full run took, in a file of that run, and the tests that grew most against the
/// best of the earlier runs.
/// </summary>
/// <remarks>
/// <para>
/// No run is red because of a time: a busy PC makes every test slower, and by very different factors. So the
/// rows are a ranking for a person. The best of the earlier runs stands for the test on a quiet PC, because
/// load only adds time, and how much slower this run was as a whole is taken out before the ranking.
/// </para>
/// <para>
/// The files lie in <c>.work\suite\times</c> and in no repository: they hold what one PC did.
/// <c>build/release/Test-ReleaseRuns.ps1</c> reads them, with the same rules, to compare a release with the
/// one before.
/// </para>
/// </remarks>
internal static class SuiteTimes
{
    /// <summary>The rows' label in the coverage block.</summary>
    public const string Title = "grew most";

    /// <summary>The label of the row with the name of this run's file. A run that could not write one has no such row.</summary>
    /// <remarks>A release gate copies the name into its record of the run, so that a release is compared by the runs that count.</remarks>
    public const string KeptTitle = "times kept";

    /// <summary>What the name of a release run's file ends with.</summary>
    public const string OfARelease = "-release";

    /// <summary>How many tests the block names.</summary>
    private const int Shown = 10;

    /// <summary>The first line of a file.</summary>
    private const string Header = "test\tstart\tms";

    /// <summary>Where the files are.</summary>
    public static string Folder { get; } = Path.Combine(RepositoryLayout.Root.FullName, ".work", "suite", "times");

    /// <summary>The coverage block's rows. The last hook of a full run fills them in.</summary>
    public static string CoverageRows { get; private set; } = Patience.Row(Title, "not compared: only the end of a full run writes the times of its tests down");

    /// <summary>Writes the times of a full run down and compares them. The run's last hook calls it, before it writes the block.</summary>
    /// <param name="tests">The tests of the session.</param>
    public static async Task KeepAsync(IEnumerable<TestContext> tests) =>
        CoverageRows = await KeepAsync(Folder, OfTheSession(tests), await GitOracle.HeadAsync() ?? "no-commit", SuiteEnvironment.IsReleaseRun);

    /// <summary>
    /// Compares the times with the files in a folder, adds a file for this run, and returns the rows. A
    /// folder that cannot be read or written gives a row that says so, and no error.
    /// </summary>
    internal static async Task<string> KeepAsync(string folder, IReadOnlyList<TestTime> times, string commit, bool isReleaseRun)
    {
        if (times.Count is 0)
        {
            return Patience.Row(Title, "not compared: no test of this run passed");
        }

        try
        {
            _ = Directory.CreateDirectory(folder);

            var earlier = new List<IReadOnlyDictionary<string, double>>();

            foreach (var file in Directory.EnumerateFiles(folder, "*.tsv"))
            {
                earlier.Add(Read(await TestFiles.ReadSharedAsync(file)));
            }

            var start = times.Min(static time => time.Start).UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

            var name = $"{start}-{commit}{(isReleaseRun ? OfARelease : string.Empty)}.tsv";

            // Moved into place, so that no other run reads half of it.
            await TextRecord.WriteAsync(Path.Combine(folder, name), Write(times));

            return $"{Render(Longest(times), earlier)}\n{Patience.Row(KeptTitle, name)}";
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return Patience.Row(Title, $"not compared: {failure.Message}");
        }
    }

    /// <summary>
    /// The rows: how busy this run was, and the tests that took longer than that explains, the most first.
    /// </summary>
    /// <param name="mine">The milliseconds of each test of this run.</param>
    /// <param name="earlier">The same of each earlier run.</param>
    public static string Render(IReadOnlyDictionary<string, double> mine, IReadOnlyList<IReadOnlyDictionary<string, double>> earlier)
    {
        ArgumentNullException.ThrowIfNull(mine);
        ArgumentNullException.ThrowIfNull(earlier);

        var best = earlier
            .SelectMany(static run => run)
            .GroupBy(static time => time.Key, StringComparer.Ordinal)
            .ToDictionary(static test => test.Key, static test => test.Min(static time => time.Value), StringComparer.Ordinal);

        var known = mine.Where(time => best.ContainsKey(time.Key)).ToList();
        var bestTogether = known.Sum(time => best[time.Key]);

        if (bestTogether <= 0)
        {
            return Patience.Row(Title, "not compared: no earlier full run has left its times here");
        }

        var factor = known.Sum(static time => time.Value) / bestTogether;

        var grown = known
            .Select(time => (Test: time.Key, Took: time.Value, Best: best[time.Key], More: time.Value - (factor * best[time.Key])))
            .Where(static row => row.More > 0)
            .OrderByDescending(static row => row.More)
            .ThenBy(static row => row.Test, StringComparer.Ordinal)
            .Take(Shown)
            .Select(static row => $"+{Seconds(row.More)}  {row.Test}, {Seconds(row.Took)} and at best {Seconds(row.Best)}");

        return string.Join('\n', grown
            .Prepend($"this run took {factor.ToString("0.00", CultureInfo.InvariantCulture)} times the best of {earlier.Count.ToString(CultureInfo.InvariantCulture)} earlier, which the rows below leave out")
            .Select(static row => Patience.Row(Title, row)));
    }

    /// <summary>The text of a file.</summary>
    internal static string Write(IEnumerable<TestTime> times) =>
        string.Concat(times
            .OrderBy(static time => time.Start)
            .Select(static time => $"{time.Test}\t{time.Start.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)}\t{time.Milliseconds.ToString("F0", CultureInfo.InvariantCulture)}\n")
            .Prepend(Header + "\n"));

    /// <summary>The milliseconds of each test in a file. A line that is none is passed over.</summary>
    internal static IReadOnlyDictionary<string, double> Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var times = new Dictionary<string, double>(StringComparer.Ordinal);

        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.TrimEnd('\r').Split('\t') is [var test, _, var written]
                && double.TryParse(written, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var milliseconds))
            {
                times[test] = Math.Max(times.GetValueOrDefault(test), milliseconds);
            }
        }

        return times;
    }

    /// <summary>
    /// The tests of a session that passed. One that failed or was skipped can have ended early, and its time
    /// would stand as the best one for as long as the file is there.
    /// </summary>
    private static List<TestTime> OfTheSession(IEnumerable<TestContext> tests) =>
    [
        .. from test in tests
           where test.Execution.Result?.State is TestState.Passed
           let start = test.Execution.TestStart
           let end = test.Execution.TestEnd
           where start is not null && end is not null
           select new TestTime(NameOf(test), start.Value, (end.Value - start.Value).TotalMilliseconds),
    ];

    /// <summary>The class and the name of a case with its arguments, which can hold a character that ends a field.</summary>
    private static string NameOf(TestContext test) =>
        $"{test.Metadata.TestDetails.ClassType.Name}.{string.Join(' ', test.Metadata.DisplayName.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))}";

    /// <summary>One time for each name. Two cases can have the same one, and then the longest counts.</summary>
    private static Dictionary<string, double> Longest(IEnumerable<TestTime> times) =>
        times
            .GroupBy(static time => time.Test, StringComparer.Ordinal)
            .ToDictionary(static test => test.Key, static test => test.Max(static time => time.Milliseconds), StringComparer.Ordinal);

    private static string Seconds(double milliseconds) => Patience.Seconds(TimeSpan.FromMilliseconds(milliseconds));
}

/// <summary>One case of a run: its name, when it began and how long it took.</summary>
internal sealed record TestTime(string Test, DateTimeOffset Start, double Milliseconds);
