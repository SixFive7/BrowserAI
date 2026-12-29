// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Interop;
using BrowserAI.Protocol;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The gate drivers under <c>build/</c>: each finishes while a child its run left behind still
/// holds the run's output, copies every kept folder to its run's records, and runs nothing when its
/// before snapshot flags something that must be absent.
/// </summary>
/// <remarks>
/// <para>
/// A driver hands the run a file and waits for the run's own process. A pipe ends only when every
/// process that holds its write end has closed it, so with a pipe a frozen grandchild would keep
/// the driver waiting, with nothing in any log to say why.
/// </para>
/// <para>
/// Each test runs the real driver in a scratch tree, beside stand-ins for the three scripts it
/// calls and with a <c>dotnet</c> of its own first on the PATH. Everything it starts is in a job of
/// the test's own.
/// </para>
/// </remarks>
internal sealed class GateDriverTests
{
    /// <summary>The test probe, which plays the run.</summary>
    private static readonly string ProbePath = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");

    /// <summary>
    /// The stand-in <c>dotnet</c> is the test probe. It starts a process that inherits its standard
    /// output and holds it for twice <see cref="TestDefaults.ProcessHang"/>, and exits. The wait
    /// for the driver is one such hang detector, so a driver that waits for the end of a pipe
    /// fails.
    /// </summary>
    [Test]
    [Arguments("Invoke-OrdinaryGate.ps1")]
    [Arguments("Invoke-ReleaseGate.ps1")]
    [Arguments("invoke-ordinary-gate.sh")]
    [Arguments("invoke-release-gate.sh")]
    public async Task ADriverFinishesWhileAChildItsRunLeftBehindStillHoldsTheRunsOutput(string driver)
    {
        ArgumentNullException.ThrowIfNull(driver);

        var bash = driver.EndsWith(".sh", StringComparison.Ordinal);

        if (bash)
        {
            await SuiteEnvironment.RequireGitAsync();
        }

        var shell = bash ? Shells.GitBash : Shells.PowerShell;

        await Assert.That(shell).IsNotNull()
            .Because(bash
                ? "git is on the search path and no bin\\bash.exe was found beside it, so Git Bash's half of the gate cannot be run here"
                : "no pwsh.exe is on the search path, and every PowerShell driver runs under it");

        using var sandbox = await ScratchDirectory.CreateAsync("gate-driver");

        var build = Directory.CreateDirectory(Path.Combine(sandbox.Path, "build")).FullName;
        var standIn = Directory.CreateDirectory(Path.Combine(sandbox.Path, bash ? "bin-bash" : "bin")).FullName;
        var document = Path.Combine(sandbox.Path, "document.txt");
        var holderReport = Path.Combine(sandbox.Path, "holder.txt");
        var marker = $"the stand-in run of {driver}, {Guid.NewGuid():N}";
        var hold = (TestDefaults.ProcessHang * 2).TotalSeconds.ToString("F0", CultureInfo.InvariantCulture);

        await File.WriteAllTextAsync(document, marker + "\n");
        await CopyAsync(Path.Combine(RepositoryLayout.Root.FullName, "build", driver), Path.Combine(build, driver));
        await WriteStandInsAsync(build);

        if (bash)
        {
            // LF only: MSYS reads a carriage return as part of the last argument.
            await File.WriteAllTextAsync(
                Path.Combine(standIn, "dotnet"),
                "#!/usr/bin/env bash\n"
                + $"\"{ProbePath.Replace('\\', '/')}\" output-holder \"{document}\" {hold} \"{holderReport}\"\n");
        }
        else
        {
            await File.WriteAllTextAsync(
                Path.Combine(standIn, "dotnet.cmd"),
                $"@\"{ProbePath}\" output-holder \"{document}\" {hold} \"{holderReport}\"\r\n");
        }

        var release = driver.Contains("Release", StringComparison.OrdinalIgnoreCase);
        var tag = "gate-arm";
        var runTag = release ? $"{tag}-1" : tag;
        var script = Path.Combine(build, driver);

        string[] arguments = (bash, release) switch
        {
            (false, false) => ["-NoProfile", "-NonInteractive", "-File", script, "-Tag", tag],
            (false, true) => ["-NoProfile", "-NonInteractive", "-File", script, "-Runs", "1", "-Prefix", tag],
            (true, false) => ["--noprofile", "--norc", script.Replace('\\', '/'), tag],
            (true, true) => ["--noprofile", "--norc", script.Replace('\\', '/'), "1", tag],
        };

        var environment = ChildEnvironment.Build(
        [
            new("PATH", standIn + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH")),
        ]);

        using var scope = new JobObjectScope();
        var running = await scope.LaunchWithAsync(shell!, sandbox.Path, environment, arguments);

        var finished = await running.WaitForExitAsync(TestDefaults.ProcessHang);
        var holder = File.Exists(holderReport) ? await File.ReadAllTextAsync(holderReport) : null;
        var said = await scope.SaidByAsync(running.Id);

        await Assert.That(holder).IsNotNull()
            .Because($"the stand-in dotnet never wrote '{holderReport}', so the run this arm is about did not happen. The driver said: {said}");

        var (pid, created) = Identity(holder!);

        await Assert.That(finished).IsTrue()
            .Because($"{driver} had not finished {TestDefaults.ProcessHang.TotalMinutes:F0} minutes after it started, while process {pid} its run left behind held the run's output; a driver that waits for the end of a pipe waits for that process. It said: {said}");

        // The holder is still alive after the driver finished, or this proves nothing.
        await Assert.That(ProcessLiveness.IsAlive(pid, created)).IsTrue()
            .Because($"the holder, pid {pid}, had already gone when {driver} finished, so nothing held the run's output");

        await Assert.That(said).Contains(Outcome(driver));
        await Assert.That(said).Contains(marker).Because("a driver copies what its run writes into its own output as the run goes");

        var log = Path.Combine(sandbox.Path, ".work", "suite", $"{runTag}.log");

        await Assert.That(File.Exists(log)).IsTrue().Because($"{driver} keeps each run's output in .work/suite/{runTag}.log");
        await Assert.That(await ReadSharedAsync(log)).Contains(marker);

        // A run that kept nothing says so: this tree has no .work\kept.
        await Assert.That(said).Contains(@"kept folders: none under .work\kept").Because(said);
    }

    /// <summary>
    /// A driver copies every folder under <c>.work\kept</c> to its run's records and names each
    /// one, in its own output and in the run's log, with whether this run kept it. A folder it
    /// could not copy whole is named too.
    /// </summary>
    /// <remarks>
    /// Three folders: one kept before the driver started, one that the stand-in run keeps, and one
    /// whose only file this test holds open without sharing, so that its copy fails.
    /// </remarks>
    [Test]
    [Arguments("Invoke-OrdinaryGate.ps1")]
    [Arguments("Invoke-ReleaseGate.ps1")]
    [Arguments("invoke-ordinary-gate.sh")]
    [Arguments("invoke-release-gate.sh")]
    public async Task ADriverCopiesEveryKeptFolderIntoItsRunsRecordsAndNamesEachOne(string driver)
    {
        ArgumentNullException.ThrowIfNull(driver);

        var bash = driver.EndsWith(".sh", StringComparison.Ordinal);

        if (bash)
        {
            await SuiteEnvironment.RequireGitAsync();
        }

        var shell = bash ? Shells.GitBash : Shells.PowerShell;

        await Assert.That(shell).IsNotNull()
            .Because(bash
                ? "git is on the search path and no bin\\bash.exe was found beside it, so Git Bash's half of the gate cannot be run here"
                : "no pwsh.exe is on the search path, and every PowerShell driver runs under it");

        using var sandbox = await ScratchDirectory.CreateAsync("gate-driver-kept");

        var build = Directory.CreateDirectory(Path.Combine(sandbox.Path, "build")).FullName;
        var standIn = Directory.CreateDirectory(Path.Combine(sandbox.Path, bash ? "bin-bash" : "bin")).FullName;
        var kept = Path.Combine(sandbox.Path, ".work", "kept");
        var unique = Guid.NewGuid().ToString("N")[..8];
        var before = $"20261012T000000Z-1-before-{unique}";
        var during = $"20261012T000001Z-2-during-{unique}";
        var held = $"20261012T000002Z-3-held-{unique}";
        var marker = $"the stand-in run of {driver}, {unique}";

        foreach (var name in new[] { before, held })
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(RecordIn(kept, name))!);
            await File.WriteAllTextAsync(RecordIn(kept, name), $"the record of {name}");
        }

