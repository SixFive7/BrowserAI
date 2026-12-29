// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using BrowserAI.Hosting;
using BrowserAI.Storage;
using static BrowserAI.Sessions.SessionAnswers;
using static BrowserAI.Sessions.SessionStanding;

namespace BrowserAI.Sessions;

/// <summary>How <c>browserai_catch_up</c> writes a session's log, its folder and its history.</summary>
/// <remarks>
/// Text and lengths only. What fits on the first page can then be checked without a session that
/// somebody holds, or a record on a disk.
/// </remarks>
internal static class CatchUpText
{
    /// <summary>
    /// How long page 1 of <c>browserai_catch_up</c> may be, in characters, for a client to hand it
    /// to its model whole.
    /// </summary>
    /// <remarks>
    /// Codex cuts a tool result from 12,000 characters on, some thirty of its own included, and
    /// takes out the middle, where page 1 names the files with credentials. Claude Code hands over
    /// up to 50,000. See internals/facts/ai-apps.md.
    /// </remarks>
    internal const int PageOneLength = 11_900;

    /// <summary>
    /// How much of <see cref="PageOneLength"/> the entries of the log take, in characters, the texts
    /// of failures aside.
    /// </summary>
    /// <remarks>
    /// Room for twenty-five to thirty entries with a reason of one short sentence. The rest is for
    /// what the session is and what its folder holds, which is a line for each of thirteen kinds of
    /// files when it has them all.
    /// </remarks>
    internal const int LogOnPageOne = 4_500;

    /// <summary>
    /// The longest text that says how an entry ended, in characters: that no answer was recorded,
    /// or a failure after hours.
    /// </summary>
    private const int OutcomeAtItsLongest = 28;

    /// <summary>
    /// The longest note that counts what is left out of a text, in characters.
    /// </summary>
    private const int LeftOutAtItsLongest = 70;

    /// <summary>
    /// The least room, in characters, that page 1 gives the texts of failures before what is in the
    /// folder is shortened for them.
    /// </summary>
    private const int FailuresOnPageOne = 1_000;

    /// <summary>What stands before the text of a call that was held back. The longest such label.</summary>
    private const string HeldBackWith = "      it was held back with: ";

    /// <summary>
    /// How many log entries a page of <c>browserai_catch_up</c> carries. Page 1 holds fewer, as
    /// many as <see cref="LogOnPageOne"/> has room for.
    /// </summary>
    /// <remarks>
    /// Nothing is left out: every entry is on some page. They are counted from the oldest, so that
    /// an entry keeps its page while the log grows. Counted from the newest, every boundary would
    /// move at every call.
    /// </remarks>
    internal const int PageSize = 100;

    /// <summary>
    /// How many folders, and how many file endings, a line about one kind of file names before it
    /// counts the rest.
    /// </summary>
    /// <remarks>
    /// BrowserAI's tools write one kind into one folder, so a second and a third are folders a call
    /// named.
    /// </remarks>
    internal const int FoldersNamedPerKind = 3;

    /// <summary>
    /// How many folders that a call or a page named get a line of their own in the breakdown,
    /// before the rest is counted.
    /// </summary>
    /// <remarks>
    /// Ten lines of some 70 characters are a small part of the 12,000 that Codex hands its model of
    /// one result. BrowserAI's own folders are always named.
    /// </remarks>
    internal const int FoldersInTheBreakdown = 10;

    /// <summary>
    /// How many characters an answer spends on naming saved logins before it counts the rest: some
    /// twenty names of the length <c>browser_storage_state</c> gives.
    /// </summary>
    internal const int SavedLoginNamesLength = 1_000;

    /// <summary>How much room the parts of page 1 beside the log have.</summary>
    /// <param name="Folders">
    /// How many folders that a call or a page named get a line in the breakdown.
    /// </param>
    /// <param name="FoldersPerKind">
    /// How many folders, and how many endings, a line about one kind of file names.
    /// </param>
    /// <param name="Name">How long a name may be.</param>
    /// <param name="Logins">How many characters the names of saved logins take together.</param>
    /// <param name="Text">How long a quoted text may be.</param>
    /// <param name="Statements">How many values of one field of the record are printed.</param>
    private sealed record PageRoom(int Folders, int FoldersPerKind, int Name, int Logins, int Text, int Statements)
    {
        /// <summary>What stands where something was shortened.</summary>
        public const string Marker = "[...]";

        /// <summary>The room every part has as long as the page fits.</summary>
        public static PageRoom Widest { get; } = new(FoldersInTheBreakdown, FoldersNamedPerKind, int.MaxValue, SavedLoginNamesLength, int.MaxValue, int.MaxValue);

        /// <summary>The rooms that are tried one after the other until the page fits.</summary>
        public static IReadOnlyList<PageRoom> FromTheWidest { get; } =
        [
            Widest,
            new(FoldersInTheBreakdown, FoldersNamedPerKind, Name: 60, SavedLoginNamesLength, Text: 300, Statements: 6),
            new(Folders: 3, FoldersPerKind: 1, Name: 40, Logins: 100, Text: 120, Statements: 3),
        ];

