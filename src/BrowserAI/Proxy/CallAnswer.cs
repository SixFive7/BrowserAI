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

/// <summary>
/// What one <c>tools/call</c> is answered with, apart from the request it answers, so it can
/// go out now or be handed to a later request unchanged.
/// </summary>
/// <remarks>
/// <b>Added 2026-12-28 with <see cref="SlowCalls"/>.</b> A browser's own answer is kept as the
/// bytes its server wrote. The one thing added to an answer, the reminder of a visible window
/// (the maintainer's 255), is no part of it and is added as it goes out, from whether the
/// window is up at that moment: 255 b.
/// </remarks>
internal sealed record CallAnswer
{
    /// <summary>What a repeat that joined a call made before is told behind that call's result.</summary>
    /// <remarks>
    /// <b>Point 3 of the contract with OutlookAI</b>, the maintainer's 267 of 2026-12-28, word for
    /// word the same in both programs. It stands behind the result and not in it, so what the
    /// tool answered is unchanged.
    /// </remarks>
    public const string OfTheCallBefore = "The same call was still running from before: this is its result, and nothing ran twice. Send it once more to run it anew.";

    /// <summary>What the SDK answers a request whose handler threw, read in its 2.5.0.</summary>
    private const string TheSdksWords = "An error occurred.";

    private readonly Lock _reading = new();

    /// <summary>The result, or <see langword="null"/> for a JSON-RPC error.</summary>
    public JsonNode? Result { get; init; }

    /// <summary>The JSON-RPC error, or <see langword="null"/> for a result.</summary>
    public JsonRpcErrorDetail? Error { get; init; }

    /// <summary>The bytes of the result or the error as the browser's server wrote them, when they were kept.</summary>
    public byte[]? Bytes { get; init; }

    /// <summary>
    /// Whether the window of the session the answer is about is up, asked for the connection
    /// that gets the answer; or <see langword="null"/> for an answer that never carries the
    /// reminder.
    /// </summary>
    public Func<CallerConnection, bool>? WindowIsUp { get; init; }

    /// <summary>Whether it goes to a repeat that joined the call it is the answer of, which is said behind it.</summary>
    public bool ForARepeat { get; init; }

    /// <summary>
    /// Told in the moment before it goes out, whether at once or fetched later: a call that is
    /// held back counts as said from then on. Before and not after, because the caller's next
    /// call can be here before the send has returned.
    /// </summary>
    public Action? GoesOut { get; init; }

    /// <summary>What a call that failed inside BrowserAI answers: what the SDK would have sent.</summary>
    public static CallAnswer InternalError { get; } = new()
    {
        Error = new JsonRpcErrorDetail { Code = (int)McpErrorCode.InternalError, Message = TheSdksWords },
    };

    /// <summary>An answer of one text block.</summary>
    /// <param name="text">The text.</param>
    /// <param name="isError">Whether it is an error.</param>
    /// <param name="windowIsUp">Whether the window it is about is up, or <see langword="null"/> for an answer that never says so.</param>
    /// <returns>The answer.</returns>
    public static CallAnswer Text(string text, bool isError, Func<CallerConnection, bool>? windowIsUp = null) =>
        new() { Result = BrowserProxy.TextResult(text, isError), WindowIsUp = windowIsUp };

    /// <summary>The message that answers one request with this.</summary>
    /// <remarks>
    /// <para>
    /// <b>A fresh envelope and not the child's own</b>: <c>JsonRpcMessage.Context</c> carries
    /// <c>RelatedTransport</c>, and the SDK's send path routes to it in preference to the
    /// session's transport, so a forwarded object would be sent back to the child it came
    /// from.
    /// </para>
    /// <para>
    /// <b>And a copy of the result, which costs nothing for one that was only parsed</b>:
    /// several requests may get the same result at the same moment, and a
    /// <see cref="JsonNode"/> is not made to be read by two threads.
    /// </para>
    /// </remarks>
    /// <param name="id">The request.</param>
    /// <param name="reader">The connection that gets it.</param>
    /// <returns>The message.</returns>
    public JsonRpcMessage For(RequestId id, CallerConnection reader)
    {
        if (Error is { } error)
        {
            // An error has no content to put a line behind, so its message takes it.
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

        IEnumerable<string> behind = [.. ForARepeat ? [OfTheCallBefore] : Array.Empty<string>(), .. remind ? [VisibleWindowReminder.Text] : Array.Empty<string>()];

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
/// <b>Word for word what the maintainer's OutlookAI says</b>, with its own tool's name: <i>"And
/// I would like both programs to work the same."</i> Not a word of it changes in one of the
/// two alone.
/// </remarks>
internal static class StillRunningText
{
    /// <summary>The status a model reads.</summary>
    public const string Status = "still_running";

    // The text a model reads is JSON of its own, in a text block, so a quote and a letter
    // outside ASCII are written as themselves.
    private static readonly JsonWriterOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The text.</summary>
    /// <param name="value">The value the result is fetched under.</param>
    /// <param name="tool">The tool that is still running.</param>
    /// <param name="running">For how long, since the call reached the relay.</param>
    /// <param name="session">The session's folder, when the call named one.</param>
    /// <param name="waitingFor">
    /// What the call waits for before it can begin, when BrowserAI knows, which is a browser on
    /// its way. <b>BrowserAI's own and not shared</b>: a field after the shared ones, there only
    /// while it says something, so nothing agreed with OutlookAI moves.
    /// </param>
    /// <returns>One line of JSON.</returns>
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
