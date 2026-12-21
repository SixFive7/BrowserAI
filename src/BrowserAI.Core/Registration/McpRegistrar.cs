// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using Microsoft.Extensions.Logging;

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
    /// A start of the background program: each client's entry is made to follow BrowserAI's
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
    /// This machine has no client command line, so there is nothing to register
    /// with. Ordinary, and logged, not failed.
    /// </summary>
    ClientNotFound,

    /// <summary>
    /// BrowserAI refused to register the path it was asked about -- the execution
    /// stub, or anything else outside <c>current\</c>.
    /// </summary>
    Refused,

    /// <summary>The client was there, ran, and did not do what was asked.</summary>
    Failed,
}

/// <summary>What a registration pass did, in the form the record file stores.</summary>
/// <param name="Status">The conclusion.</param>
/// <param name="Detail">
/// One sentence a person can act on, carrying the client's own words when it had
/// any and the manual command when the pass failed.
/// </param>
/// <param name="ClientPath">The client executable that was used, when one was found.</param>
/// <param name="Command">The path that was, or would have been, registered.</param>
/// <param name="ResolvesTo">
/// The file the entry resolves to afterwards, as RegisterAI reported it, when it
/// reported one. Added 2026-10-03, for the sentence after a Codex project
/// registration, which names what its bare name finds.
/// </param>
/// <param name="ToolApproval">
/// What the entry reads about its approval afterwards, as RegisterAI reported it
/// (<see cref="ToolEntry.ToolApproval"/>), or <see langword="null"/>. Added 2026-12-21.
/// </param>
/// <param name="Advice">What RegisterAI advised about the run, or <see langword="null"/> for nothing. Added 2026-12-21.</param>
internal sealed record RegistrationReport(
    RegistrationStatus Status,
    string Detail,
    string? ClientPath,
    string? Command,
    string? ResolvesTo = null,
    string? ToolApproval = null,
    IReadOnlyList<ToolAdvice>? Advice = null)
{
    /// <summary>
    /// Whether the pass left the machine in the state it was asked for.
    /// </summary>
    /// <remarks>
    /// <see cref="RegistrationStatus.ClientNotFound"/> counts: a machine with no
    /// MCP client is correctly configured for the client it does not have. Only
    /// <see cref="RegistrationStatus.Failed"/> and
    /// <see cref="RegistrationStatus.Refused"/> are wrong.
    /// </remarks>
    public bool IsWhatWasAskedFor => Status is not (RegistrationStatus.Failed or RegistrationStatus.Refused);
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
    /// <summary>Where nothing outside BrowserAI limits the wait: the page, the status read, a folder link and the pass every start of the background runs.</summary>
    /// <remarks><i>Corrected 2026-12-21 (previously "and the background's pass after an update"), the maintainer's 229.</i></remarks>
    public static RegistrationBudget Unbounded { get; } = new(ProcessBounds.RegisterAiTimeout, ProcessBounds.RegisterAiBudget);

    /// <summary>The install hook, inside Velopack's 30 s with the sign-in task after it.</summary>
    public static RegistrationBudget Install { get; } = new(ProcessBounds.RegisterAiInstallTimeout, ProcessBounds.RegisterAiInstallBudget);

    /// <summary>The least the uninstall hook gives a run: what is left once the background's stop has taken its whole bound.</summary>
    public static RegistrationBudget Uninstall { get; } = new(ProcessBounds.RegisterAiUninstallTimeout, ProcessBounds.RegisterAiUninstallBudget);

    /// <summary>
    /// What the uninstall hook gives a run once the background's stop has taken
    /// <paramref name="elapsed"/> of Velopack's 60 s: what is left after the sign-in task's
    /// removal and <see cref="ProcessBounds.HookMargin"/>, never less than
    /// <see cref="Uninstall"/> and never more than <see cref="Unbounded"/>.
    /// </summary>
    /// <param name="elapsed">How long the hook has run when the registration starts.</param>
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
/// command line program."</i></b> RegisterAI reads each client's entry, decides whether
/// it is this install's own, runs the client's own <c>mcp add</c> or <c>mcp remove</c>,
/// reads the entry back, and writes one JSON document saying so. What stays here is
/// what makes it BrowserAI's: which executable may be registered
/// (<see cref="RegistrationTarget"/>), the install root that makes an entry ours, the
/// command each client is given, the sentences a person reads and the record on disk.
/// </para>
/// <para>
/// <b>One run per hook, both clients in it.</b> RegisterAI is given
/// <see cref="ToolTimeout"/> for the whole run, which bounds both clients together;
/// two client calls of ten seconds each used to be able to outlast the fifteen the
/// update hook gets. ⚠️ <i>Since 2026-11-18, the maintainer's 174</i>: a caller passes its
/// own <see cref="RegistrationBudget"/>, a hook one sized against Velopack's limit for it,
/// and the update hook runs no pass at all: every start of the background follows the
/// settings with RegisterAI's own budget (<see cref="SettingsRegistration"/>). <i>Corrected
/// 2026-12-21 (previously "(<c>AfterUpdateRegistration</c>)"), when that pass replaced the one
/// the first start after an update ran.</i>
/// </para>
/// <para>
/// ⚠️ <b>One behaviour changed with the switch, by the maintainer's decision Q347,
/// verbatim: <i>"Q347 a"</i>.</b> An install over an entry of ours that already names
/// this server leaves it as it is, arguments a person added included; until
/// 2026-10-03 an install removed and re-added it. The window's <i>Register again</i>
/// is the explicit rewrite, and passes <c>--replace</c>.
/// </para>
/// </remarks>
internal static class McpRegistrar
{
    /// <summary>The name every client is given, and the prefix of every tool the model sees.</summary>
    public const string ServerName = "browserai";

    /// <summary>
    /// The budget RegisterAI is given for one run, as <c>--timeout</c>: both clients,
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

    /// <summary>Runs one user-scope pass for one client.</summary>
    /// <param name="who">The client.</param>
    /// <param name="intent">Which lifecycle event or click is asking.</param>
    /// <param name="imagePath">This process's own image, which decides the command.</param>
    /// <param name="tool">RegisterAI.</param>
    /// <param name="logger">Where the pass reports.</param>
    /// <param name="replace">Whether an entry of ours that already matches is rewritten.</param>
    /// <param name="commandArguments">The arguments the command is registered with, or <see langword="null"/> for the target's own, <c>--mcp</c>.</param>
    /// <param name="budget">What the run may take, or <see langword="null"/> for <see cref="RegistrationBudget.Unbounded"/>.</param>
    /// <param name="toolApproval">The word a register hands RegisterAI as <c>--tool-approval</c>, or <see langword="null"/> to leave it out (<see cref="RegistrationSettings.ApprovalWord"/>).</param>
    /// <returns>What happened. Never <see langword="null"/>, never throws.</returns>
    public static async Task<RegistrationReport> ApplyAsync(
        RegistrationClient who,
        RegistrationIntent intent,
        string? imagePath,
        IRegisterAi tool,
        ILogger logger,
        bool replace = false,
        IReadOnlyList<string>? commandArguments = null,
        RegistrationBudget? budget = null,
        string? toolApproval = null)
    {
        ArgumentNullException.ThrowIfNull(who);

        return (await ApplyAsync([who], intent, imagePath, tool, logger, replace, commandArguments, budget, toolApproval).ConfigureAwait(false))[0].Report;
    }

    /// <summary>Runs one user-scope pass for several clients, with one run of RegisterAI.</summary>
    /// <param name="clients">The clients, in the order the record lists them.</param>
    /// <param name="intent">Which lifecycle event or click is asking.</param>
    /// <param name="imagePath">This process's own image, which decides the command.</param>
    /// <param name="tool">RegisterAI.</param>
    /// <param name="logger">Where the pass reports.</param>
    /// <param name="replace">Whether an entry of ours that already matches is rewritten.</param>
    /// <param name="commandArguments">The arguments the command is registered with, or <see langword="null"/> for the target's own, <c>--mcp</c>.</param>
    /// <param name="budget">What the run may take, or <see langword="null"/> for <see cref="RegistrationBudget.Unbounded"/>.</param>
    /// <param name="toolApproval">
    /// The word a register hands RegisterAI as <c>--tool-approval</c>, or <see langword="null"/>
    /// to leave it out. Every register carries it, for every client and scope, since
    /// 2026-12-21 (231 b and 232 b): RegisterAI takes it where it has nothing to set. An
    /// unregister never carries it.
    /// </param>
    /// <returns>One pass per client, in the order given. Never throws.</returns>
    public static async Task<IReadOnlyList<ClientRegistration>> ApplyAsync(
        IReadOnlyList<RegistrationClient> clients,
        RegistrationIntent intent,
        string? imagePath,
        IRegisterAi tool,
        ILogger logger,
        bool replace = false,
        IReadOnlyList<string>? commandArguments = null,
        RegistrationBudget? budget = null,
        string? toolApproval = null)
    {
        var limit = budget ?? RegistrationBudget.Unbounded;

        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(logger);

        // No client asked about is no run at all: RegisterAI would refuse a
        // register that names none, and there is nothing to report either way.
        if (clients.Count is 0)
        {
            return [];
        }

        try
        {
            var resolution = await RegistrationTarget.ResolveAsync(imagePath).ConfigureAwait(false);

            if (resolution.Target is not { } target)
            {
                var refusal = resolution.Refusal;

                RegistrationLog.Refused(logger, refusal);
                return [.. clients.Select(who => new ClientRegistration(who.Key, who.DisplayName, new RegistrationReport(RegistrationStatus.Refused, refusal, null, imagePath)))];
            }

            var command = target.Command;
            var arguments = commandArguments ?? target.Arguments;
            var verb = intent is RegistrationIntent.Uninstall ? "unregister" : "register";
            var run = await tool.RunAsync(
                Arguments(verb, clients, "user", project: null, target.InstallRoot, replace, pathFolder: null, command, arguments, limit.Timeout, verb is "register" ? toolApproval : null),
                limit.Wait).ConfigureAwait(false);

            if (!ToolDocuments.TryRead(run, out var document, out var problem))
            {
                return [.. clients.Select(who => new ClientRegistration(who.Key, who.DisplayName, ToolFailed(who, tool, problem, verb, command, arguments, logger, removing: intent is RegistrationIntent.Uninstall)))];
            }

            return
            [
                .. clients.Select(who => new ClientRegistration(
                    who.Key,
                    who.DisplayName,
                    document!.For(who.ToolId) is { } result
                        ? UserReport(who, intent, result, command, arguments, logger)
                        : ToolFailed(who, tool, $"its answer carried nothing about {who.DisplayName}", verb, command, arguments, logger, removing: intent is RegistrationIntent.Uninstall))),
            ];
        }
#pragma warning disable CA1031 // The hook boundary. A registration failure is a log line, a record on disk and an install that still succeeds, never an exception into the installer.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            RegistrationLog.PassFailed(logger, failure);

            return
            [
                .. clients.Select(who => new ClientRegistration(
                    who.Key,
                    who.DisplayName,
                    new RegistrationReport(
                        RegistrationStatus.Failed,

                        // A removal is told the line that removes the entry, round 2 of the
                        // texts review, 2026-10-10 (previously every intent was told it was
                        // not registered and given the line that registers it).
                        intent is RegistrationIntent.Uninstall
                            // The texts polish, 2026-10-10, page #171 (previously "The
                            // unregistration pass threw: ...; remove it by hand with:").
                            ? $"Unregistering BrowserAI failed: {failure.Message.TrimEnd('.')}. BrowserAI may still be registered with {who.DisplayName}. To remove it by hand, run: {who.ManualRemoveCommand}"
                            : $"The registration pass threw: {failure.Message}. BrowserAI is installed and is not registered with {who.DisplayName}; register it by hand with: {who.ManualCommandFor(imagePath ?? "<the installed BrowserAI.exe>", commandArguments ?? [RegistrationTarget.McpArgument])}",
                        null,
                        imagePath))),
            ];
        }
    }

    /// <summary>One pass against a repository's own configuration, in either direction, through RegisterAI.</summary>
    /// <param name="who">The client to write to.</param>
    /// <param name="register">Whether to add or to remove.</param>
    /// <param name="project">The repository root.</param>
    /// <param name="imagePath">This process's own image, which decides what may be registered.</param>
    /// <param name="tool">RegisterAI.</param>
    /// <param name="logger">Where the pass reports.</param>
    /// <param name="commandToRegister">
    /// What to write, or <see langword="null"/> for this client's own spelling of the
    /// server (<see cref="RegistrationClient.ProjectCommandFor"/>).
    /// </param>
    /// <param name="toolApproval">
    /// The word a register hands RegisterAI as <c>--tool-approval</c>, or <see langword="null"/>
    /// to leave it out: a project's entry carries the approval too, since 2026-12-21 (232 b).
    /// </param>
    /// <returns>What happened. Never <see langword="null"/>, never throws.</returns>
    public static async Task<RegistrationReport> ApplyToProjectAsync(
        RegistrationClient who,
        bool register,
        string project,
        string? imagePath,
        IRegisterAi tool,
        ILogger logger,
        string? commandToRegister = null,
        string? toolApproval = null)
    {
        ArgumentNullException.ThrowIfNull(who);
        ArgumentException.ThrowIfNullOrWhiteSpace(project);
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(logger);

        try
        {
            var resolution = await RegistrationTarget.ResolveAsync(imagePath).ConfigureAwait(false);

            if (resolution.Target is not { } target)
            {
                RegistrationLog.Refused(logger, resolution.Refusal);
                return new RegistrationReport(RegistrationStatus.Refused, resolution.Refusal, null, imagePath);
            }

            var command = commandToRegister is { Length: > 0 } spelled ? spelled : who.ProjectCommandFor(target.Command, target.InstallRoot).Command;
            var verb = register ? "register" : "unregister";

            // A bare name is found through the PATH, so RegisterAI is told which
            // folder that has to be: the install's current\, which the hooks put on
            // the user's PATH (Q294 b).
            var pathFolder = register && IsBareName(command) ? Path.GetDirectoryName(target.Command) : null;

            var run = await tool.RunAsync(
                Arguments(verb, [who], "project", project, target.InstallRoot, replace: false, pathFolder, command, target.Arguments, toolApproval: register ? toolApproval : null),
                ToolBudget).ConfigureAwait(false);

            // ⚠️ A project's own advice when nothing could be read back, since 2026-10-10
            // (previously ToolFailed, which offers the user-scope lines).
            if (!ToolDocuments.TryRead(run, out var document, out var problem))
            {
                return ProjectNotDone(who, register, project, who.ProjectFileIn(project), $"RegisterAI at '{tool.Executable}' gave no answer: {problem}.", command, target.Arguments, logger);
            }

            return document!.For(who.ToolId) is { } result
                ? ProjectReport(who, register, project, result, command, target.Arguments, logger)
                : ProjectNotDone(who, register, project, who.ProjectFileIn(project), $"RegisterAI at '{tool.Executable}' gave no answer: its answer carried nothing about {who.DisplayName}.", command, target.Arguments, logger);
        }
#pragma warning disable CA1031 // Same boundary as Apply: a registration failure is a report, never an exception into a click handler.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            RegistrationLog.PassFailed(logger, failure);

            return new RegistrationReport(
                RegistrationStatus.Failed,
                $"The project registration pass threw: {failure.Message}. Nothing in '{project}' was changed by BrowserAI.",
                null,
                imagePath);
        }
    }

    /// <summary>The command line one run is given.</summary>
    /// <param name="verb">status, register or unregister.</param>
    /// <param name="clients">The clients asked about.</param>
    /// <param name="scope">user or project.</param>
    /// <param name="project">The repository, for project scope.</param>
    /// <param name="ownedRoot">The install root under which an entry is ours, or null.</param>
    /// <param name="replace">Whether an entry of ours that already matches is rewritten.</param>
    /// <param name="pathFolder">The folder a bare command is found in, or null.</param>
    /// <param name="command">The server's command, or null.</param>
    /// <param name="commandArguments">
    /// What the command is started with, after it: <see cref="RegistrationTarget.Arguments"/>
    /// when registering, since 2026-10-08 (D7 a, <c>--mcp</c>), and nothing for a read.
    /// </param>
    /// <param name="timeout">RegisterAI's <c>--timeout</c>, or <see langword="null"/> for <see cref="ToolTimeout"/>.</param>
    /// <param name="toolApproval">RegisterAI's <c>--tool-approval</c>, or <see langword="null"/> to leave it out.</param>
    /// <returns>The arguments, one element each.</returns>
    internal static List<string> Arguments(
        string verb,
        IReadOnlyList<RegistrationClient> clients,
        string scope,
        string? project,
        string? ownedRoot,
        bool replace,
        string? pathFolder,
        string? command,
        IReadOnlyList<string>? commandArguments = null,
        TimeSpan? timeout = null,
        string? toolApproval = null)
    {
        ArgumentNullException.ThrowIfNull(clients);

        var arguments = new List<string> { verb, "--name", ServerName };

        if (RegistrationClient.All.All(client => clients.Any(asked => asked.ToolId == client.ToolId)))
        {
            arguments.AddRange(["--client", "all"]);
        }
        else
        {
            foreach (var client in clients)
            {
                arguments.AddRange(["--client", client.ToolId]);
            }
        }

        arguments.AddRange(["--scope", scope]);

        if (project is { Length: > 0 })
        {
            arguments.AddRange(["--project", project]);
        }

        if (ownedRoot is { Length: > 0 })
        {
            arguments.AddRange(["--owned-root", ownedRoot]);
        }

        if (replace)
        {
            arguments.Add("--replace");
        }

        if (pathFolder is { Length: > 0 })
        {
            arguments.AddRange(["--path-folder", pathFolder]);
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

    /// <summary>Whether a command is a file name with no folder, which a client finds through PATH.</summary>
    /// <param name="command">The command.</param>
    /// <returns>Whether it names no folder at all.</returns>
    internal static bool IsBareName(string command) =>
        command.Length > 0 && command.IndexOfAny(['\\', '/', ':']) < 0;

    /// <summary>What one client's user-scope result amounts to, in BrowserAI's words.</summary>
    private static RegistrationReport UserReport(RegistrationClient who, RegistrationIntent intent, ToolResult result, string command, IReadOnlyList<string> arguments, ILogger logger)
    {
        var client = result.ClientPath;

        switch (result.Action)
        {
            case "added" or "replaced":
                if (result.Before.State is "ours-stale")
                {
                    RegistrationLog.Repairing(logger, result.Before.Command ?? "<none>", command);
                }

                RegistrationLog.Registered(logger, ServerName, command, client ?? who.Executable);

                return new RegistrationReport(
                    RegistrationStatus.Registered,
                    $"Registered '{ServerName}' with {who.DisplayName} for this user, pointing at '{command}'. It is available in every repository and wrote no file into any of them.",
                    client,
                    command,
                    ToolApproval: result.After.ToolApproval,
                    Advice: result.Advice);

            case "updated":
                RegistrationLog.SettingsWritten(logger, ServerName, who.DisplayName, result.After.ToolApproval ?? "<not read>");

                return new RegistrationReport(
                    RegistrationStatus.Updated,
                    $"'{ServerName}' is registered with {who.DisplayName} at '{result.Before.Command}' and was kept, and RegisterAI changed its settings: its approval reads '{result.After.ToolApproval ?? "<not read>"}' now.",
                    client,
                    result.Before.Command,
                    ToolApproval: result.After.ToolApproval,
                    Advice: result.Advice);

            case "removed":
                RegistrationLog.Unregistered(logger, ServerName);

                return new RegistrationReport(RegistrationStatus.Unregistered, $"Removed '{ServerName}' from {who.DisplayName} for this user.", client, command, Advice: result.Advice);

            case "none" when intent is RegistrationIntent.Uninstall:
                RegistrationLog.NothingToUnregister(logger, ServerName);

                return new RegistrationReport(
                    RegistrationStatus.NothingToUnregister,
                    $"There was no '{ServerName}' registered with {who.DisplayName} for this user to remove, which is what an uninstall of a BrowserAI somebody had already unregistered looks like.",
                    client,
                    command);

            case "none":
                RegistrationLog.AlreadyRegistered(logger, ServerName, command);

                return new RegistrationReport(
                    RegistrationStatus.AlreadyRegistered,
                    $"'{ServerName}' is already registered with {who.DisplayName} at '{result.Before.Command}' and was left exactly as it is.",
                    client,
                    result.Before.Command,
                    ToolApproval: result.After.ToolApproval,
                    Advice: result.Advice);

            default:
                return NotDone(who, intent is RegistrationIntent.Uninstall ? "unregister" : "register", result, command, arguments, logger, Foreign(who, result, command, arguments, intent is RegistrationIntent.Uninstall), removing: intent is RegistrationIntent.Uninstall);
        }
    }

    /// <summary>What one client's project-scope result amounts to, in BrowserAI's words.</summary>
    private static RegistrationReport ProjectReport(RegistrationClient who, bool register, string project, ToolResult result, string command, IReadOnlyList<string> arguments, ILogger logger)
    {
        var client = result.ClientPath;
        var file = result.Config ?? who.ProjectFileIn(project);

        switch (result.Action)
        {
            case "added" or "replaced":
                RegistrationLog.Registered(logger, ServerName, command, client ?? who.Executable);

                return new RegistrationReport(RegistrationStatus.Registered, $"Wrote '{file}' registering '{command}' for {who.DisplayName}.", client, command, result.After.ResolvesTo, result.After.ToolApproval, result.Advice);

            case "updated":
                RegistrationLog.SettingsWritten(logger, ServerName, who.DisplayName, result.After.ToolApproval ?? "<not read>");

                return new RegistrationReport(
                    RegistrationStatus.Updated,
                    $"'{file}' registers '{result.Before.Command}' for {who.DisplayName}, and it was kept; RegisterAI changed its settings, and its approval reads '{result.After.ToolApproval ?? "<not read>"}' now.",
                    client,
                    result.Before.Command,
                    result.Before.ResolvesTo,
                    result.After.ToolApproval,
                    result.Advice);

            case "removed":
                RegistrationLog.Unregistered(logger, ServerName);

                return new RegistrationReport(RegistrationStatus.Unregistered, $"Removed '{ServerName}' from '{file}' for {who.DisplayName}.", client, command);

            case "none" when !register:
                RegistrationLog.NothingToUnregister(logger, ServerName);

                return new RegistrationReport(
                    RegistrationStatus.NothingToUnregister,
                    $"There is no '{ServerName}' registered in '{project}' for {who.DisplayName} to remove.",
                    client,
                    command);

            case "none":
                RegistrationLog.AlreadyRegistered(logger, ServerName, command);

                return new RegistrationReport(
                    RegistrationStatus.AlreadyRegistered,
                    $"'{file}' already registers '{result.Before.Command}' for {who.DisplayName}, and it was left exactly as it is.",
                    client,
                    result.Before.Command,
                    result.Before.ResolvesTo);

            case "refused-foreign" or "refused-unreadable":
                return NotDone(who, register ? "register in a project" : "unregister from a project", result, command, arguments, logger, Foreign(who, result, command, arguments, !register, inProject: file));

            case "client-not-found":
                return ProjectNotDone(who, register, project, file, $"{result.Error ?? $"{who.Executable} was not found."}", command, arguments, logger, RegistrationStatus.ClientNotFound);

            default:
                return ProjectNotDone(
                    who,
                    register,
                    project,
                    file,
                    $"{result.Error ?? "RegisterAI reported the change as not done."}{(result.Said is { Length: > 0 } words ? $" What {who.Executable} printed: {words}" : string.Empty)}",
                    command,
                    arguments,
                    logger);
        }
    }

    /// <summary>A project registration or removal that was not done, with what fixes that project's own file by hand.</summary>
    /// <remarks>
    /// ⚠️ <b>The project's own advice, since 2026-10-10</b>, of the maintainer's 21 that day,
    /// verbatim: <i>"21 refusing installing into a non-standard folder so the project
    /// specific setups always resolve on every dev's pc."</i> <i>Previously</i> a removal
    /// that was not done was told the line that adds BrowserAI, and a registration the
    /// user-scope <c>claude mcp add</c> line, with <c>${LOCALAPPDATA}</c> left for the shell to
    /// expand, which registers BrowserAI for every repository and leaves the project as it
    /// was. A registration is told the entry to put into the project's file, written as the
    /// registration would have written it; a removal, to delete the <c>browserai</c> entry
    /// from it.
    /// </remarks>
    /// <param name="who">The client.</param>
    /// <param name="register">Whether it was a registration.</param>
    /// <param name="project">The project folder.</param>
    /// <param name="file">The project's file for the client.</param>
    /// <param name="said">What happened, in RegisterAI's or the client's own words where there are any.</param>
    /// <param name="command">The command the entry names.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <param name="logger">Where the pass reports.</param>
    /// <param name="status">What the pass concluded: a failure, or no client found.</param>
    /// <returns>The report.</returns>
    private static RegistrationReport ProjectNotDone(
        RegistrationClient who,
        bool register,
        string project,
        string file,
        string said,
        string command,
        IReadOnlyList<string> arguments,
        ILogger logger,
        RegistrationStatus status = RegistrationStatus.Failed)
    {
        if (register)
        {
            var entry = who.ProjectEntryFor(command, arguments);

            RegistrationLog.ProjectNotRegistered(logger, project, who.Executable, said, file, entry);

            return new RegistrationReport(
                status,
                $"BrowserAI could not register itself in '{project}' for {who.DisplayName}. {said} To add it by hand, put this entry into '{file}': {entry}",
                null,
                command);
        }

        RegistrationLog.ProjectNotUnregistered(logger, file, who.Executable, said);

        return new RegistrationReport(
            status,
            $"BrowserAI could not remove itself from '{file}' for {who.DisplayName}. {said} To remove it by hand, delete the '{ServerName}' entry from that file.",
            null,
            command);
    }

    /// <summary>The refusals, the missing client and the failure, which read the same at either scope.</summary>
    /// <remarks>
    /// ⚠️ <b>A removal at user scope is told the line that removes the entry, since
    /// 2026-10-10</b>, round 2 of the texts review: the dashboard's Unregister and the
    /// uninstall hook were given the line that registers BrowserAI, so following it put
    /// back what they had asked to remove. A project's removal keeps its line, which waits
    /// with the maintainer's answer on project registrations. ⚠️ <i>Answered 2026-10-10 by
    /// his 21, later that day</i>: a project's own failures and its missing client go to
    /// <see cref="ProjectNotDone"/>, which names the project's file, and only its refusals
    /// still come here.
    /// </remarks>
    private static RegistrationReport NotDone(RegistrationClient who, string verb, ToolResult result, string command, IReadOnlyList<string> arguments, ILogger logger, string foreign, bool removing = false)
    {
        var client = result.ClientPath;
        var manual = removing ? who.ManualRemoveCommand : who.ManualCommandFor(command, arguments);

        if (result.Action is "refused-foreign")
        {
            RegistrationLog.Refused(logger, foreign);
            return new RegistrationReport(RegistrationStatus.Refused, foreign, client, result.Before.Command);
        }

        if (result.Action is "refused-unreadable")
        {
            var unreadable = $"{result.Error ?? $"{who.DisplayName}'s configuration could not be read."} What is registered there is unknown, and BrowserAI acts on nothing it could not read.";

            RegistrationLog.Refused(logger, unreadable);
            return new RegistrationReport(RegistrationStatus.Refused, unreadable, client, command);
        }

        if (result.Action is "client-not-found")
        {
            if (removing)
            {
                RegistrationLog.NoClientToRemoveFrom(logger, who.Executable, "where RegisterAI looks");

                return new RegistrationReport(
                    RegistrationStatus.ClientNotFound,
                    // The texts polish, 2026-10-10, page #170, and the register's form
                    // below (previously each opened its second sentence with "So").
                    $"{result.Error ?? $"{who.Executable} was not found."} There is no {who.DisplayName} to remove BrowserAI from, so nothing was changed.",
                    null,
                    command);
            }

            RegistrationLog.NoClient(logger, who.Executable, "where RegisterAI looks", manual);

            return new RegistrationReport(
                RegistrationStatus.ClientNotFound,
                $"{result.Error ?? $"{who.Executable} was not found."} BrowserAI has not registered itself with {who.DisplayName}, because there is none. Install the client and run: {manual}",
                null,
                command);
        }

        var said = $"{result.Error ?? "RegisterAI reported the change as not done."}{(result.Said is { Length: > 0 } words ? $" What {who.Executable} printed: {words}" : string.Empty)}";

        if (removing)
        {
            RegistrationLog.RemovalFailed(logger, who.DisplayName, said, manual);

            return new RegistrationReport(
                RegistrationStatus.Failed,
                $"BrowserAI could not unregister itself from {who.DisplayName}. {said} The client may still point at BrowserAI. To remove it by hand, run: {manual}",
                client,
                command);
        }

        RegistrationLog.Failed(logger, verb, who.DisplayName, said, manual);

        return new RegistrationReport(
            RegistrationStatus.Failed,
            $"BrowserAI could not {verb} itself with {who.DisplayName}. {said} BrowserAI is installed and working; what is missing is the client's pointer at it. Run: {manual}",
            client,
            command);
    }

    /// <summary>The sentence for an entry another install wrote.</summary>
    /// <remarks>
    /// ⚠️ <b>The line registers this install, since 2026-10-10</b> (previously it was
    /// spelled with the other install's command, so following it put the other entry
    /// back). Found while the texts review's #138 and #139 were fixed.
    /// </remarks>
    /// <remarks>
    /// ⚠️ <b>In a project, what fixes that project, since 2026-10-10</b>, round 2 of the
    /// texts review, #166 (previously the user-scope line for every scope, so following it
    /// after a refusal in a project registered this install for every repository and left
    /// the project as it was). The project's own line, and its data root, wait with the
    /// maintainer's answer on project registrations; the page's button is the fix there now.
    /// <i>Answered later that day by his 21</i>: a project's entry carries no data root, so
    /// that it resolves on every developer's PC, and a project's failures name the
    /// entry to put into its file (<see cref="ProjectNotDone"/>).
    /// </remarks>
    private static string Foreign(RegistrationClient who, ToolResult result, string command, IReadOnlyList<string> arguments, bool removing, string? inProject = null)
    {
        var advice = removing
            ? "That entry belongs to the other install, and removing it is for that install to do."
            : inProject is { Length: > 0 } file
                ? $"If this install is the one you want, remove the other install's 'browserai' entry from '{file}' and register this one in that project again, with BrowserAI's page: Register in a project for {who.DisplayName}."
                // The texts polish, 2026-10-10, page #168 (previously "unregister the other
                // and register this one"): how, and the add line alone fails while the other
                // entry stands.
                : $"If this install is the one you want, remove the other entry with {who.ManualRemoveCommand} and then register this one: {who.ManualCommandFor(command, arguments)}";

        return $"Another BrowserAI is registered at '{result.Before.Command ?? "<an entry with no local command>"}', which is not under this install root. "
            + $"Nothing was changed: BrowserAI never adopts, overwrites or removes a '{ServerName}' entry it did not write. "
            + advice;
    }

    /// <summary>A run of RegisterAI that gave no answer BrowserAI can read.</summary>
    private static RegistrationReport ToolFailed(RegistrationClient who, IRegisterAi tool, string problem, string verb, string command, IReadOnlyList<string> arguments, ILogger logger, bool removing = false)
    {
        var said = $"RegisterAI at '{tool.Executable}' gave no answer: {problem}.";

        // As NotDone: a removal at user scope is told the line that removes the entry.
        if (removing)
        {
            RegistrationLog.RemovalFailed(logger, who.DisplayName, said, who.ManualRemoveCommand);

            return new RegistrationReport(
                RegistrationStatus.Failed,
                $"BrowserAI could not unregister itself from {who.DisplayName}. {said} The client may still point at BrowserAI. To remove it by hand, run: {who.ManualRemoveCommand}",
                null,
                command);
        }

        var manual = who.ManualCommandFor(command, arguments);

        RegistrationLog.Failed(logger, verb, who.DisplayName, said, manual);

        return new RegistrationReport(
            RegistrationStatus.Failed,
            $"BrowserAI could not {verb} itself with {who.DisplayName}. {said} BrowserAI is installed and working; what is missing is the client's pointer at it. Run: {manual}",
            null,
            command);
    }
}

/// <summary>Source-generated log messages for the registration path.</summary>
internal static partial class RegistrationLog
{
    /// <summary>The entry was written.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="server">The name it was registered under.</param>
    /// <param name="command">The executable a client will now launch.</param>
    /// <param name="client">The client command line that did it.</param>
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "Registered '{Server}' as a user-scoped MCP server pointing at {Command}, using {Client}. It is available in every repository and needs no file in any of them.")]
    public static partial void Registered(ILogger logger, string server, string command, string client);

    /// <summary>An entry was already present and was left alone.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="server">The name.</param>
    /// <param name="command">What this build would have registered.</param>
    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Information,
        Message = "'{Server}' is already registered at user scope, so nothing was changed. This build would have pointed it at {Command}; an update never overwrites a registration, because the path does not move and any arguments on it may not be ours.")]
    public static partial void AlreadyRegistered(ILogger logger, string server, string command);

    /// <summary>The entry was removed.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="server">The name.</param>
    [LoggerMessage(
        EventId = 3,
        Level = LogLevel.Information,
        Message = "Removed '{Server}' from the client's user-scoped MCP servers.")]
    public static partial void Unregistered(ILogger logger, string server);

    /// <summary>
    /// An entry of ours naming a file that is not there any more, re-pointed.
    /// </summary>
    /// <param name="logger">Where the record goes.</param>
    /// <param name="was">What the entry named.</param>
    /// <param name="now">What it names now.</param>
    [LoggerMessage(
        EventId = 11,
        Level = LogLevel.Information,
        Message = "Repaired the MCP registration: it named '{Was}', which is no longer there, and now names '{Now}'.")]
    public static partial void Repairing(ILogger logger, string was, string now);

    /// <summary>There was nothing registered to remove.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="server">The name.</param>
    [LoggerMessage(
        EventId = 4,
        Level = LogLevel.Information,
        Message = "There was no '{Server}' registered at user scope to remove. Nothing is wrong: this is what uninstalling a BrowserAI that was already unregistered looks like.")]
    public static partial void NothingToUnregister(ILogger logger, string server);

    /// <summary>
    /// This machine has no client command line.
    /// </summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="executable">What was looked for.</param>
    /// <param name="where">Where it was looked for.</param>
    /// <param name="manual">The line that registers by hand.</param>
    /// <remarks>
    /// <para>
    /// <b>Warning, not Information.</b> An installed BrowserAI that no
    /// client can reach is the exact state this whole mechanism exists to
    /// prevent, and the fact that it is nobody's fault does not make it a state
    /// anyone should have to guess at.
    /// </para>
    /// <para>
    /// <i>Corrected 2026-10-03 (previously the message named <c>claude mcp add</c>
    /// for every client and "on PATH or at" one folder)</i>: the manual line is the
    /// client's own, because the second client has one of its own, and where the
    /// search looked is said by whoever searched.
    /// </para>
    /// </remarks>
    [LoggerMessage(
        EventId = 5,
        Level = LogLevel.Warning,
        Message = "No '{Executable}' was found {Where}, so BrowserAI has not registered itself with that client. It is installed and working; nothing is configured to talk to it. Register it by hand once the client is installed: {Manual}")]
    public static partial void NoClient(ILogger logger, string executable, string where, string manual);

    /// <summary>A removal found no client to remove BrowserAI from.</summary>
    /// <remarks>
    /// <b>Added 2026-10-10, round 2 of the texts review</b>: a removal took the line
    /// above, which says BrowserAI has not registered itself and gives the line that
    /// registers it.
    /// </remarks>
    /// <param name="logger">Where to write.</param>
    /// <param name="executable">The client's executable.</param>
    /// <param name="where">Where it was looked for.</param>
    [LoggerMessage(
        EventId = 12,
        Level = LogLevel.Information,
        Message = "No '{Executable}' was found {Where}, so there is no client to remove BrowserAI from, and nothing was changed.")]
    public static partial void NoClientToRemoveFrom(ILogger logger, string executable, string where);

    /// <summary>A removal the client did not do, with the line that removes the entry by hand.</summary>
    /// <remarks>
    /// <b>Added 2026-10-10, round 2 of the texts review</b>: a removal took
    /// <see cref="Failed"/>, which says what is missing is the client's pointer at
    /// BrowserAI and gives the line that adds it.
    /// </remarks>
    /// <param name="logger">Where to write.</param>
    /// <param name="client">The client's name, Claude Code or Codex.</param>
    /// <param name="said">What happened, in its own words where it had any.</param>
    /// <param name="manual">The command that removes the entry by hand.</param>
    /// <remarks>
    /// <i>Corrected 2026-10-10, the texts polish, page #175 (previously "from the MCP client.
    /// {Client} {Said} ... Remove it by hand: {Manual}", with the client's path, or
    /// RegisterAI's when it gave no answer, standing between two sentences)</i>.
    /// </remarks>
    [LoggerMessage(
        EventId = 13,
        Level = LogLevel.Error,
        Message = "BrowserAI could not unregister itself from {Client}. {Said} The client may still point at BrowserAI. To remove it by hand, run: {Manual}")]
    public static partial void RemovalFailed(ILogger logger, string client, string said, string manual);

    /// <summary>A registration in a project that was not done, with the entry that adds it by hand.</summary>
    /// <remarks><b>Added 2026-10-10</b>, when a project's failure was given the user-scope add line.</remarks>
    /// <param name="logger">Where to write.</param>
    /// <param name="project">The project folder.</param>
    /// <param name="client">The client's executable.</param>
    /// <param name="said">What happened, in its own words where it had any.</param>
    /// <param name="file">The project's file.</param>
    /// <param name="entry">The entry to put into it.</param>
    [LoggerMessage(
        EventId = 14,
        Level = LogLevel.Error,
        Message = "BrowserAI could not register itself in '{Project}' through {Client}. {Said} To add it by hand, put this entry into '{File}': {Entry}")]
    public static partial void ProjectNotRegistered(ILogger logger, string project, string client, string said, string file, string entry);

    /// <summary>A removal from a project that was not done.</summary>
    /// <remarks><b>Added 2026-10-10</b>, when a project's failed removal was given the line that adds BrowserAI.</remarks>
    /// <param name="logger">Where to write.</param>
    /// <param name="file">The project's file.</param>
    /// <param name="client">The client's executable.</param>
    /// <param name="said">What happened, in its own words where it had any.</param>
    [LoggerMessage(
        EventId = 15,
        Level = LogLevel.Error,
        Message = "BrowserAI could not remove itself from '{File}' through {Client}. {Said} To remove it by hand, delete the 'browserai' entry from that file.")]
    public static partial void ProjectNotUnregistered(ILogger logger, string file, string client, string said);

    /// <summary>BrowserAI refused to register the path it was given.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="refusal">Which path, and why not.</param>
    [LoggerMessage(
        EventId = 6,
        Level = LogLevel.Error,
        Message = "BrowserAI refused to register itself. {Refusal}")]
    public static partial void Refused(ILogger logger, string refusal);

    /// <summary>The client ran and did not do what was asked.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="verb">Register or unregister.</param>
    /// <param name="client">The client's name, Claude Code or Codex.</param>
    /// <param name="said">What it did, in its own words where it had any.</param>
    /// <param name="manual">The command to run by hand.</param>
    /// <remarks>
    /// <i>Corrected 2026-10-10, the texts polish (previously "with the MCP client. {Client}
    /// {Said}. ...", which put a bare path between two sentences and ended in two full
    /// stops when the client's words ended in one)</i>.
    /// </remarks>
    [LoggerMessage(
        EventId = 7,
        Level = LogLevel.Error,
        Message = "BrowserAI could not {Verb} itself with {Client}. {Said} BrowserAI is installed and working; what is missing is the client's pointer at it. Run: {Manual}")]
    public static partial void Failed(ILogger logger, string verb, string client, string said, string manual);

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
    /// ⚠️ <b>Once per client since 2026-09-24, and the client is named.</b> One
    /// record now carries one outcome per client, so a single line could only
    /// have named one of them -- which is the same reduction the record itself
    /// refuses to make. The path repeats because there is still one file.
    /// </remarks>
    /// <param name="logger">Where to write.</param>
    /// <param name="path">The record file.</param>
    /// <param name="client">Which client this outcome is about.</param>
    /// <param name="status">The outcome it records for that client.</param>
    [LoggerMessage(
        EventId = 9,
        Level = LogLevel.Information,
        Message = "MCP registration state is at {Path}: {Client}={Status}")]
    public static partial void RecordWritten(ILogger logger, string path, string client, RegistrationStatus status);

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
    /// <param name="client">The client.</param>
    /// <param name="approval">What its approval reads now.</param>
    [LoggerMessage(
        EventId = 16,
        Level = LogLevel.Information,
        Message = "The '{Server}' entry in {Client} was kept and its settings were written; its approval reads '{Approval}' now.")]
    public static partial void SettingsWritten(ILogger logger, string server, string client, string approval);

    /// <summary>A pass found every client's entry as the settings say, and wrote nothing.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="intent">What asked for the pass.</param>
    [LoggerMessage(
        EventId = 17,
        Level = LogLevel.Information,
        Message = "Every client's entry follows BrowserAI's settings ({Intent}), so nothing was written.")]
    public static partial void InStep(ILogger logger, RegistrationIntent intent);

    /// <summary>
    /// A pass had nothing to write, and a client does not follow the settings: another install's
    /// entry stands there, or its configuration could not be read or answered.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="clients">The clients that do not follow, by name.</param>
    /// <param name="intent">What asked for the pass.</param>
    /// <param name="why">What each of them reads.</param>
    [LoggerMessage(
        EventId = 23,
        Level = LogLevel.Warning,
        Message = "BrowserAI could not make {Clients} follow its settings ({Intent}), and nothing was written: {Why}")]
    public static partial void NotInStep(ILogger logger, string clients, RegistrationIntent intent, string why);

    /// <summary>
    /// A pass had nothing to write, and a client's entry still reads what it read when it did not
    /// keep the approval asked for, which a start does not ask for again.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-21</b>, in place of <see cref="InStep"/> for such a pass, which said every
    /// client's entry followed the settings at each start after a deny rule of the person's had
    /// kept Claude Code from taking the approval. Logged once a pass, as that line was.
    /// </remarks>
    /// <param name="logger">The logger.</param>
    /// <param name="intent">What asked for the pass.</param>
    /// <param name="notKept">What each such client was asked for and reads.</param>
    [LoggerMessage(
        EventId = 24,
        Level = LogLevel.Information,
        Message = "Nothing was written ({Intent}): {NotKept}. A start does not ask again until the client, the setting or BrowserAI changes, and every other client's entry follows BrowserAI's settings.")]
    public static partial void InStepButNotKept(ILogger logger, RegistrationIntent intent, string notKept);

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
        Message = "This BrowserAI is not installed, so no client's entry is set up or removed: {Refusal}")]
    public static partial void NotInstalledFollowsNothing(ILogger logger, string refusal);

    /// <summary>A client did not keep the approval it was asked for, which is remembered.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="client">The client.</param>
    /// <param name="clientPath">Its executable.</param>
    /// <param name="asked">The word asked for.</param>
    /// <param name="reads">What its entry reads now.</param>
    /// <param name="advice">What RegisterAI advised.</param>
    [LoggerMessage(
        EventId = 21,
        Level = LogLevel.Information,
        Message = "{Client} at '{ClientPath}' did not keep the approval asked for ({Asked}), and its entry reads '{Reads}'. A start does not ask again until the client, the setting or BrowserAI changes. RegisterAI said: {Advice}")]
    public static partial void NotKept(ILogger logger, string client, string clientPath, string asked, string reads, string advice);

    /// <summary>A client that did not keep its approval was not asked again, nothing having changed.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="client">The client.</param>
    /// <param name="clientPath">Its executable.</param>
    /// <param name="since">When it did not keep it.</param>
    [LoggerMessage(
        EventId = 22,
        Level = LogLevel.Debug,
        Message = "{Client} at '{ClientPath}' did not keep the approval asked for on {Since}, and nothing has changed since, so it was not asked again.")]
    public static partial void StillNotKept(ILogger logger, string client, string clientPath, DateTimeOffset since);
}
