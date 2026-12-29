// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.RegularExpressions;
using BrowserAI.Interop;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests;

/// <summary>A process is its pid and its creation time together, never a bare pid.</summary>
/// <remarks>
/// Windows keeps the pid of a process's parent for good and gives freed pids out again, so a watch
/// on a bare pid can watch a stranger, and the end of a watched client tears down every session.
/// Windows cannot be made to hand out a chosen pid, and need not be: a recycled parent pid is a pid
/// whose process started after this one, which is true of every process a test starts.
/// </remarks>
internal sealed partial class ProcessLivenessTests
{
    /// <summary>
    /// How many lines after an <c>OpenProcess</c> call the creation time has to be read: enough for a
    /// guard in between, and less than a method body, so that no call borrows another one's read.
    /// </summary>
    private const int PairingWindow = 25;

    /// <summary>
    /// What counts as reading a process's creation time. A new entry claims that the call establishes
    /// whose handle was just opened, and nothing else checks that claim.
    /// </summary>
    private static readonly string[] Pairings =
    [
        "GetProcessTimes(",
        "StartedNoLaterThanThisProcess(",
    ];

    [Test]
    public async Task AWatchIsRefusedWhenTheCreationTimeIsNotTheOneRecordedBesideThePid()
    {
        using var scope = new JobObjectScope();
        using var logs = new CapturingLoggerProvider();
        using var factory = LoggerFactory.Create(builder => _ = builder.AddProvider(logs));

        var client = await scope.LaunchAsync(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
            Path.GetTempPath());

        var created = ProcessIdentity.CreationTimeOf(client.Id);

        // A pid whose creation time is not the recorded one is a recycled pid.
        using var mismatched = ClientLivenessWatcher.ForProcess(
            client.Id,
            created + 1,
            () => throw new InvalidOperationException("A watch on a mismatched identity must never be armed, let alone fire."),
            factory.CreateLogger("mismatched"));

        await Assert.That(mismatched).IsNull();

        // The control on the same pid: the right pair is accepted.
        using var matched = ClientLivenessWatcher.ForProcess(
            client.Id,
            created,
            () => { },
            factory.CreateLogger("matched"));

        await Assert.That(matched).IsNotNull();
        await Assert.That(matched!.ProcessId).IsEqualTo(client.Id);
        await Assert.That(matched.CreatedFileTime).IsEqualTo(created);
    }

    [Test]
    public async Task AParentThatStartedAfterThisProcessIsRefusedBecauseItCannotBeTheParent()
    {
        using var scope = new JobObjectScope();
        using var logs = new CapturingLoggerProvider();
        using var factory = LoggerFactory.Create(builder => _ = builder.AddProvider(logs));

        var stranger = await scope.LaunchAsync(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
            Path.GetTempPath());

        // With no recorded creation time this is the parent's path, where Windows gives a pid only. The
        // process started after this one, so it cannot be the parent.
        using var watcher = ClientLivenessWatcher.ForProcess(
            stranger.Id,
            recordedCreation: null,
            () => throw new InvalidOperationException("A watch on a process that cannot be our parent must never be armed, let alone fire."),
            factory.CreateLogger("stranger"));

        await Assert.That(watcher).IsNull();

        // The refusal is logged: a watch that is silently missing looks like one that is there.
        await Assert.That(logs.Records.Any(record => record.EventId.Id is 75)).IsTrue();

        // The control: this process did not start after itself.
        using var self = ClientLivenessWatcher.ForProcess(
            Environment.ProcessId,
            recordedCreation: null,
            () => { },
            factory.CreateLogger("self"));

        await Assert.That(self).IsNotNull();
    }

