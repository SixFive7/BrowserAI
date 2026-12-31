// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security.AccessControl;
using System.Text.RegularExpressions;
using BrowserAI.Background;
using BrowserAI.Hosting;
using BrowserAI.Page;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// The session folders the background hands its page: every session the index names and every one it holds,
/// each weighed, and nothing touched. The index and the folders are real ones in a scratch data root.
/// </summary>
internal sealed partial class BackgroundPageFoldersTests
{
    /// <summary>
    /// The folders come largest first. A folder with no record, an entry whose folder is gone and the target of
    /// the junction are left as they were.
    /// </summary>
    [Test]
    public async Task EveryIndexedSessionAndEveryHeldOneIsWeighedAndAJunctionInsideOneIsNotFollowed()
    {
        using var scratch = await ScratchDirectory.CreateAsync("page-folders");

        var paths = new LocalAppDataPaths(Path.Combine(scratch.Path, "appdata"));
        var index = new SessionIndex(paths, NullLogger.Instance);

        var first = await SessionAsync(scratch.Path, "first", 3_000);
        var second = await SessionAsync(scratch.Path, "second", 5_000);
        var held = await SessionAsync(scratch.Path, "held", 700);

        await index.RecordAsync(SessionPath.For(first));
        await index.RecordAsync(SessionPath.For(second));

        // A junction inside the second session, to a folder that weighs a mebibyte.
        var big = Directory.CreateDirectory(Path.Combine(scratch.Path, "big")).FullName;

        await File.WriteAllBytesAsync(Path.Combine(big, "large.bin"), new byte[1024 * 1024]);
        await PathAliases.JunctionAsync(Path.Combine(second, "link"), big);

        // A folder the index names that holds no session's record, and an entry whose folder is gone.
        var stranger = Directory.CreateDirectory(Path.Combine(scratch.Path, "stranger")).FullName;

        await File.WriteAllBytesAsync(Path.Combine(stranger, "profile.bin"), new byte[4_000]);
        await index.RecordAsync(SessionPath.For(stranger));
        await index.RecordAsync(SessionPath.For(Path.Combine(scratch.Path, "gone")));

        var entries = Directory.GetFiles(index.Root).Length;
        var measured = await new BackgroundPageFolders(index, () => [held], new ManualClock()).MeasureAsync();

        await Assert.That(string.Join(" | ", measured.Folders.Select(folder => folder.Directory)))
            .IsEqualTo(string.Join(" | ", new[] { second, first, held }));
        await Assert.That(measured.Folders.Select(folder => folder.Bytes).ToArray())
            .IsEquivalentTo(new long?[] { 5_000 + Record.Length, 3_000 + Record.Length, 700 + Record.Length });

        string[] ids = [OpaqueId.Of(second), OpaqueId.Of(first), OpaqueId.Of(held)];

        await Assert.That(measured.Folders.Select(folder => folder.Id).ToArray())
            .IsEquivalentTo(ids);

        // Nothing was touched.
        await Assert.That(File.Exists(Path.Combine(big, "large.bin"))).IsTrue();
        await Assert.That(File.Exists(Path.Combine(stranger, "profile.bin"))).IsTrue();
        await Assert.That(Directory.Exists(Path.Combine(second, "link"))).IsTrue();
        await Assert.That(Directory.GetFiles(index.Root).Length).IsEqualTo(entries);
    }

    /// <summary>
    /// The list of sessions says how old its sizes are, and has them measured again when they are not fresh. A clock that
    /// is set back meanwhile changes neither.
    /// </summary>
    [Test]
    public async Task TheAgeOfTheSizesIsTheTimeThatPassedAlsoWhenTheClockIsSetBack()
    {
        using var scratch = await ScratchDirectory.CreateAsync("page-folders-clock");

        var clock = new ManualClock();
        var directory = await SessionAsync(scratch.Path, "one", 3_000);
        var folders = new BackgroundPageFolders(new SessionIndex(new LocalAppDataPaths(Path.Combine(scratch.Path, "appdata")), NullLogger.Instance), () => [directory], clock);
        SessionPath[] asked = [SessionPath.For(directory)];

        _ = await folders.ForAsync(asked, SessionTimes.FolderSizesFreshFor);
        await File.WriteAllBytesAsync(Path.Combine(directory, "more.bin"), new byte[5_000]);

        clock.SetTheWallClock(TimeSpan.FromHours(-1));
        clock.Advance(TimeSpan.FromMinutes(3));

        var listed = await folders.ForAsync(asked, SessionTimes.FolderSizesFreshFor);

        await Assert.That(clock.GetUtcNow() - listed.MeasuredAt).IsEqualTo(TimeSpan.FromMinutes(3));
        await Assert.That(listed.Folders.Single().Bytes).IsEqualTo(3_000 + Record.Length);
        await Assert.That(await Waits.WaitForAsync(() => folders.Latest!.Folders.Single().Bytes == 8_000 + Record.Length)).IsTrue();
    }

