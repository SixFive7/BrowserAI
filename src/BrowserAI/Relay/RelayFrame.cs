// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Relay;

/// <summary>What a JSON-RPC frame is, by its top-level members.</summary>
internal enum FrameKind
{
    /// <summary>A <c>method</c> and an <c>id</c>: somebody waits for an answer.</summary>
    Request,

    /// <summary>A request whose <c>id</c> is neither a string nor a whole number of 64 bits, so that no call can be kept under it.</summary>
    InvalidRequest,

    /// <summary>A <c>method</c> and no <c>id</c>, or one that is <c>null</c>: nobody waits.</summary>
    Notification,

    /// <summary>No <c>method</c>, and a <c>result</c> or an <c>error</c>.</summary>
    Response,

    /// <summary>Not JSON, not an object, or none of the three shapes.</summary>
    Unreadable,
}

/// <summary>One frame's bytes, with what the relay routes on read off them.</summary>
/// <remarks>
/// The relay never serialises a frame it passes on: a call leaves as the client wrote it and an answer as the
/// background wrote it. Parts are slices of those bytes. Reading walks the whole frame, so one that is not JSON is
/// <see cref="FrameKind.Unreadable"/> as a whole and never half read.
/// </remarks>
internal sealed class RelayFrame
{
    private (int Start, int Length)? _id;
    private JsonTokenType _idIs;
    private (int Start, int Length)? _params;
    private (int Start, int Length)? _payload;

    private RelayFrame(byte[] bytes, long number)
    {
        Bytes = bytes;
        Number = number;
    }

    /// <summary>The frame as it arrived, without its newline.</summary>
    public byte[] Bytes { get; }

    /// <summary>Its place among the messages read from the client, counted from one; 0 for a message of anyone else.</summary>
    public long Number { get; }

    public FrameKind Kind { get; private set; } = FrameKind.Unreadable;

    public string? Method { get; private set; }

    /// <summary>The id of a request or a response, when it is a string or an integer.</summary>
    public RequestId? Id { get; private set; }

    /// <summary>The id's bytes when it is a number, of whatever size.</summary>
    public ReadOnlySpan<byte> NumericId => _idIs is JsonTokenType.Number ? Slice(_id) : [];

    /// <summary>Whether a response carries an <c>error</c> and no <c>result</c>.</summary>
    public bool IsError { get; private set; }

    /// <summary>The <c>params</c> value's bytes, or nothing when the frame has none.</summary>
    public ReadOnlySpan<byte> Params => Slice(_params);

    /// <summary>A response's <c>result</c> or <c>error</c> value's bytes.</summary>
    public ReadOnlySpan<byte> Payload => Slice(_payload);

    /// <summary>Reads one message.</summary>
    /// <param name="bytes">The message without its newline.</param>
    /// <param name="number">Its place among the client's messages (<see cref="Number"/>).</param>
    public static RelayFrame Read(byte[] bytes, long number = 0)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        var frame = new RelayFrame(bytes, number);

        try
        {
            frame.Parse();
        }
        catch (Exception unreadable) when (unreadable is JsonException or InvalidOperationException)
        {
            // Not JSON, or a method or an id with half of a surrogate pair, which the reader accepts and no
            // string can hold.
            frame.Kind = FrameKind.Unreadable;
        }

