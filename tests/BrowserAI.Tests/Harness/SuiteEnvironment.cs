// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using BrowserAI.Registration;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The things a run either has or does not have, named so that a run that did
/// not have one cannot report the same summary as a run that did.
/// </summary>
/// <remarks>
/// ⚠️ <b>Deliberately not counted here.</b> This summary said "the four things"
/// while the enum held six, and then seven; a count in a sentence beside the
/// list it counts is a stale number waiting to happen, and nothing reads it.
/// </remarks>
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

    /// <summary>A packed <c>.nupkg</c> under <c>Releases/</c>.</summary>
    PackagedRelease,

    /// <summary>
    /// A shipping pack's own output at the top of <c>Releases/</c>: its full package,
    /// with the installer and the feed beside it, which a release cut or a copy of one
    /// leaves.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-10, round 2 of the texts review, found by the final gate</b>: the arm
    /// that classifies every file a pack leaves at the top of the release directory took
    /// <see cref="PackagedRelease"/>, which the suite's own test pack satisfies through its
    /// twin under <c>test-pack\twin\</c>. In a fresh worktree, where the gate's test pack is
    /// the only pack there is, the arm then failed on a directory with nothing at its top
    /// instead of skipping. A shipping pack is what it classifies, so it asks for one.
    /// Absent, it skips loudly; under <c>BROWSERAI_RELEASE_RUN=1</c> it fails, which is
    /// correct: a release is cut into that directory before it is gated.
    /// </remarks>
    ShippingRelease,

    /// <summary>
    /// The MCP client's command line on this machine, which is the only thing
    /// that can answer whether BrowserAI's registration works.
    /// </summary>
    /// <remarks>
    /// <b>It is a capability and not an assumption because the product's
    /// registration reads upstream's English.</b> Every failure the client has
    /// exits 1, benign or not, so <i>"already exists"</i> and <i>"No MCP server
    /// named"</i> are the only discriminators there are -- and a run that cannot
    /// start the client cannot notice either of them moving. Absent, the
    /// real-client arms skip; under <c>BROWSERAI_RELEASE_RUN=1</c> they fail,
    /// which is correct: a release that cannot demonstrate its own registration
    /// is one whose founding promise is untested.
    /// </remarks>
    ClientCommandLine,

    /// <summary>
    /// A real <c>Setup.exe</c> packed from this tree's own layout, which is the
    /// only thing that can install anything.
    /// </summary>
    /// <remarks>
    /// <b>A capability and not an assumption because the suite may not run
    /// the release script.</b> Packing takes a NativeAOT publish and <c>vpk</c>,
    /// and the one arm that needs an installer needs it for a question nothing
    /// else can answer: whether <c>Setup.exe</c>'s rename-and-delete of a
    /// non-empty install root leaves the data root alone. Absent, that arm skips
    /// loudly; under <c>BROWSERAI_RELEASE_RUN=1</c> it fails, which is correct --
    /// a release whose installer has never been run against a second install is
    /// one whose whole preservation claim is unexercised.
    /// </remarks>
    ReleaseInstaller,

    /// <summary>
    /// A git that can answer questions about the tree this run is reading.
    /// </summary>
    /// <remarks>
    /// <b>A capability and not an assumption because the suite must run on
    /// an export that has none.</b> Every tree-as-text rule in this repository --
    /// the SPDX header, the link scan, the fragment count, never-by-image-name --
    /// reads the corpus <see cref="RepositoryLayout"/>'s walk produces, and the
    /// only second opinion about that corpus is <c>git ls-files</c>. Absent, the
    /// arm that compares them skips loudly and the block below says so; under
    /// <c>BROWSERAI_RELEASE_RUN=1</c> it fails, which is correct -- a release cut
    /// from a run that could not check its own corpus is a release whose every
    /// tree scan is unverified.
    /// </remarks>
    Git,

    /// <summary>
    /// The Codex CLI on this machine, which is the only thing that can answer
    /// what a real Codex thread does with BrowserAI's tool surface.
    /// </summary>
    /// <remarks>
    /// <b>A second client capability and not a widening of the first, because the
    /// two are installed independently and answer different questions.</b>
    /// <see cref="ClientCommandLine"/> is Claude Code, which re-dials a stdio
    /// server that has gone; this one is Codex, which does not and which takes its
    /// tool list once per thread. Absent, the Codex arms skip loudly; under
    /// <c>BROWSERAI_RELEASE_RUN=1</c> they fail, which is correct -- BrowserAI
    /// registers itself with this client, so a release that has never seen one
    /// connect is one whose second client is untested. Found the way the product
    /// finds it, which since 2026-10-03 is RegisterAI's own search, so a machine where
    /// the product would find no CLI is a machine where these arms cannot run either.
    /// <i>Previously through <c>CodexRegistration.Locate</c>, which went to RegisterAI.</i>
    /// </remarks>
    CodexCommandLine,
}

/// <summary>
/// What this run of the suite can actually exercise, and what it must do when it
/// cannot exercise something.
/// </summary>
/// <remarks>
/// <para>
/// <b>This exists because a degraded run used to be indistinguishable from a real
/// one, which is this project's founding failure class inside its own release
/// gate.</b> Measured 2026-08-16, on the tree at <c>c21fea7</c>, by moving the
/// whole publish directory aside and running the suite: <b>329 total, 328
/// succeeded, 1 skipped, exit 0</b> -- the same four numbers as a run that
/// launched a real browser. Thirty-five guards across thirteen files returned
/// early after asserting something weaker, and every one of them reported as a
/// pass.
/// </para>
/// <para>
/// <b>The subject of that defect is the published slice, not the payload.</b>
/// Measured the same way in the same session: with <c>payload/</c> moved aside
/// the suite reports <b>80 failures</b>, because the fake-child and tool-surface
/// layers need <c>node.exe</c> and are not guarded at all. The payload's absence
/// was already loud; the publish's absence was silent. Both are gated here
/// anyway, because the guards exist for both and a guard nobody accounts for is
/// how the first one got missed.
/// </para>
/// <para>
/// <b>Three behaviours, and which one fires is the whole design.</b>
/// </para>
/// <list type="number">
/// <item>
/// <description>
/// <b>An ordinary run skips, loudly.</b> <see cref="Skip.Test(string)"/> makes
/// the test report as <i>skipped</i> and not as <i>passed</i>, so the run's
/// own summary carries a skipped count that a healthy run does not -- and
/// [release checklist item 8](../../../internals/RELEASING.md) already requires that count
/// to be zero. A clean clone can still run the suite, which is the property the
/// early returns existed to preserve.
/// </description>
/// </item>
/// <item>
/// <description>
/// <b>A release run fails.</b> With <c>BROWSERAI_RELEASE_RUN=1</c> set there is
/// no skip: the missing capability is a red test naming the command that
/// produces it. That is the mechanical form of the paragraph of instructions
/// item 8 used to carry.
/// </description>
/// </item>
/// <item>
/// <description>
/// <b>A partial installation always fails, in either mode.</b> A publish
/// directory that exists without a binary in it, or a <c>payload/</c> holding no
/// <c>payload.json</c>, is a defect and not a clean clone. This is the
/// distinction the old per-site <c>IsAbsentAsAWhole</c> assertion drew, kept
/// exactly.
/// </description>
/// </item>
/// </list>
/// <para>
/// <b>Nothing here reads a test's duration.</b> The rig shares one
/// <see cref="SliceRun"/>, so a slice test that really did assert against a live
/// browser can take 2.6 ms -- measured 2026-08-16. A duration threshold would be
/// a second false green wearing the clothes of a fix.
/// </para>
/// </remarks>
internal static class SuiteEnvironment
{
    /// <summary>The variable a release run sets, turning every skip into a failure.</summary>
    public const string ReleaseRunVariable = "BROWSERAI_RELEASE_RUN";

