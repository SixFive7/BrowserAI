// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Registration;

/// <summary>What one pass that follows the settings concluded.</summary>
/// <param name="Intent">What asked for it: a start, or a setting changed on the page.</param>
/// <param name="At">When it ran.</param>
/// <param name="NotFollowed">Why no app was looked at, or <see langword="null"/> when RegisterAI was run.</param>
/// <param name="Clients">One per app RegisterAI answered about, in its order; empty when <paramref name="NotFollowed"/> is set, and where <paramref name="Problem"/> covers them all.</param>
/// <param name="Wrote">Whether the pass had something to say, which is also when the record was written.</param>
/// <param name="Problem">Why the run, or part of it, says nothing about any app (<see cref="RegistrationPass.Problem"/>), or <see langword="null"/>.</param>
/// <param name="TryAgain">Whether the same pass can do better a little later: for a reason of the run (<see cref="RegistrationPass.TryAgain"/>), or because the settings could not be read (<see cref="RegistrationSettingsReading.MayPass"/>).</param>
internal sealed record FollowOutcome(RegistrationIntent Intent, DateTimeOffset At, string? NotFollowed, IReadOnlyList<ClientRegistration> Clients, bool Wrote, string? Problem = null, bool TryAgain = false)
{
    /// <summary>What the pass concluded for one app, or <see langword="null"/>.</summary>
    public ClientRegistration? For(string key) =>
        Clients.FirstOrDefault(client => string.Equals(client.Key, key, StringComparison.Ordinal));
}

/// <summary>
/// Makes each app's entry what BrowserAI's settings say: at every start of the background, and
/// when a person changes a setting on the page.
/// </summary>
/// <remarks>
/// <para>
/// One <c>register</c>, with no reading before it: RegisterAI reads every app and writes only
/// what differs. RegisterAI 1.0.0 took 0.8 s with three apps where nothing changed, and 2.8 s
/// where it wrote all three. Where a person switched an app off, <see cref="RegistrationRuns"/>
/// asks which apps there are first, and takes our entry out of that app afterwards.
/// </para>
/// <para>
/// Only one thing is remembered between starts: that BrowserAI still has to be taken out of an
/// app (<see cref="RegistrationSettings.ToTakeOut"/>), which no app's own settings can say. An
/// app that takes a write of an approval and does not keep it would cost a write at every start.
/// </para>
/// <para>
/// Never <c>--replace</c>: without it RegisterAI keeps an entry of ours that names this server
/// and writes only the setting that differs, so a rule a person wrote for one tool survives.
/// </para>
/// <para>
/// A pass never throws. What it could not do is a sentence in its outcome and a line in the log.
/// One that changed nothing (<see cref="McpRegistrar.ChangedNothing"/>) is one line in the log
/// and no record.
/// </para>
/// </remarks>
internal static class SettingsRegistration
{
    /// <summary>
    /// The file an uninstall writes into the install root before it stops the background. A pass that
    /// meets it follows nothing, so a background started while an uninstall runs cannot put back an
    /// entry the uninstall takes out. An install takes it away (<see cref="HookRegistration"/>).
    /// </summary>
    public const string UninstallMarkerFileName = "uninstalling";

    /// <summary>Where the marker of an uninstall under way is.</summary>
    public static string UninstallMarkerIn(string installRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installRoot);
        return Path.Combine(installRoot, UninstallMarkerFileName);
    }

    /// <summary>Whether an uninstall is under way in an install root.</summary>
    public static bool UninstallUnderWayIn(string installRoot) => File.Exists(UninstallMarkerIn(installRoot));

    /// <summary>Makes each app's entry follow BrowserAI's settings.</summary>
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
            // A test pack handed no folders of the apps' settings starts no RegisterAI at all.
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
                return NotFollowed(intent, at, why) with { TryAgain = reading.MayPass };
            }

            var resolution = await RegistrationTarget.ResolveAsync(imagePath).ConfigureAwait(false);

            if (resolution.Target is not { } target)
            {
                // A build that is not installed: nothing of it is ever registered, and no RegisterAI is started to read either.
                RegistrationLog.NotInstalledFollowsNothing(logger, resolution.Refusal);
                return NotFollowed(intent, at, resolution.Refusal) with { TryAgain = resolution.MayPass };
            }

            // Before the look at a stop, because this read waits for a program that has the file open.
            var relay = await InstallerSettings.RelayArgumentsForAsync(imagePath, packId, clock).ConfigureAwait(false);

            if (Stopped(target.InstallRoot, stopping) is { } before)
            {
                RegistrationLog.NotFollowed(logger, intent, before);
                return NotFollowed(intent, at, before);
            }

            var pass = await RegistrationRuns.RegisterAsync(settings, intent, imagePath, tool, relay, logger, within: null, () => Stopped(target.InstallRoot, stopping), note: apps => NoteAsync(dataRoot, apps, logger)).ConfigureAwait(false);

            // An uninstall that began while the apps were read is not undone by a pass that read them first.
            if (pass.Stopped)
            {
                RegistrationLog.NotFollowed(logger, intent, pass.Problem!);
                return NotFollowed(intent, at, pass.Problem!);
            }

            await SettleAsync(dataRoot, pass, logger).ConfigureAwait(false);

            if (pass.ChangedNothing)
            {
                if (pass.FoundNoApp)
                {
                    RegistrationLog.NoAppFound(logger, intent);
                }
                else
                {
                    RegistrationLog.InStep(logger, intent);
                }

                return new FollowOutcome(intent, at, null, pass.Clients, Wrote: false);
            }

            await HookRegistration.WriteRecordAsync(dataRoot, pass.Clients, pass.Problem, intent, version, logger).ConfigureAwait(false);

            return new FollowOutcome(intent, at, null, pass.Clients, Wrote: true, pass.Problem, pass.TryAgain);
        }
