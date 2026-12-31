// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrowserAI.Background;
using BrowserAI.Hosting;
using BrowserAI.Page.Start;
using BrowserAI.Registration;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// A real update of an installed BrowserAI: a higher version in the install's own feed, found, downloaded and
/// installed by the background the Task Scheduler started.
/// </summary>
internal sealed partial class RealInstallerTests
{
    /// <summary>
    /// The background downloads the update in its feed and keeps it while another program has a file of the
    /// program folder open. The next start finds it on disk and installs it with nothing to wait for. Velopack
    /// starts BrowserAI again, which has the task start the background, and a relay's server then says the new
    /// version. The person's data and both clients' entries are what they were.
    /// </summary>
    /// <remarks>
    /// The other program is this one. It keeps the update from being installed for as long as the test needs, so
    /// that nothing here depends on how fast this PC is, and so that the second start has a downloaded package to
    /// find.
    /// </remarks>
    [Test]
    [Property("Ring", "Installed")]
    public async Task AnInstalledBackgroundTakesTheUpdateInItsFeedAndComesBackAsTheNewVersionOverTheSameData()
    {
        var setup = await SuiteEnvironment.RequireReleaseInstallerAsync();

        await using var install = await SuiteInstall.InstallAsync(setup, "real-update");

        await Assert.That(install.SetupExitCode).IsEqualTo(0).Because(await install.EvidenceAsync());

        var planted = await PlantAsync(new LocalAppDataPaths(install.DataRoot));

        // The update is in the feed before any background runs, so the first check of the first one finds it.
        using var packing = await ScratchDirectory.CreateAsync("real-update-pack");
        var version = await HigherPack.PackAsync(install.Feed, packing.Path);

        await using (new FileStream(Path.Combine(install.Place.Current, "payload", "payload.json"), FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, FileOptions.Asynchronous))
        {
            var first = await StartThroughTheTaskAsync(install.Place);

            await Assert.That(first.Build).IsEqualTo(PublishedSlice.BakedVersion());

            // A look at the folder that does not get to its end names nobody, and BrowserAI looks again only after a wait
            // of its own.
            var held = $"Update {version} cannot be installed now, because ";
            var named = await WaitForAsync(async () => (await BackgroundSaidAsync(install.Place, first)).Contains(held, StringComparison.Ordinal), ALookThatWasPutOff);

            var said = await BackgroundSaidAsync(install.Place, first);

            await SayWhatPutTheUpdateOffAsync(said.Split('\n').TakeWhile(line => !line.Contains(held, StringComparison.Ordinal)), "before it named the program in the way");
            await Assert.That(named).IsTrue().Because(await UpdateEvidenceAsync(install));

            await Assert.That(said).Contains($"Update {version} is downloaded and staged.");

            // The line names the file that the look met first. That is the one this test holds, or one that a virus
            // scanner has open just then: it reads a program that was started a moment ago.
            await Assert.That(said).Matches(new Regex($@" has {Regex.Escape(install.Place.Current)}\\\S+ open\. Nothing was closed for it\."));

            // Nothing ended for it: the same background still serves.
            await Assert.That((await TheSchedulersBackgroundAsync(install, StartedByTheSuite)).ProcessId).IsEqualTo(first.ProcessId);

            var (stopped, detail) = await BackgroundStop.AskAndWaitAsync(install.Pipe, install.Record, TestDefaults.ProcessHang);

            await Assert.That(stopped).IsEqualTo(BackgroundStopOutcome.Ended).Because(detail);
        }

        await TheSchedulerSawTheRunEndAsync(install.Place);

        var before = (await EverythingSaidAsync(install.Place)).Split('\n').ToHashSet(StringComparer.Ordinal);
        var run = await PatientScheduler.Real.RunAsync(install.TaskName, StartedByTheSuite);

        await Assert.That(run.Change).IsEqualTo(TaskChange.Started).Because(run.Detail);

        // Only the new version writes this record: the update ends the background that installs it. A virus scanner can
        // have a file open at this start too, and BrowserAI then looks again only after a wait of its own.
        var installed = await WaitForAsync(
            async () => await BackgroundRecord.ReadAsync(install.Record) is { Ended: null } record && record.Build == version,
            ALookThatWasPutOff);

        await SayWhatPutTheUpdateOffAsync((await EverythingSaidAsync(install.Place)).Split('\n').Where(line => !before.Contains(line)), "before it installed the update");
        await Assert.That(installed).IsTrue().Because($"{run.Detail} {await UpdateEvidenceAsync(install)}");

        // The start that Velopack makes after an update asked the task for it.
        var updated = await TheSchedulersBackgroundAsync(install, PersonStart.StartedAfterAnUpdate);

        await Assert.That(updated.Build).IsEqualTo(version);

        // The program's own path, step by step, and the start after it.
        var everything = await EverythingSaidAsync(install.Place);

        using (Assert.Multiple())
        {
            await Assert.That(everything).Contains($"Update {version} was downloaded by an earlier run and is held.");
            await Assert.That(everything).Contains($"Nothing holds update {version} and no relay is connected, so it installs now.");
            await Assert.That(everything).Contains($"Update {version} is handed to Update.exe");
            await Assert.That(everything).Contains($"BrowserAI {version} is installed: this start is the version the update was for.");

            // An update of the suite's pack is no news for the person at this PC.
            await Assert.That(everything).DoesNotContain("Raised the update toast");
        }

        // A client's server is the new version, and reaches the background.
        using var listedDirectory = await ScratchDirectory.CreateAsync("real-update-list");
        await using var relay = await install.StartRelayAsync();

        var hello = await relay.InitializeAsync(SliceRun.OfferedProtocolVersion);

        await Assert.That((string?)hello["serverInfo"]?["version"]).IsEqualTo(version);

        _ = await CallOkAsync(relay, SessionToolSurface.List, new JsonObject { ["directory"] = listedDirectory.Path });

        // What was in the data folder is there, byte for byte, and both clients start the same program.
        await StillThere(planted);
        _ = await BothClientsGetTheirEntryAsync(install.Place, updated);

        var (ended, how) = await BackgroundStop.AskAndWaitAsync(install.Pipe, install.Record, TestDefaults.ProcessHang);

        await Assert.That(ended).IsEqualTo(BackgroundStopOutcome.Ended).Because(how);
    }

