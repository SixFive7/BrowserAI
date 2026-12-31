// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Interop;
using BrowserAI.Protocol;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The gate drivers under <c>build/</c>: each finishes while a child its run left behind still
/// holds the run's output, copies every kept folder to its run's records, runs nothing on a reading
/// of the PC that flags something or was not made, and ends red when its run failed. A release half
/// writes down which of its runs were green.
/// </summary>
/// <remarks>
/// <para>
/// A driver hands the run a file and waits for the run's own process. A pipe ends only when every
/// process that holds its write end has closed it, so with a pipe a frozen grandchild would keep
/// the driver waiting, with nothing in any log to say why.
/// </para>
/// <para>
/// Each case starts the real driver in a process of its own: a driver gives its own process id to the
/// installer lock, sets variables for the run it starts, and has to end while a child is still there.
/// What the driver calls is played inside that same process, see <see cref="GateTree"/>.
/// </para>
/// </remarks>
internal sealed class GateDriverTests
{
    /// <summary>The test probe, which plays the run.</summary>
    private static readonly string ProbePath = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");

    /// <summary>What the summary of a run of three tests says when all of them passed.</summary>
    private const string GreenSummary = "Test run summary: Passed!\n  total: 3\n  failed: 0\n  succeeded: 3\n  skipped: 0\n";

    /// <summary>
    /// The stand-in <c>dotnet</c> is the test probe. It starts a process that inherits its standard
    /// output and holds it for twice <see cref="TestDefaults.ProcessHang"/>, and exits. The wait
    /// for the driver is one such hang detector, so a driver that waits for the end of a pipe
    /// fails.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    [Arguments("Invoke-OrdinaryGate.ps1")]
    [Arguments("Invoke-ReleaseGate.ps1")]
    [Arguments("invoke-ordinary-gate.sh")]
    [Arguments("invoke-release-gate.sh")]
    public async Task ADriverFinishesWhileAChildItsRunLeftBehindStillHoldsTheRunsOutput(string driver)
    {
        using var tree = await GateTree.CreateAsync(driver, "gate-driver");

        var document = tree.PathOf("document.txt");
        var holderReport = tree.PathOf("holder.txt");
        var marker = $"the stand-in run of {driver}, {Guid.NewGuid():N}";
        var hold = (TestDefaults.ProcessHang * 2).TotalSeconds.ToString("F0", CultureInfo.InvariantCulture);

        await File.WriteAllTextAsync(document, marker + "\n" + GreenSummary);

        var (finished, _, said) = await tree.RunAsync(
            [$"{tree.Quoted(ProbePath)} output-holder {tree.Quoted(document)} {hold} {tree.Quoted(holderReport)}"]);

        var holder = File.Exists(holderReport) ? await File.ReadAllTextAsync(holderReport) : null;

        await Assert.That(holder).IsNotNull()
            .Because($"the stand-in dotnet never wrote '{holderReport}', so the run this arm is about did not happen. The driver said: {said}");

        var (pid, created) = Identity(holder!);

        await Assert.That(finished).IsTrue()
            .Because($"{driver} had not finished {TestDefaults.ProcessHang.TotalMinutes:F0} minutes after it started, while process {pid} its run left behind held the run's output; a driver that waits for the end of a pipe waits for that process. It said: {said}");

        // The holder is still alive after the driver finished, or this proves nothing.
        await Assert.That(ProcessLiveness.IsAlive(pid, created)).IsTrue()
            .Because($"the holder, pid {pid}, had already gone when {driver} finished, so nothing held the run's output");

        await Assert.That(said).Contains(tree.Outcome);
        await Assert.That(said).Contains(marker).Because("a driver copies what its run writes into its own output as the run goes");

        await Assert.That(File.Exists(tree.RunLog)).IsTrue().Because($"{driver} keeps each run's output in .work/suite/{tree.RunTag}.log");

        var log = await TestFiles.ReadSharedAsync(tree.RunLog);

        await Assert.That(log).Contains(marker);
        await Assert.That(log).Contains(GateTree.CoverageOfThisRun);

        // What was slow in a green run is in the driver's own output, because nobody opens the log of one.
        foreach (var row in GateTree.WhatWasSlow)
        {
            await Assert.That(said.ReplaceLineEndings("\n")).Contains(row + "\n").Because(said);
        }

        // A run that kept nothing says so: this tree has no .work\kept.
        await Assert.That(said).Contains(@"kept folders: none under .work\kept").Because(said);

        // What the driver adds to the run's log and does after the run, it also does while the holder is there.
        await Assert.That(log).Contains(@"kept folders: none under .work\kept").Because($"{driver} adds this to the run's log after the run. It said: {said}");
        await Assert.That(said).Contains("clearance clean ===").Because($"{driver} compares the clearance after the run. It said: {said}");

        await Assert.That(await tree.GreenRunsAsync()).IsEqualTo(tree.OneGreenRun("total 3 failed 0 skipped 0")).Because(said);
    }

    /// <summary>
    /// A run of a release counts for the files that lie in <c>Releases</c>, so without a package it counts for nothing, and
    /// the driver says so.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    [Arguments("Invoke-ReleaseGate.ps1")]
    [Arguments("invoke-release-gate.sh")]
    public async Task AGreenRunWithoutAPackageDoesNotCountForTheRelease(string driver)
    {
        using var tree = await GateTree.CreateAsync(driver, "gate-driver-no-package");

        tree.HasPackage = false;

        await File.WriteAllTextAsync(tree.PathOf("document.txt"), GreenSummary);

        var (_, exit, said) = await tree.RunAsync([$"{(tree.Bash ? "cat" : "type")} {tree.Quoted(tree.PathOf("document.txt"))}"]);

        await Assert.That(exit).IsEqualTo(0).Because(said);
        await Assert.That(said).Contains($"run {tree.RunTag} does not count for the release: ").Because(said);
        await Assert.That(await tree.GreenRunsAsync()).IsEmpty().Because(said);
    }

    /// <summary>
    /// The push counts the lines of the record, so a green run that could not be written down ends the release half red, and
    /// no other run is started.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    [Arguments("Invoke-ReleaseGate.ps1")]
    [Arguments("invoke-release-gate.sh")]
    public async Task AReleaseHalfStopsWhenAGreenRunCouldNotBeWrittenDown(string driver)
    {
        using var tree = await GateTree.CreateAsync(driver, "gate-driver-record");

        tree.Runs = 2;

        var record = tree.PathOf(".work", "suite", "release-runs.txt");

        _ = Directory.CreateDirectory(Path.GetDirectoryName(record)!);
        await File.WriteAllTextAsync(tree.PathOf("document.txt"), GreenSummary);

        int? exit;
        string said;

        await using (new FileStream(record, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 4096, FileOptions.Asynchronous))
        {
            (_, exit, said) = await tree.RunAsync([$"{(tree.Bash ? "cat" : "type")} {tree.Quoted(tree.PathOf("document.txt"))}"]);
        }

        var events = await tree.EventsAsync();

        await Assert.That(exit).IsEqualTo(1).Because(said);
        await Assert.That(said).Contains(tree.ErrorStop).Because(said);
        await Assert.That(said).DoesNotContain(tree.Outcome).Because(said);
        await Assert.That(events.Count(entry => entry.StartsWith("run ", StringComparison.Ordinal))).IsEqualTo(1).Because(string.Join(", ", events));
        await Assert.That(events[^1]).IsEqualTo("release");
        await Assert.That(await tree.GreenRunsAsync()).IsEmpty();
    }

