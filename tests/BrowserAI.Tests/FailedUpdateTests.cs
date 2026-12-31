// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Proxy;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;
using Velopack;
using Velopack.Locators;

namespace BrowserAI.Tests;

/// <summary>
/// An update that did not install is followed by a wait that grows with every further try of that
/// version, whichever background holds the package next.
/// </summary>
/// <remarks>
/// <para>
/// When another program has a file of the program folder open, <c>Update.exe</c> cannot replace it
/// and starts the old version again. The background of that start finds the same package staged and
/// nobody connected. Without the wait it would install at once, over and over, with a message each
/// time.
/// </para>
/// <para>
/// Nothing is installed here: a new process is a new core over the same record and the same
/// packages, and the clock is the test's.
/// </para>
/// </remarks>
internal sealed class FailedUpdateTests
{
    private static readonly TimeSpan OneTick = TimeSpan.FromTicks(ManualClock.OneTick);

    [Test]
    public async Task AnUpdateThatDidNotInstallIsTriedAgainAfterAWaitAndNotAtOnce()
    {
        using var rig = Staged("1.2.0");

        // Nobody uses BrowserAI, so the first background hands it over at once and ends.
        (await rig.StartAsync()).Dispose();

        await Assert.That(Applied(rig)).IsEqualTo(1);

        var updates = await rig.StartAsync(afterAnUpdate: true);

        await Assert.That(Applied(rig)).IsEqualTo(1).Because("the version that did not install a moment ago is not tried again at once");
        await Assert.That(rig.Logged(72)).IsTrue().Because("event 72 says until when it waits");

        // The page and the toast count down to the end of the wait.
        var now = rig.Clock.GetUtcNow();

        await Assert.That((await updates.ReadAsync()).WaitAt(now)).IsEqualTo(new UpdateWaitReading(UpdateWait.Counting, now + TimeSpan.FromMinutes(10)));

        // An AI app connects and works. It is asked nothing and told nothing while the wait runs.
        rig.Relays.Connect(new RelayState("a", KnownClients.ClaudeCode, "2.1.300", @"C:\project", now - TimeSpan.FromMinutes(1), CallInFlight: false));
        updates.Changed();
        rig.Clock.Advance(TimeSpan.FromMinutes(10) - OneTick);

        await Assert.That(rig.EventsStartingWith("ask")).IsEmpty();
        await Assert.That(rig.EventsStartingWith("call off")).IsEmpty();
        await Assert.That(rig.EventsStartingWith("toast")).IsEmpty().Because("the message that the update failed is the one that stands");
        await Assert.That(Applied(rig)).IsEqualTo(1);

        // After the wait it goes as any update does: the app's process is asked, and it installs.
        rig.Relays.Answer = _ => new RelayReadiness(true, now, CallInFlight: false);
        rig.Clock.Advance(OneTick);

        await Assert.That(string.Join('|', rig.EventsStartingWith("ask"))).IsEqualTo("ask a 1.2.0");
        await Assert.That(Applied(rig)).IsEqualTo(2);
    }

