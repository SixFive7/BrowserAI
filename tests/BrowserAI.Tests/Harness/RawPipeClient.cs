// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

/// <summary>One response, as the bytes that arrived and as a parsed envelope.</summary>
internal readonly record struct RawResponse(byte[] Frame, JsonObject Envelope)
{
    /// <summary>The response's <c>result</c>, or <see langword="null"/> for an error.</summary>
    public JsonObject? Result => Envelope["result"]?.AsObject();

    /// <summary>The response's <c>error</c>, or <see langword="null"/> for a success.</summary>
    public JsonObject? Error => Envelope["error"]?.AsObject();
}

/// <summary>
/// A hand-written JSON-RPC client over a <see cref="PipeDuplex"/>. It uses no protocol type
/// of the product or the SDK, so BrowserAI's transports are not tested with themselves. It
/// needs no process, and it keeps every frame's raw bytes, because
/// <see cref="LosslessPassthroughTests"/> compares bytes.
/// </summary>
internal sealed class RawPipeClient : IAsyncDisposable
{
    private readonly FrameChannel _channel;

    private int _nextId;
    private int _disposed;

    public RawPipeClient(PipeDuplex link)
    {
        ArgumentNullException.ThrowIfNull(link);

        _channel = new FrameChannel(link.ClientReads, link.ClientWrites);
    }

    /// <summary>
    /// A deadline for one frame. One deadline for the client's whole life would end a long
    /// conversation that is healthy.
    /// </summary>
    private static CancellationTokenSource OneFrame() => new(TestDefaults.InProcessHang);