    /// <summary>
    /// The push counts whole lines, so a green run stands on a line of its own also behind one that was never finished,
    /// and a finished line gets no empty one behind it. A run that could not keep the times of its tests names no file.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    [Arguments("Invoke-ReleaseGate.ps1")]
    [Arguments("invoke-release-gate.sh")]
    public async Task AGreenRunStandsOnALineOfItsOwnBehindOneThatWasNeverFinished(string driver)
    {
        const string Unfinished = "0123456789abcdef PowerShell broken-off";

        using var tree = await GateTree.CreateAsync(driver, "gate-driver-unfinished");

        tree.Runs = 2;

        var record = tree.PathOf(".work", "suite", "release-runs.txt");

        _ = Directory.CreateDirectory(Path.GetDirectoryName(record)!);
        await File.WriteAllTextAsync(record, Unfinished);
        await File.WriteAllTextAsync(tree.PathOf("document.txt"), GreenSummary);

        tree.Coverage = tree.Coverage!.Replace(GateTree.TimesKept + "\n", string.Empty, StringComparison.Ordinal);

        var (_, exit, said) = await tree.RunAsync([$"{(tree.Bash ? "cat" : "type")} {tree.Quoted(tree.PathOf("document.txt"))}"]);
        var first = tree.OneGreenRun("total 3 failed 0 skipped 0", keptItsTimes: false);
        var second = first.Replace(tree.RunTag, $"{tree.Prefix}-2", StringComparison.Ordinal);

        await Assert.That(exit).IsEqualTo(0).Because(said);
        await Assert.That(await tree.GreenRunsAsync()).IsEqualTo($"{Unfinished} | {first} | {second}").Because(said);
    }

    /// <summary>
    /// A driver copies every folder under <c>.work\kept</c> to its run's records and names each
    /// one, in its own output and in the run's log, with whether this run kept it. A folder it
    /// could not copy whole is named too.
    /// </summary>
    /// <remarks>
    /// Three folders: one kept before the driver started, one that the stand-in run keeps, and one
    /// whose only file this test holds open without sharing, so that its copy fails. The run ends with
    /// an exit code other than zero although its summary is green, as the suite does when a session hook
    /// refuses the run, so a release half does not count it.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    [Arguments("Invoke-OrdinaryGate.ps1")]
    [Arguments("Invoke-ReleaseGate.ps1")]
    [Arguments("invoke-ordinary-gate.sh")]
    [Arguments("invoke-release-gate.sh")]
    public async Task ADriverCopiesEveryKeptFolderIntoItsRunsRecordsAndNamesEachOne(string driver)
    {
        using var tree = await GateTree.CreateAsync(driver, "gate-driver-kept");

        var kept = tree.PathOf(".work", "kept");
        var document = tree.PathOf("document.txt");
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

        await File.WriteAllTextAsync(document, marker + "\n" + GreenSummary);

        var record = tree.Quoted(RecordIn(kept, during));
        var folder = tree.Quoted(Path.GetDirectoryName(RecordIn(kept, during))!);

        string[] run = tree.Bash
            ? [$"mkdir -p {folder}", $"echo 'the record of {during}' > {record}", $"cat {tree.Quoted(document)}", "return 2"]
            : [$"mkdir {folder}", $"echo the record of {during}> {record}", $"type {tree.Quoted(document)}", "exit /b 2"];

        bool finished;
        string said;

        // The held folder's one file, open with no sharing for as long as the driver runs.
        await using (new FileStream(RecordIn(kept, held), FileMode.Open, FileAccess.Read, FileShare.None, 4096, FileOptions.Asynchronous))
        {
            (finished, _, said) = await tree.RunAsync(run);
        }

        await Assert.That(finished).IsTrue()
            .Because($"{driver} had not finished {TestDefaults.ProcessHang.TotalMinutes:F0} minutes after it started. It said: {said}");
        await Assert.That(said).Contains($"=== {(tree.Release ? "RELEASE" : "ORDINARY")} RUN {tree.RunTag} FAILED: dotnet test ended with exit code 2 ===").Because(said);
        await Assert.That(said).Contains(marker).Because(said);

        // Named from the driver's tree, as the driver names them.
        var records = Path.Combine(".work", "suite", $"{tree.RunTag}-kept");
        var log = await TestFiles.ReadSharedAsync(tree.RunLog);

        foreach (var (name, when) in new[] { (before, "kept before this run"), (during, "kept during this run") })
        {
            var copied = $"kept folder copied: {name}, {when}, to {Path.Combine(records, name)}";

            await Assert.That(said).Contains(copied).Because(said);
            await Assert.That(log).Contains(copied).Because(log);
            await Assert.That((await File.ReadAllTextAsync(RecordIn(tree.PathOf(records), name))).Trim()).IsEqualTo($"the record of {name}");
            await Assert.That(File.Exists(RecordIn(kept, name))).IsTrue().Because("a kept folder is copied and stays where it was kept");
        }

        var notWhole = $"kept folder {held}, kept before this run, could not be copied whole to {Path.Combine(records, held)}: ";

        await Assert.That(said).Contains(notWhole).Because(said);
        await Assert.That(log).Contains(notWhole).Because(log);

        await Assert.That(await tree.GreenRunsAsync()).IsEmpty().Because($"the run ended with exit code 2. The driver said: {said}");
    }

