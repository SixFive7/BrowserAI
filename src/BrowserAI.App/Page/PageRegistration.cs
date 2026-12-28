// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.Registration;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging;

namespace BrowserAI.App.Page;

/// <summary>What the page asks of the registration machinery.</summary>
/// <remarks>
/// <b>A seam, so that the suite drives every registration click with a stand-in
/// and starts no client and no RegisterAI.</b> The product's is
/// <see cref="RegisterAiPageRegistration"/>.
/// </remarks>
internal interface IPageRegistration
{
    /// <summary>Raised after each pass that made the entries follow the settings, a start's included.</summary>
    event Action? Followed;

    /// <summary>What the last pass that made the entries follow the settings concluded, or <see langword="null"/> before the first.</summary>
    FollowOutcome? LastFollow { get; }

    /// <summary>Reads every client's registration, and the server a registration names.</summary>
    /// <param name="cancellationToken">Ends the read.</param>
    /// <returns>What is true now.</returns>
    Task<AppState> ReadAsync(CancellationToken cancellationToken);

    /// <summary>Reads BrowserAI's settings: which apps it keeps set up, and whether they may use its tools without asking.</summary>
    /// <param name="cancellationToken">Ends the read.</param>
    /// <returns>The settings, or why they could not be read.</returns>
    Task<RegistrationSettingsReading> ReadSettingsAsync(CancellationToken cancellationToken);

    /// <summary>Changes BrowserAI's settings and makes every app's entry follow them.</summary>
    /// <param name="change">What the person changed.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>What the pass concluded.</returns>
    Task<FollowOutcome> ChangeSettingsAsync(Func<RegistrationSettings, RegistrationSettings> change, CancellationToken cancellationToken);

    /// <summary>Puts settings that cannot be read back to their defaults, keeps the old file, and makes every app's entry follow.</summary>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>What it came to.</returns>
    Task<SettingsReset> ResetSettingsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Sets one app up for all the person's projects, rewriting an entry of ours, and turns
    /// its switch on.
    /// </summary>
    /// <param name="who">The app, as an answer of RegisterAI's named it.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>What the pass concluded: the app's report, or why there is none.</returns>
    Task<RegistrationPass> RegisterAsync(AiApp who, CancellationToken cancellationToken);
}

/// <summary>
/// The page's registration in the product: RegisterAI, beside the running image.
/// </summary>
/// <remarks>
/// <para>
/// <b>Every call is the one the configuration window made, moved off a click
/// handler.</b> <see cref="McpRegistrar.ApplyAsync"/>
/// starts RegisterAI and waits for it within <see cref="McpRegistrar.ToolBudget"/>, and
/// it is awaited, so no request thread of Kestrel's that the page is waiting on
/// waits for RegisterAI. <i>Corrected 2026-10-11 (previously "so each runs on the thread
/// pool and never on a request thread"), the maintainer's decision 54, in his words
/// verbatim: "Never block a worker anywhere."</i> The calls held a pool thread for as
/// long as RegisterAI ran, and they hold none since.
/// </para>
/// <para>
/// <b>A register rewrites an entry of ours that is already there</b>, which is
/// Q347 a's explicit flag and what the window's <i>Register again</i> passed: a
/// person who clicks it wants the product's version back.
/// </para>
/// <para>
/// <b>Every change goes through the background's <see cref="SettingsFollower"/> since
/// 2026-12-21</b>, so that a start's pass and a click never run RegisterAI at once, a set-up
/// turns its app's switch on, and every register carries the approval the settings say (231 b
/// and 232 b). A removal is an app's switch turned off, which every later start follows, so
/// the page has no other.
/// </para>
/// <para>
/// <b>A set-up on one app's card is the only call that names an app here</b>, by the id RegisterAI
/// itself answered with, which that card is made from.
/// </para>
/// <para>
/// <b>Until 2026-12-25 the page also set BrowserAI up in one project, and removed it from
/// one</b>, which the maintainer's 235 took away. BrowserAI writes no project file since.
/// </para>
/// <para>
/// <b>The image path and the read are handed in</b>, the seam the window's session
/// had since Q289 b, so the suite drives the real registrar against an in-process
/// RegisterAI, a scratch install and a state it built. The product passes
/// <c>Environment.ProcessPath</c> and <see cref="AppState.ReadAsync(IRegisterAi, string)"/>.
/// </para>
/// </remarks>
/// <param name="tool">RegisterAI.</param>
/// <param name="imagePath">This process's own image, which every registration is judged from.</param>
/// <param name="read">Reads every client's registration; it starts RegisterAI, and is awaited.</param>
/// <param name="logger">Where the registrar reports.</param>
/// <param name="following">The background's follower of the settings, whose gate every change takes.</param>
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

    /// <summary>The arguments this install registers its relay with, read as its hooks wrote them.</summary>
    /// <remarks>
    /// <b>A Register or a Repair keeps the data root an install was made with</b>, found
    /// by the texts review of 2026-10-10: the page registered <c>--mcp</c> alone, so a
    /// Repair rewrote a hook's <c>--mcp --data-root</c> entry without its root, and the
    /// client started a relay that no background serves. Read from the definition the
    /// hooks saved, never from a variable.
    /// </remarks>
    /// <returns>The arguments.</returns>
    private Task<IReadOnlyList<string>> RelayArgumentsAsync() => InstallerSettings.RelayArgumentsForAsync(imagePath, InstallLocation.AppId);
}

