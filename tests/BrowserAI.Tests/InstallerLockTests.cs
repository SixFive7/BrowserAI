// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// <c>.work\installer.lock</c>: the suite takes it, a gate driver declares it, and both halves speak
/// one protocol.
/// </summary>
/// <remarks>
/// The suite takes it from a session hook, waits for a live holder up to a bound, takes over from a
/// dead one, and lets it go when the session ends. A gate driver takes it first and declares itself, so
/// nothing deadlocks.
/// </remarks>
internal sealed class InstallerLockTests
{
    /// <summary>A holder with a creation time, the shape this protocol writes.</summary>
    private static readonly InstallerLockHolder Somebody = new(4242, 133_700_000_000_000_000);

    [Test]
    public async Task EachReadingOfTheLockLeadsToTheStepTheProtocolNames()
    {
        var line = "holder=gate " + InstallerLock.TokenOf(Somebody) + " at=2026-09-24T17:00:00Z\n";
        var old = TimeSpan.FromMinutes(1);

        // No file: take it.
        await Assert.That(InstallerLock.Decide(null, null, _ => true, old)).IsEqualTo(InstallerLockStep.Create);

        // A live holder nobody told this process about: wait.
        await Assert.That(InstallerLock.Decide(line, null, _ => true, old)).IsEqualTo(InstallerLockStep.Wait);

        // The live holder this process was told about, a gate driver or the host that started a child host:
        // covered, neither waited for nor let go.
        await Assert.That(InstallerLock.Decide(line, InstallerLock.TokenOf(Somebody), _ => true, old)).IsEqualTo(InstallerLockStep.Covered);

        // Told about another holder than the one in the file: wait.
        await Assert.That(InstallerLock.Decide(line, InstallerLock.TokenOf(Somebody with { ProcessId = 4243 }), _ => true, old))
            .IsEqualTo(InstallerLockStep.Wait);

        // A holder that is gone, declared or not, is stale and is taken over.
        await Assert.That(InstallerLock.Decide(line, null, _ => false, old)).IsEqualTo(InstallerLockStep.Stale);
        await Assert.That(InstallerLock.Decide(line, InstallerLock.TokenOf(Somebody), _ => false, old)).IsEqualTo(InstallerLockStep.Stale);

        // A file with no holder in it: a holder in the middle of its write for a moment, debris after that.
        await Assert.That(InstallerLock.Decide(string.Empty, null, _ => true, TimeSpan.Zero)).IsEqualTo(InstallerLockStep.Wait);
        await Assert.That(InstallerLock.Decide(string.Empty, null, _ => true, old)).IsEqualTo(InstallerLockStep.Stale);

        // The two spellings of a holder: this protocol's, and one written by hand, which carries no creation
        // time.
        await Assert.That(InstallerLock.Parse(line)).IsEqualTo(Somebody);
        await Assert.That(InstallerLock.Parse("coordinator-lifecycle researcher, pid 1234, 2026-09-24T12:00:00Z"))
            .IsEqualTo(new InstallerLockHolder(1234, null));
        await Assert.That(InstallerLock.Parse("nothing here")).IsNull();
    }

    /// <summary>This run holds the lock: it took it, or a live holder that started it did.</summary>
    /// <remarks>
    /// A run that could not hold the lock skips the installer tests. This says that the lock was asked for.
    /// </remarks>
    [Test]
    [Property("Ring", "Installed")]
    public async Task ThisRunHoldsTheInstallerLock()
    {
        await Assert.That(InstallerLock.State is InstallerLockState.Taken or InstallerLockState.Declared)
            .IsTrue()
            .Because($"{InstallerLock.State}: {InstallerLock.Detail}");

        await Assert.That(InstallerLock.CoverageRow).Contains(InstallerLock.Title);

        // Held means that the file is there and names the holder this run counts on, alive.
        var text = await File.ReadAllTextAsync(await InstallerLock.FilePathAsync());

        await Assert.That(InstallerLock.Parse(text) is { } holder && InstallerLock.IsAlive(holder)).IsTrue().Because(text);
        await Assert.That(InstallerLock.Parse(text)).IsEqualTo(InstallerLock.Parse(Environment.GetEnvironmentVariable(InstallerLock.DeclarationVariable)));
    }

