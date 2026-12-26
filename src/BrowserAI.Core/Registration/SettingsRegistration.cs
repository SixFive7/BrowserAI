// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Registration;

/// <summary>What one pass that follows the settings concluded.</summary>
/// <param name="Intent">What asked for it: a start, or a setting changed on the page.</param>
/// <param name="At">When it ran.</param>
/// <param name="NotFollowed">
/// Why no client was looked at, or <see langword="null"/> when every client was read and
/// judged: the settings could not be read, this build is not installed, an uninstall is
/// under way, or the background is stopping.
/// </param>
/// <param name="Clients">One per client, in <see cref="RegistrationClient.All"/> order, each saying what its entry needed and what was done; empty when <paramref name="NotFollowed"/> is set.</param>
/// <param name="Wrote">Whether a run of RegisterAI that can write was started, which is also when the record was written.</param>
internal sealed record FollowOutcome(RegistrationIntent Intent, DateTimeOffset At, string? NotFollowed, IReadOnlyList<ClientRegistration> Clients, bool Wrote)
{
    /// <summary>What the pass concluded for one client, or <see langword="null"/>.</summary>
    /// <param name="key">The client's <see cref="RegistrationClient.Key"/>.</param>
    /// <returns>The client's pass.</returns>
    public ClientRegistration? For(string key) =>
        Clients.FirstOrDefault(client => string.Equals(client.Key, key, StringComparison.Ordinal));
}

/// <summary>
/// Makes each client's entry what BrowserAI's settings say: at every start of the background,
/// and when a person changes a setting on the page.
/// </summary>
/// <remarks>
/// <para>
/// <b>229, 231 b and 232 b.</b> The maintainer's words of 2026-12-15, verbatim: <i>"229 I want
/// registration (if enabled in the browserai settings and by default it is) to make sure the
/// registration is re-done if need be on every install, update and launch so that it follows
/// the settings as set in browserai."</i> And of 2026-12-21, verbatim: <i>"231 I want this true
/// for everything RegisterAI registers. All mcp servers all tools, all projects."</i>
/// </para>
/// <para>
/// <b>Read first, and write only on a difference.</b> One <c>status</c> run reads every client;
/// a client switched on whose entry is missing or names another file is registered, one
/// switched on whose approval differs from the setting is registered so that RegisterAI writes
/// the approval, and one switched off whose entry is ours is unregistered. A start that finds
/// everything right starts no other run and writes nothing, the record included. An entry that
/// is not this install's, a configuration that cannot be read and a client that is not found
/// are left as they are, either way.
/// </para>
/// <para>
/// <b>Never <c>--replace</c></b>: a register over an entry of ours that names this server keeps
/// it, and RegisterAI writes only the setting that differs, so a rule a person wrote for one tool
/// survives a start.
/// </para>
/// <para>
/// <b>An approval a client does not keep is asked for once</b>, and remembered in the record
/// (<see cref="ApprovalNotKept"/>) until that client's executable, the word asked, what the
/// entry reads or BrowserAI's version changes: a client that cannot keep it answers every
/// register the same way, at a cost each time, and asking at every start would pay that cost
/// for nothing. A change on the page asks again. When RegisterAI could not read the approval
/// back after its run, what the entry read before the run is remembered, which is what the next
/// start reads when the write did not take; an entry that read nothing before its first
/// registration is tried once more, at the next start.
/// </para>
/// <para>
/// <b>Except where Claude Code's settings.json could not be read or written</b>, since
/// 2026-12-25 and RegisterAI 1.0.0: another program held it for a moment, or a person repairs it,
/// and asking again starts no client, so every start asks until it can. A rule of the person's
/// that wins is remembered like any other approval not kept. The build's choice, for his review.
/// </para>
/// <para>
/// <b>The switch turned off asks once more than the reading does</b>, since the same day: a deny
/// or an ask rule of the person's hides an approval that stands behind it, so a change on the page
/// under the switch off hands RegisterAI <c>unset</c> there too. A start does not, because the
/// approval comes into sight, and is taken out, once the person's rule goes.
/// </para>
/// <para>
/// <b>Every run with RegisterAI's own budget</b>, <see cref="RegistrationBudget.Unbounded"/>,
/// and no run is ended by BrowserAI's stop: a stop only keeps the next run from starting
/// (<see cref="SettingsFollower"/>).
/// </para>
/// <para>
/// <b>Never throws.</b> A pass that could not do something is a sentence in its outcome and a
/// line in the log, so a start is never held up and never fails for it.
/// </para>
/// </remarks>
internal static class SettingsRegistration
{
    /// <summary>The file an uninstall writes into the install root before it stops the background.</summary>
    /// <remarks>
    /// <b>A pass that meets it follows nothing</b>, so that a background started while an
    /// uninstall runs cannot put back an entry the uninstall takes out. It goes with the install
    /// root, and an install takes it away (<see cref="HookRegistration"/>).
    /// </remarks>
    public const string UninstallMarkerFileName = "uninstalling";

