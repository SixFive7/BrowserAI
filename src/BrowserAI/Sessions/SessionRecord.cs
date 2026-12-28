// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using BrowserAI.Storage;

namespace BrowserAI.Sessions;

/// <summary>
/// Which field one row of <c>statements</c> is a statement about.
/// </summary>
/// <remarks>
/// <b>The set is closed and it is spelled once.</b> A reader groups by these
/// strings and a writer emits them, so a spelling that existed in one place and
/// not the other would produce a history that silently stopped growing and
/// not a failure anybody could see.
/// </remarks>
internal static class RecordFields
{
    /// <summary>Every absolute path this session has been written at.</summary>
    public const string Directory = "directory";

    /// <summary>Every browser family this profile has belonged to. In practice: one.</summary>
    public const string Browser = "browser";

    /// <summary>Everything the session has been for, oldest first.</summary>
    public const string Purpose = "purpose";

    /// <summary>Every BrowserAI build that has written this record.</summary>
    public const string BrowserAiVersion = "browserAiVersion";

    /// <summary>Who has held the directory, one row per acquisition.</summary>
    public const string Holder = "holder";

    /// <summary>
    /// Every time a BrowserAI opened the session and started its browser server:
    /// the tool that opened it.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-04 with <see cref="Closed"/></b>, so a reader can tell an
    /// opening no close followed, which is what a killed or crashed BrowserAI
    /// leaves. A record with none was written by a build that recorded neither, and
    /// nothing is inferred from it.
    /// </remarks>
    public const string Opened = "opened";

    /// <summary>
    /// Every time the session's browser was closed, and why: one row per close.
    /// </summary>
    /// <remarks>
    /// <b>8 b, decided 2026-10-04 by the maintainer</b>: the reason of every close
    /// is recorded, and every answer that sends an agent to
    /// <c>browserai_resume</c> says it. The value is the JSON of
    /// <see cref="RecordedClose"/>.
    /// </remarks>
    public const string Closed = "closed";

    /// <summary>
    /// Every time a <c>browserai_destroy</c> began to delete the session: the reason it gave.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> A destroy that finishes takes the record with it, so a record
    /// that carries one belongs to a destroy that has not finished: it is still running, or it
    /// was cut off, and what it had deleted by then is gone. It is written before the first
    /// file is deleted. A record on a volume with no room for it carries none, and an earlier
    /// build passes it over, as it does every field it does not know.
    /// </remarks>
    public const string DestroyBegun = "destroyBegun";

    /// <summary>
    /// The settings a run of the session used, one row each time they change: what a
    /// resume compares its own with.
    /// </summary>
    /// <remarks>
    /// <b>F2 d, decided 2026-10-08 by the maintainer, in his words verbatim:</b> <i>"f2 d
    /// - so we need to store this in the session."</i> The value is the JSON of
    /// <see cref="SessionRunSettings"/>, every per-run setting at the value the run used,
    /// a default included. ⚠️ <b>Until that day nothing a run was asked for was recorded
    /// at all</b>, by design: every run said what it wanted, and a session created at
    /// one viewport was resumed at another with nothing on disk to contradict. A record
    /// with no row was written before it, and a resume of it compares with nothing.
    /// </remarks>
    public const string Settings = "settings";
}

/// <summary>One timestamped thing a session said about itself.</summary>
/// <typeparam name="T">What the statement carries.</typeparam>
/// <param name="At">When it was made.</param>
/// <param name="Value">What it says.</param>
internal sealed record Statement<T>(DateTimeOffset At, T Value);

/// <summary>
/// A session's record cannot be acted on: the store, the guard, or the format.
/// </summary>
/// <remarks>
/// <b>One exception for three sources, deliberately.</b> A caller asking *what
/// is this directory* meets a SQLite refusal, an unparseable <c>browserai.lock</c>
/// and a directory carrying the old <c>browserai.json</c> as the same kind of
/// event -- the record could not be read and nothing was changed -- and every one
/// of them arrives with a sentence that names the recovery. Three exception
/// types would put three catch arms at every reader, and the reader that
/// forgets one is the one that turns a readable failure into a stack trace.
/// </remarks>
internal sealed class SessionRecordException : Exception
{
    /// <inheritdoc />
    public SessionRecordException()
    {
    }

    /// <inheritdoc />
    /// <param name="message">What is wrong, and what to do about it.</param>
    public SessionRecordException(string message)
        : base(message)
    {
    }

