// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The tool-list records a run's relays write under the data root the suite shares with the
/// installed BrowserAI: the session's end removes those keyed by its own test host, and the
/// clearance names one left behind. See <see cref="SuiteToolLists"/>.
/// </summary>
internal sealed partial class SuiteCoverageTests
{
    /// <remarks>
    /// <para>
    /// Every relay the suite starts is its test host's child and keys its record by it, so a run
    /// leaves a record per relay unless its session's end removes them. A run cannot watch its own
    /// session end, so a child test host does it: the child is handed
    /// <see cref="SuiteToolLists.PlantVariable"/>, writes a record keyed by itself at its session's
    /// start, names it in this test's scratch folder, and names there each record its session's end
    /// removed.
    /// </para>
    /// <para>
    /// The child's own account is asserted, and the record's absence only beside it: any relay that
    /// writes a record removes the records of clients that have gone, so a record the child left
    /// could be gone by the time this test looks. A record the child left is removed before the
    /// assertions, so that a red leaves nothing behind for the clearance to stop the gate on.
    /// </para>
    /// </remarks>
    [Test]
    public async Task ATestHostsSessionEndRemovesTheToolListRecordKeyedByItself()
    {
        // Inside a child test host this test does nothing, or it would start another child.
        if (Environment.GetEnvironmentVariable(SuiteFilter.ProbeVariable) is { Length: > 0 })
        {
            return;
        }

        var host = Path.Combine(AppContext.BaseDirectory, "BrowserAI.Tests.exe");

        await Assert.That(File.Exists(host)).IsTrue().Because(host);

        using var probe = await ScratchDirectory.CreateAsync("tool-list-plant");
        var planted = Path.Combine(probe.Path, "planted.txt");

        var run = await ChildRunner.RunAsync(
            host,
            ["--disable-logo", "--treenode-filter", "/*/*/SuiteCoverageTests/" + nameof(AReleaseRunFailsWhereAnOrdinaryRunSkips)],
            AppContext.BaseDirectory,
            TestDefaults.ProcessHang,
            new Dictionary<string, string?>
            {
                [SuiteFilter.ProbeVariable] = Path.Combine(probe.Path, "filter.txt"),
                [SuiteToolLists.PlantVariable] = planted,
            },
            encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var console = run.StandardOutput + run.StandardError;

        await Assert.That(run.Exited).IsTrue().Because(console);

        // The child reached its session's end, whose removal comes before the coverage block.
        await Assert.That(console).Contains("suite coverage -- what this run actually exercised").Because(console);
        await Assert.That(File.Exists(planted)).IsTrue().Because(console);

        var lines = await File.ReadAllLinesAsync(planted);
        var record = lines[0].Trim();
        var leftBehind = File.Exists(record);

        if (leftBehind)
        {
            File.Delete(record);
        }

        await Assert.That(Path.GetDirectoryName(record)).IsEqualTo(SuiteToolLists.SharedFolder);
        await Assert.That(SuiteToolLists.ClientOf(record) is { } child && child != SuiteToolLists.ThisTestHost && SuiteToolLists.HasGone(child))
            .IsTrue()
            .Because($"'{record}' is not keyed by a child test host that has gone");
        await Assert.That(lines.Skip(1).Contains(SuiteToolLists.RemovedPrefix + Path.GetFileName(record), StringComparer.Ordinal))
            .IsTrue()
            .Because($"the child's session ended without removing '{record}'; it said: {string.Join(" | ", lines)}{Environment.NewLine}{console}");
        await Assert.That(leftBehind)
            .IsFalse()
            .Because($"the child's session ended and left '{record}' behind.{Environment.NewLine}{console}");
    }

    /// <summary>
    /// The session end's removal takes the records of its own test host, and a file a write of
    /// one left beside it, and leaves every other file in the folder where it is.
    /// </summary>
    /// <remarks>
    /// Over a scratch data root. The shared folder also holds the records of the installed
    /// BrowserAI's clients, and those have to stay.
    /// </remarks>
    [Test]
    public async Task TheSessionEndsRemovalTakesTheRecordsOfItsOwnTestHostAndNoOther()
    {
        using var data = await ScratchDirectory.CreateAsync("tool-list-removal");

        var own = await SuiteToolLists.PlantAsync(data.Path, SuiteToolLists.ThisTestHost, "suite removal arm");
        var beside = own + ".4242.tmp";
        var another = await SuiteToolLists.PlantAsync(data.Path, SuiteToolLists.ThisTestHost with { CreatedFileTime = SuiteToolLists.ThisTestHost.CreatedFileTime - 1 }, "suite removal arm");
        var unnamed = Path.Combine(Path.GetDirectoryName(own)!, "notes.txt");

        await File.WriteAllTextAsync(beside, "a write of the record left this beside it");
        await File.WriteAllTextAsync(unnamed, "a file whose name names no client");

        var (removed, left) = SuiteToolLists.RemoveTheRecordsOf(data.Path, SuiteToolLists.ThisTestHost);

        await Assert.That(string.Join(" | ", removed.Order(StringComparer.Ordinal)))
            .IsEqualTo(string.Join(" | ", new[] { Path.GetFileName(own), Path.GetFileName(beside) }.Order(StringComparer.Ordinal)));
        await Assert.That(left).IsEmpty();

        await Assert.That(File.Exists(own)).IsFalse();
        await Assert.That(File.Exists(beside)).IsFalse();
        await Assert.That(File.Exists(another)).IsTrue();
        await Assert.That(File.Exists(unnamed)).IsTrue();

        // A data root with no such folder is no failure.
        var (none, nothingLeft) = SuiteToolLists.RemoveTheRecordsOf(Path.Combine(data.Path, "nowhere"), SuiteToolLists.ThisTestHost);

        await Assert.That(none).IsEmpty();
        await Assert.That(nothingLeft).IsEmpty();
    }

    /// <summary>
    /// The clearance snapshot names a tool-list record keyed by a test host of this checkout,
    /// leaves a record keyed by any other client alone, and says none once the record has gone.
    /// </summary>
    /// <remarks>
    /// Driven against a scratch data root through the script's <c>-DataRoot</c>, which the gate
    /// never passes. The start of this test host's session recorded it, so a record keyed by it is
    /// one the reading must name; a record keyed by its pid with another creation time belongs to a
    /// client no session recorded.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task TheClearanceNamesAToolListRecordATestHostLeftBehind()
    {
        using var data = await ScratchDirectory.CreateAsync("clearance-tool-lists");

        var leftBehind = await SuiteToolLists.PlantAsync(data.Path, SuiteToolLists.ThisTestHost, "suite clearance arm");

        _ = await SuiteToolLists.PlantAsync(data.Path, SuiteToolLists.ThisTestHost with { CreatedFileTime = SuiteToolLists.ThisTestHost.CreatedFileTime - 1 }, "suite clearance arm");

        var left = await ToolListReadingAsync(data.Path);

        File.Delete(leftBehind);

        var gone = await ToolListReadingAsync(data.Path);

        await Assert.That(left).IsEqualTo($"  keyed by a test host: {Path.GetFileName(leftBehind)} <<< MUST BE ABSENT");
        await Assert.That(gone).IsEqualTo("  keyed by a test host: none");
    }

    /// <summary>Runs the clearance script over a data root and returns its tool-list line.</summary>
    private static async Task<string> ToolListReadingAsync(string dataRoot)
    {
        var tag = $"suite-tool-lists-{Guid.NewGuid():N}";
        var snapshot = Path.Combine(RepositoryLayout.Root.FullName, ".work", "clearance", $"{tag}.txt");

        await RunTheClearanceScriptAsync(["-Tag", tag, "-DataRoot", dataRoot]);

        try
        {
            var lines = await File.ReadAllLinesAsync(snapshot);

            return lines.Single(line => line.StartsWith("  keyed by a test host: ", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(snapshot);
        }
    }
}