    [Test]
    public async Task ThePageIsToldWhenTheLastTryFailedAndWhyWhereThatIsKnown()
    {
        var log = UpdateToasts.VelopackLogFor(BackgroundUpdateRig.PackId);

        // Handed over, and the old version runs again.
        using var rig = Staged("1.2.0");
        var at = rig.Clock.GetUtcNow();

        (await rig.StartAsync()).Dispose();

        var after = await rig.StartAsync(afterAnUpdate: true);

        rig.Clock.Advance(TimeSpan.FromMinutes(5));

        await Assert.That((await after.ReadAsync()).LastFailure).IsEqualTo(new FailedUpdateTry("1.2.0", at, null, log));
        await Assert.That(after.ReadCountdown().LastFailure).IsEqualTo(new FailedUpdateTry("1.2.0", at, null, log));

        // Not handed over: the package is gone, and the next check downloads it again.
        using var refused = Staged("1.2.0");

        refused.Client.ApplyFailure = new InvalidOperationException("Update.exe is missing");

        var stayed = await refused.StartAsync();
        var known = new FailedUpdateTry("1.2.0", refused.Clock.GetUtcNow(), "Update.exe is missing", log);

        await Assert.That(stayed.ReadCountdown().State).IsEqualTo(UpdateHoldState.None);
        await Assert.That(stayed.ReadCountdown().LastFailure).IsEqualTo(known);

        // That check comes as the wait of ten minutes ends, so the second try is made with it.
        refused.Clock.Advance(BackgroundUpdates.CheckInterval);
        known = known with { At = refused.Clock.GetUtcNow() };

        await Assert.That(stayed.ReadCountdown().State).IsEqualTo(UpdateHoldState.None);
        await Assert.That(stayed.ReadCountdown().LastFailure).IsEqualTo(known);

        // After two tries the wait is twenty minutes, and the next check finds it still running.
        refused.Clock.Advance(BackgroundUpdates.CheckInterval);

        await Assert.That(stayed.ReadCountdown().State).IsEqualTo(UpdateHoldState.Held);
        await Assert.That(stayed.ReadCountdown().LastFailure).IsEqualTo(known);

        // Never tried: an app is at work, so it waits.
        using var waiting = Staged("1.2.0");

        waiting.Relays.Connect(new RelayState("a", KnownClients.ClaudeCode, "2.1.300", @"C:\project", waiting.Clock.GetUtcNow(), CallInFlight: true));

        var held = await waiting.StartAsync();

        await Assert.That(held.ReadCountdown().State).IsEqualTo(UpdateHoldState.Held);
        await Assert.That(held.ReadCountdown().LastFailure).IsNull();
    }

    [Test]
    public async Task TheWaitGrowsWithEveryFurtherTryOfTheSameVersion()
    {
        using var rig = Staged("1.2.0");

        (await rig.StartAsync()).Dispose();

        var tries = 1;

        foreach (var minutes in (int[])[10, 20, 40, 80, 160, 320, 480, 480])
        {
            using var updates = await rig.StartAsync(afterAnUpdate: true);

            rig.Clock.Advance(TimeSpan.FromMinutes(minutes) - OneTick);
            await Assert.That(Applied(rig)).IsEqualTo(tries).Because($"{tries} tries make it wait {minutes} min");

            rig.Clock.Advance(OneTick);
            await Assert.That(Applied(rig)).IsEqualTo(++tries).Because($"the wait of {minutes} min has passed");
        }

        await Assert.That(UpdateBudgets.FailedUpdateWait(int.MaxValue)).IsEqualTo(UpdateBudgets.FailedUpdateLongestWait);
    }

    [Test]
    public async Task ABackgroundThatStartsAfterTheWaitInstallsAtOnce()
    {
        using var rig = Staged("1.2.0");

        rig.Tries = new MemoryTries { Reading = new UpdateTriesReading(new UpdateTry("1.2.0", 7, rig.Clock.GetUtcNow() - TimeSpan.FromHours(8)), null) };

        _ = await rig.StartAsync();

        await Assert.That(Applied(rig)).IsEqualTo(1);
    }

    [Test]
    public async Task ANewerVersionStartsAfresh()
    {
        using var rig = Staged("1.2.0");
        var tries = new MemoryTries { Reading = new UpdateTriesReading(new UpdateTry("1.2.0", 4, rig.Clock.GetUtcNow()), null) };

        rig.Tries = tries;
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.3.0");

        _ = await rig.StartAsync();

        await Assert.That(string.Join('|', rig.EventsStartingWith("apply"))).IsEqualTo("apply 1.3.0 with [--after-update 1.3.0]");
        await Assert.That(tries.Reading.Last).IsEqualTo(new UpdateTry("1.3.0", 1, rig.Clock.GetUtcNow()));
    }

