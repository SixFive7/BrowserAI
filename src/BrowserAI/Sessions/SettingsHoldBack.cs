// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Runtime;

namespace BrowserAI.Sessions;

/// <summary>
/// The per-run settings <c>browserai_init</c> and <c>browserai_resume</c> take, as a
/// call spells them.
/// </summary>
/// <remarks>
/// <b>F2, decided 2026-10-08 by the maintainer</b>: four of them are stated on every
/// call, because a person notices each one, and the others keep their defaults when a
/// call leaves them out (<i>corrected 2026-12-28, previously "the other five keep this
/// machine's defaults", when <see cref="Device"/> arrived, whose default is none</i>). <see cref="All"/> is also the order a
/// held-back call lists its differences in.
/// </remarks>
internal static class RunSettingNames
{
    /// <summary>Whether the browser has a window.</summary>
    public const string Headed = "headed";

    /// <summary>Whether upstream writes <c>session.md</c>.</summary>
    public const string Transcript = "transcript";

    /// <summary>Whether the run writes an HTTP Archive.</summary>
    public const string CaptureNetwork = "captureNetwork";

    /// <summary>The window's size.</summary>
    public const string Viewport = "viewport";

    /// <summary>The device the session acts as, which brings a size of its own: 241 a, 2026-12-28.</summary>
    public const string Device = "device";

    /// <summary>The locale the browser reports.</summary>
    public const string Locale = "locale";

    /// <summary>The time zone the browser reports.</summary>
    public const string TimeZone = "timezone";

    /// <summary>Whether TLS errors are passed over.</summary>
    public const string IgnoreHttpsErrors = "ignoreHTTPSErrors";

    /// <summary>Whether every line of the session's log is written, and not only its warnings.</summary>
    public const string Debug = "debug";

    /// <summary>
    /// The four every call states: a window on the person's screen, what is written to
    /// disk in plain text, and how long the browser stays open and holds updates back.
    /// </summary>
    /// <remarks>
    /// <b>F2 a then d, the maintainer's words of 2026-10-07, verbatim:</b> <i>"What if
    /// we make all the init and resume parameters mandetory and then go withpattern
    /// b."</i>, narrowed by the proposal he took on 2026-10-08 to these four: the
    /// others' defaults are this machine's own, and a model told to state them
    /// invents values that change what a site serves.
    /// </remarks>
    public static IReadOnlyList<string> Stated { get; } = [Headed, Transcript, CaptureNetwork, IdleSetting.ParameterName];

    /// <summary>Every per-run setting, in the order a held-back call lists them.</summary>
    public static IReadOnlyList<string> All { get; } =
        [Headed, Transcript, CaptureNetwork, IdleSetting.ParameterName, Viewport, Device, Locale, TimeZone, IgnoreHttpsErrors, Debug];
}

/// <summary>One setting a call asks for that differs from what the session's last run used.</summary>
/// <param name="Name">The setting, as a call spells it.</param>
/// <param name="LastRun">What the last run used, as a call would write it.</param>
/// <param name="Asked">What this call asks for, as a call would write it.</param>
/// <param name="LeftOut">Whether the call left the setting out, so that it counts as its default.</param>
internal sealed record SettingDifference(string Name, string LastRun, string Asked, bool LeftOut);

/// <summary>Where a held-back resume finds the session it names.</summary>
internal enum ResumeFinds
{
    /// <summary>Not open in this BrowserAI, or open with its browser closed or its browser server gone.</summary>
    NotLive,

    /// <summary>Live in this BrowserAI, and its browser has not started yet.</summary>
    LiveWithNoBrowserYet,

    /// <summary>Live in this BrowserAI, with its browser up.</summary>
    LiveWithItsBrowserUp,
}

