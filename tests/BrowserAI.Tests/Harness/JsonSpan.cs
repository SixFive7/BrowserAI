// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;

namespace BrowserAI.Tests.Harness;

/// <summary>Finds the exact bytes of a top-level member in a JSON-RPC frame.</summary>
/// <remarks>
/// <para>
/// The product has code for this too, and a test must not use it here: a mistake in it would shift
/// both sides of a comparison by the same amount, and the test would pass.
/// </para>
/// <para>
/// Tests compare these bytes, and not parsed objects. Parsing drops the escaping, the whitespace
/// and the way a number is written, and those are what a proxy that changes nothing has to keep.
/// </para>
/// </remarks>
internal static class JsonSpan
{
    /// <summary>
    /// The value of a top-level member, byte for byte. The frame is given without its newline. It
    /// throws when there is no such member.
    /// </summary>
    public static byte[] MemberOf(byte[] frame, string member)
    {
        ArgumentNullException.ThrowIfNull(frame);

        var reader = new Utf8JsonReader(frame);

        if (!reader.Read() || reader.TokenType is not JsonTokenType.StartObject)
        {
            throw new InvalidOperationException($"That frame is not a JSON object: {Preview(frame)}");
        }

        while (reader.Read() && reader.TokenType is JsonTokenType.PropertyName)
        {
            var found = reader.GetString() == member;

            if (!reader.Read())
            {
                break;
            }

            if (!found)
            {
                reader.Skip();
                continue;
            }

            var start = (int)reader.TokenStartIndex;
            reader.Skip();

            return frame[start..(int)reader.BytesConsumed];
        }

        throw new InvalidOperationException($"That frame has no top-level '{member}': {Preview(frame)}");
    }

    /// <summary>Whether a frame has this top-level member.</summary>
    public static bool Has(byte[] frame, string member)
    {
        try
        {
            _ = MemberOf(frame, member);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static string Preview(byte[] frame)
    {
        var text = FrameChannel.TextOf(frame);
        return text.Length <= 400 ? text : text[..400] + "...";
    }
}
