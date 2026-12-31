// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text;
using BrowserAI.Hosting;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// The session index: a directory of pointers that is never trusted, takes no lock and repairs itself.
/// Most tests are about what it does not do.
/// </summary>
/// <remarks>
/// Every index root here is a scratch root, because the real one is what <c>browserai_list</c> shows
/// the user of this machine.
/// </remarks>
internal sealed class SessionIndexTests
{
    private static readonly string ProbePath = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");

    /// <summary>How long the probes get to start and report. A slow machine starts eight processes slowly.</summary>
    private static readonly TimeSpan Patience = TestDefaults.ProcessHang;

    /// <summary>
    /// How many processes write one entry at the same instant. Two can miss each other's rename entirely,
    /// which would pass and prove nothing.
    /// </summary>
    private const int Writers = 8;

    /// <summary>How many times each writer re-asserts the same entry.</summary>
    private const int WritesEach = 250;

    [Test]
    public async Task InitThenResumeLeavesExactlyOneEntryAndAHandDeletionIsRepairedByTheNextResume()
    {
        using var scratch = await ScratchDirectory.CreateAsync("index-idempotent");
        var (index, path) = NewIndex(scratch, "session");

        // init takes the directory for the first time.
        var first = await SessionLock.TryAcquireAsync(path, Request("the first"), NullLogger.Instance);
        await Assert.That(first.Outcome).IsEqualTo(SessionLockOutcome.Acquired);
        await index.RecordUntilKnownAsync(path);
        await first.Acquired!.DisposeAsync();

        // resume writes the entry again, which is why a lost one heals.
        var second = await SessionLock.TryAcquireAsync(path, Request("the second"), NullLogger.Instance);
        await Assert.That(second.Outcome).IsEqualTo(SessionLockOutcome.Reclaimed);
        await index.RecordUntilKnownAsync(path);
        await second.Acquired!.DisposeAsync();

        var entries = Directory.GetFiles(index.Root);
        await Assert.That(entries.Length).IsEqualTo(1);
        await Assert.That(Path.GetFileName(entries[0])).IsEqualTo(path.IndexKey);

        // The path and nothing else: no wrapper, no newline at the end, no byte order mark.
        await Assert.That(Convert.ToHexString(await File.ReadAllBytesAsync(entries[0])))
            .IsEqualTo(Convert.ToHexString(Encoding.UTF8.GetBytes(path.FullPath)));

        var followed = await index.FollowAsync();
        await Assert.That(followed.Count).IsEqualTo(1);
        await Assert.That(followed[0].State).IsEqualTo(SessionIndexEntryState.Session);
        await Assert.That(followed[0].Record!.Purpose).IsEqualTo("the second");

        // Deleted by hand. The next use puts it back.
        await DeleteAsync(entries[0]);
        await Assert.That((await index.FollowAsync()).Count).IsEqualTo(0);

        var third = await SessionLock.TryAcquireAsync(path, Request("the third"), NullLogger.Instance);
        await index.RecordUntilKnownAsync(path);
        await third.Acquired!.DisposeAsync();

        await Assert.That(Directory.GetFiles(index.Root).Length).IsEqualTo(1);
        await Assert.That((await index.FollowAsync())[0].State).IsEqualTo(SessionIndexEntryState.Session);
    }

    [Test]
    public async Task AnEntryPointingAtADeletedDirectoryIsRemovedOnTheNextSweep()
    {
        using var scratch = await ScratchDirectory.CreateAsync("index-deleted");
        var (index, path) = NewIndex(scratch, "session");

        var lease = await SessionLock.TryAcquireAsync(path, Request("about to be deleted"), NullLogger.Instance);
        await index.RecordUntilKnownAsync(path);
        await lease.Acquired!.DisposeAsync();

        await Assert.That((await index.FollowAsync())[0].State).IsEqualTo(SessionIndexEntryState.Session);

        // The sweep below means something only if the directory really is gone.
        await Assert.That(string.Join(Environment.NewLine, await ScratchDirectory.RemoveTreeWhenReleasedAsync(path.FullPath, TestDefaults.InProcessHang))).IsEmpty();

        var sweep = await SweepAsync(index);

        await Assert.That(sweep.Followed).IsEqualTo(1);
        await Assert.That(sweep.Removed.Count).IsEqualTo(1);
        await Assert.That(sweep.Removed[0].State).IsEqualTo(SessionIndexEntryState.DirectoryMissing);
        await Assert.That(Directory.GetFiles(index.Root).Length).IsEqualTo(0);

        // A second sweep over a clean index does nothing.
        var again = await index.SweepAsync();
        await Assert.That(again.Followed).IsEqualTo(0);
        await Assert.That(again.Removed.Count).IsEqualTo(0);
    }

    /// <summary>
    /// A folder that Windows does not show for a moment looks like one that was deleted. Its entry is the only way to the
    /// session, so it stays, and the session is in the list again once Windows shows the folder.
    /// </summary>
    [Test]
    public async Task AnEntryWhoseFolderWindowsDoesNotShowIsKept()
    {
        using var scratch = await ScratchDirectory.CreateAsync("index-not-shown");
        var (index, path) = NewIndex(scratch, Path.Combine("above", "session"));

        var lease = await SessionLock.TryAcquireAsync(path, Request("still there"), NullLogger.Instance);
        await index.RecordUntilKnownAsync(path);
        await lease.Acquired!.DisposeAsync();

        // Both, because whoever may list a folder may read the attributes of what is in it.
        using (DirectoryDenial.Apply(path.FullPath, FileSystemRights.ReadAttributes, InheritanceFlags.None, PropagationFlags.None))
        using (DirectoryDenial.Apply(Path.GetDirectoryName(path.FullPath)!, FileSystemRights.ListDirectory, InheritanceFlags.None, PropagationFlags.None))
        {
            await Assert.That(Directory.Exists(path.FullPath)).IsFalse();

            var sweep = await index.SweepAsync();

            await Assert.That(sweep.Followed).IsEqualTo(1);
            await Assert.That(sweep.Removed).IsEmpty();
            await Assert.That((await index.FollowAsync()).Single().State).IsEqualTo(SessionIndexEntryState.LockUnreadable);
        }

        await Assert.That((await index.FollowAsync()).Single().Record?.Purpose).IsEqualTo("still there");

        // A file in the place of the folder is no session, and Windows shows it.
        await Assert.That(string.Join(Environment.NewLine, await ScratchDirectory.RemoveTreeWhenReleasedAsync(path.FullPath, TestDefaults.InProcessHang))).IsEmpty();
        await File.WriteAllTextAsync(path.FullPath, "somebody's");

        await Assert.That((await SweepAsync(index)).Removed.Single().State).IsEqualTo(SessionIndexEntryState.DirectoryMissing);
    }

