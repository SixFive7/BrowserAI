// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text;
using BrowserAI.Background;
using BrowserAI.Interop;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The background's record: written when it starts, marked when it ends cleanly, and read by every relay, so
/// that an end without the mark is a crash any relay can name.
/// </summary>
/// <remarks>
/// Every record is a real file in a scratch folder. The identities are this process's own, or its pid with a
/// creation time it never had, which is what a pid looks like that Windows gave to somebody else.
/// </remarks>
internal sealed class BackgroundRecordTests
{
    private static readonly DateTimeOffset StartedAt = HandWrittenRecord.StartedAt;

    /// <summary>
    /// What a write gets that is to go through. A virus scanner can hold a file that was just written for longer than
    /// <see cref="BackgroundRecord.WriteBound"/>.
    /// </summary>
    private static readonly TimeSpan Patient = TestDefaults.InProcessHang;

    [Test]
    public async Task AStartedRecordNamesThisProcessWholeAndReadsBackAsRunning()
    {
        using var data = await ScratchDirectory.CreateAsync("background-record-started");

        var pipe = BackgroundPipe.NamePrefix + "suite-" + Guid.NewGuid().ToString("N");
        var path = BackgroundRecord.PathFor(data.Path, pipe);

        await Assert.That(path).IsEqualTo(Path.Combine(data.Path, BackgroundRecord.DirectoryName, pipe[(pipe.LastIndexOf('\\', StringComparison.Ordinal) + 1)..] + ".json"));

        var (written, locked) = await BackgroundRecord.StartedAsync(path, "9.9.9-record-tests", @"C:\Users\someone\BrowserAI\current\BrowserAI.exe", StartedAt, Patient);

        await Assert.That(locked).IsTrue();
        await Assert.That(written.ProcessId).IsEqualTo(Environment.ProcessId);
        await Assert.That(written.CreatedFileTime).IsEqualTo(ProcessLiveness.CreationTimeOfThisProcess());
        await Assert.That(written.Ended).IsNull();
        await Assert.That(written.SignedInAt).IsEqualTo(WindowsSession.SignedInAt());

        var read = await BackgroundRecord.ReadAsync(path);

        await Assert.That(read).IsEqualTo(written);
        await Assert.That(read!.StartedAt).IsEqualTo(StartedAt);
        await Assert.That(read.Build).IsEqualTo("9.9.9-record-tests");
        await Assert.That(read.Image).IsEqualTo(@"C:\Users\someone\BrowserAI\current\BrowserAI.exe");
        await Assert.That(read.EndedAt).IsNull();
        await Assert.That(read.ExitCode).IsNull();
        await Assert.That(read.ExitedAt).IsNull();
        await Assert.That(ProcessLiveness.IsAlive(read.ProcessId, read.CreatedFileTime)).IsTrue();

        // One kind of line end, as every other file of BrowserAI.
        await Assert.That(await File.ReadAllTextAsync(path)).DoesNotContain('\r');

        // Characters a file name cannot carry are replaced, and two pipes have two records.
        var odd = BackgroundRecord.PathFor(data.Path, BackgroundPipe.NamePrefix + "suite a:b*c");

        await Assert.That(Path.GetFileName(odd)).IsEqualTo("BrowserAI-Background-suite_a_b_c.json");
        await Assert.That(odd).IsNotEqualTo(path);
    }

