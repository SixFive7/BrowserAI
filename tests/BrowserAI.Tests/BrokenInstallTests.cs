// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Page;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// A broken install, told to the person: one toast per background run, whose button opens the status page,
/// and a notice on every page while it stands, beside the refusal each session meets.
/// </summary>
/// <remarks>
/// An install is broken when a session's browser server lists other tools than the list compiled into the
/// binary. No toast reaches the screen: every test hands the notice a surface that records what Windows would
/// have been asked.
/// </remarks>
internal sealed class BrokenInstallTests
{
    private const string Difference = "'browser_snapshot', whose definition differs";

    /// <summary>
    /// The latest difference is kept for the page, and a session whose child matches again takes the toast and
    /// the notice away.
    /// </summary>
    [Test]
    public async Task ABrokenInstallRaisesOneReminderAndAnotherRefusalRaisesNoSecond()
    {
        var surface = new RecordingSurface();
        var changes = 0;

        using var notice = new BrokenInstallNotice(surface, NullLogger.Instance) { Changed = () => changes++ };

        await Assert.That(notice.Difference).IsNull();

        await notice.BrokenAsync(Difference);
        await notice.BrokenAsync("'browser_click', which this BrowserAI does not have");

        await Assert.That(surface.Lines()).IsEqualTo($"show {InstallToastContent.Tag} {InstallToastContent.Group}");

        var toast = surface.Shown.Single();

        await Assert.That(toast.Xml).StartsWith("<toast scenario=\"reminder\" launch=\"action=status-page\">");
        await Assert.That(toast.Xml).Contains("<text>BrowserAI needs reinstalling</text>");
        // It does not name the latest release, because an install that takes its updates from a folder is not
        // reinstalled from there. The status page the button opens says how for both.
        await Assert.That(toast.Xml).Contains("Reinstall BrowserAI the way you installed it; your sessions and their files are kept.");
        await Assert.That(toast.Xml).DoesNotContain("latest release");
        await Assert.That(toast.Xml).DoesNotContain("Setup.exe");
        await Assert.That(toast.Xml).Contains("<action content=\"How to reinstall\" arguments=\"action=status-page\" activationType=\"background\"/>");
        await Assert.That(toast.SuppressPopup).IsFalse();
        await Assert.That(notice.Difference).IsEqualTo("'browser_click', which this BrowserAI does not have");
        await Assert.That(changes).IsEqualTo(2);

        // Matched again: the notice goes, and so does the toast; nothing is raised again.
        await notice.IntactAsync();
        await notice.IntactAsync();

        await Assert.That(notice.Difference).IsNull();
        await Assert.That(surface.Lines()).IsEqualTo($"show {InstallToastContent.Tag} {InstallToastContent.Group}\nremove {InstallToastContent.Tag} {InstallToastContent.Group}");
        await Assert.That(changes).IsEqualTo(3);

        await notice.BrokenAsync(Difference);

        await Assert.That(surface.Shown.Count).IsEqualTo(1).Because("a toast was raised twice in one background run");
        await Assert.That(notice.Difference).IsEqualTo(Difference);
    }

    /// <summary>
    /// Windows can show the reminder after a healthy session has ended the condition and asked it away. It goes then too:
    /// nothing else would take it away, and the page says nothing is wrong.
    /// </summary>
    [Test]
    public async Task AReminderThatIsShownAfterTheConditionEndedGoesAtOnce()
    {
        var windows = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var surface = new RecordingSurface { BeforeShow = windows.Task };

        using var notice = new BrokenInstallNotice(surface, NullLogger.Instance);

        var broken = notice.BrokenAsync(Difference);

        await notice.IntactAsync();
        windows.SetResult();
        await broken;

        await Assert.That(surface.Lines()).EndsWith($"show {InstallToastContent.Tag} {InstallToastContent.Group}\nremove {InstallToastContent.Tag} {InstallToastContent.Group}");
        await Assert.That(notice.Difference).IsNull();
    }

    /// <summary>
    /// The reminder that an earlier background left goes with the first session that finds the install whole, and is
    /// asked away once.
    /// </summary>
    [Test]
    public async Task AReminderThatAnEarlierBackgroundLeftGoesWithTheFirstHealthySession()
    {
        var surface = new RecordingSurface();
        var changes = 0;

        using (var earlier = new BrokenInstallNotice(surface, NullLogger.Instance))
        {
            await earlier.BrokenAsync(Difference);
        }

        using var notice = new BrokenInstallNotice(surface, NullLogger.Instance) { Changed = () => changes++ };

        await notice.IntactAsync();
        await notice.IntactAsync();

        await Assert.That(surface.Lines()).IsEqualTo($"show {InstallToastContent.Tag} {InstallToastContent.Group}\nremove {InstallToastContent.Tag} {InstallToastContent.Group}");
        await Assert.That(changes).IsEqualTo(0).Because("nothing on the page changed");
    }

