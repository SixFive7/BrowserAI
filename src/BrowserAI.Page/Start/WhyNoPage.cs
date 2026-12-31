// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Hosting;
using BrowserAI.Updates;
using static BrowserAI.Page.Start.PersonStartEnd;

namespace BrowserAI.Page.Start;

/// <summary>
/// Every reason a person's start gives no page, as the person reads it: what is the matter, and what to do about
/// it. They stand together so that they can be read beside each other, in the same words for the same thing.
/// </summary>
/// <remarks>
/// The log has its own line for each, with the details that only somebody who repairs BrowserAI wants. A text
/// names the log only where the text itself does not say enough.
/// </remarks>
internal static class WhyNoPage
{
    private const string Reinstall = "Install BrowserAI again, which registers the task.";

    /// <summary>One sign of life says nothing of how the browsers are doing, so it promises nothing about them.</summary>
    private const string LivesAndNoPage = "BrowserAI gave a sign of life, but its page has not opened. This start ended nothing, so the browsers it drives stay open.";

    /// <summary>The background refused, in its own words, which say what to do.</summary>
    public static NoPage Refused(string? why, string logPath) =>
        why is { Length: > 0 }
            ? new(why, Log(logPath))
            : new("BrowserAI did not open its page and gave no reason.", TryAgain(logPath));

    /// <summary>The name of the background's pipe is another account's, and only a person can find out what that one runs.</summary>
    public static NoPage PipeNotOurs(string whose) =>
        new(whose, "End the program of that account, or restart the PC. Then start BrowserAI from the Start Menu again.");

    public static NoPage NoAddress(string logPath) =>
        new("BrowserAI answered and did not say where its page is.", TryAgain(logPath));

    public static NoPage NotOpened(string logPath) =>
        new(
            "BrowserAI's page did not open in a browser.",
            "Look in Windows Settings, under Apps, Default apps, whether a web browser is chosen. Then start BrowserAI from the Start Menu again.\n\n" + Log(logPath));

    /// <summary>The background gave a sign of life, and its page stays away. A person can end it, and then loses the browsers.</summary>
    public static NoPage LivesWithoutAPage(string logPath) =>
        new(
            LivesAndNoPage,
            "Start BrowserAI from the Start Menu again in a moment. When its page still does not open, restart the PC, which closes every browser it drives.\n\n" + Log(logPath));

    /// <inheritdoc cref="LivesWithoutAPage"/>
    public static NoPage LivesAndNotInstalled(string command) =>
        new(
            LivesAndNoPage,
            $"Start this copy again in a moment. When its page still does not open, end its background in Task Manager, which closes every browser it drives, and start that with this command:\n\n{command}");

    public static NoPage HungAndNotEnded(string logPath) =>
        new(
            "BrowserAI is running and does not answer, and this start could not end it.",
            "Restart the PC, which ends it. Then start BrowserAI from the Start Menu again.\n\n" + Log(logPath));

    public static NoPage HungAndNotInstalled(string command) =>
        new(
            "BrowserAI is running and does not answer. This copy of it is not installed, so this start does not end it.",
            $"End it in Task Manager. Then start its background with this command, and start this copy again:\n\n{command}");

    /// <summary>The background that this start had the task start does not answer. The next start judges that one hung and ends it.</summary>
    public static NoPage TheNewOneHangs(string logPath) =>
        new(
            "BrowserAI was started and does not answer.",
            "Start BrowserAI from the Start Menu again. That start ends the one that does not answer and starts another.\n\n" + Log(logPath));

    public static NoPage NotInstalled(string command) =>
        new(
            "BrowserAI is not running, and this copy of it is not installed, so nothing starts it.",
            $"Start its background with this command, and then start this copy again:\n\n{command}");

    /// <summary>It is installed and its pack id is unknown, so the task has no name.</summary>
    public static NoPage NoTaskName() =>
        new("BrowserAI is not running, and this install does not know the name of the task that starts it.", Reinstall);

