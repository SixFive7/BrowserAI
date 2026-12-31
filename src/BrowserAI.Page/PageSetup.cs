// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Immutable;
using BrowserAI.Registration;

namespace BrowserAI.Page;

/// <summary>How the AI apps are set up, as the page shows it, and the buttons of the setup page.</summary>
internal sealed class PageSetup : IDisposable
{
    private readonly Lock _gate = new();

    /// <summary>The reads of the apps' entries.</summary>
    private readonly OneAtATime _reads = new();

    private readonly IPageRegistration _registrar;
    private readonly TimeProvider _clock;
    private readonly Action _push;
    private RegistrationSnapshot? _registration;
    private string? _registering;

    /// <summary>What was asked for that runs now, or ran last: the action, its app where it has one, and which way a switch goes.</summary>
    private (string Action, string? Key, bool On) _asked;

    private ImmutableDictionary<string, AppSaid> _setUps = [];
    private PageNote? _note;

    /// <summary>
    /// For a note about something that failed: the pass that was the last one by then, whether a pass shows that it is as
    /// asked after all, and what the note says then, where something of it still has to be said.
    /// </summary>
    private (FollowOutcome? Before, Func<FollowOutcome, bool> IsDone, Func<FollowOutcome, PageNote>? Then)? _failed;
    private bool _over;

    /// <param name="registrar">What reads and changes how the apps are set up.</param>
    /// <param name="clock">The page's clock.</param>
    /// <param name="push">Sends every tab a new state.</param>
    public PageSetup(IPageRegistration registrar, TimeProvider clock, Action push)
    {
        _registrar = registrar;
        _clock = clock;
        _push = push;

        // Every pass, a start's included, is on the setup page when it ends.
        _registrar.Followed += OnFollowed;
    }

    /// <summary>What was read last, what runs now, what each app's own set-up came to, and the sentence about the last change.</summary>
    public (RegistrationSnapshot? Registration, string? Registering, ImmutableDictionary<string, AppSaid> SetUps, PageNote? Note) Last
    {
        get
        {
            lock (_gate)
            {
                return (_registration, _registering, _setUps, _note);
            }
        }
    }

    /// <summary>
    /// Takes the sentence about the last change away. It does not say when that was, and it could stand there for
    /// weeks. A change that still runs keeps its sentence.
    /// </summary>
    public void LetGoOfTheNote()
    {
        lock (_gate)
        {
            _note = _registering is null ? null : _note;
            _failed = _registering is null ? null : _failed;
        }
    }

    /// <summary>Puts a sentence above the setup page about a change that another part of that page made.</summary>
    public void Say(PageNote note)
    {
        lock (_gate)
        {
            _note = note;
            _failed = null;
        }
    }

    public void Dispose()
    {
        Volatile.Write(ref _over, true);
        _registrar.Followed -= OnFollowed;
    }

    /// <summary>
    /// Reads every app's entry again: now, or after the read that runs. That read can have passed an app before
    /// the change this request follows, so its answer will not do.
    /// </summary>
    /// <param name="joins">Whether the read that runs will do. It does for a page that is only opened, because nothing changed.</param>
    public bool StartRead(bool joins = false)
    {
        lock (_gate)
        {
            if (!_reads.Starts(joins))
            {
                return true;
            }
        }

        _ = Task.Run(ReadAsync, CancellationToken.None);
        return true;
    }

    /// <summary>
    /// Reads the apps' entries until a read ends during which no other was asked for. Such an earlier read is
    /// not shown: it can hold the state from before a change, and would turn a switch on the page back.
    /// </summary>
    private async Task ReadAsync()
    {
        while (true)
        {
            var read = await ReadOnceAsync().ConfigureAwait(false);
            bool again;

            lock (_gate)
            {
                again = _reads.RunsAgain();
                _registration = again ? _registration : read;
            }

            if (!again)
            {
                _push();
                return;
            }
        }
    }

