// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Registration;

namespace BrowserAI.App;

/// <summary>
/// One AI app's whole state, as the page shows it and <c>--report</c>
/// writes it.
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ <b>Added 2026-09-24, and it exists because separate control per client is a
/// requirement and not a rendering detail.</b> The maintainer, verbatim: <i>"I
/// easy I want separate control over system level registration between codex and
/// claude."</i> Every question the window can ask -- is there a client, what does
/// it say is registered, whose is it, may I offer to change it -- had exactly one
/// answer on <see cref="AppState"/> before this type, and one answer for two
/// clients is a window whose buttons are ambiguous.
/// </para>
/// <para>
/// <b>One state per client, and no aggregate that hides one of them.</b>
/// <see cref="AppState.StatusSentence"/> joins these and never reduces them,
/// so a client whose registration is foreign or unreadable cannot be averaged
/// away by one that is fine.
/// </para>
/// </remarks>
internal sealed record ClientState
{
    /// <summary>Which app this is, as RegisterAI names it.</summary>
    public required AiApp Client { get; init; }

    /// <summary>The client executable, or <see langword="null"/> when none was found.</summary>
    public required string? ClientPath { get; init; }

    /// <summary>What this app's user-scope configuration says.</summary>
    public required RegistrationView UserScope { get; init; }

    /// <summary>
    /// Whether this install composed a server command at all.
    /// </summary>
    /// <remarks>
    /// <b>Copied onto every client deliberately.</b> It is a fact about the
    /// install and not about the client, and it is here so that
    /// <see cref="MayRegister"/> is a whole predicate and not half of one the
    /// caller has to remember to complete. The version that lived on
    /// <see cref="AppState"/> was completed by the dialog, which is exactly the
    /// shape that goes wrong when a second call site appears.
    /// </remarks>
    public required bool ServerComposed { get; init; }

    /// <summary>
    /// What RegisterAI advises about the entry, in its own words, a code this build has never met
    /// included. Added 2026-12-26, for RegisterAI 1.0.0.
    /// </summary>
    public IReadOnlyList<ToolAdvice> Advice { get; init; } = [];

    /// <summary>
    /// What RegisterAI could not read or found wrong about the app, in its own words, or
    /// <see langword="null"/>. Added 2026-12-26, for RegisterAI 1.0.0. <i>That RegisterAI gave no
    /// answer at all is <see cref="AppState.Unanswered"/>'s since the same day (previously this
    /// type's own <c>Unanswered</c>).</i>
    /// </summary>
    public string? Error { get; init; }

    /// <summary>Whether a client was found to talk to.</summary>
    public bool ClientFound => ClientPath is { Length: > 0 };

    /// <summary>
    /// The one sentence about this client, which is what a person reads first.
    /// </summary>
    /// <remarks>
    /// <b>The order is the order of what a person can do about it.</b> A machine
    /// with no client cannot be registered at all, so that is said before
    /// anything about registration; a foreign entry is said with its path,
    /// because the only way out of it is for a person to decide which install
    /// they meant.
    /// </remarks>
    /// <returns>The sentence.</returns>
    public string StatusSentence()
    {
        if (!ClientFound)
        {
            return $"{Client.DisplayName} was not found on this PC, so BrowserAI has not been registered with it.";
        }

        if (UserScope.Unreadable is { } unreadable)
        {
            return unreadable;
        }

        return UserScope.Ownership switch
        {
            RegistrationOwnership.OursAndPresent when UserScope.Enabled is false =>
                $"Registered for all your {Client.DisplayName} projects, and switched off in {Client.DisplayName}, which does not start it.",
            RegistrationOwnership.OursAndPresent =>
                $"Registered for all your {Client.DisplayName} projects.",
            RegistrationOwnership.OursAndStale => StaleSentence(),
            RegistrationOwnership.Foreign =>
                $"Another BrowserAI is registered with {Client.DisplayName} at '{UserScope.Command}'. Nothing here will change it.",
            _ => $"Not registered for your {Client.DisplayName} projects.",
        };
    }

