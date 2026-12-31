// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// A folder can have a <c>browserai.data</c> and be no session. Every tool then says what is wrong with it, and none says
/// that it is missing: a caller that is told so looks for a fault that is not there.
/// </summary>
internal sealed class RecordWithoutASessionTests
{
    private const string BrowserTool = "browser_snapshot";

    /// <summary>What an <c>init</c> can leave that was cut off before the first statement was in the file.</summary>
    private static readonly IReadOnlyList<(string Name, Func<string, Task> Write)> NothingRecorded =
    [
        ("an-empty-file", static file => File.WriteAllBytesAsync(file, [])),
        ("a-header-and-no-table", static file =>
        {
            using var database = SqliteDatabase.OpenForWriting(file);

            _ = database.Query("PRAGMA journal_mode=WAL;");

            return Task.CompletedTask;
        }),
        ("the-tables-and-no-row", static async file => await (await SessionStore.OpenForWritingAsync(file)).CloseAsync()),
    ];

    /// <summary>What no BrowserAI wrote, or not this one, and the reason each tool gives.</summary>
    private static readonly IReadOnlyList<(string Name, Func<string, Task> Write, string Reason)> SomethingElse =
    [
        (
            "the-database-of-another-program",
            static file =>
            {
                using var database = SqliteDatabase.OpenForWriting(file);

                database.Execute("CREATE TABLE bookmarks (id INTEGER PRIMARY KEY, url TEXT);");

                return Task.CompletedTask;
            },
            "is not a record that BrowserAI made: it holds something BrowserAI does not make, 'CREATE TABLE bookmarks"),
        (
            "a-database-with-another-version",
            static file =>
            {
                using var database = SqliteDatabase.OpenForWriting(file);

                database.Execute("PRAGMA user_version=7;");

                return Task.CompletedTask;
            },
            "records schema version 7 and this build of BrowserAI reads version 1."),
        ("a-header-that-stops", static file => File.WriteAllBytesAsync(file, [.. "SQLite format 3\0"u8, .. new byte[84]]), "SQLite refused "),
        ("a-text", static file => File.WriteAllTextAsync(file, "this is a note and no database, and it is longer than the header of one would have been, which is a hundred bytes"), "SQLite refused "),
        (
            "a-directory",
            static file =>
            {
                _ = Directory.CreateDirectory(file);

                return File.WriteAllTextAsync(Path.Combine(file, "kept.txt"), "somebody else's");
            },
            "it is a directory and not a file."),
    ];

    [Test]
    [Arguments(SessionToolSurface.CatchUp, "there is nothing to catch up on")]
    [Arguments(SessionToolSurface.ChangePurpose, "there is no purpose to set and nothing was changed")]
    [Arguments(SessionToolSurface.Close, "'browserai_close' was not run and nothing was changed")]
    [Arguments(BrowserTool, "'browser_snapshot' was not run and nothing was changed")]
    [Arguments(SessionToolSurface.Resume, "there is nothing to resume")]
    public async Task ARecordThatHoldsNothingIsSaidToBeThere(string tool, string so)
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var wrong = new List<string>();

        foreach (var (name, write) in NothingRecorded)
        {
            var directory = await FolderAsync(sessions, name, write);

            // The control: these are three files, and only the first is empty.
            await Assert.That(new FileInfo(SessionPath.For(directory).DataFile).Length is 0).IsEqualTo(name is "an-empty-file");

            var answer = await CallAsync(rig, tool, ArgumentsOf(tool, directory));

            Compare(
                wrong,
                name,
                answer,
                $"The browserai_init of '{directory}' was cut off before anything was recorded, so {so}. "
                + "Call browserai_init on it to make the session, or browserai_destroy to delete the directory.");
        }

