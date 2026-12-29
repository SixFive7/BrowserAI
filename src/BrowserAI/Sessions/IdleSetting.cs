// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BrowserAI.Sessions;

/// <summary>
/// How long a session's browser may sit unused before BrowserAI closes it: a whole number of
/// minutes, or never.
/// </summary>
/// <remarks>A class and not a struct, so that a value nobody set cannot read as "never".</remarks>
internal sealed record IdleSetting
{
    public const string ParameterName = "idleMinutes";

    public const string NeverWord = "never";

    private IdleSetting(int? minutes) => Minutes = minutes;

    public static IdleSetting Never { get; } = new(minutes: null);

    /// <summary>The minutes, or <c>null</c> for never.</summary>
    public int? Minutes { get; }

    public bool IsNever => Minutes is null;

    public static IdleSetting Of(int minutes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(minutes, 1);

        return new IdleSetting(minutes);
    }

    /// <summary>The default: an hour for a visible window, ten minutes without one.</summary>
    public static IdleSetting DefaultFor(bool headed) =>
        Of(headed ? SessionTimes.VisibleIdleMinutes : SessionTimes.HiddenIdleMinutes);

    /// <summary>
    /// Whether this keeps a browser open longer than the default, and so holds updates back longer.
    /// </summary>
    public bool IsLongerThanTheDefaultFor(bool headed) =>
        Minutes is not { } minutes || minutes > DefaultFor(headed).Minutes;

    /// <summary>The setting as a call spells it: the number, or "never".</summary>
    public override string ToString() =>
        Minutes is { } minutes ? minutes.ToString(CultureInfo.InvariantCulture) : NeverWord;

    /// <summary>The setting in words: "10 minutes", "1 minute" or "never".</summary>
    public string InWords() => Minutes switch
    {
        null => NeverWord,
        1 => "1 minute",
        { } minutes => $"{minutes.ToString(CultureInfo.InvariantCulture)} minutes",
    };

    /// <summary>
    /// The setting a call carries, or <c>null</c> when it carries none. Any other shape is refused:
    /// <c>"10"</c> is a string and not a number.
    /// </summary>
    public static IdleSetting? From(JsonObject? arguments)
    {
        if (arguments?[ParameterName] is not { } value || value.GetValueKind() is JsonValueKind.Null)
        {
            return null;
        }

        if (value.GetValueKind() is JsonValueKind.Number
            && value.GetValue<JsonElement>().TryGetInt32(out var minutes)
            && minutes >= 1)
        {
            return Of(minutes);
        }

        if (value.GetValueKind() is JsonValueKind.String
            && string.Equals(value.GetValue<string>(), NeverWord, StringComparison.OrdinalIgnoreCase))
        {
            return Never;
        }

        throw new SessionToolException(
            $"'{ParameterName}' must be a whole number of minutes from 1 to {int.MaxValue.ToString(CultureInfo.InvariantCulture)}, or \"{NeverWord}\", "
            + $"and it arrived as {ArgumentKind.Of(value)}. Nothing was done.");
    }
}
