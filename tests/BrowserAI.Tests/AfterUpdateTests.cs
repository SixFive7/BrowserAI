// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using BrowserAI.Page;
using BrowserAI.Page.Start;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// The start Velopack makes after an apply: it compares the version in <c>--after-update</c> with its own,
/// raises the matching toast, and asks for the background either way.
/// </summary>
/// <remarks>
/// After a failed apply Velopack 1.2.161 starts the old version with the same arguments, so that comparison
/// is the only thing that tells an install from a failure.
/// </remarks>
internal sealed class AfterUpdateTests
{
    [Test]
    public async Task TheSameVersionIsAnInstallAnotherIsAFailureAndTheBackgroundIsAskedForEitherWay()
    {
        var events = new ConcurrentQueue<string>();
        var toasts = new RecordedToasts(events);
        using var log = new CapturingLoggerProvider();
        var logger = log.CreateLogger("BrowserAI.Updates");
        var asked = 0;
        const string VelopackLog = @"C:\Users\someone\AppData\Local\velopack\velopack_BrowserAI.app.log";

        var installed = await AfterUpdate.ReportAsync("1.2.0", "1.2.0", VelopackLog, toasts, () =>
        {
            asked++;
            return Task.CompletedTask;
        }, logger);

        await Assert.That(installed).IsEqualTo(AfterUpdateOutcome.Installed);
        await Assert.That(string.Join('|', events)).IsEqualTo("toast installed 1.2.0");
        await Assert.That(asked).IsEqualTo(1);

        var failed = await AfterUpdate.ReportAsync("1.2.0", "1.1.0", VelopackLog, toasts, () =>
        {
            asked++;
            return Task.CompletedTask;
        }, logger);

        await Assert.That(failed).IsEqualTo(AfterUpdateOutcome.Failed);
        await Assert.That(string.Join('|', events)).IsEqualTo("toast installed 1.2.0|toast failed 1.2.0");
        await Assert.That(asked).IsEqualTo(2).Because("every BrowserAI process is gone after a failed apply too");
        await Assert.That(log.Records.Any(record => record.EventId.Id is 69 && record.Message.Contains(VelopackLog, StringComparison.Ordinal)))
            .IsTrue()
            .Because("the failure's log line names Velopack's own log");

        var garbled = await AfterUpdate.ReportAsync("not a version", "1.2.0", VelopackLog, toasts, () =>
        {
            asked++;
            return Task.CompletedTask;
        }, logger);

        await Assert.That(garbled).IsEqualTo(AfterUpdateOutcome.NotAVersion);
        await Assert.That(events.Count).IsEqualTo(2).Because("nothing true can be said in a toast");
        await Assert.That(asked).IsEqualTo(3);
    }

    /// <summary>
    /// The background is asked for while the toast is still on its way, because Windows' notifications can hang and
    /// nothing else brings BrowserAI back. The start ends when both are done, because its end would take either along.
    /// </summary>
    [Test]
    public async Task TheBackgroundIsAskedForBesideAToastThatWindowsDoesNotAnswer()
    {
        using var log = new CapturingLoggerProvider();
        var toasts = new HeldToasts();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = false;

        var reporting = AfterUpdate.ReportAsync("1.2.0", "1.2.0", "velopack.log", toasts, () =>
        {
            asked = true;
            return started.Task;
        }, log.CreateLogger("BrowserAI.Updates"));

        await Assert.That(toasts.Asked).IsTrue();
        await Assert.That(asked).IsTrue().Because("a toast that hangs kept BrowserAI from being started again");

        started.SetResult();
        await Assert.That(reporting.IsCompleted).IsFalse().Because("the end of this start would take its toast along");

        toasts.Hold.SetResult();
        await Assert.That(await reporting.WaitAsync(TestDefaults.InProcessHang)).IsEqualTo(AfterUpdateOutcome.Installed);
    }

    /// <summary>
    /// The other way round, the start waits for the answer to its ask after the toast is up: its end would take the
    /// asking along, and nothing else brings BrowserAI back.
    /// </summary>
    [Test]
    public async Task TheStartAfterAnUpdateWaitsForAnAskThatOutlastsItsToast()
    {
        using var log = new CapturingLoggerProvider();
        var events = new ConcurrentQueue<string>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var reporting = AfterUpdate.ReportAsync("1.2.0", "1.2.0", "velopack.log", new RecordedToasts(events), () =>
        {
            events.Enqueue("asked");
            return started.Task;
        }, log.CreateLogger("BrowserAI.Updates"));

        await Assert.That(string.Join('|', events)).IsEqualTo("asked|toast installed 1.2.0");
        await Assert.That(reporting.IsCompleted).IsFalse().Because("the end of this start would take the asking along");

        started.SetResult();
        await Assert.That(await reporting.WaitAsync(TestDefaults.InProcessHang)).IsEqualTo(AfterUpdateOutcome.Installed);
    }

