// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;
using BrowserAI.Protocol;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The watch that fails a run in which a Firefox of the suite's starts in safe mode: what it reads a
/// switch out of, whose a process is, what its row and its refusal say, and that a real scan finds
/// a real process.
/// </summary>
/// <remarks>
/// No test here starts a Firefox in safe mode, because the watch would fail the run for it.
/// </remarks>
internal sealed class SafeModeWatchTests
{
    private const long SessionStart = 6000;
    private const string BrowsersRoot = @"C:\Users\someone\AppData\Local\BrowserAI\browsers";
    private const string ProfileScratch = @"C:\Users\someone\AppData\Local\BrowserAI-test-scratch";
    private const string Firefox = BrowsersRoot + @"\firefox-1549\firefox\firefox.exe";

    /// <summary>
    /// The command line of a Firefox content process in safe mode, with the numbers and the paths
    /// shortened.
    /// </summary>
    private const string ContentProcess =
        "\"" + Firefox + "\" -contentproc -childID 1 -isForBrowser -prefsHandle 2228 -prefMapHandle 2232 -safeMode -appDir \"C:\\x\\browser\" 11532 tab";

    private static readonly ProcessMark Host = new(1000, 5000);

    private static readonly SafeModeWatchContext Context = new(Host, SessionStart, [ProfileScratch]);

    [Test]
    public async Task TheSwitchIsReadAsAWholeArgumentAndNothingThatContainsItIs()
    {
        await Assert.That(SafeModeWatch.CarriesASwitch(ContentProcess, SafeModeWatch.Switches)).IsTrue();
        await Assert.That(SafeModeWatch.CarriesASwitch("\"" + Firefox + "\" -safe-mode", SafeModeWatch.Switches)).IsTrue();
        await Assert.That(SafeModeWatch.CarriesASwitch("firefox.exe -SAFEMODE", SafeModeWatch.Switches)).IsTrue();

        // The same command line without the switch.
        await Assert.That(SafeModeWatch.CarriesASwitch(ContentProcess.Replace(" -safeMode", string.Empty, StringComparison.Ordinal), SafeModeWatch.Switches)).IsFalse();

        // A longer argument that starts with it, and a path that contains it.
        await Assert.That(SafeModeWatch.CarriesASwitch("firefox.exe -safeModeX", SafeModeWatch.Switches)).IsFalse();
        await Assert.That(SafeModeWatch.CarriesASwitch(@"C:\-safeMode\firefox.exe -contentproc", SafeModeWatch.Switches)).IsFalse();
    }

    /// <summary>
    /// A process is the run's when it was created after the session began and either descends from the
    /// host by a live chain or runs from a suite root.
    /// </summary>
    [Test]
    public async Task AProcessIsTheRunsByTheWindowWatchsRulesAndNothingBeforeTheRunIs()
    {
        // The chain a suite Firefox has: browser, launcher, node, then the host.
        ProcessMark[] chain = [new(3000, 6600), new(2900, 6500), new(2800, 6400), Host];

        await Assert.That(SafeModeWatch.Classify(Sighting(3100, 7000, Firefox, chain), Context)).IsEqualTo(SafeModeOwnership.Descendant);

        // Created before the session began: whatever its chain, not this run's.
        await Assert.That(SafeModeWatch.Classify(Sighting(3100, 5500, Firefox, chain), Context)).IsEqualTo(SafeModeOwnership.BeforeTheRun);

        // A chain that ends before the host, from the machine's own browsers root: the developer's own
        // BrowserAI, or another worktree's run.
        await Assert.That(SafeModeWatch.Classify(Sighting(3100, 7000, Firefox, [new(3000, 6600), new(1, 100)]), Context)).IsEqualTo(SafeModeOwnership.NotOurs);

        // A "parent" created after its child is a stranger with a reused pid.
        await Assert.That(SafeModeWatch.Classify(Sighting(3100, 7000, Firefox, [new(3000, 8000), Host]), Context)).IsEqualTo(SafeModeOwnership.NotOurs);

        // An image under a suite root, with no chain at all.
        await Assert.That(SafeModeWatch.Classify(Sighting(3100, 7000, ProfileScratch + @"\rig\browsers\firefox-1549\firefox\firefox.exe", []), Context))
            .IsEqualTo(SafeModeOwnership.UnderSuiteRoot);

        await Assert.That(SafeModeWatch.IsOffence(SafeModeOwnership.Descendant)).IsTrue();
        await Assert.That(SafeModeWatch.IsOffence(SafeModeOwnership.UnderSuiteRoot)).IsTrue();
        await Assert.That(SafeModeWatch.IsOffence(SafeModeOwnership.NotOurs)).IsFalse();
        await Assert.That(SafeModeWatch.IsOffence(SafeModeOwnership.BeforeTheRun)).IsFalse();
    }