    /// <summary>
    /// For what comes after a look at the program folder: the wait before BrowserAI's next look and the hang detector.
    /// BrowserAI puts an update off for that wait when a virus scanner has a file open, or when a look takes too long.
    /// </summary>
    private static TimeSpan ALookThatWasPutOff => UpdateBudgets.InstallFolderLookAgain + TestDefaults.ProcessHang;

    /// <summary>
    /// Writes to the output what put the update off, when anything did. Each such line made the test as much longer as
    /// BrowserAI waits before its next look, and nothing else tells.
    /// </summary>
    private static async Task SayWhatPutTheUpdateOffAsync(IEnumerable<string> said, string until)
    {
        var putOff = said.Where(line => line.Contains(" BrowserAI looks again at ", StringComparison.Ordinal)).Select(line => line.TrimEnd('\r')).ToList();

        foreach (var _ in putOff)
        {
            Patience.AskedAgain("the look at the program folder before an update", UpdateBudgets.InstallFolderLookAgain);
        }

        if (putOff.Count is not 0)
        {
            await SayAsync($"BrowserAI put the update off {putOff.Count.ToString(CultureInfo.InvariantCulture)} time(s) {until}, and each took {UpdateBudgets.InstallFolderLookAgain.TotalMinutes.ToString("F0", CultureInfo.InvariantCulture)} minutes:{Environment.NewLine}{string.Join(Environment.NewLine, putOff)}");
        }
    }

    /// <summary>What every BrowserAI of an install has recorded in its data root's log so far.</summary>
    private static async Task<string> EverythingSaidAsync(InstalledPlace place)
    {
        var said = new List<string>();

        foreach (var file in Directory.EnumerateFiles(place.LogDirectory, "browserai-*.log").Order(StringComparer.Ordinal))
        {
            said.Add(await TestFiles.ReadSharedAsync(file));
        }

        return string.Join(Environment.NewLine, said);
    }

    /// <summary>What the background and Velopack's own log say about an update that did not come, for a failure message.</summary>
    private static async Task<string> UpdateEvidenceAsync(SuiteInstall install) =>
        $"{await install.EvidenceAsync()}{Environment.NewLine}--- the last lines of Velopack's log ---{Environment.NewLine}{string.Join('\n', (await VelopackLogOfAsync(ReleaseLayout.TestPackId)).Split('\n').TakeLast(60))}";
}
