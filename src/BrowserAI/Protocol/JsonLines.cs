// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Protocol;

/// <summary>The wire format both transports share: one JSON-RPC message per line, UTF-8, LF, escaped as little as JSON permits.</summary>
/// <remarks>
/// The SDK's own encoder writes every backtick, apostrophe, angle bracket and non-ASCII character as
/// <c>\uXXXX</c>, which changes the child's bytes and costs the model tokens on every result. The escaping is the
/// writer's, so the SDK's contracts are used unchanged with
/// <see cref="JavaScriptEncoder.UnsafeRelaxedJsonEscaping"/>, which is unsafe only for JSON inside HTML. Reading works
/// on the bytes as they arrived, with no string in between, so that a result can be passed on byte for byte.
/// </remarks>
internal static class JsonLines
{
    /// <summary>The SDK's own contract. A second one written here would have to follow every SDK release.</summary>
    private static readonly JsonTypeInfo<JsonRpcMessage> MessageTypeInfo =
        McpJsonUtilities.DefaultOptions.GetTypeInfo<JsonRpcMessage>();

    /// <summary>Writes a request id as the SDK does: it is a string or a number, and the difference reaches the wire.</summary>
    private static readonly JsonTypeInfo<RequestId> RequestIdTypeInfo =
        McpJsonUtilities.DefaultOptions.GetTypeInfo<RequestId>();

    /// <summary>No depth limit: the scan runs on frames that already failed to parse and has to find an <c>id</c> all the same.</summary>
    private static readonly JsonReaderOptions RecoveryOptions = new() { MaxDepth = int.MaxValue };

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,

        // A frame is one line, so indentation would break the framing.
        Indented = false,
    };

    /// <summary>Creates the writer a transport reuses for the life of its session.</summary>
    public static Utf8JsonWriter CreateWriter(IBufferWriter<byte> destination) => new(destination, WriterOptions);

    /// <summary>Encodes one message into the writer's destination.</summary>
    public static void Write(Utf8JsonWriter writer, JsonRpcMessage message)
    {
        JsonSerializer.Serialize(writer, message, MessageTypeInfo);
        writer.Flush();
    }

    /// <summary>Writes a response whose payload is the bytes it arrived as.</summary>
    /// <param name="writer">A writer from <see cref="CreateWriter"/>.</param>
    /// <param name="id">The id of the request being answered.</param>
    /// <param name="payload">The <c>result</c> or <c>error</c> value, exactly as the child sent it.</param>
    /// <param name="isError">Whether <paramref name="payload"/> is an <c>error</c> and not a <c>result</c>.</param>
    public static void WriteVerbatim(Utf8JsonWriter writer, RequestId id, ReadOnlySpan<byte> payload, bool isError)
    {
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteStartObject();
        writer.WriteString("jsonrpc"u8, "2.0"u8);
        writer.WritePropertyName("id"u8);
        JsonSerializer.Serialize(writer, id, RequestIdTypeInfo);
        writer.WritePropertyName(isError ? "error"u8 : "result"u8);

        // Not validated again: these bytes come from a frame that has already been parsed.
        writer.WriteRawValue(payload, skipInputValidation: true);
        writer.WriteEndObject();
        writer.Flush();
    }

    /// <summary>Decodes one frame.</summary>
    /// <param name="frame">The frame's bytes, without its newline.</param>
    /// <returns>The message, or <see langword="null"/> if the frame was JSON <c>null</c>.</returns>
    /// <exception cref="JsonException">The frame is not a JSON-RPC message, or not one alone.</exception>
    public static JsonRpcMessage? Parse(in ReadOnlySequence<byte> frame)
    {
        var reader = new Utf8JsonReader(frame);
        var message = JsonSerializer.Deserialize(ref reader, MessageTypeInfo);

        // Throws at anything behind the message but white space.
        _ = reader.Read();

        return message;
    }

    /// <summary>Takes a response frame's <c>result</c> or <c>error</c> value out as the exact bytes the peer wrote.</summary>
    /// <param name="frame">A frame that has already parsed as a JSON-RPC message.</param>
    /// <param name="payload">The member's bytes.</param>
    /// <returns><see langword="true"/> when the frame carried one of the two members.</returns>
    public static bool TryReadPayload(in ReadOnlySequence<byte> frame, out VerbatimPayload payload)
    {
        payload = default;

        var reader = new Utf8JsonReader(frame);

        if (!reader.Read() || reader.TokenType is not JsonTokenType.StartObject)
        {
            return false;
        }

        while (reader.Read() && reader.TokenType is JsonTokenType.PropertyName)
        {
            var isResult = reader.ValueTextEquals("result"u8);
            var isError = reader.ValueTextEquals("error"u8);

            if (!reader.Read())
            {
                return false;
            }

            if (!isResult && !isError)
            {
                reader.Skip();
                continue;
            }

            var start = reader.TokenStartIndex;
            reader.Skip();

            payload = new VerbatimPayload(frame.Slice(start, reader.BytesConsumed - start).ToArray(), isError);
            return true;
        }

        return false;
    }

    /// <summary>Finds the top-level <c>id</c> of a frame that failed to parse, so that the sender can be answered and does not wait.</summary>
    /// <remarks>It reads from the left and stops at the first thing it cannot read, so an <c>id</c> behind the damage is not found.</remarks>
    /// <param name="frame">The frame's bytes, without its newline.</param>
    /// <param name="id">The id.</param>
    /// <returns><see langword="true"/> when an id was found.</returns>
    public static bool TryRecoverRequestId(in ReadOnlySequence<byte> frame, out RequestId id)
    {
        id = default;

        try
        {
            var reader = new Utf8JsonReader(frame, RecoveryOptions);

            if (!reader.Read() || reader.TokenType is not JsonTokenType.StartObject)
            {
                return false;
            }

            while (reader.Read() && reader.TokenType is JsonTokenType.PropertyName)
            {
                var isId = reader.ValueTextEquals("id"u8);

                if (!reader.Read())
                {
                    return false;
                }

                if (!isId)
                {
                    reader.Skip();
                    continue;
                }

                switch (reader.TokenType)
                {
                    case JsonTokenType.String when reader.GetString() is { } text:
                        id = new RequestId(text);
                        return true;

                    case JsonTokenType.Number when reader.TryGetInt64(out var number):
                        id = new RequestId(number);
                        return true;

                    default:
                        return false;
                }
            }
        }
        catch (Exception unreadable) when (unreadable is JsonException or InvalidOperationException)
        {
            // The damage came before the id, or the id is half of a surrogate pair, which no string can hold.
        }

        return false;
    }
}