/// <summary>
/// The call that changes a session's settings, or sets a longer idle time than the
/// default, held back once: what differs, and what is said.
/// </summary>
/// <remarks>
/// <para>
/// <b>F2 d, decided 2026-10-08 by the maintainer, in his words verbatim:</b> <i>"f2 d -
/// so we need to store this in the session. Also, explain in the hold text what
/// parameter is different, what the previous values was and what the newly requested
/// value was. The agent can then do 1 of 3 things: request the original/lastrun
/// parameter set with an instant ok, request the same changed parameter set as the
/// last call with an instant ok, or request a new parameter set with a similar single
/// refuse message again."</i> The resolutions of the same day settle the rest: every
/// per-run setting is compared, an optional one a call leaves out counts as its
/// default and the text says so, "the same changed set" is one held back before on the
/// same connection for the same session, and an idle time longer than its mode's default
/// is held back with a strong warning that updates wait. <i>Corrected 2026-12-28
/// (previously "is the call held back just before"), with <see cref="HeldBackCalls"/>.</i>
/// </para>
/// <para>
/// ⚠️ <b>The form is shared with OutlookAI since 2026-12-28</b>, the maintainer's 267: how a
/// hold-back opens, what it says in which order and the sentence it ends with
/// (<see cref="SendItAgain"/>) are point 5 of the contract, which stands whole in
/// <c>internals/DECISIONS.md</c>. Not a word of it changes in one of the two alone.
/// </para>
/// <para>
/// <b>What the text has to make plain is that nothing is wrong</b>, his words of
/// 2026-10-07: <i>"But do make sure to communicate clearly to the llm that the first
/// call did not work but that the second call will work. I want to prevent the calling
/// agent from thinking the parameters are wrong on the first refusal and it thinking it
/// should work differently."</i> So every hold-back says the call is valid and names
/// the call that goes through. ⚠️ <i>Corrected 2026-10-10, from the texts review
/// (previously it opened "Not done yet, and nothing in this call is wrong")</i>: it is
/// sent with <c>isError</c> set and recorded as failed, which those words contradicted.
/// </para>
/// <para>
/// ⚠️ <b>It is the one place BrowserAI asks a caller to confirm anything</b>, and the
/// design rule against that gives way here by his decision: D2 b, then F2 d. No flag
/// confirms it; the same call sent again does, which is why
/// <c>ModelSurfaceTests.NoAuthoredToolAsksTheCallerToConfirmAnything</c> still holds.
/// </para>
/// </remarks>
internal static class SettingsHoldBack
{
    /// <summary>
    /// The line every answer that opens a visible window ends with.
    /// </summary>
    /// <remarks>
    /// <b>F5 a, decided 2026-10-08 by the maintainer</b>, realising E1, his words of
    /// 2026-10-07: <i>"Basically I want to hint towards the flow of having only a small
    /// section of the browseruse be interactive with the user (say the login) and teach
    /// the model that it can then immediately after make it a headless session."</i> The
    /// sentence is the one the proposal he took wrote, word for word. ⚠️ <i>Corrected
    /// 2026-10-10 (previously "... keeps everything.")</i>, from the texts review: the
    /// switch keeps what the headed descriptions name, and its own answer says that refs
    /// from earlier snapshots and a page that answered a form POST do not come back.
    /// ⚠️ <i>Corrected 2026-10-10 a second time, round 2 of the texts review, #58
    /// (previously "When the part that needs the person is done, resuming with headed:
    /// false keeps its logins, cookies, storage, tabs and history.")</i>: what keeps them is
    /// a clean close, as the resume description and the hold-back say, and a switch whose
    /// close runs out of its minute says what it may have lost.
    /// ⚠️ <i>Corrected 2026-10-10 a third time, the texts polish, page #60 (previously
    /// "resume with headed: false: the browser closes"), for the two colons one word
    /// apart.</i>
    /// </remarks>
    public const string HeadedHint = "When the part that needs the person is done, resume with headed: false. The browser closes and opens again without a window, and a clean close keeps its logins, cookies, storage, tabs and history.";

    /// <summary>The words every hold-back opens with.</summary>
    /// <remarks>
    /// ⚠️ <i>Corrected 2026-10-10 (previously "Not done yet, and nothing in this call is
    /// wrong.", named <c>NothingIsWrong</c>)</i>, from the texts review: a hold-back is
    /// sent with <c>isError</c> set and recorded as failed, which the old words
    /// contradicted. What D2's intent needs is kept: the call is valid, and the same call
    /// sent again goes through.
    /// </remarks>
    public const string HeldBackOnce = "Held back once, and the call is valid:";

    /// <summary>The sentence every hold-back ends with, but for the one that asks for something to be read first.</summary>
    /// <remarks>
    /// <b>Point 5 of the contract with OutlookAI, 2026-12-28.</b> <i>Previously each hold-back
    /// had an end of its own</i>: "If you meant this folder, ...", or the safe other call behind
    /// this sentence.
    /// </remarks>
    public const string SendItAgain = "If you meant it, send exactly the same call again and it will go through.";

