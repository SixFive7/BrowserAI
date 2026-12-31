// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security.Cryptography;
using System.Text.Json.Nodes;
using BrowserAI.Proxy;
using BrowserAI.Relay;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The first call of a client that has not listed is refused once, because its tool list may be
/// older than this server. The record of the list a client was last answered lets that call
/// through when the list is the same.
/// </summary>
/// <remarks>
/// Two rigs that share one <see cref="FakeToolListRecord"/> stand for one client's relays one after
/// another: the first answers the client's <c>tools/list</c> and ends, and the second is what the
/// client starts next and calls before it lists. That is what a client does when it starts a dead
/// server again (<c>internals/facts/ai-apps.md</c>). <c>ClientReconnectTests</c> checks it with a real
/// Claude Code.
/// </remarks>
internal sealed partial class RelayTests
{
    /// <summary>The event id of the line a relay writes when its client listed this same list before.</summary>
    private const int ListedTheSameListLine = 27;

    /// <summary>The event id of the line a relay writes when the record could not be written.</summary>
    private const int ListNotRecordedLine = 28;

    /// <summary>The event id of the line a relay writes when the record could not be read.</summary>
    private const int RecordUnreadLine = 29;

    /// <summary>The event id of the line a relay writes when the record was not read in time.</summary>
    private const int RecordSlowLine = 35;

    /// <summary>
    /// A relay started again for a client that listed this same tool list through an earlier relay
    /// passes its first call on, with no refusal and no notification, also after a second handshake.
    /// </summary>
    [Test]
    public async Task AClientThatListedThisSameListThroughAnEarlierRelayHasItsFirstCallPassedOn()
    {
        var record = await ListedThroughAnEarlierRelayAsync(RelayRig.ToolList);
        var readsBefore = record.Reads;

        await using var rig = RelayRig.Start(record: record);
        var (background, _) = await rig.ConnectedAsync(KnownClients.ClaudeCode);

        var call = RelayRig.CallFrame("1");
        await rig.SendAsync(call);

        await Assert.That(await rig.BarrierAsync()).IsEmpty().Because("a client whose list is this relay's list was told its list predates the server");
        await Assert.That((await background.NextAsync()).Text).IsEqualTo(call);

        var lines = rig.Logs.Where(logged => logged.EventId.Id == ListedTheSameListLine).ToList();

        await Assert.That(lines.Count).IsEqualTo(1).Because("the relay passed the call on and did not say why in its log");
        await Assert.That(lines[0].Message).Contains(RelayRig.Facts.Build);

        // A second handshake asks the question again, and the record answers it the same way.
        await rig.SendAsync(RelayRig.InitializeFrame(KnownClients.ClaudeCode, "2.1.290").Replace("\"id\":0", "\"id\":\"again\"", StringComparison.Ordinal));
        await Assert.That((await rig.NextAsync()).IdText).IsEqualTo("again");

        var again = RelayRig.CallFrame("2");
        await rig.SendAsync(again);

        await Assert.That(await rig.BarrierAsync()).IsEmpty();
        await Assert.That((await background.NextAsync()).Text).IsEqualTo(again);

        // This relay read the record once, when it started, and wrote nothing, since its client listed
        // nothing: the one write is the first relay's.
        await Assert.That(record.Reads - readsBefore).IsEqualTo(1);
        await Assert.That(record.Writes).IsEqualTo(1);
    }

    /// <summary>
    /// The same, with no background there yet, as right after an update that left the list as it was:
    /// the first call is held and passed on when a background appears, never refused.
    /// </summary>
    [Test]
    public async Task AClientThatListedThisSameListHasItsFirstCallHeldWhenThereIsNoBackgroundYet()
    {
        var record = await ListedThroughAnEarlierRelayAsync(RelayRig.ToolList);

        await using var rig = RelayRig.Start(record: record);
        rig.Finder.Absence = new BackgroundAbsence.Starting();

        _ = await rig.InitializeAsync(KnownClients.ClaudeCode, "2.1.290");
        await rig.SettledAsync();

        var call = RelayRig.CallFrame("1");
        await rig.SendAsync(call);

        await Assert.That(await rig.BarrierAsync()).IsEmpty().Because("the first call was refused, not held");

        var background = rig.Finder.Offer();
        await rig.StepAsync(RelayConstants.LookWhileHolding);

        var hello = await background.NextAsync();
        await background.SendAsync(Frames.HelloAnswer(hello.IdText!, FakeBackground.Pid));

        var replay = await background.NextAsync();
        await background.SendAsync(Frames.ReplayAnswer(replay.IdText!));

        await Assert.That((await background.NextAsync()).Method).IsEqualTo("notifications/initialized");
        await PassedOnAfterWaitingAsync(rig, background, call, RelayConstants.LookWhileHolding);
    }