    private async Task<RegistrationSnapshot> ReadOnceAsync()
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
    public bool StartRegistration(string? key)
    {
        AiApp who;
        bool stands;

        lock (_gate)
        {
            if (_registration?.State is not { } read
                || read.Clients.FirstOrDefault(each => string.Equals(each.Client.Key, key, StringComparison.Ordinal)) is not { MayRegister: true } found
                || _registration.Settings?.Settings?.IsSetUpIn(found.Client.Key) is not true)
            {
                return false;
            }

            who = found.Client;
            stands = found.UserScope.Ownership is RegistrationOwnership.OursAndPresent;

            if (!TakesTurn($"Setting up BrowserAI in {who.DisplayName}.", ("register", key, true), out var sameRuns))
            {
                return sameRuns;
            }
        }

        _push();
        _ = Task.Run(() => RegisterAsync(who, stands), CancellationToken.None);
        return true;
    }

    /// <summary>
    /// Whether a set-up or a change of the settings may start now: one runs at a time. A second click for the one
    /// that runs counts as taken. Any other request does not, and its tab says so, because nothing remembers it: a
    /// second tab can still show its buttons for a moment. Called under the lock.
    /// </summary>
    /// <param name="doing">What the page says while it runs.</param>
    /// <param name="asked">What is asked for. The words will not do to compare with, because a switch can say the same both ways.</param>
    /// <param name="sameRuns">Whether the one that runs is this one.</param>
    private bool TakesTurn(string doing, (string Action, string? Key, bool On) asked, out bool sameRuns)
    {
        sameRuns = _registering is not null && _asked == asked;

        if (_registering is not null)
        {
            return false;
        }

        _registering = doing;
        _asked = asked;
        return true;
    }

    /// <summary>
    /// Changes one of BrowserAI's settings: an app's switch, or with no key the one switch for using every tool
    /// without asking. It is refused like an unknown action while the settings cannot be read, for an app the
    /// page did not show, and for a state that is neither <c>true</c> nor <c>false</c>.
    /// </summary>
    public bool StartSettingChange(string? key, string? on)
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

