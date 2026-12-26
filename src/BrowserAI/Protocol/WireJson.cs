// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using System.Text.Json.Nodes;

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
internal static class WireJson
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
}
