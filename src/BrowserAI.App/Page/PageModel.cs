// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Immutable;
using BrowserAI.Coordination;
using BrowserAI.Registration;
using BrowserAI.Updates;

namespace BrowserAI.App.Page;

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
}

/// <summary>
/// One session folder, as the last measurement found it. Its id is the same digest as a held session's
/// <see cref="SessionEntry.Id"/>, and its size is <see langword="null"/> where it could not be read. Whether
/// it is open is read from the sessions when the page is drawn.
/// </summary>
internal sealed record SessionFolder(string Id, string Directory, long? Bytes)
{
    public long OutputBytes { get; init; }

    public int OutputFiles { get; init; }
}

/// <summary>Every session folder BrowserAI knows of and its size, largest first, measured at one moment.</summary>
internal sealed record FolderMeasure(DateTimeOffset MeasuredAt, IReadOnlyList<SessionFolder> Folders)
{
    public SessionFolder? ById(string id) =>
        Folders.FirstOrDefault(folder => string.Equals(folder.Id, id, StringComparison.Ordinal));
}

/// <summary>One trace a session holds. The page's link sends back the opaque id, and the page gets the path only as text.</summary>
internal sealed record TraceEntry(string Id, string Name, string Path);

/// <summary>One session that one server holds.</summary>
/// <param name="Id">An opaque name for it, stable for one directory.</param>
/// <param name="Directory">The session directory.</param>
/// <param name="Purpose">What its record says it is for.</param>
/// <param name="BrowserOpen">Whether a browser is up on it.</param>
/// <param name="Traces">The traces under its output folder.</param>
/// <param name="Headed">Whether its browser has a window.</param>
/// <param name="Kept">Whether its client has gone and the session host keeps it.</param>
/// <param name="DrivenBy">What the client that drives it called itself.</param>
/// <param name="DrivenThrough">The process id of the server that client relays through.</param>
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
    bool NeverCloses = false);

/// <summary>Which client a server serves, as far as the page cares.</summary>
internal enum ClientKind
{
    /// <summary>Claude Code, which starts a server again on its next call.</summary>
    ClaudeCode,

    /// <summary>Codex, which does not start a closed server again in the same thread.</summary>
    Codex,

    /// <summary>Anything else, or a client that has not said yet.</summary>
    Other,
}

/// <summary>One server running from this install, as it described itself.</summary>
/// <param name="Id">An opaque name for it: its process id and its creation time.</param>
/// <param name="Marker">Its live marker, which names its pipe.</param>
/// <param name="Description">What it said about itself.</param>
/// <param name="Kind">Which client it serves.</param>
/// <param name="RecentlyActive">Whether it answered a call within the browser-idle period, or is answering one now.</param>
/// <param name="Sessions">The sessions it holds, or, for a relay, the session host's sessions that its client drives.</param>
/// <param name="KnownAs">What its client called itself, as the session host saw it, for a relay, which does not read its client's handshake.</param>
internal sealed record ServerEntry(
    string Id,
    string Marker,
    ServerDescription Description,
    ClientKind Kind,
    bool RecentlyActive,
    IReadOnlyList<SessionEntry> Sessions,
    string? KnownAs = null)
{
    public bool IsHost => string.Equals(Description.Role, ServerDescription.Roles.Host, StringComparison.Ordinal);

    public bool IsRelay => string.Equals(Description.Role, ServerDescription.Roles.Relay, StringComparison.Ordinal);

    /// <summary>What the person sees this relay's conversation called, read from the client's own records, or <see langword="null"/>.</summary>
    public ConversationName? Conversation { get; init; }

    /// <summary>The VS Code window that this relay's client is a tab of, or <see langword="null"/>.</summary>
    public ClientWindow? Window { get; init; }

    /// <summary>What this relay's client needs once an update has ended it. It also tells a terminal from VS Code.</summary>
    public RelayReconnect Reconnect { get; init; } = RelayReconnect.Unknown;
}

/// <summary>Everything the sessions page shows, read at one moment: every server that answered, and a sentence for each live marker whose server did not.</summary>
internal sealed record SessionsSnapshot(DateTimeOffset ReadAt, IReadOnlyList<ServerEntry> Servers, IReadOnlyList<string> Unanswered)
{
    public static SessionsSnapshot Empty { get; } = new(DateTimeOffset.MinValue, [], []);

    public SessionEntry? SessionById(string id) =>
        Servers.SelectMany(server => server.Sessions).FirstOrDefault(session => string.Equals(session.Id, id, StringComparison.Ordinal));

    public TraceEntry? TraceById(string id) =>
        Servers.SelectMany(server => server.Sessions).SelectMany(session => session.Traces).FirstOrDefault(trace => string.Equals(trace.Id, id, StringComparison.Ordinal));

    public ServerEntry? ServerById(string id) =>
        Servers.FirstOrDefault(server => string.Equals(server.Id, id, StringComparison.Ordinal));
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