            if (!TakesTurn(doing, ("switch", key, turnedOn), out var sameRuns))
            {
                return sameRuns;
            }
        }

        _push();
        _ = Task.Run(() => ChangeSettingAsync(who, turnedOn), CancellationToken.None);
        return true;
    }

    private async Task ChangeSettingAsync(AiApp? who, bool on)
    {
        PageNote note;
        (FollowOutcome? Before, Func<FollowOutcome, bool> IsDone, Func<FollowOutcome, PageNote>? Then)? failed = null;

        try
        {
            var outcome = who is null
                ? await _registrar.ChangeSettingsAsync(settings => settings with { ToolsWithoutAsking = on ? ToolsWithoutAsking.On : ToolsWithoutAsking.Off }, CancellationToken.None).ConfigureAwait(false)
                : await _registrar.ChangeSettingsAsync(settings => settings.With(who.Key, on), CancellationToken.None).ConfigureAwait(false);

            note = who is null ? RegistrationNotes.ForApproval(outcome, on) : RegistrationNotes.ForSwitch(outcome, who, on);

            // A change that was not saved is followed by no later pass.
            failed = (outcome.NotFollowed is null || outcome.TryAgain) && !isAsAsked(outcome) ? (outcome, isAsAsked, null) : null;
        }
#pragma warning disable CA1031 // A change that threw is a sentence on the page; the background keeps running.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            note = new PageNote("BrowserAI could not change its settings.", failure.Message);
        }

        await SettingsChangedAsync(note, failed).ConfigureAwait(false);

        bool isAsAsked(FollowOutcome pass) => who is null ? EveryAppIsAsAsked(pass) : pass is { NotFollowed: null } && pass.For(who.Key)?.Report.IsWhatWasAskedFor is true;
    }

    private static bool EveryAppIsAsAsked(FollowOutcome pass) => pass.NotFollowed is null && RegistrationPass.IsAsAsked(pass.Clients, pass.Problem);

    /// <summary>
    /// Resets settings that cannot be read, when the page offered it. The page's last read decides whether it was
    /// offered, and the file itself whether anything is moved: one that can be read again is left alone.
    /// </summary>
    public bool StartSettingsReset()
    {
        lock (_gate)
        {
            if (_registration is not { State: not null, Settings: { Settings: null, Unreadable: not null } })
            {
                return false;
            }

            if (!TakesTurn("Resetting BrowserAI's settings to the defaults.", ("reset", null, true), out var sameRuns))
            {
                return sameRuns;
            }
        }

        _push();
        _ = Task.Run(ResetSettingsAsync, CancellationToken.None);
        return true;
    }

    private async Task ResetSettingsAsync()
    {
        PageNote note;
        (FollowOutcome? Before, Func<FollowOutcome, bool> IsDone, Func<FollowOutcome, PageNote>? Then)? failed = null;

        try
        {
            var reset = await _registrar.ResetSettingsAsync(CancellationToken.None).ConfigureAwait(false);

            note = RegistrationNotes.ForReset(reset);

            // Where the old file is has to stay in sight, so the note is written anew and does not go.
            failed = reset is { KeptAs: not null, Followed: { } followed } && !isDone(followed)
                ? (followed, isDone, later => RegistrationNotes.ForReset(reset with { Followed = later }))
                : null;
        }
#pragma warning disable CA1031 // A reset that threw is a sentence on the page; the background keeps running.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            note = new PageNote("BrowserAI could not reset its settings.", failure.Message);
        }

        await SettingsChangedAsync(note, failed).ConfigureAwait(false);

        static bool isDone(FollowOutcome pass) => pass.Clients.Count > 0 && EveryAppIsAsAsked(pass);
    }

    /// <summary>Shows what a change of the settings came to, with the settings as they are now, and reads the apps again.</summary>
    /// <param name="note">The sentence.</param>
    /// <param name="failed">For a change that was saved and that an app does not follow yet: its own pass, and when a later one shows that it does.</param>
    private async Task SettingsChangedAsync(PageNote note, (FollowOutcome? Before, Func<FollowOutcome, bool> IsDone, Func<FollowOutcome, PageNote>? Then)? failed)
    {
        // The settings are read again here, so that the sentence and the switch it speaks of reach the page
        // in one state. The apps' entries follow in the read below.
        var settings = await _registrar.ReadSettingsAsync(CancellationToken.None).ConfigureAwait(false);
        bool starts;

        lock (_gate)
        {
            _registering = null;
            _note = note;
            _failed = failed;

            // A later pass can have ended during the read above.
            LookAtTheFailureAgain();

            if (_registration is { } shown)
            {
                _registration = shown with { Settings = settings };
            }

            // Asked for under this lock: a read that ends right after it has the settings from before the change, and
            // would turn the switch back.
            starts = _reads.Starts();
        }

        _push();

        if (starts)
        {
            _ = Task.Run(ReadAsync, CancellationToken.None);
        }
    }

    /// <summary>
    /// A pass over the apps ended: the entries are read again when it changed one, also when a read is still
    /// running, because that read can have passed the app before the change. A note about something that failed goes
    /// when this pass shows that it is as asked now, because its details can tell the person to do it by hand.
    /// </summary>
    private void OnFollowed()
    {
        if (Volatile.Read(ref _over))
        {
            return;
        }

        bool read;

        lock (_gate)
        {
            if (_registering is null)
            {
                LookAtTheFailureAgain();
            }

            // A pass that changed nothing still read the settings. A page that could not read them shows no switch, and
            // offers a reset that is not needed. A read that still waits for the apps can have tried them already, and what it
            // found is not on the page yet.
            read = _registrar.LastFollow is { Wrote: true }
                ? _registration is not null || _reads.Runs
                : _registrar.LastFollow is { NotFollowed: null } && (_reads.Runs || _registration is { Settings: not { Settings: not null } });
        }

        if (read)
        {
            _ = StartRead();
        }
        else
        {
            _push();
        }
    }

    /// <summary>
    /// Takes the note about something that failed away, or writes it anew, once a pass after that shows that it is as
    /// asked. Called under the lock.
    /// </summary>
    private void LookAtTheFailureAgain()
    {
        if (_failed is { } failed && _registrar.LastFollow is { } last && !ReferenceEquals(last, failed.Before) && failed.IsDone(last))
        {
            _note = failed.Then?.Invoke(last);
            _failed = null;
        }
    }

    /// <param name="who">The app.</param>
    /// <param name="stands">Whether the app had an entry of ours at the click. Only the button writes that one anew, so a pass that finds it proves nothing.</param>
    private async Task RegisterAsync(AiApp who, bool stands)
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

            _note = note;
            _failed = said?.Report.IsWhatWasAskedFor is true
                ? null
                : (_registrar.LastFollow, later => later.For(who.Key)?.Report is { IsWhatWasAskedFor: true } report && (!stands || report.Status is RegistrationStatus.Registered), null);
        }

        _push();
        _ = StartRead();
    }
}