    /// <summary>
    /// A driver that only compared the snapshots before and after would call a machine clean that
    /// was not clean either time.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    [Arguments("Invoke-OrdinaryGate.ps1")]
    [Arguments("Invoke-ReleaseGate.ps1")]
    [Arguments("invoke-ordinary-gate.sh")]
    [Arguments("invoke-release-gate.sh")]
    public async Task ADriverRunsNothingWhenItsBeforeSnapshotFlagsWhatMustBeAbsentAndNamesTheRemoval(string driver)
    {
        const string Flagged = "  browserai-test: PRESENT <<< MUST BE ABSENT (starts=\"C:\\left-behind\\current\\BrowserAI.exe\" --link \"%1\")";
        const string Removal = "  remove with: Remove-Item -LiteralPath 'HKCU:\\Software\\Classes\\browserai-test' -Recurse";

        using var tree = await GateTree.CreateAsync(driver, "gate-driver-refusal");

        tree.SnapshotFlags = [Flagged, Removal];

        var ran = tree.PathOf("ran.txt");
        var (finished, exit, said) = await tree.RunAsync([$"echo ran > {tree.Quoted(ran)}"]);

        await Assert.That(finished).IsTrue().Because($"{driver} had not finished after {TestDefaults.ProcessHang.TotalMinutes:F0} minutes. It said: {said}");
        await Assert.That(exit).IsEqualTo(1).Because(said);
        await Assert.That(said).Contains(Flagged).Because("the refusal names the reading that must be absent");
        await Assert.That(said).Contains(Removal).Because("the refusal names the command that removes it");

        await RanNothingAsync(tree, ran, said, $"its before snapshot flagged {Flagged.Trim()}");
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
    [Property("Ring", "Scripts")]
    [Arguments("Invoke-OrdinaryGate.ps1")]
    [Arguments("Invoke-ReleaseGate.ps1")]
    [Arguments("invoke-ordinary-gate.sh")]
    [Arguments("invoke-release-gate.sh")]
    public async Task ADriverRunsNothingWhileTheUserPathHoldsAnEntryUnderTheSuitesScratchFolder(string driver)
    {
        using var tree = await GateTree.CreateAsync(driver, "gate-driver-path");

        var key = $@"Software\BrowserAI.Tests\GatePath-{Guid.NewGuid():N}";
        var classes = $@"Software\BrowserAI.Tests\GateClasses-{Guid.NewGuid():N}";
        var leftover = Path.Combine(ScratchRoot.ProfileScratchAsComposed, $"real-scheduler-disabled-{Guid.NewGuid():N}", "current");
        var flag = $"{SuiteCoverageTests.UserPathScratchLabel}{leftover} <<< MUST BE ABSENT";
        var removal = SuiteCoverageTests.UserPathRemoval(key, leftover);

        tree.RealSnapshotOver = (key, classes);

        var ran = tree.PathOf("ran.txt");
        bool finished;
        string said;

        try
        {
            using (var path = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(key, writable: true))
            {
                path.SetValue("Path", string.Join(';', @"%USERPROFILE%\go\bin", leftover, @"C:\Tools"), Microsoft.Win32.RegistryValueKind.ExpandString);
            }

            (finished, _, said) = await tree.RunAsync([$"echo ran > {tree.Quoted(ran)}"]);
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
        }

        await Assert.That(finished).IsTrue().Because($"{driver} had not finished after {TestDefaults.ProcessHang.TotalMinutes:F0} minutes. It said: {said}");
        await Assert.That(said).Contains(flag).Because($"the refusal names the PATH entry that must be absent. It said: {said}");
        await Assert.That(said).Contains(removal).Because($"the refusal names the command that removes it. It said: {said}");

        await RanNothingAsync(tree, ran, said, $"the user PATH held {leftover}");
    }

    /// <summary>
    /// A driver holds the installer lock from before its first reading of the PC until after its last, hands it to
    /// every run, packs the test copy once before the first of them, and lets it go once.
    /// </summary>
    /// <remarks>
    /// The real-installer tests install what the driver packs: the release publish in a release half, and the
    /// ordinary one in an ordinary half. A driver that did not take the lock first would read a PC that nothing
    /// holds, and a run that does not find the token would wait for its own driver. An older run's coverage block
    /// lies there, and each run's log holds its own.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    [Arguments("Invoke-OrdinaryGate.ps1")]
    [Arguments("Invoke-ReleaseGate.ps1")]
    [Arguments("invoke-ordinary-gate.sh")]
    [Arguments("invoke-release-gate.sh")]
    public async Task ADriverHoldsTheLockFromItsFirstReadingToItsLast(string driver)
    {
        using var tree = await GateTree.CreateAsync(driver, "gate-driver-order");

        tree.Runs = 2;
        await tree.LeaveAnOlderCoverageBlockAsync();

        var (_, exit, said) = await tree.RunAsync([]);
        var events = await tree.EventsAsync();
        var token = events[0].Split(' ', 2)[^1];

        string[] ordinary = [$"take {token}", "snapshot gate-arm-before", "pack", $"run {token}", "snapshot gate-arm-after", "release"];
        string[] release =
        [
            $"take {token}", "snapshot gate-arm-before", "pack from the release publish",
            "snapshot gate-arm-1-before", $"run {token}", "snapshot gate-arm-1-after",
            "snapshot gate-arm-2-before", $"run {token}", "snapshot gate-arm-2-after",
            "release",
        ];

        await Assert.That(token).StartsWith("pid=");
        await Assert.That(string.Join(Environment.NewLine, events)).IsEqualTo(string.Join(Environment.NewLine, tree.Release ? release : ordinary)).Because(said);
        await Assert.That(said).Contains(tree.Outcome).Because(said);
        await Assert.That(exit).IsEqualTo(0).Because(said);

        foreach (var log in tree.Release ? new[] { "gate-arm-1.log", "gate-arm-2.log" } : ["gate-arm.log"])
        {
            var text = await TestFiles.ReadSharedAsync(tree.PathOf(".work", "suite", log));

            await Assert.That(text).Contains(GateTree.CoverageOfThisRun).Because(log);
            await Assert.That(text).DoesNotContain(GateTree.CoverageOfAnEarlierRun).Because(log);
        }
    }

    /// <summary>
    /// A run that fails, or that leaves no coverage block of its own, ends the driver red: no other run is started, the
    /// run's records are kept, the PC is read once more, and the lock is let go.
    /// </summary>
    /// <remarks>
    /// The block of an earlier run is never put in the log of one that wrote none. A run that failed and changed the PC is
    /// said to have done both. A test of the run starts a test host that runs one test, and the block of that one is no
    /// block of the run, and neither is an empty file.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    [Arguments("Invoke-OrdinaryGate.ps1", "fails")]
    [Arguments("Invoke-ReleaseGate.ps1", "fails")]
    [Arguments("invoke-ordinary-gate.sh", "fails")]
    [Arguments("invoke-release-gate.sh", "fails")]
    [Arguments("Invoke-OrdinaryGate.ps1", "leaves none")]
    [Arguments("Invoke-ReleaseGate.ps1", "leaves none")]
    [Arguments("invoke-ordinary-gate.sh", "leaves none")]
    [Arguments("invoke-release-gate.sh", "leaves none")]
    [Arguments("Invoke-OrdinaryGate.ps1", "leaves an empty one")]
    [Arguments("Invoke-ReleaseGate.ps1", "leaves an empty one")]
    [Arguments("invoke-ordinary-gate.sh", "leaves an empty one")]
    [Arguments("invoke-release-gate.sh", "leaves an empty one")]
    [Arguments("Invoke-OrdinaryGate.ps1", "leaves a child's")]
    [Arguments("Invoke-ReleaseGate.ps1", "leaves a child's")]
    [Arguments("invoke-ordinary-gate.sh", "leaves a child's")]
    [Arguments("invoke-release-gate.sh", "leaves a child's")]
    public async Task ADriverWhoseRunFailsOrLeavesNoCoverageBlockEndsRed(string driver, string how)
    {
        var failing = how is "fails";

        using var tree = await GateTree.CreateAsync(driver, "gate-driver-red");

        tree.Runs = 3;
        tree.Coverage = how switch
        {
            "leaves an empty one" => string.Empty,
            "leaves a child's" => "the block of a child\n" + SuiteFilter.RowFor(new SuiteFilterReading(Taken: true, SessionContextPopulated: true, Global: "/*/*/ATests/*", Session: "/*/*/ATests/*"), isReleaseRun: false) + "\n",
            _ => null,
        };

        if (failing)
        {
            tree.Snapshots[$"{tree.RunTag}-after"] = ["another machine"];
        }

        await tree.LeaveAnOlderCoverageBlockAsync();

        var (_, exit, said) = await tree.RunAsync(["echo what the run said", tree.Bash ? $"return {(failing ? 10 : 0)}" : $"exit /b {(failing ? 10 : 0)}"]);
        var events = await tree.EventsAsync();
        var log = await TestFiles.ReadSharedAsync(tree.RunLog);

        await Assert.That(exit).IsEqualTo(1).Because(said);
        await Assert.That(said).Contains(failing ? $"RUN {tree.RunTag} FAILED: dotnet test ended with exit code 10 ===" : $"RUN {tree.RunTag} FAILED: it left no coverage block of a whole run ===").Because(said);
        await Assert.That(said).Contains(tree.Failure).Because(said);
        await Assert.That(said).DoesNotContain(tree.Outcome).Because(said);
        await Assert.That(said.Contains(tree.ClearanceStop, StringComparison.Ordinal)).IsEqualTo(failing).Because(said);

        await Assert.That(events.Count(entry => entry.StartsWith("run ", StringComparison.Ordinal))).IsEqualTo(1).Because(string.Join(", ", events));
        await Assert.That(string.Join(", ", events[^2..])).IsEqualTo($"snapshot {tree.RunTag}-after, release");

        await Assert.That(log).Contains("what the run said");
        await Assert.That(log).DoesNotContain(GateTree.CoverageOfAnEarlierRun);
        await Assert.That(await tree.GreenRunsAsync()).IsEmpty();
    }

    /// <summary>
    /// A driver whose before snapshot was not made runs nothing, although the clean one of an earlier run under the
    /// same name is still there. Its log has why there is none.
    /// </summary>
    /// <remarks>The log of a driver in PowerShell has its standard output alone.</remarks>
    [Test]
    [Property("Ring", "Scripts")]
    [Arguments("Invoke-OrdinaryGate.ps1")]
    [Arguments("Invoke-ReleaseGate.ps1")]
    [Arguments("invoke-ordinary-gate.sh")]
    [Arguments("invoke-release-gate.sh")]
    public async Task ADriverRunsNothingWhenItsBeforeSnapshotWasNotMade(string driver)
    {
        using var tree = await GateTree.CreateAsync(driver, "gate-driver-unread");

        tree.Snapshots["gate-arm-before"] = null;

        _ = Directory.CreateDirectory(tree.PathOf(".work", "clearance"));
        await File.WriteAllTextAsync(tree.PathOf(".work", "clearance", "gate-arm-before.txt"), "the same machine\n");

        var ran = tree.PathOf("ran.txt");
        var (_, exit, said) = await tree.RunAsync([$"echo ran > {tree.Quoted(ran)}"]);

        await Assert.That(exit).IsEqualTo(1).Because(said);
        await Assert.That(said).Contains("=== CLEARANCE BEFORE gate-arm COULD NOT BE READ - NOTHING RUNS ===").Because(said);
        await Assert.That(said.Split('\n').Select(static line => line.Trim())).Contains(GateTree.WhyThereIsNoSnapshot).Because(said);

        await RanNothingAsync(tree, ran, said, "its before snapshot was not made");
    }

    /// <summary>
    /// A release half counts its runs for the package in <c>Releases</c>, so it refuses to start where the tests would
    /// take another one, and says which variable does that.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    [Arguments("Invoke-ReleaseGate.ps1", ReleaseLayout.FeedVariable)]
    [Arguments("Invoke-ReleaseGate.ps1", SuiteEnvironment.ReleasePackageVariable)]
    [Arguments("invoke-release-gate.sh", ReleaseLayout.FeedVariable)]
    [Arguments("invoke-release-gate.sh", SuiteEnvironment.ReleasePackageVariable)]
    public async Task AReleaseHalfRefusesToTestAnotherPackageThanTheOneItCounts(string driver, string variable)
    {
        using var tree = await GateTree.CreateAsync(driver, "gate-driver-elsewhere");

        tree.Inherited[variable] = tree.PathOf("elsewhere");

        var (_, exit, said) = await tree.RunAsync([]);

        await Assert.That(exit).IsEqualTo(1).Because(said);
        await Assert.That(said).Contains($"{variable} is set").Because(said);
        await Assert.That(said).DoesNotContain(tree.Outcome).Because(said);
        await Assert.That(await tree.EventsAsync()).IsEmpty().Because(said);
        await Assert.That(await tree.GreenRunsAsync()).IsEmpty();
    }

    /// <summary>
    /// The record has a line of words for each run, and the script that counts them takes a name of two words for none. So
    /// a release half refuses such a prefix before it runs anything.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    [Arguments("Invoke-ReleaseGate.ps1")]
    [Arguments("invoke-release-gate.sh")]
    public async Task AReleaseHalfRefusesAPrefixOfTwoWords(string driver)
    {
        using var tree = await GateTree.CreateAsync(driver, "gate-driver-prefix");

        tree.Prefix = "release check";

        var (_, exit, said) = await tree.RunAsync([]);

        await Assert.That(exit).IsEqualTo(1).Because(said);
        await Assert.That(said).Contains(tree.Prefix).Because(said);
        await Assert.That(await tree.EventsAsync()).IsEmpty().Because(said);
    }

    /// <summary>
    /// A driver whose after snapshot was not made stops red, and so does one whose two snapshots differ in the case
    /// of one letter or in the order of two lines alone.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    [Arguments("Invoke-OrdinaryGate.ps1", "not made")]
    [Arguments("Invoke-ReleaseGate.ps1", "not made")]
    [Arguments("invoke-ordinary-gate.sh", "not made")]
    [Arguments("invoke-release-gate.sh", "not made")]
    [Arguments("Invoke-OrdinaryGate.ps1", "case")]
    [Arguments("Invoke-ReleaseGate.ps1", "case")]
    [Arguments("Invoke-OrdinaryGate.ps1", "order")]
    [Arguments("Invoke-ReleaseGate.ps1", "order")]
    public async Task ADriverStopsWhenWhatItReadsAfterTheRunIsNotTheSame(string driver, string how)
    {
        using var tree = await GateTree.CreateAsync(driver, "gate-driver-after");

        tree.Runs = 2;
        tree.Snapshots[$"{tree.RunTag}-before"] = ["  args = [", "  --one", "  --two"];
        tree.Snapshots[$"{tree.RunTag}-after"] = how switch
        {
            "case" => ["  args = [", "  --One", "  --two"],
            "order" => ["  args = [", "  --two", "  --one"],
            _ => null,
        };

        var (_, exit, said) = await tree.RunAsync([]);
        var events = await tree.EventsAsync();

        await Assert.That(exit).IsEqualTo(1).Because(said);
        await Assert.That(said).Contains(tree.ClearanceStop).Because(said);
        await Assert.That(said).DoesNotContain(tree.Outcome).Because(said);
        await Assert.That(events.Count(entry => entry.StartsWith("run ", StringComparison.Ordinal))).IsEqualTo(1).Because(string.Join(", ", events));
        await Assert.That(events[^1]).IsEqualTo("release");

        if (how is not "not made")
        {
            await Assert.That(said).Contains("=> ").And.Contains("<= ").Because("the lines that differ are shown");
        }
    }

    /// <summary>A release half refuses a flag that first shows before its second run, and starts that run no more.</summary>
    [Test]
    [Property("Ring", "Scripts")]
    [Arguments("Invoke-ReleaseGate.ps1")]
    [Arguments("invoke-release-gate.sh")]
    public async Task AReleaseHalfRefusesAFlagBeforeAnyOfItsRuns(string driver)
    {
        const string Flagged = "  browserai-test: PRESENT <<< MUST BE ABSENT";

        using var tree = await GateTree.CreateAsync(driver, "gate-driver-second");

        tree.Runs = 3;
        tree.Snapshots["gate-arm-2-before"] = [Flagged];

        var (_, exit, said) = await tree.RunAsync([]);
        var events = await tree.EventsAsync();

        await Assert.That(exit).IsEqualTo(1).Because(said);
        await Assert.That(said).Contains("=== CLEARANCE BEFORE gate-arm-2 FLAGS WHAT MUST BE ABSENT - NOTHING RUNS ===").And.Contains(Flagged).Because(said);
        await Assert.That(said).Contains(tree.Refusal).Because(said);
        await Assert.That(events.Count(entry => entry.StartsWith("run ", StringComparison.Ordinal))).IsEqualTo(1).Because(string.Join(", ", events));
        await Assert.That(events[^1]).IsEqualTo("release");
    }

    /// <summary>A coverage block of an earlier run that cannot be removed is no block of this run, so nothing runs.</summary>
    [Test]
    [Property("Ring", "Scripts")]
    [Arguments("Invoke-OrdinaryGate.ps1")]
    [Arguments("Invoke-ReleaseGate.ps1")]
    [Arguments("invoke-ordinary-gate.sh")]
    [Arguments("invoke-release-gate.sh")]
    public async Task ADriverRunsNothingWhileAnEarlierCoverageBlockCannotBeRemoved(string driver)
    {
        using var tree = await GateTree.CreateAsync(driver, "gate-driver-coverage");

        await tree.LeaveAnOlderCoverageBlockAsync();

        int? exit;
        string said;

        await using (new FileStream(tree.PathOf(".work", "suite-coverage.txt"), FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous))
        {
            (_, exit, said) = await tree.RunAsync([]);
        }

        var events = await tree.EventsAsync();

        await Assert.That(exit).IsEqualTo(1).Because(said);
        await Assert.That(said).Contains("COVERAGE BLOCK OF AN EARLIER RUN COULD NOT BE REMOVED - NOTHING RUNS").Because(said);
        await Assert.That(said).DoesNotContain(tree.Outcome).Because(said);
        await Assert.That(events.Any(entry => entry.StartsWith("run ", StringComparison.Ordinal))).IsFalse().Because(string.Join(", ", events));
        await Assert.That(events[^1]).IsEqualTo("release");
    }

    /// <summary>
    /// The driver refused, packed nothing, started no run, and let the installer lock go.
    /// </summary>
    private static async Task RanNothingAsync(GateTree tree, string ran, string said, string although)
    {
        await Assert.That(said).Contains(tree.Refusal).Because(said);
        await Assert.That(said).DoesNotContain(tree.Outcome).Because(said);
        await Assert.That(File.Exists(ran)).IsFalse().Because($"{tree.Script} started the run although {although}. It said: {said}");

        var events = await tree.EventsAsync();

        await Assert.That(events.Any(entry => entry.StartsWith("pack", StringComparison.Ordinal))).IsFalse().Because($"{tree.Script} packed the test pack although {although}. It said: {said}");
        await Assert.That(events).Contains("release").Because($"{tree.Script} took the installer lock and never let it go: {string.Join(", ", events)}");
    }

    /// <summary>The one file in a kept folder here: its session's record.</summary>
    private static string RecordIn(string kept, string name) => Path.Combine(kept, name, "a-session", "browserai.data");

    /// <summary>A process's pid and creation time, as the probe wrote them.</summary>
    private static (int Pid, long Created) Identity(string line)
    {
        var parts = line.Trim().Split(' ');

        return (int.Parse(parts[0], CultureInfo.InvariantCulture), long.Parse(parts[1], CultureInfo.InvariantCulture));
    }

    /// <summary>What differs between the four drivers.</summary>
    /// <param name="Script">Its file under <c>build/</c>.</param>
    /// <param name="Word">What its last line starts with.</param>
    /// <param name="Bash">Whether Git Bash runs it, and not PowerShell.</param>
    /// <param name="Release">Whether it is a release half, which numbers its runs and counts the green ones.</param>
    private sealed record Driver(string Script, string Word, bool Bash, bool Release);

    /// <summary>
    /// A scratch tree with one real driver in it, and stand-ins for everything it calls. The real lock is
    /// held by the suite itself while it runs, the real test pack needs a publish, the real snapshot reads
    /// the machine, and the real run is this suite.
    /// </summary>
    /// <remarks>
    /// The stand-ins start no shell of their own. PowerShell starts the driver through a script that
    /// defines <c>pwsh</c> as a function, so the test pack runs in the driver's process;
    /// <c>ReleaseScriptTests</c> holds that the drivers survive a release script that stops with an
    /// error. Bash reads its stand-ins as functions, from the file that <c>BASH_ENV</c> names.
    /// </remarks>
    private sealed class GateTree : IDisposable
    {
        /// <summary>The first line of the coverage block that the stand-in run writes.</summary>
        public const string CoverageOfThisRun = "the coverage block of the stand-in run";

        /// <summary>The rows of that block about what was slow, with the labels of the real ones.</summary>
        public static readonly string[] WhatWasSlow =
        [
            Patience.Row(Patience.AskedTitle, "2x the stand-in, past 5 s"),
            Patience.Row(Patience.WaitsTitle, "7 s  `the stand-in is there` at StandIn.cs:1"),
            Patience.Row(SuiteTimes.Title, "+3 s  StandIn.Grew, 5 s and at best 1 s"),
        ];

        /// <summary>The row of that block that names the file with the times of its tests, as the real one has it.</summary>
        public static readonly string TimesKept = Patience.Row(SuiteTimes.KeptTitle, TimesOfThisRun);

        /// <summary>The block <see cref="LeaveAnOlderCoverageBlockAsync"/> leaves.</summary>
        public const string CoverageOfAnEarlierRun = "the coverage block of an earlier run";

        /// <summary>What the stand-in snapshot says on its standard error when it ends with an error.</summary>
        public const string WhyThereIsNoSnapshot = "the stand-in could not read a settings file";

        /// <summary>What the full package in the tree holds.</summary>
        private const string Package = "the package that ships";

        /// <summary>The commit that the stand-in <c>git</c> answers.</summary>
        private const string Commit = "0123456789abcdef0123456789abcdef01234567";

        /// <summary>The file that the stand-in run says it kept its times in.</summary>
        private const string TimesOfThisRun = $"20260102T030405Z-{Commit}{SuiteTimes.OfARelease}.tsv";

        private static readonly Driver[] Drivers =
        [
            new("Invoke-OrdinaryGate.ps1", "ORDINARY-PS", Bash: false, Release: false),
            new("Invoke-ReleaseGate.ps1", "RELEASE-PS", Bash: false, Release: true),
            new("invoke-ordinary-gate.sh", "ORDINARY-BASH", Bash: true, Release: false),
            new("invoke-release-gate.sh", "RELEASE-BASH", Bash: true, Release: true),
        ];

        private readonly JobObjectScope _scope = new();
        private readonly ScratchDirectory _scratch;
        private readonly Driver _driver;
        private readonly string _shell;

        private GateTree(ScratchDirectory scratch, Driver driver, string shell)
        {
            _scratch = scratch;
            _driver = driver;
            _shell = shell;
        }

        /// <summary>The driver's file.</summary>
        public string Script => _driver.Script;

        /// <summary>Whether the driver's shell is Git Bash.</summary>
        public bool Bash => _driver.Bash;

        /// <summary>Whether it is a release half.</summary>
        public bool Release => _driver.Release;

        /// <summary>The line the driver ends a clean gate with.</summary>
        public string Outcome => $"{_driver.Word}-DONE";

        /// <summary>The line it ends with when its before snapshot is not clean.</summary>
        public string Refusal => $"{_driver.Word}-REFUSED-ON-CLEARANCE";

        /// <summary>The line it ends with when its run failed.</summary>
        public string Failure => $"{_driver.Word}-FAILED";

        /// <summary>The line it ends with when the PC is not what it was before the run.</summary>
        public string ClearanceStop => $"{_driver.Word}-ABORTED-ON-CLEARANCE";

        /// <summary>The line it ends with when a step of its own failed.</summary>
        public string ErrorStop => $"{_driver.Word}-ABORTED-ON-ERROR";

        /// <summary>What the driver is told to name its logs after. Set before the driver runs.</summary>
        public string Prefix { get; set; } = "gate-arm";

        /// <summary>What it names its first run.</summary>
        public string RunTag => _driver.Release ? $"{Prefix}-1" : Prefix;

        /// <summary>That run's log.</summary>
        public string RunLog => PathOf(".work", "suite", $"{RunTag}.log");

        /// <summary>How many runs a release half is asked for. An ordinary half makes one. Set before the driver runs.</summary>
        public int Runs { get; set; } = 1;

        /// <summary>Whether the files of a release lie in <c>Releases</c>. Set before the driver runs.</summary>
        public bool HasPackage { get; set; } = true;

        /// <summary>
        /// The coverage block that the stand-in run writes, or <see langword="null"/> for none. A driver looks for the
        /// row of a run that was not filtered, as this suite writes it. Set before the driver runs.
        /// </summary>
        public string? Coverage { get; set; } =
            CoverageOfThisRun + "\n"
            + SuiteFilter.RowFor(new SuiteFilterReading(Taken: true, SessionContextPopulated: true, Global: null, Session: null), isReleaseRun: false) + "\n"
            + string.Join('\n', WhatWasSlow) + "\n"
            + TimesKept + "\n";

        /// <summary>
        /// The snapshots that differ from the clean one, by their names. One that is <see langword="null"/> is not
        /// made: the stand-in ends with an error. Set before the driver runs.
        /// </summary>
        public Dictionary<string, string[]?> Snapshots { get; } = [];

        /// <summary>The variables that the shell of the driver has beside this harness's own. Set before the driver runs.</summary>
        public Dictionary<string, string> Inherited { get; } = [];

        /// <summary>The lines that the stand-in snapshot has beside its clean one. Set before the driver runs.</summary>
        public string[] SnapshotFlags { get; set; } = [];

        /// <summary>
        /// The registry keys to run the real snapshot script over, or <see langword="null"/> for the stand-in.
        /// Set before the driver runs.
        /// </summary>
        public (string EnvironmentKey, string ClassesKey)? RealSnapshotOver { get; set; }

        /// <summary>Makes the tree. A driver of Git Bash needs git, and a run without it skips the case.</summary>
        public static async Task<GateTree> CreateAsync(string script, string label)
        {
            var driver = Drivers.Single(candidate => candidate.Script == script);

            if (driver.Bash)
            {
                await SuiteEnvironment.RequireGitAsync();
            }

            var shell = driver.Bash ? Shells.GitBash : Shells.PowerShell;

            await Assert.That(shell).IsNotNull()
                .Because(driver.Bash
                    ? "git is on the search path and no bin\\bash.exe was found beside it, so Git Bash's half of the gate cannot be run here"
                    : "no pwsh.exe is on the search path, and every PowerShell driver runs under it");

            // With an apostrophe, because the name of a person and so the path of a checkout can have one.
            return new GateTree(await ScratchDirectory.CreateAsync(label + "-o'tree"), driver, shell!);
        }

        /// <summary>A path in the tree.</summary>
        public string PathOf(params string[] names) => Path.Combine([_scratch.Path, .. names]);

        /// <summary>A path as an argument in a line of the run, in the form the driver's shell reads.</summary>
        public string Quoted(string path) => $"\"{(Bash ? path.Replace('\\', '/') : path)}\"";

        /// <summary>Leaves the coverage block of an earlier run in the tree.</summary>
        public Task LeaveAnOlderCoverageBlockAsync()
        {
            _ = Directory.CreateDirectory(PathOf(".work"));

            return File.WriteAllTextAsync(PathOf(".work", "suite-coverage.txt"), CoverageOfAnEarlierRun + "\n");
        }

        /// <summary>Starts the driver and waits for it.</summary>
        /// <param name="run">What the stand-in <c>dotnet</c> does, in lines of the driver's own shell.</param>
        /// <returns>Whether the driver finished in time, how it ended, and what it said.</returns>
        public async Task<(bool Finished, int? Exit, string Said)> RunAsync(string[] run)
        {
            await WriteAsync();
            await (Bash ? WriteForBashAsync(run) : WriteForPowerShellAsync(run));

            KeyValuePair<string, string> standIns = Bash
                ? new("BASH_ENV", PathOf("stand-ins.sh").Replace('\\', '/'))
                : new("PATH", PathOf("bin") + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"));

            // From the tree, where it starts: Git Bash takes an apostrophe on its command line for a quote.
            var driver = RepositoryLayout.ScriptPath(Script).Replace('\\', '/');

            string[] arguments = (Bash, _driver.Release) switch
            {
                (false, _) => ["-NoProfile", "-NonInteractive", "-File", PathOf("start.ps1")],
                (true, false) => ["--noprofile", "--norc", driver, Prefix],
                (true, true) => ["--noprofile", "--norc", driver, Runs.ToString(CultureInfo.InvariantCulture), Prefix],
            };

            var running = await _scope.LaunchWithAsync(_shell, _scratch.Path, ChildEnvironment.Build([standIns, .. Inherited]), arguments);
            var finished = await running.WaitForExitAsync(TestDefaults.ProcessHang);

            // The driver's last line, because what its run left behind can keep the driver's own output open.
            return (finished, running.TryReadExitCode(), await _scope.SaidByAsync(running.Id, TestDefaults.ProcessHang, Outcome));
        }

        /// <summary>
        /// What the driver asked of its stand-ins, in order: <c>take</c> with the token it got, <c>snapshot</c> with
        /// its name, <c>pack</c>, <c>run</c> with the token the run found, and <c>release</c>.
        /// </summary>
        public async Task<List<string>> EventsAsync() =>
            File.Exists(PathOf("events.txt")) ? [.. (await File.ReadAllLinesAsync(PathOf("events.txt"))).Select(line => line.Trim())] : [];

        /// <summary>
        /// The driver's record of its green runs, with <c>&lt;time&gt;</c> for a time in the form that the
        /// record has, or nothing when there is no record.
        /// </summary>
        public async Task<string> GreenRunsAsync()
        {
            var record = PathOf(".work", "suite", "release-runs.txt");

            return File.Exists(record) ? string.Join(" | ", (await File.ReadAllLinesAsync(record)).Select(WithoutItsTime)) : string.Empty;
        }

        /// <summary>What <see cref="GreenRunsAsync"/> gives after one green run, which is nothing for an ordinary half.</summary>
        /// <param name="counts">The counts of the run.</param>
        /// <param name="keptItsTimes">Whether the run named a file with the times of its tests.</param>
        public string OneGreenRun(string counts, bool keptItsTimes = true) =>
            _driver.Release ? $"{Commit} {(Bash ? "GitBash" : "PowerShell")} {RunTag} <time> {counts} package {ReleaseRunsTests.Digest(Package)}{(keptItsTimes ? $" times {TimesOfThisRun}" : string.Empty)}" : string.Empty;

        /// <inheritdoc />
        public void Dispose()
        {
            // The job first: its close ends what still runs in the tree.
            _scope.Dispose();
            _scratch.Dispose();
        }

        private static string WithoutItsTime(string line)
        {
            var fields = line.Split(' ');

            if (fields.Length > 3 && DateTime.TryParseExact(fields[3], "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                fields[3] = "<time>";
            }

            return string.Join(' ', fields);
        }

        /// <summary>The place of a script in this tree, with its folder.</summary>
        private string ScriptIn(string name) => RepositoryLayout.ScriptIn(_scratch.Path, name);

        /// <summary>A copy of one of the repository's scripts in the folder it has there, under the same name or another.</summary>
        private Task CopyOfTheRepositorysAsync(string script, string name) =>
            TestFiles.CopyAsync(RepositoryLayout.Script(script), Path.Combine(Path.GetDirectoryName(ScriptIn(script))!, name));

        /// <summary>The driver, and the three scripts it calls as they answer in a clean gate.</summary>
        private async Task WriteAsync()
        {
            await CopyOfTheRepositorysAsync(Script, Script);
            await CopyOfTheRepositorysAsync("Get-PackageDigest.ps1", "Get-PackageDigest.ps1");

            if (HasPackage)
            {
                await ReleaseRunsTests.WriteAReleaseAsync(PathOf("Releases"), Package);
            }

            await File.WriteAllTextAsync(ScriptIn("InstallerLock.ps1"), """
                param([switch] $Take, [switch] $Release, [int] $HolderPid)
                $events = Join-Path $PSScriptRoot '..' '..' 'events.txt'
                if ($Take) { Add-Content -LiteralPath $events -Value "take pid=$HolderPid created=0"; "pid=$HolderPid created=0" }
                if ($Release) { Add-Content -LiteralPath $events -Value 'release' }
                exit 0
                """);

            await File.WriteAllTextAsync(ScriptIn("New-Release.ps1"), """
                param([switch] $TestPackOnly, [switch] $FromReleasePublish)
                Add-Content -LiteralPath (Join-Path $PSScriptRoot '..' '..' 'events.txt') -Value ('pack' + $(if ($FromReleasePublish) { ' from the release publish' }))
                exit 0
                """);

            await File.WriteAllTextAsync(PathOf("coverage.txt"), Coverage);

            if (RealSnapshotOver is { } keys)
            {
                await CopyOfTheRepositorysAsync("Get-ClearanceSnapshot.ps1", "Clearance-Of-This-Tree.ps1");
                await CopyOfTheRepositorysAsync("Get-ScratchProcesses.ps1", "Get-ScratchProcesses.ps1");

                await File.WriteAllTextAsync(ScriptIn("Get-ClearanceSnapshot.ps1"), $"""
                    param([string] $Tag)
                    & (Join-Path $PSScriptRoot 'Clearance-Of-This-Tree.ps1') -Tag $Tag -EnvironmentKey '{keys.EnvironmentKey}' -ClassesKey '{keys.ClassesKey}' -DataRoot (Join-Path $PSScriptRoot '..' '..' 'data')
                    exit $LASTEXITCODE
                    """);

                return;
            }

            _ = Directory.CreateDirectory(PathOf("snapshots"));
            await File.WriteAllLinesAsync(PathOf("snapshots", "clean.txt"), ["the same machine", .. SnapshotFlags]);

            foreach (var (name, lines) in Snapshots)
            {
                await File.WriteAllLinesAsync(PathOf("snapshots", lines is null ? $"{name}.fails" : $"{name}.txt"), lines ?? []);
            }

            await File.WriteAllTextAsync(ScriptIn("Get-ClearanceSnapshot.ps1"), """
                param([string] $Tag)
                $root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..' '..'))
                Add-Content -LiteralPath (Join-Path $root 'events.txt') -Value "snapshot $Tag"
                if (Test-Path -LiteralPath (Join-Path $root 'snapshots' "$Tag.fails")) { Write-Error 'the stand-in could not read a settings file' -ErrorAction Continue; exit 1 }
                $clearance = Join-Path $root '.work' 'clearance'
                $null = New-Item -ItemType Directory -Force -Path $clearance
                $own = Join-Path $root 'snapshots' "$Tag.txt"
                Copy-Item -LiteralPath $(if (Test-Path -LiteralPath $own) { $own } else { Join-Path $root 'snapshots' 'clean.txt' }) -Destination (Join-Path $clearance "$Tag.txt")
                exit 0
                """);
        }

        /// <summary>The script that starts a PowerShell driver, and the programs on its PATH.</summary>
        private async Task WriteForPowerShellAsync(string[] run)
        {
            _ = Directory.CreateDirectory(PathOf("bin"));

            // The redirection stands first, because the token ends in a digit and a digit before it is a handle.
            string[] always =
            [
                $">> \"{PathOf("events.txt")}\" echo run %{InstallerLock.DeclarationVariable}%",
                .. Coverage is not null ? [$"copy /y \"{PathOf("coverage.txt")}\" \"{PathOf(".work", "suite-coverage.txt")}\" >nul"] : Array.Empty<string>(),
            ];

            await File.WriteAllTextAsync(PathOf("bin", "dotnet.cmd"), string.Concat(always.Concat(run).Select(line => $"@{line}\r\n")));
            await File.WriteAllTextAsync(PathOf("bin", "git.cmd"), $"@if \"%~3 %~4\"==\"rev-parse HEAD\" echo {Commit}\r\n");

            await File.WriteAllTextAsync(PathOf("start.ps1"), $$"""
                function pwsh {
                    [CmdletBinding()]
                    param([switch] $NoProfile, [switch] $NonInteractive, [string] $File, [string] $Tag, [switch] $TestPackOnly, [switch] $FromReleasePublish)
                    if ($Tag) { & $File -Tag $Tag } elseif ($File -like '*Get-PackageDigest.ps1') { & $File } else { & $File -TestPackOnly:$TestPackOnly -FromReleasePublish:$FromReleasePublish }
                }
                & (Join-Path $PSScriptRoot '{{RepositoryLayout.ScriptPath(Script)}}') {{(_driver.Release ? $"-Runs {Runs.ToString(CultureInfo.InvariantCulture)} -Prefix '{Prefix}'" : $"-Tag '{Prefix}'")}} 2>&1 | ForEach-Object {
                    if ($_ -is [System.Management.Automation.ErrorRecord]) { "beside the log: $_" } else { $_ }
                }
                exit $LASTEXITCODE
                """);
        }

        /// <summary>
        /// The functions a Git Bash driver finds in place of programs. They answer the calls the driver
        /// makes, as it makes them, and refuse any other by name.
        /// </summary>
        private Task WriteForBashAsync(string[] run)
        {
            var tree = _scratch.Path.Replace('\\', '/').Replace("'", "'\\''", StringComparison.Ordinal);
            var snapshot = RealSnapshotOver is not null
                ? "command pwsh \"$@\""
                : "snapshot \"$5\"";

            string[] always =
            [
                $"echo \"run ${InstallerLock.DeclarationVariable}\" >> \"$stand_ins/events.txt\"",
                .. Coverage is not null ? ["cp \"$stand_ins/coverage.txt\" \"$stand_ins/.work/suite-coverage.txt\""] : Array.Empty<string>(),
            ];

            // LF only: bash reads a carriage return as part of the line.
            return File.WriteAllTextAsync(PathOf("stand-ins.sh"), $$"""
                stand_ins='{{tree}}'
                snapshot() {
                  echo "snapshot $1" >> "$stand_ins/events.txt"
                  if [ -f "$stand_ins/snapshots/$1.fails" ]; then echo '{{WhyThereIsNoSnapshot}}' >&2; return 1; fi
                  local own="$stand_ins/snapshots/$1.txt"
                  [ -f "$own" ] || own="$stand_ins/snapshots/clean.txt"
                  mkdir -p "$stand_ins/.work/clearance" && cp "$own" "$stand_ins/.work/clearance/$1.txt"
                }
                pwsh() {
                  if [ "$1 $2" = '-NoProfile -File' ] && [ "${3%\\build\\*}" -ef "$stand_ins" ]; then
                    case "${3##*\\build\\} ${*:4}" in
                      'test\InstallerLock.ps1 -Take -HolderPid '[1-9]*) echo "take pid=$6 created=0" >> "$stand_ins/events.txt"; echo "pid=$6 created=0"; return ;;
                      'test\InstallerLock.ps1 -Release -HolderPid '[1-9]*) echo release >> "$stand_ins/events.txt"; return ;;
                      'release\New-Release.ps1 -TestPackOnly') echo pack >> "$stand_ins/events.txt"; return ;;
                      'release\New-Release.ps1 -TestPackOnly -FromReleasePublish') echo 'pack from the release publish' >> "$stand_ins/events.txt"; return ;;
                      'release\Get-PackageDigest.ps1 ') {{(HasPackage ? $"printf '%s\\r\\n' {ReleaseRunsTests.Digest(Package)}; return" : "return 1")}} ;;
                      'test\Get-ClearanceSnapshot.ps1 -Tag '*) {{snapshot}}; return ;;
                    esac
                  fi
                  echo "no stand-in answers this: pwsh $*" >&2
                  return 64
                }
                git() {
                  [ "$*" = 'rev-parse HEAD' ] && echo {{Commit}}
                }
                dotnet() {
                  {{string.Join("\n  ", always.Concat(run))}}
                }

                """.ReplaceLineEndings("\n"));
        }
    }
}
