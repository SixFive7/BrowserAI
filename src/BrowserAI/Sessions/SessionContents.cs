// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>What one session's folder holds right now.</summary>
internal sealed record SessionContents
{
    public long Bytes { get; init; }

    public int Files { get; init; }

    /// <summary>Whether Windows would not list a folder in it, so that nothing here is about all of it and every number is a lower bound.</summary>
    public bool IsPartial { get; init; }

    /// <summary>What the files in <c>output\</c> weigh together.</summary>
    public long OutputBytes { get; init; }

    public int OutputFiles { get; init; }

    /// <summary>
    /// When something under the folder was last written, or <c>null</c> when there is nothing. A
    /// browser moves this while a page is open; the record's <c>lastUsed</c> moves only when
    /// BrowserAI writes it.
    /// </summary>
    public DateTimeOffset? LastWritten { get; init; }

    /// <summary>What is there, by bucket, largest first.</summary>
    public IReadOnlyList<ArtifactKind> Kinds { get; init; } = [];

    /// <summary>
    /// Every file that can hold something sensitive, one group per kind, in the order of
    /// <see cref="SensitiveKind"/>. A trace is its action log, with the size of the whole folder.
    /// </summary>
    public IReadOnlyList<SensitiveFiles> Sensitive { get; init; } = [];

    /// <summary>
    /// The browser profile with its whole size, or <c>null</c> when it holds nothing yet.
    /// </summary>
    public SessionFile? Profile { get; init; }

    /// <summary>Where the profile's cookie store is, or <c>null</c>.</summary>
    public string? CookieStore { get; init; }

    /// <summary>Why the folder could not be read, or <c>null</c>.</summary>
    public string? Failure { get; init; }

    /// <summary>
    /// The answer for a folder that could not be walked, which must not read as an empty one.
    /// </summary>
    public static SessionContents Unreadable(string why) => new() { Failure = why };
}
