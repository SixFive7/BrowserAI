// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Relay;

/// <summary>
/// What a relay knows about itself and its client before the client says anything, for its greeting to
/// the background and for the sentences it answers with.
/// </summary>
/// <remarks>
/// These travel over the pipe, because a process the Task Scheduler starts never sees a client's
/// environment. The client's name and version arrive later, in its <c>initialize</c>.
/// </remarks>
/// <param name="Build">The version this binary was built as.</param>
/// <param name="RelayPid">This process's id.</param>
/// <param name="ClientPid">The client's process id, the relay's parent, or <see langword="null"/> when it could not be read.</param>
/// <param name="Folder">The relay's working directory, which is the folder the client runs in.</param>
/// <param name="DataRoot">The data root the relay was registered for, and the background has to serve.</param>
/// <param name="LogAt">The log a person reads to find out what happened at a moment.</param>
/// <param name="DeveloperStart">
/// For a build that is not installed, the command that starts its background, because the Start Menu
/// starts the installed build; <see langword="null"/> for an installed one.
/// </param>
internal sealed record RelayFacts(
    string Build,
    int RelayPid,
    int? ClientPid,
    string Folder,
    string DataRoot,
    Func<DateTimeOffset, string> LogAt,
    string? DeveloperStart = null);
