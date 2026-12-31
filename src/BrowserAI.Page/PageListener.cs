// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace BrowserAI.Page;

/// <summary>What answers a request that the gate has admitted.</summary>
internal interface IPageRoutes
{
    /// <summary>
    /// Answers one admitted request, or returns <see langword="false"/> for a route it does not know, which gets
    /// the gate's bare <c>404</c>. The route is what follows the listener's name, and the query is not decoded.
    /// </summary>
    Task<bool> ServeAsync(HttpContext context, string route, string query);

    /// <summary>Whether a route is a page that a person opens. A first visit to a page trades the token for a cookie.</summary>
    bool IsPage(string route);

    IReadOnlyList<KeyValuePair<string, string>> Headers => PageListener.SecurityHeaders;

    /// <summary>Whether a tab may be opened here from another port of this PC (<see cref="PageGate.OpensFromAnotherPort"/>).</summary>
    bool OpensFromAnotherPort => false;
}

/// <summary>
/// The listener behind the page: Kestrel on <c>127.0.0.1</c> only, HTTP/1.1 only, with one gate before
/// any route and a bare <c>404</c> for everything the gate does not admit.
/// </summary>
/// <remarks>
/// <para>
/// It is built from ASP.NET Core's empty builder, with no settings file, no environment variables, no
/// logging provider and no routing. The minimal-API generator is not used, because the code it
/// generates calls <c>Debug.Assert</c>, which this product bans.
/// </para>
/// <para>
/// The socket is bound here and exclusively, so that no other process can bind the same port beside
/// it. A request that Kestrel cannot parse never reaches the gate: Kestrel answers it with an empty
/// <c>400</c> or <c>431</c>, and no route runs.
/// </para>
/// </remarks>
internal sealed partial class PageListener : IAsyncDisposable
{
    /// <summary>
    /// How many connections the listener holds at once. The streams of open tabs are not among them:
    /// Kestrel counts upgraded connections apart, and nothing here limits those.
    /// </summary>
    public const int MaximumConnections = 64;

    /// <summary>
    /// How large the headers of a request may be. A browser sends the cookies of every server on
    /// <c>127.0.0.1</c> to each of them, at up to 4 KB a cookie, so with little room here the cookies of
    /// other programs would keep the page shut. This is Kestrel's own limit in ASP.NET Core 11.0.1.
    /// </summary>
    public const int MaximumHeaderBytes = 32 * 1024;

    /// <summary>How much of a refused request's method and of its target goes into the log. Whoever sends it chooses both.</summary>
    public const int LoggedCharacters = 200;

    /// <summary>
    /// The headers of every admitted answer. The content security policy keeps a missed escape from
    /// running: scripts and styles from this origin only and never inline, no frames, no forms, and
    /// connections back to this origin alone.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> SecurityHeaders { get; } =
    [
        new("Cache-Control", "no-store"),
        new("X-Content-Type-Options", "nosniff"),
        new("Referrer-Policy", "no-referrer"),
        new("Cross-Origin-Opener-Policy", "same-origin"),
        new("Cross-Origin-Resource-Policy", "same-origin"),
        new("X-Frame-Options", "DENY"),
        new(
            "Content-Security-Policy",
            "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; "
            + "form-action 'none'; frame-ancestors 'none'; base-uri 'none'"),
    ];

    private readonly WebApplication _application;
    private readonly IPageRoutes _routes;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly Lock _refusing = new();
    private PageGate? _gate;

    /// <summary>When the last line about a refused request was written, and how many have been refused since.</summary>
    private (long Said, int Unsaid)? _refusals;

    private PageListener(WebApplication application, IPageRoutes routes, TimeProvider clock, ILogger logger, TimeSpan stopBound)
    {
        _application = application;
        _routes = routes;
        _clock = clock;
        _logger = logger;
        StopBound = stopBound;
    }

    /// <summary>How long the open connections get to end when the listener stops.</summary>
    internal TimeSpan StopBound { get; }

    public PageGate Gate => _gate ?? throw new InvalidOperationException("The listener has not started.");

