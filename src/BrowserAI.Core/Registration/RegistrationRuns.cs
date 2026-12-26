// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Registration;

/// <summary>
/// The runs of RegisterAI that make every app follow BrowserAI's settings: one, which names no app,
/// unless a person switched an app off.
/// </summary>
/// <remarks>
/// <para>
/// <b>The maintainer's words of 2026-12-26, verbatim:</b> <i>"15 I want both browserai and outlookai
/// to register the default registerai way (all harnesses no specific timeouts) by default. Only if
/// the user goes into the gui of either browserai or outlookai and there specify a specific harness
/// to be enabled/disabled do I want these apps to use the advanced registerai options to set
/// that."</i> With no app switched off, one <c>register</c> for every app RegisterAI knows, an app
/// added to RegisterAI later included, and nothing is read before it.
/// </para>
/// <para>
/// ⚠️ <b>The one place where an app is named</b>, and only by the ids RegisterAI's own <c>status</c>
/// has just answered with. A <c>register</c> without a name would set up the app that is switched
/// off, so <c>status</c> comes first: the apps that are on are registered by name, and one that is
/// off is unregistered where it still has an entry of ours. An id in the settings that this
/// RegisterAI does not know changes nothing, and is kept. A RegisterAI that takes one app out of
/// the default call would replace all of this here and nowhere else.
/// </para>
/// <para>
/// <b>The install hook, every start of the background and every change on the page call this</b>.
/// The hook hands its whole budget, and each further run is given what the runs before it left.
/// </para>
/// </remarks>
internal static class RegistrationRuns
{
    /// <summary>Registers BrowserAI with every app but those a person switched off, and takes it out of those.</summary>
    /// <param name="settings">BrowserAI's settings.</param>
    /// <param name="intent">What is asking.</param>
    /// <param name="imagePath">This process's own image, which decides the command.</param>
    /// <param name="tool">RegisterAI.</param>
    /// <param name="relay">The arguments the command is registered with.</param>
    /// <param name="logger">Where the runs report.</param>
    /// <param name="within">What all the runs together may take, or <see langword="null"/> for <see cref="RegistrationBudget.Unbounded"/> each.</param>
    /// <param name="stopped">Asked before each run that writes, after the first: why nothing more may be written, or <see langword="null"/> to go on.</param>
    /// <returns>What the runs concluded, one report per app in RegisterAI's order. Never throws.</returns>
    public static async Task<RegistrationPass> RegisterAsync(
        RegistrationSettings settings,
        RegistrationIntent intent,
        string? imagePath,
        IRegisterAi tool,
        IReadOnlyList<string> relay,
        ILogger logger,
        RegistrationBudget? within = null,
        Func<string?>? stopped = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var off = settings.SwitchedOff;

        return off.Count is 0
            ? await McpRegistrar.ApplyAsync(apps: null, intent, imagePath, tool, logger, commandArguments: relay, budget: within, toolApproval: settings.ApprovalWord).ConfigureAwait(false)
            : await WithoutAsync(off, settings, intent, imagePath, tool, relay, logger, within, stopped).ConfigureAwait(false);
    }

