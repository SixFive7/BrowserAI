// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Net;
using System.Net.Sockets;
using System.Text;
using BrowserAI.App.Page;
using BrowserAI.Tests.Harness;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// The page's listener and its one gate: what is admitted, what gets a bare 404, and what
/// Kestrel refuses before the gate is asked.
/// </summary>
/// <remarks>
/// The routes behind the gate are a stand-in that counts what reached it, so a test fails on the
/// gate and never on a page.
/// </remarks>
internal sealed class PageListenerTests
{
    [Test]
    public async Task TheGateAdmitsOnlyTheTokenOurHostAndOurOriginAndRefusesEachRuleOnItsOwn()
    {
        var token = PageGate.NewToken();
        var gate = new PageGate(54321, token);
        var page = $"/{token}/";

        await Assert.That(token.Length).IsEqualTo(PageGate.TokenCharacters);
        await Assert.That(PageGate.NewToken()).IsNotEqualTo(token);

        var read = new PageRequest("GET", page, ["127.0.0.1:54321"], [], [], [], null, false);
        var write = new PageRequest("POST", page + "action", ["127.0.0.1:54321"], ["http://127.0.0.1:54321"], ["same-origin"], ["application/json"], 2, false);
        var cookie = $"browserai-54321={token}";
        var plain = read with { RawTarget = "/", Cookie = [cookie] };
        var stream = plain with { RawTarget = "/events?tab=3", Origin = ["http://127.0.0.1:54321"], FetchSite = ["same-origin"], Upgrade = ["websocket"] };

        (string Shape, PageRequest Request, PageRefusal Expected)[] table =
        [
            ("the page", read, PageRefusal.None),
            ("the page opened from outside the browser", read with { FetchSite = ["none"] }, PageRefusal.None),
            ("the page with our own Origin", read with { Origin = ["http://127.0.0.1:54321"] }, PageRefusal.None),
            ("a write", write, PageRefusal.None),
            ("a write with no Sec-Fetch-Site", write with { FetchSite = [] }, PageRefusal.None),
            ("PUT", read with { Method = "PUT" }, PageRefusal.Method),
            ("HEAD", read with { Method = "HEAD" }, PageRefusal.Method),
            ("OPTIONS, a preflight", read with { Method = "OPTIONS" }, PageRefusal.Method),
            ("no Host", read with { Host = [] }, PageRefusal.Host),
            ("two Hosts", read with { Host = ["127.0.0.1:54321", "127.0.0.1:54321"] }, PageRefusal.Host),
            ("localhost", read with { Host = ["localhost:54321"] }, PageRefusal.Host),
            ("a rebound name", read with { Host = ["attacker.example:54321"] }, PageRefusal.Host),
            ("another port", read with { Host = ["127.0.0.1:54322"] }, PageRefusal.Host),
            ("no token", read with { RawTarget = "/" }, PageRefusal.Token),
            ("a wrong token of the right length", read with { RawTarget = $"/{new string('A', token.Length)}/" }, PageRefusal.Token),
            ("the token with no closing slash", read with { RawTarget = $"/{token}" }, PageRefusal.Token),
            ("the token behind a dot segment", read with { RawTarget = $"/x/../{token}/" }, PageRefusal.Token),
            ("the token percent-encoded", read with { RawTarget = "/%" + Convert.ToHexString(Encoding.ASCII.GetBytes(token[..1])) + token[1..] + "/" }, PageRefusal.Token),
            ("an absolute target", read with { RawTarget = $"http://127.0.0.1:54321/{token}/" }, PageRefusal.Token),
            ("a cross-site request", read with { FetchSite = ["cross-site"] }, PageRefusal.FetchSite),
            ("a same-site request", read with { FetchSite = ["same-site"] }, PageRefusal.FetchSite),
            ("two Sec-Fetch-Site values", read with { FetchSite = ["same-origin", "none"] }, PageRefusal.FetchSite),
            ("a read with another Origin", read with { Origin = ["https://attacker.example"] }, PageRefusal.Origin),
            ("a read with two Origins", read with { Origin = ["http://127.0.0.1:54321", "http://127.0.0.1:54321"] }, PageRefusal.Origin),
            ("a write with no Origin", write with { Origin = [] }, PageRefusal.Origin),
            ("a write with another Origin", write with { Origin = ["https://attacker.example"] }, PageRefusal.Origin),
            ("a write with the null Origin", write with { Origin = ["null"] }, PageRefusal.Origin),
            ("a write from outside the browser", write with { FetchSite = ["none"] }, PageRefusal.Origin),
            ("a form", write with { ContentType = ["application/x-www-form-urlencoded"] }, PageRefusal.ContentType),
            ("plain text", write with { ContentType = ["text/plain"] }, PageRefusal.ContentType),
            ("JSON with a charset", write with { ContentType = ["application/json; charset=utf-8"] }, PageRefusal.ContentType),
            ("a write with no length", write with { ContentLength = null }, PageRefusal.TooLarge),
            ("a chunked write", write with { Chunked = true }, PageRefusal.TooLarge),
            ("a body one byte over", write with { ContentLength = PageGate.MaximumBody + 1 }, PageRefusal.TooLarge),
            ("a body exactly at the limit", write with { ContentLength = PageGate.MaximumBody }, PageRefusal.None),

            // A target with no token is admitted by this port's cookie alone.
            ("the plain page with the cookie", plain, PageRefusal.None),
            ("a plain route with the cookie", plain with { RawTarget = "/sessions?tab=3" }, PageRefusal.None),
            ("the cookie among others", plain with { Cookie = [$"theme=dark; browserai-54321={token}; other=1"] }, PageRefusal.None),
            ("a plain write with the cookie", write with { RawTarget = "/action", Cookie = [cookie] }, PageRefusal.None),
            ("the plain page with no cookie", plain with { Cookie = [] }, PageRefusal.Token),
            ("another port's cookie", plain with { Cookie = [$"browserai-54322={token}"] }, PageRefusal.Token),
            ("the cookie with a wrong token of the right length", plain with { Cookie = [$"browserai-54321={new string('A', token.Length)}"] }, PageRefusal.Token),
            ("the cookie with the token and more", plain with { Cookie = [$"browserai-54321={token}A"] }, PageRefusal.Token),
            ("the cookie with half the token", plain with { Cookie = [$"browserai-54321={token[..20]}"] }, PageRefusal.Token),
            ("the cookie on an absolute target", plain with { RawTarget = "http://127.0.0.1:54321/" }, PageRefusal.Token),
            ("the cookie from a rebound name", plain with { Host = ["attacker.example:54321"] }, PageRefusal.Host),
            ("the cookie from another site", plain with { FetchSite = ["cross-site"] }, PageRefusal.FetchSite),
            ("the cookie from another port's page", plain with { FetchSite = ["same-site"] }, PageRefusal.FetchSite),
            ("a plain write with the cookie and no Origin", write with { RawTarget = "/action", Cookie = [cookie], Origin = [] }, PageRefusal.Origin),

            // A browser lets any page open a WebSocket to us and read it, so Origin has to be our own.
            ("a tab's WebSocket", stream, PageRefusal.None),
            ("a WebSocket by the token's address", stream with { RawTarget = page + "events?tab=3", Cookie = [] }, PageRefusal.None),
            ("a WebSocket with no Sec-Fetch-Site", stream with { FetchSite = [] }, PageRefusal.None),
            ("a WebSocket with no Origin", stream with { Origin = [] }, PageRefusal.Origin),
            ("a WebSocket of another port's page, whose browser sends our cookie", stream with { Origin = ["http://127.0.0.1:54322"], FetchSite = [] }, PageRefusal.Origin),
            ("a WebSocket of another port's page whose browser says so", stream with { Origin = ["http://127.0.0.1:54322"], FetchSite = ["same-site"] }, PageRefusal.FetchSite),
            ("a WebSocket of localhost's page", stream with { Origin = ["http://localhost:54321"], FetchSite = [] }, PageRefusal.Origin),
            ("a WebSocket of another site's page", stream with { Origin = ["https://attacker.example"], FetchSite = [] }, PageRefusal.Origin),
            ("a WebSocket with the null Origin", stream with { Origin = ["null"] }, PageRefusal.Origin),
            ("a WebSocket with two Origins", stream with { Origin = ["http://127.0.0.1:54321", "http://127.0.0.1:54321"] }, PageRefusal.Origin),
            ("a WebSocket from outside the browser", stream with { FetchSite = ["none"] }, PageRefusal.Origin),
            ("a WebSocket with no token", stream with { Cookie = [] }, PageRefusal.Token),
            ("a WebSocket from a rebound name", stream with { Host = ["attacker.example:54321"] }, PageRefusal.Host),
            ("any other upgrade with no Origin", stream with { Upgrade = ["h2c"], Origin = [] }, PageRefusal.Origin),
        ];

        var wrong = table
            .Select(row => (row.Shape, row.Expected, Actual: gate.Admit(row.Request)))
            .Where(row => row.Actual != row.Expected)
            .Select(row => $"{row.Shape}: expected {row.Expected}, got {row.Actual}")
            .ToList();

        await Assert.That(string.Join(Environment.NewLine, wrong)).IsEmpty();

        await Assert.That(gate.RouteOf(page)).IsEqualTo(string.Empty);
        await Assert.That(gate.RouteOf(page + "sessions?tab=3")).IsEqualTo("sessions");

        // A target the cookie admitted names its route after its first slash. An address with the
        // token is swapped for the plain address and the cookie.
        await Assert.That(gate.RouteOf("/")).IsEqualTo(string.Empty);
        await Assert.That(gate.RouteOf("/sessions?tab=3")).IsEqualTo("sessions");
        await Assert.That(gate.SwapsTheAddress(page + "sessions?tab=3")).IsTrue();
        await Assert.That(gate.SwapsTheAddress("/sessions?tab=3")).IsFalse();
        await Assert.That(gate.PlainAddressOf(page + "sessions?tab=3")).IsEqualTo("/sessions?tab=3");
        await Assert.That(gate.PlainAddressOf(page)).IsEqualTo("/");
        await Assert.That(gate.SetCookie).IsEqualTo($"browserai-54321={token}; Path=/; HttpOnly; SameSite=Strict");
        await Assert.That(gate.IsToken(token)).IsTrue();
        await Assert.That(gate.IsToken(token + "A")).IsFalse();
        await Assert.That(gate.IsToken(new string('A', token.Length))).IsFalse();
        await Assert.That(gate.IsToken(null)).IsFalse();
        await Assert.That(PageGate.QueryOf(page + "events?tab=3&page=sessions")).IsEqualTo("tab=3&page=sessions");
        await Assert.That(PageGate.QueryValue("tab=3&page=sessions", "page")).IsEqualTo("sessions");
        await Assert.That(PageGate.QueryValue("tab=3", "page")).IsNull();
        await Assert.That(gate.Root).IsEqualTo($"http://127.0.0.1:54321/{token}/");
    }

