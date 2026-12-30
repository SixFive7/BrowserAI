// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using BrowserAI.Updates;

namespace BrowserAI.Page;

/// <summary>What the page says, as HTML: the frame of every page, and the parts every page draws the same way.</summary>
/// <remarks>
/// <para>
/// Every string that does not come from this file goes through <see cref="Text"/>: a path, a purpose
/// a model wrote, a version from a feed. The content security policy keeps a missed one from running
/// a script, and only the encoding keeps it from changing what the page says.
/// </para>
/// <para>
/// Everything is a pure function of its arguments, the time included, so a test needs no browser. A
/// control has the same id in every state, so the script can give the keyboard focus back when a new
/// state replaces the page's main part.
/// </para>
/// </remarks>
internal static class PageContent
{
    public const string GuideUrl = "https://github.com/SixFive7/BrowserAI#readme";

    /// <summary>Where the newest release's installer is, for the notice of a broken install.</summary>
    public const string ReleasesUrl = "https://github.com/SixFive7/BrowserAI/releases/latest";

    public const string NotInstalledSentence = "This BrowserAI is not installed, so there is nothing to update.";

    /// <summary>
    /// What the tab that the installer opened says first. A new conversation is the advice that is right
    /// in every app: a Codex conversation that was already open never sees BrowserAI.
    /// </summary>
    public const string FirstRunSentence =
        "Below is how your AI apps are set up now. A conversation that was already open does not see BrowserAI. Start a new one.";

    /// <summary>What the apps are called together. RegisterAI decides which apps there are.</summary>
    public const string AppsTitle = "Your AI apps";

    public static string Document(PageView view, PageKind kind, int tab, Occasion occasion, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(view);

        var facts = view.Facts;
        var page = PageNames.Of(kind);
        var tabText = tab.ToString(CultureInfo.InvariantCulture);
        var subject = view.Subject is { Length: > 0 } named ? $" data-subject=\"{Text(named)}\"" : string.Empty;

        // The hint goes under the first folder link that shows; the script puts it there.
        var linkHint = view.Links is not null ? $" data-link-hint=\"{Text(LinkHint)}\"" : string.Empty;

        return $"""
            <!doctype html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta name="color-scheme" content="light dark">
            <title>{Text(TitleOf(view, kind))}</title>
            <link rel="stylesheet" href="page.css">
            <script src="page.js" defer></script>
            </head>
            <body data-page="{page}" data-tab="{tabText}"{subject} data-unanswered="{Text(Unanswered(facts.InstallRoot is not null))}"{linkHint}>
            <header class="top"><div class="top-in">
            <a class="brand" id="l-brand" href="{Home(tab)}">{PageIcons.Brand("top")}<span>BrowserAI</span> <span class="version">{Text(facts.Version)}</span></a>
            <span class="top-gap"></span>
            <span class="running"><span class="dot" aria-hidden="true"></span><span id="running">{Text(RunningWords(facts, now))}</span></span>
            <a class="help" id="l-help" href="{GuideUrl}" target="_blank" rel="noopener noreferrer">{PageIcons.Of("question")}<span>How BrowserAI works</span></a>
            </div>
            <p id="banner" class="banner" role="status" hidden></p>
            </header>
            <main id="main" tabindex="-1">
            {Fragment(view, kind, tab, occasion, now)}
            </main>
            <footer class="foot"><span>BrowserAI {Text(facts.Version)}</span><a id="l-foot-changelog" href="{Route(PageKind.Changelog, tab)}">What is new</a><a id="l-foot-install" href="{Route(PageKind.Install, tab)}">This install</a></footer>
            </body>
            </html>

            """;
    }

    internal static string RunningWords(PageFacts facts, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(facts);

        return facts.StartedAt is { } started ? $"Running since {PageWords.When(started, now)}" : "Running";
    }

    /// <summary>
    /// The page's banner once BrowserAI stops answering. The Start Menu starts only an installed
    /// BrowserAI, so a build that is not installed does not name it. That start opens the home in a new
    /// tab, which replaces this one, so the sentence does not ask for a reload.
    /// </summary>
    public static string Unanswered(bool installed) => installed
        ? "BrowserAI is not answering this page. Start BrowserAI from the Start Menu, and it opens its page again in a new tab."
        : "BrowserAI is not answering this page.";

    /// <summary>
    /// The line under the first folder link that a page shows. Firefox asks once per address, with a box to always
    /// allow it, and the address stays the same across BrowserAI's restarts. The line says <i>may</i>,
    /// because another browser may not ask or may not offer that box.
    /// </summary>
    public const string LinkHint =
        "The first time, your browser may ask whether this page may open BrowserAI. If it offers to always allow it, folders open at once from then on.";

