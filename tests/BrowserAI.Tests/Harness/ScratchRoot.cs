// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using BrowserAI.Logging;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The suite's scratch root, swept once per run before anything else. A run that was killed
/// leaves processes, named objects and folders behind, and the next run would report them as
/// failures of its own. The sweep never fails a run: what it cannot delete stays.
/// </summary>
/// <remarks>
/// <see cref="ProfileScratchAsync"/> is one folder for every checkout of this repository, so
/// runs in other worktrees use it at the same time. Each folder in it has a record beside it
/// that names its owner by pid and creation time, and the sweep takes only folders whose
/// owner is gone. <c>ScratchReclaimTests</c> drives that from a second test host.
/// </remarks>
internal static class ScratchRoot
{
    /// <summary>What an owner record's file name adds to its folder's name.</summary>
    public const string OwnerSuffix = ".owner";

    /// <summary>
    /// The variable that makes a child test host run the sweep of the shared root, over a root of its
    /// parent's as well, and that names the folder with that root, where it writes what it did.
    /// </summary>
    public const string ReclaimProbeVariable = "BROWSERAI_SCRATCH_RECLAIM_PROBE";

    /// <summary>The category of the sweep's own records in the process log.</summary>
    private const string AnnouncementCategory = "BrowserAI.Tests.ScratchReclaim";

    /// <summary>Lets the sweep run once. A semaphore, because a lock cannot be held across an await.</summary>
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static volatile bool _reclaimed;

    /// <summary>
    /// How old a folder without an owner record has to be before the sweep takes it. A younger
    /// one may belong to a run of an older harness that writes no records; no run lasts a day.
    /// </summary>
    private static readonly TimeSpan UnownedAge = TimeSpan.FromDays(1);

    /// <summary>How long a record that names nobody counts as one that is being written.</summary>
    private static readonly TimeSpan UnreadableOwnerGrace = TimeSpan.FromSeconds(10);

    /// <summary>This process, as an owner record names it.</summary>
    private static readonly Lazy<InstallerLockHolder> Self = new(() =>
        new InstallerLockHolder(Environment.ProcessId, ProcessIdentity.CreationTimeOf(Environment.ProcessId)));

    /// <summary>What an owner record says about the folder beside it.</summary>
    private enum Ownership
    {
        /// <summary>There is no record, or it still names nobody after its grace.</summary>
        None,

        /// <summary>The owner is writing its record.</summary>
        Writing,

        /// <summary>The owner is running.</summary>
        Alive,

        /// <summary>The owner is gone.</summary>
        Gone,
    }

    /// <summary>Everything that could not be removed so far, by the sweep and by the questions. Only the holder of <see cref="Gate"/> uses it.</summary>
    private static readonly List<string> Survivors = [];

    /// <summary>Everything the sweep could not remove. A test asserts that it is empty.</summary>
    /// <remarks>
    /// A list of its own, made when the sweep ended: a later question adds what it could not remove to
    /// <see cref="Survivors"/>, also while that test goes through this one.
    /// </remarks>
    public static IReadOnlyList<string> LastPassSurvivors { get; private set; } = [];

    /// <summary>
    /// Every line of the spawn-record half of the sweep. Most say that a recorded process is
    /// long gone, which is healthy; only a process it could not end is a survivor.
    /// </summary>
    public static List<string> LastPassReport { get; } = [];

    /// <summary>Whether the sweep has run in this process.</summary>
    public static bool HasReclaimed => _reclaimed;

    /// <summary>
    /// <c>&lt;repo&gt;\.work\test-scratch</c>, created and swept on first use. A quick check has
    /// <c>quick-scratch</c> beside it, because its sweep would empty the folder of a gate that runs
    /// in the same checkout.
    /// </summary>
    public static async Task<string> PathAsync()
    {
        await EnsureReclaimedAsync();
        return RepositoryScratch;
    }

    /// <summary>
    /// <c>%LocalAppData%\BrowserAI-test-scratch</c>, created and swept on first use. Only for an
    /// app root of a published BrowserAI, which refuses to start with one outside the user's
    /// profile (<see cref="BrowserAI.Hosting.InstallRootScope"/>). It lies beside the product's
    /// own root and not in it, so that no sweep can reach the developer's sessions and browsers.
    /// </summary>
    public static async Task<string> ProfileScratchAsync()
    {
        await EnsureReclaimedAsync();
        return ProfileAnchoredScratch;
    }

