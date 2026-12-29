// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Hosting;
using BrowserAI.Proxy;
using BrowserAI.Storage;
using Microsoft.Extensions.Logging;
using static BrowserAI.Sessions.CallArguments;
using static BrowserAI.Sessions.CatchUpText;
using static BrowserAI.Sessions.SessionAnswers;
using static BrowserAI.Sessions.SessionStanding;

namespace BrowserAI.Sessions;

/// <summary><c>browserai_catch_up</c>: reads a session's record and folder, and records the look.</summary>
/// <remarks>How the answer is written stands in <see cref="CatchUpText"/>.</remarks>
/// <param name="live">The sessions this process has open, by their key.</param>
/// <param name="logger">The process log.</param>
/// <param name="standing">Whether a session is in use or being destroyed.</param>
internal sealed class CatchUpTool(ConcurrentDictionary<string, LiveSession> live, ILogger logger, SessionStanding standing)
{
    private readonly ConcurrentDictionary<string, LiveSession> _live = live;
    private readonly ILogger _logger = logger;

    /// <summary>
    /// <c>browserai_catch_up</c>: what a session was doing, and what is in its folder now.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The log says what BrowserAI did, and the folder what is there. They differ, because cookies
    /// come from navigation and not from tools, so the answer keeps them apart.
    /// </para>
    /// <para>
    /// It takes no lock, because a session in use is what it exists for. It writes one row, the
    /// look itself, after the answer was read, and a look that cannot be recorded is answered all
    /// the same. After a crashed holder, reading the store also recovers its write-ahead log; where
    /// that is not allowed the read is refused, because an answer from the last checkpoint would be
    /// wrong.
    /// </para>
    /// <para>The log is numbered from its oldest entry, so a page once read never moves.</para>
    /// </remarks>
    public async Task<ToolOutcome> CatchUpAsync(CallerConnection connection, JsonObject? arguments)
    {
        var location = Resolve(Required(arguments, SessionToolSurface.SessionParameter), SessionToolSurface.SessionParameter);
        var why = Why(arguments, SessionToolSurface.CatchUp);
        var at = DateTimeOffset.Now;
        SessionRecord record;

        try
        {
            record = await SessionLock.ReadRecordAsync(location).ConfigureAwait(false)
                ?? throw new SessionToolException(
                    $"'{location.FullPath}' has no '{SessionLayout.DataFileName}', so it is not a BrowserAI session and there is nothing to catch up on. "
                    + $"Call {SessionToolSurface.List} with a directory to see the sessions beneath it, or {SessionToolSurface.Init} to create one here.");
        }
        catch (SessionRecordException unreadable)
        {
            // A record this build cannot read is one it cannot write a row into either.
            SessionToolLog.LookNotRecorded(_logger, SessionLook.Naming(connection), location.FullPath, why, unreadable.Message);
            throw;
        }

        // A look's reason goes into the session's log too, as every call's does, while this process
        // has one open.
        if (_live.TryGetValue(location.Key, out var held))
        {
            // Under any spelling of the folder, as in every other call that names an open session.
            held.NoteActivity();
            SessionToolLog.Why(held.Logger, SessionToolSurface.CatchUp, why);
        }

        // First, because it says how things stood when the call came, and reading a long log takes
        // time.
        var look = await LookByAsync(connection, location).ConfigureAwait(false);

        ToolOutcome answer;
        int page;
        long from;
        long to;

        try
        {
            (answer, page, from, to) = await ReadBackAsync(location, record, arguments).ConfigureAwait(false);
        }
        catch (SessionToolException refused)
        {
            _ = await recordAsync(SessionStore.Failed, look with { Page = PageAskedFor(arguments) }, refused.Message).ConfigureAwait(false);
            throw;
        }

        // The row is the last thing this call does with the session, so it also tells whether the
        // record, the log and the folder it has read were one session's.
        return await recordAsync(SessionStore.Successful, look with { Page = page, From = from, To = to }, refusal: null).ConfigureAwait(false)
            ? answer
            : throw new SessionToolException(RemovedWhileItWasRead(location));

        // Whether the session is still the one this call began with. A row that cannot be written
        // says nothing about that.
        async Task<bool> recordAsync(string outcome, SessionLook looked, string? refusal)
        {
            var row = new StoredLook(
                SessionRecordReader.Stamp(at),
                RecordText.Sanitise(why),
                outcome,
                SessionRecordReader.Stamp(DateTimeOffset.Now),
                refusal is null ? null : Encoding.UTF8.GetBytes(refusal),
                looked.Write());

            try
            {
                if (await SessionStore.RecordLookAsync(location.DataFile, row, record.Origin).ConfigureAwait(false))
                {
                    return true;
                }

                SessionToolLog.LookNotRecorded(_logger, looked.By, location.FullPath, why, "The session was deleted during the look, and another has been made in its directory.");
                return false;
            }
            catch (SqliteException unwritten)
            {
                // The caller has its answer, so the reason goes to the log, where somebody can
                // still find it.
                SessionToolLog.LookNotRecorded(_logger, looked.By, location.FullPath, why, unwritten.Message);
                return true;
            }
        }
    }

