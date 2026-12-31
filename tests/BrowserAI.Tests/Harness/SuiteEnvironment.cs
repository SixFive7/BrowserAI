// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using BrowserAI.Registration;
using BrowserAI.Runtime;
using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

/// <summary>What a run of the suite can have or lack on this machine.</summary>
internal enum SuiteCapability
{
    /// <summary>The NativeAOT publish, with a payload beside it.</summary>
    PublishedSlice,

    /// <summary>The assembled <c>payload/</c> tree at the repository root.</summary>
    RepositoryPayload,

    /// <summary>A provisioned Chromium under the browsers root.</summary>
    ProvisionedChromium,

    /// <summary>A provisioned Firefox under the browsers root.</summary>
    ProvisionedFirefox,

    /// <summary>A packed <c>.nupkg</c> under <c>Releases/</c>. Outside a release run the test pack's twin counts too.</summary>
    PackagedRelease,

    /// <summary>
    /// The full package of a shipping pack at the top of <c>Releases/</c>. It is separate from
    /// <see cref="PackagedRelease"/>, because a tree where only the test pack was made has
    /// nothing at the top.
    /// </summary>
    ShippingRelease,

    /// <summary>
    /// Claude Code's command line. BrowserAI's registration reads the client's English messages,
    /// because every failure of it exits 1, so only a real client shows when they change.
    /// </summary>
    ClientCommandLine,

    /// <summary>
    /// A real <c>Setup.exe</c>, packed from this tree. Nothing else can show that an install over
    /// an existing one leaves the data root alone.
    /// </summary>
    ReleaseInstaller,

    /// <summary>
    /// A git that can answer about this tree. The scans of the tree read what
    /// <see cref="RepositoryLayout"/> finds, and only <c>git ls-files</c> can check that list. An
    /// export of the repository has none.
    /// </summary>
    Git,

    /// <summary>
    /// The Codex CLI. It is separate from <see cref="ClientCommandLine"/>, because the two are
    /// installed apart and behave differently: Codex does not connect again to a server that has
    /// gone, and it takes the tool list once per thread.
    /// </summary>
    CodexCommandLine,
}

/// <summary>
/// What this run can exercise, and what a test does when it needs something that is missing.
/// Without it a run that never started a browser would end with the same numbers as one that
/// did.
/// </summary>
/// <remarks>
/// An ordinary run skips the test, so that a clean clone can run the suite and the summary
/// still shows it. With <c>BROWSERAI_RELEASE_RUN=1</c> the test fails and names the command
/// that produces what is missing. Something half there, such as a publish folder without its
/// binary, fails in every run. Do not judge by a test's duration: the tests share one
/// <see cref="SliceRun"/>, so a real one can take a few milliseconds.
/// </remarks>
internal static class SuiteEnvironment
{
    /// <summary>The variable that makes a release run, in which a missing capability fails.</summary>
    public const string ReleaseRunVariable = "BROWSERAI_RELEASE_RUN";

    /// <summary>
    /// The variable in which a controlled environment names the capabilities it expects to be
    /// absent. Any other absence is then a failure, so that a capability cannot disappear there
    /// unnoticed. A developer's machine leaves it unset, and nothing is checked.
    /// </summary>
    /// <remarks>
    /// <c>none</c> declares that nothing may be absent. It is a word because Windows cannot hold
    /// an empty variable: an empty one is an unset one, which switches the check off.
    /// </remarks>
    public const string ExpectedAbsentVariable = "BROWSERAI_EXPECTED_ABSENT";

    /// <summary>The declaration that nothing may be absent.</summary>
    public const string NothingExpectedAbsent = "none";

    /// <summary>The variable that names the packed <c>.nupkg</c> to read.</summary>
    public const string ReleasePackageVariable = "BROWSERAI_RELEASE_PACKAGE";

    /// <summary>The tests that did not run for want of a capability.</summary>
    private static readonly ConcurrentDictionary<SuiteCapability, ConcurrentDictionary<string, byte>> Degradations = new();

    /// <summary>The tests that ran and left out what needs a capability.</summary>
    private static readonly ConcurrentDictionary<SuiteCapability, ConcurrentDictionary<string, byte>> PartlyChecked = new();

    /// <summary>The capabilities that a test asked for.</summary>
    private static readonly ConcurrentDictionary<SuiteCapability, byte> Asked = new();

    private static readonly AsyncLocal<MadeUpReadings?> MadeUp = new();

    /// <summary>
    /// What the running test made up in place of this machine and its publish, or <see langword="null"/>.
    /// It holds for that test alone.
    /// </summary>
    public static MadeUpReadings? InsteadOfTheMachine
    {
        get => MadeUp.Value;
        set => MadeUp.Value = value;
    }