#pragma warning disable CA1031 // The pass's boundary: a start is never held up or failed by it, and the reason is a sentence.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            RegistrationLog.PassFailed(logger, failure);
            return NotFollowed(intent, at, $"Following the settings failed: {failure.Message}") with { TryAgain = true };
        }
    }

    /// <summary>
    /// Writes into the settings that BrowserAI still has to be taken out of these apps, before that is done. Never throws.
    /// </summary>
    /// <remarks>Only for a caller that has the lock of <see cref="RegistrationPassLock"/>, as <see cref="SettleAsync"/>.</remarks>
    /// <param name="dataRoot">The data root, which holds the settings.</param>
    /// <param name="apps">The apps, by id.</param>
    /// <param name="logger">Where a failure is said.</param>
    /// <param name="patience">How long a program that has the file open is waited out, or <see langword="null"/> for the ordinary time.</param>
    /// <returns>Whether the settings say it now.</returns>
    internal static Task<bool> NoteAsync(string dataRoot, IReadOnlyList<string> apps, ILogger logger, TimeSpan? patience = null) =>
        WriteAsync(dataRoot, apps.ToDictionary(static app => app, static _ => true, StringComparer.Ordinal), logger, patience, clock: null);

    /// <summary>
    /// Writes into the settings which apps BrowserAI still has to be taken out of, where a pass has
    /// changed that. Never throws: after a failure the file still names the app, and the next start
    /// takes BrowserAI out of it once more.
    /// </summary>
    /// <remarks>
    /// Only for a caller that has the lock of <see cref="RegistrationPassLock"/>: the file is read, changed and
    /// written, and another writer in between would lose its change. It is read again and not taken from
    /// the start of the pass, because the pass can have taken minutes.
    /// </remarks>
    /// <param name="dataRoot">The data root, which holds the settings.</param>
    /// <param name="pass">What the pass did.</param>
    /// <param name="logger">Where a failure is said.</param>
    /// <param name="patience">How long a program that has the file open is waited out, or <see langword="null"/> for the ordinary time.</param>
    /// <param name="clock">What that is counted on, or <see langword="null"/> for the PC's clock.</param>
    internal static async Task SettleAsync(string dataRoot, RegistrationPass pass, ILogger logger, TimeSpan? patience = null, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(pass);

        if (pass.Removals is { Count: > 0 } removals)
        {
            _ = await WriteAsync(dataRoot, removals, logger, patience, clock).ConfigureAwait(false);
        }
    }

    private static async Task<bool> WriteAsync(string dataRoot, IReadOnlyDictionary<string, bool> removals, ILogger logger, TimeSpan? patience, TimeProvider? clock)
    {
        var file = RegistrationSettingsFile.In(dataRoot);

        try
        {
            if ((await file.ReadAsync().ConfigureAwait(false)).Settings is not { } settings)
            {
                return false;
            }

            var after = settings.After(removals);

            if (!after.Equals(settings))
            {
                await file.WriteAsync(after, patience, clock).ConfigureAwait(false);
            }

            return true;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            RegistrationLog.NotSettled(logger, file.Where, failure);
            return false;
        }
    }

    /// <summary>What a pass or a change concludes when the background is stopping.</summary>
    internal const string StoppingSentence = "BrowserAI is stopping, so nothing was set up or removed.";

    /// <summary>What a pass concludes when it meets the marker of an uninstall under way.</summary>
    internal static string UninstallingSentence(string installRoot) => $"BrowserAI is being uninstalled from '{installRoot}', so nothing was set up or removed.";

    /// <summary>Why nothing more may be set up or removed, or <see langword="null"/> when it may.</summary>
    /// <param name="installRoot">The install, or <see langword="null"/> for a build that is not installed.</param>
    /// <param name="stopping">Cancelled once the background stops.</param>
    internal static string? Stopped(string? installRoot, CancellationToken stopping) =>
        installRoot is not null && UninstallUnderWayIn(installRoot)
            ? UninstallingSentence(installRoot)
            : stopping.IsCancellationRequested
                ? StoppingSentence
                : null;

    private static FollowOutcome NotFollowed(RegistrationIntent intent, DateTimeOffset at, string why) => new(intent, at, why, [], Wrote: false);
}
