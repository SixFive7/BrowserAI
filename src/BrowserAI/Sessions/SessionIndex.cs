// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using BrowserAI.Hosting;
using BrowserAI.Runtime;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Sessions;

/// <summary>The only list of session directories: one file per directory, named for the hash of its path and holding that path.</summary>
/// <remarks>
/// <para>
/// A session lives wherever the caller said, so there is no folder to scan. An entry is only a pointer:
/// nothing may treat it as permission to touch the directory it names, and a directory without a
/// <c>browserai.data</c> is not ours.
/// </para>
/// <para>
/// There is no lock. Creating and deleting one file is atomic, and an entry lost in a race is written again
/// by the next <c>init</c> or <c>resume</c>. For the same reason the write is not forced to disk, and a
/// failure to write an entry never fails a session.
/// </para>
/// </remarks>
internal sealed class SessionIndex
{
    /// <summary>The longest entry file this reads: more than any legal path, and a bound on a file somebody else put here.</summary>
    private const int MaximumEntryBytes = 128 * 1024;

    /// <summary>A byte-order mark that an editor may have left on a repaired entry.</summary>
    private const char Bom = '\uFEFF';

    /// <summary>How long a rename over an entry that stands already keeps retrying. Short, because a session start waits for it and the entry says the same.</summary>
    private static readonly TimeSpan MoveBudget = SessionTimes.IndexMoveBudget;

    /// <summary>How long the rename of a session's first entry keeps retrying. Without that entry no list shows the session, and nobody who has lost its path can find it.</summary>
    private static readonly TimeSpan FirstMoveBudget = SessionTimes.RenameBudget;

    /// <summary>How old one of our own temporary files must be before a sweep removes it, so that a live writer's file is never taken.</summary>
    private static readonly TimeSpan LitterAge = SessionTimes.IndexLitterAge;

    private readonly IAppPaths _paths;
    private readonly ILogger _logger;
    private readonly TimeProvider _clock;

