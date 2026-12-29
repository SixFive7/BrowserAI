// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// One page on a loopback port, sent with <c>Cache-Control: no-store</c>. The port refuses every
/// connection once the site is stopped.
/// </summary>
/// <remarks>
/// A test of a resumed Firefox session uses it for a page that can neither be loaded nor come back
/// from the browser's cache. It is a socket and not <see cref="LoopbackSite"/>'s
/// <see cref="HttpListener"/>, whose port belongs to Windows' HTTP service, so that whether a
/// closed site refuses a connection would not be this process's to say.
/// </remarks>
internal sealed class NoStoreSite : IAsyncDisposable
{
    public const string Title = "no-store page";

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _serving;
    private int _requests;
    private int _stopped;
    private int _disposed;

    private NoStoreSite(TcpListener listener)
    {
        _listener = listener;

        // Read while the listener is bound. Once it stops, its endpoint says port 0.
        Url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture)}/no-store";
        _serving = ServeAsync();
    }

    /// <summary>The page's address, which stays the same after the site is stopped.</summary>
    public string Url { get; }

    public int Requests => Volatile.Read(ref _requests);

    public static NoStoreSite Start()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        return new NoStoreSite(listener);
    }

    /// <summary>
    /// Stops the site. From then on the port refuses every connection. A second call does nothing.
    /// </summary>
    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _stopped, 1) is not 0)
        {
            return;
        }

        await _stopping.CancelAsync();
        _listener.Stop();

        try
        {
            await _serving.WaitAsync(TestDefaults.InProcessHang);
        }
        catch (Exception failure) when (failure is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // The stop is how the loop ends.
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await StopAsync();

        if (Interlocked.Exchange(ref _disposed, 1) is 0)
        {
            _listener.Dispose();
            _stopping.Dispose();
        }
    }

    private async Task ServeAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            TcpClient client;

            try
            {
                client = await _listener.AcceptTcpClientAsync(_stopping.Token);
            }
            catch (Exception failure) when (failure is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            _ = AnswerAsync(client);
        }
    }

    private async Task AnswerAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var buffer = new byte[8192];
                var read = 0;

                // The request, up to the empty line that ends its headers.
                while (read < buffer.Length)
                {
                    var got = await stream.ReadAsync(buffer.AsMemory(read), _stopping.Token);

                    if (got is 0)
                    {
                        return;
                    }

                    read += got;

                    if (buffer.AsSpan(0, read).IndexOf("\r\n\r\n"u8) >= 0)
                    {
                        break;
                    }
                }

                _ = Interlocked.Increment(ref _requests);

                var body = Encoding.UTF8.GetBytes($"<!doctype html><title>{Title}</title><h1>{Title}</h1>");
                var head = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\n"
                    + "Content-Type: text/html; charset=utf-8\r\n"
                    + "Cache-Control: no-store\r\n"
                    + $"Content-Length: {body.Length.ToString(CultureInfo.InvariantCulture)}\r\n"
                    + "Connection: close\r\n\r\n");

                await stream.WriteAsync(head, _stopping.Token);
                await stream.WriteAsync(body, _stopping.Token);
            }
            catch (Exception failure) when (failure is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
            {
                // The browser hung up, or the site is stopping.
            }
        }
    }
}