    /// <summary>Whether this is a release run, in which a missing capability fails and does not skip.</summary>
    public static bool IsReleaseRun { get; } =
        Environment.GetEnvironmentVariable(ReleaseRunVariable) is { } value
        && (value.Equals("1", StringComparison.Ordinal) || value.Equals("true", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Requires the published binary with its payload, made from this tree. An old one would pass a
    /// test and say nothing about the code.
    /// </summary>
    public static async Task RequirePublishedSliceAsync([CallerMemberName] string test = "")
    {
        await RequireAsync(SuiteCapability.PublishedSlice, test);
        PublishedSlice.EnsureFresh();
    }

    /// <summary>Requires the payload at the repository root.</summary>
    public static async Task RequireRepositoryPayloadAsync([CallerMemberName] string test = "") =>
        await RequireAsync(SuiteCapability.RepositoryPayload, test);

    /// <summary>Requires a provisioned Chromium and the payload that drives it.</summary>
    public static async Task RequireProvisionedChromiumAsync([CallerMemberName] string test = "")
    {
        await RequireAsync(SuiteCapability.RepositoryPayload, test);
        await RequireAsync(SuiteCapability.ProvisionedChromium, test);
    }

    /// <summary>
    /// Requires what a run needs that many tests share: the published program and a Chromium. Every test that shares one asks,
    /// because the first of them starts it for all, and without a Chromium the program would download one.
    /// </summary>
    public static async Task RequireWhatASharedRunStartsAsync([CallerMemberName] string test = "")
    {
        SuiteRings.HoldABrowser();
        await RequirePublishedSliceAsync(test);
        await RequireProvisionedChromiumAsync(test);
    }

    /// <summary>Requires a provisioned Firefox and the payload that drives it.</summary>
    public static async Task RequireProvisionedFirefoxAsync([CallerMemberName] string test = "")
    {
        await RequireAsync(SuiteCapability.RepositoryPayload, test);
        await RequireAsync(SuiteCapability.ProvisionedFirefox, test);
    }

    /// <summary>Requires a packed <c>.nupkg</c> and returns its path.</summary>
    public static async Task<string> RequirePackagedReleaseAsync([CallerMemberName] string test = "")
    {
        await RequireAsync(SuiteCapability.PackagedRelease, test);
        return PackagedRelease()!;
    }

    /// <summary>Requires a shipping pack's full package and returns its path.</summary>
    public static async Task<string> RequireShippingReleaseAsync([CallerMemberName] string test = "")
    {
        await RequireAsync(SuiteCapability.ShippingRelease, test);
        return ShippingRelease()!;
    }

    /// <summary>Requires a git that can answer about this tree.</summary>
    public static async Task RequireGitAsync([CallerMemberName] string test = "") =>
        await RequireAsync(SuiteCapability.Git, test);

    /// <summary>
    /// Requires a <c>Setup.exe</c> packed from this run's publish, and that the publish is this
    /// tree's. Otherwise a real installer would run hooks the tree no longer has.
    /// </summary>
    public static async Task<string> RequireReleaseInstallerAsync([CallerMemberName] string test = "")
    {
        await RequireAsync(SuiteCapability.ReleaseInstaller, test);
        PublishedSlice.EnsureFresh();
        return ReleaseLayout.TestSetupExecutable;
    }

    /// <summary>Requires Claude Code's command line and returns its path.</summary>
    public static async Task<string> RequireClientCommandLineAsync([CallerMemberName] string test = "")
    {
        await RequireAsync(SuiteCapability.ClientCommandLine, test);
        return (await ClientExecutableAsync())!;
    }

    /// <summary>
    /// Claude Code's command line, or <see langword="null"/>. It is found by RegisterAI's search,
    /// as the product finds it. Another search could find a client that the product would not.
    /// </summary>
    public static async Task<string?> ClientExecutableAsync() => (await ClientsRegisterAiFinds.Value).Claude.Path;

    /// <summary>Requires the Codex CLI and returns its path.</summary>
    public static async Task<string> RequireCodexCommandLineAsync([CallerMemberName] string test = "")
    {
        await RequireAsync(SuiteCapability.CodexCommandLine, test);
        return (await CodexExecutableAsync())!;
    }

    /// <summary>The Codex CLI, or <see langword="null"/>, found by RegisterAI's search too.</summary>
    public static async Task<string?> CodexExecutableAsync() => (await ClientsRegisterAiFinds.Value).Codex.Path;

    /// <summary>
    /// Both clients, as the payload's RegisterAI finds them, asked once per run. RegisterAI asks
    /// Codex for its list, so the child gets scratch folders for every app's settings.
    /// </summary>
    private static readonly Lazy<Task<ClientsFound>> ClientsRegisterAiFinds = new(AskRegisterAiAsync);

    /// <summary>
    /// RegisterAI's <c>--timeout</c> for a second ask: twice the product's own. The extra time is
    /// for Codex's list, which is the one client that a status runs.
    /// </summary>
    internal static TimeSpan SecondAskTimeout { get; } = McpRegistrar.ToolTimeout * 2;

    /// <summary>
    /// How long the second ask is waited for: a whole product <c>--timeout</c> past RegisterAI's
    /// own limit, so that RegisterAI ends by itself and still names the clients it found.
    /// </summary>
    /// <remarks>
    /// RegisterAI 0.3.0 has one clock for the whole run. Past its limit it stops the client it is
    /// running and waits up to five seconds more for that client's output, read in its source. A
    /// wait that ends RegisterAI while it starts a client can leave that client suspended.
    /// </remarks>
    internal static TimeSpan SecondAskWait { get; } = SecondAskTimeout + McpRegistrar.ToolTimeout;

    private static async Task<ClientsFound> AskRegisterAiAsync()
    {
        var exe = RepositoryPayload.RegisterAi;

        if (!File.Exists(exe))
        {
            var missing = new ClientAnswer(null, $"the payload's RegisterAI, which finds the clients, is not at '{exe}'", Told: true);
            return new ClientsFound(missing, missing);
        }

        // Beside the scratch folder and not in it, because the first test that asks for that folder
        // sweeps it, also while this runs. No sweep here: a child test host comes here too, and it
        // would delete its parent's live folders.
        var homes = Path.Combine(Path.GetDirectoryName(ScratchRoot.PathAsComposed)!, $"client-search-{Guid.NewGuid():N}");

        try
        {
            return await FindClientsAsync((await ScratchHomes.CreateAsync(homes)).Tool(exe));
        }
        finally
        {
            _ = ScratchDirectory.RemoveTree(homes);
        }
    }

    /// <summary>
    /// Asks RegisterAI which clients are installed, the way the product asks. When that runs out
    /// of time it asks once more, with <see cref="SecondAskTimeout"/> and
    /// <see cref="SecondAskWait"/>.
    /// </summary>
    /// <remarks>
    /// An answer that names no path for a client means that it is not installed. No readable
    /// answer, or none for that client, means that this run cannot tell.
    /// </remarks>
    internal static async Task<ClientsFound> FindClientsAsync(IRegisterAi tool)
    {
        ArgumentNullException.ThrowIfNull(tool);

        var first = await tool.RunAsync(StatusArguments(McpRegistrar.ToolTimeout), ProcessBounds.RegisterAiBudget);
        var run = first;
        var how = string.Empty;

        if (first.TimedOut)
        {
            run = await tool.RunAsync(StatusArguments(SecondAskTimeout), SecondAskWait);
            how = $"the first ask did not finish within {Seconds(ProcessBounds.RegisterAiBudget)} and was stopped, and the second, given {Seconds(SecondAskWait)}, answered";
        }

        if (!ToolDocuments.TryRead(run, out var document, out var problem))
        {
            var unknown = new ClientAnswer(
                null,
                first.TimedOut
                    ? $"RegisterAI at '{tool.Executable}' was asked twice: the first ask did not finish within {Seconds(ProcessBounds.RegisterAiBudget)} and was stopped, and when it was asked again with {Seconds(SecondAskWait)}, {problem}"
                    : $"RegisterAI at '{tool.Executable}' could not be asked: {problem}",
                Told: false);

            return new ClientsFound(unknown, unknown);
        }

        return new ClientsFound(answerFor(TestApps.ClaudeCode), answerFor(TestApps.Codex));

        ClientAnswer answerFor(AiApp app) => document!.For(app.Key) switch
        {
            null => new ClientAnswer(null, $"RegisterAI at '{tool.Executable}' answered with no result for {app.Key}", Told: false),
            { ClientPath: { } path } => new ClientAnswer(path, how, Told: true),
            var result => new ClientAnswer(null, result.Error ?? $"{app.DisplayName} was not found.", Told: true),
        };
    }

    /// <summary>The arguments of a status run over every app RegisterAI knows.</summary>
    private static List<string> StatusArguments(TimeSpan timeout) =>
        McpRegistrar.Arguments("status", apps: null, ownedRoot: null, replace: false, command: null, timeout: timeout);

    private static string Seconds(TimeSpan span) => $"{span.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)} s";

    /// <summary>
    /// Whether the payload is there, for a test that also proves something without it. The summary
    /// names the test as one that checked less, and a release run fails.
    /// </summary>
    public static async Task<bool> HasRepositoryPayloadAsync([CallerMemberName] string test = "")
    {
        var state = await StateOfAsync(SuiteCapability.RepositoryPayload);

        if (state is CapabilityState.Present)
        {
            return true;
        }

        await RefuseAPartialInstallationAsync(SuiteCapability.RepositoryPayload, state);
        Record(PartlyChecked, SuiteCapability.RepositoryPayload, test);

        if (IsReleaseRun)
        {
            throw new InvalidOperationException(await RefusalForAsync(SuiteCapability.RepositoryPayload));
        }

        return false;
    }

    public static async Task<bool> IsPresentAsync(SuiteCapability capability) => await StateOfAsync(capability) is CapabilityState.Present;

    /// <summary>Every capability this run lacks.</summary>
    public static async Task<List<SuiteCapability>> AbsentAsync()
    {
        var absent = new List<SuiteCapability>();

        foreach (var capability in All)
        {
            // An unknown one is not counted: nobody found it absent, and it fails the run by itself.
            if (await StateOfAsync(capability) is not (CapabilityState.Present or CapabilityState.Unknown))
            {
                absent.Add(capability);
            }
        }

        return absent;
    }

    /// <summary>The tests that were skipped or failed for want of a capability.</summary>
    public static IReadOnlyList<string> DegradedTests(SuiteCapability capability) => NamesIn(Degradations, capability);

    /// <summary>The tests that ran and passed over a part for want of a capability. TUnit calls them passed.</summary>
    public static IReadOnlyList<string> PartlyCheckedTests(SuiteCapability capability) => NamesIn(PartlyChecked, capability);

    private static List<string> NamesIn(ConcurrentDictionary<SuiteCapability, ConcurrentDictionary<string, byte>> kept, SuiteCapability capability) =>
        kept.TryGetValue(capability, out var tests)
            ? [.. tests.Keys.Order(StringComparer.Ordinal)]
            : [];

    /// <summary>Every capability, in the order the summary prints them.</summary>
    public static IReadOnlyList<SuiteCapability> All { get; } = [.. Enum.GetValues<SuiteCapability>()];

    /// <summary>
    /// The block that says what this run exercised. <see cref="SuiteCoverage"/> prints it at the
    /// end of every run, because the run's own counts do not show it.
    /// </summary>
    /// <param name="onlyWhatWasAsked">
    /// Whether to leave unread what no test of this run asked for, as a <see cref="QuickCheck"/> does.
    /// Asking for the AI apps alone starts RegisterAI, which starts Codex.
    /// </param>
    public static async Task<string> SummaryAsync(bool onlyWhatWasAsked = false)
    {
        var report = new StringBuilder();
        var rule = new string('=', 78);

        _ = report.Append(rule).Append('\n');
        _ = report.Append("BrowserAI suite coverage -- what this run actually exercised\n");
        _ = report.Append(rule).Append('\n');

        var degraded = 0;
        var partly = 0;
        var absent = 0;
        var unknown = new List<SuiteCapability>();

        foreach (var capability in All)
        {
            if (onlyWhatWasAsked && !Asked.ContainsKey(capability))
            {
                _ = report.Append("  ").Append(Title(capability).PadRight(20)).Append(UnreadWord).Append("  no test of this run asked for it\n");
                continue;
            }

            var state = await StateOfAsync(capability);
            var tests = DegradedTests(capability);

            if (state is CapabilityState.Unknown)
            {
                unknown.Add(capability);
            }
            else
            {
                degraded += tests.Count;
                absent += state is CapabilityState.Present ? 0 : 1;
            }

            _ = report.Append("  ")
                .Append(Title(capability).PadRight(20))
                .Append(StateWord(state))
                .Append("  ")
                .Append(await WitnessForAsync(capability))
                .Append('\n');

            if (tests.Count is not 0)
            {
                // A release run fails these tests and an ordinary run skips them.
                _ = report.Append("      ")
                    .Append(tests.Count)
                    .Append(tests.Count is 1 ? " test " : " tests ")
                    .Append(Decide(state, IsReleaseRun) is CapabilityVerdict.Fail ? "FAILED for want of it: " : "skipped: ")
                    .Append(string.Join(", ", tests))
                    .Append('\n');
            }

            if (PartlyCheckedTests(capability) is { Count: not 0 } less)
            {
                partly += less.Count;

                _ = report.Append("      ")
                    .Append(less.Count)
                    .Append(less.Count is 1 ? " test " : " tests ")
                    .Append(IsReleaseRun ? "FAILED for want of it: " : "ran without the part that needs it: ")
                    .Append(string.Join(", ", less))
                    .Append('\n');
            }
        }

        // The row above says only that the binary exists. This one says whether it was built from
        // this tree.
        _ = report.Append(PublishedSlice.CoverageRow).Append('\n');

        _ = report.Append("  ")
            .Append("release run".PadRight(20))
            .Append(IsReleaseRun ? "YES" : "no ")
            .Append("      ")
            .Append(ReleaseRunVariable)
            .Append(IsReleaseRun ? " is set, so a missing capability is a failure" : "=1 turns every skip below into a failure")
            .Append('\n');

        // Which tag, version and commit the run read. ReleaseCutTests fails a release run by the
        // same reading.
        _ = report.Append((onlyWhatWasAsked || InsteadOfTheMachine is not null) && !ReleaseCut.WasRead
            ? "  " + ReleaseCut.Title.PadRight(20) + UnreadWord + "  no test of this run asked for it"
            : await ReleaseCut.CoverageRowAsync()).Append('\n');

        // Printed beside what was absent, so that a reader sees whether it was expected.
        _ = report.Append("  ")
            .Append("expected absent".PadRight(20))
            .Append(ExpectedAbsentDeclaration is null ? "not declared" : ExpectedAbsentDeclaration)
            .Append("   ")
            .Append(ExpectedAbsentVariable)
            .Append(ExpectedAbsentDeclaration is null
                ? " is unset, so nothing here pins WHICH capabilities may be absent"
                : " is set, so an absence it does not name is a failing test")
            .Append('\n');

        // Whether the first-run test downloaded its browser or took the kept copy. Every other row
        // is the same either way. See FirstRunCache.
        _ = report.Append(FirstRunCache.CoverageRow).Append('\n');

        // Which spelling of the drive letter this run got. The gate runs two shells to cover both.
        // See GateDriveCase.
        _ = report.Append(GateDriveCase.CoverageRow).Append('\n');

        // Whether the run was filtered. A filtered run's counts look the same as a full run's. See
        // SuiteFilter.
        _ = report.Append(SuiteFilter.CoverageRow).Append('\n');

        // How many cases this run had, and how many ran at once. See SuiteCases.
        _ = report.Append(SuiteCases.RowFor(
            SuiteCases.OfTheSession(TestSessionContext.Current?.AllTests ?? []),
            SuiteCases.MostAtOnce(SuiteCases.SpansOf(TestSessionContext.Current?.AllTests ?? [])))).Append('\n');

        // Whether Windows on this machine lets a program take the foreground at all. Where it does
        // not, no run can see a window that would. See ForegroundLock.
        _ = report.Append(ForegroundLock.CoverageRow).Append('\n');

        // How much memory the machine had promised at the start and at the end, which tells a
        // loaded machine from a suite that loaded it. See CommitCharge.
        _ = report.Append(CommitCharge.CoverageRow).Append('\n');

        // Whether the run showed a window or took the foreground. That fails the run. See
        // WindowWatch, and SuiteCoverage for where.
        _ = report.Append(WindowWatch.CoverageRow).Append('\n');

        // Whether a Firefox started in safe mode. That fails the run too: such a Firefox never
        // answers Playwright and waits out its launch timeout of 180 s. See SafeModeWatch.
        _ = report.Append(SafeModeWatch.CoverageRow).Append('\n');

        // Who held .work\installer.lock. The installer tests run only under it. See InstallerLock.
        _ = report.Append(InstallerLock.CoverageRow).Append('\n');

        // How long the slowest process tree took to end after its job closed. See EndedTree.
        _ = report.Append(EndedTree.CoverageRow).Append('\n');

        // What was asked again because a limit of the program ran out, and the longest waits. No run is
        // red because of them. See Patience.
        _ = report.Append(Patience.CoverageRows).Append('\n');

        _ = report.Append(rule).Append('\n');

        // SuiteCoverage fails the run for these after the block is written.
        if (unknown.Count is not 0)
        {
            _ = report.Append("  UNKNOWN: this run could not tell whether the ")
                .Append(string.Join(" or the ", unknown.Select(Title)))
                .Append(" is installed, so it FAILS in every\n")
                .Append("      run, release or not. RegisterAI gave no answer that could be read; the row\n")
                .Append("      above says why. A skip would have said not installed, which nobody established.\n");
        }

        _ = report.Append(ClosingLines(degraded, partly, unknown.Count, absent, IsReleaseRun, onlyWhatWasAsked, SuiteFilter.Verdict));

        return report.Append(rule).ToString();
    }

    /// <summary>
    /// The block's last lines, which say in words how much the counts of the run are worth. A pure
    /// function, so that a machine that has everything can test what one without it reads.
    /// </summary>
    /// <param name="degraded">How many tests were skipped or failed for want of something.</param>
    /// <param name="partly">How many ran and left out a part for want of something.</param>
    /// <param name="unknown">How many capabilities nobody could tell about.</param>
    /// <param name="absent">How many are absent.</param>
    /// <param name="isReleaseRun">Whether the run is a release run.</param>
    /// <param name="isQuickCheck">Whether it is a quick check.</param>
    /// <param name="filter">Whether it was filtered. Only a run that was not can claim every layer.</param>
    public static string ClosingLines(int degraded, int partly, int unknown, int absent, bool isReleaseRun, bool isQuickCheck, SuiteFilterVerdict filter) => (degraded, partly) switch
    {
        (not 0, _) or (_, not 0) when isReleaseRun => $"  ⚠️  DEGRADED RELEASE RUN: {Number(degraded + partly)} tests could not exercise what their\n"
            + "      names claim, and each is a FAILURE because this run asked to be a\n"
            + "      release run. No release may be cut from this machine as it stands.\n",
        (not 0, _) => $"  ⚠️  DEGRADED RUN: {Number(degraded)} tests did not run, because something they need is\n"
            + "      missing. They are reported as SKIPPED, not as passed, so this\n"
            + "      run's summary is not the summary of a healthy one. A release may not be\n"
            + "      cut from it, because a release run may skip nothing.\n",
        (_, not 0) => $"  ⚠️  {Number(partly)} tests ran without a part of what they check, because something they\n"
            + "      need is missing. They are reported as passed. A release run fails them.\n",
        _ when isQuickCheck => "  A QUICK CHECK. It proves only what it ran, and leaves UNREAD what no test asked for.\n",
        _ when absent is not 0 => $"  {Number(absent)} capability above is ABSENT and no test in this run asked for it.\n"
            + "      Nothing was degraded, and nothing here proves it could have been exercised.\n",
        _ when unknown is 0 && filter is not SuiteFilterVerdict.NotFiltered => $"  This run does not claim every layer. The row `{SuiteFilter.Title}` above says why.\n",
        _ when unknown is 0 => "  This run exercised every layer. No test took a degraded path.\n",
        _ => string.Empty,
    };

    private static string Number(int count) => count.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// What a guard does about a state. A pure function, so that the release run's answers can be
    /// tested in any run.
    /// </summary>
    public static CapabilityVerdict Decide(CapabilityState state, bool isReleaseRun) => state switch
    {
        CapabilityState.Present => CapabilityVerdict.Proceed,
        CapabilityState.Partial => CapabilityVerdict.Fail,

        // No answer is not an absence, so it fails in either mode.
        CapabilityState.Unknown => CapabilityVerdict.Fail,
        CapabilityState.AbsentAsAWhole => isReleaseRun ? CapabilityVerdict.Fail : CapabilityVerdict.Skip,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "There is no verdict for this state."),
    };

    /// <summary>The word for a capability that a quick check left alone, as wide as the others.</summary>
    public const string UnreadWord = "UNREAD ";

    /// <summary>The word for a state in the block, all of one width.</summary>
    public static string StateWord(CapabilityState state) => state switch
    {
        CapabilityState.Present => "PRESENT",
        CapabilityState.AbsentAsAWhole => "ABSENT ",
        CapabilityState.Partial => "PARTIAL",
        CapabilityState.Unknown => "UNKNOWN",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "There is no word for this state."),
    };

