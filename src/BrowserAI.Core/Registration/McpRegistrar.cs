// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Registration;

/// <summary>Which lifecycle event is asking, and therefore what it may do.</summary>
/// <remarks>
/// <b>The three differ in exactly one judgement: whose answer wins when an entry
/// is already there.</b> Getting that wrong in either direction is a real cost --
/// re-pointing always would silently discard a user's own edits on every update,
/// and never re-pointing would leave a stale path after a
/// <c>Setup.exe --installto</c> somewhere else, which is a product that cannot be
/// launched at all.
/// </remarks>
internal enum RegistrationIntent
{
    /// <summary>
    /// A fresh install. <b>An entry of ours is made to name this install's server</b>,
    /// and an entry of ours that already does is left as it is.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Corrected 2026-10-03 (previously "<b>This install wins:</b> any existing
    /// entry is replaced, because the path just changed and the newest install is the
    /// authority on where BrowserAI now is")</b>, by the maintainer's decision Q347,
    /// verbatim <i>"Q347 a"</i>: replacing an entry that already names this server
    /// also dropped any argument a person had added to it, and RegisterAI's register
    /// leaves such an entry alone unless <c>--replace</c> asks. An entry of ours naming
    /// anything else is still re-pointed, and since 2026-09-16 a foreign one is refused.
    /// </remarks>
    Install,

    /// <summary>
    /// An update in place. <b>An existing entry of ours wins unless it names a
    /// file that is not there.</b>
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Corrected 2026-09-15 (previously "<c>current\</c> is replaced
    /// wholesale but its path does not move, so there is nothing to correct ...
    /// Only an <i>absent</i> entry is written, which self-heals a registration
    /// somebody removed").</b> The premise stopped being true the day the server
    /// was renamed: the path inside <c>current\</c> <i>can</i> move now, and
    /// every registration written before that day names a file the update
    /// deleted. The half that survives is the reason -- a user who added
    /// arguments or environment variables to their own registration must not
    /// have them deleted by a background update -- so an entry of ours that still
    /// resolves is left exactly as it is, and only one that resolves to nothing
    /// is re-pointed. A <c>browserai</c> entry outside our install root is
    /// somebody else's and is reported, not touched.
    /// </remarks>
    Update,

    /// <summary>An uninstall. The entry goes, and its absence is not a failure.</summary>
    Uninstall,

    /// <summary>
    /// A start of the background program: each app's entry is made to follow BrowserAI's
    /// settings, and nothing that already does is written (229, 2026-12-15).
    /// </summary>
    Start,

    /// <summary>
    /// A person changed a setting on the page: the entries are made to follow it, the same way
    /// a start does, and an approval that did not take before is tried again.
    /// </summary>
    Settings,
}

/// <summary>What one registration pass concluded.</summary>
internal enum RegistrationStatus
{
    /// <summary>The entry was written.</summary>
    Registered,

    /// <summary>An entry was already there and was deliberately left alone.</summary>
    AlreadyRegistered,

    /// <summary>
    /// An entry of ours was kept, and one of its settings was written and reads back: since
    /// RegisterAI 0.4.0, its approval (231 b and 232 b, 2026-12-21).
    /// </summary>
    Updated,

    /// <summary>The entry was removed.</summary>
    Unregistered,

    /// <summary>There was no entry to remove, which is an ordinary outcome.</summary>
    NothingToUnregister,

    /// <summary>
    /// The app is not on this machine, so there is nothing to register
    /// with. Ordinary, and logged, not failed.
    /// </summary>
    ClientNotFound,

    /// <summary>
    /// BrowserAI refused to register the path it was asked about -- the execution
    /// stub, or anything else outside <c>current\</c>.
    /// </summary>
    Refused,

    /// <summary>The app was there, and the change was not made.</summary>
    Failed,
}

/// <summary>What a pass did for one app, in the form the record file stores.</summary>
/// <param name="Status">The conclusion.</param>
/// <param name="Detail">
/// BrowserAI's own account of it for the log and the record, carrying what RegisterAI and the app
/// said and the line to run by hand when the pass failed and RegisterAI gave one.
/// </param>
/// <param name="ClientPath">The app's executable, when one was found.</param>
/// <param name="Command">The path that was, or would have been, registered.</param>
/// <param name="ToolApproval">
/// What the entry reads about its approval afterwards, as RegisterAI reported it
/// (<see cref="ToolEntry.ToolApproval"/>), or <see langword="null"/>. Added 2026-12-21.
/// </param>
/// <param name="Advice">What RegisterAI advised about the run, or <see langword="null"/> for nothing. Added 2026-12-21.</param>
/// <param name="Error">
/// Why the app is not as asked, in RegisterAI's words, or <see langword="null"/>: also beside a
/// change that was made, where its approval was not. An app that was not found has none, because
/// that is no problem as long as another app was. Added 2026-12-26.
/// </param>
/// <param name="Manual">RegisterAI's line that makes a change that failed by hand, or <see langword="null"/>: nothing failed, the app has no command for it, or the line would do more than was asked, or nothing. Added 2026-12-26.</param>
internal sealed record RegistrationReport(
    RegistrationStatus Status,
    string Detail,
    string? ClientPath,
    string? Command,
    string? ToolApproval = null,
    IReadOnlyList<ToolAdvice>? Advice = null,
    string? Error = null,
    string? Manual = null)
{
    /// <summary>
    /// Whether the pass left the app in the state it was asked for.
    /// </summary>
    /// <remarks>
    /// <see cref="RegistrationStatus.ClientNotFound"/> counts: a machine without an app is
    /// correctly configured for the app it does not have. <i>Corrected 2026-12-26 (previously
    /// every other status but <see cref="RegistrationStatus.Failed"/> and
    /// <see cref="RegistrationStatus.Refused"/> counted)</i>: an entry that was written and whose
    /// approval was not carries an <see cref="Error"/>, and is not what was asked for.
    /// </remarks>
    public bool IsWhatWasAskedFor => Status is not (RegistrationStatus.Failed or RegistrationStatus.Refused) && Error is null;

    /// <summary>
    /// What RegisterAI advised, for a person to read as it is: without the advice about when the
    /// change is seen, which the page says in words of its own, and without what
    /// <see cref="Error"/> says already. Added 2026-12-26, for RegisterAI 1.0.0.
    /// </summary>
    public IEnumerable<ToolAdvice> AdviceToShow =>
        AdviceBesideTheError.Where(static item => item.Code is not AdviceCodes.RestartSession && item.Text.Length > 0);

    /// <summary>
    /// What RegisterAI advised that <see cref="Error"/> does not say already: a setting that failed is
    /// in both, in the same words. What the record holds. Added 2026-12-27.
    /// </summary>
    public IEnumerable<ToolAdvice> AdviceBesideTheError =>
        (Advice ?? []).Where(item => item.Text.Length is 0 || Error?.Contains(item.Text, StringComparison.Ordinal) is not true);

    /// <summary>
    /// Whether the app sees the change only in a conversation started after it, as RegisterAI
    /// says. <i>Corrected 2026-12-26 (previously always for an entry written or removed)</i>: which
    /// change an app sees, and when, is RegisterAI's to know.
    /// </summary>
    public bool NeedsANewConversation => Advice?.Any(static item => item.Code is AdviceCodes.RestartSession) is true;
}

/// <summary>What one pass over the apps concluded.</summary>
/// <param name="Clients">One per app RegisterAI answered about, in its order.</param>
/// <param name="Problem">
/// Why the pass, or part of it, says nothing about any app: RegisterAI gave no answer, this build
/// may not be registered, or the time ran out. <see langword="null"/> when every app was answered.
/// </param>
/// <param name="ChangedNothing">
/// Whether there is nothing to say, by RegisterAI's own rule for a silent start: exit code 0 or 5,
/// every action <c>none</c>, <c>excepted</c> or <c>harness-not-found</c>, and no entry with the action
/// <c>none</c> left <c>ours-stale</c>.
/// </param>
/// <param name="Stopped">Whether nothing was changed because the caller said stop, which <paramref name="Problem"/> then words.</param>
/// <param name="Removals">
/// Per app a register was told to leave out, by id, whether an <c>unregister</c> is still to be made
/// there, or <see langword="null"/> where the pass says nothing of it: one is where RegisterAI read
/// an entry of ours or could not read, and where the switch has just gone off or the last one was
/// not finished (<see cref="RegistrationSettings.ToTakeOut"/>), unless another program's entry is
/// there. Added 2026-12-27.
/// </param>
/// <remarks>
/// ⚠️ <b>An empty list is not a success.</b> BrowserAI knows no app by itself since 2026-12-26, so a
/// RegisterAI that gave no answer leaves nothing to report per app, and <paramref name="Problem"/>
/// is the only thing that tells such a pass from one in which everything is well.
/// </remarks>
internal sealed record RegistrationPass(IReadOnlyList<ClientRegistration> Clients, string? Problem, bool ChangedNothing, bool Stopped = false, IReadOnlyDictionary<string, bool>? Removals = null)
{
    /// <summary>Whether every app is as asked, and every app was answered about.</summary>
    public bool IsWhatWasAskedFor => IsAsAsked(Clients, Problem);

