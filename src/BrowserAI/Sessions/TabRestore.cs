// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Sessions;

/// <summary>
/// The start of a resumed session's browser, made by the resume itself, for Firefox and for a
/// Chromium that acts as a phone or a tablet. The browser comes up on Playwright's blank page,
/// reopens the session's tabs beside it, the blank page is closed, and the resume's answer says what
/// came back.
/// </summary>
/// <remarks>
/// <para>
/// In Firefox the blank page has to be there. Playwright's launch waits for the <c>load</c> of its
/// first page, and Firefox reports none for its error page (<c>firefox-1553</c>,
/// <c>playwright-core</c> 1.64.0-alpha, microsoft/playwright#43341). With a reopened tab as the first
/// page, a tab that cannot load holds the launch for Playwright's whole 180 seconds. Once upstream
/// fixes that, the blank page and this start can go for Firefox.
/// </para>
/// <para>
/// The resume starts the browser because the blank page is then Playwright's current tab: a first
/// browser call would act on it and not on the session's tabs. A forwarded call waits for the start
/// to end, through <see cref="LiveSession.BrowserStartSettled"/>.
/// </para>
/// </remarks>
internal static class TabRestore
{
    /// <summary>Playwright's tab tool.</summary>
    public const string TabsTool = "browser_tabs";

    /// <summary>
    /// Playwright's tool that runs a snippet. A start sends it one of two and nothing else:
    /// <see cref="FirefoxErrorPages.ErrorPageRead"/>, or the one of <see cref="DeviceTabs"/>.
    /// </summary>
    public const string RunCodeTool = "browser_run_code_unsafe";

    /// <summary>The action of <see cref="TabsTool"/> that makes a tab the current one.</summary>
    private const string SelectAction = "select";

    /// <summary>The action of <see cref="TabsTool"/> that closes a tab.</summary>
    private const string CloseAction = "close";

    /// <summary>
    /// The files Firefox restores a session from, relative to the profile, in the order it reads
    /// them. With none of them there is nothing to wait for.
    /// </summary>
    public static IReadOnlyList<string> FirefoxSessionFiles { get; } =
    [
        "sessionstore.jsonlz4",
        Path.Combine("sessionstore-backups", "recovery.jsonlz4"),
    ];

    /// <summary>Whether a profile holds a session that Firefox would restore.</summary>
    public static bool HoldsAFirefoxSession(string profileDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);