        /// <summary>
        /// A path or a name, with its middle taken out when it is too long: its start says where it
        /// is and its end what it is.
        /// </summary>
        /// <remarks>
        /// A page can choose the name of a file it lets the browser download, so what does not show in one is written
        /// out.
        /// </remarks>
        public string Shown(string name)
        {
            var shown = RecordText.Escape(name);

            return shown.Length <= Name ? shown : $"{shown[..Whole(shown, Name / 3)]}{Marker}{shown[Whole(shown, shown.Length - (Name - (Name / 3) - Marker.Length))..]}";
        }

        /// <summary>A text, ended early when it is too long.</summary>
        public string Cut(string text) => text.Length <= Text ? text : $"{text[..Whole(text, Text)]} {Marker}";

        /// <summary>
        /// A place to cut at that is not inside a surrogate pair: <c>at</c>, or the one before it.
        /// </summary>
        internal static int Whole(string text, int at) => at > 0 && at < text.Length && char.IsLowSurrogate(text[at]) ? at - 1 : at;
    }

    /// <summary>
    /// How many of a session's first entries fit in <see cref="LogOnPageOne"/>, and one at least.
    /// </summary>
    /// <remarks>
    /// Only what never changes in an entry is counted, or an answer that comes in later would move
    /// where page 2 starts. So the text of a failure is not, and shares what is left of the page.
    /// </remarks>
    public static int FitsOnPageOne(IReadOnlyList<SessionLogRow> first)
    {
        var used = 0;

        for (var index = 0; index < first.Count; index++)
        {
            used += LengthOf(index + 1, first[index]);

            if (used > LogOnPageOne)
            {
                return Math.Max(1, index);
            }
        }

        return first.Count;
    }

    /// <summary>
    /// What an entry takes of a page, in characters, without the text of a failure and with how it
    /// ended at its longest.
    /// </summary>
    private static int LengthOf(long number, SessionLogRow row)
    {
        var alone = new StringBuilder();

        Render(alone, number, row with { Outcome = SessionStore.Successful, SettledAt = null, Failure = null });

        return alone.Length + OutcomeAtItsLongest;
    }

    /// <summary>What the text of a failure takes of a page, in characters.</summary>
    private static int LengthOfItsFailure(SessionLogRow row)
    {
        var alone = new StringBuilder();

        AppendTheFailure(alone, row, int.MaxValue);

        return alone.Length;
    }

    /// <summary>
    /// How long each failure's text may be so that all of them take no more than <c>room</c>: a
    /// short one is whole, and the long ones get an equal part of what the short ones leave.
    /// </summary>
    private static Dictionary<long, int> Shares(IReadOnlyList<SessionLogRow> rows, int room)
    {
        var shares = new Dictionary<long, int>();
        var failed = rows.Where(static row => row.Failure is { Length: > 0 }).OrderBy(LengthOfItsFailure).ToList();

        for (var index = 0; index < failed.Count; index++)
        {
            var whole = LengthOfItsFailure(failed[index]);
            var share = Math.Max(0, room) / (failed.Count - index);

            shares[failed[index].Id] = whole <= share ? int.MaxValue : Math.Max(0, share - HeldBackWith.Length - LeftOutAtItsLongest);
            room -= Math.Min(whole, share);
        }

        return shares;
    }

    /// <summary>Page 1 whole, within <see cref="PageOneLength"/>.</summary>
    /// <remarks>
    /// When it is too long it is written again with less room: fewer folders by name, and long
    /// names and texts shortened. What is left out is counted where it would have stood. The texts of
    /// failures get what the rest leaves, and only when that is little is the rest shortened too.
    /// </remarks>
    /// <param name="log">The log's half of the page, for a number of characters its failures may take.</param>
    /// <param name="session">What was read of the session beside its log.</param>
    public static string PageOne(Func<int, string> log, SessionAtOneMoment session)
    {
        var record = session.Record;
        var page = string.Empty;

        foreach (var room in PageRoom.FromTheWidest)
        {
            var rest = new StringBuilder();

            WhatIsHereNowInto(rest, session.Location, session.Contents, session.Output, session.Now, session.Destroy, room);
            _ = rest.Append(HowItGotHere(record, room));

            var head = new StringBuilder()
                .Append("Session: ").Append(session.Location.FullPath).Append('\n')
                .Append("  browser: ").Append(record.Browser).Append('\n')
                .Append("  created: ").Append(Stamp(record.Created)).Append("   (").Append(Age(session.Now - record.Created)).Append(" ago)\n")
                .Append("  last touched: ").Append(Stamp(record.LastUsed)).Append("   (").Append(Age(session.Now - record.LastUsed)).Append(" ago)\n")
                .Append("  ").Append(session.InUse).Append('\n')
                .Append("  ").Append(SessionErrors.Recorded(record.Purpose)).Append('\n');

            if (session.LastClose is { } close)
            {
                _ = head.Append("  ").Append(session.IsHeld ? "last recorded close" : "last close").Append(": ").Append(room.Cut(CloseReasons.Of(close))).Append('\n');
            }

            if (session.Destroy is DestroyStands.CutOff && record.DestroyBegun is { } begun)
            {
                _ = head.Append("  NOTE: ").Append(ADestroyHasNotFinished(begun, room)).Append('\n');
            }

            // On page 1 only, because it is about the server and not about the page.
            if (record.BrowserAiVersion is { Length: > 0 } stamped
                && !string.Equals(stamped, BuildVersion.Current, StringComparison.Ordinal))
            {
                _ = head.Append("  NOTE: ").Append(ServedByADifferentVersion(stamped)).Append('\n');
            }

            if (room != PageRoom.Widest)
            {
                _ = head.Append("  ").Append(PageRoom.Marker).Append(" stands where a long name or text was shortened, so that this page is not cut on its way to you.\n");
            }

            page = $"{head}{log(int.MaxValue)}{rest}";

            if (page.Length <= PageOneLength)
            {
                return page;
            }

            // What is left beside everything else, when the failures alone made it too long.
            var left = PageOneLength - head.Length - rest.Length - log(0).Length;

            page = $"{head}{log(Math.Max(0, left))}{rest}";

            if (left >= FailuresOnPageOne && page.Length <= PageOneLength)
            {
                return page;
            }
        }

        return WholeLinesWithin(page);
    }