    /// <summary>Whether RegisterAI answered and found none of the apps it knows: its exit code 5.</summary>
    public bool FoundNoApp => Problem is null && Clients.Count > 0 && Clients.All(static client => client.Report.Status is RegistrationStatus.ClientNotFound);

    /// <summary>The one reduction over the apps, for a pass, a hook and the record alike.</summary>
    /// <param name="clients">What was concluded per app.</param>
    /// <param name="problem">Why there is nothing about any app, or <see langword="null"/>.</param>
    /// <returns>Whether everything is as asked.</returns>
    public static bool IsAsAsked(IReadOnlyList<ClientRegistration> clients, string? problem) =>
        problem is null && clients.All(static client => client.Report.IsWhatWasAskedFor);

    /// <summary>A pass that could say nothing about any app.</summary>
    /// <param name="problem">Why.</param>
    /// <returns>The pass.</returns>
    public static RegistrationPass NotDone(string problem) => new([], problem, ChangedNothing: false);

    /// <summary>A pass that changed nothing because the caller said stop.</summary>
    /// <param name="why">Why it did.</param>
    /// <returns>The pass.</returns>
    public static RegistrationPass StoppedBy(string why) => new([], why, ChangedNothing: true, Stopped: true);
}

/// <summary>
/// What one run of RegisterAI may take: the <c>--timeout</c> it is handed, which bounds
/// every client call of the run, and how long BrowserAI waits for it, the drain of its
/// output included.
/// </summary>
/// <param name="Timeout">RegisterAI's own budget for the run.</param>
/// <param name="Wait">How long BrowserAI waits for the run before it stops RegisterAI.</param>
/// <remarks>
/// <b>One per caller since 2026-11-18, the maintainer's 174, in his words verbatim:</b>
/// <i>"174 rec - also explain to me why velopack even has this limit and cehck if we cannot
/// disable or increase that limit"</i>. Until then every run had 12 s and a 14 s wait,
/// sized against the update hook's 15 s, which the update hook no longer spends on
/// registration at all. Each budget is sized against what bounds its caller: Velopack's
/// limit for a hook, and RegisterAI's own default where nothing outside BrowserAI does.
/// </remarks>
internal sealed record RegistrationBudget(TimeSpan Timeout, TimeSpan Wait)
{
    /// <summary>Where nothing outside BrowserAI limits the wait: the page, the status read and the pass every start of the background runs.</summary>
    /// <remarks><i>Corrected 2026-12-21 (previously "and the background's pass after an update"), the maintainer's 229.</i></remarks>
    public static RegistrationBudget Unbounded { get; } = new(ProcessBounds.RegisterAiTimeout, ProcessBounds.RegisterAiBudget);

    /// <summary>The install hook, inside Velopack's 30 s with the sign-in task after it.</summary>
    public static RegistrationBudget Install { get; } = new(ProcessBounds.RegisterAiInstallTimeout, ProcessBounds.RegisterAiInstallBudget);

    /// <summary>The least the uninstall hook gives a run: what is left once the background's stop has taken its whole bound.</summary>
    public static RegistrationBudget Uninstall { get; } = new(ProcessBounds.RegisterAiUninstallTimeout, ProcessBounds.RegisterAiUninstallBudget);

    /// <summary>
    /// The longest the install hook waits for another pass (<see cref="RegistrationPassLock"/>):
    /// what is left of its own wait once the least a run is given has been set aside.
    /// </summary>
    /// <remarks>
    /// <b>Taken out of the run's budget and never added to it</b>, so the hook's longest path is
    /// the same with a wait as without one, and inside Velopack's 30 s.
    /// </remarks>
    public static TimeSpan InstallPassWait => Install.Wait - Uninstall.Wait;

    /// <summary>What the install hook gives a run after it waited for another pass.</summary>
    /// <param name="waited">How long it waited; zero when it met none.</param>
    /// <returns>The budget: <see cref="Install"/> less the wait, never less than <see cref="Uninstall"/>.</returns>
    public static RegistrationBudget ForInstallAfter(TimeSpan waited)
    {
        var left = Install.Wait - waited;

        if (left >= Install.Wait)
        {
            return Install;
        }

        if (left <= Uninstall.Wait)
        {
            return Uninstall;
        }

        return new(TimeSpan.FromSeconds(Math.Floor((left - (Install.Wait - Install.Timeout)).TotalSeconds)), left);
    }

    /// <summary>What is left of this budget for another run, once the runs before it took <paramref name="spent"/>.</summary>
    /// <param name="spent">How long they took.</param>
    /// <returns>
    /// The rest, RegisterAI's own <c>--timeout</c> kept the same whole seconds short of the wait as
    /// in this budget, or <see langword="null"/> when not one whole second of it is left.
    /// </returns>
    /// <remarks>
    /// <b>Added 2026-12-26</b>, for the install hook where a person switched an app off: two or three
    /// runs share the one budget that keeps the hook inside Velopack's 30 s, so what is left is never
    /// rounded up (<see cref="RegistrationRuns"/>).
    /// </remarks>
    public RegistrationBudget? After(TimeSpan spent)
    {
        var left = Wait - spent;
        var timeout = TimeSpan.FromSeconds(Math.Floor((left - (Wait - Timeout)).TotalSeconds));

        return timeout > TimeSpan.Zero ? new(timeout, left) : null;
    }