    /// <inheritdoc />
    /// <param name="message">What is wrong, and what to do about it.</param>
    /// <param name="innerException">What produced it.</param>
    public SessionRecordException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// One session as a reader sees it: every statement it has made about itself,
/// and how much of a log there is behind them.
/// </summary>
/// <remarks>
/// <para>
/// <b>Assembled from two files, and it says which is which.</b> The statements
/// come from <c>browserai.data</c>; whether anybody is <i>holding</i> the
/// directory does not come from here at all -- that is
/// <see cref="SessionLock.ProbeLiveness"/>, one <c>CreateFile</c> on
/// <c>browserai.lock</c>, and no reader of this type may substitute the newest
/// <see cref="HolderHistory"/> row for it. A holder row says who took the
/// directory; it cannot say whether they still have it.
/// </para>
/// <para>
/// <b>Newest statement wins, and nothing is ever overwritten.</b> A session
/// that moves gains a <c>directory</c> row; a session that is re-purposed gains
/// a <c>purpose</c> row. ⚠️ <b>That is what killed the concatenation</b> --
/// <c>resume</c> used to build the next purpose out of the whole of the
/// previous one, which grew quadratically and lost the tail of it silently at
/// the 2,000-character cap. A row is a row.
/// </para>
/// <para>
/// <b>The log is not in here.</b> It is read a page at a time, because a
/// session with ten thousand calls in it has a record this type would otherwise
/// have to hold in memory to answer *what browser is this*.
/// <see cref="LogLength"/> is the count and nothing else.
/// </para>
/// </remarks>
internal sealed class SessionRecord
{
    /// <summary>Every path this record has been written at, oldest first.</summary>
    public required IReadOnlyList<Statement<string>> DirectoryHistory { get; init; }

    /// <summary>Every browser family this profile has belonged to, oldest first.</summary>
    public required IReadOnlyList<Statement<string>> BrowserHistory { get; init; }

    /// <summary>Everything this session has been for, oldest first.</summary>
    public required IReadOnlyList<Statement<string>> PurposeHistory { get; init; }

    /// <summary>Every build that has written this record, oldest first.</summary>
    public required IReadOnlyList<Statement<string>> BrowserAiVersionHistory { get; init; }

    /// <summary>Everyone who has taken this directory, oldest first.</summary>
    public required IReadOnlyList<Statement<LockFileHolder>> HolderHistory { get; init; }

    /// <summary>Every opening that started a browser server, oldest first: the tool that opened it.</summary>
    public IReadOnlyList<Statement<string>> OpenedHistory { get; init; } = [];

    /// <summary>Every close of the session's browser, oldest first.</summary>
    public IReadOnlyList<Statement<RecordedClose>> ClosedHistory { get; init; } = [];

    /// <summary>Every <c>browserai_destroy</c> that began and did not finish, oldest first, each with its reason.</summary>
    public IReadOnlyList<Statement<string>> DestroyHistory { get; init; } = [];

    /// <summary>The newest destroy that began and has not finished, or <see langword="null"/>.</summary>
    public Statement<string>? DestroyBegun => DestroyHistory.Count is 0 ? null : DestroyHistory[^1];

    /// <summary>The same, unless the session was opened since: whoever opened it has been told.</summary>
    public Statement<string>? DestroyLeftUnfinished =>
        DestroyBegun is { } begun && (OpenedHistory.Count is 0 || OpenedHistory[^1].At < begun.At) ? begun : null;

    /// <summary>Every change of the settings a run used, oldest first, as stored.</summary>
    public IReadOnlyList<Statement<string>> SettingsHistory { get; init; } = [];

    /// <summary>
    /// The settings the session's last run used, or <see langword="null"/> when the
    /// record says nothing a resume can compare with.
    /// </summary>
    /// <remarks>
    /// <b>Unreadable is nothing to compare with, never a refusal</b>, the rule
    /// <see cref="RecordedClose.Read"/> keeps: a row a later build wrote in a shape this
    /// one cannot read costs a resume its comparison, and refusing over it would cost
    /// the session.
    /// </remarks>
    public SessionRunSettings? LastRunSettings => SettingsHistory.Count is 0 ? null : SessionRunSettings.Read(SettingsHistory[^1].Value);

    /// <summary>How many rows the log holds.</summary>
    public required long LogLength { get; init; }

    /// <summary>
    /// When this session was created: the oldest statement in the record.
    /// </summary>
    public required DateTimeOffset Created { get; init; }

    /// <summary>
    /// When the session was last used: the newest of every statement and the
    /// newest log row that is no look.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The log half is what makes this move during a session.</b> Before the
    /// log existed, an hour of driving a browser moved no timestamp at all,
    /// because nothing but an acquisition wrote a statement.
    /// </para>
    /// <para>
    /// ⚠️ <b>Reading a session back is no use of it</b>, since 2026-12-28, the maintainer's
    /// 239.2: every call of <c>browserai_catch_up</c> leaves a row since that day, and none of
    /// them moves this. <i>Corrected that day (previously "When anything last happened here:
    /// the newest of every statement and the newest log row", which a look at a session this
    /// BrowserAI holds moved).</i>
    /// </para>
    /// </remarks>
    public required DateTimeOffset LastUsed { get; init; }

