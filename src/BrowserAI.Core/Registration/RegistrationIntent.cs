// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Registration;

/// <summary>What asks for a registration pass, and so what it may do.</summary>
internal enum RegistrationIntent
{
    /// <summary>
    /// The install hook. An entry of ours is made to name this install's server, and one that already
    /// does is kept.
    /// </summary>
    Install,

    /// <summary>The update hook. It registers nothing: the next start of the background does.</summary>
    Update,

    /// <summary>An uninstall. An entry that was not there is no failure.</summary>
    Uninstall,

    /// <summary>
    /// A start of the background: each app's entry is made to follow BrowserAI's settings, and one that
    /// already does is not written.
    /// </summary>
    Start,

    /// <summary>
    /// A person changed a setting on the page. The same as a start, and the change is made at once.
    /// </summary>
    Settings,
}