    /// <summary>
    /// The sweep looks at an entry and deletes it a moment later. A session that is made in that folder in
    /// between has written the entry again, and it is then the only way to the session.
    /// </summary>
    [Test]
    public async Task AnEntryThatWasWrittenAgainSinceTheSweepsLastLookIsNotDeleted()
    {
        using var scratch = await ScratchDirectory.CreateAsync("index-written-again");
        var (index, path) = NewIndex(scratch, "session");

        await index.RecordUntilKnownAsync(path);
        await Assert.That(string.Join(Environment.NewLine, await ScratchDirectory.RemoveTreeWhenReleasedAsync(path.FullPath, TestDefaults.InProcessHang))).IsEmpty();

        var entry = (await index.FollowAsync()).Single();
        var written = File.GetLastWriteTimeUtc(entry.EntryFile);

        await Assert.That(entry.IsRemovable).IsTrue();

        // The init's own write, a clock tick later at the least.
        SessionFolders.Create(path);
        await index.RecordUntilKnownAsync(path);
        File.SetLastWriteTimeUtc(entry.EntryFile, written.AddTicks(1));

        await Assert.That(await SessionIndex.RemoveAsync(entry, written)).IsFalse();
        await Assert.That(index.Knows(path)).IsTrue();

        // The control: an entry nobody wrote again goes. Its delete is tried once.
        await KeptOnRed.WaitUntilOthersLetGoAsync(index.Root);
        await Assert.That(await SessionIndex.RemoveAsync(entry, written.AddTicks(1))).IsTrue();
        await Assert.That(index.Knows(path)).IsFalse();
    }

    /// <summary>
    /// On a full volume every record is refused with the code that a dying holder also causes, and that one is
    /// waited out. The wait is for the whole walk together, because the list is how a person finds what to delete.
    /// </summary>
    [Test]
    public async Task RecordsThatCannotBeReadShareOneWaitBetweenThem()
    {
        const int Records = 8;

        using var scratch = await ScratchDirectory.CreateAsync("index-shared-wait");
        var index = NewIndex(scratch);
        var kept = new List<SqliteDatabase>();

        try
        {
            foreach (var name in Enumerable.Range(1, Records).Select(static number => $"held-{number.ToString(CultureInfo.InvariantCulture)}"))
            {
                var path = SessionPath.For(Path.Combine(scratch.Path, name));

                SessionFolders.Create(path);
                await (await SessionLock.TryAcquireAsync(path, Request(name), NullLogger.Instance)).Acquired!.DisposeAsync();
                await index.RecordUntilKnownAsync(path);

                // Another connection has the whole file, which SQLite answers with "database is locked".
                var whole = SqliteDatabase.OpenForWriting(path.DataFile);

                kept.Add(whole);
                _ = whole.Query("PRAGMA locking_mode=EXCLUSIVE;");
                whole.Execute("BEGIN IMMEDIATE; INSERT INTO statements VALUES ('purpose', '2026-12-29T10:00:00.0000000Z', 'whoever has the file'); COMMIT;");
            }

            // With a wait for each record no walk can end before all those waits together are over, and half of them is far
            // from that. So one walk that ends within it shows the shared wait. A PC that needs longer for the rest of a walk
            // walks again, and says so.
            var ofEach = SessionTimes.IndexRecordPatience * Records / 2;
            var took = await WalkOverHeldRecordsAsync(index, Records);

            await WaitUntilAsync(
                async () =>
                {
                    if (took < ofEach)
                    {
                        return true;
                    }

                    Harness.Patience.AskedAgain("a walk over the index in which no record can be read", ofEach);
                    took = await WalkOverHeldRecordsAsync(index, Records);
                    return took < ofEach;
                },
                $"no walk over {Records.ToString(CultureInfo.InvariantCulture)} records that cannot be read ended before {ofEach.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s, so each record has a wait of its own");
        }
        finally
        {
            kept.ForEach(static whole => whole.Dispose());
        }

        // The control: they are ordinary sessions once the files are free.
        await Assert.That((await index.FollowAsync()).All(static entry => entry.State is SessionIndexEntryState.Session)).IsTrue();
    }

    /// <summary>
    /// A holder that dies lets go of its record within a moment, and a walk that met it in that moment waits for it.
    /// Without that wait the list would call a good session unreadable.
    /// </summary>
    [Test]
    public async Task ARecordThatIsLetGoWhileTheWalkWaitsIsASessionInThatWalk()
    {
        using var scratch = await ScratchDirectory.CreateAsync("index-let-go");
        var (index, path) = NewIndex(scratch, "let-go");

        await (await SessionLock.TryAcquireAsync(path, Request("the session whose holder dies"), NullLogger.Instance)).Acquired!.DisposeAsync();
        await index.RecordUntilKnownAsync(path);

        // The walk waits from the moment that it was first refused, and a PC that comes to the release later than that has
        // shown nothing. It walks again then, and says so.
        await WaitUntilAsync(
            async () =>
            {
                Task<IReadOnlyList<SessionIndexEntry>> walking;
                bool waited;

                using (var whole = SqliteDatabase.OpenForWriting(path.DataFile))
                {
                    _ = whole.Query("PRAGMA locking_mode=EXCLUSIVE;");
                    whole.Execute("BEGIN IMMEDIATE; INSERT INTO statements VALUES ('purpose', '2026-12-29T10:00:00.0000000Z', 'whoever has the file'); COMMIT;");

                    walking = index.FollowAsync();

                    await Task.Delay(SessionTimes.IndexRecordPatience / 4);
                    waited = !walking.IsCompleted;
                }

                if (waited && (await walking).Single().State is SessionIndexEntryState.Session)
                {
                    return true;
                }

                Harness.Patience.AskedAgain("a walk over the index in which a record is let go", SessionTimes.IndexRecordPatience);
                return false;
            },
            "no walk ever waited for a record that was let go, so it calls every session unreadable whose holder is just dying");
    }

