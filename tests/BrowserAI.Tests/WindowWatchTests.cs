// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.Interop;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The suite's own window watch can see a window, can tell the suite's windows from anybody else's, and fails a
/// run that shows one.
/// </summary>
/// <remarks>
/// <see cref="WindowWatch"/> is started and stopped by the session hooks in <see cref="SuiteCoverage"/>. A run on
/// a quiet PC only ever meets windows that are not the suite's, so the rules are tested with made-up windows, and
/// the whole watch with a child run that shows a real one on a desktop nobody sees.
/// </remarks>
internal sealed class WindowWatchTests
{
    private static readonly ProcessMark Host = new(1000, 5000);

    private const string Repository = @"C:\Source\SixFive7\BrowserAI";

    private const string ProfileScratch = @"C:\Users\someone\AppData\Local\BrowserAI-test-scratch";

    private const string SharedBrowsers = @"C:\Users\someone\AppData\Local\BrowserAI\browsers";

    private static readonly WindowWatchContext Context = new(
        Host,
        [Repository, Repository + @"\.work\test-scratch", ProfileScratch],
        SharedBrowsers,
        new HashSet<(long Window, int ProcessId)> { (0x10010, 4242) });

    /// <summary>The watch counts what the suite started, by its three rules, and nothing else.</summary>
    [Test]
    public async Task TheClassifierCountsWhatTheSuiteStartedAndNothingElse()
    {
        // The host's own window, and the host with its creation time unread.
        await Assert.That(WindowWatch.Classify(Sighting(1000, 5000), Context)).IsEqualTo(WindowOwnership.Host);
        await Assert.That(WindowWatch.Classify(Sighting(1000, null), Context)).IsEqualTo(WindowOwnership.Host);

        // A pid the host had and somebody else has now: the same number, another creation time.
        await Assert.That(WindowWatch.Classify(Sighting(1000, 9000), Context)).IsEqualTo(WindowOwnership.NotOurs);

        // A grandchild by a live chain, each parent created before its child.
        await Assert.That(WindowWatch.Classify(Sighting(3000, 7000, ancestry: [new(2000, 6000), Host]), Context))
            .IsEqualTo(WindowOwnership.Descendant);

        // A chain through a reused pid is no descent: this "parent" was created after its child, so the real parent has
        // gone and a stranger has its number.
        await Assert.That(WindowWatch.Classify(Sighting(3000, 7000, ancestry: [new(2000, 8000), Host]), Context))
            .IsEqualTo(WindowOwnership.NotOurs);

        // A chain that never reaches the host, which is every other window on the PC, the host's own ancestors
        // included.
        await Assert.That(WindowWatch.Classify(Sighting(3000, 7000, ancestry: [new(2000, 6000), new(900, 100)]), Context))
            .IsEqualTo(WindowOwnership.NotOurs);
        await Assert.That(WindowWatch.Classify(Sighting(800, 4000, ancestry: [new(700, 3000)]), Context))
            .IsEqualTo(WindowOwnership.NotOurs);

        // An image under each suite root and no chain: the parent has gone.
        await Assert.That(WindowWatch.Classify(Sighting(5555, 7000, image: Repository + @"\src\BrowserAI\bin\Release\net11.0-windows\win-x64\publish\BrowserAI.Server.exe"), Context))
            .IsEqualTo(WindowOwnership.UnderSuiteRoot);
        await Assert.That(WindowWatch.Classify(Sighting(5555, 7000, image: ProfileScratch + @"\real-install-window-1\current\BrowserAI.exe"), Context))
            .IsEqualTo(WindowOwnership.UnderSuiteRoot);

        // Case and slashes do not matter; whole folder names do.
        await Assert.That(WindowWatch.Classify(Sighting(5555, 7000, image: "c:/source/sixfive7/browserai/x.exe"), Context))
            .IsEqualTo(WindowOwnership.UnderSuiteRoot);
        await Assert.That(WindowWatch.Classify(Sighting(5555, 7000, image: @"C:\Source\SixFive7\BrowserAI-other\x.exe"), Context))
            .IsEqualTo(WindowOwnership.NotOurs);

        // An image that could not be read, with nothing else to go on, is not the suite's.
        await Assert.That(WindowWatch.Classify(Sighting(5555, null, image: null), Context)).IsEqualTo(WindowOwnership.NotOurs);

        // Somebody else's editor.
        await Assert.That(WindowWatch.Classify(Sighting(6000, 7000, image: @"C:\Users\someone\AppData\Local\Programs\Microsoft VS Code\Code.exe"), Context))
            .IsEqualTo(WindowOwnership.NotOurs);

        // The shared browsers folder is never the suite's by path, because the user's own sessions run Chromium from it.
        // A browser the suite started still counts, through its chain.
        var wide = Context with { SuiteRoots = [@"C:\Users\someone\AppData\Local"] };
        var chrome = SharedBrowsers + @"\chromium-1245\chrome-win64\chrome.exe";

        await Assert.That(WindowWatch.Classify(Sighting(7777, 7000, image: chrome), wide)).IsEqualTo(WindowOwnership.NotOurs);
        await Assert.That(WindowWatch.Classify(Sighting(7777, 7000, image: chrome, ancestry: [Host]), wide)).IsEqualTo(WindowOwnership.Descendant);
        await Assert.That(WindowWatch.Classify(Sighting(7777, 7000, image: @"C:\Users\someone\AppData\Local\Elsewhere\x.exe"), wide))
            .IsEqualTo(WindowOwnership.UnderSuiteRoot);

        // A window that was visible before the run started counts for nobody. The same handle under another owner is a
        // new window.
        await Assert.That(WindowWatch.Classify(Sighting(4242, 7000, window: 0x10010, image: Repository + @"\x.exe"), Context))
            .IsEqualTo(WindowOwnership.Baseline);
        await Assert.That(WindowWatch.Classify(Sighting(4243, 7000, window: 0x10010, image: Repository + @"\x.exe"), Context))
            .IsEqualTo(WindowOwnership.UnderSuiteRoot);

        // Which of those the run has to answer for.
        await Assert.That(WindowWatch.IsOffence(WindowOwnership.Host)).IsTrue();
        await Assert.That(WindowWatch.IsOffence(WindowOwnership.Descendant)).IsTrue();
        await Assert.That(WindowWatch.IsOffence(WindowOwnership.UnderSuiteRoot)).IsTrue();
        await Assert.That(WindowWatch.IsOffence(WindowOwnership.Baseline)).IsFalse();
        await Assert.That(WindowWatch.IsOffence(WindowOwnership.NotOurs)).IsFalse();
    }

