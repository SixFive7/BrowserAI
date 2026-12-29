// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Text.RegularExpressions;
using BrowserAI.Page.Start;

namespace BrowserAI.Page;

internal enum LinkVerb
{
    /// <summary>One of BrowserAI's own folders, by its name on the page: the install, the data or the logs.</summary>
    OpenFolder,

    /// <summary>A session's folder, by the opaque name the page gave it.</summary>
    OpenSession,
}

/// <summary>One folder link, as a link start read it and asks the background about it.</summary>
internal sealed record LinkAsk(LinkVerb Verb, string Token, string? Folder = null, string? Session = null);

/// <summary>What the background answers a folder link with.</summary>
internal abstract record LinkAnswer
{
    private LinkAnswer()
    {
    }

    /// <summary>The link start opens this folder in Explorer itself.</summary>
    internal sealed record Open(string Directory) : LinkAnswer;

    /// <summary>Nothing is opened. The sentence is the reason, for the logs of the background and the link start.</summary>
    internal sealed record Refused(string Sentence) : LinkAnswer;
}

/// <summary>The scheme this install registered, <c>browserai</c> for the shipping install, and the token of the listener that a page is drawn for.</summary>
internal sealed record PageLinkContext(string Scheme, string Token);

/// <summary>The page's folder links: how a control becomes one, and how a link reads back.</summary>
/// <remarks>
/// <para>
/// A folder button is a <c>browserai:</c> link with the page's token. The browser hands it to Windows,
/// which starts <see cref="LinkStart"/>; that asks the background whether the token is this page's,
/// and opens the folder. A build that registered no scheme draws buttons: the background then opens
/// the folder itself. Whether that folder comes to the front or stays behind the browser is not known
/// (<c>internals/facts/windows.md</c>).
/// </para>
/// <para>
/// A link names what to open by the page's own names, and never by a path.
/// </para>
/// </remarks>
internal static partial class PageLinks
{
    public const string TokenMember = "t";

    private static readonly AsyncLocal<PageLinkContext?> Drawing = new();

    /// <summary>The links of the page being drawn, or <see langword="null"/> when it draws buttons.</summary>
    public static PageLinkContext? Current => Drawing.Value;

    /// <summary>Draws a page with these links until the scope is disposed; <see langword="null"/> draws buttons.</summary>
    public static IDisposable Use(PageLinkContext? links)
    {
        var before = Drawing.Value;

        Drawing.Value = links;
        return new Restore(before);
    }

    /// <summary>The verb of a button's action as a link, or <see langword="null"/> for an action that stays a button.</summary>
    public static LinkVerb? VerbOf(string action) => action switch
    {
        "open-folder" => LinkVerb.OpenFolder,
        "open-session" => LinkVerb.OpenSession,
        _ => null,
    };

    /// <summary>The link a button becomes, not yet encoded for an attribute, or <see langword="null"/> for a button that stays one.</summary>
    public static string? Href(PageLinkContext links, string action, IReadOnlyList<(string Name, string Value)> data)
    {
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(data);

        if (VerbOf(action) is not { } verb)
        {
            return null;
        }

        string? valueOf(string name) => data.FirstOrDefault(pair => string.Equals(pair.Name, name, StringComparison.Ordinal)).Value;

        var query = verb switch
        {
            LinkVerb.OpenFolder => valueOf("folder") is { } folder ? "folder=" + folder : null,
            _ => valueOf("session") is { } session ? "session=" + session : null,
        };

        return query is null || !Safe().IsMatch(query.Replace('=', '-'))
            ? null
            : $"{links.Scheme}:{NameOf(verb)}?{query}&{TokenMember}={links.Token}";
    }

    /// <summary>Reads a link, or answers <see langword="null"/> for one that is not a link of this scheme.</summary>
    /// <remarks>
    /// This is strict, because any web page can show a link of this scheme and only the browser's prompt
    /// stands between that page and a link start. A link is read only in the shape the page draws. Browsers
    /// pass it on with a slash or two after the colon or one before the query, so those are allowed.
    /// </remarks>
    public static LinkAsk? Parse(string? link, string scheme)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scheme);

        if (link is not { Length: > 0 } || link.Length > Registration.LinkScheme.LongestLink)
        {
            return null;
        }

        var match = Shape().Match(link);

        if (!match.Success || !string.Equals(match.Groups["scheme"].Value, scheme, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var pair in match.Groups["query"].Value.Split('&'))
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);

            if (equals <= 0 || !values.TryAdd(pair[..equals], pair[(equals + 1)..]))
            {
                return null;
            }
        }

        if (!values.TryGetValue(TokenMember, out var token) || token.Length is 0)
        {
            return null;
        }

        return match.Groups["verb"].Value switch
        {
            "open-folder" when values.Count is 2 && values.TryGetValue("folder", out var folder) => new LinkAsk(LinkVerb.OpenFolder, token, Folder: folder),
            "open-session" when values.Count is 2 && values.TryGetValue("session", out var session) => new LinkAsk(LinkVerb.OpenSession, token, Session: session),
            _ => null,
        };
    }

    public static string NameOf(LinkVerb verb) => verb switch
    {
        LinkVerb.OpenFolder => "open-folder",
        _ => "open-session",
    };

    /// <summary>A link's text for a log, without the token.</summary>
    public static string Described(LinkAsk ask)
    {
        ArgumentNullException.ThrowIfNull(ask);

        var text = new StringBuilder(NameOf(ask.Verb));

        _ = ask.Verb switch
        {
            LinkVerb.OpenFolder => text.Append(" '").Append(ask.Folder).Append('\''),
            _ => text.Append(" '").Append(ask.Session).Append('\''),
        };

        return text.ToString();
    }

    [GeneratedRegex(@"^(?<scheme>[A-Za-z][A-Za-z0-9.+-]*):/{0,2}(?<verb>open-folder|open-session)/?\?(?<query>[A-Za-z0-9_=&-]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex Shape();

    [GeneratedRegex(@"^[A-Za-z0-9_-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex Safe();

    private sealed class Restore(PageLinkContext? before) : IDisposable
    {
        public void Dispose() => Drawing.Value = before;
    }
}