    /// <summary>
    /// A page as far as <see cref="PageOneLength"/> goes, with a last line that counts what is left
    /// out. The least important parts stand last.
    /// </summary>
    private static string WholeLinesWithin(string page)
    {
        if (page.Length <= PageOneLength)
        {
            return page;
        }

        const string Left = " more line(s) about this session did not fit on this page and are left out here.\n";

        var lines = page.TrimEnd('\n').Split('\n');
        var kept = new StringBuilder();
        var shown = 0;

        // Room for the last line and the digits of its count.
        while (shown < lines.Length && kept.Length + lines[shown].Length + 1 <= PageOneLength - Left.Length - PageRoom.Marker.Length - 10)
        {
            _ = kept.Append(lines[shown]).Append('\n');
            shown++;
        }

        return kept.Append("  ").Append(PageRoom.Marker).Append(' ').Append((lines.Length - shown).ToString(CultureInfo.InvariantCulture)).Append(Left).ToString();
    }

    /// <summary>
    /// The log half of a page: which page it is, its entries, and the call that fetches the next.
    /// </summary>
    public static string TheLog(SessionPath location, IReadOnlyList<SessionLogRow> rows, int page, long pages, long skip, long total, int forFailures)
    {
        var text = new StringBuilder();

        // What changes from one moment to the next is on page 1 only. The folder and the guard are
        // read anew at each call, so two pages that repeated them could disagree. The log only
        // grows at its end, so an append changes the last page and no other.
        _ = text.Append('\n')
            .Append("WHAT WAS DONE HERE -- the session's own log, oldest first. This is what BrowserAI did; it says nothing about what a page wrote to disk.\n")
            .Append("  page ").Append(page.ToString(CultureInfo.InvariantCulture))
            .Append(" of ").Append(pages.ToString(CultureInfo.InvariantCulture))
            .Append(", entries ").Append((total is 0 ? 0 : skip + 1).ToString(CultureInfo.InvariantCulture))
            .Append('-').Append((skip + rows.Count).ToString(CultureInfo.InvariantCulture))
            .Append(" of ").Append(total.ToString(CultureInfo.InvariantCulture)).Append('\n');

        // Said once, above the rows, so that nobody takes a look for work of the chat that had the
        // session.
        if (rows.Any(IsALook))
        {
            _ = text.Append("  LOOKED AT marks somebody reading this session with ").Append(SessionToolSurface.CatchUp)
                .Append(": no work was done in it, and what it is for did not change.\n");
        }

        // Said once too: behind every such entry it would make a page of them several times as
        // long.
        if (rows.Any(HasNoAnswer))
        {
            _ = text.Append("  'no answer was recorded' says that the call is still running, or that it hung, or that the browser server or BrowserAI ended before it answered.\n");
        }

        if (rows.Count is 0)
        {
            _ = text.Append("  (nothing: this session's record carries no entries at all, which means no browser call was ever forwarded through it)\n");
        }
        else
        {
            var number = skip;
            var shares = Shares(rows, forFailures);

            foreach (var row in rows)
            {
                number++;

                // An entry that is longer by itself than page 1 has room for stands there alone,
                // with its reason cut and what is missing counted.
                var forTheReason = page is 1 && LengthOf(number, row) > LogOnPageOne
                    ? LogOnPageOne - LengthOf(number, row with { Why = string.Empty }) - LeftOutAtItsLongest
                    : int.MaxValue;

                Render(text, number, row, forTheReason, shares.GetValueOrDefault(row.Id, int.MaxValue));
            }
        }

        if (page < pages)
        {
            _ = text.Append("  → ").Append(pages - page).Append(" more page(s). The next is ")
                .Append(SessionToolSurface.CatchUp).Append("(session='").Append(location.FullPath)
                .Append("', ").Append(SessionToolSurface.PageParameter).Append('=').Append(page + 1)
                .Append(", ").Append(SessionToolSurface.WhyParameter).Append("='...'). Page numbers count from the OLDEST entry, so a page you have already read never changes when the session goes on working.\n");
        }
        else if (pages > 1)
        {
            _ = text.Append("  → this is the last page; it is the only one that can change while the session is live.\n");
        }

        return text.ToString();
    }

