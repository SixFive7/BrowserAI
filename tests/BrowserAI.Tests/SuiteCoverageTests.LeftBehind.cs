// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Security.AccessControl;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// What a test host that is ended in the middle of a real-installer arm leaves on the machine
/// and the clearance names: a process of the scratch install, and the suite's own Start Menu
/// shortcut.
/// </summary>
/// <remarks>
/// <b>Added 2026-12-25</b>, when an arm that installs the test pack and starts its background
/// through the real Task Scheduler was written: a run ended part of the way left both, and the
/// clearance printed neither.
/// </remarks>
internal sealed partial class SuiteCoverageTests
{
    /// <summary>
    /// The clearance snapshot names a process that runs from the suite's scratch folder, by its
    /// pid, its creation time and its path, with a line that ends that process and no other.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The Task Scheduler starts the background of a scratch install</b>, so it is in no job
    /// of the suite and outlives a test host that is ended, with the node and the browser it
    /// started. The process planted here is a copy of <c>cmd.exe</c> in this arm's own scratch,
    /// which lies under the folder the reading is about.
    /// </para>
    /// <para>
    /// <b>The printed line is run three times</b>: with a creation time that is not the
    /// process's and with a path that is not, which end nothing, as a pid Windows has given to
    /// another process must not be ended; and as it was printed, which ends the process. The
    /// snapshot after that is the positive control for the first. Other arms run processes from
    /// the scratch folder at the same moment, so what is held is about this arm's pid.
    /// </para>
    /// <para>
    /// <b>Watched red 2026-12-25</b> against the script without the reading.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheClearanceNamesAProcessLeftRunningFromTheScratchFolder()
    {
        using var folder = await ScratchDirectory.CreateUnderProfileAsync("clearance-process");
        using var scope = new JobObjectScope();

        var (planted, image) = await PlantedProcess.StartInAsync(scope, folder.Path, folder.Path);
        var createdFileTime = ProcessIdentity.CreationTimeOf(planted.Id);

        var lines = await SnapshotAsync("suite-process");
        var at = lines.FindIndex(line => line.StartsWith($"  pid {planted.Id.ToString(CultureInfo.InvariantCulture)} ", StringComparison.Ordinal));

        await Assert.That(at).IsGreaterThan(0).Because(string.Join("\n", lines));
        await Assert.That(lines[at]).IsEqualTo($"  pid {planted.Id} created {DateTime.FromFileTimeUtc(createdFileTime):o} {image} <<< MUST BE ABSENT");

        const string Prefix = "  remove with: ";

        await Assert.That(lines[at + 1]).StartsWith(Prefix);

        var removal = lines[at + 1][Prefix.Length..];
        var created = createdFileTime.ToString(CultureInfo.InvariantCulture);

        await Assert.That(removal).Contains(created).And.Contains(image);

        await RunTheLineAsync(removal.Replace(created, (createdFileTime + 1).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
        await RunTheLineAsync(removal.Replace(image, image + ".other", StringComparison.Ordinal));

        await Assert.That(scope.ProcessIds()).Contains(planted.Id).Because("the line ends a pid only while its creation time and its path are the ones printed");

        await RunTheLineAsync(removal);

        // The process object leaves its job a moment after it is signalled, so it is waited for.
        await BackgroundServerRig.WaitUntilAsync(() => planted.HasExited && !scope.ProcessIds().Contains(planted.Id), "the printed line ended nothing");

        var after = await SnapshotAsync("suite-process-gone");

        await Assert.That(after.Any(line => line.Contains(image, StringComparison.OrdinalIgnoreCase))).IsFalse();
    }

    /// <summary>
    /// The clearance snapshot names a process of the scratch folder that was created suspended
    /// and never ran, and the line it prints ends that one as well.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A process like this has its path in no place WMI or <c>Get-Process</c> looks</b>: both
    /// read it out of the process's own memory, which nothing has filled in before its first
    /// thread runs. The reading took its list from WMI, so it said <c>none</c> beside such a
    /// process, which holds its image, and so the folder it stands in, for as long as it is
    /// there.
    /// </para>
    /// <para>
    /// <b>Watched red 2026-12-26</b> against that reading.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheClearanceNamesAProcessLeftSuspendedInTheScratchFolder()
    {
        using var folder = await ScratchDirectory.CreateUnderProfileAsync("clearance-suspended");
        using var scope = new JobObjectScope();

        var (planted, image) = await PlantedProcess.CreateSuspendedInAsync(scope, folder.Path);
        var created = DateTime.FromFileTimeUtc(ProcessIdentity.CreationTimeOf(planted));

        var lines = await SnapshotAsync("suite-suspended");
        var at = lines.IndexOf($"  pid {planted.ToString(CultureInfo.InvariantCulture)} created {created:o} {image} <<< MUST BE ABSENT");

        await Assert.That(at).IsGreaterThan(0).Because(string.Join("\n", lines));

        const string Prefix = "  remove with: ";

        await Assert.That(lines[at + 1]).StartsWith(Prefix);
        await RunTheLineAsync(lines[at + 1][Prefix.Length..]);
        await BackgroundServerRig.WaitUntilAsync(() => !scope.ProcessIds().Contains(planted), "the printed line did not end the suspended process");
    }

    /// <summary>
    /// A reading that says whether something is left behind and cannot be taken is flagged the
    /// way a leftover is, so that a driver starts nothing on it, and none of them says it is
    /// clean.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The four drivers look for two marks and for nothing else</b>, the one on a reading
    /// that must be absent and the line that removes it, so a reading that failed counted as
    /// clean: some printed <c>UNREADABLE</c>, which no driver looks for, and others printed the
    /// word a clean one prints, because an error a cmdlet only reports stops nothing and a
    /// registry read that throws leaves its variable empty.
    /// </para>
    /// <para>
    /// <b>The keys and the folder are ones this user may not read</b>, so those failures are
    /// Windows' own. The scheduler, the process listing and the two paths beside them are the
    /// machine's, so a caller's function stands in for the cmdlet and for the script and
    /// throws. The snapshot is a copy of this tree's, so what it writes stays in the scratch
    /// folder. The same copy without a fault is the control: none of its readings is flagged as
    /// unread.
    /// </para>
    /// <para>
    /// <b>The one reading this cannot make fail is the test pack's uninstall entry</b>, whose
    /// key is the machine's, so the script's text is held as well: every mark stands inside
    /// <c>Read-WhatMustBeAbsent</c>, which is what flags a failure.
    /// </para>
    /// <para>
    /// <b>Watched red 2026-12-26</b> against the script as it stood.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AReadingOfWhatMustBeAbsentThatFailsIsFlagged()
    {
        const string Mark = "  UNREADABLE <<< MUST BE ABSENT, and this reading failed: ";
        const string StandInSays = "the stand-in does not answer";

        using var sandbox = await ScratchDirectory.CreateAsync("clearance-unread");

        var key = $@"Software\BrowserAI.Tests\ClearanceUnread-{Guid.NewGuid():N}";
        var build = Directory.CreateDirectory(Path.Combine(sandbox.Path, "build")).FullName;
        var hosts = Directory.CreateDirectory(Path.Combine(sandbox.Path, ".work", "clearance", "test-hosts")).FullName;
        var toolLists = Directory.CreateDirectory(Path.Combine(sandbox.Path, "data", "tool-lists")).FullName;
        var script = Path.Combine(RepositoryLayout.Root.FullName, "build", "Get-ClearanceSnapshot.ps1");

        await TestFiles.CopyAsync(script, Path.Combine(build, "Get-ClearanceSnapshot.ps1"), overwrite: false);
        await File.WriteAllTextAsync(Path.Combine(hosts, "1-1"), string.Empty);
        await File.WriteAllTextAsync(Path.Combine(build, "Get-ScratchProcesses.ps1"), "if ($env:UNREAD) { throw 'the stand-in does not answer' }\n'  none'\n");
        await File.WriteAllTextAsync(
            Path.Combine(build, "Run.ps1"),
            """
            param([string] $Tag, [string] $Key, [string] $DataRoot)
            if ($env:UNREAD) {
                function New-Object {
                    if ($args -contains 'Schedule.Service') { throw 'the stand-in does not answer' }
                    Microsoft.PowerShell.Utility\New-Object @args
                }
                function Test-Path {
                    if ("$args" -match 'velopack_BrowserAI|\(suite\)') { throw 'the stand-in does not answer' }
                    Microsoft.PowerShell.Management\Test-Path @args
                }
            }
            & (Join-Path $PSScriptRoot 'Get-ClearanceSnapshot.ps1') -Tag $Tag -ClassesKey "$Key\Classes" -EnvironmentKey "$Key\Environment" -DataRoot $DataRoot
            """);

        async Task<string[]> readAsync(string tag, string? unread)
        {
            var run = await ChildRunner.RunAsync(
                "pwsh",
                ["-NoProfile", "-NonInteractive", "-File", Path.Combine(build, "Run.ps1"), tag, key, Path.Combine(sandbox.Path, "data")],
                sandbox.Path,
                TestDefaults.ProcessHang,
                new Dictionary<string, string?> { ["UNREAD"] = unread });

            await Assert.That(run.Exited).IsTrue();

            return await File.ReadAllLinesAsync(Path.Combine(sandbox.Path, ".work", "clearance", $"{tag}.txt"));
        }

        string[] clean;
        string[] unread;

        try
        {
            using (Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{key}\Environment", writable: true))
            {
            }

            clean = await readAsync("clean", null);

            using var environment = RegistryDenial.Apply($@"{key}\Environment");
            using var activator = RegistryDenial.Apply($@"{key}\Classes\AppUserModelId\velopack.{ReleaseLayout.TestPackId}");
            using var scheme = RegistryDenial.Apply($@"{key}\Classes\browserai-test");
            using var records = DirectoryDenial.Apply(toolLists, FileSystemRights.ListDirectory, InheritanceFlags.None, PropagationFlags.None);

            unread = await readAsync("unread", "1");
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
        }

        await Assert.That(clean.Where(line => line.Contains("UNREADABLE <<<", StringComparison.Ordinal))).IsEmpty();

        // Each heading is followed by its reading's lines, up to the next line that is not indented.
        string underHeading(string heading) =>
            string.Join("\n", unread.SkipWhile(line => !line.StartsWith(heading, StringComparison.Ordinal)).Skip(1).TakeWhile(line => line is [' ', ..]));

        var said = string.Join("\n", unread);

        await Assert.That(underHeading($@"--- HKCU\{key}\Environment Path")).StartsWith(Mark).Because(said);
        await Assert.That(underHeading("--- Task Scheduler root folder")).IsEqualTo(Mark + StandInSays).Because(said);
        await Assert.That(underHeading("--- processes running from")).IsEqualTo(Mark + StandInSays).Because(said);
        await Assert.That(underHeading($@"--- HKCU\{key}\Classes, the toasts' activator")).Contains(Mark).Because(said);
        await Assert.That(underHeading($@"--- HKCU\{key}\Classes, the folder links' scheme")).Contains(Mark).Because(said);
        await Assert.That(underHeading("--- the data root's tool-lists")).StartsWith(Mark).Because(said);

        // The staging folder and the suite's shortcut, which stand under no heading of their own.
        await Assert.That(unread.Count(line => line == Mark + StandInSays)).IsEqualTo(4).Because(said);

        // Every mark in the script's code stands in a reading that flags its own failure.
        var opened = string.Empty;

        foreach (var line in await File.ReadAllLinesAsync(script))
        {
            if (line.Length > 0 && !char.IsWhiteSpace(line[0]) && line[0] is not '#' and not '}')
            {
                opened = line;
            }
            else if (line.Contains("<<< MUST BE ABSENT", StringComparison.Ordinal))
            {
                await Assert.That(opened).Contains("Read-WhatMustBeAbsent").Because(line);
            }
        }
    }

    /// <summary>
    /// The clearance snapshot names the suite's own Start Menu shortcut left behind, and says it
    /// is absent once it has gone, while the maintainer's own keeps its reading.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Driven against a scratch Start Menu</b>, through the <c>APPDATA</c> of the script's own
    /// process, which is where the script looks for both shortcuts. The name is composed from
    /// the title <c>build/New-Release.ps1</c> gives the test pack, so a new title there fails
    /// here.
    /// </para>
    /// <para>
    /// <b>Watched red 2026-12-25</b> against the script that read <c>BrowserAI.lnk</c> alone.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheClearanceNamesTheSuitesOwnShortcutLeftBehind()
    {
        using var roaming = await ScratchDirectory.CreateAsync("clearance-shortcut");

        var programs = Directory.CreateDirectory(Path.Combine(roaming.Path, "Microsoft", "Windows", "Start Menu", "Programs")).FullName;
        var suites = Path.Combine(programs, $"{ReleaseLayout.TestPackTitle}.lnk");
        var environment = new Dictionary<string, string?> { ["APPDATA"] = roaming.Path };
        var label = $"StartMenu {ReleaseLayout.TestPackTitle}.lnk: ";

        await File.WriteAllTextAsync(Path.Combine(programs, "BrowserAI.lnk"), "the maintainer's own");
        await File.WriteAllTextAsync(suites, "the suite's");

        var left = await SnapshotAsync("suite-shortcut", environment);
        var at = left.FindIndex(line => line.StartsWith(label, StringComparison.Ordinal));

        await Assert.That(at).IsGreaterThan(0).Because(string.Join("\n", left));
        await Assert.That(left[at]).IsEqualTo($"{label}PRESENT <<< MUST BE ABSENT");
        await Assert.That(left[at + 1]).IsEqualTo($"  remove with: Remove-Item -LiteralPath '{suites}'");

        File.Delete(suites);

        var gone = await SnapshotAsync("suite-shortcut-gone", environment);

        await Assert.That(gone).Contains($"{label}ABSENT");

        // The maintainer's own is read as before, in both, and is flagged in neither.
        const string Own = "StartMenu BrowserAI.lnk PRESENT ";

        await Assert.That(left.Single(line => line.StartsWith(Own, StringComparison.Ordinal))).IsEqualTo(gone.Single(line => line.StartsWith(Own, StringComparison.Ordinal)));
    }

    /// <summary>Runs the clearance script and returns the whole snapshot.</summary>
    /// <param name="name">What the snapshot's tag begins with.</param>
    /// <param name="environment">Variables set in the script's own block, or <see langword="null"/>.</param>
    /// <returns>The lines.</returns>
    private static async Task<List<string>> SnapshotAsync(string name, IReadOnlyDictionary<string, string?>? environment = null)
    {
        var tag = $"{name}-{Guid.NewGuid():N}";
        var snapshot = Path.Combine(RepositoryLayout.Root.FullName, ".work", "clearance", $"{tag}.txt");

        await RunTheClearanceScriptAsync(["-Tag", tag], environment);

        try
        {
            return [.. await File.ReadAllLinesAsync(snapshot)];
        }
        finally
        {
            File.Delete(snapshot);
        }
    }

    /// <summary>Runs one line the snapshot printed, the way a person pastes it.</summary>
    /// <param name="line">The line, after its <c>remove with:</c>.</param>
    /// <returns>The run.</returns>
    private static async Task RunTheLineAsync(string line)
    {
        var run = await ChildRunner.RunAsync("pwsh", ["-NoProfile", "-NonInteractive", "-Command", line], RepositoryLayout.Root.FullName, TestDefaults.ProcessHang);

        await Assert.That(run.Exited).IsTrue();
        await Assert.That(run.StandardError.Trim()).IsEmpty();
    }
}