    /// <summary>
    /// Starts a listener with a new token. It takes the preferred port when that is free, because a
    /// browser remembers <i>Always allow</i> for an address with its port. A port that another program
    /// holds is not fought for: Windows picks another one, and the browser asks once more. Zero leaves the
    /// choice to Windows.
    /// </summary>
    /// <param name="routes">What answers an admitted request.</param>
    /// <param name="clock">What <see cref="ProcessBounds.PageRefusalPeriod"/> is counted on.</param>
    /// <param name="logger">Where the listener says what it does.</param>
    /// <param name="preferredPort">The port to ask for first, or zero.</param>
    /// <param name="itsName">
    /// The name (<see cref="PageGate.Name"/>) that the listener had on that port, or <see langword="null"/>.
    /// It goes with the port alone: on another port no kept address can lead here, so the listener takes a
    /// new name.
    /// </param>
    /// <param name="stopBound">
    /// How long the open connections get to end when the listener stops, in real time whatever
    /// <paramref name="clock"/> says, or <see langword="null"/> for <see cref="ProcessBounds.PageListenerStopBound"/>.
    /// </param>
    public static async Task<PageListener> StartAsync(IPageRoutes routes, TimeProvider clock, ILogger logger, int preferredPort = 0, string? itsName = null, TimeSpan? stopBound = null)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentOutOfRangeException.ThrowIfNegative(preferredPort);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(preferredPort, IPEndPoint.MaxPort);