    /// <summary>Renders one log row into the answer.</summary>
    /// <remarks>
    /// A row that nothing settled says that no answer was recorded. The call can still be running,
    /// or it hung, or its process ended, and nothing here can tell which. Only a failure's text is
    /// stored and printed; a successful answer went to its caller and is not kept.
    /// </remarks>
    /// <param name="text">Where it goes.</param>
    /// <param name="number">Its position in the whole log, counted from the oldest.</param>
    /// <param name="row">The row.</param>
    /// <param name="forTheReason">How long the reason may be.</param>
    /// <param name="forTheFailure">How long the text of a failure may be.</param>
    private static void Render(StringBuilder text, long number, SessionLogRow row, int forTheReason = int.MaxValue, int forTheFailure = int.MaxValue)
    {
        _ = text.Append("  ").Append(number.ToString(CultureInfo.InvariantCulture)).Append(". ")
            .Append(Stamp(row.At)).Append("  ").Append(IsALook(row) ? "LOOKED AT" : row.Tool);

        _ = row.Outcome switch
        {
            // BrowserAI 2.0.0 recorded a look at a session it held as an ordinary call, without who
            // looked.
            _ when IsALook(row) => row.Look is { } look ? text.Append(' ').Append(look.Describe()) : text.Append("; who looked was not recorded"),
            SessionStore.Successful => text.Append("   ✓").Append(Took(row)),
            SessionStore.Failed => text.Append("   ✗ FAILED").Append(Took(row)),

            SessionStore.HeldBack => text.Append("   HELD BACK").Append(Took(row)),
            _ => text.Append("   -- no answer was recorded"),
        };

        _ = text.Append('\n');

        Indented(text, "      why: ", row.Why, forTheReason);
        AppendTheFailure(text, row, forTheFailure);
    }

    /// <summary>The text of a call that failed or was held back, when there is one.</summary>
    private static void AppendTheFailure(StringBuilder text, SessionLogRow row, int most)
    {
        if (row.Failure is { Length: > 0 } failure)
        {
            Indented(text, row.Outcome is SessionStore.HeldBack ? HeldBackWith : "      it failed with: ", failure, most);
        }
    }

    /// <summary>
    /// Whether a row is somebody reading the session back, and not work done in it.
    /// </summary>
    private static bool IsALook(SessionLogRow row) => string.Equals(row.Tool, SessionToolSurface.CatchUp, StringComparison.Ordinal);

    /// <summary>Whether a row is a call that nothing settled.</summary>
    private static bool HasNoAnswer(SessionLogRow row) =>
        !IsALook(row) && row.Outcome is not (SessionStore.Successful or SessionStore.Failed or SessionStore.HeldBack);

    /// <summary>How long a settled call took, as a clause, or nothing.</summary>
    private static string Took(SessionLogRow row) =>
        row.SettledAt is { } settled
            ? $" after {Math.Max(0, (settled - row.At).TotalSeconds).ToString("F2", CultureInfo.InvariantCulture)}s"
            : string.Empty;

    /// <summary>
    /// Writes free text under a label, with every line after the first indented to match.
    /// </summary>
    /// <remarks>
    /// A reason may have more than one line, and an unindented second line would read as an entry
    /// of its own.
    /// </remarks>
    /// <param name="text">Where it goes.</param>
    /// <param name="label">The label, which sets the indent.</param>
    /// <param name="value">The text.</param>
    /// <param name="most">
    /// How long it may be, each line's indent included. What is left out is counted behind it.
    /// </param>
    private static void Indented(StringBuilder text, string label, string value, int most)
    {
        var indent = new string(' ', label.Length);
        var first = true;
        var used = 0;

        for (var at = 0; at < value.Length; at++)
        {
            used += value[at] is '\n' ? label.Length + 1 : 1;

            if (used > most)
            {
                var kept = PageRoom.Whole(value, at);

                value = $"{value[..kept]} {PageRoom.Marker} {(value.Length - kept).ToString(CultureInfo.InvariantCulture)} more characters, which '{SessionLayout.DataFileName}' holds";
                break;
            }
        }

        foreach (var line in value.Split('\n'))
        {
            _ = text.Append(first ? label : indent).Append(line).Append('\n');
            first = false;
        }
    }

