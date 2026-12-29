// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.App.Page;
using BrowserAI.Background;
using BrowserAI.Hosting;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// The session folders the background hands its page: every session the index names and every one it holds,
/// each weighed, and nothing touched. The index and the folders are real ones in a scratch data root.
/// </summary>
internal sealed class BackgroundPageFoldersTests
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

        string[] ids = [CensusPageSessions.IdOf(second), CensusPageSessions.IdOf(first), CensusPageSessions.IdOf(held)];

        await Assert.That(measured.Folders.Select(folder => folder.Id).ToArray())
            .IsEquivalentTo(ids);

        // Nothing was touched.
        await Assert.That(File.Exists(Path.Combine(big, "large.bin"))).IsTrue();
        await Assert.That(File.Exists(Path.Combine(stranger, "profile.bin"))).IsTrue();
        await Assert.That(Directory.Exists(Path.Combine(second, "link"))).IsTrue();
        await Assert.That(Directory.GetFiles(index.Root).Length).IsEqualTo(entries);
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

        var weighed = await BackgroundPageFolders.WeighEachAsync(asked());

        await moved;

        await Assert.That(inTheMiddleOfAnItem).IsFalse();
        await Assert.That(weighed.Select(static folder => folder.Weight.Bytes).ToArray())
            .IsEquivalentTo(new long?[] { 3_000 + Record.Length, 5_000 + 400 + Record.Length });
    }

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
