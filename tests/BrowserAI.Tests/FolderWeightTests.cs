// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security.AccessControl;
using BrowserAI.Runtime;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>What a folder weighs, and what each of the two ways to weigh one does with a link and with what cannot be read.</summary>
internal sealed class FolderWeightTests
{
    [Test]
    public async Task AFolderThatIsNotThereWeighsNothing()
    {
        using var scratch = await ScratchDirectory.CreateAsync("weight-none");

        var missing = Path.Combine(scratch.Path, "missing");

        await Assert.That(await ReadableAsync(missing)).IsEqualTo(0);
        await Assert.That(await AllAsync(missing)).IsEqualTo(0);
    }

    [Test]
    public async Task AHiddenFileCountsAndOnlyTheWeightOfEverythingGoesThroughALink()
    {
        using var scratch = await ScratchDirectory.CreateAsync("weight-link");
        using var elsewhere = await ScratchDirectory.CreateAsync("weight-elsewhere");

        await File.WriteAllBytesAsync(Path.Combine(elsewhere.Path, "behind.bin"), new byte[40]);
        await File.WriteAllBytesAsync(Path.Combine(scratch.Path, "plain.bin"), new byte[10]);

        var below = Path.Combine(scratch.Path, "below");
        _ = Directory.CreateDirectory(below);

        var hidden = Path.Combine(below, "hidden.bin");
        await File.WriteAllBytesAsync(hidden, new byte[20]);
        File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.System);

        await PathAliases.JunctionAsync(Path.Combine(scratch.Path, "link"), elsewhere.Path);

        await Assert.That(await ReadableAsync(scratch.Path)).IsEqualTo(30);
        await Assert.That(await AllAsync(scratch.Path)).IsEqualTo(70);
    }

    [Test]
    public async Task APartThatCannotBeReadIsSkippedByOneAndMakesTheOtherUnknown()
    {
        using var scratch = await ScratchDirectory.CreateAsync("weight-closed");

        var closed = Path.Combine(scratch.Path, "closed");
        _ = Directory.CreateDirectory(closed);

        await File.WriteAllBytesAsync(Path.Combine(scratch.Path, "open.bin"), new byte[10]);
        await File.WriteAllBytesAsync(Path.Combine(closed, "closed.bin"), new byte[80]);

        // The control: before the denial both read it.
        await Assert.That(await ReadableAsync(scratch.Path)).IsEqualTo(90);
        await Assert.That(await AllAsync(scratch.Path)).IsEqualTo(90);

        using (DirectoryDenial.Apply(closed, FileSystemRights.ListDirectory, InheritanceFlags.None, PropagationFlags.None))
        {
            await Assert.That(await ReadableAsync(scratch.Path)).IsEqualTo(10);
            await Assert.That(await AllAsync(scratch.Path)).IsNull();
        }
    }

    private static Task<long?> ReadableAsync(string directory) => FileSystemThread.RunAsync(() => FolderWeight.OfWhatCanBeReadHere(directory));

    private static Task<long?> AllAsync(string directory) => FileSystemThread.RunAsync(() => FolderWeight.OfAllHere(directory));
}