    /// <summary>
    /// The two ways an entry of ours can be stale, as two sentences.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Added 2026-09-16, because one of them stopped being true.</b>
    /// <c>OursAndStale</c> used to mean one thing -- the file is gone -- and the
    /// sentence said so. Since the classifier started requiring the file to be
    /// the <b>server</b> and not merely present, it also covers the state
    /// every pre-split install is in: an entry naming
    /// <c>current\BrowserAI.exe</c>, which is there and is this very
    /// application. Telling that person the file "is not there any more" is a
    /// sentence they can check and find false, which is the fastest way to lose
    /// somebody's trust in a status line.
    /// </para>
    /// <para>
    /// <b>The question asked here is whether the file exists, and that is not a
    /// second classifier.</b> Ownership has already been decided; this picks the
    /// wording for a state that has two causes and one remedy. The file asked about
    /// is the one RegisterAI resolved the entry to, so it is the path the classifier
    /// asked about. <i>Corrected 2026-10-03 (previously "The expansion is
    /// <c>McpRegistryView.Expand</c>'s"), when the reading moved to RegisterAI.</i>
    /// </para>
    /// </remarks>
    /// <returns>The sentence.</returns>
    private string StaleSentence()
    {
        var named = UserScope.Command ?? "<none>";

        // What puts it right, since 2026-12-28 (previously "Register again to repair it.", which
        // nothing a person has is called). A start of the background repairs the entry, or removes
        // it where the app is switched off; the page offers a repair only while it is on.
        const string WayOut = "The next start of BrowserAI tries to put that right. BrowserAI's page does it at once, under Your AI apps, while the app is switched on there.";

        return File.Exists(UserScope.ResolvesTo ?? named)
            ? $"Registered with {Client.DisplayName} to the wrong binary: the entry names '{named}', which is not this install's BrowserAI. {WayOut}"
            : $"Registered with {Client.DisplayName}, but the entry names '{named}', which is not there any more. {WayOut}";
    }

    /// <summary>
    /// Whether a user-scope <i>register</i> action is offered for this client.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>It now includes <c>OursAndPresent</c> -- 2026-09-24 -- and that is
    /// the re-register affordance the research found missing.</b> Before this
    /// there was no way at all to make BrowserAI rewrite an entry that was
    /// already correct, which is what a person needs after editing their own copy
    /// of it by hand and wanting the product's version back. What changes with
    /// the state is the LABEL, not the availability: see the browser tab's
    /// registration section, <see cref="Page.PageContent"/>, which took it over from
    /// the configuration window on 2026-10-03. Foreign and unreadable are still
    /// refused, because neither is ours to write over.
    /// </remarks>
    public bool MayRegister =>
        ClientFound
        && ServerComposed
        && UserScope.Unreadable is null
        && UserScope.Ownership is not RegistrationOwnership.Foreign;

    /// <summary>Whether the <i>unregister</i> action is offered for this client.</summary>
    /// <remarks>
    /// <para>
    /// <b>Only for an entry we wrote.</b> A foreign one is never removed -- that
    /// is somebody else's install and removing it would be this product
    /// uninstalling another.
    /// </para>
    /// <para>
    /// ⚠️ <b>And never over a configuration that could not be read</b>, which
    /// this did not check until a test constructed the combination. The reader
    /// answers <see cref="RegistrationOwnership.Absent"/> whenever it fails, so
    /// today the two cannot co-occur and the guard is unreachable -- which is
    /// exactly the kind of guard that stops being unreachable when somebody
    /// makes the reader smarter. It is here because the symmetry is the
    /// invariant: <b>no action is offered on top of a state nobody
    /// established</b>, and <see cref="MayRegister"/> already said so.
    /// </para>
    /// </remarks>
    public bool MayUnregister =>
        ClientFound
        && UserScope.Unreadable is null
        && UserScope.Ownership is RegistrationOwnership.OursAndPresent;

    /// <summary>One client's whole state, from what RegisterAI said about it.</summary>
    /// <param name="reading">RegisterAI's answer about the client.</param>
    /// <param name="serverComposed">Whether this install composed a server command.</param>
    /// <returns>What is true right now for that client.</returns>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    /// <remarks>
    /// <i>Until 2026-10-03 this read the client itself, through each client's own
    /// command line and files; <see cref="RegistrationReader.ReadAsync"/> asks RegisterAI
    /// now, and this keeps the shape the window and the report were built on.</i>
    /// </remarks>
    public static ClientState From(ClientReading reading, bool serverComposed)
    {
        ArgumentNullException.ThrowIfNull(reading);

        return new ClientState
        {
            Client = reading.Client,
            ClientPath = reading.ClientPath,
            ServerComposed = serverComposed,
            UserScope = reading.UserScope,
            Advice = reading.Advice,
            Error = reading.Error,
        };
    }
}
