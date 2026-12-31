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
/// An <c>init</c> in a folder that already holds files is held back once and says what is there,
/// because a session is its whole folder and <c>browserai_destroy</c> deletes all of it.
/// </summary>
internal sealed class FolderHoldBackTests
{
    [Test]
    public async Task AnInitInAFolderThatHoldsFilesIsHeldBackOnceAndChangesNothingInIt()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await FolderWithFilesAsync(sessions, "a-project");
        var before = EntriesOf(directory);

        var held = await CallAsync(rig, InitArguments(directory));

        await Assert.That((bool?)held["isError"]).IsTrue();
        await Assert.That(TextOf(held)).IsEqualTo(
            $"Held back once, and the call is valid: '{directory}' already holds 2 files and 1 folder, and BrowserAI holds that back so that it is a choice and not an accident.\n"
            + "A session is its whole folder, so browserai_destroy deletes what is in it now as well.\n"
            + "A new folder keeps the two apart.\n"
            + "If you meant it, send exactly the same call again and it will go through.");

        await Assert.That(EntriesOf(directory)).IsEqualTo(before)
            .Because("a call that was held back changed something in the folder");

        var through = await CallAsync(rig, InitArguments(directory));

        await Assert.That((bool?)through["isError"]).IsNotEqualTo(true).Because(TextOf(through));
        await Assert.That(File.Exists(Path.Combine(directory, SessionLayout.DataFileName))).IsTrue();
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(directory, "src", "notes.txt"))).IsEqualTo("a person's");
    }

    /// <summary>
    /// The folders that an <c>init</c> makes before it writes the session's record do not count, so
    /// one that ended early can be sent again.
    /// </summary>
    [Test]
    public async Task AFolderThatIsMissingOrEmptyOrHoldsOnlyAnEndedInitsFoldersIsNotHeldBack()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var missing = Path.Combine(sessions.Root, "missing");
        var empty = Path.Combine(sessions.Root, "empty");
        var ended = Path.Combine(sessions.Root, "an-init-that-ended");

        _ = Directory.CreateDirectory(empty);
        await SessionLayout.CreateAsync(SessionPath.For(ended));
        _ = Directory.CreateDirectory(Path.Combine(ended, SessionLayout.TemporaryFolderName));
        await File.WriteAllTextAsync(Path.Combine(ended, SessionLayout.LockFileName), string.Empty);

        await Assert.That(Directory.EnumerateFileSystemEntries(ended).Count()).IsEqualTo(5);

        foreach (var directory in new[] { missing, empty, ended })
        {
            var opened = await CallAsync(rig, InitArguments(directory));

            await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));
        }

        // The control: one file in one of those folders is somebody's.
        var used = Path.Combine(sessions.Root, "an-init-that-ended-and-a-file");

        await SessionLayout.CreateAsync(SessionPath.For(used));
        await File.WriteAllTextAsync(Path.Combine(used, SessionLayout.OutputFolderName, "kept.txt"), "a person's");

        var held = await CallAsync(rig, InitArguments(used));

        await Assert.That((bool?)held["isError"]).IsTrue();
        await Assert.That(TextOf(held)).Contains(" already holds 1 file and 1 folder, ");
    }

    /// <summary>
    /// An init that ended while it wrote the record leaves a record that says nothing. The caller is told that this
    /// is no session, and can make one there or have the folder deleted.
    /// </summary>
    [Test]
    [Arguments("nothing was written")]
    [Arguments("the tables were written and nothing else")]
    public async Task ASessionWhoseInitWasCutOffCanBeMadeAgainOrDestroyed(string howFar)
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var madeAgain = await cutOffAsync("made-again");

        var resumed = await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Resume,
            ["arguments"] = new JsonObject
            {
                ["directory"] = madeAgain,
                ["why"] = "the suite resuming a session that never was",
                [RunSettingNames.Headed] = false,
                [RunSettingNames.Transcript] = false,
                [RunSettingNames.CaptureNetwork] = false,
                [IdleSetting.ParameterName] = 10,
            },
        });

        await Assert.That((bool?)resumed["isError"]).IsTrue();
        await Assert.That(TextOf(resumed)).Contains(
            $"The {SessionToolSurface.Init} of '{madeAgain}' was cut off before anything was recorded, so there is nothing to resume. "
            + $"Call {SessionToolSurface.Init} on it to make the session, or {SessionToolSurface.Destroy} to delete the directory.");

        var opened = await CallAsync(rig, InitArguments(madeAgain));

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));
        await Assert.That((await SessionLock.ReadRecordAsync(SessionPath.For(madeAgain)))!.Purpose).IsEqualTo("a session made where the suite put some files");

        var removed = await cutOffAsync("removed");
        var destroyed = await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Destroy,
            ["arguments"] = new JsonObject { ["directory"] = removed, ["why"] = "the suite removing what the init left" },
        });

        await Assert.That((bool?)destroyed["isError"]).IsNotEqualTo(true).Because(TextOf(destroyed));
        await Assert.That(TextOf(destroyed)).Contains($"Its {SessionToolSurface.Init} had been cut off before anything was recorded.");
        await Assert.That(Directory.Exists(removed)).IsFalse();

        async Task<string> cutOffAsync(string name)
        {
            var path = SessionPath.For(Path.Combine(sessions.Root, name));

            await SessionLayout.CreateAsync(path);
            await File.WriteAllTextAsync(path.LockFile, string.Empty);

            if (howFar is "nothing was written")
            {
                await File.WriteAllTextAsync(path.DataFile, string.Empty);
                return path.FullPath;
            }

            await (await SessionLock.TryAcquireAsync(
                path,
                new SessionLockRequest { Browser = ProvisionedBrowsers.Chromium, Purpose = "never recorded" },
                NullLogger.Instance)).Acquired!.DisposeAsync();

            using var record = SqliteDatabase.OpenForWriting(path.DataFile);

            record.Execute("DELETE FROM statements;");
            record.Execute("DELETE FROM log;");

            return path.FullPath;
        }
    }

    /// <summary>The memory of what was said is the connection's own.</summary>
    [Test]
    public async Task AnotherConnectionIsHeldBackForTheSameFolder()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var host = await SessionHostRig.StartAsync(sessions);

        var directory = await FolderWithFilesAsync(sessions, "two-connections");
        var first = await host.ConnectAsync("the first client");
        var second = await host.ConnectAsync("the second client");

        var heldOnFirst = await first.CallAsync(SessionToolSurface.Init, InitArguments(directory));
        var heldOnSecond = await second.CallAsync(SessionToolSurface.Init, InitArguments(directory));

        await Assert.That((bool?)heldOnFirst["isError"]).IsTrue();
        await Assert.That((bool?)heldOnSecond["isError"]).IsTrue()
            .Because("a folder one connection was told of went through on another");
        await Assert.That(TextOf(heldOnSecond)).IsEqualTo(TextOf(heldOnFirst));

        var through = await second.CallAsync(SessionToolSurface.Init, InitArguments(directory));

        await Assert.That((bool?)through["isError"]).IsNotEqualTo(true).Because(TextOf(through));
    }

    /// <summary>
    /// Every reason that applies stands in the one answer, so what it says about sending the same
    /// call again is true.
    /// </summary>
    [Test]
    public async Task ALongerIdleTimeIsSaidInTheSameAnswerAndTheSameCallThenGoesThrough()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var both = await FolderWithFilesAsync(sessions, "both-at-once");
        var held = await CallAsync(rig, InitArguments(both, idle: IdleSetting.NeverWord));

        await Assert.That((bool?)held["isError"]).IsTrue();
        await Assert.That(TextOf(held)).Contains(" already holds 2 files and 1 folder, ");
        await Assert.That(TextOf(held)).Contains("It also sets a longer idle time than the default. Updates wait while this browser is open.");

        var through = await CallAsync(rig, InitArguments(both, idle: IdleSetting.NeverWord));

        await Assert.That((bool?)through["isError"]).IsNotEqualTo(true).Because(TextOf(through));

        // With another idle time it is another call, which has not been held back yet.
        var later = await FolderWithFilesAsync(sessions, "one-after-the-other");

        await Assert.That(TextOf(await CallAsync(rig, InitArguments(later)))).DoesNotContain("idle time");

        var heldForTheIdleTime = await CallAsync(rig, InitArguments(later, idle: IdleSetting.NeverWord));

        await Assert.That((bool?)heldForTheIdleTime["isError"]).IsTrue();
        await Assert.That(TextOf(heldForTheIdleTime)).Contains(" already holds 2 files and 1 folder, ");
        await Assert.That(TextOf(heldForTheIdleTime)).Contains("It also sets a longer idle time than the default.");

        var throughAsWell = await CallAsync(rig, InitArguments(later, idle: IdleSetting.NeverWord));

        await Assert.That((bool?)throughAsWell["isError"]).IsNotEqualTo(true).Because(TextOf(throughAsWell));
    }

    /// <summary>
    /// The hold-back is used up when the call has gone through, and not when it was repeated.
    /// </summary>
    [Test]
    public async Task ARepeatThatFailsForAnotherReasonIsNotHeldBackAgain()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        // A file where the session needs a folder, so Windows refuses the init.
        var directory = Path.Combine(sessions.Root, "in-the-way");
        var inTheWay = Path.Combine(directory, SessionLayout.ProfileFolderName);

        _ = Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(inTheWay, "a person's");

        await Assert.That(TextOf(await CallAsync(rig, InitArguments(directory)))).StartsWith(SettingsHoldBack.HeldBackOnce);

        var failed = await CallAsync(rig, InitArguments(directory));

        await Assert.That((bool?)failed["isError"]).IsTrue();
        await Assert.That(TextOf(failed)).StartsWith($"'{directory}' could not be created (");

        // Still one file, under another name.
        await TestFiles.WaitUntilOthersLetGoAsync(inTheWay);
        File.Move(inTheWay, Path.Combine(directory, "letter.txt"));

        var through = await CallAsync(rig, InitArguments(directory));

        await Assert.That((bool?)through["isError"]).IsNotEqualTo(true).Because(TextOf(through));
    }

    /// <summary>
    /// What the folder holds is part of the call: with one more file, the caller has not been told
    /// what a destroy would take.
    /// </summary>
    [Test]
    public async Task ARepeatInAFolderThatHoldsMoreByThenIsHeldBackForWhatItHoldsNow()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await FolderWithFilesAsync(sessions, "still-growing");

        await Assert.That(TextOf(await CallAsync(rig, InitArguments(directory)))).Contains(" already holds 2 files and 1 folder, ");
        await File.WriteAllTextAsync(Path.Combine(directory, "one more.txt"), "a person's");

        var held = await CallAsync(rig, InitArguments(directory));

        await Assert.That((bool?)held["isError"]).IsTrue();
        await Assert.That(TextOf(held)).Contains(" already holds 3 files and 1 folder, ");

        var through = await CallAsync(rig, InitArguments(directory));

        await Assert.That((bool?)through["isError"]).IsNotEqualTo(true).Because(TextOf(through));
    }

    /// <summary>
    /// A folder that cannot be listed must not pass for an empty one. Once it can be listed, it is
    /// held back for what it holds.
    /// </summary>
    [Test]
    public async Task AnInitInAFolderThatCannotBeListedIsRefusedEveryTime()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await FolderWithFilesAsync(sessions, "not-to-be-seen");

        using (DirectoryDenial.Apply(directory, FileSystemRights.ListDirectory, InheritanceFlags.None, PropagationFlags.None))
        {
            var seen = await FolderContents.OfAsync(SessionPath.For(directory));

            await Assert.That(seen.CannotBeListed).IsNotNull();
            await Assert.That(seen.IsEmpty).IsFalse();

            for (var time = 1; time <= 2; time++)
            {
                var refused = await CallAsync(rig, InitArguments(directory));

                await Assert.That((bool?)refused["isError"]).IsTrue();
                await Assert.That(TextOf(refused)).IsEqualTo(
                    $"No session was made in '{directory}': that folder is there, and BrowserAI cannot see what is in it. Windows said: {seen.CannotBeListed} "
                    + "A session is its whole folder, so browserai_destroy would delete what is in it now as well, and BrowserAI cannot tell you what that is. "
                    + "Nothing was created and nothing was changed. Name another folder, or ask the person to give this Windows account access to this one.");
            }
        }

        await Assert.That(Directory.EnumerateFileSystemEntries(directory).Count()).IsEqualTo(2)
            .Because("a refused init left something in the folder");

        var held = await CallAsync(rig, InitArguments(directory));

        await Assert.That(TextOf(held)).Contains(" already holds 2 files and 1 folder, ");
    }

    /// <summary>
    /// A listing can also fail after its first entry, as on a disk that breaks. A folder of which only that was seen is
    /// not said to be empty.
    /// </summary>
    [Test]
    public async Task AFolderWhoseListingBreaksOffIsNotSaidToBeEmpty()
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-contents-cut-off");

        const string Said = "the disk broke under the listing";

        var seen = await FolderContents.OfAsync(SessionPath.For(scratch.Path), static (_, most) => most is 1 ? [] : throw new IOException(Said));

        await Assert.That(seen.IsEmpty).IsFalse();
        await Assert.That(seen.CannotBeListed).IsEqualTo(Said);
    }

    /// <summary>
    /// A folder inside it that cannot be listed counts as one folder, also under a name that is
    /// BrowserAI's own.
    /// </summary>
    [Test]
    public async Task AFolderInItThatCannotBeListedCountsAsOne()
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-contents-denied");

        foreach (var name in new[] { "letters", SessionLayout.ProfileFolderName })
        {
            var directory = Path.Combine(scratch.Path, $"around-{name}");
            var inside = Path.Combine(directory, name);

            _ = Directory.CreateDirectory(inside);

            // The control: empty and to be seen, the one that is BrowserAI's own counts for nothing.
            await Assert.That((await FolderContents.OfAsync(SessionPath.For(directory))).IsEmpty).IsEqualTo(name == SessionLayout.ProfileFolderName);

            using (DirectoryDenial.Apply(inside, FileSystemRights.ListDirectory, InheritanceFlags.None, PropagationFlags.None))
            {
                var seen = await FolderContents.OfAsync(SessionPath.For(directory));

                await Assert.That((seen.Files, seen.Folders, seen.IsEmpty)).IsEqualTo((0, 1, false));
                await Assert.That(seen.Describe()).IsEqualTo("at least 1 folder").Because("nobody knows what is in that one");
            }
        }
    }

    /// <summary>Hidden files count too, and a link counts as one and is not followed.</summary>
    [Test]
    public async Task TheCountTakesEveryFileAndFolderAndStopsAtAThousand()
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-contents");

        var directory = Path.Combine(scratch.Path, "counted");
        var elsewhere = Path.Combine(scratch.Path, "elsewhere");

        _ = Directory.CreateDirectory(Path.Combine(directory, "one", "two"));
        _ = Directory.CreateDirectory(elsewhere);
        await File.WriteAllTextAsync(Path.Combine(directory, "one", "two", "deep.txt"), "deep");
        await File.WriteAllTextAsync(Path.Combine(elsewhere, "not-counted.txt"), "behind the link");
        await PathAliases.JunctionAsync(Path.Combine(directory, "link"), elsewhere);

        var hidden = Path.Combine(directory, "hidden.txt");
        await File.WriteAllTextAsync(hidden, "hidden");
        File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.System);

        var counted = await FolderContents.OfAsync(SessionPath.For(directory));

        await Assert.That(counted).IsEqualTo(new FolderContents(Files: 2, Folders: 3, More: false));
        await Assert.That(counted.Describe()).IsEqualTo("2 files and 3 folders");

        await FillAsync(directory, FolderContents.CountedAtMost - 5);

        var full = await FolderContents.OfAsync(SessionPath.For(directory));

        await Assert.That(full).IsEqualTo(new FolderContents(Files: FolderContents.CountedAtMost - 3, Folders: 3, More: false));

        await File.WriteAllTextAsync(Path.Combine(directory, "one", "two", "one more.txt"), "one more");

        var over = await FolderContents.OfAsync(SessionPath.For(directory));

        await Assert.That(over.More).IsTrue();
        await Assert.That(over.Files + over.Folders).IsEqualTo(FolderContents.CountedAtMost);
        await Assert.That(over.Describe()).IsEqualTo("more than 1,000 files and folders");
    }

    [Test]
    [Arguments(1, 0, "1 file")]
    [Arguments(0, 1, "1 folder")]
    [Arguments(1, 1, "1 file and 1 folder")]
    [Arguments(0, 12, "12 folders")]
    [Arguments(1000, 0, "1,000 files")]
    public async Task TheCountIsSaidInWords(int files, int folders, string said) =>
        await Assert.That(new FolderContents(files, folders, More: false).Describe()).IsEqualTo(said);

    /// <summary>A folder with two files and one folder in it, one file in that folder.</summary>
    private static async Task<string> FolderWithFilesAsync(RigSessionEnvironment sessions, string name)
    {
        var directory = Path.Combine(sessions.Root, name);

        _ = Directory.CreateDirectory(Path.Combine(directory, "src"));
        await File.WriteAllTextAsync(Path.Combine(directory, "letter.txt"), "a person's");
        await File.WriteAllTextAsync(Path.Combine(directory, "src", "notes.txt"), "a person's");

        return directory;
    }

    private static async Task FillAsync(string directory, int files)
    {
        for (var number = 0; number < files; number++)
        {
            await File.WriteAllTextAsync(Path.Combine(directory, $"{number.ToString(CultureInfo.InvariantCulture)}.txt"), string.Empty);
        }
    }

    /// <summary>
    /// The folder and all that is in it, each with its last write time, so that a file that came
    /// and went shows too. The time is asked of each path by itself, because a listing can give an
    /// old one for a folder.
    /// </summary>
    private static string EntriesOf(string directory) =>
        string.Join('\n', Directory
            .EnumerateFileSystemEntries(directory, "*", SearchOption.AllDirectories)
            .Append(directory)
            .Select(entry => $"{entry} {File.GetLastWriteTimeUtc(entry).ToString("O", CultureInfo.InvariantCulture)}")
            .Order(StringComparer.Ordinal));

    private static JsonObject InitArguments(string directory, JsonNode? idle = null) => new()
    {
        ["directory"] = directory,
        ["purpose"] = "a session made where the suite put some files",
        [RunSettingNames.Headed] = false,
        [RunSettingNames.Transcript] = false,
        [RunSettingNames.CaptureNetwork] = false,
        [IdleSetting.ParameterName] = idle ?? 10,
    };

    private static async Task<JsonObject> CallAsync(McpTestHarness rig, JsonObject arguments) =>
        await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Init,
            ["arguments"] = arguments,
        });
}