        var port = 0;
        var tookAnother = false;

        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());

        _ = builder.WebHost.UseKestrelCore();
        _ = builder.WebHost.UseSockets(options => options.CreateBoundListenSocket = endpoint =>
        {
            try
            {
                return Bound(endpoint, out port);
            }
            catch (SocketException) when (endpoint is IPEndPoint { Port: not 0 } asked)
            {
                // Another program, or the listener of another data root, holds the last port.
                tookAnother = true;
                return Bound(new IPEndPoint(asked.Address, 0), out port);
            }
        });
        _ = builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxConcurrentConnections = MaximumConnections;
            options.Limits.MaxRequestBodySize = PageGate.MaximumBody;
            options.Limits.MaxRequestHeadersTotalSize = MaximumHeaderBytes;
            options.Listen(IPAddress.Loopback, preferredPort, listen => listen.Protocols = HttpProtocols.Http1);
        });

        PageListener? listener = new(builder.Build(), routes, clock, logger, stopBound ?? ProcessBounds.PageListenerStopBound);

        try
        {
            // For the stream of a tab. The middleware offers every request the upgrade and accepts none by
            // itself: ServeAsync asks the gate first. No ping is needed, because the kernel ends the
            // connection of a tab or a browser that is gone.
            _ = listener._application.UseWebSockets(new WebSocketOptions { KeepAliveInterval = Timeout.InfiniteTimeSpan });
            listener._application.Run(listener.ServeAsync);
            await listener._application.StartAsync(CancellationToken.None).ConfigureAwait(false);

            var name = preferredPort is 0 || tookAnother ? null : itsName;

            listener._gate = new PageGate(port, PageGate.NewToken(), name ?? PageGate.NewName()) { OpensFromAnotherPort = routes.OpensFromAnotherPort };

            if (tookAnother)
            {
                PageListenerLog.LastPortTaken(logger, preferredPort, port);
            }

            PageListenerLog.Listening(logger, port);

            var started = listener;

            // The caller owns it now, so the finally below does not dispose it.
            listener = null;

            return started;
        }
        finally
        {
            if (listener is not null)
            {
                await listener.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static Socket Bound(EndPoint endpoint, out int port)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
        {
            ExclusiveAddressUse = true,
        };

        try
        {
            socket.Bind(endpoint);
            port = ((IPEndPoint)socket.LocalEndPoint!).Port;
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Stops listening and closes every connection, the open tabs' streams included.</summary>
    public async ValueTask DisposeAsync()
    {
        try
        {
            using var bounded = new CancellationTokenSource(StopBound);
            await _application.StopAsync(bounded.Token).ConfigureAwait(false);
        }
        finally
        {
            await _application.DisposeAsync().ConfigureAwait(false);
            SayWhatWasNotSaid();
        }
    }

    internal static PageRequest FactsOf(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var request = context.Request;
        var raw = context.Features.Get<IHttpRequestFeature>()?.RawTarget ?? string.Empty;

        return new PageRequest(
            request.Method,
            raw,
            Values(request.Headers.Host),
            Values(request.Headers.Origin),
            Values(request.Headers["Sec-Fetch-Site"]),
            Values(request.Headers.ContentType),
            request.ContentLength,
            request.Headers.TransferEncoding.Count > 0)
        {
            Cookie = Values(request.Headers.Cookie),
            FetchDest = Values(request.Headers["Sec-Fetch-Dest"]),
            FetchMode = Values(request.Headers["Sec-Fetch-Mode"]),
            Upgrade = Values(request.Headers.Upgrade),
        };
    }

    private static string[] Values(StringValues values) => [.. values.Select(value => value ?? string.Empty)];

    private async Task ServeAsync(HttpContext context)
    {
        var gate = _gate;
        var facts = FactsOf(context);
        var refusal = gate?.Admit(facts) ?? PageRefusal.Token;

        if (refusal is not PageRefusal.None || gate is null)
        {
            Refused(refusal, facts, gate);
            NotFound(context);
            return;
        }

        foreach (var (name, value) in _routes.Headers)
        {
            context.Response.Headers[name] = value;
        }

        var route = gate.RouteOf(facts.RawTarget);

        // A page opened with the token in its address is sent on to the same address without it, with the
        // token in this port's cookie. The address bar then shows no secret, and a reload still works.
        if (string.Equals(facts.Method, "GET", StringComparison.Ordinal) && gate.SwapsTheAddress(facts.RawTarget) && _routes.IsPage(route))
        {
            context.Response.StatusCode = StatusCodes.Status303SeeOther;
            context.Response.Headers.Location = gate.PlainAddressOf(facts.RawTarget);
            context.Response.Headers.SetCookie = gate.SetCookie;
            return;
        }

        bool served;

        try
        {
            served = await _routes.ServeAsync(context, route, PageGate.QueryOf(facts.RawTarget)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The tab went away while it was answered, which is how every stream ends.
            return;
        }
#pragma warning disable CA1031 // A route that threw is a failed request and a line in the log, never a listener that stops.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            PageListenerLog.RouteFailed(_logger, failure);

            if (!context.Response.HasStarted)
            {
                context.Response.Headers.Clear();
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            }

            return;
        }

        if (!served)
        {
            context.Response.Headers.Clear();
            NotFound(context);
        }
    }

    /// <summary>
    /// Writes a refused request to the log, at most one in each <see cref="ProcessBounds.PageRefusalPeriod"/>.
    /// Any program on this PC can send them as fast as it likes, and a line for each would fill the disk.
    /// The others are counted, and the count goes in before the next line, or when the listener ends.
    /// </summary>
    private void Refused(PageRefusal refusal, PageRequest facts, PageGate? gate)
    {
        lock (_refusing)
        {
            if (_refusals is { } last && _clock.GetElapsedTime(last.Said) < ProcessBounds.PageRefusalPeriod)
            {
                _refusals = (last.Said, last.Unsaid + 1);
                return;
            }

            SayWhatWasNotSaid();
            _refusals = (_clock.GetTimestamp(), 0);
        }

        var why = refusal.ToString();
        var target = gate is null
            ? "(before the token existed)"
            : Short(facts.RawTarget.Replace(gate.Token, "<token>", StringComparison.Ordinal).Replace(gate.Name, "<name>", StringComparison.Ordinal));
        var method = Short(facts.Method);

        PageListenerLog.Refused(_logger, why, method, target);
    }

    private void SayWhatWasNotSaid()
    {
        lock (_refusing)
        {
            if (_refusals is { Unsaid: > 0 } last)
            {
                PageListenerLog.RefusedMore(_logger, last.Unsaid);
                _refusals = (last.Said, 0);
            }
        }
    }

    private static string Short(string text) => text.Length <= LoggedCharacters ? text : text[..LoggedCharacters] + "...";

    /// <summary>The one answer to everything the gate does not admit: a 404 with nothing in it.</summary>
    private static void NotFound(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        context.Response.Headers.Connection = "close";
    }

    private static partial class PageListenerLog
    {
        [LoggerMessage(EventId = 7001, Level = LogLevel.Information, Message = "The page listener is on 127.0.0.1:{Port}.")]
        public static partial void Listening(ILogger logger, int port);

        [LoggerMessage(EventId = 7002, Level = LogLevel.Information, Message = "The page listener refused a request ({Refusal}): {Method} {Target}")]
        public static partial void Refused(ILogger logger, string refusal, string method, string target);

        [LoggerMessage(EventId = 7003, Level = LogLevel.Warning, Message = "A page route threw, and the request was answered with 500.")]
        public static partial void RouteFailed(ILogger logger, Exception failure);

        [LoggerMessage(EventId = 7004, Level = LogLevel.Information, Message = "The page listener's last port, {Last}, is taken, so it listens on {Port}; a browser asks once more before this address may open BrowserAI.")]
        public static partial void LastPortTaken(ILogger logger, int last, int port);

        [LoggerMessage(EventId = 7005, Level = LogLevel.Information, Message = "The page listener refused {Count} more request(s) after the last one it wrote down.")]
        public static partial void RefusedMore(ILogger logger, int count);
    }
}
