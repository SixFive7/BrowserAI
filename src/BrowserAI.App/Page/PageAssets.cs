// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using BrowserAI.Hosting;

namespace BrowserAI.App.Page;

/// <summary>The page's stylesheet and script, served from the page's own origin.</summary>
/// <remarks>
/// <para>
/// They are <c>page.css</c> and <c>page.js</c>, compiled into the program so that it stays one file. What the
/// program knows and they do not stands in them as a name in double braces, and is filled in here. In the
/// script such a name has quotes around it, which go with it, so that the file itself is a script that an
/// editor can check.
/// </para>
/// <para>
/// The content security policy admits scripts and styles from this origin only and fonts from nowhere, so
/// nothing is inline in the HTML and the fonts are the ones Windows has.
/// </para>
/// <para>
/// The script keeps the tab's stream open and replaces the page's main part with each new state. It
/// must take nothing from under a person's hands: the focus, the open folds, the chosen card, the
/// scroll position of the inspector and selected text stay; a state that only moves the end of a
/// countdown draws nothing; and a state that arrives between a press and its click waits for the
/// click, because a click counts only when both meet the same element. It also runs the countdowns,
/// draws the map's lines from where the cards are, writes the CPU and memory figures in place, posts
/// the action of a button, folds the after-update notice, and closes a tab that a newer one replaced.
/// </para>
/// <para>
/// A map taller than the window gets the class <c>tall</c>: BrowserAI's card then moves to the top of
/// its column, where it stays in view as the page scrolls.
/// </para>
/// </remarks>
internal static class PageAssets
{
    /// <summary>
    /// The narrowest window in which the conversations page shows its map; below it, the list. The map's
    /// columns take at least 696 px. With 40 px of the map's padding, the 360 px inspector, 18 px between
    /// them and 64 px of the page's padding that is 1,178 px, and the rest is for the scrollbar.
    /// </summary>
    public const int MapMinimumWidth = 1200;

    /// <summary>
    /// The stylesheet. The glow in BrowserAI's column has a fixed height, because a gradient sized with
    /// <c>min()</c> draws no background at all in Chromium 155.
    /// </summary>
    public static string Css { get; } = Read("page.css")
        .Replace("{{WIDTH}}", MapMinimumWidth.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    public static string Script { get; } = Read("page.js")
        .Replace("'{{GLYPHS}}'", Glyphs(), StringComparison.Ordinal)
        .Replace("'{{RETRY}}'", ((long)ProcessBounds.PageStreamRetry.TotalMilliseconds).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("'{{TAP}}'", ((long)ProcessBounds.PageTapPatience.TotalMilliseconds).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    /// <summary>
    /// A file of the page as the browser gets it: without the licence lines at its top, up to the first empty
    /// line, and without the line end after its last line.
    /// </summary>
    private static string Read(string file)
    {
        var bytes = EmbeddedResource.BytesOf(typeof(PageAssets).Assembly, "BrowserAI." + file)
            ?? throw new InvalidOperationException($"This build of BrowserAI does not carry {file}.");
        var text = Encoding.UTF8.GetString(bytes);

        return text[(text.IndexOf("\n\n", StringComparison.Ordinal) + 2)..].TrimEnd('\n');
    }

    /// <summary>The icons in the words on the map's lines, as one JavaScript object: what each draws, by its name.</summary>
    private static string Glyphs()
    {
        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();

            foreach (var name in (string[])["window", "hidden", "closed", "bookmark"])
            {
                writer.WriteString(name, PageIcons.Inside(name));
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
