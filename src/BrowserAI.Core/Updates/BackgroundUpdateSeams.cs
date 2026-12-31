// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;
using BrowserAI.Sessions;

namespace BrowserAI.Updates;

/// <summary>What the background knows about the build it is and the install it runs from.</summary>
/// <param name="IsInstalled">Whether Velopack installed this process.</param>
/// <param name="PackId">The pack id this install came from, or <see langword="null"/> when it is not known.</param>
/// <param name="Version">The version this binary was built as.</param>
internal sealed record UpdateInstall(bool IsInstalled, string? PackId, string Version)
{
    /// <summary>The facts about this process.</summary>
    public static UpdateInstall OfThisProcess() => new(InstallLocation.IsInstalled, InstallLocation.AppId, BuildVersion.Current);
}

/// <summary>One relay the background serves: one client's connection to BrowserAI.</summary>
/// <param name="Id">
/// The background's own name for it: for the connection in <see cref="IUpdateRelays.Connected"/>, and for the
/// conversation in <see cref="IUpdateRelays.Conversations"/>, where it stays the same when the relay dials again.
/// </param>
/// <param name="ClientName">What the client put in <c>clientInfo.name</c>, or <see langword="null"/>.</param>
/// <param name="ClientVersion">What the client put in <c>clientInfo.version</c>, or <see langword="null"/>.</param>
/// <param name="ProjectFolder">The folder the client started BrowserAI in, or <see langword="null"/> when it is not known.</param>
/// <param name="IdleAt">When the relay's ten-minute countdown runs out. Every message of its client except <c>ping</c> starts it again.</param>
/// <param name="CallInFlight">Whether a call from its client is running now.</param>
internal sealed record RelayState(
    string Id,
    string? ClientName,
    string? ClientVersion,
    string? ProjectFolder,
    DateTimeOffset IdleAt,
    bool CallInFlight)
{
    /// <summary>
    /// What the client needs once the update has ended the relay. The relay judges it, because only it
    /// sees the client's process, and sends it in its greeting.
    /// </summary>
    public RelayReconnect Reconnect { get; init; } = RelayReconnect.Unknown;

    /// <summary>
    /// Which conversation of its client the relay serves, or <see langword="null"/>. Read from the
    /// client's own records, by <see cref="IUpdateRelays.ConnectedWithNamesAsync"/> only: a greeting
    /// cannot carry it, because <c>/clear</c> in Claude Code changes the conversation and tells no
    /// server.
    /// </summary>
    public string? Conversation { get; init; }

    /// <summary>What the person sees that conversation called, read the same way, or <see langword="null"/>.</summary>
    public ConversationName? Label { get; init; }

    /// <summary>The VS Code window the relay's client is a tab of, from its greeting, or <see langword="null"/>.</summary>
    public ClientWindow? Window { get; init; }
}

/// <summary>A relay's answer to <i>ready to end?</i>.</summary>
/// <param name="Ready">
/// Whether its countdown has run out and no call is in flight. From a yes on it holds whatever its
/// client sends, until it is called off or ended.
/// </param>
/// <param name="IdleAt">When its countdown runs out, as the relay read it while answering.</param>
/// <param name="CallInFlight">Whether a call from its client was running while it answered.</param>
internal sealed record RelayReadiness(bool Ready, DateTimeOffset IdleAt, bool CallInFlight);

/// <summary>The relays the background serves, as the update core asks about them and tells them what to do.</summary>
/// <remarks>
/// The core never calls a member while it holds a lock of its own, nor from inside
/// <see cref="BackgroundUpdates.Changed"/> or <see cref="BackgroundUpdates.RelayWithdrew"/>. So the
/// background may call those two from inside its own bookkeeping.
/// </remarks>
internal interface IUpdateRelays
{
    /// <summary>
    /// Every connection of a relay now, in any order, read from memory. For the core's own decisions, because each
    /// connection is asked by itself whether it may end. A relay that dials again has two until the lost one has ended.
    /// </summary>
    IReadOnlyList<RelayState> Connected();