    /// <summary>
    /// Another program can have the index's entry of a session open for a moment. The session that was measured before stays
    /// among the folders then, and one whose folder went meanwhile does not.
    /// </summary>
    [Test]
    public async Task AFolderWhoseEntryCannotBeReadForAMomentStaysAmongThem()
    {
        using var scratch = await ScratchDirectory.CreateAsync("page-folders-entry-held");

        var index = new SessionIndex(new LocalAppDataPaths(Path.Combine(scratch.Path, "appdata")), NullLogger.Instance);
        var folders = new BackgroundPageFolders(index, () => [], new ManualClock());
        var kept = SessionPath.For(await SessionAsync(scratch.Path, "kept", 3_000));
        var gone = SessionPath.For(await SessionAsync(scratch.Path, "gone", 5_000));

        await index.RecordAsync(kept);
        await index.RecordAsync(gone);
        await Assert.That((await folders.MeasureAsync()).Folders.Select(static folder => folder.Directory)).IsEquivalentTo([kept.FullPath, gone.FullPath]);

        await using (await heldOpenAsync(kept))
        await using (await heldOpenAsync(gone))
        {
            await Assert.That(string.Join(Environment.NewLine, await ScratchDirectory.RemoveTreeWhenReleasedAsync(gone.FullPath, TestDefaults.ProcessHang))).IsEmpty();

            var measured = await folders.MeasureAsync();

            await Assert.That(measured.Folders.Select(static folder => folder.Directory)).IsEquivalentTo([kept.FullPath]);
            await Assert.That(measured.Folders.Single().Bytes).IsEqualTo(3_000 + Record.Length);
        }

        await Assert.That((await folders.MeasureAsync()).Folders.Select(static folder => folder.Directory)).IsEquivalentTo([kept.FullPath]);

        Task<FileStream> heldOpenAsync(SessionPath session) =>
            TestFiles.OpenAloneAsync(Path.Combine(index.Root, session.IndexKey), FileAccess.Read);
    }

    /// <summary>
    /// Weighing can take minutes, and a session can be opened in that time. The page then asks for a measurement and gets
    /// the one that runs, so that one has to have the session in it.
    /// </summary>
    [Test]
    public async Task ASessionThatIsOpenedDuringAMeasurementIsInIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("page-folders-opened");

        var first = await SessionAsync(scratch.Path, "first", 3_000);
        var second = await SessionAsync(scratch.Path, "second", 5_000);
        var third = await SessionAsync(scratch.Path, "third", 7_000);
        string[] all = [first, second, third];
        var looks = 0;

        // One more is open at each look.
        var folders = new BackgroundPageFolders(
            new SessionIndex(new LocalAppDataPaths(Path.Combine(scratch.Path, "appdata")), NullLogger.Instance),
            () => all.Take(++looks),
            new ManualClock());

        var measured = await folders.MeasureAsync();

