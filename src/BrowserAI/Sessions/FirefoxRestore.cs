// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Sessions;

/// <summary>
/// The start of a resumed Firefox session's browser, made by the resume itself. The browser comes
/// up on Playwright's blank page, Firefox reopens the session's tabs beside it, the blank page is
/// closed, and the resume's answer says what came back.
/// </summary>
/// <remarks>
/// <para>
/// The blank page has to be there. Playwright's launch waits for the <c>load</c> of its first page,
/// and Firefox reports none for its error page (<c>firefox-1553</c>, <c>playwright-core</c>
/// 1.64.0-alpha, microsoft/playwright#43341). With a reopened tab as the first page, a tab that
/// cannot load holds the launch for Playwright's whole 180 seconds. Once upstream fixes that, the
/// blank page and this start can go.
/// </para>
/// <para>
/// The resume starts the browser because the blank page is then Playwright's current tab: a first
/// browser call would act on it and not on the session's tabs. A forwarded call waits for the start
/// to end, through <see cref="LiveSession.BrowserStartSettled"/>.
/// </para>
/// </remarks>
internal static class FirefoxRestore
{
    /// <summary>Playwright's tab tool.</summary>
    public const string TabsTool = "browser_tabs";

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
    /// The files Firefox restores a session from, relative to the profile, in the order it reads
    /// them. With none of them there is nothing to wait for.
    /// </summary>
    public static IReadOnlyList<string> SessionFiles { get; } =
    [
        "sessionstore.jsonlz4",
        Path.Combine("sessionstore-backups", "recovery.jsonlz4"),
    ];

    /// <summary>Whether a profile holds a session that Firefox would restore.</summary>
    public static bool HoldsASession(string profileDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);

