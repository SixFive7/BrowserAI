// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrowserAI.Protocol;
using BrowserAI.Sessions;

namespace BrowserAI.Proxy;

/// <summary>What an agent is told behind Playwright's answer when an action ran out of time and may have been done all the same.</summary>
/// <remarks>
/// <para>
/// Playwright's limit counts until it knows how an action ended, so a click can reach the page and still be answered with
/// a <c>TimeoutError</c>. An agent that repeats it without a look would press the button twice.
/// </para>
/// <para>
/// For the mouse the answer's own log says whether it came that far. A button that something covers never does, so that
/// answer gets no note. For text and choices the log does not say it. An answer without a log of the action is about what
/// came after it: Playwright reads the page once more before it answers, and a busy page lets that run out of time too.
/// </para>
/// <para>
/// Playwright writes each line of that log in the codes with which a terminal shows it dimmed, so a line begins and ends
/// with one.
/// </para>
/// </remarks>
internal static partial class UnfinishedAction
{
    /// <summary>The note.</summary>
    public static string Text { get; } = string.Create(
        CultureInfo.InvariantCulture,
        $"Playwright gave up after {SessionTimes.ActionLimit.TotalSeconds:F0} seconds, and this may have been done all the same. Look at the page before you do it again.");

    /// <summary>The tools that use the mouse on something. A page can act on a mouse that only comes over it, too.</summary>
    public static FrozenSet<string> Mouse { get; } = ["browser_click", "browser_drag", "browser_drop", "browser_hover"];

    /// <summary>The tools that put something into a field.</summary>
    public static FrozenSet<string> Fields { get; } = ["browser_type", "browser_fill_form", "browser_select_option"];

    /// <summary>The note for one answer, or <see langword="null"/> when there is nothing to say.</summary>
    /// <param name="tool">The tool that was called.</param>
    /// <param name="result">The answer of the browser's server.</param>
    public static string? NoteBehind(string tool, JsonNode? result)
    {
        ArgumentNullException.ThrowIfNull(tool);

        var mouse = Mouse.Contains(tool);

        if ((!mouse && !Fields.Contains(tool))
            || result is not JsonObject answer
            || WireJson.Value<bool>(answer["isError"]) is not true
            || answer["content"] is not JsonArray { Count: > 0 } content
            || WireJson.Text((content[0] as JsonObject)?["text"]) is not { } said
            || !RanOutOfTime().IsMatch(said))
        {
            return null;
        }

        return !mouse || ReachedThePage().IsMatch(said) || !LooksForItsTarget().IsMatch(said) ? Text : null;
    }

    /// <summary>The first lines of Playwright's answer (<c>@playwright/mcp</c> 0.0.88). A page's own words can only stand behind them.</summary>
    [GeneratedRegex(@"\A### Error\r?\nTimeoutError: [^\n]*Timeout \d+ms exceeded", RegexOptions.CultureInvariant)]
    private static partial Regex RanOutOfTime();

    /// <summary>The line that Playwright writes into the log of an action just before it moves the mouse.</summary>
    [GeneratedRegex(@"^(?:\x1B\[\d+m)* *(?:-|\d+ \u00D7) performing [^\n]+ action(?:\x1B\[\d+m)*\r?$", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex ReachedThePage();

    /// <summary>A line of the log of an action itself, from before the mouse moves.</summary>
    [GeneratedRegex(@"^(?:\x1B\[\d+m)* *(?:-|\d+ \u00D7) (?:waiting for|attempting) ", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex LooksForItsTarget();
}
