// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Velopack.Locators;

namespace BrowserAI.Updates;

/// <summary>
/// Whether this process is an installed BrowserAI, and where its install root is. The one place in
/// the product that touches <see cref="VelopackLocator"/>.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="VelopackLocator.Current"/> creates <c>packages\</c> and a log file each time (Velopack
/// 1.2), so it is read once and cached. In a process that is not installed the locator exists and
/// reports no version.
/// </para>
/// <para>
/// No data path may be composed from here: an install and an uninstall empty the install root. The
/// data root is <see cref="Hosting.IAppPaths"/>.
/// </para>
/// </remarks>
internal static class InstallLocation
{
    private static readonly Lazy<Located> Resolved = new(Locate, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Whether Velopack installed this process, which is also whether it may update itself.</summary>
    public static bool IsInstalled => Resolved.Value.IsInstalled;

    /// <summary>
    /// The install root, which contains <c>current\</c>, or <see langword="null"/> when this process is
    /// not an installed one.
    /// </summary>
    public static string? RootAppDir => Resolved.Value.RootAppDir;

    /// <summary>
    /// The channel this install came from, or <see langword="null"/>. For reporting only: an update
    /// check that used it would keep somebody who once ran a beta installer on the beta channel.
    /// </summary>
    public static string? InstalledChannel => Resolved.Value.Channel;

    /// <summary>
    /// The version in the package manifest of this install. It must equal
    /// <see cref="Hosting.BuildVersion.Current"/>, which comes from the assembly: a build packed at one
    /// version and compiled at another would update itself again and again.
    /// </summary>
    public static string? InstalledVersion => Resolved.Value.Version;

    /// <summary>
    /// The Velopack pack id this install came from, or <see langword="null"/>. The logon task is named
    /// for it, so a test pack has a task of its own.
    /// </summary>
    public static string? AppId => Resolved.Value.AppId;

    /// <summary>The folder Velopack keeps downloaded packages in, or <see langword="null"/> when this process is not an installed one.</summary>
    public static string? PackagesDir => Resolved.Value.PackagesDir;

    private static Located Locate()
    {
        // `VelopackLocator.Current` throws InvalidOperationException until `VelopackApp.Build().Run()` has
        // run. BrowserAI's Program does that first; a test host never does, and is no install.
        try
        {
            var locator = VelopackLocator.Current;
            var version = locator.CurrentlyInstalledVersion;

            return version is null
                ? new Located(false, null, null, null, null, null)
                : new Located(true, locator.RootAppDir, locator.Channel, version.ToFullString(), locator.AppId, locator.PackagesDir);
        }
        catch (InvalidOperationException)
        {
            return new Located(false, null, null, null, null, null);
        }
    }

    private readonly record struct Located(bool IsInstalled, string? RootAppDir, string? Channel, string? Version, string? AppId, string? PackagesDir);
}
