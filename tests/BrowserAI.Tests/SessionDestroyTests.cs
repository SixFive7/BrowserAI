// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Security.AccessControl;
using System.Text.Json.Nodes;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// What <c>browserai_destroy</c> promises: the directory stays owned for as long as any of it is on
/// disk, and what could not be removed is named and counted.
/// </summary>
internal sealed class SessionDestroyTests
{
    /// <summary>
    /// A destroy deletes in two passes, and the directory is held in another way in each. In the first the lock
    /// file is still open. Windows deletes no file that this process holds open, so the second lets it go, and
    /// holds the directory's gate instead. A peer that got in during either would start a browser in a folder
    /// that is being deleted.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Both passes are held still, so that the peer asks inside them and not beside them. The first is held at its
    /// end: the destroy waits there for the gate, which this test has. The second goes on for as long as somebody
    /// has the record open, and this test has it open all the time, as a look into the session does.
    /// </para>
    /// <para>
    /// The test asks for the gate while the destroy has it, and Windows gives a mutex to whoever waits for it.
    /// When the PC starts the waiting thread too late, the destroy is past its first pass before it waits. Such
    /// a run says nothing about that pass, so it runs again.
    /// </para>
    /// </remarks>
    [Test]
    public async Task DestroyKeepsTheDirectoryOwnedForAsLongAsAnyOfItIsStillOnDisk()
    {
        const int Attempts = 20;

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, heldRecordPatience: TestDefaults.InProcessHang);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            if (await APeerIsKeptOutOfBothPassesAsync(rig, SessionPath.For(Path.Combine(sessions.Root, $"destroyed-while-a-peer-asks-{attempt.ToString(CultureInfo.InvariantCulture)}"))))
            {
                await OutputLine.SayAsync($"The destroy was held at the end of its first pass at try {attempt.ToString(CultureInfo.InvariantCulture)} of {Attempts.ToString(CultureInfo.InvariantCulture)}.");
                return;
            }
        }

        Assert.Fail($"In {Attempts} attempts the destroy was never held at the end of its first pass, so nothing was seen of that pass.");
    }

    /// <summary>
    /// One destroy with a peer in both of its passes, or <see langword="false"/> when it was past the first before
    /// the peer had the gate.
    /// </summary>
    private static async Task<bool> APeerIsKeptOutOfBothPassesAsync(McpTestHarness rig, SessionPath location)
    {
        SessionFolders.Create(location);

        var made = await SessionLock.TryAcquireAsync(
            location,
            new SessionLockRequest { Browser = ProvisionedBrowsers.Chromium, Purpose = "destroyed while a peer tries to take the directory" },
            NullLogger.Instance);

        await made.Acquired!.DisposeAsync();

        // The first pass deletes a folder's files before its folders, and the folders by name. When this one is
        // gone, all is gone that the pass can delete.
        var last = Path.Combine(location.FullPath, "zzz-the-last-to-go");

        _ = Directory.CreateDirectory(last);
        await File.WriteAllTextAsync(Path.Combine(last, "a-file.bin"), "planted for the delete pass");

        // The control: the call that the stray sweep takes a directory with does take this one.
        var (refusal, held) = await SessionLock.TryHoldUnownedAsync(location);

        held?.Dispose();
        await Assert.That(refusal).IsNull();

        using var gate = MachineMutex.Create(location.MutexName);
        using var record = SqliteDatabase.OpenForWriting(location.DataFile);

        // The destroy writes into the record as it takes the directory, and it has the lock file and the gate by
        // then. It waits for this transaction with both in hand.
        record.Execute("BEGIN IMMEDIATE;");

        var destroying = CallAsync(rig, SessionToolSurface.Destroy, new JsonObject
        {
            ["why"] = "the suite exercising this call",
            ["directory"] = location.FullPath,
        });

        await WaitUntilAsync(
            () => destroying.IsCompleted || LockFile.Probe(location.LockFile).State is LockFileState.Held,
            "the destroy never took the directory");
        await Assert.That(destroying.IsCompleted).IsFalse().Because(destroying.IsCompleted ? LinesOf(await destroying) : string.Empty);

        var queued = gate.HoldAsync(LockScopes.PerDirectoryGate);

        record.Execute("ROLLBACK;");

        // While the record is open here, the second pass does not end and does not give the gate away. So this
        // test has the gate before that pass, or the lock file goes first.
        await WaitUntilAsync(
            () => queued.IsCompleted || LockFile.Probe(location.LockFile).State is LockFileState.Free,
            "the destroy neither gave the gate away nor reached its second pass");

        if (!queued.IsCompleted)
        {
            record.Dispose();
            _ = await destroying;
            await (await queued).DisposeAsync();

            return false;
        }

        await using (var ours = await queued)
        {
            await Assert.That(ours.Held).IsTrue();
            await WaitUntilAsync(
                () => destroying.IsCompleted || !Directory.Exists(last),
                "the first pass did not delete what was planted for it");
            await Assert.That(destroying.IsCompleted).IsFalse().Because("the destroy went on without the gate that this test holds");

            var kept = WhatKeepsAPeerOut(location);

            await Assert.That(kept is not null && RenameWindow.IsSharingViolation(kept)).IsTrue()
                .Because($"the lock file was not held during the first pass: {kept?.Message ?? "a peer opened it"}");
        }

        await WaitUntilAsync(
            () => destroying.IsCompleted || LockFile.Probe(location.LockFile).State is LockFileState.Free,
            "the second pass did not delete the lock file");
        await Assert.That(destroying.IsCompleted).IsFalse().Because("the destroy ended while its record was still held open");

        await using (var peer = await gate.HoldAsync(LockScopes.NeverWaits))
        {
            await Assert.That(peer.Held).IsFalse().Because("the gate was free while the second pass was deleting the directory");
        }

        // The end of the look lets the second pass delete the record.
        record.Dispose();

        var destroyed = await destroying;

        await Assert.That((bool?)destroyed["isError"]).IsNotEqualTo(true).Because(LinesOf(destroyed));
        await Assert.That(Directory.Exists(location.FullPath)).IsFalse();

        // The control: the same question is answered with yes once the destroy is done.
        await using (var peer = await gate.HoldAsync(LockScopes.NeverWaits))
        {
            await Assert.That(peer.Held).IsTrue();
        }

        return true;
    }

    /// <summary>How Windows refuses the open that takes a directory, or <see langword="null"/> when it does not.</summary>
    private static IOException? WhatKeepsAPeerOut(SessionPath location)
    {
        try
        {
            LockFile.Hold(location.LockFile).Dispose();

            return null;
        }
        catch (IOException refused)
        {
            return refused;
        }
    }

    /// <summary>
    /// A partial destroy is an error, because a caller that reads only the flag must not take it for a
    /// complete one.
    /// </summary>
    [Test]
    public async Task ADestroyThatCannotRemoveEverythingNamesWhatSurvivedAndSaysHowMany()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "destroyed-while-something-holds-a-file");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "destroyed while this test holds one of its files open",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var held = Path.Combine(directory, "something-still-has-this-open.bin");
        JsonObject destroyed;

        await using (var handle = new FileStream(held, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 4096, FileOptions.Asynchronous))
        {
            await handle.WriteAsync("held open for the whole of the destroy"u8.ToArray());
            await handle.FlushAsync();

            destroyed = await CallAsync(rig, SessionToolSurface.Destroy, new JsonObject
            {
                ["why"] = "the suite exercising this call",
                ["directory"] = directory,
            });

            await Assert.That((bool?)destroyed["isError"]).IsTrue();

            var answer = LinesOf(destroyed);

            // The same contract FirefoxSessionTests holds a real Firefox to.
            await DestroyAnswer.AccountsForWhatItLeftAsync(answer, (bool?)destroyed["isError"], directory);

            // Without these three the error invites a retry, which finds no session and is refused.
            await Assert.That(answer).Contains("IS destroyed").Because(answer);
            await Assert.That(answer).Contains($"Do NOT call {SessionToolSurface.Destroy}").Because(answer);
            await Assert.That(answer).Contains("wait for whatever still holds those files to exit").Because(answer);

            // Everything above also holds for an answer that names some other file.
            var listed = DestroyAnswer.SurvivorsNamedIn(answer)?.Listed ?? [];

            await Assert.That(listed.Any(line => line.StartsWith(held, StringComparison.OrdinalIgnoreCase)))
                .IsTrue()
                .Because(answer);

            // And the directory above it. The trailing separator tells a directory that would not go from a
            // file of the same name.
            await Assert.That(listed.Any(line => line.StartsWith($"{directory}{Path.DirectorySeparatorChar}:", StringComparison.OrdinalIgnoreCase)))
                .IsTrue()
                .Because(answer);

            await Assert.That(File.Exists(held)).IsTrue();
        }

        // Once the file is released, the advice in the answer works.
        var afterRelease = ScratchDirectory.RemoveTree(directory);

        await Assert.That(string.Join(Environment.NewLine, afterRelease)).IsEmpty();
    }

    /// <summary>
    /// A list that was cut says so, because a model reads the lines under a heading as the whole list.
    /// </summary>
    [Test]
    public async Task ADestroyThatNamesFewerSurvivorsThanItCountsSaysTheListWasCut()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "destroyed-with-more-survivors-than-it-names");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "destroyed while this test holds more files open than the answer will name",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var held = new List<FileStream>();

        try
        {
            for (var index = 0; index <= SessionAnswers.SurvivorsNamed; index++)
            {
                var path = Path.Combine(directory, $"held-{index.ToString("D3", CultureInfo.InvariantCulture)}.bin");
                var handle = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 4096, FileOptions.Asynchronous);

                held.Add(handle);
                await handle.WriteAsync("held open for the whole of the destroy"u8.ToArray());
                await handle.FlushAsync();
            }

            var destroyed = await CallAsync(rig, SessionToolSurface.Destroy, new JsonObject
            {
                ["why"] = "the suite exercising this call",
                ["directory"] = directory,
            });

            var answer = LinesOf(destroyed);

            await DestroyAnswer.AccountsForWhatItLeftAsync(answer, (bool?)destroyed["isError"], directory);

            var survivors = DestroyAnswer.SurvivorsNamedIn(answer);

            await Assert.That(survivors is not null).IsTrue().Because(answer);

            // More than the cap and not an exact figure: the directory above the files counts too, and so
            // would a log beside them.
            await Assert.That(survivors!.Value.Stated).IsGreaterThan(SessionAnswers.SurvivorsNamed).Because(answer);
            await Assert.That(survivors.Value.Listed.Count).IsEqualTo(SessionAnswers.SurvivorsNamed).Because(answer);

            await Assert.That(answer).Contains(SessionAnswers.TruncationNote(survivors.Value.Stated));
        }
        finally
        {
            foreach (var handle in held)
            {
                await handle.DisposeAsync();
            }
        }

        var afterRelease = ScratchDirectory.RemoveTree(directory);

        await Assert.That(string.Join(Environment.NewLine, afterRelease)).IsEmpty();
    }

    /// <summary>
    /// The boundary of the cap, which the lists of the reinstall share and no test through the server can
    /// reach cheaply.
    /// </summary>
    [Test]
    public async Task TheListingSaysNothingAboutTruncationUntilItTruncates()
    {
        var cap = SessionAnswers.SurvivorsNamed;

        // Exactly at the cap: everything is named, and no cut is claimed.
        var complete = SessionAnswers.Listing(Items(cap));

        await Assert.That(complete.Split('\n').Length).IsEqualTo(cap);
        await Assert.That(complete).DoesNotContain("Only the first");

        // The refused reinstall has an empty list when no session of the browser is live.
        await Assert.That(SessionAnswers.Listing([])).IsEmpty();

        var cut = SessionAnswers.Listing(Items(cap + 1));

        await Assert.That(cut.Split('\n').Length).IsEqualTo(cap + 1);
        await Assert.That(cut).EndsWith(SessionAnswers.TruncationNote(cap + 1));
        await Assert.That(cut).Contains("1 more are not named here");
        await Assert.That(cut).DoesNotContain($"item-{cap.ToString("D3", CultureInfo.InvariantCulture)}");

        // Well past the cap, so the note has to compute its number.
        await Assert.That(SessionAnswers.Listing(Items(cap + 5))).EndsWith(SessionAnswers.TruncationNote(cap + 5));
        await Assert.That(SessionAnswers.TruncationNote(cap + 5)).Contains("5 more are not named here");
    }

    /// <summary>
    /// Destroy is how a caller frees room, so it has to work where no file can be made: reading the record
    /// through SQLite makes one beside it, and so does a new guard. A folder that denies new files stands
    /// in for a full volume.
    /// </summary>
    [Test]
    public async Task ASessionInAFolderThatTakesNoNewFileIsStillDestroyed()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var location = SessionPath.For(Path.Combine(sessions.Root, "no-room-for-a-file"));

        SessionFolders.Create(location);

        var planted = await SessionLock.TryAcquireAsync(
            location,
            new SessionLockRequest { Browser = "chromium", Purpose = "the session that fills its volume" },
            NullLogger.Instance);

        await planted.Acquired!.DisposeAsync();

        var filling = Path.Combine(location.FullPath, SessionLayout.OutputFolderName, "a-download-that-fills-the-volume.bin");

        await File.WriteAllTextAsync(filling, "what the caller wants the room of");

        // Closed cleanly, so the record is one file and reading it would have to make another.
        await Assert.That(File.Exists(location.DataFile + "-shm")).IsFalse();

        using (DirectoryDenial.Apply(location.FullPath, FileSystemRights.CreateFiles, InheritanceFlags.None, PropagationFlags.None))
        {
            var destroyed = await CallAsync(rig, SessionToolSurface.Destroy, new JsonObject
            {
                ["why"] = "the suite making room on a full volume",
                ["directory"] = location.FullPath,
            });

            var answer = LinesOf(destroyed);

            await Assert.That((bool?)destroyed["isError"]).IsNotEqualTo(true).Because(answer);
            await Assert.That(answer).Contains("Its purpose was: the session that fills its volume");
            await Assert.That(Directory.Exists(location.FullPath)).IsFalse();
        }
    }

    /// <summary>
    /// A folder in a session that is closed to the user can be neither measured nor emptied. The answer names it as
    /// left, and says that the size is a lower bound. Another session can lie in there that nobody could see, so whoever
    /// deletes what is left is told to look first.
    /// </summary>
    [Test]
    public async Task ADestroySaysAtLeastOfASessionThatItCouldNotMeasureWhole()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var location = SessionPath.For(Path.Combine(sessions.Root, "not-measured-whole"));

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = location.FullPath,
            ["purpose"] = "a session with a folder that Windows does not list",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var shut = Directory.CreateDirectory(Path.Combine(location.FullPath, "shut")).FullName;

        var unseen = await SessionFolders.PlantAsync(Path.Combine(shut, "deeper", "unseen"));

        using (DirectoryDenial.Apply(shut, FileSystemRights.ListDirectory, InheritanceFlags.None, PropagationFlags.None))
        {
            var answer = LinesOf(await CallAsync(rig, SessionToolSurface.Destroy, new JsonObject
            {
                ["why"] = "the suite destroying a session that it could not measure whole",
                ["directory"] = location.FullPath,
            }));

            await Assert.That(answer).Contains($"'{location.FullPath}' (at least ");
            await Assert.That(answer).Contains(shut);
            await Assert.That(answer).Contains($"Look through a folder in that list before you delete it: BrowserAI may not have been able to. A '{SessionLayout.DataFileName}' or a '{SessionLayout.LegacyRecordFileName}' in it, however deep, belongs to another session");
        }

        await Assert.That((File.Exists(location.DataFile), File.Exists(unseen.DataFile))).IsEqualTo((false, true));
    }

    /// <summary>
    /// The session and its browser are closed before the folder is judged, so a refusal after that has to
    /// say it. The refusal here comes from a record that a later build wrote.
    /// </summary>
    [Test]
    public async Task ADestroyRefusedAfterItClosedTheSessionSaysThatItHad()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var location = SessionPath.For(Path.Combine(sessions.Root, "refused-after-its-teardown"));

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = location.FullPath,
            ["purpose"] = "the session a refused destroy has closed",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        using (var later = SqliteDatabase.OpenForWriting(location.DataFile))
        {
            later.SetBusyTimeout(TestDefaults.InProcessHang);
            later.Execute("PRAGMA user_version = 9999;");
        }

        var destroying = new JsonObject
        {
            ["why"] = "the suite destroying a session whose record it cannot read",
            ["directory"] = location.FullPath,
        };

        var refused = await CallAsync(rig, SessionToolSurface.Destroy, (JsonObject)destroying.DeepClone());

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(LinesOf(refused)).Contains("9999");
        await Assert.That(LinesOf(refused)).EndsWith(SessionAnswers.ClosedBeforeTheRefusal);
        await Assert.That(File.Exists(location.DataFile)).IsTrue();

        // The control: sent again, there is nothing open to close, and the answer says nothing of it.
        var again = await CallAsync(rig, SessionToolSurface.Destroy, destroying);

        await Assert.That((bool?)again["isError"]).IsTrue();
        await Assert.That(LinesOf(again)).DoesNotContain(SessionAnswers.ClosedBeforeTheRefusal);
    }

    /// <summary>
    /// Both tools tell the model about this, in sentences that <c>ModelSurfaceTests</c> holds. The first
    /// init is held back because the folder is not empty; the same call sent again makes the session.
    /// </summary>
    [Test]
    public async Task ASessionMadeInAFolderThatHeldOtherFilesTakesThemWithIt()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "a-folder-somebody-already-used");
        var theirs = Path.Combine(directory, "letters", "to the bank.txt");

        _ = Directory.CreateDirectory(Path.GetDirectoryName(theirs)!);
        await File.WriteAllTextAsync(theirs, "written by a person, and not by a browser");

        JsonObject arguments() => new()
        {
            ["directory"] = directory,
            ["purpose"] = "a session made in a folder that was not empty",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        };

        await Assert.That((bool?)(await CallAsync(rig, SessionToolSurface.Init, arguments()))["isError"]).IsTrue();

        var opened = await CallAsync(rig, SessionToolSurface.Init, arguments());

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(LinesOf(opened));

        await Assert.That(File.Exists(theirs)).IsTrue();

        var destroyed = await CallAsync(rig, SessionToolSurface.Destroy, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite deleting a session whose folder held something else",
        });

        await Assert.That((bool?)destroyed["isError"]).IsNotEqualTo(true).Because(LinesOf(destroyed));
        await Assert.That(Directory.Exists(directory)).IsFalse();
    }

    /// <summary>
    /// The tool that deletes trees must not delete one whose record it cannot read, and it has no other
    /// tool to offer, so it tells the caller to remove the directory. It did not look through it either, and a session
    /// of its own can lie in it, so whoever removes it is told to look first.
    /// </summary>
    [Test]
    public async Task ADirectoryHoldingTheOldRecordIsRefusedAndDestroySaysToRemoveItYourself()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "an-old-format-session");
        var location = SessionPath.For(directory);

        SessionFolders.Create(location);

        var legacy = Path.Combine(directory, SessionLayout.LegacyRecordFileName);

        await File.WriteAllTextAsync(legacy, """{"schemaVersion": 4, "purpose": [], "log": []}""");

        var inside = await SessionFolders.PlantAsync(Path.Combine(directory, "deeper", "inside"));
        var answer = await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Destroy,
            ["arguments"] = new JsonObject
            {
                ["directory"] = directory,
                ["why"] = "trying to clean up a session this build cannot read",
            },
        });

        await Assert.That((bool?)answer["isError"]).IsTrue();

        var text = LinesOf(answer);

        await Assert.That(text).Contains($"Before you delete it, look for a '{SessionLayout.DataFileName}' or a '{SessionLayout.LegacyRecordFileName}' in the folders below it, however deep: that belongs to another session, whose logins would go too.");
        await Assert.That(text).Contains($"I cannot clean this up -- remove the entire directory yourself, once no folder below it holds a '{SessionLayout.DataFileName}' or a '{SessionLayout.LegacyRecordFileName}'.");

        // The format is the reason, not damage, and no converter is offered.
        await Assert.That(text).Contains(SessionLayout.LegacyRecordFileName);
        await Assert.That(text).Contains("There is no converter");

        // Nothing was touched: a refusal half way would leave half a directory.
        await Assert.That(File.Exists(legacy)).IsTrue();
        await Assert.That(File.Exists(inside.DataFile)).IsTrue();
        await Assert.That(Directory.Exists(Path.Combine(directory, SessionLayout.ProfileFolderName))).IsTrue();
        await Assert.That(File.Exists(location.LockFile)).IsFalse();
        await Assert.That(File.Exists(location.DataFile)).IsFalse();
    }

    /// <summary>Indented lines shaped like the ones <c>TreeDelete</c> produces.</summary>
    private static string[] Items(int count) =>
        [.. Enumerable.Range(0, count).Select(index => $"  item-{index.ToString("D3", CultureInfo.InvariantCulture)}")];
}
