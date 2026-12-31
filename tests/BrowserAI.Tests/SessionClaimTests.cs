// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Security.AccessControl;
using System.Text.Json.Nodes;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// A call can wait: for another BrowserAI at the folder, for a close, for a session that is being let go. What it
/// does after that, it does to the session it looked at, or it says that the session has gone.
/// </summary>
internal sealed class SessionClaimTests
{
    /// <summary>
    /// The test holds the folder's gate, waits until the call has read the record, and then takes that session away
    /// or puts another in its place, which can be a copy of it that was used by itself. The folder itself stays, because
    /// a call also asks for it before the gate.
    /// </summary>
    [Test]
    [Arguments(SessionToolSurface.Destroy, true, false)]
    [Arguments(SessionToolSurface.Destroy, true, true)]
    [Arguments(SessionToolSurface.Destroy, false, false)]
    [Arguments(SessionToolSurface.Resume, true, false)]
    [Arguments(SessionToolSurface.Resume, true, true)]
    [Arguments(SessionToolSurface.Resume, false, false)]
    [Arguments(SessionToolSurface.ChangePurpose, true, false)]
    [Arguments(SessionToolSurface.ChangePurpose, true, true)]
    [Arguments(SessionToolSurface.ChangePurpose, false, false)]
    public async Task ACallThatWaitedForTheFolderDoesNothingToAnotherSessionThere(string tool, bool another, bool aCopy)
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var path = await PlantAsync(Path.Combine(sessions.Root, "one-folder"), "the first session here");
        var ready = SessionPath.For(Path.Combine(sessions.Root, "ready"));

        if (aCopy)
        {
            SessionFolders.Create(ready);
            await TestFiles.CopyAsync(path.DataFile, ready.DataFile);
        }

        _ = await PlantAsync(ready.FullPath, "the second session here");

        var second = (await SessionLock.ReadRecordAsync(ready))!;

        // The control: only a copy began when the first session did.
        await Assert.That(second.Created == (await SessionLock.ReadRecordAsync(path))!.Created).IsEqualTo(aCopy);

        foreach (var file in new[] { $"{path.DataFile}-shm", $"{path.DataFile}-wal" })
        {
            File.Delete(file);
        }

        Task<JsonObject> asking;

        using (var gate = MachineMutex.Create(path.MutexName))
        {
            var hold = await gate.HoldAsync(LockScopes.PerDirectoryGate);

            try
            {
                asking = CallAsync(rig, tool, ArgumentsOf(tool, path.FullPath));

                // A read of the record leaves this file beside it.
                await WaitUntilAsync(() => File.Exists($"{path.DataFile}-shm"), $"{tool} never read the record");

                foreach (var file in new[] { path.DataFile, $"{path.DataFile}-shm", $"{path.DataFile}-wal", path.LockFile })
                {
                    await WaitUntilAsync(() => IsDeleted(file), $"'{file}' was never let go of");
                }

                if (another)
                {
                    File.Move(ready.DataFile, path.DataFile);
                    File.Move(ready.LockFile, path.LockFile);
                }
            }
            finally
            {
                await hold.DisposeAsync();
            }
        }

        var refused = await asking.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That((bool?)refused["isError"]).IsTrue().Because(TextOf(refused));
        await Assert.That(TextOf(refused)).Contains(SessionErrors.SessionWasDeletedWhileTheCallWaited(path.FullPath, another));
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(0);

        var there = await SessionLock.ReadRecordAsync(path);

