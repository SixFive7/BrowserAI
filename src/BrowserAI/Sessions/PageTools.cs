// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Text.Json.Nodes;

namespace BrowserAI.Sessions;

/// <summary>
/// One tool that the page in a session's current tab offers, as the child's <c>tools/list</c> gives
/// it.
/// </summary>
/// <param name="WireName">
/// The name the child answers to: <c>webmcp_</c> and a cleaned copy of what the page called the
/// tool.
/// </param>
/// <param name="Title">
/// The page's own title for the tool, and the tool's name when the page set none.
/// </param>
internal sealed record PageTool(string WireName, string? Title);

/// <summary>
/// What one <c>browserai_page_tool</c> call became: the <c>tools/call</c> to forward, or a refusal.
/// </summary>
/// <param name="Name">The page's own name for the tool, as the caller typed it.</param>
/// <param name="WireName">The name the child is asked for.</param>
/// <param name="Call">The <c>tools/call</c> parameters, when there is a call to make.</param>
/// <param name="Refusal">What the caller is told when there is none.</param>
internal sealed record PageToolResolution(string Name, string WireName, JsonObject? Call, string? Refusal)
{
    public static PageToolResolution Refused(string refusal) =>
        new(string.Empty, string.Empty, null, refusal);

    public static PageToolResolution Forwarding(string name, string wireName, JsonObject call) =>
        new(name, wireName, call, null);
}

/// <summary>
/// How a tool name that a model read in a snapshot becomes a name the child answers to.
/// </summary>
/// <remarks>
/// <para>
/// Matched on the wire name and not on <c>annotations.title</c>: the title is the page's own title
/// when it sets one, while a snapshot prints the tool's name (<c>@playwright/mcp</c> 0.0.82).
/// </para>
/// <para>
/// Resolved again at every call. The child lists the tools of the current tab only, and after a
/// navigation the same name can belong to another page's code.
/// </para>
/// </remarks>
internal static class PageTools
{
    /// <summary>What upstream puts in front of every page tool's name.</summary>
    public const string WirePrefix = "webmcp_";

    /// <summary>
    /// Upstream's mark on the current tab in a <c>browser_tabs</c> answer. A single tab carries it
    /// too (<c>@playwright/mcp</c> 0.0.82).
    /// </summary>
    public const string CurrentTabMarker = "(current)";

    /// <summary>
    /// Where upstream's <c>sanitizeToolName</c> cuts a name, in UTF-16 code units, which is also
    /// what a .NET string counts.
    /// </summary>
    public const int SanitisedMaximumLength = 64;

    /// <summary>What upstream falls back to when cleaning leaves nothing.</summary>
    public const string SanitisedFallback = "tool";

    /// <summary>The name the child answers to, for a page tool's own name.</summary>
    public static string WireNameFor(string pageToolName)
    {
        ArgumentNullException.ThrowIfNull(pageToolName);

        var sanitised = new StringBuilder(pageToolName.Length);

        foreach (var character in pageToolName)
        {
            sanitised.Append(IsKept(character) ? character : '_');
        }

        var cut = sanitised.Length > SanitisedMaximumLength
            ? sanitised.ToString(0, SanitisedMaximumLength)
            : sanitised.ToString();

        return WirePrefix + (cut.Length is 0 ? SanitisedFallback : cut);
    }

    /// <summary>
    /// Whether a wire name is the expected one, or one with upstream's number behind it.
    /// </summary>
    /// <remarks>
    /// Two tools of a page whose names collide become <c>webmcp_twin</c> and <c>webmcp_twin_2</c>.
    /// Both match, and the caller is told that the name is ambiguous.
    /// </remarks>
    public static bool WireNameMatches(string? wireName, string expected)
    {
        ArgumentNullException.ThrowIfNull(expected);

        if (wireName is null)
        {
            return false;
        }

        if (string.Equals(wireName, expected, StringComparison.Ordinal))
        {
            return true;
        }

        if (wireName.Length <= expected.Length + 1
            || !wireName.StartsWith(expected, StringComparison.Ordinal)
            || wireName[expected.Length] is not '_')
        {
            return false;
        }

        var suffix = wireName[(expected.Length + 1)..];

        return suffix.All(char.IsAsciiDigit) && suffix[0] is not '0';
    }

    /// <summary>
    /// Every page tool in a child's <c>tools/list</c> result. The prefix is the only thing that
    /// tells one from a static tool.
    /// </summary>
    public static IReadOnlyList<PageTool> In(JsonObject? result)
    {
        var found = new List<PageTool>();

        foreach (var tool in result?["tools"] as JsonArray ?? [])
        {
            if (tool is not JsonObject definition
                || (definition["name"] as JsonValue)?.GetValueKind() is not System.Text.Json.JsonValueKind.String
                || definition["name"]!.GetValue<string>() is not { } name
                || !name.StartsWith(WirePrefix, StringComparison.Ordinal))
            {
                continue;
            }

            var title = (definition["annotations"] as JsonObject)?["title"];

            found.Add(new PageTool(
                name,
                title?.GetValueKind() is System.Text.Json.JsonValueKind.String ? title.GetValue<string>() : null));
        }

        return found;
    }

    /// <summary>
    /// How a refusal writes a page tool: with both names, because only one of the two may be what
    /// the caller read in the snapshot.
    /// </summary>
    public static string Describe(PageTool tool)
    {
        ArgumentNullException.ThrowIfNull(tool);

        return tool.Title is { Length: > 0 } title
            ? $"'{title}' (on the wire as {tool.WireName})"
            : tool.WireName;
    }

    /// <summary>
    /// The address of the current tab, read from the answer of <c>browser_tabs</c>, or <c>null</c>
    /// when no line names it. No tool gives it as data.
    /// </summary>
    /// <remarks>
    /// The address begins at the last link mark on the line, because the title before it is the
    /// page's own text and may hold one too. A page could otherwise put a false address there.
    /// </remarks>
    public static string? CurrentTabUrl(string? tabs)
    {
        foreach (var line in (tabs ?? string.Empty).Split('\n'))
        {
            var trimmed = line.TrimEnd('\r', ' ');

            if (!trimmed.Contains(CurrentTabMarker, StringComparison.Ordinal) || !trimmed.EndsWith(')', StringComparison.Ordinal))
            {
                continue;
            }

            var opened = trimmed.LastIndexOf("](", StringComparison.Ordinal);

            if (opened < 0)
            {
                continue;
            }

            var url = trimmed[(opened + 2)..^1];

            if (url.Length is not 0)
            {
                return url;
            }
        }

        return null;
    }

    private static bool IsKept(char character) =>
        char.IsAsciiLetterOrDigit(character) || character is '_' or '-';
}
