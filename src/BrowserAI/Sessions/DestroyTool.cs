// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using BrowserAI.Storage;
using Microsoft.Extensions.Logging;
using static BrowserAI.Sessions.CallArguments;
using static BrowserAI.Sessions.SessionAnswers;

namespace BrowserAI.Sessions;

/// <summary><c>browserai_destroy</c>: deletes a session with everything in its folder.</summary>
/// <remarks>
/// The order of its steps is what keeps it off another session and off a folder that is none, so they
/// stand together.
/// </remarks>
/// <param name="environment">What the sessions need from the process around them.</param>
/// <param name="live">The sessions this process has open, by their key.</param>
/// <param name="index">Where the sessions of this PC are found.</param>
/// <param name="logger">The process log.</param>
/// <param name="claims">Who drives a session.</param>
/// <param name="standing">Where the destroy says that it is under way.</param>
internal sealed class DestroyTool(
    SessionEnvironment environment,
    ConcurrentDictionary<string, LiveSession> live,
    SessionIndex index,
    ILogger logger,
    SessionClaims claims,
    SessionStanding standing)
{
    private readonly SessionEnvironment _environment = environment;
    private readonly ConcurrentDictionary<string, LiveSession> _live = live;
    private readonly SessionIndex _index = index;
    private readonly ILogger _logger = logger;

    /// <summary>What <see cref="WhenDestroyed"/> was given.</summary>
    private Action<SessionPath>? _destroyed;

    /// <summary>
    /// Sets what runs when a session has been deleted: the results of its calls go with it. Set
    /// once.
    /// </summary>
    public void WhenDestroyed(Action<SessionPath> destroyed) => Volatile.Write(ref _destroyed, destroyed);

    public async Task<ToolOutcome> DestroyAsync(CallerConnection connection, JsonObject? arguments)
    {
        var location = Resolve(Required(arguments, "directory"), "directory");

        // Read before anything is torn down: a missing reason has to be a refusal that changed
        // nothing.
        var why = Why(arguments, SessionToolSurface.Destroy);

        // Says nothing until the session is this call's to delete.
        using var mark = standing.MarkOf(location);

        LiveSession? live;
        string? origin = null;

        while (true)
        {
            // A session that another open client drives is refused. One whose client went is taken
            // over and destroyed, and one that is being let go is waited for, after which the path
            // below finds the folder free.
            var claimed = await claims.ClaimAsync(SessionToolSurface.Destroy, why, location, connection, cutTheCloseShort: true, origin, CancellationToken.None).ConfigureAwait(false);

            if (claimed.Refusal is { } refused)
            {
                return new ToolOutcome(refused, IsError: true);
            }

            (live, origin) = (claimed.Live, claimed.Origin);

            // Before the session is torn down, so that this refusal changes nothing. Only a folder that is
            // a session itself is looked through: any other is refused below, however large it is.
            if (File.Exists(location.DataFile)
                && await NestedSessions.InTheWayOfADestroyAsync(location, _index).ConfigureAwait(false) is { Inside: { Count: > 0 } inTheWay })
            {
                var others = SessionErrors.SessionsInTheWayOfADestroy(location.FullPath, inTheWay);

                if (live is not null)
                {
                    await SessionClaims.RecordTheRefusalAsync(live.Lock, live.Logger, SessionToolSurface.Destroy, why, others).ConfigureAwait(false);
                }

                return new ToolOutcome(others, IsError: true);
            }

            // Exactly the session that was claimed. When another call closed it or opened one while
            // the folder was looked through, this begins again.
            if (live is null ? !_live.ContainsKey(location.Key) : _live.TryRemove(new KeyValuePair<string, LiveSession>(location.Key, live)))
            {
                break;
            }
        }

        if (live is not null)
        {
            mark.Begin();

            // First, because the browser writes into the tree, and this process's own handles on
            // the guard and the record would keep them from being deleted. It is called by name for
            // the argument, which cuts a close in flight short: that close saves a profile this
            // call deletes. The disposal at the end of the scope does nothing more.
            await using (live)
            {
                await live.TearDownAsync(cutTheCloseShort: true).ConfigureAwait(false);
            }
        }

        // What keeps this tool, which deletes trees, off a folder that is no session. Asked before
        // the read, which cannot answer it: a folder with a record of the old format is a session,
        // but not one this build can open, and it must not delete a tree whose contents it cannot
        // recognise.
        if (SessionLayout.OldFormatRefusal(location) is { } notThisFormat)
        {
            return new ToolOutcome(
                $"{notThisFormat}\n\nI cannot clean this up -- remove the entire directory yourself.{(live is null ? string.Empty : ClosedBeforeTheRefusal)}",
                IsError: true);
        }

        var (refusal, taken) = await TakeToDestroyAsync(location, closedFirst: live is not null, origin).ConfigureAwait(false);

        if (taken is not { } held)
        {
            return new ToolOutcome(refusal, IsError: true);
        }

        var record = held.Record;

        held.ScopeTheCallersRecords();

        // Once more, now that nobody can take the folder: a session can have been made in it while its
        // browser closed.
        var (madeMeanwhile, size, noSessions) = await NestedSessions.InTheWayOfADestroyAsync(location, _index).ConfigureAwait(false);

        if (madeMeanwhile.Count > 0)
        {
            var others = SessionErrors.SessionsInTheWayOfADestroy(location.FullPath, madeMeanwhile) + (live is null ? string.Empty : ClosedBeforeTheRefusal);

            // It was open when the call named it, and its log is what says who closed its browser.
            if (live is not null)
            {
                await SessionClaims.RecordTheRefusalAsync(held, _logger, SessionToolSurface.Destroy, why, others).ConfigureAwait(false);
            }

            await held.DisposeAsync().ConfigureAwait(false);

            return new ToolOutcome(others, IsError: true);
        }

        mark.Begin();

        // Before the first file goes, so that a destroy that is cut off can be told of. One that
        // cannot be written stops nothing.
        try
        {
            await held.AppendLifecycleAsync(RecordFields.DestroyBegun, RecordText.Sanitise(why)).ConfigureAwait(false);
        }
        catch (SqliteException refused)
        {
            SessionLog.DestroyNotRecorded(_logger, location.FullPath, refused);
        }

        // The guard stays held until the delete is done. Let go here, a peer could take the folder
        // while the tree is being walked, launch a browser into the profile and have it removed
        // underneath.
        var failures = new List<string>();

        // A walk that goes on after a file it cannot delete, so that one file somebody holds open
        // does not leave half a tree. The guard and the record are still open here, so this pass
        // cannot remove them or the folder, and its failures are thrown away. The next pass tries
        // everything again, and the caller is told what that one could not remove.
        var cameMeanwhile = await RemoveButSessionsAsync(location, record, noSessions, []).ConfigureAwait(false);

        if (cameMeanwhile.Count > 0)
        {
            await held.DisposeAsync().ConfigureAwait(false);

            return StoppedAtASession(location, record, theRecordStands: true, why, size, cameMeanwhile);
        }

        // The guard is let go and deleted inside one hold of the folder's gate, so that no peer can
        // take the folder in between. Whether the record still stands is asked in there too,
        // because after it a record there can be a new session's.
        var theRecordStands = true;

        var deleted = await held.ReleaseAndDeleteAsync(async () =>
        {
            (theRecordStands, cameMeanwhile) = await RemoveWithItsRecordAsync(location, record, noSessions, failures, _environment.HeldRecordPatience).ConfigureAwait(false);

            // Inside the gate too: after it, a session here can be a new one, and then its entry in
            // the index and the results of its calls would go.
            if (!theRecordStands)
            {
                await _index.ForgetAsync(location).ConfigureAwait(false);
                Volatile.Read(ref _destroyed)?.Invoke(location);
            }

            mark.Dispose();
        }).ConfigureAwait(false);

        // Nothing is deleted without the gate, because whoever has it may be taking the folder. The
        // record still stands, so another destroy finishes this one.
        if (!deleted)
        {
            SessionToolLog.NotDestroyedWithoutTheGate(_logger, location.FullPath, LockScopes.PerDirectoryGate);

            return new ToolOutcome(
                $"Destroying the session at '{location.FullPath}' ({Megabytes(size)}) removed what it could. {WhatItWasFor(record)}\nYou said it was being destroyed because: {why}"
                + $"\n\nBUT the session is NOT destroyed yet: another BrowserAI was at the directory for the {LockScopes.PerDirectoryGate.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture)} s this call waited to delete the rest of it, so its record, '{SessionLayout.DataFileName}', is still there. Its browser is closed."
                + $"\nCall {SessionToolSurface.Destroy} on '{location.FullPath}' again: that call removes the rest. Until then {SessionToolSurface.List} still shows the session.",
                IsError: true);
        }

        if (cameMeanwhile.Count > 0)
        {
            return StoppedAtASession(location, record, theRecordStands, why, size, cameMeanwhile);
        }

        // A record that is still there is a session that is still there. Something had it open for
        // the whole wait, so the session keeps its entry in the index, and asking again finishes
        // the destroy.
        if (theRecordStands)
        {
            SessionToolLog.NotYetDestroyed(_logger, location.FullPath, _environment.HeldRecordPatience, failures.Count);

            return new ToolOutcome(
                $"Destroying the session at '{location.FullPath}' ({Megabytes(size)}) removed what it could. {WhatItWasFor(record)}\nYou said it was being destroyed because: {why}"
                + $"\n\nBUT {failures.Count.ToString(CultureInfo.InvariantCulture)} {SurvivorsHeading}\n"
                + Listing(failures)
                + $"\n\nThe session is NOT destroyed yet: its record, '{SessionLayout.DataFileName}', is still there, because something kept it open for the {_environment.HeldRecordPatience.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture)} s this call waited. A program that reads the record does that.{(record.IsEmpty ? $" '{SessionLayout.LockFileName}' was left with it, because the next call needs that." : string.Empty)} Its browser is closed, and everything else that is not listed above is gone."
                + $"\nCall {SessionToolSurface.Destroy} on '{location.FullPath}' again once no other program has the record open: that call removes the rest. Until then {SessionToolSurface.List} still shows the session.",
                IsError: true);
        }

        SessionToolLog.Destroyed(_logger, location.FullPath, failures.Count);

        var summary =
            $"Destroyed the session at '{location.FullPath}' ({Megabytes(size)}). {WhatItWasFor(record)}\nYou said it was being destroyed because: {why}";

        // An error, because a call that did only part of what it is named for must not look like
        // one that did all of it. An error invites a retry, and a retry would find no session and
        // be refused, so the text says that the session is gone and that the tool is not to be
        // called again. It is written here and not in SessionErrors because it is a report of work
        // done and no refusal.
        return failures.Count is 0
            ? new ToolOutcome(summary, IsError: false)
            : new ToolOutcome(
                $"{summary}\n\nBUT {failures.Count.ToString(CultureInfo.InvariantCulture)} {SurvivorsHeading}\n"
                + Listing(failures)
                + "\n\nThe session itself IS destroyed: its record is gone and BrowserAI's index has forgotten it, so what is listed above is residue on disk, not a session."
                + $"\nDo NOT call {SessionToolSurface.Destroy} on '{location.FullPath}' again -- there is no session there for it to destroy, and it will refuse."
                + "\nWhat is left is outside BrowserAI: wait for whatever still holds those files to exit and then delete them yourself, or leave them. Nothing in BrowserAI reads them again.",
                IsError: true);
    }

    /// <summary>
    /// The answer of a destroy that came to another session while it deleted. The record of the one that was to be
    /// destroyed goes last, so it nearly always still stands, and then another call finishes this one. It is gone when
    /// an earlier pass deleted it and only a file of SQLite's beside it would not go.
    /// </summary>
    private ToolOutcome StoppedAtASession(SessionPath location, SessionRecord record, bool theRecordStands, string why, long size, IReadOnlyList<string> others)
    {
        SessionToolLog.StoppedAtAnotherSession(_logger, location.FullPath, others.Count, theRecordStands);

        var what = $"the session at '{location.FullPath}' ({Megabytes(size)})";
        var asked = $"{WhatItWasFor(record)}\nYou said it was being destroyed because: {why}\n\n";
        var found = $"{NestedSessions.Counted(others.Count)} in its folder, which came there while this call was at work, and stayed as {(others.Count is 1 ? "it is" : "they are")}:\n{NestedSessions.Listed(others)}\n";

        return new ToolOutcome(
            theRecordStands
                ? $"Destroying {what} removed what it could and stopped. {asked}The session is NOT destroyed yet: {found}"
                    + $"The record of the session itself, '{SessionLayout.DataFileName}', is still there too. Its browser is closed, and the rest of what the folder held is gone as far as it could be deleted."
                    + $"\nCall {SessionToolSurface.Destroy} on each session in the list first when it may go as well, or have the person move its folder out of this one. Then call {SessionToolSurface.Destroy} on '{location.FullPath}' again: that call removes the rest. Until then {SessionToolSurface.List} still shows the session."
                : $"Destroyed {what}. {asked}BUT its folder is still there: {found}"
                    + $"The session itself IS destroyed: its record is gone and BrowserAI's index has forgotten it. Do NOT call {SessionToolSurface.Destroy} on '{location.FullPath}' again, and do not delete that folder: what is in the list would go with it.",
            IsError: true);
    }

    /// <summary>
    /// Deletes everything in the folder but another session, and the folder's own files only when there is none.
    /// </summary>
    /// <remarks>
    /// The folder was looked through before, and the delete can wait after that for whoever reads the record. A
    /// person can move a session into the folder meanwhile, so each folder is asked about again at the moment the
    /// delete comes to it.
    /// </remarks>
    /// <param name="location">The session directory.</param>
    /// <param name="record">What was read from it when it was taken.</param>
    /// <param name="noSessions">The folders that look like a session and were found to be none.</param>
    /// <param name="failures">What could not be removed.</param>
    /// <returns>The sessions that were left.</returns>
    private static Task<IReadOnlyList<string>> RemoveButSessionsAsync(SessionPath location, SessionRecord record, IReadOnlySet<string> noSessions, List<string> failures) =>
        FileSystemThread.RunAsync<IReadOnlyList<string>>(() =>
        {
            var left = new List<string>();

            _ = TreeDelete.RemoveAroundHere(location.FullPath, failures, path =>
            {
                // A record in which nothing was recorded can only be taken with the guard beside it, so while
                // that record would not go, the next destroy needs the guard. Where a volume lists the guard
                // first, the next pass takes it.
                if (string.Equals(path, location.LockFile, StringComparison.OrdinalIgnoreCase))
                {
                    return record.IsEmpty && File.Exists(location.DataFile);
                }

                if (noSessions.Contains(path) || !NestedSessions.MayBeOne(path))
                {
                    return false;
                }

                left.Add(path);
                return true;
            });

            return left;
        });

    /// <summary>
    /// Takes a session's folder so that it can be deleted: by writing this process into it where
    /// that can be done, and as it stands where the volume has no room for the write.
    /// </summary>
    /// <remarks>
    /// <para>
    /// On a full volume the record cannot be read, because SQLite makes a file of 32 KB beside it,
    /// and the holder cannot be written. Without the second way, the one tool that frees the room
    /// would refuse. <see cref="SessionLock.TryTakeWithoutWritingAsync"/> says why that is safe.
    /// </para>
    /// <para>
    /// The first read does not wait, because a full volume answers with the same code as a holder
    /// that is just ending. The read that waits comes when the take without a write was refused
    /// too.
    /// </para>
    /// </remarks>
    /// <param name="location">The canonicalised session directory.</param>
    /// <param name="closedFirst">
    /// Whether this call already closed the session, which a refusal then says.
    /// </param>
    /// <param name="origin">
    /// Which session the call means, from the moment it came, or <c>null</c> when none was open
    /// here. Then the first look at the record says it. Another session that stands in the folder
    /// by the time it can be taken is never deleted.
    /// </param>
    /// <returns>Why it could not be taken, or the lock.</returns>
    private async Task<(string Refusal, SessionLock? Taken)> TakeToDestroyAsync(SessionPath location, bool closedFirst, string? origin)
    {
        var closed = closedFirst ? ClosedBeforeTheRefusal : string.Empty;
        FoundRecord found;

        try
        {
            found = await SessionLock.LookForRecordAsync(location, TimeSpan.Zero).ConfigureAwait(false);
        }
        catch (SessionRecordException)
        {
            var asItStands = await SessionLock.TryTakeWithoutWritingAsync(location, _logger, origin).ConfigureAwait(false);

            if (asItStands.Acquired is { } unwritten)
            {
                return (string.Empty, unwritten);
            }

            try
            {
                found = await SessionLock.LookForRecordAsync(location).ConfigureAwait(false);
            }
            catch (SessionRecordException failure)
            {
                return (failure.Message + closed, null);
            }
        }

        if (found.Record is not { } record)
        {
            // An init that was cut off leaves its lock file and a store with nothing in it. That is taken as it
            // stands, and a folder without BrowserAI's own lock file is not. An init that finishes meanwhile
            // has made a session, which this call did not mean.
            var started = found.FileIsThere && File.Exists(location.LockFile)
                ? await SessionLock.TryTakeWithoutWritingAsync(location, _logger, origin ?? string.Empty).ConfigureAwait(false)
                : null;

            if (started?.Acquired is { } unrecorded)
            {
                return (string.Empty, unrecorded);
            }

            return (started is null
                ? found.WhyNone(
                    location,
                    "it was not destroyed",
                    $"'{location.FullPath}' has no '{SessionLayout.DataFileName}', so it is not a BrowserAI session and {SessionToolSurface.Destroy} will not touch it. "
                    + $"This refusal is what makes the tool safe: it deletes session directories and nothing else.{(closedFirst ? string.Empty : " Nothing was changed.")}") + closed
                : $"'{location.FullPath}' was not destroyed: nothing is recorded in its '{SessionLayout.DataFileName}'. {started.Message}{closed}", null);
        }

        var taken = await SessionLock.TryAcquireAsync(
            location,
            // Without an entry, which would go into a file that is about to be deleted. The reason
            // is in the answer, and in the `destroyBegun` statement for a destroy that is cut off.
            new SessionLockRequest { Browser = record.Browser, Purpose = null, Origin = origin ?? record.Origin },
            _logger).ConfigureAwait(false);

        // The one outcome that a refused write has.
        if (taken.Outcome is SessionLockOutcome.Unreadable
            && await SessionLock.TryTakeWithoutWritingAsync(location, _logger, origin ?? record.Origin).ConfigureAwait(false) is { Acquired: { } held })
        {
            return (string.Empty, held);
        }

        return ($"'{location.FullPath}' was not destroyed. {taken.Message}{closed}", taken.Acquired);
    }

    /// <summary>
    /// The last pass of a destroy, made again for as long as something has one of BrowserAI's own
    /// files in the session open.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A look takes no lock, and SQLite opens the record and the two files beside it without
    /// sharing their deletion. While somebody reads the record, which takes milliseconds, Windows
    /// refuses to delete the three. A look that writes while the record is being deleted also makes
    /// the two files again, and SQLite removes them when that look closes. See
    /// internals/facts/windows.md.
    /// </para>
    /// <para>
    /// Only BrowserAI's own files are waited for. Nothing says when a browser lets go of its
    /// profile, and without the record what is left is no session, so a file of the browser's that
    /// will not go is named in the answer after one pass.
    /// </para>
    /// </remarks>
    /// <param name="location">
    /// The session directory, which the caller has let go of inside its gate.
    /// </param>
    /// <param name="record">What was read from it when it was taken.</param>
    /// <param name="noSessions">The folders that look like a session and were found to be none.</param>
    /// <param name="failures">What the last of the passes could not remove.</param>
    /// <param name="patience">How long to go on.</param>
    /// <returns>Whether the session's record is still there, and the other sessions that the last pass came to and left.</returns>
    private static async Task<(bool RecordStands, IReadOnlyList<string> OtherSessions)> RemoveWithItsRecordAsync(
        SessionPath location,
        SessionRecord record,
        IReadOnlySet<string> noSessions,
        List<string> failures,
        TimeSpan patience)
    {
        string[] ours = [SessionLayout.LockFileName, SessionLayout.DataFileName, .. SessionLayout.DataCompanionFileNames];

        var clock = Stopwatch.StartNew();
        var delay = SessionTimes.RenameRetryFirstDelayMilliseconds;

        while (true)
        {
            failures.Clear();

            var others = await RemoveButSessionsAsync(location, record, noSessions, failures).ConfigureAwait(false);

            if (others.Count > 0 || !ours.Any(name => File.Exists(Path.Combine(location.FullPath, name))) || clock.Elapsed >= patience)
            {
                return (File.Exists(location.DataFile), others);
            }

            await Task.Delay(delay).ConfigureAwait(false);
            delay = Math.Min(delay * 2, SessionTimes.RenameRetryLongestDelayMilliseconds);
        }
    }

    /// <summary>The purpose of a session that is gone, or why it had none.</summary>
    private static string WhatItWasFor(SessionRecord record) =>
        record.IsEmpty
            ? $"Its {SessionToolSurface.Init} had been cut off before anything was recorded."
            : $"Its purpose was: {RecordText.OneLine(record.Purpose)}";
}