    /// <summary>The path the newest <c>directory</c> statement names.</summary>
    public string Directory => Newest(DirectoryHistory) ?? string.Empty;

    /// <summary>The family the newest <c>browser</c> statement names.</summary>
    public string Browser => Newest(BrowserHistory) ?? string.Empty;

    /// <summary>What the newest <c>purpose</c> statement says.</summary>
    public string Purpose => Newest(PurposeHistory) ?? string.Empty;

    /// <summary>The build the newest <c>browserAiVersion</c> statement names.</summary>
    public string BrowserAiVersion => Newest(BrowserAiVersionHistory) ?? string.Empty;

    /// <summary>Who took the directory most recently, whether or not they still have it.</summary>
    public LockFileHolder? Holder => HolderHistory.Count is 0 ? null : HolderHistory[^1].Value;

    /// <summary>When the newest holder took it.</summary>
    public DateTimeOffset TakenAt => HolderHistory.Count is 0 ? Created : HolderHistory[^1].At;

    /// <summary>
    /// The last close this record knows of, or <see langword="null"/> when it knows
    /// of none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>An opening newer than every close is a close nobody recorded</b>: the
    /// BrowserAI that opened the session ended without closing it, which a kill, a
    /// crash, a sign-out or the machine stopping does. That is answered as a close
    /// of its own, <see cref="SessionCloseCause.Unrecorded"/>, dated when the record
    /// last moved, because nothing wrote down when it ended.
    /// </para>
    /// <para>
    /// ⚠️ <b>Only a reader that knows nobody holds the session may ask this</b>: a
    /// session held right now has an opening newer than its last close because it
    /// is open. The callers probe the guard first.
    /// </para>
    /// </remarks>
    public Statement<RecordedClose>? LastClose
    {
        get
        {
            var closed = ClosedHistory.Count is 0 ? null : ClosedHistory[^1];
            var opened = OpenedHistory.Count is 0 ? null : OpenedHistory[^1];

            return opened is not null && (closed is null || opened.At > closed.At)
                ? new Statement<RecordedClose>(LastUsed, RecordedClose.Unrecorded(opened.At))
                : closed;
        }
    }

    /// <summary>The newest value of a field, or <see langword="null"/> when it has none.</summary>
    /// <param name="statements">The field's history.</param>
    /// <returns>The value.</returns>
    private static string? Newest(IReadOnlyList<Statement<string>> statements) =>
        statements.Count is 0 ? null : statements[^1].Value;
}

/// <summary>
/// One row of the log, rendered and not stored: the store's own shape with
/// its timestamps parsed and its failure payload turned back into text.
/// </summary>
/// <param name="Id">The row's id, which is also its order and its page number's basis.</param>
/// <param name="At">When the call was made, <b>before</b> it was forwarded.</param>
/// <param name="Tool">The tool name, verbatim, whatever the caller said.</param>
/// <param name="Why">What the caller said it was for.</param>
/// <param name="Outcome">One of the three <see cref="SessionStore"/> spells.</param>
/// <param name="SettledAt">When the answer arrived, or <see langword="null"/> while it has not.</param>
/// <param name="Failure">Why it failed, or <see langword="null"/>.</param>
/// <param name="Look">For a look into the session, who looked and what they read; <see langword="null"/> for every other call, and for a look BrowserAI 2.0.0 recorded.</param>
internal sealed record SessionLogRow(
    long Id,
    DateTimeOffset At,
    string Tool,
    string Why,
    string Outcome,
    DateTimeOffset? SettledAt,
    string? Failure,
    SessionLook? Look = null);

/// <summary>Who had a session open at the moment somebody looked into it.</summary>
/// <remarks><b>The names are stored</b>, in the JSON of <see cref="SessionLook"/>, so renaming one turns every row that carries it into <see cref="Unknown"/>.</remarks>
internal enum SessionLookState
{
    /// <summary>BrowserAI could not tell.</summary>
    Unknown,

    /// <summary>Nobody: the session was closed.</summary>
    Closed,

    /// <summary>The chat that looked.</summary>
    SameChat,

    /// <summary>Another chat of the same BrowserAI.</summary>
    AnotherChat,

    /// <summary>No chat: the session was open and the chat that opened it had gone.</summary>
    NoChat,

    /// <summary>Another BrowserAI process.</summary>
    AnotherBrowserAi,