        await CopyAsync(Path.Combine(RepositoryLayout.Root.FullName, "build", driver), Path.Combine(build, driver));
        await WriteStandInsAsync(build);

        var keepsDuring = Path.GetDirectoryName(RecordIn(kept, during))!;

        if (bash)
        {
            // LF only: MSYS reads a carriage return as part of the last argument.
            await File.WriteAllTextAsync(
                Path.Combine(standIn, "dotnet"),
                "#!/usr/bin/env bash\n"
                + $"mkdir -p \"{keepsDuring.Replace('\\', '/')}\"\n"
                + $"printf '%s' 'the record of {during}' > \"{RecordIn(kept, during).Replace('\\', '/')}\"\n"
                + $"echo '{marker}'\n");
        }
        else
        {
            await File.WriteAllTextAsync(
                Path.Combine(standIn, "dotnet.cmd"),
                $"@mkdir \"{keepsDuring}\"\r\n"
                + $"@echo the record of {during}> \"{RecordIn(kept, during)}\"\r\n"
                + $"@echo {marker}\r\n");
        }

        var release = driver.Contains("Release", StringComparison.OrdinalIgnoreCase);
        var tag = "gate-arm";
        var runTag = release ? $"{tag}-1" : tag;
        var script = Path.Combine(build, driver);

