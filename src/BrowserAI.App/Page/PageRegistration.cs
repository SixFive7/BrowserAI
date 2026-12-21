// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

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

    /// <summary>
    /// Sets one client up for all the person's projects, rewriting an entry of ours, and turns
    /// its switch on.
    /// </summary>
    /// <param name="who">The client.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>What the pass concluded.</returns>
    Task<RegistrationReport> RegisterAsync(RegistrationClient who, CancellationToken cancellationToken);

    /// <summary>Registers one client in one project folder, with the approval the settings say.</summary>
    /// <param name="who">The client.</param>
    /// <param name="folder">The project folder a person picked.</param>
    /// <param name="command">The command the project entry names.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>What the pass concluded.</returns>
    Task<RegistrationReport> RegisterInProjectAsync(RegistrationClient who, string folder, string command, CancellationToken cancellationToken);

    /// <summary>Removes one client's entry of ours from one project folder.</summary>
    /// <param name="who">The client.</param>
    /// <param name="folder">The project folder.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>What the pass concluded.</returns>
    Task<RegistrationReport> UnregisterFromProjectAsync(RegistrationClient who, string folder, CancellationToken cancellationToken);
}

/// <summary>
/// The page's registration in the product: RegisterAI, beside the running image.
/// </summary>
/// <remarks>
/// <para>
/// <b>Every call is the one the configuration window made, moved off a click
/// handler.</b> <see cref="McpRegistrar.ApplyAsync(RegistrationClient, RegistrationIntent, string?, IRegisterAi, ILogger, bool, IReadOnlyList{string}?, RegistrationBudget?, string?)"/>
/// and <see cref="McpRegistrar.ApplyToProjectAsync(RegistrationClient, bool, string, string?, IRegisterAi, ILogger, string?, string?)"/>
/// start RegisterAI and wait for it within <see cref="McpRegistrar.ToolBudget"/>, and
/// each is awaited, so no request thread of Kestrel's that the page is waiting on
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
/// turns its app's switch on, and every register carries the approval the settings say, for
/// all projects and in one (231 b and 232 b). A removal for all of an app's projects is its
/// switch turned off, which every later start follows, so the page has no other.
/// </para>
/// <para>
/// <b>The image path and the read are handed in</b>, the seam the window's session
/// had since Q289 b, so the suite drives the real registrar against an in-process
/// RegisterAI, a scratch install and a state it built. The product passes
/// <c>Environment.ProcessPath</c> and <see cref="AppState.ReadAsync(IRegisterAi, string, string)"/>.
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
    public async Task<RegistrationReport> RegisterAsync(RegistrationClient who, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(who);
        cancellationToken.ThrowIfCancellationRequested();

        return await following.RunAsync(
            settings => settings.With(who, on: true),
            async settings => await McpRegistrar.ApplyAsync(who, RegistrationIntent.Install, imagePath, tool, logger, replace: true, await RelayArgumentsAsync().ConfigureAwait(false), toolApproval: settings.ApprovalWord).ConfigureAwait(false),
            why => Refused(why)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<RegistrationReport> RegisterInProjectAsync(RegistrationClient who, string folder, string command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return await following.RunAsync(
            change: null,
            async settings => await McpRegistrar.ApplyToProjectAsync(who, register: true, folder, imagePath, tool, logger, command, settings.ApprovalWord).ConfigureAwait(false),
            why => Refused(why)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<RegistrationReport> UnregisterFromProjectAsync(RegistrationClient who, string folder, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return await following.RunAsync(
            change: null,
            async _ => await McpRegistrar.ApplyToProjectAsync(who, register: false, folder, imagePath, tool, logger).ConfigureAwait(false),
            why => Refused(why)).ConfigureAwait(false);
    }

    /// <summary>A change that did not run, as the page reports one that failed.</summary>
    private static RegistrationReport Refused(string why) => new(RegistrationStatus.Failed, why, null, null);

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
/// sentence and the client's sentence about when the change is seen. A pass that
/// did not is one plain sentence naming the client and the verb, and the
/// registrar's whole text under <i>Show details</i>, which carries RegisterAI's
/// error, what the client itself printed, and the command to run by hand.
/// </para>
/// <para>
/// <b>Moved from the configuration window with the window's deletion</b>, where
/// the same sentences were its notes; the restart and project hints are the
/// client's own members, as they were there.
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
    /// <summary>The note after a set-up or a removal for all of a client's projects.</summary>
    /// <param name="report">What the pass concluded.</param>
    /// <param name="who">The client.</param>
    /// <param name="registering">Whether it was a set-up.</param>
    /// <returns>The note.</returns>
    public static PageNote For(RegistrationReport report, RegistrationClient who, bool registering)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(who);

        var app = who.DisplayName;

        return report.Status switch
        {
            RegistrationStatus.Registered or RegistrationStatus.Updated => new PageNote($"BrowserAI is set up for all your {app} projects. {who.RestartHint}", report.Detail),
            RegistrationStatus.Unregistered => new PageNote($"BrowserAI is no longer set up in {app}. {who.RestartHint}", report.Detail),
            RegistrationStatus.AlreadyRegistered => new PageNote($"BrowserAI was already set up for all your {app} projects, so nothing changed.", report.Detail),
            RegistrationStatus.NothingToUnregister => new PageNote($"BrowserAI was not set up in {app}, so nothing was removed.", report.Detail),
            _ => NotDone(report, who, registering ? $"BrowserAI could not set itself up in {app}." : $"BrowserAI could not remove itself from {app}."),
        };
    }

    /// <summary>The note after a project registration or removal.</summary>
    /// <param name="report">What the pass concluded.</param>
    /// <param name="who">The client.</param>
    /// <param name="registering">Whether it was a register.</param>
    /// <param name="note">
    /// The client's own sentence about what a project entry names: its
    /// <see cref="ProjectCommand.Note"/>, or else what
    /// <see cref="RegistrationClient.ProjectNoteAfter"/> makes of the file RegisterAI
    /// said the entry resolves to; <see langword="null"/> when there is neither. For
    /// Codex it is where Q314 b's sentence lives: a Codex that was already running
    /// before BrowserAI was installed may need to be restarted to find the server.
    /// </param>
    /// <returns>The note.</returns>
    public static PageNote ForProject(RegistrationReport report, RegistrationClient who, bool registering, string? note)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(who);

        var app = who.DisplayName;

        return report.Status switch
        {
            RegistrationStatus.Registered or RegistrationStatus.Updated => new PageNote(
                $"BrowserAI is set up in that project for {app}." + (note is { Length: > 0 } said ? " " + said : string.Empty) + " " + who.ProjectHint + " " + who.RestartHint,
                report.Detail),
            RegistrationStatus.Unregistered => new PageNote($"BrowserAI is no longer set up in that project for {app}. {who.RestartHint}", report.Detail),
            RegistrationStatus.AlreadyRegistered => new PageNote($"BrowserAI was already set up in that project for {app}, so nothing changed.", report.Detail),
            RegistrationStatus.NothingToUnregister => new PageNote($"BrowserAI was not set up in that project for {app}, so nothing was removed.", report.Detail),
            _ => NotDone(report, who, registering
                ? $"BrowserAI could not set itself up in that project for {app}."
                : $"BrowserAI could not remove itself from that project for {app}."),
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
    public static PageNote ForSwitch(FollowOutcome outcome, RegistrationClient who, bool on)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentNullException.ThrowIfNull(who);

        var app = who.DisplayName;

        if (outcome.NotFollowed is { } why)
        {
            return new PageNote($"BrowserAI did not change how {app} is set up now.", why);
        }

        if (outcome.For(who.Key)?.Report is not { } report)
        {
            return new PageNote($"BrowserAI did not change how {app} is set up now.");
        }

        return (on, report.Status) switch
        {
            (true, RegistrationStatus.Registered or RegistrationStatus.Updated) => new PageNote($"BrowserAI is set up for all your {app} projects, and each start of BrowserAI keeps it that way. {who.RestartHint}", report.Detail),
            (true, RegistrationStatus.AlreadyRegistered) => new PageNote($"BrowserAI was already set up for all your {app} projects, and each start of BrowserAI keeps it that way.", report.Detail),
            (true, RegistrationStatus.ClientNotFound) => new PageNote($"{app} was not found on this PC. The first start of BrowserAI that finds it sets BrowserAI up in it.", report.Detail),
            (false, RegistrationStatus.Unregistered) => new PageNote($"BrowserAI is no longer set up in {app}, and no start of BrowserAI sets it up again. {who.RestartHint}", report.Detail),
            (false, RegistrationStatus.NothingToUnregister) => new PageNote($"BrowserAI was not set up in {app}, and no start of BrowserAI sets it up now.", report.Detail),
            (false, RegistrationStatus.ClientNotFound) => new PageNote($"{app} was not found on this PC, and no start of BrowserAI sets it up there now.", report.Detail),
            _ => NotDone(report, who, on ? $"BrowserAI could not set itself up in {app}." : $"BrowserAI could not remove itself from {app}."),
        };
    }

    /// <summary>The note after the switch for using every BrowserAI tool without asking was turned on or off.</summary>
    /// <param name="outcome">What the pass that followed the change concluded.</param>
    /// <param name="on">Whether the switch was turned on.</param>
    /// <returns>The note.</returns>
    /// <remarks>
    /// <b>It names no app and claims nothing for one</b>: RegisterAI sets an approval where it
    /// can, and what each entry reads afterwards is on its app's card (231 b and 232 b). The
    /// build's wording, for his review.
    /// </remarks>
    public static PageNote ForApproval(FollowOutcome outcome, bool on)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        if (outcome.NotFollowed is { } why)
        {
            return new PageNote("BrowserAI did not change any app's setup now.", why);
        }

        var sentence = on
            ? "Every app BrowserAI is set up in may use its tools without asking, wherever RegisterAI can set that. Each app's card says what its entry reads now."
            : "BrowserAI took back the approval it gave, where it had given one. Each app's card says what its entry reads now.";
        var failed = outcome.Clients.Where(client => !client.Report.IsWhatWasAskedFor).ToList();

        if (failed.Count > 0)
        {
            sentence += " " + string.Join(" ", failed.Select(client => $"BrowserAI could not change it in {client.DisplayName}."));
        }

        var details = string.Join("\n", outcome.Clients.Select(client => client.Report.Detail).Where(detail => detail.Length > 0));

        return new PageNote(sentence, details.Length > 0 ? details : null);
    }

    /// <summary>The note after a pass that did not do what was asked.</summary>
    /// <remarks><i>Corrected 2026-10-11 (previously "... was not found on this machine, ..."), the page's word for it.</i></remarks>
    private static PageNote NotDone(RegistrationReport report, RegistrationClient who, string failed) => report.Status switch
    {
        RegistrationStatus.ClientNotFound => new PageNote($"{who.DisplayName} was not found on this PC, so nothing was changed.", report.Detail),
        RegistrationStatus.Refused => new PageNote($"BrowserAI changed nothing for {who.DisplayName}.", report.Detail),
        _ => new PageNote(failed, report.Detail),
    };
}
