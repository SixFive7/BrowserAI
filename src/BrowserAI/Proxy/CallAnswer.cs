// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Sessions;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Proxy;

/// <summary>The answer to one <c>tools/call</c>, without the request it belongs to, so that it can go out now or be kept for a later request.</summary>
/// <remarks>
/// A browser's own answer is kept as the bytes its server wrote. The reminder of a visible window is not part of it: it
/// is added when the answer goes out, if the window is up at that moment.
/// </remarks>
internal sealed record CallAnswer
{
    /// <summary>What a repeat that joined a running call is told behind that call's result.</summary>
    /// <remarks>The same words as in the program OutlookAI. Change both or neither.</remarks>
    public const string OfTheCallBefore = "The same call was still running from before: this is its result, and nothing ran twice. Send it once more to run it anew.";

    /// <summary>What the SDK (2.5.0) answers a request whose handler threw.</summary>
    private const string TheSdksWords = "An error occurred.";

    private readonly Lock _reading = new();

    /// <summary>The result, or <see langword="null"/> for a JSON-RPC error.</summary>
    public JsonNode? Result { get; init; }

    /// <summary>The JSON-RPC error, or <see langword="null"/> for a result.</summary>
    public JsonRpcErrorDetail? Error { get; init; }

    /// <summary>The bytes of the result or the error as the browser's server wrote them, when they were kept.</summary>
    public byte[]? Bytes { get; init; }

    /// <summary>Whether the window of the answer's session is up, or <see langword="null"/> for an answer that never carries the reminder.</summary>
    public Func<CallerConnection, bool>? WindowIsUp { get; init; }

    /// <summary>What BrowserAI says behind the browser's own answer, or <see langword="null"/>. See <see cref="UnfinishedAction"/>.</summary>
    public string? Note { get; init; }

    /// <summary>Whether it goes to a repeat that joined the call.</summary>
    public bool ForARepeat { get; init; }

    /// <summary>Called when the caller is about to read the answer, with the connection it goes to, which is not the call's own when the result is fetched on another.</summary>
    /// <remarks>
    /// Just before the answer goes out and not after: the caller's next call can arrive before the send has returned. For a
    /// result that is fetched, once its reader has it (<see cref="CallInHand.HandOverAsync"/>).
    /// </remarks>
    public Action<CallerConnection>? GoesOut { get; init; }

    /// <summary>What a call that failed inside BrowserAI answers: the same as the SDK would send.</summary>
    public static CallAnswer InternalError { get; } = new()
    {
        Error = new JsonRpcErrorDetail { Code = (int)McpErrorCode.InternalError, Message = TheSdksWords },
    };

    public static CallAnswer Text(string text, bool isError, Func<CallerConnection, bool>? windowIsUp = null) =>
        new() { Result = BrowserProxy.TextResult(text, isError), WindowIsUp = windowIsUp };

    /// <summary>The message that answers one request with this.</summary>
    /// <remarks>
    /// The envelope is new, because the SDK sends a message back over the transport it came from. The result is a copy,
    /// because several requests may get it at once and a <see cref="JsonNode"/> cannot be read by two threads.
    /// </remarks>
    public JsonRpcMessage For(RequestId id, CallerConnection reader)
    {
        if (Error is { } error)
        {
            if (ForARepeat)
            {
                return new JsonRpcError { Id = id, Error = new JsonRpcErrorDetail { Code = error.Code, Message = $"{error.Message} {OfTheCallBefore}", Data = error.Data } };
            }

            var failed = new JsonRpcError { Id = id, Error = error };

            if (Bytes is { } theirs)
            {
                Verbatim.Attach(failed, theirs);
            }

            return failed;
        }

        var remind = WindowIsUp?.Invoke(reader) ?? false;
        JsonNode? result;

        lock (_reading)
        {
            result = Result?.DeepClone();
        }

        var answer = new JsonRpcResponse { Id = id, Result = result };

        IEnumerable<string> behind = [.. Note is { } note ? [note] : Array.Empty<string>(), .. ForARepeat ? [OfTheCallBefore] : Array.Empty<string>(), .. remind ? [VisibleWindowReminder.Text] : Array.Empty<string>()];

        if (Bytes is { } bytes)
        {
            Verbatim.Attach(answer, behind.Aggregate(bytes, static (written, line) => VisibleWindowReminder.After(written, line) ?? written));
        }
        else if (result is JsonObject ours)
        {
            foreach (var line in behind)
            {
                VisibleWindowReminder.AddTo(ours, line);
            }
        }

        return answer;
    }
}

/// <summary>The text of a <c>still_running</c> answer.</summary>
/// <remarks>
/// The same words as in the program OutlookAI, apart from the tool's name, so that a model meets one contract. Change both
/// or neither. <c>waitingFor</c> is BrowserAI's own and stands after the shared fields.
/// </remarks>
internal static class StillRunningText
{
    public const string Status = "still_running";

    // A model reads this JSON as text, so quotes and non-ASCII letters are not escaped.
    private static readonly JsonWriterOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Of(string value, string tool, TimeSpan running, string? session, string? waitingFor = null)
    {
        var written = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(written, Plain))
        {
            writer.WriteStartObject();
            writer.WriteString("status"u8, Status);
            writer.WriteString("call"u8, value);
            writer.WriteString("tool"u8, tool);

            // Rounded, because a timer may fire a moment before the second it was set for.
            writer.WriteNumber("runningSeconds"u8, (long)Math.Round(running.TotalSeconds, MidpointRounding.AwayFromZero));

            if (session is not null)
            {
                writer.WriteString("session"u8, session);
            }

            writer.WriteString("advice"u8, Advice(tool));

            if (waitingFor is not null)
            {
                writer.WriteString("waitingFor"u8, waitingFor);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(written.WrittenSpan);
    }

    private static string Advice(string tool) =>
        $"Nothing went wrong: {tool} is still running. Call {SessionToolSurface.WaitForResult} with this '{SessionToolSurface.CallParameter}' to get its result, which can be fetched once. It answers within 45 seconds too, so call it again while it says {Status}. Do not call {tool} again.";
}
