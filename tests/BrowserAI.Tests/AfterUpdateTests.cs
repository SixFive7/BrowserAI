// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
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
}