    /// <remarks>
    /// The count of reached routes decides: a 404 alone could also come from a route that ran.
    /// </remarks>
    [Test]
    public async Task OverARealSocketEveryRefusalIsABare404AndNoRouteRuns()
    {
        var routes = new CountingRoutes();
        await using var listener = await PageListener.StartAsync(routes, NullLogger.Instance);

        var port = listener.Gate.Port;
        var token = listener.Gate.Token;
        var host = $"Host: 127.0.0.1:{port}";
        var origin = $"Origin: http://127.0.0.1:{port}";

        // The address with the token is answered with the cookie and the plain address, so the token
        // does not stay in the address bar. No route runs for it.
        var swapped = await RawHttp.SendAsync(port, RawHttp.Get(port, $"/{token}/?tab=4", host));

        await Assert.That(swapped.Status).IsEqualTo(303).Because(swapped.Raw);
        await Assert.That(swapped.Header("Location")).IsEqualTo("/?tab=4");
        await Assert.That(swapped.Header("Set-Cookie")).IsEqualTo($"browserai-{port}={token}; Path=/; HttpOnly; SameSite=Strict");
        await Assert.That(swapped.Body).IsEmpty();
        await Assert.That(swapped.Header("Cache-Control")).IsEqualTo("no-store");
        await Assert.That(routes.Reached).IsEqualTo(0);

        // Admitted: the plain address, through the cookie.
        var cookie = $"Cookie: browserai-{port}={token}";
        var page = await RawHttp.SendAsync(port, RawHttp.Get(port, "/?tab=4", host, cookie));

        await Assert.That(page.Status).IsEqualTo(200).Because(page.Raw);
        await Assert.That(page.Body).IsEqualTo("the page");

        foreach (var (name, value) in PageListener.SecurityHeaders)
        {
            await Assert.That(page.Header(name)).IsEqualTo(value).Because(name);
        }

        await Assert.That(page.Values("Server")).IsEmpty();
        await Assert.That(page.Values("Set-Cookie")).IsEmpty();
        await Assert.That(page.Values("Access-Control-Allow-Origin")).IsEmpty();

        var written = await RawHttp.SendAsync(port, RawHttp.Post($"/{token}/action", "{}", host, origin, "Sec-Fetch-Site: same-origin", "Content-Type: application/json"));

        await Assert.That(written.Status).IsEqualTo(204).Because(written.Raw);

        var writtenThroughTheCookie = await RawHttp.SendAsync(port, RawHttp.Post("/action", "{}", host, origin, cookie, "Sec-Fetch-Site: same-origin", "Content-Type: application/json"));

        await Assert.That(writtenThroughTheCookie.Status).IsEqualTo(204).Because(writtenThroughTheCookie.Raw);
        await Assert.That(routes.Reached).IsEqualTo(3);

        // Refused by the gate: an empty 404 with none of the headers an admitted answer carries.
        string[] refused =
        [
            RawHttp.Get(port, "/", host),
            RawHttp.Get(port, $"/{new string('A', token.Length)}/", host),
            RawHttp.Get(port, $"/{token}", host),
            RawHttp.Get(port, $"/x/../{token}/", host),
            RawHttp.Get(port, $"/{token}/", $"Host: localhost:{port}"),
            RawHttp.Get(port, $"/{token}/", $"Host: attacker.example:{port}"),
            $"GET /{token}/ HTTP/1.0\r\n\r\n",
            RawHttp.Get(port, $"/{token}/", host, "Origin: https://attacker.example"),
            RawHttp.Get(port, $"/{token}/", host, "Sec-Fetch-Site: cross-site"),
            RawHttp.Post($"/{token}/action", "{}", host, "Origin: https://attacker.example", "Content-Type: application/json"),
            RawHttp.Post($"/{token}/action", "{}", host, "Content-Type: application/json"),
            RawHttp.Post($"/{token}/action", "a=1", host, origin, "Content-Type: application/x-www-form-urlencoded"),

            // Declared and not sent: with a body still arriving when Kestrel closes the connection,
            // Windows answers with a reset, and the reset can lose the 404 before it is read.
            RawHttp.PostDeclaring($"/{token}/action", PageGate.MaximumBody + 1, host, origin, "Content-Type: application/json"),
            $"POST /{token}/action HTTP/1.1\r\n{host}\r\n{origin}\r\nContent-Type: application/json\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n2\r\n{{}}\r\n0\r\n\r\n",
            $"OPTIONS /{token}/action HTTP/1.1\r\n{host}\r\n{origin}\r\nAccess-Control-Request-Method: POST\r\nConnection: close\r\n\r\n",
            $"PUT /{token}/ HTTP/1.1\r\n{host}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",
            $"GET http://127.0.0.1:{port}/{token}/ HTTP/1.1\r\n{host}\r\nConnection: close\r\n\r\n",
            RawHttp.Get(port, $"/{token}/no-such-route", host),

            // The plain address with another port's cookie, a wrong one, and the right cookie from
            // another site, another port's page and a rebound name.
            RawHttp.Get(port, "/?tab=4", host, $"Cookie: browserai-{port + 1}={token}"),
            RawHttp.Get(port, "/?tab=4", host, $"Cookie: browserai-{port}={new string('A', token.Length)}"),
            RawHttp.Get(port, "/?tab=4", host, cookie, "Sec-Fetch-Site: cross-site"),
            RawHttp.Get(port, "/?tab=4", host, cookie, "Sec-Fetch-Site: same-site"),
            RawHttp.Get(port, "/?tab=4", $"Host: attacker.example:{port}", cookie),
            RawHttp.Post("/action", "{}", host, cookie, "Content-Type: application/json"),
            RawHttp.Get(port, "/no-such-route", host, cookie),

            // A WebSocket that is not our own page's, with our cookie along.
            RawHttp.Get(port, "/events?tab=4", [host, cookie, $"Origin: http://127.0.0.1:{port + 1}", .. RawEventStream.UpgradeHeaders]),
            RawHttp.Get(port, "/events?tab=4", [host, cookie, .. RawEventStream.UpgradeHeaders]),
        ];

        var wrong = new List<string>();

        foreach (var request in refused)
        {
            var answer = await RawHttp.SendAsync(port, request);
            var shape = request.Replace(token, "<token>", StringComparison.Ordinal).Split("\r\n")[0];

            if (answer.Status is not 404 || answer.Body.Length > 0 || answer.Values("Content-Security-Policy").Count > 0 || answer.Values("Server").Count > 0)
            {
                wrong.Add($"{shape}: {answer.Raw.Replace(token, "<token>", StringComparison.Ordinal)}");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, wrong)).IsEmpty();

        // Two of the refused were admitted and named no route: the token's and the cookie's.
        await Assert.That(routes.Reached).IsEqualTo(5);
    }