    /// <summary>
    /// The sentence that fails a run which could not tell whether something is installed, or
    /// <see langword="null"/>. A pure function, so that it can be tested where RegisterAI answers.
    /// </summary>
    public static string? CouldNotTellRefusal(IEnumerable<(SuiteCapability Capability, CapabilityState State, string Witness)> readings)
    {
        ArgumentNullException.ThrowIfNull(readings);

        var unknown = readings.Where(reading => reading.State is CapabilityState.Unknown).ToList();

        return unknown.Count is 0
            ? null
            : $"This run could not tell whether the {string.Join(" or the ", unknown.Select(reading => Title(reading.Capability)))} is installed, so it fails in every run, release or not: "
                + "a skip would have said that it is not installed, which nobody established. "
                + string.Join(" ", unknown.Select(reading => $"{Capitalised(Title(reading.Capability))}: {reading.Witness}."));
    }

    /// <summary>
    /// The sentence that fails a run on a machine where something is half installed, or
    /// <see langword="null"/>. A pure function, as <see cref="CouldNotTellRefusal"/> is.
    /// </summary>
    public static string? HalfThereRefusal(IEnumerable<(SuiteCapability Capability, CapabilityState State, string Witness)> readings)
    {
        ArgumentNullException.ThrowIfNull(readings);

        var partial = readings.Where(static reading => reading.State is CapabilityState.Partial).ToList();

        return partial.Count is 0
            ? null
            : "This run fails, release or not, because something is there and what must be inside it is not. That is a broken installation and not a missing one. "
                + string.Join(" ", partial.Select(static reading => $"{Capitalised(Title(reading.Capability))}: {reading.Witness}. {RemedyFor(reading.Capability)}"));
    }

