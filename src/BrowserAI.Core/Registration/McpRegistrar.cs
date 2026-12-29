// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Registration;

/// <summary>What asks for a registration pass, and so what it may do.</summary>
internal enum RegistrationIntent
{
    /// <summary>
    /// The install hook. An entry of ours is made to name this install's server, and one that already
    /// does is kept.
    /// </summary>
    Install,

    /// <summary>The update hook. It registers nothing: the next start of the background does.</summary>
    Update,

    /// <summary>An uninstall. An entry that was not there is no failure.</summary>
    Uninstall,

    /// <summary>
    /// A start of the background: each app's entry is made to follow BrowserAI's settings, and one that
    /// already does is not written.
    /// </summary>
    Start,

    /// <summary>
    /// A person changed a setting on the page. The same as a start, and the change is made at once.
    /// </summary>
    Settings,
}

/// <summary>What a pass concluded for one app.</summary>
internal enum RegistrationStatus
{
    /// <summary>The entry was written.</summary>
    Registered,

    /// <summary>An entry was already there and was left as it is.</summary>
    AlreadyRegistered,

    /// <summary>
    /// An entry of ours was kept, and its settings, such as the approval of the tools, were written.
    /// </summary>
    Updated,

    /// <summary>The entry was removed.</summary>
    Unregistered,

    /// <summary>There was no entry to remove, which is no failure.</summary>
    NothingToUnregister,

    /// <summary>The app is not on this PC, which is no failure.</summary>
    ClientNotFound,

    /// <summary>The entry is another program's or could not be read, so nothing was changed.</summary>
    Refused,

    /// <summary>The app was there, and the change was not made.</summary>
    Failed,
}

/// <summary>What a pass did for one app, as the record on disk keeps it.</summary>
/// <param name="Status">The conclusion.</param>
/// <param name="Detail">
/// BrowserAI's whole account for the log and the record, with what RegisterAI and the app said.
/// </param>
/// <param name="ClientPath">The app's executable, when one was found.</param>
/// <param name="Command">The command the entry names, or would have named.</param>
/// <param name="ToolApproval">
/// What the entry says about the approval of the tools afterwards, as
/// <see cref="ToolEntry.ToolApproval"/>.
/// </param>
/// <param name="Advice">What RegisterAI advised.</param>
/// <param name="Error">
/// Why the app is not as asked, in RegisterAI's words. It can stand beside a change that was made,
/// when the approval was not. An app that was not found has none.
/// </param>
/// <param name="Manual">
/// RegisterAI's line that makes a failed change by hand, or <see langword="null"/> when there is
/// none that does only what was asked.
/// </param>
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
    /// <summary>Whether the app is as asked. An app that is not on this PC is.</summary>
    public bool IsWhatWasAskedFor => Status is not (RegistrationStatus.Failed or RegistrationStatus.Refused) && Error is null;

    /// <summary>
    /// The advice for a person to read as it is: without what <see cref="Error"/> says already, and
    /// without the advice about when a change is seen, which the page says in its own words.
    /// </summary>
    public IEnumerable<ToolAdvice> AdviceToShow =>
        AdviceBesideTheError.Where(static item => item.Code is not AdviceCodes.RestartSession && item.Text.Length > 0);

    /// <summary>
    /// The advice that <see cref="Error"/> does not hold already: a setting that failed is in both, in
    /// the same words.
    /// </summary>
    public IEnumerable<ToolAdvice> AdviceBesideTheError =>
        (Advice ?? []).Where(item => item.Text.Length is 0 || Error?.Contains(item.Text, StringComparison.Ordinal) is not true);

    /// <summary>
    /// Whether the app sees the change only in a conversation started after it, as RegisterAI says.
    /// </summary>
    public bool NeedsANewConversation => Advice?.Any(static item => item.Code is AdviceCodes.RestartSession) is true;
}

