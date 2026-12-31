// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Text.RegularExpressions;
using BrowserAI.Hosting;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The session's own hooks: they take the run's readings, print what the run exercised, and
/// fail the run when a reading forbids it.
/// </summary>
/// <remarks>
/// The run summary's counts do not show what was exercised: a run without a browser can end
/// with the same numbers and exit code as one that drove a real Chromium. So the run says it
/// in words.
/// </remarks>
internal static class SuiteCoverage
{
    /// <summary>
    /// Where this process writes what it read when it is the filtered child, and
    /// <see langword="null"/> in an ordinary run.
    /// </summary>
    /// <remarks>
    /// Declared above <see cref="ReportPath"/>, which reads it: static initialisers run in the
    /// order of the text.
    /// </remarks>
    public static string? ProbeReportFile { get; } = Environment.GetEnvironmentVariable(SuiteFilter.ProbeVariable);

    /// <summary>The coverage block's copy on disk.</summary>
    /// <remarks>
    /// A filtered child writes its copy beside its own report. In the repository's folder it would
    /// overwrite its parent's block while the parent is still running. A quick check has a file of its
    /// own, because a gate may run beside it.
    /// </remarks>
    public static string ReportPath { get; } = ProbeReportFile is { Length: > 0 } probe
        ? ChildTestHost.BlockIn(Path.GetDirectoryName(probe)!)
        : Path.Combine(RepositoryLayout.Root.FullName, ".work", QuickCheck.IsOn ? "quick-check.txt" : "suite-coverage.txt");

    /// <summary>Takes the filter reading before anything else runs.</summary>
    /// <remarks>
    /// TUnit fills the contexts before it runs a hook. A filter read before that is
    /// <see langword="null"/>, just like that of a run that has no filter.
    /// </remarks>
    [Before(TestSession)]
    public static void ReadWhetherThisRunWasFiltered() => SuiteFilter.Take();

    /// <summary>Compares the published program with the tree before the first test asks for it.</summary>
    /// <remarks>
    /// A hook, because <see cref="PublishedSlice.EnsureFresh"/> has to answer without waiting for files.
    /// </remarks>
    [Before(TestSession)]
    public static Task CompareThePublishWithTheTreeAsync() => PublishedSlice.CompareAsync();

    /// <summary>Takes the machine's commit charge before the first test runs.</summary>
    /// <remarks>
    /// Read on first use, it would show the suite halfway through itself. See
    /// <see cref="CommitCharge"/>.
    /// </remarks>
    [Before(TestSession)]
    public static void TakeTheCommitChargeReading() => CommitCharge.TakeTheStartReading();

    /// <summary>Takes the window baseline and starts the watch before the first test runs.</summary>
    /// <remarks>
    /// A session hook, so no filter can deselect it. See <see cref="WindowWatch"/>.
    /// </remarks>
    [Before(TestSession)]
    public static Task WatchForWindowsAsync() => WindowWatch.StartAsync();

    /// <summary>
    /// Starts the scan for a Firefox of the suite's in safe mode before the first test runs.
    /// </summary>
    /// <remarks>
    /// A session hook, so no filter can deselect it. See <see cref="SafeModeWatch"/>.
    /// </remarks>
    [Before(TestSession)]
    public static void WatchForFirefoxInSafeMode() => SafeModeWatch.Start();

    /// <summary>
    /// Takes <c>.work\installer.lock</c> for the whole session, or finds that the holder that
    /// started this run has it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It waits up to <see cref="TestDefaults.InstallerLockWait"/> for a live holder and takes over
    /// from a dead one. A run that could not take the lock runs no installer test. See
    /// <see cref="InstallerLock"/>. A quick check runs none either, so it neither takes the lock nor
    /// waits for it.
    /// </para>
    /// <para>
    /// Give this hook no cancellation token. TUnit 1.95 limits a hook to five minutes, and applies
    /// the limit only by cancelling the token it hands to the hook's body, so with a token the wait
    /// would be cut short.
    /// </para>
    /// </remarks>
    [Before(TestSession)]
    public static async Task TakeTheInstallerLock() => await (QuickCheck.IsOn ? Task.CompletedTask : InstallerLock.TakeAsync());

    /// <summary>
    /// Records this test host for the clearance before the first test starts a relay.
    /// </summary>
    /// <remarks>
    /// Every relay the run starts keys its tool-list record by this test host, and the clearance
    /// snapshot names a record left behind for a test host recorded here. See
    /// <see cref="SuiteToolLists"/>.
    /// </remarks>
    [Before(TestSession)]
    public static Task RecordThisTestHostForTheClearanceAsync() => SuiteToolLists.RecordThisTestHostAsync();

    /// <summary>Writes the coverage block at the end of the session, and refuses the run where it has to.</summary>
    [After(TestSession)]
    public static async Task ReportWhatThisRunExercised()
    {
        // First, so that the windows row covers the whole run: the closing sweep counts anything of
        // the suite's that is still open.
        await WindowWatch.StopAsync();

        // Its closing scan reads any process that started after the last tick.
        await SafeModeWatch.StopAsync();

        // Every test has ended and closed the job of each relay it started, so no relay writes
        // another record. The clearance snapshot names a record this cannot remove.
        _ = await SuiteToolLists.RemoveThisTestHostsRecordsAsync();

        // Only a whole run of this checkout. A test host that a test starts, a filter and a quick check each run a part,
        // beside other things or beside nothing, and their times would stand as the best ones.
        if (SuiteFilter.Verdict is SuiteFilterVerdict.NotFiltered && ProbeReportFile is null && !QuickCheck.IsOn)
        {
            await SuiteTimes.KeepAsync(TestSessionContext.Current?.AllTests ?? []);
        }

        var summary = await SuiteEnvironment.SummaryAsync(onlyWhatWasAsked: QuickCheck.IsOn);

        // Console.WriteLine does not reach the output from a session hook: the platform replaces
        // Console.Out for the session and gives captured text to tests, and a hook is no test. So this
        // writes to the real standard output handle and leaves it open for the run summary. That
        // reaches a direct run of the test executable and not `dotnet test`, which does not forward the
        // test host's console (TUnit 1.65). A gate run therefore reads the file at ReportPath. The pump
        // writes the handle on a thread of its own, so no pool thread is blocked.
        await WriteLineAsync(Console.OpenStandardOutput(), summary);

        await (TestSessionContext.Current?.OutputWriter.WriteLineAsync(summary) ?? Task.CompletedTask);

        try
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(ReportPath)!);

            // Moved into place, so that a write that fails leaves no part of a block for a gate to read.
            await TextRecord.WriteAsync(ReportPath, summary + Environment.NewLine);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // It fails no run by itself. A gate needs the file, and its driver ends red without it, so the reason has to
            // stand where the driver's log has it.
            await WriteLineAsync(Console.OpenStandardError(), $"The coverage block could not be written to '{ReportPath}': {failure.Message}");
        }

        // The child writes what it read before the refusal below throws, because a refused run has to
        // be readable. It stands here and not in a test, because a filter could leave the test out.
        if (ProbeReportFile is { Length: > 0 } probe)
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(probe)!);
            await File.WriteAllTextAsync(probe, SuiteFilter.Describe(SuiteFilter.Reading, SuiteEnvironment.IsReleaseRun));
        }

        // Before the refusal throws, so that a refused run still lets the next one in, and after the
        // block is written, so that the block says what this run held.
        await InstallerLock.ReleaseAsync();

        RefuseWhatThisRunsOwnReadingsForbid(
        [
            await SuiteEnvironment.RefusalForWhatThisRunReadAsync(),
            QuickCheck.Refusal(QuickCheck.IsOn, SuiteEnvironment.IsReleaseRun, SuiteFilter.Verdict),
            QuickCheck.BrokenPromise(QuickCheck.Promised, SuiteCases.Tests(), SuiteCases.TestsOfTheSession(TestSessionContext.Current?.AllTests ?? [])),
            SuiteFilter.Verdict is SuiteFilterVerdict.NotFiltered
                ? await SuiteCases.CompareAsync(SuiteCases.OfTheSession(TestSessionContext.Current?.AllTests ?? []))
                : null,
        ]);
    }

    private static async Task WriteLineAsync(Stream handle, string text)
    {
#pragma warning disable CA2000 // The pump disposes the stream it wraps.
        await using var pump = BrowserAI.Protocol.StdioChannel.PumpWrites(handle);
#pragma warning restore CA2000
        await pump.WriteAsync(new UTF8Encoding(false).GetBytes(text + Environment.NewLine));
        await pump.FlushAsync();
    }

    /// <summary>
    /// Fails the whole run when one of its own readings forbids it. All the refusals travel in one
    /// exception.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A release run may not be filtered. In every mode a run fails when a process of its own put a
    /// window on the screen or took the foreground, when a Firefox of its own started in safe mode,
    /// when it could not tell whether a client is installed, when something it needs is half
    /// installed, when a full run has other test cases than the committed list, when a quick check
    /// has other tests than the groups it names, and when a process it started reached an AI app's
    /// settings without a test's own folders.
    /// </para>
    /// <para>
    /// Called from a session hook because a filter can deselect a test and cannot deselect a hook.
    /// An exception from the hook makes the test host exit with a code other than zero (10 in TUnit
    /// 1.65). It is thrown after the block is written, because a refused run is read from that
    /// block. A run that never starts a session is refused by nothing.
    /// </para>
    /// </remarks>
    private static void RefuseWhatThisRunsOwnReadingsForbid(IEnumerable<string?> readings)
    {
        var refusals = new List<string>();

        if (SuiteFilter.Decision is SuiteFilterDecision.Refuse)
        {
            refusals.Add(SuiteFilter.Refusal(SuiteFilter.Reading, SuiteEnvironment.IsReleaseRun));
        }

        if (WindowWatch.Refusal(WindowWatch.Reading) is { } windows)
        {
            refusals.Add(windows);
        }

        if (SafeModeWatch.Refusal(SafeModeWatch.Reading) is { } safeMode)
        {
            refusals.Add(safeMode);
        }

        refusals.AddRange(readings.OfType<string>());

        if (HomeCanaries.Refusal(HomeCanaries.Reached()) is { } reached)
        {
            refusals.Add(reached);
        }

        HomeCanaries.RemoveWhenEmpty();

        if (refusals.Count is not 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine + Environment.NewLine, refusals));
        }
    }
}

/// <summary>
/// The rules that make a run without a browser, a client or a published binary tell itself
/// apart from a full one.
/// </summary>
/// <remarks>
/// The assertions are about the mechanism and not about the machine, because the suite has to
/// run on a clean clone. The decisions are pure functions, so an ordinary run drives the release
/// branch as well.
/// </remarks>
internal sealed partial class SuiteCoverageTests
{
    /// <summary>
    /// A release run refuses what an ordinary run skips, and a partial installation fails either
    /// way.
    /// </summary>
    [Test]
    public async Task AReleaseRunFailsWhereAnOrdinaryRunSkips()
    {
        await Assert.That(SuiteEnvironment.Decide(CapabilityState.Present, isReleaseRun: false)).IsEqualTo(CapabilityVerdict.Proceed);
        await Assert.That(SuiteEnvironment.Decide(CapabilityState.Present, isReleaseRun: true)).IsEqualTo(CapabilityVerdict.Proceed);

        await Assert.That(SuiteEnvironment.Decide(CapabilityState.AbsentAsAWhole, isReleaseRun: false)).IsEqualTo(CapabilityVerdict.Skip);
        await Assert.That(SuiteEnvironment.Decide(CapabilityState.AbsentAsAWhole, isReleaseRun: true)).IsEqualTo(CapabilityVerdict.Fail);

        // A publish folder without a binary, or a payload folder without payload.json, is a broken
        // build and not a clean clone.
        await Assert.That(SuiteEnvironment.Decide(CapabilityState.Partial, isReleaseRun: false)).IsEqualTo(CapabilityVerdict.Fail);
        await Assert.That(SuiteEnvironment.Decide(CapabilityState.Partial, isReleaseRun: true)).IsEqualTo(CapabilityVerdict.Fail);

        // RegisterAI was asked about a client and gave no answer: the client is not known to be
        // absent, so this is never a skip.
        await Assert.That(SuiteEnvironment.Decide(CapabilityState.Unknown, isReleaseRun: false)).IsEqualTo(CapabilityVerdict.Fail);
        await Assert.That(SuiteEnvironment.Decide(CapabilityState.Unknown, isReleaseRun: true)).IsEqualTo(CapabilityVerdict.Fail);
    }

    /// <summary>
    /// A run that could not tell whether a client is installed fails in every mode and says which,
    /// and no other state fails it.
    /// </summary>
    /// <remarks>
    /// Read as "not installed", a question that ran out of time would skip the tests that need a
    /// real client.
    /// </remarks>
    [Test]
    public async Task ARunThatCouldNotTellWhetherAClientIsInstalledFailsInEveryModeAndSaysWhich()
    {
        const string Witness = @"claude.exe, could not tell: RegisterAI at 'C:\scripted\RegisterAI.exe' was asked twice";

        var refusal = SuiteEnvironment.CouldNotTellRefusal(
        [
            (SuiteCapability.PublishedSlice, CapabilityState.Present, string.Empty),
            (SuiteCapability.ClientCommandLine, CapabilityState.Unknown, Witness),
            (SuiteCapability.CodexCommandLine, CapabilityState.AbsentAsAWhole, string.Empty),
        ]);

        await Assert.That(refusal).IsNotNull();
        await Assert.That(refusal!).Contains("client CLI");
        await Assert.That(refusal).Contains(Witness);
        await Assert.That(refusal).DoesNotContain("Codex CLI").Because("a client that was found absent is not one the run could not tell about");

        foreach (var state in new[] { CapabilityState.Present, CapabilityState.AbsentAsAWhole, CapabilityState.Partial })
        {
            await Assert.That(SuiteEnvironment.CouldNotTellRefusal([(SuiteCapability.ClientCommandLine, state, "a witness")]))
                .IsNull()
                .Because($"{state} is an answer, and the run has its own verdict for it");
        }

        // The coverage block has a word of its own for it, as wide as the others.
        await Assert.That(SuiteEnvironment.StateWord(CapabilityState.Unknown)).IsEqualTo("UNKNOWN");
        await Assert.That(SuiteEnvironment.StateWord(CapabilityState.Partial)).IsEqualTo("PARTIAL");

        foreach (var state in Enum.GetValues<CapabilityState>())
        {
            await Assert.That(SuiteEnvironment.StateWord(state).Length).IsEqualTo(SuiteEnvironment.StateWord(CapabilityState.Present).Length);
        }
    }

