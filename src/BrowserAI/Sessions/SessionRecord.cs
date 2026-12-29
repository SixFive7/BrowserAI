// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using BrowserAI.Storage;

namespace BrowserAI.Sessions;

/// <summary>The names of the fields a row of <c>statements</c> can be about. Writers and readers both use these.</summary>
internal static class RecordFields
{
    /// <summary>Every absolute path this session has been written at.</summary>
    public const string Directory = "directory";

    /// <summary>Every browser family this profile has belonged to. In practice there is one.</summary>
    public const string Browser = "browser";

    /// <summary>Everything the session has been for, oldest first.</summary>
    public const string Purpose = "purpose";

    /// <summary>Every BrowserAI build that has written this record.</summary>
    public const string BrowserAiVersion = "browserAiVersion";

    /// <summary>Who has held the directory, one row per acquisition.</summary>
    public const string Holder = "holder";

    /// <summary>
    /// Every time a BrowserAI opened the session and started its browser server: the tool that opened it. An
    /// opening that no <see cref="Closed"/> follows is what a killed or crashed BrowserAI leaves.
    /// </summary>
    public const string Opened = "opened";

    /// <summary>Every time the session's browser was closed, and why, as the JSON of <see cref="RecordedClose"/>.</summary>
    public const string Closed = "closed";

    /// <summary>Every time a <c>browserai_destroy</c> began to delete the session: the reason it gave.</summary>
    /// <remarks>
    /// It is written before the first file is deleted, and a destroy that finishes takes the record with it. So
    /// a record that has one belongs to a destroy that still runs or was cut off. On a full volume it is missing.
    /// </remarks>
    public const string DestroyBegun = "destroyBegun";

    /// <summary>
    /// The settings a run of the session used, one row each time they change, as the JSON of
    /// <see cref="SessionRunSettings"/>, defaults included. A resume compares its own settings with the newest
    /// row; without a row it compares with nothing.
    /// </summary>
    public const string Settings = "settings";
}

/// <summary>One timestamped thing a session said about itself.</summary>
/// <param name="At">When it was said, by the clock of the PC, for a reader.</param>
/// <param name="Value">What was said.</param>
/// <param name="Order">Its place in the record. Ask this for what came first: a clock can be set back between two statements.</param>
internal sealed record Statement<T>(DateTimeOffset At, T Value, int Order);

/// <summary>
/// A session's record cannot be read, whether the store, the lock file or the format is at fault. Nothing
/// was changed, and the message names the recovery.
/// </summary>
internal sealed class SessionRecordException : Exception
{
    /// <inheritdoc />
    public SessionRecordException()
    {
    }

    /// <inheritdoc />
    public SessionRecordException(string message)
        : base(message)
    {
    }

    /// <inheritdoc />
    public SessionRecordException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>One session as a reader sees it: every statement it has made about itself, and how long its log is.</summary>
/// <remarks>
/// <para>
/// Whether anybody holds the directory now is not in here: ask <see cref="SessionLock.ProbeLiveness"/>. The
/// newest <see cref="HolderHistory"/> row says who took it, not whether they still have it.
/// </para>
/// <para>
/// Nothing is overwritten; the newest statement of a field is the one that holds. The log is read a page at
/// a time and is not in here, because it can be very long.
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

    /// <summary>The same, unless the session was opened after it: whoever opened it has been told.</summary>
    public Statement<string>? DestroyLeftUnfinished =>
        DestroyBegun is { } begun && (OpenedHistory.Count is 0 || OpenedHistory[^1].Order < begun.Order) ? begun : null;

    /// <summary>Whether whoever took the directory last has begun a destroy of it.</summary>
    public bool ItsHolderBeganADestroy =>
        DestroyBegun is { } begun && (HolderHistory.Count is 0 || HolderHistory[^1].Order < begun.Order);

    /// <summary>Every change of the settings a run used, oldest first, as stored.</summary>
    public IReadOnlyList<Statement<string>> SettingsHistory { get; init; } = [];

    /// <summary>The settings the session's last run used, or <see langword="null"/> when there are none or this build cannot read them.</summary>
    /// <remarks>Unreadable is not a refusal: that costs a resume its comparison, and refusing would cost the session.</remarks>
    public SessionRunSettings? LastRunSettings => SettingsHistory.Count is 0 ? null : SessionRunSettings.Read(SettingsHistory[^1].Value);

    /// <summary>How many rows the log holds.</summary>
    public required long LogLength { get; init; }

    /// <summary>Whether nothing was ever recorded: the store was made and the first statements did not follow. Such a store is no session.</summary>
    public bool IsEmpty { get; init; }