    /// <summary>Every setting the call asks for that differs from the last run's, in the order they are listed.</summary>
    /// <param name="lastRun">What the session's last run used.</param>
    /// <param name="asked">What this call asks for, a left-out optional setting at its default.</param>
    /// <param name="arguments">The call's arguments, which say what it left out.</param>
    /// <returns>The differences; empty when the call asks for what the last run used.</returns>
    public static IReadOnlyList<SettingDifference> Differences(SessionRunSettings lastRun, SessionRunSettings asked, JsonObject? arguments)
    {
        ArgumentNullException.ThrowIfNull(lastRun);
        ArgumentNullException.ThrowIfNull(asked);

        var differences = new List<SettingDifference>();

        // A device brings its own size, so with one on either side its line says what differs
        // and a viewport neither run would use is no difference beside it.
        var sized = lastRun.Run.Device is null && asked.Run.Device is null;

        foreach (var name in RunSettingNames.All)
        {
            if (name is RunSettingNames.Viewport && !sized)
            {
                continue;
            }

            var was = Shown(lastRun, name);
            var now = Shown(asked, name);

            if (!string.Equals(was, now, StringComparison.Ordinal))
            {
                differences.Add(new SettingDifference(name, was, now, LeftOut(arguments, name)));
            }
        }

        return differences;
    }

    /// <summary>
    /// Whether a resume changes nothing but the window: the last run had one, this call
    /// asks for none, and only the idle time may differ beside it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Such a call goes through at once, since 2026-12-28</b>, with the maintainer's
    /// 255 (<see cref="Proxy.VisibleWindowReminder"/>): F2 d held every changed setting back
    /// once, so the model that followed the hint was refused first.
    /// </para>
    /// <para>
    /// The idle time is in it because every call states one and the usual one is an hour
    /// with a window and ten minutes without. One that is longer than the usual time without
    /// a window is still held back, for its warning that updates wait.
    /// </para>
    /// </remarks>
    /// <param name="lastRun">What the session's last run used.</param>
    /// <param name="asked">What this call asks for.</param>
    /// <param name="differences">What differs between the two.</param>
    /// <returns>Whether the call only hides the window.</returns>
    public static bool OnlyHidesTheWindow(SessionRunSettings lastRun, SessionRunSettings asked, IReadOnlyList<SettingDifference> differences)
    {
        ArgumentNullException.ThrowIfNull(lastRun);
        ArgumentNullException.ThrowIfNull(asked);
        ArgumentNullException.ThrowIfNull(differences);

        return lastRun.Headed
            && !asked.Headed
            && !asked.Idle.IsLongerThanTheDefaultFor(headed: false)
            && differences.All(static difference => difference.Name is RunSettingNames.Headed or IdleSetting.ParameterName);
    }