    /// <summary>Where the marker of an uninstall under way is.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <returns>The path.</returns>
    public static string UninstallMarkerIn(string installRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installRoot);
        return Path.Combine(installRoot, UninstallMarkerFileName);
    }

    /// <summary>Whether an uninstall is under way in an install root.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <returns>Whether its marker is there.</returns>
    public static bool UninstallUnderWayIn(string installRoot) => File.Exists(UninstallMarkerIn(installRoot));

    /// <summary>Makes each client's entry follow BrowserAI's settings.</summary>
    /// <param name="intent"><see cref="RegistrationIntent.Start"/> or <see cref="RegistrationIntent.Settings"/>.</param>
    /// <param name="imagePath">This process's own image, which decides what may be registered.</param>
    /// <param name="tool">RegisterAI.</param>
    /// <param name="dataRoot">The data root, where the settings and the record are.</param>
    /// <param name="packId">The pack id, which decides the arguments a registration names (<see cref="InstallerSettings.RelayArgumentsForAsync"/>).</param>
    /// <param name="version">This BrowserAI's version, for the record.</param>
    /// <param name="logger">Where the pass reports.</param>
    /// <param name="clock">The clock, or <see langword="null"/> for the system's.</param>
    /// <param name="stopping">Cancelled when the background stops: no run starts after it is, and none is ended by it.</param>
    /// <returns>What the pass concluded. Never throws.</returns>
    public static async Task<FollowOutcome> FollowAsync(
        RegistrationIntent intent,
        string? imagePath,
        IRegisterAi tool,
        string dataRoot,
        string? packId,
        string version,
        ILogger logger,
        TimeProvider? clock = null,
        CancellationToken stopping = default)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        ArgumentNullException.ThrowIfNull(logger);

        var at = (clock ?? TimeProvider.System).GetLocalNow();

        try
        {
            // A test pack handed no folders of the apps' settings starts no RegisterAI at all (HarnessHomes).
            if (tool is RefusingRegisterAi refusing)
            {
                RegistrationLog.NotFollowed(logger, intent, refusing.Why);
                return NotFollowed(intent, at, $"BrowserAI did not set anything up or remove anything: {refusing.Why}.");
            }

            var reading = await RegistrationSettingsFile.In(dataRoot).ReadAsync().ConfigureAwait(false);

            if (reading.Settings is not { } settings)
            {
                var why = reading.Unreadable ?? "BrowserAI's settings could not be read.";

                RegistrationLog.SettingsUnreadable(logger, intent, why);
                return NotFollowed(intent, at, why);
            }

            var resolution = await RegistrationTarget.ResolveAsync(imagePath).ConfigureAwait(false);

            if (resolution.Target is not { } target)
            {
                // A build that is not installed: nothing of it is ever registered, and no
                // RegisterAI is started to read either.
                RegistrationLog.NotInstalledFollowsNothing(logger, resolution.Refusal);
                return NotFollowed(intent, at, resolution.Refusal);
            }

            if (Stopped(target, stopping) is { } before)
            {
                RegistrationLog.NotFollowed(logger, intent, before);
                return NotFollowed(intent, at, before);
            }

            var readings = await RegistrationReader.ReadAsync(tool, RegistrationClient.All, target.InstallRoot, target.Command).ConfigureAwait(false);

            // A change on the page asks again; a start asks again only once something changed.
            var (recordVersion, remembered) = intent is RegistrationIntent.Start
                ? await RegistrationRecord.ReadNotKeptAsync(dataRoot).ConfigureAwait(false)
                : (null, []);
            var memory = string.Equals(recordVersion, version, StringComparison.Ordinal) ? remembered : [];

            var asked = settings.ApprovalWord;
            var plan = Plan(intent, readings, settings, memory, target.Command, logger);

            if (plan.Register.Count is 0 && plan.Unregister.Count is 0)
            {
                var left = Ordered(readings, plan.Left, []);

                // Nothing to write is not every client following: another install's entry, or a
                // configuration that could not be read, is left as it is and named here.
                if (left.Where(client => !client.Report.IsWhatWasAskedFor).ToList() is { Count: > 0 } unfollowed)
                {
                    RegistrationLog.NotInStep(logger, string.Join(" and ", unfollowed.Select(client => client.DisplayName)), intent, string.Join(" ", unfollowed.Select(client => client.Report.Detail)));
                }
                else if (plan.Carried.Count > 0)
                {
                    // Held back by what a client did not keep, which is not following the settings:
                    // the line says what it reads, since 2026-12-21, and never that every entry follows.
                    if (logger.IsEnabled(LogLevel.Information))
                    {
                        var held = string.Join("; ", plan.Carried.Select(each => NotKeptReading(each, readings)));

                        RegistrationLog.InStepButNotKept(logger, intent, held);
                    }
                }
                else
                {
                    RegistrationLog.InStep(logger, intent);
                }

                return new FollowOutcome(intent, at, null, left, Wrote: false);
            }

            // Looked at again just before anything is written: an uninstall that began while the
            // clients were read is not undone by a pass that read them first.
            if (Stopped(target, stopping) is { } after)
            {
                RegistrationLog.NotFollowed(logger, intent, after);
                return NotFollowed(intent, at, after);
            }

            var relay = await InstallerSettings.RelayArgumentsForAsync(imagePath, packId).ConfigureAwait(false);
            var passes = new List<ClientRegistration>();

            if (plan.Register.Count > 0)
            {
                passes.AddRange(await McpRegistrar.ApplyAsync(plan.Register, intent, imagePath, tool, logger, replace: false, relay, RegistrationBudget.Unbounded, asked).ConfigureAwait(false));
            }

            if (plan.Unregister.Count > 0)
            {
                if (Stopped(target, stopping) is { } between)
                {
                    foreach (var who in plan.Unregister)
                    {
                        plan.Left[who.Key] = new RegistrationReport(RegistrationStatus.Failed, $"BrowserAI is switched off for {who.DisplayName}, and its entry there was not removed: {between}", null, target.Command);
                    }
                }
                else
                {
                    passes.AddRange(await McpRegistrar.ApplyAsync(plan.Unregister, RegistrationIntent.Uninstall, imagePath, tool, logger, budget: RegistrationBudget.Unbounded).ConfigureAwait(false));
                }
            }

            var notKept = new List<ApprovalNotKept>(plan.Carried);

            foreach (var pass in passes.Where(pass => plan.Register.Any(who => string.Equals(who.Key, pass.Key, StringComparison.Ordinal))))
            {
                // What the next start reads when the approval did not take: the reading after the
                // run, or, when RegisterAI could not read it back, the reading before it.
                var reads = pass.Report.ToolApproval ?? readings.First(reading => string.Equals(reading.Client.Key, pass.Key, StringComparison.Ordinal)).UserScope.ToolApproval;

                if (!pass.Report.IsWhatWasAskedFor || !settings.ApprovalDiffers(reads))
                {
                    continue;
                }

                var advised = Advised(pass.Report);

                if (MayPass(pass.Report))
                {
                    RegistrationLog.NotSet(logger, pass.DisplayName, pass.Report.ToolApproval ?? "nothing", asked ?? "the option left out", advised);
                }
                else if (ApprovalNotKept.Of(pass.Key, asked, reads, pass.Report.ClientPath, at) is { } created)
                {
                    notKept.Add(created);
                    RegistrationLog.NotKept(logger, pass.DisplayName, created.ClientPath, asked ?? "the option left out", created.Reads ?? "nothing", advised);
                }
            }

            var outcome = new FollowOutcome(intent, at, null, Ordered(readings, plan.Left, passes), Wrote: true);

            await HookRegistration.WriteRecordAsync(dataRoot, outcome.Clients, intent, version, logger, notKept).ConfigureAwait(false);

            return outcome;
        }
