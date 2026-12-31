// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Registration;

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

    /// <summary>The option that tells RegisterAI how long the call of one app may take.</summary>
    public const string TimeoutOption = "--timeout";

    /// <summary>What is said after a run that failed, which holds for every run but one.</summary>
    private const string TriesAgain = "BrowserAI tries again by itself, at its next start at the latest.";

    /// <summary>
    /// What is said in its place after a run that writes an entry of ours anew, for the button on an app's card. No
    /// other run does that, and none undoes what a person edited in one.
    /// </summary>
    private const string PressAgain = "BrowserAI's next start sets up an entry that is missing or out of date, but undoes no edit in one. Look at the app's card, and press its button again if that is still needed.";

    /// <summary>RegisterAI's <c>--timeout</c> where nothing outside BrowserAI limits the wait.</summary>
    public static TimeSpan ToolTimeout { get; } = ProcessBounds.RegisterAiTimeout;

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
    /// <param name="stopped">
    /// Asked right before RegisterAI is started, because the read of the program and the starts ahead of this one can take
    /// seconds: why the run may not be made any more, or <see langword="null"/> to go on.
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
        IReadOnlySet<string>? toTakeOut = null,
        Func<string?>? stopped = null)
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
            // What is taken out starts nothing, so the program need not be read for it: no later pass makes up for an
            // uninstall that did not do it.
            var resolution = removing && RegistrationTarget.NamedBy(imagePath) is { } named
                ? new RegistrationResolution(named, string.Empty)
                : await RegistrationTarget.ResolveAsync(imagePath).ConfigureAwait(false);

            if (resolution.Target is not { } target)
            {
                RegistrationLog.Refused(logger, resolution.Refusal);
                return RegistrationPass.NotDone(resolution.Refusal, resolution.MayPass);
            }

            var verb = removing ? "unregister" : "register";
            var run = await tool.RunAsync(
                Arguments(verb, apps, target.InstallRoot, replace, target.Command, commandArguments ?? target.Arguments, limit.Timeout, removing ? null : toolApproval, removing ? null : leftOut),
                limit.Wait,
                stopped ?? (static () => null)).ConfigureAwait(false);

            if (run.Stopped is { } stop)
            {
                return RegistrationPass.StoppedBy(stop);
            }

            if (!ToolDocuments.TryRead(run, out var document, out var problem))
            {
                return Unanswered(tool, problem, intent, removing, replace, logger);
            }

            // Exit code 1 with a reason for the whole run and no result is a run that did nothing.
            if (document!.Results.Count is 0)
            {
                return Unanswered(tool, document.Error is { Length: > 0 } error ? $"it said {error.TrimEnd('.')}" : "its answer named no app", intent, removing, replace, logger);
            }

            var quiet = ChangedNothing(document);

            // An unregister that names its apps is for apps a person switched off: an uninstall names none.
            var switchedOff = removing && apps is not null;

            return new RegistrationPass(
                [.. document.Results.Select(result => new ClientRegistration(result.App.Key, result.App.DisplayName, ReportOn(result, removing, replace, switchedOff, isToTakeOut(result), target.Command, quiet && !switchedOff ? NullLogger.Instance : logger)))],
                Problem: null,
                quiet,
                Removals: removing ? null : document.Results.Where(static result => result.Action is LeftOutAction).ToDictionary(static result => result.App.Key, isToTakeOut, StringComparer.Ordinal),
                TryAgain: document.Results.Any(static result => result is { Error: not null, MayPass: true }));
        }
#pragma warning disable CA1031 // The hook boundary: a failure is a log line and a record on disk, and never an exception into the installer.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            RegistrationLog.PassFailed(logger, failure);

            return RegistrationPass.NotDone(NotDone($"The registration pass failed: {failure.Message.TrimEnd('.')}.", removing, replace), tryAgain: true);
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

        arguments.AddRange([TimeoutOption, (timeout ?? ToolTimeout).TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)]);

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
    private static RegistrationReport ReportOn(ToolResult result, bool removing, bool replace, bool switchedOff, bool toTakeOut, string command, ILogger logger)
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
                return Failed(result, removing, replace, command, logger);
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
    private static RegistrationReport Failed(ToolResult result, bool removing, bool replace, string command, ILogger logger)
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

        var next = replace ? PressAgain : TriesAgain;

        RegistrationLog.Failed(logger, name, said, missing, next, byHand);

        return new RegistrationReport(
            RegistrationStatus.Failed,
            $"BrowserAI could not register itself with {name}. {said} BrowserAI is installed and working{missing} {next}{byHand}",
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
    private static RegistrationPass Unanswered(IRegisterAi tool, string problem, RegistrationIntent intent, bool removing, bool replace, ILogger logger)
    {
        var sentence = NotDone($"RegisterAI at '{tool.Executable}' gave no answer: {problem.TrimEnd('.')}.", removing, replace);

        RegistrationLog.NoAnswer(logger, intent, sentence);
        return RegistrationPass.NotDone(sentence, tryAgain: true);
    }

    /// <summary>
    /// What a person is told after a run that says nothing about any app. No app is known here, so for
    /// a removal it names the entry and no command to run.
    /// </summary>
    private static string NotDone(string why, bool removing, bool replace) =>
        removing
            ? $"{why} BrowserAI may still be registered with an AI app: an entry named '{ServerName}' in that app's own settings is what to take out."
            : $"{why} BrowserAI is installed and working; whether an AI app points at it is not known{(replace ? $". {PressAgain}" : $", and {TriesAgain}")}";
}
