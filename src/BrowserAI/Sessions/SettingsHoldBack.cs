// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Runtime;

namespace BrowserAI.Sessions;

/// <summary>The settings of one run that <c>browserai_init</c> and <c>browserai_resume</c> take, as a call spells them.</summary>
internal static class RunSettingNames
{
    /// <summary>Whether the browser has a window.</summary>
    public const string Headed = "headed";

    /// <summary>Whether Playwright writes <c>session.md</c>.</summary>
    public const string Transcript = "transcript";

    /// <summary>Whether the run writes an HTTP Archive.</summary>
    public const string CaptureNetwork = "captureNetwork";

    /// <summary>The window's size.</summary>
    public const string Viewport = "viewport";

    /// <summary>The device the session acts as, which brings a size of its own.</summary>
    public const string Device = "device";

    /// <summary>The locale the browser reports.</summary>
    public const string Locale = "locale";

    /// <summary>The time zone the browser reports.</summary>
    public const string TimeZone = "timezone";

    /// <summary>Whether TLS errors are passed over.</summary>
    public const string IgnoreHttpsErrors = "ignoreHTTPSErrors";

    /// <summary>Whether every line of the session's log is written, and not only its warnings.</summary>
    public const string Debug = "debug";

    /// <summary>The four settings every call has to state, because a person notices each of them.</summary>
    /// <remarks>The others stay optional: a model that must state them invents values, and those change what a site serves.</remarks>
    public static IReadOnlyList<string> Stated { get; } = [Headed, Transcript, CaptureNetwork, IdleSetting.ParameterName];

    /// <summary>Every setting of a run, in the order a held-back call lists its differences.</summary>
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

/// <summary>Holds back once a call that changes a session's settings or asks for a longer idle time than the default, and says what differs.</summary>
/// <remarks>
/// <para>
/// The same call sent again goes through; no flag confirms it. An optional setting a call leaves out counts
/// as its default, and the text says so. The text must make plain that the call is valid, or a model thinks
/// its arguments are wrong and tries something else.
/// </para>
/// <para>OutlookAI holds calls back in the same form and with the same words. Change neither alone.</para>
/// </remarks>
internal static class SettingsHoldBack
{
    /// <summary>The line every answer that opens a visible window ends with, so that a model uses the window only for the part that needs a person.</summary>
    /// <remarks>It promises only what a clean close keeps. Refs of earlier snapshots and a page that answered a form POST do not come back.</remarks>
    public const string HeadedHint = "When the part that needs the person is done, resume with headed: false. The browser closes and opens again without a window, and a clean close keeps its logins, cookies, storage, tabs and history.";

    /// <summary>The words every hold-back opens with. The answer has <c>isError</c> set, so they must not say that nothing is wrong.</summary>
    public const string HeldBackOnce = "Held back once, and the call is valid:";

    /// <summary>The sentence every hold-back ends with, except one that asks for something to be read first. OutlookAI uses the same.</summary>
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

        // A device brings its own size, so with a device on either side the viewport is not compared.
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

    /// <summary>Whether a resume changes nothing but the window, from visible to hidden. Such a call goes through at once, because it follows BrowserAI's own hint.</summary>
    /// <remarks>
    /// The idle time may differ too: every call states one, and the usual one is shorter without a window. One
    /// that is longer than the usual time without a window is held back all the same, for its warning about
    /// updates.
    /// </remarks>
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

    /// <summary>One setting's value, written the way a call writes it: <c>true</c>, <c>10</c>, <c>"never"</c>, <c>'1280x720'</c>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="name"/> is not a setting of a run.</exception>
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

    /// <summary>The warning a longer idle time is held back with: BrowserAI's updates wait for as long as the browser stays open.</summary>
    public static string UpdatesWait(SessionRunSettings asked)
    {
        ArgumentNullException.ThrowIfNull(asked);

        var usual = IdleSetting.DefaultFor(asked.Headed).InWords();
        var mode = asked.Headed ? $"a visible window closes after {usual} by default" : $"a browser with no window closes after {usual} by default";

        // Only the automatic install waits for this browser. Install now closes it.
        const string InstallNow = " The person can still choose Install now, which closes this browser and installs at once.";

        return asked.Idle.IsNever
            ? $"Updates wait while this browser is open. BrowserAI installs an update on its own only once every session's browser has closed; {mode}, and with \"{IdleSetting.NeverWord}\" this one stays open until {SessionToolSurface.Close} closes it{(asked.Headed ? " or the person closes its window" : string.Empty)}.{InstallNow}"
            : $"Updates wait while this browser is open. BrowserAI installs an update on its own only once every session's browser has closed; {mode}, and this one after {asked.Idle.InWords()} in which no call names the session{(asked.Headed ? " and nobody uses its window" : string.Empty)}, or when {SessionToolSurface.Close} closes it.{InstallNow}";
    }