        string[] arguments = (bash, release) switch
        {
            (false, false) => ["-NoProfile", "-NonInteractive", "-File", script, "-Tag", tag],
            (false, true) => ["-NoProfile", "-NonInteractive", "-File", script, "-Runs", "1", "-Prefix", tag],
            (true, false) => ["--noprofile", "--norc", script.Replace('\\', '/'), tag],
            (true, true) => ["--noprofile", "--norc", script.Replace('\\', '/'), "1", tag],
        };

        var environment = ChildEnvironment.Build(
        [
            new("PATH", standIn + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH")),
        ]);

        bool finished;
        string said;

        // The held folder's one file, open with no sharing for as long as the driver runs.
        await using (new FileStream(RecordIn(kept, held), FileMode.Open, FileAccess.Read, FileShare.None, 4096, FileOptions.Asynchronous))
        {
            using var scope = new JobObjectScope();
            var running = await scope.LaunchWithAsync(shell!, sandbox.Path, environment, arguments);

            finished = await running.WaitForExitAsync(TestDefaults.ProcessHang);
            said = await scope.SaidByAsync(running.Id);
        }

        await Assert.That(finished).IsTrue()
            .Because($"{driver} had not finished {TestDefaults.ProcessHang.TotalMinutes:F0} minutes after it started. It said: {said}");
        await Assert.That(said).Contains(Outcome(driver)).Because(said);
        await Assert.That(said).Contains(marker).Because(said);

        // Named from the driver's tree, as the driver names them.
        var records = Path.Combine(".work", "suite", $"{runTag}-kept");
        var log = await ReadSharedAsync(Path.Combine(sandbox.Path, ".work", "suite", $"{runTag}.log"));

        foreach (var (name, when) in new[] { (before, "kept before this run"), (during, "kept during this run") })
        {
            var copied = $"kept folder copied: {name}, {when}, to {Path.Combine(records, name)}";

            await Assert.That(said).Contains(copied).Because(said);
            await Assert.That(log).Contains(copied).Because(log);
            await Assert.That((await File.ReadAllTextAsync(RecordIn(Path.Combine(sandbox.Path, records), name))).Trim()).IsEqualTo($"the record of {name}");
            await Assert.That(File.Exists(RecordIn(kept, name))).IsTrue().Because("a kept folder is copied and stays where it was kept");
        }

        var notWhole = $"kept folder {held}, kept before this run, could not be copied whole to {Path.Combine(records, held)}: ";

        await Assert.That(said).Contains(notWhole).Because(said);
        await Assert.That(log).Contains(notWhole).Because(log);
    }

