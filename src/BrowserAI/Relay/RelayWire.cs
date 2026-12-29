// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Relay;

/// <summary>The frames the relay writes itself.</summary>
/// <remarks>
/// They go through <see cref="JsonLines"/>, which escapes as little as JSON permits, so an apostrophe
/// reaches the client as an apostrophe. A frame the relay passes on is never encoded here; it leaves as
/// the bytes that arrived.
/// </remarks>
internal static class RelayWire
{
    /// <summary>What the relay's own request ids start with. No answer to one of them goes to the client.</summary>
    /// <remarks>It has a random part, because an id is the client's to choose, and a call whose id began like this would lose its answer.</remarks>
    public static string IdPrefix { get; } = $"browserai-relay-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8))}-";

    /// <summary>Encodes one message as one frame, without a newline.</summary>
    public static byte[] Encode(JsonRpcMessage message)
    {
        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = JsonLines.CreateWriter(buffer))
        {
            JsonLines.Write(writer, message);
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Encodes one value the way a frame's values are.</summary>
    public static byte[] Json(JsonNode node)
    {
        ArgumentNullException.ThrowIfNull(node);

        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = JsonLines.CreateWriter(buffer))
        {
            node.WriteTo(writer);
        }

        return buffer.WrittenSpan.ToArray();
    }

    public static byte[] Result(RequestId id, JsonNode result) =>
        Encode(new JsonRpcResponse { Id = id, Result = result });

    /// <summary>An answer whose <c>result</c> or <c>error</c> is spliced in as the bytes it already is.</summary>
    public static byte[] Verbatim(RequestId id, ReadOnlySpan<byte> payload, bool isError = false)
    {
        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = JsonLines.CreateWriter(buffer))
        {
            JsonLines.WriteVerbatim(writer, id, payload, isError);
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>A tool call's answer carrying one sentence, with <c>isError</c> set.</summary>
    /// <remarks>
    /// A tool result and not a JSON-RPC error, because the text of a tool result is what reaches the model
    /// in Claude Code 2.1.288 and in Codex 0.155 and 0.160.
    /// </remarks>
    public static byte[] ToolError(RequestId id, string text) =>
        Result(id, BrowserProxy.TextResult(text, isError: true));

    public static byte[] Error(RequestId id, int code, string message) =>
        Encode(new JsonRpcError { Id = id, Error = new JsonRpcErrorDetail { Code = code, Message = message } });

    /// <summary>The refusal of a request whose id no <see cref="RequestId"/> can hold.</summary>
    /// <param name="number">The id as the client wrote it when it is a number, so that the client finds its request by it. JSON-RPC 2.0 has <c>null</c> for any other.</param>
    /// <param name="message">The sentence.</param>
    public static byte[] InvalidRequest(ReadOnlySpan<byte> number, string message)
    {
        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = JsonLines.CreateWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc"u8, "2.0"u8);
            writer.WritePropertyName("id"u8);

            // Not validated again: the number comes from a frame that has already been parsed.
            writer.WriteRawValue(number.IsEmpty ? "null"u8 : number, skipInputValidation: true);
            writer.WriteStartObject("error"u8);
            writer.WriteNumber("code"u8, (int)McpErrorCode.InvalidRequest);
            writer.WriteString("message"u8, message);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>A request of the relay's own, whose id starts with <see cref="IdPrefix"/>.</summary>
    public static byte[] Request(string id, string method, JsonNode? parameters) =>
        Encode(new JsonRpcRequest { Id = new RequestId(id), Method = method, Params = parameters });

    public static byte[] Notification(string method, JsonNode? parameters) =>
        Encode(new JsonRpcNotification { Method = method, Params = parameters });

    /// <summary>An instant as the relay and the background write it to each other: ISO 8601, UTC.</summary>
    public static string Instant(DateTimeOffset instant) =>
        instant.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    /// <summary>The instant that such a text names, or <see langword="null"/> when there is none or it is no time.</summary>
    public static DateTimeOffset? Instant(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) ? at : null;

    /// <summary>A request's id as another message names it: the number or the string that the client wrote.</summary>
    public static JsonValue IdOf(RequestId id) =>
        id.Id is long number ? JsonValue.Create(number) : JsonValue.Create(id.ToString());

    public static bool IsRelays(RequestId id) =>
        id.Id is string text && text.StartsWith(IdPrefix, StringComparison.Ordinal);
}