    [Test]
    public async Task InstallNowDoesNotWait()
    {
        using var rig = Staged("1.2.0");
        var tries = new MemoryTries { Reading = new UpdateTriesReading(new UpdateTry("1.2.0", 1, rig.Clock.GetUtcNow()), null) };

        rig.Tries = tries;

        var updates = await rig.StartAsync(afterAnUpdate: true);

        await Assert.That(Applied(rig)).IsEqualTo(0);

        var refusal = await updates.InstallNowAsync("1.2.0", CancellationToken.None);

        await Assert.That(refusal).IsNull();
        await Assert.That(Applied(rig)).IsEqualTo(1);
        await Assert.That(tries.Reading.Last?.Count).IsEqualTo(2);
    }

    [Test]
    public async Task ARecordThatCannotBeUsedNeverStopsAnUpdateForGood()
    {
        using var rig = Staged("1.2.0");

        rig.Tries = new MemoryTries { Reading = new UpdateTriesReading(null, "it is garbled"), WriteFailure = new IOException("the disk is full") };

        // At a sign-in: nothing is known, so nothing waits.
        (await rig.StartAsync()).Dispose();

        await Assert.That(Applied(rig)).IsEqualTo(1);
        await Assert.That(rig.Logged(73)).IsTrue().Because("event 73 says the record cannot be used");
        await Assert.That(rig.Logged(74)).IsTrue().Because("event 74 says the try was not recorded");

        // After the update that did not install: the start itself says so, every time.
        for (var tries = 1; tries <= 3; tries++)
        {
            using var updates = await rig.StartAsync(afterAnUpdate: true);

            rig.Clock.Advance(UpdateBudgets.FailedUpdateFirstWait - OneTick);
            await Assert.That(Applied(rig)).IsEqualTo(tries);

            rig.Clock.Advance(OneTick);
            await Assert.That(Applied(rig)).IsEqualTo(tries + 1);
        }

        // A clock that was set back leaves a try in the future.
        using var ahead = Staged("1.2.0");
        ahead.Tries = new MemoryTries { Reading = new UpdateTriesReading(new UpdateTry("1.2.0", 1, ahead.Clock.GetUtcNow() + TimeSpan.FromDays(400)), null) };

        _ = await ahead.StartAsync();

        await Assert.That(Applied(ahead)).IsEqualTo(1);
    }

    [Test]
    public async Task TheVersionThatInstalledRemovesTheRecord()
    {
        using var rig = new BackgroundUpdateRig { Install = new UpdateInstall(true, BackgroundUpdateRig.PackId, "1.2.0") };
        var tries = new MemoryTries { Reading = new UpdateTriesReading(new UpdateTry("1.2.0", 3, rig.Clock.GetUtcNow()), null) };

        rig.Tries = tries;

        _ = await rig.StartAsync(afterAnUpdate: true);

        await Assert.That(tries.Reading).IsEqualTo(new UpdateTriesReading(null, null));
    }

    [Test]
    public async Task TheRecordIsOneLineInTheDataRoot()
    {
        using var scratch = await ScratchDirectory.CreateAsync("update-tries");
        var record = UpdateTriesFile.In(scratch.Path);
        var made = new UpdateTry("2.2.0-beta.1", 3, new DateTimeOffset(2026, 12, 28, 21, 30, 0, TimeSpan.Zero));

        await Assert.That(await record.ReadAsync()).IsEqualTo(new UpdateTriesReading(null, null));

        await record.WriteAsync(made);
        await TestFiles.WaitUntilOthersLetGoAsync(record.Where);

        await Assert.That((await File.ReadAllTextAsync(record.Where)).Trim()).IsEqualTo("2.2.0-beta.1 3 2026-12-28T21:30:00.0000000+00:00");
        await Assert.That(await record.ReadAsync()).IsEqualTo(new UpdateTriesReading(made, null));

        await record.ForgetAsync();
        await record.ForgetAsync();

        await Assert.That(await record.ReadAsync()).IsEqualTo(new UpdateTriesReading(null, null));

        foreach (var garbled in (string[])["", "2.2.0", "2.2.0 three 2026-12-28T21:30:00.0000000+00:00", "2.2.0 0 2026-12-28T21:30:00.0000000+00:00", "2.2.0 1 yesterday"])
        {
            await File.WriteAllTextAsync(record.Where, garbled);

            // A read of the record gives up after two seconds, and the next write tries once.
            await TestFiles.WaitUntilOthersLetGoAsync(record.Where);

            var reading = await record.ReadAsync();

            await Assert.That(reading.Last).IsNull().Because($"'{garbled}' is no record");
            await Assert.That(reading.Unreadable).IsNotNull();
        }
    }