    /// <summary>Creates an index in the index directory of <paramref name="paths"/>.</summary>
    /// <param name="paths">Where it lies.</param>
    /// <param name="logger">Its log.</param>
    /// <param name="clock">What the waits for a held entry or record run on, or the PC's own clock.</param>
    public SessionIndex(IAppPaths paths, ILogger logger, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(logger);

        _paths = paths;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>The directory holding the entries.</summary>
    public string Root => _paths.IndexDirectory;

    /// <summary>Writes the entry for a session directory, on every <c>init</c> and every <c>resume</c>. It never fails when the file system refuses it.</summary>
    /// <remarks>Always written, also when it is there already. That is what repairs a lost entry, and what lets this store do without a lock.</remarks>
    public async Task RecordAsync(SessionPath session)
    {
        ArgumentNullException.ThrowIfNull(session);

        var entry = Path.Combine(Root, session.IndexKey);
        var temp = $"{entry}.new-{Guid.NewGuid():N}";

        try
        {
            _ = await FileSystemThread.CreateDirectoryAsync(Root).ConfigureAwait(false);

            try
            {
                // The path and nothing else, in UTF-8 without a byte order mark or a line break.
                await File.WriteAllBytesAsync(temp, Encoding.UTF8.GetBytes(session.FullPath)).ConfigureAwait(false);
                await ReplaceAsync(temp, entry).ConfigureAwait(false);
            }
            finally
            {
                _ = await TryDeleteAsync(temp).ConfigureAwait(false);
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // The session is real whether or not it is listed, and the next init or resume writes this again.
            SessionIndexLog.CouldNotRecord(_logger, entry, session.FullPath, failure);
        }
    }

    /// <summary>Removes the entry of a session that was just destroyed, so that <c>browserai_list</c> does not show it until the next sweep.</summary>
    public async Task ForgetAsync(SessionPath session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _ = await TryDeleteAsync(Path.Combine(Root, session.IndexKey)).ConfigureAwait(false);
    }

    /// <summary>Reads every entry of the machine and follows it to its session, ordered by key.</summary>
    /// <remarks>
    /// Callers that act for the whole machine need this one, or <see cref="PresentAsync()"/> when the records do not matter, and not
    /// <see cref="FollowUnderAsync"/>; a test holds them to it.
    /// </remarks>
    public Task<IReadOnlyList<SessionIndexEntry>> FollowAsync() => WalkAsync(under: null, SessionIndexDepth.Record);

    /// <summary>Follows only the entries that name a directory under one subtree, ordered by key.</summary>
    /// <remarks>
    /// <para>
    /// Entries outside the subtree are dropped before their session's record is opened. Every <c>init</c> and
    /// every <c>resume</c> does this read, so opening every record of the machine would slow each of them. The
    /// entry files themselves are all read, so one that another program holds open can still delay the call.
    /// </para>
    /// <para>An entry that names no session is returned as well, because it has no path to compare.</para>
    /// </remarks>
    /// <param name="prefix">An upper-case, full path that ends in a separator, as <c>CanonicalPath.PrefixOf</c> makes it.</param>
    /// <returns>The entries under that subtree, and those that name no session.</returns>
    public Task<IReadOnlyList<SessionIndexEntry>> FollowUnderAsync(string prefix)
    {
        ArgumentException.ThrowIfNullOrEmpty(prefix);

        return WalkAsync(prefix, SessionIndexDepth.Record);
    }

    /// <summary>Every folder in the index that holds a <c>browserai.data</c> now, ordered by key. It opens no store and probes no lock, so it does not touch a session in use.</summary>
    public Task<IReadOnlyList<SessionPath>> PresentAsync() => PresentAsync(under: null);

    /// <summary>
    /// The same, and those of some folders of which nobody can say now whether they are there: another program has the entry
    /// open, or Windows does not show the folder. Both pass, and the session has gone nowhere meanwhile.
    /// </summary>
    /// <param name="known">The folders that were there at an earlier look.</param>
    /// <returns>The folders that are there, and those of <paramref name="known"/> that can be.</returns>
    public Task<IReadOnlyList<SessionPath>> PresentAsync(IReadOnlyCollection<SessionPath> known) => PresentAsync(under: null, known);

    /// <summary>The same for the folders under one subtree only, and that folder itself.</summary>
    /// <param name="prefix">An upper-case, full path that ends in a separator, as <c>CanonicalPath.PrefixOf</c> makes it.</param>
    /// <returns>The folders under that subtree.</returns>
    public Task<IReadOnlyList<SessionPath>> PresentUnderAsync(string prefix)
    {
        ArgumentException.ThrowIfNullOrEmpty(prefix);

        return PresentAsync(prefix);
    }

    /// <summary>Whether this install has an entry for a folder: one of its own <c>init</c> or <c>resume</c> calls went through there.</summary>
    public bool Knows(SessionPath session)
    {
        ArgumentNullException.ThrowIfNull(session);

        return File.Exists(Path.Combine(Root, session.IndexKey));
    }

    private async Task<IReadOnlyList<SessionPath>> PresentAsync(string? under, IReadOnlyCollection<SessionPath>? known = null)
    {
        var entries = await WalkAsync(under, SessionIndexDepth.Presence).ConfigureAwait(false);
        var unsure = entries
            .Where(static entry => entry.State is SessionIndexEntryState.EntryUnreadable or SessionIndexEntryState.LockUnreadable)
            .Select(static entry => entry.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return
        [
            .. entries.Where(static entry => entry.State is SessionIndexEntryState.Session).Select(static entry => entry.Session).OfType<SessionPath>(),
            .. (known ?? []).Where(session => unsure.Contains(session.IndexKey) && !InstalledRevisions.IsMissing(session.DataFile)),
        ];
    }

    /// <summary>Removes every entry that can never be followed to a session, and this store's own leftover temporary files. It never touches a session directory.</summary>
    /// <remarks>
    /// Two kinds of entry are kept although they lead to nothing usable, because nothing would ever write them
    /// again: a session whose folder or record cannot be read, because opening it is refused, and a path on a volume
    /// that is not mounted.
    /// </remarks>
    public async Task<SessionIndexSweep> SweepAsync()
    {
        // This runs over every session of the machine, and opening a store for reading leaves a -shm and a -wal file
        // beside it. So the sweep looks at the lock and the files, and never opens a store.
        var followed = await WalkAsync(under: null, SessionIndexDepth.Guard).ConfigureAwait(false);

        return await RemoveWhatLeadsNowhereAsync(followed).ConfigureAwait(false);
    }

    /// <summary>The second half of <see cref="SweepAsync"/>, after its walk. Separate, so that a test can bring a folder back between the two.</summary>
    /// <param name="followed">What the walk found.</param>
    /// <returns>What was removed, and what was kept.</returns>
    internal async Task<SessionIndexSweep> RemoveWhatLeadsNowhereAsync(IReadOnlyList<SessionIndexEntry> followed)
    {
        ArgumentNullException.ThrowIfNull(followed);

        var removed = new List<SessionIndexEntry>();
        var kept = new List<SessionIndexEntry>();

        foreach (var entry in followed)
        {
            if (!entry.IsRemovable)
            {
                kept.Add(entry);
                continue;
            }

            // Looked at again just before the delete, because an init may have created the directory meanwhile.
            var written = File.GetLastWriteTimeUtc(entry.EntryFile);

            if (await ReFollowAsync(entry).ConfigureAwait(false) is not { } again)
            {
                // Another BrowserAI removed it first.
                continue;
            }

            if (!again.IsRemovable)
            {
                kept.Add(entry);
                continue;
            }

            if (await RemoveAsync(entry, written).ConfigureAwait(false))
            {
                SessionIndexLog.Removed(_logger, entry.Key, entry.Pointer, entry.State, entry.Problem);
                removed.Add(entry);
            }
            else
            {
                // Written again, or it could not be deleted now, and then the next sweep meets it again.
                kept.Add(entry);
            }
        }

        return new SessionIndexSweep
        {
            Followed = followed.Count,
            Removed = removed,
            Kept = kept,
            LitterRemoved = await FileSystemThread.RunAsync(SweepLitter).ConfigureAwait(false),
        };
    }

    /// <summary>Follows one entry again, right before <see cref="SweepAsync"/> deletes it. Separate, so that a test can reach it.</summary>
    /// <returns>What it leads to now, or <see langword="null"/> when it is gone.</returns>
    internal static async Task<SessionIndexEntry?> ReFollowAsync(SessionIndexEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        // With the record this time. A removable entry has no browserai.data, so this opens no store either.
        return await FollowOneAsync(entry.EntryFile, entry.Key, under: null, SessionIndexDepth.Record, new SharedPatience(TimeProvider.System)).ConfigureAwait(false);
    }

    /// <summary>Deletes an entry that <see cref="SweepAsync"/> judged, unless it was written again since. Separate, so that a test can reach it.</summary>
    /// <remarks>
    /// The question and the delete are one work item on the file-system thread, where every entry is also moved
    /// into place. So an entry that an init publishes after the last look is either seen here or written after it.
    /// </remarks>
    /// <param name="entry">The entry.</param>
    /// <param name="written">When its file was last written, read before the last look at it.</param>
    /// <returns>Whether it is gone.</returns>
    internal static Task<bool> RemoveAsync(SessionIndexEntry entry, DateTime written)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return FileSystemThread.RunAsync(() => File.GetLastWriteTimeUtc(entry.EntryFile) == written && TryDeleteHere(entry.EntryFile));
    }

    /// <summary>The one walk behind every read.</summary>
    /// <param name="under">The prefix to keep, or <see langword="null"/> for the whole machine.</param>
    /// <param name="depth">How far to follow each entry.</param>
    /// <returns>The entries, ordered by key.</returns>
    private async Task<IReadOnlyList<SessionIndexEntry>> WalkAsync(string? under, SessionIndexDepth depth)
    {
        if (!Directory.Exists(Root))
        {
            return [];
        }

        var entries = new List<SessionIndexEntry>();
        var patience = new SharedPatience(_clock);

        var listed = await FileSystemThread.RunAsync(() => FileSystemThread.Here.Files(Root)).ConfigureAwait(false);

        foreach (var file in listed.Order(StringComparer.OrdinalIgnoreCase))
        {
            var key = Path.GetFileName(file);

            // Whatever is not a key is not an entry, such as the temporary file of a writer.
            if (!IsKey(key))
            {
                continue;
            }

            if (await FollowOneAsync(file, key, under, depth, patience).ConfigureAwait(false) is { } followed)
            {
                entries.Add(followed);
            }
        }

        return entries;
    }

    /// <summary>Whether a session is at or beneath a prefix. Both sides are upper case, from <see cref="SessionPath.Key"/> and <c>CanonicalPath.PrefixOf</c>; do not derive either in a second way.</summary>
    private static bool IsUnder(SessionPath candidate, string prefix) =>
        (candidate.Key + Path.DirectorySeparatorChar).StartsWith(prefix, StringComparison.Ordinal);

    /// <summary>Follows one entry to its session. <see langword="null"/> for one outside the subtree, and for one that was removed since the index was listed.</summary>
    private static async Task<SessionIndexEntry?> FollowOneAsync(string file, string key, string? under, SessionIndexDepth depth, SharedPatience patience)
    {
        string pointer;

        try
        {
            var info = new FileInfo(file);

            if (info.Length > MaximumEntryBytes)
            {
                return Unusable(file, key, string.Empty, $"it is {info.Length.ToString(CultureInfo.InvariantCulture)} bytes, which is longer than any path");
            }

            // Sharing the delete lets another process replace this entry while it is read. While that replacement is in
            // flight Windows refuses this open, so it is waited out; otherwise a good entry is reported as unreadable.
            var stream = await RenameWindow.WaitOutAsync(() =>
                new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous)).ConfigureAwait(false);
            using var buffer = new MemoryStream();

            await using (stream.ConfigureAwait(false))
            {
                await stream.CopyToAsync(buffer).ConfigureAwait(false);
            }

            // A person may have repaired this file in an editor, so a byte order mark is stripped.
            pointer = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length).Trim(Bom, ' ', '\t', '\r', '\n');
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException)
        {
            // Its session was destroyed in this moment. No entry is no session, so no list may call it unreadable.
            return null;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // Unreadable now is not the same as wrong, so it is kept.
            return new SessionIndexEntry
            {
                Key = key,
                EntryFile = file,
                Pointer = string.Empty,
                State = SessionIndexEntryState.EntryUnreadable,
                Problem = $"the entry file itself could not be read ({failure.Message})",
            };
        }

        if (pointer.Length is 0)
        {
            return Unusable(file, key, pointer, "it is empty");
        }

        // Checked and not resolved: this runs for every entry of the machine on every init, and resolving opens
        // directories, up to 64 for a path somebody else wrote. BrowserAI stores resolved paths only, so another one
        // is dropped, and the next init or resume of that directory writes it right.
        var verdict = CanonicalPath.Of(pointer, PathOrigin.Read, "pointer");

        if (verdict.Refusal is { } refusal)
        {
            return Unusable(file, key, pointer, refusal);
        }

        SessionPath session;

        try
        {
            session = SessionPath.For(verdict.Canonical!);
        }
        catch (ArgumentException failure)
        {
            return Unusable(file, key, pointer, $"it does not name a session directory ({failure.Message})");
        }

        // A wrong name would give a second line for a directory that has a right one already.
        if (!string.Equals(session.IndexKey, key, StringComparison.OrdinalIgnoreCase))
        {
            return Unusable(file, key, pointer, $"its name is not the hash of the path it holds (that path hashes to {session.IndexKey})");
        }

        // The prefix is applied here, before the session itself is opened.
        if (under is not null && !IsUnder(session, under))
        {
            return null;
        }

        return await LocateAsync(new Resolved(key, file, pointer, session), depth, patience).ConfigureAwait(false);
    }

