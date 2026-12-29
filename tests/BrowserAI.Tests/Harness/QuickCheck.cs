// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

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

    /// <summary>Whether this run is one.</summary>
    public static bool IsOn { get; } = Environment.GetEnvironmentVariable(Variable) is "1";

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