    /// <summary>
    /// Both sentences, about this run. A <see cref="QuickCheck"/> judges only what its tests asked for.
    /// </summary>
    public static async Task<string?> RefusalForWhatThisRunReadAsync()
    {
        var readings = new List<(SuiteCapability Capability, CapabilityState State, string Witness)>();

        foreach (var capability in All.Where(static capability => !QuickCheck.IsOn || Asked.ContainsKey(capability)))
        {
            var state = await StateOfAsync(capability);
            readings.Add((capability, state, state is CapabilityState.Unknown or CapabilityState.Partial ? await WitnessForAsync(capability) : string.Empty));
        }

        return (CouldNotTellRefusal(readings), HalfThereRefusal(readings)) switch
        {
            (null, var half) => half,
            (var told, null) => told,
            var (told, half) => told + Environment.NewLine + Environment.NewLine + half,
        };
    }

    /// <summary>What the environment declared to be absent, read once, or <see langword="null"/>.</summary>
    public static string? ExpectedAbsentDeclaration { get; } =
        Environment.GetEnvironmentVariable(ExpectedAbsentVariable);

    /// <summary>
    /// Compares what was declared absent with what is absent, and returns one line for each
    /// difference. A declared capability that is present is a difference too: it would be free to
    /// disappear later without anybody seeing it.
    /// </summary>
    public static async Task<IReadOnlyList<string>> ReconcileDeclaredAbsenceAsync(string? declaration, IEnumerable<SuiteCapability> absent)
    {
        ArgumentNullException.ThrowIfNull(absent);

        // Nothing declared, as on a developer's machine.
        if (declaration is null)
        {
            return [];
        }

        var (declared, problems) = ReadDeclaration(declaration);
        var missing = new List<string>(problems);
        var actually = absent.ToList();

        foreach (var capability in actually.Where(capability => !declared.Contains(capability)))
        {
            missing.Add(
                $"'{Title(capability)}' ({capability}) is ABSENT and this run's environment did not declare that it would be. "
                + $"{await WitnessForAsync(capability)}. Either the machine lost a capability it used to have -- which is what this check exists to catch -- or {ExpectedAbsentVariable} needs it added. {RemedyFor(capability)}");
        }

        missing.AddRange(declared
            .Where(capability => !actually.Contains(capability))
            .Select(capability =>
                $"{ExpectedAbsentVariable} declares '{Title(capability)}' ({capability}) absent and it is PRESENT. "
                + "A declaration wider than the truth is standing permission for that capability to disappear unnoticed, so it is a failure rather than a courtesy: remove it from the declaration."));

        return missing;
    }

