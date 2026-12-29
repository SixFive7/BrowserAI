// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace BrowserAI.Tests.Harness;

/// <summary>One answer read off a raw socket.</summary>
/// <param name="Status">The status code, or zero when no status line came back.</param>
/// <param name="Headers">Every header, in order, names as sent.</param>
/// <param name="Body">The body as UTF-8, without chunk sizes.</param>
/// <param name="Raw">Everything read, for a failure message.</param>
internal sealed record RawHttpAnswer(int Status, IReadOnlyList<KeyValuePair<string, string>> Headers, string Body, string Raw)
{
    /// <summary>Every value of one header, compared without case.</summary>
    public IReadOnlyList<string> Values(string name) =>
        [.. Headers.Where(header => string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase)).Select(header => header.Value)];

    /// <summary>The header's value, or <see langword="null"/> when it is absent or there more than once.</summary>
    public string? Header(string name) => Values(name) is [var only] ? only : null;
}

/// <summary>
/// An HTTP client that is nothing but a socket. The page's gate has to refuse requests that
/// <see cref="HttpClient"/> never sends: two <c>Host</c> headers, a wrong or missing one, a
/// target with dot segments, bytes that are not HTTP.
/// </summary>
internal static class RawHttp
{
    /// <summary>
    /// Opens a page's address as a browser does. An address with the token is answered with a
    /// cookie and a redirect to the address without it, and this follows that answer. Any other
    /// first answer is returned as it is.
    /// </summary>
    public static async Task<RawHttpAnswer> OpenPageAsync(string address)
    {
        var uri = new Uri(address);
        var host = $"Host: 127.0.0.1:{uri.Port}";
        var first = await SendAsync(uri.Port, Get(uri.Port, uri.PathAndQuery, host, "Sec-Fetch-Site: none"));

        if (first.Status is not 303 || first.Header("Location") is not { } location || first.Header("Set-Cookie") is not { } cookie)
        {
            return first;
        }

        return await SendAsync(uri.Port, Get(uri.Port, location, host, "Sec-Fetch-Site: none", "Cookie: " + cookie.Split(';')[0]));
    }

    /// <summary>Sends one request, exactly as written, and reads its answer.</summary>
    public static Task<RawHttpAnswer> SendAsync(int port, string request) =>
        SendAsync(IPAddress.Loopback, port, Encoding.ASCII.GetBytes(request));

    /// <summary>Sends raw bytes and reads the answer.</summary>
    public static async Task<RawHttpAnswer> SendAsync(IPAddress address, int port, byte[] request)
    {
        ArgumentNullException.ThrowIfNull(request);

        using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        using var bound = new CancellationTokenSource(TestDefaults.InProcessHang);

        await socket.ConnectAsync(address, port, bound.Token);
        _ = await socket.SendAsync(request, SocketFlags.None, bound.Token);

        var received = new List<byte>();
        var buffer = new byte[16 * 1024];

        while (true)
        {
            int read;

            try
            {
                read = await socket.ReceiveAsync(buffer, SocketFlags.None, bound.Token);
            }
            catch (SocketException)
            {
                break;
            }

            if (read is 0)
            {
                break;
            }

            received.AddRange(buffer.AsSpan(0, read));

            if (Complete(received))
            {
                break;
            }
        }

        return Parse([.. received]);
    }

    /// <summary>A GET with the headers given, <c>Host</c> included when it is wanted.</summary>
    public static string Get(int port, string target, params string[] headers) =>
        $"GET {target} HTTP/1.1\r\n{string.Concat(headers.Select(header => header + "\r\n"))}Connection: close\r\n\r\n";

    /// <summary>A POST with a body and the headers given. The length is added.</summary>
    public static string Post(string target, string body, params string[] headers) =>
        $"POST {target} HTTP/1.1\r\n{string.Concat(headers.Select(header => header + "\r\n"))}Content-Length: {Encoding.UTF8.GetByteCount(body).ToString(CultureInfo.InvariantCulture)}\r\nConnection: close\r\n\r\n{body}";

    /// <summary>The head of a POST that declares a body of this length and sends none of it.</summary>
    /// <remarks>
    /// For a body the server refuses on its declared length. When the body is sent too, the
    /// server closes with bytes of it unread, Windows answers with a reset, and a reset throws
    /// away the answer this client has not read yet.
    /// </remarks>
    public static string PostDeclaring(string target, int length, params string[] headers) =>
        $"POST {target} HTTP/1.1\r\n{string.Concat(headers.Select(header => header + "\r\n"))}Content-Length: {length.ToString(CultureInfo.InvariantCulture)}\r\nConnection: close\r\n\r\n";

    /// <summary>Whether a whole answer has arrived: its head and as much body as it declared.</summary>
    private static bool Complete(List<byte> received)
    {
        var text = Encoding.ASCII.GetString([.. received]);
        var end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);

        if (end < 0)
        {
            return false;
        }

        foreach (var line in text[..end].Split("\r\n"))
        {
            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(line["Content-Length:".Length..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var length))
            {
                return received.Count >= end + 4 + length;
            }
        }

        // No length declared: the answer ends when the server closes.
        return false;
    }

    private static RawHttpAnswer Parse(byte[] received)
    {
        var raw = Encoding.UTF8.GetString(received);
        var end = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);

        if (end < 0)
        {
            return new RawHttpAnswer(0, [], string.Empty, raw);
        }

        var lines = raw[..end].Split("\r\n");
        var status = lines[0].Split(' ') is [_, var code, ..] && int.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0;

        var headers = lines.Skip(1)
            .Select(line => line.Split(':', 2))
            .Where(parts => parts.Length is 2)
            .Select(parts => new KeyValuePair<string, string>(parts[0], parts[1].Trim()))
            .ToList();

        var chunked = headers.Any(header => header.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) && header.Value.Equals("chunked", StringComparison.OrdinalIgnoreCase));

        return new RawHttpAnswer(status, headers, chunked ? Joined(received.AsSpan(received.AsSpan().IndexOf("\r\n\r\n"u8) + 4)) : raw[(end + 4)..], raw);
    }

    /// <summary>The chunks of a body as one text, as far as they arrived.</summary>
    private static string Joined(ReadOnlySpan<byte> chunks)
    {
        var body = new List<byte>();

        while (chunks.IndexOf("\r\n"u8) is var line and >= 0
            && int.TryParse(Encoding.ASCII.GetString(chunks[..line]), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var size)
            && size > 0)
        {
            chunks = chunks[(line + 2)..];
            body.AddRange(chunks[..Math.Min(size, chunks.Length)]);
            chunks = chunks[Math.Min(size + 2, chunks.Length)..];
        }

        return Encoding.UTF8.GetString([.. body]);
    }
}