        return FirefoxSessionFiles.Any(file => File.Exists(Path.Combine(profileDirectory, file)));
    }

    /// <summary>Starts the browser of a resumed Firefox session and says what came back.</summary>
    /// <remarks>
    /// The token is never the resume's caller's: a caller that stops waiting would leave a browser
    /// that nobody watches, with the blank page in front.
    /// </remarks>
    public static Task<BrowserStart> StartFirefoxAsync(LiveSession live, TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(live);

        return ReopenAsync(live, HoldsAFirefoxSession(live.Config.ProfileDirectory), readsErrorPages: true, clock, cancellationToken);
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
    public static async Task<BrowserStart> ReopenAsync(LiveSession live, bool mayReopen, bool readsErrorPages, TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(live);
        ArgumentNullException.ThrowIfNull(clock);

        // Holds the idle countdown while the start runs, as a forwarded call does.
        using var driving = live.Driving(TabsTool, arguments: null);

        var began = clock.GetTimestamp();
        var first = await AskAsync(live, "list", index: null, cancellationToken).ConfigureAwait(false);

        if (first.Failure is { } failure)
        {
            TabRestoreLog.DidNotStart(live.Logger, live.Location.FullPath, failure);

            return new BrowserStart(BrowserStartOutcome.DidNotStart, [], ClosedTheBlankPage: false, Unanswered: null, Unreachable: [], failure);
        }

        // A browser is up now, so its end is watched.
        live.WatchTheBrowser();

        // Counted from here, with the browser up, so that a slow launch does not eat the wait for
        // the restore.
        var up = clock.GetTimestamp();

        // When the newest list came. Playwright answers each action with one too.
        var looked = up;

        // A browser that was slow to start brings its tabs back as slowly.
        var start = clock.GetElapsedTime(began, up);
        var quiet = start > SessionTimes.TabRestoreQuiet ? start : SessionTimes.TabRestoreQuiet;

        var tabs = first.Tabs;

        if (!mayReopen)
        {
            Say(live, clock.GetElapsedTime(began), tabs.Count, closed: false);

            return new BrowserStart(BrowserStartOutcome.NothingToReopen, tabs, ClosedTheBlankPage: false, Unanswered: null, Unreachable: [], Failure: null);
        }

        var closed = false;
        var mayClose = true;
        var cameUp = false;
        var refused = false;
        string? unanswered = null;
        var changed = clock.GetTimestamp();

        // Playwright's answer to each of the three asks every tab for its title, and a tab that hangs does not answer. An
        // answer that comes later than the wait is not waited for, and the list before it counts. The look at Firefox's
        // error pages at the end asks every tab too, and gets what is left of the same wait.
        using var over = new CancellationTokenSource(SessionTimes.TabRestoreWait, clock);
        using var untilOver = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, over.Token);

        while (true)
        {
            // Asked only while there is time left, so that one without an answer has reached the browser server.
            if (mayClose && !closed && !over.IsCancellationRequested && TheBlankPageCanGo(tabs, out var reopened))
            {
                cameUp = true;

                // The first reopened tab becomes the current one before the blank page goes, so
                // that no call meets a current tab that is being closed.
                if (await withinAsync(SelectAction, reopened).ConfigureAwait(false) is not { } selected)
                {
                    unanswered = SelectAction;
                    break;
                }

                if (selected.Failure is null)
                {
                    looked = clock.GetTimestamp();

                    if (selected.Tabs.Count is not 0 && !Same(tabs, selected.Tabs))
                    {
                        tabs = selected.Tabs;
                        changed = clock.GetTimestamp();
                    }
                }

                refused = selected.Failure is not null;

                // A person can close the blank page in the browser's window meanwhile, and the first tab is one of the
                // session's then. The newest list decides, and with none that still shows the blank page it is looked at
                // again after the next one. What stays is the few milliseconds between that list and the close, because
                // browser_tabs closes a tab by its number and by nothing else. A blank page that is left in the window of
                // every resume would be worse.
                if (!refused && !over.IsCancellationRequested && TheBlankPageCanGo(selected.Tabs, out _))
                {
                    if (await withinAsync(CloseAction, 0).ConfigureAwait(false) is not { } after)
                    {
                        unanswered = CloseAction;
                        break;
                    }

                    if (after.Failure is null)
                    {
                        tabs = after.Tabs;
                        closed = true;
                        looked = changed = clock.GetTimestamp();
                    }

                    refused = after.Failure is not null;
                }

                // The tabs can be others than the list says then, because a person closed one of them. So it is not tried
                // again, and a new list says what is open.
                if (refused)
                {
                    mayClose = false;
                    changed = clock.GetTimestamp();
                }
            }

            if (clock.GetElapsedTime(up) >= SessionTimes.TabRestoreWait)
            {
                break;
            }

            if ((cameUp || AReopenedTabIsUp(tabs)) && EveryTabHasAnAddress(tabs) && clock.GetElapsedTime(changed) >= quiet)
            {
                break;
            }

            await Task.Delay(SessionTimes.TabRestorePoll, clock, cancellationToken).ConfigureAwait(false);

            // After a close, another list would start the browser again.
            if (live.Closed is not null || live.CloseIsInFlight)
            {
                break;
            }

            var answered = await withinAsync("list", index: null).ConfigureAwait(false);

            if (answered is not { Failure: null } listed)
            {
                refused |= answered is not null;
                break;
            }

            refused = false;
            looked = clock.GetTimestamp();

            if (!Same(tabs, listed.Tabs))
            {
                changed = clock.GetTimestamp();
            }

            tabs = listed.Tabs;
        }

        var outcome = cameUp || AReopenedTabIsUp(tabs) ? BrowserStartOutcome.Reopened : BrowserStartOutcome.NothingCameUp;

        // Not once the wait is over, which is where an action or a list without an answer ends too.
        var unreachable = readsErrorPages && !over.IsCancellationRequested && outcome is BrowserStartOutcome.Reopened && live.Closed is null && !live.CloseIsInFlight
            ? await FirefoxErrorPages.ReadAsync(live, tabs, untilOver.Token, cancellationToken).ConfigureAwait(false)
            : [];

        // This PC was too busy for a newer one, or the browser server did not answer it. A tab can come up in less time than
        // that, so such a list does not say what is open now.
        var isOld = refused || clock.GetElapsedTime(looked) > SessionTimes.TabRestoreQuiet;

        if (unanswered is null)
        {
            Say(live, clock.GetElapsedTime(began), tabs.Count, closed);
        }
        else
        {
            TabRestoreLog.ActionNotAnswered(live.Logger, live.Location.FullPath, unanswered, SessionTimes.TabRestoreWait);
        }

        return new BrowserStart(outcome, tabs, closed, unanswered, unreachable, Failure: null) { TheListIsOld = isOld };

        // Null when what is left of the wait ran out first.
        async Task<TabsAnswer?> withinAsync(string action, int? index)
        {
            try
            {
                return await AskAsync(live, action, index, untilOver.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return null;
            }
        }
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
    public static string Note(BrowserStart start, string browser = "Firefox")
    {
        ArgumentNullException.ThrowIfNull(start);

        switch (start.Outcome)
        {
            case BrowserStartOutcome.DidNotStart:
                return $"this resume started a new browser server, and its browser did not start: {start.Failure}. "
                    // That call acts on the blank page, because nothing has tidied the tabs by then.
                    + "The next browser call starts it again and acts on the blank page it starts on. "
                    + $"A tab {browser} reopens appears in browser_tabs once it is up, with the blank page beside it.";

            case BrowserStartOutcome.NothingToReopen:
                return $"this resume started the browser. {browser} had no tabs of this session to reopen, so the browser shows one blank page.";

            case BrowserStartOutcome.NothingCameUp when start.TheListIsOld:
                return $"this resume started the browser, and BrowserAI got no new list of its tabs in time, so it does not know whether {browser} reopened those of the session's last run. "
                    + "Call browser_tabs to list them. The blank page the browser starts on can still be the current tab.";

            case BrowserStartOutcome.NothingCameUp:
                return $"this resume started the browser, and no tab of the session's last run had come up after {SessionErrors.Duration(SessionTimes.TabRestoreWait)}, so the browser shows the blank page it starts on. "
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
            _ = text.Append("tabs of the session's last run. ").Append(start.Unanswered switch
            {
                CloseAction => "BrowserAI asked the browser to close the blank page it starts on and got no answer in time, so that page can be gone, and every index one lower. Call browser_tabs to see which tabs are open. Before that they were:\n",
                SelectAction => "BrowserAI closed nothing. It asked the browser to make a reopened tab the current one and got no answer in time, so call browser_tabs to see which tab is current. Before that the tabs were:\n",
                _ => "BrowserAI closed nothing, so the tabs are:\n",
            });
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

        if (start is { TheListIsOld: true, Unanswered: null })
        {
            _ = text.Append("That is the last list BrowserAI got, and a newer one did not come in time. Call browser_tabs before you use an index.\n");
        }

        return text
            .Append("Browser calls act on the current tab until browser_tabs selects another. Refs from earlier snapshots do not carry over: take a browser_snapshot before you act.")
            .ToString();
    }

    /// <summary>
    /// What a resume says when the <see cref="SessionTimes.BrowserStartCap"/> of its whole opening ran out while its
    /// browser started, without the <c>NOTE: </c> prefix. The browser server has answered by then, and what came before
    /// the start can have used up most of that time.
    /// </summary>
    /// <param name="browserIsUp">
    /// Whether BrowserAI saw the browser up. It looks once the first list of the tabs is there, and a tab that hangs keeps
    /// that list back, so a browser that was not seen can be running.
    /// </param>
    public static string OutOfTime(bool browserIsUp) =>
        $"this resume started a new browser server, which answered, but {(browserIsUp ? "the tabs of its browser were not settled" : "BrowserAI had not seen its browser come up")} when the {SessionErrors.Duration(SessionTimes.BrowserStartCap)} for the whole opening were over, so BrowserAI stopped waiting and does not know {(browserIsUp ? string.Empty : "whether that browser runs, or ")}which tabs are open. "
            + $"If the next browser call gets no answer either, call {SessionToolSurface.Close} and then {SessionToolSurface.Resume}, which starts another one.";

    private static void Say(LiveSession live, TimeSpan elapsed, int tabs, bool closed)
    {
        if (live.Logger.IsEnabled(LogLevel.Information))
        {
            TabRestoreLog.Started(live.Logger, live.Location.FullPath, elapsed, tabs, closed);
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

        var (text, failure) = SaidBy(answer);

        return new TabsAnswer(failure is null ? UpstreamTab.ParseList(text) : [], failure);
    }

    /// <summary>
    /// What a tool of Playwright's answered, and the first line of what went wrong when it did not do what it was asked.
    /// </summary>
    internal static (string Text, string? Failure) SaidBy(ChildAnswer answer)
    {
        if (answer.Response?.Result is not JsonObject result)
        {
            return (string.Empty, FirstLine(answer.ProtocolFailure?.Message ?? answer.TransportFailure?.Message ?? "the browser server gave no answer"));
        }

        var text = WireJson.TextOf(result);

        return (text, WireJson.Value<bool>(result["isError"]) is true ? FirstLine(text) : null);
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

/// <summary>
/// Log messages for the start of a session's browser by its resume. Event ids start at 7301.
/// </summary>
internal static partial class TabRestoreLog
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
        EventId = 7306,
        Level = LogLevel.Warning,
        Message = "The resume of the session at {Session} stopped waiting for its browser, because the {Limit} for the whole opening were over. BrowserAI had seen it up: {BrowserIsUp}. The calls that waited for it go on.")]
    public static partial void OutOfTime(ILogger logger, string session, bool browserIsUp, TimeSpan limit);

    [LoggerMessage(
        EventId = 7307,
        Level = LogLevel.Warning,
        Message = "The resume of the session at {Session} asked its browser server to {Action} a tab and got no answer within the {Limit} that the tabs have to come back, so it is not known whether that was done.")]
    public static partial void ActionNotAnswered(ILogger logger, string session, string action, TimeSpan limit);

    [LoggerMessage(
        EventId = 7304,
        Level = LogLevel.Information,
        Message = "The caller of browserai_resume on the session at {Session} stopped waiting while its browser was starting; the start goes on, and the session stays open.")]
    public static partial void CallerLeftTheStart(ILogger logger, string session);
}
