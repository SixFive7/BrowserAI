// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Proxy;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// A session's record shows every look into it: who called <c>browserai_catch_up</c>, when,
/// why, what the call read, and who had the session open at that moment.
/// </summary>
/// <remarks>
/// <para>
/// <b>239.2 a, decided 2026-12-28 by the maintainer</b>, in his words verbatim: <i>"239 I would
/// like to retain the reason so we have a full record of what agent tried to read what when
/// why. But how do we do this if the session is open by another agent and we cannot write from
/// 2 writers at the same time?"</i>, <i>"should the running session not also know. Maybe enter
/// it in the record as another session whilst it was running to make clear it was not the main
/// session running changing its purpose?"</i>, and <i>"239.2*"</i>.
/// </para>
/// <para>
/// <b>Every arm that reads the words was watched red against the tree before the change</b>,
/// in which a look at a session this BrowserAI does not hold left no row, and a look at one it
/// holds left a row that named nobody.
/// </para>
/// </remarks>
internal sealed class SessionLookTests
{
    /// <summary>
    /// Two first looks at one record of BrowserAI 2.0.0: both find no place for who looked, one
    /// makes it, and the other, which waited for it, writes its row into that place.
    /// </summary>
    /// <remarks>
    /// The first look's writer is held here between its two statements, because
    /// <see cref="LooksAtTheSameMomentEachLeaveTheirOwnRow"/>, which runs the race as a race,
    /// met it in one of two runs with the second question taken out. The half second lets the
    /// other one reach its wait; an arm that waited too short a time would pass, never fail.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        var second = store.RunAsync(opened => opened.AppendLook(new StoredLook(
            "2026-12-28T10:00:00.0000000Z", "looking a moment later", SessionStore.Successful, "2026-12-28T10:00:01.0000000Z", null, "{\"by\":\"Codex\"}")));

        await Task.Delay(TimeSpan.FromMilliseconds(500));
        first.Execute("COMMIT;");
        await second;

        var log = await store.RunAsync(opened => opened.Log());

        await Assert.That(log.Count).IsEqualTo(1);
        await Assert.That(log[0].Look).IsEqualTo("{\"by\":\"Codex\"}");
    }

    /// <summary>
    /// A session removed while somebody read it stays removed: the row of the look makes no
    /// new record in its place.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ARowForARecordThatIsGoneMakesNoNewOne()
    {
        using var scratch = await ScratchDirectory.CreateAsync("look-record-gone");
        var gone = Path.Combine(scratch.Path, SessionLayout.DataFileName);
        var look = new StoredLook("2026-12-28T10:00:00.0000000Z", "reading it while it was removed", SessionStore.Successful, "2026-12-28T10:00:01.0000000Z", null, "{}");

        _ = await Assert.That(async () => await SessionStore.RecordLookAsync(gone, look)).Throws<SqliteException>();
        await Assert.That(Directory.EnumerateFileSystemEntries(scratch.Path)).IsEmpty();
    }

    /// <summary>The probe that holds a session from a process of its own.</summary>
    private static string ProbePath { get; } = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");

    /// <summary>The folder the chat that opens a session runs in.</summary>
    private const string OpenersFolder = @"C:\Source\BrowserAI";

    /// <summary>The folder the chat that only looks runs in.</summary>
    private const string LookersFolder = @"C:\Source\OutlookAI";

    /// <summary>
    /// The <c>log</c> table as BrowserAI 2.0.0 creates it, copied from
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

    /// <summary>
    /// While a session is open, its record says of each look whether it was the chat that had
    /// it open, another one, or one that looked while no chat was using it.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryLookAtAnOpenSessionSaysWhoLookedAndWhoHadItOpen()
    {
        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var opener = await rig.ConnectAsync(KnownClients.ClaudeCode, folder: OpenersFolder);
        var looker = await rig.ConnectAsync(KnownClients.Codex, folder: LookersFolder);
        var directory = await OpenAsync(opener, sessions, "looked-at-while-open");

        // Rows 1 and 2: the init and a call that brings the browser up, so the session is kept
        // when its chat goes.
        await NavigateAsync(opener, directory);

        _ = await LookAsync(opener, directory, "the opener reading its own session back");
        _ = await LookAsync(looker, directory, "another chat reading along");
        await opener.EndAsync();
        _ = await LookAsync(looker, directory, "reading a session whose chat has gone");

        var text = HostConnection.TextOf(await LookAsync(looker, directory, "the suite reading the looks back"));

        await Assert.That(RowOf(text, 3)).IsEqualTo(
            "LOOKED AT by Claude Code in BrowserAI, the chat that had it open (page 1, entries 1 to 2) | why: the opener reading its own session back");
        await Assert.That(RowOf(text, 4)).IsEqualTo(
            "LOOKED AT by Codex in OutlookAI while another chat, Claude Code in BrowserAI, had it open (page 1, entries 1 to 3) | why: another chat reading along");
        await Assert.That(RowOf(text, 5)).IsEqualTo(
            "LOOKED AT by Codex in OutlookAI while it was open with no chat using it (page 1, entries 1 to 4) | why: reading a session whose chat has gone");

        // The page says once what those lines are, and the answer never lists its own look.
        await Assert.That(text.Split("LOOKED AT marks").Length - 1).IsEqualTo(1);
        await Assert.That(text).DoesNotContain("the suite reading the looks back");
        await Assert.That(text).Contains("page 1 of 1, entries 1-5 of 5");
    }

    /// <summary>
    /// A look at a session nobody has open is a row in its record too, and counts as no use of
    /// it: when it was last used, its last close, its purpose, its holder and the version that
    /// served it stay as they were, and the directory is left at its two files.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ALookAtAClosedSessionIsInItsRecordAndCountsAsNoUseOfIt()
    {
        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var directory = await ClosedSessionAsync(rig, sessions, "looked-at-while-closed");
        var path = SessionPath.For(directory);
        var looker = await rig.ConnectAsync(KnownClients.Codex, folder: LookersFolder);

        var before = (await SessionLock.ReadRecordAsync(path))!;
        var listedBefore = LastUsedIn(HostConnection.TextOf(await ListAsync(looker, sessions.Root)));

        var first = await LookAsync(looker, directory, "finding out what was left open here");

        // Before anything reads the record again: a read builds the log's index beside it.
        var files = Directory.EnumerateFiles(directory).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray();

        var after = (await SessionLock.ReadRecordAsync(path))!;
        var second = HostConnection.TextOf(await LookAsync(looker, directory, "the suite reading the look back"));

        await Assert.That((bool?)first["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(first));
        await Assert.That(HostConnection.TextOf(first)).DoesNotContain("LOOKED AT");
        await Assert.That(RowOf(second, before.LogLength + 1)).IsEqualTo(
            $"LOOKED AT by Codex in OutlookAI while it was closed (page 1, entries 1 to {before.LogLength}) | why: finding out what was left open here");
        await Assert.That(after.LogLength).IsEqualTo(before.LogLength + 1);

        await Assert.That(after.LastUsed).IsEqualTo(before.LastUsed);
        await Assert.That(after.LastClose).IsEqualTo(before.LastClose);
        await Assert.That(after.LastClose).IsNotNull();
        await Assert.That(after.PurposeHistory.Count).IsEqualTo(before.PurposeHistory.Count);
        await Assert.That(after.BrowserAiVersionHistory.Count).IsEqualTo(before.BrowserAiVersionHistory.Count);
        await Assert.That(after.HolderHistory.Count).IsEqualTo(before.HolderHistory.Count);
        await Assert.That(LastUsedIn(HostConnection.TextOf(await ListAsync(looker, sessions.Root)))).IsEqualTo(listedBefore);
        await Assert.That(string.Join(", ", files)).IsEqualTo($"{SessionLayout.DataFileName}, {SessionLayout.LockFileName}");
    }

    /// <summary>
    /// A session its own chat closed is looked at as a closed one, although this BrowserAI
    /// still holds its directory for that chat.
    /// </summary>
    /// <returns>The assertion task.</returns>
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

        await Assert.That((bool?)closed["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(closed));

        _ = await LookAsync(looker, directory, "reading a session its chat has closed");

        var text = HostConnection.TextOf(await LookAsync(looker, directory, "the suite reading the look back"));
        var row = (await RecordedSession.LogOfAsync(directory)).Count - 1;

        await Assert.That(RowOf(text, row)).IsEqualTo(
            $"LOOKED AT by Codex in OutlookAI while it was closed (page 1, entries 1 to {row - 1}) | why: reading a session its chat has closed");
    }

    /// <summary>
    /// A look at a session another BrowserAI process has open is written into the record that
    /// process is writing, and what the holder writes next lands on rows of its own.
    /// </summary>
    /// <remarks>
    /// <b>The holder is a process of its own</b> for the state the row names, and a second
    /// BrowserAI in this process for the holder's next call: a store's row id is SQLite's per
    /// connection, so a row another writer adds in between must not become the one the
    /// holder's answer settles.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        _ = await LookAsync(looker, directory, "looking at a session another copy has open");

        var text = HostConnection.TextOf(await LookAsync(looker, directory, "the suite reading the look back"));

        await Assert.That(RowOf(text, 1)).IsEqualTo(
            "LOOKED AT by Codex in OutlookAI while another copy of BrowserAI had it open (page 1, no entries) | why: looking at a session another copy has open");

        // The holder's own next call, with a row of somebody else's behind its last one.
        await using var otherSessions = await NewSessionsAsync();
        await using var other = await SessionHostRig.StartAsync(otherSessions);

        var opener = await other.ConnectAsync(KnownClients.ClaudeCode, folder: OpenersFolder);
        var shared = await OpenAsync(opener, otherSessions, "written-by-two");

        _ = await LookAsync(looker, shared, "a row between two of the holder's");
        await NavigateAsync(opener, shared);

        var log = await RecordedSession.LogOfAsync(shared);

        await Assert.That(string.Join(", ", log.Select(row => $"{row.Tool} {row.Outcome}"))).IsEqualTo(
            $"{SessionToolSurface.Init} successful, {SessionToolSurface.CatchUp} successful, browser_navigate successful");
        await Assert.That(log[1].Why).IsEqualTo("a row between two of the holder's");
    }

    /// <summary>
    /// A look whose row cannot be written is answered all the same, and the process log keeps
    /// the reason and the why: a record this account may only read, one another program has
    /// locked, and one of a later shape.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ALookThatCannotBeRecordedIsAnsweredAndTheLogSaysWhy()
    {
        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var looker = await rig.ConnectAsync(KnownClients.Codex, folder: LookersFolder);

        // Read-only.
        var readOnly = await ClosedSessionAsync(rig, sessions, "read-only-record");
        var readOnlyData = SessionPath.For(readOnly).DataFile;
        var rows = (await RecordedSession.LogOfAsync(readOnly)).Count;

        File.SetAttributes(readOnlyData, FileAttributes.ReadOnly);

        try
        {
            var answered = await LookAsync(looker, readOnly, "looking at a record that may only be read");

            await Assert.That((bool?)answered["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(answered));
            await Assert.That(HostConnection.TextOf(answered)).Contains("WHAT WAS DONE HERE");
            await Assert.That((await RecordedSession.LogOfAsync(readOnly)).Count).IsEqualTo(rows);
        }
        finally
        {
            File.SetAttributes(readOnlyData, FileAttributes.Normal);
        }

        await AssertLoggedAsync(rig, "looking at a record that may only be read", readOnly);

        // Locked, for longer than a look waits.
        var locked = await ClosedSessionAsync(rig, sessions, "locked-record");

        using (var writer = SqliteDatabase.OpenForWriting(SessionPath.For(locked).DataFile))
        {
            writer.Execute("BEGIN IMMEDIATE;");

            var answered = await LookAsync(looker, locked, "looking at a record another program has locked")
                .WaitAsync(TestDefaults.InProcessHang);

            await Assert.That((bool?)answered["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(answered));

            writer.Execute("ROLLBACK;");
        }

        await AssertLoggedAsync(rig, "looking at a record another program has locked", locked);

        // Written by a later BrowserAI: refused, as it always was, and the why is kept.
        var later = await ClosedSessionAsync(rig, sessions, "record-of-a-later-shape");

        using (var writer = SqliteDatabase.OpenForWriting(SessionPath.For(later).DataFile))
        {
            writer.Execute("PRAGMA user_version = 9999;");
        }

        var refused = await LookAsync(looker, later, "looking at a record of a later shape");

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(HostConnection.TextOf(refused)).Contains("9999");
        await AssertLoggedAsync(rig, "looking at a record of a later shape", later);
    }

    /// <summary>
    /// A record made by BrowserAI 2.0.0 is read and gets its rows, a look 2.0.0 recorded says
    /// that nobody wrote down who looked, and every statement 2.0.0 makes still works on the
    /// record afterwards.
    /// </summary>
    /// <remarks>
    /// <b>2.0.0's statements are copied from its tag</b>, <c>git show
    /// v2.0.0:src/BrowserAI/Storage/SessionStore.cs</c>: it names every column it reads and
    /// writes, and refuses a <c>user_version</c> other than 1, so a column more is nothing to
    /// it and a version more would lock it out.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        var text = HostConnection.TextOf(await LookAsync(looker, directory, "the suite reading the looks back"));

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
    /// Looks at one closed session at the same moment, from two BrowserAIs, each leave their
    /// own row, also where the record still has the shape 2.0.0 made.
    /// </summary>
    /// <returns>The assertion task.</returns>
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

        // Four chats at once, each with one look after another: a connection of the rig
        // carries one call at a time.
        var whys = Enumerable.Range(1, 16).Select(number => $"look number {number} of sixteen").ToArray();
        var refusals = await Task.WhenAll(lookers.Select(async (looker, chat) =>
        {
            var refused = new List<string>();

            foreach (var why in whys.Where((_, index) => index % lookers.Length == chat))
            {
                var answer = await LookAsync(looker, directory, why);

                if ((bool?)answer["isError"] is true)
                {
                    refused.Add(HostConnection.TextOf(answer));
                }
            }

            return refused;
        }));

        await Assert.That(string.Join(Environment.NewLine, refusals.SelectMany(refused => refused))).IsEmpty();

        var log = await RecordedSession.LogOfAsync(directory);

        await Assert.That(string.Join("\n", log.Select(row => row.Why).Order(StringComparer.Ordinal))).IsEqualTo(string.Join("\n", whys.Order(StringComparer.Ordinal)));

        using var check = SqliteDatabase.OpenForWriting(data);

        await Assert.That(check.Query("PRAGMA integrity_check;").Single()).IsEqualTo("ok");
    }

    /// <summary>
    /// A refused look is a row as well, once its session was found: which page was asked for,
    /// and what the caller was told.
    /// </summary>
    /// <returns>The assertion task.</returns>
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

        var text = HostConnection.TextOf(await LookAsync(looker, directory, "the suite reading the refused look back"));

        await Assert.That(RowOf(text, row)).IsEqualTo(
            "LOOKED AT by Codex in OutlookAI while it was closed (asked for page 7 and was refused) | why: looking for a page that is not there");
        await Assert.That(text).Contains("      it failed with: 'page' = 7 is outside this session's log");
    }

    /// <summary>
    /// A chat whose app gave no name is said to have none, and a name cannot write a line of
    /// its own into the record.
    /// </summary>
    /// <returns>The assertion task.</returns>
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

        var text = HostConnection.TextOf(await LookAsync(unnamed, directory, "the suite reading the looks back"));

        await Assert.That(RowOf(text, row)).IsEqualTo(
            $"LOOKED AT by a chat in OutlookAI whose app gave no name while it was closed (page 1, entries 1 to {row - 1}) | why: looking without saying which app this is");
        await Assert.That(RowOf(text, row + 1)).IsEqualTo(
            $"LOOKED AT by an app   9. 2026-12-28T00:00:00.0000000+01:00  browser_navigate in OutlookAI while it was closed (page 1, entries 1 to {row}) | why: looking under a name with a line break in it");
    }

    /// <summary>
    /// A session is opened beside looks at it and is never refused for one, nor a look for the
    /// opening: the row takes neither the session's lock nor the queue for it.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ASessionIsOpenedBesideLooksAndNeitherRefusesTheOther()
    {
        const int Rounds = 25;

        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var directory = await ClosedSessionAsync(rig, sessions, "opened-beside-looks");
        var path = SessionPath.For(directory);
        var refusals = new List<string>();

        HostConnection[] lookers =
        [
            await rig.ConnectAsync(KnownClients.Codex, folder: LookersFolder),
            await rig.ConnectAsync(KnownClients.Codex, folder: LookersFolder),
            await rig.ConnectAsync(KnownClients.Codex, folder: LookersFolder),
        ];

        for (var round = 0; round < Rounds; round++)
        {
            var looks = lookers.Select((looker, number) => LookAsync(looker, directory, $"look {number} of round {round}")).ToArray();
            var opened = await SessionLock.TryAcquireAsync(path, new SessionLockRequest { Browser = "chromium", Purpose = "opened beside looks" }, NullLogger.Instance);

            if (opened.Acquired is { } taken)
            {
                await taken.DisposeAsync();
            }
            else
            {
                refusals.Add($"round {round}, the opening: {opened.Outcome}: {opened.Message}");
            }

            refusals.AddRange((await Task.WhenAll(looks))
                .Where(answer => (bool?)answer["isError"] is true)
                .Select(answer => $"round {round}, a look: {HostConnection.TextOf(answer)}"));
        }

        await Assert.That(string.Join(Environment.NewLine, refusals)).IsEmpty();

        var looked = (await RecordedSession.LogOfAsync(directory)).Count(row => row.Tool == SessionToolSurface.CatchUp);

        await Assert.That(looked).IsEqualTo(Rounds * lookers.Length).Because(string.Join(Environment.NewLine, rig.Logs.Records.Where(record => record.Message.Contains("could not be written", StringComparison.Ordinal)).Select(record => record.Message)));
    }

    /// <summary>One call of <c>browserai_catch_up</c>.</summary>
    private static Task<JsonObject> LookAsync(HostConnection connection, string directory, string why) =>
        connection.CallAsync(SessionToolSurface.CatchUp, new JsonObject
        {
            ["session"] = directory,
            ["why"] = why,
        });

    /// <summary>One call of <c>browserai_list</c>.</summary>
    private static Task<JsonObject> ListAsync(HostConnection connection, string root) =>
        connection.CallAsync(SessionToolSurface.List, new JsonObject { ["directory"] = root });

    /// <summary>What a listing of one session says about when it was made and last used.</summary>
    private static string LastUsedIn(string listing) =>
        listing.Split('\n').Single(line => line.Contains("last used:", StringComparison.Ordinal)).Trim();

    /// <summary>
    /// One entry of the log as an answer prints it: its first line without the number and the
    /// time, a bar, and its why.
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

    /// <summary>A row the way BrowserAI 2.0.0 adds one, settled at the same moment.</summary>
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

    /// <summary>A session one chat made and left with no browser open, so BrowserAI let it go.</summary>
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
            ? throw new InvalidOperationException($"The rig could not open '{directory}': {HostConnection.TextOf(answer)}")
            : directory;
    }

    private static async Task NavigateAsync(HostConnection connection, string directory)
    {
        var answer = await connection.CallAsync("browser_navigate", new JsonObject
        {
            ["url"] = "data:text/html,<h1>ok</h1>",
            ["session"] = directory,
            ["why"] = "the suite bringing the session's browser up",
        });

        if ((bool?)answer["isError"] is true)
        {
            throw new InvalidOperationException($"The navigation on '{directory}' failed: {HostConnection.TextOf(answer)}");
        }
    }
}
