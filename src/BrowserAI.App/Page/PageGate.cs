// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace BrowserAI.App.Page;

/// <summary>
/// Why the gate turned a request away. The caller gets the same bare <c>404</c> for every reason, so
/// it learns nothing; the reason goes to the log.
/// </summary>
internal enum PageRefusal
{
    None,

    Method,

    /// <summary>Not exactly one <c>Host</c>, or not ours.</summary>
    Host,

    /// <summary>Neither the path nor the cookie carries the token, or the address is not below the listener's name.</summary>
    Token,

    /// <summary><c>Sec-Fetch-Site</c> says the request came from another site.</summary>
    FetchSite,

    /// <summary>A write or a WebSocket without our <c>Origin</c>, or a read with somebody else's.</summary>
    Origin,

    /// <summary>A write whose body is not JSON.</summary>
    ContentType,

    /// <summary>A write whose body is too large, or has no declared length.</summary>
    TooLarge,
}

/// <summary>
/// What one request shows the gate, as it arrived and not yet trusted. A header is a list of all its
/// values, because the gate refuses a header that is sent twice. The target is the one before any
/// decoding, and a body sent in chunks declares no length.
/// </summary>
internal sealed record PageRequest(
    string Method,
    string RawTarget,
    IReadOnlyList<string> Host,
    IReadOnlyList<string> Origin,
    IReadOnlyList<string> FetchSite,
    IReadOnlyList<string> ContentType,
    long? ContentLength,
    bool Chunked)
{
    public IReadOnlyList<string> Cookie { get; init; } = [];

    /// <summary>Every <c>Upgrade</c> value: <c>websocket</c> where a tab opens its stream.</summary>
    public IReadOnlyList<string> Upgrade { get; init; } = [];

    /// <summary>Every <c>Sec-Fetch-Dest</c> value: what the browser wants the answer for, <c>document</c> for a tab.</summary>
    public IReadOnlyList<string> FetchDest { get; init; } = [];

    /// <summary>Every <c>Sec-Fetch-Mode</c> value: <c>navigate</c> for a page that a tab or a frame opens. No script can ask for that.</summary>
    public IReadOnlyList<string> FetchMode { get; init; } = [];
}

/// <summary>The one gate that every request passes before any route is looked at.</summary>
/// <remarks>
/// <para>
/// The secret is a token of 256 random bits, made for each listener and handed out only through the
/// background's pipe, which admits the current user alone. A first visit carries it in the address,
/// and the listener moves it into a cookie (<see cref="SwapsTheAddress"/>), so that the address bar
/// does not show it. The user of the connecting process is not checked: any page in the person's own
/// browser sends its requests as that person.
/// </para>
/// <para>
/// All ports of <c>127.0.0.1</c> share one cookie jar, and to a browser they are one site. A cookie for
/// every path would go to any server on this PC that a page there asks for, also to one that another
/// account runs. So the cookie is for one path only (<see cref="CookiePath"/>), which begins with a
/// random name. Every address of the listener is below it, and nothing tells the name to anyone who
/// has not shown the token first. The cookie is also <c>HttpOnly</c>, so no script reads it, and
/// <c>SameSite=Strict</c>, so no page of another site sends it.
/// </para>
/// <para>
/// The other rules hold for the token in the path and in the cookie alike. The exact <c>Host</c> stops
/// DNS rebinding, also when the token has leaked; Kestrel does not check it itself
/// (<c>internals/kb/windows.md</c>). A POST needs our <c>Origin</c>, JSON and a declared length. A
/// WebSocket needs our <c>Origin</c> too: a browser lets any page open one here and read what comes
/// back, and a page on another port of this PC is the same site, so our cookie goes along.
/// </para>
/// <para>
/// The raw target is read before any decoding, so a percent-encoded token or <c>/x/../</c> never
/// reaches a route by a spelling that the comparison did not see.
/// </para>
/// </remarks>
internal sealed class PageGate
{
    /// <summary>The largest body a write may declare.</summary>
    public const int MaximumBody = 64 * 1024;

    public const int TokenBytes = 32;

    /// <summary>The length of a token in base64url, without padding.</summary>
    public const int TokenCharacters = 43;

    /// <summary>Enough that nobody guesses a name: 128 bits.</summary>
    public const int NameBytes = 16;

    private readonly byte[] _token;

    public PageGate(int port, string token, string name)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(port);
        ArgumentException.ThrowIfNullOrWhiteSpace(token);

        if (!IsName(name))
        {
            throw new ArgumentException("A listener's name is what NewName makes.", nameof(name));
        }