    /// <summary>
    /// A relay started again for a client that listed a different tool list is refused once, with the
    /// notification first, and its next call is passed on.
    /// </summary>
    [Test]
    public async Task AClientThatListedADifferentListIsRefusedOnceAndItsNextCallIsPassedOn()
    {
        var record = await ListedThroughAnEarlierRelayAsync(RelayRig.ToolList);

        await using var rig = RelayRig.Start(toolList: AnUpdatedToolList, record: record);
        var (background, _) = await rig.ConnectedAsync(KnownClients.ClaudeCode);

        await rig.SendAsync(RelayRig.CallFrame("1"));
        var answered = await rig.BarrierAsync();

        await Assert.That(answered.Count).IsEqualTo(2);
        await Assert.That(answered[0].Method).IsEqualTo("notifications/tools/list_changed");
        await Assert.That(answered[1].IdText).IsEqualTo("1");
        await Assert.That(answered[1].IsToolError).IsTrue();
        await Assert.That(answered[1].ToolText).IsEqualTo(SessionErrors.ToolListPredatesThisServer(
            "browser_navigate",
            RelayRig.Facts.Build,
            KnownClients.ClaudeCode,
            ToolSignatures.From(AnUpdatedToolList())));

        var next = RelayRig.CallFrame("2");
        await rig.SendAsync(next);
        await Assert.That((await background.NextAsync()).Text).IsEqualTo(next);

        await Assert.That(rig.Logs.Any(logged => logged.EventId.Id == ListedTheSameListLine)).IsFalse();
    }

    /// <summary>
    /// A record that a program holds open keeps a relay whose client went, and not one that ends for an update: its client
    /// is still there, and what it sends then is read by nobody.
    /// </summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AnUpdatesEndDoesNotWaitForARecordThatIsHeldOpen(bool forAnUpdate)
    {
        var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var rig = RelayRig.Start(record: new FakeToolListRecord { HeldWrite = letGo.Task });
        var (background, _) = await rig.ConnectedAsync(KnownClients.ClaudeCode);

        try
        {
            _ = await rig.ListAsync();

            if (forAnUpdate)
            {
                await background.SendAsync("""{"jsonrpc":"2.0","method":"browserai/end","params":{"now":true,"version":"3.0.0"}}""");
                await WaitUntilAsync(
                    () => rig.Running.IsCompleted || rig.Clock.UntilTheNewestTimerFires() == RelayConstants.LastWordsBound,
                    "the relay neither ended nor waited a moment for its record");
                rig.Clock.Advance(RelayConstants.LastWordsBound);
            }
            else
            {
                rig.EndTheClientsInput();
                await Assert.That(await background.ClosedAsync()).IsTrue();
                rig.Clock.Advance(SessionTimes.RenameBudget);
                await Assert.That(rig.Running.IsCompleted).IsFalse().Because("the relay ended before its record was written");
                letGo.SetResult();
            }

            await Assert.That((await rig.EndedAsync()).Reason).IsEqualTo(forAnUpdate ? RelayEnding.ForAnUpdate : RelayEnding.ClientWentAway);
        }
        finally
        {
            _ = letGo.TrySetResult();
        }
    }

    /// <summary>
    /// The record names the bytes the client was answered, the build and the moment. Only an answered
    /// <c>tools/list</c> writes it, and once in a relay's life.
    /// </summary>
    /// <remarks>
    /// The digest is computed here from the frame as it arrived, sliced by <see cref="JsonSpan"/> and
    /// not by the product, so an engine that records another list than the one it answered fails.
    /// </remarks>
    [Test]
    public async Task TheRecordNamesTheBytesTheClientWasAnsweredAndOnlyAnAnsweredListWritesIt()
    {
        await using var rig = RelayRig.Start();
        var (background, _) = await rig.ConnectedAsync(KnownClients.ClaudeCode);

        // A refused call and a passed-on one change nothing the client holds.
        await rig.SendAsync(RelayRig.CallFrame("1"));
        _ = await rig.BarrierAsync();

        var passed = RelayRig.CallFrame("2");
        await rig.SendAsync(passed);
        await Assert.That((await background.NextAsync()).Text).IsEqualTo(passed);

        await rig.SettledAsync();
        await Assert.That(rig.Record.Writes).IsEqualTo(0);
        await Assert.That(rig.Record.Listed).IsNull();

        var list = await rig.ListAsync();
        await rig.SettledAsync();

        var listed = rig.Record.Listed;

        await Assert.That(rig.Record.Writes).IsEqualTo(1);
        await Assert.That(listed).IsNotNull();
        await Assert.That(listed!.Digest).IsEqualTo(Convert.ToHexStringLower(SHA256.HashData(JsonSpan.MemberOf(list.Bytes, "result"))));
        await Assert.That(listed.Build).IsEqualTo(RelayRig.Facts.Build);
        await Assert.That(listed.ListedAt).IsEqualTo(rig.Clock.GetUtcNow());

        // The same relay answers the same list again, and writes nothing more.
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        await Assert.That(rig.Record.Writes).IsEqualTo(1);
    }

