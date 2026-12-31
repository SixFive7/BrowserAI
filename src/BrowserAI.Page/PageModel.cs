// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Immutable;
using BrowserAI.Background;
using BrowserAI.Page.Start;
using BrowserAI.Registration;
using BrowserAI.Updates;

namespace BrowserAI.Page;

/// <summary>What does not change while the background serving the page runs, read once when it starts.</summary>
internal sealed record PageFacts
{
    public required string Version { get; init; }

    /// <summary>Where this install lives, or <see langword="null"/> for a build that is not installed.</summary>
    public required string? InstallRoot { get; init; }

    public required string DataRoot { get; init; }

    public required string LogDirectory { get; init; }

    /// <summary>The command this install would register, or <see langword="null"/> when it could not compose one.</summary>
    public required string? ServerCommand { get; init; }

    /// <summary>The arguments that a client starts <see cref="ServerCommand"/> with, as this install registers them.</summary>
    public IReadOnlyList<string> ServerArguments { get; init; } = [RegistrationTarget.McpArgument];

    public required string? ServerRefusal { get; init; }

    public DateTimeOffset? StartedAt { get; init; }

    public BackgroundStart StartedHow { get; init; } = BackgroundStart.Unknown;

    /// <summary>
    /// How long a conversation holds an update after its app's last message other than a ping. It is the
    /// relay's <c>RelayConstants.IdleCountdown</c>, handed over because this project cannot read it.
    /// </summary>
    public required TimeSpan RelayHold { get; init; }

    /// <summary>
    /// The scheme this install registered for the page's folder links, or <see langword="null"/> for a
    /// build that registered none, which draws buttons instead.
    /// </summary>
    public string? LinkScheme { get; init; }
}

/// <summary>How the background was started, as its task's <c>$(Arg0)</c> said.</summary>
internal enum BackgroundStart
{
    /// <summary>Nothing said how, as for a background that a developer started by hand.</summary>
    Unknown,

    /// <summary>The sign-in trigger of its task.</summary>
    SignIn,

    /// <summary>A person's start: the Start Menu, a notification's button or <c>--sessions</c>.</summary>
    Person,

    /// <summary>The installer, once, after an install.</summary>
    Installer,

    /// <summary>Velopack's restart after an update.</summary>
    AfterUpdate,

    /// <summary>Velopack's restart of the version that an update did not replace.</summary>
    AfterFailedUpdate,
}

/// <summary>
/// One session folder, as the last measurement found it. Its id is the same digest as a held session's
/// <see cref="SessionEntry.Id"/>, and its size is <see langword="null"/> where it could not be read. Whether
/// it is open is read from the sessions when the page is drawn.
/// </summary>
internal sealed record SessionFolder(string Id, string Directory, long? Bytes)
{
    /// <summary>
    /// What of <see cref="Bytes"/> is in the folder of another session, which lies in this one. A sum of folders
    /// leaves it out here, because it is counted with that session.
    /// </summary>
    public long BytesOfOthers { get; init; }

    /// <summary>Whether Windows would not list a folder inside it, so that <see cref="Bytes"/> is what it holds at least.</summary>
    public bool Partly { get; init; }

    public long OutputBytes { get; init; }

    public int OutputFiles { get; init; }
}

/// <summary>Every session folder BrowserAI knows of and its size, largest first, measured at one moment.</summary>
internal sealed record FolderMeasure(DateTimeOffset MeasuredAt, IReadOnlyList<SessionFolder> Folders)
{
    /// <summary>The same moment by the clock's own count, for the age: the time of day can be set.</summary>
    public long Timestamp { get; init; }

    public SessionFolder? ById(string id) =>
        Folders.FirstOrDefault(folder => string.Equals(folder.Id, id, StringComparison.Ordinal));
}

/// <summary>One trace a session holds. The page's link sends back the opaque id, and the page gets the path only as text.</summary>
internal sealed record TraceEntry(string Id, string Name, string Path);

