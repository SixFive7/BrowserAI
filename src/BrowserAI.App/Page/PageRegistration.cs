// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.Registration;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging;

namespace BrowserAI.App.Page;

/// <summary>What the page asks of the registration code. The suite has a stand-in, so that no test starts an app or RegisterAI.</summary>
internal interface IPageRegistration
{
    /// <summary>Raised after each pass that made the entries follow the settings, a start's included.</summary>
    event Action? Followed;

    /// <summary>What the last such pass concluded, or <see langword="null"/> before the first.</summary>
    FollowOutcome? LastFollow { get; }

    Task<AppState> ReadAsync(CancellationToken cancellationToken);

    /// <summary>Reads which apps BrowserAI keeps set up, and whether they may use its tools without asking.</summary>
    Task<RegistrationSettingsReading> ReadSettingsAsync(CancellationToken cancellationToken);

    /// <summary>Changes BrowserAI's settings and makes every app's entry follow them.</summary>
    Task<FollowOutcome> ChangeSettingsAsync(Func<RegistrationSettings, RegistrationSettings> change, CancellationToken cancellationToken);

    /// <summary>Puts settings that cannot be read back to their defaults, keeps the old file, and makes every app's entry follow.</summary>
    Task<SettingsReset> ResetSettingsAsync(CancellationToken cancellationToken);

    /// <summary>Sets one app up for all the person's projects, rewriting an entry of ours, and turns its switch on.</summary>
    Task<RegistrationPass> RegisterAsync(AiApp who, CancellationToken cancellationToken);
}

/// <summary>The page's registration in the product, through RegisterAI.</summary>
/// <remarks>
/// Every change goes through the background's <see cref="SettingsFollower"/>, so that a start's pass and
/// a click never run RegisterAI at the same time, and every entry gets the approval that the settings
/// say. There is no removal here: an app is removed by turning its switch off, which every later start
/// follows. A set-up rewrites an entry of ours that is already there, because a person who clicks it
/// wants the product's version back.
/// </remarks>
internal sealed class RegisterAiPageRegistration(IRegisterAi tool, string? imagePath, Func<Task<AppState>> read, ILogger logger, SettingsFollower following) : IPageRegistration
{
    /// <inheritdoc />
    public event Action? Followed
    {
        add => following.Changed += value;
        remove => following.Changed -= value;
    }

    /// <inheritdoc />
    public FollowOutcome? LastFollow => following.Last;

    /// <inheritdoc />
    public async Task<AppState> ReadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await read().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<RegistrationSettingsReading> ReadSettingsAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await following.Settings.ReadAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<FollowOutcome> ChangeSettingsAsync(Func<RegistrationSettings, RegistrationSettings> change, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await following.ChangeAsync(change).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<SettingsReset> ResetSettingsAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await following.ResetAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<RegistrationPass> RegisterAsync(AiApp who, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(who);
        cancellationToken.ThrowIfCancellationRequested();

        return await following.RunAsync(
            settings => settings.With(who.Key, on: true),
            async settings => await McpRegistrar.ApplyAsync([who.Key], RegistrationIntent.Install, imagePath, tool, logger, replace: true, await RelayArgumentsAsync().ConfigureAwait(false), toolApproval: settings.ApprovalWord).ConfigureAwait(false),
            RegistrationPass.NotDone).ConfigureAwait(false);
    }

    /// <summary>
    /// The arguments this install registers its relay with, read from what the installer saved. With
    /// <c>--mcp</c> alone, a repair would drop the entry's <c>--data-root</c>, and the app would start a
    /// relay that no background serves.
    /// </summary>
    private Task<IReadOnlyList<string>> RelayArgumentsAsync() => InstallerSettings.RelayArgumentsForAsync(imagePath, InstallLocation.AppId);
}

/// <summary>
/// What the page says after a registration action: one plain sentence, with the registrar's whole text
/// folded under it. What RegisterAI said about an app stands on that app's card, and the note points
/// there when not everything is as asked.
/// </summary>
internal static class RegistrationNotes
{
    public static PageNote For(RegistrationPass pass, AiApp who)
    {
        ArgumentNullException.ThrowIfNull(pass);
        ArgumentNullException.ThrowIfNull(who);

        var app = who.DisplayName;

        if (pass.Clients.FirstOrDefault(client => string.Equals(client.Key, who.Key, StringComparison.Ordinal))?.Report is not { } report)
        {
            return new PageNote($"BrowserAI could not set itself up in {app}.", pass.Problem);
        }

        return report.Status switch
        {
            RegistrationStatus.Registered or RegistrationStatus.Updated => new PageNote($"BrowserAI is set up for all your {app} projects.{After(report, app)}", report.Detail),
            RegistrationStatus.AlreadyRegistered => new PageNote($"BrowserAI was already set up for all your {app} projects, so nothing changed.{After(report, app)}", report.Detail),
            _ => NotDone(report, app, $"BrowserAI could not set itself up in {app}."),
        };
    }

