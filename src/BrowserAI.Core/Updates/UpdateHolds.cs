// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Updates;

/// <summary>Where a downloaded update stands.</summary>
internal enum UpdateHoldState
{
    /// <summary>No update is downloaded and waiting.</summary>
    None,

    /// <summary>An update is downloaded and waits: something still uses BrowserAI, or the background is asking its relays whether they may end.</summary>
    Held,

    /// <summary>Every relay agreed, and the background is handing over to the installer.</summary>
    Installing,
}

/// <summary>What the person has to do in one client once an update has ended its relay.</summary>
/// <remarks>
/// Measured at Claude Code 2.1.358: VS Code's extension and <c>claude -p</c> start a dead stdio
/// server again at their next call. The one in a terminal starts it again only within the turn it
/// ended in, and refuses its tools from the next turn on. Codex does not start it again. How to
/// check it again is in <c>internals/kb/ai-apps.md</c>.
/// </remarks>
internal enum RelayReconnect
{
    /// <summary>Nothing: the client starts BrowserAI again at its next call, as VS Code's Claude Code and <c>claude -p</c> do.</summary>
    None,

    /// <summary>Claude Code in a terminal: the person runs <c>/mcp</c>, picks BrowserAI and chooses Reconnect.</summary>
    McpReconnect,

    /// <summary>Codex: BrowserAI comes back only in a new conversation.</summary>
    NewConversation,

    /// <summary>The client did not say enough to tell which of the three it is.</summary>
    Unknown,
}

/// <summary>One browser session that holds the update.</summary>
/// <param name="Directory">The session directory.</param>
/// <param name="Purpose">What its record says it is for, or <see langword="null"/> when it says nothing.</param>
/// <param name="ClosesAt">
/// When its idle countdown closes it if no call or input comes first, or <see langword="null"/>
/// when an agent set it never to close for idleness.
/// </param>
internal sealed record HoldingSession(string Directory, string? Purpose, DateTimeOffset? ClosesAt);

/// <summary>One relay: one client's connection to BrowserAI.</summary>
/// <param name="Client">What the client called itself, with its version when it gave one.</param>
/// <param name="ProjectFolder">The folder the client started BrowserAI in, or <see langword="null"/> when it is not known.</param>
/// <param name="IdleAt">
/// When its activity countdown runs out. From then on the relay holds the update only while
/// <paramref name="CallInFlight"/> is set. It still ends when the update installs.
/// </param>
/// <param name="CallInFlight">Whether a call from its client is running now.</param>
/// <param name="Reconnect">What its client needs once the update has ended it.</param>
/// <param name="Conversation">
/// Which conversation of its client the relay serves, Claude Code's session id or Codex's thread
/// id, or <see langword="null"/> when that could not be read. No page shows it.
/// </param>
/// <param name="Label">
/// What the person sees that conversation called, or <see langword="null"/> for a client whose
/// records BrowserAI does not read.
/// </param>
/// <param name="Window">The VS Code window its client is a tab of, or <see langword="null"/> for any other client.</param>
internal sealed record HoldingRelay(
    string Client,
    string? ProjectFolder,
    DateTimeOffset IdleAt,
    bool CallInFlight,
    RelayReconnect Reconnect,
    string? Conversation = null,
    ConversationName? Label = null,
    ClientWindow? Window = null)
{
    /// <summary>
    /// The background's own name for the connection (<see cref="RelayState.Id"/>), by which a reader knows the same
    /// relay in two snapshots. No page shows it.
    /// </summary>
    public string? Id { get; init; }

    /// <summary>What its client put in <c>clientInfo.name</c>, or <see langword="null"/>.</summary>
    public string? ClientName { get; init; }

    /// <summary>What its client put in <c>clientInfo.version</c>, or <see langword="null"/>.</summary>
    public string? ClientVersion { get; init; }
}