    /// <summary>This BrowserAI, which was opening or closing it.</summary>
    OpeningOrClosing,
}

/// <summary>
/// One look into a session, as its record keeps it: who called
/// <c>browserai_catch_up</c>, who had the session open, and what the call read.
/// </summary>
/// <remarks>
/// <b>239.2 a, decided 2026-12-28 by the maintainer, in his words verbatim:</b> <i>"should
/// the running session not also know. Maybe enter it in the record as another session whilst
/// it was running to make clear it was not the main session running changing its
/// purpose?"</i>, <i>"239 I would like to retain the reason so we have a full record of what
/// agent tried to read what when why. But how do we do this if the session is open by another
/// agent and we cannot write from 2 writers at the same time?"</i> and <i>"239.2*"</i>. When
/// it was and why it was made are the log row's own columns; the rest is the JSON
/// <see cref="Write"/> makes, in the row's <c>look</c> column.
/// </remarks>
/// <param name="By">Who looked, as BrowserAI names a chat.</param>
/// <param name="State">Who had the session open.</param>
/// <param name="HeldBy">For <see cref="SessionLookState.AnotherChat"/>, that chat; <see langword="null"/> when its app gave no name.</param>
/// <param name="Page">The page that was asked for, or <see langword="null"/> when what was asked for was no page number.</param>
/// <param name="From">The first entry the answer held, or <see langword="null"/> for a refused call.</param>
/// <param name="To">The last entry the answer held, which is below <paramref name="From"/> when it held none.</param>
internal sealed record SessionLook(string By, SessionLookState State, string? HeldBy = null, long? Page = null, long? From = null, long? To = null)
{
    /// <summary>What a chat whose app gave no name is called.</summary>
    private const string Nameless = "whose app gave no name";

    /// <summary>A chat, as a look names it: its app and its folder, and plainly when its app gave no name.</summary>
    /// <remarks>
    /// <b>On one line, whatever it calls itself.</b> The name comes from the client, and a
    /// line break in it would put a line of its own into a log another model reads.
    /// </remarks>
    /// <param name="chat">The connection.</param>
    /// <returns>For example <c>Codex in OutlookAI</c>, or <c>a chat in OutlookAI whose app gave no name</c>.</returns>
    public static string Naming(Proxy.CallerConnection chat)
    {
        ArgumentNullException.ThrowIfNull(chat);

        return NameOf(chat)
            ?? (Updates.ClientFolder.NameOf(chat.Folder) is { } folder ? OneLine($"a chat in {folder} {Nameless}") : $"a chat {Nameless}");
    }

    /// <summary>A chat's app and folder, or <see langword="null"/> when its app gave no name.</summary>
    /// <param name="chat">The connection.</param>
    /// <returns>The words.</returns>
    public static string? NameOf(Proxy.CallerConnection chat)
    {
        ArgumentNullException.ThrowIfNull(chat);

        return chat.ClientName is { Length: > 0 } ? OneLine(chat.Conversation()) : null;
    }

    /// <summary>The JSON one row's <c>look</c> column carries.</summary>
    /// <returns>The value.</returns>
    public string Write()
    {
        var value = new System.Text.Json.Nodes.JsonObject { ["by"] = By, ["state"] = State.ToString() };

        if (HeldBy is not null)
        {
            value["heldBy"] = HeldBy;
        }

        if (Page is { } page)
        {
            value["page"] = page;
        }

        if ((From, To) is ({ } from, { } to))
        {
            value["from"] = from;
            value["to"] = to;
        }

        return value.ToJsonString();
    }

    /// <summary>A look back out of its row.</summary>
    /// <remarks>
    /// <b>Unreadable is a look by nobody this build can name and never a refusal</b>, the
    /// rule <see cref="RecordedClose.Read"/> keeps.
    /// </remarks>
    /// <param name="value">The stored text.</param>
    /// <returns>The look, or <see langword="null"/> when the text names nobody.</returns>
    public static SessionLook? Read(string value)
    {
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(value) is not System.Text.Json.Nodes.JsonObject read || textOf(read, "by") is not { } by)
            {
                return null;
            }

            var state = Enum.TryParse<SessionLookState>(textOf(read, "state"), ignoreCase: false, out var parsed) && Enum.IsDefined(parsed)
                ? parsed
                : SessionLookState.Unknown;

            return new SessionLook(by, state, textOf(read, "heldBy"), numberOf(read, "page"), numberOf(read, "from"), numberOf(read, "to"));
        }
        catch (JsonException)
        {
            return null;
        }

        static string? textOf(System.Text.Json.Nodes.JsonObject node, string name) =>
            node[name] is System.Text.Json.Nodes.JsonValue text && text.TryGetValue<string>(out var said) ? said : null;

