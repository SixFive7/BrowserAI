// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.RegularExpressions;
using BrowserAI.Hosting;

namespace BrowserAI.Runtime;

/// <summary>
/// The module that Node loads before Playwright's installer, so that a browser only comes from the sites that
/// Playwright names. <c>installer-guard.cjs</c> says what it refuses, and why.
/// </summary>
internal static partial class InstallerGuard
{
    /// <summary>The module's file name.</summary>
    public const string FileName = "installer-guard.cjs";

    /// <summary>Writes the module into the folder of one install.</summary>
    /// <param name="directory">The folder that the installer downloads into, which is emptied before each install.</param>
    /// <returns>The module's path, for Node's <c>--require</c>.</returns>
    public static async Task<string> WriteAsync(string directory)
    {
        var module = EmbeddedResource.BytesOf(typeof(InstallerGuard).Assembly, "BrowserAI." + FileName)
            ?? throw new InvalidOperationException($"This build of BrowserAI does not carry {FileName}.");

        var path = Path.Combine(directory, FileName);

        await File.WriteAllBytesAsync(path, module).ConfigureAwait(false);
        return path;
    }

    /// <summary>What the module last refused and why, as one sentence, or <see langword="null"/> when it refused nothing.</summary>
    /// <param name="output">Everything the installer wrote.</param>
    public static string? RefusalIn(string output) => Refused().Matches(output).LastOrDefault()?.Value;

    [GeneratedRegex(@"BrowserAI refused this download: [^\r\n]+", RegexOptions.CultureInvariant)]
    private static partial Regex Refused();
}