    /// <summary>
    /// A run on a machine where something is half installed fails in every mode, says which, and says
    /// what to do. No other state does that.
    /// </summary>
    /// <remarks>
    /// Without it such a run was as green as one on a machine without the thing, as long as no test
    /// asked for it.
    /// </remarks>
    [Test]
    public async Task ARunWhereSomethingIsHalfInstalledFailsInEveryModeAndSaysWhatToDo()
    {
        const string Witness = "the browser's folder is there and chrome.exe is not in it";

        var refusal = SuiteEnvironment.HalfThereRefusal(
        [
            (SuiteCapability.PublishedSlice, CapabilityState.Present, string.Empty),
            (SuiteCapability.ProvisionedChromium, CapabilityState.Partial, Witness),
            (SuiteCapability.ProvisionedFirefox, CapabilityState.AbsentAsAWhole, string.Empty),
        ]);

        await Assert.That(refusal).IsNotNull();
        await Assert.That(refusal!).Contains("Chromium: " + Witness);
        await Assert.That(refusal).Contains(SuiteEnvironment.RemedyFor(SuiteCapability.ProvisionedChromium));
        await Assert.That(refusal).DoesNotContain("Firefox").Because("something that is not there at all is not half there");

        foreach (var state in new[] { CapabilityState.Present, CapabilityState.AbsentAsAWhole, CapabilityState.Unknown })
        {
            await Assert.That(SuiteEnvironment.HalfThereRefusal([(SuiteCapability.ProvisionedChromium, state, "a witness")]))
                .IsNull()
                .Because($"{state} is not a broken installation");
        }
    }

    /// <summary>
    /// The block tells a test that was skipped from one that ran and left out a part, and neither run
    /// is called whole.
    /// </summary>
    /// <remarks>
    /// The test runner counts the second kind as passed, so only the block can say that it checked less.
    /// </remarks>
    [Test]
    public async Task TheLastLinesTellASkippedTestFromOneThatLeftOutAPart()
    {
        var whole = SuiteEnvironment.ClosingLines(degraded: 0, partly: 0, unknown: 0, absent: 0, isReleaseRun: false, isQuickCheck: false, SuiteFilterVerdict.NotFiltered);
        await Assert.That(whole).Contains("exercised every layer");

        // A run that was filtered, or that cannot say whether it was, left out what its filter left out.
        foreach (var filter in new[] { SuiteFilterVerdict.Filtered, SuiteFilterVerdict.Unread, SuiteFilterVerdict.Disagreed })
        {
            await Assert.That(SuiteEnvironment.ClosingLines(degraded: 0, partly: 0, unknown: 0, absent: 0, isReleaseRun: false, isQuickCheck: false, filter))
                .DoesNotContain("exercised every layer")
                .And.Contains("The row `filter` above says why.");
        }

        var skipped = SuiteEnvironment.ClosingLines(degraded: 2, partly: 0, unknown: 0, absent: 1, isReleaseRun: false, isQuickCheck: false, SuiteFilterVerdict.NotFiltered);
        await Assert.That(skipped).Contains("2 tests did not run");

        var less = SuiteEnvironment.ClosingLines(degraded: 0, partly: 2, unknown: 0, absent: 1, isReleaseRun: false, isQuickCheck: false, SuiteFilterVerdict.NotFiltered);
        await Assert.That(less).Contains("2 tests ran without a part");
        await Assert.That(less).DoesNotContain("SKIPPED");
        await Assert.That(less).DoesNotContain("every layer");

        // A release run fails both kinds, so it counts them together.
        var release = SuiteEnvironment.ClosingLines(degraded: 2, partly: 1, unknown: 0, absent: 1, isReleaseRun: true, isQuickCheck: false, SuiteFilterVerdict.NotFiltered);
        await Assert.That(release).Contains("DEGRADED RELEASE RUN: 3 tests");

        // Nobody could tell about one, which the lines above these already say.
        await Assert.That(SuiteEnvironment.ClosingLines(degraded: 0, partly: 0, unknown: 1, absent: 0, isReleaseRun: false, isQuickCheck: false, SuiteFilterVerdict.NotFiltered)).IsEmpty();

        // A quick check never claims the whole, whatever it did not read.
        await Assert.That(SuiteEnvironment.ClosingLines(degraded: 0, partly: 0, unknown: 0, absent: 0, isReleaseRun: false, isQuickCheck: true, SuiteFilterVerdict.Filtered)).Contains("only what it ran");
    }

    /// <summary>
    /// The suite's question which clients are installed is asked once more with a longer limit when
    /// the first one runs out of time, and the second answer counts.
    /// </summary>
    /// <remarks>
    /// The first question has the product's own limits. The second gives RegisterAI a longer
    /// <c>--timeout</c> and waits further past it, so that RegisterAI's own limit ends the run first.
    /// </remarks>
    [Test]
    public async Task AClientQuestionThatRunsOutOfTimeIsAskedOnceMoreWithALongerLimit()
    {
        _ = Patience.KeepApart();

        var tool = new ScriptedRegisterAi(
            TimedOutRun,
            StatusAnswer((ClaudeId, ScriptedClaude, null), (CodexId, null, "Codex was not found on this machine.")));

        var found = await SuiteEnvironment.FindClientsAsync(tool);

        await Assert.That(tool.Calls.Count).IsEqualTo(2).Because("the first ask ran out of time and the question is asked once more");
        await Assert.That(FakeRegisterAi.Option(tool.Calls[0].Arguments, "--timeout")).IsEqualTo(WholeSeconds(Registration.McpRegistrar.ToolTimeout));
        await Assert.That(tool.Calls[0].Budget).IsEqualTo(ProcessBounds.RegisterAiBudget);
        await Assert.That(FakeRegisterAi.Option(tool.Calls[1].Arguments, "--timeout")).IsEqualTo(WholeSeconds(SuiteEnvironment.SecondAskTimeout));
        await Assert.That(tool.Calls[1].Budget).IsEqualTo(SuiteEnvironment.SecondAskWait);

        // Longer, and with more room past RegisterAI's own limit than the product leaves.
        await Assert.That(SuiteEnvironment.SecondAskTimeout).IsGreaterThan(Registration.McpRegistrar.ToolTimeout);
        await Assert.That(SuiteEnvironment.SecondAskWait - SuiteEnvironment.SecondAskTimeout)
            .IsGreaterThan(ProcessBounds.RegisterAiBudget - Registration.McpRegistrar.ToolTimeout);

        await Assert.That(found.Claude.State).IsEqualTo(CapabilityState.Present);
        await Assert.That(found.Claude.Path).IsEqualTo(ScriptedClaude);
        await Assert.That(found.Claude.Why).Contains("second").Because("the coverage block says when the answer took a second ask");
        await Assert.That(found.Codex.State).IsEqualTo(CapabilityState.AbsentAsAWhole);
        await Assert.That(found.Codex.Why).IsEqualTo("Codex was not found on this machine.");
    }

    /// <summary>
    /// A question that gets no readable answer cannot tell, and an answer that finds no client
    /// means that the client is absent, and is not asked again.
    /// </summary>
    [Test]
    public async Task AClientQuestionWithNoAnswerCannotTellAndOneThatFindsNoClientIsAnAbsence()
    {
        _ = Patience.KeepApart();

        // Out of time twice.
        var twice = new ScriptedRegisterAi(TimedOutRun, TimedOutRun);
        var outOfTime = await SuiteEnvironment.FindClientsAsync(twice);

        await Assert.That(twice.Calls.Count).IsEqualTo(2);
        await Assert.That(outOfTime.Claude.State).IsEqualTo(CapabilityState.Unknown);
        await Assert.That(outOfTime.Codex.State).IsEqualTo(CapabilityState.Unknown);
        await Assert.That(outOfTime.Claude.Why).Contains("asked twice");

        // Not started at all: asked once, because a longer limit does not start it either.
        var unstarted = new ScriptedRegisterAi(new Registration.ToolRun(null, string.Empty, string.Empty, TimedOut: false, Failure: "Access is denied."));
        var refused = await SuiteEnvironment.FindClientsAsync(unstarted);

        await Assert.That(unstarted.Calls.Count).IsEqualTo(1);
        await Assert.That(refused.Claude.State).IsEqualTo(CapabilityState.Unknown);
        await Assert.That(refused.Claude.Why).Contains("Access is denied.");

        // An answer with no result for a client says nothing about that client.
        var half = new ScriptedRegisterAi(StatusAnswer((ClaudeId, ScriptedClaude, null)));
        var oneOfTwo = await SuiteEnvironment.FindClientsAsync(half);

        await Assert.That(oneOfTwo.Claude.State).IsEqualTo(CapabilityState.Present);
        await Assert.That(oneOfTwo.Codex.State).IsEqualTo(CapabilityState.Unknown);

        // An answer that finds neither.
        var neither = new ScriptedRegisterAi(StatusAnswer((ClaudeId, null, "Claude Code was not found."), (CodexId, null, "Codex was not found.")));
        var absent = await SuiteEnvironment.FindClientsAsync(neither);

        await Assert.That(neither.Calls.Count).IsEqualTo(1);
        await Assert.That(absent.Claude.State).IsEqualTo(CapabilityState.AbsentAsAWhole);
        await Assert.That(absent.Claude.Why).IsEqualTo("Claude Code was not found.");
        await Assert.That(absent.Codex.State).IsEqualTo(CapabilityState.AbsentAsAWhole);

        // An answer that finds both.
        var both = new ScriptedRegisterAi(StatusAnswer((ClaudeId, ScriptedClaude, null), (CodexId, ScriptedCodex, null)));
        var present = await SuiteEnvironment.FindClientsAsync(both);

        await Assert.That(both.Calls.Count).IsEqualTo(1);
        await Assert.That(present.Claude).IsEqualTo(new ClientAnswer(ScriptedClaude, string.Empty, Told: true));
        await Assert.That(present.Codex).IsEqualTo(new ClientAnswer(ScriptedCodex, string.Empty, Told: true));
    }

    private static string ClaudeId => TestApps.ClaudeCode.Key;

    private static string CodexId => TestApps.Codex.Key;

    private const string ScriptedClaude = @"C:\scripted\claude.exe";

    private const string ScriptedCodex = @"C:\scripted\codex.exe";

    /// <summary>A run of RegisterAI that ran out of time.</summary>
    private static Registration.ToolRun TimedOutRun { get; } = new(null, string.Empty, string.Empty, TimedOut: true, Failure: null);

