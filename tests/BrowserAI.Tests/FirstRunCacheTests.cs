// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The cache that keeps <see cref="FirstRunProvisioningTests"/> to one download an hour, and the
/// refusals that keep a bad cache from being used.
/// </summary>
/// <remarks>
/// A cache that never expires, that trusts a stamp in the future, that a release run reads or that
/// accepts half a tree would stop that test from testing a first run. Nothing here downloads or
/// touches <see cref="FirstRunCache.Root"/>: publishing there would remove the real entry under a
/// first-run test that runs at the same time.
/// </remarks>
internal sealed class FirstRunCacheTests
{
    [Test]
    public async Task TheCeilingIsAnHourAndAReleaseRunAlwaysAsksTheCdn()
    {
        // The ordinary case, and the only one that avoids a download.
        await Assert.That(FirstRunCache.Decide(TimeSpan.FromMinutes(59), isReleaseRun: false, cacheDisabled: false))
            .IsEqualTo(FirstRunSource.Cache);

        // One minute past the hour, the CDN is asked.
        await Assert.That(FirstRunCache.Decide(TimeSpan.FromMinutes(61), isReleaseRun: false, cacheDisabled: false))
            .IsEqualTo(FirstRunSource.Cdn);

        await Assert.That(FirstRunCache.Ttl).IsEqualTo(TimeSpan.FromHours(1));

        // A release run always downloads: no release is cut on a cached tree.
        await Assert.That(FirstRunCache.Decide(TimeSpan.FromMinutes(1), isReleaseRun: true, cacheDisabled: false))
            .IsEqualTo(FirstRunSource.Cdn);

        // And the manual override, so that forcing a download needs no edit.
        await Assert.That(FirstRunCache.Decide(TimeSpan.FromMinutes(1), isReleaseRun: false, cacheDisabled: true))
            .IsEqualTo(FirstRunSource.Cdn);

        // No usable entry at all.
        await Assert.That(FirstRunCache.Decide(null, isReleaseRun: false, cacheDisabled: false))
            .IsEqualTo(FirstRunSource.Cdn);
    }

    [Test]
    public async Task AStampInTheFutureIsRefusedRatherThanTrustedForever()
    {
        // A clock that changed, or a stamp that somebody edited. It counts as not fresh, because
        // the other reading would trust it for good.
        await Assert.That(FirstRunCache.Decide(TimeSpan.FromMinutes(-1), isReleaseRun: false, cacheDisabled: false))
            .IsEqualTo(FirstRunSource.Cdn);

        await Assert.That(FirstRunCache.Decide(TimeSpan.FromDays(-400), isReleaseRun: false, cacheDisabled: false))
            .IsEqualTo(FirstRunSource.Cdn);
    }

    [Test]
    public async Task AnEntryIsPublishedByARenameAndIsFoundBackWholeOrNotAtAll()
    {
        using var scratch = await ScratchDirectory.CreateAsync("first-run-cache-round-trip");

        var root = Path.Combine(scratch.Path, "cache");
        var downloaded = DateTimeOffset.UtcNow;

        // Asserted, because a publish that failed says so in this sentence and nowhere else.
        await Assert.That(await FirstRunCache.PublishAsync(await PlantAsync(Path.Combine(scratch.Path, "browsers")), downloaded, root))
            .StartsWith("Cached ");

        var (entry, refusal) = await FirstRunCache.NewestAsync(root);

        await Assert.That(refusal).IsEmpty();
        await Assert.That(entry).IsNotNull();
        await Assert.That(entry!.ChromiumRevision).IsEqualTo(BrowserAiPaths.ChromiumRevision);
        await Assert.That(File.Exists(Path.Combine(entry.BrowsersDirectory, $"chromium-{BrowserAiPaths.ChromiumRevision}", "chrome-win64", "chrome.exe"))).IsTrue();

        // Nothing is left half published: a staging folder has a name that readers skip, and the
        // rename is what makes an entry visible.
        await Assert.That(Directory.EnumerateDirectories(root).Count()).IsEqualTo(1);

        // A second publish replaces the first. A real entry is about 430 MiB, so they must not pile
        // up.
        await Assert.That(await FirstRunCache.PublishAsync(await PlantAsync(Path.Combine(scratch.Path, "browsers-again")), downloaded.AddSeconds(1), root))
            .StartsWith("Cached ");

        await Assert.That(Directory.EnumerateDirectories(root).Count()).IsEqualTo(1);
    }