/// <summary>What one pass over the apps concluded.</summary>
/// <param name="Clients">One per app RegisterAI answered about, in its order.</param>
/// <param name="Problem">
/// Why the pass, or part of it, says nothing about any app, or <see langword="null"/> when every
/// app was answered about.
/// </param>
/// <param name="ChangedNothing">
/// Whether there is nothing to say, by the rule in <see cref="McpRegistrar.ChangedNothing"/>.
/// </param>
/// <param name="Stopped">
/// Whether nothing was changed because the caller said stop, for the reason in
/// <paramref name="Problem"/>.
/// </param>
/// <param name="Removals">
/// Per app that a register left out, by id, whether an <c>unregister</c> still has to be made
/// there. <see langword="null"/> where the pass says nothing of it.
/// </param>
/// <remarks>
/// BrowserAI knows no app by itself, so an empty list is not a success: a RegisterAI that gave no
/// answer leaves <paramref name="Problem"/> as the only sign that something is wrong.
/// </remarks>
internal sealed record RegistrationPass(IReadOnlyList<ClientRegistration> Clients, string? Problem, bool ChangedNothing, bool Stopped = false, IReadOnlyDictionary<string, bool>? Removals = null)
{
    /// <summary>Whether every app was answered about and is as asked.</summary>
    public bool IsWhatWasAskedFor => IsAsAsked(Clients, Problem);

    /// <summary>Whether RegisterAI answered and found none of the apps it knows.</summary>
    public bool FoundNoApp => Problem is null && Clients.Count > 0 && Clients.All(static client => client.Report.Status is RegistrationStatus.ClientNotFound);

    /// <summary>Whether all of this is as asked: the one rule for a pass, a hook and the record.</summary>
    public static bool IsAsAsked(IReadOnlyList<ClientRegistration> clients, string? problem) =>
        problem is null && clients.All(static client => client.Report.IsWhatWasAskedFor);

    /// <summary>A pass that could say nothing about any app.</summary>
    public static RegistrationPass NotDone(string problem) => new([], problem, ChangedNothing: false);

    /// <summary>A pass that changed nothing because the caller said stop.</summary>
    public static RegistrationPass StoppedBy(string why) => new([], why, ChangedNothing: true, Stopped: true);
}

/// <summary>
/// What one run of RegisterAI may take, sized against what limits its caller: Velopack's limit for
/// a hook, RegisterAI's own default everywhere else.
/// </summary>
/// <param name="Timeout">RegisterAI's <c>--timeout</c>, which bounds every app's call in the run.</param>
/// <param name="Wait">How long BrowserAI waits before it stops RegisterAI, its output included.</param>
internal sealed record RegistrationBudget(TimeSpan Timeout, TimeSpan Wait)
{
    /// <summary>
    /// Where nothing outside BrowserAI limits the wait: the page, a read of the status and a start of
    /// the background.
    /// </summary>
    public static RegistrationBudget Unbounded { get; } = new(ProcessBounds.RegisterAiTimeout, ProcessBounds.RegisterAiBudget);

    /// <summary>The install hook, inside Velopack's 30 s together with the sign-in task.</summary>
    public static RegistrationBudget Install { get; } = new(ProcessBounds.RegisterAiInstallTimeout, ProcessBounds.RegisterAiInstallBudget);

    /// <summary>
    /// The least the uninstall hook gives a run: what is left when stopping the background has taken
    /// its whole bound.
    /// </summary>
    public static RegistrationBudget Uninstall { get; } = new(ProcessBounds.RegisterAiUninstallTimeout, ProcessBounds.RegisterAiUninstallBudget);

    /// <summary>
    /// The longest the install hook waits for another pass (<see cref="RegistrationPassLock"/>).
    /// </summary>
    /// <remarks>
    /// It is taken out of the run's budget, so the hook never takes longer than Velopack's 30 s for
    /// having waited.
    /// </remarks>
    public static TimeSpan InstallPassWait => Install.Wait - Uninstall.Wait;

    /// <summary>
    /// The budget of the install hook's run after it waited for another pass: <see cref="Install"/>
    /// less the wait, and never less than <see cref="Uninstall"/>.
    /// </summary>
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

