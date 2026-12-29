// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The short run that <c>build/test/Invoke-QuickCheck.ps1</c> starts while somebody works. It takes no
/// installer lock and asks the machine only for what its tests need.
/// </summary>
/// <remarks>
/// It proves only what it ran. So it is refused without a filter, where it would look like a full
/// run, and as a release run.
/// </remarks>
internal static class QuickCheck
{
    /// <summary>The variable that makes a run a quick check.</summary>
    public const string Variable = "BROWSERAI_QUICK_CHECK";

    /// <summary>The value for a quick check that promises nothing about what it selects.</summary>
    public const string WithoutAPromise = "1";

    /// <summary>What the script calls the tests without a mark.</summary>
    public const string Unmarked = "Quick";

    private static readonly string? Value = Environment.GetEnvironmentVariable(Variable);

    /// <summary>Whether this run is one.</summary>
    public static bool IsOn { get; } = Value is { Length: > 0 };

    /// <summary>
    /// The groups that the script said this run has, or <see langword="null"/> for a run that promises
    /// none. The script writes its filter from the same groups, and the filter can be wrong.
    /// </summary>
    public static IReadOnlyList<string>? Promised { get; } = PromiseIn(Value);

    /// <summary>The groups that a value of <see cref="Variable"/> names, with a comma between them.</summary>
    public static IReadOnlyList<string>? PromiseIn(string? value) =>
        value is null or "" or WithoutAPromise ? null : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// Why a quick check did not have the tests it promised, or <see langword="null"/>. Each test counts
    /// with the rows of its arguments, so one that is there with a row too few is named as well.
    /// </summary>
    /// <param name="promised">The groups of <see cref="Promised"/>.</param>
    /// <param name="assembly">Every test of the assembly, with its mark and its number of cases.</param>
    /// <param name="selected">The tests of the session, with their number of cases.</param>
    public static string? BrokenPromise(IReadOnlyList<string>? promised, IEnumerable<(string Test, string? Mark, int Cases)> assembly, IReadOnlyDictionary<string, int> selected)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(selected);

        if (promised is null)
        {
            return null;
        }

        var wanted = assembly
            .Where(test => promised.Contains(test.Mark ?? Unmarked, StringComparer.Ordinal))
            .ToDictionary(static test => test.Test, static test => test.Cases, StringComparer.Ordinal);

        var wrong = wanted.Keys.Union(selected.Keys, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(test => (Test: test, Wanted: wanted.GetValueOrDefault(test), Had: selected.GetValueOrDefault(test)))
            .Where(static row => row.Wanted != row.Had)
            .Select(static row => $"{row.Test}: {row.Had.ToString(CultureInfo.InvariantCulture)} cases, and its groups have {row.Wanted.ToString(CultureInfo.InvariantCulture)}")
            .ToList();

        return wrong.Count is 0
            ? null
            : $"This quick check says that it ran {string.Join(", ", promised)}, and {wrong.Count.ToString(CultureInfo.InvariantCulture)} tests are not as those groups have them, so it fails. "
                + "The filter that build/test/Invoke-QuickCheck.ps1 writes does not select what it names."
                + Environment.NewLine + string.Join(Environment.NewLine, wrong.Take(Shown))
                + (wrong.Count > Shown ? $"{Environment.NewLine}and {(wrong.Count - Shown).ToString(CultureInfo.InvariantCulture)} more" : string.Empty);
    }

    /// <summary>How many of them the refusal names. A wrong filter leaves out more than anybody reads.</summary>
    private const int Shown = 20;

    /// <summary>Why a quick check may not end well as it was started, or <see langword="null"/>.</summary>
    /// <param name="isOn">Whether the run is a quick check.</param>
    /// <param name="isReleaseRun">Whether it says that it is a release run.</param>
    /// <param name="filter">Whether it was filtered.</param>
    public static string? Refusal(bool isOn, bool isReleaseRun, SuiteFilterVerdict filter) => (isOn, isReleaseRun, filter) switch
    {
        (false, _, _) => null,
        (true, true, _) => $"{Variable} and {SuiteEnvironment.ReleaseRunVariable} are both set. A quick check leaves out what a release has to prove, so this run fails. Unset one of the two.",
        (true, false, SuiteFilterVerdict.Filtered) => null,
        _ => $"{Variable} is set and this run was not filtered, so it ran the whole suite without the installer lock and without its readings of the machine. Start it with build/test/Invoke-QuickCheck.ps1, or unset the variable.",
    };
}
