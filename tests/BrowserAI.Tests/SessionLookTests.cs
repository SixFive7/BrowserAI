// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.AccessControl;
using System.Text.Json.Nodes;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// A session's record shows every look into it: who called <c>browserai_catch_up</c>, when, why, what the
/// call read, and who had the session open at that moment.
/// </summary>
internal sealed class SessionLookTests
{
    /// <summary>
    /// Two first looks at a record of BrowserAI 2.0.0 both find no column for who looked. One makes it, and the
    /// other, which waited for the first, has to ask again before it makes one too.
    /// </summary>
    /// <remarks>
    /// The first writer is held between its two statements until the second has seen that the column is missing.
    /// Without that signal a second look that began late would find the column and never ask again.
    /// </remarks>
    [Test]
    public async Task ALookThatWaitedForAnotherOneToMakeThePlaceUsesIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("look-column-made-meanwhile");
        var data = Path.Combine(scratch.Path, SessionLayout.DataFileName);

        await (await SessionStore.OpenForWritingAsync(data)).CloseAsync();

        using var first = SqliteDatabase.OpenForWriting(data);

        first.Execute("DROP TABLE log;");
        first.Execute(LogTableOfVersion2);

        await using var store = await SessionStore.OpenForWritingAsync(data);

        first.Execute("BEGIN IMMEDIATE;");
        first.Execute("ALTER TABLE log ADD COLUMN look TEXT;");

        var missing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var look = new StoredLook(
            "2026-12-28T10:00:00.0000000Z", "looking a moment later", SessionStore.Successful, "2026-12-28T10:00:01.0000000Z", null, "{\"by\":\"Codex\"}");
        var second = store.RunAsync(opened => opened.AppendLook(look, between: missing.SetResult));

        // The second look ends first only when it fails, and its own words then say why.
        if (await Task.WhenAny(missing.Task, second).WaitAsync(TestDefaults.InProcessHang) == second)
        {
            await second;
        }

        await Assert.That(missing.Task.IsCompletedSuccessfully).IsTrue()
            .Because("the second look asks for the column while the first one has not made it yet");

        first.Execute("COMMIT;");
        await second;

        var log = await store.RunAsync(opened => opened.Log());