    /// <summary>
    /// The first entry of a session is the only thing that leads anybody to it who has lost its path. A virus scanner on a
    /// busy PC can have the new file open for longer than the index waits over an entry that stands.
    /// </summary>
    [Test]
    public async Task TheFirstEntryOfASessionWaitsOutAHolderOfItsNewFile()
    {
        using var scratch = await ScratchDirectory.CreateAsync("index-first-entry");
        var (index, path) = NewIndex(scratch, "listed-late");

        _ = Directory.CreateDirectory(index.Root);

        while (true)
        {
            var held = Stopwatch.StartNew();
            Task recording;

            // Windows refuses the rename, as it does while another program has the new file open.
            using (DirectoryDenial.Apply(index.Root, FileSystemRights.Delete, InheritanceFlags.ObjectInherit, PropagationFlags.InheritOnly))
            using (DirectoryDenial.Apply(index.Root, FileSystemRights.DeleteSubdirectoriesAndFiles, InheritanceFlags.None, PropagationFlags.None))
            {
                recording = index.RecordAsync(path);

                await WaitUntilAsync(() => recording.IsCompleted || Directory.EnumerateFiles(index.Root, $"{path.IndexKey}.new-*").Any(), "the new file of the entry was never written");
                await Task.Delay(SessionTimes.IndexMoveBudget * 3);
                await Assert.That(index.Knows(path)).IsFalse();
            }

            await recording.WaitAsync(TestDefaults.InProcessHang);

            if (index.Knows(path))
            {
                break;
            }

            // Only a PC that held the file here for the whole wait may try once more.
            await Assert.That(held.Elapsed).IsGreaterThan(SessionTimes.RenameBudget).Because("the session was left out of the index, although its new file was let go within the wait");
            Harness.Patience.AskedAgain("the first entry of a session in the index", SessionTimes.RenameBudget);
        }
    }

    /// <summary>Follows an index whose records are all held, and says how long that took.</summary>
    private static async Task<TimeSpan> WalkOverHeldRecordsAsync(SessionIndex index, int records)
    {
        var walk = Stopwatch.StartNew();
        var followed = await index.FollowAsync();
        var took = walk.Elapsed;

        await Assert.That(string.Join(", ", followed.Select(static entry => entry.State)))
            .IsEqualTo(string.Join(", ", Enumerable.Repeat(SessionIndexEntryState.LockUnreadable, records)));

        return took;
    }

    /// <summary>
    /// A volume can be mounted at a folder and not at a drive letter. When it is away that folder is still
    /// there, and nothing can be listed through it, which is what a link to a folder that is gone does as well.
    /// </summary>
    [Test]
    public async Task AnEntryBehindAFolderWhoseVolumeIsAwayIsKept()
    {
        using var scratch = await ScratchDirectory.CreateAsync("index-mounted-folder");
        var index = NewIndex(scratch);
        var volume = Path.Combine(scratch.Path, "volume");
        var mounted = Path.Combine(scratch.Path, "mounted-here");

        _ = Directory.CreateDirectory(Path.Combine(volume, "sessions", "research"));
        await PathAliases.JunctionAsync(mounted, volume);

        // Spelled through the mount point, as Windows spells a path on such a volume.
        var path = SessionPath.For(Path.Combine(mounted, "sessions", "research"));

        await index.RecordUntilKnownAsync(path);
        await Assert.That((await index.FollowAsync()).Single().State).IsEqualTo(SessionIndexEntryState.NotASession);

        Directory.Move(volume, $"{volume}-unplugged");

        var followed = (await index.FollowAsync()).Single();

        await Assert.That(followed.State).IsEqualTo(SessionIndexEntryState.VolumeMissing);
        await Assert.That(followed.Problem).Contains(mounted);
        await Assert.That((await index.SweepAsync()).Removed.Count).IsEqualTo(0);
        await Assert.That(index.Knows(path)).IsTrue();

        // The control: with the volume back and the folder gone from it, the entry goes.
        Directory.Move($"{volume}-unplugged", volume);
        Directory.Delete(Path.Combine(volume, "sessions", "research"));

        await Assert.That((await SweepAsync(index)).Removed.Single().State).IsEqualTo(SessionIndexEntryState.DirectoryMissing);
    }

    [Test]
    public async Task AnEntryPointingAtADirectoryWithNoLockFileIsRemovedOnTheNextSweep()
    {
        using var scratch = await ScratchDirectory.CreateAsync("index-nolock");
        var (index, path) = NewIndex(scratch, "session");

        var lease = await SessionLock.TryAcquireAsync(path, Request("about to be destroyed"), NullLogger.Instance);
        await index.RecordUntilKnownAsync(path);
        await lease.Acquired!.DisposeAsync();

        // The folder stays and its two files go.
        await DeleteAsync(path.LockFile);
        await DeleteAsync(path.DataFile);

        var followed = await index.FollowAsync();
        await Assert.That(followed[0].State).IsEqualTo(SessionIndexEntryState.NotASession);
        await Assert.That(followed[0].Problem).Contains(SessionLayout.DataFileName);

        var sweep = await SweepAsync(index);

        await Assert.That(sweep.Removed.Count).IsEqualTo(1);
        await Assert.That(Directory.GetFiles(index.Root).Length).IsEqualTo(0);

        // The sweep removed a pointer and nothing else.
        await Assert.That(Directory.Exists(path.FullPath)).IsTrue();
    }

    /// <summary>
    /// A directory that is being taken for the first time holds neither of its two files for an instant: the
    /// guard is renamed into place, and the store is made after it. A sweep that read this as "never a
    /// session" would drop a live session from the only inventory there is. The temp file tells the two
    /// apart.
    /// </summary>
    [Test]
    public async Task AnEntryWhoseRecordIsMidRenameIsKeptAndTheSameEntryWithoutOneIsSwept()
    {
        using var scratch = await ScratchDirectory.CreateAsync("index-in-flight");
        var (index, path) = NewIndex(scratch, "session");

        var lease = await SessionLock.TryAcquireAsync(path, Request("rewriting its own record"), NullLogger.Instance);
        await index.RecordUntilKnownAsync(path);
        await lease.Acquired!.DisposeAsync();

        // What that instant leaves on disk, composed here and not raced for: neither file, and the temp
        // file of the guard, which is moved once.
        await KeptOnRed.WaitUntilOthersLetGoAsync(path.FullPath);

        var temp = Path.Combine(path.FullPath, $"{SessionLayout.LockFileName}.new-{Guid.NewGuid():N}");
        await DeleteAsync(path.DataFile);
        File.Move(path.LockFile, temp);

        var followed = await index.FollowAsync();

        await Assert.That(followed[0].State).IsEqualTo(SessionIndexEntryState.RecordInFlight);
        await Assert.That(followed[0].IsRemovable).IsFalse();
        await Assert.That(followed[0].Problem).Contains(Path.GetFileName(temp));

        var kept = await index.SweepAsync();

        await Assert.That(kept.Removed.Count).IsEqualTo(0);
        await Assert.That(kept.Kept.Count).IsEqualTo(1);
        await Assert.That(Directory.GetFiles(index.Root).Length).IsEqualTo(1);

        // Without the temp file the directory has no record, and the sweep takes the entry.
        await DeleteAsync(temp);

        var swept = await SweepAsync(index);

        await Assert.That(swept.Removed.Count).IsEqualTo(1);
        await Assert.That(swept.Removed[0].State).IsEqualTo(SessionIndexEntryState.NotASession);
        await Assert.That(Directory.GetFiles(index.Root).Length).IsEqualTo(0);
    }