    /// <summary>
    /// The variable a controlled environment sets to declare which capabilities
    /// it expects to be absent. An absence it did not declare is a red build.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>What this closes, and why the policy above could not.</b>
    /// <see cref="Decide"/> pins what a guard must <i>do</i> about an absent
    /// capability, and <see cref="SuiteCoverageTests.NothingThisRunLacksIsHalfInstalled"/>
    /// pins that nothing is half-installed -- but <b>nothing pinned WHICH
    /// capabilities are expected to be absent</b>. So a fifth quietly going
    /// absent in CI reads exactly like the four that are absent by design: the
    /// run stays green, the block says ABSENT, and the tests that needed it skip
    /// loudly into a log nobody reads line by line. That is this repository's
    /// founding failure shape -- a degraded run indistinguishable from a real one
    /// -- surviving one layer above the gate written to remove it.
    /// </para>
    /// <para>
    /// <b>The set is only knowable in a controlled environment, so the
    /// environment declares it.</b> A developer machine declares nothing and
    /// behaves exactly as it did before this existed: what is provisioned there
    /// is whatever that developer happens to have, and a suite that asserted a
    /// set would be asserting a fact about somebody's disk. A controlled
    /// environment knows, because it builds the machine it runs on.
    /// </para>
    /// <para>
    /// ⚠️ <b>Nothing sets it as of 2026-08-20, and that is a removal and not
    /// a defect.</b> Hosted CI was this variable's only consumer -- it named
    /// <c>PackagedRelease,ClientCommandLine</c> on the step that ran the suite --
    /// and CI was removed that day at the maintainer's decision. Unset means
    /// <i>declares nothing</i>, which is already the developer-machine
    /// behaviour, so the mechanism below is correct, inert, and ready for
    /// whatever environment runs the suite next. It is deliberately kept and
    /// not deleted; re-declaring is one environment variable.
    /// </para>
    /// <para>
    /// <b><c>none</c> is a value and not an omission, and that is
    /// load-bearing twice.</b> Windows cannot carry an empty environment variable
    /// -- <c>$env:X = ''</c> removes it -- so <i>"declared, and nothing is expected
    /// absent"</i> is inexpressible as an empty string and would collapse into
    /// <i>"not declared"</i>, which is the one value that switches the pin off.
    /// It is also what let the fault be planted end to end and not only in
    /// the pure function: with everything present locally, <c>none</c> is the
    /// declaration a real run can be made red against by making one capability
    /// absent.
    /// </para>
    /// </remarks>
    public const string ExpectedAbsentVariable = "BROWSERAI_EXPECTED_ABSENT";

    /// <summary>The declaration that says nothing is expected to be absent.</summary>
    public const string NothingExpectedAbsent = "none";

    /// <summary>The variable that names the packed <c>.nupkg</c> to read notices out of.</summary>
    public const string ReleasePackageVariable = "BROWSERAI_RELEASE_PACKAGE";

    private static readonly ConcurrentDictionary<SuiteCapability, ConcurrentDictionary<string, byte>> Degradations = new();

    /// <summary>
    /// Whether this run is a release run, in which a missing capability is a
    /// failure and not a skip.
    /// </summary>
    public static bool IsReleaseRun { get; } =
        Environment.GetEnvironmentVariable(ReleaseRunVariable) is { } value
        && (value.Equals("1", StringComparison.Ordinal) || value.Equals("true", StringComparison.OrdinalIgnoreCase));

    /// <summary>The published NativeAOT binary and the payload beside it, or a skip.</summary>
    /// <param name="test">The calling test, filled in by the compiler.</param>
    public static async Task RequirePublishedSliceAsync([CallerMemberName] string test = "") =>
        await RequireAsync(SuiteCapability.PublishedSlice, test);

    /// <summary>The assembled <c>payload/</c> tree at the repository root, or a skip.</summary>
    /// <param name="test">The calling test, filled in by the compiler.</param>
    public static async Task RequireRepositoryPayloadAsync([CallerMemberName] string test = "") =>
        await RequireAsync(SuiteCapability.RepositoryPayload, test);

    /// <summary>A provisioned Chromium, and the payload that drives it, or a skip.</summary>
    /// <param name="test">The calling test, filled in by the compiler.</param>
    public static async Task RequireProvisionedChromiumAsync([CallerMemberName] string test = "")
    {
        await RequireAsync(SuiteCapability.RepositoryPayload, test);
        await RequireAsync(SuiteCapability.ProvisionedChromium, test);
    }

    /// <summary>A provisioned Firefox, and the payload that drives it, or a skip.</summary>
    /// <param name="test">The calling test, filled in by the compiler.</param>
    public static async Task RequireProvisionedFirefoxAsync([CallerMemberName] string test = "")
    {
        await RequireAsync(SuiteCapability.RepositoryPayload, test);
        await RequireAsync(SuiteCapability.ProvisionedFirefox, test);
    }

    /// <summary>The packed <c>.nupkg</c> this run can read notices out of, or a skip.</summary>
    /// <param name="test">The calling test, filled in by the compiler.</param>
    /// <returns>The package's path.</returns>
    public static async Task<string> RequirePackagedReleaseAsync([CallerMemberName] string test = "")
    {
        await RequireAsync(SuiteCapability.PackagedRelease, test);
        return PackagedRelease()!;
    }

    /// <summary>A shipping pack's full package at the top of the release directory, or a skip.</summary>
    /// <param name="test">The calling test, filled in by the compiler.</param>
    /// <returns>The package's path.</returns>
    public static async Task<string> RequireShippingReleaseAsync([CallerMemberName] string test = "")
    {
        await RequireAsync(SuiteCapability.ShippingRelease, test);
        return ShippingRelease()!;
    }

    /// <summary>A git that can answer about this tree, or a skip.</summary>
    /// <param name="test">The calling test, filled in by the compiler.</param>
    public static async Task RequireGitAsync([CallerMemberName] string test = "") =>
        await RequireAsync(SuiteCapability.Git, test);

    /// <summary>
    /// A <c>Setup.exe</c> packed from this tree's layout, or a skip.
    /// </summary>
    /// <param name="test">The calling test, filled in by the compiler.</param>
    /// <returns>The installer's path.</returns>
    /// <remarks>
    /// ⚠️ <b>And the publish it was packed from is this tree, since Q287 a.</b> The
    /// capability holds that the pack is byte for byte the published slices; this
    /// holds that the slices are this tree's, the same way every slice arm does, so
    /// a real installer never runs hooks the tree no longer has.
    /// </remarks>
    public static async Task<string> RequireReleaseInstallerAsync([CallerMemberName] string test = "")
    {
        await RequireAsync(SuiteCapability.ReleaseInstaller, test);
        PublishedSlice.EnsureFresh();
        return ReleaseLayout.TestSetupExecutable;
    }