    /// <summary>
    /// What is left of this budget for another run, or <see langword="null"/> when that is less than a
    /// whole second for RegisterAI.
    /// </summary>
    /// <remarks>
    /// The install hook makes up to three runs in one budget, so what is left is never rounded up.
    /// </remarks>
    public RegistrationBudget? After(TimeSpan spent)
    {
        var left = Wait - spent;
        var timeout = TimeSpan.FromSeconds(Math.Floor((left - (Wait - Timeout)).TotalSeconds));

        return timeout > TimeSpan.Zero ? new(timeout, left) : null;
    }

    /// <summary>
    /// The longest the update hook waits for another pass: what is left of Velopack's 15 s after the
    /// sign-in task and <see cref="ProcessBounds.HookMargin"/>.
    /// </summary>
    public static TimeSpan UpdatePassWaitAfter(TimeSpan elapsed)
    {
        var left = ProcessBounds.VelopackUpdateHookLimit - elapsed - ProcessBounds.ScheduledTasksCallBound - ProcessBounds.HookMargin;

        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>
    /// The longest the uninstall hook waits for another pass: what is left of Velopack's 60 s after the
    /// least a run is given, the sign-in task and <see cref="ProcessBounds.HookMargin"/>.
    /// </summary>
    /// <param name="elapsed">How long the hook has run, the stop of the background included.</param>
    public static TimeSpan UninstallPassWaitAfter(TimeSpan elapsed)
    {
        var left = ProcessBounds.VelopackUninstallHookLimit - elapsed - ProcessBounds.ScheduledTasksCallBound - ProcessBounds.HookMargin - Uninstall.Wait;

        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>
    /// The budget of the uninstall hook's run: what is left of Velopack's 60 s, between
    /// <see cref="Uninstall"/> and <see cref="Unbounded"/>.
    /// </summary>
    /// <param name="elapsed">
    /// How long the hook has run when the registration starts, a wait for another pass included.
    /// </param>
    /// <remarks>
    /// It goes by the time left, because stopping the background takes nothing when none runs and up to
    /// <see cref="ProcessBounds.BackgroundStopBound"/> when one closes its sessions slowly.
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

/// <summary>Registers BrowserAI with the AI apps on this PC, through RegisterAI.</summary>
/// <remarks>
/// <para>
/// BrowserAI decides when to register, with which command, and what to tell a person. RegisterAI
/// finds the apps, judges whose an entry is, writes it the way each app takes it and reads it back.
/// BrowserAI knows no app: a run names none and covers every app RegisterAI knows. Only an app that
/// a person switched off, or whose own button was clicked, is named, by an id out of RegisterAI's
/// answer.
/// </para>
/// <para>
/// A register keeps an entry of ours whose arguments differ from the command's, because a person
/// may have added them, and says so in an advice. A version of BrowserAI that changes its own
/// arguments therefore has to pass <c>--replace</c> at its first start, or existing entries keep
/// the old ones.
/// </para>
/// </remarks>
internal static class McpRegistrar
{
    /// <summary>The name every app is given, and the prefix of every tool the model sees.</summary>
    public const string ServerName = "browserai";

    /// <summary>RegisterAI's <c>--timeout</c> where nothing outside BrowserAI limits the wait.</summary>
    public static TimeSpan ToolTimeout { get; } = ProcessBounds.RegisterAiTimeout;

    /// <summary>
    /// How long BrowserAI waits for such a run: RegisterAI's own budget and a margin to stop its
    /// clients.
    /// </summary>
    public static TimeSpan ToolBudget { get; } = ProcessBounds.RegisterAiBudget;

    /// <summary>Runs RegisterAI once, for every app it knows or for the ones named. It never throws.</summary>
    /// <param name="apps">
    /// The ids of the apps to name, or <see langword="null"/> for every app RegisterAI knows. An empty
    /// list is no run at all.
    /// </param>
    /// <param name="intent">What is asking.</param>
    /// <param name="imagePath">This process's own image, which decides the command.</param>
    /// <param name="tool">RegisterAI.</param>
    /// <param name="logger">Where the pass reports.</param>
    /// <param name="replace">Whether an entry of ours that already matches is rewritten.</param>
    /// <param name="commandArguments">
    /// The arguments the command is registered with, or <see langword="null"/> for the target's own.
    /// </param>
    /// <param name="budget">
    /// What the run may take, or <see langword="null"/> for <see cref="RegistrationBudget.Unbounded"/>.
    /// </param>
    /// <param name="toolApproval">
    /// The word for <c>--tool-approval</c> (<see cref="RegistrationSettings.ApprovalWord"/>), or
    /// <see langword="null"/> to leave it out. An unregister never carries it: RegisterAI takes the approval
    /// it wrote out with the entry.
    /// </param>
    /// <param name="leftOut">
    /// The ids of the apps a register leaves out, each one RegisterAI knows, or <see langword="null"/>.
    /// Never beside <paramref name="apps"/>, and never in an unregister, where RegisterAI refuses the
    /// option.
    /// </param>
    /// <param name="toTakeOut">
    /// The apps left out that an <c>unregister</c> is owed in even when no entry is read there
    /// (<see cref="RegistrationSettings.ToTakeOut"/>), or <see langword="null"/>.
    /// </param>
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

        // Without a name RegisterAI takes every app, so an empty list must never reach it: that would set
        // up what a person switched off.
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
#pragma warning disable CA1031 // The hook boundary: a failure is a log line and a record on disk, and never an exception into the installer.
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

    /// <summary>The command line of one run. RegisterAI takes every app when none is named.</summary>
    /// <param name="verb">status, register or unregister.</param>
    /// <param name="apps">The ids of the apps to name, or <see langword="null"/> for every app.</param>
    /// <param name="ownedRoot">The install root under which an entry is ours, or <see langword="null"/>.</param>
    /// <param name="replace">Whether an entry of ours that already matches is rewritten.</param>
    /// <param name="command">The server's command, or <see langword="null"/>.</param>
    /// <param name="commandArguments">
    /// What the command is started with, or <see langword="null"/> for a read.
    /// </param>
    /// <param name="timeout">
    /// RegisterAI's <c>--timeout</c>, or <see langword="null"/> for <see cref="ToolTimeout"/>.
    /// </param>
    /// <param name="toolApproval">
    /// RegisterAI's <c>--tool-approval</c>, or <see langword="null"/> to leave it out.
    /// </param>
    /// <param name="leftOut">The ids of the apps a register leaves out, or <see langword="null"/>.</param>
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

    /// <summary>
    /// Whether a run left nothing to say, by RegisterAI's rule for a silent start: exit code 0 or 5,
    /// nothing changed or refused, and no entry of ours that names a missing program.
    /// </summary>
    /// <remarks>
    /// An entry of ours with other arguments is not counted: a person may have given them, and the page
    /// says so when the app is read.
    /// </remarks>
    internal static bool ChangedNothing(ToolDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        return document.ExitCode is 0 or 5
            && document.Results.All(static result => result.Action is "harness-not-found" or LeftOutAction || (result.Action is "none" && result.After.State is not "ours-stale"));
    }

    /// <summary>
    /// RegisterAI's action for an app that a register was told to leave out: it was read, and nothing
    /// was written.
    /// </summary>
    internal const string LeftOutAction = "excepted";

    /// <summary>
    /// RegisterAI's option that leaves one app out of a register, once per app. Only <c>register</c>
    /// takes it.
    /// </summary>
    internal const string LeaveOutOption = "--except-harness";

    /// <summary>
    /// What is said of an app that is switched off and that a register left out. It is wrong only when
    /// an entry of ours is there or may be.
    /// </summary>
    /// <remarks>
    /// An <c>unregister</c> then follows, and its answer takes the place of this one
    /// (<see cref="RegistrationRuns"/>). This one stands where that run was not made.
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

    /// <summary>
    /// What one app's result amounts to, in BrowserAI's words with RegisterAI's own beside them.
    /// </summary>
    /// <remarks>
    /// A later RegisterAI can add an action within its schema. An action not known here is judged by
    /// the entry afterwards: as asked and without an error is a change that was made, and anything else
    /// is one that was not.
    /// </remarks>
    private static RegistrationReport ReportOn(ToolResult result, bool removing, bool switchedOff, bool toTakeOut, string command, ILogger logger)
    {
        var name = result.App.DisplayName;
        var where = result.Before.Command ?? "<an entry with no local command>";

        // RegisterAI exits with 0 all the same when an entry names a file that is not there.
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

            // An entry of another program that came between the register and the unregister is told the way one
            // that was there before is.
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

    /// <summary>
    /// A change that was not made, with RegisterAI's own line for doing it by hand where that helps.
    /// </summary>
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

    /// <summary>
    /// RegisterAI's line for a failed change, where running it does what was asked and no more;
    /// otherwise <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// The line that adds fits only an app that has no entry: over an existing one it writes a new
    /// entry, and what a person set in the old one is lost. The line that removes fits only an entry
    /// that is ours or may be: where none is left, it could take out another program's.
    /// </remarks>
    private static string? ByHand(ToolResult result, bool removing) =>
        result.Manual is { Length: > 0 } line
        && (removing ? result.After.State is "ours" or "ours-stale" or "unreadable" : result.After.State is "absent")
            ? line
            : null;

    /// <summary>
    /// Whether RegisterAI's sentence already holds everything the app printed: it carries up to 300
    /// characters of it, on one line.
    /// </summary>
    private static bool Repeats(string error, string printed) =>
        error.Contains(string.Join(' ', printed.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).TrimEnd('.'), StringComparison.Ordinal);

    /// <summary>The sentence for an entry another install wrote.</summary>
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

    /// <summary>
    /// What a person is told after a run that says nothing about any app. No app is known here, so for
    /// a removal it names the entry and no command to run.
    /// </summary>
    private static string NotDone(string why, bool removing) =>
        removing
            ? $"{why} BrowserAI may still be registered with an AI app: an entry named '{ServerName}' in that app's own settings is what to take out."
            : $"{why} BrowserAI is installed and working; whether an AI app points at it is not known, and BrowserAI's next start tries again.";
}

/// <summary>The log messages of the registration.</summary>
internal static partial class RegistrationLog
{

    /// <summary>The entry was written.</summary>
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "Registered '{Server}' with {App} as a user-scoped MCP server pointing at {Command}, using {Client}. It is available in every repository and needs no file in any of them.")]
    public static partial void Registered(ILogger logger, string server, string app, string command, string client);

    /// <summary>An entry was already there and was left alone.</summary>
    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Information,
        Message = "'{Server}' is already registered with {App}, so nothing was changed there. This build would have pointed it at {Command}; a registration that already does is never rewritten, because any arguments on it may not be ours.")]
    public static partial void AlreadyRegistered(ILogger logger, string server, string app, string command);