    [Test]
    public async Task EveryWayATreeCanBeIncompleteIsRefusedWithTheReason()
    {
        using var scratch = await ScratchDirectory.CreateAsync("first-run-cache-refusals");

        // The count of files, which the rename cannot check: an entry that lost a file after it was
        // published still has every marker. The removed file is one that nothing else looks at.
        await Assert.That(await RefusalForAsync(scratch, "truncated", entry =>
        {
            File.Delete(Path.Combine(entry, "browsers", $"chromium-{BrowserAiPaths.ChromiumRevision}", "chrome-win64", "resources.pak"));
            return Task.CompletedTask;
        }))
            .Contains("where its stamp records");

        // The marker BrowserAI reads. Without it the product would download anyway, and the run
        // would report the opposite.
        await Assert.That(await RefusalForAsync(scratch, "unmarked", entry =>
        {
            File.Delete(Path.Combine(entry, "browsers", $"chromium-{BrowserAiPaths.ChromiumRevision}", BrowsersManifest.InstallationCompleteMarker));
            return Task.CompletedTask;
        }))
            .Contains(BrowsersManifest.InstallationCompleteMarker);

        // An install that left a helper out, whose files the stamp counts right. The first-run test waits for
        // the marker of each, so with such a cache it would wait for something nobody writes.
        foreach (var helper in BrowserAiPaths.SharedComponentDirectoriesIn(string.Empty))
        {
            var root = Path.Combine(scratch.Path, $"without-{helper}");
            var browsers = await PlantAsync(Path.Combine(scratch.Path, $"without-{helper}-browsers"));

            _ = ScratchDirectory.RemoveTree(Path.Combine(browsers, helper));

            await Assert.That(await FirstRunCache.PublishAsync(browsers, DateTimeOffset.UtcNow, root)).StartsWith("Cached ");

            var (entry, reason) = await FirstRunCache.NewestAsync(root);

            await Assert.That(entry).IsNull().Because(helper);
            await Assert.That(reason).Contains($"for {helper}");
        }

        // A cached headless shell is refused, or the first-run test's check that there is none
        // would say nothing about `--no-shell`.
        await Assert.That(await RefusalForAsync(scratch, "with-shell", async entry =>
            await InstallationMarker.WriteAsync(Path.Combine(entry, "browsers", $"chromium_headless_shell-{BrowserAiPaths.ChromiumRevision}"))))
            .Contains("chromium_headless_shell");

        // Another revision: the tree is whole and belongs to another build.
        await Assert.That(await RefusalForAsync(scratch, "old-revision", async entry =>
            await File.WriteAllTextAsync(
                Path.Combine(entry, FirstRunCache.StampFile),
                (await File.ReadAllTextAsync(Path.Combine(entry, FirstRunCache.StampFile)))
                    .Replace($"\"{BrowserAiPaths.ChromiumRevision}\"", "\"1\"", StringComparison.Ordinal))))
            .Contains("this build wants");

        // And a stamp that cannot be read at all.
        await Assert.That(await RefusalForAsync(scratch, "no-stamp", async entry =>
            await File.WriteAllTextAsync(Path.Combine(entry, FirstRunCache.StampFile), "{ not json")))
            .Contains(FirstRunCache.StampFile);
    }