    /// <summary>
    /// The identity is the pid with its creation time. Windows reuses a pid within seconds, so a background that
    /// ended must not mark the record of whoever has its number now.
    /// </summary>
    [Test]
    public async Task ACleanEndIsMarkedOnlyOnThisProcesssOwnRecord()
    {
        using var data = await ScratchDirectory.CreateAsync("background-record-clean");

        var path = Path.Combine(data.Path, BackgroundRecord.DirectoryName, "clean.json");
        var created = ProcessLiveness.CreationTimeOfThisProcess();

        // No record: nothing to mark, and nothing is written.
        await Assert.That(await BackgroundRecord.EndedCleanlyAsync(path, BackgroundEnd.Stopped, StartedAt)).IsFalse();
        await Assert.That(File.Exists(path)).IsFalse();

        // This pid, another creation time: somebody else's record.
        await HandWrittenRecord.WriteAsync(path, Environment.ProcessId, created - 1);
        var before = await File.ReadAllBytesAsync(path);

        await Assert.That(await BackgroundRecord.EndedCleanlyAsync(path, BackgroundEnd.Stopped, StartedAt)).IsFalse();
        await Assert.That((await File.ReadAllBytesAsync(path)).SequenceEqual(before)).IsTrue().Because("a record that was not this write's to touch was rewritten");

        // Another pid, this creation time.
        await HandWrittenRecord.WriteAsync(path, Environment.ProcessId + 4, created);
        before = await File.ReadAllBytesAsync(path);

        await Assert.That(await BackgroundRecord.EndedCleanlyAsync(path, BackgroundEnd.SessionEnding, StartedAt)).IsFalse();
        await Assert.That((await File.ReadAllBytesAsync(path)).SequenceEqual(before)).IsTrue().Because("a record that was not this write's to touch was rewritten");

        // This process's own: marked, with how and when.
        _ = await BackgroundRecord.StartedAsync(path, "9.9.9-record-tests", "image", StartedAt, Patient);

        var endedAt = StartedAt.AddHours(3);

        await Assert.That(await BackgroundRecord.EndedCleanlyAsync(path, BackgroundEnd.EndCommand, endedAt, Patient)).IsTrue();

        var read = (await BackgroundRecord.ReadAsync(path))!;

        await Assert.That(read.Ended).IsEqualTo(BackgroundEnd.EndCommand);
        await Assert.That(read.EndedAt).IsEqualTo(endedAt);
        await Assert.That(read.ProcessId).IsEqualTo(Environment.ProcessId);
        await Assert.That(read.StartedAt).IsEqualTo(StartedAt);
    }

    /// <summary>
    /// A relay that held a handle on the background writes its exit code, and the first relay that finds it gone
    /// writes when. Neither may make a clean end read as a crash.
    /// </summary>
    [Test]
    public async Task AnExitIsWrittenOnlyForTheIdentityItNamesAndOnlyWhenNoCleanEndIsRecorded()
    {
        using var data = await ScratchDirectory.CreateAsync("background-record-exited");

        var path = Path.Combine(data.Path, BackgroundRecord.DirectoryName, "exited.json");
        const int Pid = 31337;
        const long Created = 133_700_000_000_000_000;
        var exitedAt = StartedAt.AddMinutes(42);
        var found = exitedAt.AddDays(1);

        await Assert.That(await BackgroundRecord.ExitedAsync(path, Pid, Created, 3, exitedAt, found)).IsFalse().Because("there is no record to write into");
        await Assert.That(File.Exists(path)).IsFalse();

        await HandWrittenRecord.WriteAsync(path, Pid, Created);
        var before = await File.ReadAllBytesAsync(path);

        // Another identity: neither the pid nor the creation time may differ.
        await Assert.That(await BackgroundRecord.ExitedAsync(path, Pid + 1, Created, 3, exitedAt, found)).IsFalse();
        await Assert.That(await BackgroundRecord.ExitedAsync(path, Pid, Created + 1, 3, exitedAt, found)).IsFalse();
        await Assert.That((await File.ReadAllBytesAsync(path)).SequenceEqual(before)).IsTrue().Because("a record that was not this write's to touch was rewritten");

        // Its own: the exit code and the time.
        await Assert.That(await BackgroundRecord.ExitedAsync(path, Pid, Created, unchecked((int)0xC0000005), exitedAt, found, Patient)).IsTrue();

        var crashed = (await BackgroundRecord.ReadAsync(path))!;

        await Assert.That(crashed.ExitCode).IsEqualTo(unchecked((int)0xC0000005));
        await Assert.That(crashed.ExitedAt).IsEqualTo(exitedAt);
        await Assert.That(crashed.Ended).IsNull();

        // A relay that found it gone and could read no code writes the time alone.
        await HandWrittenRecord.WriteAsync(path, Pid, Created);

        await Assert.That(await BackgroundRecord.ExitedAsync(path, Pid, Created, exitCode: null, endedAt: null, found, Patient)).IsTrue();
        await Assert.That((await BackgroundRecord.ReadAsync(path))!.ExitCode).IsNull();
        await Assert.That((await BackgroundRecord.ReadAsync(path))!.ExitedAt).IsEqualTo(found);

        // The next one that finds it gone keeps that time. One that was connected knows when it ended, and that time
        // and the code stay.
        await BackgroundRecord.ExitedAsync(path, Pid, Created, exitCode: null, endedAt: null, found.AddDays(1), Patient);
        await Assert.That((await BackgroundRecord.ReadAsync(path))!.ExitedAt).IsEqualTo(found);

        await BackgroundRecord.ExitedAsync(path, Pid, Created, 3, exitedAt, found.AddDays(2), Patient);
        await BackgroundRecord.ExitedAsync(path, Pid, Created, exitCode: null, endedAt: null, found.AddDays(3), Patient);

        await Assert.That((await BackgroundRecord.ReadAsync(path))!.ExitCode).IsEqualTo(3);
        await Assert.That((await BackgroundRecord.ReadAsync(path))!.ExitedAt).IsEqualTo(exitedAt);

        // A record that says it ended cleanly is never written over.
        await HandWrittenRecord.WriteAsync(path, Pid, Created, ended: nameof(BackgroundEnd.SessionEnding));
        before = await File.ReadAllBytesAsync(path);

        await Assert.That(await BackgroundRecord.ExitedAsync(path, Pid, Created, 1, exitedAt, found)).IsFalse();
        await Assert.That((await File.ReadAllBytesAsync(path)).SequenceEqual(before)).IsTrue().Because("a record that was not this write's to touch was rewritten");
        await Assert.That((await BackgroundRecord.ReadAsync(path))!.Ended).IsEqualTo(BackgroundEnd.SessionEnding);
    }

