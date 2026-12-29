// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The model behind a real Claude Code, played by the test: a loopback endpoint that holds
/// each turn of the client until the test answers it with a tool call or a sentence. So a
/// test can kill the client in the middle of its work without any timing. Only a request that
/// offers BrowserAI's tools is a turn; any other is answered with one word, so that it cannot
/// take a turn's place.
/// </summary>
internal sealed class ScriptedModel : IDisposable
{
    /// <summary>What Claude Code puts before the name of each of BrowserAI's tools.</summary>
    public const string ToolPrefix = "mcp__browserai__";

    private readonly HttpListener _listener;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Channel<Turn> _turns = Channel.CreateUnbounded<Turn>();
    private int _answered;

    private ScriptedModel(HttpListener listener, string address)
    {
        _listener = listener;
        Address = address;
    }

    /// <summary>The address the client gets as its API's.</summary>
    public string Address { get; }

    /// <summary>Binds a loopback port and starts answering.</summary>
    public static ScriptedModel Start()
    {
        for (var port = 54_400; port < 54_500; port++)
        {
            var address = $"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}";
            var listener = new HttpListener();
            listener.Prefixes.Add(address + "/");

            try
            {
                listener.Start();
            }
            catch (HttpListenerException)
            {
                listener.Close();
                continue;
            }

            var model = new ScriptedModel(listener, address);
            _ = Task.Run(model.ServeAsync, CancellationToken.None);

            return model;
        }

        throw new InvalidOperationException("no loopback port between 54400 and 54499 could be bound");
    }

    /// <summary>
    /// The client's next turn, held until it is answered. It throws, with what the client said,
    /// when the client ends or asks for nothing.
    /// </summary>
    public async Task<Turn> NextTurnAsync(ClientRun client)
    {
        ArgumentNullException.ThrowIfNull(client);

        using var waiting = new CancellationTokenSource();

        var next = _turns.Reader.ReadAsync(waiting.Token).AsTask();
        var ended = client.WaitForExitAsync(TestDefaults.RealClientHang);

        if (await Task.WhenAny(next, ended) == next || next.IsCompletedSuccessfully)
        {
            return await next;
        }

        await waiting.CancelAsync();

        throw await ended
            ? new InvalidOperationException($"The client ended without the turn the arm waited for, after {_answered.ToString(CultureInfo.InvariantCulture)} answered. What it said: {await client.SaidAsync()}")
            : new TimeoutException($"The client asked for no turn within {TestDefaults.RealClientHang}, after {_answered.ToString(CultureInfo.InvariantCulture)} answered. What it said: {await client.SaidAsync()}");
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _stopping.Cancel();
        _listener.Close();
        _stopping.Dispose();
    }

    private async Task ServeAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            HttpListenerContext context;

            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception failure) when (failure is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            // Not awaited: a turn stays open until the test answers it, and the client may ask
            // something else meanwhile.
            _ = AnswerAsync(context);
        }
    }

    private async Task AnswerAsync(HttpListenerContext context)
    {
        try
        {
            using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);

            var body = await reader.ReadToEndAsync(_stopping.Token);
            var path = context.Request.Url?.AbsolutePath ?? string.Empty;

            if (path.EndsWith("/count_tokens", StringComparison.Ordinal))
            {
                await WriteAsync(context.Response, "application/json", "{\"input_tokens\":100}");
                return;
            }

            if (!path.EndsWith("/v1/messages", StringComparison.Ordinal))
            {
                await WriteAsync(context.Response, "application/json", "{}");
                return;
            }

            var turn = new Turn(this, context.Response, JsonNode.Parse(body)?.AsObject() ?? []);

            if (!turn.Tools.Any(tool => tool.StartsWith(ToolPrefix, StringComparison.Ordinal)))
            {
                await turn.SayAsync("ok");
                return;
            }

            await _turns.Writer.WriteAsync(turn, _stopping.Token);
        }
        catch (Exception failure) when (failure is HttpListenerException or ObjectDisposedException or IOException or OperationCanceledException or JsonException)
        {
            // The client or the test went away with the request open, which one test does on purpose.
        }
    }

    private static async Task WriteAsync(HttpListenerResponse response, string type, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);

        response.ContentType = type;
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes);
        response.Close();
    }

    /// <summary>One turn of the client, open until it is answered.</summary>
    internal sealed class Turn(ScriptedModel model, HttpListenerResponse response, JsonObject request)
    {
        /// <summary>The names of the tools the client offered.</summary>
        public IReadOnlyList<string> Tools =>
            [.. (request["tools"]?.AsArray() ?? []).Select(tool => (string?)tool?["name"] ?? string.Empty)];

        /// <summary>The text of the last tool result in the conversation, or empty before the first call.</summary>
        public string LastToolResult
        {
            get
            {
                var last = (request["messages"]?.AsArray() ?? [])
                    .SelectMany(message => message?["content"] is JsonArray content ? content : [])
                    .LastOrDefault(block => (string?)block?["type"] is "tool_result");

                return last?["content"] switch
                {
                    JsonArray blocks => string.Concat(blocks.Select(block => (string?)block?["text"] ?? string.Empty)),
                    JsonValue text => (string?)text ?? string.Empty,
                    _ => string.Empty,
                };
            }
        }

        /// <summary>Answers the turn with a call of a tool, by the name BrowserAI gives it.</summary>
        public Task CallAsync(string tool, JsonObject arguments) => AnswerAsync(
            new JsonObject { ["type"] = "tool_use", ["id"] = $"toolu_{Guid.NewGuid():N}", ["name"] = ToolPrefix + tool, ["input"] = new JsonObject() },
            new JsonObject { ["type"] = "input_json_delta", ["partial_json"] = arguments.ToJsonString() },
            "tool_use");

        /// <summary>Answers the turn with a sentence, which ends a headless run.</summary>
        public Task SayAsync(string text) => AnswerAsync(
            new JsonObject { ["type"] = "text", ["text"] = string.Empty },
            new JsonObject { ["type"] = "text_delta", ["text"] = text },
            "end_turn");

        /// <summary>Writes one answer as the event stream the client reads. The block is empty and the delta fills it.</summary>
        private async Task AnswerAsync(JsonObject block, JsonObject delta, string reason)
        {
            JsonObject[] events =
            [
                new()
                {
                    ["type"] = "message_start",
                    ["message"] = new JsonObject
                    {
                        ["id"] = $"msg_{Guid.NewGuid():N}",
                        ["type"] = "message",
                        ["role"] = "assistant",
                        ["model"] = (string?)request["model"] ?? "a scripted model",
                        ["content"] = new JsonArray(),
                        ["stop_reason"] = null,
                        ["stop_sequence"] = null,
                        ["usage"] = new JsonObject { ["input_tokens"] = 10, ["output_tokens"] = 1 },
                    },
                },
                new() { ["type"] = "content_block_start", ["index"] = 0, ["content_block"] = block },
                new() { ["type"] = "content_block_delta", ["index"] = 0, ["delta"] = delta },
                new() { ["type"] = "content_block_stop", ["index"] = 0 },
                new()
                {
                    ["type"] = "message_delta",
                    ["delta"] = new JsonObject { ["stop_reason"] = reason, ["stop_sequence"] = null },
                    ["usage"] = new JsonObject { ["output_tokens"] = 20 },
                },
                new() { ["type"] = "message_stop" },
            ];

            await WriteAsync(
                response,
                "text/event-stream",
                string.Concat(events.Select(one => $"event: {(string?)one["type"]}\ndata: {one.ToJsonString()}\n\n")));

            _ = Interlocked.Increment(ref model._answered);
        }
    }
}
