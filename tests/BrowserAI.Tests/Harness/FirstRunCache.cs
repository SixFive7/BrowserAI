// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Runtime;
using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

/// <summary>Where the browsers of a first-run test came from.</summary>
internal enum FirstRunSource
{
    /// <summary>
    /// Upstream's own installer, over the network, into an empty root. Only this one says anything
    /// about the CDN and about whether the pinned revision can still be downloaded.
    /// </summary>
    Cdn,

    /// <summary>
    /// A tree that a <see cref="Cdn"/> run downloaded within the last hour, copied in by the test
    /// while BrowserAI waited for the marker.
    /// </summary>
    Cache,
}

/// <summary>One cached tree of provisioned browsers, and what its stamp says about it.</summary>
/// <param name="Path">The entry's folder.</param>
/// <param name="BrowsersDirectory">The browsers root inside it.</param>
/// <param name="DownloadedUtc">
/// When it was downloaded, and never when it was last used, or an entry in use would never get too
/// old.
/// </param>
/// <param name="ChromiumRevision">The revision it holds, which has to be this build's.</param>
/// <param name="Files">How many files the stamp recorded.</param>
/// <param name="Bytes">How many bytes the stamp recorded.</param>
internal sealed record FirstRunCacheEntry(
    string Path,
    string BrowsersDirectory,
    DateTimeOffset DownloadedUtc,
    string ChromiumRevision,
    int Files,
    long Bytes);

/// <summary>What the first-run test is about to do, and why.</summary>
/// <param name="Source">Where the tree will come from.</param>
/// <param name="Entry">The entry to copy from, or <see langword="null"/> for a download.</param>
/// <param name="Reason">Why, in one sentence for the run's own output. It is never empty.</param>
internal sealed record FirstRunPlan(FirstRunSource Source, FirstRunCacheEntry? Entry, string Reason);

/// <summary>
/// Keeps the suite from asking Playwright's CDN for a whole browser more than once an hour.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="FirstRunProvisioningTests"/> provisions a browser from an empty root, which downloads
/// all of it, and the suite can run dozens of times a day. Within an hour of a download the test
/// copies that tree in. After that it downloads again and replaces the entry.
/// </para>
/// <para>
/// A run from the cache proves less than a download. So a release run never uses it, every run says
/// in the coverage block which of the two it did, and <c>BROWSERAI_FIRST_RUN_CACHE=off</c> forces a
/// download.
/// </para>
/// <para>
/// An entry is copied into a staging folder, whose name no reader looks for, and then renamed to
/// its final name. A reader sees a whole entry or none, and the name holds a GUID, so two
/// publishers need no lock. The rename does not prove that the entry is still whole, so
/// <see cref="PlanAsync"/> inspects it before every use.
/// </para>
/// </remarks>
internal static class FirstRunCache
{
    /// <summary>
    /// The variable that switches the cache off, with the value <c>off</c> or <c>0</c>.
    /// </summary>
    public const string DisableVariable = "BROWSERAI_FIRST_RUN_CACHE";

    public const string StampFile = "entry.json";

    private const string EntryPrefix = "entry-";
    private const string StagingPrefix = ".staging-";

    /// <summary>
    /// How long <see cref="CommitAsync"/> goes on trying while something holds a file in the tree:
    /// a hang detector.
    /// </summary>
    private static readonly TimeSpan CommitBudget = TestDefaults.ProcessHang;

    /// <summary>
    /// The coverage row. The first-run test writes it and the session's end reads it, after every
    /// test. <see cref="Volatile"/> is enough, because the two never run at the same time.
    /// </summary>
    private static string _row = Row("NOT RUN", "no first-run test has run in this session yet");

    /// <summary>How old a cached tree may be before the CDN is asked again.</summary>
    public static TimeSpan Ttl { get; } = TimeSpan.FromHours(1);

    /// <summary>
    /// Where the entries are: in the repository's ignored <c>.work</c> folder, and away from
    /// <c>%LocalAppData%\BrowserAI</c>, because old entries are deleted here and the real browsers
    /// are there.
    /// </summary>
    public static string Root { get; } = Path.Combine(RepositoryLayout.Root.FullName, ".work", "first-run-cache");

    public static bool IsDisabled { get; } =
        Environment.GetEnvironmentVariable(DisableVariable) is { } value
        && (value.Equals("off", StringComparison.OrdinalIgnoreCase) || value.Equals("0", StringComparison.Ordinal));

    public static string CoverageRow => Volatile.Read(ref _row);