    /// <summary>A missing folder too: a person's start on a PC where no background ever ran must not fail.</summary>
    [Test]
    public async Task AClearedRecordIsGoneAndClearingNothingIsNothingToDo()
    {
        using var data = await ScratchDirectory.CreateAsync("background-record-clear");

        var path = Path.Combine(data.Path, BackgroundRecord.DirectoryName, "cleared.json");
        var (record, _) = await BackgroundRecord.StartedAsync(path, "9.9.9-record-tests", "image", StartedAt, Patient);

        // The record of another background, which started after the caller looked, stays.
        _ = await BackgroundRecord.ClearAsync(path, record with { CreatedFileTime = record.CreatedFileTime - 1 });
        await Assert.That(await BackgroundRecord.ReadAsync(path)).IsEqualTo(record);

        await Assert.That(await BackgroundRecord.ClearAsync(path, record, Patient)).IsTrue();

        await Assert.That(File.Exists(path)).IsFalse();
        await Assert.That(await BackgroundRecord.ReadAsync(path)).IsNull();

        // Again, with the folder still there and the file gone.
        _ = await BackgroundRecord.ClearAsync(path, record, Patient);

        // And with no folder at all.
        _ = await BackgroundRecord.ClearAsync(Path.Combine(data.Path, "no-such-folder", BackgroundRecord.DirectoryName, "never.json"), record);

        await Assert.That(Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(path)!)).IsEmpty();
    }

    /// <summary>
    /// A relay writes how its background ended while the next background starts and writes its own record. The relay looks
    /// whose record it is under the lock it writes under, so it never writes over the new one.
    /// </summary>
    [Test]
    public async Task AnExitThatIsWrittenWhileTheNextBackgroundStartsLeavesThatOnesRecord()
    {
        using var data = await ScratchDirectory.CreateAsync("background-record-next");

        var path = Path.Combine(data.Path, BackgroundRecord.DirectoryName, "next.json");
        const int Gone = 31337;
        const int Next = 31341;
        const long Created = 133_700_000_000_000_000;

        await HandWrittenRecord.WriteAsync(path, Gone, Created);

        using var mutex = MachineMutex.Create(BackgroundRecord.LockNameFor(path));
        var exiting = Task.FromResult(true);
        byte[] written;

        try
        {
            await using var hold = await mutex.HoldAsync(TimeSpan.Zero);

            await Assert.That(hold.Held).IsTrue();

            // The relay waits for the lock for as long as the write below can take, and so looks at the record after it.
            exiting = BackgroundRecord.ExitedAsync(path, Gone, Created, 3, StartedAt.AddMinutes(42), StartedAt.AddMinutes(43), Patient);

            // The next background's own write, which has the lock.
            await HandWrittenRecord.WriteAsync(path, Next, Created);
            written = await File.ReadAllBytesAsync(path);
        }
        finally
        {
            // A test that failed above lets the relay end before its folder goes.
            await ((Task)exiting.WaitAsync(TestDefaults.InProcessHang)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        await Assert.That(await exiting.WaitAsync(TestDefaults.InProcessHang)).IsFalse()
            .Because("the end of one background was written although the record was already the next one's");
        await Assert.That((await File.ReadAllBytesAsync(path)).SequenceEqual(written)).IsTrue();
    }

    /// <summary>
    /// Without the lock a relay cannot know what another process is writing at that moment. The next background needs its
    /// record more than anybody needs the line of the last one's end, so the relay leaves the record as it is.
    /// </summary>
    [Test]
    public async Task AnExitThatDoesNotGetTheLockWritesNothing()
    {
        using var data = await ScratchDirectory.CreateAsync("background-record-no-lock");

        var path = Path.Combine(data.Path, BackgroundRecord.DirectoryName, "no-lock.json");
        const int Gone = 31337;
        const long Created = 133_700_000_000_000_000;

        await HandWrittenRecord.WriteAsync(path, Gone, Created);
        var before = await File.ReadAllBytesAsync(path);

        using var mutex = MachineMutex.Create(BackgroundRecord.LockNameFor(path));

        await using (var hold = await mutex.HoldAsync(TimeSpan.Zero))
        {
            await Assert.That(hold.Held).IsTrue();
            await Assert.That(await BackgroundRecord.ExitedAsync(path, Gone, Created, 3, StartedAt.AddMinutes(42), StartedAt.AddMinutes(43), TimeSpan.Zero)).IsFalse();
        }

        await Assert.That((await File.ReadAllBytesAsync(path)).SequenceEqual(before)).IsTrue()
            .Because("a relay that did not get the lock wrote into a record that somebody else was changing");
    }

    /// <summary>
    /// A person's start that does not get the lock leaves the record of a crash. The next background can be writing its own
    /// at that moment, and that one would go with it.
    /// </summary>
    [Test]
    public async Task AClearThatDoesNotGetTheLockRemovesNothing()
    {
        using var data = await ScratchDirectory.CreateAsync("background-record-clear-no-lock");

        var path = Path.Combine(data.Path, BackgroundRecord.DirectoryName, "clear-no-lock.json");

        await HandWrittenRecord.GoneAsync(path);

        var crashed = (await BackgroundRecord.ReadAsync(path))!;

        using var mutex = MachineMutex.Create(BackgroundRecord.LockNameFor(path));

        await using (var hold = await mutex.HoldAsync(TimeSpan.Zero))
        {
            await Assert.That(hold.Held).IsTrue();
            await Assert.That(await BackgroundRecord.ClearAsync(path, crashed, TimeSpan.Zero)).IsFalse();
        }

        await Assert.That(await BackgroundRecord.ReadAsync(path)).IsEqualTo(crashed);
    }

    /// <summary>
    /// The record can be open in another program that shares it with nobody, at the one moment that a background has to name
    /// its end. The background waits for that program, or the next relay reads a crash.
    /// </summary>
    [Test]
    public async Task ACleanEndWaitsForAProgramThatLetsNobodyReadTheRecord()
    {
        using var data = await ScratchDirectory.CreateAsync("background-record-end-held");

        var path = Path.Combine(data.Path, BackgroundRecord.DirectoryName, "end-held.json");

        _ = await BackgroundRecord.StartedAsync(path, "9.9.9-record-tests", "image", StartedAt, Patient);
        await TestFiles.WaitUntilOthersLetGoAsync(path);

        Task<bool> ending;
        var refused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Nothing else says that the first read has met the program: the background waits it out without a word.
        void onFirstChance(object? sender, FirstChanceExceptionEventArgs thrown)
        {
            if (thrown.Exception is IOException && thrown.Exception.Message.Contains(path, StringComparison.OrdinalIgnoreCase))
            {
                _ = refused.TrySetResult();
            }
        }

        AppDomain.CurrentDomain.FirstChanceException += onFirstChance;

        try
        {
            await using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, bufferSize: 1, FileOptions.Asynchronous))
            {
                // With more time than the program's own bound, because the test itself can be late to let the record go.
                ending = Task.Run(() => BackgroundRecord.EndedCleanlyAsync(path, BackgroundEnd.SessionEnding, StartedAt.AddHours(1), TestDefaults.InProcessHang));

                await refused.Task.WaitAsync(TestDefaults.InProcessHang);
            }
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= onFirstChance;
        }

        await Assert.That(await ending.WaitAsync(TestDefaults.InProcessHang)).IsTrue().Because("a background that could not read its record at once gave it up");
        await Assert.That((await BackgroundRecord.ReadAsync(path))!.Ended).IsEqualTo(BackgroundEnd.SessionEnding);
    }

    /// <summary>
    /// A background that waited its whole time for the lock writes its start without it. A relay that has the lock can
    /// have looked at the record before that and be late with its own write, for as long as a slow disk takes.
    /// </summary>
    [Test]
    public async Task AnExitThatIsLateLeavesTheRecordThatTheNextBackgroundWroteWithoutTheLock()
    {
        using var data = await ScratchDirectory.CreateAsync("background-record-late-exit");

        var path = Path.Combine(data.Path, BackgroundRecord.DirectoryName, "late-exit.json");
        const int Gone = 31337;
        const int Next = 31341;
        const long Created = 133_700_000_000_000_000;

        await HandWrittenRecord.WriteAsync(path, Gone, Created);

        // Open to a reader, so that the relay gets as far as the last step of its write and no further. It stays open until
        // the relay has given up: on a busy PC the rename of a try can come long after its look at the record, and one that
        // looked before the new record was there still has to be refused.
        await using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 1, FileOptions.Asynchronous))
        {
            var exiting = BackgroundRecord.ExitedAsync(path, Gone, Created, 3, StartedAt.AddMinutes(42), StartedAt.AddMinutes(43), Patient);

            await WaitUntilAsync(() => exiting.IsCompleted || Beside(path).Contains(".tmp", StringComparison.Ordinal), "the relay never came to its write");

            // The relay looks at the record now and then, and nobody can write into it in that moment.
            await WaitUntilAsync(
                async () =>
                {
                    try
                    {
                        await HandWrittenRecord.WriteAsync(path, Next, Created);
                        return true;
                    }
                    catch (IOException)
                    {
                        return false;
                    }
                },
                "the next background's record could not be written");

            await Assert.That(await exiting.WaitAsync(TestDefaults.InProcessHang)).IsFalse()
                .Because("the end of one background was written over the record of the next one, which then has no record to end in");
        }

        await Assert.That((await BackgroundRecord.ReadAsync(path))!.ProcessId).IsEqualTo(Next);
        await Assert.That(Beside(path)).IsEqualTo(Path.GetFileName(path)).Because("a write that was not made left a file of its own beside the record");
    }

    /// <summary>
    /// The safe direction: a relay then says that no background runs and not that one crashed, and a person's
    /// start starts one.
    /// </summary>
    [Test]
    public async Task ARecordThatCannotBeReadIsReadAsNoRecord()
    {
        using var data = await ScratchDirectory.CreateAsync("background-record-unreadable");

        var path = Path.Combine(data.Path, BackgroundRecord.DirectoryName, "unreadable.json");

        await Assert.That(await BackgroundRecord.ReadAsync(path)).IsNull().Because("the folder does not exist");

        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        await Assert.That(await BackgroundRecord.ReadAsync(path)).IsNull().Because("the file does not exist");

        string[] unreadable =
        [
            string.Empty,
            "not a record at all",
            """{"pid":7,"created":1,"startedAt":"2026-10-09T06:00:00.0000000+00:00","build":"9.9.9""",
            "[]",
            "{}",
            """{"created":1,"startedAt":"2026-10-09T06:00:00.0000000+00:00","build":"9.9.9","image":"x"}""",
            """{"pid":"seven","created":1,"startedAt":"2026-10-09T06:00:00.0000000+00:00","build":"9.9.9","image":"x"}""",
            """{"pid":7,"startedAt":"2026-10-09T06:00:00.0000000+00:00","build":"9.9.9","image":"x"}""",
            """{"pid":7,"created":1,"startedAt":"yesterday at six","build":"9.9.9","image":"x"}""",
            """{"pid":7,"created":1,"startedAt":42,"build":"9.9.9","image":"x"}""",
            """{"pid":7,"created":1,"startedAt":null,"build":"9.9.9","image":"x"}""",
            """{"pid":7,"created":1,"startedAt":"2026-10-09T06:00:00.0000000+00:00","build":"9.9.9","image":"x","exitedAt":"not a time"}""",
        ];

        foreach (var text in unreadable)
        {
            await File.WriteAllTextAsync(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            await Assert.That(await BackgroundRecord.ReadAsync(path)).IsNull().Because($"'{text}' was read as a record");
        }

        // The control: a record in the same shape reads back.
        await HandWrittenRecord.WriteAsync(path, 7, 1, ended: nameof(BackgroundEnd.Update));

        var readable = await BackgroundRecord.ReadAsync(path);

        await Assert.That(readable).IsNotNull();
        await Assert.That(readable!.ProcessId).IsEqualTo(7);
        await Assert.That(readable.Ended).IsEqualTo(BackgroundEnd.Update);
    }

    /// <summary>
    /// A member of another kind counts as not there, and of a name twice the last one counts. A member that is of its
    /// kind and cannot be read makes the whole record unreadable: half of a surrogate pair, a text that is no time, and
    /// a number that is no whole one or too large.
    /// </summary>
    [Test]
    [Arguments(""" "ended":null,"endedAt":null,"exitCode":null,"exitedAt":null,"refused":null,"signedInAt":null """, "")]
    [Arguments(""" "ended":7,"endedAt":7,"exitCode":"5","exitedAt":7,"refused":"data","signedInAt":"5" """, "")]
    [Arguments(""" "ended":["Stopped"],"endedAt":{},"exitCode":[5],"exitedAt":[],"refused":[],"signedInAt":true """, "")]
    [Arguments(""" "ended":"Update","ended":"Stopped" """, "Stopped")]
    [Arguments(""" "ended":"Stopped","ended":7 """, "")]
    [Arguments(""" "exitCode":-5,"signedInAt":5 """, "-5 5")]
    [Arguments(""" "ended":"\ud83d" """, "(none)")]
    [Arguments(""" "endedAt":"\ud83d" """, "(none)")]
    [Arguments(""" "endedAt":"" """, "(none)")]
    [Arguments(""" "exitedAt":"\ud83d" """, "(none)")]
    [Arguments(""" "exitCode":1.5 """, "(none)")]
    [Arguments(""" "exitCode":5000000000 """, "(none)")]
    [Arguments(""" "signedInAt":1.5 """, "(none)")]
    [Arguments(""" "refused":{"which":"data","root":"r","why":"w","remedy":"m"} """, "r")]
    [Arguments(""" "refused":{"which":7,"root":"r","why":"w","remedy":"m"} """, "")]
    [Arguments(""" "refused":{"which":"data","root":7,"why":"w","remedy":"m"} """, "")]
    [Arguments(""" "refused":{"which":"data","root":"r","why":null,"remedy":"m"} """, "")]
    [Arguments(""" "refused":{"which":"data","root":"r","why":"w","remedy":""} """, "")]
    [Arguments(""" "refused":{"which":"data","root":"r","why":"w","remedy":"\ud83d"} """, "(none)")]
    public async Task AnOddMemberOfARecordCountsAsNotThereOrMakesTheRecordUnreadable(string members, string reads)
    {
        using var data = await ScratchDirectory.CreateAsync("background-record-odd");

        var path = Path.Combine(data.Path, "odd.json");

        await File.WriteAllTextAsync(path, """{"pid":7,"created":1,"startedAt":"2026-10-09T06:00:00.0000000+00:00","build":"9.9.9","image":"x",""" + members + "}");

        await Assert.That(await Json.ReadingAsync(async () => await BackgroundRecord.ReadAsync(path) is { } state
            ? string.Join(' ', new object?[] { state.Ended, state.EndedAt, state.ExitCode, state.ExitedAt, state.Refusal?.Root, state.SignedInAt }.Where(static value => value is not null))
            : null)).IsEqualTo(reads);
    }

    /// <summary>
    /// An end this build does not know was written by a later one, and read as no end it would be a crash. A name
    /// is read exactly: <see cref="Enum.TryParse{TEnum}(string?, out TEnum)"/> would take a number or a list of
    /// names for a known end.
    /// </summary>
    [Test]
    public async Task ARefusalReadsBackWholeAndAnEndThisBuildDoesNotKnowIsStillAnEnd()
    {
        using var data = await ScratchDirectory.CreateAsync("background-record-refused");

        var path = Path.Combine(data.Path, BackgroundRecord.DirectoryName, "refused.json");
        var refusal = new BrowserAI.Hosting.RootRefusal(
            BrowserAI.Hosting.JudgedRoot.Data,
            @"D:\Shared\BrowserAI",
            "it is outside this user's profile, so it is not per-user storage",
            @"give BrowserAI a data root under 'C:\Users\someone'.");

        var written = await BackgroundRecord.RefusedAsync(path, "9.9.9-record-tests", "image", refusal, StartedAt, Patient);
        var read = (await BackgroundRecord.ReadAsync(path))!;

        await Assert.That(read).IsEqualTo(written);
        await Assert.That(read.ProcessId).IsEqualTo(Environment.ProcessId);
        await Assert.That(read.Ended).IsEqualTo(BackgroundEnd.Refused);
        await Assert.That(read.EndedAt).IsEqualTo(StartedAt);
        await Assert.That(read.Refusal).IsEqualTo(refusal);

        // A refusal missing one of its parts is a refusal with no parts, and still a refusal.
        var partial = (await File.ReadAllTextAsync(path)).Replace("\"remedy\"", "\"remedies\"", StringComparison.Ordinal);
        await File.WriteAllTextAsync(path, partial, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        await Assert.That((await BackgroundRecord.ReadAsync(path))!.Ended).IsEqualTo(BackgroundEnd.Refused);
        await Assert.That((await BackgroundRecord.ReadAsync(path))!.Refusal).IsNull();

        // A later build's end: a clean end, whatever it is called.
        foreach (var unknown in new[] { "SomethingALaterBuildWrites", "3", "Stopped, Update", "stopped" })
        {
            await HandWrittenRecord.WriteAsync(path, 7, 1, ended: unknown);

            await Assert.That((await BackgroundRecord.ReadAsync(path))!.Ended).IsEqualTo(BackgroundEnd.Unrecognised).Because($"'{unknown}' read as something else");
        }

        // An empty name is no end, and so is no name: a crash.
        await HandWrittenRecord.WriteAsync(path, 7, 1, ended: string.Empty);

        await Assert.That((await BackgroundRecord.ReadAsync(path))!.Ended).IsNull();

        await HandWrittenRecord.WriteAsync(path, 7, 1);

        await Assert.That((await BackgroundRecord.ReadAsync(path))!.Ended).IsNull();
    }

    /// <summary>
    /// The record is written to a file beside it and renamed over it, so a reader meets the old record or the
    /// new one. A write in place would truncate the file under a reader that has it open.
    /// </summary>
    /// <remarks>
    /// Windows renames a file over another only when nobody has the target open, whatever the reader shares, so a
    /// write waits for a reader for at most <see cref="BackgroundRecord.WriteBound"/>.
    /// </remarks>
    [Test]
    public async Task AReaderOfTheRecordReadsItWholeWhateverAWriteDoes()
    {
        using var data = await ScratchDirectory.CreateAsync("background-record-whole");

        var path = Path.Combine(data.Path, BackgroundRecord.DirectoryName, "whole.json");

        _ = await BackgroundRecord.StartedAsync(path, "9.9.9-record-tests", "image", StartedAt, Patient);

        var old = await File.ReadAllBytesAsync(path);
        string written;

        // A reader that opened the record before the write, sharing it as widely as a reader can.
        await using (var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous))
        {
            try
            {
                written = await BackgroundRecord.EndedCleanlyAsync(path, BackgroundEnd.Stopped, StartedAt.AddHours(1)) ? "written" : "not this process's record";
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                written = $"refused: {failure.GetType().Name}, {failure.Message}";
            }

            var seen = new byte[old.Length + 1024];
            var length = 0;
            int read;

            while ((read = await reader.ReadAsync(seen.AsMemory(length))) > 0)
            {
                length += read;
            }

            await Assert.That(seen.Take(length).SequenceEqual(old)).IsTrue()
                .Because($"a reader that had the record open met a record that was being written; the write was {written}");
        }

        // The reader has gone: the write goes through, whole.
        var endedAt = StartedAt.AddHours(2);

        await Assert.That(await BackgroundRecord.EndedCleanlyAsync(path, BackgroundEnd.Stopped, endedAt, Patient)).IsTrue();

        var record = (await BackgroundRecord.ReadAsync(path))!;

        await Assert.That(record.Ended).IsEqualTo(BackgroundEnd.Stopped);
        await Assert.That(record.EndedAt).IsEqualTo(endedAt);
        await Assert.That(string.Join(" | ", Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(path)!).Select(Path.GetFileName)))
            .IsEqualTo(Path.GetFileName(path)).Because("a write left a file of its own beside the record");
    }

    [Test]
    public async Task AWriteWaitsOutAReaderAndOneThatCannotGetThroughLeavesNothingBesideTheRecord()
    {
        using var data = await ScratchDirectory.CreateAsync("background-record-waits");

        var path = Path.Combine(data.Path, BackgroundRecord.DirectoryName, "waits.json");

        _ = await BackgroundRecord.StartedAsync(path, "9.9.9-record-tests", "image", StartedAt, Patient);

        Task<bool> ending;

        // A reader that opened the record as BackgroundRecord.ReadAsync does, held for a tenth of the bound. This write
        // has more time than the bound, because the test itself can be late to let the reader go.
        await using (var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, FileOptions.Asynchronous))
        {
            ending = Task.Run(() => BackgroundRecord.EndedCleanlyAsync(path, BackgroundEnd.Stopped, StartedAt.AddHours(1), TestDefaults.InProcessHang));

            await Task.Delay(BackgroundRecord.WriteBound / 10);

            await Assert.That(ending.IsCompleted).IsFalse()
                .Because("a write did not wait for a reader that held the record");
        }

        await Assert.That(await ending.WaitAsync(TestDefaults.InProcessHang)).IsTrue();
        await Assert.That((await BackgroundRecord.ReadAsync(path))!.Ended).IsEqualTo(BackgroundEnd.Stopped);
        await Assert.That(Beside(path)).IsEqualTo(Path.GetFileName(path)).Because("a write that waited left a file of its own beside the record");

        // A reader that holds it past the program's own bound: the write waits for that long, gives up, and the record is as
        // it was.
        await using (var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, FileOptions.Asynchronous))
        {
            var waited = Stopwatch.StartNew();

            await Assert.That(await BackgroundRecord.EndedCleanlyAsync(path, BackgroundEnd.Update, StartedAt.AddHours(2))).IsFalse();
            await Assert.That(waited.Elapsed).IsGreaterThan(BackgroundRecord.WriteBound / 2);
        }

        await Assert.That((await BackgroundRecord.ReadAsync(path))!.Ended).IsEqualTo(BackgroundEnd.Stopped);
        await Assert.That(Beside(path)).IsEqualTo(Path.GetFileName(path)).Because("a write that gave up left a file of its own beside the record");
    }

    /// <summary>A person's start removes the record of a crash at a moment when any relay may be reading it.</summary>
    [Test]
    public async Task AClearWaitsOutAReaderOfTheRecord()
    {
        using var data = await ScratchDirectory.CreateAsync("background-record-clear-waits");

        var path = Path.Combine(data.Path, BackgroundRecord.DirectoryName, "clear-waits.json");
        var (record, _) = await BackgroundRecord.StartedAsync(path, "9.9.9-record-tests", "image", StartedAt, Patient);

        Task clearing;

        await using (var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, FileOptions.Asynchronous))
        {
            // With more time than the bound, because the test itself can be late to let the reader go.
            clearing = Task.Run(() => BackgroundRecord.ClearAsync(path, record, TestDefaults.InProcessHang));

            await Task.Delay(BackgroundRecord.WriteBound / 10);

            await Assert.That(clearing.IsCompleted).IsFalse()
                .Because("a clear did not wait for a reader that held the record");
        }

        await clearing.WaitAsync(TestDefaults.InProcessHang);
        await Assert.That(File.Exists(path)).IsFalse();

        // As a person's start calls it, with the program's own bound: it waits for that long before it gives up.
        (record, _) = await BackgroundRecord.StartedAsync(path, "9.9.9-record-tests", "image", StartedAt, Patient);

        await using (var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, FileOptions.Asynchronous))
        {
            var waited = Stopwatch.StartNew();
            var refused = await Assert.That(() => BackgroundRecord.ClearAsync(path, record)).Throws<Exception>();

            await Assert.That(refused is IOException or UnauthorizedAccessException).IsTrue().Because(refused!.ToString());
            await Assert.That(waited.Elapsed).IsGreaterThan(BackgroundRecord.WriteBound / 2).Because("a reader that has the record for a moment kept a person's start from clearing it");
        }

        await Assert.That(await BackgroundRecord.ReadAsync(path)).IsEqualTo(record);
    }

    /// <summary>Every name in the record's folder, joined.</summary>
    private static string Beside(string path) =>
        string.Join(" | ", Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(path)!).Select(Path.GetFileName));
}
