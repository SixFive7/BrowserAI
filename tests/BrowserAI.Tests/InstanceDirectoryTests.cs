// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Security.AccessControl;
using BrowserAI.Hosting;
using BrowserAI.Runtime;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>The per-run directory, and the sweep that reclaims the ones left behind.</summary>
/// <remarks>
/// BrowserAI can be killed from outside without running any code, so a cleanup in a <c>finally</c>
/// sometimes does not run.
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

        var abandoned = Path.Combine(paths.InstanceRoot, NameOfARun(1234));
        _ = Directory.CreateDirectory(abandoned);
        await File.WriteAllTextAsync(Path.Combine(abandoned, "playwright-mcp.config.json"), "{}");
        Directory.SetLastWriteTimeUtc(abandoned, DateTime.UtcNow.AddHours(-1));

        using var created = await StartOverAbandonedAsync(paths, abandoned);

        await Assert.That(Directory.Exists(created.Directory)).IsTrue();
        await Assert.That(Directory.Exists(abandoned)).IsFalse();

        // The run marks its directory, so that the next BrowserAI's sweep does not judge it by a timestamp and
        // a rename.
        await Assert.That(created.IsMarked).IsTrue();
        await Assert.That(File.Exists(Path.Combine(created.Directory, InstanceDirectory.MarkerFileName))).IsTrue();

        // Nothing is left renamed aside: the claim is a step on the way to a delete.
        await Assert.That(Directory.EnumerateDirectories(paths.InstanceRoot).Count()).IsEqualTo(1);

        await Assert.That(created.Directory).StartsWith(paths.InstanceRoot);
    }

    /// <summary>
    /// The sweep takes what a run or an earlier sweep made, and nothing that somebody else put there: no
    /// directory of another name, and none with a session in it.
    /// </summary>
    [Test]
    public async Task TheSweepTakesOnlyItsOwnNamesAndNeverASession()
    {
        using var scratch = await ScratchDirectory.CreateAsync("instance-sweep-sessions");
        var paths = new LocalAppDataPaths(scratch.Path);

        var abandoned = NameOfARun(1234);
        var halfRemoved = $"sweeping-{Guid.NewGuid():N}";
        var withASession = NameOfARun(4321);
        string[] theirs = ["shopping", "1234-shopping", $"shopping-{Guid.NewGuid():N}", $"-{Guid.NewGuid():N}", $"{Guid.NewGuid():N}"];

        foreach (var name in (string[])[abandoned, halfRemoved, withASession, .. theirs])
        {
            _ = Directory.CreateDirectory(Path.Combine(paths.InstanceRoot, name, "output"));
        }

        // A session of an older version, which was made where a session can no longer be made.
        await File.WriteAllTextAsync(Path.Combine(paths.InstanceRoot, withASession, "output", "browserai.data"), "a session");

        foreach (var directory in Directory.EnumerateDirectories(paths.InstanceRoot))
        {
            await KeptOnRed.WaitUntilOthersLetGoAsync(directory);
            Directory.SetLastWriteTimeUtc(directory, DateTime.UtcNow.AddHours(-1));
        }

        using var created = await StartOverAbandonedAsync(paths, Path.Combine(paths.InstanceRoot, abandoned), Path.Combine(paths.InstanceRoot, halfRemoved));

        await Assert.That(Directory.EnumerateDirectories(paths.InstanceRoot).Select(directory => Path.GetFileName(directory)).Order(StringComparer.Ordinal))
            .IsEquivalentTo(((string[])[Path.GetFileName(created.Directory), withASession, .. theirs]).Order(StringComparer.Ordinal));

        await Assert.That(InstanceDirectory.IsOneOfOurs(Path.GetFileName(created.Directory))).IsTrue();
    }

    /// <summary>The name a run gives its directory.</summary>
    private static string NameOfARun(int processId) => $"{processId}-{Guid.NewGuid():N}";

    /// <summary>
    /// Starts a run as Program.cs does, whose sweep meets directories that nothing holds, as a run killed an hour ago
    /// leaves them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A file written a moment ago is still open to a virus scanner, and Windows refuses to rename a directory while a
    /// handle is open below it. The product does not try that rename again: a live instance directory always refuses it, so
    /// every start would wait out the retries once for every live run. The next start does it.
    /// </para>
    /// <para>
    /// So this starts once more when the sweep says that it could not rename one of them. Whatever this process holds
    /// itself is a fault, and <see cref="KeptOnRed.WaitUntilOthersLetGoAsync"/> says so.
    /// </para>
    /// </remarks>
    private static async Task<InstanceDirectoryHold> StartOverAbandonedAsync(LocalAppDataPaths paths, params string[] abandoned)
    {
        var waited = Stopwatch.StartNew();

        while (true)
        {
            foreach (var directory in abandoned.Where(Directory.Exists))
            {
                await KeptOnRed.WaitUntilOthersLetGoAsync(directory);
            }

            using var provider = new CapturingLoggerProvider();
            var created = await InstanceDirectory.CreateFreshAsync(paths, provider.CreateLogger("BrowserAI.Tests"));

            if (!abandoned.Any(directory => provider.Logged($"{directory} could not be renamed aside")) || waited.Elapsed >= TestDefaults.InProcessHang)
            {
                return created;
            }

            Patience.AskedAgain("a sweep of the instance directories that runs left behind", "one rename");
            created.Dispose();
            await InstanceDirectory.DeleteAsync(created.Directory, NullLogger.Instance, TestDefaults.InProcessHang);
        }
    }

    /// <summary>
    /// A listing that fails costs only the sweep. A start that ended on it would leave every AI app without a browser
    /// until somebody starts BrowserAI again.
    /// </summary>
    [Test]
    public async Task AListingThatFailsLeavesTheOldDirectoriesToTheNextStartAndStopsNothing()
    {
        using var scratch = await ScratchDirectory.CreateAsync("instance-sweep-unlisted");
        using var provider = new CapturingLoggerProvider();

        var paths = new LocalAppDataPaths(scratch.Path);
        var abandoned = Directory.CreateDirectory(Path.Combine(paths.InstanceRoot, NameOfARun(1234))).FullName;

        Directory.SetLastWriteTimeUtc(abandoned, DateTime.UtcNow.AddHours(-1));

        using (DirectoryDenial.Apply(paths.InstanceRoot, FileSystemRights.ListDirectory, InheritanceFlags.None, PropagationFlags.None))
        {
            using var created = await InstanceDirectory.CreateFreshAsync(paths, provider.CreateLogger("BrowserAI.Tests"));

            await Assert.That(created.IsMarked).IsTrue();
            await Assert.That(Directory.Exists(created.Directory)).IsTrue();
        }

        await Assert.That(Directory.Exists(abandoned)).IsTrue();
        await Assert.That(provider.Logged($"The instance directories in {paths.InstanceRoot} could not be listed")).IsTrue();

        using var next = await StartOverAbandonedAsync(paths, abandoned);

        await Assert.That(Directory.Exists(abandoned)).IsFalse();
    }

    [Test]
    public async Task ADirectoryThatMayStillBeStartingIsLeftAlone()
    {
        using var scratch = await ScratchDirectory.CreateAsync("instance-sweep-young");
        var paths = new LocalAppDataPaths(scratch.Path);

        // The one gap the working-directory lock does not cover: between a run that creates its directory and
        // its child that adopts it as its current directory. Anything touched recently is skipped.
        var young = Path.Combine(paths.InstanceRoot, NameOfARun(5678));
        _ = Directory.CreateDirectory(young);

        using var mine = await InstanceDirectory.CreateFreshAsync(paths, NullLogger.Instance);

        await Assert.That(Directory.Exists(young)).IsTrue();
    }

    /// <summary>
    /// A run keeps its instance directory with no child holding it as a working directory, because the run
    /// itself holds a marker inside it.
    /// </summary>
    /// <remarks>
    /// The directory holds the generated config of every live session of the run, while the session
    /// children work in other folders. The second half is the control: with the marker released, the same
    /// sweep reclaims the same directory.
    /// </remarks>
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

        // Old enough to be swept, or the age guard would keep it and this would pass for the wrong reason.
        Directory.SetLastWriteTimeUtc(mine.Directory, DateTime.UtcNow.AddHours(-1));

        // The next BrowserAI's startup sweep, which CreateFreshAsync runs before it makes a directory of its
        // own.
        using var theirs = await InstanceDirectory.CreateFreshAsync(paths, provider.CreateLogger("BrowserAI.Tests"));

        await Assert.That(Directory.Exists(mine.Directory)).IsTrue();
        await Assert.That(File.Exists(config)).IsTrue();

        // A claim that half succeeded would leave a live run's directory under another name.
        await Assert.That(Directory.EnumerateDirectories(paths.InstanceRoot)
            .Select(Path.GetFileName)
            .Any(name => name!.StartsWith("sweeping-", StringComparison.Ordinal)))
            .IsFalse();

        // The sweep recognised a live instance, and did not merely fail to rename it.
        await Assert.That(provider.Logged("belongs to a BrowserAI that is still running")).IsTrue();
        await Assert.That(provider.Logged("could not be renamed aside")).IsFalse();

        // The control: nothing but the handle kept that directory.
        mine.Dispose();
        Directory.SetLastWriteTimeUtc(mine.Directory, DateTime.UtcNow.AddHours(-1));

        using var afterwards = await StartOverAbandonedAsync(paths, mine.Directory);

        await Assert.That(Directory.Exists(mine.Directory)).IsFalse();
    }

    /// <summary>
    /// The clean exit meets a file that something still holds, deletes everything else, and names what
    /// survived.
    /// </summary>
    /// <remarks>
    /// Chromium leaves mapped files behind for a moment after it exits, so this is the normal case.
    /// <c>Directory.Delete(path, recursive: true)</c> leaves the same files behind and names one of them at
    /// most, so the log line is what tells the two apart.
    /// </remarks>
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

        // Its neighbours have to go within the time that the product has for that.
        await KeptOnRed.WaitUntilOthersLetGoAsync(instance);

        // FileShare.None in this process: what a mapped Chromium file looks like to a delete.
        await using (var holder = await TestFiles.OpenAloneAsync(held, FileAccess.Read))
        {
            await InstanceDirectory.DeleteAsync(instance, provider.CreateLogger("BrowserAI.Tests"));
        }

        // Everything that could go is gone, also what comes after the held file in enumeration order.
        await Assert.That(File.Exists(Path.Combine(instance, "playwright-mcp.config.json"))).IsFalse();
        await Assert.That(Directory.Exists(Path.Combine(instance, "output"))).IsFalse();
        await Assert.That(File.Exists(Path.Combine(profile, "sibling.bin"))).IsFalse();
        await Assert.That(File.Exists(held)).IsTrue();

        // The run says so, and names the file.
        var reported = provider.Records
            .Where(record => record.Level >= LogLevel.Warning)
            .Select(record => record.Message)
            .ToList();

        await Assert.That(reported).IsNotEmpty();
        await Assert.That(string.Join(Environment.NewLine, reported)).Contains("held.bin");
    }

    /// <summary>
    /// The clean exit meets a file that something still holds and asks again until it is let go, so nothing
    /// is left for the next start's sweep and nothing is logged.
    /// </summary>
    /// <remarks>
    /// The file is let go only once the file beside it has gone, which shows that the first pass has met
    /// it. The product's own bound is
    /// <see cref="BrowserAI.Sessions.SessionTimes.InstanceDirectoryRemoval"/>; here a hang detector takes
    /// its place.
    /// </remarks>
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

        await using (var holder = await TestFiles.OpenAloneAsync(held, FileAccess.Read))
        {
            deleting = InstanceDirectory.DeleteAsync(instance, provider.CreateLogger("BrowserAI.Tests"), TestDefaults.InProcessHang);

            await WaitUntilAsync(() => !File.Exists(beside), "the first pass has to have met the held file before it is let go");
            await Assert.That(File.Exists(held)).IsTrue();
        }

        await deleting.WaitAsync(TestDefaults.ProcessHang);

        await Assert.That(Directory.Exists(instance)).IsFalse()
            .Because("a file that something held for a moment left the whole directory behind for the next start");
        await Assert.That(provider.Records.Where(record => record.Level >= LogLevel.Warning).Select(record => record.Message).ToList()).IsEmpty();
    }

    /// <summary>
    /// A session that a person moved into the directory of the BrowserAI that runs is there after that one has ended,
    /// and the log names it.
    /// </summary>
    [Test]
    public async Task TheEndOfARunKeepsASessionInItsDirectory()
    {
        using var scratch = await ScratchDirectory.CreateAsync("instance-end-session");
        using var provider = new CapturingLoggerProvider();

        MovedSession session;
        string config;

        using (var created = await InstanceDirectory.CreateFreshAsync(new LocalAppDataPaths(scratch.Path), NullLogger.Instance))
        {
            config = Path.Combine(created.Directory, "one-session", "playwright-mcp.config.json");
            _ = Directory.CreateDirectory(Path.GetDirectoryName(config)!);
            await File.WriteAllTextAsync(config, "{}");

            session = await MovedSession.LayDownAsync(Path.Combine(created.Directory, "mine"));
        }

        // One pass: what the later ones do is the same.
        await KeptOnRed.WaitUntilOthersLetGoAsync(Path.GetDirectoryName(session.Folder)!);
        await InstanceDirectory.DeleteAsync(Path.GetDirectoryName(session.Folder)!, provider.CreateLogger("BrowserAI.Tests"), TimeSpan.Zero);

        await Assert.That(session.IsWhole).IsTrue();
        await Assert.That(Directory.Exists(Path.GetDirectoryName(config))).IsFalse();
        await Assert.That(provider.Records.Single(record => record.Level >= LogLevel.Warning).Message).Contains(session.Folder);
    }

    /// <summary>A run that is still going keeps its instance directory, contents and all.</summary>
    /// <remarks>
    /// Windows refuses to remove a directory that is a live process's current directory, but it does delete
    /// the files inside it. So the sweep claims a directory with a rename before it deletes anything. The
    /// probe holds a file outside the directory, so that only its current directory protects the tree.
    /// </remarks>
    [Test]
    public async Task ARunThatIsStillGoingKeepsItsInstanceDirectoryAndEverythingInIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("instance-live");
        using var scope = new JobObjectScope();
        using var provider = new CapturingLoggerProvider();

        var paths = new LocalAppDataPaths(scratch.Path);

        var live = Path.Combine(paths.InstanceRoot, NameOfARun(4321));
        var profile = Path.Combine(live, "profile");
        _ = Directory.CreateDirectory(profile);

        var config = Path.Combine(live, "playwright-mcp.config.json");
        var preferences = Path.Combine(profile, "Preferences");
        await File.WriteAllTextAsync(config, "{}");
        await File.WriteAllTextAsync(preferences, "{}");

        // Old enough to be swept, or the age guard would keep it and this would pass for the wrong reason.
        Directory.SetLastWriteTimeUtc(live, DateTime.UtcNow.AddHours(-1));

        var ready = Path.Combine(scratch.Path, "ready.json");
        var elsewhere = Path.Combine(scratch.Path, "held-outside.bin");

        _ = await scope.LaunchAsync(ProbePath, live, "hold-file", elsewhere, ready);
        await WaitForFileAsync(ready);

        using var mine = await InstanceDirectory.CreateFreshAsync(paths, provider.CreateLogger("BrowserAI.Tests"));

        await Assert.That(Directory.Exists(live)).IsTrue();
        await Assert.That(File.Exists(config)).IsTrue();
        await Assert.That(File.Exists(preferences)).IsTrue();

        // A claim that half succeeded would leave the live child's current directory under another name.
        await Assert.That(Directory.EnumerateDirectories(paths.InstanceRoot)
            .Select(Path.GetFileName)
            .Any(name => name!.StartsWith("sweeping-", StringComparison.Ordinal)))
            .IsFalse();
    }

    private static Task WaitForFileAsync(string path) =>
        WaitUntilAsync(() => File.Exists(path), $"the probe never wrote '{path}', so nothing was holding the directory under test", ReadyPatience);
}
