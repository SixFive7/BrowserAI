// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Updates;

/// <summary>
/// The update toasts, as the background and the start after an update raise them. Each replaces
/// whatever update toast is showing, and none goes away until the person acts.
/// </summary>
internal interface IUpdateToasts
{
    /// <summary>
    /// A downloaded update has to wait: raises the ready toast and keeps its countdown going. Not
    /// called for an update that installs at once.
    /// </summary>
    Task HeldAsync(string version);

    /// <summary>The background is about to hand over to the installer an update whose ready toast it raised.</summary>
    Task InstallingAsync(string version);

    /// <summary>
    /// The background is about to end its relays for an update: keeps what each one's client needs, so
    /// that the installed toast can say which apps need a reconnect. An update that installs at once
    /// raises no toast that could say it before.
    /// </summary>
    /// <param name="version">The version being installed.</param>
    /// <param name="needs">What each connected relay's client needs once the update has ended it.</param>
    Task EndingAsync(string version, IReadOnlyList<RelayReconnect> needs);

    /// <summary>The start after an update found the new version running.</summary>
    Task InstalledAsync(string version);

    /// <summary>The start after an update found the old version running: the install failed.</summary>
    Task FailedAsync(string version);
}