        static long? numberOf(System.Text.Json.Nodes.JsonObject node, string name) =>
            node[name] is System.Text.Json.Nodes.JsonValue number && number.TryGetValue<long>(out var said) ? said : null;
    }

    /// <summary>The look as a reader of the log meets it, after <i>LOOKED AT</i>.</summary>
    /// <returns>For example <c>by Codex in OutlookAI while it was closed (page 1, entries 1 to 40)</c>.</returns>
    public string Describe()
    {
        var state = State switch
        {
            SessionLookState.Closed => " while it was closed",
            SessionLookState.SameChat => ", the chat that had it open",
            SessionLookState.AnotherChat => $" while another chat, {HeldBy ?? Nameless}, had it open",
            SessionLookState.NoChat => " while it was open with no chat using it",
            SessionLookState.AnotherBrowserAi => " while another copy of BrowserAI had it open",
            SessionLookState.OpeningOrClosing => " while BrowserAI was opening or closing it",
            _ => "; BrowserAI could not tell whether anybody had it open",
        };

        var page = Page?.ToString(CultureInfo.InvariantCulture);

        var read = (page, From, To) switch
        {
            (null, _, _) => "refused",
            (_, null, _) or (_, _, null) => $"asked for page {page} and was refused",
            (_, { } from, { } to) when from > to => $"page {page}, no entries",
            (_, { } from, { } to) when from == to => string.Create(CultureInfo.InvariantCulture, $"page {page}, entry {from}"),
            (_, { } from, { } to) => string.Create(CultureInfo.InvariantCulture, $"page {page}, entries {from} to {to}"),
        };

        return $"by {By}{state} ({read})";
    }

    private static string OneLine(string text) => RecordText.Sanitise(text).Replace('\n', ' ');
}

/// <summary>
/// One close of a session's browser, as the record keeps it: why it was closed,
/// and what is known about who or what closed it.
/// </summary>
/// <remarks>
/// <b>8 b, decided 2026-10-04 by the maintainer, in his words verbatim:</b> <i>"8 b
/// - log in our catchup resume that it was the user who closed it. Also whe
/// ntelling the agent it needs to resume first give it the reason for the last
/// close. Was it a user? Was it a timeout? Was it a close call from the agent or
/// another agent?"</i> The value is a JSON object written by
/// <see cref="Write"/>; a cause this build does not know reads as
/// <see cref="SessionCloseCause.Unknown"/> and keeps its words, because a later
/// build may record a cause this one has never heard of.
/// </remarks>
/// <param name="Cause">Why it was closed.</param>
/// <param name="By">The client whose call closed it, as BrowserAI describes a client, when a call did.</param>
/// <param name="Why">What that call gave as its reason, when a call did.</param>
/// <param name="ExitCode">The browser's exit code, when the browser ended without BrowserAI closing it.</param>
/// <param name="OpenedAt">For <see cref="SessionCloseCause.Unrecorded"/>: when the opening no close followed was made.</param>
/// <param name="Detail">A clause of BrowserAI's own about this close, for a cause that has one.</param>
internal sealed record RecordedClose(
    SessionCloseCause Cause,
    string? By = null,
    string? Why = null,
    int? ExitCode = null,
    DateTimeOffset? OpenedAt = null,
    string? Detail = null)
{
    /// <summary>A close nobody recorded, after the opening at <paramref name="openedAt"/>.</summary>
    /// <param name="openedAt">When the session was last opened.</param>
    /// <returns>The close.</returns>
    public static RecordedClose Unrecorded(DateTimeOffset openedAt) => new(SessionCloseCause.Unrecorded, OpenedAt: openedAt);

    /// <summary>The JSON one <c>closed</c> statement carries.</summary>
    /// <returns>The value.</returns>
    public string Write()
    {
        var value = new System.Text.Json.Nodes.JsonObject { ["cause"] = Cause.ToString() };

        if (By is not null)
        {
            value["by"] = By;
        }

        if (Why is not null)
        {
            value["why"] = Why;
        }

        if (ExitCode is { } code)
        {
            value["exitCode"] = code;
        }

        if (OpenedAt is { } opened)
        {
            value["openedAt"] = SessionRecordReader.Stamp(opened);
        }

        if (Detail is not null)
        {
            value["detail"] = Detail;
        }

        return value.ToJsonString();
    }

    /// <summary>A <c>closed</c> statement back out of its value.</summary>
    /// <remarks>
    /// <b>Unreadable is a close of unknown cause and never a refusal</b>, the rule
    /// <c>ReadHolder</c> keeps: losing the reason costs a sentence, and refusing the
    /// record over it would cost the session.
    /// </remarks>
    /// <param name="value">The stored text.</param>
    /// <returns>The close.</returns>
    public static RecordedClose Read(string value)
    {
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(value) is not System.Text.Json.Nodes.JsonObject read)
            {
                return new RecordedClose(SessionCloseCause.Unknown, Detail: value);
            }

            var cause = Enum.TryParse<SessionCloseCause>(textOf(read, "cause"), ignoreCase: false, out var parsed) && Enum.IsDefined(parsed)
                ? parsed
                : SessionCloseCause.Unknown;

            return new RecordedClose(
                cause,
                textOf(read, "by"),
                textOf(read, "why"),
                read["exitCode"] is System.Text.Json.Nodes.JsonValue exit && exit.TryGetValue<int>(out var code) ? code : null,
                textOf(read, "openedAt") is { } stamp ? SessionRecordReader.Moment(stamp) : null,
                textOf(read, "detail") ?? (cause is SessionCloseCause.Unknown ? textOf(read, "cause") : null));
        }
        catch (JsonException)
        {
            return new RecordedClose(SessionCloseCause.Unknown, Detail: value);
        }

        static string? textOf(System.Text.Json.Nodes.JsonObject node, string name) =>
            node[name] is System.Text.Json.Nodes.JsonValue text && text.TryGetValue<string>(out var read) ? read : null;
    }
}