    /// <summary>Which session this is: the time of its first statement, as it is stored. Empty when it has none.</summary>
    /// <remarks>A session made later in the same folder has another one. A copy keeps the original's, so ask it of one folder only.</remarks>
    public string Origin { get; init; } = string.Empty;

    /// <summary>When this session was created: the oldest statement in the record.</summary>
    public required DateTimeOffset Created { get; init; }

    /// <summary>When the session was last used: the newest of every statement and every log row that is not a look.</summary>
    public required DateTimeOffset LastUsed { get; init; }

    /// <summary>The path the newest <c>directory</c> statement names.</summary>
    public string Directory => Newest(DirectoryHistory) ?? string.Empty;

    /// <summary>The path the session was at when it was last opened, which is what its last user knew.</summary>
    /// <remarks>A change of purpose and an opening that failed write the path they find as well, and open nothing.</remarks>
    public string DirectoryWhenLastOpened => AtTheLastOpening(DirectoryHistory);

    /// <summary>The build that last opened the session, by the same rule.</summary>
    public string BrowserAiVersionWhenLastOpened => AtTheLastOpening(BrowserAiVersionHistory);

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

    /// <summary>The last close this record knows of, or <see langword="null"/>.</summary>
    /// <remarks>
    /// Ask this only when nobody holds the session. An opening newer than every close is answered as
    /// <see cref="SessionCloseCause.Unrecorded"/>, because the BrowserAI that opened it ended without closing it;
    /// a session that is open now looks the same. Such a close gets the date the record last moved, because
    /// nobody wrote down when it ended.
    /// </remarks>
    public Statement<RecordedClose>? LastClose
    {
        get
        {
            var closed = ClosedHistory.Count is 0 ? null : ClosedHistory[^1];
            var opened = OpenedHistory.Count is 0 ? null : OpenedHistory[^1];

            return opened is not null && (closed is null || opened.Order > closed.Order)
                ? new Statement<RecordedClose>(LastUsed, RecordedClose.Unrecorded(opened.At), opened.Order)
                : closed;
        }
    }

    private static string? Newest(IReadOnlyList<Statement<string>> statements) =>
        statements.Count is 0 ? null : statements[^1].Value;

    /// <summary>What a field said at the last opening. The newest when no opening is recorded, as in the records of older builds.</summary>
    private string AtTheLastOpening(IReadOnlyList<Statement<string>> statements)
    {
        var opened = OpenedHistory.Count is 0 ? int.MaxValue : OpenedHistory[^1].Order;

        return statements.LastOrDefault(statement => statement.Order < opened)?.Value ?? Newest(statements) ?? string.Empty;
    }
}

/// <summary>One row of the log, with its times parsed and its failure payload as text.</summary>
/// <param name="Id">The row's id, which is also its order and the basis of its page number.</param>
/// <param name="At">When the call was made, before it was forwarded.</param>
/// <param name="Tool">The tool name, verbatim, whatever the caller said.</param>
/// <param name="Why">What the caller said it was for.</param>
/// <param name="Outcome">One of the outcomes <see cref="SessionStore"/> spells.</param>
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
/// <remarks>The names are stored in the record, so renaming one turns every row that has it into <see cref="Unknown"/>.</remarks>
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
/// One look into a session: who called <c>browserai_catch_up</c>, who had the session open, and what the
/// call read. It is stored as JSON in the log row's <c>look</c> column; when and why are the row's own.
/// </summary>
/// <param name="By">Who looked, as BrowserAI names a chat.</param>
/// <param name="State">Who had the session open.</param>
/// <param name="HeldBy">For <see cref="SessionLookState.AnotherChat"/>, that chat; <see langword="null"/> when its app gave no name.</param>
/// <param name="Page">The page that was asked for, or <see langword="null"/> when what was asked for was no page number.</param>
/// <param name="From">The first entry the answer held, or <see langword="null"/> for a refused call.</param>
/// <param name="To">The last entry the answer held, which is below <paramref name="From"/> when it held none.</param>
internal sealed record SessionLook(string By, SessionLookState State, string? HeldBy = null, long? Page = null, long? From = null, long? To = null)
{
    private const string Nameless = "whose app gave no name";

    /// <summary>A chat, as a look names it: <c>Codex in OutlookAI</c>, or <c>a chat in OutlookAI whose app gave no name</c>.</summary>
    /// <remarks>Always one line: the name comes from the client, and a line break in it would add a line of its own to a log another model reads.</remarks>
    public static string Naming(Proxy.CallerConnection chat)
    {
        ArgumentNullException.ThrowIfNull(chat);

        return NameOf(chat)
            ?? (Updates.ClientFolder.NameOf(chat.Folder) is { } folder ? OneLine($"a chat in {folder} {Nameless}") : $"a chat {Nameless}");
    }

