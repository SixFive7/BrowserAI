// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Coordination;

/// <summary>
/// What the sessions page knows about one process, the background or a relay connected to it, read
/// from the background's own memory.
/// </summary>
/// <param name="ProcessId">Its pid.</param>
/// <param name="CreatedFileTime">Its creation time, which with the pid is its identity.</param>
/// <param name="Client">
/// What its client said it was at <c>initialize</c>, or <see langword="null"/> before then.
/// </param>
/// <param name="WorkingDirectory">The directory it was started in, which is its client's.</param>
/// <param name="LastToolCall">
/// When a tool call last arrived or was answered, or <see langword="null"/> when none has.
/// </param>
/// <param name="CallsInFlight">How many tool calls it is answering right now.</param>
/// <param name="Sessions">Every session it holds.</param>
/// <param name="Role">One of <see cref="Roles"/>.</param>
/// <remarks>
/// It carries times and no verdict: the page decides whether a process is busy, against the
/// browser-idle period it knows.
/// </remarks>
internal sealed record ServerDescription(
    int ProcessId,
    long CreatedFileTime,
    ClientIdentity? Client,
    string WorkingDirectory,
    DateTimeOffset? LastToolCall,
    int CallsInFlight,
    IReadOnlyList<HeldSession> Sessions,
    string Role = ServerDescription.Roles.Server)
{
    /// <summary>What a process is to the page.</summary>
    public static class Roles
    {
        /// <summary>The default, for a description that names no role.</summary>
        public const string Server = "server";

        /// <summary>The background, which holds every client's sessions.</summary>
        public const string Host = "host";

        /// <summary>
        /// A process an AI app started, which passes its client's calls to the background and holds no
        /// session.
        /// </summary>
        public const string Relay = "relay";
    }
}

/// <summary>What a client called itself in its <c>initialize</c> request.</summary>
/// <param name="Name"><c>clientInfo.name</c>.</param>
/// <param name="Title"><c>clientInfo.title</c>, which most clients leave out.</param>
/// <param name="Version"><c>clientInfo.version</c>.</param>
internal sealed record ClientIdentity(string? Name, string? Title, string? Version);

/// <summary>One session the background holds.</summary>
/// <param name="Directory">The session directory, which is its identity.</param>
/// <param name="Purpose">What its record says it is for.</param>
/// <param name="BrowserOpen">
/// Whether its browser is up: its job holds more processes than the child had at its handshake.
/// </param>
/// <param name="Headed">Whether its browser has a window, which no idle close ends.</param>
/// <param name="Kept">
/// Whether its client has gone and the background keeps it, browser and all, for the next client
/// that names it.
/// </param>
/// <param name="DrivenBy">
/// What the client that drives it called itself, or <see langword="null"/> when none does or it has
/// not said.
/// </param>
/// <param name="DrivenThrough">The pid of the relay that client comes through, when Windows said.</param>
/// <param name="IdleCloseAt">
/// When its idle close ends it if no call comes first, or <see langword="null"/> when none is
/// planned: a headed session, one that never closes, a running call, a close that has run.
/// </param>
/// <param name="LastUsedAt">When a call last named it, or the person last used its window.</param>
/// <param name="NeverCloses">Whether an agent set its browser never to close for being idle.</param>
internal sealed record HeldSession(
    string Directory,
    string? Purpose,
    bool BrowserOpen,
    bool Headed = false,
    bool Kept = false,
    string? DrivenBy = null,
    int? DrivenThrough = null,
    DateTimeOffset? IdleCloseAt = null,
    DateTimeOffset? LastUsedAt = null,
    bool NeverCloses = false);