    /// <summary>
    /// Decides where the tree comes from. A pure function, so that the release branch is tested in
    /// every run.
    /// </summary>
    /// <param name="age">
    /// How long ago the newest usable entry was downloaded, or <see langword="null"/> when there is
    /// none.
    /// </param>
    /// <param name="isReleaseRun">Whether <c>BROWSERAI_RELEASE_RUN</c> is set.</param>
    /// <param name="cacheDisabled">Whether <c>BROWSERAI_FIRST_RUN_CACHE=off</c> is set.</param>
    public static FirstRunSource Decide(TimeSpan? age, bool isReleaseRun, bool cacheDisabled) =>
        !isReleaseRun
        && !cacheDisabled
        && age is { } elapsed

        // A negative age is a stamp in the future, from a changed clock or an edited file. It is
        // refused, because such an entry would stay fresh too long.
        && elapsed >= TimeSpan.Zero
        && elapsed <= Ttl
            ? FirstRunSource.Cache
            : FirstRunSource.Cdn;

    /// <summary>Chooses this run's source, and says why in a sentence the run prints.</summary>
    public static async Task<FirstRunPlan> PlanAsync()
    {
        var (entry, refusal) = await NewestAsync(Root);
        var age = entry is null ? default(TimeSpan?) : DateTimeOffset.UtcNow - entry.DownloadedUtc;
        var source = Decide(age, SuiteEnvironment.IsReleaseRun, IsDisabled);

        if (source is FirstRunSource.Cache)
        {
            return new FirstRunPlan(
                source,
                entry,
                $"seeded from a tree the CDN served {Minutes(age!.Value)} ago; nothing was downloaded in this run");
        }

        var why = SuiteEnvironment.IsReleaseRun
            ? $"{SuiteEnvironment.ReleaseRunVariable} is set, so the cache is bypassed and the CDN is asked"
            : IsDisabled
                ? $"{DisableVariable} is set, so the cache is bypassed and the CDN is asked"
                : age is { } elapsed
                    ? $"the newest cached tree was downloaded {Minutes(elapsed)} ago, past the {Minutes(Ttl)} ceiling"
                    : refusal;

        return new FirstRunPlan(source, null, DownloadedFromTheCdn(why));
    }

    /// <summary>
    /// The coverage block's sentence for a download. The size comes from the constant that the
    /// provisioning refusal quotes, so that the two cannot differ.
    /// </summary>
    public static string DownloadedFromTheCdn(string why) =>
        $"downloaded {BrowserProvisioner.DownloadSizeFor(SessionManager.DefaultBrowser)} from the CDN because {why}";

    /// <summary>
    /// Records what the first-run test did, for the coverage block. <paramref name="note"/> says
    /// what publishing the tree did.
    /// </summary>
    public static void Record(FirstRunPlan plan, TimeSpan elapsed, string note)
    {
        ArgumentNullException.ThrowIfNull(plan);

        Volatile.Write(
            ref _row,
            Row(
                plan.Source is FirstRunSource.Cdn ? "CDN    " : "CACHED ",
                $"{plan.Reason} ({elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)} s). {note}"));
    }

    /// <summary>
    /// Copies a cached tree into a browsers root, and writes the completion markers last.
    /// </summary>
    /// <remarks>
    /// A BrowserAI process is watching the folder during the copy, and it takes a browser for
    /// installed as soon as <c>INSTALLATION_COMPLETE</c> is there. A marker that came before the
    /// files would make it start half a Chromium.
    /// </remarks>
    public static async Task SeedIntoAsync(string browsersDirectory, FirstRunCacheEntry entry)
    {
        ArgumentNullException.ThrowIfNull(browsersDirectory);
        ArgumentNullException.ThrowIfNull(entry);

        var markers = new List<string>();

        await CopyTreeAsync(entry.BrowsersDirectory, browsersDirectory, markers);

        foreach (var marker in markers)
        {
            await InstallationMarker.WriteAsync(Path.GetDirectoryName(marker)!);
        }
    }