    /// <summary>What is in the folder, from a walk that was already made.</summary>
    private static void WhatIsHereNowInto(StringBuilder text, SessionPath location, SessionContents contents, string output, DateTimeOffset now, DestroyStands destroy, PageRoom room)
    {
        _ = text.Append('\n').Append("WHAT IS HERE NOW -- the directory, walked just now. This is what is true; it does not know why any of it exists.\n");

        // A destroy can come between the page of the log and this walk, because nothing keeps them
        // apart.
        if (contents.Failure is not null && !Directory.Exists(location.FullPath))
        {
            _ = text.Append("  the directory is gone: the session was removed while this call was reading it. What is above is what its record said just before, and nothing of the session is on disk any more.\n");

            return;
        }

        if (contents.Failure is { } failure)
        {
            _ = text.Append("  ⚠️ the directory could not be read (").Append(failure)
                .Append("), so this half of the answer is UNKNOWN, not empty. Do not read it as 'nothing here'.\n");

            return;
        }

        _ = text
            .Append("  total: ").Append(Sizes.Describe(contents.Bytes)).Append(" in ")
            .Append(contents.Files.ToString(CultureInfo.InvariantCulture)).Append(" file(s)")
            .Append(contents.IsPartial ? ", without what is in the folders that Windows does not let BrowserAI list" : string.Empty).Append('\n')
            .Append("  ").Append(output).Append('\n');

        if (contents.LastWritten is { } written)
        {
            _ = text.Append("  last file written: ").Append(Stamp(written.ToLocalTime()))
                .Append("   (").Append(Age(now - written)).Append(" ago -- a browser writes into the profile continuously while a page is open, so this moves when the record does not)\n");
        }

        AppendBreakdown(text, contents.Kinds, room);

        // A profile is named even without a cookie store: it holds history, the cache, the sites'
        // storage and the tabs to restore. And nothing is concluded from a missing cookie store
        // that a destroy can have deleted, or that lies in a folder nobody could look into.
        var signedIn = destroy switch
        {
            DestroyStands.UnderWay => $"which does not say that nothing signed in (a {SessionToolSurface.Destroy} call is deleting the session right now)",
            DestroyStands.CutOff => $"which does not say that nothing signed in (the {SessionToolSurface.Destroy} that has not finished can have deleted it)",
            _ when contents.IsPartial => "which does not say that nothing signed in (Windows does not let BrowserAI list every folder of the session)",
            _ => "so nothing has signed in through this session yet",
        };

        _ = text.Append((contents.Profile, contents.CookieStore) switch
        {
            ({ } profile, { } store) => $"  ⚠️ CREDENTIALS: '{profile.RelativePath}' is the browser profile ({Sizes.Describe(profile.Bytes)}). It holds the cookie store at '{store}', so this session may be signed in to something, whether or not any cookie tool appears above -- cookies arrive from navigation -- and the sites' stored data, the history of the pages visited, the cache of what they served, and the tabs that were open with what was typed into their fields, passwords left out. {SessionToolSurface.Destroy} is what removes it.\n",
            ({ } profile, null) => $"  ⚠️ SENSITIVE: '{profile.RelativePath}' is the browser profile ({Sizes.Describe(profile.Bytes)}). It has no cookie store, {signedIn}, and it can still hold the sites' stored data, the history of the pages visited, the cache of what they served, and the tabs that were open with what was typed into their fields, passwords left out. {SessionToolSurface.Destroy} is what removes it.\n",
            _ => $"  no cookie store in the profile, {signedIn}.\n",
        });

        // One line for each kind, with how many there are and where. See Sensitive.
        foreach (var group in contents.Sensitive)
        {
            _ = text.Append("  ").Append(Sensitive(group, room)).Append('\n');
        }
    }

    /// <summary>What is in each folder of a session, the largest first.</summary>
    /// <remarks>
    /// BrowserAI's own folders each get a line, and so do the first
    /// <see cref="FoldersInTheBreakdown"/> that a call or a page named, or fewer where the page has
    /// no room. One line counts the others. It is bounded because a session can have hundreds of
    /// folders, and a client that cuts the answer would cut the lines about credentials after them.
    /// </remarks>
    private static void AppendBreakdown(StringBuilder text, IReadOnlyList<ArtifactKind> kinds, PageRoom room)
    {
        var named = 0;
        var more = 0;
        var files = 0;
        long bytes = 0;

        foreach (var kind in kinds)
        {
            if (kind.Chosen && ++named > room.Folders)
            {
                more++;
                files += kind.Files;
                bytes += kind.Bytes;
                continue;
            }

            _ = text.Append("  ").Append(kind with { Name = room.Shown(kind.Name) }).Append('\n');
        }

        if (more is not 0)
        {
            _ = text
                .Append("  ").Append(more.ToString(CultureInfo.InvariantCulture)).Append(more is 1 ? " more folder: " : " more folders: ")
                .Append(files.ToString(CultureInfo.InvariantCulture)).Append(" file(s), ").Append(Sizes.Describe(bytes)).Append('\n');
        }
    }

