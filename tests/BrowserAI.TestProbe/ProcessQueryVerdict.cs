// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.TestProbe;

/// <summary>What a failed <c>OpenProcess</c> over a pid the descendant walk already saw means.</summary>
/// <remarks>
/// <para>
/// A process that exited between the walk and its query is contained: it is no survivor and no escapee.
/// This tells that case from a process that could not be read, without a second try. Any error other than
/// the two below stays <see cref="Verdict.Unreadable"/> and fails the run.
/// </para>
/// <para>
/// <c>ERROR_INVALID_PARAMETER</c> is what <c>OpenProcess</c> gives for a pid no process has.
/// <c>ERROR_ACCESS_DENIED</c> means the pid was given away: Windows grants
/// <c>PROCESS_QUERY_LIMITED_INFORMATION</c> over every unprotected process of the same user, an exited one
/// that somebody still holds included, and gives a pid away only after its owner has gone.
/// </para>
/// <para>
/// A row also reads <see cref="Verdict.Exited"/> when a handle shows that the process has ended, or when its
/// pid names a process created after the one the walk listed. An exited process still answers
/// <c>IsProcessInJob</c> with yes, so the launcher asks whether it is there first.
/// </para>
/// </remarks>
internal static class ProcessQueryVerdict
{
    public const int AccessDenied = 5;

    /// <summary><c>ERROR_INVALID_PARAMETER</c>, for a pid no process has.</summary>
    public const int InvalidParameter = 87;

    /// <summary>What the query established about a walked process.</summary>
    internal enum Verdict
    {
        /// <summary>The handle opened and the row's membership was read from it.</summary>
        Queried,

        /// <summary>The process had gone, so it is no survivor and no escapee.</summary>
        Exited,

        /// <summary>The query failed for another reason, so nothing is known about the row and the run fails.</summary>
        Unreadable,
    }

    /// <summary>Classifies a failed <c>OpenProcess</c> over a pid the walk already saw.</summary>
    public static Verdict ForFailedOpen(int lastError) => lastError switch
    {
        InvalidParameter => Verdict.Exited,
        AccessDenied => Verdict.Exited,
        _ => Verdict.Unreadable,
    };

    /// <summary>Classifies a pid that opened, by the creation time that the walk has for it and the one it has now.</summary>
    /// <param name="walked">The walk's, or 0 when the walk could not read it. Then nothing says whether this is the same process.</param>
    /// <param name="now">The one of the process that has the pid now.</param>
    public static Verdict ForCreationTime(long walked, long now) =>
        walked is 0 ? Verdict.Unreadable
        : walked == now ? Verdict.Queried
        : Verdict.Exited;
}
