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
/// The model behind a real Claude Code, played by the arm: a loopback endpoint that hands
/// each of the client's turns to the arm and answers it with the tool call or the sentence
/// the arm gives it.
/// </summary>
/// <remarks>
/// <para>
/// <b>A turn is held until the arm answers it</b>, which is what the rig's
/// <c>apistub.js</c> cannot do: that one reads its whole script before the client starts,
/// so an arm cannot act while a turn is open. An arm whose subject is a client that is
/// killed in the middle of its work kills it while it holds the turn, and no length of
/// time decides whether the client was still working.
/// </para>
/// <para>
/// <b>Only a request that offers BrowserAI's tools is a turn.</b> Whatever else the client
/// asks its model is answered with one word, so a side request of a later client cannot
/// take the place of a turn and shift every answer after it by one.
/// </para>
/// <para>
/// <b>Added 2026-12-26</b> for the arm that takes an installed BrowserAI through the real
/// clients one after the other.
/// </para>
/// </remarks>
internal sealed class ScriptedModel : IDisposable
{
    /// <summary>What the name of each of BrowserAI's tools begins with in Claude Code.</summary>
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

    /// <summary>The address the client is given as its API's.</summary>
    public string Address { get; }

    /// <summary>Binds a loopback port and starts answering.</summary>
    /// <returns>The running model.</returns>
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

    /// <summary>The client's next turn, or a failure that quotes the client when it ends without one.</summary>
    /// <param name="client">The client whose turn it is.</param>
    /// <returns>The turn, held until it is answered.</returns>
    /// <exception cref="InvalidOperationException">The client ended without asking for another turn.</exception>
    /// <exception cref="TimeoutException">It did neither within the suite's hang detector for a real client.</exception>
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

            // Its own task: a turn stays open until the arm answers it, and the client may
            // ask something else in the meantime.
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
            // The client or the arm went away with the request open. A client that is
            // killed in the middle of a turn is what one arm does on purpose.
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
    /// <param name="model">The model it came to.</param>
    /// <param name="response">Where its answer goes.</param>
    /// <param name="request">What the client sent.</param>
    internal sealed class Turn(ScriptedModel model, HttpListenerResponse response, JsonObject request)
    {
        /// <summary>The names of the tools the client offered.</summary>
        public IReadOnlyList<string> Tools =>
            [.. (request["tools"]?.AsArray() ?? []).Select(tool => (string?)tool?["name"] ?? string.Empty)];

        /// <summary>
        /// The text of the last tool result in the conversation, which is what the model was
        /// told its last call did; empty before the first call.
        /// </summary>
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

        /// <summary>Answers the turn with a call of one of BrowserAI's tools.</summary>
        /// <param name="tool">The tool, by the name BrowserAI gives it.</param>
        /// <param name="arguments">Its arguments.</param>
        /// <returns>A task that ends once the answer has gone out.</returns>
        public Task CallAsync(string tool, JsonObject arguments) => AnswerAsync(
            new JsonObject { ["type"] = "tool_use", ["id"] = $"toolu_{Guid.NewGuid():N}", ["name"] = ToolPrefix + tool, ["input"] = new JsonObject() },
            new JsonObject { ["type"] = "input_json_delta", ["partial_json"] = arguments.ToJsonString() },
            "tool_use");

        /// <summary>Answers the turn with a sentence, which ends a headless run.</summary>
        /// <param name="text">The sentence.</param>
        /// <returns>A task that ends once the answer has gone out.</returns>
        public Task SayAsync(string text) => AnswerAsync(
            new JsonObject { ["type"] = "text", ["text"] = string.Empty },
            new JsonObject { ["type"] = "text_delta", ["text"] = text },
            "end_turn");

        /// <summary>Writes one answer as the event stream the client reads.</summary>
        /// <param name="block">The one content block, empty.</param>
        /// <param name="delta">What fills it.</param>
        /// <param name="reason">Why the answer ends.</param>
        /// <returns>A task that ends once the answer has gone out.</returns>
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
