// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Runtime;

namespace BrowserAI.Sessions;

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