/// <summary>
/// Reads and writes the shapes above against a <see cref="SessionStore"/>.
/// </summary>
/// <remarks>
/// <b>Every timestamp in the store is round-trippable ISO 8601 and this is the
/// only place that is true by construction.</b> The store's columns are text,
/// so a stamp written one way and parsed another would produce a record that
/// reads as valid and sorts wrongly.
/// </remarks>
internal static class SessionRecordReader
{
    /// <summary>How the store spells an instant.</summary>
    private const string StampFormat = "O";

    /// <summary>An instant as the store holds it.</summary>
    /// <param name="moment">The instant.</param>
    /// <returns>The text.</returns>
    public static string Stamp(DateTimeOffset moment) => moment.ToString(StampFormat, CultureInfo.InvariantCulture);

    /// <summary>An instant as the store holds it, back again.</summary>
    /// <remarks>
    /// <b>A stamp this build cannot parse is the epoch and not a
    /// refusal.</b> The record's job is to say what happened; a timestamp that
    /// somebody hand-edited into nonsense costs an ordering, not the whole
    /// history behind it.
    /// </remarks>
    /// <param name="text">The stored text.</param>
    /// <returns>The instant.</returns>
    public static DateTimeOffset Moment(string? text) =>
        DateTimeOffset.TryParse(
            text,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var moment)
            ? moment
            : DateTimeOffset.MinValue;

    /// <summary>Assembles the record from everything the store holds.</summary>
    /// <remarks>
    /// <b>On the store's own thread</b>, since the maintainer's 82 b of 2026-10-12: it is
    /// handed the connection by <see cref="SessionStore.RunAsync{T}(Func{SessionStoreConnection, T})"/>.
    /// </remarks>
    /// <param name="store">The store's connection.</param>
    /// <returns>The record.</returns>
    /// <exception cref="SqliteException">SQLite refused.</exception>
    public static SessionRecord Read(SessionStoreConnection store)
    {
        ArgumentNullException.ThrowIfNull(store);

        var directory = new List<Statement<string>>();
        var browser = new List<Statement<string>>();
        var purpose = new List<Statement<string>>();
        var version = new List<Statement<string>>();
        var holder = new List<Statement<LockFileHolder>>();
        var opened = new List<Statement<string>>();
        var closed = new List<Statement<RecordedClose>>();
        var settings = new List<Statement<string>>();
        var destroys = new List<Statement<string>>();

        var oldest = DateTimeOffset.MaxValue;
        var newest = DateTimeOffset.MinValue;

        foreach (var row in store.Statements())
        {
            var at = Moment(row.At);

            if (at < oldest)
            {
                oldest = at;
            }

            if (at > newest)
            {
                newest = at;
            }

            switch (row.Field)
            {
                case RecordFields.Directory:
                    directory.Add(new Statement<string>(at, row.Value));
                    break;

                case RecordFields.Browser:
                    browser.Add(new Statement<string>(at, row.Value));
                    break;

                case RecordFields.Purpose:
                    purpose.Add(new Statement<string>(at, row.Value));
                    break;

                case RecordFields.BrowserAiVersion:
                    version.Add(new Statement<string>(at, row.Value));
                    break;

                case RecordFields.Holder:
                    holder.Add(new Statement<LockFileHolder>(at, ReadHolder(row.Value)));
                    break;

                case RecordFields.Opened:
                    opened.Add(new Statement<string>(at, row.Value));
                    break;

                case RecordFields.Closed:
                    closed.Add(new Statement<RecordedClose>(at, RecordedClose.Read(row.Value)));
                    break;

                case RecordFields.Settings:
                    settings.Add(new Statement<string>(at, row.Value));
                    break;

                case RecordFields.DestroyBegun:
                    destroys.Add(new Statement<string>(at, row.Value));
                    break;

                default:
                    // Deliberately kept and not refused. A field this build
                    // does not know is a field a LATER build wrote, and the
                    // schema version is what refuses a record this one cannot
                    // act on -- a strict reader here would turn "one unknown
                    // row" into "this directory is not a session".
                    break;
            }
        }

        var newestCall = Moment(store.NewestUseAt());

        if (newestCall > newest)
        {
            newest = newestCall;
        }

        return new SessionRecord
        {
            DirectoryHistory = directory,
            BrowserHistory = browser,
            PurposeHistory = purpose,
            BrowserAiVersionHistory = version,
            HolderHistory = holder,
            OpenedHistory = opened,
            ClosedHistory = closed,
            SettingsHistory = settings,
            DestroyHistory = destroys,
            LogLength = store.LogLength(),
            Created = oldest == DateTimeOffset.MaxValue ? DateTimeOffset.MinValue : oldest,
            LastUsed = newest,
        };
    }

