// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;

namespace BrowserAI.Sessions;

/// <summary>
/// One tab as <c>browser_tabs</c> lists it: <c>- N: (current) [title]</c>, the address in
/// parentheses, <c>[crashed]</c>, with both marks optional (<c>renderTabsMarkdown</c> in
/// <c>playwright-core</c> 1.64.0-alpha). Any other line is no tab.
/// </summary>
internal sealed record UpstreamTab(int Index, bool IsCurrent, string Title, string Url, bool Crashed)
{
    private const string CurrentMark = " (current)";
    private const string CrashedMark = " [crashed]";

    // In two halves, because DocumentationLinkTests reads .cs files too and would take the whole
    // for a Markdown link.
    private const string TitleThenAddress = "]" + "(";

    /// <summary>The tab as upstream spells it, on one line whatever its title holds.</summary>
    public string Line =>
        $"- {Index.ToString(CultureInfo.InvariantCulture)}:{(IsCurrent ? CurrentMark : string.Empty)} [{OneLine(Title)}{TitleThenAddress}{OneLine(Url)}){(Crashed ? CrashedMark : string.Empty)}";

    /// <summary>
    /// Whether the line can be read in one way only. A title and an address are the page's own, and
    /// when one of them holds the mark between the two, nobody can tell where the address begins.
    /// </summary>
    public bool AddressIsCertain { get; init; } = true;

    /// <summary>The tabs of a <c>browser_tabs</c> answer.</summary>
    /// <remarks>
    /// An answer can hold two lists, when a tab changed while it was built (<c>playwright-core</c>
    /// 1.67.0-alpha-2026-12-17). Each counts from 0, so a tab 0 starts the later list and the
    /// earlier one is dropped.
    /// </remarks>
    public static List<UpstreamTab> ParseList(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var tabs = new List<UpstreamTab>();

        foreach (var raw in text.Split('\n'))
        {
            if (Parse(raw.TrimEnd('\r')) is { } tab)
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
        };
    }

    private static string OneLine(string text) =>
        text.Contains('\n', StringComparison.Ordinal) || text.Contains('\r', StringComparison.Ordinal)
            ? text.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal)
            : text;
}
