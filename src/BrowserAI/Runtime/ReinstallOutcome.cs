// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Runtime;

/// <summary>What <c>browserai_reinstall_browser</c> did.</summary>
/// <param name="Browser">The family.</param>
/// <param name="Directory">The folder that was removed and made again.</param>
/// <param name="Deleted">
/// Whether the delete happened at all. An intact browser and one that is gone because its download failed
/// would otherwise look the same.
/// </param>
/// <param name="RemovedBytes">What was there before, or -1 when it could not be measured.</param>
/// <param name="Failures">What would not delete, one line each. Empty on the ordinary path.</param>
/// <param name="Status">Where the family stands now.</param>
internal sealed record ReinstallOutcome(
    string Browser,
    string Directory,
    bool Deleted,
    long RemovedBytes,
    IReadOnlyList<string> Failures,
    ProvisioningStatus Status)
{
    /// <summary>Every folder this call removed and made again: one for a family, two for <see cref="ProvisionedBrowsers.Shared"/>.</summary>
    public IReadOnlyList<string> Directories { get; init; } = [Directory];

    /// <summary>
    /// Whether nothing was deleted because the file that marks the install complete would not go, which is
    /// always the first to go. <see cref="Failures"/> names it.
    /// </summary>
    public bool Untouched { get; init; }

    /// <summary>Those folders as a sentence names them, between the caller's own quotes.</summary>
    public string Named => string.Join("' and '", Directories);
}