/// <summary>One session the background holds, by the name the page has for it and with its traces.</summary>
/// <param name="Id">An opaque name for it, stable for one directory.</param>
/// <param name="Directory">The session directory.</param>
/// <param name="Purpose">What its record says it is for.</param>
/// <param name="BrowserOpen">Whether a browser is up on it.</param>
/// <param name="Traces">The traces under its output folder.</param>
/// <param name="Headed">Whether its browser has a window.</param>
/// <param name="Kept">Whether its client has gone and the background keeps it.</param>
/// <param name="DrivenBy">What the client that drives it called itself.</param>
/// <param name="DrivenThrough">The pid of the relay that client comes through, which is its connection's <see cref="ConnectionEntry.ProcessId"/>.</param>
/// <param name="IdleCloseAt">When its idle close ends it if no call comes first.</param>
/// <param name="LastUsedAt">When a call last named it, or the person last used its window.</param>
/// <param name="NeverCloses">Whether an agent set its browser never to close for being idle. An empty <paramref name="IdleCloseAt"/> does not say that.</param>
internal sealed record SessionEntry(
    string Id,
    string Directory,
    string? Purpose,
    bool BrowserOpen,
    IReadOnlyList<TraceEntry> Traces,
    bool Headed = false,
    bool Kept = false,
    string? DrivenBy = null,
    int? DrivenThrough = null,
    DateTimeOffset? IdleCloseAt = null,
    DateTimeOffset? LastUsedAt = null,
    bool NeverCloses = false)
{
    /// <summary>A held session as the page shows it.</summary>
    /// <param name="session">The session.</param>
    /// <param name="traces">The traces last listed, by the session's folder.</param>
    public static SessionEntry Of(HeldSession session, IReadOnlyDictionary<string, IReadOnlyList<TraceEntry>> traces)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(traces);

        return new SessionEntry(
            OpaqueId.Of(session.Directory),
            session.Directory,
            session.Purpose,
            session.BrowserOpen,
            traces.TryGetValue(session.Directory, out var listed) ? listed : [],
            session.Headed,
            session.Kept,
            session.DrivenBy,
            session.DrivenThrough,
            session.IdleCloseAt,
            session.LastUsedAt,
            session.NeverCloses);
    }
}

/// <summary>One app's connection to BrowserAI, from what its relay said and what the background sees of it. The page shows it as a conversation.</summary>
/// <param name="Id">The background's name for it, which stays the same when its relay connects again. So the page keeps the choice of its card, and finds its conversation's name in an earlier read.</param>
/// <param name="ProcessId">The pid of its relay.</param>
/// <param name="ClientName">What the app called itself, or <see langword="null"/>.</param>
/// <param name="ClientVersion">The version the app gave, or <see langword="null"/>.</param>
/// <param name="Folder">The folder the app runs in, or an empty text where the relay named none.</param>
/// <param name="CallRuns">Whether a call of the app runs now.</param>
internal sealed record ConnectionEntry(
    string Id,
    int ProcessId,
    string? ClientName,
    string? ClientVersion,
    string Folder,
    bool CallRuns)
{
    /// <summary>What the person sees this conversation called, read from the client's own records, or <see langword="null"/>.</summary>
    public ConversationName? Conversation { get; init; }

    /// <summary>The VS Code window that the client is a tab of, or <see langword="null"/>.</summary>
    public ClientWindow? Window { get; init; }

    /// <summary>What the client needs once an update has ended its relay. It also tells a terminal from VS Code.</summary>
    public RelayReconnect Reconnect { get; init; } = RelayReconnect.Unknown;
}

/// <summary>Everything the page knows of the sessions and the conversations, read at one moment.</summary>
/// <param name="ReadAt">That moment.</param>
/// <param name="BackgroundProcessId">The pid of the background that holds the sessions, or <see langword="null"/> before the first read.</param>
/// <param name="Sessions">Every session it holds.</param>
/// <param name="Connections">Every app's connection to it.</param>
internal sealed record SessionsSnapshot(DateTimeOffset ReadAt, int? BackgroundProcessId, IReadOnlyList<SessionEntry> Sessions, IReadOnlyList<ConnectionEntry> Connections)
{
    public static SessionsSnapshot Empty { get; } = new(DateTimeOffset.MinValue, null, [], []);

