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

    /// <summary>Open the page's update view: <i>Install now</i>, or a click on the ready toast itself.</summary>
    UpdatePage,

    /// <summary><i>Wait for inactivity</i>: the toast closes and the update installs by itself once BrowserAI is idle.</summary>
    Wait,

    /// <summary>Open the page's changelog view.</summary>
    Changelog,

    /// <summary><i>Dismiss</i>: the toast closes and nothing else happens.</summary>
    Dismiss,

    /// <summary>Open the page's status view, which says how to reinstall: the broken install's toast and its button.</summary>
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

/// <summary>The update toasts' words and data, as pure functions of what holds the update.</summary>
/// <remarks>
/// <para>
/// Every toast is a reminder, which stays on screen until the person acts. Windows may ignore that
/// unless a button activates in the background, so every button here does.
/// </para>
/// <para>
/// The countdown is in the four bound fields of the progress element, which Windows updates in
/// place, with no new banner and no sound. The reconnect line is plain text, written when the toast
/// is raised, and does not change after.
/// </para>
/// <para>
/// Each toast has a tag of its own, and raising one removes the others first. That put a banner on
/// screen 85 times of 86. Replacing a toast under one tag did so 58 times of 77, and no event says
/// when the banner is missing. How to check it again is in <c>internals/facts/windows.md</c>.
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

    /// <summary>The bound field that says what uses BrowserAI: the progress element's title.</summary>
    public const string HoldersField = "progressTitle";

    /// <summary>
    /// The most characters the line about what uses BrowserAI may take and still show whole in the
    /// banner.
    /// </summary>
    /// <remarks>
    /// Measured in a banner of 362 px, which cut the line inside its 55th character
    /// (<c>internals/facts/numbers.md</c>). A count of characters stands in for a width only
    /// for a line like this one: digits, small letters, commas and spaces.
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

    /// <summary>The ready toast's XML.</summary>
    /// <param name="version">The version that waits.</param>
    /// <param name="holds">What holds it when the toast is raised, for the reconnect line.</param>
    public static string Ready(string version, UpdateHoldSnapshot holds)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(holds);

        var texts = new List<string> { $"BrowserAI {version} is ready to install", InstallsWhenIdle };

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

    /// <summary>The installing toast's XML.</summary>
    /// <remarks>
    /// It does not say that BrowserAI starts again: it does not when the person has disabled or deleted its task.
    /// </remarks>
    public static string Installing(string version)
    {
        ArgumentNullException.ThrowIfNull(version);

        return Toast(
            Arguments(ToastAction.Dismiss, null),
            [$"Installing BrowserAI {version} now", "A notification says when it is done."],
            null,
            ("Dismiss", Arguments(ToastAction.Dismiss, null)));
    }

    /// <summary>The installed toast's XML, with no reconnect line.</summary>
    public static string Installed(string version) => Installed(version, null);

    /// <summary>
    /// The installed toast's XML, with the reconnect line for what the ended relays need. It counts them
    /// and names none, because the background hands over one word per relay and no conversation's name.
    /// </summary>
    /// <param name="version">The version now installed.</param>
    /// <param name="ended">What each relay the update ended needed, or <see langword="null"/> when nothing was recorded.</param>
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

    /// <summary>How many lines of the banner the installed toast's reconnect line may take: all four that Windows gives the text below the title.</summary>
    public const int InstalledReconnectLines = 4;

    /// <summary>What the ended relays needed, in the form the reconnect line reads: relays with a need and nothing else.</summary>
    private static UpdateHoldSnapshot EndedRelays(IReadOnlyList<RelayReconnect> ended) =>
        new(DateTimeOffset.MinValue, UpdateHoldState.None, null, [], [], [.. ended.Select(need => new HoldingRelay(string.Empty, null, DateTimeOffset.MinValue, CallInFlight: false, need))]);

    /// <summary>
    /// The failed toast's XML. It names the folders the two logs are in and not the files: the path of
    /// Velopack's log is wider than a line, and the text below the title gets four lines.
    /// </summary>
    /// <param name="version">The version that did not install.</param>
    /// <param name="running">The version still installed, which raises it.</param>
    /// <param name="velopackLog">Where Velopack's log is; the toast names the folder it is in.</param>
    /// <param name="browserAiLog">Where BrowserAI's log is.</param>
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

    /// <summary>How many names one part of the reconnect line spells out before it counts the rest. A choice, not a measurement: two titles already make a long line.</summary>
    public const int NamesSpelledOut = 2;

    /// <summary>
    /// How many lines of the banner the ready toast's reconnect line may take. Windows gives the texts
    /// below the title four lines together, and the second text takes one.
    /// </summary>
    public const int ReconnectLines = 3;

    /// <summary>The command the reconnect line tells a Claude Code terminal's person to type.</summary>
    public const string McpCommand = "/mcp";

    /// <summary>The ready toast's second line.</summary>
    public const string InstallsWhenIdle = "It installs by itself once BrowserAI has been idle.";

    /// <summary>
    /// How many characters a line of the banner is counted to hold when the reconnect line is composed.
    /// </summary>
    /// <remarks>
    /// A little under the 52 characters of the longest line a banner was seen to show whole. A count of
    /// characters stands in for a width, so <c>UpdateToastContentTests</c> measures every line this lets
    /// through against the width the banner wraps at.
    /// </remarks>
    public const int DescriptionLineCharacters = 50;

    /// <summary>
    /// The reconnects the ready toast says the update will cost, as one sentence, or
    /// <see langword="null"/> when it costs none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every relay counts, holding the update or not, because each one ends when the update installs. A
    /// conversation is named as the person sees it: a title in quotes as its VS Code tab cuts it, or
    /// BrowserAI's own words for one without a title. The first <see cref="NamesSpelledOut"/> of a kind
    /// are named and the rest counted.
    /// </para>
    /// <para>
    /// The banner cuts what does not fit. So fewer names are spelled out, and in the end none, until the
    /// sentence fits its lines and no line ends inside the command or inside a quoted name. The command
    /// comes first, so that it always stands at the same place on the first line.
    /// </para>
    /// </remarks>
    public static string? Reconnects(UpdateHoldSnapshot holds) => Reconnects(holds, ReconnectLines);

    /// <summary>The same sentence, in at most so many lines of the banner.</summary>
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

    /// <summary>
    /// The index in the text at which each line begins, the first included. The banner breaks a line at
    /// a space, which goes, and after a slash or a hyphen that a letter follows, which stays at the end
    /// of its line.
    /// </summary>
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
    /// The sentence and what in it must show on one line, or <see langword="null"/> when the update costs
    /// no reconnect.
    /// </returns>
    private static (string Text, List<string> Whole)? Line(UpdateHoldSnapshot holds, int spelledOut)
    {
        var parts = new List<string>();
        var whole = new List<string>();

        if (Part(holds, RelayReconnect.McpReconnect, spelledOut, whole) is { } terminals)
        {
            // The command first, so that no line of the banner ends inside it.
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

    /// <summary>One kind's relays as the reconnect line names them.</summary>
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

    /// <summary>One kind's part of the reconnect line.</summary>
    /// <param name="Spelled">The names spelled out, as the toast shows them.</param>
    /// <param name="Count">How many relays are of the kind.</param>
    private sealed record ReconnectPart(IReadOnlyList<string> Spelled, int Count)
    {
        public bool Named => Spelled.Count > 0;

        /// <summary>Who the part is about: its names and how many more, or its count.</summary>
        /// <param name="one">What one relay of the kind is called when none is named, with its count.</param>
        /// <param name="many">What several are called, after their count.</param>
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
    /// <param name="track">The bar's state from the last second.</param>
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
            case { Wait: UpdateWait.Counting or UpdateWait.ProgramInTheWay, Ends: { } ends }:
                var left = ends - now;

                // The bar starts again whenever activity moves the end later; an end that moves earlier only
                // jumps the bar forward.
                track = track.Ends is { } previous && ends <= previous && track.Length > TimeSpan.Zero
                    ? new CountdownTrack(ends, track.Length)
                    : new CountdownTrack(ends, left);

                status = reading.Wait is UpdateWait.ProgramInTheWay
                    ? $"Looks again in {Remaining(left)}: {InTheWay(holds.InTheWay)}"
                    : $"Installs in {Remaining(left)} if nothing uses it";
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
                (status, when, value) = ("Installs once every app confirms it", "no countdown", 1);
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

    /// <summary>What is in the way in BrowserAI's own folder, short enough for one line.</summary>
    private static string InTheWay(UpdateObstacle? obstacle) => obstacle switch
    {
        { By: not null } => "a program is in the way",
        { Session: not null } => "a session is in the way",
        _ => "the look did not finish",
    };

    /// <summary>How long is left, in whole seconds rounded up: <c>9:30</c>, or <c>1:02:03</c> from an hour on.</summary>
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
    public static string Arguments(ToastAction action, string? version) => Arguments(action, version, null);

    /// <summary>Reads a click back from the arguments its button or the toast itself carried.</summary>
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

    /// <summary>What uses BrowserAI now, as counts joined by commas, short enough for <see cref="HoldersLineCharacters"/>.</summary>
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

        // A session with no browser up: in the page's words where the line has room for them, and as a
        // count alone where it has not.
        if (holds.SessionsWithNoBrowser.Count is > 0 and var idle)
        {
            var counted = idle is 1 ? "1 session" : $"{idle} sessions";
            var whole = counted + " with no browser open";

            parts.Add(string.Join(", ", [.. parts, whole]).Length <= HoldersLineCharacters ? whole : counted);
        }

        return parts.Count > 0 ? string.Join(", ", parts)
            : holds.ACallRuns ? "A call of an agent that has gone"
            : "Nothing uses BrowserAI now";
    }

    /// <summary>The arguments a click carries, with the word it is spelled as.</summary>
    /// <param name="action">What it asks for.</param>
    /// <param name="version">The version it names, or <see langword="null"/>.</param>
    /// <param name="spelling">The word, when it is not the action's own.</param>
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
    /// <param name="launch">What a click on the toast itself carries.</param>
    /// <param name="texts">Its top-level lines, the first being its title.</param>
    /// <param name="progress">The progress element, or <see langword="null"/>.</param>
    /// <param name="buttons">Each button's label and arguments.</param>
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

    /// <summary>The folder a log file is in, or the path itself when it names none.</summary>
    private static string FolderOf(string path) => path.LastIndexOf('\\', StringComparison.Ordinal) is > 0 and var cut ? path[..cut] : path;

    private static string Escape(string text) => SecurityElement.Escape(text);
}