    /// <summary>The entry was removed.</summary>
    [LoggerMessage(
        EventId = 3,
        Level = LogLevel.Information,
        Message = "Removed '{Server}' from {App}'s user-scoped MCP servers.")]
    public static partial void Unregistered(ILogger logger, string server, string app);

    /// <summary>An entry of ours named a file that is not there any more, and names this install's now.</summary>
    [LoggerMessage(
        EventId = 11,
        Level = LogLevel.Information,
        Message = "Repaired the MCP registration with {App}: it named '{Was}', and now names '{Now}'.")]
    public static partial void Repairing(ILogger logger, string app, string was, string now);

    /// <summary>There was nothing to remove.</summary>
    [LoggerMessage(
        EventId = 4,
        Level = LogLevel.Information,
        Message = "There was no '{Server}' registered with {App} to remove. Nothing is wrong: this is what uninstalling a BrowserAI that was already unregistered looks like.")]
    public static partial void NothingToUnregister(ILogger logger, string server, string app);

    /// <summary>An app is switched off, and no entry of ours is in it.</summary>
    [LoggerMessage(
        EventId = 39,
        Level = LogLevel.Information,
        Message = "BrowserAI is switched off for {App}, and there was no entry named '{Server}' there to remove.")]
    public static partial void NothingOfOursIn(ILogger logger, string app, string server);

