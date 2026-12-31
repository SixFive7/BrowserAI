// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Relay;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A resume of a Firefox session starts the browser itself. Playwright's blank page comes first,
/// Firefox's session restore beside it, and the blank page is closed once a reopened tab is up. The
/// answer says what came back.
/// </summary>
/// <remarks>
/// The rig's double answers <c>browser_tabs</c> as upstream does (<see cref="FakeFirefoxTabs"/>).
/// One test runs a real Firefox, because only that can show a launch that stalls.
/// </remarks>
internal sealed partial class TabRestoreTests
{
    /// <summary>A page a restore reopens, as the double lists it.</summary>
    private static readonly (string Title, string Url) Reopened = ("Reopened page", "http://127.0.0.1:54321/reopened?tab=1");

    /// <summary>
    /// A page whose server has ended, as the double lists it: under its own address. The title is
    /// the one a Dutch Firefox gives its error page, because the title must not be what tells it
    /// apart.
    /// </summary>
    private static readonly (string Title, string Url) Unreachable = ("Probleem bij het laden van de pagina", "http://127.0.0.1:54322/gone?tab=1");

    [Test]
    public async Task TheTabListIsReadTheWayUpstreamWritesIt()
    {
        var tabs = UpstreamTab.ParseList(
            "### Result\n"
            + "- 0: (current) [](about:blank)\n"
            + "- 1: [A [bracketed] title](http://127.0.0.1:1/a?b=1)\n"
            + "- 2: [Gone](http://127.0.0.1:2/) [crashed]\n"
            + "- x: [not](a tab)\n"
            + "### Page\n");

        await Assert.That(tabs.Count).IsEqualTo(3);

        await Assert.That(tabs[0]).IsEqualTo(new UpstreamTab(0, IsCurrent: true, Title: string.Empty, Url: "about:blank", Crashed: false));
        await Assert.That(tabs[1]).IsEqualTo(new UpstreamTab(1, IsCurrent: false, Title: "A [bracketed] title", Url: "http://127.0.0.1:1/a?b=1", Crashed: false));
        await Assert.That(tabs[2]).IsEqualTo(new UpstreamTab(2, IsCurrent: false, Title: "Gone", Url: "http://127.0.0.1:2/", Crashed: true));

        // An answer whose tabs changed while it was built holds two lists, and the later one
        // counts.
        var later = UpstreamTab.ParseList(
            "### Result\n"
            + "- 0: (current) [](about:blank)\n"
            + "### Open tabs\n"
            + "- 0: (current) [](about:blank)\n"
            + "- 1: []()\n"
            + "### Page\n"
            + "- Page URL: about:blank\n");

        await Assert.That(later.Select(tab => tab.Line)).IsEquivalentTo(["- 0: (current) [](about:blank)", "- 1: []()"]);

        // Written back the way upstream writes it, so a caller can match the two lists.
        await Assert.That(tabs[0].Line).IsEqualTo("- 0: (current) [](about:blank)");
        await Assert.That(tabs[2].Line).IsEqualTo("- 2: [Gone](http://127.0.0.1:2/) [crashed]");

        // A title that held a line break is one line in the answer.
        await Assert.That(new UpstreamTab(3, false, "two\nlines", "http://127.0.0.1:3/", false).Line).IsEqualTo("- 3: [two lines](http://127.0.0.1:3/)");
    }

    [Test]
    public async Task TheBlankPageGoesOnlyWhenItIsFirstAndAReopenedTabIsListed()
    {
        static List<UpstreamTab> listing(params string[] urls) =>
            [.. urls.Select((url, index) => new UpstreamTab(index, index is 0, string.Empty, url, Crashed: false))];

        await Assert.That(TabRestore.TheBlankPageCanGo(listing("about:blank"), out _)).IsFalse();
        await Assert.That(TabRestore.TheBlankPageCanGo(listing("http://127.0.0.1:1/", "about:blank"), out _)).IsFalse();

        await Assert.That(TabRestore.TheBlankPageCanGo(listing("about:blank", "http://127.0.0.1:1/"), out var one)).IsTrue();
        await Assert.That(one).IsEqualTo(1);

        // A blank tab the last run left open is reopened too, and is passed over for a page.
        await Assert.That(TabRestore.TheBlankPageCanGo(listing("about:blank", "about:blank", "http://127.0.0.1:1/"), out var two)).IsTrue();
        await Assert.That(two).IsEqualTo(2);

        await Assert.That(TabRestore.TheBlankPageCanGo(listing("about:blank", "about:blank"), out var blank)).IsTrue();
        await Assert.That(blank).IsEqualTo(1);

        // A tab without an address is still being made, so nothing goes before it has one.
        await Assert.That(TabRestore.TheBlankPageCanGo(listing("about:blank", string.Empty), out _)).IsFalse();
        await Assert.That(TabRestore.TheBlankPageCanGo(listing("about:blank", "http://127.0.0.1:1/", string.Empty), out _)).IsFalse();
    }

    /// <summary>
    /// A reopened tab that comes up while the child is answering is listed twice and has no address
    /// yet. Read as one list, it would be asked for at an index that is not there, and the blank
    /// page would stay.
    /// </summary>
    /// <param name="another">
    /// Whether another tab came up with it, which has its address at once.
    /// </param>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AFirefoxTabThatComesUpWhileTheChildAnswersIsWaitedForAndNamedOnce(bool another)
    {
        // Lists without an address for longer than the list has to stay the same.
        var bare = (int)(SessionTimes.TabRestoreQuiet / SessionTimes.TabRestorePoll) + 4;
        var tabs = new FakeFirefoxTabs(another ? [Unreachable, Reopened] : [Reopened], listsWithoutAnAddress: bare);
        var text = await ResumedByTheClockAsync(tabs, "restore-between");

        await Assert.That(text).Contains($"this resume started the browser, and Firefox's session restore reopened {(another ? "2 tabs" : "1 tab")}. The blank page the browser starts on was closed");
        await Assert.That(text).Contains(new UpstreamTab(another ? 1 : 0, IsCurrent: !another, Reopened.Title, Reopened.Url, Crashed: false).Line);
        await Assert.That(text.Split("  - 0:").Length - 1).IsEqualTo(1).Because(text);
        await Assert.That(tabs.Actions.Where(action => action is not "list")).IsEquivalentTo(["select 1", "close 0"]);
    }

    [Test]
    public async Task AFirefoxTabThatNeverGetsAnAddressIsNotSaidToHaveComeUp()
    {
        var tabs = new FakeFirefoxTabs([Reopened], listsWithoutAnAddress: 1_000_000);
        var text = await ResumedByTheClockAsync(tabs, "restore-no-address");

        await Assert.That(text).Contains($"no tab of the session's last run had come up after {SessionErrors.Duration(SessionTimes.TabRestoreWait)}, so the browser shows the blank page it starts on.");
        await Assert.That(tabs.Actions.Where(action => action is not "list")).IsEmpty();
    }

    /// <summary>
    /// Tabs come up one by one, and on a busy PC the next one takes as much longer as the browser itself did. A browser
    /// that started at once, or in less time than the next tab needs, is not waited for that long.
    /// </summary>
    /// <param name="start">How long the browser needed to start, as a part of <see cref="SessionTimes.TabRestoreQuiet"/>.</param>
    /// <param name="waited">
    /// Whether the last tab is waited for. One that is comes so late that nearly the whole start is needed for it, and one
    /// that is not comes after three times that wait.
    /// </param>
    [Test]
    [Arguments(6, true)]
    [Arguments(1.5, false)]
    [Arguments(0, false)]
    public async Task ATabThatComesUpLateIsWaitedForAsLongAsTheBrowserNeededToStart(double start, bool waited)
    {
        var late = SessionTimes.TabRestoreQuiet * (waited ? 5 : 3);
        var tabs = new FakeFirefoxTabs([Reopened, Unreachable], listsBeforeTheLastTab: (int)(late / SessionTimes.TabRestorePoll));
        var text = await ResumedByTheClockAsync(tabs, $"restore-late-{waited}", start: start > 0 ? SessionTimes.TabRestoreQuiet * start : null);

        await Assert.That(text).Contains($"Firefox's session restore reopened {(waited ? "2 tabs" : "1 tab")}.");
        await Assert.That(text.Contains(Unreachable.Url, StringComparison.Ordinal)).IsEqualTo(waited).Because(text);
    }

