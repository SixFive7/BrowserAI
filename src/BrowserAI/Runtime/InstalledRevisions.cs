// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using BrowserAI.Registration;

namespace BrowserAI.Runtime;

/// <summary>The browser directories the installed BrowserAI's own payload names, which no prune deletes, whichever BrowserAI makes the pass.</summary>
/// <remarks>
/// <para>
/// Every BrowserAI of the user shares one browsers root: the installed one, a build of the repository and the test suite.
/// Without this, a build one Playwright ahead would remove the browser the installed one serves its sessions from.
/// </para>
/// <para>
/// The installed BrowserAI is the one in <c>Hosting.StandardLocation.InstallRoot</c>, read at <c>current\payload</c>. With
/// no <c>current</c> folder there is none and nothing is kept for it. When its manifest cannot be read, its needs are
/// unknown and a pass prunes nothing.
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

    /// <summary>No installed BrowserAI, so nothing is kept for one: for a pass over a scratch browsers root.</summary>
    public static InstalledRevisions None { get; } = new(null, new HashSet<string>(StringComparer.OrdinalIgnoreCase), null);

    /// <summary>The install root that was read, or <see langword="null"/> for <see cref="None"/>.</summary>
    public string? Root { get; }

    /// <summary>Every directory the installed BrowserAI's manifest names, as upstream spells it, compared without regard to case.</summary>
    public IReadOnlySet<string> DirectoryNames { get; }

    /// <summary>
    /// Why the installed BrowserAI's needs could not be read, as a clause for a report, or <see langword="null"/> when they
    /// could or there is no installed BrowserAI.
    /// </summary>
    public string? Unreadable { get; }

    /// <summary>Reads what the BrowserAI installed in <paramref name="installRoot"/>, the folder that holds <c>current</c>, needs.</summary>
    /// <remarks>It does not throw for a manifest it cannot read: that comes back as <see cref="Unreadable"/>.</remarks>
    public static async Task<InstalledRevisions> ReadAsync(string installRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installRoot);

        var current = Path.Combine(installRoot, RegistrationTarget.CurrentDirectoryName);

        if (IsMissing(current))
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

    /// <summary>Whether nothing is at a path.</summary>
    /// <remarks>
    /// <c>Directory.Exists</c> and <c>File.Exists</c> also say no when Windows refuses to answer. A refusal counts as
    /// something that is there: a manifest is then read or said to be unreadable, and a session is not taken for deleted.
    /// </remarks>
    internal static bool IsMissing(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return false;
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