        Port = port;
        Token = token;
        Name = name;
        _token = Encoding.ASCII.GetBytes(token);
        Host = string.Create(CultureInfo.InvariantCulture, $"127.0.0.1:{port}");
        Origin = "http://" + Host;
    }

    public int Port { get; }

    /// <summary>The secret in every address this gate admits.</summary>
    public string Token { get; }

    /// <summary>
    /// The first part of every address without the token. Unlike the token it stays the same for as long
    /// as the listener keeps its port (<see cref="PageListenerRecall"/>), so that an address in a tab or
    /// in the browser's history opens again after a restart.
    /// </summary>
    public string Name { get; }

    public string Host { get; }

    public string Origin { get; }

    /// <summary>The address of the page's root with the token, closing slash included.</summary>
    public string Root => $"{Origin}/{Token}/{Name}/";

    /// <summary>The cookie's name. It carries the port, because all ports share one cookie jar.</summary>
    public string CookieName => string.Create(CultureInfo.InvariantCulture, $"browserai-{Port}");

    /// <summary>What the listener sets when it moves the token from the address into the cookie.</summary>
    public string SetCookie => $"{CookieName}={Token}; Path={CookiePath}; HttpOnly; SameSite=Strict";

    /// <summary>The path the browser sends the cookie for, and that every address without the token begins with.</summary>
    public string CookiePath => $"/{Name}/";

    /// <summary>
    /// Whether a tab may be opened here from another port of this PC. The trace viewer needs that,
    /// because BrowserAI's page links to it from its own port.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only a whole tab's navigation is let in, and only with the token or its cookie. Browsers name that
    /// navigation in three ways. From another port it is <c>same-site</c>. Chromium says <c>empty</c>
    /// where it means <c>document</c> once the opened page's service worker passes the request on. And
    /// Firefox says <c>cross-site</c> when a tab that said BrowserAI is busy asks for its trace again by
    /// itself; refusing that leaves the tab blank.
    /// </para>
    /// <para>
    /// Another site gains nothing by <c>cross-site</c>: it has no token, and no browser sends it a
    /// <c>SameSite=Strict</c> cookie. A frame is kept out by the answer's <c>X-Frame-Options</c> and
    /// <c>frame-ancestors</c>. How to check the browsers again is in
    /// <c>internals/kb/playwright.md</c>.
    /// </para>
    /// </remarks>
    public bool OpensFromAnotherPort { get; init; }

    public static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(TokenBytes))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    public static string NewName() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(NameBytes));

    /// <summary>Whether a text is a name that <see cref="NewName"/> can have made.</summary>
    public static bool IsName(string? candidate) =>
        candidate is { Length: NameBytes * 2 } && candidate.All(char.IsAsciiHexDigitLower);

    /// <summary>Decides one request: <see cref="PageRefusal.None"/> when it is admitted, and otherwise why not.</summary>
    public PageRefusal Admit(PageRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var post = string.Equals(request.Method, "POST", StringComparison.Ordinal);

        if (!post && !string.Equals(request.Method, "GET", StringComparison.Ordinal))
        {
            return PageRefusal.Method;
        }

        // A page that rebound a name of its own to 127.0.0.1 sends that name here.
        if (Single(request.Host) is not { } host || !string.Equals(host, Host, StringComparison.Ordinal))
        {
            return PageRefusal.Host;
        }

        if (!CarriesTheToken(request.RawTarget) && !CookieCarriesTheToken(request.Cookie))
        {
            return PageRefusal.Token;
        }

        // Only now, so that how long a refusal takes tells nothing about the name.
        if (!PlainAddressOf(request.RawTarget).StartsWith(CookiePath, StringComparison.Ordinal))
        {
            return PageRefusal.Token;
        }

        // "none" is an address that was typed or opened from outside the browser, which is how the tab is
        // opened.
        var site = Single(request.FetchSite);

        if (request.FetchSite.Count > 1
            || (site is not null && site is not ("same-origin" or "none")
                && !(OpensFromAnotherPort && !post && (site is "same-site" or "cross-site") && OpensATab(request))))
        {
            return PageRefusal.FetchSite;
        }

        if (post || request.Upgrade.Count > 0)
        {
            if (Single(request.Origin) is not { } origin
                || !string.Equals(origin, Origin, StringComparison.Ordinal)
                || site is "none")
            {
                return PageRefusal.Origin;
            }
        }

        if (post)
        {
            if (Single(request.ContentType) is not "application/json")
            {
                return PageRefusal.ContentType;
            }

            if (request.Chunked || request.ContentLength is not { } length || length > MaximumBody)
            {
                return PageRefusal.TooLarge;
            }
        }
        else if (request.Origin.Count > 0
            && (Single(request.Origin) is not { } from || !string.Equals(from, Origin, StringComparison.Ordinal)))
        {
            return PageRefusal.Origin;
        }

        return PageRefusal.None;
    }

    /// <summary>Whether a request is a tab's own navigation, sent by the browser or passed on by the opened page's service worker.</summary>
    private static bool OpensATab(PageRequest request) =>
        Single(request.FetchDest) is "document" || (Single(request.FetchDest) is "empty" && Single(request.FetchMode) is "navigate");

    /// <summary>The route of an admitted target: what follows the listener's name, up to the query.</summary>
    public string RouteOf(string rawTarget)
    {
        ArgumentNullException.ThrowIfNull(rawTarget);

        var rest = PlainAddressOf(rawTarget)[CookiePath.Length..];
        var query = rest.IndexOf('?', StringComparison.Ordinal);

        return query < 0 ? rest : rest[..query];
    }

    /// <summary>
    /// Whether an admitted target carries the token in its path. That is a first visit: the listener sets
    /// the cookie and sends the browser to the same address without the token.
    /// </summary>
    public bool SwapsTheAddress(string rawTarget)
    {
        ArgumentNullException.ThrowIfNull(rawTarget);

        return CarriesTheToken(rawTarget);
    }

    /// <summary>A target without its token, where a first visit is sent on to. A target with no token is that already.</summary>
    public string PlainAddressOf(string rawTarget)
    {
        ArgumentNullException.ThrowIfNull(rawTarget);

        return CarriesTheToken(rawTarget) ? rawTarget[(_token.Length + 1)..] : rawTarget;
    }

    /// <summary>The query of an admitted target, without its question mark.</summary>
    public static string QueryOf(string rawTarget)
    {
        ArgumentNullException.ThrowIfNull(rawTarget);

        var query = rawTarget.IndexOf('?', StringComparison.Ordinal);

        return query < 0 ? string.Empty : rawTarget[(query + 1)..];
    }

    /// <summary>One value of a query, not decoded, or <see langword="null"/> when the name is absent.</summary>
    public static string? QueryValue(string query, string name)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        foreach (var pair in query.Split('&'))
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);

            if (equals > 0 && string.Equals(pair[..equals], name, StringComparison.Ordinal))
            {
                return pair[(equals + 1)..];
            }
        }

        return null;
    }

    /// <summary>Whether a raw target begins with <c>/&lt;token&gt;/</c>, compared in constant time over the token.</summary>
    private bool CarriesTheToken(string target)
    {
        if (target.Length < _token.Length + 2 || target[0] != '/' || target[_token.Length + 1] != '/')
        {
            return false;
        }

        Span<byte> candidate = stackalloc byte[_token.Length];

        for (var index = 0; index < _token.Length; index++)
        {
            var character = target[index + 1];

            // A character outside ASCII becomes a byte that no token has, so the comparison still runs whole.
            candidate[index] = character < 0x80 ? (byte)character : (byte)0;
        }

        return CryptographicOperations.FixedTimeEquals(candidate, _token);
    }

    /// <summary>Whether a request carries this port's cookie with this listener's token, compared in constant time.</summary>
    private bool CookieCarriesTheToken(IReadOnlyList<string> cookies)
    {
        var found = false;

        foreach (var header in cookies)
        {
            foreach (var pair in header.Split(';'))
            {
                var equals = pair.IndexOf('=', StringComparison.Ordinal);

                if (equals <= 0 || !string.Equals(pair[..equals].Trim(), CookieName, StringComparison.Ordinal))
                {
                    continue;
                }

                var value = pair[(equals + 1)..].Trim();
                var candidate = new byte[_token.Length];

                for (var index = 0; index < candidate.Length && index < value.Length; index++)
                {
                    candidate[index] = value[index] < 0x80 ? (byte)value[index] : (byte)0;
                }

                // Every cookie of this name is compared whole, so the time taken does not tell how much of a
                // guess was right.
                found |= value.Length == _token.Length & CryptographicOperations.FixedTimeEquals(candidate, _token);
            }
        }

        return found;
    }

    /// <summary>Whether the token that a folder link carried is this listener's, compared in constant time.</summary>
    public bool IsToken(string? candidate)
    {
        if (candidate is null)
        {
            return false;
        }

        var bytes = new byte[_token.Length];

        for (var index = 0; index < bytes.Length && index < candidate.Length; index++)
        {
            bytes[index] = candidate[index] < 0x80 ? (byte)candidate[index] : (byte)0;
        }

        return candidate.Length == _token.Length & CryptographicOperations.FixedTimeEquals(bytes, _token);
    }

    /// <summary>The one value a header has, or <see langword="null"/> when it has none or several.</summary>
    private static string? Single(IReadOnlyList<string> values) => values.Count is 1 ? values[0] : null;
}
