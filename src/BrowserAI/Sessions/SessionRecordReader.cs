// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using System.Text.Json;
using BrowserAI.Storage;

namespace BrowserAI.Sessions;

/// <summary>Reads a <see cref="SessionRecord"/> and its log out of a <see cref="SessionStore"/>, and writes the values that go into one. Every time in the store goes through <see cref="Stamp"/> and <see cref="Moment"/>, or it would sort wrongly.</summary>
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
    /// <remarks>
    /// The texts are cleaned here as well as when they are written, because a record can come from somebody else. A folder
    /// is not: it is compared with real ones, whose names may hold what the cleaning takes out. Show it through
    /// <see cref="RecordText.Escape"/>, and a purpose, which may have several lines, through <see cref="RecordText.OneLine"/>.
    /// </remarks>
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

        // By the order of the statements and not by their times, because a clock can be set back.
        var created = DateTimeOffset.MinValue;
        var lastUsed = DateTimeOffset.MinValue;

        var order = 0;
        var origin = string.Empty;

        foreach (var row in store.Statements())
        {
            var at = Moment(row.At);

            if (++order is 1)
            {
                origin = store.OriginOf(row.At);
                created = at;
            }

            lastUsed = at;

            switch (row.Field)
            {
                case RecordFields.Directory:
                    directory.Add(new Statement<string>(at, row.Value, order));
                    break;

                case RecordFields.Browser:
                    browser.Add(new Statement<string>(at, RecordText.OneLine(row.Value), order));
                    break;

                case RecordFields.Purpose:
                    purpose.Add(new Statement<string>(at, RecordText.Sanitise(row.Value), order));
                    break;

                case RecordFields.BrowserAiVersion:
                    version.Add(new Statement<string>(at, RecordText.OneLine(row.Value), order));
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
                    destroys.Add(new Statement<string>(at, RecordText.OneLine(row.Value), order));
                    break;

                default:
                    // Passed over and not refused: a later build wrote this field. The schema version is what refuses a
                    // record this build cannot use.
                    break;
            }
        }

        // The log is another table, so between its newest call and the last statement only the times decide.
        var newestCall = Moment(store.NewestUseAt());

        if (newestCall > lastUsed)
        {
            lastUsed = newestCall;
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
            FileId = store.FileId,
            Created = created,
            LastUsed = lastUsed,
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
                RecordText.OneLine(row.Tool),
                RecordText.Sanitise(row.Why),
                row.Outcome,
                row.SettledAt is null ? null : Moment(row.SettledAt),
                row.Failure is null ? null : RecordText.Sanitise(Encoding.UTF8.GetString(row.Failure)),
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
            return new LockFileHolder(0, 0);
        }
    }
}