    /// <summary>What a look says when the session it was reading has gone.</summary>
    private static string RemovedWhileItWasRead(SessionPath location) =>
        $"The session at '{location.FullPath}' was removed while this call was reading it: "
        + (File.Exists(location.DataFile)
            ? $"another session has been made in the same directory since. Call {SessionToolSurface.CatchUp} again to read that one."
            : $"its '{SessionLayout.DataFileName}' is gone, so there is nothing to catch up on.");

    /// <summary>
    /// Who looks into a session, and who has it open at this moment. Without what the look read.
    /// </summary>
    private async Task<SessionLook> LookByAsync(CallerConnection connection, SessionPath location)
    {
        var by = SessionLook.Naming(connection);

        if (_live.TryGetValue(location.Key, out var live))
        {
            // Closed: the folder is still this process's, and nobody uses it until a resume.
            if (live.Closed is not null)
            {
                return new SessionLook(by, SessionLookState.Closed);
            }

            return live.AttachedTo switch
            {
                null => new SessionLook(by, SessionLookState.NoChat),
                { } holder when ReferenceEquals(holder, connection) => new SessionLook(by, SessionLookState.SameChat),
                { } holder => new SessionLook(by, SessionLookState.AnotherChat, SessionLook.NameOf(holder)),
            };
        }

        switch (SessionLock.ProbeLiveness(location).State)
        {
            case SessionLiveness.NotHeld:
                return new SessionLook(by, SessionLookState.Closed);

            case SessionLiveness.Held:
                break;

            default:
                return new SessionLook(by, SessionLookState.Unknown);
        }

        // By another process, or by this one while it takes the session or lets it go, which the
        // pid in the guard tells.
        try
        {
            return await LockFile.ReadAsync(location.LockFile).ConfigureAwait(false) switch
            {
                null => new SessionLook(by, SessionLookState.Unknown),
                { ProcessId: var holder } when holder == Environment.ProcessId => new SessionLook(by, SessionLookState.OpeningOrClosing),
                _ => new SessionLook(by, SessionLookState.AnotherBrowserAi),
            };
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new SessionLook(by, SessionLookState.Unknown);
        }
    }

    /// <summary>
    /// The page a refused look asked for, or <c>null</c> when it was no page number.
    /// </summary>
    private static long? PageAskedFor(JsonObject? arguments)
    {
        try
        {
            return Number(arguments, SessionToolSurface.PageParameter) ?? 1;
        }
        catch (SessionToolException)
        {
            return null;
        }
    }

    /// <summary>One page of a session's log, the oldest entry first.</summary>
    /// <remarks>
    /// Throws a <see cref="SessionToolException"/>, with a sentence of its own for a record that a
    /// destroy removed since the call found it. A page of another session made there since is never
    /// served under the first one's record.
    /// </remarks>
    /// <param name="location">The session directory.</param>
    /// <param name="origin">The <see cref="SessionRecord.Origin"/> of the record the call began with.</param>
    /// <param name="skip">How many entries stand before the page.</param>
    /// <param name="page">The page's number, for a refusal.</param>
    internal static async Task<IReadOnlyList<SessionLogRow>> PageOfAsync(SessionPath location, string origin, long skip, int page)
    {
        IReadOnlyList<SessionLogRow>? rows;

        try
        {
            rows = await SessionLock.ReadStoreAsync(
                location,
                opened => string.Equals(opened.Origin(), origin, StringComparison.Ordinal) ? SessionRecordReader.Log(opened, skip, PageSize) : null,
                RenameWindow.Budget).ConfigureAwait(false);
        }
        catch (SqliteException refused)
        {
            throw new SessionToolException(File.Exists(location.DataFile)
                ? $"'{location.DataFile}' could not be read for page {page.ToString(CultureInfo.InvariantCulture)}: {refused.Message}"
                : RemovedWhileItWasRead(location));
        }

        return rows ?? throw new SessionToolException(RemovedWhileItWasRead(location));
    }

