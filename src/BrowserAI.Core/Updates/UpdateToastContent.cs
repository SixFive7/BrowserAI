// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Security;
using System.Text;

namespace BrowserAI.Updates;

/// <summary>What a click on an update toast asks for.</summary>
internal enum ToastAction
{
    /// <summary>Nothing BrowserAI knows.</summary>
    None,

    /// <summary>Open the dashboard's update page: <i>Install now</i>, or a click on the ready toast itself.</summary>
    UpdatePage,

    /// <summary><i>Wait for inactivity</i>: the toast closes and the update installs by itself once BrowserAI is idle.</summary>
    Wait,

    /// <summary>Open the dashboard's changelog page.</summary>
    Changelog,

    /// <summary><i>Dismiss</i>: the toast closes and nothing else happens.</summary>
    Dismiss,

    /// <summary>
    /// Open the dashboard's status page, which says how to reinstall a broken install:
    /// the broken install's toast and its button (10 b, 2026-10-10).
    /// </summary>
    StatusPage,
}

/// <summary>One click on an update toast, read back from the arguments it carried.</summary>
/// <param name="Action">What it asks for.</param>
/// <param name="Version">The version the toast named, or <see langword="null"/>.</param>
internal sealed record ToastClick(ToastAction Action, string? Version);

/// <summary>One toast to show.</summary>
/// <param name="Xml">Its content.</param>
/// <param name="Data">The first values of its bound fields, or <see langword="null"/> when it binds none.</param>
/// <param name="SuppressPopup">Whether it goes to the Notification Centre without a banner.</param>
/// <param name="ExpiresOnReboot">Whether Windows removes it at the next restart.</param>
internal sealed record ToastRequest(string Xml, IReadOnlyDictionary<string, string>? Data, bool SuppressPopup, bool ExpiresOnReboot);

/// <summary>Where the ready toast's progress bar stands, carried from one second to the next.</summary>
/// <param name="Ends">The countdown's end the bar was last measured against, or <see langword="null"/>.</param>
/// <param name="Length">How long that countdown had left when the bar started on it.</param>
internal readonly record struct CountdownTrack(DateTimeOffset? Ends, TimeSpan Length);

/// <summary>
/// The update toasts' words and data, as pure functions of what holds the update.
/// </summary>
/// <remarks>
/// <para>
/// <b>Four toasts, decided 2026-10-08 by the maintainer (T):</b> ready, installing,
/// installed and failed. <b>Every one is a reminder</b>, his words verbatim:
/// <i>"Make sure the toasts have no timeout."</i> A reminder stays on screen until
/// the person acts, and the stricter of Microsoft's two pages ignores the scenario
/// unless a button activates in the background, so every button here does.
/// </para>
/// <para>
/// <b>The countdown lives in the progress element's four bound fields</b>, the one
/// form measured on 2026-10-08 to update in place: 60 updates of 60 succeeded,
/// each changing only the progress line, with no new banner and no sound
/// ([kb](../../../kb/windows/notifications.md#a-toast-that-counts-down-in-place-stays-until-acted-on-and-is-replaced----read-and-measured-2026-10-08)). The holders are its title, which changes
/// as agents go idle and browsers close. <b>No plain text line is bound</b>,
/// because that form was not measured: the reconnect line is written when the
/// toast is raised and does not change after.
/// </para>
/// <para>
/// ⚠️ <b>Each toast has a tag of its own, and raising one removes the others
/// first.</b> Measured 2026-10-08: a replacement under the same tag and group is
/// always in place in the Notification Centre, and on screen the old banner goes at
/// once while the new one popped up in only 4 of 6 replacements, with no pattern by
/// order or content. A toast under a tag not yet shown is a first show, and a first
/// show popped up in every run.
/// </para>
/// <para>
/// ⚠️ <b>And the design itself was measured the same night, and kept by 2.1 a:
/// the maintainer's words of 2026-10-10, verbatim, "1.1-2.3 I accept all your
/// recommendations."</b> <i>Corrected that day
/// (previously "That removing one tag and showing another pops up every time is the
/// reading, not a measurement.").</i> Raised as this class composes the toasts and
/// <see cref="UpdateToasts"/> raises them, a removal followed by a show under a tag
/// of its own put a banner on screen 85 times of 86 while the old banner was still
/// showing, and 2 of 2 with none showing; a first show managed 111 of 112, so that
/// is as good as Windows gets. A replacement under one tag managed 58 of 77, and the
/// quiet raise again after <i>Wait for inactivity</i> 0 of 8, as meant. No event
/// reports the one miss, so nothing here retries
/// (<c>kb/windows/notifications.md</c>, <c>docs/evidence/2026-10-08-toast-popup</c>).
/// </para>
/// </remarks>
internal static class UpdateToastContent
{
    /// <summary>The group every update toast carries.</summary>
    public const string Group = "update";