    /// <summary>What a pass took out, or could not, was not written into the settings.</summary>
    [LoggerMessage(
        EventId = 40,
        Level = LogLevel.Warning,
        Message = "BrowserAI could not write into '{Path}' which apps it still has to be taken out of. The next start looks again in those the file names.")]
    public static partial void NotSettled(ILogger logger, string path, Exception failure);

    /// <summary>A person reset settings that could not be read.</summary>
    [LoggerMessage(
        EventId = 41,
        Level = LogLevel.Information,
        Message = "BrowserAI's settings in '{Path}' could not be read and were reset to the defaults on the page. The old file is kept as '{Kept}'.")]
    public static partial void SettingsReset(ILogger logger, string path, string kept);

    /// <summary>A person asked for a reset, and the file could not be moved.</summary>
    [LoggerMessage(
        EventId = 42,
        Level = LogLevel.Warning,
        Message = "BrowserAI's settings in '{Path}' could not be reset, because the file could not be moved. Nothing has changed.")]
    public static partial void SettingsNotReset(ILogger logger, string path, Exception failure);

    /// <summary>
    /// One app is not on this PC. This is ordinary, because every run asks about every app RegisterAI
    /// knows; none at all is <see cref="NoAppFound"/>.
    /// </summary>
    [LoggerMessage(
        EventId = 5,
        Level = LogLevel.Information,
        Message = "{App} was not found, so BrowserAI has not registered itself with it. BrowserAI's first start that finds it does.")]
    public static partial void NoClient(ILogger logger, string app);

