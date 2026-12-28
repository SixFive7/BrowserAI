// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace BrowserAI.Tests.Harness;

/// <summary>One event read off a stream.</summary>
/// <param name="Name">The event's name.</param>
/// <param name="Data">The event's data, as sent.</param>
internal sealed record RawEvent(string Name, string Data)
{
    /// <summary>One string member of the data's JSON object.</summary>
    /// <param name="member">The member's name.</param>
    /// <returns>Its value.</returns>
    public string Member(string member)
    {
        using var document = JsonDocument.Parse(Data);
        return document.RootElement.GetProperty(member).GetString() ?? string.Empty;
    }
}

/// <summary>
/// A tab's event stream as a socket sees it: the request a page's <c>WebSocket</c> makes, and
/// the events read off it one message at a time.
/// </summary>
/// <remarks>
/// <para>
/// <b>Closing it is a tab closing</b>: the socket goes, and the listener sees the
/// stream end, which is the whole of how the coordinator learns a tab has left.
/// </para>
/// <para>
/// <b>The request is written by hand and its answer read by hand</b>, so an arm can be refused
/// and read the refusal; .NET's own WebSocket takes over at the first byte after the answer's
/// head. Every read is bounded by <see cref="TestDefaults.InProcessHang"/>, a hang detector.
/// </para>
/// </remarks>
internal sealed class RawEventStream : IDisposable
{
    private readonly Socket _socket;
    private readonly byte[] _buffer = new byte[16 * 1024];
    private WebSocket? _webSocket;
    private bool _ended;

    private RawEventStream(Socket socket) => _socket = socket;

    /// <summary>The status line's code: 101 for a stream that is open.</summary>
    public int Status { get; private set; }

    /// <summary>What BrowserAI closed the stream with, or <see langword="null"/> while it is open and where the connection just went.</summary>
    public WebSocketCloseStatus? Farewell => _webSocket?.CloseStatus;

    /// <summary>The headers a browser's WebSocket sends beside its <c>Host</c> and its <c>Origin</c>, for an arm that writes the request itself.</summary>
    public static IReadOnlyList<string> UpgradeHeaders { get; } =
    [
        "Upgrade: websocket",
        "Connection: Upgrade",
        "Sec-WebSocket-Version: 13",
        "Sec-WebSocket-Key: " + Convert.ToBase64String(Encoding.ASCII.GetBytes("BrowserAI's test")),
    ];

    /// <summary>Opens a tab's stream.</summary>
    /// <param name="port">The listener's port.</param>
    /// <param name="token">The listener's token.</param>
    /// <param name="tab">The tab's number.</param>
    /// <param name="page">Which page: <c>status</c>, <c>sessions</c> or another page's name.</param>
    /// <param name="extra">More of the query, such as <c>id=...</c> for a session's page, or <see langword="null"/>.</param>
    /// <returns>The open stream, its head read.</returns>
    public static Task<RawEventStream> OpenAsync(int port, string token, int tab, string page = "status", string? extra = null) =>
        OpenAsync(port, token, tab, page, extra, throughTheCookie: false);

    /// <summary>
    /// Opens a tab's event stream at the address with no token, the way a page opened through
    /// the cookie does (74 a, 2026-10-12).
    /// </summary>
    /// <param name="port">The listener's port.</param>
    /// <param name="token">The token the cookie carries.</param>
    /// <param name="tab">The tab number.</param>
    /// <param name="page">Which page the stream is for.</param>
    /// <returns>The stream, its status read.</returns>
    public static Task<RawEventStream> OpenThroughTheCookieAsync(int port, string token, int tab, string page = "status") =>
        OpenAsync(port, token, tab, page, extra: null, throughTheCookie: true);

    private static async Task<RawEventStream> OpenAsync(int port, string token, int tab, string page, string? extra, bool throughTheCookie)
    {
        RawEventStream? stream = null;

        try
        {
            stream = new RawEventStream(new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp));

            using var bound = new CancellationTokenSource(TestDefaults.InProcessHang);

            await stream._socket.ConnectAsync(IPAddress.Loopback, port, bound.Token);

            var more = extra is null ? string.Empty : "&" + extra;
            var target = throughTheCookie ? "/events" : $"/{token}/events";

            List<string> headers =
            [
                $"Host: 127.0.0.1:{port}",
                $"Origin: http://127.0.0.1:{port}",
                "Sec-Fetch-Site: same-origin",
                .. UpgradeHeaders,
            ];

            if (throughTheCookie)
            {
                headers.Add($"Cookie: browserai-{port}={token}");
            }

            var request = $"GET {target}?tab={tab}&page={page}{more} HTTP/1.1\r\n{string.Concat(headers.Select(header => header + "\r\n"))}\r\n";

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

            // Handed to the caller; nothing here disposes it now.
            stream = null;

            return opened;
        }
        finally
        {
            stream?.Dispose();
        }
    }

    /// <summary>The next event, or <see langword="null"/> when the stream ended first.</summary>
    /// <returns>The event.</returns>
    public async Task<RawEvent?> NextAsync()
    {
        if (_ended || _webSocket is not { } socket)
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
                    _ended = true;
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
            // The connection went with no word.
            _ended = true;
            return null;
        }
        catch (OperationCanceledException)
        {
            // A hang detector that ran out leaves the stream not ended, so the arm fails on
            // its own assertion with its own message and not on a cancellation.
            return null;
        }

        using var document = JsonDocument.Parse((byte[])[.. message]);

        return new RawEvent(document.RootElement.GetProperty("event").GetString()!, document.RootElement.GetProperty("data").GetRawText());
    }

    /// <summary>Reads events until one of the name arrives, or the stream ends.</summary>
    /// <param name="name">The event's name.</param>
    /// <returns>The event, or <see langword="null"/> when the stream ended first.</returns>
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

    /// <summary>Reads until the stream ends.</summary>
    /// <returns>Whether it ended inside the hang detector.</returns>
    public async Task<bool> EndAsync()
    {
        while (await NextAsync() is not null)
        {
        }

        return _ended;
    }

    /// <summary>Closes the stream, the way a tab closing does.</summary>
    public void Dispose()
    {
        _webSocket?.Dispose();
        _socket.Dispose();
    }

    /// <summary>Reads the answer's head and not one byte more, since what follows it is the WebSocket's.</summary>
    /// <returns>The head, or an empty string when the connection ended first.</returns>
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