    /// <summary>
    /// The longest the update hook waits for another pass once it has run for
    /// <paramref name="elapsed"/>: what is left of Velopack's 15 s after the sign-in task's call
    /// and <see cref="ProcessBounds.HookMargin"/>. It registers nothing, so it sets no run aside.
    /// </summary>
    /// <param name="elapsed">How long the hook has run.</param>
    /// <returns>The wait, never less than nothing.</returns>
    public static TimeSpan UpdatePassWaitAfter(TimeSpan elapsed)
    {
        var left = ProcessBounds.VelopackUpdateHookLimit - elapsed - ProcessBounds.ScheduledTasksCallBound - ProcessBounds.HookMargin;

        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>
    /// The longest the uninstall hook waits for another pass once it has run for
    /// <paramref name="elapsed"/>: what is left of Velopack's 60 s after the least a run is
    /// given, the sign-in task's removal and <see cref="ProcessBounds.HookMargin"/>.
    /// </summary>
    /// <param name="elapsed">How long the hook has run, the background's stop included.</param>
    /// <returns>The wait, which is zero once the stop has taken its whole bound.</returns>
    public static TimeSpan UninstallPassWaitAfter(TimeSpan elapsed)
    {
        var left = ProcessBounds.VelopackUninstallHookLimit - elapsed - ProcessBounds.ScheduledTasksCallBound - ProcessBounds.HookMargin - Uninstall.Wait;

        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>
    /// What the uninstall hook gives a run once the background's stop has taken
    /// <paramref name="elapsed"/> of Velopack's 60 s: what is left after the sign-in task's
    /// removal and <see cref="ProcessBounds.HookMargin"/>, never less than
    /// <see cref="Uninstall"/> and never more than <see cref="Unbounded"/>.
    /// </summary>
    /// <param name="elapsed">How long the hook has run when the registration starts, a wait for another pass included.</param>
    /// <returns>The budget.</returns>
    /// <remarks>
    /// <b>By the time left, the way the drain is since the same day</b>: the stop takes
    /// nothing when no background runs and up to <see cref="ProcessBounds.BackgroundStopBound"/>
    /// when one is slow to close its sessions, so a fixed budget would have to be the
    /// least one in every uninstall. RegisterAI's own <c>--timeout</c> is kept the same
    /// whole seconds short of the wait that <see cref="Unbounded"/> keeps it, for it to
    /// stop its clients and answer.
    /// </remarks>
    public static RegistrationBudget ForUninstallAfter(TimeSpan elapsed)
    {
        var left = ProcessBounds.VelopackUninstallHookLimit - elapsed - ProcessBounds.ScheduledTasksCallBound - ProcessBounds.HookMargin;

        if (left >= Unbounded.Wait)
        {
            return Unbounded;
        }

        if (left <= Uninstall.Wait)
        {
            return Uninstall;
        }

        return new(TimeSpan.FromSeconds(Math.Floor((left - (Unbounded.Wait - Unbounded.Timeout)).TotalSeconds)), left);
    }
}

/// <summary>
/// The registrar over RegisterAI: when to register and what to say about it are
/// BrowserAI's, and the registering is RegisterAI's.
/// </summary>
/// <remarks>
/// <para>
/// <b>Q332, decided 2026-10-01 by the maintainer, verbatim: <i>"Go for only the small
/// command line program."</i></b> RegisterAI finds each app, reads its entry, decides whether
/// it is this install's own, writes or removes it the way that app takes it,
/// reads the entry back, and writes one JSON document saying so. What stays here is
/// what makes it BrowserAI's: which executable may be registered
/// (<see cref="RegistrationTarget"/>), the install root that makes an entry ours, the
/// command every app is given, the sentences a person reads and the record on disk.
/// </para>
/// <para>
/// ⚠️ <b>No app is named, and BrowserAI knows none.</b> The maintainer's words of 2026-12-26,
/// verbatim: <i>"I'd rather have outlookai and browserai not specify any speccific harness and just
/// call registerai. Registerai then registers everything it supports and reports it if there is any
/// issue."</i> One run covers every app RegisterAI knows, and what is said per app is said with the
/// name RegisterAI answered with. Only <see cref="RegistrationRuns"/>, for an app a person switched
/// off, and a click on one app's own button name an app, with an id out of such an answer. <i>Corrected 2026-12-26 (previously "One run
/// per hook, both clients in it.")</i>
/// </para>
/// <para>
/// <b>Bounded as a whole.</b> RegisterAI is given <see cref="ToolTimeout"/> for the run, which
/// bounds every app together. ⚠️ <i>Since 2026-11-18, the maintainer's 174</i>: a caller passes its
/// own <see cref="RegistrationBudget"/>, a hook one sized against Velopack's limit for it,
/// and the update hook runs no pass at all: every start of the background makes the entries
/// follow the settings with RegisterAI's own budget (<see cref="SettingsRegistration"/>). <i>Corrected
/// 2026-12-21 (previously "(<c>AfterUpdateRegistration</c>)"), when that pass replaced the one
/// the first start after an update ran.</i> No limit on an app's own start or call is asked for: the
/// maintainer's 15 of 2026-12-26, "no specific timeouts".
/// </para>
/// <para>
/// ⚠️ <b>One behaviour changed with the switch, by the maintainer's decision Q347,
/// verbatim: <i>"Q347 a"</i>.</b> An install over an entry of ours that already names
/// this server leaves it as it is, arguments a person added included; until
/// 2026-10-03 an install removed and re-added it. The page's <i>Set up again</i>
/// is the explicit rewrite, and passes <c>--replace</c>. <b>An update needs none</b>: a register keeps
/// an entry whose arguments differ from the call's and says so in an advice, and every entry since
/// 2.0.0 is written with the arguments of today, <c>--mcp</c> and, for an install with a data root of
/// its own, <c>--data-root</c>, read on 2026-12-26 at the tag <c>v2.0.0</c>. A version that changes
/// them passes <c>--replace</c> at its first start, or its entries stay as they were.
/// </para>
/// </remarks>
internal static class McpRegistrar
{
    /// <summary>The name every app is given, and the prefix of every tool the model sees.</summary>
    public const string ServerName = "browserai";

    /// <summary>
    /// The budget RegisterAI is given for one run, as <c>--timeout</c>: every app,
    /// every read and every write.
    /// </summary>
    /// <remarks>
    /// <i>Corrected 2026-11-18 (previously "Sized against the tightest hook,
    /// <c>--veloapp-updated</c>'s fifteen seconds, and not against the measurement: a pass
    /// took 1 to 2 s in the 2026-10-01 survey")</i>, the maintainer's 174: this is the
    /// budget where nothing outside BrowserAI limits the wait, RegisterAI's own default;
    /// each hook passes its own <see cref="RegistrationBudget"/>, and the update hook no
    /// longer registers.
    /// </remarks>
    public static TimeSpan ToolTimeout { get; } = ProcessBounds.RegisterAiTimeout;

    /// <summary>How long BrowserAI waits for that run: the tool's own budget and a margin to stop its clients.</summary>
    public static TimeSpan ToolBudget { get; } = ProcessBounds.RegisterAiBudget;

    /// <summary>Runs RegisterAI once, for every app it knows or for the ones named.</summary>
    /// <param name="apps">
    /// The ids of the apps to name, out of an answer of RegisterAI's, or <see langword="null"/> to
    /// name none, which is every app it knows. ⚠️ An empty list is no run at all, and never every app.
    /// </param>
    /// <param name="intent">Which lifecycle event or click is asking.</param>
    /// <param name="imagePath">This process's own image, which decides the command.</param>
    /// <param name="tool">RegisterAI.</param>
    /// <param name="logger">Where the pass reports.</param>
    /// <param name="replace">Whether an entry of ours that already matches is rewritten.</param>
    /// <param name="commandArguments">The arguments the command is registered with, or <see langword="null"/> for the target's own, <c>--mcp</c>.</param>
    /// <param name="budget">What the run may take, or <see langword="null"/> for <see cref="RegistrationBudget.Unbounded"/>.</param>
    /// <param name="toolApproval">
    /// The word a register hands RegisterAI as <c>--tool-approval</c>
    /// (<see cref="RegistrationSettings.ApprovalWord"/>), or <see langword="null"/>
    /// to leave it out (231 b and 232 b). An unregister never carries it: RegisterAI takes the
    /// approval it wrote out with the entry.
    /// </param>
    /// <param name="leftOut">
    /// The ids of the apps a register leaves out, each one RegisterAI knows, or <see langword="null"/>
    /// for none; never beside <paramref name="apps"/>. An unregister never carries it: RegisterAI
    /// refuses the option there. Added 2026-12-27.
    /// </param>
    /// <param name="toTakeOut">
    /// Of those left out, the ones an <c>unregister</c> is to be made in whatever is read there
    /// (<see cref="RegistrationSettings.ToTakeOut"/>), or <see langword="null"/> for none. RegisterAI
    /// is not told. Added 2026-12-27.
    /// </param>
    /// <returns>What the run concluded. Never <see langword="null"/>, never throws.</returns>
    public static async Task<RegistrationPass> ApplyAsync(
        IReadOnlyList<string>? apps,
        RegistrationIntent intent,
        string? imagePath,
        IRegisterAi tool,
        ILogger logger,
        bool replace = false,
        IReadOnlyList<string>? commandArguments = null,
        RegistrationBudget? budget = null,
        string? toolApproval = null,
        IReadOnlyList<string>? leftOut = null,
        IReadOnlySet<string>? toTakeOut = null)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(logger);

        var limit = budget ?? RegistrationBudget.Unbounded;
        var removing = intent is RegistrationIntent.Uninstall;

        // ⚠️ Without a name RegisterAI takes every app, so a list with nothing in it must never
        // reach it: that would set up what a person switched off.
        if (apps is { Count: 0 })
        {
            return new RegistrationPass([], null, ChangedNothing: true);
        }

        try
        {
            var resolution = await RegistrationTarget.ResolveAsync(imagePath).ConfigureAwait(false);

            if (resolution.Target is not { } target)
            {
                RegistrationLog.Refused(logger, resolution.Refusal);
                return RegistrationPass.NotDone(resolution.Refusal);
            }

            var verb = removing ? "unregister" : "register";
            var run = await tool.RunAsync(
                Arguments(verb, apps, target.InstallRoot, replace, target.Command, commandArguments ?? target.Arguments, limit.Timeout, removing ? null : toolApproval, removing ? null : leftOut),
                limit.Wait).ConfigureAwait(false);

            if (!ToolDocuments.TryRead(run, out var document, out var problem))
            {
                return Unanswered(tool, problem, intent, removing, logger);
            }

            // Exit code 1 with a reason for the whole run and no result is a run that did nothing.
            if (document!.Results.Count is 0)
            {
                return Unanswered(tool, document.Error is { Length: > 0 } error ? $"it said {error.TrimEnd('.')}" : "its answer named no app", intent, removing, logger);
            }

            var quiet = ChangedNothing(document);

            // An unregister that names its apps is for apps a person switched off: an uninstall names none.
            var switchedOff = removing && apps is not null;

            return new RegistrationPass(
                [.. document.Results.Select(result => new ClientRegistration(result.App.Key, result.App.DisplayName, ReportOn(result, removing, switchedOff, isToTakeOut(result), target.Command, quiet && !switchedOff ? NullLogger.Instance : logger)))],
                Problem: null,
                quiet,
                Removals: removing ? null : document.Results.Where(static result => result.Action is LeftOutAction).ToDictionary(static result => result.App.Key, isToTakeOut, StringComparer.Ordinal));
        }
#pragma warning disable CA1031 // The hook boundary. A registration failure is a log line, a record on disk and an install that still succeeds, never an exception into the installer.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            RegistrationLog.PassFailed(logger, failure);

            return RegistrationPass.NotDone(NotDone($"The registration pass failed: {failure.Message.TrimEnd('.')}.", removing));
        }

        // RegisterAI refuses another program's entry and writes nothing beside it, an approval included.
        bool isToTakeOut(ToolResult result) =>
            result.Action is LeftOutAction
            && (result.After.State is "ours" or "ours-stale" or "unreadable"
                || (result.After.State is not "foreign" && toTakeOut?.Contains(result.App.Key) is true));
    }