/// <summary>
/// The downloaded update and everything that holds it back, read at one moment. The background
/// makes it (<see cref="IUpdateHolds"/>), and the update toast and the page's update view show it.
/// </summary>
/// <remarks>
/// <para>
/// Sessions and relays hold an update, each with a countdown that activity restarts. A browser
/// whose countdown ends closes. A relay whose countdown ends stops holding the update and goes on
/// running: only the agreement of all relays ends it. Every relay is listed, holding or not,
/// because every one ends when the update installs, and the person is told before it does which
/// apps will need a reconnect.
/// </para>
/// <para>
/// A countdown is always the moment it runs out and never a remaining time. A reader computes what
/// is left against its own clock, so a snapshot read a second ago is still right.
/// </para>
/// </remarks>
/// <param name="ReadAt">When it was read.</param>
/// <param name="State">Where the update stands.</param>
/// <param name="Version">The version downloaded and waiting, or <see langword="null"/> when <paramref name="State"/> is <see cref="UpdateHoldState.None"/>.</param>
/// <param name="HiddenSessions">Every open session with no window.</param>
/// <param name="VisibleWindows">Every open session with a window, which waits for the person to close it or for its countdown.</param>
/// <param name="Relays">Every connected relay, holding or not.</param>
internal sealed record UpdateHoldSnapshot(
    DateTimeOffset ReadAt,
    UpdateHoldState State,
    string? Version,
    IReadOnlyList<HoldingSession> HiddenSessions,
    IReadOnlyList<HoldingSession> VisibleWindows,
    IReadOnlyList<HoldingRelay> Relays)
{
    /// <summary>
    /// The version downloaded and waiting, or <see langword="null"/> when nothing is. A held or
    /// installing update always names it, so no reader needs words for one that does not.
    /// </summary>
    public string? Version { get; init; } = State is UpdateHoldState.None || Version is { Length: > 0 }
        ? Version
        : throw new ArgumentException("A held or installing update names its version.", nameof(Version));

    /// <summary>
    /// Every open session with no browser up: one an agent opened and made no browser call in yet, or
    /// whose browser ended. Apart from the other two, because there is no window a person could close.
    /// </summary>
    public IReadOnlyList<HoldingSession> SessionsWithNoBrowser { get; init; } = [];

    /// <summary>
    /// When the update is installed unasked again after a try that installed nothing, or
    /// <see langword="null"/> when no such wait runs. The person's <i>Install now</i> does not wait
    /// for it.
    /// </summary>
    public DateTimeOffset? NotBefore { get; init; }

    /// <summary>
    /// The last try that installed nothing, or <see langword="null"/> when none is known. With no
    /// update waiting it is about the version whose package could not be handed to the installer,
    /// until the next check downloads it again.
    /// </summary>
    public FailedUpdateTry? LastFailure { get; init; }

    /// <summary>
    /// What would keep the update from installing, as the last look found it, and when BrowserAI
    /// looks again; <see langword="null"/> when nothing was found, or that moment has come. The
    /// person's <i>Install now</i> does not wait for it and looks again at once.
    /// </summary>
    public UpdateObstacle? InTheWay { get; init; }

    /// <summary>No update is waiting.</summary>
    public static UpdateHoldSnapshot Nothing(DateTimeOffset readAt) => new(readAt, UpdateHoldState.None, null, [], [], []);

    /// <summary>The relays that hold the update at one moment: their countdown is still running, or a call is.</summary>
    public IEnumerable<HoldingRelay> HoldingRelaysAt(DateTimeOffset now) =>
        Relays.Where(relay => relay.CallInFlight || relay.IdleAt > now);

    /// <summary>
    /// How the wait stands at one moment, and when it ends if nothing uses BrowserAI until then.
    /// </summary>
    /// <remarks>
    /// A session with no countdown decides first, whatever every other countdown says. Otherwise the
    /// wait is the last deadline still ahead. A session whose countdown has run out is closing, and
    /// holds the update while it is listed.
    /// </remarks>
    public UpdateWaitReading WaitAt(DateTimeOffset now)
    {
        if (VisibleWindows.Any(window => window.ClosesAt is null))
        {
            return new UpdateWaitReading(UpdateWait.WindowNeverCloses, null);
        }

        if (HiddenSessions.Any(session => session.ClosesAt is null))
        {
            return new UpdateWaitReading(UpdateWait.SessionNeverCloses, null);
        }

        if (SessionsWithNoBrowser.Any(session => session.ClosesAt is null))
        {
            return new UpdateWaitReading(UpdateWait.SessionWithNoBrowserNeverCloses, null);
        }

        var holding = HoldingRelaysAt(now).ToList();
        var deadlines = HiddenSessions.Concat(VisibleWindows).Concat(SessionsWithNoBrowser)
            .Select(session => session.ClosesAt!.Value)
            .Concat(holding.Select(relay => relay.IdleAt))
            .ToList();

        if (NotBefore is { } notBefore)
        {
            deadlines.Add(notBefore);
        }

        if (InTheWay is { } obstacle)
        {
            deadlines.Add(obstacle.LooksAgainAt);
        }

        if (deadlines.Count > 0 && deadlines.Max() is var last && last > now)
        {
            return new UpdateWaitReading(last == InTheWay?.LooksAgainAt ? UpdateWait.ProgramInTheWay : UpdateWait.Counting, last);
        }

        if (holding.Any(relay => relay.CallInFlight))
        {
            return new UpdateWaitReading(UpdateWait.CallRunning, null);
        }

        return HiddenSessions.Count + VisibleWindows.Count > 0
            ? new UpdateWaitReading(UpdateWait.Closing, null)
            : new UpdateWaitReading(UpdateWait.NothingHolds, null);
    }
}

/// <summary>A try to install an update that installed nothing.</summary>
/// <param name="Version">The version.</param>
/// <param name="At">When its package was handed to the installer, or could not be.</param>
/// <param name="Why">Why the package could not be handed over, or <see langword="null"/>: the installer runs after BrowserAI has ended, and tells the next one nothing.</param>
/// <param name="InstallerLog">Where the installer's own log is, as a person types it.</param>
internal sealed record FailedUpdateTry(string Version, DateTimeOffset At, string? Why, string InstallerLog);

