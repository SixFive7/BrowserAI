// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The repository files that the harness's static initialisers read, compiled into the suite:
/// an initialiser cannot await, and the repository reads files asynchronously only.
/// </summary>
/// <remarks>
/// A run with <c>--no-build</c> sees the copy of its last build. A test about one of these
/// files reads the working tree's own.
/// </remarks>
internal static class RepositoryCopy
{
    /// <summary>The committed snapshot of the payload's <c>browsers.json</c>.</summary>
    public const string BrowsersSnapshot = "upstream/snapshots/browsers.json";

    /// <summary>The release script, whose variables are the release layout.</summary>
    public const string ReleaseScript = "build/release/New-Release.ps1";

    public const string ToolVerdicts = "tool-verdicts.json";

    /// <summary>Where the product's project files are, and the prefix of their copies.</summary>
    public const string ProductProjectPrefix = "src/";

    /// <summary>
    /// Every product project file: its path from the repository's root with forward slashes, and
    /// the name of its copy. The names are read from the assembly, because the suite's project
    /// includes them with a glob and MSBuild writes their folders with backslashes.
    /// </summary>
    public static IReadOnlyList<(string Path, string Resource)> ProductProjects() =>
    [
        .. typeof(RepositoryCopy).Assembly.GetManifestResourceNames()
            .Select(static resource => (Path: resource.Replace('\\', '/'), Resource: resource))
            .Where(static project => project.Path.StartsWith(ProductProjectPrefix, StringComparison.Ordinal)
                && project.Path.EndsWith(".csproj", StringComparison.Ordinal))
            .OrderBy(static project => project.Path, StringComparer.Ordinal),
    ];

    /// <summary>The bytes of one of the files, as the build compiled them in.</summary>
    public static byte[] Bytes(string relativePath) =>
        EmbeddedResource.BytesOf(typeof(RepositoryCopy).Assembly, relativePath)
        ?? throw new InvalidOperationException(
            $"The suite was built without its copy of '{relativePath}', which BrowserAI.Tests.csproj compiles in.");

    /// <summary>The text of one of the files, without a byte-order mark.</summary>
    public static string Text(string relativePath)
    {
        var bytes = Bytes(relativePath);
        var start = bytes is [0xEF, 0xBB, 0xBF, ..] ? 3 : 0;

        return System.Text.Encoding.UTF8.GetString(bytes, start, bytes.Length - start);
    }
}
