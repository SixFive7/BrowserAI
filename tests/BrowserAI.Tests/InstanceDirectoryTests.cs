// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using BrowserAI.Hosting;
using BrowserAI.Runtime;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// The per-run directory, and the sweep that exists because the containment
/// contract guarantees the tidy-up path sometimes does not run.
/// </summary>
/// <remarks>
/// A cleanup that only happens in a <c>finally</c> is a cleanup that will one
/// day not happen -- and here it is not a matter of chance: BrowserAI is designed
/// to be killable from outside without running any code, and the acceptance test
/// for the job object kills it on every run. That is what turned nineteen suite
/// runs into nineteen abandoned directories, which is how this sweep came to
/// exist.
/// </remarks>
internal sealed class InstanceDirectoryTests
{
    private static readonly string ProbePath = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");

    private static readonly TimeSpan ReadyPatience = TestDefaults.ProcessHang;

    [Test]
    public async Task AFreshDirectoryIsCreatedAndAbandonedOnesAreReclaimed()
    {
        using var scratch = await ScratchDirectory.CreateAsync("instance-sweep");
        var paths = new LocalAppDataPaths(scratch.Path);

        var abandoned = Path.Combine(paths.InstanceRoot, "1234-abandoned");
        _ = Directory.CreateDirectory(abandoned);
        await File.WriteAllTextAsync(Path.Combine(abandoned, "playwright-mcp.config.json"), "{}");
        Directory.SetLastWriteTimeUtc(abandoned, DateTime.UtcNow.AddHours(-1));

        // ⚠️ PRECONDITION, not a retry on the assertion. What this test plants
        // has to be a directory NOTHING HOLDS, because that is the state a run
        // killed an hour ago leaves -- and the line above cannot produce it: a
        // file written microseconds earlier is still open to a real-time
        // scanner, and Windows refuses to rename a directory while any handle is
        // open below it. The timestamp can be backdated; the scanner cannot.
        //
        // Measured 2026-08-17 under a fully parallel suite: this test failed
        // once in ten runs at "Expected to be false but found True", because
        // InstanceDirectory.Claim's rename was refused and the sweep concluded --
        // correctly, by its own contract -- that something still held the
        // directory. Establishing the precondition is what makes the assertion
        // below a statement about the sweep and not about Defender.
        //
        // The product deliberately does NOT retry there, and that is the right
        // call: a live instance directory always refuses the rename, so a retry
        // would cost its budget once per live run on every startup -- at the
        // ~100-process design point, minutes.
        await WaitUntilNothingHoldsAsync(abandoned);

        using var created = await InstanceDirectory.CreateFreshAsync(paths, NullLogger.Instance);

        await Assert.That(Directory.Exists(created.Directory)).IsTrue();
        await Assert.That(Directory.Exists(abandoned)).IsFalse();

        // And this run announced itself in it, which is what stops the NEXT
        // BrowserAI's sweep judging it on a timestamp and a rename.
        await Assert.That(created.IsMarked).IsTrue();
        await Assert.That(File.Exists(Path.Combine(created.Directory, InstanceDirectory.MarkerFileName))).IsTrue();

        // Nothing is left renamed aside either: the claim is a step on the way
        // to a delete, not a rubbish heap the next run has to recognise.
        await Assert.That(Directory.EnumerateDirectories(paths.InstanceRoot).Count()).IsEqualTo(1);

        // Under the root the app-paths seam names, so the swap to Velopack's
        // locator at step 19 moves it without anything else changing.
        await Assert.That(created.Directory).StartsWith(paths.InstanceRoot);
    }

    /// <summary>
    /// Waits until a directory can actually be renamed, which is the only way to
    /// ask Windows "does anything hold this?"
    /// </summary>
    /// <remarks>
    /// <b>It renames it and renames it back</b>, because there is no query for
    /// this: a scanner's handle is not visible through any file API, and the
    /// operation the sweep performs is the only test of the condition the sweep
    /// depends on. A directory that never becomes renameable fails here, naming
    /// the precondition, and not failing an assertion about the sweep.
    /// </remarks>
    /// <param name="directory">The planted directory.</param>
    /// <returns>A task that completes once nothing holds it.</returns>
    private static async Task WaitUntilNothingHoldsAsync(string directory)
    {
        var probe = directory + ".probe";
        var waited = Stopwatch.StartNew();

        while (true)
        {
            try
            {
                Directory.Move(directory, probe);
                Directory.Move(probe, directory);
                return;
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                if (waited.Elapsed > ReadyPatience)
                {
                    throw new InvalidOperationException(
                        $"'{directory}' could not be renamed within {ReadyPatience.TotalSeconds:F0} s, so this test cannot plant the state it is about: an abandoned directory nothing holds. Last refusal: {failure.Message}",
                        failure);
                }

                await Task.Delay(25);
            }
        }
    }