    /// <summary>
    /// Playwright asks every tab for its title, and a tab that hangs does not answer. The resume then says what the list
    /// before had, once its wait is over, and names what it asked for and does not know the end of.
    /// </summary>
    /// <remarks>
    /// The first lists hold the blank page alone, which takes a third of the wait, and the one after them the reopened tab
    /// too. Then come the choice of that tab, the end of the blank page and more lists. The clock moves to the end of the
    /// wait that began with the first list and no further, so a wait that one of them gets for itself shows as no answer.
    /// </remarks>
    /// <param name="answered">How many calls of the tabs tool are answered after the first lists before one is not.</param>
    /// <param name="last">The last one, which gets no answer.</param>
    /// <param name="says">What the resume says of the tabs.</param>
    [Test]
    [Arguments(0, "list", "BrowserAI got no new list of its tabs in time, so it does not know whether Firefox reopened those of the session's last run. Call browser_tabs to list them.")]
    [Arguments(1, "select 1", "reopened tabs of the session's last run. BrowserAI closed nothing. It asked the browser to make a reopened tab the current one and got no answer in time, so call browser_tabs to see which tab is current.")]
    [Arguments(2, "close 0", "reopened tabs of the session's last run. BrowserAI asked the browser to close the blank page it starts on and got no answer in time, so that page can be gone, and every index one lower. Call browser_tabs to see which tabs are open.")]
    [Arguments(4, "list", "Firefox's session restore reopened 1 tab. The blank page the browser starts on was closed, so the tabs are:")]
    public async Task ATabThatHangsWhileTheTabsComeBackHoldsTheResumeNoLongerThanItsWait(int answered, string last, string says)
    {
        var early = (int)(SessionTimes.TabRestoreWait / 3 / SessionTimes.TabRestorePoll);
        var clock = new ManualClock();
        var tabs = new FakeFirefoxTabs([Reopened], listsBeforeTheRestore: early);
        var hangs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var looks = 0;
        var secondList = 0L;

        var behaviour = new FakeToolBehaviour
        {
            RawResultFor = tabs.Answer,
            HoldFor = () =>
            {
                var call = Interlocked.Increment(ref calls);

                if (call is 2)
                {
                    Volatile.Write(ref secondList, clock.GetTimestamp());
                }

                if (call <= early + answered)
                {
                    return Task.CompletedTask;
                }

                _ = asked.TrySetResult();

                return hangs.Task;
            },
        };

        // The look at the error pages would hang too, and is not to be taken once the wait is over.
        var look = new FakeToolBehaviour
        {
            HoldFor = () =>
            {
                _ = Interlocked.Increment(ref looks);
                return hangs.Task;
            },
        };

        await using var sessions = await FirefoxRigAsync(behaviour, look, clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await ClosedFirefoxSessionAsync(sessions, rig, "restore-hanging-tab", holdsASession: true);
        var resumed = rig.Client.SendAsync("tools/call", Call(SessionToolSurface.Resume, ResumeArguments(directory)));

        try
        {
            await AnsweredByTheClockAsync(clock, asked.Task, "the resume never asked for what hangs");

            MoveToTheEndOfTheWait(clock, Volatile.Read(ref secondList));

            var answer = (await resumed.WaitAsync(TestDefaults.InProcessHang)).Result;
            var text = TextOf(answer);

            await Assert.That((bool?)answer?["isError"]).IsNotEqualTo(true).Because(text);
            await Assert.That(text).Contains(says);

            // Only what is known: a page that may be gone is not said to be closed, and no old list is said to be of now.
            await Assert.That(text.Contains("The blank page the browser starts on was closed", StringComparison.Ordinal)).IsEqualTo(answered is 4).Because(text);
            await Assert.That(text.Contains("so the browser shows the blank page", StringComparison.Ordinal)).IsFalse().Because(text);
            await Assert.That(text.Contains("That is the last list BrowserAI got, and a newer one did not come in time.", StringComparison.Ordinal)).IsEqualTo(answered is 4).Because(text);

            // And nothing more was asked of a browser server that does not answer.
            await Assert.That(calls).IsEqualTo(early + answered + 1);
            await Assert.That(looks).IsEqualTo(0);
        }
        finally
        {
            hangs.SetResult();
        }

        await WaitUntilAsync(() => tabs.Actions.Count > early + answered, "the call that hung never came to its end");
        await Assert.That(tabs.Actions[^1]).IsEqualTo(last);
    }

    /// <summary>
    /// A person can close the blank page in the browser's window while the resume makes a reopened tab the current one.
    /// The first tab is one of the session's then, and stays. With one reopened tab there is no tab left at the number that
    /// was asked for, so the browser server refuses it, and the list from before it is not what is open.
    /// </summary>
    /// <param name="reopened">How many tabs come back.</param>
    [Test]
    [Arguments(1)]
    [Arguments(2)]
    public async Task ABlankPageThatIsGoneBeforeTheResumeClosesItCostsNoTabOfTheSession(int reopened)
    {
        (string Title, string Url)[] all = [Reopened, Unreachable];
        var tabs = new FakeFirefoxTabs(all[..reopened], blankPageGoesAtTheSelect: true);
        var text = await ResumedByTheClockAsync(tabs, $"restore-blank-gone-{reopened}");

        await Assert.That(tabs.Actions.Where(static action => action is not "list")).IsEquivalentTo(["select 1"]);
        await Assert.That(tabs.Now.Tabs.Select(static tab => tab.Url)).IsEquivalentTo(all[..reopened].Select(static tab => tab.Url));
        await Assert.That(text).Contains("Firefox's session restore reopened tabs of the session's last run. BrowserAI closed nothing, so the tabs are:\n");
        await Assert.That(text).Contains(new UpstreamTab(0, IsCurrent: reopened is 1, Reopened.Title, Reopened.Url, Crashed: false).Line);
        await Assert.That(text).DoesNotContain("about:blank");
        await Assert.That(text).DoesNotContain("That is the last list BrowserAI got");
    }

    /// <summary>
    /// What a resume says of its browser is read from the disk before it answers, and that takes a while on a busy PC. A
    /// browser server that ends in that time leaves nothing that is ready, also where the resume started the browser.
    /// </summary>
    [Test]
    public async Task AResumeWhoseBrowserServerEndsAfterTheStartDoesNotSayThatTheSessionIsReady()
    {
        var tabs = new FakeFirefoxTabs([Reopened]);
        var made = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holds = false;

        await using var sessions = await FirefoxRigAsync(tabs.Behaviour(), tabs.DocumentRead());
        await using var rig = await SessionHostRig.StartAsync(sessions, environment => environment with
        {
            BeforeAnOpeningIsAnswered = () =>
            {
                if (!Volatile.Read(ref holds))
                {
                    return Task.CompletedTask;
                }

                _ = made.TrySetResult();
                return goOn.Task;
            },
        });

        var client = await rig.ConnectAsync("a client whose browser server ends after the start");
        var directory = Path.Combine(sessions.Root, "restore-ends-after-the-start");
        var opening = ResumeArguments(directory);

        _ = opening.Remove("why");
        opening["purpose"] = "the Firefox session a resume starts the browser of";
        opening["browser"] = ProvisionedBrowsers.Firefox;

        var opened = await client.CallAsync(SessionToolSurface.Init, opening);

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

        _ = await client.CallAsync(SessionToolSurface.Close, new JsonObject { ["session"] = directory, ["why"] = "the suite closing the session so a resume opens it again" });
        await File.WriteAllBytesAsync(Path.Combine(directory, SessionLayout.ProfileFolderName, TabRestore.FirefoxSessionFiles[0]), "mozLz40\0"u8.ToArray());

        Volatile.Write(ref holds, true);

        var resuming = client.CallAsync(SessionToolSurface.Resume, ResumeArguments(directory));

        try
        {
            await made.Task.WaitAsync(TestDefaults.InProcessHang);

            // The browser is up and its blank page gone, so the start itself is over.
            await Assert.That(tabs.Actions).Contains("close 0");

            var server = rig.Host.Sessions.Find(directory)!.Child;

            await Assert.That(server.ChildHasGone).IsFalse();
            await sessions.SessionChildren[^1].DisposeAsync();
            await WaitUntilAsync(() => server.ChildHasGone, "the end of the browser server was never noticed");
        }
        finally
        {
            Volatile.Write(ref holds, false);
            goOn.SetResult();
        }

        var resumed = await resuming.WaitAsync(TestDefaults.InProcessHang);
        var text = TextOf(resumed);

        await Assert.That((bool?)resumed["isError"]).IsTrue().Because(text);
        await Assert.That(text).StartsWith($"The session at '{SessionPath.For(directory).FullPath}' was opened, and it was closed again before this call was answered, so no browser is open in it. ");
        await Assert.That(text).DoesNotContain("Session ready");
        await Assert.That((await RecordedSession.SettledRowAsync(directory, SessionToolSurface.Resume)).Outcome).IsEqualTo(SessionStore.Failed);
    }

    /// <summary>
    /// Resumes a closed session while the session's clock is moved one poll at a time, and returns
    /// the text of the answer, which is no refusal.
    /// </summary>
    /// <param name="tabs">The tabs of its Firefox.</param>
    /// <param name="name">The session's folder.</param>
    /// <param name="start">How long the browser takes to start, or nothing.</param>
    private static async Task<string> ResumedByTheClockAsync(FakeFirefoxTabs tabs, string name, TimeSpan? start = null)
    {
        var clock = new ManualClock();

        await using var sessions = await FirefoxRigAsync(start is { } needed ? tabs.SlowToStart(needed, clock) : tabs.Behaviour(), tabs.DocumentRead(), clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await ClosedFirefoxSessionAsync(sessions, rig, name, holdsASession: true);

        // Followed to its end, because a slow start and the wait for its tabs together outlast the call's first answer.
        var resumed = rig.Client.SendAsync("tools/call", Call(SessionToolSurface.Resume, ResumeArguments(directory)));

        await AnsweredByTheClockAsync(clock, resumed, "the resume never answered, however far the clock was moved");

        var answer = (await resumed).Result;
        var text = TextOf(answer);

        await Assert.That((bool?)answer?["isError"]).IsNotEqualTo(true).Because(text);

        return text;
    }

    /// <summary>
    /// Asked of the shipped tool list and verdicts. The start sends both tools to the child without
    /// asking for a verdict, so a rename upstream or a denied tool would leave a resume that starts
    /// nothing.
    /// </summary>
    [Test]
    public async Task TheToolsTheStartCallsAreUpstreamsOwnAndAllowed()
    {
        var surface = await UpstreamSurface.DefaultSurfaceAsync();

        foreach (var tool in new[] { TabRestore.TabsTool, TabRestore.RunCodeTool })
        {
            await Assert.That(surface).Contains(tool);
            await Assert.That(RepositoryVerdicts.Committed.Decide(tool).IsAllowed).IsTrue().Because(tool);
        }
    }

    [Test]
    public async Task TheDocumentReadIsMatchedToTheTabListAndOnlyTheErrorPageMarksATab()
    {
        static UpstreamTab tabAt(int index, string url) => new(index, index is 0, "a title in any language", url, Crashed: false);

        var pages = FirefoxErrorPages.ParsePages(
            "### Result\n"
            + "[{\"url\":\"http://127.0.0.1:1/\",\"documentURI\":\"about:neterror?e=connectionFailure\"},"
            + "{\"url\":\"http://127.0.0.1:2/\",\"documentURI\":\"http://127.0.0.1:2/\"},"
            + "{\"url\":\"http://127.0.0.1:3/\",\"documentURI\":null}]\n"
            + "### Page\n- Page URL: http://127.0.0.1:1/");

        await Assert.That(pages.Count).IsEqualTo(3);

        // In the same order: by position.
        await Assert.That(FirefoxErrorPages.Match([tabAt(0, "http://127.0.0.1:1/"), tabAt(1, "http://127.0.0.1:2/"), tabAt(2, "http://127.0.0.1:3/")], pages))
            .IsEquivalentTo([0]);

        // In another order, or with a tab the read did not see: by address.
        await Assert.That(FirefoxErrorPages.Match([tabAt(0, "http://127.0.0.1:2/"), tabAt(1, "http://127.0.0.1:1/")], pages))
            .IsEquivalentTo([1]);
        await Assert.That(FirefoxErrorPages.Match([tabAt(0, "http://127.0.0.1:9/")], pages).Count).IsEqualTo(0);

        // An answer that holds no list marks nothing.
        await Assert.That(FirefoxErrorPages.ParsePages("### Error\nTimeoutError: something").Count).IsEqualTo(0);
    }

    [Test]
    [Arguments("""[{"url":"u","documentURI":"d"}]""", "u d")]
    [Arguments("""[{"url":7,"documentURI":7},{"url":null},{},null]""", " (none), (none), (none), (none)")]
    [Arguments("""[7]""", " (none)")]
    [Arguments("""[{"url":"\ud83d"}]""", " (none)")]
    [Arguments("""[{"url":"u","documentURI":"\ud83d"},{"url":"v","documentURI":"d"}]""", "u (none),v d")]
    public async Task AnOddMemberInTheDocumentReadIsNoAddress(string list, string reads) =>
        await Assert.That(await Json.ReadingAsync(() => string.Join(',', FirefoxErrorPages.ParsePages("### Result\n" + list).Select(static page => $"{page.Url} {page.DocumentUri ?? "(none)"}"))))
            .IsEqualTo(reads);

    [Test]
    public async Task AResumedFirefoxSessionStartsItsBrowserClosesTheBlankPageAndSaysWhatCameBack()
    {
        var tabs = new FakeFirefoxTabs([Reopened, Unreachable], errorPages: [Unreachable.Url]);

        // By the clock, because the read of the error pages has a time limit, and one that is late marks no tab.
        var text = await ResumedByTheClockAsync(tabs, "restore-reopened");

        // Start the browser, list until the reopened tabs are up, make the first reopened tab
        // current, close the blank page: in that order.
        var actions = tabs.Actions.ToList();

        await Assert.That(actions[0]).IsEqualTo("list");
        await Assert.That(actions).Contains("select 1");
        await Assert.That(actions.IndexOf("close 0")).IsEqualTo(actions.IndexOf("select 1") + 1);

        var (left, current) = tabs.Now;

        await Assert.That(left.Select(tab => tab.Url)).IsEquivalentTo([Reopened.Url, Unreachable.Url]);
        await Assert.That(left[current].Url).IsEqualTo(Reopened.Url);

        // And the answer says so, in the child's own lines.
        await Assert.That(text).Contains("this resume started the browser, and Firefox's session restore reopened 2 tabs. The blank page the browser starts on was closed");
        await Assert.That(text).Contains(new UpstreamTab(0, IsCurrent: true, Reopened.Title, Reopened.Url, Crashed: false).Line);
        await Assert.That(text).Contains($"{new UpstreamTab(1, IsCurrent: false, Unreachable.Title, Unreachable.Url, Crashed: false).Line} -- Firefox's error page: nothing answered at this address");
        await Assert.That(text).DoesNotContain($"({Reopened.Url}) -- Firefox's error page");
        await Assert.That(text).DoesNotContain(SessionAnswers.WhatTheFirstBrowserCallReopens);

        // Which tabs show the error page is read once, for all tabs together.
        await Assert.That(tabs.DocumentReads).IsEqualTo(1);

        // The resume made the session, so it is not told it is driving somebody else's.
        await Assert.That(text).DoesNotContain("this connection did not create");
    }

    /// <summary>
    /// The tab list is one block of text, so half a character in one title must not keep the rest
    /// of it from being read.
    /// </summary>
    [Test]
    public async Task AReopenedTabWhoseTitleIsCutInACharacterIsListedLikeAnyOther()
    {
        const string Cut = "CUTHERE";

        var tabs = new FakeFirefoxTabs([(Cut, Reopened.Url)]);
        var halved = new FakeToolBehaviour { RawResultFor = arguments => tabs.Answer(arguments).Replace(Cut, @"cut \ud83d", StringComparison.Ordinal) };

        await using var sessions = await FirefoxRigAsync(halved, tabs.DocumentRead());
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await ClosedFirefoxSessionAsync(sessions, rig, "restore-halved", holdsASession: true);
        var resumed = await ResumeAsync(rig, directory);
        var text = TextOf(resumed);

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(text);
        await Assert.That(tabs.Actions).Contains("close 0");
        await Assert.That(text).Contains(new UpstreamTab(0, IsCurrent: true, "cut \uFFFD", Reopened.Url, Crashed: false).Line);
    }

    [Test]
    public async Task AFirefoxResumeWithNothingToReopenReadsTheTabsOnceAndClosesNothing()
    {
        var tabs = new FakeFirefoxTabs([Reopened]);

        await using var sessions = await FirefoxRigAsync(tabs.Behaviour(), tabs.DocumentRead());
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await ClosedFirefoxSessionAsync(sessions, rig, "restore-nothing", holdsASession: false);
        var text = TextOf(await ResumeAsync(rig, directory));

        await Assert.That(tabs.Actions).IsEquivalentTo(["list"]);
        await Assert.That(tabs.DocumentReads).IsEqualTo(0);
        await Assert.That(text).Contains("Firefox had no tabs of this session to reopen, so the browser shows one blank page.");
    }

    /// <summary>
    /// Windows can fail for a moment to list the processes of the browser server, or to say which one is the browser itself.
    /// The browser is looked for once more when the start is over: a person can work in its window without a call after it,
    /// and that has to count.
    /// </summary>
    /// <param name="theListFails">Whether it is the list that fails, or the look for the browser in it.</param>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ABrowserThatIsNotFoundAsItComesUpIsLookedForOnceMore(bool theListFails)
    {
        var counts = 0;
        var looks = 0;
        var listed = false;

        await using var sessions = await FirefoxRigAsync(new FakeFirefoxTabs([Reopened]).Behaviour());
        await using var rig = await SessionHostRig.StartAsync(sessions, environment => environment with
        {
            BrowserIsOpen = child =>
            {
                var up = environment.BrowserIsOpen(child);

                // The first question that finds a browser is the one after the first answer with the tabs.
                if (up && Interlocked.Increment(ref counts) is 1)
                {
                    listed = sessions.SessionChildren[^1].FramesSent.Any(static frame => Encoding.UTF8.GetString(frame).Contains("about:blank", StringComparison.Ordinal));

                    if (theListFails)
                    {
                        throw new System.ComponentModel.Win32Exception(5);
                    }
                }

                return up;
            },
            WatchTheBrowser = (child, executable, ended) => Interlocked.Increment(ref looks) is 1 && !theListFails ? null : environment.WatchTheBrowser(child, executable, ended),
        });

        var client = await rig.ConnectAsync("the client that resumes a visible Firefox");
        var directory = Path.Combine(sessions.Root, "looked-for-once-more");
        var resume = ResumeArguments(directory);

        resume["headed"] = true;

        var init = (JsonObject)resume.DeepClone();

        _ = init.Remove("why");
        init["purpose"] = "a visible Firefox that a resume starts";
        init["browser"] = ProvisionedBrowsers.Firefox;

        foreach (var (tool, arguments) in new (string Tool, JsonObject Arguments)[]
        {
            (SessionToolSurface.Init, init),
            (SessionToolSurface.Close, new JsonObject { ["session"] = directory, ["why"] = "the suite closing it, so that a resume starts the browser" }),
            (SessionToolSurface.Resume, resume),
        })
        {
            var answer = await client.CallAsync(tool, arguments);

            await Assert.That((bool?)answer["isError"]).IsNotEqualTo(true).Because(TextOf(answer));
        }

        await Assert.That(listed).IsTrue().Because("the first question came before the browser server had listed the tabs");
        await Assert.That(sessions.SessionChildren[^1].IsWatched).IsTrue();
        await Assert.That(looks).IsEqualTo(theListFails ? 1 : 2);

        // It runs for a visible session whose browser is watched, and tells it that a person used its window.
        await Assert.That(sessions.Desktop.CheckIsRunning).IsTrue();
    }

    /// <summary>The start fails, as an error of the tool and as an error of the protocol.</summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AFirefoxResumeWhoseBrowserDoesNotStartSaysWhatTheBrowserServerAnswered(bool theToolSaysSo)
    {
        const string Said = "TimeoutError: async initializeServer: Timeout 180000ms exceeded.\nCall log:\n  - <launching> firefox.exe";

        var failing = theToolSaysSo
            ? new FakeToolBehaviour { RawResult = FakeFirefoxTabs.Error(Said) }
            : new FakeToolBehaviour { ErrorCode = -32603, ErrorMessage = Said };

        await using var sessions = await FirefoxRigAsync(failing);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await ClosedFirefoxSessionAsync(sessions, rig, "restore-failed", holdsASession: true);
        var resumed = await ResumeAsync(rig, directory);
        var text = TextOf(resumed);

        // The session is open: the resume did what it is for, and its browser is the next call's to start.
        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(text);
        await Assert.That(text).Contains(
            $"its browser did not start: {(theToolSaysSo ? string.Empty : "Request failed (remote): ")}TimeoutError: async initializeServer: Timeout 180000ms exceeded. The next browser call starts it again and acts on the blank page it starts on. "
            + "A tab Firefox reopens appears in browser_tabs once it is up, with the blank page beside it.");
        await Assert.That(sessions.SessionChildren[^1].ToolCallsReceived.Count(tool => tool == TabRestore.TabsTool)).IsEqualTo(1);

        // The browser that failed can still be ending. Its end would close the session, and the next call would be refused.
        await Assert.That(sessions.SessionChildren[^1].BrowserIsOpen).IsTrue();
        await Assert.That(sessions.SessionChildren[^1].IsWatched).IsFalse();
    }

    [Test]
    public async Task ACallMadeWhileTheResumeStartsTheBrowserWaitsForTheStart()
    {
        var tabs = new FakeFirefoxTabs([Reopened]);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await FirefoxRigAsync(tabs.Behaviour(held.Task), tabs.DocumentRead());
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await ClosedFirefoxSessionAsync(sessions, rig, "restore-gate", holdsASession: true);
        var children = sessions.SessionChildren.Count;

        var resumeId = await rig.Client.BeginAsync("tools/call", Call(SessionToolSurface.Resume, ResumeArguments(directory)));

        // The resume's first list is held inside the new child, so the start is running.
        await WaitUntilAsync(
            () => sessions.SessionChildren.Count > children && sessions.SessionChildren[^1].ToolCallsReceived.Contains(TabRestore.TabsTool),
            "the resume never asked its new child for the tabs");

        var child = sessions.SessionChildren[^1];

        var navigateId = await rig.Client.BeginAsync("tools/call", Call("browser_navigate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite calling while the resume is still starting the browser",
            ["url"] = "data:text/html,<h1>after</h1>",
        }));

        await WaitUntilAsync(
            () => rig.Logs.Logged("waits for the session's resume to finish starting its browser") || child.ToolCallsReceived.Contains("browser_navigate"),
            "the call neither reached the child nor said it was waiting");

        await Assert.That(child.ToolCallsReceived).DoesNotContain("browser_navigate")
            .Because("the call reached the child while the resume was still starting the browser");

        held.SetResult();

        // Both answers at once: the call goes on as soon as the start ends, so its answer can come
        // before the resume's, which is written after the start.
        var answers = await rig.Client.AwaitManyAsync([resumeId, navigateId]);
        var resumed = answers.Single(answer => answer.Id == resumeId).Envelope;
        var navigated = answers.Single(answer => answer.Id == navigateId).Envelope;

        await Assert.That((bool?)resumed["result"]?["isError"]).IsNotEqualTo(true).Because(resumed.ToJsonString());
        await Assert.That(navigated["error"]).IsNull().Because(navigated.ToJsonString());
        await Assert.That((bool?)navigated["result"]?["isError"]).IsNotEqualTo(true).Because(navigated.ToJsonString());

        var calls = child.ToolCallsReceived.ToList();

        await Assert.That(calls.IndexOf("browser_navigate")).IsGreaterThan(calls.LastIndexOf(TabRestore.TabsTool));
        await Assert.That(tabs.Actions).Contains("close 0");
    }

    /// <summary>Without the wait, the start's last list would be sent after the close.</summary>
    [Test]
    public async Task TheAgentsCloseMadeWhileTheResumeStartsTheBrowserWaitsForTheStart()
    {
        var tabs = new FakeFirefoxTabs([Reopened]);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await FirefoxRigAsync(tabs.Behaviour(held.Task), tabs.DocumentRead());
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await ClosedFirefoxSessionAsync(sessions, rig, "restore-close-gate", holdsASession: true);
        var children = sessions.SessionChildren.Count;

        var resumeId = await rig.Client.BeginAsync("tools/call", Call(SessionToolSurface.Resume, ResumeArguments(directory)));

        await WaitUntilAsync(
            () => sessions.SessionChildren.Count > children && sessions.SessionChildren[^1].ToolCallsReceived.Contains(TabRestore.TabsTool),
            "the resume never asked its new child for the tabs");

        var child = sessions.SessionChildren[^1];

        var closeId = await rig.Client.BeginAsync("tools/call", Call(SessionToolSurface.Close, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite closing while the resume is still starting the browser",
        }));

        await WaitUntilAsync(
            () => rig.Logs.Records.Any(record => record.Message.StartsWith($"'{SessionToolSurface.Close}' ", StringComparison.Ordinal)
                    && record.Message.Contains("waits for the session's resume to finish starting its browser", StringComparison.Ordinal))
                || child.ToolCallsReceived.Contains(LiveSession.BrowserCloseTool),
            "the close neither reached the child nor said it was waiting");

        await Assert.That(child.ToolCallsReceived).DoesNotContain(LiveSession.BrowserCloseTool)
            .Because("the close reached the child while the resume was still starting the browser");

        held.SetResult();

        var answers = await rig.Client.AwaitManyAsync([resumeId, closeId]);
        var resumed = answers.Single(answer => answer.Id == resumeId).Envelope;
        var closed = answers.Single(answer => answer.Id == closeId).Envelope;

        await Assert.That((bool?)resumed["result"]?["isError"]).IsNotEqualTo(true).Because(resumed.ToJsonString());
        await Assert.That((bool?)closed["result"]?["isError"]).IsNotEqualTo(true).Because(closed.ToJsonString());

        var calls = child.ToolCallsReceived.ToList();

        await Assert.That(calls.IndexOf(LiveSession.BrowserCloseTool)).IsGreaterThan(calls.LastIndexOf(TabRestore.TabsTool));
        await Assert.That(tabs.Actions).Contains("close 0");
    }