    /// <summary>The capabilities a declaration names, and what is wrong with it.</summary>
    public static (IReadOnlyList<SuiteCapability> Declared, IReadOnlyList<string> Problems) ReadDeclaration(string declaration)
    {
        ArgumentNullException.ThrowIfNull(declaration);

        var problems = new List<string>();
        var declared = new List<SuiteCapability>();
        var names = Enum.GetNames<SuiteCapability>();
        var tokens = declaration.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        if (tokens.Length is 0)
        {
            problems.Add(
                $"{ExpectedAbsentVariable} is set to '{declaration}', which names nothing and is not '{NothingExpectedAbsent}'. "
                + $"An empty declaration is an accident rather than a statement: write '{NothingExpectedAbsent}' to declare that every capability is expected to be present, or unset the variable to declare nothing at all.");

            return (declared, problems);
        }

        if (tokens.Length is 1 && tokens[0].Equals(NothingExpectedAbsent, StringComparison.OrdinalIgnoreCase))
        {
            return (declared, problems);
        }

        foreach (var token in tokens)
        {
            // By name and not with Enum.TryParse, which takes "1" for a capability.
            var match = Array.Find(names, name => name.Equals(token, StringComparison.OrdinalIgnoreCase));

            if (match is null)
            {
                problems.Add(
                    $"{ExpectedAbsentVariable} names '{token}', which is not a capability. The capabilities are: {string.Join(", ", names)}.");
                continue;
            }

            declared.Add(Enum.Parse<SuiteCapability>(match));
        }

        return (declared, problems);
    }