    /// <summary>The part of the page that a new state replaces.</summary>
    public static string Fragment(PageView view, PageKind kind, int tab, Occasion occasion, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(view);

        // Inside this scope, Button draws the folder controls as links with the page's token.
        using var links = PageLinks.Use(view.Links);

        var drawn = view with { Tab = tab, Now = now };
        var main = kind switch
        {
            PageKind.Sessions => ConversationsContent.Render(drawn),
            PageKind.Update => UpdatePageContent.Render(drawn, now),
            PageKind.Changelog => ChangelogPageContent.Render(drawn),
            PageKind.Setup => SetupContent.Render(drawn),
            PageKind.Storage => StorageContent.Render(drawn),
            PageKind.Install => InstallContent.Render(drawn),
            _ => OverviewContent.Render(drawn, occasion),
        };

        // While the install is broken, every page says so first.
        return view.InstallBroken is { } difference ? InstallNotice(difference) + main : main;
    }

    /// <summary>
    /// The notice of a broken install: what is wrong, in the refusal's words, what to run, and what is kept.
    /// The toast's <i>How to reinstall</i> opens this page. An install that takes its updates from a folder is
    /// reinstalled from that folder with its feed variable, because a reinstall does not keep it.
    /// </summary>
    public static string InstallNotice(string difference) =>
        "<div class=\"note broken\" role=\"alert\">" + PageIcons.Of("bad") + "<div class=\"grow\">"
        + "<p><strong>BrowserAI needs reinstalling.</strong> Part of this install does not match the rest: the browser server it starts for every session lists different tools from the ones this BrowserAI was built with, and the first difference is "
        + Text(difference)
        + ". Every session is refused until BrowserAI is reinstalled.</p>"
        + "<p>Reinstall BrowserAI the way you installed it. For a release, download BrowserAI.exe from <a id=\"l-releases\" href=\""
        + ReleasesUrl
        + "\" target=\"_blank\" rel=\"noopener noreferrer\">the latest release</a> and run it. "
        + $"For an install that takes its updates from a folder on this computer, run BrowserAI.exe from that folder with the {UpdateConfiguration.FeedVariable} you installed it with. "
        + "Either way it installs over this install, and every session, with its profile and its files, is kept.</p>"
        + "</div></div>\n";

    /// <summary>Encodes text for HTML, attribute values included.</summary>
    public static string Text(string? text) => HtmlEncoder.Default.Encode(text ?? string.Empty);

    /// <summary>
    /// Encodes text for a <c>pre</c> element line by line. <see cref="Text"/> turns a line end into a
    /// character reference, which looks the same in a browser and makes the markup one long line.
    /// </summary>
    public static string Lines(string? text) =>
        string.Join('\n', (text ?? string.Empty).Split('\n').Select(static line => Text(line.TrimEnd('\r'))));

