// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;
using BrowserAI.Updates;

namespace BrowserAI.Registration;

/// <summary>
/// What the installer's environment named for this install. The hooks read it once and write it
/// into the logon task and the registrations.
/// </summary>
/// <param name="DataRoot">
/// The data root the installer named, or <see langword="null"/> for the default. A pack other than the
/// shipping one always has one (<see cref="StandardLocation.DataRootFor"/>).
/// </param>
/// <param name="UpdateSource">
/// The update source the installer named, or <see langword="null"/> for the production feed.
/// </param>
/// <param name="Homes">
/// The folders of the AI apps' settings the installer named, or <see langword="null"/> for none
/// (<see cref="AppHomes"/>). The shipping pack reads none.
/// </param>
/// <remarks>
/// A setting is a command-line argument of the process that uses it, and no running BrowserAI reads
/// a <c>BROWSERAI_</c> variable: a process that the Task Scheduler starts never sees the
/// installer's environment, and would use the default data root instead. The hooks are the
/// exception, because Velopack gives them no other channel.
/// </remarks>
internal sealed record InstallerSettings(string? DataRoot, string? UpdateSource, AppHomes? Homes = null)
{
    /// <summary>The installer named nothing.</summary>
    public static InstallerSettings None { get; } = new(null, null);

    /// <summary>The folders, <see cref="AppHomes.None"/> when none was named.</summary>
    public AppHomes HomesNamed => Homes ?? AppHomes.None;

    /// <summary>
    /// The arguments a client starts the relay with: <c>--mcp</c>, and the data root when the installer
    /// named one.
    /// </summary>
    public IReadOnlyList<string> RelayArguments =>
        DataRoot is { Length: > 0 } root
            ? [RegistrationTarget.McpArgument, SignInTask.DataRootArgument, root]
            : [RegistrationTarget.McpArgument];

    /// <summary>
    /// What the install's hooks saved beside it, for a running BrowserAI, which does not read the
    /// environment.
    /// </summary>
    /// <param name="installRoot">The install whose saved definition is read, or <see langword="null"/>.</param>
    /// <param name="packId">
    /// The pack id the install came from: the shipping install takes no data root and no update source.
    /// </param>
    /// <param name="clock">What the wait for a program that has the definition open is counted on, or <see langword="null"/> for the PC's clock.</param>
    /// <returns>What the install saved, or <see cref="None"/>.</returns>
    public static async Task<InstallerSettings> SavedForAsync(string? installRoot, string? packId, TimeProvider? clock = null)
    {
        var saved = installRoot is { Length: > 0 } root ? await SignInTask.SavedDefinitionAsync(root, clock).ConfigureAwait(false) : null;

        return new(
            StandardLocation.DataRootFor(packId, SignInTask.DataRootIn(saved)),
            StandardLocation.UpdateSourceFor(packId, SignInTask.UpdateSourceIn(saved)),
            AppHomes.For(packId, SignInTask.AppHomesIn(saved)));
    }

    /// <summary>
    /// The arguments an image's install registers its relay with, as its hooks saved them: <c>--mcp</c>
    /// alone for an image that is not an install.
    /// </summary>
    /// <param name="imagePath">The image, which names its install.</param>
    /// <param name="packId">The pack id the install came from.</param>
    /// <param name="clock">What the wait for a program that has the saved arguments open is counted on, or <see langword="null"/> for the PC's clock.</param>
    public static async Task<IReadOnlyList<string>> RelayArgumentsForAsync(string? imagePath, string? packId, TimeProvider? clock = null) =>
        RegistrationTarget.NamedBy(imagePath) is { } target
            ? (await SavedForAsync(target.InstallRoot, packId, clock).ConfigureAwait(false)).RelayArguments
            : None.RelayArguments;

    /// <summary>
    /// The hooks' one read of the installer's environment, and for a setting it does not name, the
    /// value the install saved in its task.
    /// </summary>
    /// <param name="installRoot">
    /// The install the hook runs in, whose saved definition is read, or <see langword="null"/>.
    /// </param>
    /// <param name="packId">
    /// The pack id the install came from. The shipping install takes no data root and no update source,
    /// from the environment or from its task.
    /// </param>
    /// <param name="environment">
    /// Reads a variable; the process's own environment when <see langword="null"/>.
    /// </param>
    /// <returns>What the installer named, or the install saved.</returns>
    /// <remarks>
    /// <para>
    /// The saved value is what keeps a setting fixed. The update hook runs under a background that the
    /// Task Scheduler started, and an uninstall is started by Windows, and neither has the installer's
    /// environment. Without it the first update would move a test pack's install to the default data
    /// root and the public feed.
    /// </para>
    /// <para>
    /// The only read of a <c>BROWSERAI_</c> variable in the product, which
    /// <c>HouseRuleTests.NoRunningBrowserAiReadsABrowserAiVariable</c> holds. A relative data root is
    /// ignored, because it would land in a folder nobody chose.
    /// </para>
    /// </remarks>
    public static async Task<InstallerSettings> ReadAsync(string? installRoot, string? packId, Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;

        var saved = installRoot is { Length: > 0 } root ? await SignInTask.SavedDefinitionAsync(root).ConfigureAwait(false) : null;

        // One variable holds the whole set, so it is never half the installer's and half an older
        // install's.
        var homes = (environment(AppHomes.InstallerVariable) ?? environment(AppHomes.OlderInstallerVariable)) is { Length: > 0 } folders
            ? AppHomes.InInstallerValue(folders)
            : SignInTask.AppHomesIn(saved);

        return new(
            StandardLocation.DataRootFor(
                packId,
                environment(LocalAppDataPaths.RootVariable) is { Length: > 0 } named && Path.IsPathFullyQualified(named) ? named : SignInTask.DataRootIn(saved)),
            StandardLocation.UpdateSourceFor(
                packId,
                environment(UpdateConfiguration.FeedVariable) is { Length: > 0 } source ? source : SignInTask.UpdateSourceIn(saved)),
            AppHomes.For(packId, homes));
    }
}