    /// <summary>
    /// The drivers' half of the lock writes what the suite's half reads, waits for a live holder, takes
    /// over from a dead one, and lets go only of its own.
    /// </summary>
    /// <remarks>
    /// It runs against a scratch lock file, with this test host as the live holder and a finished child as
    /// the dead one.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task TheDriversHalfWritesWhatTheSuitesHalfReads()
    {
        using var scratch = await ScratchDirectory.CreateAsync("installer-lock");
        var lockFile = Path.Combine(scratch.Path, "installer.lock");
        var me = Environment.ProcessId;

        // Take, for a live holder: the token on stdout is what the suite parses.
        var (taken, token) = await RunAsync("-Take", "-HolderPid", me.ToString(CultureInfo.InvariantCulture), "-Path", lockFile);

        await Assert.That(taken).IsEqualTo(0);
        await Assert.That(InstallerLock.Parse(token)).IsEqualTo(new InstallerLockHolder(me, ProcessIdentity.CreationTimeOf(me)));
        await Assert.That(InstallerLock.Parse(await File.ReadAllTextAsync(lockFile))).IsEqualTo(InstallerLock.Parse(token));

        // Another holder waits for a live one, and gives up at its wait. This host's parent is a second live
        // process for as long as this test runs.
        var other = ParentProcess.IdOf(me);
        var (refused, _) = await RunAsync("-Take", "-HolderPid", other.ToString(CultureInfo.InvariantCulture), "-Path", lockFile, "-WaitSeconds", "1");

        await Assert.That(refused).IsEqualTo(1);

        // Only the holder the file names can let go.
        await releaseAsync(other);

        await Assert.That(File.Exists(lockFile)).IsTrue();

        await releaseAsync(me);

        await Assert.That(File.Exists(lockFile)).IsFalse();

        // A holder that is gone is taken over.
        var dead = await ExitedChildAsync();

        await File.WriteAllTextAsync(lockFile, "holder=gate " + InstallerLock.TokenOf(dead) + " at=2026-09-24T00:00:00Z\n");

        var (overTaken, overToken) = await RunAsync("-Take", "-HolderPid", me.ToString(CultureInfo.InvariantCulture), "-Path", lockFile, "-WaitSeconds", "60");

        await Assert.That(overTaken).IsEqualTo(0);
        await Assert.That(InstallerLock.Parse(await File.ReadAllTextAsync(lockFile))).IsEqualTo(InstallerLock.Parse(overToken));

        await releaseAsync(me);

        async Task releaseAsync(int holder)
        {
            // The script removes the file with one try, and a virus scanner can have a new one open.
            await (await TestFiles.OpenAloneAsync(lockFile, FileAccess.ReadWrite)).DisposeAsync();

            var run = await RunScriptAsync("-Release", "-HolderPid", holder.ToString(CultureInfo.InvariantCulture), "-Path", lockFile);

            await Assert.That(run.ExitCode).IsEqualTo(0).Because(run.StandardOutput + run.StandardError);
        }
    }

    /// <summary>
    /// A lock file that Windows will not make ends the drivers' half at its wait, with the reason. It is not
    /// tried again for ever, and a clock that is set back or forward meanwhile changes nothing about the wait.
    /// </summary>
    /// <remarks>
    /// A full disk is the ordinary cause. Here the folder of the lock is a junction to a folder that is gone,
    /// which fails in the same place: there is no lock file, and none can be made. A function that the script
    /// finds before the cmdlet is the clock, and another counts how often it slept between two looks. How long the
    /// whole wait took is read beside it, on a clock that nobody sets.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task ALockThatCannotBeMadeEndsAtTheWait()
    {
        using var scratch = await ScratchDirectory.CreateAsync("installer-lock-unmakable");
        var target = Directory.CreateDirectory(Path.Combine(scratch.Path, "target")).FullName;
        var folder = Path.Combine(scratch.Path, "folder");

        await PathAliases.JunctionAsync(folder, target);
        Directory.Delete(target);

        var start = Path.Combine(scratch.Path, "start.ps1");

        await File.WriteAllTextAsync(start, """
            param([string] $Script, [string] $Path, [int] $HolderPid)
            foreach ($jump in -20, 20) {
                $did = @{ Readings = 0; Sleeps = 0 }
                function Get-Date { $did.Readings++; (Microsoft.PowerShell.Utility\Get-Date).AddSeconds($(if ($did.Readings -gt 1) { $jump } else { 0 })) }
                function Start-Sleep { $did.Sleeps++; Microsoft.PowerShell.Utility\Start-Sleep @args }
                $waited = [System.Diagnostics.Stopwatch]::StartNew()
                $token = & $Script -Take -HolderPid $HolderPid -Path $Path -WaitSeconds 2
                "$LASTEXITCODE $($did.Sleeps) $($waited.Elapsed.TotalSeconds -ge 2) $token"
            }
            """);

        var run = await ChildRunner.RunAsync(
            "pwsh",
            [
                "-NoProfile", "-NonInteractive", "-File", start,
                RepositoryLayout.Script("InstallerLock.ps1"),
                Path.Combine(folder, "installer.lock"),
                Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
            ],
            scratch.Path,
            TestDefaults.ProcessHang);

        var said = run.StandardOutput + run.StandardError;
        var jumps = run.StandardOutput.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(static line => line.TrimEnd().Split(' ')).ToList();
        var refusals = run.StandardError.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);