    /// <summary>A command and its arguments as one line: a flag as it is, and the command and every value in quotes.</summary>
    internal static string CommandLine(string command, IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(arguments);

        return arguments.Count is 0 ? $"\"{command}\"" : $"\"{command}\" {string.Join(' ', arguments.Select(static argument => argument.StartsWith("--", StringComparison.Ordinal) ? argument : $"\"{argument}\""))}";
    }

    /// <summary>
    /// Groups items by VS Code window. A window's items stand together where the first of them stands,
    /// and an item with no window is a group of its own.
    /// </summary>
    internal static List<(ClientWindow? Window, List<T> Items)> ByWindow<T>(IEnumerable<T> items, Func<T, ClientWindow?> windowOf)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(windowOf);

        var groups = new List<(ClientWindow? Window, List<T> Items)>();
        var byKey = new Dictionary<string, List<T>>(StringComparer.Ordinal);

        foreach (var item in items)
        {
            if (windowOf(item) is not { } window)
            {
                groups.Add((null, [item]));
                continue;
            }

            if (byKey.TryGetValue(window.Key, out var members))
            {
                members.Add(item);
                continue;
            }

            members = [item];
            byKey[window.Key] = members;
            groups.Add((window, members));
        }

        return groups;
    }

    /// <summary>
    /// The last action's sentence, with its raw text folded under it. Where the page says it <paramref name="again"/>, the
    /// fold has an id of its own, and a screen reader is not told a second time.
    /// </summary>
    internal static void AppendNote(StringBuilder html, PageNote? note, bool again = false)
    {
        if (note is null)
        {
            return;
        }

        _ = html.Append("<div class=\"note said\"").Append(again ? string.Empty : " role=\"status\"").Append('>').Append(PageIcons.Of("info")).Append("<div class=\"grow\"><p>").Append(Text(note.Sentence)).Append("</p>");
        AppendDetails(html, again ? "d-note-again" : "d-note", note.Details);
        _ = html.Append("</div></div>\n");
    }

    /// <summary>The raw text behind a sentence, folded under <i>Show details</i>. The id keeps the fold open across a new state.</summary>
    internal static void AppendDetails(StringBuilder html, string id, string? details)
    {
        if (details is { Length: > 0 })
        {
            _ = html.Append("<details class=\"more-info\" id=\"").Append(id).Append("\"><summary id=\"").Append(id).Append("-s\">Show details</summary><pre>").Append(Lines(details)).Append("</pre></details>");
        }
    }

    /// <summary>The relative address of a page, keeping the tab's number; <paramref name="extra"/> is more of the query, already encoded.</summary>
    internal static string Route(PageKind kind, int tab, string? extra = null) =>
        (kind is PageKind.Status ? "./" : PageNames.RouteOf(kind))
        + "?tab=" + tab.ToString(CultureInfo.InvariantCulture)
        + (extra is null ? string.Empty : "&amp;" + extra);

    internal static string Home(int tab) => Route(PageKind.Status, tab);

    internal static string SessionRoute(string id, int tab) => Route(PageKind.Sessions, tab, "id=" + Text(id));

    /// <summary>The way back at the top of every page but the home: the home, then the pages between.</summary>
    internal static string Crumbs(int tab, string here, params (string Label, PageKind Kind)[] between)
    {
        var html = new StringBuilder("<nav class=\"crumbs\" aria-label=\"Where you are\"><a id=\"l-crumb-home\" href=\"")
            .Append(Home(tab)).Append("\">Overview</a>");

        foreach (var (label, kind) in between)
        {
            _ = html.Append(PageIcons.Of("chevron")).Append("<a id=\"l-crumb-").Append(PageNames.Of(kind)).Append("\" href=\"").Append(Route(kind, tab)).Append("\">")
                .Append(Text(label)).Append("</a>");
        }

        return html.Append(PageIcons.Of("chevron")).Append("<span aria-current=\"page\">").Append(Text(here)).Append("</span></nav>\n").ToString();
    }

    internal static string Title(string title, string? lede) =>
        "<h1 class=\"page-title\">" + Text(title) + "</h1>\n" + (lede is { Length: > 0 } ? "<p class=\"lede\">" + Text(lede) + "</p>\n" : string.Empty);

    /// <summary>
    /// A button that posts one action, and <paramref name="data"/> as <c>data-</c> attributes. A button that
    /// opens a folder becomes a <c>browserai:</c> link while the page is drawn with links
    /// (<see cref="PageLinks.Use"/>), with the same id, look and label, so callers do not have to know.
    /// </summary>
    internal static string Button(string id, string action, string label, string style = "btn", string? icon = null, params (string Name, string Value)[] data)
    {
        if (PageLinks.Current is { } links && PageLinks.Href(links, action, data) is { } href)
        {
            return "<a id=\"" + Text(id) + "\" class=\"" + style + "\" href=\"" + Text(href) + "\" data-link=\"" + Text(action) + "\">"
                + (icon is null ? string.Empty : PageIcons.Of(icon)) + Text(label) + "</a>";
        }

        var html = new StringBuilder("<button type=\"button\" id=\"").Append(Text(id)).Append("\" class=\"").Append(style).Append("\" data-action=\"").Append(Text(action)).Append('"');

        foreach (var (name, value) in data)
        {
            _ = html.Append(" data-").Append(name).Append("=\"").Append(Text(value)).Append('"');
        }

        return html.Append('>').Append(icon is null ? string.Empty : PageIcons.Of(icon)).Append(Text(label)).Append("</button>").ToString();
    }

    /// <summary>
    /// A switch: a button in the switch role, so that a screen reader says whether it is on.
    /// <c>data-on</c> carries the state that a click asks for, the opposite of the one it shows.
    /// </summary>
    internal static string Switch(string id, string action, string label, bool on, params (string Name, string Value)[] data)
    {
        var html = new StringBuilder("<button type=\"button\" id=\"").Append(Text(id)).Append("\" class=\"switch\" role=\"switch\" aria-checked=\"").Append(on ? "true" : "false")
            .Append("\" data-action=\"").Append(Text(action)).Append('"');

        foreach (var (name, value) in data)
        {
            _ = html.Append(" data-").Append(name).Append("=\"").Append(Text(value)).Append('"');
        }

        return html.Append(" data-on=\"").Append(on ? "false" : "true").Append("\"><span class=\"knob\" aria-hidden=\"true\"></span><span class=\"switch-label\">")
            .Append(Text(label)).Append("</span></button>").ToString();
    }

    /// <summary>A link that looks like a button. The address is already encoded.</summary>
    internal static string LinkButton(string id, string href, string label, string style = "btn") =>
        "<a id=\"" + Text(id) + "\" class=\"" + style + "\" href=\"" + href + "\">" + Text(label) + "</a>";

    /// <summary>
    /// A notice: an icon, a title, one line and what to do about it. The level is <c>bad</c>, <c>warn</c> or
    /// <c>good</c>, the action is already HTML, and a screen reader reads an alert out at once.
    /// </summary>
    internal static string Notice(string level, string title, string text, string? action = null, bool alert = false) =>
        "<div class=\"notice " + level + "\"" + (alert ? " role=\"alert\"" : string.Empty) + ">"
        + PageIcons.Of(level switch { "bad" => "bad", "warn" => "warn", _ => "checkCircle" })
        + "<div class=\"grow\"><h3>" + Text(title) + "</h3><p>" + Text(text) + "</p></div>"
        + (action ?? string.Empty) + "</div>\n";

    /// <summary>A card's head: its icon, its title, and a link to the page behind it.</summary>
    internal static string CardHead(string icon, string title, (string Id, string Label, string Href)? more = null) =>
        "<div class=\"card-head\">" + PageIcons.Of(icon) + "<h2>" + Text(title) + "</h2>"
        + (more is { } link ? "<a class=\"more\" id=\"" + link.Id + "\" href=\"" + link.Href + "\">" + Text(link.Label) + PageIcons.Of("chevron") + "</a>" : string.Empty)
        + "</div>\n";

    /// <summary>An empty state: what would appear in this place, and when.</summary>
    internal static string Empty(string icon, string title, string text) =>
        "<div class=\"empty\">" + PageIcons.Of(icon) + "<p class=\"empty-title\">" + Text(title) + "</p><p>" + Text(text) + "</p></div>\n";

    /// <summary>A countdown that the page's script keeps live: the deadline as an attribute, the time left as its text.</summary>
    internal static string Countdown(DateTimeOffset ends, DateTimeOffset now) =>
        string.Create(CultureInfo.InvariantCulture, $"<span class=\"countdown\" data-ends-at=\"{ends.ToUnixTimeMilliseconds()}\">{UpdateToastContent.Remaining(ends - now)}</span>");

    internal static string Badge(string? clientName) =>
        PageWords.IsCodex(clientName) ? "<span class=\"app cx\" aria-hidden=\"true\">CX</span>"
        : string.Equals(PageWords.AppOf(clientName), "Claude Code", StringComparison.Ordinal) ? "<span class=\"app cc\" aria-hidden=\"true\">CC</span>"
        : Proxy.KnownClients.AppOf(clientName) is { } app ? Initialled(app)
        : "<span class=\"app other\" aria-hidden=\"true\">" + PageIcons.Of("chat") + "</span>";

    /// <summary>An app's badge, by the name RegisterAI gives it. It also works for an app this build does not know.</summary>
    internal static string AppBadge(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        return name switch
        {
            "Claude Code" => Badge(Proxy.KnownClients.ClaudeCode),
            "Codex" => Badge(Proxy.KnownClients.Codex),
            _ => Initialled(name),
        };
    }

    /// <summary>The badge of an app with no colour of its own: its initials, or a plug where its name has no letter.</summary>
    private static string Initialled(string name) =>
        "<span class=\"app named\" aria-hidden=\"true\">" + (InitialsOf(name) is { Length: > 0 } initials ? Text(initials) : PageIcons.Of("plug")) + "</span>";

    private static string InitialsOf(string name)
    {
        var words = name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(static word => word.EnumerateRunes().Where(Rune.IsLetterOrDigit).ToList())
            .Where(static letters => letters.Count > 0)
            .Take(2)
            .ToList();
        var initials = words.Count is 1 ? words[0].Take(2) : words.Select(static letters => letters[0]);

        return string.Concat(initials.Select(static letter => Rune.ToUpperInvariant(letter).ToString()));
    }

    private static string TitleOf(PageView view, PageKind kind) => kind switch
    {
        PageKind.Sessions => "Conversations and browsers - BrowserAI",
        PageKind.Update => "Update - BrowserAI",
        PageKind.Changelog => "What is new - BrowserAI",
        PageKind.Setup => AppsTitle + " - BrowserAI",
        PageKind.Storage => "Storage - BrowserAI",
        PageKind.Install => "This install - BrowserAI",
        _ => "BrowserAI",
    };
}