    [Test]
    public async Task AnEntryPointingAtAPersonalChromeProfileIsFollowedAndProducesNoAction()
    {
        using var scratch = await ScratchDirectory.CreateAsync("index-chrome");
        var index = NewIndex(scratch);

        // Shaped like a real profile, with Chromium's own `lockfile` in it. Only a file named exactly
        // `browserai.data` makes a directory ours.
        var profile = Path.Combine(scratch.Path, "User Data");
        _ = Directory.CreateDirectory(Path.Combine(profile, "Default"));
        await File.WriteAllTextAsync(Path.Combine(profile, "Local State"), """{"os_crypt":{"encrypted_key":"x"}}""");
        await File.WriteAllTextAsync(Path.Combine(profile, "lockfile"), "hostname-1234");
        await File.WriteAllTextAsync(Path.Combine(profile, "Default", "Preferences"), """{"profile":{"name":"Person 1"}}""");
        await File.WriteAllTextAsync(Path.Combine(profile, "Default", "Cookies"), "SQLite format 3\0");
        await File.WriteAllTextAsync(Path.Combine(profile, "Default", "History"), "SQLite format 3\0");

        var before = await ManifestAsync(profile);
        var path = SessionPath.For(profile);
        await index.RecordUntilKnownAsync(path);

        // Followed, and found not to be ours.
        var followed = await index.FollowAsync();
        await Assert.That(followed.Count).IsEqualTo(1);
        await Assert.That(followed[0].State).IsEqualTo(SessionIndexEntryState.NotASession);
        await Assert.That(followed[0].Record).IsNull();

        var sweep = await SweepAsync(index);
        await Assert.That(sweep.Removed.Count).IsEqualTo(1);

        // The manifest holds every file with its length and hash, so an added file fails this as well as a
        // removed one.
        await Assert.That(await ManifestAsync(profile)).IsEqualTo(before);
        await Assert.That(File.Exists(Path.Combine(profile, SessionLayout.LockFileName))).IsFalse();
        await Assert.That(Directory.Exists(profile)).IsTrue();
    }

    [Test]
    public async Task TwoProcessesWritingOneEntryConcurrentlyLeaveOneValidFile()
    {
        using var scratch = await ScratchDirectory.CreateAsync("index-race");
        var root = Path.Combine(scratch.Path, "appdata");
        var index = new SessionIndex(new LocalAppDataPaths(root), NullLogger.Instance);

        var directory = Path.Combine(scratch.Path, "session");
        var path = SessionPath.For(directory);
        SessionFolders.Create(path);

        var lease = await SessionLock.TryAcquireAsync(path, Request("raced for"), NullLogger.Instance);
        await lease.Acquired!.DisposeAsync();

        var startName = $@"Local\BrowserAI-Test-Start-{Guid.NewGuid():N}";
        using var start = new EventWaitHandle(initialState: false, EventResetMode.ManualReset, startName, out var createdNew);
        await Assert.That(createdNew).IsTrue();

        var reports = Enumerable.Range(0, Writers)
            .Select(i => Path.Combine(scratch.Path, $"writer-{i.ToString(CultureInfo.InvariantCulture)}.json"))
            .ToList();

        using (var scope = new JobObjectScope())
        {
            foreach (var report in reports)
            {
                _ = await scope.LaunchAsync(
                    ProbePath,
                    AppContext.BaseDirectory,
                    "session-index",
                    directory,
                    root,
                    startName,
                    report,
                    WritesEach.ToString(CultureInfo.InvariantCulture));
            }

            await WaitForAllAsync(reports.Select(report => $"{report}.ready"));

            // Every writer waits on the event. Now they all rename over one another's file.
            _ = start.Set();

            var outcomes = await ProbeReport.ReadAllAsync(reports, Patience);

            foreach (var outcome in outcomes)
            {
                await Assert.That((int?)outcome["writes"]).IsEqualTo(WritesEach);
                await Assert.That((string?)outcome["indexRoot"]).IsEqualTo(index.Root);
            }
        }

        // One valid file, although nothing on this path takes a lock.
        var entries = Directory.GetFiles(index.Root);
        await Assert.That(entries.Length).IsEqualTo(1);
        await Assert.That(Path.GetFileName(entries[0])).IsEqualTo(path.IndexKey);
        await Assert.That(Convert.ToHexString(await File.ReadAllBytesAsync(entries[0])))
            .IsEqualTo(Convert.ToHexString(Encoding.UTF8.GetBytes(path.FullPath)));

        // Valid means that it can be followed.
        var followed = await index.FollowAsync();
        await Assert.That(followed.Count).IsEqualTo(1);
        await Assert.That(followed[0].State).IsEqualTo(SessionIndexEntryState.Session);

        // No temp file outlived the renames.
        await Assert.That(entries.Count(file => Path.GetFileName(file).Contains(".new-", StringComparison.Ordinal))).IsEqualTo(0);

        // Recording never throws, so only the log shows a writer that quietly gave up.
        var log = await ProbeProcess.ReadProcessLogAsync(root);
        await Assert.That(log).DoesNotContain("Could not write the session index entry");
    }