    /// <summary>The runs where a person switched an app off: read, register the others, and take the entry out of those that are off.</summary>
    private static async Task<RegistrationPass> WithoutAsync(
        IReadOnlyList<string> off,
        RegistrationSettings settings,
        RegistrationIntent intent,
        string? imagePath,
        IRegisterAi tool,
        IReadOnlyList<string> relay,
        ILogger logger,
        RegistrationBudget? within,
        Func<string?>? stopped)
    {
        ArgumentNullException.ThrowIfNull(tool);

        var started = Stopwatch.GetTimestamp();
        var resolution = await RegistrationTarget.ResolveAsync(imagePath).ConfigureAwait(false);

        if (resolution.Target is not { } target)
        {
            RegistrationLog.Refused(logger, resolution.Refusal);
            return RegistrationPass.NotDone(resolution.Refusal);
        }

        var readings = await RegistrationReader.ReadAsync(tool, target.InstallRoot, target.Command, within).ConfigureAwait(false);

        if (readings.Unanswered is { } unanswered)
        {
            // Never the call for every app: that would set up the one that is switched off.
            var problem = $"{unanswered} Nothing was changed, because an app is switched off in BrowserAI's settings and RegisterAI could not say which apps there are.";

            RegistrationLog.NoAnswer(logger, intent, problem);
            return RegistrationPass.NotDone(problem);
        }

        var apps = readings.Clients;
        var leftOut = apps.Where(app => off.Contains(app.Client.Key, StringComparer.Ordinal)).ToList();

        if (stopped?.Invoke() is { } stop)
        {
            return RegistrationPass.StoppedBy(stop);
        }

        if (!HasLeft(within, started, out var budget))
        {
            RegistrationLog.NoAnswer(logger, intent, OutOfTime);
            return RegistrationPass.NotDone(OutOfTime);
        }

        if (leftOut.Count is 0)
        {
            return await McpRegistrar.ApplyAsync(apps: null, intent, imagePath, tool, logger, commandArguments: relay, budget: budget, toolApproval: settings.ApprovalWord).ConfigureAwait(false);
        }

        var reports = new Dictionary<string, RegistrationReport>(StringComparer.Ordinal);
        var quiet = true;
        string? unfinished = null;

        if (apps.Where(app => !leftOut.Contains(app)).Select(static app => app.Client.Key).ToList() is { Count: > 0 } on)
        {
            var registered = await McpRegistrar.ApplyAsync(on, intent, imagePath, tool, logger, commandArguments: relay, budget: budget, toolApproval: settings.ApprovalWord).ConfigureAwait(false);

            unfinished = registered.Problem;
            quiet &= registered.ChangedNothing;
            take(registered);
        }

        var ours = leftOut.Where(static app => app.UserScope.Ownership is RegistrationOwnership.OursAndPresent or RegistrationOwnership.OursAndStale).ToList();

        foreach (var app in leftOut.Except(ours))
        {
            reports[app.Client.Key] = LeftAlone(app, target.Command);
            quiet &= reports[app.Client.Key].IsWhatWasAskedFor;
        }

        if (ours.Count > 0)
        {
            if ((stopped?.Invoke() ?? (HasLeft(within, started, out budget) ? null : OutOfTime)) is { } notNow)
            {
                quiet = false;

                foreach (var app in ours)
                {
                    reports[app.Client.Key] = new RegistrationReport(
                        RegistrationStatus.Failed,
                        $"BrowserAI is switched off for {app.Client.DisplayName}, and its entry there was not removed: {notNow}",
                        app.ClientPath,
                        app.UserScope.Command);
                }
            }
            else
            {
                var removed = await McpRegistrar.ApplyAsync([.. ours.Select(static app => app.Client.Key)], RegistrationIntent.Uninstall, imagePath, tool, logger, budget: budget).ConfigureAwait(false);

                quiet &= removed.ChangedNothing;
                unfinished = unfinished is null ? removed.Problem : removed.Problem is null ? unfinished : $"{unfinished} {removed.Problem}";
                take(removed);
            }
        }

        return new RegistrationPass(
            [.. apps.Where(app => reports.ContainsKey(app.Client.Key)).Select(app => new ClientRegistration(app.Client.Key, app.Client.DisplayName, reports[app.Client.Key]))],
            unfinished,
            quiet && unfinished is null);

        void take(RegistrationPass pass)
        {
            foreach (var client in pass.Clients)
            {
                reports[client.Key] = client.Report;
            }
        }
    }

    /// <summary>An app that is switched off and has no entry of ours: nothing to do, and what stands there is said.</summary>
    private static RegistrationReport LeftAlone(ClientReading app, string command)
    {
        var name = app.Client.DisplayName;

        if (app.ClientPath is not { Length: > 0 })
        {
            return new RegistrationReport(RegistrationStatus.ClientNotFound, $"{name} was not found, and BrowserAI is switched off for it, so nothing was changed there.", null, command);
        }

        if (app.UserScope.Unreadable is { } unreadable)
        {
            return new RegistrationReport(RegistrationStatus.Refused, $"BrowserAI is switched off for {name}, and whether it has an entry of its own there is not known. {unreadable}", app.ClientPath, command, Error: app.Error);
        }

        var foreign = app.UserScope.Ownership is RegistrationOwnership.Foreign
            ? $" The entry named '{McpRegistrar.ServerName}' there is another BrowserAI's, at '{app.UserScope.Command}', and was left as it is."
            : string.Empty;

        return new RegistrationReport(RegistrationStatus.NothingToUnregister, $"BrowserAI is switched off for {name} and has no entry of its own there, so nothing was changed.{foreign}", app.ClientPath, null);
    }

    /// <summary>What a run is told that has no time left, which only the install hook's budget can cause.</summary>
    private const string OutOfTime = "The time this set-up had ran out, so BrowserAI's next start does the rest.";

    /// <summary>Whether there is time for another run, and what it may take: nothing to keep to where the runs have no limit together.</summary>
    private static bool HasLeft(RegistrationBudget? within, long started, out RegistrationBudget? left)
    {
        left = within?.After(Stopwatch.GetElapsedTime(started));

        return within is null || left is not null;
    }
}
