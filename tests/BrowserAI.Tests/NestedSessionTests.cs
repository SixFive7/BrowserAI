// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Hosting;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// A session is its whole folder. So an <c>init</c> beside another session says so with its path, once, and a
/// destroy never deletes a session that lies in the folder.
/// </summary>
internal sealed class NestedSessionTests
{
    [Test]
    public async Task AnInitInsideASessionIsHeldBackOnceAndTheOuterOneIsNotDestroyedAroundIt()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var outer = Path.Combine(sessions.Root, "outer");
        var inner = Path.Combine(outer, "work", "inner");

        _ = await ThroughAsync(rig, SessionToolSurface.Init, Init(outer));

        var held = await CallAsync(rig, SessionToolSurface.Init, Init(inner));

        await Assert.That((bool?)held["isError"]).IsTrue();
        await Assert.That(TextOf(held)).IsEqualTo(
            $"Held back once, and the call is valid: '{inner}' lies in the session at '{outer}', and BrowserAI holds that back so that it is a choice and not an accident.\n"
            + "A session is its whole folder. browserai_destroy refuses that session for as long as this one lies in it.\n"
            + "A new folder outside of them keeps the sessions apart.\n"
            + "If you meant it, send exactly the same call again and it will go through.");
        await Assert.That(Directory.Exists(Path.Combine(outer, "work"))).IsFalse().Because("a call that was held back made something");

        _ = await ThroughAsync(rig, SessionToolSurface.Init, Init(inner));
        await File.WriteAllTextAsync(Path.Combine(inner, SessionLayout.ProfileFolderName, "login"), "what a person signed in with");

