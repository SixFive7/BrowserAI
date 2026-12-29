// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Sessions;

namespace BrowserAI.Proxy;

/// <summary>The line under every answer about a session whose browser window is on the person's screen.</summary>
/// <remarks>
/// <para>
/// The answer that opens a window already says to go headless (<see cref="SettingsHoldBack.HeadedHint"/>), but the person
/// signs in after it and the model forgets. So it is said again at every answer.
/// </para>
/// <para>
/// The line is a text block of its own, written into the child's bytes before the bracket that closes <c>content</c>, so
/// nothing the child wrote changes. A JSON-RPC error carries no line, and neither does an answer about a session that
/// another client drives.
/// </para>
/// </remarks>
internal static class VisibleWindowReminder
{
    /// <summary>The line. "Must act in it" is for a sign-in that is still going on.</summary>
    public const string Text = "Window visible. Resume with headed: false unless the user must act in it or asked to keep it.";

    /// <summary>A child's <c>result</c> with a line behind its content.</summary>
    /// <param name="result">The child's bytes, which are not changed.</param>
    /// <param name="line">This reminder, or <see cref="CallAnswer.OfTheCallBefore"/>.</param>
    /// <returns>New bytes, or <see langword="null"/> when there is no <c>content</c> array to put the line in.</returns>
    public static byte[]? After(byte[] result, string line = Text)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(line);

        try
        {
            return ClosingBracket(result) is { } at
                ? [.. result.AsSpan(0, at.Position), .. at.Empty ? default : ","u8, .. Encoding.UTF8.GetBytes($$"""{"type":"text","text":"{{JsonEncodedText.Encode(line)}}"}"""), .. result.AsSpan(at.Position)]
                : null;
        }
        catch (Exception unreadable) when (unreadable is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Puts a line behind the content of an answer BrowserAI wrote itself.</summary>
    public static void AddTo(JsonObject result, string line = Text)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(line);

        if (result["content"] is JsonArray content)
        {
            content.Add((JsonNode)new JsonObject { ["type"] = "text", ["text"] = line });
        }
    }

    // The last `content` wins, as it does for whoever parses the answer.
    private static (int Position, bool Empty)? ClosingBracket(ReadOnlySpan<byte> result)
    {
        var reader = new Utf8JsonReader(result);
        (int, bool)? found = null;

        if (!reader.Read() || reader.TokenType is not JsonTokenType.StartObject)
        {
            return null;
        }

        while (reader.Read() && reader.TokenType is JsonTokenType.PropertyName)
        {
            var isContent = reader.ValueTextEquals("content"u8);

            _ = reader.Read();

            if (isContent && reader.TokenType is JsonTokenType.StartArray)
            {
                var opened = (int)reader.BytesConsumed;

                reader.Skip();

                var closes = (int)reader.TokenStartIndex;

                found = (closes, result[opened..closes].IndexOfAnyExcept(" \t\r\n"u8) < 0);
                continue;
            }

            if (isContent)
            {
                found = null;
            }

            reader.Skip();
        }

        return found;
    }
}
