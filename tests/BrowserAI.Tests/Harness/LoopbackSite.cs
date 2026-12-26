// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Named pages on a loopback port, for the arms whose subject is which pages a
/// browser reopens and what a page it reopens still holds.
/// </summary>
/// <remarks>
/// <para>
/// <b>Loopback and HTTP, never a <c>data:</c> URL</b>: the restore measured on
/// 2026-10-03 was measured against pages served this way, a URL that carries its
/// own content would leave a reader unable to tell a restored page from a
/// navigation, and a cookie needs an origin to belong to.
/// </para>
/// <para>
/// <b>Moved here from <c>SessionCloseTests</c> on 2026-10-04</b>, when the arms that
/// hold the ordering of a close and a reopen needed the same pages; nothing in it
/// changed.
/// </para>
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
    /// The whole HTML of the pages that need more than a title and a heading, by name; every
    /// other name is answered with its title and heading. <b>Added 2026-11-17</b> for the
    /// page-tool arms, whose pages register their tools through the browser's own WebMCP,
    /// which a browser offers a secure origin, and loopback is one where a <c>data:</c> URL
    /// is not.
    /// </param>
    /// <param name="noStore">
    /// Whether every page is answered with <c>Cache-Control: no-store</c>, so that a browser
    /// that reopens one asks this site for it again and does not take it from its cache.
    /// <b>Added 2026-12-26</b> for the arm that reads the headers of a restored tab's request.
    /// </param>
    /// <returns>The running site.</returns>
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

    /// <summary>
    /// Every request the site has answered, in order: the page's name and the
    /// headers that came with it.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-04 for 6 b</b>, whose arm reads what a server sees of a
    /// hidden browser's user agent and client hints.
    /// </remarks>
    public IReadOnlyList<(string Name, IReadOnlyDictionary<string, string> Headers)> Requests => [.. _requests];

    private readonly ConcurrentQueue<(string Name, IReadOnlyDictionary<string, string> Headers)> _requests = new();

    /// <summary>The address of one page.</summary>
    /// <param name="name">The page's name.</param>
    /// <returns>Its URL.</returns>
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
