// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A failed test's scratch folder is moved whole to where no cleanup reaches it, and the failure says
/// where, after the test's own message.
/// </summary>
/// <remarks>
/// A test that keeps nothing on a failure looks the same on every green run as one that does. So this
/// holds it on every run, under a kept root of its own.
/// </remarks>
internal sealed class KeptOnRedTests
{
    /// <summary>
    /// The test's own failure is the inner exception. A folder that is not there is said in the failure and
    /// moves nothing.
    /// </summary>
    [Test]
    public async Task ARedArmsFolderIsMovedWholeOutOfTheScratchAndTheFailureSaysWhere()
    {
        using var scratch = await ScratchDirectory.CreateAsync("kept-on-red");

        var folder = Path.Combine(scratch.Path, "rig");
        var session = Path.Combine(folder, "a-session");

        _ = Directory.CreateDirectory(session);
        await File.WriteAllTextAsync(Path.Combine(session, "browserai.data"), "the record");

        var keptRoot = Path.Combine(scratch.Path, "kept");
        var planted = new InvalidOperationException("the arm's own failure");

        var thrown = await KeptOnRed.KeepAsync(folder, planted, "planted", keptRoot);

        await Assert.That(thrown.Message).StartsWith("the arm's own failure").Because(thrown.Message);
        await Assert.That(thrown.InnerException).IsSameReferenceAs(planted);

        var kept = Directory.GetDirectories(keptRoot).Single();
        var destination = Path.Combine(kept, "rig");

        await Assert.That(Directory.Exists(folder)).IsFalse().Because("a kept folder leaves the scratch the next run reclaims");
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(destination, "a-session", "browserai.data"))).IsEqualTo("the record");
        await Assert.That(thrown.Message).Contains($"is kept at '{destination}'").Because(thrown.Message);
        await Assert.That(Path.GetFileName(kept)).Contains("-planted-");

        // A folder that is not there.
        var unkept = await KeptOnRed.KeepAsync(Path.Combine(scratch.Path, "never-made"), planted, "planted", keptRoot);

        await Assert.That(unkept.Message).StartsWith("the arm's own failure").Because(unkept.Message);
        await Assert.That(unkept.Message).Contains("could not be kept").Because(unkept.Message);
        await Assert.That(unkept.InnerException).IsSameReferenceAs(planted);
    }

    /// <summary>The same for a test that has not failed: the answer says where the folder went.</summary>
    [Test]
    public async Task AFolderKeptWithNoFailureIsMovedWholeOutOfTheScratchAndTheAnswerSaysWhere()
    {
        using var scratch = await ScratchDirectory.CreateAsync("kept-with-no-failure");

        var folder = Path.Combine(scratch.Path, "rig");
        var session = Path.Combine(folder, "a-session");

        _ = Directory.CreateDirectory(session);
        await File.WriteAllTextAsync(Path.Combine(session, "browserai.data"), "the record");

        var keptRoot = Path.Combine(scratch.Path, "kept");

        var said = await KeptOnRed.KeepAsync(folder, "planted", keptRoot);

        var kept = Directory.GetDirectories(keptRoot).Single();
        var destination = Path.Combine(kept, "rig");

        await Assert.That(Directory.Exists(folder)).IsFalse().Because("a kept folder leaves the scratch the next run reclaims");
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(destination, "a-session", "browserai.data"))).IsEqualTo("the record");
        await Assert.That(said).Contains($"is kept at '{destination}'").Because(said);
        await Assert.That(Path.GetFileName(kept)).Contains("-planted-");

        // A folder that is not there.
        var unkept = await KeptOnRed.KeepAsync(Path.Combine(scratch.Path, "never-made"), "planted", keptRoot);

        await Assert.That(unkept).Contains("could not be kept").Because(unkept);
    }

    /// <summary>
    /// A folder with a file in it that somebody holds is moved once that is let go, and one that is not there fails
    /// at the first try: no wait brings it back. A test that waits for other programs only is told at once of what its own
    /// process has open.
    /// </summary>
    [Test]
    public async Task AFolderIsMovedOnceNothingHoldsItAndAMissingOneIsNotWaitedFor()
    {
        using var scratch = await ScratchDirectory.CreateAsync("kept-while-held");

        var folder = Directory.CreateDirectory(Path.Combine(scratch.Path, "held")).FullName;
        var moved = Path.Combine(scratch.Path, "moved");
        var tries = 0;

        await using (var held = new FileStream(Path.Combine(folder, "browserai.data"), FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite, bufferSize: 1, FileOptions.Asynchronous))
        {
            await Assert.That((await Assert.ThrowsAsync<IOException>(() => KeptOnRed.MoveOnceOthersLetGoAsync(folder, moved)))!.Message).Contains("because this process has");
            await Assert.That((await Assert.ThrowsAsync<IOException>(() => TestFiles.OpenAloneAsync(held.Name, FileAccess.Read)))!.Message).Contains("because this process has");

            await KeptOnRed.MoveOnceReleasedAsync(folder, moved, () =>
            {
                tries++;
                held.Dispose();
            });
        }

        // More than once when a virus scanner has the file after the test has let it go.
        await Assert.That(tries).IsGreaterThan(0);
        await Assert.That(File.Exists(Path.Combine(moved, "browserai.data"))).IsTrue();

        tries = 0;

        _ = await Assert.ThrowsAsync<DirectoryNotFoundException>(() => KeptOnRed.MoveOnceReleasedAsync(folder, moved, () => tries++));
        await Assert.That(tries).IsEqualTo(0);
    }

    /// <summary>
    /// The kept root is <c>.work\kept</c> in the repository, outside the scratch that the cleanup at the
    /// start of every run deletes and every gate driver clears.
    /// </summary>
    [Test]
    public async Task TheKeptRootIsOutsideTheScratchThatTheReclaimAndTheDriversClear()
    {
        var kept = Path.GetFullPath(KeptOnRed.Root);
        var scratch = Path.GetFullPath(await ScratchRoot.PathAsync());

        await Assert.That(kept).IsEqualTo(Path.Combine(RepositoryLayout.Root.FullName, ".work", "kept"));
        await Assert.That(kept.StartsWith(Path.TrimEndingDirectorySeparator(scratch) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).IsFalse();
    }
}
