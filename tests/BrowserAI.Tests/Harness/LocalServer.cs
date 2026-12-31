// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A server on this PC that answers each request as a test says and keeps what it was asked: a proxy, or a site.
/// </summary>
internal sealed class LocalServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly Func<string, Stream, CancellationToken, Task> _answer;
    private readonly CancellationTokenSource _stopping = new();
    private readonly ConcurrentQueue<string> _asked = new();
    private readonly Task _serving;

    private LocalServer(TcpListener listener, Func<string, Stream, CancellationToken, Task> answer)
    {
        _listener = listener;
        _answer = answer;
        Address = new Uri($"http://{listener.LocalEndpoint}");
        _serving = ServeAsync();
    }

    public Uri Address { get; }

    /// <summary>The first line of every request.</summary>
    public IReadOnlyCollection<string> Asked => _asked;

    /// <summary>Starts a server that gives every request the same answer.</summary>
    public static LocalServer Answering(byte[] answer) =>
        Start(async (_, stream, stopping) => await stream.WriteAsync(answer, stopping));

    /// <summary>Starts a server.</summary>
    /// <param name="answer">Answers one request: its first line, and the connection it came through.</param>
    public static LocalServer Start(Func<string, Stream, CancellationToken, Task> answer)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        return new LocalServer(listener, answer);
    }

    /// <summary>Reads a request up to its empty line, and gives its first line, or an empty text when the other side hung up.</summary>
    public static async Task<string> RequestLineAsync(Stream stream, CancellationToken stopping)
    {
        var buffer = new byte[8_192];
        var request = new StringBuilder();

        while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
        {
            var read = await stream.ReadAsync(buffer, stopping);

            if (read is 0)
            {
                return string.Empty;
            }

            _ = request.Append(Encoding.ASCII.GetString(buffer, 0, read));
        }

        return request.ToString().Split("\r\n")[0];
    }

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync();

        try
        {
            await _serving.WaitAsync(TestDefaults.InProcessHang);
        }
        catch (Exception failure) when (failure is OperationCanceledException or SocketException)
        {
            // The stop is how the loop ends.
        }
        finally
        {
            // After the loop, which would otherwise ask a listener that has stopped for the next client.
            _listener.Stop();
            _stopping.Dispose();
        }
    }

    private async Task ServeAsync()
    {
        while (true)
        {
            using var client = await _listener.AcceptTcpClientAsync(_stopping.Token);

            try
            {
                var stream = client.GetStream();

                if (await RequestLineAsync(stream, _stopping.Token) is { Length: > 0 } line)
                {
                    _asked.Enqueue(line);
                    await _answer(line, stream, _stopping.Token);
                }
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or System.Security.Authentication.AuthenticationException)
            {
                // The installer hung up first, which is its right, or Windows refused what the test does for its answer. The
                // installer asks again then.
            }
        }
    }
}
