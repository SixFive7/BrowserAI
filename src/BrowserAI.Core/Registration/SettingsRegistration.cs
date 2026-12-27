// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Registration;

/// <summary>What one pass that follows the settings concluded.</summary>
/// <param name="Intent">What asked for it: a start, or a setting changed on the page.</param>
/// <param name="At">When it ran.</param>
/// <param name="NotFollowed">
/// Why no app was looked at, or <see langword="null"/> when RegisterAI was run: the settings
/// could not be read, this build is not installed, an uninstall is under way, or the background
/// is stopping.
/// </param>
/// <param name="Clients">One per app RegisterAI answered about, in its order; empty when <paramref name="NotFollowed"/> is set, and where <paramref name="Problem"/> covers them all.</param>
/// <param name="Wrote">Whether the pass had something to say, which is also when the record was written.</param>
/// <param name="Problem">Why the run, or part of it, says nothing about any app (<see cref="RegistrationPass.Problem"/>), or <see langword="null"/>. Added 2026-12-26.</param>
internal sealed record FollowOutcome(RegistrationIntent Intent, DateTimeOffset At, string? NotFollowed, IReadOnlyList<ClientRegistration> Clients, bool Wrote, string? Problem = null)
{
    /// <summary>What the pass concluded for one app, or <see langword="null"/>.</summary>
    /// <param name="key">The app's <see cref="AiApp.Key"/>.</param>
    /// <returns>The app's part of the pass.</returns>
    public ClientRegistration? For(string key) =>
        Clients.FirstOrDefault(client => string.Equals(client.Key, key, StringComparison.Ordinal));
}

/// <summary>
/// Makes each app's entry what BrowserAI's settings say: at every start of the background,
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
/// ⚠️ <b>One <c>register</c>, and nothing read before it, since 2026-12-26.</b> RegisterAI reads
/// every app, writes only what differs, and answers in under a second when nothing does, so
/// asking it to register is asking it to look. Measured with three apps on one PC: 0.8 s where
/// nothing changed, on 2026-12-27, and 2.8 s where it wrote all three, the day before. Where a
/// person switched an app off, <see cref="RegistrationRuns"/> asks which apps there are before it,
/// and takes an entry of ours out of that app after it.
/// <i>Previously a start ran <c>status</c>, judged each app here, and ran a <c>register</c> or an
/// <c>unregister</c> for those that differed.</i>
/// </para>
/// <para>
/// ⚠️ <b>One thing is remembered from one start to the next, since 2026-12-27: that BrowserAI still
/// has to be taken out of an app a person switched off</b>
/// (<see cref="RegistrationSettings.ToTakeOut"/>), which no app's own settings can say. <i>Corrected
/// that day (previously "Nothing is remembered from one start to the next, since the same day").</i>
/// An approval an app did not keep is not remembered since 2026-12-26. <i>Previously
/// the record held an approval an app had not kept, by that app's executable, and a start did not
/// ask for it again until something changed (<c>approvalNotKept</c>)</i>, because asking cost a
/// start of that app each time. RegisterAI 1.0.0 answers such a run without writing: 0.9 s where a
/// person's own rule wins, measured with a deny rule in one app's settings. The build's choice, for
/// his review. <b>Not measured</b>: an app that takes a write and does not keep it, which would cost a
/// write at every start.
/// </para>
/// <para>
/// <b>A start that changed nothing says nothing</b>, by RegisterAI's own rule
/// (<see cref="McpRegistrar.ChangedNothing"/>): one line in the log, no record, and nothing on the
/// page that a reading of each app does not show as well. Everything else is in the record, in the
/// log and on the page, a removal that was finished included.
/// </para>
/// <para>
/// <b>Never <c>--replace</c></b>: a register over an entry of ours that names this server keeps
/// it, and RegisterAI writes only the setting that differs, so a rule a person wrote for one tool
/// survives a start.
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

            var relay = await InstallerSettings.RelayArgumentsForAsync(imagePath, packId).ConfigureAwait(false);
            var pass = await RegistrationRuns.RegisterAsync(settings, intent, imagePath, tool, relay, logger, within: null, () => Stopped(target, stopping)).ConfigureAwait(false);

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

            return new FollowOutcome(intent, at, null, pass.Clients, Wrote: true, pass.Problem);
        }
#pragma warning disable CA1031 // The pass's boundary: a start is never held up or failed by it, and the reason is a sentence.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            RegistrationLog.PassFailed(logger, failure);
            return NotFollowed(intent, at, $"Following the settings failed: {failure.Message}");
        }
    }

    /// <summary>
    /// Writes into the settings which apps BrowserAI still has to be taken out of, where a pass has
    /// changed that (<see cref="RegistrationSettings.ToTakeOut"/>).
    /// </summary>
    /// <param name="dataRoot">The data root, where the settings are.</param>
    /// <param name="pass">The pass.</param>
    /// <param name="logger">Where a failure is said.</param>
    /// <returns>The write. Never throws: the file then still names the app, and the next start takes BrowserAI out of it once more.</returns>
    /// <remarks>
    /// <b>The file is read again first</b>, so that what is written is the settings as they stand and
    /// this one thing. Every change on the page takes the gate and the lock this pass holds
    /// (<see cref="SettingsFollower"/>), so nothing changes them in between but a hook that did not
    /// wait any longer.
    /// </remarks>
    internal static async Task SettleAsync(string dataRoot, RegistrationPass pass, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(pass);

        if (pass.Removals is not { Count: > 0 } removals)
        {
            return;
        }

        var file = RegistrationSettingsFile.In(dataRoot);

        try
        {
            if ((await file.ReadAsync().ConfigureAwait(false)).Settings is { } settings && settings.After(removals) is var after && !after.Equals(settings))
            {
                await file.WriteAsync(after).ConfigureAwait(false);
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            RegistrationLog.NotSettled(logger, file.Where, failure);
        }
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
}
