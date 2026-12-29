// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Text.RegularExpressions;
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
    /// overwrite its parent's block while the parent is still running.
    /// </remarks>
    public static string ReportPath { get; } = ProbeReportFile is { Length: > 0 } probe
        ? Path.Combine(Path.GetDirectoryName(probe)!, "suite-coverage.txt")
        : Path.Combine(RepositoryLayout.Root.FullName, ".work", "suite-coverage.txt");

    /// <summary>Takes the filter reading before anything else runs.</summary>
    /// <remarks>
    /// TUnit fills the contexts before it runs a hook. A filter read before that is
    /// <see langword="null"/>, just like that of a run that has no filter.
    /// </remarks>
    [Before(TestSession)]
    public static void ReadWhetherThisRunWasFiltered() => SuiteFilter.Take();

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
    /// <see cref="InstallerLock"/>.
    /// </para>
    /// <para>
    /// Give this hook no cancellation token. TUnit 1.95 limits a hook to five minutes, and applies
    /// the limit only by cancelling the token it hands to the hook's body, so with a token the wait
    /// would be cut short.
    /// </para>
    /// </remarks>
    [Before(TestSession)]
    public static async Task TakeTheInstallerLock() => await InstallerLock.TakeAsync();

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

        var summary = await SuiteEnvironment.SummaryAsync();

        // Console.WriteLine does not reach the output from a session hook: the platform replaces
        // Console.Out for the session and gives captured text to tests, and a hook is no test. So this
        // writes to the real standard output handle and leaves it open for the run summary. That
        // reaches a direct run of the test executable and not `dotnet test`, which does not forward the
        // test host's console (TUnit 1.65). A gate run therefore reads the file at ReportPath. The pump
        // writes the handle on a thread of its own, so no pool thread is blocked.
#pragma warning disable CA2000 // The pump disposes the stream it wraps.
        await using (var standardOutput = BrowserAI.Protocol.StdioChannel.PumpWrites(Console.OpenStandardOutput()))