#pragma warning disable CA1031 // The pass's boundary: a start is never held up or failed by it, and the reason is a sentence.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            RegistrationLog.PassFailed(logger, failure);
            return NotFollowed(intent, at, $"Following the settings failed: {failure.Message}");
        }
    }

    /// <summary>What each client needs, from one reading and the settings.</summary>
    private static Planned Plan(RegistrationIntent intent, IReadOnlyList<ClientReading> readings, RegistrationSettings settings, IReadOnlyList<ApprovalNotKept> memory, string command, ILogger logger)
    {
        var plan = new Planned([], [], [with(StringComparer.Ordinal)], []);
        var asked = settings.ApprovalWord;

        foreach (var client in readings)
        {
            var who = client.Client;
            var view = client.UserScope;

            if (client.Unanswered is { } unanswered)
            {
                plan.Left[who.Key] = new RegistrationReport(RegistrationStatus.Failed, $"BrowserAI could not read how it is set up in {who.DisplayName}, so nothing was changed there: {unanswered}", null, command);
                continue;
            }

            if (client.ClientPath is not { Length: > 0 })
            {
                plan.Left[who.Key] = new RegistrationReport(RegistrationStatus.ClientNotFound, $"{who.DisplayName} was not found, so nothing was changed there.", null, command);
                continue;
            }

            if (view.Unreadable is { } unreadable)
            {
                plan.Left[who.Key] = new RegistrationReport(RegistrationStatus.Refused, $"{unreadable.TrimEnd('.')}. Nothing was changed there.", client.ClientPath, command);
                continue;
            }

            if (!settings.IsSetUpIn(who))
            {
                if (view.Ownership is RegistrationOwnership.OursAndPresent or RegistrationOwnership.OursAndStale)
                {
                    plan.Unregister.Add(who);
                }
                else
                {
                    var foreign = view.Ownership is RegistrationOwnership.Foreign
                        ? $" The entry named '{McpRegistrar.ServerName}' there is another BrowserAI's, at '{view.Command}', and was left as it is."
                        : string.Empty;

                    plan.Left[who.Key] = new RegistrationReport(RegistrationStatus.NothingToUnregister, $"BrowserAI is switched off for {who.DisplayName} and has no entry of its own there, so nothing was changed.{foreign}", client.ClientPath, null);
                }

                continue;
            }

            if (view.Ownership is RegistrationOwnership.Foreign)
            {
                plan.Left[who.Key] = new RegistrationReport(
                    RegistrationStatus.Refused,
                    $"Another BrowserAI is set up in {who.DisplayName}, at '{view.Command}', and it is not this install's, so nothing was changed there.",
                    client.ClientPath,
                    view.Command);
                continue;
            }

            if (view.Ownership is RegistrationOwnership.Absent or RegistrationOwnership.OursAndStale)
            {
                plan.Register.Add(who);
                continue;
            }

            if (!settings.ApprovalDiffers(view.ToolApproval) && !MayHideAnApproval(intent, settings, view.ToolApproval))
            {
                plan.Left[who.Key] = new RegistrationReport(
                    RegistrationStatus.AlreadyRegistered,
                    $"BrowserAI's entry in {who.DisplayName} already follows the settings, so it was left as it is.",
                    client.ClientPath,
                    view.Command,
                    ToolApproval: view.ToolApproval);
                continue;
            }

            if (memory.FirstOrDefault(each => each.Matches(who.Key, asked, view.ToolApproval, client.ClientPath)) is { } notKept)
            {
                plan.Carried.Add(notKept);
                RegistrationLog.StillNotKept(logger, who.DisplayName, notKept.ClientPath, notKept.Since);
                plan.Left[who.Key] = new RegistrationReport(
                    RegistrationStatus.AlreadyRegistered,
                    $"BrowserAI's entry in {who.DisplayName} was left as it is: {who.DisplayName} did not keep the approval asked for on {notKept.Since:yyyy-MM-dd HH:mm}, and it is asked again once {who.DisplayName}, the setting or BrowserAI changes.",
                    client.ClientPath,
                    view.Command,
                    ToolApproval: view.ToolApproval);
                continue;
            }

            plan.Register.Add(who);
        }

        return plan;
    }

    /// <summary>What a pass concludes when it meets the marker of an uninstall under way.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <returns>The sentence.</returns>
    internal static string UninstallingSentence(string installRoot) => $"BrowserAI is being uninstalled from '{installRoot}', so nothing was set up or removed.";

    /// <summary>Why a pass may not go on, or <see langword="null"/> when it may.</summary>
    private static string? Stopped(RegistrationTarget target, CancellationToken stopping) =>
        UninstallUnderWayIn(target.InstallRoot)
            ? UninstallingSentence(target.InstallRoot)
            : stopping.IsCancellationRequested
                ? "BrowserAI is stopping, so nothing was set up or removed."
                : null;

    private static FollowOutcome NotFollowed(RegistrationIntent intent, DateTimeOffset at, string why) => new(intent, at, why, [], Wrote: false);

    /// <summary>Every client's report, in the order the clients were read.</summary>
    private static List<ClientRegistration> Ordered(IReadOnlyList<ClientReading> readings, Dictionary<string, RegistrationReport> left, List<ClientRegistration> passes) =>
    [
        .. readings.Select(reading => passes.FirstOrDefault(pass => string.Equals(pass.Key, reading.Client.Key, StringComparison.Ordinal))
            ?? new ClientRegistration(reading.Client.Key, reading.Client.DisplayName, left[reading.Client.Key])),
    ];

    /// <summary>What a client that did not keep its approval was asked for and reads, for the log.</summary>
    private static string NotKeptReading(ApprovalNotKept notKept, IReadOnlyList<ClientReading> readings) =>
        $"{readings.First(reading => string.Equals(reading.Client.Key, notKept.Key, StringComparison.Ordinal)).Client.DisplayName} did not keep the approval asked for ({notKept.Asked ?? "the option left out"}), and its entry reads '{notKept.Reads ?? "nothing"}'";

    /// <summary>What RegisterAI advised about the approval, or everything it advised where nothing was about that, for the log.</summary>
    private static string Advised(RegistrationReport report) =>
        report.ApprovalAdvice ?? (report.Advice is { Count: > 0 } advice ? string.Join(" ", advice.Select(item => item.Text)) : "nothing");

    /// <summary>Whether an approval that is not as asked may be so for a reason that passes: Claude Code's settings.json could not be read or written, and no rule of the person's wins there.</summary>
    private static bool MayPass(RegistrationReport report) =>
        report.ToolApproval is not (ApprovalWords.Ask or ApprovalWords.Deny)
        && report.Advice?.Any(item => item.Code is AdviceCodes.ClaudeSettingsNotSet) is true;

    /// <summary>Whether a rule of the person's may hide an approval the switch, turned off, has to take out.</summary>
    private static bool MayHideAnApproval(RegistrationIntent intent, RegistrationSettings settings, string? reads) =>
        intent is RegistrationIntent.Settings
        && settings.ToolsWithoutAsking is ToolsWithoutAsking.Off
        && reads is ApprovalWords.Ask or ApprovalWords.Deny;

    /// <summary>What a pass is to do, and what it leaves.</summary>
    private sealed record Planned(List<RegistrationClient> Register, List<RegistrationClient> Unregister, Dictionary<string, RegistrationReport> Left, List<ApprovalNotKept> Carried);
}
