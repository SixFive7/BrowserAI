// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Hosting;

/// <summary>
/// Every path BrowserAI keeps data in outside a session directory. An interface, so that a test can
/// move all of it to a scratch folder.
/// </summary>
/// <remarks>
/// <para>
/// The data root is <c>%LocalAppData%\BrowserAI</c> and the install root is
/// <c>%LocalAppData%\BrowserAI.app</c>: siblings, neither inside the other. Velopack empties an
/// install root on a repair, an overwriting install and an uninstall, and offers no hook before it
/// does, so data kept in there is lost.
/// </para>
/// <para>
/// Never derive the data root from the install root or from the image path,
/// <c>AppContext.BaseDirectory</c> included. The installer's <c>--installto</c> puts the binary
/// anywhere, and an update replaces the folder it runs from.
/// </para>
/// </remarks>
internal interface IAppPaths
{
    /// <summary>The data root. A sibling of the install root, never a parent or a child of it.</summary>
    string RootAppDir { get; }

    /// <summary>Where the rolling process log is written.</summary>
    string LogDirectory { get; }

    /// <summary>Where the browsers are installed.</summary>
    /// <remarks>
    /// Always absolute. It reaches the child as <c>PLAYWRIGHT_BROWSERS_PATH</c>, and Playwright
    /// resolves a relative value against <c>INIT_CWD</c>, inherited from any npm process above it, so
    /// the browser would land in a folder nobody chose, without an error.
    /// </remarks>
    string BrowsersDirectory { get; }

    /// <summary>
    /// The session index: one file per session directory, named for the hash of its canonical path and
    /// holding that path.
    /// </summary>
    /// <remarks>
    /// It is the only list of session directories there is. Without an entry a session is not lost, but
    /// it is not listed until somebody opens it again.
    /// </remarks>
    string IndexDirectory { get; }

    /// <summary>Where one run of BrowserAI keeps the config files it generates for its children.</summary>
    /// <remarks>
    /// One folder per run, because upstream resolves a relative file name against the child's working
    /// directory, and two runs must not write into one. The config is not part of a session's lasting
    /// state, so it does not go into the session directory; see <see cref="Sessions.SessionLayout"/>
    /// for what may stand there.
    /// </remarks>
    string InstanceRoot { get; }
}
