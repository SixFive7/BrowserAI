// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using ModelContextProtocol.Protocol;
using static BrowserAI.Sessions.CallArguments;

namespace BrowserAI.Sessions;

/// <summary>
/// How a tool name that a model read in a snapshot becomes a name the child answers to.
/// </summary>
/// <remarks>
/// <para>
/// Matched on the wire name, which is what the child is called with. <c>annotations.title</c> holds
/// the page's own name for the tool, and is read only to say what went wrong when no wire name
/// matches.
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
    /// <remarks>
    /// The page writes the title, and can cut it in the middle of a character. Such a title counts as none,
    /// because an exception here costs the caller every tool of the page.
    /// </remarks>
    public static IReadOnlyList<PageTool> In(JsonObject? result)
    {
        var found = new List<PageTool>();

        foreach (var tool in result?["tools"] as JsonArray ?? [])
        {
            if (tool is not JsonObject definition
                || WireJson.Text(WireJson.Member(definition, "name")) is not { } name
                || !name.StartsWith(WirePrefix, StringComparison.Ordinal))
            {
                continue;
            }

            found.Add(new PageTool(name, WireJson.Text(WireJson.Member(WireJson.Member(definition, "annotations"), "title"))));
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
    /// when it does not say for certain. No tool gives it as data.
    /// </summary>
    /// <remarks>
    /// A page writes its own title and its own address, and either can hold the mark that stands
    /// between the two on the line. Then no reading of the line is safe: a page could give itself the
    /// address of another one.
    /// </remarks>
    public static string? CurrentTabUrl(string? tabs) =>
        UpstreamTab.ParseList(tabs ?? string.Empty).Find(static tab => tab.IsCurrent) is { AddressIsCertain: true, Url.Length: > 0 } current
            ? current.Url
            : null;

    private static bool IsKept(char character) =>
        char.IsAsciiLetterOrDigit(character) || character is '_' or '-';

    /// <summary>The upstream tool that says which page a page tool would run in.</summary>
    /// <remarks>
    /// A name and an argument value of upstream's own, not a schema. When upstream renames the
    /// tool, the snapshot diff says so.
    /// </remarks>
    private const string TabsTool = "browser_tabs";

    /// <inheritdoc cref="TabsTool"/>
    private const string TabsList = "list";

    /// <summary>
    /// Turns a <c>browserai_page_tool</c> call into the <c>tools/call</c> for the session's child,
    /// or into a refusal.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Asked of the live tab at every call and never cached, because after a navigation the same
    /// name is another page's code. The page is checked before the name, because a caller whose tab
    /// has moved must hear that and not that the tool is missing.
    /// </para>
    /// <para>
    /// The page's arguments go to the child as they are, because their schema is the page's.
    /// </para>
    /// </remarks>
    public static async Task<PageToolResolution> ResolvePageToolAsync(
        LiveSession live,
        JsonObject? arguments,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(live);

        string name;
        string? page;
        JsonNode? sending;

        try
        {
            name = Required(arguments, SessionToolSurface.NameParameter);
            page = Optional(arguments, SessionToolSurface.PageParameter);
            sending = ArgumentObject(arguments);
        }
        catch (SessionToolException wrongShape)
        {
            return PageToolResolution.Refused(wrongShape.Message);
        }

        var listed = await live.Child.AskAsync(RequestMethods.ToolsList, new JsonObject(), cancellationToken).ConfigureAwait(false);

        if (listed.Response?.Result is not JsonObject list)
        {
            return PageToolResolution.Refused(
                SessionErrors.PageToolIsNotOnThePage(name, []));
        }

        var present = In(list);

        if (page is { Length: > 0 } expected)
        {
            // Playwright asks every tab for its title, and a tab whose script never ends does not answer. The session's
            // later calls wait behind this one, also the one that would close that tab.
            using var limit = new CancellationTokenSource(SessionToolSurface.PageToolBudget, clock);
            using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);

            string? listing;

            try
            {
                var tabs = await live.Child.AskAsync(
                    RequestMethods.ToolsCall,
                    new JsonObject
                    {
                        ["name"] = TabsTool,
                        ["arguments"] = new JsonObject { ["action"] = TabsList },
                    },
                    either.Token).ConfigureAwait(false);

                listing = WireJson.TextOf(tabs.Response?.Result);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return PageToolResolution.Refused(SessionErrors.PageToolCurrentPageIsUnknown(
                    name,
                    expected,
                    string.Create(CultureInfo.InvariantCulture, $"nothing within {SessionToolSurface.PageToolBudget.TotalSeconds:F0} seconds, so one of the tabs may hang")));
            }

            if (CurrentTabUrl(listing) is not { } actual)
            {
                return PageToolResolution.Refused(
                    SessionErrors.PageToolCurrentPageIsUnknown(
                        name,
                        expected,
                        listing is { Length: > 0 } said ? $"\"{said}\"" : "it said nothing this build could read"));
            }

            if (!string.Equals(actual, expected, StringComparison.Ordinal))
            {
                return PageToolResolution.Refused(SessionErrors.PageToolPageHasMoved(name, expected, actual));
            }
        }

        var wanted = WireNameFor(name);
        var matches = present.Where(tool => WireNameMatches(tool.WireName, wanted)).ToList();

        if (matches.Count is 0)
        {
            // Only when the rule found nothing: the tool is there under the page's own name, so
            // upstream has changed how it builds the wire names.
            var titled = present.Where(tool => string.Equals(tool.Title, name, StringComparison.Ordinal)).ToList();

            return PageToolResolution.Refused(
                titled is [var only]
                    ? SessionErrors.PageToolNameDoesNotFollowTheRule(name, wanted, only.WireName)
                    : SessionErrors.PageToolIsNotOnThePage(name, present));
        }

        if (matches.Count > 1)
        {
            return PageToolResolution.Refused(SessionErrors.PageToolIsAmbiguous(name, matches));
        }

        return PageToolResolution.Forwarding(
            name,
            matches[0].WireName,
            new JsonObject
            {
                ["name"] = matches[0].WireName,
                ["arguments"] = sending,
            });
    }
}
