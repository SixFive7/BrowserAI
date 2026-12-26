// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace BrowserAI.Protocol;

/// <summary>
/// Reads a key, a member or a text of JSON that somebody else wrote, where what cannot be
/// read is what is not there.
/// </summary>
/// <remarks>
/// <para>
/// <b>Two things are JSON that .NET hands over to nobody</b>, and each throws at the
/// moment it is asked for and not when the frame is read, so a frame that parsed can still
/// throw in the middle of whatever routes it. Half of a surrogate pair, which JavaScript
/// writes for a string cut in the middle of a character, is no text: a comparison with the
/// key and a read of the value each throw <see cref="InvalidOperationException"/>. And an
/// object with one key twice throws <see cref="ArgumentException"/> at the first lookup in
/// it, whatever is looked up.
/// </para>
/// <para>
/// <b>Added 2026-12-26</b>, after a relay ended on the first of them in a request's
/// <c>params</c> and the background dropped a relay's connection on it in a cancellation.
/// Everything the relay's loop and the background's pump read of a client's frame is read
/// through here, because an exception in either costs the client every tool it has.
/// </para>
/// </remarks>
internal static partial class WireJson
{
    /// <summary>Whether a failure says that the JSON holds something .NET cannot hand over.</summary>
    /// <param name="failure">The failure.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public static bool IsUnreadable(Exception failure) =>
        failure is JsonException or InvalidOperationException or ArgumentException;

    /// <summary>Whether the reader stands at the key of this name.</summary>
    /// <param name="reader">A reader at a key.</param>
    /// <param name="name">The name.</param>
    /// <returns><see langword="false"/> for another key, one that is no text included.</returns>
    public static bool IsNamed(in Utf8JsonReader reader, ReadOnlySpan<byte> name)
    {
        try
        {
            return reader.ValueTextEquals(name);
        }
        catch (InvalidOperationException)
        {
            // No text, and so not this one.
            return false;
        }
    }

    /// <summary>A member of an object.</summary>
    /// <param name="node">The object, or anything else.</param>
    /// <param name="name">The member's name.</param>
    /// <returns>Its value, or <see langword="null"/> when there is none that can be read.</returns>
    public static JsonNode? Member(JsonNode? node, string name)
    {
        try
        {
            return node is JsonObject owner && owner.TryGetPropertyValue(name, out var value) ? value : null;
        }
        catch (Exception failure) when (IsUnreadable(failure))
        {
            return null;
        }
    }

    /// <summary>The text of a string value.</summary>
    /// <param name="node">The value, or anything else.</param>
    /// <returns>The text, or <see langword="null"/> when it is no string, or one that is no text.</returns>
    public static string? Text(JsonNode? node)
    {
        try
        {
            return node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        }
        catch (Exception failure) when (IsUnreadable(failure))
        {
            return null;
        }
    }

    /// <summary>What a value holds that .NET hands over to nobody.</summary>
    /// <remarks>
    /// Asked at the door of a tool call, so that everything behind it can read the call and
    /// send it on. Half a character counts wherever in the value it is, because sending the
    /// value on writes all of it out. One name twice counts in the value itself and no deeper:
    /// what nobody looks into goes on as it was written, both names included.
    /// </remarks>
    /// <param name="node">The value.</param>
    /// <returns>The first of them, or <see langword="null"/> when all of it can be read.</returns>
    public static JsonFault? Fault(JsonNode? node)
    {
        try
        {
            switch (node)
            {
                case JsonObject owner:
                    foreach (var (name, value) in owner)
                    {
                        if (Fault(value) is { NameTwice: false } inside)
                        {
                            return inside with { Member = name };
                        }
                    }

                    break;

                case JsonArray list:
                    foreach (var item in list)
                    {
                        if (Fault(item) is { NameTwice: false } inside)
                        {
                            return inside;
                        }
                    }

                    break;

                case JsonValue value:
                    _ = value.TryGetValue<string>(out _);
                    break;

                default:
                    break;
            }

            return null;
        }
        catch (Exception failure) when (IsUnreadable(failure))
        {
            return new JsonFault(NameTwice: failure is ArgumentException, Member: null);
        }
    }

    /// <summary>Every text block of a tool's result, joined.</summary>
    /// <remarks>
    /// <b>Half a character is read as U+FFFD</b>, which is what Chromium hands over for one in
    /// a page's title. The whole block was unreadable for it otherwise, and a list of tabs in
    /// which one title is cut in two is still the list of tabs.
    /// </remarks>
    /// <param name="result">The result.</param>
    /// <returns>The text, or an empty string when there is none.</returns>
    public static string TextOf(JsonNode? result) =>
        string.Join(
            "\n",
            (Member(result, "content") as JsonArray ?? [])
                .Where(block => Text(Member(block, "type")) is "text")
                .Select(block => WholeText(Member(block, "text")) ?? string.Empty));

    private static string? WholeText(JsonNode? node)
    {
        if (Text(node) is { } text)
        {
            return text;
        }

        try
        {
            return node is JsonValue value && value.TryGetValue<JsonElement>(out var written) && written.ValueKind is JsonValueKind.String
                ? Text(JsonNode.Parse(Escapes().Replace(written.GetRawText(), escape => escape.Length is HalfAPair ? @"\uFFFD" : escape.Value)))
                : null;
        }
        catch (Exception failure) when (IsUnreadable(failure))
        {
            return null;
        }
    }

    /// <summary>How long one escape of four digits is, which is what half of a pair on its own matches as.</summary>
    private const int HalfAPair = 6;

    /// <summary>
    /// The escapes in a string as JSON writes it: a whole pair, half of one, or any other,
    /// matched so that a backslash that is itself escaped starts nothing.
    /// </summary>
    [GeneratedRegex(@"\\u[dD][89abAB][0-9a-fA-F]{2}\\u[dD][c-fC-F][0-9a-fA-F]{2}|\\u[dD][89a-fA-F][0-9a-fA-F]{2}|\\.")]
    private static partial Regex Escapes();
}

/// <summary>What a value of JSON holds that .NET hands over to nobody.</summary>
/// <param name="NameTwice">Whether it is an object with one name twice, and not half a character.</param>
/// <param name="Member">The member of the value that holds it, or <see langword="null"/> when that is the value itself or one of its names.</param>
internal readonly record struct JsonFault(bool NameTwice, string? Member);