    /// <summary>
    /// What <c>browserai_catch_up</c> answers: the log page asked for, and on page 1 the folder as
    /// it is now. With the page's number, and its first and last entry.
    /// </summary>
    private async Task<(ToolOutcome Answer, int Page, long From, long To)> ReadBackAsync(SessionPath location, SessionRecord record, JsonObject? arguments)
    {
        var asked = Number(arguments, SessionToolSurface.PageParameter);

        // Page 1 carries the folder too, so it holds the first entries that fit in a room of their
        // own. Counted from the log alone, so that the same entries are on the same page at every
        // look.
        var first = await PageOfAsync(location, record.Origin, skip: 0, page: 1).ConfigureAwait(false);
        var onPageOne = FitsOnPageOne(first);

        // An entry can have arrived since the record was read.
        var total = Math.Max(record.LogLength, first.Count);
        var pages = 1 + ((total - onPageOne + PageSize - 1) / PageSize);

        // Compared as a long and narrowed only after the check, or a huge page number wraps round
        // and another page is served.
        var wanted = asked ?? 1;

        if (wanted < 1 || wanted > pages)
        {
            throw new SessionToolException(
                $"'{SessionToolSurface.PageParameter}' = {wanted.ToString(CultureInfo.InvariantCulture)} is outside this session's log, which is "
                + $"{total.ToString(CultureInfo.InvariantCulture)} entr(ies) over {pages.ToString(CultureInfo.InvariantCulture)} page(s) of at most {PageSize.ToString(CultureInfo.InvariantCulture)}. "
                + $"Pages are numbered from the OLDEST end, so page 1 is where the session started and page {pages.ToString(CultureInfo.InvariantCulture)} is what happened most recently. Nothing was changed.");
        }

        var page = (int)wanted;
        var skip = page is 1 ? 0 : onPageOne + ((long)(page - 2) * PageSize);

        var rows = page is 1 ? [.. first.Take(onPageOne)] : await PageOfAsync(location, record.Origin, skip, page).ConfigureAwait(false);

        var text = page is 1
            ? await AroundTheLogAsync(theLog, location, record).ConfigureAwait(false)
            : theLog(int.MaxValue);

        return (new ToolOutcome(text, IsError: false), page, skip + 1, skip + rows.Count);

        string theLog(int forFailures)
        {
            var log = new StringBuilder();

            AppendTheLog(log, location, rows, page, pages, skip, total, forFailures);

            return log.ToString();
        }
    }

    /// <summary>Page 1 whole, within <see cref="PageOneLength"/>.</summary>
    /// <remarks>
    /// When it is too long it is written again with less room: fewer folders by name, and long
    /// names and texts shortened. What is left out is counted where it would have stood. The folder
    /// and the guard are read once, so that every attempt speaks of the same moment. The texts of
    /// failures get what the rest leaves, and only when that is little is the rest shortened too.
    /// </remarks>
    /// <param name="log">The log's half of the page, for a number of characters its failures may take.</param>
    /// <param name="location">The session directory.</param>
    /// <param name="record">Its record.</param>
    private async Task<string> AroundTheLogAsync(Func<int, string> log, SessionPath location, SessionRecord record)
    {
        var now = DateTimeOffset.Now;
        var destroy = standing.DestroyOf(location, record);
        var inUse = standing.InUse(location, record);

        // While somebody holds the session it is open, so then this is the newest close that was
        // recorded, and nothing is concluded from it.
        var held = _live.ContainsKey(location.Key) || SessionLock.ProbeLiveness(location).State is not SessionLiveness.NotHeld;
        var lastClose = held ? (record.ClosedHistory.Count is 0 ? null : record.ClosedHistory[^1]) : record.LastClose;

        var contents = await SessionInventory.OfAsync(location).ConfigureAwait(false);
        var output = await OutputSizeAsync(location).ConfigureAwait(false);
        var page = string.Empty;

        foreach (var room in PageRoom.FromTheWidest)
        {
            var rest = new StringBuilder();

            WhatIsHereNowInto(rest, location, contents, output, now, destroy, room);
            _ = rest.Append(HowItGotHere(record, room));

            var head = new StringBuilder()
                .Append("Session: ").Append(location.FullPath).Append('\n')
                .Append("  browser: ").Append(record.Browser).Append('\n')
                .Append("  created: ").Append(Stamp(record.Created)).Append("   (").Append(Age(now - record.Created)).Append(" ago)\n")
                .Append("  last touched: ").Append(Stamp(record.LastUsed)).Append("   (").Append(Age(now - record.LastUsed)).Append(" ago)\n")
                .Append("  ").Append(inUse).Append('\n')
                .Append("  ").Append(SessionErrors.Recorded(record.Purpose)).Append('\n');

            if (lastClose is { } close)
            {
                _ = head.Append("  ").Append(held ? "last recorded close" : "last close").Append(": ").Append(room.Cut(CloseReasons.Of(close))).Append('\n');
            }

            if (destroy is DestroyStands.CutOff && record.DestroyBegun is { } begun)
            {
                _ = head.Append("  NOTE: ").Append(ADestroyHasNotFinished(begun, room)).Append('\n');
            }

            // On page 1 only, because it is about the server and not about the page.
            if (record.BrowserAiVersion is { Length: > 0 } stamped
                && !string.Equals(stamped, BuildVersion.Current, StringComparison.Ordinal))
            {
                _ = head.Append("  NOTE: ").Append(ServedByADifferentVersion(stamped)).Append('\n');
            }

            if (room != PageRoom.Widest)
            {
                _ = head.Append("  ").Append(PageRoom.Marker).Append(" stands where a long name or text was shortened, so that this page is not cut on its way to you.\n");
            }

            page = $"{head}{log(int.MaxValue)}{rest}";

            if (page.Length <= PageOneLength)
            {
                return page;
            }

            // What is left beside everything else, when the failures alone made it too long.
            var left = PageOneLength - head.Length - rest.Length - log(0).Length;

            page = $"{head}{log(Math.Max(0, left))}{rest}";

            if (left >= FailuresOnPageOne && page.Length <= PageOneLength)
            {
                return page;
            }
        }

        return WholeLinesWithin(page);
    }
}