    /// <summary>
    /// The coverage row and the refusal say what the watch saw, and a shown window or a run nobody watched fails every
    /// run.
    /// </summary>
    /// <remarks>
    /// <c>CLEAN</c> says something about the screen, and a run whose hooks never went in cannot say it, so an unwatched
    /// run fails as well.
    /// </remarks>
    [Test]
    public async Task TheRowAndTheRefusalSayWhatTheWatchSaw()
    {
        var dialog = Sighting(3000, 7000, className: "#32770", title: "BrowserAI", ancestry: [Host], image: ProfileScratch + @"\real-install-window-1\current\BrowserAI.exe");

        var clean = new WindowWatchReading(true, null, "Default", 120, 7, 30, []);
        var shown = new WindowWatchReading(true, null, "Default", 121, 8, 30, [(dialog with { Kind = WindowEventKind.Shown }, WindowOwnership.Descendant)]);
        var unwatched = new WindowWatchReading(false, "SetWinEventHook refused", "<unread>", 0, 0, 0, []);

        await Assert.That(WindowWatch.Judge(clean)).IsEqualTo(WindowWatchVerdict.Clean);
        await Assert.That(WindowWatch.Judge(shown)).IsEqualTo(WindowWatchVerdict.Shown);
        await Assert.That(WindowWatch.Judge(unwatched)).IsEqualTo(WindowWatchVerdict.Unwatched);

        // Whether the run is for a release makes no difference.
        await Assert.That(WindowWatch.Decide(WindowWatchVerdict.Clean, isReleaseRun: false)).IsEqualTo(WindowWatchDecision.Proceed);
        await Assert.That(WindowWatch.Decide(WindowWatchVerdict.Clean, isReleaseRun: true)).IsEqualTo(WindowWatchDecision.Proceed);
        await Assert.That(WindowWatch.Decide(WindowWatchVerdict.Shown, isReleaseRun: false)).IsEqualTo(WindowWatchDecision.Refuse);
        await Assert.That(WindowWatch.Decide(WindowWatchVerdict.Shown, isReleaseRun: true)).IsEqualTo(WindowWatchDecision.Refuse);
        await Assert.That(WindowWatch.Decide(WindowWatchVerdict.Unwatched, isReleaseRun: false)).IsEqualTo(WindowWatchDecision.Refuse);
        await Assert.That(WindowWatch.Decide(WindowWatchVerdict.Unwatched, isReleaseRun: true)).IsEqualTo(WindowWatchDecision.Refuse);

        // Three words, none the start of another, so that a reader of a log can tell them apart.
        var words = new[] { WindowWatchVerdict.Clean, WindowWatchVerdict.Shown, WindowWatchVerdict.Unwatched }
            .Select(verdict => WindowWatch.StateWord(verdict).Trim())
            .ToList();

        await Assert.That(words.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(3);
        await Assert.That(words.Count(word => words.Exists(other => other != word && other.StartsWith(word, StringComparison.Ordinal)))).IsEqualTo(0);

        var cleanRow = WindowWatch.RowFor(clean);

        await Assert.That(cleanRow).Contains(WindowWatch.CleanState);
        await Assert.That(cleanRow).Contains("'Default'");
        await Assert.That(cleanRow).DoesNotContain("⚠️");

        // The window by class, title, image and reason, and the warning.
        var shownRow = WindowWatch.RowFor(shown);

        await Assert.That(shownRow).Contains(WindowWatch.ShownState);
        await Assert.That(shownRow).Contains("#32770 'BrowserAI'");
        await Assert.That(shownRow).Contains(@"real-install-window-1\current\BrowserAI.exe");
        await Assert.That(shownRow).Contains("a descendant of the test host");
        await Assert.That(shownRow).Contains("⚠️");
        await Assert.That(shownRow).DoesNotContain(WindowWatch.CleanState);

        await Assert.That(WindowWatch.RowFor(unwatched)).Contains(WindowWatch.UnwatchedState);
        await Assert.That(WindowWatch.RowFor(unwatched)).Contains("SetWinEventHook refused");

        // The release variable is not named, because leaving it out does not help.
        await Assert.That(WindowWatch.RowFor(unwatched)).DoesNotContain(SuiteEnvironment.ReleaseRunVariable);

        // The refusal names the window, and only the refusal has the marker.
        await Assert.That(WindowWatch.Refusal(shown, isReleaseRun: false)).Contains("#32770");
        await Assert.That(WindowWatch.Refusal(shown, isReleaseRun: false)).Contains(WindowWatch.RefusalMarker);
        await Assert.That(WindowWatch.Refusal(clean, isReleaseRun: true)).IsNull();
        // An unwatched run is refused with the reason the hooks gave, in the same words for a release run and any
        // other.
        await Assert.That(WindowWatch.Refusal(unwatched, isReleaseRun: false)).Contains("SetWinEventHook refused");
        await Assert.That(WindowWatch.Refusal(unwatched, isReleaseRun: true)).IsEqualTo(WindowWatch.Refusal(unwatched, isReleaseRun: false));
        await Assert.That(WindowWatch.Refusal(unwatched, isReleaseRun: false)).DoesNotContain(SuiteEnvironment.ReleaseRunVariable);
        await Assert.That(WindowWatch.RowFor(shown)).DoesNotContain(WindowWatch.RefusalMarker);
    }

    /// <summary>This run is watched, from the desktop its host runs on.</summary>
    /// <remarks>Without this, a <c>CLEAN</c> row could come from a watch whose hooks never went in.</remarks>
    [Test]
    public async Task ThisRunIsWatched()
    {
        var reading = WindowWatch.Reading;

        await Assert.That(reading.Watched).IsTrue().Because(reading.Failure ?? "the watch reported no failure and no success");
        await Assert.That(reading.Desktop).IsNotEqualTo("<unread>");
        await Assert.That(WindowWatch.CoverageRow).Contains(WindowWatch.Title);
    }

    /// <summary>
    /// A child run on a private desktop shows one window, exits with 10 and names its class, and this run never sees
    /// the window.
    /// </summary>
    /// <remarks>
    /// A quiet PC gives <c>CLEAN</c> whether or not the hooks work, so a refusal has to be made to happen. The child is
    /// this same test host, filtered to
    /// <see cref="APlantedArmShowsOneWindowOnlyInAChildThatAsksForIt"/>, which passes, so only the child's session hook
    /// can fail it. A session hook that throws gives exit code 10, and a failed test gives 2.
    /// </remarks>
    [Test]
    public async Task AChildRunThatShowsAWindowExitsTenNamesItsClassAndThisRunNeverSeesIt()
    {
        // Only the child has this variable, and it must not start another child.
        if (Environment.GetEnvironmentVariable(WindowWatch.PlantVariable) is { Length: > 0 })
        {
            await Assert.That(SuiteCoverage.ProbeReportFile).IsNotNull();
            return;
        }

        var host = Path.Combine(AppContext.BaseDirectory, "BrowserAI.Tests.exe");

        await Assert.That(File.Exists(host)).IsTrue().Because(host);

        using var scratch = await ScratchDirectory.CreateAsync("window-watch-child");

        var className = $"BrowserAI_SuiteShownWindow_{Guid.NewGuid():N}";
        const string Filter = "/*/*/WindowWatchTests/" + nameof(APlantedArmShowsOneWindowOnlyInAChildThatAsksForIt);

        var environment = PublishedSlice.InheritedEnvironment();
        environment[SuiteFilter.ProbeVariable] = Path.Combine(scratch.Path, "filter.txt");
        environment[WindowWatch.PlantVariable] = className;

        // The child has to be refused for its window and nothing else, so it is never a release run.
        _ = environment.Remove(SuiteEnvironment.ReleaseRunVariable);

        using var desktop = PrivateDesktop.Create("window-watch");
        using var job = JobObject.CreateKillOnClose();
        using var child = await desktop.LaunchAsync(job, host, ["--disable-logo", "--treenode-filter", Filter], AppContext.BaseDirectory, environment);

        var standardOutput = ReadToEndAsync(child.StandardOutput);
        var standardError = ReadToEndAsync(child.StandardError);

        // This bound only catches a hang: the child runs one test.
        var exited = await child.WaitForExitAsync(TestDefaults.ProcessHang);

        await Assert.That(exited).IsTrue().Because("a child test host running one arm that has not exited inside the suite's own hang detector is a hang");

        var console = await standardOutput + await standardError;

        await Assert.That(child.TryReadExitCode()).IsEqualTo(10).Because(console);
        await Assert.That(console).Contains(WindowWatch.RefusalMarker).Because(console);
        await Assert.That(console).Contains(className).Because(console);

        // The child's own coverage block, written before the refusal, names the window.
        var block = await File.ReadAllTextAsync(Path.Combine(scratch.Path, "suite-coverage.txt"));

        await Assert.That(block).Contains(WindowWatch.ShownState).Because(block);
        await Assert.That(block).Contains(className).Because(block);
        await Assert.That(block).Contains(desktop.Name).Because(block);

        // The hooks of the default desktop cannot see a private one, which every launch on a private desktop in this
        // suite relies on.
        await Assert.That(WindowWatch.SawClass(className)).IsFalse();
    }

    /// <summary>
    /// In a child run that asks for it, one window is shown and seen by that run's own watch. In any other run nothing
    /// is shown.
    /// </summary>
    /// <remarks>It passes in both cases: the child is failed by its session hook.</remarks>
    [Test]
    public async Task APlantedArmShowsOneWindowOnlyInAChildThatAsksForIt()
    {
        var className = Environment.GetEnvironmentVariable(WindowWatch.PlantVariable);

        if (className is not { Length: > 0 })
        {
            // Any other run: nothing is started.
            await Assert.That(className).IsNull();
            return;
        }

        // The child's scratch folder is its parent's, found through the path of the probe report. ScratchRoot is not used
        // here, because it would clear away the parent's live folders.
        var directory = Path.GetDirectoryName(SuiteCoverage.ProbeReportFile)
            ?? throw new InvalidOperationException("The planted arm runs only in a child that was handed a probe report path.");

        var report = Path.Combine(directory, "shown-window.json");

        using var scope = new JobObjectScope();

        _ = await scope.LaunchAsync(
            Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe"),
            directory,
            "window-show",
            className,
            "BrowserAI suite window probe",
            report);

        var published = await ProbeReport.ReadAsync(report, TestDefaults.ProcessHang);

        await Assert.That((string?)published["error"]).IsNull();
        await Assert.That((bool?)published["visible"]).IsTrue();

        // The event arrives a little later. The wait is shorter than the parent's wait for this child, which is
        // ProcessHang: with the same length, a watch that sees nothing would show as a hang of the child and not as this
        // failure.
        var deadline = DateTime.UtcNow + TestDefaults.InProcessHang;

        while (!WindowWatch.SawClass(className) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        await Assert.That(WindowWatch.SawClass(className)).IsTrue();
    }

    private static async Task<string> ReadToEndAsync(Stream stream)
    {
        using var reader = new StreamReader(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);

        return await reader.ReadToEndAsync();
    }

    private static WindowSighting Sighting(
        int processId,
        long? created,
        IReadOnlyList<ProcessMark>? ancestry = null,
        string? image = null,
        long window = 0x20020,
        string className = "SomeClass",
        string title = "a window") =>
        new(
            WindowEventKind.Shown,
            window,
            processId,
            created,
            ThreadId: 1,
            className,
            title,
            "10,10 300x200",
            image,
            new DateTime(2026, 9, 24, 12, 0, 0, DateTimeKind.Utc),
            ancestry ?? []);
}