    /// <summary>A removal found no app to remove BrowserAI from.</summary>
    [LoggerMessage(
        EventId = 12,
        Level = LogLevel.Information,
        Message = "{App} was not found, so there is nothing to remove BrowserAI from there, and nothing was changed.")]
    public static partial void NoClientToRemoveFrom(ILogger logger, string app);

    /// <summary>A removal that the app did not do.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="app">The app's name.</param>
    /// <param name="said">What happened, in the app's own words where it had any.</param>
    /// <param name="left">Whether an entry of BrowserAI's is still there, in one sentence.</param>
    /// <param name="byHand">
    /// The sentence with the line that removes the entry by hand, starting with a space, or nothing.
    /// </param>
    [LoggerMessage(
        EventId = 13,
        Level = LogLevel.Error,
        Message = "BrowserAI could not unregister itself from {App}. {Said} {Left}{ByHand}")]
    public static partial void RemovalFailed(ILogger logger, string app, string said, string left, string byHand);

    /// <summary>BrowserAI refused to register, or to touch an entry.</summary>
    [LoggerMessage(
        EventId = 6,
        Level = LogLevel.Error,
        Message = "BrowserAI refused to register itself. {Refusal}")]
    public static partial void Refused(ILogger logger, string refusal);

    /// <summary>A registration that the app did not do.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="app">The app's name.</param>
    /// <param name="said">What happened, in the app's own words where it had any.</param>
    /// <param name="missing">What leads to the end of the sentence.</param>
    /// <param name="byHand">
    /// The sentence with the line that registers by hand, starting with a space, or nothing.
    /// </param>
    [LoggerMessage(
        EventId = 7,
        Level = LogLevel.Error,
        Message = "BrowserAI could not register itself with {App}. {Said} BrowserAI is installed and working{Missing} BrowserAI's next start tries again.{ByHand}")]
    public static partial void Failed(ILogger logger, string app, string said, string missing, string byHand);

    /// <summary>The pass threw.</summary>
    [LoggerMessage(
        EventId = 8,
        Level = LogLevel.Error,
        Message = "The MCP registration pass threw. The install itself is unaffected -- a hook that throws breaks an installer, so this is caught here and reported instead.")]
    public static partial void PassFailed(ILogger logger, Exception failure);

