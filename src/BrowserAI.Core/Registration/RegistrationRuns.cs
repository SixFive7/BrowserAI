// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Registration;

/// <summary>
/// The runs of RegisterAI that make every app follow BrowserAI's settings. The install hook, every
/// start of the background and every change on the page use them.
/// </summary>
/// <remarks>
/// <para>
/// With no app switched off it is one <c>register</c> that names no app, so an app that a later
/// RegisterAI knows is included.
/// </para>
/// <para>
/// With an app switched off, that <c>register</c> leaves it out with <c>--except-harness</c>.
/// RegisterAI refuses the whole call over an id it does not know, so <c>describe</c> comes first,
/// and only the ids it lists are passed. A register removes nothing, so an <c>unregister</c>
/// follows for an app left out that still has an entry of ours or could not be read, and once for
/// every switch that goes off, whatever is read there
/// (<see cref="RegistrationSettings.ToTakeOut"/>): an entry that is gone can have left its approval
/// behind. It is made again at each start until RegisterAI answers that nothing of ours is left,
/// and never after that, because it would also take out the same rule where a person wrote it.
/// </para>
/// </remarks>
internal static class RegistrationRuns
{
    /// <summary>
    /// What a run is told that has no time left, which only the install hook's budget can cause.
    /// </summary>
    internal const string OutOfTime = "This set-up ran out of time, so BrowserAI's next start does the rest.";

    /// <summary>What a run is told that may not remove anything, because the settings do not say yet that it has to.</summary>
    private const string NotNoted = "BrowserAI could not write into its settings that it has to be taken out there, so it does that later by itself, at its next start at the latest.";

    /// <summary>
    /// Registers BrowserAI with every app but those a person switched off, and takes it out of those.
    /// It never throws.
    /// </summary>
    /// <param name="settings">BrowserAI's settings.</param>
    /// <param name="intent">What is asking.</param>
    /// <param name="imagePath">This process's own image, which decides the command.</param>
    /// <param name="tool">RegisterAI.</param>
    /// <param name="relay">The arguments the command is registered with.</param>
    /// <param name="logger">Where the runs report.</param>
    /// <param name="within">
    /// What all the runs together may take, or <see langword="null"/> for
    /// <see cref="RegistrationBudget.Unbounded"/> each.
    /// </param>
    /// <param name="stopped">
    /// Asked right before each run: why nothing more may be started, or <see langword="null"/> to go on. The caller
    /// waits for a run that has begun.
    /// </param>
    /// <param name="clock">
    /// What the time the runs took is read from, or <see langword="null"/> for the system's clock.
    /// </param>
    /// <param name="note">
    /// Writes into the settings that BrowserAI still has to be taken out of these apps, and says whether that is written
    /// now. Asked before the run that does it, for the apps that the settings do not name yet: a removal that fails can
    /// take the entry and leave the approval, and then nothing but the settings says that there is something left.
    /// </param>
    public static async Task<RegistrationPass> RegisterAsync(
        RegistrationSettings settings,
        RegistrationIntent intent,
        string? imagePath,
        IRegisterAi tool,
        IReadOnlyList<string> relay,
        ILogger logger,
        RegistrationBudget? within = null,
        Func<string?>? stopped = null,
        TimeProvider? clock = null,
        Func<IReadOnlyList<string>, Task<bool>>? note = null)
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

        // What may not be registered at all is refused before RegisterAI is started.
        if ((await RegistrationTarget.ResolveAsync(imagePath).ConfigureAwait(false)) is { Target: null } nowhere)
        {
            RegistrationLog.Refused(logger, nowhere.Refusal);
            return RegistrationPass.NotDone(nowhere.Refusal, nowhere.MayPass);
        }

        if (stopped?.Invoke() is { } early)
        {
            return RegistrationPass.StoppedBy(early);
        }

        var known = await RegistrationReader.KnownAsync(tool, within).ConfigureAwait(false);

        if (known.Unanswered is { } unanswered)
        {
            // Never the call for every app: that would set up the one that is switched off.
            var problem = $"{unanswered} Nothing was changed, because an app is switched off in BrowserAI's settings and RegisterAI could not be told to leave it out. BrowserAI tries again by itself, at its next start at the latest.";

            RegistrationLog.NoAnswer(logger, intent, problem);
            return RegistrationPass.NotDone(problem, tryAgain: true);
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
        var unnoted = still.Where(app => !settings.ToTakeOut.Contains(app)).ToList();
        var notNow = still.Count is 0 ? null
            : stopped?.Invoke()
                ?? (note is null || unnoted.Count is 0 || await note(unnoted).ConfigureAwait(false) ? null : NotNoted)
                ?? (HasLeft(within, time.GetElapsedTime(started), out budget) ? null : OutOfTime);
        var removed = notNow is null
            ? await McpRegistrar.ApplyAsync(still, RegistrationIntent.Uninstall, imagePath, tool, logger, budget: budget, stopped: stopped).ConfigureAwait(false)
            : RegistrationPass.NotDone(notNow, tryAgain: true);

        // What the register before it did still counts, and the removal is still owed.
        removed = removed.Stopped ? RegistrationPass.NotDone(removed.Problem!, tryAgain: true) : removed;

        var owed = removals.ToDictionary(static app => app.Key, app => app.Value && answered(app.Key)?.Report.IsWhatWasAskedFor is not true, StringComparer.Ordinal);

        // A pass that has to write the settings has something to say: the page then reads them again, and
        // the record no longer names a removal that is done.
        return new RegistrationPass(
            [.. registered.Clients.Select(client => still.Contains(client.Key) ? takenOut(client) : client)],
            registered.Problem,
            registered.ChangedNothing && removed.ChangedNothing && settings.After(owed).Equals(settings),
            Removals: owed,
            TryAgain: registered.TryAgain || removed.TryAgain);

        Task<RegistrationPass> registerAsync(IReadOnlyList<string>? leftOut, RegistrationBudget? limit) =>
            McpRegistrar.ApplyAsync(apps: null, intent, imagePath, tool, logger, commandArguments: relay, budget: limit, toolApproval: settings.ApprovalWord, leftOut: leftOut, toTakeOut: settings.ToTakeOut, stopped: stopped);

        ClientRegistration? answered(string key) =>
            removed.Clients.FirstOrDefault(answer => string.Equals(answer.Key, key, StringComparison.Ordinal));

        // The unregister's answer about the app, or, without one, what may still be there and why.
        ClientRegistration takenOut(ClientRegistration client) =>
            answered(client.Key)
            ?? client with { Report = client.Report with { Detail = $"{client.Report.Detail} {removed.Problem}".TrimEnd() } };
    }

    /// <summary>
    /// Whether there is time for another run, and what it may take. Without a limit for all the runs
    /// together there always is.
    /// </summary>
    private static bool HasLeft(RegistrationBudget? within, TimeSpan spent, out RegistrationBudget? left)
    {
        left = within?.After(spent);

        return within is null || left is not null;
    }
}
