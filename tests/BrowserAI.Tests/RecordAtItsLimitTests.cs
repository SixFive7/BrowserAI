// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// A record is read up to a size that no session reaches, and refused above it. No write of BrowserAI's own takes a
/// record there, because its session could then not be opened, read or destroyed any more.
/// </summary>
internal sealed class RecordAtItsLimitTests
{
    /// <summary>
    /// The record is read again after each statement. When that fails the caller hears that nothing was changed, so
    /// the statement must not stay. Here the log is gone, which every read of the record needs.
    /// </summary>
    [Test]
    public async Task AStatementThatCannotBeReadBackIsNotKept()
    {
        using var scratch = await ScratchDirectory.CreateAsync("record-not-read-back");
        var path = SessionPath.For(Path.Combine(scratch.Path, "not-read-back"));

        SessionFolders.Create(path);

        await using var held = (await SessionLock.TryAcquireAsync(
            path,
            new SessionLockRequest { Browser = ProvisionedBrowsers.Chromium, Purpose = "what it was for" },
            NullLogger.Instance)).Acquired!;

        await held.AppendLifecycleAsync(RecordFields.Opened, SessionToolSurface.Init);

        using var beside = SqliteDatabase.OpenForWriting(path.DataFile);
        var log = beside.Query("SELECT sql FROM sqlite_schema WHERE name = 'log';").Single();

        beside.Execute("DROP TABLE log;");

        _ = await Assert.ThrowsAsync<SqliteException>(() => held.AppendPurposeAsync("a purpose nobody was told of"));
        _ = await Assert.ThrowsAsync<SqliteException>(() => held.AppendLifecycleAsync(RecordFields.Opened, SessionToolSurface.Resume));
        _ = await Assert.ThrowsAsync<SqliteException>(() => held.AppendSettingsAsync("{}"));
        _ = await Assert.ThrowsAsync<SqliteException>(() => held.RecordCloseAsync(new RecordedClose(SessionCloseCause.Caller).Write(), why: null));

        beside.Execute($"{log};");

        var after = (await SessionLock.ReadRecordAsync(path))!;

        await Assert.That((after.Purpose, after.OpenedHistory.Count, after.SettingsHistory.Count, after.ClosedHistory.Count)).IsEqualTo(("what it was for", 1, 0, 0));
        await Assert.That(held.Record.Purpose).IsEqualTo("what it was for");

        // The same writer goes on once the record can be read again.
        await held.AppendPurposeAsync("what it is for now");

        await Assert.That((await SessionLock.ReadRecordAsync(path))!.Purpose).IsEqualTo("what it is for now");
    }

    /// <summary>
    /// A log at its limit takes no row of a call and none of a look, and can still be read. A log that somebody
    /// prepared can have a high id and few rows, so the rows are what counts.
    /// </summary>
    [Test]
    public async Task AFullLogTakesNoMoreRows()
    {
        using var scratch = await ScratchDirectory.CreateAsync("record-full-log");
        var file = Path.Combine(scratch.Path, SessionStore.DataFileName);
        var at = SessionRecordReader.Stamp(DateTimeOffset.Now);

        await using var store = await SessionStore.OpenForWritingAsync(file);

        for (var row = 0; row < 3; row++)
        {
            _ = await store.RunAsync(opened => opened.AppendLog(at, "browser_snapshot", "a call", SessionStore.InFlight, most: 3));
        }

        var call = await Assert.ThrowsAsync<SqliteException>(() =>
            store.RunAsync(opened => opened.AppendLog(at, "browser_snapshot", "one call too many", SessionStore.InFlight, most: 3)));
        var look = await Assert.ThrowsAsync<SqliteException>(() =>
            store.RunAsync(opened => opened.AppendLook(new StoredLook(at, "one look too many", SessionStore.Successful, at, Failure: null, "{}"), most: 3)));

        await Assert.That(call!.Message).Contains("is full: it holds 3 calls");
        await Assert.That(look!.Message).Contains("is full: it holds 3 calls");
        await Assert.That(await store.RunAsync(opened => opened.LogLength(most: 3))).IsEqualTo(3);

        using (var beside = SqliteDatabase.OpenForWriting(file))
        {
            beside.Execute("UPDATE log SET id = 1000 WHERE id = 3;");
        }

        _ = await store.RunAsync(opened => opened.AppendLog(at, "browser_snapshot", "a call", SessionStore.InFlight, most: 4));

        await Assert.That(await store.LogLengthAsync()).IsEqualTo(4);
    }

    /// <summary>
    /// A look and a call write through connections of their own, so the last row that fits can come from the other one
    /// after the look began. The look is then refused, or the log would hold one row more than anybody reads.
    /// </summary>
    [Test]
    public async Task ALookLeavesTheLastRowToACallThatCameBeforeIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("record-last-row");
        var file = Path.Combine(scratch.Path, SessionStore.DataFileName);
        var at = SessionRecordReader.Stamp(DateTimeOffset.Now);

        await using var store = await SessionStore.OpenForWritingAsync(file);

        for (var row = 0; row < 2; row++)
        {
            _ = await store.RunAsync(opened => opened.AppendLog(at, "browser_snapshot", "a call", SessionStore.InFlight, most: 3));
        }