    /// <summary>A chat's app and folder on one line, or <see langword="null"/> when its app gave no name.</summary>
    public static string? NameOf(Proxy.CallerConnection chat)
    {
        ArgumentNullException.ThrowIfNull(chat);

        return chat.ClientName is { Length: > 0 } ? OneLine(chat.Conversation()) : null;
    }

    /// <summary>The JSON for the row's <c>look</c> column.</summary>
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

    /// <summary>A look back out of its row, or <see langword="null"/> when the text is unreadable or names nobody.</summary>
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

    /// <summary>The look as a reader of the log meets it: <c>by Codex in OutlookAI while it was closed (page 1, entries 1 to 40)</c>.</summary>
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

/// <summary>One close of a session's browser: why it was closed, and what is known about who or what closed it.</summary>
/// <remarks>A cause this build does not know reads as <see cref="SessionCloseCause.Unknown"/> and keeps its words, because a later build may have written it.</remarks>
/// <param name="Cause">Why it was closed.</param>
/// <param name="By">The client whose call closed it, when a call did.</param>
/// <param name="Why">What that call gave as its reason, when a call did.</param>
/// <param name="ExitCode">The browser's exit code, when the browser ended without BrowserAI closing it.</param>
/// <param name="OpenedAt">For <see cref="SessionCloseCause.Unrecorded"/>: when the opening that no close followed was made.</param>
/// <param name="Detail">A clause of BrowserAI's own about this close, for a cause that has one.</param>
/// <param name="Unconfirmed">Whether the browser was asked to close and did not say that it had. It is known only after the close was recorded, so it comes in a second statement, which is the newest and so the one that holds.</param>
internal sealed record RecordedClose(
    SessionCloseCause Cause,
    string? By = null,
    string? Why = null,
    int? ExitCode = null,
    DateTimeOffset? OpenedAt = null,
    string? Detail = null,
    bool Unconfirmed = false)
{
    /// <summary>A close nobody recorded, after the opening at <paramref name="openedAt"/>.</summary>
    public static RecordedClose Unrecorded(DateTimeOffset openedAt) => new(SessionCloseCause.Unrecorded, OpenedAt: openedAt);

    /// <summary>The JSON one <c>closed</c> statement carries.</summary>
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

        if (Unconfirmed)
        {
            value["unconfirmed"] = true;
        }

        return value.ToJsonString();
    }

    /// <summary>A <c>closed</c> statement back out of its value. Unreadable text becomes a close of unknown cause, because refusing it would cost the session.</summary>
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
                textOf(read, "detail") ?? (cause is SessionCloseCause.Unknown ? textOf(read, "cause") : null),
                read["unconfirmed"] is System.Text.Json.Nodes.JsonValue unconfirmed && unconfirmed.TryGetValue<bool>(out var said) && said);
        }
        catch (JsonException)
        {
            return new RecordedClose(SessionCloseCause.Unknown, Detail: value);
        }

        static string? textOf(System.Text.Json.Nodes.JsonObject node, string name) =>
            node[name] is System.Text.Json.Nodes.JsonValue text && text.TryGetValue<string>(out var read) ? read : null;
    }
}

/// <summary>Reads and writes the shapes above against a <see cref="SessionStore"/>. Every time in the store goes through <see cref="Stamp"/> and <see cref="Moment"/>, or it would sort wrongly.</summary>
internal static class SessionRecordReader
{
    private const string StampFormat = "O";

    /// <summary>An instant as the store holds it: round-trippable ISO 8601.</summary>
    public static string Stamp(DateTimeOffset moment) => moment.ToString(StampFormat, CultureInfo.InvariantCulture);

    /// <summary>An instant back out of the store. Text that is no time reads as the earliest instant, which costs an ordering and not the record.</summary>
    public static DateTimeOffset Moment(string? text) =>
        DateTimeOffset.TryParse(
            text,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var moment)
            ? moment
            : DateTimeOffset.MinValue;

    /// <summary>Assembles the record from everything the store holds. Call it on the store's own thread.</summary>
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

        var order = 0;
        var origin = string.Empty;

