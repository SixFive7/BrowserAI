// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Sessions;

namespace BrowserAI.Runtime;

/// <summary>
/// The module that Node loads before Playwright's server, so that no file of a session is written through a link that an
/// agent made. <c>link-guard.cjs</c> says how, and why.
/// </summary>
/// <remarks>
/// BrowserAI itself is not under it, because <see cref="CanonicalPath"/> has to follow the links that the person made. So
/// whatever a browser server is given of BrowserAI's own has to be named by <see cref="RealNameOf"/>: the person may keep
/// those folders behind a link, and the server could not follow it. A session's folder has its real name already.
/// </remarks>
internal static class LinkGuard
{
    /// <summary>The module's file name in the source, and the end of the one it gets on the disk.</summary>
    public const string FileName = "link-guard.cjs";

    /// <summary>What Node is started with so that it loads the module, for the front of its command line.</summary>
    /// <remarks>
    /// Node calls the part that the module uses experimental, and says so on stderr at every start, which is where a
    /// session's log looks for trouble.
    /// </remarks>
    /// <param name="module">The path that <see cref="WriteAsync"/> gave.</param>
    public static IReadOnlyList<string> Arguments(string module) => ["--disable-warning=ExperimentalWarning", "--require", module];

    /// <summary>Where the module of one launch lies: beside its config file.</summary>
    /// <remarks>Never in the session's folder, where the agent that it stops may write.</remarks>
    /// <param name="configFile">The config file of the launch.</param>
    public static string BesideOf(string configFile) => $"{configFile}.{FileName}";

    /// <summary>Writes the module of one launch.</summary>
    /// <param name="configFile">The config file of the same launch.</param>
    /// <returns>The module's path.</returns>
    public static async Task<string> WriteAsync(string configFile)
    {
        var module = EmbeddedResource.BytesOf(typeof(LinkGuard).Assembly, "BrowserAI." + FileName)
            ?? throw new InvalidOperationException($"This build of BrowserAI does not carry {FileName}.");

        var path = BesideOf(configFile);

        await File.WriteAllBytesAsync(path, module).ConfigureAwait(false);
        return path;
    }

    /// <summary>A path of BrowserAI's own with every link in it followed, or as it is spelled when Windows does not say.</summary>
    /// <param name="path">A file or a folder, which need not exist.</param>
    public static string RealNameOf(string path) =>
        VolumeIdentity.DosSpellingOf(path, CanonicalPath.AncestorWalkLimit).Spelling ?? path;
}