    /// <summary>Where the record is, and what it says of each app.</summary>
    [LoggerMessage(
        EventId = 9,
        Level = LogLevel.Information,
        Message = "MCP registration state is at {Path}: {Outcomes}")]
    public static partial void RecordWritten(ILogger logger, string path, string outcomes);

    /// <summary>The record could not be written.</summary>
    [LoggerMessage(
        EventId = 10,
        Level = LogLevel.Warning,
        Message = "The MCP registration record at {Path} could not be written. The log record above is the only account of what happened.")]
    public static partial void RecordNotWritten(ILogger logger, string path, Exception failure);

    /// <summary>A kept entry's settings were written.</summary>
    [LoggerMessage(
        EventId = 16,
        Level = LogLevel.Information,
        Message = "The '{Server}' entry in {App} was kept and its settings were written; its approval reads '{Approval}' now.")]
    public static partial void SettingsWritten(ILogger logger, string server, string app, string approval);

    /// <summary>Every app's entry was as the settings say, and nothing was written.</summary>
    [LoggerMessage(
        EventId = 17,
        Level = LogLevel.Information,
        Message = "RegisterAI had nothing to change in any AI app ({Intent}), so nothing was written.")]
    public static partial void InStep(ILogger logger, RegistrationIntent intent);

    /// <summary>A pass looked at no app, and why.</summary>
    [LoggerMessage(
        EventId = 18,
        Level = LogLevel.Information,
        Message = "BrowserAI's settings were not followed ({Intent}): {Why}")]
    public static partial void NotFollowed(ILogger logger, RegistrationIntent intent, string why);

    /// <summary>The settings could not be read, so nothing changes until they can.</summary>
    [LoggerMessage(
        EventId = 19,
        Level = LogLevel.Warning,
        Message = "BrowserAI's settings could not be read, so nothing was set up or removed ({Intent}): {Why}")]
    public static partial void SettingsUnreadable(ILogger logger, RegistrationIntent intent, string why);

    /// <summary>A build that is not installed sets nothing up.</summary>
    [LoggerMessage(
        EventId = 20,
        Level = LogLevel.Debug,
        Message = "This BrowserAI is not installed, so no app's entry is set up or removed: {Refusal}")]
    public static partial void NotInstalledFollowsNothing(ILogger logger, string refusal);

    /// <summary>
    /// This pass waits for one of another process. It is logged before the wait, so that a log that
    /// ends inside one says what it waited for.
    /// </summary>
    [LoggerMessage(
        EventId = 25,
        Level = LogLevel.Information,
        Message = "Another set-up of the AI apps is under way in this install, so this one ({Intent}) waits for it, for at most {Seconds:0} s.")]
    public static partial void WaitingForAnotherPass(ILogger logger, RegistrationIntent intent, double seconds);

    /// <summary>An uninstall that goes on beside another pass, which did not end in time.</summary>
    [LoggerMessage(
        EventId = 26,
        Level = LogLevel.Warning,
        Message = "The uninstall removes BrowserAI from the AI apps without waiting any longer: {Why}. An entry named 'browserai' that the other one adds after this stays behind in that app's own settings.")]
    public static partial void UninstallNotWaiting(ILogger logger, string why);

    /// <summary>An install or an update that goes on beside another pass, which did not end in time.</summary>
    [LoggerMessage(
        EventId = 27,
        Level = LogLevel.Warning,
        Message = "The {Intent} goes on without waiting any longer: {Why}. BrowserAI's next start makes every app's entry follow BrowserAI's settings, whichever of the two wrote it last.")]
    public static partial void HookNotWaiting(ILogger logger, RegistrationIntent intent, string why);

    /// <summary>This pass took the lock over from one that ended without letting it go.</summary>
    [LoggerMessage(
        EventId = 28,
        Level = LogLevel.Warning,
        Message = "The BrowserAI that was setting the AI apps up in this install ended before it had finished, so this one ({Intent}) takes over.")]
    public static partial void OtherPassDied(ILogger logger, RegistrationIntent intent);

