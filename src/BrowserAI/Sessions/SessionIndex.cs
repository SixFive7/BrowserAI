// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Text;
using BrowserAI.Hosting;
using BrowserAI.Runtime;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Sessions;

/// <summary>
/// The only inventory of session directories: one file per directory, named for
/// the hash of its canonical path, holding that path and nothing else.
/// </summary>
/// <remarks>
/// <para>
/// There is no root to scan, because there is no default session directory -- a
/// session lives wherever the caller said. That makes this store load-bearing,
/// and it is therefore built to <b>fail safe and not to be correct under
/// every race</b>.
/// </para>
/// <para>
/// <b>Never trusted, only followed.</b> An entry is a pointer, never an
/// authorisation. No entry is ever <b>reported as a session</b> without opening
/// the <c>browserai.data</c> it points at, and a directory that has none is
/// reported as not ours and acted on in no other way. That is what makes an entry
/// that somehow named a personal Chrome profile harmless: it is an inventory
/// line, and nothing downstream may treat it as permission to touch anything.
/// </para>
/// <para>
/// ⚠️ ***Corrected 2026-08-24 (previously "Every entry is verified by opening the
/// `browserai.json` it points at").*** That was true of
/// <see cref="FollowAsync"/> and became false as a statement about this store the
/// moment <see cref="FollowUnderAsync"/> existed: a subtree read decides which entries
/// to <i>ask about</i> and never which answers to <i>trust</i>. A filtered entry
/// is not reported at all, which is a third thing beside <i>ours</i> and <i>not
/// ours</i> and is why the sentence had to move and not be dropped.
/// </para>
/// <para>
/// <b>No lock, by design.</b> Create and delete are atomic per file, so there is
/// no read-modify-write to synchronise and nothing for a mutex to protect. A
/// wrongly-deleted entry is restored by the next <c>init</c> or <c>resume</c>,
/// which costs one sweep cycle of invisibility and not an orphaned
/// directory. Locking it would put a machine-wide lock on the hot path of every
/// session start to close a race whose cost is that cycle.
/// </para>
/// <para>
/// <b>Recording never throws, and never fails a session.</b> The index is an
/// inventory; a session whose <c>init</c> failed because its inventory line
/// could not be written would make a self-healing store load-bearing in the one
/// direction it was designed not to be. A failure is logged at Warning, with the
/// reason, and the next use re-asserts the entry.
/// </para>
/// <para>
/// <b>The write is <i>not</i> durable, and that is the difference from
/// <see cref="SessionLock"/>.</b> <c>browserai.lock</c> is written
/// <c>WriteThrough</c> -- with <c>Flush(flushToDisk: true)</c> as well until
/// 2026-10-11, measured then at ~17 ms, and without it since the maintainer's 77 a --
/// because it is the whole ownership guard and its loss cannot be
/// reconstructed. An index entry can: it is a pure function of a directory that
/// is about to be used again. Paying a disk round trip on every <c>init</c> and
/// every <c>resume</c> to protect a fact that regenerates itself would be the
/// cost without the reason.
/// </para>
/// </remarks>
internal sealed class SessionIndex
{
    /// <summary>
    /// The longest entry file this will read. A canonical Windows path is
    /// bounded by ~32,767 characters with long paths enabled, so this is
    /// generous headroom over a legal pointer while still bounding what a file
    /// dropped into the directory by something else can cost.
    /// </summary>
    private const int MaximumEntryBytes = 128 * 1024;

    /// <summary>A byte-order mark a person or an editor may have left on a repaired entry.</summary>
    private const char Bom = '\uFEFF';

    /// <summary>How long a rename keeps retrying before the entry is given up on.</summary>
    /// <remarks>
    /// Shorter than <see cref="RenameWindow.Budget"/>'s thirty seconds, and
    /// deliberately so. <i>Corrected 2026-10-09 (previously "Shorter than
    /// <see cref="SessionLock"/>'s two seconds")</i>: the lock's rename budget
    /// went from two seconds to thirty on 2026-08-18, when
    /// <see cref="RenameWindow"/> took it over, the lock's own member went on
    /// 2026-08-26, and this sentence followed neither.
    /// Nothing holds an index entry open -- this store's own reader shares
    /// <c>Delete</c> -- so contention here means something outside BrowserAI has
    /// the file, and the fail-safe answer is to give up quickly and let the next
    /// use re-assert instead of stalling a session start.
    /// </remarks>
    private static readonly TimeSpan MoveBudget = SessionTimes.IndexMoveBudget;

    /// <summary>How old our own rename litter must be before a sweep clears it.</summary>
    /// <remarks>
    /// A temp file exists for microseconds between its creation and the rename,
    /// and is deleted in a <c>finally</c> on every ordinary path. One that
    /// survives belonged to a process that was killed inside that window. The
    /// age bound is what stops a sweep deleting a live writer's temp, and the
    /// name pattern is what stops it ever touching a file this product did not
    /// write.
    /// </remarks>
    private static readonly TimeSpan LitterAge = SessionTimes.IndexLitterAge;

    private readonly IAppPaths _paths;
    private readonly ILogger _logger;

    /// <summary>Creates an index over the app-paths seam.</summary>
    /// <param name="paths">Where the index root is. Never composed at a call site.</param>
    /// <param name="logger">Where a failure to record is reported.</param>
    public SessionIndex(IAppPaths paths, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(logger);

        _paths = paths;
        _logger = logger;
    }

    /// <summary>The directory holding the entries.</summary>
    public string Root => _paths.IndexDirectory;

