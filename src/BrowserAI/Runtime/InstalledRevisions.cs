// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using BrowserAI.Registration;

namespace BrowserAI.Runtime;

/// <summary>
/// The browser directories the installed BrowserAI's own payload names, which no prune
/// deletes, whichever BrowserAI makes the pass.
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ <b>Added 2026-12-21 with the maintainer's 218 a</b>, in his words verbatim:
/// <i>"218 *"</i>. A browsers root is shared by every BrowserAI of the user: the installed
/// one, a build of the repository and the suite's own runs all keep their browsers in
/// <c>%LOCALAPPDATA%\BrowserAI\browsers</c>, and each names the revisions of its own
/// payload. A pass that judged by its own manifest alone would let a build of the
/// repository one Playwright ahead remove the browser the installed BrowserAI serves its
/// sessions from, so the installed one's manifest is read beside the pass's own and what
/// it names is kept.
/// </para>
/// <para>
/// <b>The installed BrowserAI is the one in the standard folder</b>
/// (<c>Hosting.StandardLocation.InstallRoot</c>), the only folder the shipping install
/// may be in, and it is read where it runs from: <c>current\payload</c>, beside the
/// executable every client is registered with. An install root with no <c>current</c>
/// folder holds no installed BrowserAI, and nothing is kept for it. One whose
/// <c>current</c> folder has no manifest this build can read is a BrowserAI whose needs are
/// unknown, and a pass prunes nothing at all while that is so, because the safe answer to
/// <i>which browsers does it need</i> is then <i>any of them</i>.
/// </para>
/// </remarks>
internal sealed class InstalledRevisions
{
    private InstalledRevisions(string? root, IReadOnlySet<string> directoryNames, string? unreadable)
    {
        Root = root;
        DirectoryNames = directoryNames;
        Unreadable = unreadable;
    }

    /// <summary>
    /// No installed BrowserAI, so nothing is kept for one: what a pass over a scratch
    /// browsers root is handed.
    /// </summary>
    public static InstalledRevisions None { get; } = new(null, new HashSet<string>(StringComparer.OrdinalIgnoreCase), null);

    /// <summary>The install root that was read, or <see langword="null"/> for <see cref="None"/>.</summary>
    public string? Root { get; }

    /// <summary>
    /// Every directory the installed BrowserAI's manifest names, as upstream spells it
    /// (<see cref="BrowserRevision.DirectoryName"/>), compared without regard to case.
    /// </summary>
    public IReadOnlySet<string> DirectoryNames { get; }

    /// <summary>
    /// Why the installed BrowserAI's needs could not be read, as a clause a report can
    /// carry, or <see langword="null"/> when they could or there is no installed BrowserAI.
    /// </summary>
    public string? Unreadable { get; }

    /// <summary>Reads what the BrowserAI installed in <paramref name="installRoot"/> needs.</summary>
    /// <param name="installRoot">The install root, the folder that holds <c>current</c>.</param>
    /// <returns>What it names, nothing when there is no install, or why it could not be read.</returns>
    /// <remarks>
    /// <b>It never throws for a manifest it cannot read</b>: a missing file, one that will
    /// not open and one that does not parse all come back as <see cref="Unreadable"/>, which
    /// a pass answers by pruning nothing. The read is the file's asynchronous read, and the
    /// check for <c>current</c> is the metadata query the file-system rule leaves where it
    /// is.
    /// </remarks>
    public static async Task<InstalledRevisions> ReadAsync(string installRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installRoot);

        var current = Path.Combine(installRoot, RegistrationTarget.CurrentDirectoryName);

        if (!Directory.Exists(current))
        {
            return new InstalledRevisions(installRoot, new HashSet<string>(StringComparer.OrdinalIgnoreCase), null);
        }

        var payload = new PayloadLayout(Path.Combine(current, PayloadLayout.DirectoryName));

        try
        {
            var manifest = await BrowsersManifest.ReadAsync(payload).ConfigureAwait(false);

            return new InstalledRevisions(
                installRoot,
                manifest.Entries.Select(entry => entry.DirectoryName).ToHashSet(StringComparer.OrdinalIgnoreCase),
                null);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException)
        {
            return new InstalledRevisions(
                installRoot,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                $"the BrowserAI installed in '{installRoot}' has no browsers.json this build can read at '{payload.BrowsersManifest}' ({failure.Message}), so which browsers it needs is unknown and none of them can be shown to be unneeded");
        }
    }
}