    /// <summary>What is left of <see cref="SessionTimes.IndexRecordPatience"/> for all the records of one walk together.</summary>
    /// <remarks>On a full volume every record is refused with the code of a holder that is just ending. A wait for each would make the list, which finds what to delete, take minutes.</remarks>
    private sealed class SharedPatience(TimeProvider clock)
    {
        public TimeProvider Clock => clock;

        public TimeSpan Left { get; private set; } = SessionTimes.IndexRecordPatience;

        public void Spend(TimeSpan waited) => Left = waited < Left ? Left - waited : TimeSpan.Zero;
    }

    /// <summary>The volume a folder that is not there lay on, when that volume is away, or <see langword="null"/> when it is there.</summary>
    /// <remarks>
    /// A volume is a drive letter or a folder it is mounted at. That folder stays when the volume goes, and then
    /// nothing can be listed through it. A link to a folder that is gone reads the same; keeping its entry is
    /// safe.
    /// </remarks>
    internal static async Task<string?> VolumeThatIsAwayAsync(string directory)
    {
        for (var above = Path.GetDirectoryName(directory); above is not null; above = Path.GetDirectoryName(above))
        {
            if (Path.GetDirectoryName(above) is null)
            {
                return Directory.Exists(above) ? null : above;
            }

            bool isALink;

            try
            {
                isALink = File.GetAttributes(above).HasFlag(FileAttributes.ReparsePoint);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // Not there either, so the answer is further up.
                continue;
            }

            // The first folder that is there settles it: everything above it is there too.
            if (!isALink)
            {
                return null;
            }

            try
            {
                _ = await FileSystemThread.RunAsync(() => FileSystemThread.Here.Entries(above, 1)).ConfigureAwait(false);
                return null;
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                return above;
            }
        }

        return null;
    }

