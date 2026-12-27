// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Registration;

/// <summary>
/// The file an install or an update hook leaves in the install root as it ends, whose time says
/// when Velopack is about to end every process of the install.
/// </summary>
/// <remarks>
/// <para>
/// <b>Added 2026-12-26.</b> Velopack looks through every process once a hook has returned and
/// ends each one that runs from the install's folder. A background that waited for the hook
/// (<see cref="RegistrationPassLock"/>) knows that it met one; a background that started a
/// moment later finds the lock free and would start RegisterAI inside that look, which ends it,
/// and the app's own program it has at work with it, in the middle of a change. So every pass
/// reads this file once it holds the lock, and begins only when
/// <see cref="ProcessBounds.AfterAnotherPass"/> has gone by since a hook ended. <i>Corrected
/// 2026-12-27 for RegisterAI 1.0.0 (previously "in the middle of a client's start and leaves the
/// client suspended for good", which an older one does).</i>
/// </para>
/// <para>
/// <b>Written inside the lock</b>, as the last thing before the hook lets it go, so that a pass
/// that gets the lock after the hook always reads it. The time is the file's own, the one its
/// last write set, so no reader meets half a time. An uninstall writes none: its marker stops
/// every pass (<see cref="SettingsRegistration.UninstallMarkerFileName"/>).
/// </para>
/// </remarks>
internal static class HookEnd
{
    /// <summary>The file's name, in the install root.</summary>
    public const string FileName = "hook-ended";

    /// <summary>Where the file is.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <returns>The path.</returns>
    public static string In(string installRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installRoot);
        return Path.Combine(installRoot, FileName);
    }

    /// <summary>Says that a hook ends now, and never throws.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <param name="logger">Where a failure is said, or <see langword="null"/> when the log could not be opened.</param>
    /// <returns>The write.</returns>
    public static async Task SayAsync(string installRoot, ILogger? logger)
    {
        var path = In(installRoot);

        try
        {
            await File.WriteAllTextAsync(path, "A hook of BrowserAI's installer ended when this file was last written. For a few seconds after that the installer may end every BrowserAI, so none sets up an app in them.\n").ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            if (logger is not null)
            {
                RegistrationHookLog.EndNotSaid(logger, path, failure);
            }
        }
    }

    /// <summary>How much of <see cref="ProcessBounds.AfterAnotherPass"/> is left since a hook of this install ended.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <param name="clock">The clock.</param>
    /// <returns>The rest, or zero when no hook has ended in that time.</returns>
    /// <remarks>
    /// <b>A time ahead of the clock by more than the whole wait counts as none</b>: the clock was
    /// set back since, and a pass must not wait for it to come round again.
    /// </remarks>
    public static TimeSpan LeftAfterOneIn(string installRoot, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);

        DateTimeOffset ended;

        try
        {
            var file = new FileInfo(In(installRoot));

            if (!file.Exists)
            {
                return TimeSpan.Zero;
            }

            ended = file.LastWriteTimeUtc;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return TimeSpan.Zero;
        }

        var since = clock.GetUtcNow() - ended;

        if (since.Duration() >= ProcessBounds.AfterAnotherPass)
        {
            return TimeSpan.Zero;
        }

        return since > TimeSpan.Zero ? ProcessBounds.AfterAnotherPass - since : ProcessBounds.AfterAnotherPass;
    }
}
