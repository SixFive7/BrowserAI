// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// What the product reads out of a session's guard and store together: its purposes, its dates, the outcome of
/// each call and the text that is stored.
/// </summary>
internal sealed class SessionRecordTests
{
    /// <summary>
    /// A new purpose is a row with the caller's own sentence. A value built out of the one before it would grow
    /// with every resume.
    /// </summary>
    [Test]
    public async Task APurposeChangeIsARowAndNeverAConcatenationOfEveryPurposeBeforeIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("record-purpose-rows");
        var path = NewSession(scratch, "purpose-rows");

        var first = await SessionLock.TryAcquireAsync(path, Request("reproducing the checkout 500 on staging"), NullLogger.Instance);
        await first.Acquired!.DisposeAsync();

        var second = await SessionLock.TryAcquireAsync(path, Request("and the same 500 on the mobile checkout"), NullLogger.Instance);
        await second.Acquired!.DisposeAsync();

        var third = await SessionLock.TryAcquireAsync(path, Request("tracking the checkout redirect loop"), NullLogger.Instance);
        await third.Acquired!.AppendPurposeAsync("the redirect loop is a trailing-slash rule");
        await third.Acquired.DisposeAsync();

        var record = (await SessionLock.ReadRecordAsync(path))!;

        await Assert.That(record.PurposeHistory.Select(statement => statement.Value).ToArray())
            .IsEquivalentTo([
                "reproducing the checkout 500 on staging",
                "and the same 500 on the mobile checkout",
                "tracking the checkout redirect loop",
                "the redirect loop is a trailing-slash rule",
            ]);

        // One row that joins them all would still show every value, so the separator is checked too.
        foreach (var statement in record.PurposeHistory)
        {
            await Assert.That(statement.Value).DoesNotContain(" | ");
        }