        return SessionFiles.Any(file => File.Exists(Path.Combine(profileDirectory, file)));
    }

    /// <summary>Starts the browser of a resumed Firefox session and says what came back.</summary>
    /// <remarks>
    /// The token is never the resume's caller's: a caller that stops waiting would leave a browser
    /// that nobody watches, with the blank page in front.
    /// </remarks>
    public static Task<FirefoxStart> StartAsync(LiveSession live, TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(live);

        return ReopenAsync(live, HoldsASession(live.Config.ProfileDirectory), readsErrorPages: true, clock, cancellationToken);
    }

    /// <summary>
    /// The same start for every browser that puts a blank page before the tabs it reopens: Firefox,
    /// and a Chromium that acts as a phone or a tablet (<see cref="DeviceTabs"/>).
    /// </summary>
    /// <param name="live">The session, whose child has started no browser yet.</param>
    /// <param name="mayReopen">
    /// Whether the profile may hold tabs to reopen, so that they are waited for.
    /// </param>
    /// <param name="readsErrorPages">
    /// Whether to ask which reopened tabs show Firefox's error page.
    /// </param>
    /// <param name="clock">The session's clock, which the waits run on.</param>
    /// <param name="cancellationToken">Ends the start.</param>
    public static async Task<FirefoxStart> ReopenAsync(LiveSession live, bool mayReopen, bool readsErrorPages, TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(live);
        ArgumentNullException.ThrowIfNull(clock);

        // Holds the idle countdown while the start runs, as a forwarded call does.
        using var driving = live.Driving(TabsTool, arguments: null);

        var began = clock.GetTimestamp();
        var first = await AskAsync(live, "list", index: null, cancellationToken).ConfigureAwait(false);

        if (first.Failure is { } failure)
        {
            FirefoxRestoreLog.DidNotStart(live.Logger, live.Location.FullPath, failure);

            return new FirefoxStart(FirefoxStartOutcome.DidNotStart, [], ClosedTheBlankPage: false, Unreachable: [], failure, live.Child.ChildHasGone);
        }

        // A browser is up now, so its end is watched.
        live.WatchTheBrowser();

        // Counted from here, with the browser up, so that a slow launch does not eat the wait for
        // the restore.
        var up = clock.GetTimestamp();

        var tabs = first.Tabs;

        if (!mayReopen)
        {
            Say(live, clock.GetElapsedTime(began), tabs.Count, closed: false);

            return new FirefoxStart(FirefoxStartOutcome.NothingToReopen, tabs, ClosedTheBlankPage: false, Unreachable: [], Failure: null, ServerEnded: false);
        }

        var closed = false;
        var changed = clock.GetTimestamp();

        while (true)
        {
            if (!closed && TheBlankPageCanGo(tabs, out var reopened))
            {
                // The first reopened tab becomes the current one before the blank page goes, so
                // that no call meets a current tab that is being closed.
                var selected = await AskAsync(live, "select", reopened, cancellationToken).ConfigureAwait(false);

                if (selected.Failure is not null)
                {
                    break;
                }

                var after = await AskAsync(live, "close", 0, cancellationToken).ConfigureAwait(false);

                if (after.Failure is not null)
                {
                    tabs = selected.Tabs;
                    break;
                }

                tabs = after.Tabs;
                closed = true;
                changed = clock.GetTimestamp();
            }

            if (clock.GetElapsedTime(up) >= SessionTimes.FirefoxRestoreWait)
            {
                break;
            }

            if ((closed || AReopenedTabIsUp(tabs)) && EveryTabHasAnAddress(tabs) && clock.GetElapsedTime(changed) >= SessionTimes.FirefoxRestoreQuiet)
            {
                break;
            }

            await Task.Delay(SessionTimes.FirefoxRestorePoll, clock, cancellationToken).ConfigureAwait(false);

            // After a close, another list would start the browser again.
            if (live.Closed is not null || live.CloseIsInFlight)
            {
                break;
            }

            var listed = await AskAsync(live, "list", index: null, cancellationToken).ConfigureAwait(false);

            if (listed.Failure is not null)
            {
                break;
            }

            if (!Same(tabs, listed.Tabs))
            {
                changed = clock.GetTimestamp();
            }

            tabs = listed.Tabs;
        }

        var outcome = closed || AReopenedTabIsUp(tabs) ? FirefoxStartOutcome.Reopened : FirefoxStartOutcome.NothingCameUp;

        var unreachable = readsErrorPages && outcome is FirefoxStartOutcome.Reopened && live.Closed is null && !live.CloseIsInFlight
            ? await ErrorPagesAsync(live, tabs, clock, cancellationToken).ConfigureAwait(false)
            : [];

        Say(live, clock.GetElapsedTime(began), tabs.Count, closed);

        return new FirefoxStart(outcome, tabs, closed, unreachable, Failure: null, ServerEnded: false);
    }

    /// <summary>
    /// Whether Playwright's blank page can be closed, and which tab becomes the current one.
    /// </summary>
    /// <remarks>
    /// Only when it is the first tab: tabs are listed in the order they came up, so anything else
    /// there is one of the session's. The next current tab is the first reopened one that is not
    /// blank, or the first one when all are.
    /// </remarks>
    /// <param name="tabs">The tab list, in the child's order.</param>
    /// <param name="reopened">The index of the tab to make current.</param>
    internal static bool TheBlankPageCanGo(IReadOnlyList<UpstreamTab> tabs, out int reopened)
    {
        ArgumentNullException.ThrowIfNull(tabs);

        reopened = 1;

        if (tabs.Count < 2 || !EveryTabHasAnAddress(tabs) || !tabs[0].AddressIsCertain || !string.Equals(tabs[0].Url, BrowserConfiguration.DefaultPageArgument, StringComparison.Ordinal))
        {
            return false;
        }

        for (var index = 1; index < tabs.Count; index++)
        {
            if (!string.Equals(tabs[index].Url, BrowserConfiguration.DefaultPageArgument, StringComparison.Ordinal))
            {
                reopened = index;
                break;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether every listed tab has an address. A page is listed from the moment it exists, with an
    /// empty address until it shows something.
    /// </summary>
    private static bool EveryTabHasAnAddress(IReadOnlyList<UpstreamTab> tabs) =>
        tabs.All(static tab => tab.Url.Length > 0);

    /// <summary>Whether a second tab is up, beside the one the browser starts on.</summary>
    private static bool AReopenedTabIsUp(IReadOnlyList<UpstreamTab> tabs) =>
        tabs.Count(static tab => tab.Url.Length > 0) > 1;

    /// <summary>
    /// What a resume says about the start of the browser, without the <c>NOTE: </c> prefix. Each
    /// tab is written as <c>browser_tabs</c> lists it, so that a caller can match the two.
    /// </summary>
    public static string Note(FirefoxStart start, string browser = "Firefox")
    {
        ArgumentNullException.ThrowIfNull(start);

        switch (start.Outcome)
        {
            case FirefoxStartOutcome.DidNotStart:
                return $"this resume started a new browser server, and its browser did not start: {start.Failure}. "
                    + (start.ServerEnded
                        ? $"The browser server ended with it, so call {SessionToolSurface.Resume} again to start a new one."
                        // That call acts on the blank page, because nothing has tidied the tabs by
                        // then.
                        : "The next browser call starts it again and acts on the blank page it starts on. "
                            + $"A tab {browser} reopens appears in browser_tabs once it is up, with the blank page beside it.");

            case FirefoxStartOutcome.NothingToReopen:
                return $"this resume started the browser. {browser} had no tabs of this session to reopen, so the browser shows one blank page.";

            case FirefoxStartOutcome.NothingCameUp:
                return $"this resume started the browser, and no tab of the session's last run had come up after {SessionErrors.Duration(SessionTimes.FirefoxRestoreWait)}, so the browser shows the blank page it starts on. "
                    + $"A tab {browser} reopens later appears in browser_tabs once it is up, with the blank page beside it.";

            default:
                break;
        }

        var text = new StringBuilder($"this resume started the browser, and {browser}'s session restore reopened ");

        if (start.ClosedTheBlankPage)
        {
            _ = text.Append(Count(start.Tabs.Count)).Append(". The blank page the browser starts on was closed, so the tabs are:\n");
        }
        else
        {
            // No count here: the list may still hold the blank page.
            _ = text.Append("tabs of the session's last run. Nothing was closed, so the tabs are:\n");
        }

        foreach (var tab in start.Tabs)
        {
            _ = text.Append("  ").Append(tab.Line);

            if (start.Unreachable.Contains(tab.Index))
            {
                _ = text.Append(" -- Firefox's error page: nothing answered at this address when the tab was reopened, so the page it had is not there. Navigate to it again once its server is back.");
            }

            _ = text.Append('\n');
        }

        return text
            .Append("Browser calls act on the current tab until browser_tabs selects another. Refs from earlier snapshots do not carry over: take a browser_snapshot before you act.")
            .ToString();
    }

    /// <summary>
    /// What a resume says when the browser server gave no answer within
    /// <see cref="SessionTimes.BrowserStartCap"/>, without the <c>NOTE: </c> prefix.
    /// </summary>
    public static string NoAnswer =>
        $"this resume started a new browser server, and it had not answered after {SessionErrors.Duration(SessionTimes.BrowserStartCap)}, so BrowserAI stopped waiting and does not know which tabs are open. "
            + $"If the next browser call gets no answer either, call {SessionToolSurface.Close} and then {SessionToolSurface.Resume}, which starts another one.";

    private static void Say(LiveSession live, TimeSpan elapsed, int tabs, bool closed)
    {
        if (live.Logger.IsEnabled(LogLevel.Information))
        {
            FirefoxRestoreLog.Started(live.Logger, live.Location.FullPath, elapsed, tabs, closed);
        }
    }

    private static string Count(int tabs) =>
        tabs is 1 ? "1 tab" : $"{tabs.ToString(CultureInfo.InvariantCulture)} tabs";

    /// <summary>Whether two tab lists say the same, tab by tab.</summary>
    internal static bool Same(IReadOnlyList<UpstreamTab> before, IReadOnlyList<UpstreamTab> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        if (before.Count != after.Count)
        {
            return false;
        }

        for (var index = 0; index < before.Count; index++)
        {
            if (before[index] != after[index])
            {
                return false;
            }
        }

        return true;
    }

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

    /// <summary>
    /// One <c>browser_tabs</c> call to the session's child: the tabs it answered with, or what went
    /// wrong.
    /// </summary>
    private static async Task<TabsAnswer> AskAsync(LiveSession live, string action, int? index, CancellationToken cancellationToken)
    {
        var arguments = new JsonObject { ["action"] = action };

        if (index is { } at)
        {
            arguments["index"] = at;
        }

        var answer = await live.Child.AskAsync(
            RequestMethods.ToolsCall,
            new JsonObject
            {
                ["name"] = TabsTool,
                ["arguments"] = arguments,
            },
            cancellationToken).ConfigureAwait(false);

        if (answer.Response?.Result is not JsonObject result)
        {
            return new TabsAnswer(
                [],
                FirstLine(answer.ProtocolFailure?.Message ?? answer.TransportFailure?.Message ?? "the browser server gave no answer"));
        }

        var text = WireJson.TextOf(result);

        if (result["isError"] is JsonValue flag && flag.GetValueKind() is JsonValueKind.True)
        {
            return new TabsAnswer([], FirstLine(text));
        }

        return new TabsAnswer(UpstreamTab.ParseList(text), Failure: null);
    }

    /// <summary>
    /// The first line of an error that says something, without upstream's section heading.
    /// </summary>
    internal static string FirstLine(string text)
    {
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();

            if (trimmed.Length is not 0 && !trimmed.StartsWith('#', StringComparison.Ordinal))
            {
                return trimmed.TrimEnd('.');
            }
        }

        return "the browser server said nothing about why";
    }

    private readonly record struct TabsAnswer(IReadOnlyList<UpstreamTab> Tabs, string? Failure);
}

/// <summary>How a resume's start of the browser ended.</summary>
internal enum FirefoxStartOutcome
{
    /// <summary>Tabs of the session's last run came up.</summary>
    Reopened,

    /// <summary>The profile holds no session.</summary>
    NothingToReopen,

    /// <summary>The profile holds a session, and no tab of it came up within the wait.</summary>
    NothingCameUp,

    DidNotStart,
}

/// <summary>What a resume's start of the browser found.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="Tabs">The tabs, as the child listed them last.</param>
/// <param name="ClosedTheBlankPage">Whether Playwright's blank page was closed.</param>
/// <param name="Unreachable">
/// The <see cref="UpstreamTab.Index"/> of every tab on Firefox's error page.
/// </param>
/// <param name="Failure">Why the browser did not start, in one line, or <c>null</c>.</param>
/// <param name="ServerEnded">Whether the browser server ended with a start that failed.</param>
internal sealed record FirefoxStart(
    FirefoxStartOutcome Outcome,
    IReadOnlyList<UpstreamTab> Tabs,
    bool ClosedTheBlankPage,
    IReadOnlyList<int> Unreachable,
    string? Failure,
    bool ServerEnded);

/// <summary>
/// One tab as <c>browser_tabs</c> lists it: <c>- N: (current) [title]</c>, the address in
/// parentheses, <c>[crashed]</c>, with both marks optional (<c>renderTabsMarkdown</c> in
/// <c>playwright-core</c> 1.64.0-alpha). Any other line is no tab.
/// </summary>
internal sealed record UpstreamTab(int Index, bool IsCurrent, string Title, string Url, bool Crashed)
{
    private const string CurrentMark = " (current)";
    private const string CrashedMark = " [crashed]";

    // In two halves, because DocumentationLinkTests reads .cs files too and would take the whole
    // for a Markdown link.
    private const string TitleThenAddress = "]" + "(";

    /// <summary>The tab as upstream spells it, on one line whatever its title holds.</summary>
    public string Line =>
        $"- {Index.ToString(CultureInfo.InvariantCulture)}:{(IsCurrent ? CurrentMark : string.Empty)} [{OneLine(Title)}{TitleThenAddress}{OneLine(Url)}){(Crashed ? CrashedMark : string.Empty)}";

    /// <summary>
    /// Whether the line can be read in one way only. A title and an address are the page's own, and
    /// when one of them holds the mark between the two, nobody can tell where the address begins.
    /// </summary>
    public bool AddressIsCertain { get; init; } = true;

    /// <summary>The tabs of a <c>browser_tabs</c> answer.</summary>
    /// <remarks>
    /// An answer can hold two lists, when a tab changed while it was built (<c>playwright-core</c>
    /// 1.67.0-alpha-2026-12-17). Each counts from 0, so a tab 0 starts the later list and the
    /// earlier one is dropped.
    /// </remarks>
    public static List<UpstreamTab> ParseList(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var tabs = new List<UpstreamTab>();

        foreach (var raw in text.Split('\n'))
        {
            if (Parse(raw.TrimEnd('\r')) is { } tab)
            {
                if (tab.Index is 0)
                {
                    tabs.Clear();
                }

                tabs.Add(tab);
            }
        }

        return tabs;
    }

    /// <summary>
    /// One line of a <c>browser_tabs</c> answer, or <c>null</c> when it is no tab.
    /// </summary>
    public static UpstreamTab? Parse(string line)
    {
        ArgumentNullException.ThrowIfNull(line);

        if (!line.StartsWith("- ", StringComparison.Ordinal))
        {
            return null;
        }

        var colon = line.IndexOf(':', 2, StringComparison.Ordinal);

        if (colon < 3 || !int.TryParse(line.AsSpan(2, colon - 2), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
        {
            return null;
        }

        var rest = line[(colon + 1)..];
        var current = rest.StartsWith(CurrentMark, StringComparison.Ordinal);

        if (current)
        {
            rest = rest[CurrentMark.Length..];
        }

        if (!rest.StartsWith(" [", StringComparison.Ordinal))
        {
            return null;
        }

        rest = rest[2..];

        var crashed = rest.EndsWith(CrashedMark, StringComparison.Ordinal);

        if (crashed)
        {
            rest = rest[..^CrashedMark.Length];
        }

        // From the last such mark, because a title holds one more often than an address.
        var split = rest.LastIndexOf(TitleThenAddress, StringComparison.Ordinal);

        if (split < 0 || !rest.EndsWith(')', StringComparison.Ordinal))
        {
            return null;
        }

        return new UpstreamTab(index, current, rest[..split], rest[(split + 2)..^1], crashed)
        {
            AddressIsCertain = rest.IndexOf(TitleThenAddress, StringComparison.Ordinal) == split,
        };
    }

    private static string OneLine(string text) =>
        text.Contains('\n', StringComparison.Ordinal) || text.Contains('\r', StringComparison.Ordinal)
            ? text.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal)
            : text;
}

/// <summary>
/// Log messages for the start of a session's browser by its resume. Event ids start at 7301.
/// </summary>
internal static partial class FirefoxRestoreLog
{
    [LoggerMessage(
        EventId = 7301,
        Level = LogLevel.Information,
        Message = "The resume of the session at {Session} started its browser in {Elapsed}: the child listed {Tabs} tab(s) last, and Playwright's blank page was closed: {Closed}.")]
    public static partial void Started(ILogger logger, string session, TimeSpan elapsed, int tabs, bool closed);

    [LoggerMessage(
        EventId = 7302,
        Level = LogLevel.Warning,
        Message = "The resume of the session at {Session} could not start its browser: {Failure}. The next browser call starts it again if the browser server is still there.")]
    public static partial void DidNotStart(ILogger logger, string session, string failure);

    [LoggerMessage(
        EventId = 7303,
        Level = LogLevel.Warning,
        Message = "The resume of the Firefox session at {Session} could not read which reopened tabs show Firefox's error page: {Why}. Its answer lists the tabs without saying so.")]
    public static partial void ErrorPagesUnread(ILogger logger, string session, string why);

    [LoggerMessage(
        EventId = 7305,
        Level = LogLevel.Warning,
        Message = "The resume of the session at {Session} stopped waiting for its browser server, which had not answered within {Limit}. The calls that waited for it go on.")]
    public static partial void NoAnswer(ILogger logger, string session, TimeSpan limit);

    [LoggerMessage(
        EventId = 7304,
        Level = LogLevel.Information,
        Message = "The caller of browserai_resume on the session at {Session} stopped waiting while its browser was starting; the start goes on, and the session stays open.")]
    public static partial void CallerLeftTheStart(ILogger logger, string session);
}
