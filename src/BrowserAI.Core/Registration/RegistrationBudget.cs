// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Sessions;

namespace BrowserAI.Registration;

/// <summary>
/// What one run of RegisterAI may take, sized against what limits its caller: Velopack's limit for
/// a hook, RegisterAI's own default everywhere else.
/// </summary>
/// <param name="Timeout">RegisterAI's <c>--timeout</c>, which bounds every app's call in the run.</param>
/// <param name="Wait">How long BrowserAI waits before it stops RegisterAI, its output included.</param>
internal sealed record RegistrationBudget(TimeSpan Timeout, TimeSpan Wait)
{
    /// <summary>
    /// Where nothing outside BrowserAI limits the wait: the page, a read of the status and a start of
    /// the background.
    /// </summary>
    public static RegistrationBudget Unbounded { get; } = new(ProcessBounds.RegisterAiTimeout, ProcessBounds.RegisterAiBudget);

    /// <summary>The install hook, inside Velopack's 30 s together with the sign-in task.</summary>
    public static RegistrationBudget Install { get; } = new(ProcessBounds.RegisterAiInstallTimeout, ProcessBounds.RegisterAiInstallBudget);

    /// <summary>
    /// The least the uninstall hook gives a run: what is left when stopping the background has taken
    /// its whole bound.
    /// </summary>
    public static RegistrationBudget Uninstall { get; } = new(ProcessBounds.RegisterAiUninstallTimeout, ProcessBounds.RegisterAiUninstallBudget);

    /// <summary>
    /// What a hook that writes the sign-in task can wait for it: one call to the Task Scheduler, and a program that has the
    /// saved copy open.
    /// </summary>
    private static TimeSpan SignInTaskAndItsCopy => ProcessBounds.ScheduledTasksCallBound + ProcessBounds.SavedTaskPatience;

    /// <summary>
    /// The longest the install hook waits for another pass (<see cref="RegistrationPassLock"/>): what is left of
    /// Velopack's 30 s after the sign-in task, the read of the settings, the least a run is given and
    /// <see cref="ProcessBounds.HookMargin"/>.
    /// </summary>
    /// <param name="elapsed">How long the hook has run.</param>
    public static TimeSpan InstallPassWaitAfter(TimeSpan elapsed) =>
        LeftOf(ProcessBounds.VelopackInstallHookLimit, elapsed + SignInTaskAndItsCopy + SessionTimes.TextRecordPatience + Uninstall.Wait + ProcessBounds.HookMargin);

    /// <summary>
    /// The budget of the install hook's run: what is left of Velopack's 30 s, between
    /// <see cref="Uninstall"/> and <see cref="Install"/>.
    /// </summary>
    /// <param name="elapsed">
    /// How long the hook has run when the registration starts, a wait for another pass and every step for
    /// Windows included.
    /// </param>
    /// <remarks>
    /// Those steps are done by then. When the sign-in task took its whole
    /// <see cref="ProcessBounds.ScheduledTasksCallBound"/> and nothing else took time, the run still gets
    /// <see cref="Install"/>.
    /// </remarks>
    public static RegistrationBudget ForInstallAfter(TimeSpan elapsed)
    {
        var left = ProcessBounds.VelopackInstallHookLimit - elapsed - ProcessBounds.HookMargin;

        if (left >= Install.Wait)
        {
            return Install;
        }

        if (left <= Uninstall.Wait)
        {
            return Uninstall;
        }

        return new(TimeSpan.FromSeconds(Math.Floor((left - (Install.Wait - Install.Timeout)).TotalSeconds)), left);
    }

    /// <summary>
    /// How long the install hook goes on trying to replace the settings while a program has them open: what is left of
    /// Velopack's 30 s after <see cref="ProcessBounds.HookMargin"/>. With nothing left it tries once.
    /// </summary>
    /// <param name="elapsed">How long the hook has run.</param>
    public static TimeSpan InstallFilePatienceAfter(TimeSpan elapsed) =>
        LeftOf(ProcessBounds.VelopackInstallHookLimit, elapsed + ProcessBounds.HookMargin);

    /// <summary>
    /// What is left of this budget for another run, or <see langword="null"/> when that is less than a
    /// whole second for RegisterAI.
    /// </summary>
    /// <remarks>
    /// The install hook makes up to three runs in one budget, so what is left is never rounded up.
    /// </remarks>
    public RegistrationBudget? After(TimeSpan spent)
    {
        var left = Wait - spent;
        var timeout = TimeSpan.FromSeconds(Math.Floor((left - (Wait - Timeout)).TotalSeconds));

        return timeout > TimeSpan.Zero ? new(timeout, left) : null;
    }

    /// <summary>
    /// The longest the update hook waits for another pass: what is left of Velopack's 15 s after the
    /// sign-in task and <see cref="ProcessBounds.HookMargin"/>.
    /// </summary>
    /// <param name="elapsed">How long the hook has run.</param>
    public static TimeSpan UpdatePassWaitAfter(TimeSpan elapsed) =>
        LeftOf(ProcessBounds.VelopackUpdateHookLimit, elapsed + SignInTaskAndItsCopy + ProcessBounds.HookMargin);

    /// <summary>
    /// The longest the uninstall hook waits for the background to stop: <see cref="ProcessBounds.BackgroundStopBound"/>, or
    /// what is left when the hook has spent time before it. Never less than <see cref="ProcessBounds.HookMargin"/>, because
    /// a background that is not asked at all is ended with its browsers open.
    /// </summary>
    /// <param name="elapsed">How long the hook has run.</param>
    public static TimeSpan UninstallStopAfter(TimeSpan elapsed)
    {
        var left = UninstallPassWaitAfter(elapsed);

        return left < ProcessBounds.HookMargin ? ProcessBounds.HookMargin
            : left < ProcessBounds.BackgroundStopBound ? left
            : ProcessBounds.BackgroundStopBound;
    }

    /// <summary>
    /// The longest the uninstall hook waits for another pass: what is left of Velopack's 60 s after the
    /// least a run is given, the sign-in task and <see cref="ProcessBounds.HookMargin"/>.
    /// </summary>
    /// <param name="elapsed">How long the hook has run, the stop of the background included.</param>
    public static TimeSpan UninstallPassWaitAfter(TimeSpan elapsed) =>
        LeftOf(ProcessBounds.VelopackUninstallHookLimit, elapsed + ProcessBounds.ScheduledTasksCallBound + ProcessBounds.HookMargin + Uninstall.Wait);

    /// <summary>What is left of a limit, and never less than nothing.</summary>
    private static TimeSpan LeftOf(TimeSpan limit, TimeSpan taken) => limit > taken ? limit - taken : TimeSpan.Zero;

    /// <summary>
    /// The budget of the uninstall hook's run: what is left of Velopack's 60 s, between
    /// <see cref="Uninstall"/> and <see cref="Unbounded"/>.
    /// </summary>
    /// <param name="elapsed">
    /// How long the hook has run when the registration starts, a wait for another pass included.
    /// </param>
    /// <remarks>
    /// It goes by the time left, because stopping the background takes nothing when none runs and up to
    /// <see cref="ProcessBounds.BackgroundStopBound"/> when one closes its sessions slowly.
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