        await Assert.That(log.Count).IsEqualTo(1);
        await Assert.That(log[0].Look).IsEqualTo("{\"by\":\"Codex\"}");
    }

    [Test]
    public async Task ARowForARecordThatIsGoneMakesNoNewOne()
    {
        using var scratch = await ScratchDirectory.CreateAsync("look-record-gone");
        var gone = Path.Combine(scratch.Path, SessionLayout.DataFileName);
        var look = new StoredLook("2026-12-28T10:00:00.0000000Z", "reading it while it was removed", SessionStore.Successful, "2026-12-28T10:00:01.0000000Z", null, "{}");

        _ = await Assert.That(async () => await SessionStore.RecordLookAsync(gone, look, origin: string.Empty)).Throws<SqliteException>();
        await Assert.That(Directory.EnumerateFileSystemEntries(scratch.Path)).IsEmpty();
    }

    /// <summary>
    /// A call can be written into the log while a look reads it. The page ends where the count of the answer ends, or
    /// its heading would name an entry past its own total.
    /// </summary>
    [Test]
    public async Task AnEntryWrittenDuringTheLookIsOnNoPageOfItsAnswer()
    {
        using var scratch = await ScratchDirectory.CreateAsync("look-beside-a-call");
        var path = SessionPath.For(Path.Combine(scratch.Path, "in-use"));

        SessionFolders.Create(path);

        await using var held = (await SessionLock.TryAcquireAsync(
            path,
            new SessionLockRequest { Browser = ProvisionedBrowsers.Chromium, Purpose = "a session that is used while it is read" },
            NullLogger.Instance)).Acquired!;

        for (var call = 0; call < 3; call++)
        {
            _ = await held.AppendAsync("browser_snapshot", "a call");
        }

        // The answer counted two, and the third came after that.
        await Assert.That((await CatchUpTool.PageOfAsync(path, held.Record.Origin, skip: 1, page: 2, total: 2)).Count).IsEqualTo(1);
        await Assert.That((await CatchUpTool.PageOfAsync(path, held.Record.Origin, skip: 1, page: 2, total: 3)).Count).IsEqualTo(2);
    }

    /// <summary>
    /// A look reads a session in several steps. When the session is deleted between two of them and another is
    /// made in its folder, the second one's log is not shown as the first one's, and it gets no row about a look
    /// that nobody took at it.
    /// </summary>
    [Test]
    public async Task ALookAtASessionThatWasReplacedMeanwhileReadsAndWritesNothingOfTheNewOne()
    {
        using var scratch = await ScratchDirectory.CreateAsync("look-at-a-replaced-session");
        var path = SessionPath.For(Path.Combine(scratch.Path, "one-folder"));
        var first = await originOfANewSessionAsync("the first session");

        await Assert.That(ScratchDirectory.RemoveTree(path.FullPath)).IsEmpty();

        var second = await originOfANewSessionAsync("the second session");
        var before = await RecordedSession.LogOfAsync(path.FullPath);
        var look = new StoredLook("2026-12-29T10:00:00.0000000Z", "reading the first one", SessionStore.Successful, "2026-12-29T10:00:01.0000000Z", null, "{}");

        await Assert.That(await SessionStore.RecordLookAsync(path.DataFile, look, first)).IsFalse();
        await Assert.That((await RecordedSession.LogOfAsync(path.FullPath)).Count).IsEqualTo(before.Count);

        var refused = await Assert.That(async () => await CatchUpTool.PageOfAsync(path, first, skip: 0, page: 1)).Throws<SessionToolException>();

        await Assert.That(refused!.Message).IsEqualTo(
            $"The session at '{path.FullPath}' was removed while this call was reading it: another '{SessionLayout.DataFileName}' has been made in the same directory since. Call {SessionToolSurface.CatchUp} again to read that one.");

        // The control: whoever began with the second one reads it, and leaves its row.
        await Assert.That((await CatchUpTool.PageOfAsync(path, second, skip: 0, page: 1)).Count).IsEqualTo(1);
        await Assert.That(await SessionStore.RecordLookAsync(path.DataFile, look, second)).IsTrue();
        await Assert.That((await RecordedSession.LogOfAsync(path.FullPath)).Count).IsEqualTo(before.Count + 1);

        async Task<string> originOfANewSessionAsync(string purpose)
        {
            SessionFolders.Create(path);

            var opened = await SessionLock.TryAcquireAsync(
                path,
                new SessionLockRequest { Browser = "chromium", Purpose = purpose, Entry = new SessionCall(SessionToolSurface.Init, purpose) },
                NullLogger.Instance);

            await opened.Acquired!.DisposeAsync();

            return opened.Acquired.Record.Origin;
        }
    }

    /// <summary>
    /// The record that took the place of the one a look was reading can hold nothing, when its <c>init</c> was cut off. A
    /// look says that it is there, and not that it is a session.
    /// </summary>
    [Test]
    public async Task ALookWhoseSessionGaveWayToARecordWithNothingInItCallsThatNoSession()
    {
        using var scratch = await ScratchDirectory.CreateAsync("look-at-an-empty-record");
        var path = SessionPath.For(scratch.Path);

        await (await SessionStore.OpenForWritingAsync(path.DataFile)).CloseAsync();

        var refused = await Assert.That(async () => await CatchUpTool.PageOfAsync(path, "the session that was there", skip: 0, page: 1)).Throws<SessionToolException>();

        await Assert.That(refused!.Message).IsEqualTo(
            $"The session at '{path.FullPath}' was removed while this call was reading it: another '{SessionLayout.DataFileName}' has been made in the same directory since. Call {SessionToolSurface.CatchUp} again to read that one.");
    }

    /// <summary>
    /// The question whether a record keeps looks and the rows that follow it are one read. Somebody else's look
    /// can add the column and its row in between, and that row was then read as a look by nobody.
    /// </summary>
    [Test]
    public async Task ALookThatIsWrittenWhileTheLogIsReadIsReadWholeOrNotAtAll()
    {
        using var scratch = await ScratchDirectory.CreateAsync("look-while-reading");
        var data = Path.Combine(scratch.Path, SessionLayout.DataFileName);

        await (await SessionStore.OpenForWritingAsync(data)).CloseAsync();

        using (var version2 = SqliteDatabase.OpenForWriting(data))
        {
            version2.Execute("DROP TABLE log;");
            version2.Execute(LogTableOfVersion2);
            AppendAsVersion2(version2, "browser_navigate", "a call version 2 forwarded");
        }

        await using var reader = await SessionStore.OpenForReadingAsync(data);

        var read = await reader.RunAsync(opened => opened.Log(between: () =>
        {
            using var writer = SqliteDatabase.OpenForWriting(data);

            writer.Execute("ALTER TABLE log ADD COLUMN look TEXT;");
            writer.Execute("INSERT INTO log (at, tool, why, outcome, look) VALUES ('2026-12-29T10:00:00.0000000Z', 'browserai_catch_up', 'a look in between', 'successful', '{\"by\":\"Codex\"}');");
        }));

        await Assert.That(string.Join(", ", read.Select(static row => $"{row.Tool} {row.Look}"))).IsEqualTo("browser_navigate ");
        await Assert.That((await reader.LogAsync())[^1].Look).IsEqualTo("{\"by\":\"Codex\"}");
    }

    private static string ProbePath { get; } = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");

    /// <summary>The folder of the chat that opens a session.</summary>
    private const string OpenersFolder = @"C:\Source\BrowserAI";

    /// <summary>The folder of the chat that only looks.</summary>
    private const string LookersFolder = @"C:\Source\OutlookAI";

    /// <summary>
    /// The <c>log</c> table as BrowserAI 2.0.0 creates it, from
    /// <c>git show v2.0.0:src/BrowserAI/Storage/SessionStore.cs</c>.
    /// </summary>
    private const string LogTableOfVersion2 =
        """
        CREATE TABLE IF NOT EXISTS log (
            id         INTEGER PRIMARY KEY,
            at         TEXT NOT NULL,
            tool       TEXT NOT NULL,
            why        TEXT NOT NULL,
            outcome    TEXT NOT NULL,
            settled_at TEXT,
            failure    BLOB
        );
        """;

    [Test]
    public async Task EveryLookAtAnOpenSessionSaysWhoLookedAndWhoHadItOpen()
    {
        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var opener = await rig.ConnectAsync(KnownClients.ClaudeCode, folder: OpenersFolder);
        var looker = await rig.ConnectAsync(KnownClients.Codex, folder: LookersFolder);
        var directory = await OpenAsync(opener, sessions, "looked-at-while-open");

        // Rows 1 and 2: the init, and a call that brings the browser up, so that the session is kept when
        // its chat goes.
        _ = await NavigateOkAsync(opener.Client, directory);

        _ = await RecordedLookAsync(rig, opener, directory, "the opener reading its own session back");
        _ = await RecordedLookAsync(rig, looker, directory, "another chat reading along");
        await opener.EndAsync();
        _ = await RecordedLookAsync(rig, looker, directory, "reading a session whose chat has gone");

        var text = TextOf(await LookAsync(looker, directory, "the suite reading the looks back"));

        await Assert.That(RowOf(text, 3)).IsEqualTo(
            "LOOKED AT by Claude Code in BrowserAI, the chat that had it open (page 1, entries 1 to 2) | why: the opener reading its own session back");
        await Assert.That(RowOf(text, 4)).IsEqualTo(
            "LOOKED AT by Codex in OutlookAI while another chat, Claude Code in BrowserAI, had it open (page 1, entries 1 to 3) | why: another chat reading along");
        await Assert.That(RowOf(text, 5)).IsEqualTo(
            "LOOKED AT by Codex in OutlookAI while it was open with no chat using it (page 1, entries 1 to 4) | why: reading a session whose chat has gone");

        // The page explains those lines once, and an answer never lists its own look.
        await Assert.That(text.Split("LOOKED AT marks").Length - 1).IsEqualTo(1);
        await Assert.That(text).DoesNotContain("the suite reading the looks back");
        await Assert.That(text).Contains("page 1 of 1, entries 1-5 of 5");
    }

    [Test]
    public async Task ALookAtAClosedSessionIsInItsRecordAndCountsAsNoUseOfIt()
    {
        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var directory = await ClosedSessionAsync(rig, sessions, "looked-at-while-closed");
        var path = SessionPath.For(directory);
        var looker = await rig.ConnectAsync(KnownClients.Codex, folder: LookersFolder);

        var before = (await SessionLock.ReadRecordAsync(path))!;
        var listedBefore = LastUsedIn(TextOf(await ListAsync(looker, sessions.Root)));

        var first = await LookAsync(looker, directory, "finding out what was left open here");

        // Listed before the record is read again, because a read makes the log's index file beside it.
        var files = Directory.EnumerateFiles(directory).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray();

        var after = (await SessionLock.ReadRecordAsync(path))!;
        var second = TextOf(await LookAsync(looker, directory, "the suite reading the look back"));

        await Assert.That((bool?)first["isError"]).IsNotEqualTo(true).Because(TextOf(first));
        await Assert.That(TextOf(first)).DoesNotContain("LOOKED AT");
        await Assert.That(RowOf(second, before.LogLength + 1)).IsEqualTo(
            $"LOOKED AT by Codex in OutlookAI while it was closed (page 1, entries 1 to {before.LogLength}) | why: finding out what was left open here");
        await Assert.That(after.LogLength).IsEqualTo(before.LogLength + 1);

        await Assert.That(after.LastUsed).IsEqualTo(before.LastUsed);
        await Assert.That(after.LastClose).IsEqualTo(before.LastClose);
        await Assert.That(after.LastClose).IsNotNull();
        await Assert.That(after.PurposeHistory.Count).IsEqualTo(before.PurposeHistory.Count);
        await Assert.That(after.BrowserAiVersionHistory.Count).IsEqualTo(before.BrowserAiVersionHistory.Count);
        await Assert.That(after.HolderHistory.Count).IsEqualTo(before.HolderHistory.Count);
        await Assert.That(LastUsedIn(TextOf(await ListAsync(looker, sessions.Root)))).IsEqualTo(listedBefore);
        await Assert.That(string.Join(", ", files)).IsEqualTo($"{SessionLayout.DataFileName}, {SessionLayout.LockFileName}");
    }

    /// <summary>This BrowserAI still holds the directory for the chat that closed the session.</summary>
    [Test]
    public async Task ASessionItsOwnChatClosedIsLookedAtAsAClosedOne()
    {
        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var opener = await rig.ConnectAsync(KnownClients.ClaudeCode, folder: OpenersFolder);
        var looker = await rig.ConnectAsync(KnownClients.Codex, folder: LookersFolder);
        var directory = await OpenAsync(opener, sessions, "closed-by-its-chat");

        var closed = await opener.CallAsync(SessionToolSurface.Close, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite closing its browser and staying connected",
        });

        await Assert.That((bool?)closed["isError"]).IsNotEqualTo(true).Because(TextOf(closed));

        _ = await RecordedLookAsync(rig, looker, directory, "reading a session its chat has closed");

        var text = TextOf(await RecordedLookAsync(rig, looker, directory, "the suite reading the look back"));
        var row = (await RecordedSession.LogOfAsync(directory)).Count - 1;

        await Assert.That(RowOf(text, row)).IsEqualTo(
            $"LOOKED AT by Codex in OutlookAI while it was closed (page 1, entries 1 to {row - 1}) | why: reading a session its chat has closed");
    }

    /// <summary>
    /// SQLite numbers rows for each connection, so a row that a second writer adds must not become the one that
    /// the holder's answer settles.
    /// </summary>
    [Test]
    public async Task ALookAtASessionAnotherBrowserAiHasOpenIsWrittenBesideWhatItsHolderWrites()
    {
        using var scratch = await ScratchDirectory.CreateAsync("look-beside-a-holder");
        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var looker = await rig.ConnectAsync(KnownClients.Codex, folder: LookersFolder);
        var directory = Path.Combine(scratch.Path, "held-by-a-process");
        var ready = Path.Combine(scratch.Path, "held.json");

        _ = Directory.CreateDirectory(directory);

        using var scope = new JobObjectScope();

        _ = await scope.LaunchAsync(ProbePath, AppContext.BaseDirectory, "session-hold", directory, ready, "reading the customer portal");

        await Assert.That((bool)(await ProbeReport.ReadAsync(ready, TestDefaults.ProcessHang))["taken"]!).IsTrue();

        _ = await RecordedLookAsync(rig, looker, directory, "looking at a session another copy has open");

        var text = TextOf(await LookAsync(looker, directory, "the suite reading the look back"));

        await Assert.That(RowOf(text, 1)).IsEqualTo(
            "LOOKED AT by Codex in OutlookAI while another copy of BrowserAI had it open (page 1, no entries) | why: looking at a session another copy has open");

        // The holder's next call, with somebody else's row behind its last one.
        await using var otherSessions = await NewSessionsAsync();
        await using var other = await SessionHostRig.StartAsync(otherSessions);

        var opener = await other.ConnectAsync(KnownClients.ClaudeCode, folder: OpenersFolder);
        var shared = await OpenAsync(opener, otherSessions, "written-by-two");

        _ = await RecordedLookAsync(rig, looker, shared, "a row between two of the holder's");
        _ = await NavigateOkAsync(opener.Client, shared);

        // The answer goes out before its row is settled.
        _ = await RecordedSession.SettledRowAsync(shared, "browser_navigate");

        var log = await RecordedSession.LogOfAsync(shared);

        await Assert.That(string.Join(", ", log.Select(row => $"{row.Tool} {row.Outcome}"))).IsEqualTo(
            $"{SessionToolSurface.Init} successful, {SessionToolSurface.CatchUp} successful, browser_navigate successful");
        await Assert.That(log[1].Why).IsEqualTo("a row between two of the holder's");
    }

    [Test]
    public async Task ALookThatCannotBeRecordedIsAnsweredAndTheLogSaysWhy()
    {
        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var looker = await rig.ConnectAsync(KnownClients.Codex, folder: LookersFolder);

        var readOnly = await ClosedSessionAsync(rig, sessions, "read-only-record");
        var readOnlyData = SessionPath.For(readOnly).DataFile;
        var rows = (await RecordedSession.LogOfAsync(readOnly)).Count;

        File.SetAttributes(readOnlyData, FileAttributes.ReadOnly);

        try
        {
            var answered = await LookAsync(looker, readOnly, "looking at a record that may only be read");

            await Assert.That((bool?)answered["isError"]).IsNotEqualTo(true).Because(TextOf(answered));
            await Assert.That(TextOf(answered)).Contains("WHAT WAS DONE HERE");
            await Assert.That((await RecordedSession.LogOfAsync(readOnly)).Count).IsEqualTo(rows);
        }
        finally
        {
            File.SetAttributes(readOnlyData, FileAttributes.Normal);
        }

        await AssertLoggedAsync(rig, "looking at a record that may only be read", readOnly);

        // Locked for longer than a look waits.
        var locked = await ClosedSessionAsync(rig, sessions, "locked-record");

        using (var writer = SqliteDatabase.OpenForWriting(SessionPath.For(locked).DataFile))
        {
            writer.Execute("BEGIN IMMEDIATE;");

            var answered = await LookAsync(looker, locked, "looking at a record another program has locked")
                .WaitAsync(TestDefaults.InProcessHang);

            await Assert.That((bool?)answered["isError"]).IsNotEqualTo(true).Because(TextOf(answered));

            writer.Execute("ROLLBACK;");
        }

        await AssertLoggedAsync(rig, "looking at a record another program has locked", locked);

        // Written by a later BrowserAI: refused, and the why is kept.
        var later = await ClosedSessionAsync(rig, sessions, "record-of-a-later-shape");

        using (var writer = SqliteDatabase.OpenForWriting(SessionPath.For(later).DataFile))
        {
            writer.Execute("PRAGMA user_version = 9999;");
        }

        var refused = await LookAsync(looker, later, "looking at a record of a later shape");

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused)).Contains("9999");
        await AssertLoggedAsync(rig, "looking at a record of a later shape", later);
    }

    /// <summary>
    /// BrowserAI 2.0.0 names every column it reads and writes, and refuses a <c>user_version</c> other than 1. So
    /// a new column does not disturb it, and a new version would lock it out. Its statements are copied from
    /// <c>git show v2.0.0:src/BrowserAI/Storage/SessionStore.cs</c>.
    /// </summary>
    [Test]
    public async Task ARecordOfVersion2GetsTheRowsAndVersion2CanStillUseIt()
    {
        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var looker = await rig.ConnectAsync(KnownClients.Codex, folder: LookersFolder);
        var directory = await ClosedSessionAsync(rig, sessions, "made-by-version-2");
        var data = SessionPath.For(directory).DataFile;

        using (var version2 = SqliteDatabase.OpenForWriting(data))
        {
            version2.Execute("DROP TABLE log;");
            version2.Execute(LogTableOfVersion2);
            AppendAsVersion2(version2, "browser_navigate", "a call version 2 forwarded");
            AppendAsVersion2(version2, SessionToolSurface.CatchUp, "a look version 2 recorded");
        }

        _ = await LookAsync(looker, directory, "a look at a record version 2 made");

        var text = TextOf(await LookAsync(looker, directory, "the suite reading the looks back"));

        await Assert.That(RowOf(text, 2)).IsEqualTo("LOOKED AT; who looked was not recorded | why: a look version 2 recorded");
        await Assert.That(RowOf(text, 3)).IsEqualTo(
            "LOOKED AT by Codex in OutlookAI while it was closed (page 1, entries 1 to 2) | why: a look at a record version 2 made");

        using (var version2 = SqliteDatabase.OpenForWriting(data))
        {
            await Assert.That(version2.QueryInt64("PRAGMA user_version;")).IsEqualTo(1);

            AppendAsVersion2(version2, "browser_snapshot", "a call version 2 made afterwards");

            using (var settle = version2.Prepare("UPDATE log SET outcome = ?, settled_at = ?, failure = ? WHERE id = ?;"))
            {
                settle.BindText(1, "successful").BindText(2, "2026-12-28T12:00:01.0000000+01:00").BindBlob(3, null).BindInt64(4, version2.LastInsertRowId).Run();
            }

            await Assert.That(version2.Changes).IsEqualTo(1);
            await Assert.That(version2.QueryInt64("SELECT COUNT(*) FROM log;")).IsEqualTo(5);
            await Assert.That(version2.Query("SELECT at FROM log ORDER BY id DESC LIMIT 1;").Single()).IsEqualTo("2026-12-28T12:00:00.0000000+01:00");

            var read = new List<string?>();

            using (var select = version2.Prepare("SELECT id, at, tool, why, outcome, settled_at, failure FROM log ORDER BY id LIMIT ? OFFSET ?;"))
            {
                _ = select.BindInt64(1, 100).BindInt64(2, 0);

                while (select.Step())
                {
                    read.Add(select.TextAt(3));
                }
            }

            await Assert.That(string.Join(" | ", read)).IsEqualTo(
                "a call version 2 forwarded | a look version 2 recorded | a look at a record version 2 made | the suite reading the looks back | a call version 2 made afterwards");
        }
    }

    /// <summary>
    /// The record starts in the shape that 2.0.0 made, so the looks also race to add the column. A look that another
    /// writer keeps waiting for too long is answered without its row, and looks again once it is alone.
    /// </summary>
    /// <remarks>One that could not open the record in its time for that looks again as well: see <see cref="TimedLookAsync"/>.</remarks>
    [Test]
    public async Task LooksAtTheSameMomentEachLeaveTheirOwnRow()
    {
        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);
        await using var otherSessions = await NewSessionsAsync();
        await using var other = await SessionHostRig.StartAsync(otherSessions);

        var directory = await ClosedSessionAsync(rig, sessions, "looked-at-by-many");
        var data = SessionPath.For(directory).DataFile;

        using (var version2 = SqliteDatabase.OpenForWriting(data))
        {
            version2.Execute("DROP TABLE log;");
            version2.Execute(LogTableOfVersion2);
        }

        HostConnection[] lookers =
        [
            await rig.ConnectAsync(KnownClients.Codex, folder: LookersFolder),
            await rig.ConnectAsync(KnownClients.ClaudeCode, folder: OpenersFolder),
            await other.ConnectAsync(KnownClients.Codex, folder: LookersFolder),
            await other.ConnectAsync(KnownClients.ClaudeCode, folder: OpenersFolder),
        ];

        // Four chats at once, each with one look after another: a connection of the rig carries one call
        // at a time.
        var whys = Enumerable.Range(1, 16).Select(number => $"look number {number} of sixteen").ToArray();
        var took = new ConcurrentDictionary<string, TimeSpan>(StringComparer.Ordinal);
        var refusals = await Task.WhenAll(lookers.Select(async (looker, chat) =>
        {
            var refused = new List<string>();

            foreach (var why in whys.Where((_, index) => index % lookers.Length == chat))
            {
                var answer = await TimedLookAsync(looker, directory, why, took);

                if ((bool?)answer["isError"] is true)
                {
                    refused.Add(TextOf(answer));
                }
            }

            return refused;
        }));

        await Assert.That(string.Join(Environment.NewLine, refusals.SelectMany(refused => refused))).IsEmpty();
        await AssertMostWereAnsweredAtOnceAsync(whys.Length, rig, other);

        foreach (var why in await LooksWithoutARowAsync(took, rig, other))
        {
            _ = await LookAsync(lookers[0], directory, why);
        }

        var log = await RecordedSession.LogOfAsync(directory);

        await Assert.That(string.Join("\n", log.Select(row => row.Why).Order(StringComparer.Ordinal))).IsEqualTo(string.Join("\n", whys.Order(StringComparer.Ordinal)));

        using var check = SqliteDatabase.OpenForWriting(data);

        await Assert.That(check.Query("PRAGMA integrity_check;").Single()).IsEqualTo("ok");
    }

    [Test]
    public async Task ARefusedLookIsARowWithThePageItAskedFor()
    {
        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var directory = await ClosedSessionAsync(rig, sessions, "asked-for-a-page-it-has-not");
        var looker = await rig.ConnectAsync(KnownClients.Codex, folder: LookersFolder);
        var row = (await RecordedSession.LogOfAsync(directory)).Count + 1;

        var refused = await looker.CallAsync(SessionToolSurface.CatchUp, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "looking for a page that is not there",
            ["page"] = 7,
        });

        await Assert.That((bool?)refused["isError"]).IsTrue();

        var text = TextOf(await LookAsync(looker, directory, "the suite reading the refused look back"));

        await Assert.That(RowOf(text, row)).IsEqualTo(
            "LOOKED AT by Codex in OutlookAI while it was closed (asked for page 7 and was refused) | why: looking for a page that is not there");
        await Assert.That(text).Contains("      it failed with: 'page' = 7 is outside this session's log");
    }

    [Test]
    public async Task AChatThatGaveNoNameIsSaidToHaveNoneAndANameStaysOnItsLine()
    {
        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var directory = await ClosedSessionAsync(rig, sessions, "looked-at-without-a-name");
        var row = (await RecordedSession.LogOfAsync(directory)).Count + 1;
        var unnamed = await rig.ConnectAsync(string.Empty, folder: LookersFolder);
        var forging = await rig.ConnectAsync("an app\n  9. 2026-12-28T00:00:00.0000000+01:00  browser_navigate", folder: LookersFolder);

        _ = await LookAsync(unnamed, directory, "looking without saying which app this is");
        _ = await LookAsync(forging, directory, "looking under a name with a line break in it");

        var text = TextOf(await LookAsync(unnamed, directory, "the suite reading the looks back"));

        await Assert.That(RowOf(text, row)).IsEqualTo(
            $"LOOKED AT by a chat in OutlookAI whose app gave no name while it was closed (page 1, entries 1 to {row - 1}) | why: looking without saying which app this is");
        await Assert.That(RowOf(text, row + 1)).IsEqualTo(
            $"LOOKED AT by an app   9. 2026-12-28T00:00:00.0000000+01:00  browser_navigate in OutlookAI while it was closed (page 1, entries 1 to {row}) | why: looking under a name with a line break in it");
    }

    /// <summary>
    /// The row of a look takes neither the session's lock nor its place in the queue for it.
    /// </summary>
    [Test]
    public async Task ASessionIsOpenedBesideLooksAndNeitherRefusesTheOther()
    {
        const int Rounds = 25;

        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var directory = await ClosedSessionAsync(rig, sessions, "opened-beside-looks");
        var path = SessionPath.For(directory);
        var refusals = new List<string>();
        var openedTooLate = 0;
        var took = new ConcurrentDictionary<string, TimeSpan>(StringComparer.Ordinal);

        HostConnection[] lookers =
        [
            await rig.ConnectAsync(KnownClients.Codex, folder: LookersFolder),
            await rig.ConnectAsync(KnownClients.Codex, folder: LookersFolder),
            await rig.ConnectAsync(KnownClients.Codex, folder: LookersFolder),
        ];

        for (var round = 0; round < Rounds; round++)
        {
            var looks = lookers.Select((looker, number) => TimedLookAsync(looker, directory, $"look {number} of round {round}", took)).ToArray();
            var asked = Stopwatch.GetTimestamp();
            var opened = await SessionLock.TryAcquireAsync(path, new SessionLockRequest { Browser = "chromium", Purpose = "opened beside looks" }, NullLogger.Instance);

            if (opened.Acquired is { } taken)
            {
                await taken.DisposeAsync();
            }
            else if (ItsRecordCouldNotBeRead(opened, path) && Stopwatch.GetElapsedTime(asked) >= SessionTimes.RecordReopenPatience)
            {
                // It tried for as long as it may. On a busy PC two of its tries can be that far apart.
                await TestContext.Current!.OutputWriter.WriteLineAsync($"round {round}, the opening: {opened.Message}");
                Patience.AskedAgain("the opening of a session whose record could not be opened", SessionTimes.RecordReopenPatience);
                openedTooLate++;
            }
            else
            {
                refusals.Add($"round {round}, the opening: {opened.Outcome}: {opened.Message}");
            }

            refusals.AddRange((await Task.WhenAll(looks))
                .Where(answer => (bool?)answer["isError"] is true)
                .Select(answer => $"round {round}, a look: {TextOf(answer)}"));
        }

        await Assert.That(string.Join(Environment.NewLine, refusals)).IsEmpty();
        await Assert.That(openedTooLate * 2).IsLessThan(Rounds).Because("most openings beside looks are refused, and a PC that is late is late now and then");
        await AssertMostWereAnsweredAtOnceAsync(took.Count, rig);

        var looked = (await RecordedSession.LogOfAsync(directory)).Where(row => row.Tool == SessionToolSurface.CatchUp).Select(row => row.Why);
        var without = await LooksWithoutARowAsync(took, rig);

        await Assert.That(string.Join("\n", looked.Concat(without).Order(StringComparer.Ordinal))).IsEqualTo(string.Join("\n", took.Keys.Order(StringComparer.Ordinal)));
    }

    /// <summary>
    /// Whether an opening was refused because it could not read the session's record, which is all that a look beside it
    /// can cause. A folder or a record that it could not write is a fault, however long that took.
    /// </summary>
    private static bool ItsRecordCouldNotBeRead(SessionLockResult opened, SessionPath path) =>
        opened.Outcome is SessionLockOutcome.Unreadable && opened.Message.StartsWith($"'{path.DataFile}' is there and BrowserAI could not read it: ", StringComparison.Ordinal);

    /// <summary>
    /// The test above passes over an opening that could not read the record in time, and over no other. Both refusals have
    /// the same outcome.
    /// </summary>
    [Test]
    public async Task OnlyAnOpeningThatCouldNotReadTheRecordCountsAsOneThatCameTooLate()
    {
        using var scratch = await ScratchDirectory.CreateAsync("look-refusals");
        var request = new SessionLockRequest { Browser = "chromium", Purpose = "refused" };
        var written = SessionPath.For(Path.Combine(scratch.Path, "cannot-be-written"));
        var read = await SessionFolders.PlantAsync(Path.Combine(scratch.Path, "cannot-be-read"));

        SessionFolders.Create(written);

        // SQLite makes a file beside the record to read it, and the lock file is a new one each time.
        foreach (var path in new[] { written, read })
        {
            SessionLockResult refused;

            using (DirectoryDenial.Apply(path.FullPath, FileSystemRights.CreateFiles, InheritanceFlags.None, PropagationFlags.None))
            {
                refused = await SessionLock.TryAcquireAsync(path, request, NullLogger.Instance);
            }

            await refused.Acquired.DisposeIfTakenAsync();
            await Assert.That(refused.Outcome).IsEqualTo(SessionLockOutcome.Unreadable);
            await Assert.That(ItsRecordCouldNotBeRead(refused, path)).IsEqualTo(path == read).Because(refused.Message);
            await Assert.That(refused.Message.Contains($"BrowserAI could not write '{path.LockFile}'", StringComparison.Ordinal)).IsEqualTo(path == written).Because(refused.Message);
        }
    }

    /// <summary>
    /// The looks that were answered without a row in the session's record. The log of the BrowserAI that answered names
    /// each of them and says that another writer had the record, and each has waited for that one first.
    /// </summary>
    /// <remarks>
    /// Closing the last connection to a record writes it to the disk, and nobody else gets in meanwhile. On a busy
    /// disk several looks after each other can keep one waiting for longer than <see cref="SessionTimes.LookRecordPatience"/>.
    /// Half of that is asked for here, because Windows ends a short sleep up to a tick early and SQLite waits in many.
    /// </remarks>
    private static async Task<string[]> LooksWithoutARowAsync(ConcurrentDictionary<string, TimeSpan> took, params SessionHostRig[] rigs)
    {
        var said = rigs
            .SelectMany(rig => rig.Logs.Records)
            .Select(record => record.Message)
            .Where(message => message.Contains("could not be written into the session's record", StringComparison.Ordinal))
            .Where(static message => !message.Contains(CouldNotOpen, StringComparison.Ordinal))
            .ToArray();
        var without = took.Keys.Where(why => said.Any(message => message.Contains($"Their why: {why} ", StringComparison.Ordinal))).ToArray();

        await Assert.That(without.Length).IsEqualTo(said.Length).Because(string.Join(Environment.NewLine, said));

        // SQLite's own words for a lock that did not come free in time. A row that is missing for any other reason is a fault.
        await Assert.That(string.Join(Environment.NewLine, said.Where(static message => !message.Contains(LockedByAnother, StringComparison.Ordinal)))).IsEmpty();

        foreach (var why in without)
        {
            await Assert.That(took[why]).IsGreaterThanOrEqualTo(SessionTimes.LookRecordPatience / 2).Because(why);
        }

        await OutputLine.SayAsync($"{without.Length.ToString(CultureInfo.InvariantCulture)} of {took.Count.ToString(CultureInfo.InvariantCulture)} looks were answered without a row, and the longest look took {Patience.Seconds(took.Values.Max())}.");
        return without;
    }

    /// <summary>What a look says of a record that SQLite could not open for as long as the look tried.</summary>
    private const string CouldNotOpen = "is there and BrowserAI could not read it: ";

    /// <summary>SQLite's own words for a lock that did not come free in time.</summary>
    private const string LockedByAnother = ": database is locked (result ";

    /// <summary>One look, with how long it took.</summary>
    /// <remarks>
    /// Whoever opens or closes the record can keep a look from opening it for an instant, and a look tries for
    /// <see cref="SessionTimes.RecordReopenPatience"/>. On a busy PC two of its tries can be that far apart. Such a look is
    /// refused, leaves no row, and looks again. One that is refused sooner did not try, and its refusal is the answer.
    /// </remarks>
    private static async Task<JsonObject> TimedLookAsync(HostConnection connection, string directory, string why, ConcurrentDictionary<string, TimeSpan> took)
    {
        var waited = Stopwatch.StartNew();

        while (true)
        {
            var began = Stopwatch.GetTimestamp();
            var answer = await LookAsync(connection, directory, why);

            took[why] = Stopwatch.GetElapsedTime(began);

            if ((bool?)answer["isError"] is not true
                || !TextOf(answer).Contains(CouldNotOpen, StringComparison.Ordinal)
                || took[why] < SessionTimes.RecordReopenPatience
                || waited.Elapsed >= TestDefaults.InProcessHang)
            {
                return answer;
            }

            Patience.AskedAgain("a look at a session whose record could not be opened", SessionTimes.RecordReopenPatience);
        }
    }

    /// <summary>Asserts that fewer than half as many looks were refused as were made, or something keeps them out all the time.</summary>
    private static async Task AssertMostWereAnsweredAtOnceAsync(int looks, params SessionHostRig[] rigs)
    {
        var refused = rigs.SelectMany(static rig => rig.Logs.Records).Count(static record => record.Message.Contains(CouldNotOpen, StringComparison.Ordinal));

        await Assert.That(refused * 2).IsLessThan(looks).Because($"{refused.ToString(CultureInfo.InvariantCulture)} times a look could not open the record, and a PC that is late is late now and then");
    }

    /// <summary>A look whose row is in the record, for a test that reads the row back.</summary>
    /// <remarks>
    /// BrowserAI gives the row up when another writer has the record for longer than
    /// <see cref="SessionTimes.LookRecordPatience"/>, as on a disk that is held up, and its log says so. Then this looks
    /// again. A row that is missing for any other reason stays missing.
    /// </remarks>
    private static async Task<JsonObject> RecordedLookAsync(SessionHostRig rig, HostConnection connection, string directory, string why)
    {
        var waited = Stopwatch.StartNew();

        while (true)
        {
            var before = givenUp();
            var answer = await LookAsync(connection, directory, why);

            if (givenUp() == before || waited.Elapsed >= TestDefaults.InProcessHang)
            {
                return answer;
            }

            Patience.AskedAgain("a look at a session, because its row was given up", SessionTimes.LookRecordPatience);
        }

        int givenUp() => rig.Logs.Records.Count(record =>
            record.Message.Contains($"Their why: {why} ", StringComparison.Ordinal)
            && record.Message.Contains(LockedByAnother, StringComparison.Ordinal));
    }

    private static Task<JsonObject> LookAsync(HostConnection connection, string directory, string why) =>
        connection.CallAsync(SessionToolSurface.CatchUp, new JsonObject
        {
            ["session"] = directory,
            ["why"] = why,
        });

    private static Task<JsonObject> ListAsync(HostConnection connection, string root) =>
        connection.CallAsync(SessionToolSurface.List, new JsonObject { ["directory"] = root });

    private static string LastUsedIn(string listing) =>
        listing.Split('\n').Single(line => line.Contains("last used:", StringComparison.Ordinal)).Trim();

    /// <summary>
    /// One entry of the log as an answer prints it: its first line without the number and the time, a bar, and
    /// its why.
    /// </summary>
    private static string RowOf(string text, long number)
    {
        var lines = text.Split('\n');
        var head = $"  {number}. ";
        var at = Array.FindIndex(lines, line => line.StartsWith(head, StringComparison.Ordinal));

        if (at < 0)
        {
            return $"no entry {number} in: {text}";
        }

        var time = lines[at].IndexOf("  ", head.Length, StringComparison.Ordinal);

        return $"{lines[at][(time + 2)..]} | {lines[at + 1].Trim()}";
    }

    private static async Task AssertLoggedAsync(SessionHostRig rig, string why, string directory)
    {
        var said = rig.Logs.Records.Where(record => record.Message.Contains(why, StringComparison.Ordinal)).Select(record => record.Message).ToArray();

        await Assert.That(said.Length).IsEqualTo(1);
        await Assert.That(said[0]).Contains(SessionPath.For(directory).FullPath);
        await Assert.That(said[0]).Contains("could not be written");
        await Assert.That(said[0]).Contains("Codex in OutlookAI");
    }

    /// <summary>A row as BrowserAI 2.0.0 adds one.</summary>
    private static void AppendAsVersion2(SqliteDatabase database, string tool, string why)
    {
        using var insert = database.Prepare("INSERT INTO log (at, tool, why, outcome, settled_at, failure) VALUES (?, ?, ?, ?, NULL, NULL);");

        insert.BindText(1, "2026-12-28T12:00:00.0000000+01:00").BindText(2, tool).BindText(3, why).BindText(4, SessionStore.Successful).Run();
    }

    private static async Task<RigSessionEnvironment> NewSessionsAsync() =>
        await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour();
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
            },
            opensDefaultSession: false);

    /// <summary>A session that one chat made and left with no browser open, so BrowserAI let it go.</summary>
    private static async Task<string> ClosedSessionAsync(SessionHostRig rig, RigSessionEnvironment sessions, string name)
    {
        var opener = await rig.ConnectAsync(KnownClients.ClaudeCode, folder: OpenersFolder);
        var directory = await OpenAsync(opener, sessions, name);

        await opener.EndAsync();

        return rig.Host.Sessions.Find(directory) is null
            ? directory
            : throw new InvalidOperationException($"'{directory}' is still held after its client went.");
    }

    private static async Task<string> OpenAsync(HostConnection connection, RigSessionEnvironment sessions, string name)
    {
        var directory = Path.Combine(sessions.Root, name);

        var answer = await connection.CallAsync(SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session other chats look at",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        return (bool?)answer["isError"] is true
            ? throw new InvalidOperationException($"The rig could not open '{directory}': {TextOf(answer)}")
            : directory;
    }
}
