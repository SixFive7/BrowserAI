// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;

namespace BrowserAI.Runtime;

/// <summary>What <c>playwright-core/browsers.json</c> says about the browsers this build provisions: the revision, the version, and so the directory name.</summary>
/// <remarks>
/// <para>
/// Read the revision from the payload and never write one in C#: a literal would go on resolving after the payload
/// has moved, and give a browser that is present and wrong.
/// </para>
/// <para>
/// Playwright writes <see cref="InstallationCompleteMarker"/> last and does not check it at launch. A half
/// installed tree fails with <c>spawn EFTYPE</c>, and Playwright then marks its dependencies as validated for thirty
/// days. So check the marker before a browser counts as present.
/// </para>
/// </remarks>
internal sealed class BrowsersManifest
{
    /// <summary>The file Playwright writes after a successful install, and the only evidence that a browser directory is complete.</summary>
    public const string InstallationCompleteMarker = "INSTALLATION_COMPLETE";

    private readonly Dictionary<string, BrowserRevision> _browsers;

    private BrowsersManifest(Dictionary<string, BrowserRevision> browsers) => _browsers = browsers;

    /// <summary>Every entry of the manifest, which decides what is current and what is superseded.</summary>
    /// <remarks>
    /// More than <see cref="ProvisionedBrowsers.Families"/>: a Chromium install also lays down <c>ffmpeg</c> and
    /// <c>winldd</c>, and <see cref="RevisionPrune"/> has to recognise those as upstream's as well.
    /// </remarks>
    public IReadOnlyList<BrowserRevision> Entries => [.. _browsers.Values];

    /// <summary>Reads the manifest out of an assembled payload.</summary>
    /// <exception cref="FileNotFoundException">The payload carries no <c>browsers.json</c>.</exception>
    /// <exception cref="InvalidOperationException">It carries one this build cannot read.</exception>
    public static async Task<BrowsersManifest> ReadAsync(PayloadLayout payload)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var path = payload.BrowsersManifest;

        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"The payload is incomplete: '{path}' does not exist, so BrowserAI cannot tell which browser revision it is meant to provision. Run build/payload/Build-Payload.ps1 -FromLock, or install BrowserAI again.",
                path);
        }

        var browsers = new Dictionary<string, BrowserRevision>(StringComparer.OrdinalIgnoreCase);

        using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(path).ConfigureAwait(false));

        if (!document.RootElement.TryGetProperty("browsers", out var entries) || entries.ValueKind is not JsonValueKind.Array)
        {
            throw new InvalidOperationException(
                $"'{path}' carries no 'browsers' array, so the revision this build provisions cannot be read from it.");
        }

        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 } browser
                && entry.TryGetProperty("revision", out var revision) && revision.GetString() is { Length: > 0 } number)
            {
                var version = entry.TryGetProperty("browserVersion", out var browserVersion)
                    ? browserVersion.GetString()
                    : null;

                browsers[browser] = new BrowserRevision(browser, number, version);
            }
        }

        return browsers.Count is 0
            ? throw new InvalidOperationException($"'{path}' names no browser this build could read a revision for.")
            : new BrowsersManifest(browsers);
    }

    /// <summary>What the manifest says about one browser family, by upstream's name for it.</summary>
    /// <exception cref="InvalidOperationException">The manifest does not name it.</exception>
    public BrowserRevision For(string browser) =>
        _browsers.TryGetValue(browser, out var revision)
            ? revision
            : throw new InvalidOperationException(
                $"'{browser}' is not a browser the resolved playwright-core knows about. It names: {string.Join(", ", _browsers.Keys.Order(StringComparer.Ordinal))}.");
}

/// <summary>One browser family's pinned revision, and where it lands on disk.</summary>
/// <param name="Name">The family, as upstream names it.</param>
/// <param name="Revision">The revision, as text, because that is how it stands in the directory name.</param>
/// <param name="BrowserVersion">The marketing version, when the manifest carries one.</param>
internal sealed record BrowserRevision(string Name, string Revision, string? BrowserVersion)
{
    /// <summary>
    /// Everything a directory of this browser is named before the revision, the separator included:
    /// <c>chromium-</c>, <c>chromium_headless_shell-</c>.
    /// </summary>
    /// <remarks>
    /// This is Playwright's own rule: the dashes in the name become underscores, because <c>webkit</c> is also the start of
    /// <c>webkit-technology-preview</c>. Match a directory on this prefix and not on the bare name, or a prune deletes the
    /// wrong tree.
    /// </remarks>
    public string DirectoryPrefix => Name.Replace('-', '_') + "-";

    /// <summary>The directory this revision installs into, relative to the browsers root.</summary>
    public string DirectoryName => DirectoryPrefix + Revision;

    /// <summary>How this browser reads in a sentence written for a model.</summary>
    public string Description =>
        BrowserVersion is { Length: > 0 } version
            ? $"{Name} {version} (revision {Revision})"
            : $"{Name} (revision {Revision})";
}