    /// <summary>An entry whose path names a folder. What was found there is then said in one place, <see cref="As"/>.</summary>
    /// <param name="Key">The entry's file name.</param>
    /// <param name="EntryFile">The entry file's own path.</param>
    /// <param name="Pointer">The text the entry holds, trimmed.</param>
    /// <param name="Session">The folder it names.</param>
    private readonly record struct Resolved(string Key, string EntryFile, string Pointer, SessionPath Session)
    {
        /// <summary>The entry, with what was found in its folder.</summary>
        public SessionIndexEntry As(SessionIndexEntryState state, string? problem = null, SessionRecord? record = null) =>
            new()
            {
                Key = Key,
                EntryFile = EntryFile,
                Pointer = Pointer,
                Session = Session,
                State = state,
                Problem = problem,
                Record = record,
            };
    }

    private static async Task<SessionIndexEntry> LocateAsync(Resolved entry, SessionIndexDepth depth, SharedPatience patience)
    {
        var session = entry.Session;

        if (!Directory.Exists(session.FullPath))
        {
            // A volume that is not mounted is not a destroyed session.
            if (await VolumeThatIsAwayAsync(session.FullPath).ConfigureAwait(false) is { } volume)
            {
                return entry.As(SessionIndexEntryState.VolumeMissing, $"'{volume}' is not mounted, so whether the session still exists cannot be known");
            }

            // Nor is a folder that Windows does not let this process look at. A file in its place is no session.
            return InstalledRevisions.IsMissing(session.FullPath) || File.Exists(session.FullPath)
                ? entry.As(SessionIndexEntryState.DirectoryMissing, "the directory it names no longer exists")
                : entry.As(SessionIndexEntryState.LockUnreadable, $"Windows does not let BrowserAI look at '{session.FullPath}'");
        }

        if (depth is SessionIndexDepth.Guard)
        {
            if (SessionLock.ProbeLiveness(session).State is SessionLiveness.Held)
            {
                return entry.As(SessionIndexEntryState.Session);
            }

            // Without this a session of the old format would count as no session, and its entry would be removed.
            if (SessionLayout.OldFormatRefusal(session) is { } notThisFormat)
            {
                return entry.As(SessionIndexEntryState.LockUnreadable, notThisFormat);
            }
        }

        if (depth is not SessionIndexDepth.Record)
        {
            // A record that is there and cannot be read counts as a session here, also when it is a directory. Its
            // entry is kept either way.
            return Path.Exists(session.DataFile) ? entry.As(SessionIndexEntryState.Session) : await AbsentAsync(entry).ConfigureAwait(false);
        }

        var began = patience.Clock.GetTimestamp();

        try
        {
            var record = await SessionLock.ReadRecordAsync(session, patience.Left, patience.Clock).ConfigureAwait(false);

            return record is null ? await AbsentAsync(entry).ConfigureAwait(false) : entry.As(SessionIndexEntryState.Session, record: record);
        }
        catch (Exception failure) when (failure is SessionRecordException or IOException or UnauthorizedAccessException)
        {
            patience.Spend(patience.Clock.GetElapsedTime(began));

            // There is a record and it cannot be used. This entry is the only thing that can lead anyone to it.
            return entry.As(SessionIndexEntryState.LockUnreadable, failure.Message);
        }
    }