    /// <summary>One setting's value, written the way a call writes it.</summary>
    /// <param name="settings">The settings.</param>
    /// <param name="name">The setting.</param>
    /// <returns>The value: <c>true</c>, <c>10</c>, <c>"never"</c>, <c>'1280x720'</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="name"/> is no per-run setting.</exception>
    public static string Shown(SessionRunSettings settings, string name)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return name switch
        {
            RunSettingNames.Headed => Flag(settings.Headed),
            RunSettingNames.Transcript => Flag(settings.Transcript),
            RunSettingNames.CaptureNetwork => Flag(settings.Run.CaptureNetwork),
            IdleSetting.ParameterName => settings.Idle.IsNever ? $"\"{IdleSetting.NeverWord}\"" : settings.Idle.ToString(),
            RunSettingNames.Viewport => Quoted(settings.Run.Viewport.ToString()),
            RunSettingNames.Device => settings.Run.Device is { } device ? Quoted(device) : "none",
            RunSettingNames.Locale => Quoted(settings.Run.Locale),
            RunSettingNames.TimeZone => settings.Run.TimeZone is { } zone ? Quoted(zone) : "the browser's own",
            RunSettingNames.IgnoreHttpsErrors => Flag(settings.Run.IgnoreHttpsErrors),
            RunSettingNames.Debug => Flag(settings.Debug),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Not a per-run setting."),
        };
    }

    /// <summary>
    /// The strong warning a longer idle time is held back with: BrowserAI's updates wait
    /// for as long as the browser stays open.
    /// </summary>
    /// <remarks>
    /// <b>E2, the maintainer's words of 2026-10-07, verbatim:</b> <i>"Changing the
    /// default timeout to something longer than 10 min or 1 hour for headless and headed
    /// should come with a warning for the agent. Maybe using the same pattern of refusal
    /// with clear instructions that re-calling with the same parameters will work if the
    /// agent is really sure. This warning should be strong about blockign updates."</i>
    /// </remarks>
    /// <param name="asked">What the call asks for.</param>
    /// <returns>The warning, one paragraph.</returns>
    public static string UpdatesWait(SessionRunSettings asked)
    {
        ArgumentNullException.ThrowIfNull(asked);

        var usual = IdleSetting.DefaultFor(asked.Headed).InWords();
        var mode = asked.Headed ? $"a visible window closes after {usual} by default" : $"a browser with no window closes after {usual} by default";

        // ⚠️ Corrected 2026-10-10 (previously "BrowserAI cannot install an update while a
        // session's browser is open, so every update waits until ..."), from the texts
        // review: the automatic install waits for this browser, and a person's Install now
        // closes it and installs at once.
        const string InstallNow = " The person can still choose Install now, which closes this browser and installs at once.";

        // ⚠️ Corrected 2026-10-10 a second time, the texts polish, page #41 (previously
        // "UPDATES WAIT WHILE THIS BROWSER IS OPEN. idleMinutes: <n> is longer than the
        // default: <the mode's default>. BrowserAI installs an update on its own only once
        // every session's browser has closed, so updates wait until this one closes: ...",
        // and for never "... means BrowserAI never closes it for being idle, where ... by
        // default. ... so updates wait until browserai_close closes this one"): the strong
        // warning stays the first sentence, in plain case, and the default and this
        // browser's own close are one clause; the hold-back's opening already says the time
        // is longer than the default.
        return asked.Idle.IsNever
            ? $"Updates wait while this browser is open. BrowserAI installs an update on its own only once every session's browser has closed; {mode}, and with \"{IdleSetting.NeverWord}\" this one stays open until {SessionToolSurface.Close} closes it{(asked.Headed ? " or the person closes its window" : string.Empty)}.{InstallNow}"
            : $"Updates wait while this browser is open. BrowserAI installs an update on its own only once every session's browser has closed; {mode}, and this one after {asked.Idle.InWords()} in which no call names the session{(asked.Headed ? " and nobody uses its window" : string.Empty)}, or when {SessionToolSurface.Close} closes it.{InstallNow}";
    }

    /// <summary>
    /// The last run's settings as a call writes them: the four every call states, and
    /// each optional one whose value is not this machine's default.
    /// </summary>
    /// <remarks>
    /// <b>Only the optional settings that need saying</b>: one a call leaves out counts as
    /// its default, so a last run at the default needs nothing. A time zone this machine
    /// cannot name has no value a call can write, and is left out of the list.
    /// </remarks>
    /// <param name="lastRun">The last run's settings.</param>
    /// <returns>For example <c>headed: false, transcript: false, captureNetwork: false, idleMinutes: 10, viewport: '1920x1080'</c>.</returns>
    public static string LastRunAsACall(SessionRunSettings lastRun)
    {
        ArgumentNullException.ThrowIfNull(lastRun);

        var defaults = new SessionRunSettings(false, false, false, RunOptions.Default, lastRun.Idle);
        var said = new List<string>();

        foreach (var name in RunSettingNames.All)
        {
            var value = Shown(lastRun, name);

            if (RunSettingNames.Stated.Contains(name)
                || (!string.Equals(value, Shown(defaults, name), StringComparison.Ordinal)
                    && !(name is RunSettingNames.TimeZone && lastRun.Run.TimeZone is null)))
            {
                said.Add($"{name}: {value}");
            }
        }

        return string.Join(", ", said);
    }

    private static bool LeftOut(JsonObject? arguments, string name) => arguments?[name] is null;

    private static string Flag(bool value) => value ? "true" : "false";

    // A value a caller wrote, quoted back into a model's context, so it is escaped.
    private static string Quoted(string value) => $"'{RecordText.Escape(value)}'";
}