    /// <summary>The ready toast's tag.</summary>
    public const string ReadyTag = "ready";

    /// <summary>The installing toast's tag.</summary>
    public const string InstallingTag = "installing";

    /// <summary>The installed toast's tag.</summary>
    public const string InstalledTag = "installed";

    /// <summary>The failed toast's tag.</summary>
    public const string FailedTag = "failed";

    /// <summary>Every update toast's tag, so raising one can remove the others.</summary>
    public static IReadOnlyList<string> Tags { get; } = [ReadyTag, InstallingTag, InstalledTag, FailedTag];

    /// <summary>The bound field the holders are in: the progress element's title.</summary>
    public const string HoldersField = "progressTitle";

    /// <summary>
    /// The most characters the holders line may take and still show whole in the
    /// banner, which <c>UpdateToastContentTests</c> holds every realistic count to.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Measured 2026-10-08 on the maintainer's screen</b>: in the 362 px banner
    /// the line <i>In use by 3 agents, 2 hidden browsers and 1 visible window</i>
    /// showed its first 54 characters whole and was cut inside the 55th, at about
    /// 331 px of text (<c>kb/numbers.md</c>, and
    /// <c>kb/windows/notifications.md</c> for the measurement).
    /// </para>
    /// <para>
    /// <b>A count of characters stands in for a width</b>, and it holds only for
    /// text like the line it was measured on: digits, lower-case words, commas and
    /// spaces, which is all a holders line is. Fifty-four capital Ws would not fit.
    /// </para>
    /// </remarks>
    public const int HoldersLineCharacters = 54;

    /// <summary>The bound field the bar's fill is in.</summary>
    public const string ValueField = "progressValue";

    /// <summary>The bound field beside the bar: when it installs.</summary>
    public const string WhenField = "progressValueString";

    /// <summary>The bound field under the bar: the countdown.</summary>
    public const string StatusField = "progressStatus";

    private const string ActionKey = "action";
    private const string VersionKey = "version";

    /// <summary>The ready toast.</summary>
    /// <param name="version">The version that waits.</param>
    /// <param name="holds">What holds it when the toast is raised, which the reconnect line is written from.</param>
    /// <param name="installed">The version installed now, which an older one is said to be older than.</param>
    /// <returns>Its XML.</returns>
    public static string Ready(string version, UpdateHoldSnapshot holds, string installed)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(holds);
        ArgumentNullException.ThrowIfNull(installed);

        // Q308 a, the maintainer's words of 2026-10-03 verbatim: "Q308 a". Automatic
        // rollback stays, and an older version says so. ⚠️ On the second line since
        // 2026-10-10, after that day's on-screen check (previously in the title, "BrowserAI {version},
        // older than {installed}, is ready to install", where the banner put a line end
        // inside the installed version at its hyphen): every version starts its line or
        // follows a short clause that is always the same, so no line can end inside one.
        var texts = new List<string> { $"BrowserAI {version} is ready to install", holds.Older ? OlderThan(installed) : InstallsWhenIdle };

        if (Reconnects(holds, ReconnectLines) is { } reconnects)
        {
            texts.Add(reconnects);
        }