        foreach (var row in store.Statements())
        {
            var at = Moment(row.At);

            if (++order is 1)
            {
                origin = row.At;
            }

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
                    directory.Add(new Statement<string>(at, row.Value, order));
                    break;

                case RecordFields.Browser:
                    browser.Add(new Statement<string>(at, row.Value, order));
                    break;

                case RecordFields.Purpose:
                    purpose.Add(new Statement<string>(at, row.Value, order));
                    break;

                case RecordFields.BrowserAiVersion:
                    version.Add(new Statement<string>(at, row.Value, order));
                    break;

                case RecordFields.Holder:
                    holder.Add(new Statement<LockFileHolder>(at, ReadHolder(row.Value), order));
                    break;

                case RecordFields.Opened:
                    opened.Add(new Statement<string>(at, row.Value, order));
                    break;

                case RecordFields.Closed:
                    closed.Add(new Statement<RecordedClose>(at, RecordedClose.Read(row.Value), order));
                    break;

                case RecordFields.Settings:
                    settings.Add(new Statement<string>(at, row.Value, order));
                    break;

                case RecordFields.DestroyBegun:
                    destroys.Add(new Statement<string>(at, row.Value, order));
                    break;

                default:
                    // Passed over and not refused: a later build wrote this field. The schema version is what refuses a
                    // record this build cannot use.
                    break;
            }
        }

        var newestCall = Moment(store.NewestUseAt());

        if (newestCall > newest)
        {
            newest = newestCall;
        }

        var calls = store.LogLength();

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
            LogLength = calls,
            IsEmpty = order is 0 && calls is 0,
            Origin = origin,
            Created = oldest == DateTimeOffset.MaxValue ? DateTimeOffset.MinValue : oldest,
            LastUsed = newest,
        };
    }

    /// <summary>One page of the log, oldest first; a negative <c>take</c> means all of it. Call it on the store's own thread.</summary>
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

    /// <summary>The holder record as a row's value: the same JSON <c>browserai.lock</c> carries, so the two cannot disagree about one acquisition.</summary>
    public static string WriteHolder(LockFileHolder holder) => Encoding.UTF8.GetString(LockFile.Serialise(holder)).Trim();

    /// <summary>The holder record back out of a row's value. Unreadable text becomes a holder without a name, because refusing it would cost the session.</summary>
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

/// <summary>Cleans free text that one model writes and another model reads.</summary>
/// <remarks>
/// <para>
/// A purpose, a <c>why</c> and even a tool name come from a caller and are later put into another model's
/// context. They must not carry the characters that a terminal, a renderer or a prompt acts on: a line break
/// in a recorded tool name, for example, puts a forged line into the log.
/// </para>
/// <para>
/// The text is read by code point and not by <see cref="char"/>. Either half of a surrogate pair has the
/// category Surrogate and never Format, so a loop over <see cref="char"/> lets the invisible tag characters
/// around U+E0000 through, which can hide a whole message.
/// </para>
/// </remarks>
internal static class RecordText
{
    /// <summary>U+2028, a line break that <see cref="char.IsControl(char)"/> does not see.</summary>
    private const char LineSeparator = '\u2028';

    /// <summary>U+2029, a paragraph break that <see cref="char.IsControl(char)"/> does not see.</summary>
    private const char ParagraphSeparator = '\u2029';

    /// <summary>Cleans free text for the record.</summary>
    /// <remarks>
    /// <c>\n</c> stays and <c>\r</c> goes. Every other control character and both separators become a space. An
    /// invisible format character, such as U+200B or U+202E, is dropped, because a space there would be one
    /// nobody typed. So is half a surrogate pair. The text is decoded by hand, because <c>EnumerateRunes</c> gives
    /// U+FFFD for half a pair and for a U+FFFD that somebody typed.
    /// </remarks>
    public static string Sanitise(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var cleaned = new StringBuilder(text.Length);
        var remaining = text.AsSpan();

        // Outside the loop: a stackalloc inside one is not released until the method returns.
        Span<char> encoded = stackalloc char[2];

        while (!remaining.IsEmpty)
        {
            var status = Rune.DecodeFromUtf16(remaining, out var rune, out var consumed);

            remaining = remaining[consumed..];

            // Half a surrogate pair, such as a cut UTF-16 text ends with.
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

    /// <summary>The same text with every character a renderer acts on shown as its code point, for quoting in a refusal.</summary>
    /// <remarks>
    /// A refusal quotes the caller's own text straight into a model's context. Nothing is dropped, so that the
    /// caller sees which character was the problem. <c>\n</c> is shown as well, or a path with a line break in
    /// it could read as lines of the server's own.
    /// </remarks>
    public static string Escape(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var shown = new StringBuilder(text.Length);
        var remaining = text.AsSpan();

        Span<char> encoded = stackalloc char[2];

        while (!remaining.IsEmpty)
        {
            var status = Rune.DecodeFromUtf16(remaining, out var rune, out var consumed);

            // Half a surrogate pair is shown too: it is what a caller sees when something cut its text.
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
                // The spelling CanonicalPath uses, in brackets so that it does not read as a part of the name.
                _ = shown.Append(CultureInfo.InvariantCulture, $"<U+{rune.Value:X4}>");
                continue;
            }

            _ = shown.Append(encoded[..rune.EncodeToUtf16(encoded)]);
        }

        return shown.ToString();
    }
}