    /// <summary>
    /// A driver that only compared the snapshots before and after would call a machine clean that
    /// was not clean either time.
    /// </summary>
    [Test]
    [Arguments("Invoke-OrdinaryGate.ps1")]
    [Arguments("Invoke-ReleaseGate.ps1")]
    [Arguments("invoke-ordinary-gate.sh")]
    [Arguments("invoke-release-gate.sh")]
    public async Task ADriverRunsNothingWhenItsBeforeSnapshotFlagsWhatMustBeAbsentAndNamesTheRemoval(string driver)
    {
        ArgumentNullException.ThrowIfNull(driver);

        var bash = driver.EndsWith(".sh", StringComparison.Ordinal);

        if (bash)
        {
            await SuiteEnvironment.RequireGitAsync();
        }

        var shell = bash ? Shells.GitBash : Shells.PowerShell;

        await Assert.That(shell).IsNotNull()
            .Because(bash
                ? "git is on the search path and no bin\\bash.exe was found beside it, so Git Bash's half of the gate cannot be run here"
                : "no pwsh.exe is on the search path, and every PowerShell driver runs under it");

        using var sandbox = await ScratchDirectory.CreateAsync("gate-driver-refusal");

        var build = Directory.CreateDirectory(Path.Combine(sandbox.Path, "build")).FullName;
        var standIn = Directory.CreateDirectory(Path.Combine(sandbox.Path, bash ? "bin-bash" : "bin")).FullName;
        var packed = Path.Combine(sandbox.Path, "packed.txt");
        var ran = Path.Combine(sandbox.Path, "ran.txt");
        var lockLog = Path.Combine(sandbox.Path, "lock.txt");
        const string Flagged = "  browserai-test: PRESENT <<< MUST BE ABSENT (starts=\"C:\\left-behind\\current\\BrowserAI.exe\" --link \"%1\")";
        const string Removal = "  remove with: Remove-Item -LiteralPath 'HKCU:\\Software\\Classes\\browserai-test' -Recurse";

        await CopyAsync(Path.Combine(RepositoryLayout.Root.FullName, "build", driver), Path.Combine(build, driver));
        await WriteStandInsAsync(build);

        // The stand-ins: a lock that records its take and its release, a test pack that leaves a
        // file, and a snapshot that flags one reading with its removal line.
        await File.WriteAllTextAsync(
            Path.Combine(build, "InstallerLock.ps1"),
            "param([switch] $Take, [switch] $Release, [int] $HolderPid)\n"
            + $"if ($Take) {{ Add-Content -LiteralPath '{lockLog}' -Value 'take'; \"pid=$HolderPid created=0\" }}\n"
            + $"if ($Release) {{ Add-Content -LiteralPath '{lockLog}' -Value 'release' }}\n"
            + "exit 0\n");

        await File.WriteAllTextAsync(
            Path.Combine(build, "New-Release.ps1"),
            "param([switch] $TestPackOnly, [switch] $FromReleasePublish)\n"
            + $"Set-Content -LiteralPath '{packed}' -Value 'packed'\n"
            + "exit 0\n");

        await File.WriteAllTextAsync(
            Path.Combine(build, "Get-ClearanceSnapshot.ps1"),
            "param([string] $Tag)\n"
            + "$directory = Join-Path ([System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))) '.work' 'clearance'\n"
            + "$null = New-Item -ItemType Directory -Force -Path $directory\n"
            + $"Set-Content -LiteralPath (Join-Path $directory \"$Tag.txt\") -Value @('the same machine', '{Flagged.Replace("'", "''", StringComparison.Ordinal)}', '{Removal.Replace("'", "''", StringComparison.Ordinal)}')\n");

        if (bash)
        {
            await File.WriteAllTextAsync(Path.Combine(standIn, "dotnet"), "#!/usr/bin/env bash\n" + $"echo ran > \"{ran.Replace('\\', '/')}\"\n");
        }
        else
        {
            await File.WriteAllTextAsync(Path.Combine(standIn, "dotnet.cmd"), $"@echo ran> \"{ran}\"\r\n");
        }

        var release = driver.Contains("Release", StringComparison.OrdinalIgnoreCase);
        var tag = "gate-refusal";
        var script = Path.Combine(build, driver);

        string[] arguments = (bash, release) switch
        {
            (false, false) => ["-NoProfile", "-NonInteractive", "-File", script, "-Tag", tag],
            (false, true) => ["-NoProfile", "-NonInteractive", "-File", script, "-Runs", "1", "-Prefix", tag],
            (true, false) => ["--noprofile", "--norc", script.Replace('\\', '/'), tag],
            (true, true) => ["--noprofile", "--norc", script.Replace('\\', '/'), "1", tag],
        };

        var environment = ChildEnvironment.Build(
        [
            new("PATH", standIn + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH")),
        ]);

        using var scope = new JobObjectScope();
        var running = await scope.LaunchWithAsync(shell!, sandbox.Path, environment, arguments);

        var finished = await running.WaitForExitAsync(TestDefaults.ProcessHang);
        var said = await scope.SaidByAsync(running.Id);

        await Assert.That(finished).IsTrue().Because($"{driver} had not finished after {TestDefaults.ProcessHang.TotalMinutes:F0} minutes. It said: {said}");
        await Assert.That(said).Contains(Refusal(driver)).Because(said);
        await Assert.That(said).DoesNotContain(Outcome(driver)).Because(said);
        await Assert.That(said).Contains(Flagged).Because("the refusal names the reading that must be absent");
        await Assert.That(said).Contains(Removal).Because("the refusal names the command that removes it");
        await Assert.That(File.Exists(packed)).IsFalse().Because($"{driver} packed the test pack on a machine whose before snapshot flagged {Flagged.Trim()}. It said: {said}");
        await Assert.That(File.Exists(ran)).IsFalse().Because($"{driver} started the run on a machine whose before snapshot flagged {Flagged.Trim()}. It said: {said}");

        List<string> locked = File.Exists(lockLog) ? [.. (await File.ReadAllLinesAsync(lockLog)).Select(line => line.Trim())] : [];

        await Assert.That(locked).Contains("release").Because($"{driver} took the installer lock and never let it go; its lock record reads: {string.Join(", ", locked)}");
    }

    /// <summary>
    /// Like the test above, with the real clearance script over scratch registry keys, so that the
    /// driver's pattern is held to what the script really prints.
    /// </summary>
    /// <remarks>
    /// The script's other readings read this machine, so only the two lines of the PATH reading and
    /// the refusal are asserted.
    /// </remarks>
    [Test]
    [Arguments("Invoke-OrdinaryGate.ps1")]
    [Arguments("Invoke-ReleaseGate.ps1")]
    [Arguments("invoke-ordinary-gate.sh")]
    [Arguments("invoke-release-gate.sh")]
    public async Task ADriverRunsNothingWhileTheUserPathHoldsAnEntryUnderTheSuitesScratchFolder(string driver)
    {
        ArgumentNullException.ThrowIfNull(driver);

        var bash = driver.EndsWith(".sh", StringComparison.Ordinal);

        if (bash)
        {
            await SuiteEnvironment.RequireGitAsync();
        }

        var shell = bash ? Shells.GitBash : Shells.PowerShell;

        await Assert.That(shell).IsNotNull()
            .Because(bash
                ? "git is on the search path and no bin\\bash.exe was found beside it, so Git Bash's half of the gate cannot be run here"
                : "no pwsh.exe is on the search path, and every PowerShell driver runs under it");

        using var sandbox = await ScratchDirectory.CreateAsync("gate-driver-path");

        var build = Directory.CreateDirectory(Path.Combine(sandbox.Path, "build")).FullName;
        var standIn = Directory.CreateDirectory(Path.Combine(sandbox.Path, bash ? "bin-bash" : "bin")).FullName;
        var packed = Path.Combine(sandbox.Path, "packed.txt");
        var ran = Path.Combine(sandbox.Path, "ran.txt");
        var lockLog = Path.Combine(sandbox.Path, "lock.txt");
        var key = $@"Software\BrowserAI.Tests\GatePath-{Guid.NewGuid():N}";
        var classes = $@"Software\BrowserAI.Tests\GateClasses-{Guid.NewGuid():N}";
        var leftover = Path.Combine(ScratchRoot.ProfileScratchAsComposed, $"real-scheduler-disabled-{Guid.NewGuid():N}", "current");
        var flag = $"{SuiteCoverageTests.UserPathScratchLabel}{leftover} <<< MUST BE ABSENT";
        var removal = SuiteCoverageTests.UserPathRemoval(key, leftover);

        await CopyAsync(Path.Combine(RepositoryLayout.Root.FullName, "build", driver), Path.Combine(build, driver));
        await CopyAsync(Path.Combine(RepositoryLayout.Root.FullName, "build", "Get-ClearanceSnapshot.ps1"), Path.Combine(build, "Clearance-Of-This-Tree.ps1"));
        await CopyAsync(Path.Combine(RepositoryLayout.Root.FullName, "build", "Get-ScratchProcesses.ps1"), Path.Combine(build, "Get-ScratchProcesses.ps1"));
        await WriteStandInsAsync(build);

        // The lock and the test pack as in the test above, and the real snapshot script over the
        // scratch keys.
        await File.WriteAllTextAsync(
            Path.Combine(build, "InstallerLock.ps1"),
            "param([switch] $Take, [switch] $Release, [int] $HolderPid)\n"
            + $"if ($Take) {{ Add-Content -LiteralPath '{lockLog}' -Value 'take'; \"pid=$HolderPid created=0\" }}\n"
            + $"if ($Release) {{ Add-Content -LiteralPath '{lockLog}' -Value 'release' }}\n"
            + "exit 0\n");

        await File.WriteAllTextAsync(
            Path.Combine(build, "New-Release.ps1"),
            "param([switch] $TestPackOnly, [switch] $FromReleasePublish)\n"
            + $"Set-Content -LiteralPath '{packed}' -Value 'packed'\n"
            + "exit 0\n");

        await File.WriteAllTextAsync(
            Path.Combine(build, "Get-ClearanceSnapshot.ps1"),
            "param([string] $Tag)\n"
            + $"& (Join-Path $PSScriptRoot 'Clearance-Of-This-Tree.ps1') -Tag $Tag -EnvironmentKey '{key}' -ClassesKey '{classes}' -DataRoot '{Path.Combine(sandbox.Path, "data").Replace("'", "''", StringComparison.Ordinal)}'\n");

        if (bash)
        {
            await File.WriteAllTextAsync(Path.Combine(standIn, "dotnet"), "#!/usr/bin/env bash\n" + $"echo ran > \"{ran.Replace('\\', '/')}\"\n");
        }
        else
        {
            await File.WriteAllTextAsync(Path.Combine(standIn, "dotnet.cmd"), $"@echo ran> \"{ran}\"\r\n");
        }

        var release = driver.Contains("Release", StringComparison.OrdinalIgnoreCase);
        var tag = "gate-path";
        var script = Path.Combine(build, driver);

        string[] arguments = (bash, release) switch
        {
            (false, false) => ["-NoProfile", "-NonInteractive", "-File", script, "-Tag", tag],
            (false, true) => ["-NoProfile", "-NonInteractive", "-File", script, "-Runs", "1", "-Prefix", tag],
            (true, false) => ["--noprofile", "--norc", script.Replace('\\', '/'), tag],
            (true, true) => ["--noprofile", "--norc", script.Replace('\\', '/'), "1", tag],
        };

        var environment = ChildEnvironment.Build(
        [
            new("PATH", standIn + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH")),
        ]);

        bool finished;
        string said;

        try
        {
            using (var path = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(key, writable: true))
            {
                path.SetValue("Path", string.Join(';', @"%USERPROFILE%\go\bin", leftover, @"C:\Tools"), Microsoft.Win32.RegistryValueKind.ExpandString);
            }

            using var scope = new JobObjectScope();
            var running = await scope.LaunchWithAsync(shell!, sandbox.Path, environment, arguments);

            finished = await running.WaitForExitAsync(TestDefaults.ProcessHang);
            said = await scope.SaidByAsync(running.Id);
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
        }

        await Assert.That(finished).IsTrue().Because($"{driver} had not finished after {TestDefaults.ProcessHang.TotalMinutes:F0} minutes. It said: {said}");
        await Assert.That(said).Contains(flag).Because($"the refusal names the PATH entry that must be absent. It said: {said}");
        await Assert.That(said).Contains(removal).Because($"the refusal names the command that removes it. It said: {said}");
        await Assert.That(said).Contains(Refusal(driver)).Because(said);
        await Assert.That(said).DoesNotContain(Outcome(driver)).Because(said);
        await Assert.That(File.Exists(packed)).IsFalse().Because($"{driver} packed the test pack while the user PATH held {leftover}. It said: {said}");
        await Assert.That(File.Exists(ran)).IsFalse().Because($"{driver} started the run while the user PATH held {leftover}. It said: {said}");

        List<string> locked = File.Exists(lockLog) ? [.. (await File.ReadAllLinesAsync(lockLog)).Select(line => line.Trim())] : [];

        await Assert.That(locked).Contains("release").Because($"{driver} took the installer lock and never let it go; its lock record reads: {string.Join(", ", locked)}");
    }

    /// <summary>The line a driver ends with when its before snapshot is not clean.</summary>
    private static string Refusal(string driver) => driver switch
    {
        "Invoke-OrdinaryGate.ps1" => "ORDINARY-PS-REFUSED-ON-CLEARANCE",
        "Invoke-ReleaseGate.ps1" => "RELEASE-PS-REFUSED-ON-CLEARANCE",
        "invoke-ordinary-gate.sh" => "ORDINARY-BASH-REFUSED-ON-CLEARANCE",
        _ => "RELEASE-BASH-REFUSED-ON-CLEARANCE",
    };

    /// <summary>The one file in a kept folder here: its session's record.</summary>
    private static string RecordIn(string kept, string name) => Path.Combine(kept, name, "a-session", "browserai.data");

    /// <summary>The line a driver ends a clean gate with.</summary>
    private static string Outcome(string driver) => driver switch
    {
        "Invoke-OrdinaryGate.ps1" => "ORDINARY-PS-DONE",
        "Invoke-ReleaseGate.ps1" => "RELEASE-PS-DONE",
        "invoke-ordinary-gate.sh" => "ORDINARY-BASH-DONE",
        _ => "RELEASE-BASH-DONE",
    };

    /// <summary>A process's pid and creation time, as the probe wrote them.</summary>
    private static (int Pid, long Created) Identity(string line)
    {
        var parts = line.Trim().Split(' ');

        return (int.Parse(parts[0], CultureInfo.InvariantCulture), long.Parse(parts[1], CultureInfo.InvariantCulture));
    }

    /// <summary>Copies one file, asynchronously at both ends.</summary>
    private static async Task CopyAsync(string source, string destination)
    {
        await using var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        await using var to = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous);

        await from.CopyToAsync(to);
    }

    /// <summary>Reads a file that another process may still hold.</summary>
    private static async Task<string> ReadSharedAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
        using var reader = new StreamReader(stream);

        return await reader.ReadToEndAsync();
    }

    /// <summary>
    /// Stand-ins for the three scripts a driver calls, which answer as they do in a clean gate. The
    /// real lock is held by the suite itself while it runs, the real test pack needs a publish, and
    /// the real snapshot reads the machine.
    /// </summary>
    private static async Task WriteStandInsAsync(string build)
    {
        await File.WriteAllTextAsync(
            Path.Combine(build, "InstallerLock.ps1"),
            "param([switch] $Take, [switch] $Release, [int] $HolderPid)\n"
            + "if ($Take) { \"pid=$HolderPid created=0\" }\n"
            + "exit 0\n");

        await File.WriteAllTextAsync(
            Path.Combine(build, "New-Release.ps1"),
            "param([switch] $TestPackOnly, [switch] $FromReleasePublish)\nexit 0\n");

        await File.WriteAllTextAsync(
            Path.Combine(build, "Get-ClearanceSnapshot.ps1"),
            "param([string] $Tag)\n"
            + "$directory = Join-Path ([System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))) '.work' 'clearance'\n"
            + "$null = New-Item -ItemType Directory -Force -Path $directory\n"
            + "Set-Content -LiteralPath (Join-Path $directory \"$Tag.txt\") -Value 'the same machine'\n");
    }
}