    [Test]
    public async Task ADirectoryThatMayStillBeStartingIsLeftAlone()
    {
        using var scratch = await ScratchDirectory.CreateAsync("instance-sweep-young");
        var paths = new LocalAppDataPaths(scratch.Path);

        // The one gap the working-directory lock does not cover: the instants
        // between a run creating its directory and its child adopting it as a
        // cwd. Anything touched recently is skipped, not raced.
        var young = Path.Combine(paths.InstanceRoot, "5678-just-started");
        _ = Directory.CreateDirectory(young);

        using var mine = await InstanceDirectory.CreateFreshAsync(paths, NullLogger.Instance);

        await Assert.That(Directory.Exists(young)).IsTrue();
    }

    /// <summary>
    /// A run keeps its instance directory with <b>no child holding it as a
    /// working directory at all</b>, because the run itself holds a marker
    /// inside it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Found independently by both 2026-08-18 adversarial reviews --
    /// <a href="../../internals/reviews/2026-08-18-adversarial-locking.md">locking</a>
    /// B5 and
    /// <a href="../../internals/reviews/2026-08-18-adversarial-processes.md">processes</a>
    /// finding 11 -- and fixed 2026-08-24.</b> Exactly one process had ever held
    /// this directory: the surface child, which is given it as a working
    /// directory. Session children are given the session's own output root
    /// instead, while the instance directory holds the generated config of
    /// <i>every</i> live session in the run. So a surface child that died while
    /// the run kept serving left the directory unheld, its mtime did not move
    /// because a directory's mtime does not track writes to files inside it, and
    /// five minutes later another BrowserAI's startup sweep renamed it aside and
    /// deleted it.
    /// </para>
    /// <para>
    /// <b>Nothing in this test is ever anybody's current directory</b>, which is
    /// the whole point -- the old holder is absent by construction and not by
    /// timing. The sibling test above keeps the working-directory lock honest;
    /// this one proves the run no longer depends on it.
    /// </para>
    /// <para>
    /// <b>The control is the second half and it is what makes the first mean
    /// something.</b> Release the marker and the very same sweep reclaims the
    /// very same directory, so what kept it was the handle and not the age
    /// guard, not the rename, and not some property of a directory this test
    /// created.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ARunKeepsItsInstanceDirectoryWithNoChildHoldingItAsAWorkingDirectory()
    {
        using var scratch = await ScratchDirectory.CreateAsync("instance-marker");
        using var provider = new CapturingLoggerProvider();

        var paths = new LocalAppDataPaths(scratch.Path);

        // A live run, exactly as Program.cs starts one.
        using var mine = await InstanceDirectory.CreateFreshAsync(paths, NullLogger.Instance);

        await Assert.That(mine.IsMarked).IsTrue();

        var config = Path.Combine(mine.Directory, "playwright-mcp.config.json");
        await File.WriteAllTextAsync(config, "{}");

        // Old enough to be swept. The age guard is the only other thing that
        // could keep this tree, and leaving it in play would make this pass for
        // the wrong reason.
        Directory.SetLastWriteTimeUtc(mine.Directory, DateTime.UtcNow.AddHours(-1));

        // The next BrowserAI's startup sweep, which is what CreateFresh runs
        // before it makes a directory of its own.
        using var theirs = await InstanceDirectory.CreateFreshAsync(paths, provider.CreateLogger("BrowserAI.Tests"));

        await Assert.That(Directory.Exists(mine.Directory)).IsTrue();
        await Assert.That(File.Exists(config)).IsTrue();

        // Nothing was renamed aside either -- a claim that half-succeeded would
        // leave a live run's directory under a name it never agreed to.
        await Assert.That(Directory.EnumerateDirectories(paths.InstanceRoot)
            .Select(Path.GetFileName)
            .Any(name => name!.StartsWith("sweeping-", StringComparison.Ordinal)))
            .IsFalse();

        // And the pass NAMED it as a live instance and not merely failing to
        // rename it, which is the difference between the two log lines.
        await Assert.That(provider.Logged("belongs to a BrowserAI that is still running")).IsTrue();
        await Assert.That(provider.Logged("could not be renamed aside")).IsFalse();

        // ⚠️ THE CONTROL. Nothing about that directory made it unsweepable
        // except the handle.
        mine.Dispose();
        await WaitUntilNothingHoldsAsync(mine.Directory);
        Directory.SetLastWriteTimeUtc(mine.Directory, DateTime.UtcNow.AddHours(-1));

        using var afterwards = await InstanceDirectory.CreateFreshAsync(paths, NullLogger.Instance);

        await Assert.That(Directory.Exists(mine.Directory)).IsFalse();
    }