        // An exit code of 1 and no token, whichever way the clock went.
        await Assert.That(jumps.Count).IsEqualTo(2).Because(said);
        await Assert.That(jumps.TrueForAll(static jump => jump is ["1", _, _])).IsTrue().Because(said);
        await Assert.That(refusals.Count(static line => line.Contains("could not be taken (", StringComparison.Ordinal) && line.Contains("for the whole wait of 2 s", StringComparison.Ordinal))).IsEqualTo(2).Because(said);

        // It sleeps half a second between two looks. Twenty seconds back would make that forty times and
        // more. Twenty seconds forward would end the wait at its first look, which on a busy PC can take the two
        // seconds by itself, so there the time counts and not the sleeps.
        await Assert.That(int.Parse(jumps[0][1], CultureInfo.InvariantCulture)).IsLessThan(10).Because(said);
        await Assert.That(jumps[1][2]).IsEqualTo("True").Because(said);
    }

    /// <summary>
    /// Two that find the same stale file never both have the lock: the second waits until the first look is over, and
    /// then finds a live holder.
    /// </summary>
    /// <remarks>
    /// The suite's half is held between its decision and the removal, and the drivers' half looks meanwhile. Without
    /// the guard the drivers' half takes the lock there, and the suite's half then removes that file and takes it too.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task TwoThatFindOneStaleLockNeverBothHaveIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("installer-lock-race");

        var lockFile = Path.Combine(scratch.Path, "installer.lock");
        var me = new InstallerLockHolder(Environment.ProcessId, ProcessIdentity.CreationTimeOf(Environment.ProcessId));
        var other = ParentProcess.IdOf(Environment.ProcessId).ToString(CultureInfo.InvariantCulture);
        var stale = "holder=gate " + InstallerLock.TokenOf(await ExitedChildAsync()) + " at=2026-09-24T00:00:00Z\n";

        await File.WriteAllTextAsync(lockFile, stale);

        var removing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = InstallerLock.AcquireAsync(lockFile, me, declared: null, TestDefaults.ProcessHang, () =>
        {
            removing.SetResult();
            return goOn.Task;
        });

        await removing.Task.WaitAsync(TestDefaults.ProcessHang);

        var (second, _) = await RunAsync("-Take", "-HolderPid", other, "-Path", lockFile, "-WaitSeconds", "1");

        goOn.SetResult();

        await Assert.That((await first).State).IsEqualTo(InstallerLockState.Taken);
        await Assert.That(second).IsEqualTo(1).Because("both halves took the lock that one dead holder had left");
        await Assert.That(InstallerLock.Parse(await File.ReadAllTextAsync(lockFile))).IsEqualTo(me);

        // The other way round: the drivers' half waits for the guard too.
        await File.WriteAllTextAsync(lockFile, stale);

        await using (await TestFiles.OpenAloneAsync(lockFile + ".guard", FileAccess.ReadWrite))
        {
            var (blocked, _) = await RunAsync("-Take", "-HolderPid", other, "-Path", lockFile, "-WaitSeconds", "1");

            await Assert.That(blocked).IsEqualTo(1);
            await Assert.That(await File.ReadAllTextAsync(lockFile)).IsEqualTo(stale);
            await Assert.That((await InstallerLock.AcquireAsync(lockFile, me, declared: null, TimeSpan.Zero)).State).IsEqualTo(InstallerLockState.NotTaken);
        }

        await TheSuiteTakesItAsync(lockFile, me);
    }

    /// <summary>The suite's half gives up at its wait too when the file cannot be read, removed or made.</summary>
    [Test]
    [Arguments("cannot be read")]
    [Arguments("cannot be removed")]
    [Arguments("cannot be made")]
    public async Task ALockTheSuiteCannotTakeEndsAtTheWait(string how)
    {
        using var scratch = await ScratchDirectory.CreateAsync("installer-lock-suite");

        var folder = Path.Combine(scratch.Path, "folder");
        var lockFile = Path.Combine(folder, "installer.lock");
        var me = new InstallerLockHolder(Environment.ProcessId, ProcessIdentity.CreationTimeOf(Environment.ProcessId));

        if (how is "cannot be made")
        {
            var target = Directory.CreateDirectory(Path.Combine(scratch.Path, "target")).FullName;

            await PathAliases.JunctionAsync(folder, target);
            Directory.Delete(target);

            await givesUpAsync();
            return;
        }

        _ = Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(lockFile, "holder=gate " + InstallerLock.TokenOf(await ExitedChildAsync()) + " at=2026-09-24T00:00:00Z\n");

        if (how is "cannot be read")
        {
            await using (await TestFiles.OpenAloneAsync(lockFile, FileAccess.Read))
            {
                await givesUpAsync();
            }
        }
        else
        {
            await using (new FileStream(lockFile, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.Asynchronous))
            {
                await givesUpAsync();
            }
        }

        await TheSuiteTakesItAsync(lockFile, me);

        async Task givesUpAsync()
        {
            var (state, detail) = await InstallerLock.AcquireAsync(lockFile, me, declared: null, TimeSpan.FromMilliseconds(500)).WaitAsync(TestDefaults.ProcessHang);

            await Assert.That(state).IsEqualTo(InstallerLockState.NotTaken);
            await Assert.That(detail).Contains("could not be taken (");
        }
    }

    /// <summary>The suite's half takes a lock that is free, also when a virus scanner has the file for a moment.</summary>
    private static async Task TheSuiteTakesItAsync(string lockFile, InstallerLockHolder me)
    {
        var (state, detail) = await InstallerLock.AcquireAsync(lockFile, me, declared: null, TestDefaults.ProcessHang);

        await Assert.That(state).IsEqualTo(InstallerLockState.Taken).Because(detail);
    }

    /// <summary>A process that has exited, as the pid and creation time it had.</summary>
    private static async Task<InstallerLockHolder> ExitedChildAsync()
    {
        // The child is held open until it has gone, so that its creation time can still be read and its exit
        // waited for.
        using var child = await BrowserAI.Interop.JobLauncher.StartOutsideAnyJob(
            Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            ["/d", "/c", "exit 0"],
            Environment.CurrentDirectory,
            ChildRunner.EnvironmentWith(null));

        await SpawnRecord.AddAsync(child.Id);

        var created = ProcessIdentity.CreationTimeOf(child.Id);

        await child.StandardInput.DisposeAsync();

        var drained = Task.WhenAll(child.StandardOutput.CopyToAsync(Stream.Null), child.StandardError.CopyToAsync(Stream.Null));

        await Assert.That(await child.WaitForExitAsync(TestDefaults.ProcessHang)).IsTrue();
        await drained.WaitAsync(TestDefaults.ProcessHang);

        return new InstallerLockHolder(child.Id, created);
    }

    /// <summary>Runs the drivers' lock script and returns its exit code and stdout.</summary>
    private static async Task<(int Exit, string Output)> RunAsync(params string[] arguments)
    {
        var run = await RunScriptAsync(arguments);

        return (run.ExitCode ?? -1, run.StandardOutput.Trim());
    }

    private static Task<ChildRunner.Result> RunScriptAsync(params string[] arguments) =>
        ChildRunner.RunAsync(
            "pwsh",
            ["-NoProfile", "-NonInteractive", "-File", RepositoryLayout.Script("InstallerLock.ps1"), .. arguments],
            Environment.CurrentDirectory,
            TestDefaults.ProcessHang);
}