    /// <remarks>
    /// Kestrel parses before any handler runs and answers what it cannot parse itself, so these are
    /// 400 and 431 and not the gate's 404. What matters is that the answer is empty and no route runs.
    /// </remarks>
    [Test]
    public async Task WhatKestrelRefusesItselfIsAnsweredEmptyAndReachesNoRoute()
    {
        var routes = new CountingRoutes();
        await using var listener = await PageListener.StartAsync(routes, NullLogger.Instance);

        var port = listener.Gate.Port;
        var token = listener.Gate.Token;
        var host = $"Host: 127.0.0.1:{port}";

        (string Shape, string Request, int Status)[] shapes =
        [
            ("two Host headers", RawHttp.Get(port, $"/{token}/", host, host), 400),
            ("a header block over the limit", RawHttp.Get(port, $"/{token}/", host, "X-Padding: " + new string('x', PageListener.MaximumHeaderBytes + 1024)), 431),
            ("HTTP/1.1 with no Host", $"GET /{token}/ HTTP/1.1\r\nConnection: close\r\n\r\n", 400),
            ("bytes that are not HTTP", "\u0016\u0003\u0001\u0002\u0000\u0001\u0000\u0001\u00fc\u0003\u0003 not http at all\r\n\r\n", 400),
        ];

        var wrong = new List<string>();

        foreach (var (shape, request, status) in shapes)
        {
            var answer = await RawHttp.SendAsync(IPAddress.Loopback, port, Encoding.Latin1.GetBytes(request));

            if (answer.Status != status || answer.Body.Length > 0)
            {
                wrong.Add($"{shape}: expected an empty {status}, got {answer.Status}: {answer.Raw.Replace(token, "<token>", StringComparison.Ordinal)}");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, wrong)).IsEmpty();
        await Assert.That(routes.Reached).IsEqualTo(0);
    }

