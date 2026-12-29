// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using System.Text.Json.Nodes;

namespace BrowserAI.Sessions;

/// <summary>
/// What an argument arrived as, in words, for a refusal that says it had the wrong kind.
/// </summary>
internal static class ArgumentKind
{
    /// <summary>
    /// The value as a refusal names it, for example <c>the string 'ten'</c>, <c>the number 1.5</c>,
    /// <c>an object</c> or <c>a list</c>.
    /// </summary>
    public static string Of(JsonNode? value) => value?.GetValueKind() switch
    {
        // Text a caller wrote, quoted into a model's context, so it is escaped.
        JsonValueKind.String => $"the string '{RecordText.Escape(value.GetValue<string>())}'",
        JsonValueKind.Number => $"the number {value.ToJsonString()}",
        JsonValueKind.True => "the value true",
        JsonValueKind.False => "the value false",
        JsonValueKind.Object => "an object",
        JsonValueKind.Array => "a list",
        _ => "null",
    };
}