    /// <summary>
    /// The line about all files of one sensitive kind: how many there are, where, and what can be
    /// in them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It names the folder and not the files, because a session holds hundreds of page snapshots
    /// whose names say nothing more. A saved login is named, because it looks like any other
    /// <c>.json</c> file and is told by its contents alone.
    /// </para>
    /// <para>
    /// PLAINTEXT CREDENTIALS is for a kind that holds what the session typed or sent, such as a
    /// password, a cookie or an authorisation header. SENSITIVE is for one that holds what a page
    /// showed, logged or served, which carries a credential only where a page put one there. What
    /// each kind holds is in internals/facts/playwright-files.md.
    /// </para>
    /// <para>
    /// A file under a name that a call or a page chose is SENSITIVE, because its name cannot say
    /// which kind it is.
    /// </para>
    /// </remarks>
    private static string Sensitive(SensitiveFiles group, PageRoom room)
    {
        var size = Sizes.Describe(group.Bytes);

        // The record is one thing, however many files SQLite keeps it in.
        if (group.Kind is SensitiveKind.Record)
        {
            var record = group.Files.FirstOrDefault(file => string.Equals(file.RelativePath, SessionLayout.DataFileName, StringComparison.OrdinalIgnoreCase))
                ?? group.Files[0];
            var journal = group.Files.Count > 1 ? ", with its journal" : string.Empty;

            return $"⚠️ SENSITIVE: '{record.RelativePath}' is this session's record ({size}{journal}). "
                + "It holds every call's 'why', the session's purposes and the text of every failure, which can quote a page, in clear text. "
                + $"{SessionToolSurface.Destroy} is what removes it.";
        }

        // The folder is named whole: its files are the browser's, under names nobody chose, and
        // deleting one that the browser has open would fail, so the line does not ask for that.
        if (group.Kind is SensitiveKind.Temporary)
        {
            return $"⚠️ SENSITIVE: '{group.Files[0].RelativePath}' is the temporary folder of this session's browser ({size}). "
                + "It holds the browser's temporary files, images included. "
                + $"Treat it as a secret; {SessionToolSurface.Destroy} removes it with the session.";
        }

        var one = group.Files.Count is 1;

        // Every kind's words, singular and plural, in one place.
        var (label, what, whats, holds, hold) = group.Kind switch
        {
            SensitiveKind.HttpArchive => (
                "PLAINTEXT CREDENTIALS",
                "HTTP Archive",
                "HTTP Archives",
                "It holds every request and response with its headers, so every bearer token and session cookie that crossed the wire, in clear text.",
                "They hold every request and response with its headers, so every bearer token and session cookie that crossed the wire, in clear text."),
            SensitiveKind.SavedLogin => (
                "PLAINTEXT CREDENTIALS",
                "saved login written by browser_storage_state",
                "saved logins written by browser_storage_state",
                "It holds the cookies and site storage needed to sign in as this session, in clear text.",
                "They hold the cookies and site storage needed to sign in as this session, in clear text."),
            SensitiveKind.Trace => (
                "PLAINTEXT CREDENTIALS",
                "Playwright trace",
                "Playwright traces",
                "It holds every action with the text it typed, passwords included, what the pages showed and logged, every request with its headers, cookies included, and what the pages served, in clear text.",
                "They hold every action with the text it typed, passwords included, what the pages showed and logged, every request with its headers, cookies included, and what the pages served, in clear text."),
            SensitiveKind.Transcript => (
                "PLAINTEXT CREDENTIALS",
                "transcript",
                "transcripts",
                "It holds every call's arguments, so text typed into the page, passwords included, in clear text.",
                "They hold every call's arguments, so text typed into the page, passwords included, in clear text."),
            SensitiveKind.NetworkCapture => (
                "PLAINTEXT CREDENTIALS",
                "request or response saved by browser_network_request",
                "requests and responses saved by browser_network_request",
                "It can hold headers or a body as they crossed the wire, so cookies, tokens and what the server sent back, in clear text.",
                "They can hold headers or bodies as they crossed the wire, so cookies, tokens and what the server sent back, in clear text."),
            SensitiveKind.Log => (
                "SENSITIVE",
                "log a browser tool wrote",
                "logs the browser tools wrote",
                "It can hold what the pages wrote to their console, or the addresses they requested, with any token in them, in clear text.",
                "They can hold what the pages wrote to their console, or the addresses they requested, with any token in them, in clear text."),
            SensitiveKind.PageSnapshot => (
                "PLAINTEXT CREDENTIALS",
                "page snapshot",
                "page snapshots",
                "It can hold the text of the page and what was typed into its fields, passwords included, in clear text.",
                "They can hold the text of the pages and what was typed into their fields, passwords included, in clear text."),
            SensitiveKind.Image => (
                "SENSITIVE",
                "image",
                "images",
                "It is a screenshot, or a picture a page served, and shows whatever was on the page.",
                "They are screenshots, or pictures a page served, and show whatever was on the pages."),
            SensitiveKind.Pdf => (
                "SENSITIVE",
                "PDF",
                "PDFs",
                "It is a page saved as one, or one a page served, and holds the page as printed.",
                "They are pages saved as PDFs, or PDFs a page served, and hold the pages as printed."),
            SensitiveKind.Video => (
                "SENSITIVE",
                "video the browser recorded",
                "videos the browser recorded",
                "It shows everything the pages showed while it recorded.",
                "They show everything the pages showed while they recorded."),
            SensitiveKind.OtherOutput => (
                "SENSITIVE",
                "file under a name a call or a page chose",
                "files under names a call or a page chose",
                "It is a download, or a tool's answer saved with 'filename', and can hold whatever the page served or the tool returned; a saved request holds its headers, cookies and tokens included, in clear text.",
                "They are downloads, or tools' answers saved with 'filename', and can hold whatever the pages served or the tools returned; a saved request holds its headers, cookies and tokens included, in clear text."),
            SensitiveKind.Download => (
                "SENSITIVE",
                "file the browser downloaded",
                "files the browser downloaded",
                "It can hold whatever the page served.",
                "They can hold whatever the pages served."),
            _ => throw new System.Diagnostics.UnreachableException($"No words for {group.Kind}."),
        };

        // What a trace and a transcript are made of has names of upstream's own, so those two say
        // the pattern. Every other file is told by its folder and its ending, and a saved login by
        // nothing but its contents, so it is named.
        var where = group.Kind switch
        {
            SensitiveKind.SavedLogin => $" ({Endings(group.Files, room)}, {size}): {Named(group.Files, room)}",
            SensitiveKind.Trace => $" ({size} with all that belongs to {(one ? "it" : "them")}) {InFolders(group.Files, file => FolderOf(file.RelativePath), room)}, named '{PatternOfTraces(group.Files)}'",
            SensitiveKind.Transcript => $" ({Endings(group.Files, room)}, {size}) {InFolders(group.Files, file => FolderOf(FolderOf(file.RelativePath)), room)}, named '{Path.Combine("session-*", "session.md")}'",
            _ => $" ({Endings(group.Files, room)}, {size}) {InFolders(group.Files, file => FolderOf(file.RelativePath), room)}",
        };

        // A trace's folder goes whole, because the network log and the saved pages beside it belong
        // to it.
        var ending = group.Kind is SensitiveKind.Trace && group.Files.All(file => !string.Equals(FolderOf(file.RelativePath), SessionLayout.OutputFolderName, StringComparison.OrdinalIgnoreCase))
            ? $"Treat {(one ? "it as a secret" : "them as secrets")} and delete the whole folder when you are done."
            : one
                ? "Treat it as a secret and delete it when you are done."
                : "Treat them as secrets and delete them when you are done.";

        return $"⚠️ {label}: {group.Files.Count.ToString(CultureInfo.InvariantCulture)} {(one ? what : whats)}{where}. {(one ? holds : hold)} {ending}";
    }