    /// <summary>One page of the log, oldest first.</summary>
    /// <param name="store">The store's connection, on the store's own thread.</param>
    /// <param name="skip">How many rows to pass over.</param>
    /// <param name="take">How many to take; negative means all of them.</param>
    /// <returns>The rows.</returns>
    /// <exception cref="SqliteException">SQLite refused.</exception>
    public static IReadOnlyList<SessionLogRow> Log(SessionStoreConnection store, long skip, long take)
    {
        ArgumentNullException.ThrowIfNull(store);

        var rows = new List<SessionLogRow>();

        foreach (var row in store.Log(skip, take))
        {
            rows.Add(new SessionLogRow(
                row.Id,
                Moment(row.At),
                row.Tool,
                row.Why,
                row.Outcome,
                row.SettledAt is null ? null : Moment(row.SettledAt),
                row.Failure is null ? null : Encoding.UTF8.GetString(row.Failure),
                row.Look is null ? null : SessionLook.Read(row.Look)));
        }

        return rows;
    }

    /// <summary>The holder record as one <c>statements</c> row's value.</summary>
    /// <remarks>
    /// <b>The same JSON <c>browserai.lock</c> carries, on purpose.</b> The two
    /// say the same thing about the same acquisition -- one for a prober that
    /// must not open a database, one for a history that outlives every holder --
    /// and a second spelling is how the two come to disagree about who had a
    /// directory.
    /// </remarks>
    /// <param name="holder">Who took it.</param>
    /// <returns>The value.</returns>
    public static string WriteHolder(LockFileHolder holder) => Encoding.UTF8.GetString(LockFile.Serialise(holder)).Trim();

    /// <summary>The holder record back out of one row's value.</summary>
    /// <remarks>
    /// <b>An unreadable holder row is a holder this build cannot name, never a
    /// record it refuses.</b> The identity is used to say *PID 1234 started by
    /// claude* in a narration; losing it costs a sentence, and refusing the
    /// whole record over it would cost the session.
    /// </remarks>
    /// <param name="value">The stored text.</param>
    /// <returns>The holder.</returns>
    private static LockFileHolder ReadHolder(string value)
    {
        try
        {
            return LockFile.Parse(Encoding.UTF8.GetBytes(value), RecordFields.Holder);
        }
        catch (Exception failure) when (failure is InvalidDataException or JsonException)
        {
            return new LockFileHolder(0, 0, null);
        }
    }
}

/// <summary>
/// What free text is allowed to carry once it is inside somebody else's
/// context.
/// </summary>
/// <remarks>
/// <para>
/// <b>A <c>purpose</c> and a <c>why</c> are written by one model and replayed
/// into another's context, so they are a channel between agents.</b> What keeps
/// them data and not instructions is not a length -- the maintainer removed
/// every cap -- it is that they cannot carry the characters a terminal, a
/// renderer or a prompt assembler acts on.
/// </para>
/// <para>
/// <b>Five rules, and the first one is the change.</b> <c>\n</c> survives,
/// because multi-line text is now allowed and a paragraph flattened into one
/// line is a different paragraph. <c>\r</c> is dropped, so a record written on
/// Windows and read anywhere does not carry a stray carriage return into a
/// renderer. Every other <c>Cc</c> becomes a space, and so do U+2028 and U+2029
/// -- which <c>char.IsControl</c> cannot see, because it tests category
/// <c>Cc</c> alone and those two are <c>Zl</c> and <c>Zp</c>. Every <c>Cf</c>
/// is dropped outright: U+200B, U+202E and U+FEFF are invisible by
/// construction, so neutralising them to a space would leave a space nobody
/// typed where the honest answer is nothing. An unpaired surrogate is dropped
/// too, for the same reason: half a character is not text.
/// </para>
/// <para>
/// ⚠️ <b>It enumerates RUNES, and it iterated <c>char</c> until 2026-08-26 --
/// which meant the <c>Cf</c> rule above covered the basic plane alone.</b>
/// <c>char.GetUnicodeCategory</c> answers <c>UnicodeCategory.Surrogate</c> for
/// either half of a supplementary-plane character and never <c>Format</c>, so
/// no supplementary-plane character was ever tested. Measured that day through
/// the published binary, on one <c>browserai_init</c> purpose read back through
/// <c>browserai_catch_up</c>: U+200B, U+202E and U+FEFF were dropped as
/// documented, and <b>U+E0001, U+E0048, U+E0049 and U+1D173 came through
/// whole</b> -- the second and third being the invisible text "HI" in the TAG
/// block, which is the canonical smuggling range for this class.
/// </para>
/// <para>
/// <b>It applies to <c>tool</c> as well as to <c>why</c> and <c>purpose</c>.</b>
/// A refused call records the caller's own string, and a newline in a recorded
/// tool name puts a forged line into the replay that names it.
/// </para>
/// </remarks>
internal static class RecordText
{
    /// <summary>Line separator, U+2028 -- <c>Zl</c>, which <c>char.IsControl</c> does not see.</summary>
    private const char LineSeparator = '\u2028';

