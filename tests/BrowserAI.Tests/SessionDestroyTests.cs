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
/// <remarks>
/// That the directory stays owned shows only while the delete runs, so a peer tries to take it
/// throughout, with the call the sweep uses. The peer starts probing when the first planted file is
/// gone: before that the live session is released and destroy has yet to take the directory again, so
/// a probe would block destroy's own acquisition.
/// </remarks>
internal sealed class SessionDestroyTests
{
    /// <summary>
    /// How many files are planted. They sort before <c>browserai.lock</c>, so the delete pass removes them
    /// first and the peer has time to probe.
    /// </summary>
    private const int PlantedFiles = 2_000;

    /// <summary>The first planted name, and so the first node the delete pass removes.</summary>
    private const string FirstPlantedFile = "aaa-00000.bin";

    /// <summary>
    /// How long the peer waits between probes. A delay and not a spin, which would take processor time
    /// from the tests that run beside this one.
    /// </summary>
    private static readonly TimeSpan ProbeInterval = TimeSpan.FromMilliseconds(1);

    [Test]
    public async Task DestroyKeepsTheDirectoryOwnedForAsLongAsAnyOfItIsStillOnDisk()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "destroyed-while-a-peer-watches");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "destroyed while a peer tries to take the directory out from under it",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        for (var i = 0; i < PlantedFiles; i++)
        {
            await File.WriteAllTextAsync(
                Path.Combine(directory, $"aaa-{i.ToString("D5", CultureInfo.InvariantCulture)}.bin"),
                "planted so the delete pass has real work to do");
        }

        var firstToGo = Path.Combine(directory, FirstPlantedFile);
        var location = SessionPath.For(directory);

        using var stop = new CancellationTokenSource();
        var takenWhileTheTreeWasComingDown = 0;

        var peer = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested && File.Exists(firstToGo))
            {
                // No probe yet: see the remarks on the class.
                await Task.Delay(ProbeInterval);
            }

            while (!stop.IsCancellationRequested)
            {
                await Task.Delay(ProbeInterval);

                var (refused, hold) = await SessionLock.TryHoldUnownedAsync(location);

                if (refused is not null)
                {
                    continue;
                }

                hold?.Dispose();
                _ = Interlocked.Increment(ref takenWhileTheTreeWasComingDown);
            }
        });

        var destroyed = await CallAsync(rig, SessionToolSurface.Destroy, new JsonObject
        {
            ["why"] = "the suite exercising this call",
            ["directory"] = directory,
        });

        await stop.CancelAsync();
        await peer;

        // First, because a peer that took the directory explains every failure below.
        await Assert.That(takenWhileTheTreeWasComingDown).IsEqualTo(0);

        await Assert.That((bool?)destroyed["isError"]).IsNotEqualTo(true);
        await Assert.That(Directory.Exists(directory)).IsFalse();

        // The control: the same call does take a session directory whose holder has let go.
        var released = Path.Combine(sessions.Root, "a-session-nobody-is-holding");
        _ = Directory.CreateDirectory(released);

        var control = SessionPath.For(released);
        var taken = await SessionLock.TryAcquireAsync(
            control,
            new SessionLockRequest
            {
                Browser = ProvisionedBrowsers.Chromium,
                Purpose = "taken and released, so the peer's own probe has something to say yes to",
            },
            NullLogger.Instance);

        await Assert.That(taken.Acquired).IsNotNull();
        await taken.Acquired.DisposeIfTakenAsync();

        var (refusal, held) = await SessionLock.TryHoldUnownedAsync(control);

        held?.Dispose();
        await Assert.That(refusal).IsNull();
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

            var answer = TextOf(destroyed);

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
            for (var index = 0; index <= SessionManager.SurvivorsNamed; index++)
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

            var answer = TextOf(destroyed);

            await DestroyAnswer.AccountsForWhatItLeftAsync(answer, (bool?)destroyed["isError"], directory);

            var survivors = DestroyAnswer.SurvivorsNamedIn(answer);

            await Assert.That(survivors is not null).IsTrue().Because(answer);

            // More than the cap and not an exact figure: the directory above the files counts too, and so
            // would a log beside them.
            await Assert.That(survivors!.Value.Stated).IsGreaterThan(SessionManager.SurvivorsNamed).Because(answer);
            await Assert.That(survivors.Value.Listed.Count).IsEqualTo(SessionManager.SurvivorsNamed).Because(answer);

            await Assert.That(answer).Contains(SessionManager.TruncationNote(survivors.Value.Stated));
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
        var cap = SessionManager.SurvivorsNamed;

        // Exactly at the cap: everything is named, and no cut is claimed.
        var complete = SessionManager.Listing(Items(cap));

        await Assert.That(complete.Split('\n').Length).IsEqualTo(cap);
        await Assert.That(complete).DoesNotContain("Only the first");

        // The refused reinstall has an empty list when no session of the browser is live.
        await Assert.That(SessionManager.Listing([])).IsEmpty();

        var cut = SessionManager.Listing(Items(cap + 1));

        await Assert.That(cut.Split('\n').Length).IsEqualTo(cap + 1);
        await Assert.That(cut).EndsWith(SessionManager.TruncationNote(cap + 1));
        await Assert.That(cut).Contains("1 more are not named here");
        await Assert.That(cut).DoesNotContain($"item-{cap.ToString("D3", CultureInfo.InvariantCulture)}");

        // Well past the cap, so the note has to compute its number.
        await Assert.That(SessionManager.Listing(Items(cap + 5))).EndsWith(SessionManager.TruncationNote(cap + 5));
        await Assert.That(SessionManager.TruncationNote(cap + 5)).Contains("5 more are not named here");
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

            var answer = TextOf(destroyed);

            await Assert.That((bool?)destroyed["isError"]).IsNotEqualTo(true).Because(answer);
            await Assert.That(answer).Contains("Its purpose was: the session that fills its volume");
            await Assert.That(Directory.Exists(location.FullPath)).IsFalse();
        }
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
        await Assert.That(TextOf(refused)).Contains("9999");
        await Assert.That(TextOf(refused)).EndsWith(SessionManager.ClosedBeforeTheRefusal);
        await Assert.That(File.Exists(location.DataFile)).IsTrue();

        // The control: sent again, there is nothing open to close, and the answer says nothing of it.
        var again = await CallAsync(rig, SessionToolSurface.Destroy, destroying);

        await Assert.That((bool?)again["isError"]).IsTrue();
        await Assert.That(TextOf(again)).DoesNotContain(SessionManager.ClosedBeforeTheRefusal);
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

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

        await Assert.That(File.Exists(theirs)).IsTrue();

        var destroyed = await CallAsync(rig, SessionToolSurface.Destroy, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite deleting a session whose folder held something else",
        });

        await Assert.That((bool?)destroyed["isError"]).IsNotEqualTo(true).Because(TextOf(destroyed));
        await Assert.That(Directory.Exists(directory)).IsFalse();
    }

    /// <summary>
    /// The tool that deletes trees must not delete one whose record it cannot read, and it has no other
    /// tool to offer, so it tells the caller to remove the directory.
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

        var text = TextOf(answer);

        await Assert.That(text).Contains("I cannot clean this up -- remove the entire directory yourself.");

        // The format is the reason, not damage, and no converter is offered.
        await Assert.That(text).Contains(SessionLayout.LegacyRecordFileName);
        await Assert.That(text).Contains("There is no converter");

        // Nothing was touched: a refusal half way would leave half a directory.
        await Assert.That(File.Exists(legacy)).IsTrue();
        await Assert.That(Directory.Exists(Path.Combine(directory, SessionLayout.ProfileFolderName))).IsTrue();
        await Assert.That(File.Exists(location.LockFile)).IsFalse();
        await Assert.That(File.Exists(location.DataFile)).IsFalse();
    }

    /// <summary>Indented lines shaped like the ones <c>TreeDelete</c> produces.</summary>
    private static string[] Items(int count) =>
        [.. Enumerable.Range(0, count).Select(index => $"  item-{index.ToString("D3", CultureInfo.InvariantCulture)}")];

    private static string TextOf(JsonObject answer) =>
        string.Join(
            "\n",
            (answer["content"]?.AsArray() ?? [])
                .Where(block => (string?)block!["type"] == "text")
                .Select(block => (string?)block!["text"] ?? string.Empty));

    private static async Task<JsonObject> CallAsync(McpTestHarness rig, string tool, JsonObject arguments) =>
        await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        });
}
