// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;

namespace BrowserAI.Sessions;

/// <summary>
/// One tab as <c>browser_tabs</c> lists it: <c>- N: (current) [title]</c>, the address in
/// parentheses, <c>[crashed]</c>, <c>[isolatedContext: name]</c>, with all three marks optional
/// (<c>renderTabsMarkdown</c> in <c>playwright-core</c> 1.67.0-alpha-2026-12-17). Any other line is no tab.
/// </summary>
internal sealed record UpstreamTab(int Index, bool IsCurrent, string Title, string Url, bool Crashed)
{
    private const string CurrentMark = " (current)";
    private const string CrashedMark = " [crashed]";
    private const string ContextMark = " [isolatedContext: ";

    // In two halves, because DocumentationLinkTests reads .cs files too and would take the whole
    // for a Markdown link.
    private const string TitleThenAddress = "]" + "(";

    /// <summary>The tab as upstream spells it, on one line whatever its title holds.</summary>
    public string Line =>
        $"- {Index.ToString(CultureInfo.InvariantCulture)}:{(IsCurrent ? CurrentMark : string.Empty)} [{OneLine(Title)}{TitleThenAddress}{OneLine(Url)}){(Crashed ? CrashedMark : string.Empty)}{(IsolatedContext is null ? string.Empty : $"{ContextMark}{IsolatedContext}]")}";

    /// <summary>
    /// Whether the line can be read in one way only. A title and an address are the page's own, and
    /// when one of them holds the mark between the two, nobody can tell where the address begins.
    /// </summary>
    public bool AddressIsCertain { get; init; } = true;

    /// <summary>The isolated context that the tab is in, by the name its caller gave it, or <c>null</c>.</summary>
    public string? IsolatedContext { get; init; }

    /// <summary>The tabs of a <c>browser_tabs</c> answer.</summary>
    /// <remarks>
    /// <para>
    /// An answer can hold two lists, when a tab changed while it was built (<c>playwright-core</c>
    /// 1.67.0-alpha-2026-12-17). Each counts from 0, so a tab 0 starts the later list and the
    /// earlier one is dropped.
    /// </para>
    /// <para>
    /// Nothing is read from the first heading on that comes after the two lists. What a page says
    /// in a dialog stands there as it is, line breaks and headings included.
    /// </para>
    /// </remarks>
    public static List<UpstreamTab> ParseList(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var tabs = new List<UpstreamTab>();

        foreach (var line in text.Split('\n').Select(static raw => raw.TrimEnd('\r')))
        {
            if (line.StartsWith("### ", StringComparison.Ordinal) && line is not ("### Result" or "### Ran Playwright code" or "### Open tabs"))
            {
                break;
            }

            if (Parse(line) is { } tab)
            {
                if (tab.Index is 0)
                {
                    tabs.Clear();
                }

                tabs.Add(tab);
            }
        }

        return tabs;
    }

    /// <summary>
    /// One line of a <c>browser_tabs</c> answer, or <c>null</c> when it is no tab.
    /// </summary>
    public static UpstreamTab? Parse(string line)
    {
        ArgumentNullException.ThrowIfNull(line);

        if (!line.StartsWith("- ", StringComparison.Ordinal))
        {
            return null;
        }

        var colon = line.IndexOf(':', 2, StringComparison.Ordinal);

        if (colon < 3 || !int.TryParse(line.AsSpan(2, colon - 2), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
        {
            return null;
        }

        var rest = line[(colon + 1)..];
        var current = rest.StartsWith(CurrentMark, StringComparison.Ordinal);

        if (current)
        {
            rest = rest[CurrentMark.Length..];
        }

        if (!rest.StartsWith(" [", StringComparison.Ordinal))
        {
            return null;
        }

        rest = rest[2..];

        // Behind everything else, so it goes first. A name is the agent's own and not the page's.
        string? context = null;

        if (rest.EndsWith(']', StringComparison.Ordinal) && rest.LastIndexOf(ContextMark, StringComparison.Ordinal) is >= 0 and var mark)
        {
            context = rest[(mark + ContextMark.Length)..^1];
            rest = rest[..mark];
        }

        var crashed = rest.EndsWith(CrashedMark, StringComparison.Ordinal);

        if (crashed)
        {
            rest = rest[..^CrashedMark.Length];
        }

        // From the last such mark, because a title holds one more often than an address.
        var split = rest.LastIndexOf(TitleThenAddress, StringComparison.Ordinal);

        if (split < 0 || !rest.EndsWith(')', StringComparison.Ordinal))
        {
            return null;
        }

        return new UpstreamTab(index, current, rest[..split], rest[(split + 2)..^1], crashed)
        {
            AddressIsCertain = rest.IndexOf(TitleThenAddress, StringComparison.Ordinal) == split,
            IsolatedContext = context,
        };
    }

    private static string OneLine(string text) =>
        text.Contains('\n', StringComparison.Ordinal) || text.Contains('\r', StringComparison.Ordinal)
            ? text.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal)
            : text;
}