    /// <summary>The last run's settings as a call writes them: the four every call states, and each optional one that is not at its default.</summary>
    /// <remarks>A time zone the last run did not set has no value a call can write, so it is left out.</remarks>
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

    // A caller wrote this value and it goes back into a model's context, so it is escaped.
    private static string Quoted(string value) => $"'{RecordText.Escape(value)}'";
}

/// <summary>A call that is held back: what makes a later call the same one. The words that say why a call is made are no part of it, and neither is the purpose of an <c>init</c>.</summary>
/// <param name="Tool">The tool, <c>browserai_init</c> or <c>browserai_resume</c>.</param>
/// <param name="Session">The session's key.</param>
/// <param name="Browser">The browser an <c>init</c> asks for; a resume cannot choose one.</param>
/// <param name="Asked">The settings the call asks for.</param>
/// <param name="ActsOn">
/// What the caller was told of the thing it acts on: what an <c>init</c>'s folder holds and which sessions lie
/// in it or around it, or the settings a resume would change and where the session comes from. When that has
/// changed meanwhile, it is another call.
/// </param>
internal sealed record HeldBackCall(string Tool, string Session, string? Browser, SessionRunSettings Asked, string ActsOn)
{
    /// <summary>A resume that changes settings; no differences for a session whose last run is not known.</summary>
    /// <param name="session">The session's key.</param>
    /// <param name="asked">The settings the call asks for.</param>
    /// <param name="differences">What they change.</param>
    /// <param name="madeAt">Where its record says it was made, for a session this install does not know; <see langword="null"/> for any other.</param>
    /// <returns>The call.</returns>
    public static HeldBackCall OfAResume(string session, SessionRunSettings asked, IReadOnlyList<SettingDifference> differences, string? madeAt = null) =>
        new(
            SessionToolSurface.Resume,
            session,
            Browser: null,
            asked,
            string.Join('\n', differences.Select(static difference => $"{difference.Name} {difference.LastRun}").Prepend(madeAt ?? string.Empty)));

    /// <summary>An <c>init</c> in a folder that holds something, beside another session, or with a longer idle time than the default.</summary>
    /// <remarks>Sessions in the folder stand for its contents: the browser of one that is open writes files all the time, and a count of them would make every repeat another call.</remarks>
    public static HeldBackCall OfAnInit(string session, string browser, SessionRunSettings asked, FolderContents holds, NestedSessions others)
    {
        ArgumentNullException.ThrowIfNull(holds);
        ArgumentNullException.ThrowIfNull(others);

        var contents = others.Inside.Count > 0 ? string.Join('\n', others.Inside) : holds.IsEmpty ? string.Empty : holds.Describe();

        return new(SessionToolSurface.Init, session, browser, asked, others.Around is { } around ? $"{contents}\n{around}" : contents);
    }
}

/// <summary>The calls held back on one connection. Each of them, sent again unchanged, goes through.</summary>
/// <remarks>
/// <para>
/// The memory ends with the connection and has no time limit, and another call in between resets nothing.
/// </para>
/// <para>
/// A repeat counts only when it came in after the answer went out. Of two equal calls sent side by side both
/// are held back, because neither caller had read anything yet. A hold-back is used up when the call has gone
/// through and not when it was repeated, so a repeat that fails for another reason is not held back again.
/// </para>
/// </remarks>
internal sealed class HeldBackCalls
{
    private readonly Lock _gate = new();
    private readonly Dictionary<HeldBackCall, long> _told = [];

    /// <summary>Whether this connection was told that a call is held back before the call came, so that it is a repeat and goes through.</summary>
    public bool WasTold(HeldBackCall call, long came)
    {
        lock (_gate)
        {
            return _told.TryGetValue(call, out var told) && told < came;
        }
    }

    /// <summary>Records that the answer that holds a call back goes out now.</summary>
    public void Tell(HeldBackCall call, long moment)
    {
        lock (_gate)
        {
            // The first answer counts: one to an equal call sent beside it says nothing new.
            _ = _told.TryAdd(call, moment);
        }
    }

    /// <summary>A call that was held back has gone through, so the same call later is a new choice.</summary>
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