    /// <summary>
    /// Re-asserts the entry for a session directory. Idempotent, called on every
    /// <c>init</c> and every <c>resume</c>.
    /// </summary>
    /// <param name="session">The canonicalised session directory.</param>
    /// <remarks>
    /// Re-asserting and not writing-once is what makes a lost entry
    /// self-heal, and it is what lets this store skip locking entirely. The
    /// write is unconditional -- there is no "already correct, skip it" fast path
    /// -- because the check would cost a read on the same hot path it saves a
    /// write on, and because a fast path that skips under contention is a fast
    /// path that makes the concurrency test prove nothing.
    /// </remarks>
    /// <returns>The write, which never faults on a file system that refuses it.</returns>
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
                // The path and nothing else: UTF-8, no BOM, no trailing newline,
                // no wrapper object. Anything more is a schema, and a schema is
                // a thing that can be wrong; this file cannot be wrong in a way
                // that matters, because it is re-derived from the directory it
                // names on every use.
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
            // Never fatal. The session is real whether or not it is inventoried,
            // and the next init or resume re-asserts this. Logged and not
            // swallowed: silence is the enemy, a lost line is not.
            SessionIndexLog.CouldNotRecord(_logger, entry, session.FullPath, failure);
        }
    }

    /// <summary>
    /// Removes one session's entry, because the directory it pointed at has just
    /// been destroyed.
    /// </summary>
    /// <param name="session">The canonicalised session directory.</param>
    /// <remarks>
    /// A sweep would remove it anyway -- a pointer to a directory that no longer
    /// exists is removable by definition -- so this only decides <i>when</i>. It
    /// is done promptly because <c>browserai_list</c> reads the index, and
    /// a destroyed session lingering in an inventory is exactly the kind of
    /// confident wrong answer this project exists to remove. Never fatal, for the
    /// same reason <see cref="RecordAsync"/> is not: the entry is re-derivable and a
    /// stale one is a report and not a fault.
    /// </remarks>
    /// <returns>The removal, on the file-system thread since the maintainer's 81 c.</returns>
    public async Task ForgetAsync(SessionPath session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _ = await TryDeleteAsync(Path.Combine(Root, session.IndexKey)).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads every entry and follows it -- the whole-machine read, and one of the
    /// two ways this store is ever read.
    /// </summary>
    /// <returns>Every entry, each with what following it found, ordered by key.</returns>
    /// <remarks>
    /// <para>
    /// <b>Following is verification, not trust.</b> Nothing here decides that a
    /// directory is ours because it is listed; it decides that by opening the
    /// <c>browserai.data</c> inside it. The states this returns are an inventory
    /// report and confer no authority on anything. <b>That survives
    /// <see cref="FollowUnderAsync"/> intact</b> -- it is a rule about what a returned
    /// state means, and no returned state changes.
    /// </para>
    /// <para>
    /// ⚠️ ***Corrected 2026-08-24 (previously "the only way this store is ever
    /// read").*** <see cref="FollowUnderAsync"/> is the second, and it is defined in
    /// terms of this one. <b>Three callers must keep using this one</b>, and each
    /// is machine-wide by design: <see cref="SweepAsync"/>, which would otherwise
    /// leave entries un-swept forever; <c>SessionManager.LiveSessionsAsync</c>, whose
    /// browsers root is machine-wide; and <c>StraySweep.AttributeByProfileLockAsync</c>,
    /// whose whole reach is the point of it.
    /// <c>HouseRuleTests.TheThreeWholeMachineIndexReadersStillTakeTheWholeMachineRead</c>
    /// asserts that, by name, instead of leaving it to a reader.
    /// </para>
    /// <para>
    /// ⚠️ ***Corrected 2026-08-24, same day (previously "<c>HouseRuleTests</c>
    /// asserts that rather than leaving it to a reader").*** On the day it was
    /// written, it did not. The only scan there was --
    /// <c>NoIndexWalkFiltersBySubtreeAfterFollowingTheEntry</c> -- holds that no
    /// <c>foreach</c> over this read filters by subtree inside its body and that
    /// at least <b>two</b> such loops exist. It names none of the three; two of
    /// them were held only by that lower bound on a loop <i>shape</i>, and
    /// <see cref="SweepAsync"/> by nothing at all, because it reads the result into a
    /// local. The named assertion exists now, and a sentence citing a mechanism
    /// is worse than no sentence when the mechanism does not hold what it says.
    /// </para>
    /// </remarks>
    public Task<IReadOnlyList<SessionIndexEntry>> FollowAsync() => WalkAsync(under: null, SessionIndexDepth.Record);

    /// <summary>
    /// Follows only the entries that name a directory under one subtree.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Added 2026-08-24. The filter used to run on the wrong side of the
    /// parse</b>: <c>browserai_list</c> and <c>SessionManager.BeneathAsync</c> called
    /// <see cref="FollowAsync"/> and then dropped what was not under their prefix, so
    /// every session on the machine had its record opened and strictly parsed --
    /// up to 250 log entries and all their arguments -- to print the four fields
    /// of the few that matched. <c>Beneath</c> runs on every <c>init</c> and
    /// every <c>resume</c>, so that was a session-open cost and not a
    /// listing one, and each of those opens inherits <c>RenameWindow</c>'s
    /// budget: one denied or scanner-held record anywhere on the machine could
    /// add it to a call scoped to a completely unrelated tree.
    /// </para>
    /// <para>
    /// ⚠️ *Corrected 2026-08-29 (previously the second caller was named "the
    /// roll-up", and it ran on <c>destroy</c> too).* The per-root roll-up file
    /// is deleted; <c>SessionManager.BeneathAsync</c> is the same walk under the same
    /// prefix, now feeding only the sibling-sessions line in the
    /// <c>init</c>/<c>resume</c> answer. <b>The exposure below is unchanged on
    /// those two doors and gone from <c>destroy</c></b>, which walked the index
    /// solely to rewrite the file.
    /// </para>
    /// <para>
    /// ⚠️ ***Corrected 2026-08-24, same day (previously the paragraph above ended
    /// there, and <c>internals/ARCHITECTURE.md</c> said the same).*** <b>What this removed
    /// is the RECORD open, and the ENTRY-FILE open is still one per index entry
    /// on the machine, still through <c>RenameWindow.WaitOutAsync</c>, still carrying
    /// the whole 30-second budget.</b> <c>FollowOne</c> opens the entry file
    /// before it can read the pointer it filters on, so a denied or
    /// delete-pending <i>entry file</i> anywhere on the host still adds up to
    /// that budget to a <c>browserai_list</c> scoped to an unrelated tree, and to
    /// the sibling-sessions read on every <c>init</c> and every <c>resume</c>. The number of
    /// opens per call is unchanged; only the strict <i>parse</i> moved. A reader
    /// who took from the paragraph above that a subtree-scoped call can no longer
    /// be delayed by a stranger's file took the wrong thing.
    /// </para>
    /// <para>
    /// <b>The predicate is unchanged; only its position is.</b> Everything ahead
    /// of the filter is the entry's own verification -- a bounded read, an
    /// absolute-path check, a canonical resolve and the hash-of-content check --
    /// and none of it opens the session.
    /// </para>
    /// <para>
    /// <b>An entry this cannot compare is returned and not dropped.</b>
    /// Every earlier refusal -- unreadable, empty, relative, not a session path,
    /// wrongly named -- carries no path to test against the prefix, and dropping
    /// it would make a subtree read narrower than its caller can see.
    /// </para>
    /// <para>
    /// ⚠️ ***Corrected 2026-08-24, same day (previously "So the entries this
    /// returns are exactly the entries <c>Follow</c> would have returned for the
    /// same subtree, followed the same way; <c>SessionIndexTests</c> asserts that
    /// equivalence directly").*** That sentence and the paragraph above it -- the
    /// one that says an entry this cannot compare is <b>returned</b> -- contradict
    /// each other, and the code agrees with the second. <b>The true equivalence
    /// is narrower</b>: <c>FollowUnder(p)</c> is <c>Follow()</c> filtered by
    /// <see cref="IsUnder"/> <i>over the entries that resolved to a session</i>,
    /// plus every entry that resolved to none, whatever subtree it does or does
    /// not name. The falsifying input is an entry that is empty, relative or
    /// mis-hashed and points nowhere near <c>p</c>: returned here, not returned
    /// by <c>Follow()</c> filtered. The test the old sentence cited built its
    /// expectation with <c>entry.Session is { } session &amp;&amp; ...</c>, which
    /// drops exactly that class, so it excluded the only case where the
    /// equivalence fails; it now plants one and asserts the narrower claim.
    /// <b>Harmless in the product today</b> -- <c>SessionManager.List</c> and
    /// <c>SessionManager.BeneathAsync</c> both drop <c>Session is null</c> on the next
    /// line -- and the API's contract is what a later caller will read.
    /// </para>
    /// </remarks>
    /// <param name="prefix">
    /// A case-folded, separator-terminated, fully-qualified path prefix.
    /// <para>
    /// ⚠️ ***Corrected 2026-08-24, same day (previously "as
    /// <c>SessionManager.Subtree</c> produces it").*** There are <b>two</b>
    /// producers and the contract is the shape and not one of them:
    /// <c>SessionManager.Subtree</c> is one, and <c>SessionManager.BeneathAsync</c>
    /// re-derives the prefix itself -- <c>ToUpperInvariant</c> then a separator --
    /// and in particular skips <c>Subtree</c>'s <c>Path.GetFullPath</c>. That is
    /// benign today only because its input is <c>Path.GetDirectoryName</c> of an
    /// already-canonical <see cref="SessionPath"/>. <b>It is also a second
    /// spelling of a derivation, which is what <see cref="IsUnder"/>'s own remark
    /// forbids two members below</b>: that remark says the copy in
    /// <c>SessionManager</c> was deleted and not left standing, and it is the
    /// <i>predicate</i> that was -- the <i>prefix</i> derivation is still there,
    /// unmentioned, and pre-dates this method. Naming it here and not
    /// changing it: collapsing the two is a change to path handling and belongs
    /// with whoever owns that, not to a documentation pass.
    /// </para>
    /// </param>
    /// <returns>The entries under that subtree, ordered by key.</returns>
    public Task<IReadOnlyList<SessionIndexEntry>> FollowUnderAsync(string prefix)
    {
        ArgumentException.ThrowIfNullOrEmpty(prefix);

        return WalkAsync(prefix, SessionIndexDepth.Record);
    }

    /// <summary>
    /// Every folder the index names that holds a session's <c>browserai.data</c> now,
    /// found with no store opened and no lock probed.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-11 for the maintainer's 43 b</b>: the page shows each session
    /// folder's size and the folders not open now, which the background finds here. It is a
    /// read for a page and confers nothing: it asks whether the record file is there, so a
    /// session an agent is using right now is not touched, and it removes nothing, which
    /// <see cref="SweepAsync"/> alone does.
    /// </remarks>
    /// <returns>Each session's folder, ordered by key.</returns>
    public async Task<IReadOnlyList<SessionPath>> PresentAsync() =>
    [
        .. (await WalkAsync(under: null, SessionIndexDepth.Presence).ConfigureAwait(false))
            .Where(static entry => entry.State is SessionIndexEntryState.Session)
            .Select(static entry => entry.Session)
            .OfType<SessionPath>(),
    ];

    /// <summary>
    /// Removes every entry that can never be followed to a session, and this
    /// store's own rename litter.
    /// </summary>
    /// <returns>What was followed, what was removed and what was kept.</returns>
    /// <remarks>
    /// <para>
    /// The index shrinks as sessions are destroyed, without anyone maintaining
    /// it. <b>Nothing here ever touches a session directory</b> -- an entry is a
    /// pointer, and removing a pointer is the only action this store has.
    /// </para>
    /// <para>
    /// <b>Two states are deliberately <i>kept</i> that a first reading of the
    /// self-cleaning rule would remove.</b> That rule licenses removal only
    /// because a wrongly-dropped entry is restored by the next <c>init</c> or
    /// <c>resume</c>, and neither of these two can ever do that. A
    /// directory whose <c>browserai.data</c> is present but unparseable is a session
    /// -- a broken one -- and it cannot restore its own entry, because
    /// <see cref="SessionLock.TryAcquireAsync"/> refuses an unreadable record. And a
    /// path on a volume that is not mounted has not been destroyed; the drive is
    /// simply not there. Removing either would make a directory that still exists
    /// permanently invisible to the only inventory there is, which is this
    /// project's founding failure shape and not a tidy index.
    /// <b>Both are asserted</b>, by
    /// <c>SessionIndexTests.AnEntryWhoseRecordCannotBeReadIsKeptBecauseNothingElseCanRestoreIt</c>
    /// and
    /// <c>SessionIndexTests.AnEntryOnAVolumeThatIsNotMountedIsKeptRatherThanSwept</c>
    /// -- named here because a distinction this paragraph argues for and nothing
    /// checks is one refactor from being tidied away.
    /// </para>
    /// </remarks>
    public async Task<SessionIndexSweep> SweepAsync()
    {
        // ⚠️ THE GUARD AND NEVER THE STORE, and until 2026-08-26 this line was
        // `Follow()`. The index is machine-wide and `Program.Main` starts a sweep
        // in the background, so every BrowserAI start opened the SQLite store of
        // every registered session on the host -- leaving a `browserai.data-shm`
        // and a `browserai.data-wal` in directories nobody had named. Measured
        // through the published binary: a cleanly-closed session held two files,
        // a second BrowserAI sent nothing but `initialize`, and it held four.
        //
        // Nothing is lost by stopping at the guard, because the record was never
        // part of this decision: every removable state below is settled by the
        // directory and the guard, and the record only ever filled an inventory a
        // sweep does not print. The one entry whose store IS opened is the one
        // this pass is about to act on -- `ReFollow` reads it in full -- and on
        // that entry there is nothing to open, because a removable entry is one
        // whose `browserai.data` is absent.
        var followed = await WalkAsync(under: null, SessionIndexDepth.Guard).ConfigureAwait(false);
        var removed = new List<SessionIndexEntry>();
        var kept = new List<SessionIndexEntry>();

        foreach (var entry in followed)
        {
            if (!entry.IsRemovable)
            {
                kept.Add(entry);
                continue;
            }

            // R7. Absence is re-checked immediately before acting, on this one
            // entry, because between the enumeration above and this line an
            // `init` may have created the very directory the entry names. The
            // race is not prevented -- it is absorbed, since every entry is
            // re-asserted on the next `init` or `resume` -- but a pointer whose
            // directory is already back costs a cycle of invisibility for
            // nothing, and re-following one entry costs one stat.
            if (!(await ReFollowAsync(entry).ConfigureAwait(false)).IsRemovable)
            {
                kept.Add(entry);
                continue;
            }

            if (await TryDeleteAsync(entry.EntryFile).ConfigureAwait(false))
            {
                SessionIndexLog.Removed(_logger, entry.Key, entry.Pointer, entry.State, entry.Problem);
                removed.Add(entry);
            }
            else
            {
                // Could not be deleted right now. Harmless: the next sweep meets
                // it again, and until then it is a line in an inventory that
                // says the directory is not a session.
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

    /// <summary>
    /// Follows one entry again -- what <see cref="SweepAsync"/> does immediately
    /// before it deletes one (race <b>R7</b>).
    /// </summary>
    /// <remarks>
    /// <b>Exposed so the re-check is testable as itself.</b> The race it closes
    /// is between an enumeration and a delete microseconds later, which cannot
    /// be arranged deterministically from outside -- so what the suite asserts is
    /// this: an entry produced by an earlier enumeration, whose directory has
    /// since come back, is no longer removable. That is the whole mechanism, and
    /// a version of <see cref="SweepAsync"/> that dropped the call would leave this
    /// method correct and nothing else would notice.
    /// </remarks>
    /// <param name="entry">An entry from an earlier <see cref="FollowAsync"/>.</param>
    /// <returns>What following it says now.</returns>
    internal static async Task<SessionIndexEntry> ReFollowAsync(SessionIndexEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        // ⚠️ IN FULL, and deliberately not at the depth the sweep walked at. This
        // runs on one entry, immediately before that entry is acted on, and it is
        // the only store open a sweep ever performs -- which on a removable entry
        // is not an open at all, because a removable entry is one whose
        // `browserai.data` is absent and `SessionLock.ReadRecordAsync` answers that
        // from a `File.Exists`. What it buys is that the last word before a
        // delete comes from the reader that can see everything.
        return (await FollowOneAsync(entry.EntryFile, entry.Key, under: null, SessionIndexDepth.Record).ConfigureAwait(false))!;
    }

    /// <summary>The one walk, with the subtree filter and the depth optional.</summary>
    /// <param name="under">
    /// The prefix to keep, or <see langword="null"/> for the whole machine.
    /// </param>
    /// <param name="depth">Whether each session's store may be opened.</param>
    /// <returns>Every entry that survived, ordered by key.</returns>
    private async Task<IReadOnlyList<SessionIndexEntry>> WalkAsync(string? under, SessionIndexDepth depth)
    {
        if (!Directory.Exists(Root))
        {
            return [];
        }

        var entries = new List<SessionIndexEntry>();

        var listed = await FileSystemThread.RunAsync(() => FileSystemThread.Here.Files(Root)).ConfigureAwait(false);

        foreach (var file in listed.Order(StringComparer.OrdinalIgnoreCase))
        {
            var key = Path.GetFileName(file);

            // Anything that is not a key is not an entry. That covers a live
            // writer's rename temp, and anything else that found its way in.
            if (!IsKey(key))
            {
                continue;
            }

            if (await FollowOneAsync(file, key, under, depth).ConfigureAwait(false) is { } followed)
            {
                entries.Add(followed);
            }
        }

        return entries;
    }

    /// <summary>
    /// Spelled exactly once, and this is the spelling.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Do not re-derive it.</b> <c>SessionManager.Subtree</c> produces the
    /// prefix upper-cased and separator-terminated, and
    /// <see cref="SessionPath.Key"/> is the upper-cased full path. Two spellings
    /// of this predicate is the class of defect this repository keeps re-finding,
    /// which is why the copy that used to live in <c>SessionManager</c> was
    /// deleted and not left beside this one.
    /// <para>
    /// ⚠️ <b>And it is true of the PREFIX now too -- corrected 2026-08-26,
    /// previously "That is true of the PREDICATE and not of the PREFIX ...
    /// <c>SessionManager.BeneathAsync</c> still derives the prefix on its own ... it is
    /// recorded here rather than quietly fixed because collapsing it is a change
    /// to path handling".</b> That change is this one. <c>Subtree</c> and
    /// <c>Beneath</c> both call <c>CanonicalPath.PrefixOf</c>, and a tree-as-text
    /// scan (<c>HouseRuleTests.ThePrefixIsDerivedInOnePlaceAndTheRestOfTheTreeAsksForIt</c>)
    /// fails the build on a third derivation instead of leaving the next one to
    /// be found by reading.
    /// </para>
    /// </remarks>
    /// <param name="candidate">The session a followed entry points at.</param>
    /// <param name="prefix">The case-folded, separator-terminated prefix.</param>
    /// <returns>Whether the candidate is at or beneath the prefix.</returns>
    private static bool IsUnder(SessionPath candidate, string prefix) =>
        (candidate.Key + Path.DirectorySeparatorChar).StartsWith(prefix, StringComparison.Ordinal);

    private static async Task<SessionIndexEntry?> FollowOneAsync(string file, string key, string? under, SessionIndexDepth depth)
    {
        string pointer;

        try
        {
            var info = new FileInfo(file);

            if (info.Length > MaximumEntryBytes)
            {
                return Unusable(file, key, string.Empty, $"it is {info.Length.ToString(CultureInfo.InvariantCulture)} bytes, which is longer than any path");
            }

            // FileShare.ReadWrite | Delete for the same reason SessionLock's
            // reader has it: a reader that does not share delete blocks the
            // rename another process is using to re-assert this very entry.
            //
            // ⚠️ Through RenameWindow, added 2026-08-18. Sharing the delete is
            // what lets the other process's rename PROCEED; it does not stop
            // this open being refused ACCESS_DENIED while that rename is in
            // flight, because the file being replaced is delete-pending. Without
            // the wait this read did not throw -- it fell into the catch below and
            // reported the entry as `EntryUnreadable`, which is a wrong answer
            // and not an exception and therefore the worse of the two
            // failures. The entry is kept either way, so nothing was ever
            // destroyed by it; what was lost is a session the caller should have
            // been told about.
            var stream = await RenameWindow.WaitOutAsync(() =>
                new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous)).ConfigureAwait(false);
            using var buffer = new MemoryStream();

            await using (stream.ConfigureAwait(false))
            {
                await stream.CopyToAsync(buffer).ConfigureAwait(false);
            }

            // A BOM is stripped and not refused. This is a pointer, and a
            // person who repaired one in an editor should be followed, not
            // lectured.
            pointer = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length).Trim(Bom, ' ', '\t', '\r', '\n');
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // Unreadable right now, which is not the same as wrong. Kept.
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

        // ⚠️ CHECKED, NEVER RESOLVED, and this line runs once per index entry on
        // the WHOLE MACHINE -- on every listing, every sibling-sessions read
        // (which is every `init` and every `resume`) and every sweep. Resolving an alias here
        // would be one directory open per entry per call, and up to 64 of them
        // driven by a string this process did not write. It does not have to:
        // everything this build records went through the whole sequence on the
        // way in, so a stored path that is not canonical was not stored by this
        // build -- and an entry like that is exactly what `Unusable` is for.
        //
        // What that deliberately cannot see is an alias in a path some OTHER
        // build wrote. It is swept and not followed, and the next `init` or
        // `resume` on the real directory records it again, canonically.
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

        // The name is the hash of the content. An entry whose name does not
        // match what it holds cannot have been written by this build, and
        // following it would produce a second inventory line for a directory
        // that already has a correctly-named one.
        if (!string.Equals(session.IndexKey, key, StringComparison.OrdinalIgnoreCase))
        {
            return Unusable(file, key, pointer, $"its name is not the hash of the path it holds (that path hashes to {session.IndexKey})");
        }

        // ⚠️ THE ONE PLACE A PREFIX MAY BE APPLIED, AND IT IS ABOVE `Locate` BY
        // CONSTRUCTION. Everything above this line is the entry's own
        // verification -- a bounded read, an absolute-path check, a canonical
        // resolve and the hash-of-content check -- and none of it opens the
        // session. `Locate` is the open and the strict parse. A caller that wants
        // one subtree stops here for everything outside it, which is why
        // `browserai_list` no longer parses every record on the machine to print
        // the few under its prefix.
        if (under is not null && !IsUnder(session, under))
        {
            return null;
        }

        return await LocateAsync(file, key, pointer, session, depth).ConfigureAwait(false);
    }

    private static async Task<SessionIndexEntry> LocateAsync(string file, string key, string pointer, SessionPath session, SessionIndexDepth depth)
    {
        if (!Directory.Exists(session.FullPath))
        {
            // A volume that is not mounted is not a session that was destroyed.
            // Distinguishing them is what stops a session on a disconnected
            // network share or a removed drive being dropped out of the only
            // inventory there is.
            var root = Path.GetPathRoot(session.FullPath);

            return root is { Length: > 0 } && !Directory.Exists(root)
                ? new SessionIndexEntry
                {
                    Key = key,
                    EntryFile = file,
                    Pointer = pointer,
                    Session = session,
                    State = SessionIndexEntryState.VolumeMissing,
                    Problem = $"'{root}' is not mounted, so whether the session still exists cannot be known",
                }
                : new SessionIndexEntry
                {
                    Key = key,
                    EntryFile = file,
                    Pointer = pointer,
                    Session = session,
                    State = SessionIndexEntryState.DirectoryMissing,
                    Problem = "the directory it names no longer exists",
                };
        }

        if (depth is SessionIndexDepth.Guard)
        {
            return await AtTheGuardAsync(file, key, pointer, session).ConfigureAwait(false);
        }

        // 43 b, 2026-10-11: whether the record is there, and nothing else, for the page.
        if (depth is SessionIndexDepth.Presence)
        {
            return File.Exists(session.DataFile)
                ? new SessionIndexEntry
                {
                    Key = key,
                    EntryFile = file,
                    Pointer = pointer,
                    Session = session,
                    State = SessionIndexEntryState.Session,
                }
                : await AbsentAsync(file, key, pointer, session).ConfigureAwait(false);
        }

        try
        {
            var record = await SessionLock.ReadRecordAsync(session).ConfigureAwait(false);

            return record is null
                ? await AbsentAsync(file, key, pointer, session).ConfigureAwait(false)
                : new SessionIndexEntry
                {
                    Key = key,
                    EntryFile = file,
                    Pointer = pointer,
                    Session = session,
                    State = SessionIndexEntryState.Session,
                    Record = record,
                };
        }
        catch (Exception failure) when (failure is SessionRecordException or IOException or UnauthorizedAccessException)
        {
            // There IS a browserai.data and it cannot be acted on. That is a session
            // in trouble, and the pointer is the only thing that can lead anyone
            // to it -- see the note on Sweep().
            return new SessionIndexEntry
            {
                Key = key,
                EntryFile = file,
                Pointer = pointer,
                Session = session,
                State = SessionIndexEntryState.LockUnreadable,
                Problem = failure.Message,
            };
        }
    }

    /// <summary>
    /// What an absent <c>browserai.data</c> means, which is two different things and
    /// only one of them is safe to act on.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>This is the ungated reader that ACTED on an absence, and it is the
    /// only one in the product that reached a destructive act.</b> Added
    /// 2026-08-19, from
    /// [the adversarial review](../../../internals/reviews/2026-08-18-adversarial-locking.md).
    /// <c>SessionLock.ReadRecordAsync</c> takes no gate -- it cannot, because the whole
    /// point of the index is to describe sessions nobody is holding -- so it can
    /// land in the instant in which the guard's <b>name is unbound</b>
    /// while another process is acquiring the directory
    /// ([hazard index](../../../internals/HAZARDS.md#hazard-index): a rename over a file
    /// with an open handle is refused, the writer retries, and the name is free
    /// between the pending delete completing and the next attempt landing).
    /// Read as <c>NotASession</c> that is <b>removable</b>, so a sweep dropped
    /// the index entry of a live session that was doing nothing worse than
    /// setting its own purpose.
    /// </para>
    /// <para>
    /// <b>The temp file is the discriminator, and it is a positive signal and
    /// not a timing guess.</b> A durable write creates
    /// <see cref="SessionLayout.NewLockFilePattern"/> in the same directory
    /// <i>before</i> it renames anything and deletes it only after the rename
    /// has landed, so for the whole of the window in which the name can be
    /// unbound the temp file is on disk. Present means a rewrite is in flight
    /// and the entry is kept; absent means the directory really has no record,
    /// which is a personal browser profile or a destroyed session and is
    /// re-assertable.
    /// </para>
    /// <para>
    /// <b>It cannot be wrong in the dangerous direction, and it can be wrong in
    /// the safe one.</b> A temp file left behind by a process that died mid-write
    /// keeps an entry that could have been dropped -- a stale line in an
    /// inventory, which the next sweep removes once the litter sweep has taken
    /// the temp file. There is no reading in which a live session's entry is
    /// dropped while its own writer is still holding the file.
    /// </para>
    /// </remarks>
    /// <param name="file">The entry file.</param>
    /// <param name="key">The entry's key.</param>
    /// <param name="pointer">What the entry holds.</param>
    /// <param name="session">The directory it names.</param>
    /// <returns>The entry, in whichever of the two states applies.</returns>
    private static async Task<SessionIndexEntry> AbsentAsync(string file, string key, string pointer, SessionPath session)
    {
        IReadOnlyList<string> inFlight;

        try
        {
            inFlight = await FileSystemThread.RunAsync(() => FileSystemThread.Here.Files(session.FullPath, SessionLayout.NewLockFilePattern)).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // The directory that existed a moment ago cannot be listed now.
            // Keeping the entry is the safe answer to every reason for that.
            return new SessionIndexEntry
            {
                Key = key,
                EntryFile = file,
                Pointer = pointer,
                Session = session,
                State = SessionIndexEntryState.RecordInFlight,
                Problem = $"'{session.FullPath}' has no '{SessionLayout.DataFileName}' and could not be listed to find out why ({failure.Message})",
            };
        }

        return inFlight.Count is 0
            ? new SessionIndexEntry
            {
                Key = key,
                EntryFile = file,
                Pointer = pointer,
                Session = session,
                State = SessionIndexEntryState.NotASession,
                Problem = $"'{session.FullPath}' exists but has no '{SessionLayout.DataFileName}', so it is not a BrowserAI session",
            }
            : new SessionIndexEntry
            {
                Key = key,
                EntryFile = file,
                Pointer = pointer,
                Session = session,
                State = SessionIndexEntryState.RecordInFlight,
                Problem = $"'{session.FullPath}' holds no '{SessionLayout.DataFileName}' at this instant and '{Path.GetFileName(inFlight[0])}' is beside it, so another BrowserAI is inside create-or-take on it right now",
            };
    }

    /// <summary>
    /// What following an entry says when the store may not be opened: the same
    /// removable set, decided by the guard and two file checks.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The removable set is bit-identical to the record-bearing reader's, and
    /// that is the property this method exists to keep.</b> Every state a sweep
    /// acts on -- <see cref="SessionIndexEntryState.DirectoryMissing"/>,
    /// <see cref="SessionIndexEntryState.NotASession"/>,
    /// <see cref="SessionIndexEntryState.Unusable"/> -- is settled above this line
    /// or by <see cref="AbsentAsync"/>, and none of them ever needed the record. What
    /// the record decided was the difference between two states a sweep
    /// <i>keeps</i>: <see cref="SessionIndexEntryState.Session"/> and
    /// <see cref="SessionIndexEntryState.LockUnreadable"/>. A directory whose
    /// <c>browserai.data</c> exists but will not parse therefore reads as
    /// <c>Session</c> here and not <c>LockUnreadable</c> -- <b>said plainly
    /// and not glossed</b>, because it is the one visible difference, and it
    /// moves nothing: both are kept, and this walk's only consumer is the sweep.
    /// </para>
    /// <para>
    /// <b>The probe is the positive signal and the file check is the
    /// fallback.</b> A held <c>browserai.lock</c> is a directory somebody is
    /// driving <i>right now</i> -- one <c>CreateFile</c>, no directory walk, no
    /// database -- and it settles the question without a stat that could race an
    /// acquisition. Everything else falls through to the two file checks, which
    /// are the same two the record-bearing reader makes before it opens anything.
    /// </para>
    /// <para>
    /// <b>The legacy record is checked here and not inherited.</b>
    /// <c>SessionLock.ReadRecordAsync</c> refuses a directory carrying the old
    /// <c>browserai.json</c> before it opens anything, and that refusal is what
    /// made such a directory <c>LockUnreadable</c> and therefore <b>kept</b>.
    /// Skipping it would leave a legacy session with no <c>browserai.data</c>
    /// reading as <see cref="SessionIndexEntryState.NotASession"/> -- which is
    /// <i>removable</i>, and would be this method silently widening the set it
    /// was written to preserve.
    /// </para>
    /// </remarks>
    /// <param name="file">The entry file.</param>
    /// <param name="key">The entry's key.</param>
    /// <param name="pointer">What the entry holds.</param>
    /// <param name="session">The directory it names.</param>
    /// <returns>The entry, with no record and no store opened.</returns>
    private static async Task<SessionIndexEntry> AtTheGuardAsync(string file, string key, string pointer, SessionPath session)
    {
        if (SessionLock.ProbeLiveness(session).State is SessionLiveness.Held)
        {
            return new SessionIndexEntry
            {
                Key = key,
                EntryFile = file,
                Pointer = pointer,
                Session = session,
                State = SessionIndexEntryState.Session,
            };
        }

        if (SessionLayout.OldFormatRefusal(session) is { } notThisFormat)
        {
            return new SessionIndexEntry
            {
                Key = key,
                EntryFile = file,
                Pointer = pointer,
                Session = session,
                State = SessionIndexEntryState.LockUnreadable,
                Problem = notThisFormat,
            };
        }

        return File.Exists(session.DataFile)
            ? new SessionIndexEntry
            {
                Key = key,
                EntryFile = file,
                Pointer = pointer,
                Session = session,
                State = SessionIndexEntryState.Session,
            }
            : await AbsentAsync(file, key, pointer, session).ConfigureAwait(false);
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
            // Only ever this store's own rename temps, and only ones far too old
            // to belong to a writer that is still running. A file this product
            // did not write is never deleted by anything here.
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

    private static async Task ReplaceAsync(string temp, string entry)
    {
        var clock = Stopwatch.StartNew();
        var delay = SessionTimes.IndexMoveRetryFirstDelayMilliseconds;

        while (true)
        {
            try
            {
                // MoveFileEx with MOVEFILE_REPLACE_EXISTING. A concurrent reader
                // sees the old entry or the new one and never a torn one, which
                // is the whole reason the write is not made in place.
                await FileSystemThread.MoveFileAsync(temp, entry, overwrite: true).ConfigureAwait(false);
                return;
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // Both types deliberately: a rename over a file somebody has open
                // is refused ERROR_ACCESS_DENIED, which surfaces as
                // UnauthorizedAccessException and is NOT an IOException.
                if (clock.Elapsed >= MoveBudget)
                {
                    // If something else already put the entry there, the job is
                    // done -- the content is a pure function of the name, so
                    // whoever won wrote what we were about to write.
                    if (File.Exists(entry))
                    {
                        return;
                    }

                    throw;
                }

                await Task.Delay(delay).ConfigureAwait(false);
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

/// <summary>What following one entry found.</summary>
internal enum SessionIndexEntryState
{
    /// <summary>The directory exists and holds a <c>browserai.data</c> this build can read.</summary>
    Session,

    /// <summary>
    /// The directory exists and holds a <c>browserai.data</c> that cannot be acted on.
    /// <b>Kept</b>: it is a session in trouble, and nothing else can lead anyone to it.
    /// </summary>
    LockUnreadable,

    /// <summary>
    /// The directory exists and has no <c>browserai.data</c>. Not ours -- a personal
    /// browser profile reaches this state, and nothing acts on it.
    /// </summary>
    NotASession,

    /// <summary>
    /// The directory exists, has no <c>browserai.data</c> <b>at this instant</b>,
    /// and carries a <c>browserai.lock.new-...</c> beside the gap -- so another
    /// BrowserAI is inside create-or-take on it right now. <b>Kept</b>: a session
    /// being acquired is the opposite of a session that never was.
    /// ⚠️ <i>Corrected 2026-08-26 (previously "has no <c>browserai.json</c> ... and
    /// carries a <c>browserai.json.new-...</c> beside the gap -- so another BrowserAI
    /// is replacing the record right now").</i> Nothing replaces a record any more;
    /// the store is appended to in place. What is left is the <b>one</b> rename a
    /// session ever performs, of its own guard, at acquisition.
    /// </summary>
    RecordInFlight,

    /// <summary>The directory is gone, on a volume that is present.</summary>
    DirectoryMissing,

    /// <summary>
    /// The volume itself is not mounted, so whether the session still exists is
    /// unknown. <b>Kept</b>: unknown is not destroyed.
    /// </summary>
    VolumeMissing,

    /// <summary>The entry does not name a path that can be followed at all.</summary>
    Unusable,

    /// <summary>The entry file could not be read. <b>Kept</b>: unreadable now is not wrong.</summary>
    EntryUnreadable,
}

/// <summary>
/// How far following an entry is allowed to go: whether the session's own store
/// may be opened.
/// </summary>
/// <remarks>
/// <b>It exists because opening a store is observable from outside the process
/// that does it.</b> A read-only open against a write-ahead-logged database
/// builds the wal-index beside it, so following an entry leaves a
/// <c>browserai.data-shm</c> and a <c>browserai.data-wal</c> in a directory the
/// walk only asked to look at. That is affordable for a caller who asked about
/// those sessions -- <c>browserai_list</c>, the sibling-sessions read -- and it is not
/// affordable for the sweep, which runs on every process start, over every
/// session on the machine, and needs nothing the record carries.
/// </remarks>
internal enum SessionIndexDepth
{
    /// <summary>
    /// Open each session's store and carry its record. What a reporting caller
    /// asked for.
    /// </summary>
    Record,

    /// <summary>
    /// Stop at the guard. No store is opened, no record is carried, and the set
    /// of entries a sweep may remove is unchanged.
    /// </summary>
    Guard,

    /// <summary>
    /// Ask only whether the record file is there: no store is opened and no lock is
    /// probed. What the page's list of session folders asks, added 2026-10-11 (43 b);
    /// the sweep never walks at this depth, so it decides nothing.
    /// </summary>
    Presence,
}

/// <summary>One line of the inventory, and what following it found.</summary>
internal sealed record SessionIndexEntry
{
    /// <summary>The entry's file name -- the SHA-256 of the canonical path, as hex.</summary>
    public required string Key { get; init; }

    /// <summary>The entry file's own absolute path.</summary>
    public required string EntryFile { get; init; }

    /// <summary>The text the entry holds, trimmed. Empty when it could not be read.</summary>
    public required string Pointer { get; init; }

    /// <summary>The canonicalised directory, when the pointer resolved to one.</summary>
    public SessionPath? Session { get; init; }

    /// <summary>What following it found.</summary>
    public required SessionIndexEntryState State { get; init; }

    /// <summary>
    /// The session's own record, when there is one. <see langword="null"/> in
    /// every other state -- including <see cref="SessionIndexEntryState.LockUnreadable"/>,
    /// where a lock file exists and could not be parsed.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>And <see langword="null"/> on a <see cref="SessionIndexEntryState.Session"/>
    /// followed at <see cref="SessionIndexDepth.Guard"/> -- 2026-08-26.</b> A walk
    /// that may not open a store cannot carry a record, so <c>Session</c> no
    /// longer implies one. The only caller that walks at that depth is
    /// <see cref="SessionIndex.SweepAsync"/>, which reads no record; every reporting
    /// caller walks at <see cref="SessionIndexDepth.Record"/> and still gets one.
    /// </remarks>
    public SessionRecord? Record { get; init; }

    /// <summary>Why this is not a readable session, when it is not.</summary>
    public string? Problem { get; init; }

    /// <summary>
    /// Whether a sweep removes this entry.
    /// </summary>
    /// <remarks>
    /// Removal is only ever safe when re-asserting the entry is possible, which
    /// is exactly the three states below: a directory that is gone, one that was
    /// never a session, and a pointer that leads nowhere. Every other state
    /// names a directory that exists and cannot restore its own entry.
    /// <para>
    /// ⚠️ <b><see cref="SessionIndexEntryState.RecordInFlight"/> is deliberately
    /// not in the list, and separating it out of
    /// <see cref="SessionIndexEntryState.NotASession"/> is what made the list
    /// safe.</b> An absent <c>browserai.json</c> was one state, so the instant in
    /// which a live session's record is being renamed into place read as *never
    /// was a session* and the entry was dropped. See <c>SessionIndex.Absent</c>
    /// for the discriminator and why it cannot fail dangerously.
    /// </para>
    /// </remarks>
    public bool IsRemovable => State
        is SessionIndexEntryState.DirectoryMissing
        or SessionIndexEntryState.NotASession
        or SessionIndexEntryState.Unusable;
}

/// <summary>What one sweep of the index did.</summary>
internal sealed record SessionIndexSweep
{
    /// <summary>How many entries were followed.</summary>
    public required int Followed { get; init; }

    /// <summary>The entries that were removed, with the reason on each.</summary>
    public required IReadOnlyList<SessionIndexEntry> Removed { get; init; }

    /// <summary>The entries that stayed.</summary>
    public required IReadOnlyList<SessionIndexEntry> Kept { get; init; }

    /// <summary>How many abandoned rename temps were cleared.</summary>
    public int LitterRemoved { get; init; }
}

/// <summary>Source-generated log messages for the session index.</summary>
/// <remarks>
/// Event ids start at 20 so that a reader of the process log can tell an index
/// record from <see cref="SessionLog"/>'s, which occupy 1-8 in the same
/// namespace.
/// </remarks>
internal static partial class SessionIndexLog
{
    /// <summary>An entry could not be written. Never fatal.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="entry">The entry file that could not be written.</param>
    /// <param name="directory">The session directory it would have named.</param>
    /// <param name="failure">Why.</param>
    [LoggerMessage(
        EventId = 20,
        Level = LogLevel.Warning,
        Message = "Could not write the session index entry {Entry} for {Directory}. The session is unaffected; it will be listed again after the next init or resume of that directory.")]
    public static partial void CouldNotRecord(ILogger logger, string entry, string directory, Exception failure);

    /// <summary>A sweep removed an entry that could not be followed to a session.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="key">The entry's key.</param>
    /// <param name="pointer">What it pointed at.</param>
    /// <param name="state">What following it found.</param>
    /// <param name="problem">Why it could not be followed to a session.</param>
    [LoggerMessage(
        EventId = 21,
        Level = LogLevel.Information,
        Message = "Session index entry {Key} pointing at '{Pointer}' was removed ({State}): {Problem}. Nothing outside the index was touched.")]
    public static partial void Removed(ILogger logger, string key, string pointer, SessionIndexEntryState state, string? problem);
}
