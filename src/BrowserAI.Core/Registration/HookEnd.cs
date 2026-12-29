// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Registration;

/// <summary>
/// The file an install or an update hook leaves in the install root as it ends. Its time says when
/// Velopack is about to end every process of the install.
/// </summary>
/// <remarks>
/// <para>
/// Velopack does that right after a hook has returned. A background that starts then would run
/// RegisterAI inside that moment, and it would be ended in the middle of a change to an app. So a
/// pass reads this file once it holds the lock, and begins only when
/// <see cref="ProcessBounds.AfterAnotherPass"/> has gone by.
/// </para>
/// <para>
/// The hook writes it inside the lock (<see cref="RegistrationPassLock"/>), as the last thing
/// before it lets go, so that the next pass always reads it. Only the file's time counts, so no
/// reader can meet half of it. An uninstall leaves a marker of its own
/// (<see cref="SettingsRegistration.UninstallMarkerFileName"/>).
/// </para>
/// </remarks>
internal static class HookEnd
{
    /// <summary>The file's name, in the install root.</summary>
    public const string FileName = "hook-ended";

    /// <summary>Where the file is.</summary>
    public static string In(string installRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installRoot);
        return Path.Combine(installRoot, FileName);
    }

    /// <summary>Says that a hook ends now. A failure is logged and never thrown.</summary>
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

    /// <summary>
    /// How much of <see cref="ProcessBounds.AfterAnotherPass"/> is left since a hook of this install
    /// ended, or zero.
    /// </summary>
    /// <remarks>
    /// A time far ahead of the clock counts as none: the clock was set back, and a pass must not wait
    /// for that time to come round again.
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