    /// <summary>The command line one run is given.</summary>
    /// <param name="verb">status, register or unregister.</param>
    /// <param name="apps">The ids of the apps to name, or <see langword="null"/> to name none, which is every app RegisterAI knows.</param>
    /// <param name="ownedRoot">The install root under which an entry is ours, or null.</param>
    /// <param name="replace">Whether an entry of ours that already matches is rewritten.</param>
    /// <param name="command">The server's command, or null.</param>
    /// <param name="commandArguments">
    /// What the command is started with, after it: <see cref="RegistrationTarget.Arguments"/>
    /// when registering, since 2026-10-08 (D7 a, <c>--mcp</c>), and nothing for a read.
    /// </param>
    /// <param name="timeout">RegisterAI's <c>--timeout</c>, or <see langword="null"/> for <see cref="ToolTimeout"/>.</param>
    /// <param name="toolApproval">RegisterAI's <c>--tool-approval</c>, or <see langword="null"/> to leave it out.</param>
    /// <param name="leftOut">The ids of the apps a register leaves out, one <c>--except-harness</c> each, or <see langword="null"/>.</param>
    /// <returns>The arguments, one element each.</returns>
    /// <remarks>
    /// <i>Corrected 2026-12-26 (previously every run carried <c>--client all</c> or a
    /// <c>--client</c> per app, and <c>--scope user</c>)</i>: RegisterAI 1.0.0 takes every app when
    /// none is named, and writes for all of a person's projects and nothing else.
    /// </remarks>
    internal static List<string> Arguments(
        string verb,
        IReadOnlyList<string>? apps,
        string? ownedRoot,
        bool replace,
        string? command,
        IReadOnlyList<string>? commandArguments = null,
        TimeSpan? timeout = null,
        string? toolApproval = null,
        IReadOnlyList<string>? leftOut = null)
    {
        var arguments = new List<string> { verb, "--name", ServerName };

        foreach (var app in apps ?? [])
        {
            arguments.AddRange(["--harness", app]);
        }

        foreach (var app in leftOut ?? [])
        {
            arguments.AddRange([LeaveOutOption, app]);
        }

        if (ownedRoot is { Length: > 0 })
        {
            arguments.AddRange(["--owned-root", ownedRoot]);
        }

        if (replace)
        {
            arguments.Add("--replace");
        }

        if (toolApproval is { Length: > 0 })
        {
            arguments.AddRange([ApprovalWords.Option, toolApproval]);
        }

        arguments.AddRange(["--timeout", (timeout ?? ToolTimeout).TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)]);

        if (command is { Length: > 0 })
        {
            arguments.AddRange(["--", command, .. commandArguments ?? []]);
        }

        return arguments;
    }

    /// <summary>Whether a run left nothing to say, by RegisterAI's rule for a silent start.</summary>
    /// <param name="document">What it answered.</param>
    /// <returns>Whether it did.</returns>
    /// <remarks>
    /// Its words until 2026-12-27: <i>"show nothing when the exit code is 0 or 5, every action is
    /// none, excepted or harness-not-found, and no entry with the action none is ours-stale"</i>.
    /// <i>Corrected 2026-12-27 (previously without <c>excepted</c>)</i>, for <c>--except-harness</c>.
    /// ⚠️ <i>Added the same day by addition</i>: its guide has put it the other way round since its
    /// review, as what a program is to look for when nothing else is wrong, <c>ours-stale</c> and the
    /// advice <c>entry-differs</c>. The rule stays as it is here: an entry of ours that a person gave
    /// other arguments is kept, and the page says so when the app is read.
    /// </remarks>
    internal static bool ChangedNothing(ToolDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        return document.ExitCode is 0 or 5
            && document.Results.All(static result => result.Action is "harness-not-found" or LeftOutAction || (result.Action is "none" && result.After.State is not "ours-stale"));
    }

    /// <summary>What RegisterAI calls an app a register was told to leave out, whatever is there: it was read, and nothing was written.</summary>
    internal const string LeftOutAction = "excepted";

    /// <summary>RegisterAI's option that leaves one app out of a register for every app, once per app: an option of <c>register</c> alone.</summary>
    internal const string LeaveOutOption = "--except-harness";