        return Toast(
            Arguments(ToastAction.UpdatePage, version),
            texts,
            $"<progress title=\"{{{HoldersField}}}\" value=\"{{{ValueField}}}\" valueStringOverride=\"{{{WhenField}}}\" status=\"{{{StatusField}}}\"/>",
            ("Install now", Arguments(ToastAction.UpdatePage, version, "install-now")),
            ("Wait for inactivity", Arguments(ToastAction.Wait, version)));
    }

    /// <summary>The installing toast.</summary>
    /// <param name="version">The version being installed.</param>
    /// <returns>Its XML.</returns>
    public static string Installing(string version)
    {
        ArgumentNullException.ThrowIfNull(version);

        return Toast(
            Arguments(ToastAction.Dismiss, null),
            [$"Installing BrowserAI {version} now", "BrowserAI starts again by itself when it is done."],
            null,
            ("Dismiss", Arguments(ToastAction.Dismiss, null)));
    }

    /// <summary>The installed toast.</summary>
    /// <param name="version">The version now installed.</param>
    /// <returns>Its XML.</returns>
    public static string Installed(string version) => Installed(version, null);

    /// <summary>The installed toast, with the reconnect line for what the ended relays need.</summary>
    /// <remarks>
    /// <b>52 b, the maintainer's answer of 2026-10-11, in his words verbatim: <i>"52 b"</i></b>:
    /// the toast says what a Claude Code terminal or a Codex conversation needs once the update
    /// has ended its relay, in the ready toast's own sentence (H1-T a), counted and never named,
    /// because the background hands over one word per relay and no conversation's name. A relay
    /// whose client starts BrowserAI again by itself adds nothing, so with only Claude Code in VS
    /// Code connected there is no line. It is the toast's one line under its title, so it may
    /// take the four the banner gives its description.
    /// </remarks>
    /// <param name="version">The version now installed.</param>
    /// <param name="ended">What each relay the update ended needed, or <see langword="null"/> when nothing was recorded.</param>
    /// <returns>Its XML.</returns>
    public static string Installed(string version, IReadOnlyList<RelayReconnect>? ended)
    {
        ArgumentNullException.ThrowIfNull(version);

        var texts = new List<string> { $"BrowserAI {version} is installed" };

        if (ended is { Count: > 0 } && Reconnects(EndedRelays(ended), InstalledReconnectLines) is { } reconnects)
        {
            texts.Add(reconnects);
        }

        return Toast(
            Arguments(ToastAction.Changelog, version),
            texts,
            null,
            ("Changelog", Arguments(ToastAction.Changelog, version)),
            ("Dismiss", Arguments(ToastAction.Dismiss, null)));
    }

    /// <summary>How many lines of the banner the installed toast's reconnect line may take: four, the whole description.</summary>
    /// <remarks>
    /// <b>Microsoft's four, read 2026-10-10</b>, as <see cref="ReconnectLines"/> reads them: the
    /// installed toast has no second line before it, so it keeps all four.
    /// </remarks>
    public const int InstalledReconnectLines = 4;

    /// <summary>What the ended relays needed, as the relays of a snapshot the reconnect line reads.</summary>
    /// <param name="ended">One need per relay.</param>
    /// <returns>The snapshot, with no session and no name in it.</returns>
    private static UpdateHoldSnapshot EndedRelays(IReadOnlyList<RelayReconnect> ended) =>
        new(DateTimeOffset.MinValue, UpdateHoldState.None, null, [], [], [.. ended.Select(need => new HoldingRelay(string.Empty, null, DateTimeOffset.MinValue, CallInFlight: false, need))]);

    /// <summary>The failed toast.</summary>
    /// <remarks>
    /// <b>The third line names the two folders the logs are in</b>, since #60 of the texts
    /// review of 2026-10-10. <i>What happened is in Velopack's log,
    /// %LocalAppData%\velopack\velopack_BrowserAI.app.log, and in BrowserAI's log in
    /// %LocalAppData%\BrowserAI\logs.</i>, whose path to Velopack's log is wider than a
    /// line by itself, counts four lines below the second line's one where the banner has
    /// four in all, as <c>UpdateToastContentTests</c> counts them, breaking at spaces only.
    /// On screen on 2026-10-08 the same line with a shorter file name took three.
    /// </remarks>
    /// <param name="version">The version that did not install.</param>
    /// <param name="running">The version still installed, which raises it.</param>
    /// <param name="velopackLog">Where Velopack's log is; the toast names the folder it is in.</param>
    /// <param name="browserAiLog">Where BrowserAI's log is.</param>
    /// <returns>Its XML.</returns>
    public static string Failed(string version, string running, string velopackLog, string browserAiLog)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(running);
        ArgumentNullException.ThrowIfNull(velopackLog);
        ArgumentNullException.ThrowIfNull(browserAiLog);

        return Toast(
            Arguments(ToastAction.Dismiss, null),
            [
                $"The update to {version} failed",
                $"BrowserAI {running} is still installed.",
                $"Velopack's log is in {FolderOf(velopackLog)}, and BrowserAI's in {browserAiLog}.",
            ],
            null,
            ("Dismiss", Arguments(ToastAction.Dismiss, null)));
    }

    /// <summary>How many names one part of the reconnect line spells out before it counts the rest: two.</summary>
    /// <remarks>
    /// <b>Chosen 2026-10-10, and weighed against no measurement</b>: a banner shows a few
    /// lines of a toast's text and no more, and two titles cut to a tab's width already
    /// make a long line, so the rest of a kind are counted.
    /// </remarks>
    public const int NamesSpelledOut = 2;

    /// <summary>How many lines of the banner the reconnect line may take: three.</summary>
    /// <remarks>
    /// <b>Microsoft's four less one, read 2026-10-10</b>: the banner gives a toast's
    /// second and third lines four
    /// lines between them, in Microsoft's words <i>"up to 4 lines (combined) for the two
    /// additional description elements"</i>, read that day in <i>App notification
    /// content</i> on Microsoft Learn, and the failed toast showed all four on the
    /// maintainer's screen on 2026-10-08. The ready toast's second line takes one of them
    /// (<c>kb/windows/notifications.md</c>), an older version's second line as well
    /// (<see cref="OlderThan"/>), which <c>UpdateToastContentTests</c> measures.
    /// </remarks>
    public const int ReconnectLines = 3;

    /// <summary>The command the reconnect line tells a Claude Code terminal's person to type.</summary>
    public const string McpCommand = "/mcp";

    /// <summary>The ready toast's second line, for a version that is not older than the one installed.</summary>
    public const string InstallsWhenIdle = "It installs by itself once BrowserAI has been idle.";

    /// <summary>The ready toast's second line for a version older than the one installed, Q308 a.</summary>
    /// <remarks>
    /// <b>The installed version follows a clause that is always the same and short</b>, so it
    /// starts at the same place on the first line and no line can end inside it, since the
    /// on-screen check of 2026-10-10. <b>It takes one line</b>, as the line it stands in
    /// for does, so the reconnect line keeps its three; that the update installs by itself
    /// once nothing uses it is the countdown's own line under the bar.
    /// </remarks>
    /// <param name="installed">The version installed now.</param>
    /// <returns>The line.</returns>
    internal static string OlderThan(string installed) => $"It is older than {installed}.";

    /// <summary>How many characters a line of the reconnect line is counted to hold when names are weighed: 50.</summary>
    /// <remarks>
    /// <para>
    /// <b>Chosen 2026-10-10 against the banner measured on 2026-10-08</b>: the longest
    /// line of a toast's description the banner showed whole held 52 characters, <i>After
    /// the update: 1 Claude Code terminal needs /mcp,</i>, and a line of a path held 49.
    /// Names are spelled out while the line, broken into lines of this many characters
    /// where the banner breaks one, takes at most <see cref="ReconnectLines"/> and puts no
    /// line end inside a quoted name; otherwise
    /// each kind names one, and otherwise none, so a crowded update is counted and not cut.
    /// </para>
    /// <para>
    /// <b>A count of characters stands in for a width only for text like a title</b>, so
    /// <c>UpdateToastContentTests</c> measures every line this lets through, at every
    /// count and with names of every kind, against the width the banner wraps at, and
    /// looks for a line end inside every command, version and quoted name. <i>Added
    /// 2026-10-10 by addition, after that day's on-screen check</i>: the banner breaks a line
    /// after a slash or a hyphen that a letter follows as well as at a space, so this
    /// does too, which it did not until then (<see cref="LineStartsAt"/>).
    /// </para>
    /// </remarks>
    public const int DescriptionLineCharacters = 50;

    /// <summary>The reconnects the update will cost, as one sentence, or <see langword="null"/> when it costs none.</summary>
    /// <remarks>
    /// <para>
    /// <b>Every relay counts, holding the update or not</b>: each one ends when the
    /// update installs (H1), and the person is told before it does which clients will
    /// not come back by themselves (H1-T a, 2026-10-08).
    /// </para>
    /// <para>
    /// <b>Each one is named the way the person sees it</b>, added 2026-10-10 by the
    /// maintainer's 1.2 a: a title as its VS Code tab cuts it, in quotes, or BrowserAI's
    /// own words for a conversation it could not name, such as <i>Codex in BrowserAI</i>.
    /// The first <see cref="NamesSpelledOut"/> of each kind are spelled out and the rest
    /// counted, and a client BrowserAI names nothing of is counted as before.
    /// </para>
    /// <para>
    /// <b>And the line shows whole in the banner</b>, since #47 of the texts review of
    /// 2026-10-10: names are spelled out while the line fits the lines it is given, at
    /// <see cref="DescriptionLineCharacters"/> a line, and counted when it would not.
    /// Counted, a Codex conversation needs <i>a new one</i> and an unplaced client <i>a
    /// reconnect</i>.
    /// </para>
    /// <para>
    /// ⚠️ <b>No line ends inside the command or a quoted name, since 2026-10-10</b>, when
    /// that day's on-screen check found the banner putting <i>need /</i> on one line and
    /// <i>mcp, BrowserAI, Reconnect</i> on the next, and broke a title in two. <b>The
    /// command comes first</b>, <i>After the update: run /mcp, BrowserAI, Reconnect in</i>
    /// and then who needs it, so it always starts at the same place on the first line;
    /// <i>corrected that day (previously "After the update: 1 Claude Code terminal needs
    /// /mcp, BrowserAI, Reconnect", where the command followed a count or names of any
    /// length)</i>. A form whose names a line would end inside is passed over for the
    /// next, as a form that takes too many lines is.
    /// </para>
    /// </remarks>
    /// <param name="holds">What holds the update.</param>
    /// <returns>The sentence, at the three lines the ready toast's own second line leaves it.</returns>
    public static string? Reconnects(UpdateHoldSnapshot holds) => Reconnects(holds, ReconnectLines);

    /// <summary>The reconnects the update will cost, in at most so many lines.</summary>
    /// <param name="holds">What holds the update.</param>
    /// <param name="lines">How many lines of the banner the sentence may take.</param>
    /// <returns>The sentence, or <see langword="null"/> when the update costs no reconnect.</returns>
    internal static string? Reconnects(UpdateHoldSnapshot holds, int lines)
    {
        ArgumentNullException.ThrowIfNull(holds);

        for (var spelled = NamesSpelledOut; spelled > 0; spelled--)
        {
            if (Line(holds, spelled) is { } named && Fits(named.Text, named.Whole, lines))
            {
                return named.Text;
            }
        }

        return Line(holds, 0)?.Text;
    }

    /// <summary>How many lines a text takes, broken into lines of so many characters where the banner breaks one.</summary>
    /// <param name="text">The text.</param>
    /// <param name="characters">How many characters a line holds.</param>
    /// <returns>The lines; a piece longer than a line takes as many as it fills.</returns>
    internal static int LinesAt(string text, int characters) => LineStartsAt(text, characters).Count;

    /// <summary>
    /// Where each line of a text begins, broken into lines of so many characters where the
    /// banner breaks one: at a space, which goes, and after a slash or a hyphen that a
    /// letter follows, which stays at the end of its line.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-10</b>, after that day's on-screen check: until then the line was
    /// counted broken at spaces only, and the banner of that day broke after the slash of
    /// <i>/mcp</i> and after the hyphen of a pre-release version.
    /// </remarks>
    /// <param name="text">The text.</param>
    /// <param name="characters">How many characters a line holds.</param>
    /// <returns>The index in the text each line begins at, the first line's included.</returns>
    internal static List<int> LineStartsAt(string text, int characters)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfLessThan(characters, 1);

        var starts = new List<int>();
        int? line = null;
        var start = 0;

        for (var index = 0; index <= text.Length; index++)
        {
            int end;
            int next;

            if (index == text.Length || text[index] is ' ')
            {
                // The space goes with the break.
                (end, next) = (index, index + 1);
            }
            else if (text[index] is '/' or '-' && index + 1 < text.Length && char.IsLetter(text[index + 1]))
            {
                // The slash or the hyphen stays at the end of its line.
                (end, next) = (index + 1, index + 1);
            }
            else
            {
                continue;
            }

            if (line is not { } current || end - current > characters)
            {
                line = start;
                starts.Add(start);
            }

            // A piece longer than a line takes as many as it fills.
            while (end - line.Value > characters)
            {
                line += characters;
                starts.Add(line.Value);
            }

            start = next;
        }

        return starts;
    }

    /// <summary>Whether a text takes at most so many lines and no line of it ends inside a piece that must stay whole.</summary>
    /// <param name="text">The text.</param>
    /// <param name="whole">What must show on one line: the command and every quoted name.</param>
    /// <param name="lines">How many lines it may take.</param>
    /// <returns>Whether it fits.</returns>
    private static bool Fits(string text, IReadOnlyList<string> whole, int lines)
    {
        var starts = LineStartsAt(text, DescriptionLineCharacters);

        if (starts.Count > lines)
        {
            return false;
        }

        foreach (var piece in whole)
        {
            for (var at = text.IndexOf(piece, StringComparison.Ordinal); at >= 0; at = text.IndexOf(piece, at + piece.Length, StringComparison.Ordinal))
            {
                if (starts.Exists(start => start > at && start < at + piece.Length))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>The reconnect line with at most so many names of each kind spelled out.</summary>
    /// <param name="holds">What holds the update.</param>
    /// <param name="spelledOut">How many names of each kind it spells out; none counts every kind.</param>
    /// <returns>
    /// The sentence and what in it must show on one line, or <see langword="null"/> when
    /// the update costs no reconnect.
    /// </returns>
    private static (string Text, List<string> Whole)? Line(UpdateHoldSnapshot holds, int spelledOut)
    {
        var parts = new List<string>();
        var whole = new List<string>();

        if (Part(holds, RelayReconnect.McpReconnect, spelledOut, whole) is { } terminals)
        {
            // ⚠️ The command first, so it starts at the same place every time (4 a).
            parts.Add($"run {McpCommand}, BrowserAI, Reconnect in {terminals.Who(one: "1 Claude Code terminal", many: "Claude Code terminals")}");
            whole.Add(McpCommand);
        }

        if (Part(holds, RelayReconnect.NewConversation, spelledOut, whole) is { } codex)
        {
            parts.Add($"{codex.Who(one: "1 Codex conversation", many: "Codex conversations")} {(codex.Count is 1 ? "needs" : "need")} {(codex.Named ? "a new conversation" : "a new one")}");
        }

        if (Part(holds, RelayReconnect.Unknown, spelledOut, whole) is { } unknown)
        {
            parts.Add($"{unknown.Who(one: "1 client", many: "clients")} may need a reconnect");
        }

        return parts.Count is 0 ? null : ("After the update: " + string.Join("; ", parts) + ".", whole);
    }

    /// <summary>One kind's relays as the reconnect line names them: the names it spells out and how many there are.</summary>
    /// <param name="holds">What holds the update.</param>
    /// <param name="reconnect">The kind.</param>
    /// <param name="spelledOut">How many names it spells out.</param>
    /// <param name="whole">Where each quoted name it spells out is added, which must show on one line.</param>
    /// <returns>The kind's part, or <see langword="null"/> when no relay is of the kind.</returns>
    private static ReconnectPart? Part(UpdateHoldSnapshot holds, RelayReconnect reconnect, int spelledOut, List<string> whole)
    {
        var relays = holds.Relays.Where(relay => relay.Reconnect == reconnect).ToList();

        if (relays.Count is 0)
        {
            return null;
        }

        var spelled = relays.Where(relay => relay.Label is not null).Select(relay => relay.Label!).Take(spelledOut).ToList();

        whole.AddRange(spelled.Where(name => name.IsTitle).Select(name => name.ShownAsATab()));

        return new ReconnectPart([.. spelled.Select(name => name.ShownAsATab())], relays.Count);
    }

    /// <summary>One kind's part of the reconnect line: the names it spells out, and how many relays the kind has.</summary>
    /// <param name="Spelled">The names spelled out, as the toast shows them.</param>
    /// <param name="Count">How many relays are of the kind.</param>
    private sealed record ReconnectPart(IReadOnlyList<string> Spelled, int Count)
    {
        /// <summary>Whether the part names any of them.</summary>
        public bool Named => Spelled.Count > 0;

        /// <summary>Who the part is about: its names and how many more, or its count.</summary>
        /// <param name="one">What one relay of the kind is called when none is named, with its count.</param>
        /// <param name="many">What several are called, after their count.</param>
        /// <returns>The words.</returns>
        public string Who(string one, string many)
        {
            if (Spelled.Count is 0)
            {
                return Count is 1 ? one : $"{Count} {many}";
            }

            var more = Count - Spelled.Count;

            return more > 0
                ? $"{string.Join(", ", Spelled)} and {more} more"
                : Spelled.Count is 1 ? Spelled[0] : $"{Spelled[0]} and {Spelled[1]}";
        }
    }

    /// <summary>The ready toast's bound fields at one moment.</summary>
    /// <param name="holds">What holds the update.</param>
    /// <param name="now">The moment.</param>
    /// <param name="zone">The time zone the install time is said in.</param>
    /// <param name="track">The bar's state from the last second; the next second's comes back.</param>
    /// <returns>The values, and the bar's state to carry on.</returns>
    public static (IReadOnlyDictionary<string, string> Values, CountdownTrack Track) ReadyData(
        UpdateHoldSnapshot holds,
        DateTimeOffset now,
        TimeZoneInfo zone,
        CountdownTrack track)
    {
        ArgumentNullException.ThrowIfNull(holds);
        ArgumentNullException.ThrowIfNull(zone);

        var reading = holds.WaitAt(now);
        string status;
        string when;
        double value;

        switch (reading)
        {
            case { Wait: UpdateWait.Counting, Ends: { } ends }:
                var left = ends - now;

                // The bar starts again whenever activity moves the end later; an
                // end that moves earlier only jumps the bar forward.
                track = track.Ends is { } previous && ends <= previous && track.Length > TimeSpan.Zero
                    ? new CountdownTrack(ends, track.Length)
                    : new CountdownTrack(ends, left);

                status = $"Installs in {Remaining(left)} if nothing uses it";
                when = "at " + TimeZoneInfo.ConvertTime(ends, zone).ToString("HH:mm", CultureInfo.InvariantCulture);
                value = 1 - (left.TotalMilliseconds / track.Length.TotalMilliseconds);
                break;

            case { Wait: UpdateWait.WindowNeverCloses }:
                (status, when, value) = ("Waits for you to close the window", "no countdown", 0);
                break;

            case { Wait: UpdateWait.SessionNeverCloses or UpdateWait.SessionWithNoBrowserNeverCloses }:
                (status, when, value) = ("Waits for an agent to close its session", "no countdown", 0);
                break;

            case { Wait: UpdateWait.CallRunning }:
                (status, when, value) = ("Waits for a running call to finish", "no countdown", 1);
                break;

            case { Wait: UpdateWait.Closing }:
                (status, when, value) = ("Installs once the last browser has closed", "soon", 1);
                break;

            default:
                (status, when, value) = ("Installs in a moment", "now", 1);
                break;
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [HoldersField] = Holders(holds, now),
            [StatusField] = status,
            [WhenField] = when,
            [ValueField] = Math.Clamp(value, 0, 1).ToString("0.0000", CultureInfo.InvariantCulture),
        };

        return (values, track);
    }

    /// <summary>How long is left, in whole seconds rounded up: <c>9:30</c>, or <c>1:02:03</c> from an hour on.</summary>
    /// <param name="left">What is left.</param>
    /// <returns>The words.</returns>
    public static string Remaining(TimeSpan left)
    {
        var seconds = left <= TimeSpan.Zero ? 0 : (long)Math.Ceiling(left.TotalSeconds);
        var (hours, rest) = Math.DivRem(seconds, 3600);
        var (minutes, secondsLeft) = Math.DivRem(rest, 60);

        return hours > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{hours}:{minutes:00}:{secondsLeft:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{minutes}:{secondsLeft:00}");
    }

    /// <summary>The arguments a click carries back to the activator.</summary>
    /// <param name="action">What it asks for.</param>
    /// <param name="version">The version it names, or <see langword="null"/>.</param>
    /// <returns>The arguments.</returns>
    public static string Arguments(ToastAction action, string? version) => Arguments(action, version, null);

    /// <summary>Reads a click back from the arguments its button or the toast itself carried.</summary>
    /// <param name="arguments">The arguments, as Windows hands them to the activator.</param>
    /// <returns>The click.</returns>
    public static ToastClick Parse(string? arguments)
    {
        string? action = null;
        string? version = null;

        foreach (var pair in (arguments ?? string.Empty).Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);

            if (equals <= 0)
            {
                continue;
            }

            var value = Uri.UnescapeDataString(pair[(equals + 1)..]);

            switch (pair[..equals])
            {
                case ActionKey:
                    action = value;
                    break;

                case VersionKey:
                    version = value;
                    break;

                default:
                    break;
            }
        }

        var read = action switch
        {
            "update-page" or "install-now" => ToastAction.UpdatePage,
            "wait" => ToastAction.Wait,
            "changelog" => ToastAction.Changelog,
            "dismiss" => ToastAction.Dismiss,
            "status-page" => ToastAction.StatusPage,
            _ => ToastAction.None,
        };

        return read is ToastAction.None ? new ToastClick(ToastAction.None, null) : new ToastClick(read, version);
    }

    /// <summary>What uses BrowserAI now, as the progress element's title.</summary>
    /// <remarks>
    /// <b>The counts alone, joined by commas: 2.3 a</b>, the maintainer's answer of
    /// 2026-10-10, verbatim: <i>"1.1-2.3 I accept all your recommendations"</i>, which
    /// took the direction to shorten the wording, <i>"for example '3 agents, 2 hidden
    /// browsers, 1 window'"</i>. The line was
    /// <i>In use by 3 agents, 2 hidden browsers and 1 visible window</i> until that
    /// day, and the 2026-10-08 measurement found it cut in the 362 px banner after
    /// <i>1 visible wi</i>. <see cref="HoldersLineCharacters"/> is what the shorter
    /// line is held to.
    /// </remarks>
    /// <param name="holds">What holds the update.</param>
    /// <param name="now">The moment.</param>
    /// <returns>The words.</returns>
    private static string Holders(UpdateHoldSnapshot holds, DateTimeOffset now)
    {
        var agents = holds.HoldingRelaysAt(now).Count();
        var parts = new List<string>();

        if (agents > 0)
        {
            parts.Add(agents is 1 ? "1 agent" : $"{agents} agents");
        }

        if (holds.HiddenSessions.Count > 0)
        {
            parts.Add(holds.HiddenSessions.Count is 1 ? "1 hidden browser" : $"{holds.HiddenSessions.Count} hidden browsers");
        }

        if (holds.VisibleWindows.Count > 0)
        {
            parts.Add(holds.VisibleWindows.Count is 1 ? "1 window" : $"{holds.VisibleWindows.Count} windows");
        }

        // One with no browser up, which is neither of the two above it (2026-12-28): in the
        // page's words where the line holds them, and in the count alone where it does not.
        if (holds.SessionsWithNoBrowser.Count is > 0 and var idle)
        {
            var counted = idle is 1 ? "1 session" : $"{idle} sessions";
            var whole = counted + " with no browser open";

            parts.Add(string.Join(", ", [.. parts, whole]).Length <= HoldersLineCharacters ? whole : counted);
        }

        return parts.Count is 0 ? "Nothing uses BrowserAI now" : string.Join(", ", parts);
    }

    /// <summary>The arguments a click carries, with the word it is spelled as.</summary>
    /// <param name="action">What it asks for.</param>
    /// <param name="version">The version it names, or <see langword="null"/>.</param>
    /// <param name="spelling">The word, when it is not the action's own.</param>
    /// <returns>The arguments.</returns>
    private static string Arguments(ToastAction action, string? version, string? spelling)
    {
        var word = spelling ?? action switch
        {
            ToastAction.UpdatePage => "update-page",
            ToastAction.Wait => "wait",
            ToastAction.Changelog => "changelog",
            ToastAction.Dismiss => "dismiss",
            ToastAction.StatusPage => "status-page",
            _ => "none",
        };

        return version is null
            ? $"{ActionKey}={word}"
            : $"{ActionKey}={word}&{VersionKey}={Uri.EscapeDataString(version)}";
    }

    /// <summary>One toast's XML: a reminder, its lines, an optional progress element, and its buttons.</summary>
    /// <remarks>
    /// <b>Internal since 2026-10-10</b> (previously private), so the broken install's
    /// toast (<see cref="InstallToastContent"/>) is a reminder of the same shape.
    /// </remarks>
    /// <param name="launch">What a click on the toast itself carries.</param>
    /// <param name="texts">Its top-level lines, the first being its title.</param>
    /// <param name="progress">The progress element, or <see langword="null"/>.</param>
    /// <param name="buttons">Each button's label and arguments.</param>
    /// <returns>The XML.</returns>
    internal static string Toast(string launch, IReadOnlyList<string> texts, string? progress, params (string Label, string Arguments)[] buttons)
    {
        var xml = new StringBuilder();

        _ = xml.Append("<toast scenario=\"reminder\" launch=\"").Append(Escape(launch)).Append("\">")
            .Append("<visual><binding template=\"ToastGeneric\">");

        foreach (var text in texts)
        {
            _ = xml.Append("<text>").Append(Escape(text)).Append("</text>");
        }

        _ = xml.Append(progress).Append("</binding></visual><actions>");

        foreach (var (label, arguments) in buttons)
        {
            _ = xml.Append("<action content=\"").Append(Escape(label))
                .Append("\" arguments=\"").Append(Escape(arguments))
                .Append("\" activationType=\"background\"/>");
        }

        return xml.Append("</actions></toast>").ToString();
    }

    /// <summary>The folder a log file is in, as its path names it, or the path itself when it names none.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The folder.</returns>
    private static string FolderOf(string path) => path.LastIndexOf('\\', StringComparison.Ordinal) is > 0 and var cut ? path[..cut] : path;

    private static string Escape(string text) => SecurityElement.Escape(text);
}