    /// <summary>
    /// A browser server can hang while it starts its browser. The resume then stops waiting after a while, and so
    /// does a close that waited for the resume, or nothing but the end of BrowserAI would free the session.
    /// </summary>
    [Test]
    public async Task ABrowserServerThatNeverAnswersTheStartHoldsTheResumeAndTheCloseForSoLongOnly()
    {
        var clock = new ManualClock();
        var tabs = new FakeFirefoxTabs([Reopened]);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await FirefoxRigAsync(tabs.Behaviour(held.Task), tabs.DocumentRead(), clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await ClosedFirefoxSessionAsync(sessions, rig, "restore-hangs", holdsASession: true);
        var children = sessions.SessionChildren.Count;

        try
        {
            var resumeId = await rig.Client.BeginAsync("tools/call", Call(SessionToolSurface.Resume, ResumeArguments(directory)));

            await WaitUntilAsync(
                () => sessions.SessionChildren.Count > children && sessions.SessionChildren[^1].ToolCallsReceived.Contains(TabRestore.TabsTool),
                "the resume never asked its new child for the tabs");

            // How the resume ends is not known yet, and its row says so.
            await Assert.That((await RecordedSession.LogOfAsync(directory)).Last(entry => entry.Tool == SessionToolSurface.Resume).Outcome).IsEqualTo(SessionStore.InFlight);

            var closeId = await rig.Client.BeginAsync("tools/call", Call(SessionToolSurface.Close, new JsonObject
            {
                ["session"] = directory,
                ["why"] = "the suite closing a session whose browser server hangs",
            }));

            await WaitUntilAsync(
                () => rig.Logs.Logged("waits for the session's resume to finish starting its browser"),
                "the close never said that it was waiting for the resume");

            // Every call is answered by then, and both say that they still run.
            clock.Advance(RelayConstants.AnswerWithin);

            var running = await rig.Client.AwaitManyAsync([resumeId, closeId]);
            string valueOf(int id) => (string)JsonNode.Parse(TextOf(running.Single(answer => answer.Id == id).Envelope["result"]?.AsObject()))!["call"]!;

            clock.Advance(SessionTimes.BrowserStartCap - RelayConstants.AnswerWithin);

            var resumed = await CallAsync(rig, SessionToolSurface.WaitForResult, new JsonObject { [SessionToolSurface.CallParameter] = valueOf(resumeId) });
            var closed = await CallAsync(rig, SessionToolSurface.WaitForResult, new JsonObject { [SessionToolSurface.CallParameter] = valueOf(closeId) });

            // The browser server answered when it was asked for its tools. Its browser can be up all the same: a tab that
            // hangs keeps the first list back too.
            await Assert.That(TextOf(resumed)).Contains(TabRestore.OutOfTime(browserIsUp: false));
            await Assert.That(TextOf(resumed)).Contains("this resume started a new browser server, which answered, but BrowserAI had not seen its browser come up when the 5 minutes for the whole opening were over, so BrowserAI stopped waiting and does not know whether that browser runs, or which tabs are open. ");
            await Assert.That((await RecordedSession.SettledRowAsync(directory, SessionToolSurface.Resume)).Outcome).IsEqualTo(SessionStore.Successful);
            await Assert.That((bool?)closed["isError"]).IsNotEqualTo(true).Because(TextOf(closed));
            await Assert.That(tabs.Actions).DoesNotContain("close 0");
        }
        finally
        {
            _ = held.TrySetResult();
        }
    }

    /// <summary>
    /// A browser server can also hang before the browser starts: at the list of its tools, or where the tabs of a phone's
    /// session are prepared. No session is open then and no close can free the folder, so the resume gives up itself.
    /// </summary>
    /// <param name="asAPhone">Whether it is the server that prepares the tabs that hangs.</param>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ABrowserServerThatHangsBeforeTheStartHoldsTheResumeForSoLongOnly(bool asAPhone)
    {
        var clock = new ManualClock();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hangs = false;

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.HoldToolsListUntil = hangs && !asAPhone ? held.Task : null;
                child.Tools[TabRestore.RunCodeTool] = new FakeToolBehaviour { HoldUntil = held.Task };
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
            },
            opensDefaultSession: false,
            clock: clock);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var path = SessionPath.For(Path.Combine(sessions.Root, "hangs-before-the-start"));

