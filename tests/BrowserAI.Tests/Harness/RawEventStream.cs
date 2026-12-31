// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using BrowserAI.Page;

namespace BrowserAI.Tests.Harness;

/// <summary>One event read off a stream: its name and its data as sent.</summary>
internal sealed record RawEvent(string Name, string Data)
{
    /// <summary>One string member of the data's JSON object.</summary>
    public string Member(string member)
    {
        using var document = JsonDocument.Parse(Data);
        return document.RootElement.GetProperty(member).GetString() ?? string.Empty;
    }
}

/// <summary>
/// A tab's event stream as a socket sees it. The request is written and its answer read by
/// hand, so that a test can read a refusal; .NET's WebSocket takes over after that.
/// Disposing it is what a closing tab looks like to the listener.
/// </summary>
internal sealed class RawEventStream : IDisposable
{
    private readonly Socket _socket;
    private readonly byte[] _buffer = new byte[16 * 1024];
    private WebSocket? _webSocket;

    private RawEventStream(Socket socket) => _socket = socket;

    /// <summary>The answer's status code: 101 for an open stream.</summary>
    public int Status { get; private set; }

    /// <summary>Whether the stream is over. An open one that sent nothing in time is not.</summary>
    public bool HasEnded { get; private set; }

    /// <summary>What BrowserAI closed the stream with, or <see langword="null"/> while it is open or when the connection just went.</summary>
    public WebSocketCloseStatus? Farewell => _webSocket?.CloseStatus;

    /// <summary>The headers a browser's WebSocket sends beside <c>Host</c> and <c>Origin</c>.</summary>
    public static IReadOnlyList<string> UpgradeHeaders { get; } =
    [
        "Upgrade: websocket",
        "Connection: Upgrade",
        "Sec-WebSocket-Version: 13",
        "Sec-WebSocket-Key: " + Convert.ToBase64String(Encoding.ASCII.GetBytes("BrowserAI's test")),
    ];

    /// <summary>
    /// Opens a tab's stream. <paramref name="path"/> is what the handed-out address has before its
    /// route, the token and the listener's name. <paramref name="extra"/> is more of the query, such
    /// as <c>id=...</c> for a session's page.
    /// </summary>
    public static Task<RawEventStream> OpenAsync(int port, string path, int tab, string page = "status", string? extra = null) =>
        OpenAsync(port, path, tab, page, extra, cookie: null);

    /// <summary>Opens a tab's stream at the address without the token, as a page opened through the cookie does.</summary>
    public static Task<RawEventStream> OpenThroughTheCookieAsync(PageGate gate, int tab, string page = "status") =>
        OpenAsync(gate.Port, gate.Name, tab, page, extra: null, $"{gate.CookieName}={gate.Token}");

    private static async Task<RawEventStream> OpenAsync(int port, string path, int tab, string page, string? extra, string? cookie)
    {
        RawEventStream? stream = null;

        try
        {
            using var bound = new CancellationTokenSource(TestDefaults.InProcessHang);

            stream = new RawEventStream(await LoopbackSocket.ConnectAsync(IPAddress.Loopback, port, bound.Token));

            var more = extra is null ? string.Empty : "&" + extra;

            List<string> headers =
            [
                $"Host: 127.0.0.1:{port}",
                $"Origin: http://127.0.0.1:{port}",
                "Sec-Fetch-Site: same-origin",
                .. UpgradeHeaders,
            ];

            if (cookie is not null)
            {
                headers.Add("Cookie: " + cookie);
            }

            var request = $"GET /{path}/events?tab={tab}&page={page}{more} HTTP/1.1\r\n{string.Concat(headers.Select(header => header + "\r\n"))}\r\n";

            _ = await stream._socket.SendAsync(Encoding.ASCII.GetBytes(request), SocketFlags.None, bound.Token);

            var head = await stream.ReadHeadAsync(bound.Token);

            stream.Status = head.Split(' ') is [_, var code, ..] && int.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;

            if (stream.Status is 101)
            {
                stream._webSocket = WebSocket.CreateFromStream(
                    new NetworkStream(stream._socket, ownsSocket: true),
                    new WebSocketCreationOptions { IsServer = false, KeepAliveInterval = Timeout.InfiniteTimeSpan });
            }

            var opened = stream;

            // The caller disposes it from here.
            stream = null;

            return opened;
        }
        finally
        {
            stream?.Dispose();
        }
    }

    /// <summary>The next event, or <see langword="null"/> when the stream ended or nothing came in time.</summary>
    public async Task<RawEvent?> NextAsync()
    {
        if (HasEnded || _webSocket is not { } socket)
        {
            return null;
        }

        using var bound = new CancellationTokenSource(TestDefaults.InProcessHang);
        var message = new List<byte>();

        try
        {
            while (true)
            {
                var read = await socket.ReceiveAsync(_buffer.AsMemory(), bound.Token);

                if (read.MessageType is WebSocketMessageType.Close)
                {
                    // Answered, as a browser does.
                    HasEnded = true;
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, bound.Token);
                    return null;
                }

                message.AddRange(_buffer.AsSpan(0, read.Count));

                if (read.EndOfMessage)
                {
                    break;
                }
            }
        }
        catch (WebSocketException)
        {
            // The connection went without a close.
            HasEnded = true;
            return null;
        }
        catch (OperationCanceledException)
        {
            // Not marked as ended, so the test fails on its own assertion and not on a cancellation.
            return null;
        }

        using var document = JsonDocument.Parse((byte[])[.. message]);

        return new RawEvent(document.RootElement.GetProperty("event").GetString()!, document.RootElement.GetProperty("data").GetRawText());
    }

    /// <summary>Reads until an event of this name arrives, or <see langword="null"/> when the stream ends first.</summary>
    public async Task<RawEvent?> NextNamedAsync(string name)
    {
        while (await NextAsync() is { } @event)
        {
            if (string.Equals(@event.Name, name, StringComparison.Ordinal))
            {
                return @event;
            }
        }

        return null;
    }

    /// <summary>Reads until the stream ends, and answers whether it did in time.</summary>
    public async Task<bool> EndAsync()
    {
        while (await NextAsync() is not null)
        {
        }

        return HasEnded;
    }

    /// <summary>Closes the connection, as a closing tab does.</summary>
    public void Dispose()
    {
        _webSocket?.Dispose();
        _socket.Dispose();
    }

    /// <summary>Reads the answer's head and not one byte more, because the bytes after it are the WebSocket's.</summary>
    private async Task<string> ReadHeadAsync(CancellationToken cancellationToken)
    {
        var head = new StringBuilder();
        var one = new byte[1];

        while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            if (await _socket.ReceiveAsync(one, SocketFlags.None, cancellationToken) is 0)
            {
                return string.Empty;
            }

            _ = head.Append((char)one[0]);
        }

        return head.ToString();
    }
}