    /// <summary>Paragraph separator, U+2029 -- <c>Zp</c>, likewise.</summary>
    private const char ParagraphSeparator = '\u2029';

    /// <summary>Cleans free text for storage and for replay.</summary>
    /// <remarks>
    /// <b><see cref="Rune.DecodeFromUtf16"/> and not
    /// <c>MemoryExtensions.EnumerateRunes</c>.</b> The enumerator answers U+FFFD
    /// for an unpaired surrogate and also for a genuine U+FFFD somebody typed,
    /// and only one of those is text; decoding by hand is what tells them apart.
    /// </remarks>
    /// <param name="text">The text as it arrived.</param>
    /// <returns>The text as it is stored.</returns>
    public static string Sanitise(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var cleaned = new StringBuilder(text.Length);
        var remaining = text.AsSpan();

        // Declared outside the loop: a stackalloc inside one is not released
        // until the method returns.
        Span<char> encoded = stackalloc char[2];

        while (!remaining.IsEmpty)
        {
            var status = Rune.DecodeFromUtf16(remaining, out var rune, out var consumed);

            remaining = remaining[consumed..];

            // Half of a surrogate pair, which is what a truncated UTF-16 payload
            // arrives as. Dropped and not neutralised, like a Cf.
            if (status is not OperationStatus.Done)
            {
                continue;
            }

            switch (rune.Value)
            {
                case '\n':
                    _ = cleaned.Append('\n');
                    break;

                case '\r':
                    break;

                case LineSeparator or ParagraphSeparator:
                    _ = cleaned.Append(' ');
                    break;

                default:
                    if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Format)
                    {
                        break;
                    }

                    if (Rune.IsControl(rune))
                    {
                        _ = cleaned.Append(' ');
                        break;
                    }

                    _ = cleaned.Append(encoded[..rune.EncodeToUtf16(encoded)]);
                    break;
            }
        }

        return cleaned.ToString().Trim();
    }

    /// <summary>
    /// The same text with every character a renderer acts on shown as its code
    /// point instead of carried.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>For the half of this channel nothing sanitises: a refusal.</b>
    /// <see cref="Sanitise"/> guards what goes into the record; a refusal goes
    /// straight into the calling model's context -- and, for a refusal at the
    /// verdict door, into the record's failure payload -- and it quotes the
    /// caller's own path back. Measured 2026-08-26 through the published binary:
    /// a <c>browserai_init</c> on a path carrying U+0007 answered with a message
    /// that correctly named <c>U+0007</c> in words and then embedded the byte
    /// itself twice.
    /// </para>
    /// <para>
    /// <b>It shows and does not strip, and that is the difference from
    /// <see cref="Sanitise"/>.</b> A caller has to be able to see which
    /// character it typed was the problem, so nothing is dropped -- it is
    /// rendered. <c>\n</c> is escaped here and survives there, because a refusal
    /// is one quoted sentence and a newline inside the quotes is what would let
    /// a caller's path read as the server's own lines.
    /// </para>
    /// </remarks>
    /// <param name="text">The text as it arrived.</param>
    /// <returns>The text, safe to quote into an answer.</returns>
    public static string Escape(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var shown = new StringBuilder(text.Length);
        var remaining = text.AsSpan();

        Span<char> encoded = stackalloc char[2];

        while (!remaining.IsEmpty)
        {
            var status = Rune.DecodeFromUtf16(remaining, out var rune, out var consumed);

            // An unpaired surrogate has a code point worth naming: it is what a
            // caller sees when something truncated its string.
            if (status is not OperationStatus.Done)
            {
                _ = shown.Append(CultureInfo.InvariantCulture, $"<U+{(int)remaining[0]:X4}>");
                remaining = remaining[consumed..];
                continue;
            }

            remaining = remaining[consumed..];

            if (Rune.IsControl(rune)
                || Rune.GetUnicodeCategory(rune)
                    is UnicodeCategory.Format
                    or UnicodeCategory.LineSeparator
                    or UnicodeCategory.ParagraphSeparator)
            {
                // The same U+XXXX spelling `CanonicalPath`'s own clauses use, in
                // angle brackets so it reads as a substitution and not as
                // part of the name.
                _ = shown.Append(CultureInfo.InvariantCulture, $"<U+{rune.Value:X4}>");
                continue;
            }

            _ = shown.Append(encoded[..rune.EncodeToUtf16(encoded)]);
        }

        return shown.ToString();
    }
}
