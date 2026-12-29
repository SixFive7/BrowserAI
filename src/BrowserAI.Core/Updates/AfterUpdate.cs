// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;
using Velopack;

namespace BrowserAI.Updates;

/// <summary>What the start Velopack made after an apply found.</summary>
internal enum AfterUpdateOutcome
{
    /// <summary>This process is the version the apply was for: the update is installed.</summary>
    Installed,

    /// <summary>This process is another version, the one the apply replaced: the update failed.</summary>
    Failed,

    /// <summary>The argument or this build's own version is not a version at all, so nothing can be said.</summary>
    NotAVersion,
}

/// <summary>The start Velopack makes once an apply has run: <c>--after-update &lt;version&gt;</c>.</summary>
/// <remarks>
/// <para>
/// The work after an update happens in this start and never in the <c>--veloapp-updated</c> hook:
/// Velopack 1.2 gives that hook 15 seconds and ends everything it started from the install root.
/// </para>
/// <para>
/// A failed apply starts the old version with the same arguments and the same
/// <c>VELOPACK_RESTART=true</c>. So the arguments carry the version being installed, and this
/// start compares it with its own. Every BrowserAI process is gone either way, so it asks for the
/// background in every outcome.
/// </para>
/// </remarks>
internal static class AfterUpdate
{
    /// <summary>The argument the restart carries, followed by the version the apply was for.</summary>
    public const string Argument = "--after-update";

    /// <summary>What the background hands Velopack to start BrowserAI with after an apply.</summary>
    public static IReadOnlyList<string> RestartArguments(string version)
    {
        ArgumentException.ThrowIfNullOrEmpty(version);
        return [Argument, version];
    }

    /// <summary>The value after <see cref="Argument"/>, or <see langword="null"/> when it is absent or has no value.</summary>
    public static string? TargetIn(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        for (var index = 0; index + 1 < arguments.Count; index++)
        {
            if (string.Equals(arguments[index], Argument, StringComparison.Ordinal))
            {
                return arguments[index + 1];
            }
        }

        return null;
    }

    /// <summary>
    /// The version a start is an after-update start for: the one its argument names, or, for a restart
    /// Velopack made without that argument, this build's own.
    /// </summary>
    /// <remarks>
    /// An older build that applies this one hands over no such argument. The process is the new version
    /// then, because a failed apply starts the old one. Taken for a person's start, it would open the
    /// page after an update.
    /// </remarks>
    /// <param name="arguments">The process's arguments.</param>
    /// <param name="restarted">Whether Velopack's restart started this process, as <c>VELOPACK_RESTART</c> said before it was cleared.</param>
    /// <param name="thisBuild">This build's version.</param>
    /// <returns>The version, or <see langword="null"/> for a start that is not an after-update start.</returns>
    public static string? TargetOf(IReadOnlyList<string> arguments, bool restarted, string thisBuild)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(thisBuild);

        return TargetIn(arguments) ?? (restarted ? thisBuild : null);
    }

    /// <summary>Tells an install from a failure, by Velopack's own comparison, which ignores build metadata and the case of a label.</summary>
    public static AfterUpdateOutcome Judge(string target, string running)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(running);

        if (!SemanticVersion.TryParse(target, out var wanted) || !SemanticVersion.TryParse(running, out var current))
        {
            return AfterUpdateOutcome.NotAVersion;
        }

        return wanted == current ? AfterUpdateOutcome.Installed : AfterUpdateOutcome.Failed;
    }

    /// <summary>Where Velopack writes its own account of an apply for one pack. A failed apply is at the end of it.</summary>
    public static string VelopackLogPath(string localAppData, string packId)
    {
        ArgumentException.ThrowIfNullOrEmpty(localAppData);
        ArgumentException.ThrowIfNullOrEmpty(packId);

        return Path.Combine(localAppData, "velopack", $"velopack_{packId}.log");
    }

    /// <summary>
    /// Raises the installed or the failed toast for an after-update start, then asks for the
    /// background.
    /// </summary>
    /// <param name="target">The version the apply was for.</param>
    /// <param name="running">The version this process is.</param>
    /// <param name="velopackLog">Velopack's log for this pack, named in the log line of a failure.</param>
    /// <param name="toasts">The update toasts.</param>
    /// <param name="askForBackground">Asks the Task Scheduler for the background; called in every outcome.</param>
    /// <param name="logger">Where the outcome is recorded.</param>
    /// <returns>What the start found.</returns>
    public static async Task<AfterUpdateOutcome> ReportAsync(
        string target,
        string running,
        string velopackLog,
        IUpdateToasts toasts,
        Func<Task> askForBackground,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(askForBackground);
        ArgumentNullException.ThrowIfNull(logger);

        var outcome = Judge(target, running);

        try
        {
            switch (outcome)
            {
                case AfterUpdateOutcome.Installed:
                    BackgroundUpdateLog.AfterUpdateInstalled(logger, target);
                    await toasts.InstalledAsync(target).ConfigureAwait(false);
                    break;

                case AfterUpdateOutcome.Failed:
                    BackgroundUpdateLog.AfterUpdateFailed(logger, target, running, velopackLog);
                    await toasts.FailedAsync(target).ConfigureAwait(false);
                    break;

                default:
                    BackgroundUpdateLog.AfterUpdateNotAVersion(logger, target, running);
                    break;
            }
        }
#pragma warning disable CA1031 // A toast that cannot be raised is a log line: the background must still be asked for, or BrowserAI stays down after the update.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.ToastFailed(logger, outcome.ToString(), failure);
        }

        await askForBackground().ConfigureAwait(false);
        return outcome;
    }
}