    /// <summary>It does not say that BrowserAI starts by itself after the update: with its task disabled or deleted it does not.</summary>
    public static NoPage TheUpdaterStillRuns() =>
        new(
            "BrowserAI's updater is still running, so BrowserAI has not started.",
            "Start BrowserAI from the Start Menu again in a few minutes. When this message comes again, restart the PC.");

    public static NoPage NoSavedTask() =>
        new("The task that starts BrowserAI is missing, and the copy of it that the install saved could not be read.", Reinstall);

    /// <param name="scheduler">What the Task Scheduler said.</param>
    public static NoPage TaskNotRegistered(string scheduler) =>
        new($"The task that starts BrowserAI is missing, and Windows did not register it again. {scheduler}", Reinstall);

    /// <summary>Windows did not answer in time and may have registered it since, so the next start can find it there.</summary>
    /// <param name="scheduler">What the Task Scheduler said.</param>
    /// <param name="logPath">The log.</param>
    public static NoPage TaskNotRegisteredInTime(string scheduler, string logPath) =>
        new($"The task that starts BrowserAI is missing, and Windows has not said that it registered it again. {scheduler}", TryAgain(logPath));

    /// <summary>BrowserAI leaves a disabled task disabled, because a person did that.</summary>
    public static NoPage TaskDisabled(string task) =>
        new(
            $"The task that starts BrowserAI, '{task}', is disabled, and BrowserAI leaves it so.",
            "Enable it in Task Scheduler, under Task Scheduler Library. Then start BrowserAI from the Start Menu again.");

    /// <param name="task">The task's name.</param>
    /// <param name="account">A sentence that names the account, or <see langword="null"/>.</param>
    public static NoPage TaskNotOurs(string task, string? account) =>
        new(
            $"The task that starts BrowserAI, '{task}', belongs to another Windows account on this PC, so BrowserAI leaves it alone.{(account is { Length: > 0 } ? " " + account : string.Empty)}",
            "Delete it in Task Scheduler, under Task Scheduler Library, which takes administrator rights. Then start BrowserAI from the Start Menu again, which registers BrowserAI's own.");

    /// <param name="scheduler">What the Task Scheduler said.</param>
    /// <param name="logPath">The log.</param>
    public static NoPage TaskNotRun(string scheduler, string logPath) =>
        new($"Windows did not start BrowserAI. {scheduler}", TryAgain(logPath));

    public static NoPage RootRefused(RootRefusal refusal) =>
        new(
            $"BrowserAI does not start, because it will not serve out of its {refusal.Noun} '{refusal.Root}': {refusal.Why}.",
            $"To put that right, {refusal.Remedy}");

    public static NoPage NotReadyInTime(TimeSpan bound, string logPath) =>
        new(string.Create(CultureInfo.InvariantCulture, $"BrowserAI was started and was not ready within {bound.TotalSeconds} seconds."), TryAgain(logPath));

    public static NoPage Unexpected(string logPath) =>
        new("BrowserAI met something it did not expect, so its page did not open.", TryAgain(logPath));

    /// <summary>
    /// What a person reads whose click on a notification asks for nothing that BrowserAI knows, or
    /// <see langword="null"/> when it does. Windows can start BrowserAI for a click and not hand the click over,
    /// and a notification can be of another version.
    /// </summary>
    public static NoPage? OfAClick(ToastClick? click) =>
        click is null or { Action: ToastAction.None }
            ? new(
                "BrowserAI was started by a click on its notification and could not tell what was clicked.",
                "Start BrowserAI from the Start Menu. Its page shows what the notification was about.")
            : null;

    /// <summary>The command that starts the background of a copy that is not installed.</summary>
    /// <remarks>
    /// It has the full path, because a bare <c>BrowserAI.exe</c> is found through the PATH, which leads to the
    /// installed copy, and that one's background serves another pipe.
    /// </remarks>
    public static string CommandFor(string executable, string dataRoot) => $"\"{executable}\" --background --data-root \"{dataRoot}\"";

    private static string TryAgain(string logPath) =>
        "Start BrowserAI from the Start Menu again, and restart the PC when that does not help.\n\n" + Log(logPath);

    private static string Log(string logPath) => $"BrowserAI's log:\n\n{logPath}";
}
