// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Security.AccessControl;
using System.Text.Json.Nodes;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// An <c>init</c> in a folder that already holds files is held back once, and says how many
/// there are and that <c>browserai_destroy</c> takes them too.
/// </summary>
/// <remarks>
/// <b>The maintainer's 258 a.</b> A session is its whole folder. An agent that named a
/// person's own folder at <c>browserai_init</c> made that folder the session, and the destroy
/// that ends the work deleted it whole, which
/// <c>SessionDestroyTests.ASessionMadeInAFolderThatHeldOtherFilesTakesThemWithIt</c> holds.
/// </remarks>
internal sealed class FolderHoldBackTests
{
    /// <summary>
    /// The call is held back once, leaves the folder as it was, and goes through when it is
    /// sent again, with the files still there.
    /// </summary>
    /// <remarks>
    /// Planted red by asking nothing of the folder, and by making the session's folders before
    /// the question.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// Nothing is held back for a folder that is missing or empty, or that holds only what an
    /// <c>init</c> of BrowserAI's own leaves when it ends before the session's record.
    /// </summary>
    /// <remarks>
    /// <b>Planted red by counting those too.</b> The folders are made by the product's own
    /// <see cref="SessionLayout.CreateAsync"/>, which is what runs before the record is
    /// written; the lock's file is what the start of the record's own write leaves.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

    /// <summary>The memory of what was said is the connection's own: another one is held back too.</summary>
    /// <remarks>Planted red by sharing one memory between every connection.</remarks>
    /// <returns>The assertion task.</returns>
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
        await Assert.That(HostConnection.TextOf(heldOnSecond)).IsEqualTo(HostConnection.TextOf(heldOnFirst));

        var through = await second.CallAsync(SessionToolSurface.Init, InitArguments(directory));

        await Assert.That((bool?)through["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(through));
    }

    /// <summary>
    /// A call held back for its idle time as well is answered once for both, so what the
    /// answer says of the same call sent again is true.
    /// </summary>
    /// <remarks>
    /// Planted red by leaving the idle time out of the first answer and of its memory. The
    /// second half is of 2026-12-28, the contract with OutlookAI (<i>previously the idle time
    /// that was asked for later had an answer of its own, which did not say the folder
    /// again</i>): every reason that applies stands in the one answer.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // With another idle time it is another call, which has not been said yet.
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
    /// A repeat that fails for another reason is not held back again: the hold-back is used up
    /// when the call has gone through, and not when it was repeated.
    /// </summary>
    /// <remarks>
    /// <b>Point 7 of the contract with OutlookAI</b>, the maintainer's 267 of 2026-12-28.
    /// <i>Previously a repeat forgot the folder before it was made</i>, so its caller was told of
    /// the folder a second time.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ARepeatThatFailsForAnotherReasonIsNotHeldBackAgain()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        // A file where the session needs a folder, so the init is refused by Windows.
        var directory = Path.Combine(sessions.Root, "in-the-way");
        var inTheWay = Path.Combine(directory, SessionLayout.ProfileFolderName);

        _ = Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(inTheWay, "a person's");

        await Assert.That(TextOf(await CallAsync(rig, InitArguments(directory)))).StartsWith(SettingsHoldBack.HeldBackOnce);

        var failed = await CallAsync(rig, InitArguments(directory));

        await Assert.That((bool?)failed["isError"]).IsTrue();
        await Assert.That(TextOf(failed)).StartsWith($"'{directory}' could not be created (");

        // Still one file, under another name.
        File.Move(inTheWay, Path.Combine(directory, "letter.txt"));

        var through = await CallAsync(rig, InitArguments(directory));

        await Assert.That((bool?)through["isError"]).IsNotEqualTo(true).Because(TextOf(through));
    }

    /// <summary>
    /// What the folder holds is a part of the call that was held back: with one file more its
    /// caller has not been told what a destroy would take.
    /// </summary>
    /// <remarks><b>Point 8 of the contract with OutlookAI</b>, the maintainer's 267 of 2026-12-28.</remarks>
    /// <returns>The assertion task.</returns>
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
    /// A folder that is there and whose contents this account may not see is refused, with what
    /// Windows said, every time and with nothing made; and once it can be seen it is held back
    /// for what it holds.
    /// </summary>
    /// <remarks>
    /// <b>The maintainer's 260.13, 2026-12-28</b>, in his words verbatim: <i>"should we not tell
    /// the agent that we cannot read it by returning an error?"</i> <i>Previously such a folder
    /// was read as an empty one and the session was made in it.</i>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// A folder inside it that cannot be listed counts as one folder, also under a name that is
    /// BrowserAI's own, so the init is held back and says what it knows.
    /// </summary>
    /// <returns>The assertion task.</returns>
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
                await Assert.That(await FolderContents.OfAsync(SessionPath.For(directory))).IsEqualTo(new FolderContents(Files: 0, Folders: 1, More: false));
            }
        }
    }

    /// <summary>
    /// The count is every file and folder under the folder, hidden ones too, a link as one and
    /// not followed, and it stops at a thousand.
    /// </summary>
    /// <remarks>Planted red by following links, and by counting on past the thousand.</remarks>
    /// <returns>The assertion task.</returns>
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

    /// <summary>The count reads as a sentence at one and at none of either.</summary>
    /// <param name="files">How many files.</param>
    /// <param name="folders">How many folders.</param>
    /// <param name="said">What is said.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments(1, 0, "1 file")]
    [Arguments(0, 1, "1 folder")]
    [Arguments(1, 1, "1 file and 1 folder")]
    [Arguments(0, 12, "12 folders")]
    [Arguments(1000, 0, "1,000 files")]
    public async Task TheCountIsSaidInWords(int files, int folders, string said) =>
        await Assert.That(new FolderContents(files, folders, More: false).Describe()).IsEqualTo(said);

    /// <summary>A folder with two files and one folder in it, one file in that folder.</summary>
    /// <param name="sessions">The rig whose scratch it is made in.</param>
    /// <param name="name">The folder's name.</param>
    /// <returns>Its path.</returns>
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
    /// The folder and all that is in it, each with its last write, so a file that came and went
    /// shows too. The time is asked of each path by itself: a listing gave a folder's own late.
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

    private static string TextOf(JsonObject result) =>
        string.Concat((result["content"]?.AsArray() ?? [])
            .Select(block => (string?)block?["text"] ?? string.Empty));
}