    /// <summary>
    /// Publishes a tree that was just downloaded as the newest entry, and removes the others. It
    /// returns a sentence that says where the tree went, or why it did not.
    /// </summary>
    /// <remarks>
    /// It never throws: without an entry the next run downloads again, and the test that just
    /// proved the provisioning must not fail for that.
    /// </remarks>
    /// <param name="browsersDirectory">The root that the download filled.</param>
    /// <param name="downloadedUtc">When it was downloaded.</param>
    /// <param name="root">
    /// The cache root: <see cref="Root"/>, or a scratch folder in the tests of this type, which
    /// must not remove the real entries.
    /// </param>
    public static async Task<string> PublishAsync(string browsersDirectory, DateTimeOffset downloadedUtc, string root)
    {
        ArgumentNullException.ThrowIfNull(browsersDirectory);
        ArgumentNullException.ThrowIfNull(root);

        var staging = Path.Combine(root, StagingPrefix + Guid.NewGuid().ToString("N"));

        try
        {
            _ = Directory.CreateDirectory(root);

            var browsers = Path.Combine(staging, "browsers");

            await CopyTreeAsync(browsersDirectory, browsers, markers: null);

            var (files, bytes) = Census(browsers);

            await File.WriteAllTextAsync(
                Path.Combine(staging, StampFile),
                new JsonObject
                {
                    ["_what_this_is"] = "A provisioned browsers tree the suite downloaded for real, kept so that the next hour of runs need not download it again. Deleting this directory costs one download.",
                    ["downloadedUtc"] = downloadedUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
                    ["chromiumRevision"] = BrowserAiPaths.ChromiumRevision,
                    ["files"] = files,
                    ["bytes"] = bytes,
                }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

            // From here on readers see the entry.
            var published = Path.Combine(
                root,
                $"{EntryPrefix}{downloadedUtc.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)}-{Guid.NewGuid():N}");

            await CommitAsync(staging, published);
            Prune(root, published);

            return $"Cached {files} files / {bytes} B for the next {Minutes(Ttl)}.";
        }
#pragma warning disable CA1031
        catch (Exception failure)
#pragma warning restore CA1031
        {
            _ = ScratchDirectory.RemoveTree(staging);

            return $"NOT cached ({failure.GetType().Name}: {failure.Message}), so the next run downloads again.";
        }
    }

    /// <summary>
    /// The newest whole entry, or why there is none. An entry that is only too old is returned as
    /// well: <see cref="Decide"/> refuses it, with a sentence of its own, so that the output tells
    /// an old entry from a broken one.
    /// </summary>
    public static async Task<(FirstRunCacheEntry? Entry, string Reason)> NewestAsync(string root)
    {
        ArgumentNullException.ThrowIfNull(root);

        if (!Directory.Exists(root))
        {
            return (null, $"no cached tree exists yet under '{root}'");
        }

        var refusals = new List<string>();

        foreach (var candidate in Directory.EnumerateDirectories(root, EntryPrefix + "*")
            .OrderByDescending(directory => directory, StringComparer.Ordinal))
        {
            var (entry, refusal) = await InspectAsync(candidate);

            if (entry is not null)
            {
                return (entry, string.Empty);
            }

            refusals.Add(refusal);
        }

        return (
            null,
            refusals.Count is 0
                ? $"no cached tree exists yet under '{root}'"
                : $"every cached tree was refused: {string.Join("; ", refusals)}");
    }

    /// <summary>
    /// Checks that an entry is whole, and returns it, or says what is wrong with it. An entry can
    /// lose a file after it was published.
    /// </summary>
    public static async Task<(FirstRunCacheEntry? Entry, string Reason)> InspectAsync(string candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        var name = Path.GetFileName(candidate);
        var stamp = Path.Combine(candidate, StampFile);
        var browsers = Path.Combine(candidate, "browsers");

        DateTimeOffset downloaded;
        string revision;
        int files;
        long bytes;

        try
        {
            using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(stamp));

            downloaded = DateTimeOffset.Parse(
                document.RootElement.GetProperty("downloadedUtc").GetString()!,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

            revision = document.RootElement.GetProperty("chromiumRevision").GetString()!;
            files = document.RootElement.GetProperty("files").GetInt32();
            bytes = document.RootElement.GetProperty("bytes").GetInt64();
        }
#pragma warning disable CA1031 // Whatever is wrong with the stamp, the answer is to download.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            return (null, $"{name} has no readable {StampFile} ({failure.GetType().Name})");
        }

        if (!string.Equals(revision, BrowserAiPaths.ChromiumRevision, StringComparison.Ordinal))
        {
            return (null, $"{name} holds chromium-{revision} and this build wants chromium-{BrowserAiPaths.ChromiumRevision}");
        }

        var chromium = Path.Combine(browsers, $"chromium-{BrowserAiPaths.ChromiumRevision}");

        if (!File.Exists(Path.Combine(chromium, BrowsersManifest.InstallationCompleteMarker)))
        {
            return (null, $"{name} carries no {BrowsersManifest.InstallationCompleteMarker} for chromium-{BrowserAiPaths.ChromiumRevision}");
        }

        if (!File.Exists(Path.Combine(chromium, "chrome-win64", "chrome.exe")))
        {
            return (null, $"{name} carries no chrome-win64\\chrome.exe");
        }

        // Both helpers, because BrowserAI counts an install that left one out as failed.
        if (BrowserAiPaths.SharedComponentDirectoriesIn(browsers)
            .FirstOrDefault(static helper => !File.Exists(Path.Combine(helper, BrowsersManifest.InstallationCompleteMarker))) is { } missing)
        {
            return (null, $"{name} carries no {BrowsersManifest.InstallationCompleteMarker} for {Path.GetFileName(missing)}");
        }

        // The first-run test asserts that BrowserAI installs no headless shell. An entry that held
        // one would make that fail, or hide what the install did.
        if (Directory.EnumerateDirectories(browsers, "chromium_headless_shell-*").Any())
        {
            return (null, $"{name} carries a chromium_headless_shell-*, which no BrowserAI install ever produces");
        }

        var census = Census(browsers);

        return census == (files, bytes)
            ? (new FirstRunCacheEntry(candidate, browsers, downloaded, revision, files, bytes), string.Empty)
            : (null, $"{name} holds {census.Files} files / {census.Bytes} B where its stamp records {files} / {bytes}");
    }

