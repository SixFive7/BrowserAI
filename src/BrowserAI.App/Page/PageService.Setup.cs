// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Immutable;
using BrowserAI.Registration;

namespace BrowserAI.App.Page;

/// <summary>How the AI apps are set up, and the buttons of the setup page.</summary>
internal sealed partial class PageService
{
    private RegistrationSnapshot? _registration;
    private string? _registering;
    private ImmutableDictionary<string, AppSaid> _setUps = [];

    /// <summary>Whether a read of the apps' entries is running, and whether another was asked for while it ran.</summary>
    private bool _readingRegistration;

    private bool _readRegistrationAgain;

    /// <summary>
    /// Reads every app's entry again: now, or after the read that runs. That read can have passed an app before
    /// the change this request follows, so its answer will not do.
    /// </summary>
    /// <param name="joins">Whether the read that runs will do. It does for a page that is only opened, because nothing changed.</param>
    private bool StartRegistrationRead(bool joins = false)
    {
        lock (_gate)
        {
            if (_readingRegistration)
            {
                _readRegistrationAgain |= !joins;
                return true;
            }

            _readingRegistration = true;
        }

        _ = Task.Run(ReadRegistrationAsync, CancellationToken.None);
        return true;
    }

    /// <summary>
    /// Reads the apps' entries until a read ends during which no other was asked for. Such an earlier read is
    /// not shown: it can hold the state from before a change, and would turn a switch on the page back.
    /// </summary>
    private async Task ReadRegistrationAsync()
    {
        while (true)
        {
            var read = await ReadRegistrationOnceAsync().ConfigureAwait(false);
            bool again;

            lock (_gate)
            {
                again = _readRegistrationAgain;
                _readRegistrationAgain = false;
                _readingRegistration = again;
                _registration = again ? _registration : read;
            }

            if (!again)
            {
                Push();
                return;
            }
        }
    }

