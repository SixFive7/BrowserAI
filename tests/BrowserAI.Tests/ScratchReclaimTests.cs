// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The reclaim of the scratch root that the runs of every worktree share, driven from a second test
/// host as another worktree's run drives it.
/// </summary>
/// <remarks>
/// A reclaim with no owner check deletes the live folder of another worktree's run. An installer
/// test that loses its folder leaves its Settings entry, shortcut, sign-in task and PATH entry on
/// the machine.
/// </remarks>
internal sealed partial class ScratchReclaimTests
{
    /// <summary>
    /// A second test host's reclaim takes the folders whose owners are gone, names each with the time
    /// and itself, and leaves a live run's folder alone.
    /// </summary>
    /// <remarks>
    /// It takes two hosts, because the pass runs once per process, before anything of that process
    /// exists. There are folders for each answer: this host's own, which must survive; one whose owner
    /// record names a run that is gone; and two with no record, of which only the two days old one may
    /// go, because an older version of the harness may be using a young one.
    /// </remarks>
    [Test]
    public async Task AnotherTestHostsReclaimTakesOnlyTheFoldersWhoseOwnersAreGone()
    {
        // The second host's half. The variable is set only by the launcher below.
        if (Environment.GetEnvironmentVariable(ScratchRoot.ReclaimProbeVariable) is { Length: > 0 } probeReport)
        {
            var lines = await ScratchRoot.ReclaimProfileScratchNowAsync();
            var self = string.Create(CultureInfo.InvariantCulture, $"{Environment.ProcessId}@{ProcessIdentity.CreationTimeOf(Environment.ProcessId)}");

            await File.WriteAllLinesAsync(probeReport, [$"host={self}", .. lines]);
            return;
        }

        var host = Path.Combine(AppContext.BaseDirectory, "BrowserAI.Tests.exe");

        await Assert.That(File.Exists(host)).IsTrue().Because(host);

        using var live = await ScratchDirectory.CreateUnderProfileAsync("reclaim-live-owner");
        var marker = Path.Combine(live.Path, "still-here.txt");

        await File.WriteAllTextAsync(marker, "a live run's app root");

        var root = await ScratchRoot.ProfileScratchAsync();
        var dead = Path.Combine(root, $"reclaim-dead-owner-{Guid.NewGuid():N}");
        var young = Path.Combine(root, $"reclaim-unowned-young-{Guid.NewGuid():N}");
        var old = Path.Combine(root, $"reclaim-unowned-old-{Guid.NewGuid():N}");

        // A gone run's folder with a file this host keeps open with no delete sharing, so the second
        // host can take only part of it. The log must not say that it is deleted.
        var held = Path.Combine(root, $"reclaim-dead-owner-held-{Guid.NewGuid():N}");
        FileStream? holding = null;

        try
        {
            await File.WriteAllTextAsync(dead + ScratchRoot.OwnerSuffix, ScratchRoot.OwnerRecord(new InstallerLockHolder(Environment.ProcessId, 1)));
            _ = Directory.CreateDirectory(dead);
            await File.WriteAllTextAsync(Path.Combine(dead, "left-behind.txt"), "a killed run's app root");

            await File.WriteAllTextAsync(held + ScratchRoot.OwnerSuffix, ScratchRoot.OwnerRecord(new InstallerLockHolder(Environment.ProcessId, 1)));
            _ = Directory.CreateDirectory(held);
            await File.WriteAllTextAsync(Path.Combine(held, "gone.txt"), "a file the reclaim can take");
            holding = new FileStream(Path.Combine(held, "still-open.txt"), FileMode.Create, FileAccess.ReadWrite, FileShare.Read, bufferSize: 4096, FileOptions.Asynchronous);

            _ = Directory.CreateDirectory(young);
            _ = Directory.CreateDirectory(old);
            Directory.SetCreationTimeUtc(old, DateTime.UtcNow.AddDays(-2));

            using var probe = await ScratchDirectory.CreateAsync("reclaim-second-host");
            var report = Path.Combine(probe.Path, "reclaim.txt");

            // Started outside a job object, so the spawn record that the runner writes is the only thing
            // that can name it if this run is killed meanwhile.
            var run = await ChildRunner.RunAsync(
                host,
                ["--disable-logo", "--treenode-filter", "/*/*/ScratchReclaimTests/" + nameof(AnotherTestHostsReclaimTakesOnlyTheFoldersWhoseOwnersAreGone)],
                AppContext.BaseDirectory,
                TestDefaults.ProcessHang,
                new Dictionary<string, string?> { [ScratchRoot.ReclaimProbeVariable] = report },
                encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var console = run.StandardOutput + run.StandardError;

            await Assert.That(run.Exited).IsTrue().Because(console);

            await Assert.That(File.Exists(report)).IsTrue().Because(console);

            var said = await File.ReadAllLinesAsync(report);
            var everything = string.Join(Environment.NewLine, said);

            await Assert.That(File.Exists(marker))
                .IsTrue()
                .Because($"another test host's reclaim deleted '{live.Path}', whose owner, this host, is running.{Environment.NewLine}{everything}");
            await Assert.That(Directory.Exists(young)).IsTrue().Because(everything);
            await Assert.That(Directory.Exists(dead)).IsFalse().Because(everything);
            await Assert.That(File.Exists(dead + ScratchRoot.OwnerSuffix)).IsFalse().Because(everything);
            await Assert.That(Directory.Exists(old)).IsFalse().Because(everything);

            // Every deletion is named with the moment, in UTC, and with the host that did it.
            var deleter = said[0]["host=".Length..];

            foreach (var folder in new[] { dead, old })
            {
                var line = said.SingleOrDefault(entry => entry.StartsWith($"deleted {folder} ", StringComparison.Ordinal));

                await Assert.That(line).IsNotNull().Because(everything);
                await Assert.That(Deletion().IsMatch(line!)).IsTrue().Because(line!);
                await Assert.That(line!).Contains($" by {deleter}");
            }

            await Assert.That(said.Any(entry => entry.Contains(live.Path, StringComparison.OrdinalIgnoreCase))).IsFalse().Because(everything);

            // And the machine's process log carries the same, under the second host's own identity.
            var at = deleter.IndexOf('@', StringComparison.Ordinal);
            var records = await ProcessLogRecords.ForAsync(
                int.Parse(deleter[..at], NumberStyles.None, CultureInfo.InvariantCulture),
                long.Parse(deleter[(at + 1)..], NumberStyles.None, CultureInfo.InvariantCulture));

            await Assert.That(records).Contains(dead);
            await Assert.That(records).Contains(old);

            // The folder that would not go whole: the pass's own line and the process log's both say that
            // part of it went, and the file still open is still there.
            await Assert.That(said.Any(entry => entry.StartsWith($"deleted part of {held} ", StringComparison.Ordinal))).IsTrue().Because(everything);
            await Assert.That(File.Exists(Path.Combine(held, "still-open.txt"))).IsTrue();
            await Assert.That(records).Contains($"deleted part of {held} at ").Because(records);
            await Assert.That(records).DoesNotContain($"deleted {held} at ").Because(records);
        }
        finally
        {
            if (holding is not null)
            {
                await holding.DisposeAsync();
            }

            foreach (var folder in new[] { dead, young, old, held })
            {
                _ = ScratchDirectory.RemoveTree(folder);
                File.Delete(folder + ScratchRoot.OwnerSuffix);
            }
        }
    }

    /// <summary>
    /// The sweep of the session index takes the entries of sessions under the scratch root. The person's own
    /// session stays in it, also when its folder's name only begins like the scratch root's.
    /// </summary>
    [Test]
    public async Task OnlyAnIndexEntryOfASessionUnderTheScratchRootIsTaken()
    {
        using var index = await ScratchDirectory.CreateAsync("reclaim-index");

        const string Root = @"C:\Users\someone\AppData\Local\BrowserAI-test-scratch";

        (string Name, string Session, bool Stays)[] entries =
        [
            ("under", Root + @"\slice-1\session", false),
            ("under-in-another-case", Root.ToUpperInvariant() + @"\slice-2\session", false),
            ("beside", Root + @"-kept\session", true),
            ("elsewhere", @"C:\Users\someone\work\session", true),
        ];

        foreach (var (name, session, _) in entries)
        {
            await File.WriteAllTextAsync(Path.Combine(index.Path, name), session + "\n");
        }

        await ScratchRoot.ReclaimStrayIndexEntriesAsync(index.Path, Root);

        var wrong = entries
            .Where(entry => File.Exists(Path.Combine(index.Path, entry.Name)) != entry.Stays)
            .Select(entry => $"{entry.Session} {(entry.Stays ? "was taken" : "was left")}");

        await Assert.That(string.Join(Environment.NewLine, wrong)).IsEmpty();
    }

    /// <summary>
    /// A deletion as the reclaim names it: the folder, the UTC moment, and the host that deleted it as
    /// <c>pid@createdFileTime</c>.
    /// </summary>
    [GeneratedRegex(@"^deleted .+ at \d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?Z by \d+@\d+", RegexOptions.CultureInvariant)]
    private static partial Regex Deletion();
}