    /// <summary>What a directory without a record means: it is not a session, or another BrowserAI is taking it right now.</summary>
    /// <remarks>
    /// The first may be removed from the index and the second must be kept. An acquisition writes a temporary
    /// lock file in the directory before anything else, so such a file means that one is under way. One left by a
    /// process that died only keeps an entry too long.
    /// </remarks>
    private static async Task<SessionIndexEntry> AbsentAsync(Resolved entry)
    {
        var session = entry.Session;
        IReadOnlyList<string> inFlight;

        // Made and not yet written: an acquisition under way, or one that was cut off. The two look the same.
        if (File.Exists(session.DataFile))
        {
            return entry.As(
                SessionIndexEntryState.RecordInFlight,
                $"'{session.DataFile}' is there and nothing is recorded in it, so another BrowserAI is making this session right now, or was stopped while it did");
        }

        try
        {
            inFlight = await FileSystemThread.RunAsync(() => FileSystemThread.Here.Files(session.FullPath, SessionLayout.NewLockFilePattern)).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // The directory was there a moment ago and cannot be listed now. Keeping the entry is always safe.
            return entry.As(
                SessionIndexEntryState.RecordInFlight,
                $"'{session.FullPath}' has no '{SessionLayout.DataFileName}' and could not be listed to find out why ({failure.Message})");
        }

        return inFlight.Count is 0
            ? entry.As(
                SessionIndexEntryState.NotASession,
                $"'{session.FullPath}' exists but has no '{SessionLayout.DataFileName}', so it is not a BrowserAI session")
            : entry.As(
                SessionIndexEntryState.RecordInFlight,
                $"'{session.FullPath}' holds no '{SessionLayout.DataFileName}' at this instant and '{Path.GetFileName(inFlight[0])}' is beside it, so another BrowserAI is inside create-or-take on it right now");
    }

