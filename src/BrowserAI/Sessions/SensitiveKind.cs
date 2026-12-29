// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>
/// The kinds of file in a session that can hold something sensitive, in the order
/// <c>browserai_catch_up</c> names them.
/// </summary>
/// <remarks>
/// Every kind that BrowserAI and Playwright's server write; <c>internals/facts/playwright-files.md</c> lists
/// them with the version that was checked. The browser profile is named whole and is no kind here.
/// </remarks>
internal enum SensitiveKind
{
    /// <summary>An HTTP Archive, from <c>captureNetwork</c> or saved by a call.</summary>
    HttpArchive,

    /// <summary>A saved login, from <c>browser_storage_state</c>, told by its contents.</summary>
    SavedLogin,

    /// <summary>A Playwright trace, counted by its action log.</summary>
    Trace,

    /// <summary>A transcript of a session.</summary>
    Transcript,

    /// <summary>
    /// A request or a response that the network tools saved under upstream's own name.
    /// </summary>
    NetworkCapture,

    /// <summary>The console's log, or a list of requests.</summary>
    Log,

    PageSnapshot,

    /// <summary>A screenshot, or a picture a page served.</summary>
    Image,

    /// <summary>A page saved as PDF, or one a page served.</summary>
    Pdf,

    Video,

    /// <summary>
    /// Any other file under <c>output\</c>, under a name that a call or a page chose.
    /// </summary>
    OtherOutput,

    /// <summary>A file in the <c>downloads\</c> folder.</summary>
    Download,

    /// <summary>
    /// The browser's temporary folder, named whole. Chromium leaves pictures there that a page
    /// served.
    /// </summary>
    Temporary,

    /// <summary>
    /// BrowserAI's own record of the session, <c>browserai.data</c> and its journal.
    /// </summary>
    Record,
}
