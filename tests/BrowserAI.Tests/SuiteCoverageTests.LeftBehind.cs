// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// What a test host that is ended in the middle of a real-installer arm leaves on the machine
/// and the clearance names: a process of the scratch install, and the suite's own Start Menu
/// shortcut.
/// </summary>
/// <remarks>
/// <b>Added 2026-12-25</b>, when an arm that installs the test pack and starts its background
/// through the real Task Scheduler was written: a run ended part of the way left both, and the
/// clearance printed neither.
/// </remarks>
internal sealed partial class SuiteCoverageTests
{
    /// <summary>
    /// The clearance snapshot names a process that runs from the suite's scratch folder, by its
    /// pid, its creation time and its path, with a line that ends that process and no other.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The Task Scheduler starts the background of a scratch install</b>, so it is in no job
    /// of the suite and outlives a test host that is ended, with the node and the browser it
    /// started. The process planted here is a copy of <c>cmd.exe</c> in this arm's own scratch,
    /// which lies under the folder the reading is about.
    /// </para>
    /// <para>
    /// <b>The printed line is run three times</b>: with a creation time that is not the
    /// process's and with a path that is not, which end nothing, as a pid Windows has given to
    /// another process must not be ended; and as it was printed, which ends the process. The
    /// snapshot after that is the positive control for the first. Other arms run processes from
    /// the scratch folder at the same moment, so what is held is about this arm's pid.
    /// </para>
    /// <para>
    /// <b>Watched red 2026-12-25</b> against the script without the reading.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheClearanceNamesAProcessLeftRunningFromTheScratchFolder()
    {
        using var folder = await ScratchDirectory.CreateUnderProfileAsync("clearance-process");
        using var scope = new JobObjectScope();

        var (planted, image) = await PlantedProcess.StartInAsync(scope, folder.Path, folder.Path);
        var createdFileTime = ProcessIdentity.CreationTimeOf(planted.Id);

        var lines = await SnapshotAsync("suite-process");
        var at = lines.FindIndex(line => line.StartsWith($"  pid {planted.Id.ToString(CultureInfo.InvariantCulture)} ", StringComparison.Ordinal));

        await Assert.That(at).IsGreaterThan(0).Because(string.Join("\n", lines));
        await Assert.That(lines[at]).IsEqualTo($"  pid {planted.Id} created {DateTime.FromFileTimeUtc(createdFileTime):o} {image} <<< MUST BE ABSENT");

        const string Prefix = "  remove with: ";

        await Assert.That(lines[at + 1]).StartsWith(Prefix);

        var removal = lines[at + 1][Prefix.Length..];
        var created = createdFileTime.ToString(CultureInfo.InvariantCulture);

        await Assert.That(removal).Contains(created).And.Contains(image);

        await RunTheLineAsync(removal.Replace(created, (createdFileTime + 1).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
        await RunTheLineAsync(removal.Replace(image, image + ".other", StringComparison.Ordinal));

        await Assert.That(scope.ProcessIds()).Contains(planted.Id).Because("the line ends a pid only while its creation time and its path are the ones printed");

        await RunTheLineAsync(removal);

        await Assert.That(scope.ProcessIds()).DoesNotContain(planted.Id);

        var after = await SnapshotAsync("suite-process-gone");

        await Assert.That(after.Any(line => line.Contains(image, StringComparison.OrdinalIgnoreCase))).IsFalse();
    }

    /// <summary>
    /// The clearance snapshot names the suite's own Start Menu shortcut left behind, and says it
    /// is absent once it has gone, while the maintainer's own keeps its reading.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Driven against a scratch Start Menu</b>, through the <c>APPDATA</c> of the script's own
    /// process, which is where the script looks for both shortcuts. The name is composed from
    /// the title <c>build/New-Release.ps1</c> gives the test pack, so a new title there fails
    /// here.
    /// </para>
    /// <para>
    /// <b>Watched red 2026-12-25</b> against the script that read <c>BrowserAI.lnk</c> alone.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheClearanceNamesTheSuitesOwnShortcutLeftBehind()
    {
        using var roaming = await ScratchDirectory.CreateAsync("clearance-shortcut");

        var programs = Directory.CreateDirectory(Path.Combine(roaming.Path, "Microsoft", "Windows", "Start Menu", "Programs")).FullName;
        var suites = Path.Combine(programs, $"{ReleaseLayout.TestPackTitle}.lnk");
        var environment = new Dictionary<string, string?> { ["APPDATA"] = roaming.Path };
        var label = $"StartMenu {ReleaseLayout.TestPackTitle}.lnk: ";

        await File.WriteAllTextAsync(Path.Combine(programs, "BrowserAI.lnk"), "the maintainer's own");
        await File.WriteAllTextAsync(suites, "the suite's");

        var left = await SnapshotAsync("suite-shortcut", environment);
        var at = left.FindIndex(line => line.StartsWith(label, StringComparison.Ordinal));

        await Assert.That(at).IsGreaterThan(0).Because(string.Join("\n", left));
        await Assert.That(left[at]).IsEqualTo($"{label}PRESENT <<< MUST BE ABSENT");
        await Assert.That(left[at + 1]).IsEqualTo($"  remove with: Remove-Item -LiteralPath '{suites}'");

        File.Delete(suites);

        var gone = await SnapshotAsync("suite-shortcut-gone", environment);

        await Assert.That(gone).Contains($"{label}ABSENT");

        // The maintainer's own is read as before, in both, and is flagged in neither.
        const string Own = "StartMenu BrowserAI.lnk PRESENT ";

        await Assert.That(left.Single(line => line.StartsWith(Own, StringComparison.Ordinal))).IsEqualTo(gone.Single(line => line.StartsWith(Own, StringComparison.Ordinal)));
    }

    /// <summary>Runs the clearance script and returns the whole snapshot.</summary>
    /// <param name="name">What the snapshot's tag begins with.</param>
    /// <param name="environment">Variables set in the script's own block, or <see langword="null"/>.</param>
    /// <returns>The lines.</returns>
    private static async Task<List<string>> SnapshotAsync(string name, IReadOnlyDictionary<string, string?>? environment = null)
    {
        var tag = $"{name}-{Guid.NewGuid():N}";
        var snapshot = Path.Combine(RepositoryLayout.Root.FullName, ".work", "clearance", $"{tag}.txt");

        await RunTheClearanceScriptAsync(["-Tag", tag], environment);

        try
        {
            return [.. await File.ReadAllLinesAsync(snapshot)];
        }
        finally
        {
            File.Delete(snapshot);
        }
    }

    /// <summary>Runs one line the snapshot printed, the way a person pastes it.</summary>
    /// <param name="line">The line, after its <c>remove with:</c>.</param>
    /// <returns>The run.</returns>
    private static async Task RunTheLineAsync(string line)
    {
        var run = await ChildRunner.RunAsync("pwsh", ["-NoProfile", "-NonInteractive", "-Command", line], RepositoryLayout.Root.FullName, TestDefaults.ProcessHang);

        await Assert.That(run.Exited).IsTrue();
        await Assert.That(run.StandardError.Trim()).IsEmpty();
    }
}