    /// <summary>The run of RegisterAI that prints a status document with one result per client.</summary>
    private static Registration.ToolRun StatusAnswer(params (string Client, string? Path, string? Error)[] results) =>
        new(
            0,
            new System.Text.Json.Nodes.JsonObject
            {
                ["tool"] = "registerai",
                ["version"] = "1.0.0",
                ["schema"] = Registration.ToolDocuments.Schema,
                ["verb"] = "status",
                ["dryRun"] = false,
                ["exitCode"] = 0,
                ["error"] = null,
                ["server"] = null,
                ["results"] = new System.Text.Json.Nodes.JsonArray(
                [
                    .. results.Select(result => (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject
                    {
                        ["harness"] = result.Client,
                        ["harnessName"] = result.Client,
                        ["harnessPath"] = result.Path,
                        ["config"] = @"C:\scripted\settings",
                        ["state"] = "absent",
                        ["command"] = null,
                        ["args"] = new System.Text.Json.Nodes.JsonArray(),
                        ["env"] = new System.Text.Json.Nodes.JsonArray(),
                        ["resolvesTo"] = null,
                        ["enabled"] = null,
                        ["toolApproval"] = null,
                        ["settings"] = null,
                        ["advice"] = new System.Text.Json.Nodes.JsonArray(),
                        ["error"] = result.Error,
                    }),
                ]),
            }.ToJsonString(),
            string.Empty,
            TimedOut: false,
            Failure: null);

    /// <summary>A span as RegisterAI's <c>--timeout</c> takes it.</summary>
    private static string WholeSeconds(TimeSpan span) => span.TotalSeconds.ToString("F0", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A RegisterAI that gives one prepared answer per call and records every call.</summary>
    /// <param name="runs">What each call answers, in order.</param>
    private sealed class ScriptedRegisterAi(params Registration.ToolRun[] runs) : Registration.IRegisterAi
    {
        private readonly Queue<Registration.ToolRun> _runs = new(runs);

        /// <inheritdoc/>
        public string Executable => @"C:\scripted\RegisterAI.exe";

        /// <summary>Every call: its command line and how long it would have been waited for.</summary>
        public List<(IReadOnlyList<string> Arguments, TimeSpan Budget)> Calls { get; } = [];

        /// <inheritdoc/>
        public Task<Registration.ToolRun> RunAsync(IReadOnlyList<string> arguments, TimeSpan budget)
        {
            Calls.Add((arguments, budget));
            return Task.FromResult(_runs.Dequeue());
        }
    }

    /// <summary>The coverage block names every capability, its state, and whether this is a release run.</summary>
    [Test]
    public async Task TheCoverageBlockStatesWhatWasExercised()
    {
        // The end reading the block printed, so that the band below is judged on the same numbers.
        var printed = CommitCharge.CapturePrinted();

        // A machine that has some and lacks others, in each way there is, so that a row that shows another
        // capability's reading is not the row it should be.
        (SuiteCapability Capability, string Title, CapabilityState State, string Word)[] machine =
        [
            (SuiteCapability.PublishedSlice, "published slice", CapabilityState.Partial, "PARTIAL"),
            (SuiteCapability.RepositoryPayload, "repository payload", CapabilityState.AbsentAsAWhole, "ABSENT "),
            (SuiteCapability.ProvisionedChromium, "Chromium", CapabilityState.Present, "PRESENT"),
            (SuiteCapability.ProvisionedFirefox, "Firefox", CapabilityState.AbsentAsAWhole, "ABSENT "),
            (SuiteCapability.PackagedRelease, "packed release", CapabilityState.Present, "PRESENT"),
            (SuiteCapability.ShippingRelease, "shipping release", CapabilityState.AbsentAsAWhole, "ABSENT "),
            (SuiteCapability.ClientCommandLine, "client CLI", CapabilityState.Unknown, "UNKNOWN"),
            (SuiteCapability.CodexCommandLine, "Codex CLI", CapabilityState.Present, "PRESENT"),
            (SuiteCapability.ReleaseInstaller, "release installer", CapabilityState.AbsentAsAWhole, "ABSENT "),
            (SuiteCapability.Git, "git", CapabilityState.Present, "PRESENT"),
        ];

        SuiteEnvironment.InsteadOfTheMachine = new MadeUpReadings(machine.ToDictionary(static row => row.Capability, static row => (row.State, $"made up for {row.Capability}")));

        var summary = await SuiteEnvironment.SummaryAsync();
        var lines = summary.Split('\n');

        await Assert.That(machine.Select(static row => row.Capability)).IsEquivalentTo(SuiteEnvironment.All).Because("every capability has its row");

        foreach (var (capability, title, _, word) in machine)
        {
            await Assert.That(lines).Contains($"  {title,-20}{word}  made up for {capability}").Because(summary);
        }

        await Assert.That(summary).Contains("could not tell whether the client CLI is installed");
        await Assert.That(summary).Contains(SuiteEnvironment.ReleaseRunVariable);

        // What this run's environment said it would lack.
        await Assert.That(summary).Contains(SuiteEnvironment.ExpectedAbsentVariable);

        // Whether this run downloaded the browser or read it from a cache. FirstRunCacheTests asserts
        // what the row may contain.
        await Assert.That(summary).Contains("first-run bytes");

        // Whether the published binary belongs to this tree. That it exists is another question.
        await Assert.That(summary).Contains(PublishedSlice.FreshnessTitle);
        await Assert.That(summary).Contains(PublishedSlice.StateWord(PublishedSlice.Verdict).Trim());

        // The drive-letter spelling the shell handed this run.
        await Assert.That(summary).Contains("drive letter");
        await Assert.That(summary).Contains(GateDriveCase.Variable);

        // Whether this run was filtered, read from the platform's own filter.
        await Assert.That(summary).Contains(SuiteFilter.Title);
        await Assert.That(summary).Contains(SuiteFilter.StateWord(SuiteFilter.Verdict));

        // Whether Windows would have let a browser take the foreground at all, which decides whether
        // a green run says anything about focus. ForegroundLockTests asserts the row.
        await Assert.That(summary).Contains(ForegroundLock.Title);

        // The machine's commit charge.
        await Assert.That(summary).Contains(CommitCharge.Title);
        await Assert.That(printed.Value).IsNotNull();
        await Assert.That(summary)
            .Contains(CommitCharge.StateWord(CommitCharge.Classify(CommitCharge.AtStart, printed.Value!.Value)).Trim())
            .Because("the row states the band this machine is actually in, and a block that printed a number without classifying it would be an assurance the run has not earned");

        // Whether this run's own processes put a window on the screen or took the foreground.
        // WindowWatchTests asserts the row.
        await Assert.That(summary).Contains("  " + WindowWatch.Title.PadRight(20));
        await Assert.That(summary).Contains(WindowWatch.StateWord(WindowWatch.Judge(WindowWatch.Reading)).Trim());

        // What was slow and still came. PatienceTests asserts the rows.
        await Assert.That(summary).Contains("\n  " + Patience.AskedTitle.PadRight(20));
        await Assert.That(summary).Contains("\n  " + Patience.WaitsTitle.PadRight(20));

        // How long the tests took. SuiteTimesTests asserts the rows.
        await Assert.That(summary).Contains("\n  " + SuiteTimes.Title.PadRight(20));

        // The start reading was taken, which shows that the session hook ran.
        await Assert.That(CommitCharge.AtStart.Answered)
            .IsTrue()
            .Because("SuiteCoverage.TakeTheCommitChargeReading is a [Before(TestSession)] hook, so by the time any test runs the start reading exists -- and a start reading that was never taken makes the start-versus-end difference, which is the whole point of taking two, unavailable");
    }

    /// <summary>
    /// A test without a mark cannot read which AI apps are installed, or let the block read it. The quick
    /// check runs such tests, and says of what they did not ask for that it is unread.
    /// </summary>
    [Test]
    public async Task ATestWithoutAMarkCannotReadWhichAppsAreInstalled()
    {
        await Assert.That(static async () => await SuiteEnvironment.StateOfAsync(SuiteCapability.ClientCommandLine))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("[Property(\"Ring\", \"Installed\")]", StringComparison.Ordinal);
        await Assert.That(static async () => await SuiteEnvironment.SummaryAsync())
            .Throws<InvalidOperationException>()
            .WithMessageContaining("carries no mark", StringComparison.Ordinal);
    }

    /// <summary>
    /// A declared drive-letter spelling that did not take is a red run, and an undeclared one asks
    /// for nothing.
    /// </summary>
    /// <remarks>
    /// The two shells of the gate give the test host two spellings. A forcing that silently failed
    /// would make the second half repeat the first. A developer's machine declares nothing, so the
    /// live test below asserts nothing there, and every combination is driven here.
    /// </remarks>
    [Test]
    public async Task ADeclaredDriveLetterSpellingThatDidNotTakeIsARedRunAndAnUndeclaredOneIsNot()
    {
        // Nothing declared.
        await Assert.That(GateDriveCase.Judge(null, DriveLetterCase.Upper)).IsEqualTo(GateDriveVerdict.NotDeclared);
        await Assert.That(GateDriveCase.Judge(null, DriveLetterCase.Lower)).IsEqualTo(GateDriveVerdict.NotDeclared);
        await Assert.That(GateDriveCase.Judge(null, null)).IsEqualTo(GateDriveVerdict.NotDeclared);

        // Declared and received.
        await Assert.That(GateDriveCase.Judge(DriveLetterCase.Upper, DriveLetterCase.Upper)).IsEqualTo(GateDriveVerdict.AsDeclared);
        await Assert.That(GateDriveCase.Judge(DriveLetterCase.Lower, DriveLetterCase.Lower)).IsEqualTo(GateDriveVerdict.AsDeclared);

        // Declared, and the other one received.
        await Assert.That(GateDriveCase.Judge(DriveLetterCase.Lower, DriveLetterCase.Upper)).IsEqualTo(GateDriveVerdict.NotAsDeclared);
        await Assert.That(GateDriveCase.Judge(DriveLetterCase.Upper, DriveLetterCase.Lower)).IsEqualTo(GateDriveVerdict.NotAsDeclared);

        // A base folder that is on no drive letter cannot satisfy a declaration.
        await Assert.That(GateDriveCase.Judge(DriveLetterCase.Upper, null)).IsEqualTo(GateDriveVerdict.NotAsDeclared);
        await Assert.That(GateDriveCase.Judge(DriveLetterCase.Lower, null)).IsEqualTo(GateDriveVerdict.NotAsDeclared);

        // Told apart by case, because no Windows API ever returns the lower-case spelling.
        await Assert.That(GateDriveCase.SpellingOf(@"C:\Source\BrowserAI")).IsEqualTo(DriveLetterCase.Upper);
        await Assert.That(GateDriveCase.SpellingOf(@"c:\Source\BrowserAI")).IsEqualTo(DriveLetterCase.Lower);
        await Assert.That(GateDriveCase.SpellingOf(@"\\server\share\BrowserAI")).IsNull();
        await Assert.That(GateDriveCase.SpellingOf(null)).IsNull();
    }

    /// <summary>
    /// This run says which drive-letter spelling it received, and fails when it is not the one it
    /// declared.
    /// </summary>
    /// <remarks>
    /// <see cref="DriveLetterCase"/> spells every guard path both ways inside a run. This is about
    /// the run itself. See <see cref="GateDriveCase"/>.
    /// </remarks>
    [Test]
    public async Task TheRunReportsTheDriveLetterSpellingItActuallyReceived()
    {
        // The row is printed whether or not this run declared anything.
        await Assert.That(GateDriveCase.CoverageRow).Contains("drive letter");
        await Assert.That(GateDriveCase.CoverageRow).Contains(AppContext.BaseDirectory);
        await Assert.That(GateDriveCase.CoverageRow).Contains(GateDriveCase.Variable);

        await Assert.That(GateDriveCase.SpellingOf(AppContext.BaseDirectory)).IsEqualTo(GateDriveCase.Received);

        // This asserts nothing on a machine that declared nothing.
        await Assert.That(GateDriveCase.Verdict)
            .IsNotEqualTo(GateDriveVerdict.NotAsDeclared)
            .Because(GateDriveCase.Refusal(GateDriveCase.Declared, GateDriveCase.Received));
    }

    /// <summary>
    /// The run records the machine's commit charge, and every band it could report is exercised.
    /// </summary>
    /// <remarks>
    /// A machine that is short on commit makes timings unreliable and processes fail, which looks
    /// like a defect in the product. The bands are driven from made-up readings, because a healthy
    /// machine never reaches the other ones, and no number of this machine is asserted.
    /// </remarks>
    [Test]
    public async Task TheRunReportsTheMachinesCommitChargeAndEveryBandIsExercised()
    {
        const ulong Limit = 100UL * 1024 * 1024 * 1024;

        static CommitChargeReading at(double fraction) => new((ulong)(Limit * fraction), Limit);

        await Assert.That(CommitCharge.Classify(at(0.10), at(0.20))).IsEqualTo(CommitChargeVerdict.Healthy);
        await Assert.That(CommitCharge.Classify(at(0.10), at(0.80))).IsEqualTo(CommitChargeVerdict.Tight);
        await Assert.That(CommitCharge.Classify(at(0.95), at(0.10))).IsEqualTo(CommitChargeVerdict.Critical);
        await Assert.That(CommitCharge.Classify(CommitChargeReading.NotTaken, CommitChargeReading.NotTaken))
            .IsEqualTo(CommitChargeVerdict.Unreadable);

        // The worse of the two readings decides. When the program that eats the memory ends during the
        // run, the end reading alone would call the run healthy, and its timings are suspect.
        await Assert.That(CommitCharge.Classify(at(0.95), at(0.10)))
            .IsNotEqualTo(CommitCharge.Classify(at(0.10), at(0.10)))
            .Because("a run that was critical at either end is not a healthy run, however it finished");

        // At exactly the fraction, the harder word.
        await Assert.That(CommitCharge.Classify(at(CommitCharge.TightFraction), at(0))).IsEqualTo(CommitChargeVerdict.Tight);
        await Assert.That(CommitCharge.Classify(at(CommitCharge.CriticalFraction), at(0))).IsEqualTo(CommitChargeVerdict.Critical);

        // An unreadable reading must never read as zero committed, which would look healthy.
        var unreadable = CommitCharge.RowFor(CommitChargeReading.NotTaken, CommitChargeReading.NotTaken);

        await Assert.That(unreadable).Contains("<not read>");
        await Assert.That(unreadable).Contains("DID NOT ANSWER");
        await Assert.That(CommitChargeReading.NotTaken.Answered).IsFalse();

        // A limit of zero is unreadable, and the percentage would divide by it.
        await Assert.That(new CommitChargeReading(1, 0).Answered).IsFalse();

        // The two loud bands say why they are loud.
        await Assert.That(CommitCharge.RowFor(at(0.95), at(0.95))).Contains("internals/testing.md");
        await Assert.That(CommitCharge.RowFor(at(0.80), at(0.80))).Contains("quieter machine");

        // This run's own row: that it is there, and never what it says.
        await Assert.That(CommitCharge.CoverageRow).Contains(CommitCharge.Title);
        await Assert.That(CommitCharge.CoverageRow).Contains("Committed Bytes");
        await Assert.That(CommitCharge.CoverageRow)
            .DoesNotContain("<unreadable>")
            .Because("GetPerformanceInfo answering is the premise of the whole row, and a machine where it does not is one this run cannot say anything about");
    }

    /// <summary>
    /// Each requirement that hands a test the published program, or an installer packed from it, also refuses
    /// one that was made from other source, with the sentence that the run's own row belongs to. Without that,
    /// a test that asks for nothing more passes against an old program and says nothing about the code.
    /// </summary>
    /// <remarks>On made-up readings, because a run has one publish, and a healthy run's is this tree's.</remarks>
    [Test]
    public async Task ARequirementOfThePublishedProgramAlsoAsksThatItIsThisTrees()
    {
        var fresh = new PublishFreshnessReading(DateTime.UnixEpoch, Inputs: 95, Changed: [], Absence: null);

        foreach (var reading in new[]
        {
            fresh,
            fresh with { Changed = [@"src\BrowserAI\Sessions\SessionLock.cs"] },
            PublishFreshnessReading.Establishing("nothing has been published"),
        })
        {
            SuiteEnvironment.InsteadOfTheMachine = MadeUpReadings.WholeMachine with { Publish = reading };

            foreach (var (what, ask) in new (string, Func<Task>)[]
            {
                (nameof(SuiteEnvironment.RequirePublishedSliceAsync), static () => SuiteEnvironment.RequirePublishedSliceAsync()),
                (nameof(SuiteEnvironment.RequireReleaseInstallerAsync), static () => SuiteEnvironment.RequireReleaseInstallerAsync()),
            })
            {
                string? refusal = null;

                try
                {
                    await ask();
                }
                catch (InvalidOperationException refused)
                {
                    refusal = refused.Message;
                }

                await Assert.That(refusal)
                    .IsEqualTo(PublishedSlice.Verdict is PublishFreshnessVerdict.Fresh ? null : PublishedSlice.RefusalFor(reading))
                    .Because($"{what} with a publish that is {PublishedSlice.StateWord(PublishedSlice.Verdict).Trim()}");
            }
        }
    }

    /// <summary>
    /// The run states how fresh the published binary is, and a stale one reads as stale and not as
    /// a pass.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A check that says nothing when it passes gives a suspicion nothing to be compared with. So
    /// every run prints when the binary was made, how many inputs were compared, and both versions.
    /// </para>
    /// <para>
    /// The stale readings are made up, because a healthy tree publishes and then runs. The row and
    /// the refusal of <see cref="PublishedSlice.EnsureFresh"/> come from one
    /// <see cref="PublishedSlice.Measure"/>, so they cannot disagree.
    /// </para>
    /// </remarks>
    [Test]
    public async Task TheRunStatesThePublishFreshnessItEstablished()
    {
        var published = new DateTime(2026, 8, 30, 2, 3, 58, 876, DateTimeKind.Utc);
        const string Changed = @"src\BrowserAI\Sessions\SessionLock.cs";

        var fresh = new PublishFreshnessReading(published, Inputs: 95, Changed: [], Absence: null);
        var stale = fresh with { Changed = [Changed, @"third-party\sqlite\sqlite3.c"] };
        var nothing = PublishFreshnessReading.Establishing(
            "nothing has been published: there is no directory at 'X'");

        await Assert.That(PublishedSlice.Judge(fresh)).IsEqualTo(PublishFreshnessVerdict.Fresh);
        await Assert.That(PublishedSlice.Judge(stale)).IsEqualTo(PublishFreshnessVerdict.Stale);
        await Assert.That(PublishedSlice.Judge(nothing)).IsEqualTo(PublishFreshnessVerdict.NotEstablished);

        // Three different words, and none is the beginning of another.
        var words = new[] { PublishFreshnessVerdict.Fresh, PublishFreshnessVerdict.Stale, PublishFreshnessVerdict.NotEstablished }
            .Select(verdict => PublishedSlice.StateWord(verdict).Trim())
            .ToList();

        await Assert.That(words.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(3);
        await Assert.That(words.Count(word => words.Exists(other => other != word && other.StartsWith(word, StringComparison.Ordinal))))
            .IsEqualTo(0);

        // The passing row: when the binary was made, and how many inputs were compared.
        var freshRow = PublishedSlice.RowFor(fresh);

        await Assert.That(freshRow).Contains(PublishedSlice.FreshnessTitle);
        await Assert.That(freshRow).Contains(PublishedSlice.FreshState);
        await Assert.That(freshRow).Contains("2026-08-30T02:03:58.876Z");
        await Assert.That(freshRow).Contains("all 95 inputs");

        await Assert.That(freshRow)
            .DoesNotContain("⚠️")
            .Because("a passing row states what was compared and claims nothing more; the warning belongs to the band where the run's own results are worthless");

        // The stale row: the word, the first changed input, the count and the command.
        var staleRow = PublishedSlice.RowFor(stale);

        await Assert.That(staleRow).Contains(PublishedSlice.StaleState);
        await Assert.That(staleRow).Contains("not made from 2 of 95 inputs");
        await Assert.That(staleRow).Contains(Changed);
        await Assert.That(staleRow).Contains("THE PUBLISHED BINARY WAS NOT MADE FROM THIS TREE");
        await Assert.That(staleRow).Contains(PublishedSlice.PublishCommand);

        await Assert.That(staleRow)
            .DoesNotContain(PublishedSlice.FreshState)
            .Because("the two states are told apart by a reader scanning one log for a word, so a stale row carrying the passing word would be worse than no row at all");

        // A run with no binary says so.
        var absentRow = PublishedSlice.RowFor(nothing);

        await Assert.That(absentRow).Contains(PublishedSlice.NotEstablishedState);
        await Assert.That(absentRow).Contains("nothing has been published");
        await Assert.That(absentRow).Contains("nothing was compared");
        await Assert.That(absentRow).DoesNotContain(PublishedSlice.FreshState);

        // The version comes from the git height, so a commit that touches no input changes the version and
        // leaves the program what it was. An ordinary run says so and goes on; a release run refuses.
        var behind = fresh with { PublishedVersion = "1.1.1-alpha.0.72", TreeVersion = "1.1.1-alpha.0.73" };

        await Assert.That(PublishedSlice.Judge(behind)).IsEqualTo(PublishFreshnessVerdict.Fresh);
        await Assert.That(PublishedSlice.RowFor(behind)).Contains("exe built as 1.1.1-alpha.0.72, tree derives 1.1.1-alpha.0.73, which only a release run refuses");

        var behindInARelease = behind with { VersionCounts = true };

        await Assert.That(PublishedSlice.Judge(behindInARelease)).IsEqualTo(PublishFreshnessVerdict.Stale);
        await Assert.That(PublishedSlice.RefusalFor(behindInARelease)).Contains("built as 1.1.1-alpha.0.72 and this tree derives 1.1.1-alpha.0.73");
        await Assert.That(PublishedSlice.RefusalFor(behindInARelease)).Contains(PublishedSlice.PublishCommand);

        var behindRow = PublishedSlice.RowFor(behindInARelease);

        await Assert.That(behindRow).Contains(PublishedSlice.StaleState);
        await Assert.That(behindRow).Contains("BUILT AS 1.1.1-alpha.0.72 AND THIS TREE DERIVES");
        await Assert.That(behindRow).DoesNotContain(PublishedSlice.FreshState);

        // The inputs are still reported as they are: none of them changed.
        await Assert.That(behindRow).Contains("all 95 inputs");
        await Assert.That(behindRow).DoesNotContain("not made from");

        // Versions that agree change nothing in the verdict.
        var level = fresh with { PublishedVersion = "1.1.1-alpha.0.73", TreeVersion = "1.1.1-alpha.0.73", VersionCounts = true };

        await Assert.That(PublishedSlice.Judge(level)).IsEqualTo(PublishFreshnessVerdict.Fresh);
        await Assert.That(PublishedSlice.RowFor(level)).Contains("exe and tree both 1.1.1-alpha.0.73");

        // The live reading looks at both versions.
        var live = PublishedSlice.Measure();

        if (live.Absence is null)
        {
            await Assert.That(live.TreeVersion).IsEqualTo(BrowserAI.Hosting.BuildVersion.Current);
            await Assert.That(live.PublishedVersion).IsNotNull();
            await Assert.That(live.VersionCounts).IsEqualTo(SuiteEnvironment.IsReleaseRun);
        }

        // The refusals, from made-up readings: arranging a stale publish would leave this tree in need
        // of a new one.
        await Assert.That(PublishedSlice.RefusalFor(stale)).Contains("2 source file(s) are not what the publish read");
        await Assert.That(PublishedSlice.RefusalFor(stale)).Contains(@"third-party\sqlite\sqlite3.c");
        await Assert.That(PublishedSlice.RefusalFor(stale)).Contains(PublishedSlice.PublishCommand);
        await Assert.That(PublishedSlice.RefusalFor(nothing)).Contains("There is no published binary");
        await Assert.That(PublishedSlice.RefusalFor(nothing)).Contains(PublishedSlice.PublishCommand);

        // The row reaches the block.
        SuiteEnvironment.InsteadOfTheMachine = MadeUpReadings.WholeMachine;

        await Assert.That(await SuiteEnvironment.SummaryAsync()).Contains(PublishedSlice.RowFor(live));
    }

    /// <summary>
    /// A filtered run is told apart from a full one, from one that could not tell, and from a
    /// broken reading.
    /// </summary>
    /// <remarks>
    /// A gate run is never filtered, so the live reading always says <c>FULL RUN</c> and cannot
    /// prove that it would say anything else. The dangerous state is
    /// <see cref="SuiteFilterVerdict.Unread"/>: <see cref="GlobalContext"/> makes an empty instance
    /// for whoever asks first, so a filter read too early is <see langword="null"/>, just like that
    /// of a run without one.
    /// </remarks>
    [Test]
    public async Task AFilteredRunIsToldFromAFullOneFromOneThatCouldNotTellAndFromABrokenInstrument()
    {
        const string Filter = "/*/*/SessionPathTests/*";

        var unread = SuiteFilterReading.NotTaken;
        var unpopulated = new SuiteFilterReading(Taken: true, SessionContextPopulated: false, Global: null, Session: null);
        var full = new SuiteFilterReading(Taken: true, SessionContextPopulated: true, Global: null, Session: null);
        var filtered = new SuiteFilterReading(Taken: true, SessionContextPopulated: true, Global: Filter, Session: Filter);
        var torn = new SuiteFilterReading(Taken: true, SessionContextPopulated: true, Global: Filter, Session: "/*/*/LockRecordTests/*");
        var halfTorn = new SuiteFilterReading(Taken: true, SessionContextPopulated: true, Global: Filter, Session: null);

        // Not read is not a full run. Both shapes: nothing took the reading, and a reading taken before
        // the framework filled its contexts.
        await Assert.That(SuiteFilter.Judge(unread)).IsEqualTo(SuiteFilterVerdict.Unread);
        await Assert.That(SuiteFilter.Judge(unpopulated)).IsEqualTo(SuiteFilterVerdict.Unread);

        await Assert.That(SuiteFilter.Judge(full)).IsEqualTo(SuiteFilterVerdict.NotFiltered);
        await Assert.That(SuiteFilter.Judge(filtered)).IsEqualTo(SuiteFilterVerdict.Filtered);

        // The framework fills both contexts from one value, so two different values mean that the
        // reading is broken.
        await Assert.That(SuiteFilter.Judge(torn)).IsEqualTo(SuiteFilterVerdict.Disagreed);
        await Assert.That(SuiteFilter.Judge(halfTorn)).IsEqualTo(SuiteFilterVerdict.Disagreed);

        // Four different words.
        var words = new[] { SuiteFilterVerdict.Unread, SuiteFilterVerdict.NotFiltered, SuiteFilterVerdict.Filtered, SuiteFilterVerdict.Disagreed }
            .Select(SuiteFilter.StateWord)
            .ToList();

        await Assert.That(words.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(4);
        await Assert.That(SuiteFilter.StateWord(SuiteFilterVerdict.Unread)).IsEqualTo(SuiteFilter.UnreadState);

        // A filtered run is a correct run. A filtered release is not a release.
        await Assert.That(SuiteFilter.Decide(SuiteFilterVerdict.NotFiltered, isReleaseRun: false)).IsEqualTo(SuiteFilterDecision.Proceed);
        await Assert.That(SuiteFilter.Decide(SuiteFilterVerdict.NotFiltered, isReleaseRun: true)).IsEqualTo(SuiteFilterDecision.Proceed);

        await Assert.That(SuiteFilter.Decide(SuiteFilterVerdict.Filtered, isReleaseRun: false)).IsEqualTo(SuiteFilterDecision.Proceed);
        await Assert.That(SuiteFilter.Decide(SuiteFilterVerdict.Filtered, isReleaseRun: true)).IsEqualTo(SuiteFilterDecision.Refuse);

        // Not being able to tell costs a release too.
        await Assert.That(SuiteFilter.Decide(SuiteFilterVerdict.Unread, isReleaseRun: false)).IsEqualTo(SuiteFilterDecision.Proceed);
        await Assert.That(SuiteFilter.Decide(SuiteFilterVerdict.Unread, isReleaseRun: true)).IsEqualTo(SuiteFilterDecision.Refuse);

        // A broken reading fails in both modes.
        await Assert.That(SuiteFilter.Decide(SuiteFilterVerdict.Disagreed, isReleaseRun: false)).IsEqualTo(SuiteFilterDecision.Refuse);
        await Assert.That(SuiteFilter.Decide(SuiteFilterVerdict.Disagreed, isReleaseRun: true)).IsEqualTo(SuiteFilterDecision.Refuse);

        // The rows those states produce.
        await Assert.That(SuiteFilter.RowFor(filtered, isReleaseRun: false)).Contains(Filter);
        await Assert.That(SuiteFilter.RowFor(filtered, isReleaseRun: false)).Contains(SuiteFilter.FilteredState);
        await Assert.That(SuiteFilter.RowFor(filtered, isReleaseRun: false)).Contains("NOT A VERIFICATION");
        await Assert.That(SuiteFilter.RowFor(filtered, isReleaseRun: false)).DoesNotContain("--treenode-filter '");
        await Assert.That(SuiteFilter.RowFor(full, isReleaseRun: false)).Contains(SuiteFilter.FullRunState);
        await Assert.That(SuiteFilter.RowFor(full, isReleaseRun: false)).DoesNotContain("⚠️");
        await Assert.That(SuiteFilter.RowFor(unread, isReleaseRun: false)).Contains("DID NOT ANSWER");
        await Assert.That(SuiteFilter.RowFor(torn, isReleaseRun: false)).Contains("INSTRUMENT IS BROKEN");

        // The refusals name the variable and the filter that caused them.
        await Assert.That(SuiteFilter.Refusal(filtered, isReleaseRun: true)).Contains(SuiteEnvironment.ReleaseRunVariable);
        await Assert.That(SuiteFilter.Refusal(filtered, isReleaseRun: true)).Contains(Filter);
        await Assert.That(SuiteFilter.Refusal(unread, isReleaseRun: true)).Contains("CANNOT SAY");
        await Assert.That(SuiteFilter.Refusal(torn, isReleaseRun: false)).Contains("ONE value");
    }

    /// <summary>
    /// This run says whether it was filtered, read from the platform and not from its own command
    /// line.
    /// </summary>
    /// <remarks>
    /// The verdict itself is not asserted, because a developer may run one class.
    /// <see cref="SuiteFilter.Observe"/> reads both contexts again inside a test, so a reading that
    /// was kept from somewhere else shows up as a difference.
    /// </remarks>
    [Test]
    public async Task TheRunReportsWhetherItWasFiltered()
    {
        await Assert.That(SuiteFilter.CoverageRow).Contains(SuiteFilter.Title);
        await Assert.That(SuiteFilter.CoverageRow).Contains(SuiteFilter.StateWord(SuiteFilter.Verdict));
        await Assert.That(SuiteFilter.CoverageRow).Contains("GlobalContext.TestFilter");

        // The hook ran. Without this the row could say UNREAD forever and nothing above would fail.
        await Assert.That(SuiteFilter.Reading.Taken).IsTrue();
        await Assert.That(SuiteFilter.Verdict).IsNotEqualTo(SuiteFilterVerdict.Unread);

        // The same two contexts, read again from inside a test.
        var now = SuiteFilter.Observe();

        await Assert.That(now.Global).IsEqualTo(SuiteFilter.Reading.Global);
        await Assert.That(SuiteFilter.Judge(now)).IsEqualTo(SuiteFilter.Verdict);

        // The filter is handed out only when the run was filtered.
        await Assert.That(SuiteFilter.Filter is null).IsEqualTo(SuiteFilter.Verdict is not SuiteFilterVerdict.Filtered);

        // Where a run is refused for its filter, the session's last hook refuses it, because a filter can
        // leave this test out. Here a person who reads the list of tests finds it first.
        await Assert.That(SuiteFilter.Decision)
            .IsNotEqualTo(SuiteFilterDecision.Refuse)
            .Because(SuiteFilter.Refusal(SuiteFilter.Reading, SuiteEnvironment.IsReleaseRun));
    }

    /// <summary>
    /// A child run that really was filtered reads as filtered, and is refused as a release.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every ordinary run is unfiltered, so without this a reading that is stuck at
    /// <see langword="null"/> would say <c>FULL RUN</c> forever. The child selects
    /// <see cref="AReleaseRunFailsWhereAnOrdinaryRunSkips"/>, which passes, so the only thing that
    /// can fail the child is the session hook.
    /// </para>
    /// <para>
    /// The child's filter never selects this test. <see cref="SuiteFilter.ProbeVariable"/>, which
    /// only this launcher sets, stops the recursion on the day a filter selects everything, which
    /// <c>--treenode-filter</c> does for some patterns.
    /// </para>
    /// </remarks>
    [Test]
    public async Task AFilteredChildRunReadsAsFilteredAndIsRefusedAsARelease()
    {
        // This process is the child, reached only when its filter selected too much.
        if (ChildTestHost.IsThisProcess)
        {
            await Assert.That(SuiteFilter.Verdict).IsEqualTo(SuiteFilterVerdict.Filtered);
            return;
        }

        using var scratch = await ScratchDirectory.CreateAsync("filter-probe");
        var report = ChildTestHost.ReadingIn(scratch.Path);
        const string Filter = "/*/*/SuiteCoverageTests/" + nameof(AReleaseRunFailsWhereAnOrdinaryRunSkips);

        var (run, console) = await ChildTestHost.RunAsync(scratch.Path, Filter, (SuiteEnvironment.ReleaseRunVariable, "1"));
        var exitCode = run.ExitCode;

        // The filter itself and not only the word, so that another run's filter would show.
        await Assert.That(File.Exists(report)).IsTrue().Because(console);

        var described = await File.ReadAllTextAsync(report);

        await Assert.That(described).Contains($"verdict={SuiteFilter.FilteredState}").Because(console);
        await Assert.That(described).Contains($"global={Filter}");
        await Assert.That(described).Contains($"session={Filter}");
        await Assert.That(described).Contains($"decision={SuiteFilterDecision.Refuse}");

        // Whether the child's command line carried the filter is only a diagnostic, so its value is not
        // asserted.
        await Assert.That(described).Contains("commandLineCarriesIt=");

        // The one test the child ran passes, so only the session hook can make the exit code other
        // than zero.
        await Assert.That(exitCode).IsNotEqualTo(0).Because(console);

        // Only SuiteFilter.Refusal writes this sentence. The variable's name proves nothing, because
        // the coverage block prints it on every run. The needle is plain ASCII, because the child's
        // console changes other characters.
        await Assert.That(console)
            .Contains("Re-run without a filter, or unset the variable and stop calling it a release.")
            .Because(console);

        // The child's report of its one test went to its own folder. In this run's it would lie over the
        // report of the last whole run until this run ends, and for good when this run is stopped.
        await Assert.That(Directory.EnumerateFiles(scratch.Path, "*report*").Any()).IsTrue().Because(console);

        // This process took the same reading and is not refused.
        await Assert.That(SuiteFilter.Decide(SuiteFilter.Verdict, isReleaseRun: false)).IsEqualTo(SuiteFilterDecision.Proceed);
    }

    /// <summary>A second test host is started in one way, which gives it places of its own for all that it writes.</summary>
    /// <remarks>
    /// One that is given none writes its coverage block over that of its parent's run, and a gate that finds
    /// it there takes it for the block of the run it started.
    /// </remarks>
    [Test]
    public async Task ASecondTestHostIsStartedInOneWayOnly()
    {
        var name = Path.GetFileName(ChildTestHost.Program);
        var naming = new List<string>();

        foreach (var file in RepositoryLayout.SourceFilesUnder(["tests"], ["*.cs"]))
        {
            if ((await RepositoryLayout.ReadCodeAsync(file)).Contains($"\"{name}\"", StringComparison.OrdinalIgnoreCase))
            {
                naming.Add(file.Name);
            }
        }

        await Assert.That(string.Join(", ", naming)).IsEqualTo("ChildTestHost.cs");
    }

    /// <summary>Nothing this run lacks is half installed.</summary>
    /// <remarks>
    /// That nobody published is an ordinary state. A publish without its binary is a defect.
    /// </remarks>
    [Test]
    [Property("Ring", "Installed")]
    public async Task NothingThisRunLacksIsHalfInstalled()
    {
        var partial = new List<string>();

        foreach (var capability in SuiteEnvironment.All)
        {
            if (await SuiteEnvironment.StateOfAsync(capability) is CapabilityState.Partial)
            {
                partial.Add(capability.ToString());
            }
        }

        await Assert.That(string.Join(", ", partial)).IsEmpty();
    }

    /// <summary>The declaration of what is absent is compared with what is absent, in every shape it can take.</summary>
    /// <remarks>
    /// Driven from made-up sets, because a developer's machine declares nothing and has everything.
    /// </remarks>
    [Test]
    public async Task TheExpectedAbsentDeclarationIsReconciledAgainstWhatIsAbsent()
    {
        // Nothing declared is no opinion, whatever the run lacks. A clean clone stays green.
        await Assert.That(await SuiteEnvironment.ReconcileDeclaredAbsenceAsync(null, [])).IsEmpty();
        await Assert.That(await SuiteEnvironment.ReconcileDeclaredAbsenceAsync(
            null,
            [SuiteCapability.PackagedRelease, SuiteCapability.ClientCommandLine, SuiteCapability.ProvisionedFirefox]))
            .IsEmpty();

        // Declared exactly.
        await Assert.That(await SuiteEnvironment.ReconcileDeclaredAbsenceAsync(
            "PackagedRelease,ClientCommandLine",
            [SuiteCapability.PackagedRelease, SuiteCapability.ClientCommandLine]))
            .IsEmpty();

        // Order, spacing and case do not matter.
        await Assert.That(await SuiteEnvironment.ReconcileDeclaredAbsenceAsync(
            " clientcommandline , packagedrelease ",
            [SuiteCapability.PackagedRelease, SuiteCapability.ClientCommandLine]))
            .IsEmpty();

        // `none` says that nothing is absent, which is not the same as declaring nothing.
        await Assert.That(await SuiteEnvironment.ReconcileDeclaredAbsenceAsync(SuiteEnvironment.NothingExpectedAbsent, [])).IsEmpty();

        // A capability is absent that was not declared.
        var undeclared = await SuiteEnvironment.ReconcileDeclaredAbsenceAsync(
            "PackagedRelease,ClientCommandLine",
            [SuiteCapability.PackagedRelease, SuiteCapability.ClientCommandLine, SuiteCapability.ProvisionedFirefox]);

        await Assert.That(undeclared.Count).IsEqualTo(1);
        await Assert.That(undeclared[0]).Contains(nameof(SuiteCapability.ProvisionedFirefox));
        await Assert.That(undeclared[0]).Contains(SuiteEnvironment.ExpectedAbsentVariable);

        // The same against `none`.
        await Assert.That((await SuiteEnvironment.ReconcileDeclaredAbsenceAsync(
            SuiteEnvironment.NothingExpectedAbsent,
            [SuiteCapability.PublishedSlice])).Count)
            .IsEqualTo(1);

        // The other direction: a declaration that is too wide would let that capability disappear
        // later without a word.
        var overBroad = await SuiteEnvironment.ReconcileDeclaredAbsenceAsync(
            "PackagedRelease,ClientCommandLine",
            [SuiteCapability.PackagedRelease]);

        await Assert.That(overBroad.Count).IsEqualTo(1);
        await Assert.That(overBroad[0]).Contains(nameof(SuiteCapability.ClientCommandLine));
        await Assert.That(overBroad[0]).Contains("PRESENT");

        // A name that is no capability would quietly make the declared set smaller. The message names
        // the legal values.
        var typo = await SuiteEnvironment.ReconcileDeclaredAbsenceAsync("PackedRelease", []);

        await Assert.That(typo.Count).IsEqualTo(1);
        await Assert.That(typo[0]).Contains("PackedRelease");
        await Assert.That(typo[0]).Contains(nameof(SuiteCapability.PackagedRelease));

        // A variable that is empty is an accident, and not the same as `none`.
        var empty = await SuiteEnvironment.ReconcileDeclaredAbsenceAsync("  ", []);

        await Assert.That(empty.Count).IsEqualTo(1);
        await Assert.That(empty[0]).Contains(SuiteEnvironment.NothingExpectedAbsent);
    }

    /// <summary>Every capability this run lacks is one its environment said it would lack.</summary>
    /// <remarks>
    /// It asserts nothing while <c>BROWSERAI_EXPECTED_ABSENT</c> is not set, and nothing in this
    /// repository sets it: what a developer's machine has is no concern of the suite. It is for a
    /// controlled environment, where one more absent capability would only be one more skip that
    /// nobody sees. <see cref="TheExpectedAbsentDeclarationIsReconciledAgainstWhatIsAbsent"/> tests
    /// the comparison.
    /// </remarks>
    [Test]
    [Property("Ring", "Installed")]
    public async Task EveryAbsentCapabilityIsOneThisRunsEnvironmentDeclared()
    {
        if (SuiteEnvironment.ExpectedAbsentDeclaration is null)
        {
            return;
        }

        var disagreements = await SuiteEnvironment.ReconcileDeclaredAbsenceAsync(
            SuiteEnvironment.ExpectedAbsentDeclaration,
            await SuiteEnvironment.AbsentAsync());

        await Assert.That(string.Join(Environment.NewLine, disagreements))
            .IsEmpty()
            .Because(await SuiteEnvironment.SummaryAsync());
    }

    /// <summary>A release run exercised every layer, and an ordinary run says which one it did not.</summary>
    [Test]
    [Property("Ring", "Installed")]
    public async Task AReleaseRunExercisedEveryLayer()
    {
        var absent = (await SuiteEnvironment.AbsentAsync())
            .Select(capability => capability.ToString())
            .ToList();

        if (SuiteEnvironment.IsReleaseRun)
        {
            await Assert.That(string.Join(", ", absent)).IsEmpty();
            return;
        }

        // An ordinary run may lack something, and has to say so.
        var summary = await SuiteEnvironment.SummaryAsync();

        if (absent.Count is not 0)
        {
            await Assert.That(summary).Contains("ABSENT");
        }

        await Assert.That(summary).Contains(SuiteEnvironment.ReleaseRunVariable);
    }

    /// <summary>
    /// Every gate driver declares the drive-letter spelling it forces, and the two shells force
    /// different ones.
    /// </summary>
    /// <remarks>
    /// <see cref="TheRunReportsTheDriveLetterSpellingItActuallyReceived"/> only sees the run that is
    /// happening. This one reads the drivers as text: a driver that declares one spelling and forces
    /// the other makes every run it starts red, for a reason the run does not show. An ordinary
    /// driver that sets <c>BROWSERAI_RELEASE_RUN</c> would call an ordinary run a release.
    /// </remarks>
    [Test]
    public async Task EveryGateDriverDeclaresTheDriveLetterSpellingItForces()
    {
        var offences = new List<string>();

        foreach (var driver in GateDrivers)
        {
            var text = await File.ReadAllTextAsync(RepositoryLayout.Script(driver.File));
            var declared = Declared(text);
            var forced = Forced(text, driver.File);

            if (declared is null)
            {
                offences.Add($"{driver.File}: declares no BROWSERAI_DRIVE_CASE, so a run it starts asserts nothing about the spelling it received");
                continue;
            }

            if (forced is null)
            {
                offences.Add($"{driver.File}: declares '{declared}' and forces nothing, so the spelling is whatever started the shell");
                continue;
            }

            if (!string.Equals(declared, forced, StringComparison.Ordinal))
            {
                offences.Add($"{driver.File}: forces '{forced}' and declares '{declared}'");
            }

            if (!string.Equals(forced, driver.Expected, StringComparison.Ordinal))
            {
                offences.Add($"{driver.File}: forces '{forced}' where this shell's half of the gate must force '{driver.Expected}', so the two halves would be one instrument run twice");
            }

            // An assignment and not a mention: the drivers explain in their comments whether they are a
            // release half.
            var isRelease = ReleaseRunAssignment().IsMatch(text);

            if (isRelease != driver.Release)
            {
                offences.Add(driver.Release
                    ? $"{driver.File}: is the release half and never sets BROWSERAI_RELEASE_RUN, so a missing capability would skip where it must fail"
                    : $"{driver.File}: is the ordinary half and sets BROWSERAI_RELEASE_RUN, so its own coverage block would call an ordinary run a release");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offences)).IsEmpty();

        // The patterns do match what they look for, and nothing else.
        await Assert.That(Declared("$env:BROWSERAI_DRIVE_CASE = 'upper'")).IsEqualTo("upper");
        await Assert.That(Declared("BROWSERAI_DRIVE_CASE=lower dotnet test")).IsEqualTo("lower");
        await Assert.That(Declared("nothing here")).IsNull();

        await Assert.That(Forced("$x.Substring(0, 1).ToUpperInvariant()", "a.ps1")).IsEqualTo("upper");
        await Assert.That(Forced("$x.Substring(0, 1).ToLowerInvariant()", "a.ps1")).IsEqualTo("lower");
        await Assert.That(Forced("tr 'A-Z' 'a-z'", "a.sh")).IsEqualTo("lower");
        await Assert.That(Forced("tr 'a-z' 'A-Z'", "a.sh")).IsEqualTo("upper");
        await Assert.That(Forced("nothing here", "a.sh")).IsNull();

        await Assert.That(ReleaseRunAssignment().IsMatch("$env:BROWSERAI_RELEASE_RUN = '1'")).IsTrue();
        await Assert.That(ReleaseRunAssignment().IsMatch("BROWSERAI_RELEASE_RUN=1 dotnet test")).IsTrue();
        await Assert.That(ReleaseRunAssignment().IsMatch("BROWSERAI_RELEASE_RUN is deliberately NOT set here")).IsFalse();

        // Every driver is there.
        await Assert.That(GateDrivers.Length).IsEqualTo(4);

        foreach (var driver in GateDrivers)
        {
            await Assert.That(File.Exists(RepositoryLayout.Script(driver.File)))
                .IsTrue()
                .Because($"{driver.File} is one half of a gate and a gate recreated from prose is what this arm exists to end");
        }

        // The clearance snapshot is shared by all four and forces no spelling.
        await Assert.That(File.Exists(RepositoryLayout.Script("Get-ClearanceSnapshot.ps1"))).IsTrue();
    }

    /// <summary>
    /// The clearance snapshot reads the client's registration from the client's own file, and never
    /// starts the client to ask.
    /// </summary>
    /// <remarks>
    /// <c>claude mcp get browserai</c> starts the client, which checks the server's health and may
    /// write <c>~/.claude.json</c>, the file the gate has to prove untouched. The script is read with
    /// its comments blanked, so it may say why.
    /// </remarks>
    [Test]
    public async Task TheClearanceSnapshotReadsTheRegistrationWithoutStartingTheClient()
    {
        var script = RepositoryLayout.Script("Get-ClearanceSnapshot.ps1");
        var code = CodeOf(await File.ReadAllTextAsync(script), ".ps1");

        await Assert.That(string.Join(Environment.NewLine, ClearanceOffences(code))).IsEmpty();

        // The old way is caught twice, the parse not at all, and a comment about the client is no call.
        await Assert.That(ClearanceOffences(CodeOf("$out += ((claude mcp get browserai 2>&1 | Out-String))", ".ps1")).Count).IsEqualTo(2);
        await Assert.That(ClearanceOffences(CodeOf("$j = $text | ConvertFrom-Json -AsHashtable # the entry in ~/.claude.json\n$f = '.claude.json'", ".ps1"))).IsEmpty();
        await Assert.That(ClearanceOffences(CodeOf("# never claude mcp get\n$f = '.claude.json'; $j = $t | ConvertFrom-Json -AsHashtable", ".ps1"))).IsEmpty();
    }

    /// <summary>
    /// The clearance compares each client's BrowserAI entry and nothing else in that client's file.
    /// </summary>
    /// <remarks>
    /// The Codex desktop app rewrites <c>~\.codex\config.toml</c> when it starts, so a comparison of
    /// the whole file would stop a gate for a reason that has nothing to do with BrowserAI. The
    /// script runs for real under a scratch profile. Only the two registration readings are
    /// compared, so a change elsewhere on the machine does not matter.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task TheClearanceComparesOnlyEachClientsBrowserAiEntry()
    {
        using var profile = await ScratchDirectory.CreateAsync("clearance-tag");

        var claude = Path.Combine(profile.Path, ".claude.json");
        var codex = Path.Combine(Directory.CreateDirectory(Path.Combine(profile.Path, ".codex")).FullName, "config.toml");

        // Forward slashes, because ConvertTo-Json would double a backslash in the Claude Code half.
        const string Ours = "C:/x/current/BrowserAI.Server.exe";
        const string Moved = "C:/y/current/BrowserAI.Server.exe";

        await File.WriteAllTextAsync(claude, ClaudeConfiguration(Ours, other: "one", startups: 1));
        await File.WriteAllTextAsync(codex, CodexConfiguration(Ours, other: "one", model: "a", appended: false));

        var before = await RegistrationReadingsAsync(profile.Path);

        // The entry is read from each file.
        await Assert.That(before.Count(line => line.Contains(Ours, StringComparison.Ordinal))).IsEqualTo(2).Because(string.Join("\n", before));

        // Everything around the entry changes, in both files.
        await File.WriteAllTextAsync(claude, ClaudeConfiguration(Ours, other: "two", startups: 2));
        await File.WriteAllTextAsync(codex, CodexConfiguration(Ours, other: "two", model: "b", appended: true));

        var around = await RegistrationReadingsAsync(profile.Path);

        await Assert.That(string.Join("\n", around))
            .IsEqualTo(string.Join("\n", before))
            .Because("a client rewriting its own file around the BrowserAI entry is not a change a run made");

        // A change in the entry itself is a difference, for both clients.
        await File.WriteAllTextAsync(codex, CodexConfiguration(Moved, other: "two", model: "b", appended: true));

        var codexMoved = await RegistrationReadingsAsync(profile.Path);

        await Assert.That(string.Join("\n", codexMoved)).IsNotEqualTo(string.Join("\n", around));
        await Assert.That(codexMoved.Any(line => line.Contains(Moved, StringComparison.Ordinal))).IsTrue().Because(string.Join("\n", codexMoved));

        await File.WriteAllTextAsync(claude, ClaudeConfiguration(Moved, other: "two", startups: 2));

        var claudeMoved = await RegistrationReadingsAsync(profile.Path);

        await Assert.That(string.Join("\n", claudeMoved)).IsNotEqualTo(string.Join("\n", codexMoved));
        await Assert.That(claudeMoved.Count(line => line.Contains(Moved, StringComparison.Ordinal))).IsEqualTo(2).Because(string.Join("\n", claudeMoved));

        // Codex reads a name between quotes as the same name, in each shape that the entry can have.
        await File.WriteAllTextAsync(
            codex,
            "\"mcp_servers\".browserai.first = 1\n['mcp_servers'.browserai]\nsecond = 2\n[\"mcp_servers\".other]\nthird = 3\n[\"mcp_servers\"]\nbrowserai.fourth = 4\n");

        var quoted = string.Join("\n", await RegistrationReadingsAsync(profile.Path));

        await Assert.That(quoted).Contains("first = 1").And.Contains("second = 2").And.Contains("fourth = 4");
        await Assert.That(quoted).DoesNotContain("third = 3");

        // A change on any line of the entry shows, however TOML lets a person write it, and one in the next table does not.
        foreach (var written in (string[])
        [
            "\"mcp_servers\".\"browserai\".command = '''\nC:/x/BrowserAI.exe'''\n",
            "mcp_servers.browserai.command = 'BrowserAI.exe'\nmcp_servers.browserai.args = [ # the list ends with ]\n  '--data-root',\n\n  'C:/x',\n]\n",
            "mcp_servers.browserai.args = [ '[', ']]',\n  'C:/x' ]\n",
            "mcp_servers = { browserai = {\n  command = 'C:/x/BrowserAI.exe' } }\n",
            "[mcp_servers]\n'browserai' = {\n  command = 'C:/x/BrowserAI.exe' }\n",
            "[ mcp_servers . 'browserai' ] # by hand\ncommand = \"\"\"\nC:/x/BrowserAI.exe\"\"\"\n",
        ])
        {
            const string Next = "\n[mcp_servers.other]\nthird = 3\n";

            await File.WriteAllTextAsync(codex, written + Next);

            var asWritten = string.Join("\n", await RegistrationReadingsAsync(profile.Path));

            await File.WriteAllTextAsync(codex, written.Replace("C:/x", "C:/y", StringComparison.Ordinal) + Next.Replace('3', '4'));

            await Assert.That(asWritten).Contains("C:/x").And.DoesNotContain("third = 3");
            await Assert.That(string.Join("\n", await RegistrationReadingsAsync(profile.Path)))
                .IsEqualTo(asWritten.Replace("C:/x", "C:/y", StringComparison.Ordinal));
        }

        // Nor does a line about another server in the same table, whose values can be private: every value here ends on
        // its own line.
        foreach (var written in (string[])
        [
            "[mcp_servers]\nbrowserai.command = 'C:/x/BrowserAI.exe'\nother.second = 3\nbrowserai.args = [ '--data-root', \"C:/x\" ] # not [ open\n",
            "[mcp_servers]\nbrowserai = { command = \"C:/x/BrowserAI.exe\", args = [ \"a \\\" ] }\" ], env = { K = '{' } }\n",
            "mcp_servers.browserai.command = '''C:/x/BrowserAI.exe'''\n",
        ])
        {
            const string Next = "other.env.TOKEN = 3\n";

            await File.WriteAllTextAsync(codex, written + Next);

            var asWritten = string.Join("\n", await RegistrationReadingsAsync(profile.Path));

            await File.WriteAllTextAsync(codex, (written + Next).Replace("C:/x", "C:/y", StringComparison.Ordinal).Replace("= 3", "= 4", StringComparison.Ordinal));

            await Assert.That(asWritten).Contains("C:/x").And.DoesNotContain("other.");
            await Assert.That(string.Join("\n", await RegistrationReadingsAsync(profile.Path)))
                .IsEqualTo(asWritten.Replace("C:/x", "C:/y", StringComparison.Ordinal));
        }

        // An entry that is not there says so, for each client.
        await File.WriteAllTextAsync(claude, """{ "mcpServers": { "other": { "command": "c:/other.exe" } } }""");
        await File.WriteAllTextAsync(codex, "[mcp_servers.other]\ncommand = 'c:/other.exe'\n");

        var absent = await RegistrationReadingsAsync(profile.Path);

        await Assert.That(absent.Count(line => line.Contains("ABSENT", StringComparison.Ordinal))).IsEqualTo(2).Because(string.Join("\n", absent));
    }

    /// <summary>
    /// Another server of Codex is nobody's business here, also when browserai is a part of its name or stands in one of its
    /// values: a change of it would stop a gate.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task TheClearanceLeavesOutAServerThatOnlyNamesBrowserAi()
    {
        using var profile = await ScratchDirectory.CreateAsync("clearance-others");

        const string Entry = "browserai.command = 'C:/x/BrowserAI.exe'";
        const string Others = """
            browserai_dev.command = 'C:/other/1.exe'
            other.args = ['C:/Source/BrowserAI', 'C:/other/1']
            "browserai.dev".command = 'C:/other/1.exe'

            [mcp_servers.'browserai.two']
            command = 'C:/other/1.exe'
            """;

        var codex = Path.Combine(Directory.CreateDirectory(Path.Combine(profile.Path, ".codex")).FullName, "config.toml");

        await File.WriteAllTextAsync(codex, $"[mcp_servers]\n{Entry}\n{Others}");

        var before = string.Join("\n", await RegistrationReadingsAsync(profile.Path));

        await Assert.That(before).Contains(Entry).And.DoesNotContain("C:/other");

        // Nor is one of them in a map on one line, which is copied whole when BrowserAI is in it.
        await File.WriteAllTextAsync(codex, "mcp_servers = { other = { args = ['C:/Source/BrowserAI.exe', 'C:/other/1'] }, browserai-dev = { command = 'C:/other/1.exe' }, 'browserai.two' = { command = 'C:/other/1.exe' } }");

        await Assert.That(string.Join("\n", await RegistrationReadingsAsync(profile.Path))).DoesNotContain("C:/other");
    }

    /// <summary>
    /// A Codex entry whose keys stand under <c>[mcp_servers]</c> is gone when that line is, because Codex then reads the
    /// same keys as something else. So the clearance shows a difference.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task TheClearanceSeesACodexEntryThatHasLostTheNameOfItsTable()
    {
        using var profile = await ScratchDirectory.CreateAsync("clearance-table");

        const string Entry = "browserai.command = 'C:/x/BrowserAI.exe'\nbrowserai.args = ['--data-root', 'C:/x']\n";

        var codex = Path.Combine(Directory.CreateDirectory(Path.Combine(profile.Path, ".codex")).FullName, "config.toml");

        await File.WriteAllTextAsync(codex, "[mcp_servers]\n" + Entry);

        var before = string.Join("\n", await RegistrationReadingsAsync(profile.Path));

        await Assert.That(before).Contains("C:/x/BrowserAI.exe");

        await File.WriteAllTextAsync(codex, Entry);

        await Assert.That(string.Join("\n", await RegistrationReadingsAsync(profile.Path))).IsNotEqualTo(before);
    }

    /// <summary>The clearance reads the user's own PATH, kind and text, byte for byte.</summary>
    /// <remarks>
    /// The install and uninstall hooks write the real <c>HKCU\Environment\Path</c>, and every gate
    /// runs them for the test pack, so the value has to come out as it went in. It reads the value twice,
    /// so no installer test runs beside it.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    [NotInParallel("installer")]
    public async Task TheClearanceReadsTheUserPathByteForByte()
    {
        using var profile = await ScratchDirectory.CreateAsync("clearance-path");

        var lines = await ClearanceAsync(
            "suite-path",
            [],
            new Dictionary<string, string?>
            {
                ["USERPROFILE"] = profile.Path,
                ["APPDATA"] = Path.Combine(profile.Path, "AppData", "Roaming"),
            });

        var header = Array.FindIndex(lines, line => line.Contains(@"HKCU\Environment Path", StringComparison.Ordinal));

        await Assert.That(header).IsGreaterThan(-1).Because(string.Join("\n", lines));

        var value = BrowserAI.Registration.RegistryUserPathStore.User.Read();
        var expected = value is null
            ? "  Path ABSENT"
            : $"  kind={value.Kind} chars={value.Text.Length} sha256={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.Unicode.GetBytes(value.Text)))}";

        await Assert.That(lines[header + 1]).IsEqualTo(expected);
    }

    /// <summary>
    /// The clearance names every entry of the user PATH under the suite's scratch folder as one that
    /// must be absent, each with a line that removes it and leaves the value's kind and every other
    /// entry as they were, and names none once they have gone.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A run that is cut off leaves such an entry, and a comparison of the value before and after a
    /// run does not see one that was there both times.
    /// </para>
    /// <para>
    /// Driven against a scratch key, so the real PATH is never written. The value holds the shapes a
    /// removal can get wrong: an empty entry in the middle and one at the end, the same entry twice,
    /// the scratch folder in another case, an entry in quotes with an apostrophe in it, one that
    /// names the folder through <c>%LOCALAPPDATA%</c>, a folder whose name only begins like the
    /// scratch folder's, and the real install's own entry. Each removal line runs from a file, the
    /// way a person would paste it into PowerShell.
    /// </para>
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task TheClearanceNamesAUserPathEntryUnderTheSuitesScratchFolderWithTheLineThatRemovesIt()
    {
        var key = $@"Software\BrowserAI.Tests\ClearancePath-{Guid.NewGuid():N}";
        var scratch = ScratchRoot.ProfileScratchAsComposed;
        var run = Guid.NewGuid().ToString("N");

        var leftover = Path.Combine(scratch, $"real-scheduler-disabled-{run}", "current");
        var otherCase = Path.Combine(scratch.ToUpperInvariant(), $"real-install-{run}", "current");
        var quoted = $"\"{Path.Combine(scratch, $"it's-{run}", "current")}\"";
        var byVariable = $@"%LOCALAPPDATA%\BrowserAI-test-scratch\by-variable-{run}\current";
        var unrelated = @"%USERPROFILE%\go\bin";
        var tools = @"C:\Tools";
        var alike = $@"{scratch}-other-{run}\current";
        var installed = Path.Combine(Path.GetDirectoryName(scratch)!, "BrowserAI.app", "current");

        var value = string.Join(';', unrelated, leftover, string.Empty, tools, leftover, otherCase, alike, quoted, byVariable, installed, string.Empty);
        string[] flagged = [leftover, otherCase, quoted, byVariable];
        var after = string.Join(';', unrelated, string.Empty, tools, alike, installed, string.Empty);

        (string Flag, List<string> Removals) left;
        (string Flag, List<string> Removals) gone;
        (Microsoft.Win32.RegistryValueKind Kind, string Text) removed;

        using var scripts = await ScratchDirectory.CreateAsync("clearance-path-removal");

        try
        {
            using (var environment = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(key, writable: true))
            {
                environment.SetValue("Path", value, Microsoft.Win32.RegistryValueKind.ExpandString);
            }

            left = await UserPathReadingAsync(key);

            await Assert.That(left.Removals.Count).IsEqualTo(flagged.Length).Because(string.Join("\n", left.Removals));

            for (var index = 0; index < left.Removals.Count; index++)
            {
                // Checked before it runs: a line that named the real key would rewrite the user's own PATH.
                await Assert.That(left.Removals[index]).IsEqualTo(UserPathRemoval(key, flagged[index]));

                var file = Path.Combine(scripts.Path, $"remove-{index}.ps1");
                await File.WriteAllTextAsync(file, left.Removals[index]["  remove with: ".Length..] + "\n");

                var removal = await ChildRunner.RunAsync(
                    "pwsh",
                    ["-NoProfile", "-NonInteractive", "-File", file],
                    scripts.Path,
                    TestDefaults.ProcessHang);

                await Assert.That(removal.ExitCode).IsEqualTo(0).Because($"{removal.StandardOutput}{removal.StandardError}");
            }

            using (var environment = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key)!)
            {
                removed = (
                    environment.GetValueKind("Path"),
                    (string)environment.GetValue("Path", null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames)!);
            }

            gone = await UserPathReadingAsync(key);
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
        }

        await Assert.That(left.Flag).IsEqualTo($"{UserPathScratchLabel}{string.Join(" | ", flagged)} <<< MUST BE ABSENT");
        await Assert.That(removed.Kind).IsEqualTo(Microsoft.Win32.RegistryValueKind.ExpandString);
        await Assert.That(removed.Text).IsEqualTo(after);
        await Assert.That(gone.Flag).IsEqualTo($"{UserPathScratchLabel}none");
        await Assert.That(gone.Removals).IsEmpty();
    }

    /// <summary>What the clearance's PATH reading writes before the entries under the scratch folder.</summary>
    internal const string UserPathScratchLabel = @"  entries under %LOCALAPPDATA%\BrowserAI-test-scratch: ";

    /// <summary>The line the clearance prints under a PATH entry that must be absent.</summary>
    /// <remarks>
    /// The value is read unexpanded and split on every semicolon, and the entry is compared case for
    /// case, so an empty entry and a <c>%NAME%</c> one go back exactly as they were. The kind is read
    /// before the write and written with it.
    /// </remarks>
    internal static string UserPathRemoval(string key, string entry) =>
        "  remove with: $environment = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey(" + Shells.Quoted(key) + ", $true); "
        + "$environment.SetValue('Path', (@($environment.GetValue('Path', '', 'DoNotExpandEnvironmentNames').Split(';') | Where-Object { $_ -cne " + Shells.Quoted(entry) + " }) -join ';'), $environment.GetValueKind('Path')); "
        + "$environment.Dispose()";

    /// <summary>
    /// Runs the clearance script over an environment key and returns its scratch-folder line and the
    /// removal lines under it.
    /// </summary>
    private static async Task<(string Flag, List<string> Removals)> UserPathReadingAsync(string environmentKey)
    {
        var lines = await ClearanceAsync("suite-path-entries", ["-EnvironmentKey", environmentKey]);
        var header = Array.FindIndex(lines, line => line == $@"--- HKCU\{environmentKey} Path, read raw ---");
        var flag = Array.FindIndex(lines, Math.Max(header, 0), line => line.StartsWith(UserPathScratchLabel, StringComparison.Ordinal));

        if (header < 0 || flag < 0)
        {
            throw new InvalidOperationException($"The clearance printed no reading of the scratch key's PATH entries:\n{string.Join("\n", lines)}");
        }

        var removals = new List<string>();

        for (var index = flag + 1; index < lines.Length && lines[index].StartsWith("  remove with: ", StringComparison.Ordinal); index++)
        {
            removals.Add(lines[index]);
        }

        return (lines[flag], removals);
    }

    /// <summary>
    /// The clearance snapshot names a task left behind under the test pack's id, and says none once
    /// it has gone.
    /// </summary>
    /// <remarks>
    /// The test pack's install hook registers a sign-in task in the user's own Task Scheduler, and a
    /// run that is cut off leaves it. Driven against the real scheduler with two tasks this test
    /// registers and removes itself. The second has an id that extends the test pack's, as a planted
    /// build derives one, so a pattern that ends at the test pack's id would miss it.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task TheClearanceNamesATestPackTaskLeftBehind()
    {
        using var root = await ScratchDirectory.CreateAsync("clearance-task");

        string[] names =
        [
            BrowserAI.Registration.SignInTask.NameFor(ReleaseLayout.TestPackId, root.Path),
            BrowserAI.Registration.SignInTask.NameFor($"{ReleaseLayout.TestPackId}.planted", root.Path),
        ];
        var definition = BrowserAI.Registration.SignInTask.DefinitionFor(
            Path.Combine(root.Path, "current", "BrowserAI.exe"),
            BrowserAI.Interop.NamedPipes.CurrentUserSid(),
            root.Path);

        string flag;
        List<string> removals;

        try
        {
            foreach (var name in names)
            {
                // Nothing has this name: its root is a folder this test just made.
                var registered = await PatientScheduler.Real.RegisterAsync(name, definition);

                await Assert.That(registered.Change).IsEqualTo(BrowserAI.Registration.TaskChange.Registered).Because(registered.Detail);
            }

            (flag, removals) = await TaskReadingAsync();
        }
        finally
        {
            foreach (var name in names)
            {
                _ = await PatientScheduler.Real.RemoveAsync(name);
            }
        }

        await Assert.That(flag).Contains("MUST BE ABSENT");
        await Assert.That(flag).DoesNotContain($"{ReleaseLayout.PackId} sign-in ").Because("the shipping install's own task is never a test pack's");

        foreach (var name in names)
        {
            await Assert.That(flag).Contains(name);
            await Assert.That(removals).Contains($@"  remove with: Unregister-ScheduledTask -TaskPath '\' -TaskName '{name}' -Confirm:$false");
        }

        var (gone, _) = await TaskReadingAsync();

        foreach (var name in names)
        {
            await Assert.That(gone).DoesNotContain(name);
        }
    }

    /// <summary>
    /// The clearance snapshot names a test pack's toast activator left behind, with the class the
    /// product derives, and says it is absent once it has gone.
    /// </summary>
    /// <remarks>
    /// Driven against a scratch key, because no test writes the activator where Windows reads it. The
    /// product's own registration writes it and takes it out. The class the script prints is compared
    /// with <see cref="Updates.ToastActivatorRegistration.ClassFor"/>, so the two derivations cannot
    /// drift apart.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task TheClearanceNamesATestPacksActivatorLeftBehind()
    {
        var key = $@"Software\BrowserAI.Tests\ClearanceClasses-{Guid.NewGuid():N}";
        var id = "velopack." + ReleaseLayout.TestPackId;
        const string Program = @"C:\Users\someone\AppData\Local\BrowserAI-test-scratch\left-behind\current\BrowserAI.exe";
        var expectedClass = Updates.ToastActivatorRegistration.ClassFor(id).ToString("B").ToUpperInvariant();

        string left;
        string gone;

        try
        {
            using (var classes = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(key, writable: true))
            {
                Updates.ToastActivatorRegistration.Register(classes, id, Program);
            }

            left = await ActivatorReadingAsync(key, id);

            using (var classes = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(key, writable: true))
            {
                _ = Updates.ToastActivatorRegistration.Unregister(classes, id, Program);
            }

            gone = await ActivatorReadingAsync(key, id);
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
        }

        await Assert.That(left).IsEqualTo($"  {id} class {expectedClass}: PRESENT <<< MUST BE ABSENT (CustomActivator={expectedClass} starts=\"{Program}\" -ToastActivated)");
        await Assert.That(gone).IsEqualTo($"  {id} class {expectedClass}: ABSENT");
    }

    /// <summary>
    /// The clearance snapshot names the scheme of the page's folder links: the shipping one as
    /// it stands, and the test pack's as one that must be absent, with the command it starts, until
    /// the product's own unregistration takes it out.
    /// </summary>
    /// <remarks>
    /// The test pack's hooks register <c>browserai-test</c> beside a real install in every gate, and
    /// an installer test that is stopped halfway leaves it. No test may write or remove the real
    /// <c>browserai</c>. Driven against a scratch key.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task TheClearanceNamesATestPacksLinkSchemeLeftBehind()
    {
        var key = $@"Software\BrowserAI.Tests\ClearanceSchemes-{Guid.NewGuid():N}";
        const string Install = @"C:\Users\someone\AppData\Local\BrowserAI-test-scratch\left-behind";
        const string Shipping = @"C:\Users\someone\AppData\Local\BrowserAI.app";
        var program = Path.Combine(Install, "current", "BrowserAI.exe");

        (string Real, string Test, string? Removal) left;
        (string Real, string Test, string? Removal) gone;
        (string Real, string Test, string? Removal) unmarked;

        try
        {
            using (var classes = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(key, writable: true))
            {
                _ = Registration.LinkSchemeStep.ApplyTo(classes, Registration.RegistrationIntent.Install, Shipping, Hosting.StandardLocation.ShippingPackId, Registration.InstallerSettings.None);
                _ = Registration.LinkSchemeStep.ApplyTo(classes, Registration.RegistrationIntent.Install, Install, ReleaseLayout.TestPackId, Registration.InstallerSettings.None);
            }

            left = await SchemeReadingAsync(key);

            using (var classes = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(key, writable: true))
            {
                _ = Registration.LinkSchemeStep.ApplyTo(classes, Registration.RegistrationIntent.Uninstall, Install, ReleaseLayout.TestPackId, Registration.InstallerSettings.None);
            }

            gone = await SchemeReadingAsync(key);

            // Without its one value the shipping scheme opens no link, and its command stands there as before.
            using (var scheme = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{key}\{Registration.LinkScheme.ShippingScheme}", writable: true))
            {
                scheme.DeleteValue(Registration.LinkScheme.UrlProtocolValue);
            }

            unmarked = await SchemeReadingAsync(key);
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
        }

        var real = $"  browserai: starts=\"{Path.Combine(Shipping, "current", "BrowserAI.exe")}\" --link \"%1\"";

        await Assert.That(unmarked.Real).IsEqualTo($"{real}, URL Protocol=ABSENT");
        await Assert.That(unmarked.Test).IsEqualTo(gone.Test);

        real += ", URL Protocol=present";

        await Assert.That(left.Real).IsEqualTo(real);
        await Assert.That(left.Test).IsEqualTo($"  browserai-test: PRESENT <<< MUST BE ABSENT (starts=\"{program}\" --link \"%1\")");
        await Assert.That(gone.Real).IsEqualTo(real);
        await Assert.That(gone.Test).IsEqualTo("  browserai-test: ABSENT");

        // The line after a reading that must be absent is the command that removes it. A reading that is
        // absent has none.
        await Assert.That(left.Removal).IsEqualTo($@"  remove with: Remove-Item -LiteralPath 'HKCU:\{key}\browserai-test' -Recurse");
        await Assert.That(gone.Removal).IsNull();
    }

    /// <summary>
    /// Runs the clearance script over a classes key and returns the shipping scheme's line, the test
    /// pack's, and the removal line under it.
    /// </summary>
    private static async Task<(string Real, string Test, string? Removal)> SchemeReadingAsync(string classesKey)
    {
        var lines = await ClearanceAsync("suite-scheme", ["-ClassesKey", classesKey]);
        var real = Array.FindIndex(lines, line => line.StartsWith("  browserai: ", StringComparison.Ordinal));
        var test = Array.FindIndex(lines, line => line.StartsWith("  browserai-test: ", StringComparison.Ordinal));

        if (real < 0 || test < 0)
        {
            throw new InvalidOperationException($"The clearance printed no reading of the folder links' scheme:\n{string.Join("\n", lines)}");
        }

        var removal = test + 1 < lines.Length && lines[test + 1].StartsWith("  remove with: ", StringComparison.Ordinal) ? lines[test + 1] : null;

        return (lines[real], lines[test], removal);
    }

    /// <summary>Runs the clearance script over a classes key and returns one id's activator line.</summary>
    private static async Task<string> ActivatorReadingAsync(string classesKey, string id)
    {
        var lines = await ClearanceAsync("suite-activator", ["-ClassesKey", classesKey]);

        return lines.SingleOrDefault(line => line.StartsWith($"  {id} class ", StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"The clearance printed no reading of the activator of {id}:\n{string.Join("\n", lines)}");
    }

    /// <summary>
    /// Runs the clearance script and returns its line on the test packs' tasks and the removal lines under it.
    /// </summary>
    private static async Task<(string Flag, List<string> Removals)> TaskReadingAsync()
    {
        var lines = await SnapshotAsync("suite-task");
        var at = lines.FindIndex(line => line.StartsWith("  tasks of a test pack, BrowserAI.app.*: ", StringComparison.Ordinal));

        await Assert.That(at).IsGreaterThan(0).Because(string.Join("\n", lines));

        return (lines[at], [.. lines.Skip(at + 1).TakeWhile(line => line.StartsWith("  remove with: ", StringComparison.Ordinal))]);
    }

    /// <summary>A <c>.claude.json</c> with a BrowserAI entry among other things.</summary>
    private static string ClaudeConfiguration(string command, string other, int startups) =>
        $$"""
        {
          "numStartups": {{startups}},
          "mcpServers": {
            "other": { "command": "c:/{{other}}.exe", "args": [] },
            "browserai": { "type": "stdio", "command": {{System.Text.Json.JsonSerializer.Serialize(command)}}, "args": [], "env": {} }
          },
          "projects": { "c:/somewhere": { "allowedTools": [ "{{other}}" ] } }
        }
        """;

    /// <summary>A <c>config.toml</c> with a BrowserAI table among other tables.</summary>
    private static string CodexConfiguration(string command, string other, string model, bool appended) =>
        $"model = \"{model}\"\n\n"
        + $"[mcp_servers.other]\ncommand = 'c:/{other}.exe'\n\n"
        + $"[mcp_servers.browserai]\ncommand = '{command}'\nargs = []\n\n"
        + "[mcp_servers.browserai.env]\nK = 'V'\n\n"
        + "[projects.'c:/somewhere']\ntrust_level = \"trusted\"\n"
        + (appended ? $"\n[notice]\nhide_{other} = true\n" : string.Empty);

    /// <summary>
    /// Runs the clearance script against a scratch profile and returns its two registration readings.
    /// </summary>
    private static async Task<List<string>> RegistrationReadingsAsync(string profile)
    {
        // The child's own block, so this process's environment stays as it is.
        return RegistrationReadingsIn(await ClearanceAsync(
            "suite-tag",
            [],
            new Dictionary<string, string?>
            {
                ["USERPROFILE"] = profile,
                ["APPDATA"] = Path.Combine(profile, "AppData", "Roaming"),
            }));
    }

    /// <summary>Runs the clearance script, and returns the lines of the snapshot it wrote.</summary>
    /// <remarks>
    /// It ends with an error when one of its readings failed, and that can be a reading that the test does not ask about.
    /// So its words go into the test's output, and only a snapshot that is not there fails here.
    /// </remarks>
    /// <param name="name">What the snapshot is for. It becomes a part of the file's name.</param>
    /// <param name="arguments">The arguments besides the tag.</param>
    /// <param name="environment">What the script's own environment has instead of this process's.</param>
    private static async Task<string[]> ClearanceAsync(string name, string[] arguments, IReadOnlyDictionary<string, string?>? environment = null)
    {
        var tag = $"{name}-{Guid.NewGuid():N}";
        var snapshot = Path.Combine(RepositoryLayout.Root.FullName, ".work", "clearance", $"{tag}.txt");

        var run = await ChildRunner.RunAsync(
            "pwsh",
            ["-NoProfile", "-NonInteractive", "-File", RepositoryLayout.Script("Get-ClearanceSnapshot.ps1"), "-Tag", tag, .. arguments],
            RepositoryLayout.Root.FullName,
            TestDefaults.ProcessHang,
            environment);

        if (!run.Exited)
        {
            throw new TimeoutException($"The clearance script did not exit within {TestDefaults.ProcessHang} and was terminated. It said: {run.StandardOutput}{run.StandardError}");
        }

        return await SnapshotOfAsync(run, snapshot);
    }

    /// <summary>The snapshot that a run of the clearance script wrote, which is removed once it is read.</summary>
    private static async Task<string[]> SnapshotOfAsync(ChildRunner.Result run, string snapshot)
    {
        var ended = $"The clearance script ended with {run.ExitCode}. It said: {run.StandardOutput}{run.StandardError}";

        if (run.ExitCode is not 0)
        {
            Patience.Say(ended);
        }

        if (!File.Exists(snapshot))
        {
            throw new InvalidOperationException($"There is no snapshot '{snapshot}'. {ended}");
        }

        try
        {
            return await File.ReadAllLinesAsync(snapshot);
        }
        finally
        {
            await TestFiles.RemoveAsync(snapshot);
        }
    }

    /// <summary>The two registration readings out of a whole snapshot.</summary>
    /// <remarks>
    /// Each starts at a line that is not indented and names the client's file, and runs through the
    /// indented lines under it.
    /// </remarks>
    private static List<string> RegistrationReadingsIn(IEnumerable<string> lines)
    {
        var kept = new List<string>();
        var inside = false;

        foreach (var line in lines)
        {
            if (!line.StartsWith(' ', StringComparison.Ordinal))
            {
                inside = line.Contains(".claude.json", StringComparison.Ordinal)
                    || line.Contains("config.toml", StringComparison.Ordinal);
            }

            if (inside)
            {
                kept.Add(line);
            }
        }

        return kept;
    }

    /// <summary>What is wrong with a clearance script's registration reading, one complaint per fault.</summary>
    private static List<string> ClearanceOffences(string code)
    {
        var offences = new List<string>();

        if (ClientInvocation().IsMatch(code))
        {
            offences.Add("it starts the client to read the registration, and the client can write ~/.claude.json while it answers");
        }

        if (!code.Contains(".claude.json", StringComparison.Ordinal) || !code.Contains("ConvertFrom-Json", StringComparison.OrdinalIgnoreCase))
        {
            offences.Add("it does not read the browserai entry out of ~/.claude.json with a parse");
        }

        return offences;
    }

    /// <summary>A script's text with its comments blanked and its lines kept.</summary>
    private static string CodeOf(string text, string suffix)
    {
        var characters = text.ToCharArray();

        foreach (var (start, end) in Commentary.SpansOf(text, suffix))
        {
            for (var at = start; at < end; at++)
            {
                if (characters[at] is not '\n')
                {
                    characters[at] = ' ';
                }
            }
        }

        return new string(characters);
    }

    /// <summary>A call to the Claude Code client's MCP verbs.</summary>
    [GeneratedRegex(@"\bclaude(?:\.exe)?\s+mcp\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ClientInvocation();

    /// <summary>The four gate drivers, what each must force, and whether it is a release half.</summary>
    private static (string File, string Expected, bool Release)[] GateDrivers { get; } =
    [
        ("Invoke-OrdinaryGate.ps1", "upper", false),
        ("Invoke-ReleaseGate.ps1", "upper", true),
        ("invoke-ordinary-gate.sh", "lower", false),
        ("invoke-release-gate.sh", "lower", true),
    ];

    /// <summary>What a driver declares in <c>BROWSERAI_DRIVE_CASE</c>, or <see langword="null"/>.</summary>
    private static string? Declared(string text)
    {
        var match = DriveCaseDeclaration().Match(text);

        return match.Success ? match.Groups["case"].Value : null;
    }

    /// <summary>
    /// Which case a driver forces onto the drive letter, or <see langword="null"/> when it forces
    /// nothing.
    /// </summary>
    /// <remarks>
    /// Read from the expression that does it, <c>ToUpperInvariant</c> in PowerShell and <c>tr</c> in
    /// Git Bash, so a driver that was copied from the other shell and half edited is caught.
    /// </remarks>
    private static string? Forced(string text, string file)
    {
        if (file.EndsWith(".sh", StringComparison.OrdinalIgnoreCase))
        {
            var match = ShellCaseForcing().Match(text);

            return match.Success
                ? match.Groups["from"].Value.StartsWith('A', StringComparison.Ordinal) ? "lower" : "upper"
                : null;
        }

        var powershell = PowerShellCaseForcing().Match(text);

        // Mapped and not lower-cased, because CA1308 refuses ToLowerInvariant.
        return powershell.Success
            ? powershell.Groups["case"].Value is "Upper" ? "upper" : "lower"
            : null;
    }

    /// <summary>The declaration, in either shell's assignment syntax.</summary>
    [GeneratedRegex(@"BROWSERAI_DRIVE_CASE\s*=\s*'?(?<case>upper|lower)'?")]
    private static partial Regex DriveCaseDeclaration();

    /// <summary>PowerShell's expression for the drive letter's case.</summary>
    [GeneratedRegex(@"To(?<case>Upper|Lower)Invariant\(\)")]
    private static partial Regex PowerShellCaseForcing();

    /// <summary>An assignment of the release variable, in either shell's syntax.</summary>
    [GeneratedRegex(@"(?:\$env:)?BROWSERAI_RELEASE_RUN\s*=\s*'?1'?")]
    private static partial Regex ReleaseRunAssignment();

    /// <summary>A <c>tr</c> that changes the drive letter's case, with the direction it maps from.</summary>
    [GeneratedRegex(@"tr\s+'(?<from>A-Z|a-z)'\s+'(?:a-z|A-Z)'")]
    private static partial Regex ShellCaseForcing();
}