    /// <summary>
    /// The relays connected now, each once, read from memory. For what a person sees or counts: a relay that dials again
    /// is one conversation.
    /// </summary>
    IReadOnlyList<RelayState> Conversations();

    /// <summary>
    /// The same, each with its conversation and what the person sees it called, read from its client's records at this
    /// moment. This default leaves the relays unnamed.
    /// </summary>
    Task<IReadOnlyList<RelayState>> ConnectedWithNamesAsync() => Task.FromResult(Conversations());

    /// <summary>Asks one relay <i>ready to end?</i> for an update to <paramref name="version"/>.</summary>
    /// <remarks>
    /// The core bounds the wait itself and does not read an answer that comes later. A relay that has
    /// gone answers by throwing, which counts as no answer.
    /// </remarks>
    /// <param name="relay">The relay's <see cref="RelayState.Id"/>.</param>
    /// <param name="version">The version the update would install.</param>
    /// <param name="cancellationToken">Cancelled once the answer is no longer wanted.</param>
    /// <returns>The relay's answer.</returns>
    Task<RelayReadiness> AskReadyToEndAsync(string relay, string version, CancellationToken cancellationToken);

    /// <summary>
    /// Takes no new relay from here on, unless one is connected or connecting that did not agree to end.
    /// </summary>
    /// <remarks>
    /// One step in the relays' own bookkeeping, so that no relay is let in between the answer and the
    /// closing. A relay counts as connecting from before its greeting is answered. Its arrival, or its
    /// going, is reported as a change.
    /// </remarks>
    /// <param name="agreed">
    /// The relays that agreed to end, none for an install that asks nobody, or <see langword="null"/> when
    /// the person chose to install now, which needs nobody's agreement.
    /// </param>
    /// <returns>Whether no new relay is taken now.</returns>
    bool TryCloseToNewcomers(IReadOnlyCollection<string>? agreed);

    /// <summary>Takes new relays again, because the install came to nothing.</summary>
    void OpenToNewcomers();

    /// <summary>
    /// Calls the update off for every relay: each goes back to normal and passes on whatever its client
    /// sent while it was holding, and none ends.
    /// </summary>
    void CallOff(string version);

    /// <summary>Ends every relay because the update to <paramref name="version"/> installs now.</summary>
    /// <remarks>
    /// The core waits at most <see cref="BackgroundUpdates.ReadyToEndBound"/> for the returned task and
    /// then installs anyway: <c>Update.exe</c> ends whatever still runs under the install root.
    /// </remarks>
    /// <param name="version">The version that installs.</param>
    /// <param name="now">
    /// Whether the person's install-now asked for it. The relays have not agreed then, so each answers
    /// its calls itself, with a sentence about the update, before it ends.
    /// </param>
    /// <param name="cancellationToken">Cancelled when the background is going down.</param>
    /// <returns>Done once every relay has been told and has gone, as far as the background can tell.</returns>
    Task EndAllAsync(string version, bool now, CancellationToken cancellationToken);
}

/// <summary>
/// The background's sessions, as the update core reads and closes them. Here because this library
/// cannot see the session manager. The threading promise of <see cref="IUpdateRelays"/> holds.
/// </summary>
internal interface IUpdateSessions
{
    /// <summary>Every open session and its countdown, in any order, read from memory. One that is closing is listed until that is over.</summary>
    IReadOnlyList<SessionCountdown> Countdowns();

    /// <summary>
    /// How many calls run now. A call goes on when its client has gone, such as one that installs a browser again, and
    /// then neither a relay nor a session has to say so.
    /// </summary>
    int RunningCalls { get; }

    /// <summary>
    /// Closes every session cleanly for the person's <i>Install now</i>, side by side. It ends once every one is
    /// closed, also one that was closing already, and no call is opening one. Each browser has
    /// <see cref="Sessions.SessionTimes.BrowserCloseCap"/>, and the core waits <see cref="UpdateBudgets.SessionsCloseBound"/>
    /// for it all. From its start no session opens, until <see cref="OpenAgain"/>.
    /// </summary>
    Task CloseAllAsync(CancellationToken cancellationToken);

    /// <summary>Lets sessions open again, because the install came to nothing.</summary>
    void OpenAgain();
}