        return frame;
    }

    /// <summary>A string member of a JSON object's top level, or <see langword="null"/> when it is absent or not a string.</summary>
    /// <remarks>Of a name that stands there more than once, the first that is a string.</remarks>
    public static string? StringMember(ReadOnlySpan<byte> json, ReadOnlySpan<byte> name)
    {
        try
        {
            return TryFind(json, name, stringsOnly: true, out var reader) ? reader.GetString() : null;
        }
        catch (Exception unreadable) when (unreadable is JsonException or InvalidOperationException)
        {
            // A value that cannot be read is a value that is not there.
            return null;
        }
    }

    /// <summary>The bytes of a member of a JSON object's top level, whatever its value is, or nothing when it is absent.</summary>
    public static ReadOnlySpan<byte> ValueOf(ReadOnlySpan<byte> json, ReadOnlySpan<byte> name)
    {
        try
        {
            if (!TryFind(json, name, stringsOnly: false, out var reader))
            {
                return [];
            }

            var start = (int)reader.TokenStartIndex;
            reader.Skip();

            return json[start..(int)reader.BytesConsumed];
        }
        catch (Exception unreadable) when (unreadable is JsonException or InvalidOperationException)
        {
            // As above.
            return [];
        }
    }

    /// <summary>A request id held in a JSON object's top-level member, or <see langword="null"/> when it is absent or neither a string nor an integer.</summary>
    public static RequestId? IdMember(ReadOnlySpan<byte> json, ReadOnlySpan<byte> name)
    {
        try
        {
            return TryFind(json, name, stringsOnly: false, out var reader) ? IdAt(ref reader) : null;
        }
        catch (Exception unreadable) when (unreadable is JsonException or InvalidOperationException)
        {
            // As above.
            return null;
        }
    }

    /// <summary>Decodes a slice of the frame, or gives <see langword="null"/> when it is empty or not JSON.</summary>
    public static JsonNode? Node(ReadOnlySpan<byte> json)
    {
        if (json.IsEmpty)
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The same frame with its <c>id</c> replaced and every other byte as it was, or <see langword="null"/> when it has none.</summary>
    public byte[]? WithId(string id)
    {
        if (_id is not { } at)
        {
            return null;
        }

        var encoded = JsonEncodedText.Encode(id, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).EncodedUtf8Bytes;
        var replaced = new byte[Bytes.Length - at.Length + encoded.Length + 2];

        Bytes.AsSpan(0, at.Start).CopyTo(replaced);
        var next = at.Start;
        replaced[next++] = (byte)'"';
        encoded.CopyTo(replaced.AsSpan(next));
        next += encoded.Length;
        replaced[next++] = (byte)'"';
        Bytes.AsSpan(at.Start + at.Length).CopyTo(replaced.AsSpan(next));

        return replaced;
    }

    /// <summary>The same answer with its <c>result</c> or <c>error</c> replaced and every other byte as it was.</summary>
    public byte[] WithPayload(ReadOnlySpan<byte> payload)
    {
        if (_payload is not { } at)
        {
            return Bytes;
        }

        var replaced = new byte[Bytes.Length - at.Length + payload.Length];

        Bytes.AsSpan(0, at.Start).CopyTo(replaced);
        payload.CopyTo(replaced.AsSpan(at.Start));
        Bytes.AsSpan(at.Start + at.Length).CopyTo(replaced.AsSpan(at.Start + payload.Length));

        return replaced;
    }

    /// <summary>Walks a JSON object's top level to the first member of a name, and leaves the reader at its value.</summary>
    /// <param name="json">The object. Anything else has no members.</param>
    /// <param name="name">The name.</param>
    /// <param name="stringsOnly">Whether a member of that name is passed over when its value is no string.</param>
    /// <param name="reader">The reader.</param>
    /// <returns>Whether there is one.</returns>
    /// <exception cref="JsonException">The JSON is broken in front of it.</exception>
    private static bool TryFind(ReadOnlySpan<byte> json, ReadOnlySpan<byte> name, bool stringsOnly, out Utf8JsonReader reader)
    {
        reader = new Utf8JsonReader(json);

        if (json.IsEmpty || !reader.Read() || reader.TokenType is not JsonTokenType.StartObject)
        {
            return false;
        }

        while (reader.Read() && reader.TokenType is JsonTokenType.PropertyName)
        {
            var named = WireJson.IsNamed(in reader, name);

            if (!reader.Read())
            {
                return false;
            }

            if (named && (!stringsOnly || reader.TokenType is JsonTokenType.String))
            {
                return true;
            }

            reader.Skip();
        }

        return false;
    }

    /// <summary>The id at the reader's current value, if it is one an answer can carry.</summary>
    private static RequestId? IdAt(ref Utf8JsonReader reader) => reader.TokenType switch
    {
        JsonTokenType.String when reader.GetString() is { } text => new RequestId(text),
        JsonTokenType.Number when reader.TryGetInt64(out var number) => new RequestId(number),
        _ => null,
    };

    private ReadOnlySpan<byte> Slice((int Start, int Length)? range) =>
        range is { } at ? Bytes.AsSpan(at.Start, at.Length) : [];

    private void Parse()
    {
        var reader = new Utf8JsonReader(Bytes);

        if (!reader.Read() || reader.TokenType is not JsonTokenType.StartObject)
        {
            return;
        }

        var hasResult = false;
        var hasError = false;

        while (reader.Read() && reader.TokenType is JsonTokenType.PropertyName)
        {
            var member = reader.ValueTextEquals("method"u8) ? Member.Method
                : reader.ValueTextEquals("id"u8) ? Member.Id
                : reader.ValueTextEquals("params"u8) ? Member.Params
                : reader.ValueTextEquals("result"u8) ? Member.Result
                : reader.ValueTextEquals("error"u8) ? Member.Error
                : Member.Other;

            if (!reader.Read())
            {
                return;
            }

            var start = (int)reader.TokenStartIndex;

            switch (member)
            {
                case Member.Method:
                    Method = reader.TokenType is JsonTokenType.String ? reader.GetString() : null;
                    reader.Skip();
                    break;

                case Member.Id:
                    Id = IdAt(ref reader);
                    _idIs = reader.TokenType;
                    reader.Skip();
                    _id = (start, (int)reader.BytesConsumed - start);
                    break;

                case Member.Params:
                    reader.Skip();
                    _params = (start, (int)reader.BytesConsumed - start);
                    break;

                case Member.Result:
                    reader.Skip();
                    _payload = (start, (int)reader.BytesConsumed - start);
                    hasResult = true;
                    break;

                case Member.Error:
                    reader.Skip();
                    _payload ??= (start, (int)reader.BytesConsumed - start);
                    hasError = true;
                    break;

                default:
                    reader.Skip();
                    break;
            }
        }

        if (reader.TokenType is not JsonTokenType.EndObject)
        {
            return;
        }

        // Throws at anything behind the object but white space. A line holds one message, and a second one on it would
        // be dropped without a word.
        _ = reader.Read();

        Kind = Method is null
            ? hasResult || hasError ? FrameKind.Response : FrameKind.Unreadable
            : Id is not null ? FrameKind.Request
            : _idIs is JsonTokenType.None or JsonTokenType.Null ? FrameKind.Notification
            : FrameKind.InvalidRequest;
        IsError = hasError && !hasResult;
    }

    /// <summary>The members the relay routes on.</summary>
    private enum Member
    {
        Method,
        Id,
        Params,
        Result,
        Error,
        Other,
    }
}
