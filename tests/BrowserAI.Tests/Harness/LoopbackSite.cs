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
/// Over HTTP and not as <c>data:</c> URLs, because cookies need an origin, and a page that is
/// restored has to be told from one that is loaded again.
/// </remarks>
internal sealed class LoopbackSite : IDisposable
{
    private readonly HttpListener _listener;
    private readonly CancellationTokenSource _stopping = new();
    private readonly string _root;
    private readonly IReadOnlyDictionary<string, string> _bodies;
    private readonly bool _noStore;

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
        for (var port = 54_300; port < 54_400; port++)
        {
            var root = $"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}/";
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

            var site = new LoopbackSite(listener, root, bodies ?? new Dictionary<string, string>(StringComparer.Ordinal), noStore);
            _ = Task.Run(site.ServeAsync, CancellationToken.None);

            return site;
        }

        throw new InvalidOperationException("no loopback port between 54300 and 54399 could be bound");
    }

    /// <summary>Every request, in order: the page's name and the headers.</summary>
    public IReadOnlyList<(string Name, IReadOnlyDictionary<string, string> Headers)> Requests => [.. _requests];

    private readonly ConcurrentQueue<(string Name, IReadOnlyDictionary<string, string> Headers)> _requests = new();

    public string Url(string name) => $"{_root}{name}";

    /// <inheritdoc />
    public void Dispose()
    {
        _stopping.Cancel();
        _listener.Close();
        _stopping.Dispose();
    }

    private async Task ServeAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            HttpListenerContext context;

            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception failure) when (failure is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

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
}
