// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Page.Start;
using BrowserAI.Registration;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Page;

/// <summary>The page's registration in the product, through RegisterAI.</summary>
/// <remarks>
/// Every change goes through the background's <see cref="SettingsFollower"/>, so that a start's pass and
/// a click never run RegisterAI at the same time, and every entry gets the approval that the settings
/// say. There is no removal here: an app is removed by turning its switch off, which every later start
/// follows. A set-up rewrites an entry of ours that is already there, because a person who clicks it
/// wants the product's version back.
/// </remarks>
internal sealed class RegisterAiPageRegistration(IRegisterAi tool, string? imagePath, Func<Task<AppState>> read, ILogger logger, SettingsFollower following, TimeProvider? clock = null) : IPageRegistration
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
            async settings => await McpRegistrar.ApplyAsync([who.Key], RegistrationIntent.Install, imagePath, tool, logger, replace: true, await RelayArgumentsAsync().ConfigureAwait(false), toolApproval: settings.ApprovalWord, stopped: following.WhyStopped).ConfigureAwait(false),
            RegistrationPass.NotDone).ConfigureAwait(false);
    }

    /// <summary>
    /// The arguments this install registers its relay with, read from what the installer saved. With
    /// <c>--mcp</c> alone, a repair would drop the entry's <c>--data-root</c>, and the app would start a
    /// relay that no background serves.
    /// </summary>
    private Task<IReadOnlyList<string>> RelayArgumentsAsync() => InstallerSettings.RelayArgumentsForAsync(imagePath, InstallLocation.AppId, clock);
}
