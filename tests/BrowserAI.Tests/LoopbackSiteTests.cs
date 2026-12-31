// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Net;
using System.Net.Sockets;
using System.Text;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The site that the browser tests get their pages from: one request that goes wrong does not end the serving
/// of the next one, and a fault of the site itself reaches the test.
/// </summary>
/// <remarks>
/// Without this a browser that was killed at the wrong moment, which several tests do on purpose, leaves the next
/// one waiting for a page until its own time limit, and nothing says why.
/// </remarks>
internal sealed class LoopbackSiteTests
{
    /// <summary>
    /// The client takes the first byte of a long page and cuts the connection. The page is longer than what the
    /// two ends of the connection hold, so the site is in the middle of its answer then.
    /// </summary>
    [Test]
    public async Task ABrowserThatGoesAwayDuringAnAnswerDoesNotEndTheServingOfTheNext()
    {
        using var site = LoopbackSite.Start(new Dictionary<string, string>(StringComparer.Ordinal) { ["long"] = new string('x', 4 * 1024 * 1024) });
        using var http = new HttpClient { Timeout = TestDefaults.InProcessHang };

        await LeaveInTheMiddleOfAsync(new Uri(site.Url("long")));

        await Assert.That(await http.GetStringAsync(new Uri(site.Url("next")))).IsEqualTo("<!doctype html><title>next</title><h1>next</h1>");
        await Assert.That(string.Join(", ", site.Requests.Select(static request => request.Name))).IsEqualTo("long, next");
    }

    /// <summary>A page without a text is a mistake of the test that made the site, which the site cannot answer.</summary>
    [Test]
    public async Task AFaultOfTheSiteItselfIsToldAndTheNextRequestIsAnsweredAllTheSame()
    {
        // Disposed again at the end of the test, which tells nothing: the fault is told once.
        using var site = LoopbackSite.Start(new Dictionary<string, string>(StringComparer.Ordinal) { ["broken"] = null! });
        using var http = new HttpClient { Timeout = TestDefaults.InProcessHang };

        _ = await Assert.That(async () => await http.GetStringAsync(new Uri(site.Url("broken")))).Throws<HttpRequestException>();

        await Assert.That(await http.GetStringAsync(new Uri(site.Url("next")))).IsEqualTo("<!doctype html><title>next</title><h1>next</h1>");

        var told = Assert.Throws<InvalidOperationException>(site.Dispose);

        await Assert.That(told!.Message).StartsWith("The loopback site could not answer a request, by a fault of its own: ");
        await Assert.That(told.InnerException is ArgumentNullException).IsTrue().Because($"the fault is {told.InnerException}");
    }

    private static async Task LeaveInTheMiddleOfAsync(Uri page)
    {
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);
        using var socket = await LoopbackSocket.ConnectAsync(IPAddress.Loopback, page.Port, hang.Token);

        // A small buffer, so that the answer is still being written when the connection ends. With no time to linger, that
        // end is a reset, as when a browser's process is killed.
        socket.ReceiveBufferSize = 4096;
        socket.LingerState = new LingerOption(enable: true, seconds: 0);

        await using var stream = new NetworkStream(socket);

        await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET {page.AbsolutePath} HTTP/1.1\r\nHost: {page.Authority}\r\n\r\n"), hang.Token);
        await stream.ReadExactlyAsync(new byte[1], hang.Token);
    }
}