/// <summary>What the page says after a registration action, Q309 b.</summary>
/// <remarks>
/// <para>
/// <b>Q309 b, the maintainer's words verbatim: <i>"Q309 b"</i></b>, which was put to
/// him as <i>"One plain sentence, with the raw text, or Codex's own first error
/// line, under "Show details"."</i> A pass that did what was asked is its own
/// sentence and the sentence about when the change is seen. A pass that
/// did not is one plain sentence naming the app and the verb, and the
/// registrar's whole text under <i>Show details</i>, which carries RegisterAI's
/// error, what the app itself printed, and the command to run by hand.
/// </para>
/// <para>
/// <b>What RegisterAI said stands on the app's card, not folded</b>
/// (<see cref="SetupContent.AppCard"/>), since 2026-12-26: the maintainer's words of that day,
/// verbatim, are that RegisterAI <i>"registers everything it supports and reports it if there is
/// any issue"</i>. A note points at the card where not everything is as asked.
/// </para>
/// <para>
/// <b>Every note is the page's own sentence since 2026-10-11</b>, the maintainer's 42 a:
/// an app is set up, never registered, on the page. What the registrar concluded is in
/// its own words, which the installer's hooks share (<c>HookRegistration</c>), so it is folded under
/// <i>Show details</i> after a pass that did what was asked too. <i>Corrected 2026-10-11
/// (previously the registrar's sentence was the note of a pass that did what was
/// asked)</i>.
/// </para>
/// </remarks>
internal static class RegistrationNotes
{
    /// <summary>The note after a set-up on an app's card.</summary>
    /// <param name="pass">What the pass concluded.</param>
    /// <param name="who">The app.</param>
    /// <returns>The note.</returns>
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

    /// <summary>The note after an app's switch was turned on or off.</summary>
    /// <param name="outcome">What the pass that followed the change concluded.</param>
    /// <param name="who">The app.</param>
    /// <param name="on">Whether the switch was turned on.</param>
    /// <returns>The note.</returns>
    /// <remarks>
    /// <b>Each sentence says what a start does from now on</b>, since the switch is what every
    /// start follows (229, 2026-12-15), and what was done now. The build's wording, for his review.
    /// </remarks>
    public static PageNote ForSwitch(FollowOutcome outcome, AiApp who, bool on)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentNullException.ThrowIfNull(who);

        var app = who.DisplayName;

        // Two sentences since 2026-12-28 (previously "BrowserAI did not change how {app} is set up
        // now." for both): a run that was stopped or said nothing of the app may have changed it.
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