    /// <summary>
    /// A RegisterAI that another process of this install started still runs. It is logged before the
    /// wait for it.
    /// </summary>
    [LoggerMessage(
        EventId = 29,
        Level = LogLevel.Warning,
        Message = "A RegisterAI that another BrowserAI of this install started still runs (pid {ProcessId}, started {Started:o}), so this set-up ({Intent}) waits for it, for at most {Seconds:0} s.")]
    public static partial void RunLeftBehind(ILogger logger, int processId, DateTimeOffset started, RegistrationIntent intent, double seconds);

    /// <summary>Such a run did not end within the wait.</summary>
    [LoggerMessage(
        EventId = 30,
        Level = LogLevel.Warning,
        Message = "The RegisterAI with pid {ProcessId} still runs, and this set-up ({Intent}) goes on without waiting any longer. If it changes an app's entry after this, BrowserAI's next start makes that entry follow BrowserAI's settings.")]
    public static partial void RunOutlastsTheWait(ILogger logger, int processId, RegistrationIntent intent);

    /// <summary>Such a run has taken longer than a run may, and is not waited for.</summary>
    [LoggerMessage(
        EventId = 33,
        Level = LogLevel.Warning,
        Message = "A RegisterAI of this install that started {Started:o} (pid {ProcessId}) should have ended long ago, so it hangs, and this set-up ({Intent}) does not wait for it.")]
    public static partial void RunHangs(ILogger logger, int processId, DateTimeOffset started, RegistrationIntent intent);

    /// <summary>Whether another RegisterAI runs could not be read.</summary>
    [LoggerMessage(
        EventId = 31,
        Level = LogLevel.Warning,
        Message = "BrowserAI could not see whether another RegisterAI of this install still runs, so this set-up ({Intent}) goes on without waiting for one.")]
    public static partial void RunsNotRead(ILogger logger, RegistrationIntent intent, Exception failure);

    /// <summary>A pass that begins later, because the installer may be about to end this BrowserAI.</summary>
    [LoggerMessage(
        EventId = 32,
        Level = LogLevel.Information,
        Message = "This set-up ({Intent}) begins in {Seconds:0.0} s: another one, or a hook of the installer, has only just ended, and the installer ends every BrowserAI of this install after a hook.")]
    public static partial void BeginsLater(ILogger logger, RegistrationIntent intent, double seconds);

    /// <summary>
    /// A run made the change, and something beside the entry, such as its approval, is not as asked.
    /// </summary>
    [LoggerMessage(
        EventId = 34,
        Level = LogLevel.Warning,
        Message = "BrowserAI's entry in {App} was handled, and not all of it is as asked: {Error}")]
    public static partial void NotAllAsAsked(ILogger logger, string app, string error);

    /// <summary>Something RegisterAI advises about one app, in its own words.</summary>
    [LoggerMessage(
        EventId = 35,
        Level = LogLevel.Information,
        Message = "RegisterAI about {App}: {Advice}")]
    public static partial void Advised(ILogger logger, string app, string advice);

    /// <summary>A run that says nothing about any app.</summary>
    [LoggerMessage(
        EventId = 36,
        Level = LogLevel.Error,
        Message = "BrowserAI's registration with the AI apps ({Intent}) was not done. {Problem}")]
    public static partial void NoAnswer(ILogger logger, RegistrationIntent intent, string problem);

    /// <summary>
    /// None of the apps RegisterAI knows is on this PC. A warning, because no app can reach this
    /// BrowserAI.
    /// </summary>
    [LoggerMessage(
        EventId = 37,
        Level = LogLevel.Warning,
        Message = "None of the AI apps RegisterAI knows was found ({Intent}), so nothing points at BrowserAI. It is installed and working, and its first start that finds an app registers itself with it.")]
    public static partial void NoAppFound(ILogger logger, RegistrationIntent intent);

    /// <summary>RegisterAI reported an action by a word this version does not know.</summary>
    [LoggerMessage(
        EventId = 38,
        Level = LogLevel.Information,
        Message = "RegisterAI reports '{Action}' for {App}, a word this BrowserAI does not know; the entry there reads as asked.")]
    public static partial void DoneOtherwise(ILogger logger, string app, string action);
}