    /// <summary>What this machine has of a capability.</summary>
    /// <remarks>
    /// Whoever reads one has asked for it. So a quick check never calls a thing unread that one of its tests
    /// looked at, and a test without the mark for it cannot look: finding the AI apps starts RegisterAI.
    /// </remarks>
    public static async Task<CapabilityState> StateOfAsync(SuiteCapability capability)
    {
        if (InsteadOfTheMachine is { } madeUp)
        {
            return madeUp.Capabilities[capability].State;
        }

        SuiteRings.Hold(SuiteRings.Allowed(capability), $"the {Title(capability)}");
        _ = Asked.TryAdd(capability, 0);

        return await ReadStateOfAsync(capability);
    }

    private static async Task<CapabilityState> ReadStateOfAsync(SuiteCapability capability) => capability switch
    {
        SuiteCapability.PublishedSlice => PublishedSlice.IsPresent
            ? CapabilityState.Present
            : PublishedSlice.IsAbsentAsAWhole ? CapabilityState.AbsentAsAWhole : CapabilityState.Partial,

        SuiteCapability.RepositoryPayload => RepositoryPayload.IsPresent
            ? CapabilityState.Present
            : RepositoryPayload.IsAbsentAsAWhole ? CapabilityState.AbsentAsAWhole : CapabilityState.Partial,

        SuiteCapability.ProvisionedChromium => StateOfABrowser(BrowserAiPaths.ChromiumDirectory, BrowserAiPaths.ExpectedChromiumExecutable),

        SuiteCapability.ProvisionedFirefox => StateOfABrowser(BrowserAiPaths.FirefoxDirectory, BrowserAiPaths.FirefoxExecutable),

        // Found, not found, or no answer. There is nothing half installed here.
        SuiteCapability.ClientCommandLine => (await ClientsRegisterAiFinds.Value).Claude.State,

        SuiteCapability.CodexCommandLine => (await ClientsRegisterAiFinds.Value).Codex.State,

        // It has to be packed from this run's publish, and this run has to hold the installer
        // lock: another run may be installing the same test id at this moment.
        SuiteCapability.ReleaseInstaller => await ReleaseLayout.HasCurrentInstallerAsync()
            && await ReleaseLayout.TestPackMismatchAsync() is null
            && InstallerLock.IsHeldForThisRun
            ? CapabilityState.Present
            : CapabilityState.AbsentAsAWhole,

        SuiteCapability.Git => await GitOracle.IsAvailableAsync()
            ? CapabilityState.Present
            : CapabilityState.AbsentAsAWhole,

        SuiteCapability.ShippingRelease => ShippingRelease() is not null
            ? CapabilityState.Present
            : CapabilityState.AbsentAsAWhole,

        _ => PackagedRelease() is not null ? CapabilityState.Present : CapabilityState.AbsentAsAWhole,
    };

    /// <summary>What there is of a browser. A revision folder that is not whole is a broken download, not a clean machine.</summary>
    internal static CapabilityState StateOfABrowser(string directory, string executable) =>
        !Directory.Exists(directory) ? CapabilityState.AbsentAsAWhole
        : MissingOfABrowser(directory, executable) is null ? CapabilityState.Present : CapabilityState.Partial;

