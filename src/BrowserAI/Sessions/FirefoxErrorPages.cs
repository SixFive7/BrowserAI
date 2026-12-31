// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Sessions;

/// <summary>Which reopened tabs show Firefox's error page, asked of the browser and read from its answer.</summary>
internal static class FirefoxErrorPages
{
    /// <summary>
    /// What a tab's <c>document.documentURI</c> starts with while it shows Firefox's network error
    /// page.
    /// </summary>
    /// <remarks>
    /// The page's address and the tab list show the failed address, and the title is in Firefox's
    /// own language, so neither can tell the error page apart.
    /// </remarks>
    public const string ErrorPagePrefix = "about:neterror";

    /// <summary>
    /// The error page's <c>e=</c> codes that mean that the address gave no answer.
    /// </summary>
    internal static FrozenSet<string> NoAnswerCodes { get; } =
        new[] { "connectionFailure", "netTimeout", "netReset", "netInterrupt", "dnsNotFound" }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// The snippet that reads every tab's address and <c>document.documentURI</c>, also of tabs
    /// that are not current. A tab that cannot be evaluated answers <c>null</c> and counts as not
    /// on the error page.
    /// </summary>
    public const string ErrorPageRead =
        "async (page) => Promise.all(page.context().pages().map(async (each) => ({ url: each.url(), documentURI: await each.evaluate(() => document.documentURI).catch(() => null) })))";

    /// <summary>
    /// The indexes of the tabs that show Firefox's error page for an address that gave no answer.
    /// </summary>
    /// <remarks>
    /// Both lists hold the same pages in the same order. When a tab came up between the two reads
    /// they do not line up, and then each address is matched once.
    /// </remarks>
    internal static List<int> Match(IReadOnlyList<UpstreamTab> tabs, IReadOnlyList<(string Url, string? DocumentUri)> pages)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        ArgumentNullException.ThrowIfNull(pages);

        var aligned = tabs.Count == pages.Count
            && tabs.Select((tab, at) => string.Equals(tab.Url, pages[at].Url, StringComparison.Ordinal)).All(same => same);
        var used = new bool[pages.Count];
        var unreachable = new List<int>();

        for (var at = 0; at < tabs.Count; at++)
        {
            var found = aligned ? at : -1;

            for (var candidate = 0; found < 0 && candidate < pages.Count; candidate++)
            {
                if (!used[candidate] && string.Equals(tabs[at].Url, pages[candidate].Url, StringComparison.Ordinal))
                {
                    found = candidate;
                }
            }

            if (found < 0)
            {
                continue;
            }

            used[found] = true;

            if (pages[found].DocumentUri is { } uri && NothingAnswered(uri))
            {
                unreachable.Add(tabs[at].Index);
            }
        }

        return unreachable;
    }

    /// <summary>
    /// Whether a document URI is Firefox's error page for an address that gave no answer.
    /// </summary>
    /// <remarks>
    /// Firefox shows the same page for a redirect loop and a failed TLS handshake, where something
    /// did answer, so only <see cref="NoAnswerCodes"/> count.
    /// </remarks>
    internal static bool NothingAnswered(string documentUri)
    {
        ArgumentNullException.ThrowIfNull(documentUri);

        if (!documentUri.StartsWith(ErrorPagePrefix + "?", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var part in documentUri[(ErrorPagePrefix.Length + 1)..].Split('&'))
        {
            if (part.StartsWith("e=", StringComparison.Ordinal))
            {
                return NoAnswerCodes.Contains(part[2..]);
            }
        }

        return false;
    }

    /// <summary>
    /// The pages in the answer to <see cref="ErrorPageRead"/>, in the context's order, or none when
    /// the answer holds no list.
    /// </summary>
    internal static List<(string Url, string? DocumentUri)> ParsePages(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();

            if (!trimmed.StartsWith('[', StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                if (JsonNode.Parse(trimmed) is not JsonArray array)
                {
                    continue;
                }

                // One at a time, because a page can change what its document says about itself.
                return [.. array.Select(entry => (
                    Url: WireJson.Text(WireJson.Member(entry, "url")) ?? string.Empty,
                    DocumentUri: WireJson.Text(WireJson.Member(entry, "documentURI"))))];
            }
            catch (JsonException)
            {
                // Not the list; the next line may be.
            }
        }

        return [];
    }

    /// <summary>
    /// Reads which tabs show Firefox's error page. A read that fails marks none, and the session's
    /// log says why.
    /// </summary>
    /// <param name="live">The session.</param>
    /// <param name="tabs">Its tabs, as the last list had them.</param>
    /// <param name="untilOver">Ends the wait of <see cref="SessionTimes.TabRestoreWait"/> that this read is the last part of, and ends with <paramref name="cancellationToken"/> too.</param>
    /// <param name="cancellationToken">Ends the start of the browser.</param>
    public static async Task<IReadOnlyList<int>> ReadAsync(LiveSession live, IReadOnlyList<UpstreamTab> tabs, CancellationToken untilOver, CancellationToken cancellationToken)
    {
        ChildAnswer answer;

        try
        {
            answer = await live.Child.AskAsync(
                RequestMethods.ToolsCall,
                new JsonObject
                {
                    ["name"] = TabRestore.RunCodeTool,
                    ["arguments"] = new JsonObject { ["code"] = ErrorPageRead },
                },
                untilOver).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TabRestoreLog.ErrorPagesUnread(live.Logger, live.Location.FullPath, $"no answer within the {SessionErrors.Duration(SessionTimes.TabRestoreWait)} that the tabs have to come back");
            return [];
        }

        var (text, failure) = TabRestore.SaidBy(answer);

        if (failure is not null)
        {
            TabRestoreLog.ErrorPagesUnread(live.Logger, live.Location.FullPath, failure);
            return [];
        }

        return Match(tabs, ParsePages(text));
    }
}