        // The newest one is current, and the first still says where the session began.
        await Assert.That(record.Purpose).IsEqualTo("the redirect loop is a trailing-slash rule");
        await Assert.That(record.PurposeHistory[0].Value).IsEqualTo("reproducing the checkout 500 on staging");
    }

    /// <summary>
    /// The holder is the one field that gains a row at every acquisition, because a pid with its creation time is
    /// never the same twice.
    /// </summary>
    [Test]
    public async Task AFieldGainsARowOnlyOnChangeAndNothingIsEverEvicted()
    {
        using var scratch = await ScratchDirectory.CreateAsync("record-dedup");
        var path = NewSession(scratch, "dedup");

        const int Rounds = 40;

        var opened = await SessionLock.TryAcquireAsync(path, Request("the one purpose"), NullLogger.Instance);
        var held = opened.Acquired!;

        try
        {
            for (var i = 0; i < Rounds; i++)
            {
                await held.AppendPurposeAsync($"purpose {i.ToString(CultureInfo.InvariantCulture)}");
            }
        }
        finally
        {
            await held.DisposeAsync();
        }

        // The same purpose again, by three more acquisitions.
        for (var i = 0; i < 3; i++)
        {
            await (await SessionLock.TryAcquireAsync(path, Request($"purpose {(Rounds - 1).ToString(CultureInfo.InvariantCulture)}"), NullLogger.Instance))
                .Acquired!.DisposeAsync();
        }

        var record = (await SessionLock.ReadRecordAsync(path))!;

        await Assert.That(record.DirectoryHistory.Count).IsEqualTo(1);
        await Assert.That(record.BrowserHistory.Count).IsEqualTo(1);

        // Every purpose is still there, oldest first.
        await Assert.That(record.PurposeHistory.Count).IsEqualTo(Rounds + 1);
        await Assert.That(record.PurposeHistory[0].Value).IsEqualTo("the one purpose");
        await Assert.That(record.PurposeHistory[^1].Value).IsEqualTo($"purpose {(Rounds - 1).ToString(CultureInfo.InvariantCulture)}");

        // Four acquisitions, four rows.
        await Assert.That(record.HolderHistory.Count).IsEqualTo(4);
    }

    /// <summary>
    /// Without the log, an hour of driving a browser would move no date, because only an acquisition writes a
    /// statement.
    /// </summary>
    [Test]
    public async Task CreatedAndLastUsedAreDerivedAndTheLogIsWhatMovesLastUsed()
    {
        using var scratch = await ScratchDirectory.CreateAsync("record-dates");
        var path = NewSession(scratch, "dates");
        var before = DateTimeOffset.Now;

        var opened = await SessionLock.TryAcquireAsync(path, Request("a session with dates"), NullLogger.Instance);
        var held = opened.Acquired!;
        SessionRecord atOpen;

        try
        {
            atOpen = (await SessionLock.ReadRecordAsync(path))!;
            await Assert.That(atOpen.Created).IsLessThanOrEqualTo(atOpen.LastUsed);

            // The store keeps the time as text, so one that is written and read in two ways sorts wrongly and
            // raises no error. Two years, because a year can end between the opening and here.
            await Assert.That(atOpen.Created.Year).IsGreaterThanOrEqualTo(before.Year).And.IsLessThanOrEqualTo(DateTimeOffset.Now.Year);

            // The opening, the start of the call and its end each have a time of their own, or the last use could be any of
            // the three.
            await pastAsync(atOpen.LastUsed);

            // A forwarded call is one row and no statement.
            var row = await held.AppendAsync("browser_navigate", "checking that lastUsed moves");

            await pastAsync(DateTimeOffset.Now);
            await held.SettleAsync(row, SessionStore.Successful, failure: null);
        }
        finally
        {
            await held.DisposeAsync();
        }

        var afterCall = (await SessionLock.ReadRecordAsync(path))!;

        // Only that row: this acquisition was made without an entry of its own.
        await Assert.That(afterCall.LogLength).IsEqualTo(1);

        var call = (await RecordedSession.LogOfAsync(path)).Single();

        await Assert.That(call.At).IsGreaterThan(atOpen.LastUsed);
        await Assert.That(call.SettledAt!.Value).IsGreaterThan(call.At);
        await Assert.That(afterCall.Created).IsEqualTo(atOpen.Created);
        await Assert.That(afterCall.LastUsed).IsEqualTo(call.SettledAt.Value);

        static Task pastAsync(DateTimeOffset moment) =>
            WaitUntilAsync(() => DateTimeOffset.Now > moment, "the PC's clock stood still");
    }

    /// <summary>
    /// A clock can be set back between an opening and its close. What came last is what the record says last, or a
    /// session that was closed well would be told as one whose BrowserAI had ended, and a finished takeover as a
    /// destroy that is still open.
    /// </summary>
    [Test]
    public async Task WhatCameLastIsReadFromTheOrderOfTheRecordAndNotFromTheClock()
    {
        using var scratch = await ScratchDirectory.CreateAsync("record-clock-set-back");
        var path = NewSession(scratch, "clock");

        await (await SessionLock.TryAcquireAsync(path, Request("a session over which the clock was set back"), NullLogger.Instance)).Acquired!.DisposeAsync();

        var noon = new DateTimeOffset(2030, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var holder = (await SessionLock.ReadRecordAsync(path))!.Holder!;

        await using (var store = await SessionStore.OpenForWritingAsync(path.DataFile))
        {
            await store.AppendAsync(new StoredStatement(RecordFields.Opened, SessionRecordReader.Stamp(noon), string.Empty));
            await store.AppendAsync(new StoredStatement(RecordFields.Closed, SessionRecordReader.Stamp(noon.AddMinutes(-55)), new RecordedClose(SessionCloseCause.Caller).Write()));
        }

        await Assert.That((await SessionLock.ReadRecordAsync(path))!.LastClose!.Value.Cause).IsEqualTo(SessionCloseCause.Caller);

        // An opening after that close, still with an earlier time than the first opening, has no close.
        await using (var store = await SessionStore.OpenForWritingAsync(path.DataFile))
        {
            await store.AppendAsync(new StoredStatement(RecordFields.Opened, SessionRecordReader.Stamp(noon.AddMinutes(-50)), string.Empty));
        }

        await Assert.That((await SessionLock.ReadRecordAsync(path))!.LastClose!.Value.Cause).IsEqualTo(SessionCloseCause.Unrecorded);

        // The same for a destroy: its holder's until somebody takes the session after it, and open until
        // somebody opens the session.
        await using (var store = await SessionStore.OpenForWritingAsync(path.DataFile))
        {
            await store.AppendAsync(new StoredStatement(RecordFields.DestroyBegun, SessionRecordReader.Stamp(noon.AddMinutes(-60)), "it may go"));
        }

        var destroying = (await SessionLock.ReadRecordAsync(path))!;

        await Assert.That(destroying.ItsHolderBeganADestroy).IsTrue();
        await Assert.That(destroying.DestroyLeftUnfinished).IsNotNull();

        await using (var store = await SessionStore.OpenForWritingAsync(path.DataFile))
        {
            await store.AppendAsync(new StoredStatement(RecordFields.Holder, SessionRecordReader.Stamp(noon.AddMinutes(-70)), SessionRecordReader.WriteHolder(holder)));
            await store.AppendAsync(new StoredStatement(RecordFields.Opened, SessionRecordReader.Stamp(noon.AddMinutes(-70)), string.Empty));
        }

        var opened = (await SessionLock.ReadRecordAsync(path))!;

        await Assert.That(opened.ItsHolderBeganADestroy).IsFalse();
        await Assert.That(opened.DestroyLeftUnfinished).IsNull();
    }

    /// <summary>
    /// A session is as old as its first statement, also when the clock was set back after it. Its last use is what was
    /// written last, by the clock of that moment.
    /// </summary>
    [Test]
    public async Task ASessionKeepsTheTimeItWasMadeWhenTheClockIsSetBack()
    {
        using var scratch = await ScratchDirectory.CreateAsync("record-made-before-the-clock");
        var path = NewSession(scratch, "made");
        var noon = new DateTimeOffset(2030, 1, 2, 12, 0, 0, TimeSpan.Zero);

        await using (var store = await SessionStore.OpenForWritingAsync(path.DataFile))
        {
            await store.AppendAsync(new StoredStatement(RecordFields.Directory, SessionRecordReader.Stamp(noon), path.FullPath));
            await store.AppendAsync(new StoredStatement(RecordFields.Closed, SessionRecordReader.Stamp(noon.AddMinutes(-55)), new RecordedClose(SessionCloseCause.Caller).Write()));
        }

        var closed = (await SessionLock.ReadRecordAsync(path))!;

        await Assert.That(closed.Created).IsEqualTo(noon);
        await Assert.That(closed.LastUsed).IsEqualTo(noon.AddMinutes(-55));

        // A call after it counts as well, and a look does not.
        await using (var store = await SessionStore.OpenForWritingAsync(path.DataFile))
        {
            _ = await store.RunAsync(opened =>
            {
                opened.AppendLook(new StoredLook(SessionRecordReader.Stamp(noon), "a look", SessionStore.Successful, SessionRecordReader.Stamp(noon), Failure: null, "{}"));
                return true;
            });
            _ = await store.AppendLogAsync(SessionRecordReader.Stamp(noon.AddMinutes(-50)), "browser_snapshot", "a call", SessionStore.Successful);
        }

        var used = (await SessionLock.ReadRecordAsync(path))!;

        await Assert.That(used.Created).IsEqualTo(noon);
        await Assert.That(used.LastUsed).IsEqualTo(noon.AddMinutes(-50));
    }

    /// <summary>
    /// A call that comes after the clock was set back is dated before the opening it follows, and is the last use all the
    /// same. A look at the session is none, and a later call counts as always.
    /// </summary>
    [Test]
    public async Task ACallAfterTheClockWasSetBackIsTheLastUse()
    {
        using var scratch = await ScratchDirectory.CreateAsync("record-used-before-the-clock");
        var path = NewSession(scratch, "used");
        var noon = new DateTimeOffset(2030, 1, 2, 12, 0, 0, TimeSpan.Zero);

        await using (var store = await SessionStore.OpenForWritingAsync(path.DataFile))
        {
            await store.AppendAsync(new StoredStatement(RecordFields.Directory, SessionRecordReader.Stamp(noon), path.FullPath));
            await store.AppendAsync(new StoredStatement(RecordFields.Opened, SessionRecordReader.Stamp(noon), SessionToolSurface.Init));
        }

        async Task<DateTimeOffset> lastUsedAfterAsync(TimeSpan at, bool look)
        {
            var stamp = SessionRecordReader.Stamp(noon + at);

            await using (var store = await SessionStore.OpenForWritingAsync(path.DataFile))
            {
                _ = await store.RunAsync(opened =>
                {
                    if (look)
                    {
                        opened.AppendLook(new StoredLook(stamp, "a look", SessionStore.Successful, stamp, Failure: null, "{}"));
                        return 0;
                    }

                    return opened.AppendLog(stamp, "browser_snapshot", "a call", SessionStore.Successful);
                });
            }

            return (await SessionLock.ReadRecordAsync(path))!.LastUsed;
        }

        await Assert.That(await lastUsedAfterAsync(TimeSpan.FromMinutes(-55), look: false)).IsEqualTo(noon.AddMinutes(-55));
        await Assert.That(await lastUsedAfterAsync(TimeSpan.FromMinutes(-54), look: true)).IsEqualTo(noon.AddMinutes(-55));
        await Assert.That(await lastUsedAfterAsync(TimeSpan.FromMinutes(-50), look: false)).IsEqualTo(noon.AddMinutes(-50));
        await Assert.That(await lastUsedAfterAsync(TimeSpan.FromMinutes(5), look: false)).IsEqualTo(noon.AddMinutes(5));

        // And the rest of the record says what it said.
        var record = (await SessionLock.ReadRecordAsync(path))!;

        await Assert.That(record.Created).IsEqualTo(noon);
        await Assert.That(record.OpenedHistory.Count).IsEqualTo(1);
        await Assert.That(record.LogLength).IsEqualTo(4);
    }

    /// <summary>
    /// A clock can also be set back while a call runs, a close above all, which waits for a page. The call then began in
    /// what is the future by now, and its end is the last use.
    /// </summary>
    [Test]
    public async Task ACallDuringWhichTheClockWasSetBackIsTheLastUseByItsEnd()
    {
        using var scratch = await ScratchDirectory.CreateAsync("record-closed-before-the-clock");
        var path = NewSession(scratch, "closed");
        var noon = new DateTimeOffset(2030, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var end = noon.AddMinutes(-55);

        await using (var store = await SessionStore.OpenForWritingAsync(path.DataFile))
        {
            await store.AppendAsync(new StoredStatement(RecordFields.Directory, SessionRecordReader.Stamp(noon.AddMinutes(-5)), path.FullPath));
            await store.AppendAsync(new StoredStatement(RecordFields.Opened, SessionRecordReader.Stamp(noon.AddMinutes(-5)), SessionToolSurface.Init));

            var row = await store.AppendLogAsync(SessionRecordReader.Stamp(noon), SessionToolSurface.Close, "the close", SessionStore.InFlight);

            // While it has not ended, its beginning is all there is.
            await Assert.That((await SessionLock.ReadRecordAsync(path))!.LastUsed).IsEqualTo(noon);

            await store.AppendAsync(new StoredStatement(RecordFields.Closed, SessionRecordReader.Stamp(end), new RecordedClose(SessionCloseCause.Caller).Write()));
            _ = await store.RunAsync(opened => opened.Settle(row, SessionStore.Successful, SessionRecordReader.Stamp(end.AddSeconds(1)), failure: null));
        }

        await Assert.That((await SessionLock.ReadRecordAsync(path))!.LastUsed).IsEqualTo(end.AddSeconds(1));
    }

    /// <summary>
    /// Nothing is written about the session at the end of an ordinary call, so that end says itself that the clock is behind
    /// the opening. A call after it counts as always.
    /// </summary>
    [Test]
    public async Task ACallDuringWhichTheClockWasSetBackIsTheLastUseAlsoWhenNothingIsSaidAfterIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("record-called-before-the-clock");
        var path = NewSession(scratch, "called");
        var noon = new DateTimeOffset(2030, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var end = noon.AddMinutes(-55);

        await using (var store = await SessionStore.OpenForWritingAsync(path.DataFile))
        {
            await store.AppendAsync(new StoredStatement(RecordFields.Directory, SessionRecordReader.Stamp(noon.AddMinutes(-5)), path.FullPath));
            await store.AppendAsync(new StoredStatement(RecordFields.Opened, SessionRecordReader.Stamp(noon.AddMinutes(-5)), SessionToolSurface.Init));

            await callAsync(store, noon, end);
        }

        await Assert.That((await SessionLock.ReadRecordAsync(path))!.LastUsed).IsEqualTo(end);

        await using (var store = await SessionStore.OpenForWritingAsync(path.DataFile))
        {
            await callAsync(store, end.AddMinutes(1), end.AddMinutes(2));

            // Said once, and not at each call until the clock has caught up.
            await Assert.That(await store.RunAsync(static opened => opened.Statements().Count(static statement => statement.Field is RecordFields.ClockSetBack))).IsEqualTo(1);
        }

        await Assert.That((await SessionLock.ReadRecordAsync(path))!.LastUsed).IsEqualTo(end.AddMinutes(2));

        static async Task callAsync(SessionStore store, DateTimeOffset began, DateTimeOffset ended)
        {
            var row = await store.AppendLogAsync(SessionRecordReader.Stamp(began), "browser_navigate", "a call", SessionStore.InFlight);

            await Assert.That(await store.RunAsync(opened => opened.Settle(row, SessionStore.Successful, SessionRecordReader.Stamp(ended), failure: null))).IsTrue();
        }
    }

    /// <summary>
    /// A call that worked has given its answer to the caller, and a copy here would make the record a transcript of
    /// every page. What a failed call said cannot be found again.
    /// </summary>
    [Test]
    public async Task AFailureCarriesItsPayloadAndASuccessCarriesNone()
    {
        using var scratch = await ScratchDirectory.CreateAsync("record-payloads");
        var path = NewSession(scratch, "payloads");

        var opened = await SessionLock.TryAcquireAsync(path, Request("a session with two outcomes"), NullLogger.Instance);
        var held = opened.Acquired!;

        const string Detail = "TimeoutError: page.goto: Timeout 30000ms exceeded.\n   at Page.goto (page.ts:1)";

        try
        {
            var good = await held.AppendAsync("browser_snapshot", "reading the page");
            await held.SettleAsync(good, SessionStore.Successful, failure: null);

            var bad = await held.AppendAsync("browser_navigate", "loading a page that will not load");
            await held.SettleAsync(bad, SessionStore.Failed, Encoding.UTF8.GetBytes(Detail));
        }
        finally
        {
            await held.DisposeAsync();
        }

        await using var store = await SessionStore.OpenForReadingAsync(path.DataFile);
        var rows = await store.LogRowsAsync(0, -1);

        var success = rows.Single(row => row.Tool is "browser_snapshot");
        var failure = rows.Single(row => row.Tool is "browser_navigate");

        await Assert.That(success.Outcome).IsEqualTo(SessionStore.Successful);
        await Assert.That(success.Failure).IsNull();
        await Assert.That(success.SettledAt).IsNotNull();

        await Assert.That(failure.Outcome).IsEqualTo(SessionStore.Failed);
        await Assert.That(failure.Failure).IsEqualTo(Detail);
        await Assert.That(failure.SettledAt).IsNotNull();
    }

    /// <summary>
    /// A call that hangs, a child that dies and a process that is killed leave only this row, so it is written
    /// before the call goes out.
    /// </summary>
    [Test]
    public async Task ARowIsInFlightUntilSomethingSettlesIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("record-in-flight");
        var path = NewSession(scratch, "in-flight");

        var opened = await SessionLock.TryAcquireAsync(path, Request("a session with a call that never answers"), NullLogger.Instance);
        var held = opened.Acquired!;

        long row;

        try
        {
            row = await held.AppendAsync("browser_navigate", "a call nothing will answer");

            // Through a second connection, because what matters is what another process can read by now.
            await using var reader = await SessionStore.OpenForReadingAsync(path.DataFile);
            var pending = (await reader.LogRowsAsync(0, -1)).Single(entry => entry.Id == row);

            await Assert.That(pending.Outcome).IsEqualTo(SessionStore.InFlight);
            await Assert.That(pending.SettledAt).IsNull();
            await Assert.That(pending.Failure).IsNull();
        }
        finally
        {
            await held.DisposeAsync();
        }

        // Nothing settled it on the way out, so it still says that the call never came back.
        await using var after = await SessionStore.OpenForReadingAsync(path.DataFile);

        await Assert.That((await after.LogRowsAsync(0, -1)).Single(entry => entry.Id == row).Outcome)
            .IsEqualTo(SessionStore.InFlight);
    }

    /// <summary>
    /// What one agent writes here is read into another's context, so the text may not carry a character that a
    /// terminal, a renderer or a prompt acts on.
    /// </summary>
    [Test]
    public async Task TheSanitiserKeepsLineBreaksDropsCarriageReturnsAndCapsNothing()
    {
        // Text of more than one line stays that way.
        await Assert.That(RecordText.Sanitise("first\nsecond")).IsEqualTo("first\nsecond");

        // The carriage return is dropped and does not become a space.
        await Assert.That(RecordText.Sanitise("first\r\nsecond")).IsEqualTo("first\nsecond");

        // Every other control character becomes a space, because dropping it would join two words.
        await Assert.That(RecordText.Sanitise("first\tsecond\u0007third")).IsEqualTo("first second third");

        // `char.IsControl` does not see these two: it knows category Cc, and they are Zl and Zp.
        await Assert.That(RecordText.Sanitise("first\u2028second\u2029third")).IsEqualTo("first second third");

        // These cannot be seen, so they are dropped: a space would be one that nobody typed.
        await Assert.That(RecordText.Sanitise("pay\u200bload\u202eand\ufeffmore")).IsEqualTo("payloadandmore");

        // No limit on the length.
        var long_ = new string('x', 50_000);

        await Assert.That(RecordText.Sanitise(long_).Length).IsEqualTo(50_000);
    }

    /// <summary>
    /// What an older BrowserAI wrote about a close reads as it always did: a member that is missing or of another kind is
    /// not there. With a name twice or half of a surrogate pair in it, which no BrowserAI has written, the whole of it is
    /// a close of unknown cause.
    /// </summary>
    [Test]
    [Arguments("""{"cause":"Caller","by":"b","why":"w","exitCode":5,"detail":"d","unconfirmed":true}""", "Caller b w 5 d True")]
    [Arguments("""{"cause":"Caller","by":7,"why":null,"exitCode":"5","openedAt":7,"detail":[],"unconfirmed":"true"}""", "Caller False")]
    [Arguments("""{"cause":"Caller","exitCode":1.5,"unconfirmed":1}""", "Caller False")]
    [Arguments("""{"cause":"Caller","exitCode":5000000000,"unconfirmed":null}""", "Caller False")]
    [Arguments("""{"cause":"OfALaterBuild","exitCode":-5}""", "Unknown -5 OfALaterBuild False")]
    [Arguments("""{"cause":7}""", "Unknown False")]
    [Arguments("{}", "Unknown False")]
    [Arguments("[7]", "Unknown [7] False")]
    [Arguments("null", "Unknown null False")]
    [Arguments("cut {", "Unknown cut { False")]
    [Arguments("""{"cause":"Caller","openedAt":"no time"}""", "Caller 01/01/0001 00:00:00 +00:00 False")]
    [Arguments("""{"cause":"Caller","by":"\ud83d"}""", """Unknown {"cause":"Caller","by":"\ud83d"} False""")]
    [Arguments("""{"cause":"Caller","by":"a","by":"b"}""", """Unknown {"cause":"Caller","by":"a","by":"b"} False""")]
    public async Task ACloseReadsAsItWasWrittenAndAnOddMemberOfItIsNotThere(string value, string reads) =>
        await Assert.That(await Json.ReadingAsync(() =>
        {
            var close = RecordedClose.Read(value);

            return string.Join(' ', new[] { close.Cause.ToString(), close.By, close.Why, close.ExitCode?.ToString(CultureInfo.InvariantCulture), close.OpenedAt?.ToString(CultureInfo.InvariantCulture), close.Detail, close.Unconfirmed.ToString() }.Where(static part => part is not null));
        })).IsEqualTo(reads);

    /// <summary>A look that names nobody is none, and any other member that is missing or of another kind is not there.</summary>
    [Test]
    [Arguments("""{"by":"b","state":"AnotherChat","heldBy":"h","page":2,"from":41,"to":5000000000}""", "b AnotherChat h 2 41 5000000000")]
    [Arguments("""{"by":"b","state":7,"heldBy":7,"page":"2","from":1.5,"to":null}""", "b Unknown")]
    [Arguments("""{"by":"b","state":"OfALaterBuild","from":99999999999999999999}""", "b Unknown")]
    [Arguments("""{"by":7}""", "(none)")]
    [Arguments("""{"by":null}""", "(none)")]
    [Arguments("{}", "(none)")]
    [Arguments("[]", "(none)")]
    [Arguments("cut {", "(none)")]
    [Arguments("""{"by":"\ud83d"}""", "(none)")]
    [Arguments("""{"by":"b","by":"c"}""", "(none)")]
    public async Task ALookReadsAsItWasWrittenAndAnOddMemberOfItIsNotThere(string value, string reads) =>
        await Assert.That(await Json.ReadingAsync(() => SessionLook.Read(value) is { } look
            ? string.Join(' ', new object?[] { look.By, look.State, look.HeldBy, look.Page, look.From, look.To }.Where(static part => part is not null))
            : null)).IsEqualTo(reads);

    /// <summary>
    /// The Unicode category of a character outside the basic plane has to be asked for the whole pair, because each
    /// half answers <c>Surrogate</c>. Text can be hidden in the format characters there. Half a pair is no text, and
    /// is dropped too.
    /// </summary>
    [Test]
    public async Task TheSanitiserDropsAFormatCharacterOutsideTheBasicPlaneAndAnUnpairedSurrogate()
    {
        // LANGUAGE TAG, two tag letters that spell an invisible "HI", and MUSICAL SYMBOL BEGIN BEAM.
        await Assert.That(RecordText.Sanitise("pay\U000E0001lo\U000E0048\U000E0049ad\U0001D173more"))
            .IsEqualTo("payloadmore");

        // Half a pair, which is how a cut UTF-16 text ends.
        await Assert.That(RecordText.Sanitise("a\ud800b")).IsEqualTo("ab");
        await Assert.That(RecordText.Sanitise("a\udc00b")).IsEqualTo("ab");

        // The control: a character outside the basic plane that is ordinary text survives.
        await Assert.That(RecordText.Sanitise("a\U0001F600b")).IsEqualTo("a\U0001F600b");
        await Assert.That(RecordText.Sanitise("a\U00020BB7b")).IsEqualTo("a\U00020BB7b");
    }

    /// <summary>
    /// The tool's name is the caller's own, also when no such tool exists, because that is what a reader of a refusal
    /// wants to know.
    /// </summary>
    [Test]
    public async Task AToolIsRecordedVerbatimAndAMultiLineWhySurvivesTheRoundTrip()
    {
        using var scratch = await ScratchDirectory.CreateAsync("record-verbatim");
        var path = NewSession(scratch, "verbatim");

        const string Why = "first line\nsecond line\nthird line";

        var opened = await SessionLock.TryAcquireAsync(path, Request("a session recording an unknown tool"), NullLogger.Instance);
        var held = opened.Acquired!;

        try
        {
            var row = await held.AppendAsync("browser_teleport", Why);
            await held.SettleAsync(row, SessionStore.Failed, Encoding.UTF8.GetBytes("no such tool"));
        }
        finally
        {
            await held.DisposeAsync();
        }

        await using var store = await SessionStore.OpenForReadingAsync(path.DataFile);
        var entry = (await store.LogRowsAsync(0, -1)).Single(row => row.Tool is not SessionToolSurface.Init);

        await Assert.That(entry.Tool).IsEqualTo("browser_teleport");
        await Assert.That(entry.Why).IsEqualTo(Why);
    }

    /// <summary>
    /// Every BrowserAI refuses a lock file without <c>clientProcessName</c>. This one has nothing to say
    /// there, and reads the file of one that wrote a name.
    /// </summary>
    [Test]
    public async Task AHolderIsWrittenWithoutAClientsNameAndReadWithOne()
    {
        var holder = new LockFileHolder(4321, 133_000_000_000_000_000L);
        var value = SessionRecordReader.WriteHolder(holder);

        await Assert.That(value).Contains(@"""clientProcessName"": null");
        await Assert.That(LockFile.Parse(Encoding.UTF8.GetBytes(value), "holder")).IsEqualTo(holder);
        await Assert.That(LockFile.Parse(Encoding.UTF8.GetBytes(value.Replace("null", "\"svchost\"", StringComparison.Ordinal)), "holder")).IsEqualTo(holder);
    }

    /// <summary>
    /// Runs on a thread of its own, because the culture of a shared thread would reach the tests beside this one.
    /// </summary>
    [Test]
    public async Task EveryTimestampRoundTripsUnderADeliberatelyNonInvariantCulture()
    {
        var moment = new DateTimeOffset(2026, 8, 26, 11, 45, 30, TimeSpan.FromHours(2)).AddTicks(1234567);
        string? stamp = null;
        DateTimeOffset parsed = default;

        // ar-SA has the Umm al-Qura calendar, so a date in the current culture gets another year.
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() =>
        {
            try
            {
                stamp = SessionRecordReader.Stamp(moment);
                parsed = SessionRecordReader.Moment(stamp);
                _ = done.TrySetResult();
            }
#pragma warning disable CA1031 // Handed to the test, which fails on it.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                _ = done.TrySetException(failure);
            }
        })
        {
            CurrentCulture = new CultureInfo("ar-SA"),
            CurrentUICulture = new CultureInfo("ar-SA"),
            IsBackground = true,
        };

        thread.Start();

        await done.Task.WaitAsync(TestDefaults.InProcessHang);

        // 2026 by the Gregorian calendar, and the offset in plain characters.
        await Assert.That(stamp).StartsWith("2026-08-26T11:45:30");
        await Assert.That(stamp).EndsWith("+02:00");
        await Assert.That(parsed).IsEqualTo(moment);
    }

    /// <summary>
    /// An old record is neither damaged nor "not a session". The first would send the caller to repair a sound
    /// file, and the second to <c>browserai_init</c>, which would write another record beside it.
    /// </summary>
    [Test]
    public async Task ADirectoryHoldingTheOldRecordIsRefusedAsAFormatAndNothingIsWritten()
    {
        using var scratch = await ScratchDirectory.CreateAsync("record-old-format");
        var path = NewSession(scratch, "old-format");

        await File.WriteAllTextAsync(
            Path.Combine(path.FullPath, SessionLayout.LegacyRecordFileName),
            """{"schemaVersion": 4, "purpose": []}""");

        var refused = await SessionLock.TryAcquireAsync(path, Request("about to meet the old format"), NullLogger.Instance);
        await refused.Acquired.DisposeIfTakenAsync();

        await Assert.That(refused.Outcome).IsEqualTo(SessionLockOutcome.NotThisFormat);
        await Assert.That(refused.Taken).IsFalse();

        await Assert.That(refused.Message).Contains(SessionLayout.LegacyRecordFileName);
        await Assert.That(refused.Message).Contains("There is no converter");
        await Assert.That(refused.Message).Contains("Delete the directory yourself");
        await Assert.That(refused.Message).Contains($"look for a '{SessionLayout.DataFileName}' or a '{SessionLayout.LegacyRecordFileName}' in the folders below it");

        // No guard and no store were written.
        await Assert.That(File.Exists(path.LockFile)).IsFalse();
        await Assert.That(File.Exists(path.DataFile)).IsFalse();

        // A read is refused too, and does not answer that there is no session.
        var thrown = await Assert.ThrowsAsync<SessionRecordException>(() => SessionLock.ReadRecordAsync(path));

        await Assert.That(thrown!.Message).Contains(SessionLayout.LegacyRecordFileName);
    }

    private static SessionLockRequest Request(string purpose) =>
        new() { Browser = "chromium", Purpose = purpose };

    private static SessionPath NewSession(ScratchDirectory scratch, string name)
    {
        var path = SessionPath.For(Path.Combine(scratch.Path, name));
        SessionFolders.Create(path);

        return path;
    }
}
