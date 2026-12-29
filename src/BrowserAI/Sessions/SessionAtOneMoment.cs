// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using static BrowserAI.Sessions.SessionStanding;

namespace BrowserAI.Sessions;

/// <summary>What <c>browserai_catch_up</c> reads of a session beside its log.</summary>
/// <remarks>
/// Page 1 is written again with less room when it is too long. With everything read beforehand, writing
/// it touches no session, and every attempt speaks of the same moment.
/// </remarks>
internal sealed record SessionAtOneMoment
{
    /// <summary>The session directory.</summary>
    public required SessionPath Location { get; init; }

    /// <summary>The session's record, as the call found it.</summary>
    public required SessionRecord Record { get; init; }

    /// <summary>When it was read, which every age on the page is counted from.</summary>
    public required DateTimeOffset Now { get; init; }

    /// <summary>What a destroy has to do with it.</summary>
    public required DestroyStands Destroy { get; init; }

    /// <summary>The line about whether something drives it.</summary>
    public required string InUse { get; init; }

    /// <summary>Whether somebody holds it, or nobody can say, so that its newest close is not where it stands.</summary>
    public required bool IsHeld { get; init; }

    /// <summary>Its newest close, or <c>null</c> when it was never closed.</summary>
    public required Statement<RecordedClose>? LastClose { get; init; }

    /// <summary>What is in its folder.</summary>
    public required SessionContents Contents { get; init; }

    /// <summary>The line that says how much it wrote.</summary>
    public required string Output { get; init; }
}