    /// <summary>
    /// Whatever following an entry finds, it says which file it is, what that file holds, which folder it
    /// names and what is wrong there. A list that opens the records and a sweep that opens none say the same,
    /// but for a record that is made and not yet written: the sweep does not open it, and keeps it as a
    /// session.
    /// </summary>
    [Test]
    public async Task EveryFollowedEntrySaysWhichFileItIsAndWhichFolderItNames()
    {
        using var scratch = await ScratchDirectory.CreateAsync("index-whole-entries");
        var index = NewIndex(scratch);
        var held = SessionPath.For(Path.Combine(scratch.Path, "held"));
        var closed = SessionPath.For(Path.Combine(scratch.Path, "closed"));
        var older = SessionPath.For(Path.Combine(scratch.Path, "older"));
        var made = SessionPath.For(Path.Combine(scratch.Path, "made"));
        var plain = SessionPath.For(Path.Combine(scratch.Path, "plain"));
        var gone = SessionPath.For(Path.Combine(scratch.Path, "gone"));
        SessionPath[] all = [held, closed, older, made, plain, gone];

        foreach (var path in all)
        {
            if (path != gone)
            {
                SessionFolders.Create(path);
            }

            await index.RecordUntilKnownAsync(path);
        }

        var open = await SessionLock.TryAcquireAsync(held, Request("is open"), NullLogger.Instance);

        await using var _ = open.Acquired!;
        await (await SessionLock.TryAcquireAsync(closed, Request("was closed"), NullLogger.Instance)).Acquired!.DisposeAsync();
        await File.WriteAllTextAsync(Path.Combine(older.FullPath, SessionLayout.LegacyRecordFileName), "{}");
        await File.WriteAllBytesAsync(made.DataFile, []);

        // The sweep last, because it removes the entries that lead nowhere.
        var listed = await index.FollowAsync();
        var sweep = await index.SweepAsync();
        IReadOnlyList<SessionIndexEntry> swept = [.. sweep.Removed, .. sweep.Kept];

        foreach (var (entries, ofAnUnwrittenRecord) in new[] { (listed, SessionIndexEntryState.RecordInFlight), (swept, SessionIndexEntryState.Session) })
        {
            await Assert.That(entries.Count).IsEqualTo(all.Length);

            foreach (var path in all)
            {
                var entry = entries.Single(one => one.Key == path.IndexKey);

                await Assert.That(entry.EntryFile).IsEqualTo(Path.Combine(index.Root, path.IndexKey));
                await Assert.That(entry.Pointer).IsEqualTo(path.FullPath);
                await Assert.That(entry.Session?.Key).IsEqualTo(path.Key);
            }

            (SessionIndexEntryState State, string? Problem) of(SessionPath path)
            {
                var entry = entries.Single(one => one.Key == path.IndexKey);

                return (entry.State, entry.Problem);
            }

            await Assert.That(of(held)).IsEqualTo((SessionIndexEntryState.Session, null));
            await Assert.That(of(closed)).IsEqualTo((SessionIndexEntryState.Session, null));
            await Assert.That(of(older)).IsEqualTo((SessionIndexEntryState.LockUnreadable, SessionLayout.OldFormatRefusal(older)));
            await Assert.That(of(plain)).IsEqualTo((SessionIndexEntryState.NotASession, $"'{plain.FullPath}' exists but has no '{SessionLayout.DataFileName}', so it is not a BrowserAI session"));
            await Assert.That(of(gone)).IsEqualTo((SessionIndexEntryState.DirectoryMissing, "the directory it names no longer exists"));
            await Assert.That(of(made).State).IsEqualTo(ofAnUnwrittenRecord);
            await Assert.That(of(made).Problem is null).IsEqualTo(ofAnUnwrittenRecord is SessionIndexEntryState.Session);
        }

        // Only a look that opened the records has them.
        await Assert.That(string.Join(", ", listed.Where(static entry => entry.Record is not null).Select(static entry => entry.Record!.Purpose).Order())).IsEqualTo("is open, was closed");
        await Assert.That(swept.All(static entry => entry.Record is null)).IsTrue();
    }

    /// <summary>
    /// A session whose record cannot be read cannot be opened, so nothing would ever write its index entry
    /// again.
    /// </summary>
    [Test]
    public async Task AnEntryWhoseRecordCannotBeReadIsKeptBecauseNothingElseCanRestoreIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("index-corrupt");
        var (index, path) = NewIndex(scratch, "session");

        var lease = await SessionLock.TryAcquireAsync(path, Request("about to be corrupted"), NullLogger.Instance);
        await index.RecordUntilKnownAsync(path);
        await lease.Acquired!.DisposeAsync();

        var original = await File.ReadAllBytesAsync(path.DataFile);

        // Not a database, and not empty: an empty file would be created afresh and not refused.
        await File.WriteAllBytesAsync(path.DataFile, System.Text.Encoding.UTF8.GetBytes("this is not a database at all, it is a note"));

        // The reason to keep the entry: this is refused, so no init and no resume would write the entry
        // again, and a directory that still exists would be invisible.
        var refused = await SessionLock.TryAcquireAsync(path, Request("trying to resume it"), NullLogger.Instance);
        await refused.Acquired.DisposeIfTakenAsync();
        await Assert.That(refused.Outcome).IsEqualTo(SessionLockOutcome.Unreadable);
        await Assert.That(Directory.GetFiles(index.Root).Length).IsEqualTo(1);

        var followed = await index.FollowAsync();
        await Assert.That(followed[0].State).IsEqualTo(SessionIndexEntryState.LockUnreadable);
        await Assert.That(followed[0].Record).IsNull();
        await Assert.That(followed[0].Problem).Contains(SessionLayout.DataFileName);

        var sweep = await index.SweepAsync();

        await Assert.That(sweep.Removed.Count).IsEqualTo(0);
        await Assert.That(sweep.Kept.Count).IsEqualTo(1);
        await Assert.That(Directory.GetFiles(index.Root).Length).IsEqualTo(1);