    /// <summary>An app that is switched off and that a register left out: what stands there is said, and nothing is wrong unless an entry of ours is in it.</summary>
    /// <remarks>
    /// <b>One of ours, and settings that could not be read, are for an <c>unregister</c></b>, whose
    /// answer takes this one's place (<see cref="RegistrationRuns"/>); this is what is said where that
    /// run was not made. <i>Moved here 2026-12-27 (previously in <see cref="RegistrationRuns"/>, over a
    /// <c>status</c>).</i>
    /// </remarks>
    private static RegistrationReport LeftOut(ToolResult result, bool toTakeOut, string command)
    {
        var name = result.App.DisplayName;

        if (result.After.State is "ours" or "ours-stale")
        {
            return new RegistrationReport(RegistrationStatus.Failed, $"BrowserAI is switched off for {name}, and its entry there was not removed.", result.ClientPath, result.After.Command, Advice: result.Advice);
        }

        if (result.After.State is "unreadable")
        {
            return new RegistrationReport(RegistrationStatus.Failed, $"BrowserAI is switched off for {name}, and whether it has an entry of its own there is not known.", result.ClientPath, command, Advice: result.Advice);
        }

        if (toTakeOut)
        {
            return new RegistrationReport(RegistrationStatus.Failed, $"BrowserAI is switched off for {name} and has no entry of its own there, and whether an approval of its tools was left there is not known.", result.ClientPath, command, Advice: result.Advice);
        }

        if (result.ClientPath is not { Length: > 0 })
        {
            return new RegistrationReport(RegistrationStatus.ClientNotFound, $"{name} was not found, and BrowserAI is switched off for it, so nothing was changed there.", null, command);
        }

        var foreign = result.After.State is "foreign"
            ? $" The entry named '{ServerName}' there is another BrowserAI's, at '{result.After.Command}', and was left as it is."
            : string.Empty;

        return new RegistrationReport(RegistrationStatus.NothingToUnregister, $"BrowserAI is switched off for {name} and has no entry of its own there, so nothing was changed.{foreign}", result.ClientPath, null, Advice: result.Advice);
    }

    /// <summary>What one app's result amounts to, in BrowserAI's words and with RegisterAI's own beside them.</summary>
    /// <remarks>
    /// <b>An action nobody here knows is judged by what the entry reads afterwards</b>, since a later
    /// RegisterAI can add a word within its schema: an entry as asked and no error is a change that
    /// was made, and anything else is one that was not.
    /// </remarks>
    private static RegistrationReport ReportOn(ToolResult result, bool removing, bool switchedOff, bool toTakeOut, string command, ILogger logger)
    {
        var name = result.App.DisplayName;
        var where = result.Before.Command ?? "<an entry with no local command>";

        // Exit code 0 all the same, by RegisterAI's contract: the entry names a file that is not there.
        var stale = !removing && result.After.State is "ours-stale" && result.Action is not ("failed" or "harness-not-found" or "refused-foreign" or "refused-unreadable" or LeftOutAction)
            ? $"There is no program at '{result.After.Command ?? command}', which its entry names."
            : null;
        var error = result.Error is null ? stale : stale is null ? result.Error : $"{result.Error} {stale}";

        switch (result.Action)
        {
            case "added" or "replaced":
                if (result.Before.State is "ours-stale")
                {
                    RegistrationLog.Repairing(logger, name, result.Before.Command ?? "<none>", command);
                }

                RegistrationLog.Registered(logger, ServerName, name, command, result.ClientPath ?? name);

                return done(RegistrationStatus.Registered, $"Registered '{ServerName}' with {name} for this user, pointing at '{command}'. It is available in every repository and wrote no file into any of them.", command);

            case "updated":
                RegistrationLog.SettingsWritten(logger, ServerName, name, result.After.ToolApproval ?? "<not read>");

                return done(RegistrationStatus.Updated, $"'{ServerName}' is registered with {name} at '{where}' and was kept, and RegisterAI changed its settings: its approval reads '{result.After.ToolApproval ?? "<not read>"}' now.", result.Before.Command);

            case "removed":
                RegistrationLog.Unregistered(logger, ServerName, name);

                return done(RegistrationStatus.Unregistered, $"Removed '{ServerName}' from {name} for this user.", command);

            case "none" when switchedOff:
                RegistrationLog.NothingOfOursIn(logger, name, ServerName);

                return done(RegistrationStatus.NothingToUnregister, $"BrowserAI is switched off for {name}, and there was no entry named '{ServerName}' there to remove.", command);

            case "none" when removing:
                RegistrationLog.NothingToUnregister(logger, ServerName, name);

                return done(RegistrationStatus.NothingToUnregister, $"There was no '{ServerName}' registered with {name} for this user to remove, which is what an uninstall of a BrowserAI somebody had already unregistered looks like.", command);

            case "none":
                RegistrationLog.AlreadyRegistered(logger, ServerName, name, command);

                return done(RegistrationStatus.AlreadyRegistered, $"'{ServerName}' is already registered with {name} at '{where}' and was left exactly as it is.", result.Before.Command);

            // Another program's entry that came between the register and the unregister is no more a refusal to a person than one that was there before.
            case LeftOutAction:
            case "refused-foreign" when switchedOff:
                return LeftOut(result, toTakeOut, command);

            case "refused-foreign":
                var foreign = Foreign(name, where, removing);

                RegistrationLog.Refused(logger, foreign);
                return new RegistrationReport(RegistrationStatus.Refused, foreign, result.ClientPath, result.Before.Command, Advice: result.Advice, Error: result.Error ?? foreign);

            case "refused-unreadable":
                var unreadable = $"{result.Error ?? $"{name}'s configuration could not be read, so what is registered there is not known."} BrowserAI acts on nothing it could not read.";

                RegistrationLog.Refused(logger, unreadable);
                return new RegistrationReport(RegistrationStatus.Refused, unreadable, result.ClientPath, command, Advice: result.Advice, Error: result.Error ?? unreadable);

            case "harness-not-found" when removing:
                RegistrationLog.NoClientToRemoveFrom(logger, name);

                return new RegistrationReport(RegistrationStatus.ClientNotFound, $"{result.Error ?? $"{name} was not found."} There is no {name} to remove BrowserAI from, so nothing was changed.", null, command);

            case "harness-not-found":
                RegistrationLog.NoClient(logger, name);

                return new RegistrationReport(RegistrationStatus.ClientNotFound, $"{result.Error ?? $"{name} was not found."} BrowserAI has not registered itself with {name}, because it is not there. BrowserAI's first start that finds it registers it.", null, command);

            case not "failed" when error is null && (removing ? result.After.State is "absent" : result.After.State is "ours"):
                RegistrationLog.DoneOtherwise(logger, name, result.Action ?? "<none>");

                return done(
                    removing ? RegistrationStatus.Unregistered : RegistrationStatus.Updated,
                    $"RegisterAI reports '{result.Action}' for {name}, a word this BrowserAI does not know, and {(removing ? $"there is no '{ServerName}' there now" : $"'{ServerName}' is registered there at '{result.After.Command}' now")}.",
                    result.After.Command ?? command);

            default:
                return Failed(result, removing, command, logger);
        }

        RegistrationReport done(RegistrationStatus status, string detail, string? at)
        {
            var report = new RegistrationReport(status, detail, result.ClientPath, at, removing ? null : result.After.ToolApproval, result.Advice, error);

            foreach (var said in report.AdviceToShow)
            {
                RegistrationLog.Advised(logger, name, said.Text);
            }

            if (error is not null)
            {
                RegistrationLog.NotAllAsAsked(logger, name, error);
            }

            return report with { Detail = string.Join(' ', [detail, .. error is null ? Array.Empty<string>() : [error], .. report.AdviceToShow.Select(static item => item.Text)]) };
        }
    }