    /// <summary>The MCP client's own command line, or a skip.</summary>
    /// <param name="test">The calling test, filled in by the compiler.</param>
    /// <returns>The client executable's absolute path.</returns>
    public static async Task<string> RequireClientCommandLineAsync([CallerMemberName] string test = "")
    {
        await RequireAsync(SuiteCapability.ClientCommandLine, test);
        return (await ClientExecutableAsync())!;
    }

    /// <summary>
    /// The MCP client's command line on this machine, found exactly the way the
    /// product finds it.
    /// </summary>
    /// <remarks>
    /// <b>Through RegisterAI's own search and not a second one.</b> A harness that
    /// looked somewhere else could report the capability present on a machine where
    /// the product would not find it, which is a false green about the one thing these
    /// tests exist to establish. <i>Corrected 2026-10-03 (previously "Through the
    /// product's own <c>ClientCommandLine.Locate</c>"), when finding a client became
    /// RegisterAI's: see <see cref="ClientsRegisterAiFinds"/>.</i>
    /// </remarks>
    /// <returns>The path, or <see langword="null"/>.</returns>
    /// <returns>The path, or <see langword="null"/> when RegisterAI finds no Claude Code.</returns>
    public static async Task<string?> ClientExecutableAsync() => (await ClientsRegisterAiFinds.Value).Claude.Path;

    /// <summary>
    /// The Codex CLI, or a skip.
    /// </summary>
    /// <param name="test">Filled in by the compiler.</param>
    /// <returns>The path to the CLI.</returns>
    public static async Task<string> RequireCodexCommandLineAsync([CallerMemberName] string test = "")
    {
        await RequireAsync(SuiteCapability.CodexCommandLine, test);
        return (await CodexExecutableAsync())!;
    }

    /// <summary>
    /// The Codex CLI on this machine, found exactly the way the product finds it.
    /// </summary>
    /// <remarks>
    /// <b>Through RegisterAI's own search</b>, so the places it looks -- the search
    /// path, the fallback directory, the Codex desktop manifest and the npm global
    /// package -- are the places these arms look, and a machine the product would find
    /// no CLI on is a machine these arms skip on. <i>Corrected 2026-10-03 (previously
    /// "Through the product's own <c>CodexRegistration.Locate</c>").</i>
    /// </remarks>
    /// <returns>The path, or <see langword="null"/>.</returns>
    /// <returns>The path, or <see langword="null"/> when RegisterAI finds no Codex.</returns>
    public static async Task<string?> CodexExecutableAsync() => (await ClientsRegisterAiFinds.Value).Codex.Path;

    /// <summary>
    /// Both clients, as the payload's RegisterAI finds them: one <c>status</c> run per
    /// session, asked once and kept.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-10-03, when finding a client became RegisterAI's.</b> Its status
    /// reports the executable it would run for each client as <c>clientPath</c>, and
    /// that is the answer every hook and the window act on now.
    /// </para>
    /// <para>
    /// ⚠️ <b>The run reads scratch configuration.</b> RegisterAI asks Codex for its list
    /// to answer, so the folder of every app's settings is set on that one child to a
    /// scratch folder (<see cref="ScratchHomes"/>), and no variable of this process moves. A payload with
    /// no RegisterAI finds no client, and the witness says why.
    /// </para>
    /// <para>
    /// <b>Three answers since 2026-12-21, and not two</b>: found, not found, and could not
    /// tell, the build's choice, for his review. Until then a question that ran out of time
    /// read as "not installed", and on 2026-11-18 that skipped the four real-client arms in
    /// both halves of the gate at d89b780f. See <see cref="FindClientsAsync"/>.
    /// </para>
    /// </remarks>
    private static readonly Lazy<Task<ClientsFound>> ClientsRegisterAiFinds = new(AskRegisterAiAsync);

    /// <summary>RegisterAI's <c>--timeout</c> when the question is asked a second time.</summary>
    /// <remarks>
    /// Twice the product's own, which is the first ask's: the clients' paths come out of a
    /// search of files that no limit cuts short, so what the second ask buys is time for
    /// Codex's list, the one client run a status makes.
    /// </remarks>
    internal static TimeSpan SecondAskTimeout { get; } = McpRegistrar.ToolTimeout * 2;

    /// <summary>How long the second ask is waited for.</summary>
    /// <remarks>
    /// <para>
    /// <b>A whole product <c>--timeout</c> past RegisterAI's own</b>, where the product
    /// waits two seconds past it. RegisterAI 0.3.0, read in its source on 2026-12-21,
    /// spends one clock over the whole run, asks the clients one after the other, and past
    /// its limit stops the client it is running and waits up to five seconds more for that
    /// client's output, so a wait two seconds past the limit can end RegisterAI before it
    /// answers. With this margin RegisterAI's own limit ends the run first, and its answer
    /// still names every client it found. It also leaves about a whole product
    /// <c>--timeout</c>, less RegisterAI's own start, between the last moment RegisterAI
    /// may start a client and the end of this wait, which is where a wait that ends
    /// RegisterAI leaves a client suspended (internals/HAZARDS.md, the row on a RegisterAI ended at
    /// BrowserAI's wait).
    /// </para>
    /// <para>
    /// <b>Both asks together stay inside the five minutes TUnit gives a hook, and nothing
    /// would cut them past it.</b> <i>Corrected 2026-12-21 (previously "Both asks together
    /// stay well inside the five minutes a hook is given, <c>DefaultHookTimeout</c> in
    /// TUnit's documentation for 1.87, which this suite does not change"), read in TUnit's
    /// source at 1.86.0 and at 1.95.9, and not run:</i> the five minutes are
    /// <c>TimeoutSettings.DefaultHookTimeout</c>, which <c>HookTimeoutHelper</c> applies
    /// only by cancelling the token it hands the hook's body, and the body generated for a
    /// hook that takes no token calls it with none. <i>Added 2026-12-25 by addition:</i>
    /// 1.95.10 carries the files both facts were read in byte for byte. In a run with no
    /// client arm the coverage block at the session's end is what asks the question, and
    /// its hook takes none.
    /// </para>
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