    /// <summary>
    /// The first file that a browser lacks: its executable, or a marker without which the program would download it, or a
    /// shared component beside it, before it starts the browser.
    /// </summary>
    internal static string? MissingOfABrowser(string directory, string executable) =>
        BrowserAiPaths.SharedComponentDirectoriesIn(Path.GetDirectoryName(directory)!)
            .Prepend(directory)
            .Select(static folder => Path.Combine(folder, BrowsersManifest.InstallationCompleteMarker))
            .Prepend(executable)
            .FirstOrDefault(static file => !File.Exists(file));

    /// <summary>
    /// The newest full package under <c>Releases/</c>, or the one the environment names. In a
    /// release run it is the one that ships, because that run counts for no other. It does
    /// not search <c>.work/</c>, where an old package could satisfy a check about today's.
    /// </summary>
    public static string? PackagedRelease()
    {
        if (Environment.GetEnvironmentVariable(ReleasePackageVariable) is { Length: > 0 } named)
        {
            return File.Exists(named) ? named : null;
        }

        return NewestPackageIn(ReleaseLayout.Directory, onlyTheOneThatShips: IsReleaseRun);
    }

    /// <summary>The newest full package at the top of the release folder.</summary>
    public static string? ShippingRelease() => NewestPackageIn(ReleaseLayout.Directory, onlyTheOneThatShips: true);

    /// <summary>
    /// The newest full package of a release folder. What ships is at the top. Below it the archive
    /// has the older ones, and the test pack a twin with the shipping id too.
    /// </summary>
    internal static string? NewestPackageIn(string releases, bool onlyTheOneThatShips) =>
        ReleaseLayout.FullPackageIn(releases, ReleaseLayout.PackId, onlyTheOneThatShips ? SearchOption.TopDirectoryOnly : SearchOption.AllDirectories)?.FullName;

    private static async Task RequireAsync(SuiteCapability capability, string test)
    {
        var state = await StateOfAsync(capability);

        switch (Decide(state, IsReleaseRun))
        {
            case CapabilityVerdict.Proceed:
                return;

            case CapabilityVerdict.Fail:
                await RefuseAPartialInstallationAsync(capability, state);
                Record(Degradations, capability, test);
                throw new InvalidOperationException(state is CapabilityState.Unknown ? await CouldNotTellAsync(capability) : await RefusalForAsync(capability));

            default:
                Record(Degradations, capability, test);
                Skip.Test(await RefusalForAsync(capability));
                return;
        }
    }

    private static async Task RefuseAPartialInstallationAsync(SuiteCapability capability, CapabilityState state)
    {
        if (state is CapabilityState.Partial)
        {
            throw new InvalidOperationException(
                $"{Title(capability)}: {await WitnessForAsync(capability)}. The directory exists and what must be inside it does not, which is a broken build rather than a clean clone -- so this is a failure in every run, release or not. {RemedyFor(capability)}");
        }
    }

    // What a test fails with when nobody could tell whether its capability is there.
    private static async Task<string> CouldNotTellAsync(SuiteCapability capability) =>
        $"{Capitalised(Title(capability))}: {await WitnessForAsync(capability)}. This run could not tell whether it is installed, so this test fails in every run, release or not: a skip would have said that it is not installed, which nobody established.";

    private static void Record(ConcurrentDictionary<SuiteCapability, ConcurrentDictionary<string, byte>> kept, SuiteCapability capability, string test) =>
        kept.GetOrAdd(capability, _ => new ConcurrentDictionary<string, byte>(StringComparer.Ordinal))[NameOf(test)] = 0;

    /// <summary>
    /// The running test's name. A guard may be called from a private method of a test class, and
    /// the compiler would fill in that method's name.
    /// </summary>
    private static string NameOf(string fallback) =>
        TestContext.Current?.Metadata.TestName is { Length: > 0 } name ? name : fallback;

    private static async Task<string> RefusalForAsync(SuiteCapability capability) =>
        $"{Capitalised(Title(capability))} is not available to this run, so this test would prove nothing that its name claims. "
        + $"{(capability is SuiteCapability.ShippingRelease ? "It looks for " : string.Empty)}{await WitnessForAsync(capability)}. {RemedyFor(capability)}"
        + (IsReleaseRun
            ? $" This is a release run ({ReleaseRunVariable} is set), so it fails instead of skipping."
            : $" Set {ReleaseRunVariable}=1 to make this a failure instead of a skip.");

    private static string Capitalised(string words) => words.Length is 0 ? words : char.ToUpperInvariant(words[0]) + words[1..];

    private static string Title(SuiteCapability capability) => capability switch
    {
        SuiteCapability.PublishedSlice => "published slice",
        SuiteCapability.RepositoryPayload => "repository payload",
        SuiteCapability.ProvisionedChromium => "Chromium",
        SuiteCapability.ProvisionedFirefox => "Firefox",
        SuiteCapability.ClientCommandLine => "client CLI",
        SuiteCapability.CodexCommandLine => "Codex CLI",
        SuiteCapability.ReleaseInstaller => "release installer",
        SuiteCapability.Git => "git",
        SuiteCapability.ShippingRelease => "shipping release",
        _ => "packed release",
    };