    /// <summary>The note after the switch for using every BrowserAI tool without asking was turned on or off.</summary>
    /// <param name="outcome">What the pass that followed the change concluded.</param>
    /// <param name="on">Whether the switch was turned on.</param>
    /// <returns>The note.</returns>
    /// <remarks>
    /// <b>It names only an app whose approval is not as the switch says</b>, and why is on that
    /// app's card, in RegisterAI's words (231 b and 232 b). The build's
    /// wording, for his review. <i>Corrected 2026-12-25 (previously "It names no app and claims
    /// nothing for one": the approval was said to hold "wherever RegisterAI can set that", and to
    /// be taken back "where it had given one")</i>, for RegisterAI 1.0.0, which sets it in every app
    /// that has a setting for it and says where it could not.
    /// </remarks>
    public static PageNote ForApproval(FollowOutcome outcome, bool on)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        if (outcome.Clients.Count is 0)
        {
            return outcome.NotFollowed is { } why
                ? new PageNote("BrowserAI has not changed any app's setup.", why)
                : new PageNote("BrowserAI got no answer about your apps, so it cannot say whether their setup changed.", outcome.Problem);
        }

        var sentence = new StringBuilder(on
            ? "Every app BrowserAI is set up in may use its tools without asking, unless a rule in that app's own settings says otherwise."
            : "BrowserAI took its approval out of every app's settings that had one.");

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

    /// <summary>The note after <i>Reset to defaults</i>: what happened, where the old file is, and what holds in the apps now.</summary>
    /// <param name="reset">What the reset came to.</param>
    /// <returns>The note.</returns>
    /// <remarks>
    /// <b>Added 2026-12-28</b>, the build's wording, for the maintainer's review. A reset that did
    /// not happen says so first, because the person has just been told what one does.
    /// </remarks>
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

    /// <summary>What a pass concluded for each app, a line each, and what it could not say; or <see langword="null"/>.</summary>
    private static string? DetailsOf(FollowOutcome outcome) =>
        string.Join("\n", outcome.Clients.Select(static client => client.Report.Detail).Append(outcome.Problem ?? string.Empty).Where(static detail => detail.Length > 0)) is { Length: > 0 } details ? details : null;

    /// <summary>When a change is seen, for the apps RegisterAI says it of.</summary>
    /// <remarks>
    /// ⚠️ <b>One sentence for every app since 2026-12-26</b>, in the page's word for what a person
    /// has open in one, the maintainer's 42 a: RegisterAI's own texts say session for one app and
    /// thread for another. <i>Previously a sentence per app, <c>RegistrationClient.RestartHint</c>.</i>
    /// The build's wording, for his review.
    /// </remarks>
    /// <param name="apps">The apps, by name.</param>
    /// <returns>The sentence.</returns>
    public static string ConversationHint(IReadOnlyList<string> apps) =>
        $"A conversation already open in {PageParts.Listed(apps, "or")} does not see this change. Start a new one.";

    /// <summary>
    /// What follows the sentence about an app's setup: when the app sees the change, and where to
    /// read what is not as asked. Each with a space before it.
    /// </summary>
    private static string After(RegistrationReport report, string app) =>
        (report.NeedsANewConversation ? " " + ConversationHint([app]) : string.Empty)
        + (report.Error is not null || SaysTheApprovalIsNot(report) ? $" Not everything is as asked: {app}'s card says what." : string.Empty);

    private static bool SaysTheApprovalIsNot(RegistrationReport report) =>
        report.Advice?.Any(static item => item.Code is AdviceCodes.SettingsNotSet) is true;

    /// <summary>What kept one app's approval from being as the switch says, in one sentence with a space before it; empty when nothing did.</summary>
    /// <param name="client">What the pass concluded for the app.</param>
    /// <param name="on">Whether the approval was to be given.</param>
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

    /// <summary>The note after a pass that did not do what was asked.</summary>
    /// <remarks><i>Corrected 2026-10-11 (previously "... was not found on this machine, ..."), the page's word for it.</i></remarks>
    private static PageNote NotDone(RegistrationReport report, string app, string failed) => report.Status switch
    {
        RegistrationStatus.ClientNotFound => new PageNote($"{app} was not found on this PC, so nothing was changed.", report.Detail),
        RegistrationStatus.Refused => new PageNote($"BrowserAI changed nothing for {app}.", report.Detail),
        _ => new PageNote(failed, report.Detail),
    };
}