/// <summary>
/// A call that is held back: what makes a call sent later the same one.
/// </summary>
/// <remarks>
/// <b>Point 8 of the contract with OutlookAI, 2026-12-28</b>: the tool and the arguments that
/// decide what it does, and what it acts on when that can change in between. The words that say
/// why a call is made are no part of it, and neither is an <c>init</c>'s purpose.
/// </remarks>
/// <param name="Tool">The tool, <c>browserai_init</c> or <c>browserai_resume</c>.</param>
/// <param name="Session">The session's key.</param>
/// <param name="Browser">The browser an <c>init</c> asks for; a resume cannot choose one.</param>
/// <param name="Asked">The settings the call asks for.</param>
/// <param name="ActsOn">
/// What its caller was told of the thing it acts on: what an <c>init</c>'s folder holds, or the
/// settings of the last run that a resume would change. Another folder's worth of files, or
/// another last run, is another call.
/// </param>
internal sealed record HeldBackCall(string Tool, string Session, string? Browser, SessionRunSettings Asked, string ActsOn)
{
    /// <summary>A resume that changes settings.</summary>
    /// <param name="session">The session's key.</param>
    /// <param name="asked">The settings the call asks for.</param>
    /// <param name="differences">What it would change; none for a session whose last run is not known.</param>
    /// <returns>The call.</returns>
    public static HeldBackCall OfAResume(string session, SessionRunSettings asked, IReadOnlyList<SettingDifference> differences) =>
        new(SessionToolSurface.Resume, session, Browser: null, asked, string.Join('\n', differences.Select(static difference => $"{difference.Name} {difference.LastRun}")));

    /// <summary>An <c>init</c> in a folder that holds something, or with a longer idle time than the default.</summary>
    /// <param name="session">The session's key.</param>
    /// <param name="browser">The browser the call asks for.</param>
    /// <param name="asked">The settings the call asks for.</param>
    /// <param name="holds">What the folder holds.</param>
    /// <returns>The call.</returns>
    public static HeldBackCall OfAnInit(string session, string browser, SessionRunSettings asked, FolderContents holds)
    {
        ArgumentNullException.ThrowIfNull(holds);

        return new(SessionToolSurface.Init, session, browser, asked, holds.IsEmpty ? string.Empty : holds.Describe());
    }
}

/// <summary>
/// The calls held back on one connection: each of them, sent again unchanged, goes through.
/// </summary>
/// <remarks>
/// <para>
/// <b>Points 6 and 7 of the contract with OutlookAI</b>, the maintainer's 267 of 2026-12-28. The
/// memory belongs to the connection and ends with it, as RESOLUTIONS 5 of 2026-10-08 has it, and
/// it has no time limit. Every call that was held back is remembered, and another call in between
/// resets nothing. ⚠️ <i>Corrected that day (previously "One call per tool and session, the
/// newest": a call held back replaced the one held before it, and one that went through with no
/// change cleared it).</i>
/// </para>
/// <para>
/// <b>A repeat counts only when it came in after the answer had gone out</b>, so two equal calls
/// sent side by side are both held back: neither caller had read anything when it sent the
/// second. <i>Previously the second went through.</i>
/// </para>
/// <para>
/// <b>And a hold-back is used up when the call has gone through</b>, not when it was repeated: a
/// repeat that fails for another reason, or waits first, is not held back again. A change made,
/// undone and asked for again is therefore a choice made again.
/// </para>
/// </remarks>
internal sealed class HeldBackCalls
{
    private readonly Lock _gate = new();
    private readonly Dictionary<HeldBackCall, long> _told = [];

    /// <summary>Whether this connection was told that a call is held back before the call came.</summary>
    /// <param name="call">The call.</param>
    /// <param name="came">When it came, from <see cref="Proxy.CallerConnection.NextMoment"/>.</param>
    /// <returns>Whether it is a repeat, which goes through.</returns>
    public bool WasTold(HeldBackCall call, long came)
    {
        lock (_gate)
        {
            return _told.TryGetValue(call, out var told) && told < came;
        }
    }

    /// <summary>The answer that holds a call back goes out now.</summary>
    /// <param name="call">The call.</param>
    /// <param name="moment">Now, from <see cref="Proxy.CallerConnection.NextMoment"/>.</param>
    public void Tell(HeldBackCall call, long moment)
    {
        lock (_gate)
        {
            // The first answer counts: one to an equal call sent beside it says nothing new.
            _ = _told.TryAdd(call, moment);
        }
    }

    /// <summary>A call that was held back has gone through, so the same call later is a new choice.</summary>
    /// <param name="call">The call, or <see langword="null"/> for one that never was.</param>
    public void WentThrough(HeldBackCall? call)
    {
        if (call is null)
        {
            return;
        }

        lock (_gate)
        {
            _ = _told.Remove(call);
        }
    }
}