    /// <summary>
    /// A record that cannot be read is no record: the first call before a list is refused, and the
    /// relay says in its log that it could not read the record. The record here names this relay's
    /// list, so a relay that took a failed read for a match would pass the call on.
    /// </summary>
    [Test]
    public async Task ARecordThatCannotBeReadIsNoneAndTheFirstCallIsRefused()
    {
        var record = await ListedThroughAnEarlierRelayAsync(RelayRig.ToolList);
        var readsBefore = record.Reads;
        record.FailsToRead = true;

        await using var rig = RelayRig.Start(record: record);
        _ = await rig.ConnectedAsync(KnownClients.ClaudeCode);

        await rig.SendAsync(RelayRig.CallFrame("1"));
        var answered = await rig.BarrierAsync();

        await Assert.That(answered.Count).IsEqualTo(2);
        await Assert.That(answered[0].Method).IsEqualTo("notifications/tools/list_changed");
        await Assert.That(answered[1].ToolText).IsEqualTo(SessionErrors.ToolListPredatesThisServer(
            "browser_navigate",
            RelayRig.Facts.Build,
            KnownClients.ClaudeCode,
            ToolSignatures.From(RelayRig.ToolList())));

        await Assert.That(record.Reads - readsBefore).IsEqualTo(1);

        var lines = rig.Logs.Where(logged => logged.EventId.Id == RecordUnreadLine).ToList();

        await Assert.That(lines.Count).IsEqualTo(1).Because("a record the relay could not read went unsaid in its log");
        await Assert.That(lines[0].Message).Contains(nameof(InvalidOperationException));
    }

    /// <summary>
    /// A record that a disk does not hand over in time is no record. While the relay waits for it nothing else is
    /// answered, so it waits <see cref="RelayConstants.RecordedListBound"/> and no longer.
    /// </summary>
    [Test]
    public async Task ARecordThatIsNotReadInTimeIsNoneAndTheRelayGoesOn()
    {
        var reading = new TaskCompletionSource<ListedToolList?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var record = new FakeToolListRecord { HeldRead = reading.Task };

        await using var rig = RelayRig.Start(record: record);

        try
        {
            _ = await rig.InitializeAsync(KnownClients.ClaudeCode, "2.1.290");
            await rig.SendAsync(RelayRig.CallFrame("1"));

            var said = rig.BarrierAsync();

            // The engine does not settle while the read runs, so the clock goes on by itself until the ping is answered.
            while (!said.IsCompleted)
            {
                rig.Clock.Advance(RelayConstants.RecordedListBound / 20);
                await Task.Delay(TimeSpan.FromMilliseconds(1));
            }

            var answered = await said;

            await Assert.That(answered.Count).IsEqualTo(2);
            await Assert.That(answered[0].Method).IsEqualTo("notifications/tools/list_changed");
            await Assert.That(answered[1].IdText).IsEqualTo("1");
            await Assert.That(answered[1].ToolText).IsEqualTo(SessionErrors.ToolListPredatesThisServer(
                "browser_navigate",
                RelayRig.Facts.Build,
                KnownClients.ClaudeCode,
                ToolSignatures.From(RelayRig.ToolList())));
            await Assert.That(rig.Logs.Count(logged => logged.EventId.Id == RecordSlowLine)).IsEqualTo(1);
        }
        finally
        {
            reading.SetResult(null);
        }
    }