    /// <summary>
    /// A name with a folder in front of it reaches nothing outside the packages folder.
    /// </summary>
    [Test]
    public async Task ThePackageThatCouldNotBeHandedOverIsDeletedAndNothingElseIs()
    {
        using var scratch = await ScratchDirectory.CreateAsync("update-drop");
        var packages = Path.Combine(scratch.Path, "packages");
        var package = Path.Combine(packages, "BrowserAI.app.scratch-9.9.9-full.nupkg");
        var other = Path.Combine(packages, "BrowserAI.app.scratch-1.0.0-full.nupkg");
        var outside = Path.Combine(scratch.Path, "outside.nupkg");

        _ = Directory.CreateDirectory(packages);

        foreach (var file in (string[])[package, other, outside])
        {
            await File.WriteAllTextAsync(file, "a package");
        }

        var client = new VelopackUpdateClient(UpdateFeed.Create("https://example.invalid/feed"), new TestVelopackLocator("BrowserAI.app.scratch", "1.0.0", packages));

        // The delete tries once.
        await KeptOnRed.WaitUntilOthersLetGoAsync(packages);

        await client.DropAsync(Package("BrowserAI.app.scratch-9.9.9-full.nupkg"));
        await client.DropAsync(Package("BrowserAI.app.scratch-9.9.9-full.nupkg"));
        await client.DropAsync(Package(@"..\outside.nupkg"));

        await Assert.That(File.Exists(package)).IsFalse();
        await Assert.That(File.Exists(other)).IsTrue();
        await Assert.That(File.Exists(outside)).IsTrue();
    }

    [Test]
    public async Task APackageThatCannotBeDeletedStopsNothing()
    {
        using var rig = Staged("1.2.0");

        rig.Client.ApplyFailure = new InvalidOperationException("Update.exe is not a program");
        rig.Client.DropFailure = new IOException("the package is in use");

        _ = await rig.StartAsync();

        await Assert.That(string.Join('|', rig.EventsStartingWith("toast failed"))).IsEqualTo("toast failed 1.2.0");
        await Assert.That(rig.Logged(77)).IsTrue().Because("event 77 says the package stayed");

        rig.Client.ApplyFailure = null;
        rig.Clock.Advance(UpdateBudgets.FailedUpdateFirstWait);

        await Assert.That(Applied(rig)).IsEqualTo(1);
    }

    /// <summary>
    /// A rig with a package an earlier run downloaded, which its source still offers.
    /// </summary>
    private static BackgroundUpdateRig Staged(string version)
    {
        var rig = new BackgroundUpdateRig();

        rig.Client.StagedCandidate = BackgroundUpdateRig.Candidate(version);
        rig.Client.Offer = BackgroundUpdateRig.Candidate(version);
        return rig;
    }

    /// <summary>How many times a package was handed to the installer.</summary>
    /// <param name="rig">The rig.</param>
    /// <returns>The count.</returns>
    private static int Applied(BackgroundUpdateRig rig) => rig.EventsStartingWith("apply").Count;

    private static UpdateCandidate Package(string fileName) =>
        BackgroundUpdateRig.Candidate("9.9.9") with { Native = new VelopackAsset { PackageId = "BrowserAI.app.scratch", Version = SemanticVersion.Parse("9.9.9"), FileName = fileName } };
}
