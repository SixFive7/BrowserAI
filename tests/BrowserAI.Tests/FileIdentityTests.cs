// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>What a destroy knows a session and its folder by: the number that Windows gives a file, which goes along when a folder is moved.</summary>
internal sealed class FileIdentityTests
{
    [Test]
    public async Task AFileKeepsItsIdentityWhenAFolderAboveItIsMovedAndACopyHasAnother()
    {
        using var scratch = await ScratchDirectory.CreateAsync("file-identity");
        var folder = Directory.CreateDirectory(Path.Combine(scratch.Path, "above", "folder")).FullName;
        var file = Path.Combine(folder, "file");
        var copy = Path.Combine(folder, "copy");

        await File.WriteAllTextAsync(file, "the same words");
        await TestFiles.CopyAsync(file, copy);

        var (ofTheFile, ofTheFolder) = (FileIdentity.Of(file), FileIdentity.Of(folder));

        await Assert.That(ofTheFile).IsNotEmpty();
        await Assert.That(ofTheFolder).IsNotEmpty().And.IsNotEqualTo(ofTheFile);
        await Assert.That(FileIdentity.Of(copy)).IsNotEmpty().And.IsNotEqualTo(ofTheFile);

        // What is written into it changes nothing.
        await File.WriteAllTextAsync(file, "other words, and more of them");
        await KeptOnRed.MoveOnceOthersLetGoAsync(Path.Combine(scratch.Path, "above"), Path.Combine(scratch.Path, "elsewhere"));

        var moved = Path.Combine(scratch.Path, "elsewhere", "folder");

        await Assert.That(FileIdentity.Of(Path.Combine(moved, "file"))).IsEqualTo(ofTheFile);
        await Assert.That(FileIdentity.Of(moved)).IsEqualTo(ofTheFolder);
        await Assert.That(FileIdentity.Of(file)).IsEmpty();
    }

    /// <summary>Windows gives a file that is made again under its name the creation time of the one before it. The number is another one.</summary>
    [Test]
    public async Task AFileThatIsMadeAgainHasAnotherIdentity()
    {
        using var scratch = await ScratchDirectory.CreateAsync("file-identity-again");
        var file = Path.Combine(scratch.Path, "file");

        await File.WriteAllTextAsync(file, "the first");

        var first = FileIdentity.Of(file);

        File.Delete(file);
        await File.WriteAllTextAsync(file, "the second");

        await Assert.That(FileIdentity.Of(file)).IsNotEmpty().And.IsNotEqualTo(first);
    }

    /// <summary>What a delete does its work under: the folder stays where it is, and what is in it can go.</summary>
    [Test]
    public async Task AFolderThatIsHeldIsNotMovedAndCanBeEmptied()
    {
        using var scratch = await ScratchDirectory.CreateAsync("file-identity-hold");
        var above = Path.Combine(scratch.Path, "above");
        var folder = Directory.CreateDirectory(Path.Combine(above, "folder")).FullName;
        var file = Path.Combine(folder, "deeper", "file");

        _ = Directory.CreateDirectory(Path.Combine(folder, "deeper"));
        await File.WriteAllTextAsync(file, "deleted while its folder is held");

        using (var held = FileIdentity.Hold(folder, out _))
        {
            await Assert.That(held.IsInvalid).IsFalse();
            await Assert.That(FileIdentity.Of(held)).IsNotEmpty().And.IsEqualTo(FileIdentity.Of(folder));

            await Assert.That(() => Directory.Move(folder, Path.Combine(scratch.Path, "elsewhere"))).Throws<IOException>();
            await Assert.That(() => Directory.Move(above, Path.Combine(scratch.Path, "elsewhere"))).Throws<Exception>();

            File.Delete(file);
            Directory.Delete(Path.Combine(folder, "deeper"));
        }

        // The control: without the hold it goes.
        await KeptOnRed.MoveOnceOthersLetGoAsync(folder, Path.Combine(scratch.Path, "elsewhere"));

        using var nothing = FileIdentity.Hold(folder, out var refusal);

        await Assert.That(nothing.IsInvalid).IsTrue();
        await Assert.That(refusal).IsEqualTo(2).Because("ERROR_FILE_NOT_FOUND");
        await Assert.That(FileIdentity.Of(nothing)).IsEmpty();
    }

    /// <summary>A program that shares nothing keeps nobody from asking which file it has open.</summary>
    [Test]
    public async Task AFileThatSomebodyHasOpenAloneStillSaysWhichItIs()
    {
        using var scratch = await ScratchDirectory.CreateAsync("file-identity-held");
        var file = Path.Combine(scratch.Path, "file");

        await File.WriteAllTextAsync(file, "held");

        var before = FileIdentity.Of(file);

        await using (await TestFiles.OpenAloneAsync(file, FileAccess.ReadWrite))
        {
            await Assert.That(FileIdentity.Of(file)).IsEqualTo(before);
        }
    }
}
