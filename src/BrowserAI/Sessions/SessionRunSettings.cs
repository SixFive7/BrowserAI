// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Runtime;

namespace BrowserAI.Sessions;

/// <summary>The per-run settings one child of a session was launched with.</summary>
/// <remarks>
/// A record, so that a resume can compare two of them by value. They are stored with the session so
/// that a resume can say what it would change; a call is never filled in from them.
/// </remarks>
/// <param name="Headed">Whether the browser has a window.</param>
/// <param name="Transcript">
/// Whether upstream writes <c>session.md</c>, its <c>saveSession</c>.
/// </param>
/// <param name="Debug">
/// Whether every line of this session's log is written to the shared log, and not only its
/// warnings.
/// </param>
/// <param name="Run">Everything else a caller can set per run.</param>
/// <param name="Idle">How long the browser may sit unused before BrowserAI closes it.</param>
internal sealed record SessionRunSettings(bool Headed, bool Transcript, bool Debug, RunOptions Run, IdleSetting Idle)
{
    /// <summary>
    /// The settings that are on or off, as a call names them. A verdict's
    /// <see cref="ArgumentRefusal"/> may name only these.
    /// </summary>
    public static IReadOnlyList<string> Switches { get; } =
        [RunSettingNames.Headed, RunSettingNames.Transcript, RunSettingNames.CaptureNetwork, RunSettingNames.IgnoreHttpsErrors, RunSettingNames.Debug];

    /// <summary>Whether one of the <see cref="Switches"/> is on in this run.</summary>
    public bool IsOn(string setting) =>
        setting switch
        {
            RunSettingNames.Headed => Headed,
            RunSettingNames.Transcript => Transcript,
            RunSettingNames.CaptureNetwork => Run.CaptureNetwork,
            RunSettingNames.IgnoreHttpsErrors => Run.IgnoreHttpsErrors,
            RunSettingNames.Debug => Debug,
            _ => throw new ArgumentOutOfRangeException(nameof(setting), setting, "Not a per-run setting that is on or off."),
        };

    /// <summary>The settings as the record stores them, each named as a call names it.</summary>
    public string Write()
    {
        var settings = new JsonObject
        {
            [RunSettingNames.Headed] = Headed,
            [RunSettingNames.Transcript] = Transcript,
            [RunSettingNames.CaptureNetwork] = Run.CaptureNetwork,
            [IdleSetting.ParameterName] = Idle.Minutes is { } minutes ? JsonValue.Create(minutes) : JsonValue.Create(IdleSetting.NeverWord),
            [RunSettingNames.Viewport] = Run.Viewport.ToString(),
            [RunSettingNames.Locale] = Run.Locale,
            [RunSettingNames.TimeZone] = Run.TimeZone,
            [RunSettingNames.IgnoreHttpsErrors] = Run.IgnoreHttpsErrors,
            [RunSettingNames.Debug] = Debug,
        };

        // Only where there is one, as in every record written before the setting existed.
        if (Run.Device is { } device)
        {
            settings[RunSettingNames.Device] = device;
        }

        return settings.ToJsonString();
    }

    /// <summary>
    /// The settings back out of the record, or <c>null</c> when one is missing or cannot be read.
    /// </summary>
    /// <remarks>
    /// All or nothing: a comparison with half a run would hold a call back for a difference nobody
    /// asked for.
    /// </remarks>
    public static SessionRunSettings? Read(string value)
    {
        try
        {
            if (JsonNode.Parse(value) is not JsonObject read
                || WireJson.Value<bool>(read[RunSettingNames.Headed]) is not { } headed
                || WireJson.Value<bool>(read[RunSettingNames.Transcript]) is not { } transcript
                || WireJson.Value<bool>(read[RunSettingNames.CaptureNetwork]) is not { } capture
                || WireJson.Value<bool>(read[RunSettingNames.IgnoreHttpsErrors]) is not { } ignore
                || WireJson.Value<bool>(read[RunSettingNames.Debug]) is not { } debug
                || WireJson.TextMember(read, RunSettingNames.Locale) is not { } locale
                || WireJson.TextMember(read, RunSettingNames.Viewport) is not { } viewport
                || !ViewportSize.TryParse(viewport, out var size)
                || idle(read) is not { } setting
                // Before the device, whose text throws on half a character.
                || read[RunSettingNames.TimeZone] is not (null or JsonValue)
                || (read[RunSettingNames.Device] is not null && WireJson.TextMember(read, RunSettingNames.Device) is null)
                || (read[RunSettingNames.TimeZone] is not null && WireJson.TextMember(read, RunSettingNames.TimeZone) is null))
            {
                return null;
            }

            return new SessionRunSettings(
                headed,
                transcript,
                debug,
                new RunOptions
                {
                    Viewport = size,

                    // Older records have no device, and those runs had none.
                    Device = line(read, RunSettingNames.Device),
                    Locale = RecordText.OneLine(locale),
                    TimeZone = line(read, RunSettingNames.TimeZone),
                    IgnoreHttpsErrors = ignore,
                    CaptureNetwork = capture,
                },
                setting);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }

        // A resume with other settings prints these.
        static string? line(JsonObject node, string name) =>
            WireJson.TextMember(node, name) is { } text ? RecordText.OneLine(text) : null;

        static IdleSetting? idle(JsonObject node) => node[IdleSetting.ParameterName] switch
        {
            JsonValue value when value.TryGetValue<int>(out var minutes) && minutes >= 1 => IdleSetting.Of(minutes),
            JsonValue value when value.TryGetValue<string>(out var word) && string.Equals(word, IdleSetting.NeverWord, StringComparison.Ordinal) => IdleSetting.Never,
            _ => null,
        };
    }
}
