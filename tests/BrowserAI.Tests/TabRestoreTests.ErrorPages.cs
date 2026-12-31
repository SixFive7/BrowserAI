// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <content>
/// The read of which reopened tabs show Firefox's error page, when it is not answered in time or not
/// answered well. The resume goes on without it: the tabs are listed, none is marked, and the log says
/// why.
/// </content>
internal sealed partial class TabRestoreTests
{
    /// <summary>What the answer puts after a tab that shows Firefox's error page.</summary>
    private const string ErrorPageMark = "-- Firefox's error page";

    /// <summary>What the log says before the reason why the read gave nothing.</summary>
    private const string UnreadSentence = "could not read which reopened tabs show Firefox's error page: ";

    /// <summary>What the log says when the read is not answered within the wait.</summary>
    private static string NotReadInTime { get; } = $"{UnreadSentence}no answer within the {SessionErrors.Duration(SessionTimes.TabRestoreWait)} that the tabs have to come back";

    /// <summary>
    /// The read never comes back, because it asks every tab and one of them hangs. It is the last part of the wait for the
    /// tabs and gets no time of its own, and the list that it leaves behind is as old as the read took.
    /// </summary>
    [Test]
    public async Task AFirefoxResumeWhoseErrorPagesAreNeverReadAnswersAfterTheWaitAndMarksNoTab()
    {
        var clock = new ManualClock();
        var tabs = new FakeFirefoxTabs([Reopened, Unreachable], listsBeforeTheRestore: (int)(SessionTimes.TabRestoreWait / 3 / SessionTimes.TabRestorePoll));
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lists = 0;
        var secondList = 0L;

        var behaviour = new FakeToolBehaviour
        {
            RawResultFor = tabs.Answer,
            HoldFor = () =>
            {
                if (Interlocked.Increment(ref lists) is 2)
                {
                    Volatile.Write(ref secondList, clock.GetTimestamp());
                }

                return Task.CompletedTask;
            },
        };

        await using var sessions = await FirefoxRigAsync(behaviour, new FakeToolBehaviour { HoldUntil = never.Task }, clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await ClosedFirefoxSessionAsync(sessions, rig, "restore-unread-late", holdsASession: true);
        var resumeId = await rig.Client.BeginAsync("tools/call", Call(SessionToolSurface.Resume, ResumeArguments(directory)));
        var resumed = rig.Client.AwaitAsync(resumeId, SessionToolSurface.Resume);

        var asked = WaitUntilAsync(
            () => sessions.SessionChildren[^1].ToolCallsReceived.Contains(TabRestore.RunCodeTool),
            "the resume never asked its new child which tabs show an error page");

        await AnsweredByTheClockAsync(clock, asked, "the resume never came to the read of the error pages, however far the clock was moved");
        await asked;
        await Assert.That(resumed.IsCompleted).IsFalse();

        MoveToTheEndOfTheWait(clock, Volatile.Read(ref secondList));

        var answer = (await resumed.WaitAsync(TestDefaults.InProcessHang)).Result;

        await TheTabsAreListedAndNoneIsMarkedAsync(answer);
        await Assert.That(TextOf(answer)).Contains("That is the last list BrowserAI got, and a newer one did not come in time.");
        await Assert.That(rig.Logs.Logged(NotReadInTime)).IsTrue();
    }

    /// <summary>The read fails, as an error of the protocol and as an error of the tool.</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AFirefoxResumeWhoseErrorPagesCannotBeReadMarksNoTabAndLogsWhy(bool theToolSaysSo)
    {
        const string Said = "the page went away while it was read";

        var tabs = new FakeFirefoxTabs([Reopened, Unreachable]);
        var read = theToolSaysSo
            ? new FakeToolBehaviour { RawResult = FakeFirefoxTabs.Error(Said) }
            : new FakeToolBehaviour { ErrorCode = -32603, ErrorMessage = Said };

        // A clock that stands still, because a read that is late is logged with another reason.
        var clock = new ManualClock();

        await using var sessions = await FirefoxRigAsync(tabs.Behaviour(), read, clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await ClosedFirefoxSessionAsync(sessions, rig, "restore-unread", holdsASession: true);

        var resumeId = await rig.Client.BeginAsync("tools/call", Call(SessionToolSurface.Resume, ResumeArguments(directory)));
        var resumed = rig.Client.AwaitAsync(resumeId, SessionToolSurface.Resume);

        await AnsweredByTheClockAsync(clock, resumed, "the resume never answered, however far the clock was moved");
        await TheTabsAreListedAndNoneIsMarkedAsync((await resumed).Result);

        var logged = rig.Logs.Records.Where(static record => record.Message.Contains(UnreadSentence, StringComparison.Ordinal)).ToList();

        await Assert.That(logged.Count).IsEqualTo(1);
        await Assert.That(logged[0].Message).Contains(Said);
    }

    /// <summary>Asserts that a resume succeeded and names both reopened tabs, and calls neither an error page.</summary>
    private static async Task TheTabsAreListedAndNoneIsMarkedAsync(JsonObject? resumed)
    {
        var text = TextOf(resumed);

        await Assert.That((bool?)resumed?["isError"]).IsNotEqualTo(true).Because(text);
        await Assert.That(text).Contains("this resume started the browser, and Firefox's session restore reopened 2 tabs");
        await Assert.That(text).Contains(new UpstreamTab(0, IsCurrent: true, Reopened.Title, Reopened.Url, Crashed: false).Line);
        await Assert.That(text).Contains(new UpstreamTab(1, IsCurrent: false, Unreachable.Title, Unreachable.Url, Crashed: false).Line);
        await Assert.That(text).DoesNotContain(ErrorPageMark);
    }
}
