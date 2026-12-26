// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Registration;

/// <summary>
/// Whose registration an entry is, decided from its command and an install root.
/// </summary>
/// <remarks>
/// <para>
/// <b>The distinction the configuration app is built around.</b> An entry named
/// <c>browserai</c> that points somewhere we do not own is somebody else's -- a
/// second install, a build from source, a path a person typed -- and BrowserAI
/// neither adopts it, overwrites it nor deletes it. It says where it is and
/// refuses. Inferred intent is never acted on; only an explicit click edits
/// anything.
/// </para>
/// <para>
/// <b>RegisterAI decides it since 2026-10-03</b>, by the same rule: an entry is ours
/// when its command resolves under this install's root or names exactly the command
/// this install writes. <see cref="RegistrationReader"/> maps its words onto these.
/// </para>
/// </remarks>
internal enum RegistrationOwnership
{
    /// <summary>There is no entry of that name.</summary>
    Absent,

    /// <summary>
    /// Ours, and it names this install's server, which is there.
    /// </summary>
    /// <remarks>
    /// <b>The server, not merely a file</b> -- <i>narrowed 2026-09-16, previously
    /// "Ours, and the file it names is there".</i> A pre-split entry naming
    /// <c>current\BrowserAI.exe</c> points at a file that exists and is the
    /// configuration app. <i>Corrected 2026-10-03 (previously "The console subsystem
    /// is what decides it")</i>: RegisterAI is handed the server's own path, and an
    /// entry of ours naming any other file is stale.
    /// </remarks>
    OursAndPresent,

    /// <summary>
    /// Ours -- the command is under our install root -- and it names a file that is
    /// gone, or a file other than this install's server.
    /// </summary>
    /// <remarks>
    /// <b>Two causes, one state, because the action is the same</b> --
    /// <i>widened 2026-09-16, previously "but the file it names is not there any
    /// more. This is what an entry written by an older layout looks like after
    /// the server was renamed".</i> That sentence described half of what an
    /// older layout leaves behind: the other half is an entry naming
    /// <c>current\BrowserAI.exe</c>, which after the 2026-09-15 split is the
    /// configuration app and is still there. Both are re-pointed by the update hook
    /// and both make the window offer <i>Register</i>; what differs is the sentence a
    /// person reads, which <c>ClientState.StatusSentence</c> tells apart by asking
    /// whether the file is there at all.
    /// </remarks>
    OursAndStale,

    /// <summary>
    /// Somebody else's BrowserAI. Reported, never touched.
    /// </summary>
    Foreign,
}

/// <summary>
/// A client's answer about <c>browserai</c> in the user's own configuration.
/// </summary>
/// <remarks>
/// <b>The user scope is the only one BrowserAI reads or writes since 2026-12-25</b>, the
/// maintainer's 235, so this says no scope.
/// </remarks>
/// <param name="File">The file, whether or not it exists.</param>
/// <param name="Command">The command the entry names, or <see langword="null"/>.</param>
/// <param name="Ownership">Whose it is.</param>
/// <param name="Unreadable">
/// Why the configuration could not be read, when that is the reason there is no
/// answer. <see langword="null"/> when it was read -- including when the file simply
/// is not there, which is an answer, not a failure.
/// </param>
/// <param name="ResolvesTo">
/// The file <paramref name="Command"/> resolves to, the way its client resolves it,
/// when RegisterAI found one. Added 2026-10-03.
/// </param>
/// <param name="ToolApproval">
/// What the entry reads about its approval, RegisterAI's <c>toolApproval</c>
/// (<see cref="ToolEntry.ToolApproval"/>): <c>approve</c>, <c>none</c>, <c>ask</c>, <c>deny</c>,
/// another word as the client has it, or <see langword="null"/> where there is no entry of this
/// install's or its client's settings could not be read. Added 2026-12-21, for the page's reading
/// of each client (231 b and 232 b).
/// </param>
/// <param name="Enabled">
/// Whether the app has the entry switched on (<see cref="ToolEntry.Enabled"/>):
/// <see langword="false"/> for one that is there and is not started, and <see langword="null"/>
/// where the app does not say. Added 2026-12-26, for RegisterAI 1.0.0.
/// </param>
internal sealed record RegistrationView(
    string File,
    string? Command,
    RegistrationOwnership Ownership,
    string? Unreadable,
    string? ResolvesTo = null,
    string? ToolApproval = null,
    bool? Enabled = null);