        JsonObject opening(string reason)
        {
            var arguments = ResumeArguments(path.FullPath);

            _ = arguments.Remove("why");
            arguments[reason] = "the suite opening a session whose browser server hangs";

            if (asAPhone)
            {
                arguments[RunSettingNames.Device] = "iPhone 15";
            }

            return arguments;
        }

        var opened = await CallAsync(rig, SessionToolSurface.Init, opening("purpose"));

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

        _ = await CallAsync(rig, SessionToolSurface.Close, new JsonObject { ["session"] = path.FullPath, ["why"] = "the suite closing it, so that a resume starts a browser server" });

        // What a Chromium that has run leaves, which is all that says there may be tabs.
        _ = Directory.CreateDirectory(Path.Combine(path.FullPath, SessionLayout.ProfileFolderName, "Default"));

        var children = sessions.SessionChildren.Count;

        hangs = true;

        try
        {
            var resumeId = await rig.Client.BeginAsync("tools/call", Call(SessionToolSurface.Resume, opening("why")));

            await WaitUntilAsync(
                () => sessions.SessionChildren.Count > children
                    && (asAPhone ? sessions.SessionChildren[^1].ToolCallsReceived.Contains(TabRestore.RunCodeTool) : sessions.SessionChildren[^1].MethodsReceived.Contains("tools/list")),
                "the resume never asked its new child anything");

            clock.Advance(RelayConstants.AnswerWithin);

            var running = await rig.Client.AwaitAsync(resumeId, SessionToolSurface.Resume);
            var value = (string)JsonNode.Parse(TextOf(running.Result))!["call"]!;

            clock.Advance(SessionTimes.BrowserStartCap - RelayConstants.AnswerWithin);

            var resumed = await CallAsync(rig, SessionToolSurface.WaitForResult, new JsonObject { [SessionToolSurface.CallParameter] = value }).WaitAsync(TestDefaults.InProcessHang);
            var row = (await RecordedSession.LogOfAsync(path)).Last(entry => entry.Tool == SessionToolSurface.Resume);

            var why = $"The opening was not done after 5 minutes, and BrowserAI still waited for {(asAPhone ? "the browser that prepares the tabs of a phone or a tablet" : "the browser server to list its tools")}.";

            await Assert.That((bool?)resumed["isError"]).IsTrue().Because(TextOf(resumed));
            await Assert.That(TextOf(resumed)).IsEqualTo(SessionErrors.BrowserRuntimeDidNotStart(path.FullPath, why));
            await Assert.That((row.Outcome, row.Failure)).IsEqualTo((SessionStore.Failed, why));
            await Assert.That(SessionLock.ProbeLiveness(path).State).IsEqualTo(SessionLiveness.NotHeld);
            await WaitUntilAsync(() => sessions.SessionChildren[^1].HasStopped, "the browser server that hung was never ended");
        }
        finally
        {
            _ = held.TrySetResult();
        }
    }

    /// <summary>
    /// A caller can stop waiting before its session is open. The session's log then says so, or the call would read as
    /// one that is still running or whose BrowserAI ended.
    /// </summary>
    /// <param name="tool">The tool that opens the session.</param>
    [Test]
    [Arguments(SessionToolSurface.Init)]
    [Arguments(SessionToolSurface.Resume)]
    public async Task AnOpeningItsCallerStopsWaitingForSaysSoInTheLog(string tool)
    {
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hangs = tool is SessionToolSurface.Init;

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.HoldToolsListUntil = hangs ? held.Task : null;
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
            },
            opensDefaultSession: false);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var path = SessionPath.For(Path.Combine(sessions.Root, "left-before-it-opened"));

        JsonObject opening(string reason)
        {
            var arguments = ResumeArguments(path.FullPath);

            _ = arguments.Remove("why");
            arguments[reason] = "the suite opening a session and leaving";

            return arguments;
        }

        if (!hangs)
        {
            var made = await CallAsync(rig, SessionToolSurface.Init, opening("purpose"));

            await Assert.That((bool?)made["isError"]).IsNotEqualTo(true).Because(TextOf(made));

            _ = await CallAsync(rig, SessionToolSurface.Close, new JsonObject { ["session"] = path.FullPath, ["why"] = "the suite closing it, so that a resume opens it" });
            hangs = true;
        }

        var children = sessions.SessionChildren.Count;

        try
        {
            var openId = await rig.Client.BeginAsync("tools/call", Call(tool, opening(tool is SessionToolSurface.Init ? "purpose" : "why")));

            await WaitUntilAsync(
                () => sessions.SessionChildren.Count > children && sessions.SessionChildren[^1].MethodsReceived.Contains("tools/list"),
                "the call never asked its new child for its tools");
            await Assert.That(SessionLock.ProbeLiveness(path).State).IsEqualTo(SessionLiveness.Held);

            await rig.Client.NotifyAsync("notifications/cancelled", new JsonObject { ["requestId"] = openId, ["reason"] = "the suite's caller stopped waiting" });
            await WaitUntilAsync(() => SessionLock.ProbeLiveness(path).State is SessionLiveness.NotHeld, "the folder of an opening whose caller has gone was never let go");

            var row = (await RecordedSession.LogOfAsync(path)).Last(entry => entry.Tool == tool);

            await Assert.That((row.Outcome, row.Failure)).IsEqualTo((SessionStore.Failed, "The caller stopped waiting before the session was open, so it was not opened."));
        }
        finally
        {
            _ = held.TrySetResult();
        }
    }

    /// <summary>
    /// A close that waits for the resume has closed nothing yet. When its caller stops waiting, the session stays open,
    /// and its log says that.
    /// </summary>
    [Test]
    public async Task ACloseItsCallerStopsWaitingForBeforeItBeganClosesNothing()
    {
        var tabs = new FakeFirefoxTabs([Reopened]);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await FirefoxRigAsync(tabs.Behaviour(held.Task), tabs.DocumentRead());
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await ClosedFirefoxSessionAsync(sessions, rig, "restore-close-left", holdsASession: true);
        var children = sessions.SessionChildren.Count;
        var resumeId = await rig.Client.BeginAsync("tools/call", Call(SessionToolSurface.Resume, ResumeArguments(directory)));

        await WaitUntilAsync(
            () => sessions.SessionChildren.Count > children && sessions.SessionChildren[^1].ToolCallsReceived.Contains(TabRestore.TabsTool),
            "the resume never asked its new child for the tabs");

        var closeId = await rig.Client.BeginAsync("tools/call", Call(SessionToolSurface.Close, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite closing while the resume is still starting the browser, and leaving",
        }));

        await WaitUntilAsync(
            () => rig.Logs.Records.Any(record => record.Message.StartsWith($"'{SessionToolSurface.Close}' ", StringComparison.Ordinal)
                && record.Message.Contains("waits for the session's resume to finish starting its browser", StringComparison.Ordinal)),
            "the close never said that it was waiting for the resume");

        await rig.Client.NotifyAsync("notifications/cancelled", new JsonObject { ["requestId"] = closeId, ["reason"] = "the suite's caller stopped waiting" });

        var row = await RecordedSession.SettledRowAsync(directory, SessionToolSurface.Close);

        await Assert.That((row.Outcome, row.Failure)).IsEqualTo((SessionStore.Failed, "The caller stopped waiting before the close had begun, so nothing was closed."));

        held.SetResult();

        var resumed = (await rig.Client.AwaitAsync(resumeId, SessionToolSurface.Resume)).Result;

        await Assert.That((bool?)resumed?["isError"]).IsNotEqualTo(true).Because(TextOf(resumed));

        var navigated = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite going on in the session that nobody closed",
            ["url"] = "data:text/html,<h1>after</h1>",
        });

        await Assert.That((bool?)navigated["isError"]).IsNotEqualTo(true).Because(TextOf(navigated));
        await Assert.That(sessions.SessionChildren[^1].ToolCallsReceived).DoesNotContain(LiveSession.BrowserCloseTool);
    }

    /// <summary>
    /// A session whose browser server ended with the start can serve no call, so the resume does not say that it is
    /// ready. The next resume starts another server.
    /// </summary>
    /// <param name="afterTheFirstList">Whether the server answered once before it ended.</param>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AResumeWhoseBrowserServerEndsDuringTheStartIsAnsweredAsAnError(bool afterTheFirstList)
    {
        var tabs = new FakeFirefoxTabs([Reopened]);
        var ends = false;

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child =>
            {
                var dies = new FakeToolBehaviour { DieWithoutAnswering = true };

                child.Tools[TabRestore.TabsTool] = !ends ? tabs.Behaviour()
                    : !afterTheFirstList ? dies
                    : new FakeToolBehaviour
                    {
                        RawResultFor = arguments =>
                        {
                            child.Tools[TabRestore.TabsTool] = dies;
                            return tabs.Answer(arguments);
                        },
                    };
                child.Tools[TabRestore.RunCodeTool] = tabs.DocumentRead();
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
                child.Tools["browser_navigate"] = new FakeToolBehaviour();
            },
            opensDefaultSession: false);

        await InstallationMarker.WriteAsync(Path.Combine(sessions.Environment.Paths.BrowsersDirectory, $"firefox-{BrowserAiPaths.FirefoxRevision}"));
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await ClosedFirefoxSessionAsync(sessions, rig, "restore-server-ends", holdsASession: true);
        var path = SessionPath.For(directory);

        ends = true;

        var resumed = await ResumeAsync(rig, directory);
        var text = TextOf(resumed);

        await Assert.That((bool?)resumed["isError"]).IsTrue().Because(text);
        await Assert.That(text).StartsWith($"The session at '{path.FullPath}' was opened, and it was closed again before this call was answered, so no browser is open in it. This session's browser server was found ended at ");
        await Assert.That(text).DoesNotContain("Session ready");

        var rows = await RecordedSession.LogOfAsync(directory);
        var row = rows.Last(static entry => entry.Tool == SessionToolSurface.Resume);

        await Assert.That((row.Outcome, row.Failure)).IsEqualTo((SessionStore.Failed, text));
        await Assert.That(rows.Count(static entry => entry.Tool == CloseReasons.LogRowTool)).IsEqualTo(1);
        await Assert.That((await SessionLock.ReadRecordAsync(path))!.LastClose!.Value.Cause).IsEqualTo(SessionCloseCause.ServerEnded);

        ends = false;

        var again = await ResumeAsync(rig, directory);

        await Assert.That((bool?)again["isError"]).IsNotEqualTo(true).Because(TextOf(again));

        var navigated = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite using the server the second resume started",
            ["url"] = "data:text/html,<h1>after</h1>",
        });

        await Assert.That((bool?)navigated["isError"]).IsNotEqualTo(true).Because(TextOf(navigated));
    }

    /// <summary>A resume whose session is deleted under it does not say that the session is ready.</summary>
    [Test]
    public async Task AResumeWhoseSessionIsDeletedDuringTheStartSaysSo()
    {
        var tabs = new FakeFirefoxTabs([Reopened]);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await FirefoxRigAsync(tabs.Behaviour(held.Task), tabs.DocumentRead());
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await ClosedFirefoxSessionAsync(sessions, rig, "restore-deleted", holdsASession: true);
        var children = sessions.SessionChildren.Count;

        try
        {
            var resumeId = await rig.Client.BeginAsync("tools/call", Call(SessionToolSurface.Resume, ResumeArguments(directory)));

            await WaitUntilAsync(
                () => sessions.SessionChildren.Count > children && sessions.SessionChildren[^1].ToolCallsReceived.Contains(TabRestore.TabsTool),
                "the resume never asked its new child for the tabs");

            var destroyId = await rig.Client.BeginAsync("tools/call", Call(SessionToolSurface.Destroy, new JsonObject
            {
                ["directory"] = directory,
                ["why"] = "the suite deleting the session while its resume starts the browser",
            }));

            var answers = await rig.Client.AwaitManyAsync([resumeId, destroyId]);
            var resumed = answers.Single(answer => answer.Id == resumeId).Envelope["result"]!.AsObject();

            await Assert.That((bool?)resumed["isError"]).IsTrue().Because(TextOf(resumed));
            await Assert.That(TextOf(resumed)).IsEqualTo(SessionErrors.SessionWasDeletedWhileTheCallWaited(SessionPath.For(directory).FullPath, another: false));
        }
        finally
        {
            _ = held.TrySetResult();
        }
    }

    /// <summary>
    /// The start does not run on the caller's token: a cancelled resume would leave a browser that
    /// nobody watches, with the blank page in front.
    /// </summary>
    [Test]
    public async Task AResumeItsCallerStopsWaitingForStillFinishesTheStart()
    {
        const string CallerLeft = "stopped waiting while its browser was starting";

        var tabs = new FakeFirefoxTabs([Reopened]);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await FirefoxRigAsync(tabs.Behaviour(held.Task), tabs.DocumentRead());
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await ClosedFirefoxSessionAsync(sessions, rig, "restore-caller-left", holdsASession: true);
        var children = sessions.SessionChildren.Count;

        var resumeId = await rig.Client.BeginAsync("tools/call", Call(SessionToolSurface.Resume, ResumeArguments(directory)));

        await WaitUntilAsync(
            () => sessions.SessionChildren.Count > children && sessions.SessionChildren[^1].ToolCallsReceived.Contains(TabRestore.TabsTool),
            "the resume never asked its new child for the tabs");

        var child = sessions.SessionChildren[^1];

        await rig.Client.NotifyAsync("notifications/cancelled", new JsonObject
        {
            ["requestId"] = resumeId,
            ["reason"] = "the suite's caller stopped waiting",
        });

        await WaitUntilAsync(
            () => rig.Logs.Logged(CallerLeft) || child.MethodsReceived.Contains("notifications/cancelled"),
            "the caller's cancellation of its resume changed nothing anybody could see");

        await Assert.That(child.MethodsReceived).DoesNotContain("notifications/cancelled")
            .Because("the caller's cancellation reached the child, and with it the start of the browser");

        var row = await RecordedSession.SettledRowAsync(directory, SessionToolSurface.Resume);

        held.SetResult();

        await Assert.That((row.Outcome, row.Failure))
            .IsEqualTo((SessionStore.Failed, "The caller stopped waiting while the browser was starting. The start went on, and the session is open."));

        await WaitUntilAsync(() => tabs.Actions.Contains("close 0"), "the start never closed the blank page once its caller had gone");

        // And the browser is watched: its end closes the session and ends the child.
        child.CloseTheWindow();

        await WaitUntilAsync(() => child.HasStopped, "nobody watched the browser the start left, so its end closed nothing");
    }

    [Test]
    public async Task ASessionThatClosesWhileItsResumeStartsTheBrowserIsAnsweredAsClosed()
    {
        var clock = new ManualClock();
        var tabs = new FakeFirefoxTabs([Reopened], listsBeforeTheRestore: int.MaxValue);

        await using var sessions = await FirefoxRigAsync(tabs.Behaviour(), tabs.DocumentRead(), clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await ClosedFirefoxSessionAsync(sessions, rig, "restore-closed-meanwhile", holdsASession: true);
        var resumeId = await rig.Client.BeginAsync("tools/call", Call(SessionToolSurface.Resume, ResumeArguments(directory)));
        var resumed = rig.Client.AwaitAsync(resumeId, SessionToolSurface.Resume);

        // A second list means that the first was answered, so the browser is watched by now. The
        // clock moves only while the start waits between two lists, so a slow machine does not use
        // up the whole wait here.
        await WaitUntilAsync(
            () =>
            {
                if (tabs.Actions.Count > 1)
                {
                    return true;
                }

                if (tabs.Actions.Count is 1 && clock.UntilTheNewestTimerFires() is { } left && left <= SessionTimes.TabRestorePoll)
                {
                    clock.Advance(left);
                }

                return false;
            },
            "the resume never listed the tabs a second time");

        await Assert.That(resumed.IsCompleted).IsFalse();

        sessions.SessionChildren[^1].CloseTheWindow();

        await AnsweredByTheClockAsync(clock, resumed, "the resume never answered after its browser had ended");

        var answer = (await resumed).Result;
        var text = TextOf(answer);
        var path = SessionPath.For(directory).FullPath;

        await Assert.That((bool?)answer?["isError"]).IsTrue().Because(text);
        await Assert.That(text).StartsWith($"The session at '{path}' was opened, and it was closed again before this call was answered, so no browser is open in it. This session's browser exited on its own at ");
        await Assert.That(text).Contains($"Call {SessionToolSurface.Resume} with directory='{path}' again to open it.");
        await Assert.That(text).DoesNotContain("had come up after");

        // Whoever reads the session back learns how the resume was answered.
        var row = (await RecordedSession.LogOfAsync(directory)).Last(entry => entry.Tool == SessionToolSurface.Resume);

        await Assert.That((row.Outcome, row.Failure)).IsEqualTo((SessionStore.Failed, text));
    }

    /// <summary>
    /// The answer does not count the tabs in this case. It is the same when the <c>select</c> or
    /// the <c>close</c> fails.
    /// </summary>
    [Test]
    public async Task AFirefoxResumeWhoseBlankPageIsNotListedFirstClosesNothingAndSaysSo()
    {
        var tabs = new FakeFirefoxTabs([Reopened], blankPageFirst: false);

        await using var sessions = await FirefoxRigAsync(tabs.Behaviour(), tabs.DocumentRead());
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await ClosedFirefoxSessionAsync(sessions, rig, "restore-blank-last", holdsASession: true);
        var text = TextOf(await ResumeAsync(rig, directory));

        await Assert.That(tabs.Actions).DoesNotContain("close 0").Because(text);
        await Assert.That(tabs.Now.Tabs.Count).IsEqualTo(2);
        await Assert.That(text).Contains("this resume started the browser, and Firefox's session restore reopened tabs of the session's last run. BrowserAI closed nothing, so the tabs are:\n");
        await Assert.That(text).Contains(new UpstreamTab(0, IsCurrent: false, Reopened.Title, Reopened.Url, Crashed: false).Line);
        await Assert.That(text).DoesNotContain("reopened 2 tabs");
    }

    /// <summary>
    /// Firefox shows the same page for answers it could not use, such as a redirect loop, a server
    /// error or a failed TLS handshake. Those tabs are listed without the mark, because the mark
    /// says that nothing answered.
    /// </summary>
    [Test]
    public async Task OnlyTheErrorPageOfAnAddressThatGaveNoAnswerMarksATab()
    {
        static UpstreamTab tabAt(int index) => new(index, index is 0, "a title in any language", $"http://127.0.0.1:{index + 1}/", Crashed: false);

        string[] codes = ["connectionFailure", "netTimeout", "netReset", "netInterrupt", "dnsNotFound", "redirectLoop", "serverError", "nssFailure2", "netOffline"];

        var tabs = codes.Select((_, index) => tabAt(index)).ToList();
        List<(string Url, string? DocumentUri)> pages =
            [.. codes.Select((code, index) => ($"http://127.0.0.1:{index + 1}/", $"about:neterror?e={code}&u=http%3A//127.0.0.1%3A{index + 1}/&c=UTF-8"))];

        await Assert.That(FirefoxErrorPages.Match(tabs, pages)).IsEquivalentTo([0, 1, 2, 3, 4]);

        // An error page that names no code marks nothing, and nor does a certificate error.
        await Assert.That(FirefoxErrorPages.Match([tabAt(0)], [("http://127.0.0.1:1/", "about:neterror?u=http%3A//127.0.0.1%3A1/")])).IsEmpty();
        await Assert.That(FirefoxErrorPages.Match([tabAt(0)], [("http://127.0.0.1:1/", "about:certerror?e=nssBadCert&u=http%3A//127.0.0.1%3A1/")])).IsEmpty();
    }

    [Test]
    public async Task AFirefoxResumeWhoseTabsNeverComeUpSaysSoAfterTheWait()
    {
        var clock = new ManualClock();
        var tabs = new FakeFirefoxTabs([Reopened], listsBeforeTheRestore: int.MaxValue);

        await using var sessions = await FirefoxRigAsync(tabs.Behaviour(), tabs.DocumentRead(), clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await ClosedFirefoxSessionAsync(sessions, rig, "restore-never", holdsASession: true);
        var resumeId = await rig.Client.BeginAsync("tools/call", Call(SessionToolSurface.Resume, ResumeArguments(directory)));
        var resumed = rig.Client.AwaitAsync(resumeId, SessionToolSurface.Resume);

        // The wait runs on the session's clock, so the suite moves it a poll at a time.
        await AnsweredByTheClockAsync(clock, resumed, "the resume never answered, however far the clock was moved");

        var text = TextOf((await resumed).Result);

        await Assert.That(text).Contains($"no tab of the session's last run had come up after {SessionErrors.Duration(SessionTimes.TabRestoreWait)}");
        await Assert.That(tabs.Actions).DoesNotContain("close 0");
        await Assert.That(tabs.Now.Tabs.Count).IsEqualTo(1);
        await Assert.That(tabs.DocumentReads).IsEqualTo(0);
    }

    /// <summary>
    /// The wait counts from the answer to the first list, when the browser is up. Counted from the
    /// start of the browser, a slow launch would use it up.
    /// </summary>
    [Test]
    public async Task AFirefoxResumeWhoseBrowserStartsSlowlyStillWaitsTheWholeWaitForTheRestore()
    {
        var clock = new ManualClock();
        var tabs = new FakeFirefoxTabs([Reopened]);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await FirefoxRigAsync(tabs.Behaviour(held.Task), tabs.DocumentRead(), clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await ClosedFirefoxSessionAsync(sessions, rig, "restore-slow-launch", holdsASession: true);
        var children = sessions.SessionChildren.Count;
        var resumed = rig.Client.SendAsync("tools/call", Call(SessionToolSurface.Resume, ResumeArguments(directory)));

        try
        {
            await WaitUntilAsync(
                () => sessions.SessionChildren.Count > children && sessions.SessionChildren[^1].ToolCallsReceived.Contains(TabRestore.TabsTool),
                "the resume never asked its new child for the tabs");

            // The launch: the first list, held while the session's clock moves past the whole wait.
            clock.Advance(SessionTimes.TabRestoreWait + SessionTimes.TabRestorePoll);
        }
        finally
        {
            held.SetResult();
        }

        await AnsweredByTheClockAsync(clock, resumed, "the resume never answered, however far the clock was moved");

        var text = TextOf((await resumed).Result);

        await Assert.That(text).Contains("this resume started the browser, and Firefox's session restore reopened 1 tab. The blank page the browser starts on was closed");
        await Assert.That(tabs.Actions).Contains("close 0");
    }

    /// <summary>
    /// A real Firefox, resumed after the server of its last page has ended. The page is served with
    /// <c>Cache-Control: no-store</c>, so Firefox cannot take it from its cache.
    /// </summary>
    /// <remarks>
    /// Were the restored tab the launch's first page, Playwright would wait its whole 180 s,
    /// because Firefox's error page never reports <c>load</c>. No duration is asserted: a launch
    /// that waits out its timeout fails the call itself.
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    public async Task AResumedFirefoxSessionWhosePageCannotBeReachedStartsAndSaysSo()
    {
        await SuiteEnvironment.RequireProvisionedFirefoxAsync();

        await using var site = NoStoreSite.Start();

        {
            await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, realSessionChildren: true);
            await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

            var directory = Path.Combine(sessions.Root, "restore-unreachable");

            var opened = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
            {
                ["directory"] = directory,
                ["purpose"] = "the Firefox session whose page's server ends before the resume",
                ["browser"] = ProvisionedBrowsers.Firefox,
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            });

            await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

            var navigated = await CallAsync(rig, "browser_navigate", new JsonObject
            {
                ["session"] = directory,
                ["why"] = "the suite opening the page whose server ends",
                ["url"] = site.Url,
            });

            await Assert.That((bool?)navigated["isError"]).IsNotEqualTo(true).Because(TextOf(navigated));

            var closed = await CallAsync(rig, SessionToolSurface.Close, new JsonObject
            {
                ["session"] = directory,
                ["why"] = "the suite closing the browser so the resume restores the page",
            });

            await Assert.That((bool?)closed["isError"]).IsNotEqualTo(true).Because(TextOf(closed));

            // The server ends, so the page can neither load nor come back from the cache.
            await site.StopAsync();

            var resumed = await ResumeAsync(rig, directory);
            var text = TextOf(resumed);

            await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(text);

            // Both answers are true, and the machine's load decides which one comes: the reopened
            // tab is up within the wait, or it comes up later.
            var reopened = text.Contains("this resume started the browser, and Firefox's session restore reopened 1 tab", StringComparison.Ordinal);

            if (reopened)
            {
                // The tab is listed with its address before Firefox has shown its error page there, so the resume's
                // one look at it can come too early, and then the tab stands in the list without the mark. What it
                // shows is asked below, whichever of the two came.
                await Assert.That(text).Contains($"{site.Url})");
                await TestContext.Current!.OutputWriter.WriteLineAsync(text.Contains($"{site.Url}) {ErrorPageMark}", StringComparison.Ordinal)
                    ? "the resume named the error page"
                    : $"the resume looked before the error page was there{(rig.Logs.Logged(NotReadInTime) ? ", or Firefox did not say in time what the tab shows" : string.Empty)}");
            }
            else
            {
                // Also where the browser gave no answer in time to a list, to a choice of a tab or to the end of the blank
                // page. The resume names each of them, and says no more than that of the tabs.
                await Assert.That(text).Contains("this resume started the browser, and ").And.Contains("of the session's last run");
                await TestContext.Current!.OutputWriter.WriteLineAsync($"the resume's wait of {SessionErrors.Duration(SessionTimes.TabRestoreWait)} ended before it had settled the tab");
            }

            // Either way the tab comes up and shows Firefox's error page for an address that gave
            // no answer, which is what the resume keys its sentence on.
            var listed = await ListUntilAsync(rig, directory, site.Url);
            var tab = UpstreamTab.ParseList(listed).Single(each => each.Url == site.Url);

            if (reopened)
            {
                await Assert.That(listed).DoesNotContain("about:blank");
            }

            var selected = await CallAsync(rig, "browser_tabs", new JsonObject
            {
                ["session"] = directory,
                ["why"] = "the suite making the reopened tab current",
                ["action"] = "select",
                ["index"] = tab.Index,
            });

            await Assert.That((bool?)selected["isError"]).IsNotEqualTo(true).Because(TextOf(selected));

            var read = new JsonObject();

            // Asked again while the tab still goes to its address.
            await WaitUntilAsync(
                async () => !AskedAgain.ThePageWentOn(read = await CallAsync(rig, "browser_evaluate", new JsonObject
                {
                    ["session"] = directory,
                    ["why"] = "the suite reading what the reopened tab shows",
                    ["function"] = "() => document.documentURI",
                })),
                "the reopened tab never came to rest");

            await Assert.That(TextOf(read)).Contains($"{FirefoxErrorPages.ErrorPagePrefix}?e=connectionFailure");

            // The resume may have looked too early above. Now that the page is there, the same look has to find it, or no
            // resume ever names such a tab.
            var live = rig.Host.Sessions.Find(directory)!;

            await WaitUntilAsync(
                async () =>
                {
                    using var over = new CancellationTokenSource(SessionTimes.TabRestoreWait);

                    return (await FirefoxErrorPages.ReadAsync(live, UpstreamTab.ParseList(await ListUntilAsync(rig, directory, site.Url)), over.Token, CancellationToken.None)).Contains(tab.Index);
                },
                "the look that a resume takes never said that nothing answers at the address of the reopened tab");

            // A browser call is answered, on the reopened tab.
            var snapshot = await CallAsync(rig, "browser_snapshot", new JsonObject
            {
                ["session"] = directory,
                ["why"] = "the suite reading the tab the restore reopened",
            });

            await Assert.That((bool?)snapshot["isError"]).IsNotEqualTo(true).Because(TextOf(snapshot));
        }
    }

    /// <summary>
    /// A rig with Firefox installed, whose children answer <c>browser_tabs</c> with one behaviour
    /// and the read of every tab's document URI with another.
    /// </summary>
    private static async Task<RigSessionEnvironment> FirefoxRigAsync(FakeToolBehaviour tabs, FakeToolBehaviour? documents = null, ManualClock? clock = null)
    {
        var sessions = await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools[TabRestore.TabsTool] = tabs;
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();

                // A browser call a test makes once the start has ended.
                child.Tools["browser_navigate"] = new FakeToolBehaviour();

                if (documents is not null)
                {
                    child.Tools[TabRestore.RunCodeTool] = documents;
                }
            },
            opensDefaultSession: false,
            clock: clock);

        // Marked as installed, so that nothing starts a download this rig has no installer for.
        await InstallationMarker.WriteAsync(Path.Combine(sessions.Environment.Paths.BrowsersDirectory, $"firefox-{BrowserAiPaths.FirefoxRevision}"));

        return sessions;
    }

    /// <summary>
    /// Creates a Firefox session and closes it. With <paramref name="holdsASession"/> its profile
    /// gets a session file, so that the next resume expects a restore.
    /// </summary>
    private static async Task<string> ClosedFirefoxSessionAsync(RigSessionEnvironment sessions, McpTestHarness rig, string name, bool holdsASession)
    {
        var directory = Path.Combine(sessions.Root, name);

        var opened = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the Firefox session a resume starts the browser of",
            ["browser"] = ProvisionedBrowsers.Firefox,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

        var closed = await CallAsync(rig, SessionToolSurface.Close, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite closing the session so a resume opens it again",
        });

        await Assert.That((bool?)closed["isError"]).IsNotEqualTo(true).Because(TextOf(closed));

        if (holdsASession)
        {
            // The double has no Firefox, and the resume asks only whether the file exists.
            await File.WriteAllBytesAsync(Path.Combine(directory, SessionLayout.ProfileFolderName, TabRestore.FirefoxSessionFiles[0]), "mozLz40\0"u8.ToArray());
        }

        return directory;
    }

    private static JsonObject ResumeArguments(string directory) => new()
    {
        ["directory"] = directory,
        ["why"] = "the suite resuming the Firefox session",
        ["headed"] = false,
        ["transcript"] = false,
        ["captureNetwork"] = false,
        ["idleMinutes"] = 10,
    };

    private static Task<JsonObject> ResumeAsync(McpTestHarness rig, string directory) =>
        CallAsync(rig, SessionToolSurface.Resume, ResumeArguments(directory));

    private static JsonObject Call(string tool, JsonObject arguments) => new()
    {
        ["name"] = tool,
        ["arguments"] = arguments,
    };

    /// <summary>
    /// Lists a session's tabs until one of them is at <paramref name="url"/>, and returns that
    /// list.
    /// </summary>
    private static async Task<string> ListUntilAsync(McpTestHarness rig, string directory, string url)
    {
        var waited = Stopwatch.StartNew();

        while (true)
        {
            var listed = TextOf(await CallAsync(rig, "browser_tabs", new JsonObject
            {
                ["session"] = directory,
                ["why"] = "the suite waiting for the tab the restore reopens",
                ["action"] = "list",
            }));

            if (listed.Contains(url, StringComparison.Ordinal))
            {
                return listed;
            }

            if (waited.Elapsed > TestDefaults.ProcessHang)
            {
                throw new TimeoutException($"no tab at {url} came up -- after {waited.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)} s. The last list: {listed}");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }
    }

    /// <summary>
    /// Moves the session's clock to the end of the wait for the tabs, and no further. That wait begins with the first list,
    /// and the second comes at least one poll later.
    /// </summary>
    private static void MoveToTheEndOfTheWait(ManualClock clock, long secondList) =>
        clock.Advance(SessionTimes.TabRestoreWait - SessionTimes.TabRestorePoll - clock.GetElapsedTime(secondList));

    /// <summary>
    /// Moves the session's clock one poll for each wait the resume begins, until it has answered.
    /// </summary>
    /// <remarks>
    /// One step per wait, and not one per interval: a clock that runs ahead on a busy machine
    /// passes <see cref="Relay.RelayConstants.AnswerWithin"/>, and the resume then answers
    /// <c>still_running</c>.
    /// </remarks>
    private static Task AnsweredByTheClockAsync(ManualClock clock, Task resumed, string whatWentWrong)
    {
        var begun = -1;

        return WaitUntilAsync(
            () =>
            {
                var now = clock.TimersCreated;

                if (now != begun)
                {
                    begun = now;
                    clock.Advance(SessionTimes.TabRestorePoll);
                }

                return resumed.IsCompleted;
            },
            whatWentWrong);
    }
}