#pragma warning restore CA2000
        {
            await standardOutput.WriteAsync(new UTF8Encoding(false).GetBytes(summary + Environment.NewLine));
            await standardOutput.FlushAsync();
        }

        await (TestSessionContext.Current?.OutputWriter.WriteLineAsync(summary) ?? Task.CompletedTask);

        try
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(ReportPath)!);
            await File.WriteAllTextAsync(ReportPath, summary + Environment.NewLine);
        }
        catch (IOException)
        {
            // The file is a convenience and never turns a green run red.
        }
        catch (UnauthorizedAccessException)
        {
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

        RefuseWhatThisRunsOwnReadingsForbid(await SuiteEnvironment.RefusalForWhatThisRunCouldNotTellAsync());
    }

    /// <summary>
    /// Fails the whole run when one of its own readings forbids it. All the refusals travel in one
    /// exception.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A release run may not be filtered. In every mode a run fails when a process of its own put a
    /// window on the screen or took the foreground, when a Firefox of its own started in safe mode,
    /// when it could not tell whether a client is installed, and when a process it started reached
    /// an AI app's settings without a test's own folders.
    /// </para>
    /// <para>
    /// Called from a session hook because a filter can deselect a test and cannot deselect a hook.
    /// An exception from the hook makes the test host exit with a code other than zero (10 in TUnit
    /// 1.65). It is thrown after the block is written, because a refused run is read from that
    /// block. A run that never starts a session is refused by nothing.
    /// </para>
    /// </remarks>
    private static void RefuseWhatThisRunsOwnReadingsForbid(string? couldNotTell)
    {
        var refusals = new List<string>();

        if (SuiteFilter.Decision is SuiteFilterDecision.Refuse)
        {
            refusals.Add(SuiteFilter.Refusal(SuiteFilter.Reading, SuiteEnvironment.IsReleaseRun));
        }

        if (WindowWatch.Refusal(WindowWatch.Reading, SuiteEnvironment.IsReleaseRun) is { } windows)
        {
            refusals.Add(windows);
        }

        if (SafeModeWatch.Refusal(SafeModeWatch.Reading) is { } safeMode)
        {
            refusals.Add(safeMode);
        }

        if (couldNotTell is not null)
        {
            refusals.Add(couldNotTell);
        }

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
        var tool = new ScriptedRegisterAi(
            TimedOutRun,
            StatusAnswer((ClaudeId, ScriptedClaude, null), (CodexId, null, "Codex was not found on this machine.")));

        var found = await SuiteEnvironment.FindClientsAsync(tool);

        await Assert.That(tool.Calls.Count).IsEqualTo(2).Because("the first ask ran out of time and the question is asked once more");
        await Assert.That(FakeRegisterAi.Option(tool.Calls[0].Arguments, "--timeout")).IsEqualTo(WholeSeconds(Registration.McpRegistrar.ToolTimeout));
        await Assert.That(tool.Calls[0].Budget).IsEqualTo(Registration.McpRegistrar.ToolBudget);
        await Assert.That(FakeRegisterAi.Option(tool.Calls[1].Arguments, "--timeout")).IsEqualTo(WholeSeconds(SuiteEnvironment.SecondAskTimeout));
        await Assert.That(tool.Calls[1].Budget).IsEqualTo(SuiteEnvironment.SecondAskWait);

        // Longer, and with more room past RegisterAI's own limit than the product leaves.
        await Assert.That(SuiteEnvironment.SecondAskTimeout).IsGreaterThan(Registration.McpRegistrar.ToolTimeout);
        await Assert.That(SuiteEnvironment.SecondAskWait - SuiteEnvironment.SecondAskTimeout)
            .IsGreaterThan(Registration.McpRegistrar.ToolBudget - Registration.McpRegistrar.ToolTimeout);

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
        var summary = await SuiteEnvironment.SummaryAsync();

        await Assert.That(summary).Contains("published slice");
        await Assert.That(summary).Contains("repository payload");
        await Assert.That(summary).Contains("Chromium");
        await Assert.That(summary).Contains("Firefox");
        await Assert.That(summary).Contains("packed release");
        await Assert.That(summary).Contains("client CLI");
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

        // The start reading was taken, which shows that the session hook ran.
        await Assert.That(CommitCharge.AtStart.Answered)
            .IsTrue()
            .Because("SuiteCoverage.TakeTheCommitChargeReading is a [Before(TestSession)] hook, so by the time any test runs the start reading exists -- and a start reading that was never taken makes the start-versus-end difference, which is the whole point of taking two, unavailable");

        foreach (var capability in SuiteEnvironment.All)
        {
            var state = await SuiteEnvironment.StateOfAsync(capability);

            await Assert.That(summary).Contains(SuiteEnvironment.StateWord(state).Trim());
        }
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
        await Assert.That(CommitCharge.RowFor(at(0.95), at(0.95))).Contains("internals/HAZARDS.md");
        await Assert.That(CommitCharge.RowFor(at(0.80), at(0.80))).Contains("quieter machine");

        // This run's own row: that it is there, and never what it says.
        await Assert.That(CommitCharge.CoverageRow).Contains(CommitCharge.Title);
        await Assert.That(CommitCharge.CoverageRow).Contains("Committed Bytes");
        await Assert.That(CommitCharge.CoverageRow)
            .DoesNotContain("<unreadable>")
            .Because("GetPerformanceInfo answering is the premise of the whole row, and a machine where it does not is one this run cannot say anything about");
    }

    /// <summary>
    /// The run states how fresh the published binary is, and a stale one reads as stale and not as
    /// a pass.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A check that says nothing when it passes gives a suspicion nothing to be compared with. A
    /// commit's date is no substitute: <c>git commit</c> records when it ran and touches no file of
    /// the working tree. So every run prints the two times and the margin.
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
        const string Newest = @"src\BrowserAI\Sessions\SessionLock.cs";

        var fresh = new PublishFreshnessReading(
            published,
            published - new TimeSpan(2, 51, 36),
            Newest,
            Inputs: 95,
            Newer: [],
            Absence: null);

        var stale = new PublishFreshnessReading(
            published,
            published + new TimeSpan(1, 2, 0),
            Newest,
            Inputs: 95,
            Newer: [Newest, @"third-party\sqlite\sqlite3.c"],
            Absence: null);

        var nothing = PublishFreshnessReading.Establishing(
            "nothing has been published: there is no directory at 'X'");

        await Assert.That(PublishedSlice.Judge(fresh)).IsEqualTo(PublishFreshnessVerdict.Fresh);
        await Assert.That(PublishedSlice.Judge(stale)).IsEqualTo(PublishFreshnessVerdict.Stale);
        await Assert.That(PublishedSlice.Judge(nothing)).IsEqualTo(PublishFreshnessVerdict.NotEstablished);

        // EnsureFresh refuses on `>` and never on `>=`, so an input stamped at the very moment of the
        // publish is not newer than it.
        var tie = fresh with { Newest = published };

        await Assert.That(tie.Margin).IsEqualTo(TimeSpan.Zero);
        await Assert.That(PublishedSlice.Judge(tie)).IsEqualTo(PublishFreshnessVerdict.Fresh);

        // Three different words, and none is the beginning of another.
        var words = new[] { PublishFreshnessVerdict.Fresh, PublishFreshnessVerdict.Stale, PublishFreshnessVerdict.NotEstablished }
            .Select(verdict => PublishedSlice.StateWord(verdict).Trim())
            .ToList();

        await Assert.That(words.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(3);
        await Assert.That(words.Count(word => words.Exists(other => other != word && other.StartsWith(word, StringComparison.Ordinal))))
            .IsEqualTo(0);

        // The passing row: both times, the margin and its direction, the newest input, and how many
        // there were.
        var freshRow = PublishedSlice.RowFor(fresh);

        await Assert.That(freshRow).Contains(PublishedSlice.FreshnessTitle);
        await Assert.That(freshRow).Contains(PublishedSlice.FreshState);
        await Assert.That(freshRow).Contains("2026-08-30T02:03:58.876Z");
        await Assert.That(freshRow).Contains("2026-08-29T23:12:22.876Z");
        await Assert.That(freshRow).Contains("2h51m36s newer than the newest of 95 inputs");
        await Assert.That(freshRow).Contains(Newest);

        await Assert.That(freshRow)
            .DoesNotContain("⚠️")
            .Because("a passing row states a margin and claims nothing more; the warning belongs to the band where the run's own results are worthless");

        // The stale row: the word, the direction, the count and the command.
        var staleRow = PublishedSlice.RowFor(stale);

        await Assert.That(staleRow).Contains(PublishedSlice.StaleState);
        await Assert.That(staleRow).Contains("1h02m00s OLDER than the newest of 95 inputs");
        await Assert.That(staleRow).Contains("2 of 95 are newer");
        await Assert.That(staleRow).Contains("THE PUBLISHED BINARY IS OLDER THAN THE SOURCE");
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

        // The version counts as well. It comes from the git height, so a commit that touches no input
        // changes the version and leaves every file time alone.
        var behind = fresh with { PublishedVersion = "1.1.1-alpha.0.72", TreeVersion = "1.1.1-alpha.0.73" };

        await Assert.That(PublishedSlice.Judge(behind)).IsEqualTo(PublishFreshnessVerdict.Stale);
        await Assert.That(PublishedSlice.RefusalFor(behind)).Contains("built as 1.1.1-alpha.0.72 and this tree derives 1.1.1-alpha.0.73");
        await Assert.That(PublishedSlice.RefusalFor(behind)).Contains(PublishedSlice.PublishCommand);

        var behindRow = PublishedSlice.RowFor(behind);

        await Assert.That(behindRow).Contains(PublishedSlice.StaleState);
        await Assert.That(behindRow).Contains("BUILT AS 1.1.1-alpha.0.72 AND THIS TREE DERIVES");
        await Assert.That(behindRow).DoesNotContain(PublishedSlice.FreshState);

        // The file times are still reported as they are: this binary is newer than every input.
        await Assert.That(behindRow).Contains("2h51m36s newer than the newest of 95 inputs");
        await Assert.That(behindRow).DoesNotContain("OLDER than");

        // Versions that agree change nothing in the verdict.
        var level = fresh with { PublishedVersion = "1.1.1-alpha.0.73", TreeVersion = "1.1.1-alpha.0.73" };

        await Assert.That(PublishedSlice.Judge(level)).IsEqualTo(PublishFreshnessVerdict.Fresh);
        await Assert.That(PublishedSlice.RowFor(level)).Contains("exe and tree both 1.1.1-alpha.0.73");

        // The live reading looks at both versions.
        var live = PublishedSlice.Measure();

        if (live.Absence is null)
        {
            await Assert.That(live.TreeVersion).IsEqualTo(BrowserAI.Hosting.BuildVersion.Current);
            await Assert.That(live.PublishedVersion).IsNotNull();
        }

        // The refusals, from made-up readings: arranging a stale publish would leave this tree in need
        // of a new one.
        await Assert.That(PublishedSlice.RefusalFor(stale)).Contains("older than 2 source file(s)");
        await Assert.That(PublishedSlice.RefusalFor(stale)).Contains(@"third-party\sqlite\sqlite3.c");
        await Assert.That(PublishedSlice.RefusalFor(stale)).Contains(PublishedSlice.PublishCommand);
        await Assert.That(PublishedSlice.RefusalFor(nothing)).Contains("There is no published binary");
        await Assert.That(PublishedSlice.RefusalFor(nothing)).Contains(PublishedSlice.PublishCommand);

        // The row reaches the block.
        var summary = await SuiteEnvironment.SummaryAsync();

        await Assert.That(summary).Contains(PublishedSlice.FreshnessTitle);
        await Assert.That(summary).Contains(PublishedSlice.StateWord(PublishedSlice.Verdict).Trim());

        // EnsureFresh refuses exactly the readings this row does not call FRESH.
        var refused = false;

        try
        {
            PublishedSlice.EnsureFresh();
        }
        catch (InvalidOperationException)
        {
            refused = true;
        }

        await Assert.That(refused)
            .IsEqualTo(PublishedSlice.Verdict is not PublishFreshnessVerdict.Fresh)
            .Because("the row and the refusal are two renderings of one reading, so a run whose block says FRESH while its slice arms refuse -- or the reverse -- would mean the row had grown an enumeration of its own");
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
    }

    /// <summary>This run is not one the gate would refuse.</summary>
    /// <remarks>
    /// The refusal itself is in the session hook of
    /// <see cref="SuiteCoverage.ReportWhatThisRunExercised"/>, because a filter can deselect this
    /// test. This one shows the refusal in the list of tests, where a person looks first.
    /// </remarks>
    [Test]
    public async Task ARunThatWasFilteredIsNeverARelease() =>
        await Assert.That(SuiteFilter.Decision)
            .IsNotEqualTo(SuiteFilterDecision.Refuse)
            .Because(SuiteFilter.Refusal(SuiteFilter.Reading, SuiteEnvironment.IsReleaseRun));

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
        if (Environment.GetEnvironmentVariable(SuiteFilter.ProbeVariable) is { Length: > 0 })
        {
            await Assert.That(SuiteFilter.Verdict).IsEqualTo(SuiteFilterVerdict.Filtered);
            return;
        }

        var host = Path.Combine(AppContext.BaseDirectory, "BrowserAI.Tests.exe");

        await Assert.That(File.Exists(host)).IsTrue().Because(host);

        using var scratch = await ScratchDirectory.CreateAsync("filter-probe");
        var report = Path.Combine(scratch.Path, "filter.txt");
        const string Filter = "/*/*/SuiteCoverageTests/" + nameof(AReleaseRunFailsWhereAnOrdinaryRunSkips);

        // Not in a job object. The runner's spawn record names the child if this run is killed while
        // it runs.
        var run = await ChildRunner.RunAsync(
            host,
            ["--disable-logo", "--treenode-filter", Filter],
            AppContext.BaseDirectory,
            TestDefaults.ProcessHang,
            new Dictionary<string, string?>
            {
                [SuiteFilter.ProbeVariable] = report,
                [SuiteEnvironment.ReleaseRunVariable] = "1",
            },
            encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var console = run.StandardOutput + run.StandardError;

        await Assert.That(run.Exited).IsTrue().Because(console);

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

        // This process took the same reading and is not refused.
        await Assert.That(SuiteFilter.Decide(SuiteFilter.Verdict, isReleaseRun: false)).IsEqualTo(SuiteFilterDecision.Proceed);
    }

    /// <summary>
    /// A child test host leaves its parent's scratch folder alone.
    /// </summary>
    /// <remarks>
    /// The session end of every test host reads every capability, and finding the clients makes a
    /// scratch folder. A child must not clear the root for that.
    /// <see cref="ScratchRoot.PathAsComposed"/> says why. The console is asserted first, because a
    /// child that never reached its coverage block has touched nothing.
    /// </remarks>
    [Test]
    public async Task AChildTestHostLeavesItsParentsScratchAlone()
    {
        // A process that sees the probe variable is a child and has no parent's scratch to check.
        if (Environment.GetEnvironmentVariable(SuiteFilter.ProbeVariable) is { Length: > 0 })
        {
            return;
        }

        var host = Path.Combine(AppContext.BaseDirectory, "BrowserAI.Tests.exe");

        await Assert.That(File.Exists(host)).IsTrue().Because(host);

        using var sentinel = await ScratchDirectory.CreateAsync("parent-sentinel");
        var marker = Path.Combine(sentinel.Path, "still-here.txt");

        await File.WriteAllTextAsync(marker, "the parent's own scratch, which no child may reclaim");

        using var probe = await ScratchDirectory.CreateAsync("child-probe");

        var run = await ChildRunner.RunAsync(
            host,
            ["--disable-logo", "--treenode-filter", "/*/*/SuiteCoverageTests/" + nameof(AReleaseRunFailsWhereAnOrdinaryRunSkips)],
            AppContext.BaseDirectory,
            TestDefaults.ProcessHang,
            new Dictionary<string, string?> { [SuiteFilter.ProbeVariable] = Path.Combine(probe.Path, "filter.txt") },
            encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var console = run.StandardOutput + run.StandardError;

        await Assert.That(run.Exited).IsTrue().Because(console);

        await Assert.That(console).Contains("suite coverage -- what this run actually exercised").Because(console);

        await Assert.That(File.Exists(marker))
            .IsTrue()
            .Because($"a child test host reclaimed its parent's scratch: '{marker}' is gone after the child ran.{Environment.NewLine}{console}");
    }

    /// <summary>Nothing this run lacks is half installed.</summary>
    /// <remarks>
    /// That nobody published is an ordinary state. A publish without its binary is a defect.
    /// </remarks>
    [Test]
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
    public async Task EveryAbsentCapabilityIsOneThisRunsEnvironmentDeclared()
    {
        var disagreements = await SuiteEnvironment.ReconcileDeclaredAbsenceAsync(
            SuiteEnvironment.ExpectedAbsentDeclaration,
            await SuiteEnvironment.AbsentAsync());

        await Assert.That(string.Join(Environment.NewLine, disagreements))
            .IsEmpty()
            .Because(await SuiteEnvironment.SummaryAsync());
    }

    /// <summary>A release run exercised every layer, and an ordinary run says which one it did not.</summary>
    [Test]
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
            var text = await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "build", driver.File));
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
            await Assert.That(File.Exists(Path.Combine(RepositoryLayout.Root.FullName, "build", driver.File)))
                .IsTrue()
                .Because($"{driver.File} is one half of a gate and a gate recreated from prose is what this arm exists to end");
        }

        // The clearance snapshot is shared by all four and forces no spelling.
        await Assert.That(File.Exists(Path.Combine(RepositoryLayout.Root.FullName, "build", "Get-ClearanceSnapshot.ps1"))).IsTrue();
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
        var script = Path.Combine(RepositoryLayout.Root.FullName, "build", "Get-ClearanceSnapshot.ps1");
        var code = CodeOf(await File.ReadAllTextAsync(script), ".ps1");

        await Assert.That(string.Join(Environment.NewLine, ClearanceOffences(code))).IsEmpty();

        // The old way is caught twice, the parse not at all, and a comment about the client is no call.
        await Assert.That(ClearanceOffences(CodeOf("$out += ((claude mcp get browserai 2>&1 | Out-String))", ".ps1")).Count).IsEqualTo(2);
        await Assert.That(ClearanceOffences(CodeOf("$j = $text | ConvertFrom-Json -AsHashtable # the entry in ~/.claude.json\n$f = '.claude.json'", ".ps1"))).IsEmpty();
        await Assert.That(ClearanceOffences(CodeOf("# never claude mcp get\n$f = '.claude.json'; $j = $t | ConvertFrom-Json -AsHashtable", ".ps1"))).IsEmpty();
    }

    /// <summary>
    /// Every gate driver takes the installer lock before its first clearance snapshot, declares it
    /// to the run it starts, and lets it go.
    /// </summary>
    /// <remarks>
    /// The suite takes the lock itself when a session starts. A driver that did not take it first
    /// would make its snapshot of a machine that nothing holds. The run finds the driver's token in
    /// <see cref="InstallerLock.DeclarationVariable"/>, or it would wait for its own driver.
    /// </remarks>
    [Test]
    public async Task EveryGateDriverHoldsTheInstallerLockForItsWholeRun()
    {
        var offences = new List<string>();

        foreach (var driver in GateDrivers)
        {
            var path = Path.Combine(RepositoryLayout.Root.FullName, "build", driver.File);
            var code = CodeOf(await File.ReadAllTextAsync(path), Path.GetExtension(driver.File));

            offences.AddRange(LockOffences(code).Select(offence => $"{driver.File}: {offence}"));
        }

        await Assert.That(string.Join(Environment.NewLine, offences)).IsEmpty();

        // Both directions, through the same reader.
        const string Held =
            "$t = & InstallerLock.ps1 -Take -HolderPid $PID\n$env:BROWSERAI_INSTALLER_LOCK_HELD = $t\n"
            + "& Get-ClearanceSnapshot.ps1 -Tag a\n& InstallerLock.ps1 -Release -HolderPid $PID\n";

        await Assert.That(LockOffences(Held)).IsEmpty();
        await Assert.That(LockOffences("& Get-ClearanceSnapshot.ps1 -Tag a\n").Count).IsEqualTo(3);

        const string Late =
            "& Get-ClearanceSnapshot.ps1 -Tag a\n$t = & InstallerLock.ps1 -Take -HolderPid $PID\n"
            + "$env:BROWSERAI_INSTALLER_LOCK_HELD = $t\n& InstallerLock.ps1 -Release -HolderPid $PID\n";

        await Assert.That(LockOffences(Late).Count).IsEqualTo(1);
    }

    /// <summary>
    /// Every gate driver packs the suite's installer from the tree, under the lock and before its
    /// first run.
    /// </summary>
    /// <remarks>
    /// The real-installer tests install <c>Releases\test-pack</c>. Without
    /// <c>build/New-Release.ps1 -TestPackOnly</c> they would run the hooks of whatever was packed
    /// last.
    /// </remarks>
    [Test]
    public async Task EveryGateDriverPacksTheSuitesInstallerFromTheTreeBeforeItsRun()
    {
        var offences = new List<string>();

        foreach (var driver in GateDrivers)
        {
            var path = Path.Combine(RepositoryLayout.Root.FullName, "build", driver.File);
            var code = CodeOf(await File.ReadAllTextAsync(path), Path.GetExtension(driver.File));

            offences.AddRange(PackOffences(code, driver.Release).Select(offence => $"{driver.File}: {offence}"));
        }

        await Assert.That(string.Join(Environment.NewLine, offences)).IsEmpty();

        // Both directions, through the same reader.
        const string Packed =
            "$t = & InstallerLock.ps1 -Take -HolderPid $PID\n& New-Release.ps1 -TestPackOnly\n& dotnet test x.slnx\n";
        const string PackedFromTheRelease =
            "$t = & InstallerLock.ps1 -Take -HolderPid $PID\n& New-Release.ps1 -TestPackOnly -" + FromReleasePublish + "\n& dotnet test x.slnx\n";

        await Assert.That(PackOffences(Packed, release: false)).IsEmpty();
        await Assert.That(PackOffences("& dotnet test x.slnx\n", release: false).Count).IsEqualTo(1);
        await Assert.That(PackOffences("$t = & InstallerLock.ps1 -Take -HolderPid $PID\n& dotnet test x.slnx\n& New-Release.ps1 -TestPackOnly\n", release: false).Count).IsEqualTo(1);
        await Assert.That(PackOffences("& New-Release.ps1 -TestPackOnly\n$t = & InstallerLock.ps1 -Take -HolderPid $PID\n& dotnet test x.slnx\n", release: false).Count).IsEqualTo(1);

        // A release half packs from the release publish, and an ordinary half does not.
        await Assert.That(PackOffences(PackedFromTheRelease, release: true)).IsEmpty();
        await Assert.That(PackOffences(Packed, release: true).Count).IsEqualTo(1);
        await Assert.That(PackOffences(PackedFromTheRelease, release: false).Count).IsEqualTo(1);
    }

    private const string FromReleasePublish = "FromReleasePublish";

    /// <summary>What is wrong with one driver's test pack.</summary>
    /// <param name="code">The driver, comments blanked.</param>
    /// <param name="release">Whether the driver is a release half.</param>
    /// <returns>One complaint per fault.</returns>
    /// <remarks>
    /// A release half packs from the release publish, so that the tests install the bytes the
    /// release ships. An ordinary half did not make that publish and must not name it.
    /// </remarks>
    private static List<string> PackOffences(string code, bool release)
    {
        var lines = code.Split('\n');

        var pack = Array.FindIndex(lines, line => line.Contains("New-Release.ps1", StringComparison.Ordinal) && line.Contains("-TestPackOnly", StringComparison.Ordinal));
        var take = Array.FindIndex(lines, line => line.Contains("InstallerLock.ps1", StringComparison.Ordinal) && line.Contains("-Take", StringComparison.Ordinal));
        var run = Array.FindIndex(lines, line => line.Contains("dotnet test", StringComparison.Ordinal));

        if (pack < 0)
        {
            return ["never packs the suite's installer from the tree with build/New-Release.ps1 -TestPackOnly, so the real-installer arms run whatever pack a release cut left behind"];
        }

        if (run >= 0 && run < pack)
        {
            return ["packs the suite's installer after its first run, which then installed the pack before it"];
        }

        if (take < 0 || take > pack)
        {
            return ["packs the suite's installer before it holds the installer lock, beside whatever else is installing it"];
        }

        var fromRelease = lines[pack].Contains("-" + FromReleasePublish, StringComparison.Ordinal);

        return (release, fromRelease) switch
        {
            (true, false) => [$"is a release half and packs the suite's installer from the dev publishes, so the arms install bytes the release does not ship: pass -{FromReleasePublish} (Q305 a)"],
            (false, true) => [$"is an ordinary half and packs the suite's installer from the release publish, which an ordinary gate did not make: drop -{FromReleasePublish} (Q305 a)"],
            _ => [],
        };
    }

    /// <summary>What is wrong with one driver's hold on the installer lock, one complaint per fault.</summary>
    private static List<string> LockOffences(string code)
    {
        var offences = new List<string>();
        var lines = code.Split('\n');

        var take = Array.FindIndex(lines, line => line.Contains("InstallerLock.ps1", StringComparison.Ordinal) && line.Contains("-Take", StringComparison.Ordinal));
        var clearance = Array.FindIndex(lines, line => line.Contains("Get-ClearanceSnapshot.ps1", StringComparison.Ordinal));

        if (take < 0)
        {
            offences.Add("never takes the installer lock through build/InstallerLock.ps1 -Take");
        }
        else if (clearance >= 0 && clearance < take)
        {
            offences.Add("takes the installer lock after its first clearance snapshot, which then reads a machine nothing held");
        }

        if (!Array.Exists(lines, line => line.Contains(InstallerLock.DeclarationVariable, StringComparison.Ordinal) && line.Contains('=', StringComparison.Ordinal)))
        {
            offences.Add($"never declares the lock in {InstallerLock.DeclarationVariable}, so the test host it starts would wait for its own driver");
        }

        if (!Array.Exists(lines, line => line.Contains("InstallerLock.ps1", StringComparison.Ordinal) && line.Contains("-Release", StringComparison.Ordinal)))
        {
            offences.Add("never lets the installer lock go through build/InstallerLock.ps1 -Release");
        }

        return offences;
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
    public async Task TheClearanceComparesOnlyEachClientsBrowserAiEntry()
    {
        using var profile = await ScratchDirectory.CreateAsync("clearance-q292");

        var claude = Path.Combine(profile.Path, ".claude.json");
        var codex = Path.Combine(Directory.CreateDirectory(Path.Combine(profile.Path, ".codex")).FullName, "config.toml");

        // Forward slashes, because ConvertTo-Json would double a backslash in the Claude Code half.
        const string Ours = "C:/x/current/BrowserAI.Server.exe";
        const string Moved = "C:/y/current/BrowserAI.Server.exe";

        await File.WriteAllTextAsync(claude, ClaudeConfiguration(Ours, other: "one", startups: 1));
        await File.WriteAllTextAsync(codex, CodexConfiguration(Ours, other: "one", model: "a", appended: false));

        var before = await RegistrationReadingsAsync(profile.Path);

        // The entry is read from each file.
        await Assert.That(before.Count(line => line.Contains(Ours, StringComparison.Ordinal))).IsEqualTo(2);

        // Everything around the entry changes, in both files.
        await File.WriteAllTextAsync(claude, ClaudeConfiguration(Ours, other: "two", startups: 2));
        await File.WriteAllTextAsync(codex, CodexConfiguration(Ours, other: "two", model: "b", appended: true));

        var around = await RegistrationReadingsAsync(profile.Path);

        await Assert.That(string.Join("\n", around))
            .IsEqualTo(string.Join("\n", before))
            .Because("a client rewriting its own file around the BrowserAI entry is not a change a run made -- Q292 a");

        // A change in the entry itself is a difference, for both clients.
        await File.WriteAllTextAsync(codex, CodexConfiguration(Moved, other: "two", model: "b", appended: true));

        var codexMoved = await RegistrationReadingsAsync(profile.Path);

        await Assert.That(string.Join("\n", codexMoved)).IsNotEqualTo(string.Join("\n", around));
        await Assert.That(codexMoved.Any(line => line.Contains(Moved, StringComparison.Ordinal))).IsTrue();

        await File.WriteAllTextAsync(claude, ClaudeConfiguration(Moved, other: "two", startups: 2));

        var claudeMoved = await RegistrationReadingsAsync(profile.Path);

        await Assert.That(string.Join("\n", claudeMoved)).IsNotEqualTo(string.Join("\n", codexMoved));
        await Assert.That(claudeMoved.Count(line => line.Contains(Moved, StringComparison.Ordinal))).IsEqualTo(2);

        // An entry that is not there says so, for each client.
        await File.WriteAllTextAsync(claude, """{ "mcpServers": { "other": { "command": "c:/other.exe" } } }""");
        await File.WriteAllTextAsync(codex, "[mcp_servers.other]\ncommand = 'c:/other.exe'\n");

        var absent = await RegistrationReadingsAsync(profile.Path);

        await Assert.That(absent.Count(line => line.Contains("ABSENT", StringComparison.Ordinal))).IsEqualTo(2);
    }

    /// <summary>The clearance reads the user's own PATH, kind and text, byte for byte.</summary>
    /// <remarks>
    /// The install and uninstall hooks write the real <c>HKCU\Environment\Path</c>, and every gate
    /// runs them for the test pack, so the value has to come out as it went in.
    /// </remarks>
    [Test]
    public async Task TheClearanceReadsTheUserPathByteForByte()
    {
        using var profile = await ScratchDirectory.CreateAsync("clearance-path");

        var tag = $"suite-path-{Guid.NewGuid():N}";
        var snapshot = Path.Combine(RepositoryLayout.Root.FullName, ".work", "clearance", $"{tag}.txt");

        await RunTheClearanceScriptAsync(
            ["-Tag", tag],
            new Dictionary<string, string?>
            {
                ["USERPROFILE"] = profile.Path,
                ["APPDATA"] = Path.Combine(profile.Path, "AppData", "Roaming"),
            });

        string[] lines;

        try
        {
            lines = await File.ReadAllLinesAsync(snapshot);
        }
        finally
        {
            File.Delete(snapshot);
        }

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
        "  remove with: $environment = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey(" + Quoted(key) + ", $true); "
        + "$environment.SetValue('Path', (@($environment.GetValue('Path', '', 'DoNotExpandEnvironmentNames').Split(';') | Where-Object { $_ -cne " + Quoted(entry) + " }) -join ';'), $environment.GetValueKind('Path')); "
        + "$environment.Dispose()";

    /// <summary>A text in single quotes, the way PowerShell reads it back.</summary>
    private static string Quoted(string text) => "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>
    /// Runs the clearance script over an environment key and returns its scratch-folder line and the
    /// removal lines under it.
    /// </summary>
    private static async Task<(string Flag, List<string> Removals)> UserPathReadingAsync(string environmentKey)
    {
        var tag = $"suite-path-entries-{Guid.NewGuid():N}";
        var snapshot = Path.Combine(RepositoryLayout.Root.FullName, ".work", "clearance", $"{tag}.txt");

        await RunTheClearanceScriptAsync(["-Tag", tag, "-EnvironmentKey", environmentKey]);

        string[] lines;

        try
        {
            lines = await File.ReadAllLinesAsync(snapshot);
        }
        finally
        {
            File.Delete(snapshot);
        }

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
    /// The clearance snapshot names the scheme of the dashboard's folder links: the shipping one as
    /// it stands, and the test pack's as one that must be absent, with the command it starts, until
    /// the product's own unregistration takes it out.
    /// </summary>
    /// <remarks>
    /// The test pack's hooks register <c>browserai-test</c> beside a real install in every gate, and
    /// an installer test that is stopped halfway leaves it. No test may write or remove the real
    /// <c>browserai</c>. Driven against a scratch key.
    /// </remarks>
    [Test]
    public async Task TheClearanceNamesATestPacksLinkSchemeLeftBehind()
    {
        var key = $@"Software\BrowserAI.Tests\ClearanceSchemes-{Guid.NewGuid():N}";
        const string Install = @"C:\Users\someone\AppData\Local\BrowserAI-test-scratch\left-behind";
        const string Shipping = @"C:\Users\someone\AppData\Local\BrowserAI.app";
        var program = Path.Combine(Install, "current", "BrowserAI.exe");

        (string Real, string Test, string? Removal) left;
        (string Real, string Test, string? Removal) gone;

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
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
        }

        var real = $"  browserai: starts=\"{Path.Combine(Shipping, "current", "BrowserAI.exe")}\" --link \"%1\"";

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
        var tag = $"suite-scheme-{Guid.NewGuid():N}";
        var snapshot = Path.Combine(RepositoryLayout.Root.FullName, ".work", "clearance", $"{tag}.txt");

        await RunTheClearanceScriptAsync(["-Tag", tag, "-ClassesKey", classesKey]);

        try
        {
            var lines = await File.ReadAllLinesAsync(snapshot);

            var test = Array.FindIndex(lines, line => line.StartsWith("  browserai-test: ", StringComparison.Ordinal));
            var removal = test + 1 < lines.Length && lines[test + 1].StartsWith("  remove with: ", StringComparison.Ordinal) ? lines[test + 1] : null;

            return (lines.Single(line => line.StartsWith("  browserai: ", StringComparison.Ordinal)), lines[test], removal);
        }
        finally
        {
            File.Delete(snapshot);
        }
    }

    /// <summary>Runs the clearance script over a classes key and returns one id's activator line.</summary>
    private static async Task<string> ActivatorReadingAsync(string classesKey, string id)
    {
        var tag = $"suite-activator-{Guid.NewGuid():N}";
        var snapshot = Path.Combine(RepositoryLayout.Root.FullName, ".work", "clearance", $"{tag}.txt");

        await RunTheClearanceScriptAsync(["-Tag", tag, "-ClassesKey", classesKey]);

        try
        {
            var lines = await File.ReadAllLinesAsync(snapshot);

            return lines.Single(line => line.StartsWith($"  {id} class ", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(snapshot);
        }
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
        var tag = $"suite-q292-{Guid.NewGuid():N}";
        var snapshot = Path.Combine(RepositoryLayout.Root.FullName, ".work", "clearance", $"{tag}.txt");

        // The child's own block, so this process's environment stays as it is.
        await RunTheClearanceScriptAsync(
            ["-Tag", tag],
            new Dictionary<string, string?>
            {
                ["USERPROFILE"] = profile,
                ["APPDATA"] = Path.Combine(profile, "AppData", "Roaming"),
            });

        try
        {
            return RegistrationReadingsIn(await File.ReadAllLinesAsync(snapshot));
        }
        finally
        {
            File.Delete(snapshot);
        }
    }

    /// <summary>Runs the clearance script and waits for it to end.</summary>
    private static async Task RunTheClearanceScriptAsync(string[] arguments, IReadOnlyDictionary<string, string?>? environment = null)
    {
        var run = await ChildRunner.RunAsync(
            "pwsh",
            ["-NoProfile", "-NonInteractive", "-File", Path.Combine(RepositoryLayout.Root.FullName, "build", "Get-ClearanceSnapshot.ps1"), .. arguments],
            RepositoryLayout.Root.FullName,
            TestDefaults.ProcessHang,
            environment);

        if (!run.Exited)
        {
            throw new TimeoutException($"The clearance script did not exit within {TestDefaults.ProcessHang} and was terminated. It said: {run.StandardOutput}{run.StandardError}");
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
            offences.Add("it starts the client to read the registration, and the client can write ~/.claude.json while it answers -- Q281 a");
        }

        if (!code.Contains(".claude.json", StringComparison.Ordinal) || !code.Contains("ConvertFrom-Json", StringComparison.OrdinalIgnoreCase))
        {
            offences.Add("it does not read the browserai entry out of ~/.claude.json with a parse, which is the reading Q281 a made permanent");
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
