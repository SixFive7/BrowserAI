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
internal static partial class FirefoxRestore
{
    /// <summary>
    /// Playwright's tool that runs a snippet. Called once per start, with
    /// <see cref="ErrorPageRead"/> and nothing else.
    /// </summary>
    public const string RunCodeTool = "browser_run_code_unsafe";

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

                return [.. array.Select(entry => (
                    Url: entry?["url"] is JsonValue url && url.GetValueKind() is JsonValueKind.String ? url.GetValue<string>() : string.Empty,
                    DocumentUri: entry?["documentURI"] is JsonValue uri && uri.GetValueKind() is JsonValueKind.String ? uri.GetValue<string>() : null))];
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
    private static async Task<IReadOnlyList<int>> ErrorPagesAsync(LiveSession live, IReadOnlyList<UpstreamTab> tabs, TimeProvider clock, CancellationToken cancellationToken)
    {
        using var bound = new CancellationTokenSource(SessionTimes.FirefoxRestoreWait, clock);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(bound.Token, cancellationToken);

        ChildAnswer answer;

        try
        {
            answer = await live.Child.AskAsync(
                RequestMethods.ToolsCall,
                new JsonObject
                {
                    ["name"] = RunCodeTool,
                    ["arguments"] = new JsonObject { ["code"] = ErrorPageRead },
                },
                either.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (bound.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            FirefoxRestoreLog.ErrorPagesUnread(live.Logger, live.Location.FullPath, $"no answer within {SessionErrors.Duration(SessionTimes.FirefoxRestoreWait)}");
            return [];
        }

        if (answer.Response?.Result is not JsonObject result)
        {
            FirefoxRestoreLog.ErrorPagesUnread(live.Logger, live.Location.FullPath, FirstLine(answer.ProtocolFailure?.Message ?? answer.TransportFailure?.Message ?? "the browser server gave no answer"));
            return [];
        }

        var text = WireJson.TextOf(result);

        if (result["isError"] is JsonValue flag && flag.GetValueKind() is JsonValueKind.True)
        {
            FirefoxRestoreLog.ErrorPagesUnread(live.Logger, live.Location.FullPath, FirstLine(text));
            return [];
        }

        return Match(tabs, ParsePages(text));
    }
}