/// <summary>
/// What keeps an update from being installed, and when BrowserAI looks again. With neither a program
/// nor a session the look itself did not get to its end.
/// </summary>
/// <param name="By">The program in the way and what it has open, or <see langword="null"/>.</param>
/// <param name="LooksAgainAt">When.</param>
/// <param name="Session">The folder of a session that an install would delete, or <see langword="null"/>.</param>
internal sealed record UpdateObstacle(ProgramInTheWay? By, DateTimeOffset LooksAgainAt, string? Session = null);

/// <summary>How the wait for a downloaded update stands at one moment.</summary>
internal enum UpdateWait
{
    /// <summary>Every holder has a countdown, and the last of them is still running.</summary>
    Counting,

    /// <summary>A window an agent set never to close holds it, so it waits for the person to close the window.</summary>
    WindowNeverCloses,

    /// <summary>A hidden session an agent set never to close holds it, so it waits for an agent to close the session.</summary>
    SessionNeverCloses,

    /// <summary>A session with no browser up, which an agent set never to close, holds it, so it waits for an agent to close the session.</summary>
    SessionWithNoBrowserNeverCloses,

    /// <summary>Something is in the way in BrowserAI's own folder (<see cref="UpdateObstacle"/>), and every other countdown ends before BrowserAI looks again.</summary>
    ProgramInTheWay,

    /// <summary>Every countdown has run out, and a relay is still answering a call.</summary>
    CallRunning,

    /// <summary>Every countdown has run out, and a session is still closing.</summary>
    Closing,

    /// <summary>Nothing holds it: the background is asking its relays, or the install is starting.</summary>
    NothingHolds,
}

/// <summary>How the wait stands, and when it ends when it counts down.</summary>
/// <param name="Wait">How it stands.</param>
/// <param name="Ends">When the last countdown runs out, for <see cref="UpdateWait.Counting"/>, when BrowserAI looks again, for <see cref="UpdateWait.ProgramInTheWay"/>, and otherwise <see langword="null"/>.</param>
internal readonly record struct UpdateWaitReading(UpdateWait Wait, DateTimeOffset? Ends);

/// <summary>
/// What the update toast reads: what holds the update, and nothing that installs it. A toast's
/// <i>Install now</i> opens the page, and only the page installs.
/// </summary>
internal interface IUpdateHoldsReader
{
    /// <summary>Reads what holds the downloaded update now, with each relay's conversation named from its client's own records.</summary>
    Task<UpdateHoldSnapshot> ReadAsync();

    /// <summary>
    /// The same from memory alone, with no conversation named. The ready toast's countdown reads it
    /// once a second for hours, so it may not read a client's files.
    /// </summary>
    UpdateHoldSnapshot ReadCountdown();
}

/// <summary>What the page's update view reads and acts on: what holds the update, and the person's <i>Install now</i>.</summary>
internal interface IUpdateHolds : IUpdateHoldsReader
{
    /// <summary>
    /// The person's <i>Install now</i>: every session is closed cleanly, every relay ends, and the
    /// update installs at once.
    /// </summary>
    /// <param name="version">The version the page showed, which must still be the one waiting.</param>
    /// <param name="cancellationToken">Ends the wait for the hand-over.</param>
    /// <returns><see langword="null"/> once the install has started, and otherwise why it did not, as one sentence.</returns>
    Task<string?> InstallNowAsync(string version, CancellationToken cancellationToken);

    /// <summary>
    /// Where the updates come from, whether the background asks there, and when it last did, from
    /// memory. <see cref="UpdateWatch.Unreported"/> makes the page say nothing about it.
    /// </summary>
    UpdateWatch Watch() => UpdateWatch.Unreported;
}

/// <summary>
/// The update toasts, as the background and the start after an update raise them. Each replaces
/// whatever update toast is showing, and none goes away until the person acts.
/// </summary>
internal interface IUpdateToasts
{
    /// <summary>
    /// A downloaded update has to wait: raises the ready toast and keeps its countdown going. Not
    /// called for an update that installs at once.
    /// </summary>
    Task HeldAsync(string version);

    /// <summary>The background is about to hand over to the installer an update whose ready toast it raised.</summary>
    Task InstallingAsync(string version);

    /// <summary>
    /// The background is about to end its relays for an update: keeps what each one's client needs, so
    /// that the installed toast can say which apps need a reconnect. An update that installs at once
    /// raises no toast that could say it before.
    /// </summary>
    /// <param name="version">The version being installed.</param>
    /// <param name="needs">What each connected relay's client needs once the update has ended it.</param>
    Task EndingAsync(string version, IReadOnlyList<RelayReconnect> needs);

    /// <summary>The start after an update found the new version running.</summary>
    Task InstalledAsync(string version);

    /// <summary>The start after an update found the old version running: the install failed.</summary>
    Task FailedAsync(string version);
}