    private static SessionIndexEntry Unusable(string file, string key, string pointer, string why) =>
        new()
        {
            Key = key,
            EntryFile = file,
            Pointer = pointer,
            State = SessionIndexEntryState.Unusable,
            Problem = $"the entry cannot be followed: {why}",
        };

    private int SweepLitter()
    {
        if (!Directory.Exists(Root))
        {
            return 0;
        }

        var cutoff = DateTime.UtcNow - LitterAge;
        var cleared = 0;

        foreach (var file in FileSystemThread.Here.Files(Root))
        {
            // Only this store's own temporary files, and only ones far too old for a writer that still runs.
            if (IsLitter(Path.GetFileName(file)) && File.GetLastWriteTimeUtc(file) < cutoff && TryDeleteHere(file))
            {
                cleared++;
            }
        }

        return cleared;
    }

    private static bool IsKey(string name) =>
        name.Length is 64 && name.All(char.IsAsciiHexDigit);

    private static bool IsLitter(string name)
    {
        var marker = name.IndexOf(".new-", StringComparison.Ordinal);

        return marker is 64
            && IsKey(name[..marker])
            && name.Length is 64 + 5 + 32
            && name[(marker + 5)..].All(char.IsAsciiHexDigit);
    }

    private async Task ReplaceAsync(string temp, string entry)
    {
        var began = _clock.GetTimestamp();
        var delay = SessionTimes.IndexMoveRetryFirstDelayMilliseconds;

        while (true)
        {
            try
            {
                // A replacing rename, so that a reader sees the old entry or the new one and never half of one.
                await FileSystemThread.MoveFileAsync(temp, entry, overwrite: true).ConfigureAwait(false);
                return;
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // Windows refuses a rename over an open file with "access denied", which is not an IOException. An
                // entry that stands was written before or by somebody else. Its content follows from its name, so it
                // is the same.
                if (_clock.GetElapsedTime(began) >= MoveBudget && File.Exists(entry))
                {
                    return;
                }

                if (_clock.GetElapsedTime(began) >= FirstMoveBudget)
                {
                    throw;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(delay), _clock).ConfigureAwait(false);
                delay = Math.Min(delay * 2, SessionTimes.IndexMoveRetryLongestDelayMilliseconds);
            }
        }
    }

    private static Task<bool> TryDeleteAsync(string path) => FileSystemThread.RunAsync(() => TryDeleteHere(path));

    private static bool TryDeleteHere(string path)
    {
        try
        {
            FileSystemThread.Here.DeleteFile(path);
            return true;
        }
#pragma warning disable CA1031 // A file that will not delete is the next sweep's problem, never this call's failure.
        catch (Exception)
#pragma warning restore CA1031
        {
            return false;
        }
    }
}

/// <summary>The session index's log messages. Their event ids start at 20, because every message of the product shares one log file.</summary>
internal static partial class SessionIndexLog
{
    [LoggerMessage(
        EventId = 20,
        Level = LogLevel.Warning,
        Message = "Could not write the session index entry {Entry} for {Directory}. The session is unaffected; it will be listed again after the next init or resume of that directory.")]
    public static partial void CouldNotRecord(ILogger logger, string entry, string directory, Exception failure);

    [LoggerMessage(
        EventId = 21,
        Level = LogLevel.Information,
        Message = "Session index entry {Key} pointing at '{Pointer}' was removed ({State}): {Problem}. Nothing outside the index was touched.")]
    public static partial void Removed(ILogger logger, string key, string pointer, SessionIndexEntryState state, string? problem);
}
