// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;

namespace BrowserAI.Page;

/// <summary>
/// The storage page: every session folder BrowserAI knows of, largest first, with its size and
/// whether it is open now. The page deletes nothing; only the agent that made a session deletes it.
/// </summary>
internal static class StorageContent
{
    /// <summary>
    /// When the sizes were measured, and how long ago once that is not fresh. The element carries the
    /// moment, how long it is fresh and the words before the age, because the page's script counts the
    /// age on. That moment is by the time of day as it is set now, and the words have the one it was then.
    /// </summary>
    private static string MeasuredAt(DateTimeOffset at, TimeSpan age, DateTimeOffset now)
    {
        var fresh = BrowserAI.Sessions.SessionTimes.FolderSizesFreshFor;
        var words = $"Measured at {PageWords.ClockToTheSecond(at)}";

        return string.Create(CultureInfo.InvariantCulture, $"<span data-measured-at=\"{(now - age).ToUnixTimeMilliseconds()}\" data-fresh-for=\"{(long)fresh.TotalMilliseconds}\" data-words=\"{PageContent.Text(words)}\">")
            + PageContent.Text(age > fresh ? $"{words}, {PageWords.Minutes(age)} ago." : words + ".") + "</span>";
    }

    public static string Render(PageView view)
    {
        ArgumentNullException.ThrowIfNull(view);

        var html = new StringBuilder()
            .Append(PageContent.Crumbs(view.Tab, "Storage"))
            .Append(PageContent.Title(
                "Storage",
                "BrowserAI keeps a folder for each session, wherever its agent put it, and never deletes one on its own; this page deletes nothing either. A folder stays until the agent that made it deletes it, or you do in Explorer. Leave one that is open now: BrowserAI has the folder open until its conversation has ended and its browser is closed. Look first whether another session lies inside the folder, because that one goes too."));

        PageContent.AppendNote(html, view.Note);

        if (view.Folders is null && (view.Measuring || !view.FoldersUnmeasured))
        {
            return html.Append("<p class=\"small\">Measuring the session folders.</p>\n").ToString();
        }

        _ = html.Append("<p class=\"small read-at\">")
            .Append(view.Measuring ? "Measuring again." : view.Folders is { MeasuredAt: var at } ? MeasuredAt(at, view.FoldersAge, view.Now) : "Not measured yet.")
            .Append(' ').Append(PageContent.Button("b-measure-sessions", "measure-sessions", "Measure again", "btn quiet", "refresh")).Append("</p>\n");

        if (view.Folders is not { } measured)
        {
            return html.ToString();
        }

        if (measured.Folders.Count is 0)
        {
            return html.Append(PageContent.Empty("folder", "No session folder yet", "Each time an agent starts a browser session, it names a folder for it. The folders are listed here with their size."))
                .ToString();
        }

        var open = PageBoard.Of(view.Sessions).All.Select(session => session.Id).ToHashSet(StringComparer.Ordinal);
        var openFolders = measured.Folders.Where(folder => open.Contains(folder.Id)).ToList();
        var closedFolders = measured.Folders.Where(folder => !open.Contains(folder.Id)).ToList();

        _ = html.Append("<div class=\"grid\">")
            .Append(Summary("folder", "Session folders", measured.Folders, PageWords.Count(measured.Folders.Count, "folder, each where its agent put it", "folders, each where its agent put it")))
            .Append(Summary("hidden", "Open now", openFolders, PageWords.Count(openFolders.Count, "session open now", "sessions open now")))
            .Append(Summary("closed", "Not open now", closedFolders, PageWords.Count(closedFolders.Count, "session not open now", "sessions not open now")))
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
                .Append("<td class=\"num\">").Append(PageContent.Text(SizeOf(folder))).Append("</td>")
                .Append("<td>").Append(PageContent.Button("b-open-session-" + folder.Id, "open-session", "Open folder", "btn quiet", "folder", ("session", folder.Id))).Append("</td></tr>\n");
        }

        return html.Append("</tbody></table></article>\n").ToString();
    }

    private const string Unmeasured = "Could not be measured";

    /// <summary>What one folder weighs, in words, with everything in it.</summary>
    internal static string SizeOf(SessionFolder folder) =>
        folder.Bytes is not { } bytes ? Unmeasured : (folder.Partly ? "At least " : string.Empty) + PageWords.Size(bytes);

    /// <summary>
    /// What folders weigh together, in words. A folder that could not be measured, or not whole, makes the sum a
    /// lower bound, and with no folder measured there is none.
    /// </summary>
    internal static string SizeOf(IReadOnlyCollection<SessionFolder> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);

        return folders.Count > 0 && folders.All(static folder => folder.Bytes is null)
            ? Unmeasured
            : (folders.All(IsWhole) ? string.Empty : "At least ") + PageWords.Size(BytesOf(folders));
    }

    /// <summary>What folders weigh together as far as they were measured, each file counted with the one session whose folder it is in.</summary>
    internal static long BytesOf(IReadOnlyCollection<SessionFolder> folders) => folders.Sum(static folder => (folder.Bytes ?? 0) - folder.BytesOfOthers);

    /// <summary>Whether everything in a folder was measured.</summary>
    internal static bool IsWhole(SessionFolder folder) => folder is { Bytes: not null, Partly: false };

    private static string Summary(string icon, string title, IReadOnlyCollection<SessionFolder> folders, string caption) =>
        "<article class=\"card span-4\">" + PageContent.CardHead(icon, title)
        + "<p class=\"big\">" + PageContent.Text(SizeOf(folders)) + "</p><p class=\"small\">" + PageContent.Text(caption) + "</p></article>";
}