        // Once the file is repaired the entry is an ordinary session again.
        await File.WriteAllBytesAsync(path.DataFile, original);
        await Assert.That((await index.FollowAsync())[0].State).IsEqualTo(SessionIndexEntryState.Session);
    }

    [Test]
    public async Task AnEntryOnAVolumeThatIsNotMountedIsKeptRatherThanSwept()
    {
        using var scratch = await ScratchDirectory.CreateAsync("index-volume");
        var index = NewIndex(scratch);

        var absent = FirstUnmountedDriveLetter();
        var path = SessionPath.For($@"{absent}:\browserai\sessions\research");
        await index.RecordUntilKnownAsync(path);

        var followed = await index.FollowAsync();

        // Unknown, not gone: a drive that is not plugged in still has its sessions, and nothing on it can
        // write its entry again.
        await Assert.That(followed.Count).IsEqualTo(1);
        await Assert.That(followed[0].State).IsEqualTo(SessionIndexEntryState.VolumeMissing);
        await Assert.That(followed[0].Problem).Contains($@"{absent}:\");

        var sweep = await index.SweepAsync();

        await Assert.That(sweep.Removed.Count).IsEqualTo(0);
        await Assert.That(Directory.GetFiles(index.Root).Length).IsEqualTo(1);
    }

    [Test]
    public async Task AnEntryThatCannotBeFollowedAtAllIsRemoved()
    {
        using var scratch = await ScratchDirectory.CreateAsync("index-unusable");
        var index = NewIndex(scratch);
        _ = Directory.CreateDirectory(index.Root);

        var real = SessionPath.For(Path.Combine(scratch.Path, "elsewhere"));

        // Planted by hand, because this build writes none of these.
        var planted = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Key("empty")] = string.Empty,
            [Key("relative")] = @"sessions\research",
            [Key("garbage")] = "this is not a path at all\u0000?",

            // A real path under the wrong name would be a second line for a directory that already has a
            // correct one, and no sweep would remove it.
            [Key("mismatched")] = real.FullPath,
        };

        foreach (var (name, content) in planted)
        {
            await File.WriteAllTextAsync(Path.Combine(index.Root, name), content);
        }

        var followed = await index.FollowAsync();
        await Assert.That(followed.Count).IsEqualTo(planted.Count);

        foreach (var entry in followed)
        {
            await Assert.That(entry.State).IsEqualTo(SessionIndexEntryState.Unusable);
            await Assert.That(entry.Problem).Contains("cannot be followed");
        }

        var sweep = await SweepAsync(index);

        await Assert.That(sweep.Removed.Count).IsEqualTo(planted.Count);
        await Assert.That(Directory.GetFiles(index.Root).Length).IsEqualTo(0);
    }

    [Test]
    public async Task AnEntryPointingAtASpellingThisBuildWouldNotHaveWrittenIsUnusableRatherThanFollowed()
    {
        // The pointer is checked and never resolved: resolving would open one directory for every entry on
        // the machine, on every listing and every sweep. An entry in an aliased spelling does match its own
        // hash, so without this check one directory would have two identities and two gates.
        using var scratch = await ScratchDirectory.CreateAsync("index-non-canonical");
        var index = NewIndex(scratch);
        _ = Directory.CreateDirectory(index.Root);

        var real = Path.Combine(scratch.Path, "a-session");
        _ = Directory.CreateDirectory(real);

        var aliased = BrowserAI.Interop.VolumeIdentity.ExtendedLengthPrefix + real;

        await File.WriteAllTextAsync(Path.Combine(index.Root, SessionPath.For(aliased).IndexKey), aliased);

        var followed = await index.FollowAsync();

        await Assert.That(followed.Count).IsEqualTo(1);
        await Assert.That(followed[0].State).IsEqualTo(SessionIndexEntryState.Unusable);
        await Assert.That(followed[0].Problem!).Contains("not the spelling BrowserAI records");

        // Removing it is safe: the next init or resume records the directory again, in this build's spelling.
        await Assert.That((await SweepAsync(index)).Removed.Count).IsEqualTo(1);

        // The control: the same directory in this build's spelling is followed.
        await File.WriteAllTextAsync(Path.Combine(index.Root, SessionPath.For(real).IndexKey), real);

        await Assert.That((await index.FollowAsync())[0].State).IsNotEqualTo(SessionIndexEntryState.Unusable);
    }

    [Test]
    public async Task ASweepClearsThisStoresOwnAbandonedRenameTempsAndNothingElse()
    {
        using var scratch = await ScratchDirectory.CreateAsync("index-litter");
        var (index, path) = NewIndex(scratch, "session");

        var lease = await SessionLock.TryAcquireAsync(path, Request("littered"), NullLogger.Instance);
        await index.RecordUntilKnownAsync(path);
        await lease.Acquired!.DisposeAsync();

        var abandoned = Path.Combine(index.Root, $"{path.IndexKey}.new-{Guid.NewGuid():N}");
        var live = Path.Combine(index.Root, $"{path.IndexKey}.new-{Guid.NewGuid():N}");
        var foreign = Path.Combine(index.Root, "readme.txt");

        foreach (var file in new[] { abandoned, live, foreign })
        {
            await File.WriteAllTextAsync(file, path.FullPath);
        }

        // The age bound keeps a sweep from deleting a temp file that another process is about to rename.
        File.SetLastWriteTimeUtc(abandoned, DateTime.UtcNow.AddHours(-2));

        var sweep = await SweepAsync(index);

        await Assert.That(sweep.LitterRemoved).IsEqualTo(1);
        await Assert.That(File.Exists(abandoned)).IsFalse();
        await Assert.That(File.Exists(live)).IsTrue();

        // A file this product did not write is never deleted, however old it is.
        File.SetLastWriteTimeUtc(foreign, DateTime.UtcNow.AddYears(-1));
        _ = await index.SweepAsync();
        await Assert.That(File.Exists(foreign)).IsTrue();

        // The entry itself is still there.
        await Assert.That((await index.FollowAsync()).Single(entry => entry.Key == path.IndexKey).State)
            .IsEqualTo(SessionIndexEntryState.Session);
    }

    [Test]
    public async Task AFailureToRecordIsLoggedRatherThanThrownAndTheSessionIsUnaffected()
    {
        using var scratch = await ScratchDirectory.CreateAsync("index-unwritable");
        using var provider = new CapturingLoggerProvider();
        using var factory = LoggerFactory.Create(builder => builder.AddProvider(provider).SetMinimumLevel(LogLevel.Trace));

        var root = Path.Combine(scratch.Path, "appdata");
        _ = Directory.CreateDirectory(root);

        // A file where the index root should be is the simplest way to make the store unwritable.
        await File.WriteAllTextAsync(Path.Combine(root, "index"), "not a directory");

        var index = new SessionIndex(new LocalAppDataPaths(root), factory.CreateLogger("BrowserAI.Tests"));
        var path = SessionPath.For(Path.Combine(scratch.Path, "session"));
        SessionFolders.Create(path);

        // Does not throw: a lost index line must not fail a session, and the next use writes it again.
        await index.RecordAsync(path);

        await Assert.That(provider.Logged("Could not write the session index entry")).IsTrue();
        await Assert.That(provider.Records.Any(record => record.Level is LogLevel.Warning)).IsTrue();

        // The session itself is fine.
        var lease = await SessionLock.TryAcquireAsync(path, Request("uninventoried"), NullLogger.Instance);

        try
        {
            await Assert.That(lease.Taken).IsTrue();
        }
        finally
        {
            await lease.Acquired.DisposeIfTakenAsync();
        }

        // Following an unusable root answers empty and does not throw.
        await Assert.That((await index.FollowAsync()).Count).IsEqualTo(0);
    }

    /// <summary>
    /// An entry that goes between the listing of the index and the look at it belongs to a session that was destroyed
    /// in that moment. It is gone, and not an entry that could not be read, which a list would warn an agent about.
    /// </summary>
    [Test]
    public async Task AnEntryThatIsRemovedWhileTheIndexIsReadIsGoneAndNotUnreadable()
    {
        using var scratch = await ScratchDirectory.CreateAsync("index-entry-removed");

        var paths = new LocalAppDataPaths(scratch.Path);
        var index = new SessionIndex(paths, NullLogger.Instance);
        var session = SessionPath.For(Directory.CreateDirectory(Path.Combine(scratch.Path, "short-lived")).FullName);

        await index.RecordUntilKnownAsync(session);

        var listed = (await index.FollowAsync()).Single();

        // Forgetting tries the deletion once, and a virus scanner can have the entry open for a moment.
        await WaitUntilAsync(
            async () =>
            {
                await index.ForgetAsync(session);
                return !File.Exists(listed.EntryFile);
            },
            "the entry was forgotten and is still there");

        await Assert.That((await SessionIndex.ReFollowAsync(listed))?.State).IsNull();
    }

    [Test]
    public async Task TheIndexTakesNoLockAndDeletesNoDirectory()
    {
        // Asserted on the source, because no other test fails when a lock or a directory delete arrives
        // here. An entry is a pointer and never a permission to delete.
        var file = RepositoryLayout.ProductSourceFiles
            .Single(candidate => candidate.Name is "SessionIndex.cs");

        var code = await RepositoryLayout.ReadCodeAsync(file);

        string[] forbidden =
        [
            "MachineMutex",
            "new Mutex(",
            "Semaphore",
            "lock (",
            "Monitor.",
            "Interlocked",
            "DeleteEmptyDirectory",
            "MoveDirectory",
            "TreeDelete",
        ];

        // The three ways the product has to delete or move a folder, by the names they have now. The compiler
        // refuses Directory.Delete and Directory.Move everywhere.
        await Assert.That(typeof(FileSystemThread.Here).GetMethods().Select(static method => method.Name)).Contains("DeleteEmptyDirectory").And.Contains("MoveDirectory");
        await Assert.That(nameof(TreeDelete)).IsEqualTo("TreeDelete");

        await Assert.That(string.Join(", ", forbidden.Where(needle => code.Contains(needle, StringComparison.Ordinal))))
            .IsEmpty();
    }

    [Test]
    public async Task TheIndexRootComesFromTheSeamAndSitsBesideTheOtherRoots()
    {
        var paths = new LocalAppDataPaths(@"C:\somewhere\BrowserAI");

        await Assert.That(paths.IndexDirectory).IsEqualTo(@"C:\somewhere\BrowserAI\index");

        // A sibling of current\, never a child: an update replaces that folder.
        await Assert.That(new SessionIndex(paths, NullLogger.Instance).Root).IsEqualTo(paths.IndexDirectory);

        var real = BrowserAiPaths.Real.IndexDirectory;
        await Assert.That(real).IsEqualTo(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
            "BrowserAI",
            "index"));
    }

    /// <summary>
    /// Following one subtree returns what following everything returns for it, plus every entry that names no
    /// session: such an entry is refused before the subtree test, so every scoped read returns it.
    /// </summary>
    [Test]
    public async Task FollowingOneSubtreeReturnsExactlyWhatFollowingEverythingWouldHaveReturnedForIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("index-subtree");

        var left = Path.Combine(scratch.Path, "left");
        var right = Path.Combine(scratch.Path, "right");

        var index = NewIndex(scratch);

        foreach (var (root, name) in new[] { (left, "one"), (left, "two"), (right, "three"), (right, "four") })
        {
            var session = SessionPath.For(Path.Combine(root, name));
            SessionFolders.Create(session);

            var lease = await SessionLock.TryAcquireAsync(session, Request($"the session called {name}"), NullLogger.Instance);
            await index.RecordUntilKnownAsync(session);
            await lease.Acquired!.DisposeAsync();
        }

        // An entry whose name is not the hash of its content names no session, and this one points outside
        // both subtrees.
        var divergent = Key("mis-hashed and out of both subtrees");
        _ = Directory.CreateDirectory(index.Root);
        await File.WriteAllTextAsync(Path.Combine(index.Root, divergent), Path.Combine(scratch.Path, "elsewhere", "nowhere"));

        await Assert.That((await index.FollowAsync()).Count).IsEqualTo(5);

        var prefix = Prefix(left);
        var scoped = await index.FollowUnderAsync(prefix);

        var expected = (await index.FollowAsync())
            .Where(entry => entry.Session is not { } session
                || (session.Key + Path.DirectorySeparatorChar).StartsWith(prefix, StringComparison.Ordinal))
            .ToList();

        // Two under the prefix, and the one that names no session.
        await Assert.That(scoped.Count).IsEqualTo(3);
        await Assert.That(scoped.Count(entry => entry.Session is null)).IsEqualTo(1);
        await Assert.That(scoped.Any(entry => string.Equals(entry.Key, divergent, StringComparison.OrdinalIgnoreCase))).IsTrue();
        await Assert.That(scoped.Select(entry => entry.Key).ToList()).IsEquivalentTo(expected.Select(entry => entry.Key).ToList());

        // The entries are read the same way, their records included.
        foreach (var (one, other) in scoped.Zip(expected))
        {
            await Assert.That(one.Key).IsEqualTo(other.Key);
            await Assert.That(one.State).IsEqualTo(other.State);
            await Assert.That(one.Session?.FullPath).IsEqualTo(other.Session?.FullPath);
            await Assert.That(one.Record?.Purpose).IsEqualTo(other.Record?.Purpose);
        }
    }

    [Test]
    public async Task FollowingOneSubtreeOpensNoRecordOutsideIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("index-subtree-denied");

        var mine = SessionPath.For(Path.Combine(scratch.Path, "mine", "session"));
        var stranger = SessionPath.For(Path.Combine(scratch.Path, "stranger", "session"));

        SessionFolders.Create(mine);
        SessionFolders.Create(stranger);

        var index = NewIndex(scratch);

        foreach (var session in new[] { mine, stranger })
        {
            var lease = await SessionLock.TryAcquireAsync(session, Request("a session somebody else's tree holds"), NullLogger.Instance);
            await index.RecordUntilKnownAsync(session);
            await lease.Acquired!.DisposeAsync();
        }

        // Inherited by the browserai.data inside it, so that the record cannot be opened at all.
        using (DirectoryDenial.Apply(
            stranger.FullPath,
            FileSystemRights.ReadData,
            InheritanceFlags.ObjectInherit,
            PropagationFlags.None))
        {
            // The control: without it the test passes on a denial that does nothing.
            var everything = await index.FollowAsync();

            await Assert.That(everything.Count).IsEqualTo(2);
            await Assert.That(everything.Count(entry => entry.State is SessionIndexEntryState.LockUnreadable)).IsEqualTo(1);

            var scoped = await index.FollowUnderAsync(Prefix(Path.Combine(scratch.Path, "mine")));

            await Assert.That(scoped.Count).IsEqualTo(1);
            await Assert.That(scoped[0].State).IsEqualTo(SessionIndexEntryState.Session);
            await Assert.That(scoped[0].Session!.FullPath).IsEqualTo(mine.FullPath);
        }
    }

    /// <summary>Spelled the way <c>CallArguments.Subtree</c> does it: upper case, with a separator at the end.</summary>
    private static string Prefix(string root)
    {
        var key = Path.GetFullPath(root).ToUpperInvariant();

        return key.EndsWith(Path.DirectorySeparatorChar, StringComparison.Ordinal) ? key : key + Path.DirectorySeparatorChar;
    }

    private static SessionLockRequest Request(string purpose) =>
        new() { Browser = "chromium", Purpose = purpose };

    /// <summary>
    /// Every start of BrowserAI sweeps the whole index. Opening a store leaves a <c>-shm</c> and a
    /// <c>-wal</c> file in a session's directory, so the sweep stops at the guard and opens none.
    /// </summary>
    [Test]
    public async Task ASweepOpensNoSessionsStoreAndLeavesACleanlyClosedOneAtTwoFiles()
    {
        using var scratch = await ScratchDirectory.CreateAsync("index-probe-first");
        var (index, path) = NewIndex(scratch, "closed-cleanly");

        // Closed the way a process that has exited leaves it: no -wal and no -shm.
        var lease = await SessionLock.TryAcquireAsync(path, Request("a session the sweep only passes over"), NullLogger.Instance);
        await index.RecordUntilKnownAsync(path);
        await lease.Acquired!.DisposeAsync();

        var afterClose = Directory.GetFiles(path.FullPath).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();

        await Assert.That(string.Join(", ", afterClose))
            .IsEqualTo($"{SessionLayout.DataFileName}, {SessionLayout.LockFileName}")
            .Because("a cleanly-closed session is two files, and this arm is about what a sweep adds to them");

        var sweep = await index.SweepAsync();

        // The entry is kept, and nothing was added to the directory.
        await Assert.That(sweep.Removed.Count).IsEqualTo(0);
        await Assert.That(sweep.Kept.Count).IsEqualTo(1);

        await Assert.That(string.Join(", ", Directory.GetFiles(path.FullPath).Select(Path.GetFileName).Order(StringComparer.Ordinal)))
            .IsEqualTo(string.Join(", ", afterClose))
            .Because("the sweep stops at the guard, so no store is opened and no wal-index is created");

        // The control: the other walk still reads the record.
        var followed = await index.FollowAsync();

        await Assert.That(followed.Count).IsEqualTo(1);
        await Assert.That(followed[0].State).IsEqualTo(SessionIndexEntryState.Session);
        await Assert.That(followed[0].Record).IsNotNull();
    }

    private static SessionIndex NewIndex(ScratchDirectory scratch) =>
        new(new LocalAppDataPaths(Path.Combine(scratch.Path, "appdata")), NullLogger.Instance);

    private static (SessionIndex Index, SessionPath Path) NewIndex(ScratchDirectory scratch, string name)
    {
        var path = SessionPath.For(Path.Combine(scratch.Path, name));
        SessionFolders.Create(path);

        return (NewIndex(scratch), path);
    }

    /// <summary>A well-formed key that is no real directory's.</summary>
    private static string Key(string label) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(label)));

    /// <summary>
    /// Every file under a tree with its length and hash, as one string, so that an added file changes it
    /// too.
    /// </summary>
    private static async Task<string> ManifestAsync(string root)
    {
        var lines = new List<string>();

        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
        {
            var hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(file)));

            lines.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{Path.GetRelativePath(root, file)} {new FileInfo(file).Length} {hash}"));
        }

        return string.Join('\n', lines);
    }

    /// <summary>
    /// The first free drive letter, counting down from Z because <c>DosDeviceAlias</c> takes its letters
    /// from the other end.
    /// </summary>
    internal static char FirstUnmountedDriveLetter()
    {
        var mounted = DriveInfo.GetDrives()
            .Select(drive => char.ToUpperInvariant(drive.Name[0]))
            .ToHashSet();

        foreach (var letter in "ZYXWVUTSRQPONMLKJIHGFE")
        {
            if (!mounted.Contains(letter) && !Directory.Exists($@"{letter}:\"))
            {
                return letter;
            }
        }

        // Not a skip: a machine with no free letter cannot answer the question.
        throw new InvalidOperationException("Every drive letter from E: to Z: is in use, so an unmounted volume cannot be named.");
    }

    /// <summary>Sweeps once, when no other program has an entry open. A sweep leaves such an entry to the next one.</summary>
    private static async Task<SessionIndexSweep> SweepAsync(SessionIndex index)
    {
        await KeptOnRed.WaitUntilOthersLetGoAsync(index.Root);

        return await index.SweepAsync();
    }

    /// <summary>Deletes a file that a test wants gone, once a virus scanner that has it open for a moment lets it go.</summary>
    private static Task DeleteAsync(string file) => WaitUntilAsync(
        () =>
        {
            try
            {
                File.Delete(file);
                return true;
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        },
        $"'{file}' could not be deleted");

    private static async Task WaitForAllAsync(IEnumerable<string> paths)
    {
        var wanted = paths.ToList();

        if (!await WaitForAsync(() => wanted.TrueForAll(File.Exists), Patience))
        {
            throw new TimeoutException($"{wanted.Count(static path => !File.Exists(path))} of {wanted.Count} writers never reported ready within {Patience}.");
        }
    }
}
