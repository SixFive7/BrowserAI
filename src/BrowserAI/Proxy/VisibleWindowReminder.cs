// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Sessions;

namespace BrowserAI.Proxy;

/// <summary>
/// The one line under every answer about a session whose browser window is on the
/// person's screen.
/// </summary>
/// <remarks>
/// <para>
/// <b>255, decided 2026-12-28 by the maintainer, in his words verbatim:</b> <i>"255 A very
/// short reminder to switch to headless unless explicitly desired by the user on every
/// answer as long as the window is visible. Give me the short token effective text you
/// would insert."</i> It came from his question of the same day: <i>"I have to keep
/// reminding the AI that after I have logged in that it needs to go headless."</i> Until
/// then the only words were <see cref="SettingsHoldBack.HeadedHint"/>, once, in the answer
/// that opens the window, which is before the person has signed in.
/// </para>
/// <para>
/// ⚠️ <b>The browser's own answer keeps its bytes.</b> The line is a text block of its own
/// behind the last one, written into the child's captured bytes before the bracket that
/// closes <c>content</c>, so nothing the child wrote is read and written again. An answer
/// with no window up goes back exactly as it came, and so does one whose shape this cannot
/// read.
/// </para>
/// <para>
/// <b>What carries no line</b>: a JSON-RPC error, which has no content to stand in; the
/// answer that opens the window, which ends with the longer hint; and a call about a
/// session that another client drives, whose window is not this caller's to hide. The
/// session's record keeps what the browser and BrowserAI answered, without the line.
/// </para>
/// </remarks>
internal static class VisibleWindowReminder
{
    /// <summary>The line.</summary>
    /// <remarks>
    /// "Must act in it" is the sign-in that is still going on, which a reminder at every
    /// answer would otherwise cut short; "asked to keep it" is his <i>"unless explicitly
    /// desired by the user"</i>.
    /// </remarks>
    public const string Text = "Window visible. Resume with headed: false unless the user must act in it or asked to keep it.";

    /// <summary>A child's <c>result</c> with a line of BrowserAI's behind its content.</summary>
    /// <param name="result">The child's bytes, which are not changed.</param>
    /// <param name="line">The line: this reminder, or that the result is of a call made before (<see cref="CallAnswer.OfTheCallBefore"/>, since 2026-12-28).</param>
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
    /// <param name="result">The answer.</param>
    /// <param name="line">The line, as for <see cref="After"/>.</param>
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