    /// <summary>A change the app did not make, with RegisterAI's own line for doing it by hand where it gave one.</summary>
    /// <remarks>
    /// ⚠️ <b>The line is RegisterAI's since 2026-12-26</b>, which knows each app's own command and
    /// gives none for an app that has none <i>(previously BrowserAI kept a line per app to add
    /// and to remove)</i>. A removal is given the line that removes the entry, since 2026-10-10, round
    /// 2 of the texts review: following the other one put back what a person had asked to remove.
    /// ⚠️ <i>Corrected 2026-12-27 (previously wherever RegisterAI gave a line, which it does with
    /// every change)</i>: only where the line does what was asked and nothing else
    /// (<see cref="ByHand"/>).
    /// </remarks>
    private static RegistrationReport Failed(ToolResult result, bool removing, string command, ILogger logger)
    {
        var name = result.App.DisplayName;
        var error = result.Error ?? "RegisterAI reported the change as not done.";
        var said = $"{error}{(result.Said is { Length: > 0 } words && !Repeats(error, words) ? $" What {name} printed: {words}" : string.Empty)}";
        var manual = ByHand(result, removing);
        var byHand = manual is null ? string.Empty : $" To do it by hand, run: {manual}";
        var isAbsent = result.After.State is "absent";

        if (removing)
        {
            var left = isAbsent ? $"There is no entry named '{ServerName}' there now." : $"{name} may still point at BrowserAI.";

            RegistrationLog.RemovalFailed(logger, name, said, left, byHand);

            return new RegistrationReport(
                RegistrationStatus.Failed,
                $"BrowserAI could not unregister itself from {name}. {said} {left}{byHand}",
                result.ClientPath,
                command,
                Advice: result.Advice,
                Error: error,
                Manual: manual);
        }

        var missing = isAbsent ? $"; what is missing is {name}'s pointer at it, and" : ", and";

        RegistrationLog.Failed(logger, name, said, missing, byHand);

        return new RegistrationReport(
            RegistrationStatus.Failed,
            $"BrowserAI could not register itself with {name}. {said} BrowserAI is installed and working{missing} BrowserAI's next start tries again.{byHand}",
            result.ClientPath,
            command,
            Advice: result.Advice,
            Error: error,
            Manual: manual);
    }

    /// <summary>RegisterAI's line for a change that failed, where running it does what was asked and no more, or <see langword="null"/>.</summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-12-27, from RegisterAI's own guide for installers.</b> The line that adds is for
    /// an app that has no entry: over one that is there it writes a new one, and what a person set in
    /// the old, such as the switch that kept it off, is lost. What could not be read may hold one.
    /// </para>
    /// <para>
    /// <b>The line that removes is for an entry of ours, or one that may be</b>: where none is left
    /// it has nothing to take out, and where the removal uncovered another program's entry of the name
    /// it would take that one.
    /// </para>
    /// </remarks>
    private static string? ByHand(ToolResult result, bool removing) =>
        result.Manual is { Length: > 0 } line
        && (removing ? result.After.State is "ours" or "ours-stale" or "unreadable" : result.After.State is "absent")
            ? line
            : null;

    /// <summary>Whether RegisterAI's sentence carries everything the app printed already, on one line, which it does up to 300 characters of it since 2026-12-26.</summary>
    private static bool Repeats(string error, string printed) =>
        error.Contains(string.Join(' ', printed.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).TrimEnd('.'), StringComparison.Ordinal);

    /// <summary>The sentence for an entry another install wrote.</summary>
    /// <remarks>
    /// <i>Corrected 2026-12-26 (previously it ended in BrowserAI's own two lines, one that removes
    /// the other entry and one that registers this install)</i>: every start registers this install
    /// once the other entry is gone, in whatever way that app takes an entry out.
    /// </remarks>
    private static string Foreign(string name, string where, bool removing) =>
        $"Another BrowserAI is registered with {name} at '{where}', which is not under this install root. "
        + $"Nothing was changed: BrowserAI never adopts, overwrites or removes a '{ServerName}' entry it did not write. "
        + (removing
            ? "That entry belongs to the other install, and removing it is for that install to do."
            : $"If this install is the one you want, take that entry out of {name}, and BrowserAI's next start registers this one.");

    /// <summary>A run of RegisterAI that gave no answer about any app.</summary>
    private static RegistrationPass Unanswered(IRegisterAi tool, string problem, RegistrationIntent intent, bool removing, ILogger logger)
    {
        var sentence = NotDone($"RegisterAI at '{tool.Executable}' gave no answer: {problem.TrimEnd('.')}.", removing);

        RegistrationLog.NoAnswer(logger, intent, sentence);
        return RegistrationPass.NotDone(sentence);
    }

    /// <summary>What a person is left with after a run that says nothing about any app. A removal's names the entry and not a line, since no app is known here.</summary>
    private static string NotDone(string why, bool removing) =>
        removing
            ? $"{why} BrowserAI may still be registered with an AI app: an entry named '{ServerName}' in that app's own settings is what to take out."
            : $"{why} BrowserAI is installed and working; whether an AI app points at it is not known, and BrowserAI's next start tries again.";
}

/// <summary>Source-generated log messages for the registration path.</summary>
internal static partial class RegistrationLog
{

