// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Registration;

/// <summary>
/// Whose registration an entry is. RegisterAI decides it: an entry is ours when its command
/// resolves under this install's root or names exactly the command this install writes.
/// </summary>
/// <remarks>
/// An entry named <c>browserai</c> that points anywhere else belongs to a second install, a
/// build from source or a person. BrowserAI says where it points and does not touch it.
/// </remarks>
internal enum RegistrationOwnership
{
    /// <summary>There is no entry of that name.</summary>
    Absent,

    /// <summary>Ours, and it names this install's server, which is there.</summary>
    OursAndPresent,

    /// <summary>Ours, and it names a file that is gone, or a file other than this install's server. Both are put right by a register.</summary>
    OursAndStale,

    /// <summary>Somebody else's BrowserAI. Reported, never touched.</summary>
    Foreign,
}

/// <summary>A client's answer about <c>browserai</c> in the user's own configuration, the only scope BrowserAI reads or writes.</summary>
/// <param name="File">The file, whether or not it exists.</param>
/// <param name="Command">The command the entry names, or <see langword="null"/>.</param>
/// <param name="Ownership">Whose it is.</param>
/// <param name="Unreadable">
/// Why the configuration could not be read, or <see langword="null"/> when it was. A file that
/// is not there is an answer, not a failure.
/// </param>
/// <param name="ResolvesTo">
/// The file <paramref name="Command"/> resolves to, the way its client resolves it, when
/// RegisterAI found one.
/// </param>
/// <param name="ToolApproval">
/// What the entry reads about its approval (<see cref="ToolEntry.ToolApproval"/>), or
/// <see langword="null"/> where there is no entry of this install's or its client's settings
/// could not be read.
/// </param>
/// <param name="Enabled">
/// <see langword="false"/> for an entry that is there and is not started, and
/// <see langword="null"/> where the app does not say (<see cref="ToolEntry.Enabled"/>).
/// </param>
internal sealed record RegistrationView(
    string File,
    string? Command,
    RegistrationOwnership Ownership,
    string? Unreadable,
    string? ResolvesTo = null,
    string? ToolApproval = null,
    bool? Enabled = null);