    /// <summary>
    /// A call that waited for a record which a slow disk handed over late is passed on right behind when it had
    /// come, and so is a call that came behind it. The background would otherwise count its time to answer from
    /// then, and the relay would answer the call before the background has said how to fetch its result.
    /// </summary>
    [Test]
    public async Task CallsThatWaitedForTheRecordArePassedOnBehindWhenTheyHadCome()
    {
        var listed = (await ListedThroughAnEarlierRelayAsync(RelayRig.ToolList)).Listed;
        var reading = new TaskCompletionSource<ListedToolList?>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var rig = RelayRig.Start(record: new FakeToolListRecord { HeldRead = reading.Task });

        try
        {
            var (background, _) = await rig.ConnectedAsync(KnownClients.ClaudeCode);

            var first = RelayRig.CallFrame("1");
            await rig.SendAsync(first);

            // The engine does not settle while the read runs. What tells that the call waits is the timer of its bound.
            await WaitUntilAsync(() => rig.Clock.UntilTheNewestTimerFires() == RelayConstants.RecordedListBound, "the call never waited for the record");

            // Another call stands behind it, for the relay's loop is the one that waits. It waits for less than a second.
            var waited = RelayConstants.RecordedListBound * 0.8;
            var waitedBehindIt = TimeSpan.FromMilliseconds(999);
            rig.Clock.Advance(waited - waitedBehindIt);

            var second = RelayRig.CallFrame("2");
            await rig.SendAsync(second);
            await rig.QueuedAsync(1);

            rig.Clock.Advance(waitedBehindIt);
            reading.SetResult(listed);

            await PassedOnAfterWaitingAsync(rig, background, first, waited);
            await PassedOnAfterWaitingAsync(rig, background, second, waitedBehindIt);

            // The next call waited for nothing.
            var third = RelayRig.CallFrame("3");
            await rig.SendAsync(third);
            await Assert.That((await NextAboutCallsAsync(background)).Text).IsEqualTo(third);
            await Assert.That(await rig.BarrierAsync()).IsEmpty();
        }
        finally
        {
            _ = reading.TrySetResult(null);
        }
    }

    /// <summary>A client whose answer could not be written holds no list, so none is recorded for it.</summary>
    [Test]
    public async Task AListThatCouldNotBeWrittenToTheClientIsNotRecorded()
    {
        var record = new FakeToolListRecord();

        await using (var rig = RelayRig.Start(gated: true, record: record))
        {
            _ = await rig.ConnectedAsync(KnownClients.ClaudeCode);

            rig.Gate!.Break();
            await rig.SendAsync("""{"jsonrpc":"2.0","id":"l1","method":"tools/list"}""");

            await Assert.That((await rig.EndedAsync()).Reason).IsEqualTo(RelayEnding.ClientWentAway);
        }

        await Assert.That(record.Writes).IsEqualTo(0);
    }

    /// <summary>
    /// A list whose record cannot be written is answered all the same, the failure is logged by its
    /// type, and the relay goes on.
    /// </summary>
    [Test]
    public async Task AListWhoseRecordCannotBeWrittenIsAnsweredAllTheSameAndTheFailureIsLogged()
    {
        var record = new FakeToolListRecord { FailsToWrite = true };

        await using var rig = RelayRig.Start(record: record);
        _ = await rig.InitializeAsync(KnownClients.ClaudeCode, "2.1.290");

        var list = await rig.ListAsync();
        await rig.SettledAsync();

        await Assert.That(Json.Same(list.Result, RelayRig.ToolList())).IsTrue();
        await Assert.That(record.Writes).IsEqualTo(1);
        await Assert.That(record.Listed).IsNull();

        var lines = rig.Logs.Where(logged => logged.EventId.Id == ListNotRecordedLine).ToList();

        await Assert.That(lines.Count).IsEqualTo(1).Because("a record the relay could not write went unsaid in its log");
        await Assert.That(lines[0].Message).Contains(nameof(IOException));
        await Assert.That(await rig.BarrierAsync()).IsEmpty();
        await Assert.That(rig.Running.IsCompleted).IsFalse();
    }

    /// <summary>
    /// The record a first relay wrote when it answered its client's <c>tools/list</c> with
    /// <paramref name="toolList"/>, with that relay ended.
    /// </summary>
    private static async Task<FakeToolListRecord> ListedThroughAnEarlierRelayAsync(Func<JsonObject> toolList)
    {
        var record = new FakeToolListRecord();

        await using (var first = RelayRig.Start(toolList: toolList, record: record))
        {
            _ = await first.ConnectedAsync(KnownClients.ClaudeCode);
            _ = await first.ListAsync();
            await first.SettledAsync();
        }

        await Assert.That(record.Listed).IsNotNull().Because("the first relay answered the list and recorded nothing");

        return record;
    }

    /// <summary>
    /// The rig's list as a later build answers it: the same two tools, one of them described
    /// differently.
    /// </summary>
    private static JsonObject AnUpdatedToolList()
    {
        var list = RelayRig.ToolList();
        list["tools"]![1]!["description"] = "Navigate to a URL, as a later build describes it.";
        return list;
    }
}