        // ⚠️ AS COMPOSED AND NEVER SWEPT. Corrected 2026-10-03 (previously
        // "ScratchDirectory.Create("client-search")"): this runs wherever a client
        // capability is first read, and the session-end hook of a child test host an
        // arm starts reads every capability. Taking ScratchRoot.Path there ran the
        // reclaim in the child over the parent's live scratch, which is what
        // ScratchRoot.PathAsComposed exists to prevent, and
        // SuiteCoverageTests.AChildTestHostLeavesItsParentsScratchAlone holds it.
        var homes = Path.Combine(ScratchRoot.PathAsComposed, $"client-search-{Guid.NewGuid():N}");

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
    /// Asks RegisterAI's status which clients are installed, and asks once more with a
    /// longer limit when the first ask runs out of time.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The first ask is the product's</b>, its <c>--timeout</c> and its wait, so that a
    /// client is found here the way the product finds it and an ordinary run costs what it
    /// did. The second is asked only when the first ran out of time, with
    /// <see cref="SecondAskTimeout"/> and <see cref="SecondAskWait"/>.
    /// </para>
    /// <para>
    /// <b>Could not tell</b> is any ask that leaves no document this build can read, and a
    /// document that carries no result for a client. A document that names no path for a
    /// client is the client's absence, and is never asked again.
    /// </para>
    /// </remarks>
    /// <param name="tool">RegisterAI.</param>
    /// <returns>What it said of each client.</returns>
    internal static async Task<ClientsFound> FindClientsAsync(IRegisterAi tool)
    {
        ArgumentNullException.ThrowIfNull(tool);

        var first = await tool.RunAsync(StatusArguments(McpRegistrar.ToolTimeout), McpRegistrar.ToolBudget);
        var run = first;
        var how = string.Empty;

        if (first.TimedOut)
        {
            run = await tool.RunAsync(StatusArguments(SecondAskTimeout), SecondAskWait);
            how = $"the first ask did not finish within {Seconds(McpRegistrar.ToolBudget)} and was stopped, and the second, given {Seconds(SecondAskWait)}, answered";
        }

        if (!ToolDocuments.TryRead(run, out var document, out var problem))
        {
            var unknown = new ClientAnswer(
                null,
                first.TimedOut
                    ? $"RegisterAI at '{tool.Executable}' was asked twice: the first ask did not finish within {Seconds(McpRegistrar.ToolBudget)} and was stopped, and when it was asked again with {Seconds(SecondAskWait)}, {problem}"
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

    /// <summary>The status command line, for every app RegisterAI knows, with a <c>--timeout</c>.</summary>
    /// <param name="timeout">RegisterAI's <c>--timeout</c>.</param>
    /// <returns>The arguments.</returns>
    private static List<string> StatusArguments(TimeSpan timeout) =>
        McpRegistrar.Arguments("status", apps: null, ownedRoot: null, replace: false, command: null, timeout: timeout);

    /// <summary>A span in whole seconds, for a sentence.</summary>
    /// <param name="span">The span.</param>
    /// <returns>The words.</returns>
    private static string Seconds(TimeSpan span) => $"{span.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)} s";

    /// <summary>
    /// Whether the repository payload is available, recording its absence
    /// without skipping the calling test.
    /// </summary>
    /// <remarks>
    /// For the two arms that assert something real either way and gain an extra
    /// assertion when a payload exists. Skipping those would throw away the half
    /// that does not need one; letting them run silently would leave a
    /// degradation off the summary, which is the thing this type exists to stop.
    /// A release run refuses, exactly as a hard requirement does.
    /// </remarks>
    /// <param name="test">The calling test, filled in by the compiler.</param>
    /// <returns>Whether the payload is present.</returns>
    public static async Task<bool> HasRepositoryPayloadAsync([CallerMemberName] string test = "")
    {
        var state = await StateOfAsync(SuiteCapability.RepositoryPayload);

        if (state is CapabilityState.Present)
        {
            return true;
        }

        await RefuseAPartialInstallationAsync(SuiteCapability.RepositoryPayload, state);
        Record(SuiteCapability.RepositoryPayload, test);

        if (IsReleaseRun)
        {
            throw new InvalidOperationException(await RefusalForAsync(SuiteCapability.RepositoryPayload));
        }

        return false;
    }

    /// <summary>Whether a capability is available to this run.</summary>
    /// <param name="capability">The capability.</param>
    /// <returns>Whether it is present.</returns>
    public static async Task<bool> IsPresentAsync(SuiteCapability capability) => await StateOfAsync(capability) is CapabilityState.Present;

    /// <summary>Every capability this run lacks, in declaration order.</summary>
    /// <returns>The capabilities.</returns>
    public static async Task<List<SuiteCapability>> AbsentAsync()
    {
        var absent = new List<SuiteCapability>();

        foreach (var capability in All)
        {
            // Not an unknown one, since 2026-12-21: nobody established that it is absent,
            // and the run fails for it on its own.
            if (await StateOfAsync(capability) is not (CapabilityState.Present or CapabilityState.Unknown))
            {
                absent.Add(capability);
            }
        }

        return absent;
    }

    /// <summary>The tests that took a degraded path for want of a capability.</summary>
    /// <param name="capability">The capability.</param>
    /// <returns>The test names, ordered.</returns>
    public static IReadOnlyList<string> DegradedTests(SuiteCapability capability) =>
        Degradations.TryGetValue(capability, out var tests)
            ? [.. tests.Keys.Order(StringComparer.Ordinal)]
            : [];

    /// <summary>Every capability, in the order the summary reports them.</summary>
    public static IReadOnlyList<SuiteCapability> All { get; } = [.. Enum.GetValues<SuiteCapability>()];

    /// <summary>What this run exercised, and what it did not.</summary>
    /// <remarks>
    /// <b>Printed unconditionally at the end of every run</b> by
    /// <see cref="SuiteCoverage"/>, because the whole defect was that the four
    /// numbers in the run summary are the same either way. A reader who sees
    /// only this block can say whether a browser was started.
    /// </remarks>
    /// <returns>The block, without a trailing newline.</returns>
    public static async Task<string> SummaryAsync()
    {
        var report = new StringBuilder();
        var rule = new string('=', 78);

        _ = report.Append(rule).Append('\n');
        _ = report.Append("BrowserAI suite coverage -- what this run actually exercised\n");
        _ = report.Append(rule).Append('\n');

        var degraded = 0;
        var unknown = new List<SuiteCapability>();

        foreach (var capability in All)
        {
            var state = await StateOfAsync(capability);
            var tests = DegradedTests(capability);

            if (state is CapabilityState.Unknown)
            {
                unknown.Add(capability);
            }
            else
            {
                degraded += tests.Count;
            }

            _ = report.Append("  ")
                .Append(Title(capability).PadRight(20))
                .Append(StateWord(state))
                .Append("  ")
                .Append(await WitnessForAsync(capability))
                .Append('\n');

            if (tests.Count is not 0)
            {
                // Named for what actually happened to them, which differs by
                // mode: a release run fails these instead of skipping them, and
                // a block that said "skipped" either way would be asserting
                // something the run's own counts contradict.
                _ = report.Append("      ")
                    .Append(tests.Count)
                    .Append(tests.Count is 1 ? " test " : " tests ")
                    .Append(Decide(state, IsReleaseRun) is CapabilityVerdict.Fail ? "FAILED for want of it: " : "skipped: ")
                    .Append(string.Join(", ", tests))
                    .Append('\n');
            }
        }

        // ⚠️ WHETHER THE BINARY THE ROW ABOVE FOUND BELONGS TO THIS TREE, which
        // the `published slice` row does not say and never did: PRESENT is a
        // claim about existence. PublishedSlice.EnsureFresh has compared the
        // publish against every input since the beginning and was silent on
        // success, so twelve green gate logs carried no sentence a staleness
        // suspicion could be checked against -- and on 2026-08-30 a gate runner
        // reached for the nearest thing to hand, a COMMIT DATE, and reported
        // four gate sets as having driven a stale binary. Every reading was
        // right and the conclusion was false, and dissolving it took an
        // investigation. It sits here and not at the end of the block
        // because the reader who needs it is the one looking at the row above.
        _ = report.Append(PublishedSlice.CoverageRow).Append('\n');

        _ = report.Append("  ")
            .Append("release run".PadRight(20))
            .Append(IsReleaseRun ? "YES" : "no ")
            .Append("      ")
            .Append(ReleaseRunVariable)
            .Append(IsReleaseRun ? " is set, so a missing capability is a failure" : "=1 turns every skip below into a failure")
            .Append('\n');

        // WHICH CUT THIS RUN GATED, below the row that says whether it is a release run:
        // six green logs of a release gate did not say which tag, version and commit they
        // had read until 2026-12-25, the maintainer's 146. The reading is the one
        // ReleaseCutTests fails a release run by; see ReleaseCut.
        _ = report.Append(await ReleaseCut.CoverageRowAsync()).Append('\n');

        // WHAT THIS RUN'S ENVIRONMENT SAID IT WOULD LACK, printed beside what it
        // actually lacked so the two can be read together. A block that reported
        // ABSENT and said nothing about whether that absence was expected is the
        // state this row was added to end: four ABSENT rows look identical
        // whether four were meant to be absent or five went and one was noticed
        // by nobody. Since 2026-08-20 this row reads "not declared" on every run,
        // because CI was the only environment that ever declared.
        _ = report.Append("  ")
            .Append("expected absent".PadRight(20))
            .Append(ExpectedAbsentDeclaration is null ? "not declared" : ExpectedAbsentDeclaration)
            .Append("   ")
            .Append(ExpectedAbsentVariable)
            .Append(ExpectedAbsentDeclaration is null
                ? " is unset, so nothing here pins WHICH capabilities may be absent"
                : " is set, so an absence it does not name is a failing test")
            .Append('\n');

        // ⚠️ Where the first-run test's download came from, and it is a row here
        // and not a capability because it is not one: Chromium is provisioned
        // either way and every capability above reads PRESENT either way. What
        // this line says is who PAID for it -- Playwright's CDN, or a tree the
        // last cold run left in .work\. Without it, a suite that had quietly
        // stopped downloading for a week would report exactly what one that
        // downloaded every time reports, which is this block's founding defect
        // met one layer down. See FirstRunCache.
        _ = report.Append(FirstRunCache.CoverageRow).Append('\n');

        // ⚠️ WHICH DRIVE-LETTER SPELLING THIS RUN ACTUALLY RECEIVED, which is the
        // release gate's claim about itself and not a capability. The gate
        // runs two shells because they hand the test host two different
        // spellings; on 2026-08-24 all six runs received `C:` and the gate
        // reported exactly what a genuine two-instrument gate reports. Both
        // halves now force a spelling and declare it, and this row is what says
        // whether the forcing took -- see GateDriveCase.
        _ = report.Append(GateDriveCase.CoverageRow).Append('\n');

        // ⚠️ WHETHER THIS RUN WAS FILTERED, which is the premise every other
        // number in this block and in the run summary rests on. A filtered run is
        // a CORRECT run -- every figure it prints is true of what it ran -- and
        // that is exactly why it needs a row: its total/failed/succeeded block is
        // character-for-character the shape a full run's is, so the false sentence
        // is the one a human writes underneath it, which no test can read. What a
        // test can do is make the run state the premise. Read from the platform's
        // own ITestExecutionFilter and never from this process's command line;
        // see SuiteFilter for why ICommandLineOptions could not be used.
        _ = report.Append(SuiteFilter.CoverageRow).Append('\n');

        // ⚠️ WHAT THIS RUN COULD NOT HAVE SEEN, which is a different statement
        // from every row above it. Those say whether an artefact was there; this
        // one says whether Windows would have let a defect show itself at all.
        // A row and not a capability, for the reason ForegroundLock states:
        // every capability above names a command that produces it, and the only
        // thing that would turn this one green is changing a machine-wide user
        // preference, which is out of bounds. Without it a run on a machine whose
        // foreground lock is effectively infinite reports exactly what a run on a
        // machine that could see a focus steal reports -- this block's founding
        // defect, one layer out from the product.
        _ = report.Append(ForegroundLock.CoverageRow).Append('\n');

        // ⚠️ WHAT THE MACHINE WAS CARRYING WHILE THIS RUN RAN, which is the one
        // reading a closed hazard row names as the thing that separates its own
        // cause from a live one -- and which no run had ever recorded, so the
        // question could not be asked of any gate this project has taken. A row
        // and not a capability for ForegroundLock's reason: nothing anybody
        // types makes a machine's commit charge healthy. Two readings and
        // not one, because the difference between them is what separates "the
        // machine was already loaded" from "this suite loaded it". See
        // CommitCharge, and internals/HAZARDS.md for what asked for it.
        _ = report.Append(CommitCharge.CoverageRow).Append('\n');

        // ⚠️ WHETHER THIS RUN PUT A WINDOW ON THE SCREEN OR TOOK THE FOREGROUND,
        // which is the one row here that fails the run by itself. Added 2026-09-24
        // at the maintainer's word -- "make sure this focus stealing is not
        // something that ends up in the testbed" -- after a task dialog had shown
        // in every full run for nine days and no row said so. The watch runs from
        // the session hooks, so the row printed at the end is the whole session's;
        // see WindowWatch, and SuiteCoverage for where the refusal is raised.
        _ = report.Append(WindowWatch.CoverageRow).Append('\n');

        // ⚠️ WHETHER A FIREFOX THIS RUN STARTED WAS IN SAFE MODE, the second row
        // here that fails the run by itself. Added 2026-10-03 with Q312 b, the
        // maintainer's words verbatim: "Q312 b". A safe-mode Firefox never answers
        // Playwright and waits out the 180 s launch timeout, which until then read as
        // contention; see SafeModeWatch.
        _ = report.Append(SafeModeWatch.CoverageRow).Append('\n');

        // ⚠️ WHO HELD .work\installer.lock FOR THIS RUN, which is what lets the
        // installer arms run at all since Q291 a: this run itself, a gate driver that
        // declared it, or nobody in time -- and then those arms did not run. See
        // InstallerLock.
        _ = report.Append(InstallerLock.CoverageRow).Append('\n');

        // HOW LONG THE SLOWEST TREE TOOK TO GO once its job was closed, since 2026-12-26: 24 s
        // at low disk priority would say something about the level the product runs a browser
        // at, and an arm that passed says nothing in a gate's log. See EndedTree.
        _ = report.Append(EndedTree.CoverageRow).Append('\n');

        _ = report.Append(rule).Append('\n');

        var absent = (await AbsentAsync()).Count;

        // Since 2026-12-21, the build's choice, for his review: a capability RegisterAI
        // was asked about and gave no answer for fails the run, which SuiteCoverage
        // raises after this block is written.
        if (unknown.Count is not 0)
        {
            _ = report.Append("  UNKNOWN: this run could not tell whether the ")
                .Append(string.Join(" or the ", unknown.Select(Title)))
                .Append(" is installed, so it FAILS in every\n")
                .Append("      run, release or not. RegisterAI gave no answer that could be read; the row\n")
                .Append("      above says why. A skip would have said not installed, which nobody established.\n");
        }

        if (degraded is not 0 && IsReleaseRun)
        {
            _ = report.Append("  ⚠️  DEGRADED RELEASE RUN: ").Append(degraded)
                .Append(" test executions could not exercise what their\n")
                .Append("      names claim, and each is a FAILURE because this run asked to be a\n")
                .Append("      release run. No release may be cut from this machine as it stands.\n");
        }
        else if (degraded is not 0)
        {
            _ = report.Append("  ⚠️  DEGRADED RUN: ").Append(degraded)
                .Append(" test executions took a path that proves less than the\n")
                .Append("      test's name claims. They are reported as SKIPPED, not as passed, so this\n")
                .Append("      run's summary is not the summary of a healthy one. A release may not be\n")
                .Append("      cut from it: release checklist item 8 requires the skipped count to be zero.\n");
        }
        else if (absent is not 0)
        {
            _ = report.Append("  ").Append(absent)
                .Append(" capability above is ABSENT and no test in this run asked for it.\n")
                .Append("      Nothing was degraded, and nothing here proves it could have been exercised.\n");
        }
        else if (unknown.Count is 0)
        {
            _ = report.Append("  This run exercised every layer. No test took a degraded path.\n");
        }

        return report.Append(rule).ToString();
    }

    /// <summary>
    /// The decision, as a pure function of the two inputs, so that the release
    /// branch is exercised and not only written.
    /// </summary>
    /// <remarks>
    /// Without this the <c>BROWSERAI_RELEASE_RUN</c> arm would be code no run of
    /// the suite ever takes, which is the same class of dead mechanism as the
    /// degraded run it exists to catch.
    /// </remarks>
    /// <param name="state">What the capability's artefacts look like on disk.</param>
    /// <param name="isReleaseRun">Whether this is a release run.</param>
    /// <returns>What a guard must do.</returns>
    public static CapabilityVerdict Decide(CapabilityState state, bool isReleaseRun) => state switch
    {
        CapabilityState.Present => CapabilityVerdict.Proceed,
        CapabilityState.Partial => CapabilityVerdict.Fail,

        // Since 2026-12-21, the build's choice, for his review: an answer nobody got is
        // not an absence, so a test that needs the capability fails in either mode.
        CapabilityState.Unknown => CapabilityVerdict.Fail,
        CapabilityState.AbsentAsAWhole => isReleaseRun ? CapabilityVerdict.Fail : CapabilityVerdict.Skip,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "There is no verdict for this state."),
    };

    /// <summary>The word the coverage block prints for a state, every one the same width.</summary>
    /// <param name="state">The state.</param>
    /// <returns>The word.</returns>
    public static string StateWord(CapabilityState state) => state switch
    {
        CapabilityState.Present => "PRESENT",
        CapabilityState.AbsentAsAWhole => "ABSENT ",
        CapabilityState.Partial => "PARTIAL",
        CapabilityState.Unknown => "UNKNOWN",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "There is no word for this state."),
    };

    /// <summary>
    /// The sentence that fails a run for every capability it could not tell the state of,
    /// as a pure function of the readings, or <see langword="null"/> when there is none.
    /// </summary>
    /// <remarks>
    /// Pure for <see cref="Decide"/>'s reason: the live run can only ever pass it on a
    /// machine whose RegisterAI answers, and a refusal nothing exercises is the dead
    /// mechanism this type exists to prevent.
    /// </remarks>
    /// <param name="readings">Each capability's state, and the witness the coverage block prints for it.</param>
    /// <returns>The sentence, or <see langword="null"/>.</returns>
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

    /// <summary>The refusal above, over this run's own readings.</summary>
    /// <returns>The sentence, or <see langword="null"/>.</returns>
    public static async Task<string?> RefusalForWhatThisRunCouldNotTellAsync()
    {
        var readings = new List<(SuiteCapability Capability, CapabilityState State, string Witness)>();

        foreach (var capability in All)
        {
            var state = await StateOfAsync(capability);
            readings.Add((capability, state, state is CapabilityState.Unknown ? await WitnessForAsync(capability) : string.Empty));
        }

        return CouldNotTellRefusal(readings);
    }

    /// <summary>
    /// What this run's environment declared it expects to be absent, or
    /// <see langword="null"/> when it declared nothing.
    /// </summary>
    /// <remarks>
    /// Read once, like <see cref="IsReleaseRun"/>, so that the whole run
    /// reconciles against one declaration and not against whatever the
    /// environment block said at the moment each test asked.
    /// </remarks>
    public static string? ExpectedAbsentDeclaration { get; } =
        Environment.GetEnvironmentVariable(ExpectedAbsentVariable);

    /// <summary>
    /// Reconciles a declaration of what should be absent against what actually
    /// is, as a pure function of the two, and names every disagreement.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Pure, for <see cref="Decide"/>'s reason exactly.</b> The declaration
    /// only ever exists in a controlled environment, so an assertion written
    /// only against the live environment would be a mechanism a developer
    /// machine can never exercise and the controlled one would meet for the
    /// first time at the moment it mattered -- and with no controlled
    /// environment left, it would be a mechanism nothing exercises at all. Every
    /// branch below is reachable in-process from
    /// <see cref="SuiteCoverageTests.TheExpectedAbsentDeclarationIsReconciledAgainstWhatIsAbsent"/>,
    /// and the live arm is the same function applied to the real environment.
    /// </para>
    /// <para>
    /// <b>Exact in both directions, not just <i>undeclared absence is red</i>.</b>
    /// A declaration naming a capability that is in fact present is a lie that
    /// weakens the pin silently: it is standing permission for that capability to
    /// go absent later and nothing would say so -- which is the whole defect this
    /// closes, re-introduced through the file that closes it. So an over-broad
    /// declaration is a failure too, and the cost is that installing something on
    /// the runner means editing the declaration in the same commit. That is the
    /// intended cost.
    /// </para>
    /// <para>
    /// <b>A name that is not a capability is a failure and not an ignored
    /// token.</b> A typo would otherwise silently shrink the declared set, which
    /// fails in the safe direction today and in the unsafe direction the moment
    /// somebody widens it -- and a check that quietly discards its own input is
    /// how a positive control gets lost. Matched against
    /// <see cref="Enum.GetNames{TEnum}()"/> and not through
    /// <see cref="Enum.TryParse{TEnum}(string, bool, out TEnum)"/>, because that
    /// parses <c>"1"</c> into a capability and a declaration of <c>1</c> means
    /// nothing to anybody.
    /// </para>
    /// </remarks>
    /// <param name="declaration">The environment's declaration, or <see langword="null"/> when it made none.</param>
    /// <param name="absent">The capabilities this run does not have.</param>
    /// <returns>One line per disagreement, empty when the two agree or nothing was declared.</returns>
    public static async Task<IReadOnlyList<string>> ReconcileDeclaredAbsenceAsync(string? declaration, IEnumerable<SuiteCapability> absent)
    {
        ArgumentNullException.ThrowIfNull(absent);

        // Nothing declared: a developer machine, whose provisioned set is a fact
        // about somebody's disk and not about this repository. Exactly the
        // behaviour that existed before this function did.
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

    /// <summary>
    /// The capabilities a declaration names, and everything wrong with the way
    /// it named them.
    /// </summary>
    /// <remarks>
    /// <b>Split out of <see cref="ReconcileDeclaredAbsenceAsync"/> so that a
    /// declaration committed to a pipeline definition and this run's live one
    /// are read by one implementation.</b> A second copy of <i>what counts as a
    /// name</i> would eventually answer the two differently.
    /// <para>
    /// ⚠️ <b>Only one caller is left as of 2026-08-20, and the split is kept
    /// anyway.</b> The other was
    /// <c>SuiteCoverageTests.TheWorkflowStillDeclaresWhatItExpectsToBeAbsent</c>,
    /// which read <c>.github/workflows/build.yml</c> and was deleted with CI --
    /// it could not be re-pointed at a file that does not exist without losing
    /// the positive control that made it worth having. The reason to keep this
    /// entry point is the one it was created for: the day something declares
    /// again, the string it commits and the string this run reads must be parsed
    /// by the same code.
    /// </para>
    /// </remarks>
    /// <param name="declaration">The declaration, which must not be <see langword="null"/>.</param>
    /// <returns>What it names, and one line per thing wrong with it.</returns>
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
            // Against the NAMES and not through Enum.TryParse, which parses
            // "1" into a capability -- and a declaration of `1` means nothing to
            // anybody reading the pipeline definition it would be written in.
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

    /// <summary>What a capability's artefacts look like on disk.</summary>
    /// <param name="capability">The capability.</param>
    /// <returns>Present, absent as a whole, or a partial installation.</returns>
    public static async Task<CapabilityState> StateOfAsync(SuiteCapability capability) => capability switch
    {
        SuiteCapability.PublishedSlice => PublishedSlice.IsPresent
            ? CapabilityState.Present
            : PublishedSlice.IsAbsentAsAWhole ? CapabilityState.AbsentAsAWhole : CapabilityState.Partial,

        SuiteCapability.RepositoryPayload => RepositoryPayload.IsPresent
            ? CapabilityState.Present
            : RepositoryPayload.IsAbsentAsAWhole ? CapabilityState.AbsentAsAWhole : CapabilityState.Partial,

        // A revision directory with no executable in it is a half-finished
        // download or a half-deleted tree, never a clean machine -- the same
        // distinction the publish and the payload already draw, added 2026-08-16
        // when the two ungated tests moved in here and brought it with them.
        SuiteCapability.ProvisionedChromium => File.Exists(BrowserAiPaths.ExpectedChromiumExecutable)
            ? CapabilityState.Present
            : Directory.Exists(BrowserAiPaths.ChromiumDirectory) ? CapabilityState.Partial : CapabilityState.AbsentAsAWhole,

        SuiteCapability.ProvisionedFirefox => File.Exists(BrowserAiPaths.FirefoxExecutable)
            ? CapabilityState.Present
            : Directory.Exists(BrowserAiPaths.FirefoxDirectory) ? CapabilityState.Partial : CapabilityState.AbsentAsAWhole,

        // No Partial state exists for this one: an executable is either on the
        // search path or it is not, and there is no half-installed shape a
        // directory could be in that would mean anything.
        //
        // AND A THIRD ANSWER SINCE 2026-12-21, the build's choice, for his review:
        // Unknown, when RegisterAI was asked and no answer could be read, which fails
        // every test that needs the client and the run itself. See FindClientsAsync.
        SuiteCapability.ClientCommandLine => (await ClientsRegisterAiFinds.Value).Claude.State,

        // Same reasoning as the line above, and the same absence of a Partial
        // state: the product's own four-place discovery either answers with a
        // path or it does not.
        SuiteCapability.CodexCommandLine => (await ClientsRegisterAiFinds.Value).Codex.State,

        // No Partial state for this one either. An installer packed under
        // another id is not a half-installed capability -- it is somebody else's
        // artefact wearing the same file name, and the answer to both is the
        // same command.
        // ⚠️ AND THE LOCK, since Q291 a: an installer the suite may run, in a run that
        // does not hold .work\installer.lock, is an installer it may NOT run, because
        // another holder may be installing the same test id this instant.
        //
        // ⚠️ AND THE PACK HAS TO BE THIS RUN'S BUILD, since Q287 a: an installer
        // packed from last month's publish runs last month's hooks, which is what
        // the real-installer arms did until the gate began packing one per run. A
        // pack that is not byte for byte the published slices is the same absence
        // as no pack, and is answered by the same command.
        SuiteCapability.ReleaseInstaller => await ReleaseLayout.HasCurrentInstallerAsync()
            && await ReleaseLayout.TestPackMismatchAsync() is null
            && InstallerLock.IsHeldForThisRun
            ? CapabilityState.Present
            : CapabilityState.AbsentAsAWhole,

        // No Partial state here either, for the same reason and one more: git
        // either answers "this is a work tree" or it does not, and the two ways
        // of not answering -- no git on PATH, and a directory that is not a
        // repository -- are the same absence to every caller. A `.git` present
        // and unreadable would be a third thing, and it is not distinguished
        // here because nothing could act on the distinction.
        SuiteCapability.Git => await GitOracle.IsAvailableAsync()
            ? CapabilityState.Present
            : CapabilityState.AbsentAsAWhole,

        // No Partial state either: the top of the directory holds a shipping pack's full
        // package or it does not, and the test pack's directory below it is not one.
        SuiteCapability.ShippingRelease => ShippingRelease() is not null
            ? CapabilityState.Present
            : CapabilityState.AbsentAsAWhole,

        _ => PackagedRelease() is not null ? CapabilityState.Present : CapabilityState.AbsentAsAWhole,
    };

    /// <summary>
    /// The packed release this run can read, or <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Deliberately not a search of <c>.work/</c>.</b> Only the release
    /// script's own output directory counts, because a package left behind by an
    /// older run predates whatever is being asserted about it -- and a stale
    /// artefact that satisfies a notice check is the same shape of false green
    /// as the degraded run.
    /// </para>
    /// <para>
    /// ⚠️ <b>The name is composed from the pack id and not typed --
    /// 2026-09-15, and the literal it replaced had just gone stale.</b> The id
    /// became <c>BrowserAI.app</c> that day (it is what Velopack derives the
    /// install directory from), so <c>vpk</c> now writes
    /// <c>BrowserAI.app-&lt;version&gt;-full.nupkg</c> and the old
    /// <c>BrowserAI-*-full.nupkg</c> pattern would have matched **only packages
    /// from the previous layout** -- present on a machine that had packed one
    /// before, absent on every machine that packs one after. That is the stale
    /// artefact this remark already warned about, arriving through the file name
    /// instead of through the directory.
    /// </para>
    /// </remarks>
    /// <returns>The newest full package, or <see langword="null"/>.</returns>
    public static string? PackagedRelease()
    {
        if (Environment.GetEnvironmentVariable(ReleasePackageVariable) is { Length: > 0 } named)
        {
            return File.Exists(named) ? named : null;
        }

        var releases = new DirectoryInfo(ReleaseLayout.Directory);

        return releases.Exists
            ? releases.EnumerateFiles($"{ReleaseLayout.PackId}-*-full.nupkg", SearchOption.AllDirectories)
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .FirstOrDefault()?.FullName
            : null;
    }

    /// <summary>
    /// The newest shipping full package at the top of the release directory, or
    /// <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// <b>The top only</b>: the suite's test pack and its twin live under
    /// <c>test-pack\</c>, and the twin is a full package under the shipping id, which is
    /// what let <see cref="SuiteCapability.PackagedRelease"/> stand in for a shipping pack
    /// it was not.
    /// </remarks>
    /// <returns>The package's path, or <see langword="null"/>.</returns>
    public static string? ShippingRelease()
    {
        var releases = new DirectoryInfo(ReleaseLayout.Directory);

        return releases.Exists
            ? releases.EnumerateFiles($"{ReleaseLayout.PackId}-*-full.nupkg", SearchOption.TopDirectoryOnly)
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .FirstOrDefault()?.FullName
            : null;
    }

    private static async Task RequireAsync(SuiteCapability capability, string test)
    {
        var state = await StateOfAsync(capability);

        switch (Decide(state, IsReleaseRun))
        {
            case CapabilityVerdict.Proceed:
                return;

            case CapabilityVerdict.Fail:
                await RefuseAPartialInstallationAsync(capability, state);
                Record(capability, test);
                throw new InvalidOperationException(state is CapabilityState.Unknown ? await CouldNotTellAsync(capability) : await RefusalForAsync(capability));

            default:
                Record(capability, test);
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

    // Since 2026-12-21, the build's choice, for his review: what a test that needs a
    // capability nobody could tell the state of fails with.
    private static async Task<string> CouldNotTellAsync(SuiteCapability capability) =>
        $"{Capitalised(Title(capability))}: {await WitnessForAsync(capability)}. This run could not tell whether it is installed, so this test fails in every run, release or not: a skip would have said that it is not installed, which nobody established.";

    private static void Record(SuiteCapability capability, string test) =>
        Degradations.GetOrAdd(capability, _ => new ConcurrentDictionary<string, byte>(StringComparer.Ordinal))[NameOf(test)] = 0;

    /// <summary>
    /// The running test's own name, falling back to the calling member.
    /// </summary>
    /// <remarks>
    /// <b>[CallerMemberName] alone names the wrong thing when a guard sits in a
    /// helper.</b> Measured 2026-08-16 on the first degraded run after this gate
    /// landed: the block reported a skipped test called <c>RunAsync</c>, which is
    /// a private method of <c>StraySweepTests</c> and not a test at all -- and a
    /// coverage block that names something a reader cannot find is the same
    /// defect it exists to fix, one level down.
    /// </remarks>
    /// <param name="fallback">The caller the compiler filled in.</param>
    /// <returns>The test's name.</returns>
    private static string NameOf(string fallback) =>
        TestContext.Current?.Metadata.TestName is { Length: > 0 } name ? name : fallback;

    // The texts polish, 2026-10-10, page #242 (previously opened in lower case, with the
    // shipping release's path standing alone as a sentence, and "so it is a failure rather
    // than a skip").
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

    private static async Task<string> WitnessForAsync(SuiteCapability capability) => capability switch
    {
        SuiteCapability.PublishedSlice => PublishedSlice.Executable,
        SuiteCapability.RepositoryPayload => Path.Combine(RepositoryPayload.Layout.Root, "payload.json"),
        SuiteCapability.ProvisionedChromium => BrowserAiPaths.ExpectedChromiumExecutable,
        SuiteCapability.ProvisionedFirefox => BrowserAiPaths.FirefoxExecutable,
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

    /// <summary>Claude Code's program.</summary>
    private const string ClaudeProgram = "claude.exe";

    /// <summary>Codex's program.</summary>
    private const string CodexProgram = "codex.exe";

    /// <summary>What the coverage block and a refusal say of a client.</summary>
    /// <param name="program">The client's program, by its file name.</param>
    /// <param name="answer">What RegisterAI said of it.</param>
    /// <returns>The witness.</returns>
    private static string WitnessOf(string program, ClientAnswer answer) => answer switch
    {
        { Path: { } path } => answer.Why.Length is 0 ? path : $"{path} ({answer.Why})",
        { Told: true } => $"{program}, not found: {answer.Why}",
        _ => $"{program}, could not tell: {answer.Why}",
    };

    private static string RemedyFor(SuiteCapability capability) => capability switch
    {
        SuiteCapability.PublishedSlice => $"Run: {PublishedSlice.PublishCommand}",
        SuiteCapability.RepositoryPayload => "Run: pwsh -File build/Build-Payload.ps1",
        SuiteCapability.ProvisionedChromium => "Provision it: BrowserAI downloads it on first use, or run the suite once with a payload present.",
        SuiteCapability.ProvisionedFirefox => "Provision it: BrowserAI downloads it on first use of a Firefox session.",
        SuiteCapability.ClientCommandLine => $"Install the MCP client, so that '{ClaudeProgram}' is on PATH. Nothing is written to it: the real-client arms point it at a scratch configuration directory.",
        SuiteCapability.CodexCommandLine => "Install the Codex CLI. Nothing is written to it: the real-client arms force CODEX_HOME at a scratch directory and never read the user's own.",
        SuiteCapability.ReleaseInstaller => $"Publish both slices, then run: pwsh -File build/New-Release.ps1 -TestPackOnly, which every gate driver does; or set {ReleaseLayout.FeedVariable} to a directory one has packed into. Nothing is installed by the suite outside a scratch directory: the arm that uses it passes --installto and a scratch data root, and uninstalls what it installed.",
        SuiteCapability.Git => "Install git and run the suite from a checkout rather than from an export. Nothing is written: the only command asked for is 'git ls-files'.",
        SuiteCapability.ShippingRelease => $"Run: pwsh -File build/New-Release.ps1, which packs into that directory, or copy the main checkout's Releases folder in; the gate's test pack and its twin are not a shipping pack. Or set {ReleaseLayout.FeedVariable} to a directory one was packed into.",
        _ => $"Run: pwsh -File build/New-Release.ps1, or set {ReleasePackageVariable} to a packed .nupkg.",
    };
}

/// <summary>What a capability's artefacts look like on disk.</summary>
internal enum CapabilityState
{
    /// <summary>Everything the capability needs is there.</summary>
    Present,

    /// <summary>Nothing is there, which is what a clean clone looks like.</summary>
    AbsentAsAWhole,

    /// <summary>The directory is there and what must be inside it is not.</summary>
    Partial,

    /// <summary>
    /// The run asked and got no answer, so it cannot say whether the capability is there.
    /// Only the two client capabilities can be in it: RegisterAI is asked for them.
    /// </summary>
    Unknown,
}

/// <summary>What RegisterAI's status said of one client.</summary>
/// <param name="Path">The executable RegisterAI would run, when it found one.</param>
/// <param name="Why">
/// What the witness says beside it: RegisterAI's own sentence when it found none, why no
/// answer could be read when there was none, and how the answer was had when it took a
/// second ask; empty when one ask found the client.
/// </param>
/// <param name="Told">Whether there was an answer for this client at all.</param>
internal sealed record ClientAnswer(string? Path, string Why, bool Told)
{
    /// <summary>The capability's state: found, absent, or not known.</summary>
    public CapabilityState State =>
        Path is not null ? CapabilityState.Present : Told ? CapabilityState.AbsentAsAWhole : CapabilityState.Unknown;
}

/// <summary>Both clients, as one status of RegisterAI's answered for them.</summary>
/// <param name="Claude">What it said of Claude Code.</param>
/// <param name="Codex">What it said of Codex.</param>
internal sealed record ClientsFound(ClientAnswer Claude, ClientAnswer Codex);

/// <summary>What a guard must do about a capability.</summary>
internal enum CapabilityVerdict
{
    /// <summary>Run the test.</summary>
    Proceed,

    /// <summary>Report the test as skipped, naming what is missing.</summary>
    Skip,

    /// <summary>Fail the test.</summary>
    Fail,
}