    /// <summary>
    /// Through the product's own session host, with a child that answers the rig's list with one description
    /// changed.
    /// </summary>
    [Test]
    public async Task ASessionChildWhoseListDiffersRaisesOneToastAndTheNoticeAndASecondRaisesNoSecond()
    {
        var surface = new RecordingSurface();

        using var notice = new BrokenInstallNotice(surface, NullLogger.Instance);

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child => child.ToolsListResult = child.ToolsListResult.Replace("Capture an accessibility snapshot", "Capture an accessibility snapshot, changed", StringComparison.Ordinal),
            opensDefaultSession: false,
            installHealth: notice);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        foreach (var name in new[] { "broken-install-first", "broken-install-second" })
        {
            var directory = Path.Combine(sessions.Root, name);

            var answer = await rig.Client.RoundTripAsync("tools/call", new JsonObject
            {
                ["name"] = SessionToolSurface.Init,
                ["arguments"] = new JsonObject
                {
                    ["directory"] = directory,
                    ["purpose"] = "meets a browser server that lists different tools",
                    ["headed"] = false,
                    ["transcript"] = false,
                    ["captureNetwork"] = false,
                    ["idleMinutes"] = 10,
                },
            });

            await Assert.That((bool?)answer["isError"]).IsTrue();
            await Assert.That(TextOf(answer)).IsEqualTo(SessionErrors.InstallIsBroken(directory, Difference));
        }

        await Assert.That(surface.Lines()).IsEqualTo($"show {InstallToastContent.Tag} {InstallToastContent.Group}").Because("one background run raised the toast more than once, or not at all");
        await Assert.That(notice.Difference).IsEqualTo(Difference);

        await using var page = await PageRig.CreateAsync(install: notice);

        var status = PageContent.Fragment(page.Page.View(PageKind.Status), PageKind.Status, 1, Occasion.Ordinary, page.Clock.GetUtcNow());

