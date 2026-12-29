// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A scratch <c>CLAUDE_CONFIG_DIR</c> that Claude Code takes for one whose user has finished the
/// onboarding.
/// </summary>
/// <remarks>
/// <para>
/// With an empty folder the client could start its first-run sign-in, which opens a browser window
/// on the screen of whoever runs the suite. No test can show that the marker prevents this, because
/// it would have to start that sign-in.
/// <see cref="BrowserAI.Tests.HouseRuleTests.EveryScratchClientConfigurationIsSeededAsOnboardedBeforeTheClientRuns"/>
/// checks that every scratch folder is seeded before the client runs.
/// </para>
/// <para>
/// Read in the bundle of Claude Code 2.1.278: the client keeps its global configuration in
/// <see cref="FileName"/>, shows no onboarding when <see cref="Marker"/> is true there, and
/// <c>claude plugin eval</c> writes these same contents for its own throwaway folder. The key is
/// not documented, and <c>claude mcp</c> has no option that does the same, so a new version can
/// change this.
/// </para>
/// </remarks>
internal static class OnboardedClientConfig
{
    /// <summary>
    /// The file of the client's global configuration. A <c>.config.json</c> beside it would win,
    /// and a fresh scratch folder has none.
    /// </summary>
    public const string FileName = ".claude.json";

    /// <summary>The key that says the onboarding is finished.</summary>
    public const string Marker = "hasCompletedOnboarding";

    /// <summary>
    /// What is written. <c>autoUpdates</c> keeps a scratch run from starting the client's own
    /// update, and <c>bypassPermissionsModeAccepted</c> says that no dangerous mode was accepted in
    /// this folder.
    /// </summary>
    public const string Contents =
        "{\"" + Marker + "\":true,\"autoUpdates\":false,\"bypassPermissionsModeAccepted\":false}";

    /// <summary>
    /// Seeds a scratch configuration folder and returns its path. A caller puts the result straight
    /// into the client's environment, so that the seeding cannot be left out on its own.
    /// </summary>
    public static async Task<string> SeedAsync(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        _ = Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, FileName), Contents);

        return directory;
    }
}