    [Test]
    public async Task TheCoverageBlockAlwaysSaysWhereTheBytesCameFrom()
    {
        // This row shows when a run did not download. What it says depends on whether the first-run
        // test has run yet, so any of its three answers will do.
        SuiteEnvironment.InsteadOfTheMachine = MadeUpReadings.WholeMachine;

        var summary = await SuiteEnvironment.SummaryAsync();

        await Assert.That(summary).Contains("first-run bytes");
        await Assert.That(summary.Contains("CDN", StringComparison.Ordinal)
            || summary.Contains("CACHED", StringComparison.Ordinal)
            || summary.Contains("NOT RUN", StringComparison.Ordinal)).IsTrue();
    }

    /// <summary>
    /// The figure in the coverage block reads as a measurement, so it must come from the constant
    /// and not be typed into the sentence.
    /// </summary>
    /// <remarks>
    /// That the constant is right is held by
    /// <c>ProvisioningTests.TheQuotedFirstRunDownloadSizeIsTheFigureTheKnowledgeBasePublishes</c>.
    /// </remarks>
    [Test]
    public async Task TheDownloadFigureInTheCoverageLineComesFromTheConstant()
    {
        var sentence = FirstRunCache.DownloadedFromTheCdn("some reason");
        var quoted = BrowserProvisioner.DownloadSizeFor(SessionManager.DefaultBrowser);

        await Assert.That(sentence)
            .Contains(quoted)
            .Because("the coverage block reads as a measurement and must carry the figure every other caller quotes");

        await Assert.That(sentence).Contains("some reason");

        // The control: the figure comes from the byte count and does not match by chance.
        await Assert.That(quoted)
            .IsEqualTo(BrowserProvisioner.Megabytes(BrowserProvisioner.FirstRunDownloadBytes[SessionManager.DefaultBrowser]))
            .Because("a figure that did not come from the byte count could still read correctly by coincidence");

        // And no typed figure: a new measurement does not correct a literal.
        await Assert.That(sentence.Contains("203.8", StringComparison.Ordinal))
            .IsFalse()
            .Because("that is the figure of chromium 1237, and a literal here does not follow a new measurement");
    }

    /// <summary>
    /// Publishes a small tree, breaks it with <paramref name="damage"/>, and returns the reason it
    /// was refused.
    /// </summary>
    private static async Task<string> RefusalForAsync(ScratchDirectory scratch, string label, Func<string, Task> damage)
    {
        var root = Path.Combine(scratch.Path, label);

        // The sentence is read, because publishing never throws: a failure would show up below as
        // an empty folder, without a reason.
        var published = await FirstRunCache.PublishAsync(await PlantAsync(Path.Combine(scratch.Path, $"{label}-browsers")), DateTimeOffset.UtcNow, root);

        var entry = Directory.EnumerateDirectories(root).SingleOrDefault()
            ?? throw new InvalidOperationException(
                $"Nothing was published under '{root}'. Publish said: {published}");

        await damage(entry);

        return (await FirstRunCache.NewestAsync(root)).Reason;
    }

    /// <summary>
    /// Makes the smallest tree the cache accepts, and returns its path. The cache checks names,
    /// markers and a count, so none of it needs a real Chromium.
    /// </summary>
    private static async Task<string> PlantAsync(string browsers)
    {
        var chromium = Path.Combine(browsers, $"chromium-{BrowserAiPaths.ChromiumRevision}");

        _ = Directory.CreateDirectory(Path.Combine(chromium, "chrome-win64"));

        await File.WriteAllTextAsync(Path.Combine(chromium, "chrome-win64", "chrome.exe"), "not a browser");

        // A file nothing looks at by name, so that only the count can miss it.
        await File.WriteAllTextAsync(Path.Combine(chromium, "chrome-win64", "resources.pak"), "not resources");

        await InstallationMarker.WriteAsync(chromium);
        await InstallationMarker.WriteHelpersAsync(browsers);

        return browsers;
    }
}
