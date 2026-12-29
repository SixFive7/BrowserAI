// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.App.Page;
using BrowserAI.Tests.Harness;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// A page route that throws: its own request is answered with an empty 500, and the listener goes on
/// serving.
/// </summary>
internal sealed class PageRouteFailureTests
{
    /// <summary>The route that throws once it has begun its answer.</summary>
    private const string Broken = "broken";

    /// <summary>What it throws with, which has to be the failure in the log.</summary>
    private const string Said = "this route breaks on purpose";

    /// <summary>A header the broken route sets before it throws.</summary>
    private const string HalfDone = "X-Half-Done";

    /// <summary>
    /// The browser gets a 500 with nothing of the answer the route had begun, the log has the failure, and
    /// the next request is served.
    /// </summary>
    /// <remarks>
    /// The log line is asserted as well, because Kestrel answers an exception that escapes from the
    /// listener with a 500 of its own.
    /// </remarks>
    [Test]
    public async Task ARouteThatThrowsIsAnsweredWithAnEmpty500AndTheNextRequestIsServed()
    {
        using var logs = new CapturingLoggerProvider();
        await using var listener = await PageListener.StartAsync(new BreakingRoutes(), TimeProvider.System, logs.CreateLogger("the page listener"));

        var port = listener.Gate.Port;
        var host = $"Host: 127.0.0.1:{port}";
        var cookie = $"Cookie: browserai-{port}={listener.Gate.Token}";

        var broken = await RawHttp.SendAsync(port, RawHttp.Get(port, $"/{listener.Gate.Name}/{Broken}", host, cookie));

        await Assert.That(broken.Status).IsEqualTo(500).Because(broken.Raw);
        await Assert.That(broken.Body).IsEmpty();
        await Assert.That(broken.Values(HalfDone)).IsEmpty();

        var logged = logs.Records.Where(static record => record.Message.Contains("A page route threw", StringComparison.Ordinal)).ToList();

        await Assert.That(logged.Count).IsEqualTo(1);
        await Assert.That(logged[0].Level).IsEqualTo(LogLevel.Warning);
        await Assert.That(logged[0].Exception?.Message).IsEqualTo(Said);

        var next = await RawHttp.SendAsync(port, RawHttp.Get(port, $"/{listener.Gate.Name}/", host, cookie));

        await Assert.That(next.Status).IsEqualTo(200).Because(next.Raw);
        await Assert.That(next.Body).IsEqualTo(BreakingRoutes.Page);
    }

    /// <summary>One page that is served, and one route that throws halfway its answer.</summary>
    private sealed class BreakingRoutes : IPageRoutes
    {
        public const string Page = "the page";

        /// <inheritdoc />
        public bool IsPage(string route) => route.Length is 0;

        /// <inheritdoc />
        public async Task<bool> ServeAsync(HttpContext context, string route, string query)
        {
            var body = Encoding.UTF8.GetBytes(Page);

            context.Response.ContentType = "text/plain";
            context.Response.ContentLength = body.Length;

            if (string.Equals(route, Broken, StringComparison.Ordinal))
            {
                context.Response.Headers[HalfDone] = "yes";

                throw new InvalidOperationException(Said);
            }

            await context.Response.Body.WriteAsync(body);
            return true;
        }
    }
}