    /// <summary>Reads one frame, or <see langword="null"/> when the peer closed its end.</summary>
    private async Task<byte[]?> ReadOneAsync(string what)
    {
        using var deadline = OneFrame();

        try
        {
            return await _channel.ReadFrameAsync(deadline.Token);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"No frame arrived on this pipe in {TestDefaults.InProcessHang.TotalMinutes:F0} minutes while waiting for {what}. "
                + "That bound is a hang detector with roughly 30,000× the normal cost of this hop in it, so a busy machine cannot reach it: "
                + "the peer is in this process and has deadlocked, or a write was dropped.");
        }
    }

    /// <summary>Writes one frame.</summary>
    private async Task WriteOneAsync(string frame, string what)
    {
        using var deadline = OneFrame();

        try
        {
            await _channel.WriteFrameAsync(frame, deadline.Token);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"This pipe would not accept the frame for {what} in {TestDefaults.InProcessHang.TotalMinutes:F0} minutes. Nothing is draining the client's end.");
        }
    }

    /// <summary>Every frame this client received, exactly as it arrived.</summary>
    public IReadOnlyList<byte[]> FramesReceived
    {
        get
        {
            lock (_channel.Received)
            {
                return [.. _channel.Received];
            }
        }
    }

    /// <summary>
    /// Performs the <c>initialize</c> handshake. <paramref name="clientName"/> is for a test
    /// about what the server says to one particular client.
    /// </summary>
    public async Task<JsonObject> InitializeAsync(string protocolVersion, string? clientName = null)
    {
        var result = await RoundTripAsync("initialize", new JsonObject
        {
            ["protocolVersion"] = protocolVersion,
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = clientName ?? "BrowserAI.RawPipeClient", ["version"] = "1" },
        });

        await NotifyAsync("notifications/initialized");
        return result;
    }

    /// <summary>Sends a request and returns its <c>result</c>. An error is thrown.</summary>
    public async Task<JsonObject> RoundTripAsync(string method, JsonNode? parameters = null)
    {
        var response = await SendAsync(method, parameters);

        if (response.Error is { } error)
        {
            throw new InvalidOperationException($"'{method}' returned a JSON-RPC error: {error.ToJsonString()}");
        }

        return response.Result
            ?? throw new InvalidOperationException($"'{method}' returned neither a result nor an error: {response.Envelope.ToJsonString()}");
    }

    /// <summary>
    /// Sends a request and returns the whole response, an error included. A tool call that answers
    /// <c>still_running</c>, as any call can on a busy PC, is followed to its own result; a test
    /// about that answer uses <see cref="BeginAsync"/> and <see cref="AwaitAsync"/>.
    /// </summary>
    public async Task<RawResponse> SendAsync(string method, JsonNode? parameters = null)
    {
        var response = await AwaitAsync(await BeginAsync(method, parameters), method);
        var began = Stopwatch.StartNew();

        while (method is "tools/call" && StillRunning.Under(response.Envelope) is { } call)
        {
            if (began.Elapsed > TestDefaults.BrowserHang)
            {
                throw new TimeoutException($"'{method}' still ran {TestDefaults.BrowserHang.TotalMinutes:F0} minutes after its first answer: {response.Envelope.ToJsonString()}");
            }

            var wait = new JsonObject
            {
                ["name"] = SessionToolSurface.WaitForResult,
                ["arguments"] = new JsonObject { [SessionToolSurface.CallParameter] = call },
            };

            response = await AwaitAsync(await BeginAsync(method, wait), method);
        }

        return response;
    }

    /// <summary>
    /// Sends a request and returns its id without waiting for the answer. A test of cancellation
    /// needs it, because a cancelled call is never answered.
    /// </summary>
    public async Task<int> BeginAsync(string method, JsonNode? parameters = null)
    {
        var id = Interlocked.Increment(ref _nextId);

        var request = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
        };

        if (parameters is not null)
        {
            request["params"] = parameters;
        }

        await WriteOneAsync(request.ToJsonString(), $"the '{method}' request (id {id})");
        return id;
    }

    /// <summary>
    /// Writes every request before it reads any answer, so that all of them are outstanding at
    /// the server together, and returns the answers in the order they arrived. Overlapping
    /// <see cref="SendAsync"/> calls cannot do this: each throws the other's answer away.
    /// </summary>
    public async Task<IReadOnlyList<(int Id, JsonObject Envelope)>> RoundTripManyAsync(
        IReadOnlyList<(string Method, JsonNode? Parameters)> requests)
    {
        ArgumentNullException.ThrowIfNull(requests);

        var ids = new List<int>(requests.Count);

        foreach (var (method, parameters) in requests)
        {
            ids.Add(await BeginAsync(method, parameters));
        }

        return await AwaitManyAsync(ids);
    }

    /// <summary>
    /// Waits for the answers to several requests, in the order they arrive.
    /// <see cref="AwaitAsync"/> throws away an answer to another request that comes first.
    /// </summary>
    public async Task<IReadOnlyList<(int Id, JsonObject Envelope)>> AwaitManyAsync(IReadOnlyCollection<int> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);

        var outstanding = new HashSet<int>(ids);
        var answers = new List<(int, JsonObject)>(ids.Count);

        while (outstanding.Count is not 0)
        {
            var frame = await ReadOneAsync($"{outstanding.Count} of {ids.Count} outstanding answers")
                ?? throw new InvalidOperationException(
                    $"The peer closed its end with {outstanding.Count} of {ids.Count} answers still owed.");

            if (frame.Length is 0)
            {
                continue;
            }

            var envelope = JsonNode.Parse(FrameChannel.TextOf(frame))?.AsObject();

            if (envelope?["id"] is not { } received
                || (int?)received is not { } id
                || !outstanding.Remove(id))
            {
                // A notification, or the answer to something else.
                continue;
            }

            answers.Add((id, envelope));
        }

        return answers;
    }

    /// <summary>Waits for the answer to a request <see cref="BeginAsync"/> sent.</summary>
    public async Task<RawResponse> AwaitAsync(int id, string method = "<unnamed>")
    {
        while (true)
        {
            var frame = await ReadOneAsync($"the answer to '{method}' (id {id})")
                ?? throw new InvalidOperationException(
                    $"The peer closed its end before answering '{method}' (id {id}).");

            if (frame.Length is 0)
            {
                continue;
            }

            JsonObject envelope;

            try
            {
                envelope = JsonNode.Parse(FrameChannel.TextOf(frame))?.AsObject()
                    ?? throw new JsonException("the frame parsed as JSON null");
            }
            catch (JsonException ex)
            {
                throw new InvalidOperationException(
                    $"The peer sent a frame that is not a JSON object: {ex.Message}. Frame: {Preview(frame)}");
            }

            if (envelope["id"] is not { } received || (int?)received != id)
            {
                continue;
            }

            return new RawResponse(frame, envelope);
        }
    }

    /// <summary>
    /// Reads frames until a condition holds. A notification that comes after the last answer
    /// stays in the pipe until something reads it, so a test that looks at
    /// <see cref="FramesReceived"/> has to call this first.
    /// </summary>
    public async Task ReadUntilAsync(Func<bool> condition)
    {
        ArgumentNullException.ThrowIfNull(condition);

        while (!condition())
        {
            _ = await ReadOneAsync("the frames a caller is draining for")
                ?? throw new InvalidOperationException("The peer closed its end before the expected frames arrived.");
        }
    }

    /// <summary>Writes a literal frame, for something no encoder would produce.</summary>
    public Task SendRawAsync(string frame) => WriteOneAsync(frame, "a literal frame");

    /// <summary>Sends a notification, which has no reply.</summary>
    public async Task NotifyAsync(string method, JsonNode? parameters = null)
    {
        var notification = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = method,
        };

        if (parameters is not null)
        {
            notification["params"] = parameters;
        }

        await WriteOneAsync(notification.ToJsonString(), $"the '{method}' notification");
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return ValueTask.CompletedTask;
        }

        _channel.Dispose();
        return ValueTask.CompletedTask;
    }

    private static string Preview(byte[] frame)
    {
        var text = FrameChannel.TextOf(frame);
        return text.Length <= 400 ? text : text[..400] + "...";
    }
}