    /// <summary>
    /// The path of <see cref="PathAsync"/> without the sweep. <see cref="WindowWatch"/> needs it
    /// at the start of every test host, also of a child, and a sweep there would delete the
    /// parent's live folders.
    /// </summary>
    public static string PathAsComposed => RepositoryScratch;

    /// <summary>The path of <see cref="ProfileScratchAsync"/> without the sweep.</summary>
    public static string ProfileScratchAsComposed => ProfileAnchoredScratch;

    private static string RepositoryScratch =>
        Canonical(System.IO.Path.Combine(RepositoryLayout.Root.FullName, ".work", QuickCheck.IsOn ? "quick-scratch" : "test-scratch"));

    /// <summary>The root of <see cref="CreateForAQuestionAsync"/>, which every test host of this checkout shares.</summary>
    internal static string QuestionScratch => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(RepositoryScratch)!, "question-scratch");

    private static string ProfileAnchoredScratch =>
        Canonical(System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
            "BrowserAI-test-scratch"));

    /// <summary>
    /// The file system's own spelling of a root, or the composed one when it cannot be asked. The
    /// product answers with that spelling, so a root in the shell's casing would make every
    /// ordinal comparison depend on which shell started the run.
    /// </summary>
    private static string Canonical(string path) =>
        BrowserAI.Interop.VolumeIdentity.DosSpellingOf(path, CanonicalPath.AncestorWalkLimit).Spelling ?? path;

    private static async Task EnsureReclaimedAsync()
    {
        if (_reclaimed)
        {
            return;
        }

        await Gate.WaitAsync();

        try
        {
            if (_reclaimed)
            {
                return;
            }

            var path = RepositoryScratch;
            var profile = ProfileAnchoredScratch;

            _ = Directory.CreateDirectory(path);
            _ = Directory.CreateDirectory(profile);

            // Processes before folders, because a process that was left running holds the files. Only
            // one that could not be ended is a survivor: ending it is the sweep doing its work.
            LastPassReport.AddRange(await SpawnRecord.ReclaimAsync(SpawnRecord.Path));
            Survivors.AddRange(LastPassReport
                .Where(line => line.StartsWith("could not terminate ", StringComparison.Ordinal)));

            Reclaim(path);

            // A letter that a stopped run left is taken only when the process that made it is gone.
            LastPassReport.AddRange(DosDeviceAlias.ReclaimLeftBehind(path, profile));

            // Every checkout shares this root, so only folders whose owner is gone are taken.
            LastPassReport.AddRange(await ReclaimOwnedAsync(profile));

            await ReclaimStrayIndexEntriesAsync(BrowserAiPaths.Real.IndexDirectory, path);
            await ReclaimStrayIndexEntriesAsync(BrowserAiPaths.Real.IndexDirectory, profile);
            await ReclaimTheSweepMutexAsync();
            LastPassSurvivors = [.. Survivors];
            _reclaimed = true;
        }
        finally
        {
            _ = Gate.Release();
        }
    }

    /// <summary>
    /// Removes entries of a session index that point into a scratch root. A test that used the
    /// real app root by mistake leaves them, and they would show in the developer's own
    /// <c>browserai_list</c>. Other entries are not touched, also when their folder's name only
    /// begins like the scratch root's.
    /// </summary>
    internal static async Task ReclaimStrayIndexEntriesAsync(string index, string scratchRoot)
    {
        if (!Directory.Exists(index))
        {
            return;
        }

        foreach (var entry in Directory.EnumerateFiles(index))
        {
            try
            {
                // The scratch root itself counts as well.
                if (WindowWatch.IsUnder((await File.ReadAllTextAsync(entry)).Trim() + "\\", scratchRoot))
                {
                    File.Delete(entry);
                }
            }
#pragma warning disable CA1031 // The sweep never fails a run.
            catch (Exception)
#pragma warning restore CA1031
            {
                // An entry that cannot be read may be the developer's, so it stays.
            }
        }
    }

    /// <summary>
    /// Clears an abandoned <c>Global\BrowserAI-Sweep</c> mutex by taking and releasing it once.
    /// The suite kills processes that hold it, and a run cut short after that would make the
    /// next run's first acquire report an abandonment. It does not wait, so a live holder keeps
    /// it.
    /// </summary>
    private static async Task ReclaimTheSweepMutexAsync()
    {
        try
        {
            using var mutex = MachineMutex.Create(LockScopes.Sweep);

            await (await mutex.HoldAsync(LockScopes.NeverWaits)).DisposeAsync();
        }
#pragma warning disable CA1031 // The sweep never fails a run.
        catch (Exception)
#pragma warning restore CA1031
        {
            // A machine that gives no named objects is one the product itself copes with.
        }
    }

    /// <summary>The line of an owner record.</summary>
    public static string OwnerRecord(InstallerLockHolder owner) =>
        $"holder=suite {InstallerLock.TokenOf(owner)} at={DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture)}\n";

    /// <summary>Creates a folder under <see cref="ProfileScratchAsync"/>, with its owner record.</summary>
    public static async Task<string> CreateUnderProfileAsync(string name) => await CreateOwnedAsync(await ProfileScratchAsync(), name);

    /// <summary>
    /// Creates a folder of this process's in a root that <see cref="ReclaimOwnedAsync"/> sweeps. Its
    /// owner record is written first, so that no sweep ever meets the folder without one.
    /// </summary>
    public static async Task<string> CreateOwnedAsync(string root, string name)
    {
        var folder = System.IO.Path.Combine(root, name);

        await using (var record = new FileStream(folder + OwnerSuffix, FileMode.CreateNew, FileAccess.Write, FileShare.Read | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous))
        {
            await record.WriteAsync(Encoding.UTF8.GetBytes(OwnerRecord(Self.Value)));
        }

        _ = Directory.CreateDirectory(folder);

        return folder;
    }

    /// <summary>
    /// Creates a folder for a question that a test host asks before its first test, such as which apps RegisterAI knows.
    /// <see cref="RemoveOwned"/> removes it.
    /// </summary>
    /// <remarks>
    /// In a root of its own beside the scratch folder, because the first test that asks for the scratch folder sweeps
    /// it, also while the question runs. A child test host asks too, so the sweep here takes only the folders of a host
    /// that is gone. What a scanner held, or a host that was ended left, goes at the next question.
    /// </remarks>
    /// <param name="label">What the folder is for.</param>
    public static async Task<string> CreateForAQuestionAsync(string label)
    {
        await Gate.WaitAsync();

        try
        {
            _ = Directory.CreateDirectory(QuestionScratch);
            _ = await ReclaimOwnedAsync(QuestionScratch);
        }
        finally
        {
            _ = Gate.Release();
        }

        return await CreateOwnedAsync(QuestionScratch, $"{label}-{Guid.NewGuid():N}");
    }

    /// <summary>
    /// Removes a folder of a root that <see cref="ReclaimOwnedAsync"/> sweeps and then its record, and returns
    /// what would not go.
    /// </summary>
    public static IReadOnlyList<string> RemoveOwned(string folder)
    {
        var survivors = new List<string>();

        TreeDelete.Walk(folder, survivors, SuiteTreeCalls.Instance);

        // What is left keeps its record, so that a sweep takes it once this run is gone.
        if (survivors.Count is 0)
        {
            TryDelete(folder + OwnerSuffix);
        }

        return survivors;
    }

    /// <summary>
    /// Deletes every folder of a shared root whose owner is gone, or that has no owner and is
    /// older than <see cref="UnownedAge"/>, and names each in the process log. Returns one line
    /// for each.
    /// </summary>
    /// <remarks>
    /// <c>ScratchReclaimTests</c> has a second test host call this alone. The whole sweep there would
    /// delete the repository scratch that its parent is using.
    /// </remarks>
    public static async Task<List<string>> ReclaimOwnedAsync(string root)
    {
        var acted = new List<string>();

        if (!Directory.Exists(root))
        {
            return acted;
        }

        var announced = new List<(string Folder, string At, string Reason, int Left)>();

        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            var (ownership, owner) = await OwnershipOfAsync(folder + OwnerSuffix);
            string reason;

            switch (ownership)
            {
                case Ownership.Gone:
                    reason = $"its owner {owner} is no longer running";
                    break;

                case Ownership.None when TryCreationTime(folder) is { } made && DateTime.UtcNow - made > UnownedAge:
                    reason = $"it has no owner record and was made at {Utc(made)}, more than a day ago";
                    break;

                default:
                    // In use, or young enough to be.
                    continue;
            }

            var survivors = new List<string>();

            try
            {
                TreeDelete.Walk(folder, survivors, SuiteTreeCalls.Instance);
            }
#pragma warning disable CA1031 // The sweep never fails a run.
            catch (Exception)
#pragma warning restore CA1031
            {
                survivors.Add(folder);
            }

            var at = Utc(DateTime.UtcNow);

            if (survivors.Count is 0)
            {
                TryDelete(folder + OwnerSuffix);
                acted.Add($"deleted {folder} at {at} by {SelfText()}: {reason}");
            }
            else
            {
                Survivors.AddRange(survivors);
                acted.Add($"deleted part of {folder} at {at} by {SelfText()}: {reason}; {survivors.Count.ToString(CultureInfo.InvariantCulture)} node(s) would not go");
            }

            announced.Add((folder, at, reason, survivors.Count));
        }

        // A run that ended after it removed its folder leaves the record behind.
        foreach (var record in Directory.EnumerateFiles(root, "*" + OwnerSuffix))
        {
            if (!Directory.Exists(record[..^OwnerSuffix.Length]) && (await OwnershipOfAsync(record)).Ownership is Ownership.Gone or Ownership.None)
            {
                TryDelete(record);
            }
        }

        Announce(announced);

        return acted;
    }

    /// <summary>What a record says about its folder, and the owner it names.</summary>
    private static async Task<(Ownership Ownership, string? Owner)> OwnershipOfAsync(string record)
    {
        string text;
        DateTime written;

        try
        {
            await using var stream = new FileStream(record, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
            using var reader = new StreamReader(stream, Encoding.UTF8);

            text = await reader.ReadToEndAsync();
            written = File.GetLastWriteTimeUtc(record);
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException)
        {
            return (Ownership.None, null);
        }
#pragma warning disable CA1031 // The sweep never fails a run.
        catch (Exception)
#pragma warning restore CA1031
        {
            // Being written, or not readable for this process. The folder is not free then.
            return (Ownership.Writing, null);
        }

        if (InstallerLock.Parse(text) is not { } holder)
        {
            return DateTime.UtcNow - written < UnreadableOwnerGrace ? (Ownership.Writing, null) : (Ownership.None, null);
        }

        return (InstallerLock.IsAlive(holder) ? Ownership.Alive : Ownership.Gone, InstallerLock.TokenOf(holder));
    }

    /// <summary>
    /// Writes what the sweep deleted to the machine's process log, where somebody who misses a
    /// folder can see which process took it.
    /// </summary>
    private static void Announce(List<(string Folder, string At, string Reason, int Left)> deleted)
    {
        if (deleted.Count is 0)
        {
            return;
        }

        try
        {
            using var log = ProcessLog.Create(BrowserAiPaths.Real, LogLevel.Information);
            var logger = log.Factory.CreateLogger(AnnouncementCategory);
            var host = SelfText();

            foreach (var (folder, at, reason, left) in deleted)
            {
                if (left is 0)
                {
                    ScratchReclaimAnnouncement.Deleted(logger, folder, at, host, reason);
                }
                else
                {
                    ScratchReclaimAnnouncement.DeletedPart(logger, folder, at, host, reason, left);
                }
            }
        }
#pragma warning disable CA1031 // A record that cannot be written does not fail a run.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>This process as <c>pid@createdFileTime</c>, as the process log spells it.</summary>
    private static string SelfText() =>
        string.Create(CultureInfo.InvariantCulture, $"{Self.Value.ProcessId}@{Self.Value.CreatedFileTime}");

    /// <summary>A moment in UTC, to the millisecond.</summary>
    private static string Utc(DateTime moment) =>
        moment.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    /// <summary>When a folder was made, or <see langword="null"/> when that cannot be read.</summary>
    private static DateTime? TryCreationTime(string folder)
    {
        try
        {
            return Directory.GetCreationTimeUtc(folder);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Deletes a file, and says nothing when it cannot.</summary>
    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void Reclaim(string path)
    {
        foreach (var directory in Directory.EnumerateDirectories(path))
        {
            try
            {
                // TreeDelete names every file that would not go, and those are what the run left behind.
                TreeDelete.Walk(directory, Survivors, SuiteTreeCalls.Instance);
            }
#pragma warning disable CA1031 // The sweep never fails a run.
            catch (Exception)
#pragma warning restore CA1031
            {
                // Something alive still holds it.
                Survivors.Add(directory);
            }
        }
    }
}

/// <summary>The records the shared root's sweep writes about itself.</summary>
internal static partial class ScratchReclaimAnnouncement
{
    /// <summary>A folder the sweep deleted.</summary>
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "The test harness's scratch reclaim, in process {Host}, deleted {Folder} at {At}, because {Reason}.")]
    public static partial void Deleted(ILogger logger, string folder, string at, string host, string reason);

    /// <summary>A folder the sweep could delete only part of.</summary>
    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Information,
        Message = "The test harness's scratch reclaim, in process {Host}, deleted part of {Folder} at {At}, because {Reason}; {Left} node(s) would not go, and a later pass tries them again.")]
    public static partial void DeletedPart(ILogger logger, string folder, string at, string host, string reason, int left);
}