    /// <summary>
    /// The clean exit path meets a file something still holds, deletes
    /// everything else, and <b>names what survived</b>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b><see cref="Runtime.TreeDelete"/> exists for exactly this caller.</b> An
    /// instance directory has just held a
    /// running browser, and Chromium leaves mapped files behind for a moment
    /// after exit -- the race is the normal case, not the unlucky one.
    /// </para>
    /// <para>
    /// <b>The assertion that matters is the log line, not the survivor.</b>
    /// Measured 2026-08-16 on .NET 10.0.11: <c>Directory.Delete(path, recursive:
    /// true)</c> leaves the same nodes behind that the per-node walk does, so an
    /// on-disk assertion alone passes against the primitive §E forbids. What it
    /// cannot produce is the list -- it throws one exception naming one node, and
    /// this file used to swallow it whole.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ADirectoryWithAFileSomethingHoldsIsEmptiedAroundItAndTheSurvivorIsNamed()
    {
        using var scratch = await ScratchDirectory.CreateAsync("instance-held");
        using var provider = new CapturingLoggerProvider();

        var instance = Path.Combine(scratch.Path, "instance");
        var profile = Path.Combine(instance, "profile", "Default");
        _ = Directory.CreateDirectory(profile);
        _ = Directory.CreateDirectory(Path.Combine(instance, "output"));

        await File.WriteAllTextAsync(Path.Combine(instance, "playwright-mcp.config.json"), "{}");
        await File.WriteAllTextAsync(Path.Combine(instance, "output", "page-1.png"), "x");
        await File.WriteAllTextAsync(Path.Combine(profile, "sibling.bin"), "x");

        var held = Path.Combine(profile, "held.bin");
        await File.WriteAllTextAsync(held, "x");

        // FileShare.None, in this process: what a mapped Chromium file looks
        // like to a delete, without needing a browser to produce one.
        await using (var holder = new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None, bufferSize: 4096, FileOptions.Asynchronous))
        {
            await InstanceDirectory.DeleteAsync(instance, provider.CreateLogger("BrowserAI.Tests"));
        }

        // Everything that could go, went -- including the two directories that
        // sit after the held one in enumeration order.
        await Assert.That(File.Exists(Path.Combine(instance, "playwright-mcp.config.json"))).IsFalse();
        await Assert.That(Directory.Exists(Path.Combine(instance, "output"))).IsFalse();
        await Assert.That(File.Exists(Path.Combine(profile, "sibling.bin"))).IsFalse();
        await Assert.That(File.Exists(held)).IsTrue();

        // And the run said so, naming the file and not the operation. This
        // is the half a swallow-all catch cannot have.
        var reported = provider.Records
            .Where(record => record.Level >= LogLevel.Warning)
            .Select(record => record.Message)
            .ToList();

