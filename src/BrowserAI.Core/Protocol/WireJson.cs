// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace BrowserAI.Protocol;

/// <summary>Reads JSON that somebody else wrote, where what cannot be read counts as not there.</summary>
/// <remarks>
/// .NET parses two things and throws only when they are asked for: half of a surrogate pair, which JavaScript writes when it
/// cuts a string in the middle of a character, and an object with one key twice. The relay's loop and the background's pump
/// read a client's frames only through here, because an exception in either costs the client all its tools.
/// <c>TextMember</c> is for the rest: a file, an answer, the first message on a pipe. It throws on half a pair, and in a node
/// on a key twice, so that its caller fails as a whole and does not go on as if only that text were missing.
/// </remarks>
internal static partial class WireJson
{
    /// <summary>Whether a failure says that the JSON holds something .NET cannot hand over.</summary>
    public static bool IsUnreadable(Exception failure) =>
        failure is JsonException or InvalidOperationException or ArgumentException;

    /// <summary>Whether the reader stands at the key of this name. A key that is no text is never the one.</summary>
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

    /// <summary>A member of an object, or <see langword="null"/> when there is none that can be read.</summary>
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

    /// <summary>The text of a string value, or <see langword="null"/> when it is no string or no text.</summary>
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

    /// <summary>The text of a member, or <see langword="null"/> when there is none or it is no string.</summary>
    /// <remarks>Of a key twice the last one counts.</remarks>
    /// <exception cref="InvalidOperationException">The owner is no object, or the string is no text.</exception>
    public static string? TextMember(JsonElement owner, string name) =>
        owner.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String ? value.GetString() : null;

    /// <summary>The text of a member, or <see langword="null"/> when there is no owner, no such member, or it is no string.</summary>
    /// <exception cref="InvalidOperationException">The owner is no object, or the string is no text.</exception>
    /// <exception cref="ArgumentException">The owner has one key twice.</exception>
    public static string? TextMember(JsonNode? owner, string name) =>
        owner?[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>A flag or a whole number, or <see langword="null"/> when there is none, it is of another kind or it does not fit.</summary>
    /// <typeparam name="T"><see langword="bool"/>, <see langword="int"/> or <see langword="long"/>.</typeparam>
    public static T? Value<T>(JsonNode? node)
        where T : struct =>
        node is JsonValue value && value.TryGetValue<T>(out var read) ? read : null;

    /// <summary>The first thing in a value that .NET cannot hand over, or <see langword="null"/> when all of it can be read.</summary>
    /// <remarks>
    /// Asked before a tool call is let in. Half a character counts anywhere in the value, because sending the value on writes
    /// all of it. A key twice counts only in the value itself: deeper ones are passed on as they were written.
    /// </remarks>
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

    /// <summary>What is read out of one JSON object, or <see langword="null"/> when there is no object or it holds something .NET cannot hand over.</summary>
    /// <remarks>
    /// All the JSON in a session's record is read through here. Anybody can write into that file, and a failure would cost
    /// the whole session, and the list it stands in every other session.
    /// </remarks>
    /// <typeparam name="T">What it is read as.</typeparam>
    /// <param name="json">The text.</param>
    /// <param name="read">Reads the object, or answers <see langword="null"/> for one that is not what it should be.</param>
    public static T? AsAWhole<T>(string json, Func<JsonObject, T?> read)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(read);

        try
        {
            return JsonNode.Parse(json) is JsonObject owner ? read(owner) : null;
        }
        catch (Exception failure) when (IsUnreadable(failure))
        {
            return null;
        }
    }

    /// <summary>Every text block of a tool's result, joined.</summary>
    /// <remarks>Half a character reads as U+FFFD, as Chromium gives it in a page's title, so that one cut title does not cost the whole list of tabs.</remarks>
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

    /// <summary>The length of one <c>\uXXXX</c> escape, which is what half of a pair on its own matches as.</summary>
    private const int HalfAPair = 6;

    /// <summary>The escapes in a string: a whole pair, half of one, or any other. An escaped backslash starts nothing.</summary>
    [GeneratedRegex(@"\\u[dD][89abAB][0-9a-fA-F]{2}\\u[dD][c-fC-F][0-9a-fA-F]{2}|\\u[dD][89a-fA-F][0-9a-fA-F]{2}|\\.")]
    private static partial Regex Escapes();
}

/// <summary>What a value of JSON holds that .NET cannot hand over.</summary>
/// <param name="NameTwice">Whether it is an object with one key twice, and not half a character.</param>
/// <param name="Member">The member of the value that holds it, or <see langword="null"/> when that is the value itself or one of its keys.</param>
internal readonly record struct JsonFault(bool NameTwice, string? Member);