    /// <summary>The saved logins by path, until their names fill the room there is.</summary>
    /// <param name="files">The files.</param>
    /// <param name="room">How much room their names have.</param>
    /// <returns>For example "'a'", "'a' and 'b'", or the first of them and "and 12 more".</returns>
    private static string Named(IReadOnlyList<SessionFile> files, PageRoom room)
    {
        var quoted = new List<string>();
        var length = 0;

        foreach (var file in files)
        {
            var name = $"'{room.Shown(file.RelativePath)}'";

            // The comma and the space after it are part of what a name costs.
            length += name.Length + 2;

            if (quoted.Count > 0 && length > room.Logins)
            {
                break;
            }

            quoted.Add(name);
        }

        return Listed(quoted, files.Count - quoted.Count, "more");
    }

    /// <summary>
    /// The folders that the files of one kind are in, the fullest first, each with its count when
    /// there is more than one.
    /// </summary>
    /// <param name="files">The files.</param>
    /// <param name="folderOf">The folder a file is counted under.</param>
    /// <param name="room">How many of them there is room for.</param>
    /// <returns>
    /// For example "in the folder 'output'", or "in the folders 'output' (200), 'output\shots' (12)
    /// and 2 more folders (9)".
    /// </returns>
    private static string InFolders(IReadOnlyList<SessionFile> files, Func<SessionFile, string> folderOf, PageRoom room)
    {
        var folders = files
            .CountBy(folderOf, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(folder => folder.Value)
            .ThenBy(folder => folder.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (folders.Count is 1)
        {
            return $"in the folder '{room.Shown(folders[0].Key)}'";
        }

        var named = folders.Take(room.FoldersPerKind).ToList();
        var rest = files.Count - named.Sum(folder => folder.Value);
        var more = folders.Count - named.Count;

        return "in the folders " + Listed(
            [.. named.Select(folder => $"'{room.Shown(folder.Key)}' ({folder.Value.ToString(CultureInfo.InvariantCulture)})")],
            more,
            $"{(more is 1 ? "more folder" : "more folders")} ({rest.ToString(CultureInfo.InvariantCulture)})");
    }

    /// <summary>The endings that the files of one kind have, the commonest first.</summary>
    /// <param name="files">The files.</param>
    /// <param name="room">How many of them there is room for.</param>
    /// <returns>
    /// For example ".yml", ".json and .txt", "no ending", or the first three "and 2 more endings".
    /// </returns>
    private static string Endings(IReadOnlyList<SessionFile> files, PageRoom room)
    {
        var endings = files
            .CountBy(file => Path.GetExtension(file.RelativePath) is { Length: > 1 } ending ? ending : "no ending", StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(ending => ending.Value)
            .ThenBy(ending => ending.Key, StringComparer.OrdinalIgnoreCase)
            .Select(ending => room.Shown(ending.Key))
            .ToList();
        var more = endings.Count - room.FoldersPerKind;

        return Listed([.. endings.Take(room.FoldersPerKind)], Math.Max(0, more), more is 1 ? "more ending" : "more endings");
    }

    /// <summary>
    /// The name pattern of a session's traces: upstream's own <c>trace-*</c> where every one has
    /// it, and the ending alone where a call chose a name.
    /// </summary>
    private static string PatternOfTraces(IReadOnlyList<SessionFile> traces)
    {
        var ending = Path.GetExtension(traces[0].RelativePath);

        return traces.All(trace => Path.GetFileName(trace.RelativePath).StartsWith("trace-", StringComparison.OrdinalIgnoreCase))
            ? $"trace-*{ending}"
            : $"*{ending}";
    }

    /// <summary>The folder that a path is in, both relative to the session.</summary>
    private static string FolderOf(string path) => Path.GetDirectoryName(path) ?? string.Empty;

    /// <summary>A few things in a sentence, and how many more there are.</summary>
    /// <param name="named">The ones that are named.</param>
    /// <param name="more">How many are not.</param>
    /// <param name="mores">What those are called.</param>
    /// <returns>For example "a and b", "a, b and c", or "a, b, c and 4 more".</returns>
    private static string Listed(IReadOnlyList<string> named, int more, string mores)
    {
        var all = more > 0 ? (IReadOnlyList<string>)[.. named, $"{more.ToString(CultureInfo.InvariantCulture)} {mores}"] : named;

        return all.Count is 1 ? all[0] : $"{string.Join(", ", all.Take(all.Count - 1))} and {all[^1]}";
    }

    /// <summary>
    /// The line that says how much a session wrote to <c>output\</c> and who removes it.
    /// </summary>
    /// <remarks>
    /// BrowserAI deletes no artifact by itself, not on a schedule, not at a size and not when a
    /// session closes. A caller gets the number and decides.
    /// </remarks>
    public static async Task<string> OutputSizeAsync(SessionPath location)
    {
        var output = Path.Combine(location.FullPath, SessionLayout.OutputFolderName);
        var (bytes, files) = await SessionLayout.SizeAndFilesAsync(output).ConfigureAwait(false);

        return OutputLine(bytes, files);
    }

    /// <summary>
    /// What an answer about a session says of a destroy that began and has not finished.
    /// </summary>
    public static string ADestroyHasNotFinished(Statement<string> begun) => ADestroyHasNotFinished(begun, PageRoom.Widest);

    private static string ADestroyHasNotFinished(Statement<string> begun, PageRoom room) =>
        $"A {SessionToolSurface.Destroy} of this session began at {SessionErrors.When(begun.At)}, which gave the reason \"{room.Cut(begun.Value.Replace('\n', ' '))}\", and it has not finished. "
        + "What it had deleted is gone, which can include the browser profile with its logins, the downloads and the output. "
        + $"If the session was meant to go, call {SessionToolSurface.Destroy} on it again.";

    /// <summary>
    /// How this session got here: every field of its record that has been more than one thing, the
    /// oldest statement first.
    /// </summary>
    /// <remarks>
    /// A resumed copy is not refused, because nothing in the record is overwritten: the
    /// <c>directory</c> field has the original's path beside the new one, each with its time, so
    /// the answer can tell the caller. An ordinary session has one statement for each field and
    /// prints nothing here.
    /// </remarks>
    /// <param name="record">The record, as read.</param>
    /// <returns>The block, or an empty string when nothing has changed.</returns>
    public static string HowItGotHere(SessionRecord record) => HowItGotHere(record, PageRoom.Widest);

    /// <inheritdoc cref="HowItGotHere(SessionRecord)"/>
    /// <param name="record">The record, as read.</param>
    /// <param name="room">
    /// How many statements of a field there is room for. Those between the first and the last ones
    /// are counted.
    /// </param>
    private static string HowItGotHere(SessionRecord record, PageRoom room)
    {
        var fields = new List<string>();

        line(fields, room, RecordFields.Directory, record.DirectoryHistory, static value => $"'{RecordText.Escape(value)}'");
        line(fields, room, RecordFields.Browser, record.BrowserHistory, static value => value);
        line(fields, room, RecordFields.Purpose, record.PurposeHistory, RecordText.OneLine);
        line(fields, room, RecordFields.BrowserAiVersion, record.BrowserAiVersionHistory, static value => value);
        line(
            fields,
            room,
            RecordFields.Holder,
            record.HolderHistory,
            static holder => $"PID {holder.ProcessId.ToString(CultureInfo.InvariantCulture)}");

        return fields.Count is 0
            ? string.Empty
            : "  how this session got here -- every field of browserai.data is an ordered list of timestamped statements, and these are the ones that have been more than one thing:\n"
                + string.Join(string.Empty, fields);

        static void line<T>(List<string> into, PageRoom room, string name, IReadOnlyList<Statement<T>> statements, Func<T, string> render)
        {
            if (statements.Count < 2)
            {
                return;
            }

            var shown = statements.Select(statement => $"{Stamp(statement.At)} {room.Cut(render(statement.Value))}").ToList();
            var between = shown.Count - room.Statements;

            // The first says where it began and the last where it stands.
            if (between > 0)
            {
                shown = [shown[0], $"({between.ToString(CultureInfo.InvariantCulture)} more)", .. shown.Skip(between + 1)];
            }

            into.Add($"    {name}: {string.Join(" → ", shown)}\n");
        }
    }
}