    /// <summary>A pid that opens while its process has already exited is nobody to watch.</summary>
    /// <remarks>
    /// An ended process stays openable for as long as anything holds a handle to it, as a console does
    /// for a launcher that ran in it. A watch on it would take a dead launcher for a client, and
    /// BrowserAI would stay up for nobody. The job scope holds the handle here.
    /// </remarks>
    [Test]
    public async Task AWatchIsRefusedWhenThePidOpensAndItsProcessHasAlreadyExited()
    {
        using var scope = new JobObjectScope();
        using var logs = new CapturingLoggerProvider();
        using var factory = LoggerFactory.Create(builder => _ = builder.AddProvider(logs));

        var cmd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
        var corpse = await scope.LaunchAsync(cmd, Path.GetTempPath(), "/c", "exit");
        var created = ProcessIdentity.CreationTimeOf(corpse.Id);

        await Assert.That(await corpse.WaitForExitAsync(TestDefaults.ProcessHang)).IsTrue();

        var fired = 0;

        // With the creation time recorded beside the pid, and matching.
        using var recorded = ClientLivenessWatcher.ForProcess(
            corpse.Id,
            created,
            () => Interlocked.Increment(ref fired),
            factory.CreateLogger("corpse"));

        await Assert.That(recorded).IsNull();

        // And as a parent, with no creation time beside the pid.
        using var asAParent = ClientLivenessWatcher.ForProcess(
            corpse.Id,
            recordedCreation: null,
            () => Interlocked.Increment(ref fired),
            factory.CreateLogger("corpse-as-parent"));

        await Assert.That(asAParent).IsNull();

        // Nothing was armed either: a watch on a handle that is already signalled fires at once, and that
        // ends every session's browser.
        await Assert.That(Volatile.Read(ref fired)).IsEqualTo(0);

        // 78 says that the process opened and was already gone, 72 that it could not be opened.
        await Assert.That(logs.Records.Any(record => record.EventId.Id is 78)).IsTrue();
        await Assert.That(logs.Records.Any(record => record.EventId.Id is 72)).IsFalse();

        // 76 is a retired number, and nothing may write it.
        await Assert.That(logs.Records.Any(record => record.EventId.Id is 76)).IsFalse();

        // The control: a process that is there is watched.
        var live = await scope.LaunchAsync(cmd, Path.GetTempPath());

        using var watched = ClientLivenessWatcher.ForProcess(
            live.Id,
            ProcessIdentity.CreationTimeOf(live.Id),
            () => { },
            factory.CreateLogger("live"));

        await Assert.That(watched).IsNotNull();
    }

    /// <summary>
    /// A relay reads its parent and its parent's parent, which is a VS Code window's extension host,
    /// each with its creation time.
    /// </summary>
    /// <remarks>
    /// Claude Code's file for its process is matched on the parent's creation time, and a window's tabs
    /// are grouped by the parent's parent. This test host stands where the extension host is, and two
    /// probes where Claude Code and the relay are. All three are alive while the last one reads.
    /// </remarks>
    [Test]
    public async Task ARelayReadsItsParentAndItsParentsParentEachWithItsCreationTime()
    {
        using var scratch = await ScratchDirectory.CreateAsync("parent-chain");
        var report = Path.Combine(scratch.Path, "leaf.json");

        var run = await ProbeProcess.RunAsync("parent-chain-middle", report);

        await Assert.That(run.ExitCode).IsEqualTo(0).Because(run.StandardError);

        var leaf = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(report))!;
        var middle = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(report + ".middle"))!;

        await Assert.That((bool?)leaf["read"]).IsTrue().Because(leaf.ToJsonString());
        await Assert.That((int?)leaf["pid"]).IsEqualTo((int?)middle["pid"]);
        await Assert.That((string?)leaf["created"]).IsEqualTo((string?)middle["created"]);
        await Assert.That((string?)leaf["commandLine"]).Contains("parent-chain-middle");
        await Assert.That((int?)leaf["parentPid"]).IsEqualTo(Environment.ProcessId);
        await Assert.That((string?)leaf["parentCreated"]).IsEqualTo(ProcessLiveness.CreationTimeOfThisProcess().ToString(CultureInfo.InvariantCulture));
    }

    [Test]
    public async Task EveryProcessHandleOpenedInTheProductIsPairedWithACreationTimeRead()
    {
        var unpaired = new List<string>();
        var sites = 0;

        foreach (var file in RepositoryLayout.ProductSourceFiles)
        {
            var lines = await File.ReadAllLinesAsync(file.FullName);

            for (var i = 0; i < lines.Length; i++)
            {
                if (!CallSite().IsMatch(lines[i]))
                {
                    continue;
                }

                sites++;

                var window = lines.Skip(i).Take(PairingWindow);

                if (window.Any(line => Pairings.Any(pairing => line.Contains(pairing, StringComparison.Ordinal))))
                {
                    continue;
                }

                unpaired.Add(
                    $"{Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName)}:{(i + 1).ToString(CultureInfo.InvariantCulture)}"
                    + $" -- {lines[i].Trim()}");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, unpaired)).IsEmpty();

        // The control: a scan that finds no call proves nothing.
        await Assert.That(sites).IsGreaterThan(0);
    }

    /// <summary>A call of <c>OpenProcess</c>, not its <c>[LibraryImport]</c> declaration, which has no handle to pair.</summary>
    [GeneratedRegex(@"OpenProcess\(\s*\w")]
    private static partial Regex CallSite();
}
