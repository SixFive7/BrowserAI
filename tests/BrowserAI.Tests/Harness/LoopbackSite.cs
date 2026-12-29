// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Pages with a name on a loopback port, for tests about which pages a browser opens again and what
/// those pages still hold.
/// </summary>
/// <remarks>
/// <para>
/// Over HTTP and not as <c>data:</c> URLs, because cookies need an origin, and a page that is
/// restored has to be told from one that is loaded again.
/// </para>
/// <para>
/// A browser that is closed or killed leaves in the middle of an answer, and the site goes on with the next
/// request. Any other fault is the site's own. It is kept and thrown from <see cref="Dispose"/>, because a
/// test would otherwise see no more than a page that never came.
/// </para>
/// </remarks>
internal sealed class LoopbackSite : IDisposable
{
    /// <summary>How many ports in a row <see cref="Bind"/> tries.</summary>
    private const int Ports = 100;

    private readonly HttpListener _listener;
    private readonly CancellationTokenSource _stopping = new();
    private readonly string _root;
    private readonly IReadOnlyDictionary<string, string> _bodies;
    private readonly bool _noStore;
    private int _disposed;
    private readonly ConcurrentQueue<(string Name, IReadOnlyDictionary<string, string> Headers)> _requests = new();
    private Exception? _fault;

    private LoopbackSite(HttpListener listener, string root, IReadOnlyDictionary<string, string> bodies, bool noStore)
    {
        _listener = listener;
        _root = root;
        _bodies = bodies;
        _noStore = noStore;
    }

    /// <summary>Binds a loopback port and starts answering.</summary>
    /// <param name="bodies">
    /// The whole HTML of some pages, by name. Any other name gets a page with that name as its
    /// title and heading. A page that registers tools through WebMCP needs this, and a secure
    /// origin too, which loopback is and a <c>data:</c> URL is not.
    /// </param>
    /// <param name="noStore">
    /// Whether every page is sent with <c>Cache-Control: no-store</c>, so that a browser that opens
    /// one again asks this site for it.
    /// </param>
    public static LoopbackSite Start(IReadOnlyDictionary<string, string>? bodies = null, bool noStore = false)
    {
        var listener = Bind(54_300, out var root);
        var site = new LoopbackSite(listener, root, bodies ?? new Dictionary<string, string>(StringComparer.Ordinal), noStore);

        _ = Task.Run(site.ServeAsync, CancellationToken.None);

        return site;
    }

    /// <summary>
    /// A listener on the first free loopback port from <paramref name="first"/> on, and its address with a slash
    /// at the end. Each user of it has a hundred ports of its own.
    /// </summary>
    internal static HttpListener Bind(int first, out string root)
    {
        for (var port = first; port < first + Ports; port++)
        {
            root = $"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}/";

            var listener = new HttpListener();

            listener.Prefixes.Add(root);

            try
            {
                listener.Start();
            }
            catch (HttpListenerException)
            {
                listener.Close();
                continue;
            }

            return listener;
        }

        throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"no loopback port between {first} and {first + Ports - 1} could be bound"));
    }

    /// <summary>Every request, in order: the page's name and the headers.</summary>
    public IReadOnlyList<(string Name, IReadOnlyDictionary<string, string> Headers)> Requests => [.. _requests];

    public string Url(string name) => $"{_root}{name}";

    /// <summary>Stops the site, and throws the first fault of its own that kept a request from its answer.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        _stopping.Cancel();
        _listener.Close();
        _stopping.Dispose();

        if (Interlocked.Exchange(ref _fault, null) is { } fault)
        {
            Tell(fault);
        }
    }

    private static void Tell(Exception fault) =>
        throw new InvalidOperationException($"The loopback site could not answer a request, by a fault of its own: {fault.Message}", fault);

    private async Task ServeAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            HttpListenerContext context;

            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception ended) when (ended is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            var answering = AnswerAsync(context);

            await answering.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

            if (answering.Exception?.InnerException is { } failure)
            {
                context.Response.Abort();

                // Windows reports a client that has gone with an HttpListenerException. A site that is being
                // disposed takes its listener away under an answer, which is no fault either.
                if (failure is not HttpListenerException && !_stopping.IsCancellationRequested)
                {
                    _ = Interlocked.CompareExchange(ref _fault, failure, null);
                }
            }
        }
    }

    private async Task AnswerAsync(HttpListenerContext context)
    {
        var name = context.Request.Url?.AbsolutePath.Trim('/') ?? string.Empty;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var key in context.Request.Headers.AllKeys)
        {
            if (key is not null)
            {
                headers[key] = context.Request.Headers[key] ?? string.Empty;
            }
        }

        _requests.Enqueue((name, headers));
        var body = Encoding.UTF8.GetBytes(_bodies.TryGetValue(name, out var page) ? page : $"<!doctype html><title>{name}</title><h1>{name}</h1>");

        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.ContentLength64 = body.Length;

        if (_noStore)
        {
            context.Response.Headers["Cache-Control"] = "no-store";
        }

        await context.Response.OutputStream.WriteAsync(body);
        context.Response.Close();
    }
}