        if (another)
        {
            await Assert.That(there!.Origin).IsEqualTo(second.Origin);
            await Assert.That(there.Purpose).IsEqualTo("the second session here");
            await Assert.That(there.HolderHistory.Count).IsEqualTo(second.HolderHistory.Count);
            await Assert.That(there.LogLength).IsEqualTo(second.LogLength);
        }
        else
        {
            await Assert.That(there).IsNull();
            await Assert.That(File.Exists(path.LockFile)).IsFalse().Because("the refused call left a lock file in a folder without a session");
        }
    }

    /// <summary>
    /// Before a destroy takes the folder it looks through it, and asks the index, for other sessions. The session it
    /// means is the one that stood there when the call came, and not the one it finds when it has looked.
    /// </summary>
    [Test]
    public async Task ADestroyThatLookedThroughTheFolderDoesNothingToAnotherSessionThere()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var path = await PlantAsync(Path.Combine(sessions.Root, "one-folder"), "the first session here");
        var ready = await PlantAsync(Path.Combine(sessions.Root, "ready"), "the second session here");
        var second = (await SessionLock.ReadRecordAsync(ready))!;
        var asked = await GiveTheLookSomethingToAskAsync(sessions, path);

        await KeptOnRed.WaitUntilOthersLetGoAsync(path.FullPath);
        await KeptOnRed.WaitUntilOthersLetGoAsync(ready.FullPath);

        Task<JsonObject> asking;

        // The index waits for an entry that it may not read just now.
        using (DirectoryDenial.Apply(sessions.Environment.Paths.IndexDirectory, FileSystemRights.ReadData, InheritanceFlags.ObjectInherit, PropagationFlags.InheritOnly))
        {
            asking = CallAsync(rig, SessionToolSurface.Destroy, ArgumentsOf(SessionToolSurface.Destroy, path.FullPath));

            await WaitUntilAsync(() => File.Exists($"{asked}-shm"), "the destroy never looked through the folder");
            await MoveAwayDuringTheLookAsync(path.FullPath, Path.Combine(sessions.Root, "moved-away"));
            await KeptOnRed.MoveOnceOthersLetGoAsync(ready.FullPath, path.FullPath);
        }

        var refused = await asking.WaitAsync(TestDefaults.InProcessHang);
        var there = await SessionLock.ReadRecordAsync(path);

        await Assert.That(there?.Purpose).IsEqualTo("the second session here").Because(TextOf(refused));
        await Assert.That((there!.Origin, there.HolderHistory.Count, there.LogLength)).IsEqualTo((second.Origin, second.HolderHistory.Count, second.LogLength));
        await Assert.That((bool?)refused["isError"]).IsTrue().Because(TextOf(refused));
        await Assert.That(TextOf(refused)).Contains(SessionErrors.SessionWasDeletedWhileTheCallWaited(path.FullPath, another: true));
    }

    /// <summary>
    /// The same when the other session is open by then, in this BrowserAI and for this client. It goes on, with its
    /// browser server.
    /// </summary>
    [Test]
    public async Task ADestroyThatLookedThroughTheFolderLeavesAnotherSessionOpenThere()
    {
        // On a clock of its own neither answer turns into `still_running`, however long the two calls take on a busy PC.
        await using var sessions = await RigSessionEnvironment.CreateAsync(child => child.Tools["browser_navigate"] = new FakeToolBehaviour(), opensDefaultSession: false, clock: new ManualClock());
        await using var rig = await SessionHostRig.StartAsync(sessions);

        // The second session was made here too, so that its resume meets no folder that was moved.
        var directory = Path.Combine(sessions.Root, "one-folder");
        var ready = Path.Combine(sessions.Root, "ready");

        _ = await PlantAsync(directory, "the second session here");
        await KeptOnRed.MoveOnceOthersLetGoAsync(directory, ready);

        var path = await PlantAsync(directory, "the first session here");
        var asked = await GiveTheLookSomethingToAskAsync(sessions, path);
        var client = await rig.ConnectAsync("the client that destroys the one and opens the other");

        await KeptOnRed.WaitUntilOthersLetGoAsync(directory);
        await KeptOnRed.WaitUntilOthersLetGoAsync(ready);

        int destroying;
        int resuming;
        LiveSession opened;

        // The index waits for an entry that it may not read just now.
        using (DirectoryDenial.Apply(sessions.Environment.Paths.IndexDirectory, FileSystemRights.ReadData, InheritanceFlags.ObjectInherit, PropagationFlags.InheritOnly))
        {
            destroying = await BeginAsync(client, SessionToolSurface.Destroy, directory);

            await WaitUntilAsync(() => File.Exists($"{asked}-shm"), "the destroy never looked through the folder");
            await MoveAwayDuringTheLookAsync(directory, Path.Combine(sessions.Root, "moved-away"));
            await KeptOnRed.MoveOnceOthersLetGoAsync(ready, directory);

            resuming = await BeginAsync(client, SessionToolSurface.Resume, directory);

            await WaitUntilAsync(() => rig.Host.Sessions.Find(directory) is not null, "the other session was never opened");
            opened = rig.Host.Sessions.Find(directory)!;
        }

        var answers = (await client.Client.AwaitManyAsync([destroying, resuming])).ToDictionary(static answer => answer.Id, static answer => answer.Envelope["result"]!.AsObject());

        await Assert.That(TextOf(answers[destroying])).IsEqualTo(SessionErrors.SessionWasDeletedWhileTheCallWaited(path.FullPath, another: true));
        await Assert.That((bool?)answers[destroying]["isError"]).IsTrue();
        await Assert.That((bool?)answers[resuming]["isError"]).IsNotEqualTo(true).Because(TextOf(answers[resuming]));
        await Assert.That(rig.Host.Sessions.Find(directory)).IsSameReferenceAs(opened);

        var navigated = await client.CallAsync("browser_navigate", ArgumentsOf("browser_navigate", directory));

        await Assert.That((bool?)navigated["isError"]).IsNotEqualTo(true).Because(TextOf(navigated));
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(1);
        await Assert.That((await SessionLock.ReadRecordAsync(path))?.Purpose).IsEqualTo("the second session here");
    }

    /// <summary>
    /// A resume waits for a reinstall and then begins again. The session it read before is still the one it means, so
    /// it gives its new purpose to no other session that stands in the folder by then.
    /// </summary>
    [Test]
    public async Task AResumeThatWaitedForAReinstallDoesNothingToAnotherSessionThere()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var path = await PlantAsync(Path.Combine(sessions.Root, "one-folder"), "the first session here");
        var ready = await PlantAsync(Path.Combine(sessions.Root, "ready"), "the second session here");
        var second = (await SessionLock.ReadRecordAsync(ready))!;
        var arguments = ArgumentsOf(SessionToolSurface.Resume, path.FullPath);
        Task<JsonObject> asking;

        arguments["purpose"] = "what the first session is for now";

        using ((await MaintenanceLock.TryTakeExclusiveAsync(sessions.Environment.Paths.BrowsersDirectory, ProvisionedBrowsers.Chromium)).Lock)
        {
            asking = CallAsync(rig, SessionToolSurface.Resume, arguments);

            await WaitUntilAsync(() => rig.Logs.Logged("waits for this machine's browsers"), "the resume never waited for the reinstall");

            await KeptOnRed.MoveOnceOthersLetGoAsync(path.FullPath, Path.Combine(sessions.Root, "moved-away"));
            await KeptOnRed.MoveOnceOthersLetGoAsync(ready.FullPath, path.FullPath);
        }

        var refused = await asking.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That((bool?)refused["isError"]).IsTrue().Because(TextOf(refused));
        await Assert.That(TextOf(refused)).Contains(SessionErrors.SessionWasDeletedWhileTheCallWaited(path.FullPath, another: true));
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(0);

        var there = (await SessionLock.ReadRecordAsync(path))!;

        await Assert.That((there.Origin, there.Purpose, there.HolderHistory.Count, there.LogLength))
            .IsEqualTo((second.Origin, "the second session here", second.HolderHistory.Count, second.LogLength));
    }

    /// <summary>
    /// Whoever takes the folder next finds it as after any destroy. Were the entry in the index removed later than
    /// that, a session made there in between would lose its own.
    /// </summary>
    [Test]
    public async Task ADestroyedSessionIsOutOfTheIndexBeforeItsFolderCanBeTaken()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var path = SessionPath.For(Path.Combine(sessions.Root, "destroyed-and-taken"));
        var index = new SessionIndex(sessions.Environment.Paths, NullLogger.Instance);

        _ = await CallOkAsync(rig, SessionToolSurface.Init, ArgumentsOf(SessionToolSurface.Init, path.FullPath));

        // An init gives its entry up when another program has the new file open for half a second.
        await index.RecordUntilKnownAsync(path);

        var destroying = CallAsync(rig, SessionToolSurface.Destroy, ArgumentsOf(SessionToolSurface.Destroy, path.FullPath));
        bool? stillInTheIndex = null;

        using (var gate = MachineMutex.Create(path.MutexName))
        {
            var clock = Stopwatch.StartNew();

            while (stillInTheIndex is null && clock.Elapsed < TestDefaults.InProcessHang)
            {
                var hold = await gate.HoldAsync(LockScopes.PerDirectoryGate);

                try
                {
                    stillInTheIndex = File.Exists(path.DataFile) ? null : index.Knows(path);
                }
                finally
                {
                    await hold.DisposeAsync();
                }

                // So that the destroy gets its turn.
                await Task.Delay(TimeSpan.FromMilliseconds(1));
            }
        }

        var destroyed = await destroying;

        await Assert.That((bool?)destroyed["isError"]).IsNotEqualTo(true).Because(TextOf(destroyed));
        await Assert.That(stillInTheIndex).IsFalse();
    }

    /// <summary>
    /// A session whose client went is let go when nothing is worth keeping. A chat that takes it over in the last
    /// moment keeps it, so the reason is asked for once more in the step that reserves the release.
    /// </summary>
    [Test]
    public async Task ASessionIsOnlyLetGoWhileItsReasonHolds()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(child => child.Tools["browser_navigate"] = new FakeToolBehaviour(), opensDefaultSession: false);
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var directory = Path.Combine(sessions.Root, "nearly-let-go");
        var gone = await rig.ConnectAsync("the client that goes");

        _ = await gone.CallAsync(SessionToolSurface.Init, ArgumentsOf(SessionToolSurface.Init, directory));
        _ = await gone.CallAsync("browser_navigate", ArgumentsOf("browser_navigate", directory));
        await gone.EndAsync();

        var live = rig.Host.Sessions.Find(directory)!;

        await Assert.That(live.IsDetached).IsTrue();
        await Assert.That(live.TryBeginRelease(still: static () => false)).IsFalse();

        // Nothing was reserved: the next client drives the session.
        var next = await rig.ConnectAsync("the client that comes back");
        var answer = await next.CallAsync("browser_navigate", ArgumentsOf("browser_navigate", directory));

        await Assert.That((bool?)answer["isError"]).IsNotEqualTo(true).Because(TextOf(answer));

        // And a session that a client drives is let go for no reason at all.
        await Assert.That(live.TryBeginRelease(still: static () => true)).IsFalse();
    }

    /// <summary>
    /// The countdown that closes an unused browser starts again at each call that names the session, also at one that
    /// names the folder through a link.
    /// </summary>
    [Test]
    public async Task ACallThatNamesTheFolderAnotherWayCountsAsUse()
    {
        var clock = new ManualClock();

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, clock: clock);
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var folder = Directory.CreateDirectory(Path.Combine(sessions.Root, "the-folder")).FullName;
        var link = Path.Combine(sessions.Root, "a-link-to-it");

        await PathAliases.JunctionAsync(link, folder);

        var client = await rig.ConnectAsync("a client that uses a link");
        var opened = await client.CallAsync(SessionToolSurface.Init, ArgumentsOf(SessionToolSurface.Init, Path.Combine(folder, "a-session")));

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

        var live = rig.Host.Sessions.Find(Path.Combine(folder, "a-session"))!;

        foreach (var tool in new[] { SessionToolSurface.Resume, SessionToolSurface.ChangePurpose, SessionToolSurface.CatchUp })
        {
            clock.Advance(TimeSpan.FromMinutes(1));

            var answer = await client.CallAsync(tool, ArgumentsOf(tool, Path.Combine(link, "a-session")));

            await Assert.That((bool?)answer["isError"]).IsNotEqualTo(true).Because(TextOf(answer));
            await Assert.That(live.LastActivity).IsEqualTo(clock.GetUtcNow()).Because(tool);
        }
    }

    /// <summary>
    /// A browser tool finds a session by one spelling of its folder. A call with another one is told which that is and is
    /// sent to no resume, because the session is open, and that session's log has the refusal.
    /// </summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ACallForTheBrowserThatSpellsTheFolderAnotherWayIsToldTheRightSpelling(bool withSlashes)
    {
        var clock = new ManualClock();

        await using var sessions = await RigSessionEnvironment.CreateAsync(child => child.Tools["browser_navigate"] = new FakeToolBehaviour(), opensDefaultSession: false, clock: clock);
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var folder = Directory.CreateDirectory(Path.Combine(sessions.Root, "the-folder")).FullName;
        var link = Path.Combine(sessions.Root, "a-link-to-it");
        var directory = Path.Combine(folder, "a-session");

        await PathAliases.JunctionAsync(link, folder);

        var client = await rig.ConnectAsync("a client that spells the folder its own way");
        var opened = await client.CallAsync(SessionToolSurface.Init, ArgumentsOf(SessionToolSurface.Init, directory));

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

        var live = rig.Host.Sessions.Find(directory)!;

        clock.Advance(TimeSpan.FromMinutes(1));

        var arguments = ArgumentsOf("browser_navigate", withSlashes ? directory.Replace('\\', '/') : Path.Combine(link, "a-session"));
        var refused = await client.CallAsync("browser_navigate", arguments);

        await Assert.That((bool?)refused["isError"]).IsTrue().Because(TextOf(refused));
        await Assert.That(TextOf(refused)).IsEqualTo(SessionErrors.SessionSpelledAnotherWay("browser_navigate", live.Location.FullPath));
        await Assert.That(sessions.SessionChildren[0].ToolCallsReceived).DoesNotContain("browser_navigate");
        await Assert.That(live.LastActivity).IsEqualTo(clock.GetUtcNow());

        var row = (await RecordedSession.LogOfAsync(directory))[^1];

        await Assert.That((row.Tool, row.Outcome, row.Why, row.Failure))
            .IsEqualTo(("browser_navigate", SessionStore.Failed, (string)arguments["why"]!, TextOf(refused)));

        // What the answer says to do.
        var answer = await client.CallAsync("browser_navigate", ArgumentsOf("browser_navigate", live.Location.FullPath));

        await Assert.That((bool?)answer["isError"]).IsNotEqualTo(true).Because(TextOf(answer));
    }

    /// <summary>
    /// The same for a call that is refused before it looks for a session: an init where one is open, and one with an
    /// argument that no tool has. The refusal goes into the session's log with what the call gave as its reason.
    /// </summary>
    [Test]
    public async Task ARefusedInitThatSpellsTheFolderAnotherWayCountsAsUseAndIsInTheLog()
    {
        var clock = new ManualClock();

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, clock: clock);
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var directory = Path.Combine(sessions.Root, "spelled-with-slashes");
        var client = await rig.ConnectAsync("a client that writes slashes");
        var opened = await client.CallAsync(SessionToolSurface.Init, ArgumentsOf(SessionToolSurface.Init, directory));

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

        var live = rig.Host.Sessions.Find(directory)!;

        foreach (var unknown in new[] { false, true })
        {
            clock.Advance(TimeSpan.FromMinutes(1));

            var arguments = ArgumentsOf(SessionToolSurface.Init, directory.Replace('\\', '/'));

            arguments["purpose"] = $"what this call is for, with an argument nobody knows: {unknown}";

            if (unknown)
            {
                arguments["noSuchArgument"] = true;
            }

            var refused = await client.CallAsync(SessionToolSurface.Init, arguments);

            await Assert.That((bool?)refused["isError"]).IsTrue().Because(TextOf(refused));
            await Assert.That(live.LastActivity).IsEqualTo(clock.GetUtcNow()).Because(TextOf(refused));
            await Assert.That(live.Idle!.ClosesAt).IsEqualTo(clock.GetUtcNow() + live.Idle.Period);

            var row = (await RecordedSession.LogOfAsync(directory))[^1];

            await Assert.That((row.Tool, row.Outcome, row.Why, row.Failure))
                .IsEqualTo((SessionToolSurface.Init, SessionStore.Failed, (string)arguments["purpose"]!, TextOf(refused)));
        }
    }

    /// <summary>A session that was opened and closed before the test.</summary>
    private static async Task<SessionPath> PlantAsync(string directory, string purpose)
    {
        var path = SessionPath.For(directory);

        SessionFolders.Create(path);
        await (await SessionLock.TryAcquireAsync(
            path,
            new SessionLockRequest { Browser = ProvisionedBrowsers.Chromium, Purpose = purpose },
            NullLogger.Instance)).Acquired!.DisposeAsync();

        return path;
    }

    /// <summary>
    /// Makes a destroy of a session ask the index, and shows when it is about to: the look through the folder opens the
    /// file that is named here, which another program made, and a read leaves a second file beside it.
    /// </summary>
    private static async Task<string> GiveTheLookSomethingToAskAsync(RigSessionEnvironment sessions, SessionPath path)
    {
        var asked = Path.Combine(Directory.CreateDirectory(Path.Combine(path.FullPath, "work")).FullName, SessionLayout.DataFileName);

        using (var another = SqliteDatabase.OpenForWriting(asked))
        {
            _ = another.Query("PRAGMA journal_mode=WAL;");
            another.Execute("CREATE TABLE bookmarks (id INTEGER PRIMARY KEY, url TEXT);");
        }

        await new SessionIndex(sessions.Environment.Paths, NullLogger.Instance).RecordUntilKnownAsync(await PlantAsync(Path.Combine(sessions.Root, "listed"), "a session in the index"));

        return asked;
    }

    /// <summary>Sends a call and does not wait for its answer.</summary>
    private static Task<int> BeginAsync(HostConnection client, string tool, string directory) =>
        client.Client.BeginAsync("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = ArgumentsOf(tool, directory) });

    /// <summary>
    /// Moves the session away that a destroy has looked through, while its look waits for the index. That wait has an end, and
    /// a destroy that goes on after it deletes the session where it stands.
    /// </summary>
    private static async Task MoveAwayDuringTheLookAsync(string from, string to)
    {
        var moved = false;

        await WaitUntilAsync(() => (moved = IsMoved(from, to)) || !Directory.Exists(from), "the folder could never be moved away");

        if (!moved)
        {
            Assert.Fail($"The destroy deleted the first session before it could be moved away: its look waits for the index for {RenameWindow.Budget.TotalSeconds} s only, and this PC needed longer.");
        }
    }

    /// <summary>Moves a folder, which Windows refuses while a program has a file in it open.</summary>
    private static bool IsMoved(string from, string to)
    {
        try
        {
            Directory.Move(from, to);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static bool IsDeleted(string file)
    {
        try
        {
            File.Delete(file);
            return true;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>What a call of each tool is sent with, so that nothing but the subject of the test can refuse it.</summary>
    private static JsonObject ArgumentsOf(string tool, string directory) => tool switch
    {
        SessionToolSurface.Init or SessionToolSurface.Resume => new JsonObject
        {
            ["directory"] = directory,
            [tool is SessionToolSurface.Init ? "purpose" : "why"] = "a session somebody else may want too",
            [RunSettingNames.Headed] = false,
            [RunSettingNames.Transcript] = false,
            [RunSettingNames.CaptureNetwork] = false,
            [IdleSetting.ParameterName] = 10,
        },
        SessionToolSurface.Destroy => new JsonObject { ["directory"] = directory, ["why"] = "the suite destroying the first session" },
        SessionToolSurface.ChangePurpose => new JsonObject
        {
            [SessionToolSurface.SessionParameter] = directory,
            ["purpose"] = "another purpose",
            ["why"] = "the suite changing the purpose",
        },
        SessionToolSurface.CatchUp => new JsonObject { [SessionToolSurface.SessionParameter] = directory, ["why"] = "the suite looking" },
        _ => new JsonObject { [SessionToolSurface.SessionParameter] = directory, ["why"] = "the suite driving the browser", ["url"] = "data:text/html,x" },
    };
}