        using var beside = SqliteDatabase.OpenForWriting(file);

        // As in a record that nobody has looked into yet.
        beside.Execute("ALTER TABLE log DROP COLUMN look;");

        var look = await Assert.ThrowsAsync<SqliteException>(() => store.RunAsync(opened =>
        {
            opened.AppendLook(
                new StoredLook(at, "one look too many", SessionStore.Successful, at, Failure: null, "{}"),
                between: () => beside.Execute($"INSERT INTO log (at, tool, why, outcome) VALUES ('{at}', 'browser_snapshot', 'the last call', '{SessionStore.InFlight}');"),
                most: 3);
            return true;
        }));

        await Assert.That(look!.Message).Contains("is full: it holds 3 calls");
        await Assert.That(await store.RunAsync(static opened => opened.LogLength(most: 3))).IsEqualTo(3);
    }

    /// <summary>
    /// The first call after the clock was set back leaves a statement about that. In a record that is full it is left out,
    /// because it would be the one too many, and the call still gets its row.
    /// </summary>
    [Test]
    public async Task ACallAfterTheClockWasSetBackTakesNoRecordPastItsLimit()
    {
        using var scratch = await ScratchDirectory.CreateAsync("record-full-clock-back");
        var file = Path.Combine(scratch.Path, SessionStore.DataFileName);
        var now = DateTimeOffset.Now;

        await using var store = await SessionStore.OpenForWritingAsync(file);

        using (var beside = SqliteDatabase.OpenForWriting(file))
        {
            beside.Execute(
                $"""
                INSERT INTO statements (field, at, value)
                WITH RECURSIVE numbered (number) AS (SELECT 1 UNION ALL SELECT number + 1 FROM numbered WHERE number < {(SessionStore.MostStatements - 1).ToString(CultureInfo.InvariantCulture)})
                SELECT 'filler', '{SessionRecordReader.Stamp(now.AddHours(1))}', '' FROM numbered;
                """);
        }

        // Room for one: it is the statement about the clock, and the call after it finds nothing newer than itself.
        await callAsync(now);
        await Assert.That(await lastFieldAsync()).IsEqualTo(RecordFields.ClockSetBack);

        // Set back once more, with no room left.
        await callAsync(now.AddHours(-1));
        await Assert.That(await store.RunAsync(static opened => opened.Statements().Count)).IsEqualTo(SessionStore.MostStatements);
        await Assert.That(await store.LogLengthAsync()).IsEqualTo(2);

        Task callAsync(DateTimeOffset at) =>
            store.RunAsync(opened => opened.AppendLog(SessionRecordReader.Stamp(at), "browser_snapshot", "a call", SessionStore.InFlight));

        Task<string> lastFieldAsync() => store.RunAsync(static opened => opened.Statements()[^1].Field);
    }

    /// <summary>
    /// At its limit a session takes no new purpose and says so, keeps the one it had, and can still be
    /// destroyed. Its close and the destroy both write a statement, and neither may pass the limit.
    /// </summary>
    [Test]
    public async Task ASessionWhoseRecordIsFullKeepsWhatItHadAndCanBeDestroyed()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var path = SessionPath.For(Path.Combine(sessions.Root, "full"));

        var opened = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = path.FullPath,
            ["purpose"] = "a session with a very long history",
            [RunSettingNames.Headed] = false,
            [RunSettingNames.Transcript] = false,
            [RunSettingNames.CaptureNetwork] = false,
            [IdleSetting.ParameterName] = 10,
        });

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

        using (var beside = SqliteDatabase.OpenForWriting(path.DataFile))
        {
            var room = SessionStore.MostStatements - beside.QueryInt64("SELECT COUNT(*) FROM statements;")!.Value;

            beside.Execute(
                $"""
                INSERT INTO statements (field, at, value)
                WITH RECURSIVE numbered (number) AS (SELECT 1 UNION ALL SELECT number + 1 FROM numbered WHERE number < {room.ToString(CultureInfo.InvariantCulture)})
                SELECT 'filler', '{SessionRecordReader.Stamp(DateTimeOffset.Now)}', '' FROM numbered;
                """);
        }

        var unchanged = await CallAsync(rig, SessionToolSurface.ChangePurpose, new JsonObject
        {
            [SessionToolSurface.SessionParameter] = path.FullPath,
            ["purpose"] = "one statement too many",
            ["why"] = "the suite writing past the limit",
        });

        await Assert.That((bool?)unchanged["isError"]).IsTrue();
        await Assert.That(TextOf(unchanged)).Contains("was NOT changed. It is still: a session with a very long history");
        await Assert.That((await SessionLock.ReadRecordAsync(path))!.Purpose).IsEqualTo("a session with a very long history");

        var destroyed = await CallAsync(rig, SessionToolSurface.Destroy, new JsonObject { ["directory"] = path.FullPath, ["why"] = "the suite deleting a session whose record is full" });

        await Assert.That((bool?)destroyed["isError"]).IsNotEqualTo(true).Because(TextOf(destroyed));
        await Assert.That(TextOf(destroyed)).Contains("Its purpose was: a session with a very long history");
        await Assert.That(Directory.Exists(path.FullPath)).IsFalse();
    }
}