        await Assert.That(status).Contains("BrowserAI needs reinstalling.");
        await Assert.That(status).Contains(PageContent.Text(Difference));
    }

    /// <summary>
    /// Windows refuses the toast. The session is refused in the same words, the page hears of the broken
    /// install, and the log says that there was no toast.
    /// </summary>
    [Test]
    public async Task AToastWindowsDoesNotShowLeavesTheRefusalAndTheNoticeAsTheyAre()
    {
        var surface = new RecordingSurface { ShowThrows = true };
        var changes = 0;

        using var logs = new CapturingLoggerProvider();
        using var notice = new BrokenInstallNotice(surface, logs.CreateLogger("the notice")) { Changed = () => changes++ };

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child => child.ToolsListResult = child.ToolsListResult.Replace("Capture an accessibility snapshot", "Capture an accessibility snapshot, changed", StringComparison.Ordinal),
            opensDefaultSession: false,
            installHealth: notice);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "broken-install-no-toast");

        var answer = await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Init,
            ["arguments"] = new JsonObject
            {
                ["directory"] = directory,
                ["purpose"] = "meets a broken install while Windows shows no toast",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            },
        });

        await Assert.That((bool?)answer["isError"]).IsTrue();
        await Assert.That(TextOf(answer)).IsEqualTo(SessionErrors.InstallIsBroken(directory, Difference));
        await Assert.That(notice.Difference).IsEqualTo(Difference);
        await Assert.That(changes).IsEqualTo(1);
        await Assert.That(Failure(logs, "Windows did not show the toast that says BrowserAI needs reinstalling.")).IsEqualTo(RecordingSurface.Said);

        // An earlier background can have left the toast, so it is asked away once the install is whole again, also
        // when this one's was refused.
        await notice.IntactAsync();

        await Assert.That(notice.Difference).IsNull();
        await Assert.That(changes).IsEqualTo(2);
        await Assert.That(surface.Lines()).IsEqualTo($"remove {InstallToastContent.Tag} {InstallToastContent.Group}");
    }

    /// <summary>
    /// Windows does not remove the toast. The notice on the page ends all the same, and the log says why the
    /// toast still stands.
    /// </summary>
    [Test]
    public async Task AToastWindowsDoesNotRemoveLeavesNoNoticeOnThePage()
    {
        var changes = 0;

        using var logs = new CapturingLoggerProvider();
        using var notice = new BrokenInstallNotice(new RecordingSurface { RemoveThrows = true }, logs.CreateLogger("the notice")) { Changed = () => changes++ };

        await notice.BrokenAsync(Difference);
        await notice.IntactAsync();

        await Assert.That(notice.Difference).IsNull();
        await Assert.That(changes).IsEqualTo(2);
        await Assert.That(Failure(logs, "Windows did not remove the toast that says BrowserAI needs reinstalling.")).IsEqualTo(RecordingSurface.Said);
    }

    /// <summary>
    /// A toast that Windows did not remove is asked away again by the next session that finds the install whole, until
    /// Windows did it once.
    /// </summary>
    [Test]
    public async Task AToastWindowsDidNotRemoveIsAskedAwayAgain()
    {
        var surface = new RecordingSurface { RemoveThrows = true };
        var changes = 0;

        using var notice = new BrokenInstallNotice(surface, NullLogger.Instance) { Changed = () => changes++ };

        await notice.IntactAsync();
        await Assert.That(surface.Lines()).IsEmpty();

        surface.RemoveThrows = false;

        await notice.IntactAsync();
        await notice.IntactAsync();

        await Assert.That(surface.Lines()).IsEqualTo($"remove {InstallToastContent.Tag} {InstallToastContent.Group}");
        await Assert.That(changes).IsEqualTo(0).Because("nothing on the page changed");
    }

    /// <summary>
    /// The page cannot be told. The notice stands for the next page that asks, the toast is shown, and nothing
    /// is thrown into the session's open.
    /// </summary>
    [Test]
    public async Task APageThatCannotBeToldLeavesTheNoticeStanding()
    {
        const string NoPage = "the page is gone";

        var surface = new RecordingSurface();

        using var logs = new CapturingLoggerProvider();
        using var notice = new BrokenInstallNotice(surface, logs.CreateLogger("the notice")) { Changed = static () => throw new InvalidOperationException(NoPage) };

        await notice.BrokenAsync(Difference);

        await Assert.That(notice.Difference).IsEqualTo(Difference);
        await Assert.That(surface.Lines()).IsEqualTo($"show {InstallToastContent.Tag} {InstallToastContent.Group}");
        await Assert.That(Failure(logs, "BrowserAI's page could not be told that the install's state changed.")).IsEqualTo(NoPage);
    }

    [Test]
    public async Task EveryPageSaysHowToReinstallWhileTheInstallIsBroken()
    {
        using var notice = new BrokenInstallNotice(new RecordingSurface(), NullLogger.Instance);
        await using var rig = await PageRig.CreateAsync(install: notice);

        await notice.BrokenAsync(Difference);

        foreach (var kind in Enum.GetValues<PageKind>())
        {
            var html = PageContent.Fragment(rig.Page.View(kind), kind, 1, Occasion.Ordinary, rig.Clock.GetUtcNow());

            await Assert.That(html).StartsWith("<div class=\"note broken\" role=\"alert\">").Because(PageNames.Of(kind));
            await Assert.That(html).Contains("BrowserAI needs reinstalling.");
            await Assert.That(html).Contains(PageContent.Text(Difference));
            // Both kinds of install: from a release, and from a folder.
            await Assert.That(html).Contains("<p>Reinstall BrowserAI the way you installed it. For a release, download BrowserAI.exe from <a id=\"l-releases\" href=");
            await Assert.That(html).Contains($"run BrowserAI.exe from that folder with the {UpdateConfiguration.FeedVariable} you installed it with.");
            await Assert.That(html).DoesNotContain("BROWSERAI_ROOT");
            await Assert.That(html).DoesNotContain("Setup.exe");
            await Assert.That(html).Contains(PageContent.ReleasesUrl);
        }

        await notice.IntactAsync();

        await Assert.That(PageContent.Fragment(rig.Page.View(PageKind.Status), PageKind.Status, 1, Occasion.Ordinary, rig.Clock.GetUtcNow()))
            .DoesNotContain("BrowserAI needs reinstalling.");
    }

    /// <summary>
    /// The test then changes something else on the page, a downloaded version. A page that was not told of the
    /// broken install would first send the state with that version in it.
    /// </summary>
    [Test]
    public async Task AnOpenTabIsToldTheMomentTheInstallIsFoundBroken()
    {
        const string Barrier = "9.9.9-barrier";

        using var notice = new BrokenInstallNotice(new RecordingSurface(), NullLogger.Instance);

        var holds = new BarrierHolds();

        await using var rig = await PageRig.CreateAsync(holds: holds, install: notice);

        notice.Changed = rig.Page.InstallHealthChanged;

        _ = await rig.HandOutAsync(PageKind.Status);

        using var stream = await rig.StreamAsync(rig.Gate.Root, 1);

        // The state the tab opened with, before anything is wrong.
        var opened = await stream.NextNamedAsync(PageEvents.State);

        await Assert.That(opened).IsNotNull();
        await Assert.That(opened!.Member("html")).DoesNotContain("BrowserAI needs reinstalling.");

        await notice.BrokenAsync(Difference);
        holds.Snapshot = new UpdateHoldSnapshot(rig.Clock.GetUtcNow(), UpdateHoldState.Held, Barrier, [], [], []);
        rig.Clock.Advance(PageService.HoldsWatchPeriod);

        var first = await stream.NextNamedAsync(PageEvents.State);

        await Assert.That(first).IsNotNull();
        await Assert.That(first!.Member("html")).DoesNotContain(Barrier).Because("the tab heard of the broken install only with the next change");
    }

    /// <summary>The notice is on the status page.</summary>
    [Test]
    public async Task TheToastsClickOpensTheStatusPage()
    {
        var click = UpdateToastContent.Parse("action=status-page");

        await Assert.That(click).IsEqualTo(new ToastClick(ToastAction.StatusPage, null));

        var opened = new List<string>();
        var exit = await ToastActivation.ActAsync(click, new NoMemory(), page =>
        {
            opened.Add(page);
            return Task.FromResult(0);
        });

        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(string.Join(",", opened)).IsEqualTo(ToastActivation.StatusPage);
        await Assert.That(Page.Start.StartModes.ArgumentsFor(ToastActivation.StatusPage)).IsEmpty().Because("the status page is a start with no argument");
    }

    /// <summary>The failure beside a log record, or a sentence that says there is no such record.</summary>
    private static string Failure(CapturingLoggerProvider logs, string message) =>
        logs.Records.FirstOrDefault(record => string.Equals(record.Message, message, StringComparison.Ordinal)) is { } logged
            ? logged.Exception?.Message ?? $"The record '{message}' carries no failure."
            : $"No log record says '{message}'.";

    /// <summary>Records what Windows would have been asked, one line per call.</summary>
    private sealed class RecordingSurface : IToastSurface
    {
        /// <summary>What it refuses with.</summary>
        public const string Said = "Windows said no.";

        private readonly List<string> _lines = [];

        public bool ShowThrows { get; init; }

        /// <summary>What Windows waits for before it takes a toast.</summary>
        public Task BeforeShow { get; init; } = Task.CompletedTask;

        public bool RemoveThrows { get; set; }

        public List<ToastRequest> Shown { get; } = [];

        public string Lines() => string.Join('\n', _lines);

        public async Task ShowAsync(string tag, string group, ToastRequest toast, uint sequence)
        {
            await BeforeShow;

            if (ShowThrows)
            {
                throw new InvalidOperationException(Said);
            }

            Shown.Add(toast);
            _lines.Add($"show {tag} {group}");
        }

        public Task<ToastUpdateResult> UpdateAsync(string tag, string group, IReadOnlyDictionary<string, string> values, uint sequence)
        {
            _lines.Add($"update {tag} {group}");
            return Task.FromResult(ToastUpdateResult.Succeeded);
        }

        public Task RemoveAsync(string tag, string group)
        {
            if (RemoveThrows)
            {
                throw new InvalidOperationException(Said);
            }

            _lines.Add($"remove {tag} {group}");
            return Task.CompletedTask;
        }
    }

    /// <summary>What holds an update, as the test sets it.</summary>
    private sealed class BarrierHolds : IUpdateHolds
    {
        public UpdateHoldSnapshot Snapshot { get; set; } = UpdateHoldSnapshot.Nothing(DateTimeOffset.UnixEpoch);

        public Task<UpdateHoldSnapshot> ReadAsync() => Task.FromResult(Snapshot);

        public UpdateHoldSnapshot ReadCountdown() => Snapshot;

        public Task<string?> InstallNowAsync(string version, CancellationToken cancellationToken) =>
            Task.FromResult<string?>("No update is downloaded and waiting, so there is nothing to install.");
    }

    /// <summary>A memory of a person's wait that keeps nothing.</summary>
    private sealed class NoMemory : IUpdateToastMemory
    {
        public Task<string?> WaitedForAsync() => Task.FromResult<string?>(null);

        public Task WaitedAsync(string version) => Task.CompletedTask;

        public Task EndedAsync(string version, IReadOnlyList<RelayReconnect> needs) => Task.CompletedTask;

        public Task<IReadOnlyList<RelayReconnect>?> EndedForAsync(string version) => Task.FromResult<IReadOnlyList<RelayReconnect>?>(null);

        public Task ForgetAsync() => Task.CompletedTask;
    }
}
