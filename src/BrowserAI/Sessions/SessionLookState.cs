// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>Who had a session open at the moment somebody looked into it.</summary>
/// <remarks>The names are stored in the record, so renaming one turns every row that has it into <see cref="Unknown"/>.</remarks>
internal enum SessionLookState
{
    /// <summary>BrowserAI could not tell.</summary>
    Unknown,

    /// <summary>Nobody: the session was closed.</summary>
    Closed,

    /// <summary>The chat that looked.</summary>
    SameChat,

    /// <summary>Another chat of the same BrowserAI.</summary>
    AnotherChat,

    /// <summary>No chat: the session was open and the chat that opened it had gone.</summary>
    NoChat,

    /// <summary>Another BrowserAI process.</summary>
    AnotherBrowserAi,

    /// <summary>This BrowserAI, which was opening or closing it.</summary>
    OpeningOrClosing,
}
