// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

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
/// ⚠️ <b>With an app switched off, the same one <c>register</c> leaves it out</b>, since 2026-12-27,
/// the maintainer's words, verbatim: <i>"16b"</i>, which was put to him as: <i>"`register` never
/// removes anything. The same option only skips Codex. The app takes the entry out itself with
/// `unregister --harness codex` when the switch goes off."</i> The option is
/// <c>--except-harness</c>, and RegisterAI refuses the whole call over an id it does not know, so
/// <c>describe</c> comes first and an id it does not list is not passed; the settings keep it. What an
/// app left out still has of ours, or might have because it could not be read, an <c>unregister</c>
/// that names it takes out once the register has ended: at every start, so that a removal that
/// failed is made again. <i>Previously a <c>status</c> came first, and the apps that are on were
/// registered by name.</i>
/// </para>
/// <para>
/// ⚠️ <b>And once for every switch that goes off, whatever is read there</b>, since the same day
/// (<see cref="RegistrationSettings.ToTakeOut"/>): what is read says nothing of an approval that was
/// left behind when an entry went. It is made again at each start until RegisterAI answers that
/// nothing of ours is left, and never after that, because it takes out the same rule where a person
/// wrote it. <i>Previously an app that read as having no entry got none.</i>
/// </para>
/// <para>
/// <b>The one place where an app is named</b>, beside a person's click on one app's own button.
/// </para>
/// <para>
/// <b>The install hook, every start of the background and every change on the page call this</b>.
/// The hook hands its whole budget, and each further run is given what the runs before it left.
/// </para>
/// </remarks>
internal static class RegistrationRuns
{
    /// <summary>What a run is told that has no time left, which only the install hook's budget can cause.</summary>
    private const string OutOfTime = "The time this set-up had ran out, so BrowserAI's next start does the rest.";

    /// <summary>Registers BrowserAI with every app but those a person switched off, and takes it out of those.</summary>
    /// <param name="settings">BrowserAI's settings.</param>
    /// <param name="intent">What is asking.</param>
    /// <param name="imagePath">This process's own image, which decides the command.</param>
    /// <param name="tool">RegisterAI.</param>
    /// <param name="relay">The arguments the command is registered with.</param>
    /// <param name="logger">Where the runs report.</param>
    /// <param name="within">What all the runs together may take, or <see langword="null"/> for <see cref="RegistrationBudget.Unbounded"/> each.</param>
    /// <param name="stopped">Asked before each run that writes, after the first run: why nothing more may be written, or <see langword="null"/> to go on.</param>
    /// <param name="clock">What the time the runs took is read from, or <see langword="null"/> for the system's.</param>
    /// <returns>What the runs concluded, one report per app in RegisterAI's order. Never throws.</returns>
    public static async Task<RegistrationPass> RegisterAsync(
        RegistrationSettings settings,
        RegistrationIntent intent,
        string? imagePath,
        IRegisterAi tool,
        IReadOnlyList<string> relay,
        ILogger logger,
        RegistrationBudget? within = null,
        Func<string?>? stopped = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(tool);

        var time = clock ?? TimeProvider.System;
        var off = settings.SwitchedOff;

        if (off.Count is 0)
        {
            return await registerAsync(leftOut: null, within).ConfigureAwait(false);
        }

        var started = time.GetTimestamp();

        // What may not be registered at all is refused before RegisterAI is started, as the one run refuses it.
        if ((await RegistrationTarget.ResolveAsync(imagePath).ConfigureAwait(false)) is { Target: null } nowhere)
        {
            RegistrationLog.Refused(logger, nowhere.Refusal);
            return RegistrationPass.NotDone(nowhere.Refusal);
        }

        var known = await RegistrationReader.KnownAsync(tool, within).ConfigureAwait(false);

        if (known.Unanswered is { } unanswered)
        {
            // Never the call for every app: that would set up the one that is switched off.
            var problem = $"{unanswered} Nothing was changed, because an app is switched off in BrowserAI's settings and RegisterAI could not be told to leave it out. BrowserAI's next start tries again.";

            RegistrationLog.NoAnswer(logger, intent, problem);
            return RegistrationPass.NotDone(problem);
        }

        if (stopped?.Invoke() is { } stop)
        {
            return RegistrationPass.StoppedBy(stop);
        }

        if (!HasLeft(within, time.GetElapsedTime(started), out var budget))
        {
            RegistrationLog.NoAnswer(logger, intent, OutOfTime);
            return RegistrationPass.NotDone(OutOfTime);
        }

        var registered = await registerAsync([.. off.Where(known.Ids.Contains)], budget).ConfigureAwait(false);

        if (registered.Removals is not { } removals)
        {
            return registered;
        }

        var still = removals.Where(static app => app.Value).Select(static app => app.Key).ToList();
        var notNow = still.Count is 0 ? null : stopped?.Invoke() ?? (HasLeft(within, time.GetElapsedTime(started), out budget) ? null : OutOfTime);
        var removed = notNow is null
            ? await McpRegistrar.ApplyAsync(still, RegistrationIntent.Uninstall, imagePath, tool, logger, budget: budget).ConfigureAwait(false)
            : RegistrationPass.NotDone(notNow);
        var owed = removals.ToDictionary(static app => app.Key, app => app.Value && answered(app.Key)?.Report.IsWhatWasAskedFor is not true, StringComparer.Ordinal);

        // A pass that has to write the settings has something to say: the page reads them again, and
        // the record stops naming a removal that was not finished once it is.
        return new RegistrationPass(
            [.. registered.Clients.Select(client => still.Contains(client.Key) ? takenOut(client) : client)],
            registered.Problem,
            registered.ChangedNothing && removed.ChangedNothing && settings.After(owed).Equals(settings),
            Removals: owed);

        Task<RegistrationPass> registerAsync(IReadOnlyList<string>? leftOut, RegistrationBudget? limit) =>
            McpRegistrar.ApplyAsync(apps: null, intent, imagePath, tool, logger, commandArguments: relay, budget: limit, toolApproval: settings.ApprovalWord, leftOut: leftOut, toTakeOut: settings.ToTakeOut);

        ClientRegistration? answered(string key) =>
            removed.Clients.FirstOrDefault(answer => string.Equals(answer.Key, key, StringComparison.Ordinal));

        // The unregister's answer about the app, or, where there is none, what may still be there and why.
        ClientRegistration takenOut(ClientRegistration client) =>
            answered(client.Key)
            ?? client with { Report = client.Report with { Detail = $"{client.Report.Detail} {removed.Problem}".TrimEnd() } };
    }

    /// <summary>Whether there is time for another run, and what it may take: nothing to keep to where the runs have no limit together.</summary>
    private static bool HasLeft(RegistrationBudget? within, TimeSpan spent, out RegistrationBudget? left)
    {
        left = within?.After(spent);

        return within is null || left is not null;
    }
}