    private static async Task<string> WitnessForAsync(SuiteCapability capability) => InsteadOfTheMachine is { } madeUp ? madeUp.Capabilities[capability].Witness : capability switch
    {
        SuiteCapability.PublishedSlice => PublishedSlice.Executable,
        SuiteCapability.RepositoryPayload => Path.Combine(RepositoryPayload.Layout.Root, "payload.json"),
        SuiteCapability.ProvisionedChromium => MissingOfABrowser(BrowserAiPaths.ChromiumDirectory, BrowserAiPaths.ExpectedChromiumExecutable) ?? BrowserAiPaths.ExpectedChromiumExecutable,
        SuiteCapability.ProvisionedFirefox => MissingOfABrowser(BrowserAiPaths.FirefoxDirectory, BrowserAiPaths.FirefoxExecutable) ?? BrowserAiPaths.FirefoxExecutable,
        SuiteCapability.ClientCommandLine => WitnessOf(ClaudeProgram, (await ClientsRegisterAiFinds.Value).Claude),
        SuiteCapability.CodexCommandLine => WitnessOf(CodexProgram, (await ClientsRegisterAiFinds.Value).Codex),
        SuiteCapability.ReleaseInstaller => string.Join(
            "; ",
            new[]
            {
                await ReleaseLayout.WitnessAsync(),
                await ReleaseLayout.HasCurrentInstallerAsync() ? await ReleaseLayout.TestPackMismatchAsync() : null,
                InstallerLock.IsHeldForThisRun ? null : InstallerLock.Detail,
            }.Where(clause => clause is { Length: > 0 })),
        SuiteCapability.Git => await GitOracle.IsAvailableAsync()
            ? $"git -C {RepositoryLayout.Root.FullName} rev-parse --is-inside-work-tree said true"
            : $"git could not answer for {RepositoryLayout.Root.FullName} (not on PATH, or this is an export rather than a checkout)",
        SuiteCapability.ShippingRelease => ShippingRelease() ?? Path.Combine(ReleaseLayout.Directory, $"{ReleaseLayout.PackId}-<version>-full.nupkg, at the top of the directory and not under test-pack"),
        _ => PackagedRelease() ?? Path.Combine(ReleaseLayout.Directory, $"{ReleaseLayout.PackId}-<version>-full.nupkg"),
    };

    private const string ClaudeProgram = "claude.exe";

    private const string CodexProgram = "codex.exe";

    /// <summary>What the block and a refusal say about a client.</summary>
    private static string WitnessOf(string program, ClientAnswer answer) => answer switch
    {
        { Path: { } path } => answer.Why.Length is 0 ? path : $"{path} ({answer.Why})",
        { Told: true } => $"{program}, not found: {answer.Why}",
        _ => $"{program}, could not tell: {answer.Why}",
    };

    internal static string RemedyFor(SuiteCapability capability) => capability switch
    {
        SuiteCapability.PublishedSlice => $"Run: {PublishedSlice.PublishCommand}",
        SuiteCapability.RepositoryPayload => "Run: pwsh -File build/payload/Build-Payload.ps1 -FromLock",
        SuiteCapability.ProvisionedChromium or SuiteCapability.ProvisionedFirefox => $"Open a session in BrowserAI with that browser. It downloads what is missing, but it looks at the markers alone. When only its program is missing, close every session and call `{SessionToolSurface.ReinstallBrowser}` for it instead.",
        SuiteCapability.ClientCommandLine => $"Install the MCP client, so that '{ClaudeProgram}' is on PATH. Nothing is written to it: the real-client arms point it at a scratch configuration directory.",
        SuiteCapability.CodexCommandLine => "Install the Codex CLI. Nothing is written to it: the real-client arms force CODEX_HOME at a scratch directory and never read the user's own.",
        SuiteCapability.ReleaseInstaller => $"Publish the program, then run: pwsh -File build/release/New-Release.ps1 -TestPackOnly, which every gate driver does; or set {ReleaseLayout.FeedVariable} to a directory one has packed into. Nothing is installed by the suite outside a scratch directory: the arm that uses it passes --installto and a scratch data root, and uninstalls what it installed.",
        SuiteCapability.Git => "Install git and run the suite from a checkout rather than from an export. Nothing is written: the only command asked for is 'git ls-files'.",
        SuiteCapability.ShippingRelease => $"Run: pwsh -File build/release/New-Release.ps1, which packs into that directory, or copy the main checkout's Releases folder in; the gate's test pack and its twin are not a shipping pack. Or set {ReleaseLayout.FeedVariable} to a directory one was packed into.",
        _ => $"Run: pwsh -File build/release/New-Release.ps1, or set {ReleasePackageVariable} to a packed .nupkg.",
    };
}

/// <summary>
/// What a test makes up in place of the machine: for a test that may not read it, and for one that
/// wants what no healthy machine has.
/// </summary>
/// <param name="Capabilities">Every capability, with what the block says beside its state.</param>
/// <param name="Publish">How fresh the publish is, or <see langword="null"/> for what this run read.</param>
internal sealed record MadeUpReadings(
    IReadOnlyDictionary<SuiteCapability, (CapabilityState State, string Witness)> Capabilities,
    PublishFreshnessReading? Publish = null)
{
    /// <summary>A machine that has everything.</summary>
    public static MadeUpReadings WholeMachine { get; } = new(SuiteEnvironment.All.ToDictionary(
        static capability => capability,
        static _ => (CapabilityState.Present, "a made-up reading")));
}

/// <summary>What a capability looks like on this machine.</summary>
internal enum CapabilityState
{
    /// <summary>Everything it needs is there.</summary>
    Present,

    /// <summary>Nothing of it is there, as on a clean clone.</summary>
    AbsentAsAWhole,

    /// <summary>The folder is there, and what has to be in it is not.</summary>
    Partial,

    /// <summary>The run asked and got no answer. Only the two clients can be in this state.</summary>
    Unknown,
}

/// <summary>
/// What RegisterAI said about one client. <c>Why</c> is RegisterAI's reason when it found
/// none, or how the answer came when it took a second ask. <c>Told</c> is whether there was
/// an answer at all.
/// </summary>
internal sealed record ClientAnswer(string? Path, string Why, bool Told)
{
    public CapabilityState State =>
        Path is not null ? CapabilityState.Present : Told ? CapabilityState.AbsentAsAWhole : CapabilityState.Unknown;
}

/// <summary>Both clients, from one status run.</summary>
internal sealed record ClientsFound(ClientAnswer Claude, ClientAnswer Codex);

/// <summary>What a guard does about a capability.</summary>
internal enum CapabilityVerdict
{
    /// <summary>Run the test.</summary>
    Proceed,

    /// <summary>Skip the test and name what is missing.</summary>
    Skip,

    /// <summary>Fail the test.</summary>
    Fail,
}
