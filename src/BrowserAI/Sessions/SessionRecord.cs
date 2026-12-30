// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Storage;

namespace BrowserAI.Sessions;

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

    /// <summary>Which session this is: when its first statement was made, and the file it stands in. Empty when it has none.</summary>
    /// <remarks>
    /// It stays the same when the folder is moved on its volume. A session made later in the same folder has another one, and
    /// so has a copy, which begins at the same time and is a session of its own. What a copy and its original share is
    /// <see cref="Created"/>.
    /// </remarks>
    public string Origin { get; init; } = string.Empty;

    /// <summary>The file it was read from, as <see cref="Interop.FileIdentity"/> says it.</summary>
    public string FileId { get; init; } = string.Empty;

    /// <summary>When this session was created: the time of the first statement in the record, also when a clock that was set back gave a later one an earlier time.</summary>
    public required DateTimeOffset Created { get; init; }

    /// <summary>When the session was last used: the time of the last statement, or of the end of the newest call that is not a look when that is later.</summary>
    public required DateTimeOffset LastUsed { get; init; }

    /// <summary>The path the newest <c>directory</c> statement names.</summary>
    public string Directory => Newest(DirectoryHistory) ?? string.Empty;

    /// <summary>The path the session was at when it was last opened, which is what its last user knew. Without an opening it is the one it was made at. Empty when the record does not say.</summary>
    /// <remarks>
    /// A change of purpose and an opening that failed write the path they find as well, and open nothing. Taken for the last,
    /// a session that somebody else made would look like one that was always here. BrowserAI writes the path before
    /// anything else when it makes a record, and again before an opening, so a path at any other place answers nothing.
    /// </remarks>
    public string DirectoryWhenLastOpened =>
        (OpenedHistory.Count is not 0 ? AtTheLastOpening(DirectoryHistory) : DirectoryHistory is [{ Order: 1 } made, ..] ? made.Value : null) ?? string.Empty;

    /// <summary>The build that last opened the session, and the newest one when no opening is recorded.</summary>
    public string BrowserAiVersionWhenLastOpened => AtTheLastOpening(BrowserAiVersionHistory) ?? Newest(BrowserAiVersionHistory) ?? string.Empty;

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

    /// <summary>What a field said at the last opening, or <see langword="null"/> when it said nothing before it. The newest when no opening is recorded.</summary>
    private string? AtTheLastOpening(IReadOnlyList<Statement<string>> statements)
    {
        var opened = OpenedHistory.Count is 0 ? int.MaxValue : OpenedHistory[^1].Order;

        return statements.LastOrDefault(statement => statement.Order < opened)?.Value;
    }
}
