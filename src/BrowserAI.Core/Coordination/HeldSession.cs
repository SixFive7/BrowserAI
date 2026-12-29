// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Coordination;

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