        await Assert.That(string.Join(Environment.NewLine, wrong)).IsEmpty();
    }

    /// <summary>The way out that those answers name: an <c>init</c> makes the session, and a destroy deletes the folder.</summary>
    [Test]
    public async Task AFolderWhoseRecordHoldsNothingCanBeMadeASessionOrDestroyed()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        foreach (var (name, write) in NothingRecorded)
        {
            var made = await FolderAsync(sessions, $"{name}-made", write);
            var opened = await CallAsync(rig, SessionToolSurface.Init, ArgumentsOf(SessionToolSurface.Init, made));

            await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because($"{name}: {TextOf(opened)}");
            await Assert.That((await SessionLock.ReadRecordAsync(SessionPath.For(made)))?.Purpose).IsEqualTo("what the suite made of it");

            var removed = await FolderAsync(sessions, $"{name}-removed", write);
            var destroyed = await CallAsync(rig, SessionToolSurface.Destroy, ArgumentsOf(SessionToolSurface.Destroy, removed));

            await Assert.That((bool?)destroyed["isError"]).IsNotEqualTo(true).Because($"{name}: {TextOf(destroyed)}");
            await Assert.That(TextOf(destroyed)).Contains("Its browserai_init had been cut off before anything was recorded.");
            await Assert.That(Directory.Exists(removed)).IsFalse();
        }
    }

    /// <summary>
    /// Somebody who has the file open keeps a destroy from deleting it. The answer says to call again, and that call
    /// then has to work, so what the next one needs to take the folder stays with the file.
    /// </summary>
    [Test]
    public async Task ADestroyThatWasHeldUpThereIsFinishedByTheNextOne()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, heldRecordPatience: TimeSpan.FromMilliseconds(300));
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        foreach (var (name, write) in NothingRecorded)
        {
            var directory = await FolderAsync(sessions, name, write);
            JsonObject heldUp;

            await using (var reader = new FileStream(SessionPath.For(directory).DataFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.Asynchronous))
            {
                heldUp = await CallAsync(rig, SessionToolSurface.Destroy, ArgumentsOf(SessionToolSurface.Destroy, directory));
            }

            await Assert.That((bool?)heldUp["isError"]).IsTrue().Because($"{name}: {TextOf(heldUp)}");
            await Assert.That(TextOf(heldUp)).Contains("The session is NOT destroyed yet: its record, 'browserai.data', is still there").Because(name);
            await Assert.That(TextOf(heldUp)).Contains("'browserai.lock' was left with it").Because(name);

            // The next call has the same short wait, so whoever else has one of the files open has to be gone.
            await KeptOnRed.WaitUntilOthersLetGoAsync(directory);

            var finished = await CallAsync(rig, SessionToolSurface.Destroy, ArgumentsOf(SessionToolSurface.Destroy, directory));

            await Assert.That((bool?)finished["isError"]).IsNotEqualTo(true).Because($"{name}: {TextOf(finished)}");
            await Assert.That(Directory.Exists(directory)).IsFalse().Because(name);
        }
    }

    /// <summary>
    /// Without the lock file nothing shows that BrowserAI made the folder, so a destroy leaves it, and no answer names a
    /// destroy as the way out.
    /// </summary>
    [Test]
    [Arguments(SessionToolSurface.CatchUp, "there is nothing to catch up on")]
    [Arguments(SessionToolSurface.ChangePurpose, "there is no purpose to set and nothing was changed")]
    [Arguments(SessionToolSurface.Close, "'browserai_close' was not run and nothing was changed")]
    [Arguments(BrowserTool, "'browser_snapshot' was not run and nothing was changed")]
    [Arguments(SessionToolSurface.Resume, "there is nothing to resume")]
    [Arguments(SessionToolSurface.Destroy, "it was not destroyed")]
    public async Task WithoutTheLockFileNoAnswerPromisesThatADestroyWorks(string tool, string so)
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await FolderAsync(sessions, "no-lock-file", static file => File.WriteAllBytesAsync(file, []));
        var path = SessionPath.For(directory);

        File.Delete(path.LockFile);

        var answer = await CallAsync(rig, tool, ArgumentsOf(tool, directory));

        await Assert.That((bool?)answer["isError"]).IsTrue();
        await Assert.That(TextOf(answer)).IsEqualTo(
            $"Nothing is recorded in the 'browserai.data' of '{directory}', and the 'browserai.lock' that a browserai_init puts beside it is not there, so nothing shows that BrowserAI made this folder, and {so}. "
            + "browserai_destroy will not delete it, however often it is called. Call browserai_init on it to make a session of it, which can be destroyed, or have the person delete the folder. Look through it first: a 'browserai.data' or a 'browserai.json' in a folder below it belongs to another session, whose logins would go too.");
        await Assert.That(File.Exists(path.DataFile)).IsTrue();

        // The way out that it names.
        await Assert.That((bool?)(await CallAsync(rig, SessionToolSurface.Init, ArgumentsOf(SessionToolSurface.Init, directory)))["isError"]).IsNotEqualTo(true);
        await Assert.That((bool?)(await CallAsync(rig, SessionToolSurface.Destroy, ArgumentsOf(SessionToolSurface.Destroy, directory)))["isError"]).IsNotEqualTo(true);
        await Assert.That(Directory.Exists(directory)).IsFalse();
    }

    /// <summary>
    /// The answer gives the reason, calls what is there no record of BrowserAI's, and leaves it as it was. A destroy leaves
    /// the folder too.
    /// </summary>
    [Test]
    [Arguments(SessionToolSurface.CatchUp, "")]
    [Arguments(SessionToolSurface.ChangePurpose, "")]
    [Arguments(SessionToolSurface.Close, "")]
    [Arguments(BrowserTool, "'<folder>' holds no record this build can read, so 'browser_snapshot' was not run and nothing was changed. ")]
    [Arguments(SessionToolSurface.Resume, "")]
    [Arguments(SessionToolSurface.Init, "'<folder>' already holds something in the place of a session's record, and it cannot be read: ")]
    [Arguments(SessionToolSurface.Destroy, "")]
    public async Task ARecordThatThisBuildDidNotMakeIsSaidToBeThereWithTheReason(string tool, string first)
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var wrong = new List<string>();

        foreach (var (name, write, reason) in SomethingElse)
        {
            var directory = await FolderAsync(sessions, name, write);
            var file = SessionPath.For(directory).DataFile;
            var before = await ContentOfAsync(file);
            var answer = await CallAsync(rig, tool, ArgumentsOf(tool, directory));

            Compare(
                wrong,
                name,
                answer,
                $"{first.Replace("<folder>", directory, StringComparison.Ordinal)}'{file}' is there and BrowserAI could not read it: ",
                reason);

            var after = await ContentOfAsync(file);

            if (!before.SequenceEqual(after))
            {
                wrong.Add($"{name}: what was there was changed");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, wrong)).IsEmpty();
    }

    /// <summary>The control: where there is no file, that is what the tools say.</summary>
    [Test]
    [Arguments(SessionToolSurface.CatchUp, "'<folder>' has no 'browserai.data', so it is not a BrowserAI session and there is nothing to catch up on. ")]
    [Arguments(SessionToolSurface.ChangePurpose, "'<folder>' has no 'browserai.data', so it is not a BrowserAI session and has no purpose to set. Nothing was changed.")]
    [Arguments(SessionToolSurface.Close, "No BrowserAI session at '<folder>' -- there is no 'browserai.data' there -- so 'browserai_close' was not run and nothing was changed. ")]
    [Arguments(BrowserTool, "No BrowserAI session at '<folder>' -- there is no 'browserai.data' there -- so 'browser_snapshot' was not run and nothing was changed. ")]
    [Arguments(SessionToolSurface.Resume, "'<folder>' has no 'browserai.data', so it is not a BrowserAI session and there is nothing to resume. ")]
    [Arguments(SessionToolSurface.Destroy, "'<folder>' has no 'browserai.data', so it is not a BrowserAI session and browserai_destroy will not touch it. ")]
    public async Task AFolderWithoutTheFileIsSaidToHaveNone(string tool, string expected)
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var wrong = new List<string>();
        var directory = await FolderAsync(sessions, "no-file", static _ => Task.CompletedTask);

        Compare(wrong, "no file", await CallAsync(rig, tool, ArgumentsOf(tool, directory)), expected.Replace("<folder>", directory, StringComparison.Ordinal));

        await Assert.That(string.Join(Environment.NewLine, wrong)).IsEmpty();
    }

    /// <summary>
    /// The log has what the caller of a browser tool was told about a session that is not open: to resume it only when
    /// there is one to resume.
    /// </summary>
    [Test]
    [Arguments("no-file")]
    [Arguments("nothing-recorded")]
    [Arguments("somebody-elses-file")]
    [Arguments("a-directory")]
    [Arguments("no-absolute-path")]
    public async Task TheLogSaysToldToResumeOnlyWhereThereIsASession(string what)
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var closed = SessionPath.For(Path.Combine(sessions.Root, "closed"));

        SessionFolders.Create(closed);
        await (await SessionLock.TryAcquireAsync(
            closed,
            new SessionLockRequest { Browser = ProvisionedBrowsers.Chromium, Purpose = "a session to resume" },
            NullLogger.Instance)).Acquired!.DisposeAsync();

        var none = what is "no-absolute-path" ? what : await FolderAsync(sessions, what, file => what switch
        {
            "nothing-recorded" => File.WriteAllBytesAsync(file, []),
            "somebody-elses-file" => File.WriteAllTextAsync(file, "this is a note and no database"),
            "a-directory" => Task.FromResult(Directory.CreateDirectory(file)),
            _ => Task.CompletedTask,
        });

        foreach (var named in new[] { closed.FullPath, none })
        {
            await Assert.That((bool?)(await CallAsync(rig, BrowserTool, ArgumentsOf(BrowserTool, named)))["isError"]).IsTrue();
        }

        await Assert.That(string.Join('\n', rig.Logs.Records.Select(static record => record.Message).Where(static line => line.Contains("is not open in this process", StringComparison.Ordinal))))
            .IsEqualTo(
                $"'{BrowserTool}' named session '{closed.FullPath}', which is not open in this process; the caller was told to resume it.\n"
                + $"'{BrowserTool}' named session '{none}', which is not open in this process; the caller was told why there is none to resume.");
    }

    /// <summary>The listing keeps such a folder in sight, with what is in its file, also after a sweep of the index.</summary>
    [Test]
    public async Task TheListingSaysWhatIsInTheFile()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var index = new SessionIndex(sessions.Environment.Paths, NullLogger.Instance);
        var expected = new List<string>();

        foreach (var (name, write) in NothingRecorded)
        {
            var path = SessionPath.For(await FolderAsync(sessions, name, write));

            await index.RecordUntilKnownAsync(path);
            expected.Add($"{path.FullPath}\n  its record could not be read: '{path.DataFile}' is there and nothing is recorded in it, so another BrowserAI is making this session right now, or was stopped while it did");
        }

        foreach (var (name, write, _) in SomethingElse)
        {
            var path = SessionPath.For(await FolderAsync(sessions, name, write));

            await index.RecordUntilKnownAsync(path);
            expected.Add($"{path.FullPath}\n  its record could not be read: '{path.DataFile}' is there and BrowserAI could not read it: ");
        }

        _ = await index.SweepAsync();

        var listed = TextOf(await CallAsync(rig, SessionToolSurface.List, new JsonObject { ["directory"] = sessions.Root }));

        await Assert.That(string.Join(Environment.NewLine, expected.Where(line => !listed.Contains(line, StringComparison.Ordinal)))).IsEmpty().Because(listed);
    }

    /// <summary>A folder as an <c>init</c> makes it, with the lock file it writes first, and with this in place of the record.</summary>
    private static async Task<string> FolderAsync(RigSessionEnvironment sessions, string name, Func<string, Task> write)
    {
        var path = SessionPath.For(Path.Combine(sessions.Root, name));

        await SessionLayout.CreateAsync(path);
        await File.WriteAllTextAsync(path.LockFile, string.Empty);
        await write(path.DataFile);

        return path.FullPath;
    }

    /// <summary>What stands in the place of the record, a directory as the names in it. Nothing when it is gone.</summary>
    private static async Task<byte[]> ContentOfAsync(string file) =>
        Directory.Exists(file) ? Encoding.UTF8.GetBytes(string.Join('\n', Directory.EnumerateFileSystemEntries(file)))
        : File.Exists(file) ? await File.ReadAllBytesAsync(file)
        : [];

    /// <summary>Notes an answer that is no refusal, does not begin as it has to, or misses a part.</summary>
    private static void Compare(List<string> wrong, string name, JsonObject answer, string begin, params ReadOnlySpan<string> parts)
    {
        var text = TextOf(answer);

        if ((bool?)answer["isError"] is not true || !text.StartsWith(begin, StringComparison.Ordinal))
        {
            wrong.Add($"{name}: expected '{begin}' and got '{text}'");
        }

        foreach (var part in parts)
        {
            if (!text.Contains(part, StringComparison.Ordinal))
            {
                wrong.Add($"{name}: expected '{part}' in '{text}'");
            }
        }
    }

    private static JsonObject ArgumentsOf(string tool, string directory) => tool switch
    {
        SessionToolSurface.Init or SessionToolSurface.Resume => new JsonObject
        {
            ["directory"] = directory,
            [tool is SessionToolSurface.Init ? "purpose" : "why"] = "what the suite made of it",
            [RunSettingNames.Headed] = false,
            [RunSettingNames.Transcript] = false,
            [RunSettingNames.CaptureNetwork] = false,
            [IdleSetting.ParameterName] = 10,
        },
        SessionToolSurface.Destroy => new JsonObject { ["directory"] = directory, ["why"] = "the suite deleting it" },
        SessionToolSurface.ChangePurpose => new JsonObject
        {
            [SessionToolSurface.SessionParameter] = directory,
            ["purpose"] = "another purpose",
            ["why"] = "the suite changing the purpose",
        },
        _ => new JsonObject { [SessionToolSurface.SessionParameter] = directory, ["why"] = "the suite calling every tool" },
    };
}