        await Assert.That(reported).IsNotEmpty();
        await Assert.That(string.Join(Environment.NewLine, reported)).Contains("held.bin");
    }

    /// <summary>
    /// The clean exit path meets a file something still holds, and asks again until it is let
    /// go, so nothing is left for the next start's sweep and nothing is said.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> The file is let go only once the first pass is known to have
    /// met it: the file beside it has gone. How long the product goes on is
    /// <see cref="BrowserAI.Sessions.SessionTimes.InstanceDirectoryRemoval"/>, and this arm hands
    /// it a hang detector in its place, so it holds the asking again and no time.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ADirectoryWithAFileThatIsLetGoIsRemovedWhole()
    {
        using var scratch = await ScratchDirectory.CreateAsync("instance-let-go");
        using var provider = new CapturingLoggerProvider();

        var instance = Path.Combine(scratch.Path, "instance");
        var held = Path.Combine(instance, "held.bin");
        var beside = Path.Combine(instance, "playwright-mcp.config.json");

        _ = Directory.CreateDirectory(instance);
        await File.WriteAllTextAsync(held, "x");
        await File.WriteAllTextAsync(beside, "{}");

        Task deleting;

        await using (var holder = new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None, bufferSize: 4096, FileOptions.Asynchronous))
        {
            deleting = InstanceDirectory.DeleteAsync(instance, provider.CreateLogger("BrowserAI.Tests"), TestDefaults.InProcessHang);

            var waited = Stopwatch.StartNew();

            while (File.Exists(beside) && waited.Elapsed < TestDefaults.InProcessHang)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(5));
            }

            await Assert.That(File.Exists(beside)).IsFalse().Because("the first pass has to have met the held file before it is let go");
            await Assert.That(File.Exists(held)).IsTrue();
        }

        await deleting.WaitAsync(TestDefaults.ProcessHang);

        await Assert.That(Directory.Exists(instance)).IsFalse()
            .Because("a file that something held for a moment left the whole directory behind for the next start");
        await Assert.That(provider.Records.Where(record => record.Level >= LogLevel.Warning).Select(record => record.Message).ToList()).IsEmpty();
    }

    /// <summary>
    /// A run that is still going keeps its instance directory, contents and all.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Measured 2026-08-16, twice, and it is why the claim is a rename.</b>
    /// Windows refuses to remove a directory that is a live process's current
    /// directory -- but it does not refuse to delete the files <i>inside</i> it,
    /// so <c>Directory.Delete(path, recursive: true)</c> emptied a live run's
    /// instance directory completely and only then failed on the node. The
    /// generated config, the surface child's profile, the output folder and the
    /// downloads folder were all gone and nothing was reported, on every startup,
    /// against any instance older than five minutes.
    /// </para>
    /// <para>
    /// The probe holds a file <b>outside</b> the directory deliberately, so the
    /// only thing standing between the sweep and the tree is the working-
    /// directory lock this test is about.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ARunThatIsStillGoingKeepsItsInstanceDirectoryAndEverythingInIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("instance-live");
        using var scope = new JobObjectScope();
        using var provider = new CapturingLoggerProvider();

        var paths = new LocalAppDataPaths(scratch.Path);

        var live = Path.Combine(paths.InstanceRoot, "4321-still-running");
        var profile = Path.Combine(live, "profile");
        _ = Directory.CreateDirectory(profile);

        var config = Path.Combine(live, "playwright-mcp.config.json");
        var preferences = Path.Combine(profile, "Preferences");
        await File.WriteAllTextAsync(config, "{}");
        await File.WriteAllTextAsync(preferences, "{}");

        // Old enough to be swept. The age guard is the only other thing that
        // could keep this tree, and leaving it in play would make the test pass
        // for the wrong reason.
        Directory.SetLastWriteTimeUtc(live, DateTime.UtcNow.AddHours(-1));

        var ready = Path.Combine(scratch.Path, "ready.json");
        var elsewhere = Path.Combine(scratch.Path, "held-outside.bin");

        _ = await scope.LaunchAsync(ProbePath, live, "hold-file", elsewhere, ready);
        await WaitForFileAsync(ready);

        using var mine = await InstanceDirectory.CreateFreshAsync(paths, provider.CreateLogger("BrowserAI.Tests"));

        await Assert.That(Directory.Exists(live)).IsTrue();
        await Assert.That(File.Exists(config)).IsTrue();
        await Assert.That(File.Exists(preferences)).IsTrue();

        // Nothing was renamed aside either -- a claim that half-succeeded would
        // leave the live child's cwd under a name it never agreed to.
        await Assert.That(Directory.EnumerateDirectories(paths.InstanceRoot)
            .Select(Path.GetFileName)
            .Any(name => name!.StartsWith("sweeping-", StringComparison.Ordinal)))
            .IsFalse();
    }

    private static async Task WaitForFileAsync(string path)
    {
        var deadline = Stopwatch.StartNew();

        while (deadline.Elapsed < ReadyPatience)
        {
            if (File.Exists(path))
            {
                return;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"The probe never wrote '{path}', so nothing was holding the directory under test.");
    }
}