    /// <summary>
    /// A failed apply starts the old version again in the same way as a good one starts the new version. The page
    /// announces an update only for the good one, which the record of the last try tells.
    /// </summary>
    [Test]
    [Arguments("1.2.0", "1.1.0", nameof(Occasion.Ordinary))]
    [Arguments("1.2.0", "1.2.0", nameof(Occasion.AfterUpdate))]
    [Arguments(null, "1.2.0", nameof(Occasion.AfterUpdate))]
    public async Task ThePageAnnouncesNoUpdateThatFailed(string? tried, string running, string occasion)
    {
        var tries = new MemoryTries { Reading = new UpdateTriesReading(tried is null ? null : new UpdateTry(tried, 1, DateTimeOffset.UnixEpoch), null) };

        await Assert.That((await Program.FirstOccasionAsync(PersonStart.StartedAfterAnUpdate, tries, running)).ToString()).IsEqualTo(occasion);
        await Assert.That(await Program.FirstOccasionAsync(PersonStart.StartedByTheInstaller, tries, running)).IsEqualTo(Occasion.FirstRun);
        await Assert.That(await Program.FirstOccasionAsync(null, tries, running)).IsEqualTo(Occasion.Ordinary);
    }

    /// <summary>
    /// A restart Velopack made with no version in its arguments, as an older build's apply gives, is this build's
    /// install: the toast and the background, and never a person's start, which opens a tab.
    /// </summary>
    [Test]
    public async Task ARestartWithNoVersionOfOursIsThisBuildsInstallAndNoPersonsStart()
    {
        await Assert.That(AfterUpdate.TargetOf([], restarted: true, "1.2.0")).IsEqualTo("1.2.0");
        await Assert.That(AfterUpdate.Judge(AfterUpdate.TargetOf([], restarted: true, "1.2.0")!, "1.2.0")).IsEqualTo(AfterUpdateOutcome.Installed);

        // The background's own restart names the version it installed, which decides.
        await Assert.That(AfterUpdate.TargetOf(["--after-update", "1.3.0"], restarted: true, "1.2.0")).IsEqualTo("1.3.0");

        // A start that Velopack's restart did not make is no after-update start.
        await Assert.That(AfterUpdate.TargetOf([], restarted: false, "1.2.0")).IsNull();
        await Assert.That(AfterUpdate.TargetOf(["--sessions"], restarted: false, "1.2.0")).IsNull();
    }

    /// <summary>Pre-release labels compare without regard to case, and a pre-release is not its release.</summary>
    [Test]
    public async Task VersionsAreComparedTheWayVelopackComparesThem()
    {
        await Assert.That(AfterUpdate.Judge("1.2.0-Alpha.0.5", "1.2.0-alpha.0.5")).IsEqualTo(AfterUpdateOutcome.Installed);
        await Assert.That(AfterUpdate.Judge("1.2.0", "1.2.0.0")).IsEqualTo(AfterUpdateOutcome.Installed);
        await Assert.That(AfterUpdate.Judge("1.2.0-alpha.0.5", "1.2.0")).IsEqualTo(AfterUpdateOutcome.Failed);
        await Assert.That(AfterUpdate.Judge("1.2.0", "1.2.1")).IsEqualTo(AfterUpdateOutcome.Failed);
        await Assert.That(AfterUpdate.Judge("1.2.0", "")).IsEqualTo(AfterUpdateOutcome.NotAVersion);
    }

    /// <summary>Also that the failed toast's log is Velopack's own log of this pack.</summary>
    [Test]
    public async Task TheRestartArgumentsCarryTheVersionAndTheStartReadsItBack()
    {
        var arguments = AfterUpdate.RestartArguments("1.2.0");

        await Assert.That(string.Join(' ', arguments)).IsEqualTo("--after-update 1.2.0");
        await Assert.That(AfterUpdate.TargetOf(arguments, restarted: false, "1.3.0")).IsEqualTo("1.2.0");
        await Assert.That(AfterUpdate.TargetOf(["--background"], restarted: false, "1.3.0")).IsNull();
        await Assert.That(AfterUpdate.TargetOf([AfterUpdate.Argument], restarted: false, "1.3.0")).IsNull();

        await Assert.That(AfterUpdate.VelopackLogPath(@"C:\Users\someone\AppData\Local", "BrowserAI.app"))
            .IsEqualTo(@"C:\Users\someone\AppData\Local\velopack\velopack_BrowserAI.app.log");
    }

    /// <summary>Toasts of a Windows whose notifications do not answer until the test says so.</summary>
    private sealed class HeldToasts : IUpdateToasts
    {
        public TaskCompletionSource Hold { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Asked { get; private set; }

        public Task HeldAsync(string version) => ShownAsync();

        public Task InstallingAsync(string version) => ShownAsync();

        public Task EndingAsync(string version, IReadOnlyList<RelayReconnect> needs) => ShownAsync();

        public Task InstalledAsync(string version) => ShownAsync();

        public Task FailedAsync(string version) => ShownAsync();

        private Task ShownAsync()
        {
            Asked = true;
            return Hold.Task;
        }
    }
}
