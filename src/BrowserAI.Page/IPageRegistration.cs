// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Page.Start;
using BrowserAI.Registration;

namespace BrowserAI.Page;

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
