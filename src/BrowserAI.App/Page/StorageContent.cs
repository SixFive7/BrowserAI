// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;

namespace BrowserAI.App.Page;

/// <summary>
/// The page behind the home's <i>Storage</i> card: every session folder BrowserAI knows of,
/// largest first, with its size and whether it is open now.
/// </summary>
/// <remarks>
/// <para>
/// <b>43 b, the first of the three facts the page may show</b>: each session folder's size
/// and the session folders not open now. The background finds them in its session index and
/// in what it holds, and weighs each; the page asks for a measurement when it is drawn and
/// when the sessions held change, and says when the one it shows was taken.
/// </para>
/// <para>
/// <b>41 a: the page deletes nothing.</b> Each folder has an <i>Open folder</i> button, and
/// the page says that only the agent that made a session deletes it.
/// </para>
/// <para>
/// <b>A folder not open now says what it is on its row</b>, since 2026-10-12, when the session
/// page that said it was dropped; a session open now leads to the conversations page with that
/// session chosen.
/// </para>
/// </remarks>
internal static class StorageContent
{
    /// <summary>When the sizes were measured, and how old that is once it is not fresh (80 c, 2026-10-12).</summary>
    /// <remarks>
    /// <b>The page's script counts the age on</b>, since 2026-12-28, as it counts a countdown down
    /// (previously the page went on saying the age it was drawn with): the element carries the
    /// moment, what is fresh, and the words before the age.
    /// </remarks>
    /// <param name="at">When they were measured.</param>
    /// <param name="now">The moment the page is drawn at.</param>
    /// <returns>The HTML.</returns>
    private static string MeasuredAt(DateTimeOffset at, DateTimeOffset now)
    {
        var fresh = BrowserAI.Sessions.SessionTimes.FolderSizesFreshFor;
        var words = $"Measured at {PageWords.ClockToTheSecond(at)}";
        var age = now - at;

        return string.Create(CultureInfo.InvariantCulture, $"<span data-measured-at=\"{at.ToUnixTimeMilliseconds()}\" data-fresh-for=\"{(long)fresh.TotalMilliseconds}\" data-words=\"{PageContent.Text(words)}\">")
            + PageContent.Text(age > fresh ? $"{words}, {PageWords.Minutes(age)} ago." : words + ".") + "</span>";
    }

    /// <summary>The storage page's main part.</summary>
    /// <param name="view">What is true now.</param>
    /// <returns>The HTML.</returns>
    public static string Render(PageView view)
    {
        ArgumentNullException.ThrowIfNull(view);

        var html = new StringBuilder()
            .Append(PageContent.Crumbs(view.Tab, "Storage"))
            .Append(PageContent.Title(
                "Storage",
                "BrowserAI keeps a folder for each session, wherever its agent put it, and never deletes one on its own; this page deletes nothing either. A folder stays until the agent that made it deletes it, or you do: open its folder and delete it in Explorer."));

        PageContent.AppendNote(html, view.Note);

        if (view.Folders is not { } measured)
        {
            return html.Append("<p class=\"small\">Measuring the session folders.</p>\n").ToString();
        }

        _ = html.Append("<p class=\"small read-at\">")
            .Append(view.Measuring ? "Measuring again." : MeasuredAt(measured.MeasuredAt, view.Now))
            .Append(' ').Append(PageContent.Button("b-measure-sessions", "measure-sessions", "Measure again", "btn quiet", "refresh")).Append("</p>\n");

        if (measured.Folders.Count is 0)
        {
            return html.Append(PageContent.Empty("folder", "No session folder yet", "Each time an agent starts a browser session, it names a folder for it. The folders are listed here with their size."))
                .ToString();
        }

        var open = PageBoard.Of(view.Sessions).All.Select(session => session.Id).ToHashSet(StringComparer.Ordinal);
        var openFolders = measured.Folders.Where(folder => open.Contains(folder.Id)).ToList();
        var closedFolders = measured.Folders.Where(folder => !open.Contains(folder.Id)).ToList();

        _ = html.Append("<div class=\"grid\">")
            .Append(Summary("folder", "Session folders", measured.Folders.Sum(folder => folder.Bytes ?? 0), PageWords.Count(measured.Folders.Count, "folder, each where its agent put it", "folders, each where its agent put it")))
            .Append(Summary("hidden", "Open now", openFolders.Sum(folder => folder.Bytes ?? 0), PageWords.Count(openFolders.Count, "session open now", "sessions open now")))
            .Append(Summary("closed", "Not open now", closedFolders.Sum(folder => folder.Bytes ?? 0), PageWords.Count(closedFolders.Count, "session not open now", "sessions not open now")))
            .Append("</div>\n");

        _ = html.Append("<article class=\"card spaced\">").Append(PageContent.CardHead("list", "Every session folder"))
            .Append("<p class=\"caption\">Largest first. A folder can hold a saved login or what was typed into a page; open it to see.</p>\n")
            .Append("<table class=\"table\"><thead><tr><th scope=\"col\">Session</th><th scope=\"col\">Browser</th><th scope=\"col\" class=\"num\">Size</th><th scope=\"col\"><span class=\"sr\">Folder</span></th></tr></thead><tbody>\n");

        foreach (var folder in measured.Folders)
        {
            var isOpen = open.Contains(folder.Id);
            var name = "<b>" + PageContent.Text(PageWords.NameOf(folder.Directory)) + "</b>";

            _ = html.Append("<tr><td>")
                .Append(isOpen ? "<a id=\"l-folder-" + PageContent.Text(folder.Id) + "\" href=\"" + PageContent.SessionRoute(folder.Id, view.Tab) + "\">" + name + "</a>" : name)
                .Append("<br><code class=\"small\">").Append(PageContent.Text(folder.Directory)).Append("</code></td>")
                .Append("<td>").Append(isOpen ? "<span class=\"chip hidden\">Open now</span>" : "<span class=\"small\">Not open now. A conversation that names this session opens it again.</span>").Append("</td>")
                .Append("<td class=\"num\">").Append(PageContent.Text(folder.Bytes is { } bytes ? PageWords.Size(bytes) : "Could not be measured")).Append("</td>")
                .Append("<td>").Append(PageContent.Button("b-open-session-" + folder.Id, "open-session", "Open folder", "btn quiet", "folder", ("session", folder.Id))).Append("</td></tr>\n");
        }

        return html.Append("</tbody></table></article>\n").ToString();
    }

    private static string Summary(string icon, string title, long bytes, string caption) =>
        "<article class=\"card span-4\">" + PageContent.CardHead(icon, title)
        + "<p class=\"big\">" + PageContent.Text(PageWords.Size(bytes)) + "</p><p class=\"small\">" + PageContent.Text(caption) + "</p></article>";
}