    /// <remarks>
    /// While the listener holds the port, a request to its address reaches the listener. The
    /// listening socket also asks for exclusive use, which Windows 11 build 26300 gives no way to
    /// see for the same user. Another Windows user is not covered here: that needs a second account.
    /// </remarks>
    [Test]
    public async Task NothingElseOfThisAccountCanTakeTheListenersAddress()
    {
        var routes = new CountingRoutes();
        await using var listener = await PageListener.StartAsync(routes, NullLogger.Instance);

        var port = listener.Gate.Port;

        await Assert.That(port).IsGreaterThan(0);

        using (var six = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp))
        {
            var refused = Assert.Throws<SocketException>(() => six.Connect(IPAddress.IPv6Loopback, port));

            await Assert.That(refused.SocketErrorCode).IsEqualTo(SocketError.ConnectionRefused);
        }

        foreach (var share in BothWays)
        {
            using var second = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

            second.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, share);

            var taken = Assert.Throws<SocketException>(() => second.Bind(new IPEndPoint(IPAddress.Loopback, port)));

            await Assert.That(taken.SocketErrorCode).IsEqualTo(share ? SocketError.AccessDenied : SocketError.AddressAlreadyInUse);
        }

        using var wildcard = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

        wildcard.Bind(new IPEndPoint(IPAddress.Any, port));
        wildcard.Listen();

        // Two requests: the token's address is answered with the cookie and the plain address.
        var answer = await RawHttp.OpenPageAsync($"http://127.0.0.1:{port}/{listener.Gate.Token}/");

        await Assert.That(answer.Status).IsEqualTo(200).Because(answer.Raw);
        await Assert.That(routes.Reached).IsEqualTo(1);
        await Assert.That(wildcard.Poll(0, SelectMode.SelectRead)).IsFalse();

        // Why nothing here checks the exclusive flag: a socket with it and one without it give every
        // second bind the same answer on Windows 11 build 26300. On a build where they differ this
        // fails, and then the flag can be tested.
        var answers = BothWays.Select(exclusive =>
        {
            using var held = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { ExclusiveAddressUse = exclusive };

            held.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            held.Listen();

            var heldPort = ((IPEndPoint)held.LocalEndPoint!).Port;

            return string.Join(", ", BothWays.Select(share =>
            {
                using var second = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

                second.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, share);

                try
                {
                    second.Bind(new IPEndPoint(IPAddress.Loopback, heldPort));
                    return "bound";
                }
                catch (SocketException refused)
                {
                    return refused.SocketErrorCode.ToString();
                }
            }));
        }).ToList();

        await Assert.That(answers[0]).IsEqualTo(answers[1]);
        await Assert.That(answers[0]).IsEqualTo("AccessDenied, AddressAlreadyInUse");
    }

    private static readonly bool[] BothWays = [true, false];

    /// <summary>Counts every request that got past the gate.</summary>
    private sealed class CountingRoutes : IPageRoutes
    {
        private int _reached;

        public int Reached => Volatile.Read(ref _reached);

        /// <inheritdoc />
        public bool IsPage(string route) => route.Length is 0;

        public async Task<bool> ServeAsync(HttpContext context, string route, string query)
        {
            _ = Interlocked.Increment(ref _reached);

            switch (route)
            {
                case "" when context.Request.Method is "GET":
                    var body = Encoding.UTF8.GetBytes("the page");

                    context.Response.ContentType = "text/plain";
                    context.Response.ContentLength = body.Length;
                    await context.Response.Body.WriteAsync(body);
                    return true;

                case "action" when context.Request.Method is "POST":
                    context.Response.StatusCode = StatusCodes.Status204NoContent;
                    return true;

                default:
                    return false;
            }
        }
    }
}