    private async Task<RegistrationSnapshot> ReadRegistrationOnceAsync()
    {
        RegistrationSettingsReading? settings = null;

        try
        {
            // The settings first: a file, read without starting anything, and never a throw.
            settings = await _registrar.ReadSettingsAsync(CancellationToken.None).ConfigureAwait(false);

            var state = await _registrar.ReadAsync(CancellationToken.None).ConfigureAwait(false);

            return new RegistrationSnapshot(_clock.GetUtcNow(), state, null, settings);
        }
#pragma warning disable CA1031 // A read that failed is a sentence on the page, never a background that stops.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            return new RegistrationSnapshot(_clock.GetUtcNow(), null, failure.Message, settings);
        }
    }

    /// <summary>
    /// Sets one app up again, when the page offered that in the state it last read; anything else is refused
    /// like an unknown action. One set-up runs at a time (<see cref="TakesTurn"/>), and the page offers no button
    /// meanwhile.
    /// </summary>
    private bool StartRegistration(string? key)
    {
        AiApp who;

        lock (_gate)
        {
            if (_registration?.State is not { } read
                || read.Clients.FirstOrDefault(each => string.Equals(each.Client.Key, key, StringComparison.Ordinal)) is not { MayRegister: true } found
                || _registration.Settings?.Settings?.IsSetUpIn(found.Client.Key) is not true)
            {
                return false;
            }

            who = found.Client;

            if (!TakesTurn($"Setting up BrowserAI in {who.DisplayName}.", out var sameRuns))
            {
                return sameRuns;
            }
        }

        Push();
        _ = Task.Run(() => RegisterAsync(who), CancellationToken.None);
        return true;
    }

    /// <summary>
    /// Whether a set-up or a change of the settings may start now: one runs at a time. A second click for the one
    /// that runs counts as taken. Any other request does not, and its tab says so, because nothing remembers it: a
    /// second tab can still show its buttons for a moment. Called under the lock.
    /// </summary>
    /// <param name="doing">What the page says while it runs.</param>
    /// <param name="sameRuns">Whether the one that runs is this one.</param>
    private bool TakesTurn(string doing, out bool sameRuns)
    {
        sameRuns = string.Equals(_registering, doing, StringComparison.Ordinal);

        if (_registering is not null)
        {
            return false;
        }

        _registering = doing;
        return true;
    }

    /// <summary>
    /// Changes one of BrowserAI's settings: an app's switch, or with no key the one switch for using every tool
    /// without asking. It is refused like an unknown action while the settings cannot be read, for an app the
    /// page did not show, and for a state that is neither <c>true</c> nor <c>false</c>.
    /// </summary>
    private bool StartSettingChange(string? key, string? on)
    {
        if (!bool.TryParse(on, out var turnedOn))
        {
            return false;
        }

        AiApp? who = null;

        lock (_gate)
        {
            if (_registration is not { State: { } read, Settings.Settings: not null })
            {
                return false;
            }

            if (key is not null)
            {
                if (read.Clients.FirstOrDefault(each => string.Equals(each.Client.Key, key, StringComparison.Ordinal)) is not { } found)
                {
                    return false;
                }

                who = found.Client;
            }

            var doing = who is null
                ? "Changing whether apps may use BrowserAI's tools without asking."
                : turnedOn ? $"Setting up BrowserAI in {who.DisplayName}." : $"Removing BrowserAI from {who.DisplayName}.";

            if (!TakesTurn(doing, out var sameRuns))
            {
                return sameRuns;
            }
        }

        Push();
        _ = Task.Run(() => ChangeSettingAsync(who, turnedOn), CancellationToken.None);
        return true;
    }

    private async Task ChangeSettingAsync(AiApp? who, bool on)
    {
        PageNote note;

        try
        {
            var outcome = who is null
                ? await _registrar.ChangeSettingsAsync(settings => settings with { ToolsWithoutAsking = on ? ToolsWithoutAsking.On : ToolsWithoutAsking.Off }, CancellationToken.None).ConfigureAwait(false)
                : await _registrar.ChangeSettingsAsync(settings => settings.With(who.Key, on), CancellationToken.None).ConfigureAwait(false);

            note = who is null ? RegistrationNotes.ForApproval(outcome, on) : RegistrationNotes.ForSwitch(outcome, who, on);
        }
#pragma warning disable CA1031 // A change that threw is a sentence on the page; the background keeps running.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            note = new PageNote("BrowserAI could not change its settings.", failure.Message);
        }

        await SettingsChangedAsync(note).ConfigureAwait(false);
    }

    /// <summary>
    /// Resets settings that cannot be read, when the page offered it. The page's last read decides whether it was
    /// offered, and the file itself whether anything is moved: one that can be read again is left alone.
    /// </summary>
    private bool StartSettingsReset()
    {
        lock (_gate)
        {
            if (_registration is not { State: not null, Settings: { Settings: null, Unreadable: not null } })
            {
                return false;
            }

            if (!TakesTurn("Resetting BrowserAI's settings to the defaults.", out var sameRuns))
            {
                return sameRuns;
            }
        }

        Push();
        _ = Task.Run(ResetSettingsAsync, CancellationToken.None);
        return true;
    }

    private async Task ResetSettingsAsync()
    {
        PageNote note;

        try
        {
            note = RegistrationNotes.ForReset(await _registrar.ResetSettingsAsync(CancellationToken.None).ConfigureAwait(false));
        }
#pragma warning disable CA1031 // A reset that threw is a sentence on the page; the background keeps running.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            note = new PageNote("BrowserAI could not reset its settings.", failure.Message);
        }

        await SettingsChangedAsync(note).ConfigureAwait(false);
    }

    /// <summary>Shows what a change of the settings came to, with the settings as they are now, and reads the apps again.</summary>
    private async Task SettingsChangedAsync(PageNote note)
    {
        // The settings are read again here, so that the sentence and the switch it speaks of reach the page
        // in one state. The apps' entries follow in the read below.
        var settings = await _registrar.ReadSettingsAsync(CancellationToken.None).ConfigureAwait(false);

        lock (_gate)
        {
            _registering = null;
            _notes[PageKind.Setup] = note;

            if (_registration is { } shown)
            {
                _registration = shown with { Settings = settings };
            }
        }

        Push();
        _ = StartRegistrationRead();
    }

    /// <summary>
    /// A pass over the apps ended: the entries are read again when it changed one, also when the first read is still
    /// running, because that read can have passed the app before the change.
    /// </summary>
    private void OnFollowed()
    {
        if (Volatile.Read(ref _disposed) is not 0)
        {
            return;
        }

        bool read;

        lock (_gate)
        {
            read = (_registration is not null || _readingRegistration) && _registrar.LastFollow is { Wrote: true };
        }

        if (read)
        {
            _ = StartRegistrationRead();
        }
        else
        {
            Push();
        }
    }

    private async Task RegisterAsync(AiApp who)
    {
        PageNote note;
        AppSaid? said = null;

        try
        {
            var pass = await _registrar.RegisterAsync(who, CancellationToken.None).ConfigureAwait(false);

            note = RegistrationNotes.For(pass, who);
            said = pass.Clients.FirstOrDefault(client => string.Equals(client.Key, who.Key, StringComparison.Ordinal)) is { } client
                ? new AppSaid(_clock.GetUtcNow(), RegistrationIntent.Settings, client.Report)
                : null;
        }
#pragma warning disable CA1031 // A registration that threw is a sentence on the page; the background keeps running.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            note = new PageNote($"BrowserAI could not finish that request for {who.DisplayName}.", failure.Message);
        }

        lock (_gate)
        {
            _registering = null;

            if (said is not null)
            {
                _setUps = _setUps.SetItem(who.Key, said);
            }

            _notes[PageKind.Setup] = note;
        }

        Push();
        _ = StartRegistrationRead();
    }
}
