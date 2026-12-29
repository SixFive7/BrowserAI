// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Reflection;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// How many cases each test class has, held to <c>cases.txt</c> beside the tests. A test that is taken
/// out makes a run red until somebody changes that file as well, so nothing goes unnoticed.
/// </summary>
/// <remarks>
/// <see cref="SuiteCasesTests"/> compares the classes of the assembly, which takes no time and works in a
/// filtered run. The session's last hook compares what TUnit really found, in every full run. That one
/// cannot be taken out with a test.
/// </remarks>
internal static class SuiteCases
{
    /// <summary>The row's label in the coverage block.</summary>
    public const string Title = "test cases";

    /// <summary>The committed list: a line for each class, with its name and its number of cases.</summary>
    public static string ListPath { get; } = Path.Combine(RepositoryLayout.Root.FullName, "tests", "BrowserAI.Tests", "cases.txt");

    /// <summary>Where a run that disagrees writes the list as it should be.</summary>
    public static string FoundPath { get; } = Path.Combine(RepositoryLayout.Root.FullName, ".work", "suite-cases.txt");

    /// <summary>The cases of every class in the assembly: one for each test, or one for each row of arguments.</summary>
    public static SortedDictionary<string, int> OfTheAssembly()
    {
        var found = new SortedDictionary<string, int>(StringComparer.Ordinal);

        foreach (var (test, _, cases) in Tests())
        {
            var name = test[..test.IndexOf('.', StringComparison.Ordinal)];
            found[name] = found.GetValueOrDefault(name) + cases;
        }

        return found;
    }

    /// <summary>
    /// Every test in the assembly, as <c>Class.Method</c>, with the mark of its group, or
    /// <see langword="null"/>, and its number of cases.
    /// </summary>
    public static IEnumerable<(string Test, string? Mark, int Cases)> Tests() =>
        typeof(SuiteCases).Assembly.GetTypes()
            .SelectMany(static type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(static method => method.GetCustomAttribute<TestAttribute>() is not null)
            .Select(static method => (
                $"{method.DeclaringType!.Name}.{method.Name}",
                method.GetCustomAttributes<PropertyAttribute>()
                    .Concat(method.DeclaringType!.GetCustomAttributes<PropertyAttribute>())
                    .FirstOrDefault(static property => property.Name is SuiteRings.Property)?.Value,
                Math.Max(1, method.GetCustomAttributes<ArgumentsAttribute>().Count())));

    /// <summary>The tests that a session found, as <see cref="Tests"/> names them, with their number of cases.</summary>
    public static Dictionary<string, int> TestsOfTheSession(IEnumerable<TestContext> tests)
    {
        ArgumentNullException.ThrowIfNull(tests);

        return tests
            .GroupBy(static test => $"{test.Metadata.TestDetails.ClassType.Name}.{test.Metadata.TestDetails.TestName}", StringComparer.Ordinal)
            .ToDictionary(static test => test.Key, static test => test.Count(), StringComparer.Ordinal);
    }

    /// <summary>The cases of every class that a session found.</summary>
    public static SortedDictionary<string, int> OfTheSession(IEnumerable<TestContext> tests)
    {
        ArgumentNullException.ThrowIfNull(tests);

        var found = new SortedDictionary<string, int>(StringComparer.Ordinal);

        foreach (var test in tests)
        {
            var name = test.Metadata.TestDetails.ClassType.Name;
            found[name] = found.GetValueOrDefault(name) + 1;
        }

        return found;
    }

    /// <summary>The list as it is written.</summary>
    public static string Render(IReadOnlyDictionary<string, int> cases)
    {
        ArgumentNullException.ThrowIfNull(cases);

        return string.Concat(cases.OrderBy(static pair => pair.Key, StringComparer.Ordinal).Select(static pair => $"{pair.Key} {pair.Value.ToString(CultureInfo.InvariantCulture)}\n"));
    }

    /// <summary>One line for each class whose number is not the list's, with both numbers.</summary>
    public static IReadOnlyList<string> Differences(string list, IReadOnlyDictionary<string, int> found)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(found);

        var listed = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var line in list.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length is not 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var number) || !listed.TryAdd(parts[0], number))
            {
                return [$"'{line}' is no line of the list, or its class stands there twice"];
            }
        }

        return
        [
            .. listed.Keys.Union(found.Keys, StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .Select(name => (Name: name, Listed: listed.GetValueOrDefault(name), Found: found.GetValueOrDefault(name)))
                .Where(static row => row.Listed != row.Found)
                .Select(static row => $"{row.Name}: {row.Found.ToString(CultureInfo.InvariantCulture)} cases, and the list says {row.Listed.ToString(CultureInfo.InvariantCulture)}"),
        ];
    }

    /// <summary>
    /// Compares with the committed list, and writes the right one to <see cref="FoundPath"/> when they
    /// disagree. Returns the refusal, or <see langword="null"/>.
    /// </summary>
    public static async Task<string?> CompareAsync(IReadOnlyDictionary<string, int> found)
    {
        var list = File.Exists(ListPath) ? await File.ReadAllTextAsync(ListPath) : string.Empty;
        var differences = Differences(list, found);

        if (differences.Count is 0)
        {
            return null;
        }

        _ = Directory.CreateDirectory(Path.GetDirectoryName(FoundPath)!);
        await File.WriteAllTextAsync(FoundPath, Render(found));

        return "The suite does not have the test cases that tests/BrowserAI.Tests/cases.txt names, so this run fails. "
            + $"A test may go only when another one catches the same fault. When this is meant, copy {FoundPath} over the list in the same commit."
            + Environment.NewLine + string.Join(Environment.NewLine, differences);
    }

    /// <summary>The coverage block's row, for a run that found <paramref name="found"/>.</summary>
    /// <param name="found">The cases this run selected.</param>
    /// <param name="mostAtOnce">The highest number of tests that ran at one moment.</param>
    public static string RowFor(IReadOnlyDictionary<string, int> found, int mostAtOnce)
    {
        ArgumentNullException.ThrowIfNull(found);

        return "  " + Title.PadRight(20)
            + $"{found.Values.Sum().ToString(CultureInfo.InvariantCulture)} in {found.Count.ToString(CultureInfo.InvariantCulture)} classes, at most {mostAtOnce.ToString(CultureInfo.InvariantCulture)} at once";
    }

    /// <summary>The highest number of spans that overlap at one moment. One that ends as another starts does not overlap it.</summary>
    public static int MostAtOnce(IEnumerable<(DateTimeOffset Start, DateTimeOffset End)> spans)
    {
        ArgumentNullException.ThrowIfNull(spans);

        var now = 0;
        var most = 0;

        // At one moment the ends come first.
        foreach (var (_, step) in spans
            .SelectMany(static span => new[] { (At: span.Start, Step: 1), (At: span.End, Step: -1) })
            .OrderBy(static change => change.At)
            .ThenBy(static change => change.Step))
        {
            now += step;
            most = Math.Max(most, now);
        }

        return most;
    }

    /// <summary>When each test of a session ran. A test that has not ended counts until now.</summary>
    public static IEnumerable<(DateTimeOffset Start, DateTimeOffset End)> SpansOf(IEnumerable<TestContext> tests)
    {
        ArgumentNullException.ThrowIfNull(tests);

        var now = DateTimeOffset.UtcNow;

        return tests
            .Where(static test => test.Execution.TestStart is not null)
            .Select(test => (test.Execution.TestStart!.Value, test.Execution.TestEnd ?? now));
    }
}