    /// <summary>
    /// Renames a staging folder to its published name, and tries again while something holds a file
    /// inside it.
    /// </summary>
    /// <remarks>
    /// Windows refuses to rename a folder while a file below it is open, and a virus scanner opens
    /// every file right after it is written. A lock between publishers would not help against that.
    /// When the time is up the last failure is thrown.
    /// </remarks>
    private static async Task CommitAsync(string staging, string published)
    {
        var clock = Stopwatch.StartNew();

        while (true)
        {
            try
            {
                Directory.Move(staging, published);
                return;
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                if (clock.Elapsed >= CommitBudget)
                {
                    throw;
                }

                await Task.Delay(5);
            }
        }
    }

    /// <summary>
    /// Removes every entry but the one just published, because each is about 430 MB. A staging
    /// folder older than <see cref="Ttl"/> goes too: it is from a run that died while it published.
    /// </summary>
    private static void Prune(string root, string keep)
    {
        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            var name = Path.GetFileName(directory);

            var stale = name.StartsWith(EntryPrefix, StringComparison.Ordinal)
                ? !string.Equals(directory, keep, StringComparison.OrdinalIgnoreCase)
                : name.StartsWith(StagingPrefix, StringComparison.Ordinal)
                    && DateTime.UtcNow - Directory.GetLastWriteTimeUtc(directory) > Ttl;

            if (stale)
            {
                _ = ScratchDirectory.RemoveTree(directory);
            }
        }
    }

    /// <summary>
    /// Copies a tree. With <paramref name="markers"/> given, every <c>INSTALLATION_COMPLETE</c> is
    /// left out and its destination is added to that list, for the caller to write last.
    /// </summary>
    private static async Task CopyTreeAsync(string source, string destination, List<string>? markers)
    {
        _ = Directory.CreateDirectory(destination);

        foreach (var file in Directory.EnumerateFiles(source))
        {
            var name = Path.GetFileName(file);
            var target = Path.Combine(destination, name);

            // The claim file is not part of a provisioned tree. An open session holds it in the
            // browsers root, so copying over it would fail.
            if (string.Equals(name, MaintenanceLock.FileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (markers is not null && name is BrowsersManifest.InstallationCompleteMarker)
            {
                markers.Add(target);
                continue;
            }

            await TestFiles.CopyAsync(file, target, overwrite: true);
        }

        foreach (var child in Directory.EnumerateDirectories(source))
        {
            await CopyTreeAsync(child, Path.Combine(destination, Path.GetFileName(child)), markers);
        }
    }

    private static (int Files, long Bytes) Census(string directory)
    {
        var files = 0;
        var bytes = 0L;

        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            files++;
            bytes += new FileInfo(file).Length;
        }

        return (files, bytes);
    }

    private static string Row(string state, string witness) =>
        "  " + "first-run bytes".PadRight(20) + state + "  " + witness;

    private static string Minutes(TimeSpan span) =>
        span.TotalMinutes < 1
            ? $"{span.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)} s"
            : $"{span.TotalMinutes.ToString("F0", CultureInfo.InvariantCulture)} min";
}
