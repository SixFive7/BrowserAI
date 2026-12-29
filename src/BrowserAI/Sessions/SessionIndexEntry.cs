// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>One entry, and what following it found.</summary>
internal sealed record SessionIndexEntry
{
    /// <summary>The entry's file name: the SHA-256 of the canonical path, as hex.</summary>
    public required string Key { get; init; }

    /// <summary>The entry file's own absolute path.</summary>
    public required string EntryFile { get; init; }

    /// <summary>The text the entry holds, trimmed. Empty when it could not be read.</summary>
    public required string Pointer { get; init; }

    /// <summary>The session directory, when the pointer resolved to one.</summary>
    public SessionPath? Session { get; init; }

    /// <summary>What following it found.</summary>
    public required SessionIndexEntryState State { get; init; }

    /// <summary>The session's own record. Only on a <see cref="SessionIndexEntryState.Session"/> that was followed at <see cref="SessionIndexDepth.Record"/>.</summary>
    public SessionRecord? Record { get; init; }

    /// <summary>Why this is not a readable session, when it is not.</summary>
    public string? Problem { get; init; }

    /// <summary>Whether a sweep removes this entry. Every state that is not here names a directory that may exist and whose entry nothing would write again.</summary>
    public bool IsRemovable => State
        is SessionIndexEntryState.DirectoryMissing
        or SessionIndexEntryState.NotASession
        or SessionIndexEntryState.Unusable;
}
