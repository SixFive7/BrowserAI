// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>Who or what closed a session's browser.</summary>
/// <remarks>
/// The names are stored in every session's record, so renaming one breaks the records already
/// written. A name this build does not know reads back as <see cref="Unknown"/>.
/// </remarks>
internal enum SessionCloseCause
{
    /// <summary>BrowserAI's own idle countdown.</summary>
    Idle,

    /// <summary>A close call, from this client or another.</summary>
    Caller,

    /// <summary>
    /// A person closed the window: the browser exited cleanly with nobody asking.
    /// </summary>
    WindowClosed,

    /// <summary>
    /// The browser exited after <c>browser_tabs</c> closed its last tab, as Firefox does.
    /// </summary>
    LastTabClosed,

    /// <summary>A browser without a window exited cleanly with nobody asking.</summary>
    BrowserEnded,

    /// <summary>The browser ended with a non-zero exit code: a crash or a kill.</summary>
    BrowserCrashed,

    /// <summary>The browser server, the node child, ended with nobody ending it.</summary>
    ServerEnded,

    /// <summary>
    /// BrowserAI was asked to stop through its pipe, as the uninstaller does. Older records also
    /// hold it for an update and for a stop by a person.
    /// </summary>
    Stopped,

    /// <summary>
    /// The BrowserAI a client started shut down because that client went away. Only the in-process
    /// tests record it.
    /// </summary>
    ServerShutDown,

    /// <summary>The session was let go after its client went away, with nothing to keep.</summary>
    Released,

    /// <summary>A resume closed the browser to open it with other settings.</summary>
    SettingsChanged,

    /// <summary>The background closed every session to install an update.</summary>
    Updating,

    /// <summary>The background ended on a failure and closed its sessions on the way out.</summary>
    Failed,

    /// <summary>Windows was signing the person out or shutting down.</summary>
    SignOut,

    /// <summary>Never recorded, only read back: an opening that no close followed.</summary>
    Unrecorded,

    /// <summary>Read back: a cause this build does not know.</summary>
    Unknown,
}
