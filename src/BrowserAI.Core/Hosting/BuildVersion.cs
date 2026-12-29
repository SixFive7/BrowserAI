// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Reflection;

namespace BrowserAI.Hosting;

/// <summary>The version this binary was built as, which the build derives from the nearest git tag.</summary>
/// <remarks>
/// <para>
/// Read from <see cref="AssemblyInformationalVersionAttribute"/> and never from
/// <c>Assembly.GetName().Version</c>: MinVer sets the assembly version to <c>{Major}.0.0.0</c>, so
/// every 1.x build would report <c>1.0.0.0</c>.
/// </para>
/// <para>
/// It carries no build metadata, because the update path compares it with the version the feed
/// serves, and a decorated copy never equals that one.
/// </para>
/// </remarks>
internal static class BuildVersion
{
    /// <summary>
    /// What a binary without an informational version reports. The pre-release suffix makes sure it is
    /// never taken for a release.
    /// </summary>
    public const string Unknown = "0.0.0-unknown";

    /// <summary>The version this binary was built as.</summary>
    public static string Current { get; } =
        typeof(BuildVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            is { Length: > 0 } informational
            ? informational
            : Unknown;

    /// <summary>
    /// Whether this build is not a release: a build between two tags carries a pre-release suffix.
    /// </summary>
    public static bool IsPreRelease { get; } = HasPreReleaseSuffix(Current);

    /// <summary>
    /// Whether a semantic version string carries a pre-release suffix. A <c>-</c> can mean nothing
    /// else, because build metadata is not allowed here.
    /// </summary>
    public static bool HasPreReleaseSuffix(string version)
    {
        ArgumentNullException.ThrowIfNull(version);

        return version.Contains('-', StringComparison.Ordinal);
    }
}