    /// <summary>The entry was written.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="server">The name it was registered under.</param>
    /// <param name="app">The app.</param>
    /// <param name="command">The executable the app will now launch.</param>
    /// <param name="client">The app's executable, which did it.</param>
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "Registered '{Server}' with {App} as a user-scoped MCP server pointing at {Command}, using {Client}. It is available in every repository and needs no file in any of them.")]
    public static partial void Registered(ILogger logger, string server, string app, string command, string client);

    /// <summary>An entry was already present and was left alone.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="server">The name.</param>
    /// <param name="app">The app.</param>
    /// <param name="command">What this build would have registered.</param>
    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Information,
        Message = "'{Server}' is already registered with {App}, so nothing was changed there. This build would have pointed it at {Command}; a registration that already does is never rewritten, because any arguments on it may not be ours.")]
    public static partial void AlreadyRegistered(ILogger logger, string server, string app, string command);

    /// <summary>The entry was removed.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="server">The name.</param>
    /// <param name="app">The app.</param>
    [LoggerMessage(
        EventId = 3,
        Level = LogLevel.Information,
        Message = "Removed '{Server}' from {App}'s user-scoped MCP servers.")]
    public static partial void Unregistered(ILogger logger, string server, string app);

    /// <summary>
    /// An entry of ours naming a file that is not there any more, re-pointed.
    /// </summary>
    /// <param name="logger">Where the record goes.</param>
    /// <param name="app">The app.</param>
    /// <param name="was">What the entry named.</param>
    /// <param name="now">What it names now.</param>
    [LoggerMessage(
        EventId = 11,
        Level = LogLevel.Information,
        Message = "Repaired the MCP registration with {App}: it named '{Was}', and now names '{Now}'.")]
    public static partial void Repairing(ILogger logger, string app, string was, string now);

    /// <summary>There was nothing registered to remove.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="server">The name.</param>
    /// <param name="app">The app.</param>
    [LoggerMessage(
        EventId = 4,
        Level = LogLevel.Information,
        Message = "There was no '{Server}' registered with {App} to remove. Nothing is wrong: this is what uninstalling a BrowserAI that was already unregistered looks like.")]
    public static partial void NothingToUnregister(ILogger logger, string server, string app);

    /// <summary>A person switched an app off, and there is no entry of ours in it.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="app">The app.</param>
    /// <param name="server">The name.</param>
    [LoggerMessage(
        EventId = 39,
        Level = LogLevel.Information,
        Message = "BrowserAI is switched off for {App}, and there was no entry named '{Server}' there to remove.")]
    public static partial void NothingOfOursIn(ILogger logger, string app, string server);

    /// <summary>What a pass took out, or could not, was not written into the settings.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="path">The settings file.</param>
    /// <param name="failure">Why.</param>
    [LoggerMessage(
        EventId = 40,
        Level = LogLevel.Warning,
        Message = "BrowserAI could not write into '{Path}' which apps it still has to be taken out of. The next start looks again in those the file names.")]
    public static partial void NotSettled(ILogger logger, string path, Exception failure);

    /// <summary>A person reset settings that could not be read.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="path">The settings file.</param>
    /// <param name="kept">Where it is now.</param>
    [LoggerMessage(
        EventId = 41,
        Level = LogLevel.Information,
        Message = "BrowserAI's settings in '{Path}' could not be read and were reset to the defaults on the page. The old file is kept as '{Kept}'.")]
    public static partial void SettingsReset(ILogger logger, string path, string kept);

    /// <summary>A person asked for a reset, and the file could not be moved.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="path">The settings file.</param>
    /// <param name="failure">Why.</param>
    [LoggerMessage(
        EventId = 42,
        Level = LogLevel.Warning,
        Message = "BrowserAI's settings in '{Path}' could not be reset, because the file could not be moved. Nothing has changed.")]
    public static partial void SettingsNotReset(ILogger logger, string path, Exception failure);

    /// <summary>One app is not on this machine.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="app">The app.</param>
    /// <remarks>
    /// <b>Information since 2026-12-26</b> <i>(previously a warning, with the line that registers
    /// by hand)</i>: every run asks about every app RegisterAI knows, so an app that is not here is
    /// ordinary, and every start looks again. That none is here at all is <see cref="NoAppFound"/>.
    /// </remarks>
    [LoggerMessage(
        EventId = 5,
        Level = LogLevel.Information,
        Message = "{App} was not found, so BrowserAI has not registered itself with it. BrowserAI's first start that finds it does.")]
    public static partial void NoClient(ILogger logger, string app);

    /// <summary>A removal found no app to remove BrowserAI from.</summary>
    /// <remarks>
    /// <b>Added 2026-10-10, round 2 of the texts review</b>: a removal took the line
    /// above, which says BrowserAI has not registered itself.
    /// </remarks>
    /// <param name="logger">Where to write.</param>
    /// <param name="app">The app.</param>
    [LoggerMessage(
        EventId = 12,
        Level = LogLevel.Information,
        Message = "{App} was not found, so there is nothing to remove BrowserAI from there, and nothing was changed.")]
    public static partial void NoClientToRemoveFrom(ILogger logger, string app);

    /// <summary>A removal the app did not do, with the line that removes the entry by hand where that would help.</summary>
    /// <remarks>
    /// <b>Added 2026-10-10, round 2 of the texts review</b>: a removal took
    /// <see cref="Failed"/>, which says what is missing is the app's pointer at
    /// BrowserAI and gives the line that adds it.
    /// </remarks>
    /// <param name="logger">Where to write.</param>
    /// <param name="app">The app, by its name.</param>
    /// <param name="said">What happened, in its own words where it had any.</param>
    /// <param name="left">Whether an entry of BrowserAI's is still there, in one sentence.</param>
    /// <param name="byHand">The sentence with RegisterAI's line that removes the entry by hand, with a space before it, or nothing.</param>
    [LoggerMessage(
        EventId = 13,
        Level = LogLevel.Error,
        Message = "BrowserAI could not unregister itself from {App}. {Said} {Left}{ByHand}")]
    public static partial void RemovalFailed(ILogger logger, string app, string said, string left, string byHand);

    /// <summary>BrowserAI refused to register the path it was given.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="refusal">Which path, and why not.</param>
    [LoggerMessage(
        EventId = 6,
        Level = LogLevel.Error,
        Message = "BrowserAI refused to register itself. {Refusal}")]
    public static partial void Refused(ILogger logger, string refusal);

    /// <summary>The app ran and did not do what was asked.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="app">The app, by its name.</param>
    /// <param name="said">What it did, in its own words where it had any.</param>
    /// <param name="missing">What leads to the end of the sentence: that the app has no entry, where that is so.</param>
    /// <param name="byHand">The sentence with RegisterAI's line that registers by hand, with a space before it, or nothing.</param>
    /// <remarks>
    /// <i>Corrected 2026-10-10, the texts polish (previously "with the MCP client. {Client}
    /// {Said}. ...", which put a bare path between two sentences and ended in two full
    /// stops when the client's words ended in one)</i>.
    /// </remarks>
    [LoggerMessage(
        EventId = 7,
        Level = LogLevel.Error,
        Message = "BrowserAI could not register itself with {App}. {Said} BrowserAI is installed and working{Missing} BrowserAI's next start tries again.{ByHand}")]
    public static partial void Failed(ILogger logger, string app, string said, string missing, string byHand);

    /// <summary>The pass threw, which the installer must never see.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="failure">Why.</param>
    [LoggerMessage(
        EventId = 8,
        Level = LogLevel.Error,
        Message = "The MCP registration pass threw. The install itself is unaffected -- a hook that throws breaks an installer, so this is caught here and reported instead.")]
    public static partial void PassFailed(ILogger logger, Exception failure);

    /// <summary>Where the registration record went, and what it says.</summary>
    /// <remarks>
    /// ⚠️ <b>Every app is named with its own outcome</b>, since 2026-09-24: one
    /// word for the record would be the reduction the record itself refuses to make.
    /// <i>Corrected 2026-12-26 (previously one line per client)</i>: the list of apps grows
    /// with RegisterAI, and there is one file.
    /// </remarks>
    /// <param name="logger">Where to write.</param>
    /// <param name="path">The record file.</param>
    /// <param name="outcomes">The outcome it records per app.</param>
    [LoggerMessage(
        EventId = 9,
        Level = LogLevel.Information,
        Message = "MCP registration state is at {Path}: {Outcomes}")]
    public static partial void RecordWritten(ILogger logger, string path, string outcomes);

    /// <summary>The record could not be written, which is a second silence.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="path">Where it was going.</param>
    /// <param name="failure">Why it did not get there.</param>
    [LoggerMessage(
        EventId = 10,
        Level = LogLevel.Warning,
        Message = "The MCP registration record at {Path} could not be written. The log record above is the only account of what happened.")]
    public static partial void RecordNotWritten(ILogger logger, string path, Exception failure);

    /// <summary>A kept entry's settings were written, which RegisterAI does since 0.4.0 for an approval.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="server">The server's name.</param>
    /// <param name="app">The app.</param>
    /// <param name="approval">What its approval reads now.</param>
    [LoggerMessage(
        EventId = 16,
        Level = LogLevel.Information,
        Message = "The '{Server}' entry in {App} was kept and its settings were written; its approval reads '{Approval}' now.")]
    public static partial void SettingsWritten(ILogger logger, string server, string app, string approval);

    /// <summary>A pass found every app's entry as the settings say, and wrote nothing.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="intent">What asked for the pass.</param>
    [LoggerMessage(
        EventId = 17,
        Level = LogLevel.Information,
        Message = "RegisterAI had nothing to change in any AI app ({Intent}), so nothing was written.")]
    public static partial void InStep(ILogger logger, RegistrationIntent intent);

    /// <summary>A pass looked at no client, and why.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="intent">What asked for the pass.</param>
    /// <param name="why">Why nothing was looked at.</param>
    [LoggerMessage(
        EventId = 18,
        Level = LogLevel.Information,
        Message = "BrowserAI's settings were not followed ({Intent}): {Why}")]
    public static partial void NotFollowed(ILogger logger, RegistrationIntent intent, string why);

    /// <summary>The settings file could not be read, so a pass changes nothing until it can.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="intent">What asked for the pass.</param>
    /// <param name="why">Why it could not be read.</param>
    [LoggerMessage(
        EventId = 19,
        Level = LogLevel.Warning,
        Message = "BrowserAI's settings could not be read, so nothing was set up or removed ({Intent}): {Why}")]
    public static partial void SettingsUnreadable(ILogger logger, RegistrationIntent intent, string why);

    /// <summary>A build that is not installed follows nothing.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="refusal">Why it is not a target.</param>
    [LoggerMessage(
        EventId = 20,
        Level = LogLevel.Debug,
        Message = "This BrowserAI is not installed, so no app's entry is set up or removed: {Refusal}")]
    public static partial void NotInstalledFollowsNothing(ILogger logger, string refusal);

    /// <summary>A pass that met another one, of another process, and waits for it.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="intent">What this pass is for.</param>
    /// <param name="seconds">How long it waits at most.</param>
    /// <remarks>Written before the wait begins, so a log that ends inside one says what it waited for.</remarks>
    [LoggerMessage(
        EventId = 25,
        Level = LogLevel.Information,
        Message = "Another set-up of the AI apps is under way in this install, so this one ({Intent}) waits for it, for at most {Seconds:0} s.")]
    public static partial void WaitingForAnotherPass(ILogger logger, RegistrationIntent intent, double seconds);

    /// <summary>An uninstall that removes the entries beside another pass, which did not end in time.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="why">Why the lock was not held.</param>
    [LoggerMessage(
        EventId = 26,
        Level = LogLevel.Warning,
        Message = "The uninstall removes BrowserAI from the AI apps without waiting any longer: {Why}. An entry named 'browserai' that the other one adds after this stays behind in that app's own settings.")]
    public static partial void UninstallNotWaiting(ILogger logger, string why);

    /// <summary>An install or an update that goes on beside another pass, which did not end in time.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="intent">Which hook.</param>
    /// <param name="why">Why the lock was not held.</param>
    [LoggerMessage(
        EventId = 27,
        Level = LogLevel.Warning,
        Message = "The {Intent} goes on without waiting any longer: {Why}. BrowserAI's next start makes every app's entry follow BrowserAI's settings, whichever of the two wrote it last.")]
    public static partial void HookNotWaiting(ILogger logger, RegistrationIntent intent, string why);

    /// <summary>A pass that took the lock from one that ended without letting it go.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="intent">What this pass is for.</param>
    [LoggerMessage(
        EventId = 28,
        Level = LogLevel.Warning,
        Message = "The BrowserAI that was setting the AI apps up in this install ended before it had finished, so this one ({Intent}) takes over.")]
    public static partial void OtherPassDied(ILogger logger, RegistrationIntent intent);

    /// <summary>A RegisterAI of this install that this process did not start and that still runs.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="processId">Its pid.</param>
    /// <param name="started">When it started.</param>
    /// <param name="intent">What this pass is for.</param>
    /// <param name="seconds">How long it is waited for at most.</param>
    /// <remarks>Written before the wait begins, as <see cref="WaitingForAnotherPass"/> is.</remarks>
    [LoggerMessage(
        EventId = 29,
        Level = LogLevel.Warning,
        Message = "A RegisterAI that another BrowserAI of this install started still runs (pid {ProcessId}, started {Started:o}), so this set-up ({Intent}) waits for it, for at most {Seconds:0} s.")]
    public static partial void RunLeftBehind(ILogger logger, int processId, DateTimeOffset started, RegistrationIntent intent, double seconds);

    /// <summary>Such a run that did not end within the wait.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="processId">Its pid.</param>
    /// <param name="intent">What this pass is for.</param>
    [LoggerMessage(
        EventId = 30,
        Level = LogLevel.Warning,
        Message = "The RegisterAI with pid {ProcessId} still runs, and this set-up ({Intent}) goes on without waiting any longer. If it changes an app's entry after this, BrowserAI's next start makes that entry follow BrowserAI's settings.")]
    public static partial void RunOutlastsTheWait(ILogger logger, int processId, RegistrationIntent intent);

    /// <summary>A RegisterAI of this install that has run for longer than one may, and is not waited for.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="processId">Its pid.</param>
    /// <param name="started">When it started.</param>
    /// <param name="intent">What this pass is for.</param>
    [LoggerMessage(
        EventId = 33,
        Level = LogLevel.Warning,
        Message = "A RegisterAI of this install that started {Started:o} (pid {ProcessId}) should have ended long ago, so it hangs, and this set-up ({Intent}) does not wait for it.")]
    public static partial void RunHangs(ILogger logger, int processId, DateTimeOffset started, RegistrationIntent intent);

    /// <summary>Whether another RegisterAI runs could not be read.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="intent">What this pass is for.</param>
    /// <param name="failure">Why.</param>
    [LoggerMessage(
        EventId = 31,
        Level = LogLevel.Warning,
        Message = "BrowserAI could not see whether another RegisterAI of this install still runs, so this set-up ({Intent}) goes on without waiting for one.")]
    public static partial void RunsNotRead(ILogger logger, RegistrationIntent intent, Exception failure);

    /// <summary>A pass that begins later, because the installer may be about to end this BrowserAI.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="intent">What this pass is for.</param>
    /// <param name="seconds">How long it waits.</param>
    [LoggerMessage(
        EventId = 32,
        Level = LogLevel.Information,
        Message = "This set-up ({Intent}) begins in {Seconds:0.0} s: another one, or a hook of the installer, has only just ended, and the installer ends every BrowserAI of this install after a hook.")]
    public static partial void BeginsLater(ILogger logger, RegistrationIntent intent, double seconds);

    /// <summary>A run made the change and something beside the entry is not as asked, such as its approval.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="app">The app.</param>
    /// <param name="error">RegisterAI's words.</param>
    [LoggerMessage(
        EventId = 34,
        Level = LogLevel.Warning,
        Message = "BrowserAI's entry in {App} was handled, and not all of it is as asked: {Error}")]
    public static partial void NotAllAsAsked(ILogger logger, string app, string error);

    /// <summary>Something RegisterAI advises about one app, in its own words.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="app">The app.</param>
    /// <param name="advice">RegisterAI's words.</param>
    [LoggerMessage(
        EventId = 35,
        Level = LogLevel.Information,
        Message = "RegisterAI about {App}: {Advice}")]
    public static partial void Advised(ILogger logger, string app, string advice);

    /// <summary>A run that says nothing about any app, so nothing is known of any of them.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="intent">What asked for the pass.</param>
    /// <param name="problem">Why, as whole sentences.</param>
    [LoggerMessage(
        EventId = 36,
        Level = LogLevel.Error,
        Message = "BrowserAI's registration with the AI apps ({Intent}) was not done. {Problem}")]
    public static partial void NoAnswer(ILogger logger, RegistrationIntent intent, string problem);

    /// <summary>
    /// None of the apps RegisterAI knows is on this machine.
    /// </summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="intent">What asked for the pass.</param>
    /// <remarks>
    /// <b>Warning, not Information.</b> An installed BrowserAI that no app can reach is the exact
    /// state this whole mechanism exists to prevent, and the fact that it is nobody's fault does
    /// not make it a state anyone should have to guess at.
    /// </remarks>
    [LoggerMessage(
        EventId = 37,
        Level = LogLevel.Warning,
        Message = "None of the AI apps RegisterAI knows was found ({Intent}), so nothing points at BrowserAI. It is installed and working, and its first start that finds an app registers itself with it.")]
    public static partial void NoAppFound(ILogger logger, RegistrationIntent intent);

    /// <summary>RegisterAI reported an action by a word of a later version.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="app">The app.</param>
    /// <param name="action">The word.</param>
    [LoggerMessage(
        EventId = 38,
        Level = LogLevel.Information,
        Message = "RegisterAI reports '{Action}' for {App}, a word this BrowserAI does not know; the entry there reads as asked.")]
    public static partial void DoneOtherwise(ILogger logger, string app, string action);
}