    public SessionEntry? SessionById(string id) =>
        Sessions.FirstOrDefault(session => string.Equals(session.Id, id, StringComparison.Ordinal));

    public TraceEntry? TraceById(string id) =>
        Sessions.SelectMany(session => session.Traces).FirstOrDefault(trace => string.Equals(trace.Id, id, StringComparison.Ordinal));
}

/// <summary>A sentence to show above a section, with the raw text behind it for <i>Show details</i>.</summary>
internal sealed record PageNote(string Sentence, string? Details = null);

/// <summary>How the AI apps are set up, as the page last read it, or the raw text of why that failed.</summary>
internal sealed record RegistrationSnapshot(DateTimeOffset ReadAt, AppState? State, string? Failure = null, RegistrationSettingsReading? Settings = null);

/// <summary>What a pass concluded for one app, and when, for that app's card.</summary>
internal sealed record AppSaid(DateTimeOffset At, RegistrationIntent Intent, RegistrationReport Report);

/// <summary>Why the background's first tab was opened, which changes what that tab says first.</summary>
internal enum Occasion
{
    /// <summary>Somebody opened it.</summary>
    Ordinary,

    /// <summary>The installer started it, once, right after installing.</summary>
    FirstRun,

    /// <summary>It came back after an update.</summary>
    AfterUpdate,
}

/// <summary>
/// Everything the page shows at one moment, which is what one render reads. What was not read yet is
/// <see langword="null"/>, and so is <see cref="Holds"/> where its read failed or the page does not show it.
/// </summary>
internal sealed record PageView(
    PageFacts Facts,
    SessionsSnapshot Sessions,
    PageNote? Note,
    RegistrationSnapshot? Registration = null,
    string? Registering = null,
    UpdateHoldSnapshot? Holds = null,
    ChangelogSection? Changelog = null,
    string? InstallBroken = null)
{
    /// <summary>The tab number that every link on the page keeps.</summary>
    public int Tab { get; init; }

    /// <summary>What the address names: a session's opaque name or a release, or <see langword="null"/>.</summary>
    public string? Subject { get; init; }

    public UpdateWatch Updates { get; init; } = UpdateWatch.Unreported;

    public FolderMeasure? Folders { get; init; }

    /// <summary>How long ago <see cref="Folders"/> was measured, by the time that passed: the time of day can be set.</summary>
    public TimeSpan FoldersAge { get; init; }

    /// <summary>Whether the last measurement of the folders failed. <see cref="Folders"/> is then the one before it.</summary>
    public bool FoldersUnmeasured { get; init; }

    public bool Measuring { get; init; }

    public PageUsage? Usage { get; init; }

    /// <summary>The version whose after-update notice the home shows, or <see langword="null"/> once it was read or dismissed.</summary>
    public string? UpdatedTo { get; init; }

    public DateTimeOffset Now { get; init; }

    /// <summary>The scheme and the token of the page's folder links, or <see langword="null"/> where the page draws buttons.</summary>
    public PageLinkContext? Links { get; init; }

    public IReadOnlyList<ChangelogSection> Releases { get; init; } = [];

    /// <summary>What the last pass that made the apps' entries follow the settings concluded, or <see langword="null"/> before the first.</summary>
    public FollowOutcome? Followed { get; init; }

    /// <summary>The person's switch for code of an agent's own, or <see langword="null"/> before it was read.</summary>
    public Sessions.OwnCodeReading? OwnCode { get; init; }

    /// <summary>What a set-up on an app's own card concluded last, by the app's id.</summary>
    public ImmutableDictionary<string, AppSaid> SetUps { get; init; } = [];

    /// <summary>What was concluded last for one app, by a pass over all apps or on its own card, or <see langword="null"/>.</summary>
    public AppSaid? SaidOf(string key)
    {
        var followed = Followed is { } pass && pass.For(key) is { } client ? new AppSaid(pass.At, pass.Intent, client.Report) : null;

        return SetUps.GetValueOrDefault(key) is { } setUp && (followed is null || setUp.At > followed.At) ? setUp : followed;
    }

    /// <summary>Whether a trace is a link that opens it in Playwright's trace viewer.</summary>
    public bool OpensTraces { get; init; }
}