        await Assert.That(string.Join(" | ", measured.Folders.Select(static folder => folder.Directory))).IsEqualTo($"{third} | {second} | {first}");
        await Assert.That(measured.Folders[0].Bytes).IsEqualTo(7_000 + Record.Length);
        await Assert.That(ReferenceEquals(folders.Latest, measured)).IsTrue();
    }

    /// <summary>
    /// A session can also be made during a measurement and be closed again before it ends. Then no look at the open ones
    /// finds it, and the list of sessions that names it still gets its size.
    /// </summary>
    [Test]
    public async Task ASessionThatIsMadeAndClosedDuringAMeasurementIsInTheAnswerOfTheListThatNamesIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("page-folders-closed-again");

        var index = new SessionIndex(new LocalAppDataPaths(Path.Combine(scratch.Path, "appdata")), NullLogger.Instance);
        var first = SessionPath.For(await SessionAsync(scratch.Path, "first", 3_000));
        var late = SessionPath.For(await SessionAsync(scratch.Path, "late", 5_000));
        var entry = Path.Combine(index.Root, late.IndexKey);
        var aside = Path.Combine(scratch.Path, "the-entry-of-the-late-one");
        BackgroundPageFolders? folders = null;
        Task<FolderMeasure>? listed = null;

        await index.RecordAsync(first);
        await index.RecordAsync(late);
        File.Move(entry, aside);

        folders = new BackgroundPageFolders(index, held, new ManualClock());

        var measured = await folders.MeasureAsync();

        await Assert.That(measured.Folders.Select(static folder => folder.Directory)).IsEquivalentTo([first.FullPath]);
        await Assert.That((await listed!).ById(OpaqueId.Of(late.FullPath))?.Bytes).IsEqualTo(5_000 + Record.Length);

        // Asked for once the measurement has read the index, and again when it has weighed what it found.
        IEnumerable<string> held()
        {
            if (listed is null)
            {
                File.Move(aside, entry);
                listed = folders!.ForAsync([first, late], SessionTimes.FolderSizesFreshFor);
            }

            return [];
        }
    }

    /// <summary>
    /// One item for all folders would keep the page, and a click on BrowserAI, waiting for all of them.
    /// </summary>
    [Test]
    public async Task TheFileSystemThreadIsFreeBetweenTwoFoldersOfAMeasurement()
    {
        using var scratch = await ScratchDirectory.CreateAsync("page-folders-between");

        var first = await SessionAsync(scratch.Path, "first", 3_000);
        var second = await SessionAsync(scratch.Path, "second", 5_000);
        var beside = Path.Combine(scratch.Path, "beside.bin");
        bool? inTheMiddleOfAnItem = null;
        var moved = Task.CompletedTask;

        await File.WriteAllBytesAsync(beside, new byte[400]);

        IEnumerable<string> asked()
        {
            yield return first;

            inTheMiddleOfAnItem = FileSystemThread.IsCurrent;
            moved = FileSystemThread.MoveFileAsync(beside, Path.Combine(second, "beside.bin"), overwrite: false);

            yield return second;
        }

        var weighed = await BackgroundPageFolders.WeighEachAsync(asked(), []);

        await moved;

        await Assert.That(inTheMiddleOfAnItem).IsFalse();
        await Assert.That(weighed.Select(static folder => folder.Bytes).ToArray())
            .IsEquivalentTo(new long?[] { 3_000 + Record.Length, 5_000 + 400 + Record.Length });
    }

    /// <summary>
    /// A session's folder can lie in another session's. Each row says what its folder holds, as Explorer does, and
    /// every sum counts a file once: with the session whose folder it is in.
    /// </summary>
    [Test]
    public async Task ASessionInsideAnotherIsCountedOnceInEverySum()
    {
        const int MiB = 1024 * 1024;

        using var scratch = await ScratchDirectory.CreateAsync("page-folders-nested");

        var outer = await SessionAsync(scratch.Path, "outer", 3 * MiB);
        var inner = await SessionAsync(Path.Combine(outer, "work"), "inner", 10 * MiB);

        // Its name begins like the outer one's, and it lies beside it.
        var beside = await SessionAsync(scratch.Path, "outer-too", 7 * MiB);

        var measured = await MeasureAsync(scratch.Path, outer, inner, beside);

        await using var rig = await PageRig.CreateAsync();

        // The inner one is open and the other two are not.
        rig.Sessions.Snapshot = PageBoardTests.Snapshot([new HeldSession(inner, "the inner one", BrowserOpen: true)], []);

        var view = rig.Page.View(PageKind.Storage) with { Sessions = rig.Sessions.Snapshot, Folders = measured };
        var storage = StorageContent.Render(view);
        var home = PageContent.Fragment(view, PageKind.Status, 1, Occasion.Ordinary, DateTimeOffset.UnixEpoch);

        await Assert.That(RowsOf(storage)).IsEqualTo("outer 13 MB, inner 10 MB, outer-too 7 MB");
        await Assert.That(BigOf(storage)).IsEqualTo("20 MB, 10 MB, 10 MB").Because("the whole, what is open and what is not");
        await Assert.That(BigOf(home)).Contains("20 MB");
        await Assert.That(home).Contains("<span>1 folder open now</span><b>10 MB</b>");
        await Assert.That(home).Contains("<span>2 folders not open now</span><b>10 MB</b>");
        await Assert.That(home).Contains("<rect class=\"seg-a\" x=\"0\" y=\"0\" width=\"50\" height=\"10\"/>");
    }

    /// <summary>
    /// A folder inside a session can be closed to the user. What it holds is not known, so the size of the session is a
    /// lower bound, and so is every sum with it. A session whose own folder is closed has no size.
    /// </summary>
    [Test]
    public async Task AFolderThatWindowsWillNotListMakesTheSizeALowerBound()
    {
        const int MiB = 1024 * 1024;

        using var scratch = await ScratchDirectory.CreateAsync("page-folders-closed");

        var partly = await SessionAsync(scratch.Path, "partly", 5 * MiB);
        var whole = await SessionAsync(scratch.Path, "whole", 2 * MiB);
        var shut = Directory.CreateDirectory(Path.Combine(partly, "shut")).FullName;

        await File.WriteAllBytesAsync(Path.Combine(shut, "unseen.bin"), new byte[MiB]);

        await using var rig = await PageRig.CreateAsync();

        using (DirectoryDenial.Apply(shut, FileSystemRights.ListDirectory, InheritanceFlags.None, PropagationFlags.None))
        {
            var view = rig.Page.View(PageKind.Storage) with { Folders = await MeasureAsync(scratch.Path, partly, whole) };
            var storage = StorageContent.Render(view);
            var home = PageContent.Fragment(view, PageKind.Status, 1, Occasion.Ordinary, DateTimeOffset.UnixEpoch);

            await Assert.That(RowsOf(storage)).IsEqualTo("partly At least 5 MB, whole 2 MB");
            await Assert.That(BigOf(storage)).IsEqualTo("At least 7 MB, 0 KB, At least 7 MB");
            await Assert.That(BigOf(home)).Contains("At least 7 MB");
            await Assert.That(home).DoesNotContain("<svg class=\"bar\"").Because("the parts of a whole that is not known");
            await Assert.That(SizesOf(view, partly)).IsEqualTo("At least 5 MB, At least 5 MB");
        }

        using (DirectoryDenial.Apply(partly, FileSystemRights.ListDirectory, InheritanceFlags.None, PropagationFlags.None))
        {
            var view = rig.Page.View(PageKind.Storage) with { Folders = await MeasureAsync(scratch.Path, partly, whole) };

            await Assert.That(RowsOf(StorageContent.Render(view))).IsEqualTo("whole 2 MB, partly Could not be measured");
            await Assert.That(SizesOf(view, partly)).IsEqualTo("Could not be measured, Could not be measured");
        }
    }

    /// <summary>Measures these folders as the background does for sessions it holds.</summary>
    private static Task<FolderMeasure> MeasureAsync(string scratch, params string[] held) =>
        new BackgroundPageFolders(new SessionIndex(new LocalAppDataPaths(Path.Combine(scratch, "appdata")), NullLogger.Instance), () => held, new ManualClock()).MeasureAsync();

    /// <summary>The storage page's rows, each with its folder's name and size.</summary>
    private static string RowsOf(string storage) =>
        string.Join(", ", Row().Matches(storage).Select(static row => row.Groups["name"].Value + " " + row.Groups["size"].Value));

    /// <summary>What the conversations page says of the size of a session that is held: beside the map, and in the list of a narrow window.</summary>
    private static string SizesOf(PageView view, string held)
    {
        var sessions = PageBoardTests.Snapshot(
            [new HeldSession(held, "a session with a folder that Windows does not list", BrowserOpen: true, DrivenBy: "claude-code", DrivenThrough: 301)],
            [PageBoardTests.Connection(301, "claude-code")]);

        return string.Join(", ", Size().Matches(ConversationsContent.Render(view with { Sessions = sessions })).Select(static size => size.Groups["size"].Value));
    }

    [GeneratedRegex("<dt>Size</dt><dd>(?<size>[^<]*)</dd>", RegexOptions.ExplicitCapture)]
    private static partial Regex Size();

    /// <summary>The sums that a page writes large.</summary>
    private static string BigOf(string page) =>
        string.Join(", ", Big().Matches(page).Select(static sum => sum.Groups["size"].Value));

    [GeneratedRegex("<tr><td>(?:<a [^>]*>)?<b>(?<name>[^<]*)</b>.*?<td class=\"num\">(?<size>[^<]*)</td>", RegexOptions.ExplicitCapture)]
    private static partial Regex Row();

    [GeneratedRegex("<p class=\"big\">(?<size>[^<]*)</p>", RegexOptions.ExplicitCapture)]
    private static partial Regex Big();

    /// <summary>What every scratch session's record holds. Only its presence is read.</summary>
    private static readonly byte[] Record = "a session's record"u8.ToArray();

    /// <summary>A folder holding a session's record and one file of the given weight.</summary>
    private static async Task<string> SessionAsync(string under, string name, int bytes)
    {
        var directory = Directory.CreateDirectory(Path.Combine(under, name)).FullName;

        await File.WriteAllBytesAsync(Path.Combine(directory, SessionLayout.DataFileName), Record);
        await File.WriteAllBytesAsync(Path.Combine(directory, "page.bin"), new byte[bytes]);

        return directory;
    }
}