    /// <summary>The note after an app's switch was turned: what was done now, and what every start does from now on.</summary>
    public static PageNote ForSwitch(FollowOutcome outcome, AiApp who, bool on)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentNullException.ThrowIfNull(who);

        var app = who.DisplayName;

        // A run that was stopped, or that said nothing about this app, may have changed it.
        if (outcome.For(who.Key)?.Report is not { } report)
        {
            return outcome.NotFollowed is { } why
                ? new PageNote($"BrowserAI has not changed how {app} is set up.", why)
                : new PageNote($"BrowserAI got no answer about {app}, so it cannot say whether {app}'s setup changed.", outcome.Problem);
        }

        return (on, report.Status) switch
        {
            (true, RegistrationStatus.Registered or RegistrationStatus.Updated) => new PageNote($"BrowserAI is set up for all your {app} projects, and each start of BrowserAI keeps it that way.{After(report, app)}", report.Detail),
            (true, RegistrationStatus.AlreadyRegistered) => new PageNote($"BrowserAI was already set up for all your {app} projects, and each start of BrowserAI keeps it that way.{After(report, app)}", report.Detail),
            (true, RegistrationStatus.ClientNotFound) => new PageNote($"{app} was not found on this PC. The first start of BrowserAI that finds it sets BrowserAI up in it.", report.Detail),
            (false, RegistrationStatus.Unregistered) => new PageNote($"BrowserAI is no longer set up in {app}, and no start of BrowserAI sets it up again.{After(report, app)}", report.Detail),
            (false, RegistrationStatus.NothingToUnregister) => new PageNote($"BrowserAI was not set up in {app}, and no start of BrowserAI sets it up now.{After(report, app)}", report.Detail),
            (false, RegistrationStatus.ClientNotFound) => new PageNote($"{app} was not found on this PC, and no start of BrowserAI sets it up there now.", report.Detail),
            _ => NotDone(report, app, on ? $"BrowserAI could not set itself up in {app}." : $"BrowserAI could not remove itself from {app}."),
        };
    }

    /// <summary>
    /// The note after the switch for using every tool without asking was turned. It says that the change
    /// holds everywhere only where it does, and names the apps where the approval is not as the switch
    /// says; why is on those apps' cards.
    /// </summary>
    public static PageNote ForApproval(FollowOutcome outcome, bool on)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        if (outcome.Clients.Count is 0)
        {
            return outcome.NotFollowed is { } why
                ? new PageNote("BrowserAI has not changed any app's setup.", why)
                : new PageNote("BrowserAI got no answer about your apps, so it cannot say whether their setup changed.", outcome.Problem);
        }

        // An app that has no setting for it is no failure, and neither is a rule of the person's own, which the
        // first sentence names.
        var failed = outcome.Clients.Any(client => !client.Report.IsWhatWasAskedFor && NotAsAsked(client, on).Length > 0 && !(on && client.Report.ToolApproval is ApprovalWords.Ask or ApprovalWords.Deny));

        var sentence = new StringBuilder((on, failed) switch
        {
            (true, false) => "Every app BrowserAI is set up in may use its tools without asking, unless a rule in that app's own settings says otherwise.",
            (true, true) => "BrowserAI could not give its approval in every app.",
            (false, false) => "BrowserAI took its approval out of every app's settings that had one.",
            (false, true) => "BrowserAI could not take its approval out of every app's settings.",
        });

        foreach (var client in outcome.Clients)
        {
            _ = sentence.Append(NotAsAsked(client, on));
        }

        if (outcome.Clients.Where(static client => client.Report.NeedsANewConversation).Select(static client => client.DisplayName).ToList() is { Count: > 0 } apps)
        {
            _ = sentence.Append(' ').Append(ConversationHint(apps));
        }

        _ = sentence.Append(" Each app's card says what holds there now.");

