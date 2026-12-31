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
    private static string NotReadInTime { get; } = $"{UnreadSentence}no answer within {SessionErrors.Duration(SessionTimes.TabRestoreWait)}";

    /// <summary>
    /// The read never comes back. The resume waits for it no longer than for the restore itself, on the
    /// session's clock.
    /// </summary>
    [Test]
    public async Task AFirefoxResumeWhoseErrorPagesAreNeverReadAnswersAfterTheWaitAndMarksNoTab()
    {
        var clock = new ManualClock();
        var tabs = new FakeFirefoxTabs([Reopened, Unreachable]);
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await FirefoxRigAsync(tabs.Behaviour(), new FakeToolBehaviour { HoldUntil = never.Task }, clock);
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

        clock.Advance(SessionTimes.TabRestoreWait);

        await TheTabsAreListedAndNoneIsMarkedAsync((await resumed.WaitAsync(TestDefaults.InProcessHang)).Result);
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
