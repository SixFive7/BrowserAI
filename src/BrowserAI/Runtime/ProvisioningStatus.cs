// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Runtime;

/// <summary>Where a browser family stands on this machine now.</summary>
internal enum ProvisioningState
{
    /// <summary>The browser is there and complete: its folder carries upstream's completion marker, which upstream itself does not check at a launch.</summary>
    Installed,

    /// <summary>
    /// The browser is being made ready, here or in another BrowserAI process. Browser calls wait for it
    /// (<see cref="BrowserProvisioner.WaitUntilUsableAsync"/>).
    /// </summary>
    /// <remarks>
    /// It may be waiting for another process or for the install of another browser, removing what a broken
    /// install left, downloading, unpacking or removing old revisions. The sentence beside the state says
    /// which, as far as this process knows.
    /// </remarks>
    Provisioning,

    /// <summary>The last attempt ended badly, or there was none. The detail says which.</summary>
    Failed,
}

/// <summary>What the browsers root holds for one family, and why.</summary>
/// <param name="Browser">The family asked about.</param>
/// <param name="State">Where it stands.</param>
/// <param name="Directory">Where the browser is, or would be.</param>
/// <param name="Detail">A sentence that a person or a model can act on.</param>
internal sealed record ProvisioningStatus(string Browser, ProvisioningState State, string Directory, string Detail)
{
    /// <summary>How far a running install is, or <see langword="null"/> when none runs or none has been measured yet.</summary>
    /// <remarks>Numbers and not a sentence, because <c>SessionErrors.WaitsForTheDownload</c> writes its own.</remarks>
    public ProvisioningProgress? Progress { get; init; }

    /// <summary>
    /// When the browser itself is complete and this is not told as installed: the shared component that is
    /// missing, which the browser cannot start without, or which the caller asked for as well.
    /// </summary>
    public string? OnlyMissing { get; init; }

    /// <summary>
    /// Whether the install is another BrowserAI process's, which this one waits for. It has started no
    /// download, and <see cref="Progress"/> counts from the moment it began to wait.
    /// </summary>
    public bool ByAnotherProcess { get; init; }

    /// <summary>Whether the install waits for the install of another browser to end, and has started no download yet.</summary>
    public bool WaitsForItsTurn { get; init; }

    /// <summary>
    /// On a <see cref="ProvisioningState.Failed"/> answer: how long BrowserAI still waits before a browser
    /// call starts the next install, or <see langword="null"/> when the next one starts it.
    /// </summary>
    public TimeSpan? NextAttemptIn { get; init; }
}

/// <summary>How far an install is, measured on the disk.</summary>
/// <remarks>
/// Bytes on disk are the only sign there is: <c>@playwright/mcp</c> sends no progress, and the
/// installer's own percentages are switched off with <c>--no-progress</c>. The number behind it falls
/// once, when upstream removes the archive it has unpacked.
/// </remarks>
/// <param name="Written">
/// What this attempt has added to the two folders that are this family's own, the one it downloads into
/// and the browser's. The rest of the browsers root is left out, because another family can grow or be
/// removed there at the same time. Counted from the first look, because an install that broke off may have
/// left something in them.
/// </param>
/// <param name="DownloadBytes">What this family's download costs in total, or 0 when nobody has measured it.</param>
/// <param name="Elapsed">How long this attempt has been running.</param>
/// <param name="Extracting">Whether the browser's folder has appeared, which is when unpacking begins.</param>
internal sealed record ProvisioningProgress(long Written, long DownloadBytes, TimeSpan Elapsed, bool Extracting);