        return new PageNote(sentence.ToString(), DetailsOf(outcome));
    }

    /// <summary>
    /// The note after <i>Reset to defaults</i>: what happened, where the old file is, and what holds in the
    /// apps now. A reset that did not happen says so first.
    /// </summary>
    public static PageNote ForReset(SettingsReset reset)
    {
        ArgumentNullException.ThrowIfNull(reset);

        if (reset.KeptAs is not { } kept || reset.Followed is not { } outcome)
        {
            return reset switch
            {
                { Refused: { } why } => new PageNote("BrowserAI could not reset its settings now, so nothing has changed.", why),
                { NotMoved: { } why } => new PageNote($"BrowserAI could not move the file {RegistrationSettingsFile.FileName} out of the way, so nothing was reset. Another program may have it open, or your Windows account may not move it.", why),
                _ => new PageNote("BrowserAI can read its settings again, so it reset nothing. What you chose still holds."),
            };
        }

        var sentence = new StringBuilder($"BrowserAI's settings are back to their defaults. The file it could not read is kept as {kept}.");

        if (outcome.Clients.Count is 0)
        {
            _ = sentence.Append(outcome.NotFollowed is null
                ? " BrowserAI got no answer about your apps, so it cannot say whether their setup changed."
                : " It has not changed any app's setup yet.");

            return new PageNote(sentence.ToString(), outcome.NotFollowed ?? outcome.Problem);
        }

        var there = outcome.Clients.Where(static client => client.Report.Status is not RegistrationStatus.ClientNotFound).ToLookup(static client => client.Report.IsWhatWasAskedFor, static client => client.DisplayName);

        _ = sentence.Append(there.Count is 0 ? " It found no AI app on this PC to set itself up in." : string.Empty)
            .Append(there[true].ToList() is { Count: > 0 } done ? $" BrowserAI is set up in {PageParts.Listed(done)}." : string.Empty)
            .Append(there[false].ToList() is { Count: > 0 } failed ? $" Not everything is as asked in {PageParts.Listed(failed)}: each app's card says what." : string.Empty);

        if (outcome.Clients.Where(static client => client.Report.NeedsANewConversation).Select(static client => client.DisplayName).ToList() is { Count: > 0 } apps)
        {
            _ = sentence.Append(' ').Append(ConversationHint(apps));
        }

        return new PageNote(sentence.ToString(), DetailsOf(outcome));
    }

    /// <summary>What a pass concluded for each app, a line each, and what it could not say, or <see langword="null"/>.</summary>
    private static string? DetailsOf(FollowOutcome outcome) =>
        string.Join("\n", outcome.Clients.Select(static client => client.Report.Detail).Append(outcome.Problem ?? string.Empty).Where(static detail => detail.Length > 0)) is { Length: > 0 } details ? details : null;

    /// <summary>When the named apps see a change. It says <i>conversation</i> for every app, where RegisterAI has a word per app.</summary>
    public static string ConversationHint(IReadOnlyList<string> apps) =>
        $"A conversation already open in {PageParts.Listed(apps, "or")} does not see this change. Start a new one.";

    /// <summary>What follows the sentence about an app: when it sees the change, and where to read what is not as asked. Each part starts with a space.</summary>
    private static string After(RegistrationReport report, string app) =>
        (report.NeedsANewConversation ? " " + ConversationHint([app]) : string.Empty)
        + (report.Error is not null || SaysTheApprovalIsNot(report) ? $" Not everything is as asked: {app}'s card says what." : string.Empty);

    private static bool SaysTheApprovalIsNot(RegistrationReport report) =>
        report.Advice?.Any(static item => item.Code is AdviceCodes.SettingsNotSet) is true;

    /// <summary>What kept one app's approval from being as the switch says, in one sentence that starts with a space; empty when nothing did.</summary>
    private static string NotAsAsked(ClientRegistration client, bool on) =>
        client.Report is { IsWhatWasAskedFor: true } report && !SaysTheApprovalIsNot(report) ? string.Empty
        : (on, client.Report.ToolApproval) switch
        {
            (true, ApprovalWords.Deny) => $" {client.DisplayName} refuses them: a rule in its own settings wins.",
            (true, ApprovalWords.Ask) => $" {client.DisplayName} asks: a rule in its own settings wins.",
            (true, ApprovalWords.Approve) or (false, ApprovalWords.None or ApprovalWords.Ask or ApprovalWords.Deny) => string.Empty,
            (false, ApprovalWords.Approve) => $" {client.DisplayName} still uses every BrowserAI tool without asking.",
            _ => $" BrowserAI could not change it in {client.DisplayName}.",
        };

    private static PageNote NotDone(RegistrationReport report, string app, string failed) => report.Status switch
    {
        RegistrationStatus.ClientNotFound => new PageNote($"{app} was not found on this PC, so nothing was changed.", report.Detail),
        RegistrationStatus.Refused => new PageNote($"BrowserAI changed nothing for {app}.", report.Detail),
        _ => new PageNote(failed, report.Detail),
    };
}