    /// <summary>
    /// The three verdicts, the row each prints and the refusal each gets: only a clean run passes, and
    /// somebody else's safe mode is printed and does not fail.
    /// </summary>
    [Test]
    public async Task TheRowAndTheRefusalSayWhatTheWatchSaw()
    {
        ProcessMark[] chain = [new(3000, 6600), Host];

        var ours = (Sighting(3100, 7000, Firefox, chain), SafeModeOwnership.Descendant);
        var theirs = (Sighting(4100, 7000, Firefox, []), SafeModeOwnership.NotOurs);

        var unwatched = new SafeModeWatchReading(0, "a scan failed: Win32Exception: refused", 0, []);
        var clean = new SafeModeWatchReading(12, null, 40, []);
        var someoneElses = new SafeModeWatchReading(12, null, 40, [theirs]);
        var safe = new SafeModeWatchReading(12, null, 40, [ours, theirs]);

        await Assert.That(SafeModeWatch.Judge(unwatched)).IsEqualTo(SafeModeVerdict.Unwatched);
        await Assert.That(SafeModeWatch.Judge(clean)).IsEqualTo(SafeModeVerdict.Clean);
        await Assert.That(SafeModeWatch.Judge(someoneElses)).IsEqualTo(SafeModeVerdict.Clean);
        await Assert.That(SafeModeWatch.Judge(safe)).IsEqualTo(SafeModeVerdict.SafeMode);

        await Assert.That(SafeModeWatch.Refusal(clean)).IsNull();
        await Assert.That(SafeModeWatch.Refusal(someoneElses)).IsNull();
        await Assert.That(SafeModeWatch.Refusal(unwatched)).Contains("refused");
        await Assert.That(SafeModeWatch.Refusal(safe)).Contains(SafeModeWatch.RefusalMarker);
        await Assert.That(SafeModeWatch.Refusal(safe)).Contains("pid 3100@7000");
        await Assert.That(SafeModeWatch.Refusal(safe)).DoesNotContain("pid 4100@7000");

        await Assert.That(SafeModeWatch.RowFor(clean)).Contains(SafeModeWatch.CleanState);
        await Assert.That(SafeModeWatch.RowFor(someoneElses)).Contains(SafeModeWatch.CleanState);
        await Assert.That(SafeModeWatch.RowFor(someoneElses)).Contains("pid 4100@7000");
        await Assert.That(SafeModeWatch.RowFor(safe)).Contains(SafeModeWatch.SafeModeState);
        await Assert.That(SafeModeWatch.RowFor(safe)).Contains("pid 3100@7000");

        // The switch is named on its own, because a long command line is cut before it: Firefox puts
        // -safeMode after its handles.
        await Assert.That(SafeModeWatch.RowFor(safe)).Contains("carries -safeMode");
        await Assert.That(SafeModeWatch.RowFor(unwatched)).Contains(SafeModeWatch.UnwatchedState);

        // And the session's own row reaches the block.
        SuiteEnvironment.InsteadOfTheMachine = MadeUpReadings.WholeMachine;
        await Assert.That(await SuiteEnvironment.SummaryAsync()).Contains("  " + SafeModeWatch.Title.PadRight(20));
    }

    /// <summary>
    /// A scan finds a real process by a switch on its command line, under the root it was pointed at,
    /// and reads its chain back to the host.
    /// </summary>
    /// <remarks>
    /// The process is a copy of <c>cmd.exe</c>, because a scan reads only the image path, the command
    /// line and the parent chain. Its switch is one the run's own watch does not look for, or this test
    /// would fail the run it is in.
    /// </remarks>
    [Test]
    public async Task AScanFindsARealProcessByItsSwitchAndReadsItsChainBackToTheHost()
    {
        using var scratch = await ScratchDirectory.CreateAsync("safe-mode-control");

        var image = Path.Combine(scratch.Path, "firefox.exe");
        await TestFiles.CopyAsync(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"), image);

        var planted = $"-browseraiSafeModeControl{Guid.NewGuid():N}";

        var context = new SafeModeWatchContext(
            new ProcessMark(Environment.ProcessId, ProcessIdentity.CreationTimeOf(Environment.ProcessId)),
            DateTime.UtcNow.ToFileTimeUtc(),
            [scratch.Path]);

        using var job = JobObject.CreateKillOnClose();

        // /d: no AutoRun commands; /q: no echo; /k rem: run a comment and stay, reading a standard
        // input nothing writes to.
        using var control = await JobLauncher.Start(job, image, ["/d", "/q", "/k", "rem", planted], scratch.Path, ChildEnvironment.Build());

        var found = new SafeModeScan(context, [scratch.Path], [planted]).Poll();
        var real = new SafeModeScan(context, [scratch.Path], SafeModeWatch.Switches).Poll();

        await Assert.That(found.Count).IsEqualTo(1);
        await Assert.That(found[0].Sighting.ProcessId).IsEqualTo(control.Id);
        await Assert.That(found[0].Sighting.CommandLine).Contains(planted);
        await Assert.That(found[0].Sighting.Switch).IsEqualTo(planted);
        await Assert.That(found[0].Sighting.ImagePath).IsEqualTo(image, StringComparison.OrdinalIgnoreCase);
        await Assert.That(found[0].Ownership).IsEqualTo(SafeModeOwnership.Descendant);

        await Assert.That(real.Count).IsEqualTo(0);
    }

    private static SafeModeSighting Sighting(int processId, long created, string image, IReadOnlyList<ProcessMark> ancestry) =>
        new(processId, created, image, ContentProcess, "-safeMode", DateTime.UnixEpoch, ancestry);
}
