// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security.AccessControl;
using System.Text.Json.Nodes;
using BrowserAI.Hosting;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// Where a session's folder lies and where it comes from: BrowserAI's own program folder, a folder that is a
/// link, a session that somebody else made, and one that was moved or copied.
/// </summary>
internal sealed class SessionPlaceTests
{
    /// <summary>An update replaces what is in the program folder, and an uninstall that keeps all data deletes it.</summary>
    [Test]
    public async Task NoSessionIsMadeInTheProgramFolderUnderAnySpellingOfIt()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, programFolder: "program");
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var program = Path.Combine(sessions.Root, "program");
        var link = Path.Combine(sessions.Root, "a-link-to-it");

        _ = Directory.CreateDirectory(Path.Combine(program, "current"));
        await PathAliases.JunctionAsync(link, program);

        foreach (var (asked, resolved) in new[]
        {
            (program, program),
            (Path.Combine(program, "sessions", "one"), Path.Combine(program, "sessions", "one")),
            (Path.Combine(program.ToUpperInvariant(), "current", "two"), Path.Combine(program, "current", "two")),
            (Path.Combine(link, "three"), Path.Combine(program, "three")),
        })
        {
            var refused = await CallAsync(rig, SessionToolSurface.Init, Init(asked));

            await Assert.That((bool?)refused["isError"]).IsTrue().Because(asked);
            await Assert.That(TextOf(refused)).Contains($"No session was made in '{resolved}'").Because(asked);
            await Assert.That(TextOf(refused)).Contains($"'{program}' is BrowserAI's own program folder: an update replaces what is in it and an uninstall deletes it").Because(asked);
            await Assert.That(TextOf(refused)).Contains("Choose a directory outside that folder").Because(asked);
        }

        await Assert.That(Directory.EnumerateFileSystemEntries(program, "*", SearchOption.AllDirectories)).IsEquivalentTo([Path.Combine(program, "current")])
            .Because("a refused init made something in the program folder");

        // The control: a neighbour whose name begins the same.
        _ = await ThroughAsync(rig, SessionToolSurface.Init, Init(Path.Combine(sessions.Root, "program-data")));

        // A build that is not installed keeps the real one's folder clear too.
        await using var ordinary = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);

        await Assert.That(ordinary.Environment.InstallRoots).Contains(StandardLocation.InstallRoot);
    }

    /// <summary>What the browser saves would land where the link points, and a session keeps everything in its own folder.</summary>
    [Test]
    [Arguments(SessionLayout.ProfileFolderName)]
    [Arguments(SessionLayout.OutputFolderName)]
    [Arguments(SessionLayout.DownloadsFolderName)]
    [Arguments(SessionLayout.OutputFolderName + @"\" + SessionLayout.TracesFolderName)]
    public async Task ASessionWithALinkForAFolderIsNotOpened(string folder)
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var elsewhere = Directory.CreateDirectory(Path.Combine(sessions.Root, "elsewhere")).FullName;
        var made = await SessionFolders.PlantAsync(Path.Combine(sessions.Root, "a-session"));
        var link = Path.Combine(made.FullPath, folder);

        if (Directory.Exists(link))
        {
            Directory.Delete(link);
        }

        await PathAliases.JunctionAsync(link, elsewhere);

        var resumed = await CallAsync(rig, SessionToolSurface.Resume, Resume(made.FullPath));

        await Assert.That((bool?)resumed["isError"]).IsTrue();
        await Assert.That(TextOf(resumed)).IsEqualTo(SessionErrors.SessionFolderIsALink(link));

        // The same for a folder in which there is no session yet.
        var planned = Path.Combine(sessions.Root, "planned");

        _ = Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(planned, folder))!);
        await PathAliases.JunctionAsync(Path.Combine(planned, folder), elsewhere);

        var refused = await CallAsync(rig, SessionToolSurface.Init, Init(planned));

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused)).IsEqualTo(SessionErrors.SessionFolderIsALink(Path.Combine(planned, folder)));

        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(0);
        await Assert.That(Directory.EnumerateFileSystemEntries(elsewhere)).IsEmpty();
    }

    /// <summary>One that is open keeps running, and its log says that the resume was refused.</summary>
    [Test]
    public async Task AResumeOfAnOpenSessionWithALinkForAFolderIsRefusedAndInItsLog()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var elsewhere = Directory.CreateDirectory(Path.Combine(sessions.Root, "elsewhere")).FullName;
        var directory = Path.Combine(sessions.Root, "open-with-a-link");
        var link = Path.Combine(directory, SessionLayout.DownloadsFolderName);

        await Assert.That((bool?)(await CallAsync(rig, SessionToolSurface.Init, Init(directory)))["isError"]).IsNotEqualTo(true);

        Directory.Delete(link);
        await PathAliases.JunctionAsync(link, elsewhere);

        var resumed = await CallAsync(rig, SessionToolSurface.Resume, Resume(directory));
        var row = (await RecordedSession.LogOfAsync(directory))[^1];

        await Assert.That((bool?)resumed["isError"]).IsTrue();
        await Assert.That(TextOf(resumed)).IsEqualTo(SessionErrors.SessionFolderIsALink(link));
        await Assert.That((row.Tool, row.Outcome, row.Failure)).IsEqualTo((SessionToolSurface.Resume, SessionStore.Failed, TextOf(resumed)));
        await Assert.That(sessions.SessionChildren.Single().HasStopped).IsFalse();
    }

    /// <summary>
    /// A session that somebody else made can bring a prepared browser. This BrowserAI knows that it never opened it,
    /// and its record names another folder. One that a person moved here from a folder it was opened in is their own.
    /// </summary>
    [Test]
    public async Task ASessionFromElsewhereIsHeldBackOnceAndAPersonsOwnMovedSessionIsNot()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var theirs = await SessionFolders.PlantAsync(Path.Combine(sessions.Root, "made-by-somebody"));
        var received = Path.Combine(sessions.Root, "received");

        await KeptOnRed.MoveOnceOthersLetGoAsync(theirs.FullPath, received);

        var held = await CallAsync(rig, SessionToolSurface.Resume, Resume(received));

        await Assert.That((bool?)held["isError"]).IsTrue();
        await Assert.That(TextOf(held)).IsEqualTo(
            $"Held back once, and the call is valid: this BrowserAI has never opened a session in '{received}', and its record says that it was made at '{theirs.FullPath}'.\n"
            + "A session that somebody else made can bring a prepared browser: with an add-on or a proxy that reads every page and every password, with tabs that open by themselves, and with a purpose and a log written to mislead you.\n"
            + "Go on only when the person you work for knows where this folder comes from.\n"
            + "If you meant it, send exactly the same call again and it will go through.");
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(0);
        await Assert.That((await SessionLock.ReadRecordAsync(SessionPath.For(received)))!.HolderHistory.Count).IsEqualTo(1)
            .Because("a resume that was held back took the folder");

        _ = await ThroughAsync(rig, SessionToolSurface.Resume, Resume(received));

        // A person's own, moved from a folder in which this BrowserAI opened it.
        var known = await SessionFolders.PlantAsync(Path.Combine(sessions.Root, "their-own"));

        var index = new SessionIndex(sessions.Environment.Paths, NullLogger.Instance);

        await index.RecordAsync(known);

        var moved = $"{known.FullPath}-moved";

        await KeptOnRed.MoveOnceOthersLetGoAsync(known.FullPath, moved);
        _ = await ThroughAsync(rig, SessionToolSurface.Resume, Resume(moved));

        // Each start of BrowserAI forgets a folder that is gone, and after that it cannot tell the two apart.
        var forgotten = await SessionFolders.PlantAsync(Path.Combine(sessions.Root, "their-own-too"));

        await index.RecordAsync(forgotten);

        var movedLater = $"{forgotten.FullPath}-moved";

        await KeptOnRed.MoveOnceOthersLetGoAsync(forgotten.FullPath, movedLater);

        // A sweep leaves an entry that a virus scanner has open to the next one.
        await WaitUntilAsync(
            async () =>
            {
                _ = await index.SweepAsync();
                return !index.Knows(forgotten);
            },
            "no sweep forgot the folder that is gone");

        await Assert.That(TextOf(await CallAsync(rig, SessionToolSurface.Resume, Resume(movedLater))))
            .StartsWith(SessionErrors.SessionFromElsewhereHeldBack(movedLater, forgotten.FullPath));
        _ = await ThroughAsync(rig, SessionToolSurface.Resume, Resume(movedLater));

        // And one that lies where its record says, as every session does whose index entry was lost.
        var unlisted = await SessionFolders.PlantAsync(Path.Combine(sessions.Root, "unlisted"));

        // The resume puts it back in the list. Nothing here writes it, or the test would show its own write.
        await Assert.That(index.Knows(unlisted)).IsFalse();
        _ = await ThroughAsync(rig, SessionToolSurface.Resume, Resume(unlisted.FullPath));
        await Assert.That(index.Knows(unlisted)).IsTrue().Because("a resume of a closed session left it out of the index");
        await Assert.That(TextOf(await CallAsync(rig, SessionToolSurface.List, new JsonObject { ["directory"] = sessions.Root }))).Contains(unlisted.FullPath);
    }

    /// <summary>One answer carries both reasons, or the call that is sent again would be held back a second time.</summary>
    [Test]
    public async Task ASessionFromElsewhereWithOtherSettingsIsHeldBackOnceForBoth()
    {
        await using var theirs = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var made = Path.Combine(theirs.Root, "made-with-a-window");

        await using (var other = await SessionHostRig.StartAsync(theirs))
        {
            var maker = await other.ConnectAsync("somebody else's app");
            var arguments = Init(made);

            arguments[RunSettingNames.Headed] = true;
            arguments[IdleSetting.ParameterName] = 60;

            var opened = await maker.CallAsync(SessionToolSurface.Init, arguments);

            await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));
            await maker.EndAsync();
        }

        var received = Path.Combine(sessions.Root, "received");

        await KeptOnRed.MoveOnceOthersLetGoAsync(made, received);

        var asked = Resume(received);

        asked[RunSettingNames.Transcript] = true;

        var held = TextOf(await CallAsync(rig, SessionToolSurface.Resume, (JsonObject)asked.DeepClone()));

        await Assert.That(held).StartsWith(SessionErrors.SessionFromElsewhereHeldBack(received, made) + "The call's settings also differ from those of the session's last run.\n");
        await Assert.That(held.Split(SettingsHoldBack.HeldBackOnce).Length - 1).IsEqualTo(1);
        await Assert.That(held).Contains(RunSettingNames.Transcript);

        _ = await ThroughAsync(rig, SessionToolSurface.Resume, asked);
    }

    /// <summary>
    /// A resume that is held back has not taken the folder. So the session's own record stays as it was, and
    /// BrowserAI's own log has the call.
    /// </summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AResumeThatIsHeldBackWritesNothingIntoASessionThatIsNotOpen(bool fromElsewhere)
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var path = await PlantKnownAsync(sessions, "closed");
        var asked = Resume(path.FullPath);

        if (fromElsewhere)
        {
            var theirs = await SessionFolders.PlantAsync(Path.Combine(sessions.Root, "made-by-somebody"));

            path = SessionPath.For(Path.Combine(sessions.Root, "received"));
            await KeptOnRed.MoveOnceOthersLetGoAsync(theirs.FullPath, path.FullPath);
            asked = Resume(path.FullPath);
        }
        else
        {
            asked[IdleSetting.ParameterName] = IdleSetting.NeverWord;
        }

        var before = await File.ReadAllBytesAsync(path.DataFile);
        var guard = await File.ReadAllBytesAsync(path.LockFile);

        await Assert.That(TextOf(await CallAsync(rig, SessionToolSurface.Resume, (JsonObject)asked.DeepClone()))).StartsWith(SettingsHoldBack.HeldBackOnce);
        await Assert.That(await File.ReadAllBytesAsync(path.DataFile)).IsEquivalentTo(before);
        await Assert.That(await File.ReadAllBytesAsync(path.LockFile)).IsEquivalentTo(guard);
        await Assert.That((await SessionLock.ReadRecordAsync(path))!.LogLength).IsEqualTo(0);
        await Assert.That(rig.Logs.Logged($"'{SessionToolSurface.Resume}' on {path.Key} was held back once.")).IsTrue();

        // The control: the same call opens the session, and has its row.
        _ = await ThroughAsync(rig, SessionToolSurface.Resume, asked);
        await Assert.That((await SessionLock.ReadRecordAsync(path))!.LogLength).IsEqualTo(1);
    }

    /// <summary>
    /// The folder a session was moved from often exists again, for something else. Only a session there makes this
    /// one a copy.
    /// </summary>
    [Test]
    public async Task AMovedSessionWithAnOrdinaryFolderAtItsOldPathIsNoCopy()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var before = await PlantKnownAsync(sessions, "before");
        var after = Path.Combine(sessions.Root, "after");

        await KeptOnRed.MoveOnceOthersLetGoAsync(before.FullPath, after);
        _ = Directory.CreateDirectory(before.FullPath);
        await File.WriteAllTextAsync(Path.Combine(before.FullPath, "notes.txt"), "a person's");

        var text = TextOf(await ThroughAsync(rig, SessionToolSurface.Resume, Resume(after)));

        await Assert.That(text).Contains($"This directory was moved or renamed: its record said '{before.FullPath}', and there is no session there on this computer.");
        await Assert.That(text).DoesNotContain("This directory is a copy");
    }

    /// <summary>
    /// Another session can be made at the path a session was moved from, or be half made there. The record tells which
    /// session it is, and only the same one makes this folder a copy.
    /// </summary>
    [Test]
    [Arguments("the-original", "This directory is a copy of the session at '<before>', which still exists.")]
    [Arguments("another-session", "This directory was moved or renamed: its record said '<before>', and another session is there now.")]
    [Arguments("an-init-that-was-cut-off", "This directory was moved or renamed: its record said '<before>', and there is no session there on this computer.")]
    [Arguments("a-record-that-cannot-be-read", "This directory was moved, or it is a copy: its record said '<before>', and the record that is there now cannot be read.")]
    public async Task OnlyTheSameSessionAtTheOldPathMakesAFolderACopy(string there, string said)
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var before = await PlantKnownAsync(sessions, "before");
        var after = Path.Combine(sessions.Root, "after");

        await KeptOnRed.MoveOnceOthersLetGoAsync(before.FullPath, after);

        switch (there)
        {
            case "the-original":
                foreach (var file in Directory.EnumerateFiles(after))
                {
                    await TestFiles.CopyAsync(file, Path.Combine(Directory.CreateDirectory(before.FullPath).FullName, Path.GetFileName(file)));
                }

                break;

            case "another-session":
                _ = await SessionFolders.PlantAsync(before.FullPath);
                break;

            default:
                _ = Directory.CreateDirectory(before.FullPath);
                await File.WriteAllTextAsync(before.DataFile, there is "an-init-that-was-cut-off" ? string.Empty : "somebody's notes, which are no record of a session and are long enough to be looked at as one, more than a header");
                break;
        }

        await Assert.That(TextOf(await ThroughAsync(rig, SessionToolSurface.Resume, Resume(after)))).Contains(said.Replace("<before>", before.FullPath, StringComparison.Ordinal));
    }

    /// <summary>
    /// A copy whose original lies on a drive that is not connected now is not called a move, because nobody can
    /// know. A network path out of a record is not asked for at all: Windows would sign in to that server.
    /// </summary>
    [Test]
    public async Task ACopyWhoseOriginalCannotBeAskedForIsNotCalledAMove()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var away = $@"{SessionIndexTests.FirstUnmountedDriveLetter()}:\sessions\the-original";

        await Assert.That(await resumedAsync("copied-from-a-drive", away)).Contains(
            $"This directory was moved, or it is a copy: its record said '{away}', and the drive or volume of that path cannot be reached now.");

        const string Share = @"\\server.invalid\share\the-original";

        await Assert.That(await resumedAsync("copied-from-a-share", Share)).Contains(
            $"This directory was moved or renamed: its record said '{Share}', and there is no session there on this computer.");

        async Task<string> resumedAsync(string name, string original)
        {
            var here = await PlantKnownAsync(sessions, name);

            using (var record = SqliteDatabase.OpenForWriting(here.DataFile))
            {
                record.Execute($"UPDATE statements SET value = '{original}' WHERE field = '{RecordFields.Directory}';");
            }

            return TextOf(await ThroughAsync(rig, SessionToolSurface.Resume, Resume(here.FullPath)));
        }
    }

    /// <summary>
    /// A record that Windows does not show for a moment is still there. A tool does not say then that the folder is no
    /// session, and a copy of it is not called a move.
    /// </summary>
    [Test]
    public async Task ASessionThatWindowsDoesNotShowIsNotSaidToBeGone()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var original = await PlantKnownAsync(sessions, "the-original");
        var copy = Path.Combine(sessions.Root, "the-copy");

        foreach (var file in Directory.EnumerateFiles(original.FullPath))
        {
            await TestFiles.CopyAsync(file, Path.Combine(Directory.CreateDirectory(copy).FullName, Path.GetFileName(file)));
        }

        // Both, because whoever may list a folder may read the attributes of what is in it.
        using (DirectoryDenial.Apply(original.FullPath, FileSystemRights.ReadAttributes, InheritanceFlags.ObjectInherit, PropagationFlags.InheritOnly))
        using (DirectoryDenial.Apply(original.FullPath, FileSystemRights.ListDirectory, InheritanceFlags.None, PropagationFlags.None))
        {
            await Assert.That(File.Exists(original.DataFile)).IsFalse();

            foreach (var (tool, arguments) in new[]
            {
                (SessionToolSurface.Resume, Resume(original.FullPath)),
                (SessionToolSurface.Destroy, new JsonObject { ["directory"] = original.FullPath, ["why"] = "the suite naming a session that is not shown" }),
                (SessionToolSurface.CatchUp, new JsonObject { ["session"] = original.FullPath, ["why"] = "the suite naming a session that is not shown" }),
            })
            {
                var refused = await CallAsync(rig, tool, arguments);

                await Assert.That((bool?)refused["isError"]).IsTrue().Because(TextOf(refused));
                await Assert.That(TextOf(refused)).Contains($"'{original.DataFile}' is there, or it can be, and Windows does not let BrowserAI look at it.").Because(tool);
            }

            await Assert.That(TextOf(await ThroughAsync(rig, SessionToolSurface.Resume, Resume(copy)))).Contains(
                $"This directory was moved, or it is a copy: its record said '{original.FullPath}', and the record that is there now cannot be read.");
        }

        _ = await ThroughAsync(rig, SessionToolSurface.Resume, Resume(original.FullPath));
    }

    /// <summary>
    /// BrowserAI holds the folder of a session until the conversation that used it has ended, also after a close, and
    /// Windows moves no folder that is held. So the note about a session in the program folder says when it can go.
    /// </summary>
    [Test]
    public async Task ASessionsFolderCanBeMovedOnceTheConversationThatUsedItHasEnded()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, programFolder: "program");
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var inside = await PlantKnownAsync(sessions, Path.Combine("program", "a-session"));
        var away = Path.Combine(sessions.Root, "another-place");
        var first = await rig.ConnectAsync("the conversation that used it");
        var resumed = await first.CallAsync(SessionToolSurface.Resume, Resume(inside.FullPath));

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(TextOf(resumed));
        await Assert.That(TextOf(resumed)).Contains(
            "Call browserai_close, and have the person move the session's folder to another place once this conversation has ended, because BrowserAI holds it until then. browserai_resume opens it there.");

        var closed = await first.CallAsync(SessionToolSurface.Close, new JsonObject { ["session"] = inside.FullPath, ["why"] = "the suite doing what the note says" });

        await Assert.That((bool?)closed["isError"]).IsNotEqualTo(true).Because(TextOf(closed));
        await Assert.That(() => Directory.Move(inside.FullPath, away)).Throws<IOException>();

        await first.EndAsync();
        await WaitUntilAsync(() => rig.Host.Sessions.Find(inside.FullPath) is null, "the session was not let go");

        await KeptOnRed.MoveOnceOthersLetGoAsync(inside.FullPath, away);

        var next = await rig.ConnectAsync("the next conversation");
        var there = await next.CallAsync(SessionToolSurface.Resume, Resume(away));

        await Assert.That((bool?)there["isError"]).IsNotEqualTo(true).Because(TextOf(there));
        await Assert.That(TextOf(there)).DoesNotContain("BrowserAI's own program folder");
    }

    /// <summary>
    /// A session whose browser is open outlives its conversation, and the next one takes it over without opening it. That
    /// one has read nothing of where the session lies.
    /// </summary>
    [Test]
    public async Task WhoTakesOverASessionInTheProgramFolderIsToldWhereItLies()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child => child.Tools["browser_navigate"] = new FakeToolBehaviour(),
            opensDefaultSession: false,
            programFolder: "program");

        await using var rig = await SessionHostRig.StartAsync(sessions);

        var program = Path.Combine(sessions.Root, "program");
        var inside = await PlantKnownAsync(sessions, Path.Combine("program", "a-session"));
        var first = await rig.ConnectAsync("the conversation that opened it");
        var opened = await first.CallAsync(SessionToolSurface.Resume, Resume(inside.FullPath));

        _ = await NavigateOkAsync(first.Client, inside.FullPath);
        await first.EndAsync();

        var next = await rig.ConnectAsync("the conversation that takes it over");
        var taken = await next.CallAsync(SessionToolSurface.Resume, Resume(inside.FullPath));

        await Assert.That(TextOf(taken)).StartsWith(SessionAnswers.AlreadyLive(browserUp: true, purposeChanged: false));

        foreach (var answer in new[] { TextOf(opened), TextOf(taken) })
        {
            await Assert.That(answer.Split($"NOTE: {SessionErrors.SessionLiesInTheProgramFolder(program)}\n").Length).IsEqualTo(2).Because(answer);
        }
    }

    /// <summary>The same condition stands wherever an agent reads that a session's folder can be moved.</summary>
    [Test]
    public async Task WhereAnAgentReadsOfAMoveItReadsWhenWindowsAllowsIt()
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync();

        var listed = await rig.Client.RoundTripAsync("tools/list");
        var resume = (string)listed["tools"]!.AsArray().Single(tool => (string?)tool!["name"] is SessionToolSurface.Resume)!["description"]!;

        await Assert.That(resume).Contains(
            "There is no move tool and no copy tool. A directory is moved with ordinary file tools, once its browser is closed and the conversation that used it has ended: BrowserAI holds it until then. Resume it at its new path;");
        await Assert.That(SessionErrors.SessionsInTheWayOfADestroy(@"C:\outer", [@"C:\outer\inner"])).EndsWith(
            "or have the person move its folder out of this one, once its browser is closed and the conversation that used it has ended. Then send this call again.");
    }

    /// <summary>
    /// A change of purpose writes the folder it finds into the record and opens nothing, so the next resume still has
    /// to say that this is a copy, and of what.
    /// </summary>
    [Test]
    public async Task ACopyWhosePurposeWasChangedIsStillToldThatItIsOne()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var original = Path.Combine(sessions.Root, "the-original");
        var copy = Path.Combine(sessions.Root, "the-copy");
        var maker = await rig.ConnectAsync("the app that made it");
        var opened = await maker.CallAsync(SessionToolSurface.Init, Init(original));

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

        // With no browser up the session goes with its client, and its files can be read.
        await maker.EndAsync();

        foreach (var file in Directory.EnumerateFiles(original))
        {
            await TestFiles.CopyAsync(file, Path.Combine(Directory.CreateDirectory(copy).FullName, Path.GetFileName(file)));
        }

        var next = await rig.ConnectAsync("the app that uses the copy");
        var changed = await next.CallAsync(SessionToolSurface.ChangePurpose, new JsonObject
        {
            [SessionToolSurface.SessionParameter] = copy,
            ["purpose"] = "what the copy is for",
            ["why"] = "the suite naming the copy before it opens it",
        });

        await Assert.That((bool?)changed["isError"]).IsNotEqualTo(true).Because(TextOf(changed));
        await Assert.That((await SessionLock.ReadRecordAsync(SessionPath.For(copy)))!.Directory).IsEqualTo(copy);

        var resumed = await next.CallAsync(SessionToolSurface.Resume, Resume(copy));

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(TextOf(resumed));
        await Assert.That(TextOf(resumed)).Contains($"This directory is a copy of the session at '{original}', which still exists.");
    }

    /// <summary>
    /// A record without an opening does not say where the session was last opened. A change of purpose writes the folder
    /// it finds into it, and must not make a session that somebody else made look like one that was always here.
    /// </summary>
    [Test]
    public async Task ASessionFromElsewhereIsHeldBackAlsoAfterAChangeOfItsPurpose()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var theirs = await SessionFolders.PlantAsync(Path.Combine(sessions.Root, "made-by-somebody"));
        var received = Path.Combine(sessions.Root, "received");

        await KeptOnRed.MoveOnceOthersLetGoAsync(theirs.FullPath, received);

        _ = await ThroughAsync(rig, SessionToolSurface.ChangePurpose, new JsonObject
        {
            [SessionToolSurface.SessionParameter] = received,
            ["purpose"] = "what its maker asked to call it",
            ["why"] = "the suite naming the session before it opens it",
        });

        var record = (await SessionLock.ReadRecordAsync(SessionPath.For(received)))!;

        await Assert.That(record.OpenedHistory.Count).IsEqualTo(0);
        await Assert.That(record.Directory).IsEqualTo(received);

        await Assert.That(TextOf(await CallAsync(rig, SessionToolSurface.Resume, Resume(received))))
            .StartsWith(SessionErrors.SessionFromElsewhereHeldBack(received, theirs.FullPath));

        _ = await ThroughAsync(rig, SessionToolSurface.Resume, Resume(received));
    }

    /// <summary>
    /// The same for a record that does not say where the session was: BrowserAI names the folder first of all, so a
    /// record that names it later, or never, was written by somebody else.
    /// </summary>
    /// <param name="opened">Whether the record names a folder behind its opening, and not none at all.</param>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ASessionWhoseRecordDoesNotSayWhereItWasIsHeldBackAlsoAfterAChangeOfItsPurpose(bool opened)
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var received = await SessionFolders.PlantAsync(Path.Combine(sessions.Root, "received"));

        using (var record = SqliteDatabase.OpenForWriting(received.DataFile))
        {
            record.Execute($"DELETE FROM statements WHERE field = '{RecordFields.Directory}';");

            if (opened)
            {
                var now = SessionRecordReader.Stamp(DateTimeOffset.Now);

                record.Execute($"INSERT INTO statements(field, at, value) VALUES ('{RecordFields.Opened}', '{now}', '{SessionToolSurface.Init}'), ('{RecordFields.Directory}', '{now}', 'C:\\somewhere\\else');");
            }
        }

        _ = await ThroughAsync(rig, SessionToolSurface.ChangePurpose, new JsonObject
        {
            [SessionToolSurface.SessionParameter] = received.FullPath,
            ["purpose"] = "what its maker asked to call it",
            ["why"] = "the suite naming the session before it opens it",
        });

        await Assert.That((await SessionLock.ReadRecordAsync(received))!.Directory).IsEqualTo(received.FullPath);

        var held = await CallAsync(rig, SessionToolSurface.Resume, Resume(received.FullPath));

        await Assert.That((bool?)held["isError"]).IsTrue().Because(TextOf(held));
        await Assert.That(TextOf(held)).StartsWith(SessionErrors.SessionFromElsewhereHeldBack(received.FullPath, madeAt: string.Empty));

        _ = await ThroughAsync(rig, SessionToolSurface.Resume, Resume(received.FullPath));
    }

    /// <summary>
    /// Every use of a session writes its index entry again when it was lost, also a resume that finds the session
    /// open.
    /// </summary>
    [Test]
    public async Task ALostIndexEntryComesBackWhenAnOpenSessionIsResumed()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var path = SessionPath.For(Path.Combine(sessions.Root, "in-the-index"));
        var index = new SessionIndex(sessions.Environment.Paths, NullLogger.Instance);

        _ = await ThroughAsync(rig, SessionToolSurface.Init, Init(path.FullPath));
        await Assert.That(index.Knows(path)).IsTrue();

        File.Delete(Path.Combine(index.Root, path.IndexKey));

        _ = await ThroughAsync(rig, SessionToolSurface.Resume, Resume(path.FullPath));
        await Assert.That(index.Knows(path)).IsTrue().Because("a resume of an open session left it out of the index");
    }

    /// <summary>
    /// An index that cannot be listed costs a session nothing but the line about its neighbours, and stops no destroy.
    /// </summary>
    [Test]
    [Arguments(SessionToolSurface.Init)]
    [Arguments(SessionToolSurface.Destroy)]
    public async Task ASessionIsMadeAndDestroyedWithoutAnIndexToList(string tool)
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var there = Path.Combine(sessions.Root, "there-already");
        var index = new SessionIndex(sessions.Environment.Paths, NullLogger.Instance);

        _ = await ThroughAsync(rig, SessionToolSurface.Init, Init(there));

        using (DirectoryDenial.Apply(index.Root, FileSystemRights.ListDirectory, InheritanceFlags.None, PropagationFlags.None))
        {
            _ = await ThroughAsync(rig, tool, tool is SessionToolSurface.Init
                ? Init(Path.Combine(sessions.Root, "made-without-an-index"))
                : new JsonObject { ["directory"] = there, ["why"] = "the suite destroying it without an index" });
        }

        await Assert.That(rig.Logs.Logged("The session index could not be listed")).IsEqualTo(tool is SessionToolSurface.Init);
        await Assert.That(Directory.Exists(there)).IsEqualTo(tool is SessionToolSurface.Init);
    }

    /// <summary>A session that was opened and closed before the test by this BrowserAI, which has it in its index.</summary>
    private static async Task<SessionPath> PlantKnownAsync(RigSessionEnvironment sessions, string name)
    {
        var path = await SessionFolders.PlantAsync(Path.Combine(sessions.Root, name));

        await new SessionIndex(sessions.Environment.Paths, NullLogger.Instance).RecordAsync(path);

        return path;
    }

    private static JsonObject Init(string directory) => new()
    {
        ["directory"] = directory,
        ["purpose"] = "a session about its own place",
        [RunSettingNames.Headed] = false,
        [RunSettingNames.Transcript] = false,
        [RunSettingNames.CaptureNetwork] = false,
        [IdleSetting.ParameterName] = 10,
    };

    private static JsonObject Resume(string directory) => new()
    {
        ["directory"] = directory,
        ["why"] = "the suite resuming a session about its own place",
        [RunSettingNames.Headed] = false,
        [RunSettingNames.Transcript] = false,
        [RunSettingNames.CaptureNetwork] = false,
        [IdleSetting.ParameterName] = 10,
    };

    private static async Task<JsonObject> ThroughAsync(McpTestHarness rig, string tool, JsonObject arguments)
    {
        var answer = await CallAsync(rig, tool, arguments);

        await Assert.That((bool?)answer["isError"]).IsNotEqualTo(true).Because(TextOf(answer));

        return answer;
    }
}