        var refused = await CallAsync(rig, SessionToolSurface.Destroy, Destroy(outer));

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused)).IsEqualTo(
            $"'{outer}' was not destroyed: 1 other session lies in it, and deleting the folder would delete it too, with the logins, the downloads and the log.\n"
            + $"- {inner}\n"
            + "Call browserai_destroy on each of those first when it may go as well, or have the person move its folder out of this one. Then send this call again.");
        await Assert.That(File.Exists(Path.Combine(inner, SessionLayout.ProfileFolderName, "login"))).IsTrue();

        // The refusal changed nothing: the outer session is as open as it was.
        await Assert.That(TextOf(await ThroughAsync(rig, SessionToolSurface.ChangePurpose, new JsonObject
        {
            [SessionToolSurface.SessionParameter] = outer,
            ["purpose"] = "still here",
            ["why"] = "the suite asking whether the session was kept",
        }))).DoesNotContain("The session was not running");

        // Not held back and not a matter of asking twice.
        await Assert.That((bool?)(await CallAsync(rig, SessionToolSurface.Destroy, Destroy(outer)))["isError"]).IsTrue();

        _ = await ThroughAsync(rig, SessionToolSurface.Destroy, Destroy(inner));
        _ = await ThroughAsync(rig, SessionToolSurface.Destroy, Destroy(outer));

        await Assert.That(Directory.Exists(outer)).IsFalse();
    }

    [Test]
    public async Task AnInitAroundSessionsNamesThemAndWhatElseTheFolderHolds()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var project = Path.Combine(sessions.Root, "project");
        var one = Path.Combine(project, "one");
        var two = Path.Combine(project, "browsers", "two");

        // The second lies in no session: the first is its neighbour and not its folder.
        _ = await ThroughAsync(rig, SessionToolSurface.Init, Init(one));
        _ = await ThroughAsync(rig, SessionToolSurface.Init, Init(two));
        await File.WriteAllTextAsync(Path.Combine(project, "notes.txt"), "a person's");

        var held = TextOf(await CallAsync(rig, SessionToolSurface.Init, Init(project)));

        await Assert.That(held).StartsWith(
            $"Held back once, and the call is valid: 2 other sessions lie in '{project}', and BrowserAI holds that back so that it is a choice and not an accident.\n"
            + $"- {two}\n"
            + $"- {one}\n"
            + "A session is its whole folder. browserai_destroy refuses this one for as long as another lies in it, and after that deletes everything else in the folder as well, which holds ");
        await Assert.That(held).EndsWith(
            " now.\n"
            + "A new folder outside of them keeps the sessions apart.\n"
            + "If you meant it, send exactly the same call again and it will go through.");
        await Assert.That(File.Exists(Path.Combine(project, SessionLayout.DataFileName))).IsFalse();

        // A browser that writes files in one of them does not make the same call another one.
        await File.WriteAllTextAsync(Path.Combine(one, SessionLayout.DownloadsFolderName, "report.pdf"), "came in meanwhile");
        _ = await ThroughAsync(rig, SessionToolSurface.Init, Init(project));

        await Assert.That(TextOf(await CallAsync(rig, SessionToolSurface.Destroy, Destroy(project)))).Contains($"- {two}\n- {one}\n");
        await Assert.That(File.Exists(Path.Combine(two, SessionLayout.DataFileName))).IsTrue();
    }

    /// <summary>
    /// The index misses a session that another install made or that came back from a backup, and the look at the
    /// disk before an <c>init</c> stops in a folder with very many files. Each finds what the other missed.
    /// </summary>
    [Test]
    public async Task BothTheDiskAndTheIndexAreAsked()
    {
        using var scratch = await ScratchDirectory.CreateAsync("nested-both-asked");
        var index = new SessionIndex(new LocalAppDataPaths(Path.Combine(scratch.Path, "app")), NullLogger.Instance);
        var folder = SessionPath.For(Path.Combine(scratch.Path, "folder"));
        var unlisted = await PlantAsync(Path.Combine(folder.FullPath, "a", "unlisted"));
        var listed = await PlantAsync(Path.Combine(folder.FullPath, "b", "c", "listed"));

        await index.RecordAsync(listed);

        var whole = await NestedSessions.OfAsync(folder, index, isEmpty: false);

        await Assert.That(whole.Inside).IsEquivalentTo([unlisted.FullPath, listed.FullPath]);
        await Assert.That(whole.Around).IsNull();
        await Assert.That(whole.More).IsFalse();

        // Two files and folders in, the look has seen the first level and no session.
        var cut = await NestedSessions.OfAsync(folder, index, isEmpty: false, most: 2);

        await Assert.That(cut.Inside).IsEquivalentTo([listed.FullPath]);
        await Assert.That(cut.More).IsTrue();

        // A destroy looks at all of it, and a session that the index alone knows is named too.
        await Assert.That((await NestedSessions.InTheWayOfADestroyAsync(folder, index)).Inside).IsEquivalentTo([unlisted.FullPath, listed.FullPath]);

        // The folder itself is no session in it, and the session around another is the nearest one.
        await Assert.That((await NestedSessions.OfAsync(listed, index, isEmpty: true)).Any).IsFalse();

        var nearest = await PlantAsync(Path.Combine(folder.FullPath, "b"));

        await Assert.That((await NestedSessions.OfAsync(listed, index, isEmpty: true)).Around).IsEqualTo(nearest.FullPath);
    }

    /// <summary>
    /// In a folder with very many files the look stops before it has come to every folder. The answer says so, also when
    /// it found no session until then, because a destroy of the new session is refused for one that is there.
    /// </summary>
    [Test]
    public async Task ALookThatStoppedEarlyIsToldWhenItFoundNoSession()
    {
        const string LookStopped =
            "BrowserAI looked for sessions inside the folder among its first 10,000 files and folders and in its own list of sessions, and found none. "
            + "There can be one that it did not see, and browserai_destroy refuses this one for as long as another lies in it.\n";

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var folder = Path.Combine(sessions.Root, "very-many-files");
        var hidden = await PlantAsync(Path.Combine(folder, "work", "deeper"));

        await Parallel.ForAsync(0, NestedSessions.LookedAtMost + 1, async (number, token) =>
            await File.WriteAllBytesAsync(Path.Combine(folder, $"file-{number}"), [], token));

        var heldBack = TextOf(await CallAsync(rig, SessionToolSurface.Init, Init(folder)));

        await Assert.That(heldBack).Contains(" already holds ").Because("the control: no session was found");
        await Assert.That(heldBack).DoesNotContain(hidden.FullPath);
        await Assert.That(heldBack).Contains(LookStopped);

        // The same of a folder that lies in a session itself, where the call is held back for that.
        await Assert.That(SessionErrors.SessionBesideOthersHeldBack(
            folder,
            new FolderContents(Files: 1, Folders: 0, More: true),
            new NestedSessions([], sessions.Root, More: true),
            longerIdle: null)).Contains(LookStopped);
    }

    /// <summary>
    /// A page chooses the name of a file it lets the browser download. One that is called like the record of a
    /// session would otherwise keep the session from ever being destroyed. The same goes for a file with that name in
    /// which nothing is recorded, and for one that another program made.
    /// </summary>
    [Test]
    public async Task ADownloadNamedLikeARecordDoesNotKeepASessionFromBeingDestroyed()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "downloaded-a-record");

        _ = await ThroughAsync(rig, SessionToolSurface.Init, Init(directory));

        foreach (var name in new[] { SessionLayout.DataFileName, SessionLayout.LockFileName, SessionLayout.LegacyRecordFileName })
        {
            await File.WriteAllTextAsync(Path.Combine(directory, SessionLayout.DownloadsFolderName, name), "chosen by a page");
        }

        var output = Path.Combine(directory, SessionLayout.OutputFolderName);

        await File.WriteAllBytesAsync(Path.Combine(Directory.CreateDirectory(Path.Combine(output, "empty")).FullName, SessionLayout.DataFileName), []);

        using (var another = SqliteDatabase.OpenForWriting(Path.Combine(Directory.CreateDirectory(Path.Combine(output, "another-programs")).FullName, SessionLayout.DataFileName)))
        {
            another.Execute("CREATE TABLE bookmarks (id INTEGER PRIMARY KEY, url TEXT);");
        }

        _ = await ThroughAsync(rig, SessionToolSurface.Destroy, Destroy(directory));

        await Assert.That(Directory.Exists(directory)).IsFalse();
    }

    /// <summary>
    /// A copy of only the files at the top of a session's folder is a session: a tool reads and changes it, and the
    /// first browser makes the profile again. What was written for it since is nowhere else, and the index does not know
    /// the copy.
    /// </summary>
    [Test]
    public async Task ASessionWithoutItsProfileFolderIsNamedAndKept()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var original = await PlantAsync(Path.Combine(sessions.Root, "original"));
        var outer = await PlantAsync(Path.Combine(sessions.Root, "around-a-copy"));
        var copy = SessionPath.For(Path.Combine(outer.FullPath, "work", "copy"));
        var saved = Path.Combine(copy.FullPath, SessionLayout.OutputFolderName, "result.md");

        _ = Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
        await File.WriteAllTextAsync(saved, "what the copy was used for");

        foreach (var file in Directory.EnumerateFiles(original.FullPath))
        {
            await TestFiles.CopyAsync(file, Path.Combine(copy.FullPath, Path.GetFileName(file)));
        }

        _ = await ThroughAsync(rig, SessionToolSurface.ChangePurpose, new JsonObject
        {
            [SessionToolSurface.SessionParameter] = copy.FullPath,
            ["purpose"] = "what the copy is for",
            ["why"] = "the suite naming the copy before anything opens it",
        });

        // The control: this is what sets it apart from the other sessions of this class.
        await Assert.That(Directory.Exists(Path.Combine(copy.FullPath, SessionLayout.ProfileFolderName))).IsFalse();

        var refused = await CallAsync(rig, SessionToolSurface.Destroy, Destroy(outer.FullPath));

        await Assert.That((bool?)refused["isError"]).IsTrue().Because(TextOf(refused));
        await Assert.That(TextOf(refused)).IsEqualTo(SessionErrors.SessionsInTheWayOfADestroy(outer.FullPath, [copy.FullPath]));
        await Assert.That(File.Exists(saved)).IsTrue();
        await Assert.That((await SessionLock.ReadRecordAsync(copy))?.Purpose).IsEqualTo("what the copy is for");

        // An init beside it is told of it too, from above and from inside.
        await Assert.That(TextOf(await CallAsync(rig, SessionToolSurface.Init, Init(Path.GetDirectoryName(copy.FullPath)!)))).Contains($"- {copy.FullPath}\n");
        await Assert.That(TextOf(await CallAsync(rig, SessionToolSurface.Init, Init(Path.Combine(copy.FullPath, "deeper"))))).Contains($"lies in the session at '{copy.FullPath}'");

        _ = await ThroughAsync(rig, SessionToolSurface.Destroy, Destroy(copy.FullPath));
        _ = await ThroughAsync(rig, SessionToolSurface.Destroy, Destroy(outer.FullPath));
    }

    /// <summary>
    /// A record of a later BrowserAI cannot be read here, and there is a session behind it all the same.
    /// </summary>
    [Test]
    public async Task ARecordOfALaterVersionWithoutItsProfileFolderIsASessionToo()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);

        var original = await PlantAsync(Path.Combine(sessions.Root, "original"));
        var outer = await PlantAsync(Path.Combine(sessions.Root, "around-a-later-one"));
        var later = Path.Combine(outer.FullPath, "work", "later");

        await TestFiles.CopyAsync(original.DataFile, Path.Combine(Directory.CreateDirectory(later).FullName, SessionLayout.DataFileName));

        using (var stamped = SqliteDatabase.OpenForWriting(Path.Combine(later, SessionLayout.DataFileName)))
        {
            stamped.Execute("PRAGMA user_version = 9999;");
        }

        var (inside, _, noSessions) = await NestedSessions.InTheWayOfADestroyAsync(outer, new SessionIndex(sessions.Environment.Paths, NullLogger.Instance));

        await Assert.That(inside).IsEquivalentTo([later]);
        await Assert.That(noSessions).IsEmpty();
    }

    /// <summary>
    /// The wait for somebody who reads the record is after both looks at the folder. The delete that goes on then comes
    /// to a session that was moved in meanwhile, and leaves it with its folder, and the session around it too.
    /// </summary>
    [Test]
    public async Task ASessionMovedInWhileTheDestroyWaitsForTheRecordIsLeftAsItIs()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, heldRecordPatience: TestDefaults.InProcessHang);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var outer = await PlantAsync(Path.Combine(sessions.Root, "read-while-destroyed"));
        var ready = await PlantAsync(Path.Combine(sessions.Root, "ready", "moved-in"));
        var inner = Path.Combine(outer.FullPath, "work", "moved-in");
        var login = Path.Combine(inner, SessionLayout.ProfileFolderName, "login");
        Task<JsonObject> destroying;

        await File.WriteAllTextAsync(Path.Combine(ready.FullPath, SessionLayout.ProfileFolderName, "login"), "what a person signed in with");

        await using (var look = await SessionStore.OpenForReadingAsync(outer.DataFile))
        {
            _ = await look.LogRowsAsync(0, -1);

            destroying = CallAsync(rig, SessionToolSurface.Destroy, Destroy(outer.FullPath));

            // The last pass deletes the guard behind the record, which this reader keeps.
            await WaitUntilAsync(async () => await LockFile.ReadAsync(outer.LockFile) is null, "the destroy never came to its last pass");

            // With the folder around it in one step, because a pass deletes that folder while it is empty.
            Directory.Move(Path.GetDirectoryName(ready.FullPath)!, Path.GetDirectoryName(inner)!);
        }

        var stopped = await destroying.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(File.Exists(login)).IsTrue().Because(TextOf(stopped));
        await Assert.That((await SessionLock.ReadRecordAsync(SessionPath.For(inner)))?.Purpose).IsEqualTo("a session the suite put there");
        await Assert.That((bool?)stopped["isError"]).IsTrue().Because(TextOf(stopped));
        await Assert.That(TextOf(stopped)).Contains("The session is NOT destroyed yet: 1 other session lies in its folder").Because(TextOf(stopped));
        await Assert.That(TextOf(stopped)).Contains($"- {inner}\n").Because(TextOf(stopped));
        await Assert.That(File.Exists(outer.DataFile)).IsTrue().Because(TextOf(stopped));

        // What the answer says to do.
        _ = await ThroughAsync(rig, SessionToolSurface.Destroy, Destroy(inner));
        _ = await ThroughAsync(rig, SessionToolSurface.Destroy, Destroy(outer.FullPath));

        await Assert.That(Directory.Exists(outer.FullPath)).IsFalse();
    }

    /// <summary>
    /// A file of SQLite's beside the record can outlast it. A session that comes in then is left too, and the answer
    /// does not tell anybody to delete the folder it lies in.
    /// </summary>
    [Test]
    public async Task ASessionMovedInAfterTheRecordWentIsLeftAsItIs()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, heldRecordPatience: TestDefaults.InProcessHang);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var outer = await PlantAsync(Path.Combine(sessions.Root, "record-went"));
        var ready = await PlantAsync(Path.Combine(sessions.Root, "ready", "moved-in"));
        var inner = Path.Combine(outer.FullPath, "work", "moved-in");
        Task<JsonObject> destroying;

        await using (var beside = new FileStream($"{outer.DataFile}-shm", FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.Asynchronous))
        {
            destroying = CallAsync(rig, SessionToolSurface.Destroy, Destroy(outer.FullPath));

            await WaitUntilAsync(() => !File.Exists(outer.DataFile), "the destroy never deleted the record");

            Directory.Move(Path.GetDirectoryName(ready.FullPath)!, Path.GetDirectoryName(inner)!);

            _ = await destroying.WaitAsync(TestDefaults.InProcessHang);
        }

        var stopped = await destroying;

        await Assert.That((await SessionLock.ReadRecordAsync(SessionPath.For(inner)))?.Purpose).IsEqualTo("a session the suite put there").Because(TextOf(stopped));
        await Assert.That((bool?)stopped["isError"]).IsTrue().Because(TextOf(stopped));
        await Assert.That(TextOf(stopped)).Contains($"- {inner}\n").Because(TextOf(stopped));
        await Assert.That(TextOf(stopped)).Contains("The session itself IS destroyed").Because(TextOf(stopped));
        await Assert.That(TextOf(stopped)).Contains("do not delete that folder").Because(TextOf(stopped));
    }

    /// <summary>A destroy removes a link and nothing behind it, so a session there is in no danger.</summary>
    [Test]
    public async Task ASessionBehindALinkIsNotInTheFolderAndOutlivesTheDestroy()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "holds-a-link");
        var elsewhere = await PlantAsync(Path.Combine(sessions.Root, "elsewhere", "another"));

        _ = await ThroughAsync(rig, SessionToolSurface.Init, Init(directory));
        await PathAliases.JunctionAsync(Path.Combine(directory, "link"), Path.Combine(sessions.Root, "elsewhere"));

        _ = await ThroughAsync(rig, SessionToolSurface.Destroy, Destroy(directory));

        await Assert.That(Directory.Exists(directory)).IsFalse();
        await Assert.That(File.Exists(elsewhere.DataFile)).IsTrue();
    }

    /// <summary>
    /// Between the first look and the delete a destroy can wait, for a close or for another BrowserAI at the
    /// folder. The test holds the folder's gate and makes a session in it meanwhile.
    /// </summary>
    [Test]
    public async Task ASessionMadeInTheFolderWhileTheDestroyWaitedStopsIt()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var outer = await PlantAsync(Path.Combine(sessions.Root, "destroyed-slowly"));
        var ready = await PlantAsync(Path.Combine(sessions.Root, "ready"));
        var inner = Path.Combine(outer.FullPath, "made-meanwhile");
        Task<JsonObject> destroying;

        using (var gate = MachineMutex.Create(outer.MutexName))
        {
            var hold = await gate.HoldAsync(LockScopes.PerDirectoryGate);

            try
            {
                destroying = CallAsync(rig, SessionToolSurface.Destroy, Destroy(outer.FullPath));

                // The first look is over once the record is read, which leaves this file beside it.
                await WaitUntilAsync(() => File.Exists($"{outer.DataFile}-shm"), "the destroy never read the record");
                Directory.Move(ready.FullPath, inner);
            }
            finally
            {
                await hold.DisposeAsync();
            }
        }

        var refused = await destroying.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That((bool?)refused["isError"]).IsTrue().Because(TextOf(refused));
        await Assert.That(TextOf(refused)).IsEqualTo(SessionErrors.SessionsInTheWayOfADestroy(outer.FullPath, [inner]));
        await Assert.That(File.Exists(Path.Combine(inner, SessionLayout.DataFileName))).IsTrue();
        await Assert.That(File.Exists(outer.DataFile)).IsTrue();

        // Let go, so that the next call can take it.
        _ = await ThroughAsync(rig, SessionToolSurface.Destroy, Destroy(inner));
        _ = await ThroughAsync(rig, SessionToolSurface.Destroy, Destroy(outer.FullPath));
    }

    /// <summary>The same for a session that was open, whose browser is closed by then. Its log says who asked and what came of it.</summary>
    [Test]
    public async Task ADestroyOfAnOpenSessionThatIsStoppedIsInItsLog()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var outer = SessionPath.For(Path.Combine(sessions.Root, "open-around-another"));
        var ready = await PlantAsync(Path.Combine(sessions.Root, "ready"));
        var inner = Path.Combine(outer.FullPath, "made-meanwhile");
        Task<JsonObject> destroying;

        _ = await ThroughAsync(rig, SessionToolSurface.Init, Init(outer.FullPath));

        using (var gate = MachineMutex.Create(outer.MutexName))
        {
            var hold = await gate.HoldAsync(LockScopes.PerDirectoryGate);

            try
            {
                destroying = CallAsync(rig, SessionToolSurface.Destroy, Destroy(outer.FullPath));

                // The first look comes before the browser server is ended, and the folder is taken after it.
                await WaitUntilAsync(() => sessions.SessionChildren.Single().HasStopped, "the destroy never ended the session's browser server");
                Directory.Move(ready.FullPath, inner);
            }
            finally
            {
                await hold.DisposeAsync();
            }
        }

        var stopped = await destroying.WaitAsync(TestDefaults.InProcessHang);
        var row = (await RecordedSession.LogOfAsync(outer))[^1];

        await Assert.That((bool?)stopped["isError"]).IsTrue().Because(TextOf(stopped));
        await Assert.That(TextOf(stopped)).StartsWith(SessionErrors.SessionsInTheWayOfADestroy(outer.FullPath, [inner]));
        await Assert.That((row.Tool, row.Why, row.Outcome, row.Failure))
            .IsEqualTo((SessionToolSurface.Destroy, (string)Destroy(outer.FullPath)["why"]!, SessionStore.Failed, TextOf(stopped)));

        // Opened again, it is refused at the first look, which leaves the session open.
        _ = await ThroughAsync(rig, SessionToolSurface.Resume, Resume(outer.FullPath));

        var refused = await CallAsync(rig, SessionToolSurface.Destroy, Destroy(outer.FullPath));

        row = (await RecordedSession.LogOfAsync(outer))[^1];

        await Assert.That((row.Tool, row.Outcome, row.Failure)).IsEqualTo((SessionToolSurface.Destroy, SessionStore.Failed, TextOf(refused)));
        await Assert.That(TextOf(refused)).IsEqualTo(SessionErrors.SessionsInTheWayOfADestroy(outer.FullPath, [inner]));
    }

    /// <summary>A session that was opened and closed before the test, by a BrowserAI that left no trace of it.</summary>
    private static async Task<SessionPath> PlantAsync(string directory)
    {
        var path = SessionPath.For(directory);

        SessionFolders.Create(path);
        await (await SessionLock.TryAcquireAsync(
            path,
            new SessionLockRequest { Browser = ProvisionedBrowsers.Chromium, Purpose = "a session the suite put there" },
            NullLogger.Instance)).Acquired!.DisposeAsync();

        return path;
    }

    private static JsonObject Init(string directory) => new()
    {
        ["directory"] = directory,
        ["purpose"] = "a session beside another",
        [RunSettingNames.Headed] = false,
        [RunSettingNames.Transcript] = false,
        [RunSettingNames.CaptureNetwork] = false,
        [IdleSetting.ParameterName] = 10,
    };

    private static JsonObject Resume(string directory)
    {
        var arguments = Init(directory);

        _ = arguments.Remove("purpose");
        arguments["why"] = "the suite opening a session beside another";

        return arguments;
    }

    private static JsonObject Destroy(string directory) => new()
    {
        ["directory"] = directory,
        ["why"] = "the suite destroying a session beside another",
    };

    private static async Task<JsonObject> ThroughAsync(McpTestHarness rig, string tool, JsonObject arguments)
    {
        var answer = await CallAsync(rig, tool, arguments);

        await Assert.That((bool?)answer["isError"]).IsNotEqualTo(true).Because(TextOf(answer));

        return answer;
    }
}
