// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.Sessions;

namespace BrowserAI.App.Page;

/// <summary>
/// The card on <i>Your AI apps</i> with the switch for code of an agent's own (<see cref="OwnCodeSwitch"/>), and
/// what a click on it came to.
/// </summary>
/// <remarks>
/// A card of its own, because it shows and works also while the apps are read, and when they or BrowserAI's
/// other settings cannot be read.
/// </remarks>
internal static class OwnCodeContent
{
    /// <summary>What a click on the switch asks the background for.</summary>
    public const string Action = "own-code";

    /// <summary>The switch's name. A refused call sends the person to it by this name.</summary>
    public const string Label = "Let agents run their own code on this PC";

    /// <summary>What the switch allows, and what that can lead to.</summary>
    public const string Allows =
        "This is Playwright's tool browser_run_code_unsafe. Its code runs as a program of yours, with all your files and the network, also when an app keeps its agent in a closed space or asks you before each command. A web page can mislead an agent into using it. While the switch is off, BrowserAI refuses the tool, and every other tool works.";

    /// <summary>The card, or nothing before the switch was read.</summary>
    public static string Card(OwnCodeReading? reading)
    {
        if (reading is not { } read)
        {
            return string.Empty;
        }

        var html = new StringBuilder("<section class=\"card settings-card\" id=\"own-code\"><h2>Code outside the page</h2>\n<div class=\"setting\">")
            .Append(PageContent.Switch("b-own-code", Action, Label, read.On))
            .Append("<p class=\"small\">").Append(PageContent.Text(Allows)).Append("</p></div>\n");

        if (read.Unread is { } why)
        {
            _ = html.Append("<p>BrowserAI could not read this switch, so it counts as off. Switching it on writes it anew.</p>\n");
            PageContent.AppendDetails(html, "d-own-code", why);
        }

        return html.Append("</section>\n").ToString();
    }

    /// <summary>What a click came to: the switch as it reads after the write, which decides, and why the write failed when it did.</summary>
    /// <param name="asked">What the click asked for.</param>
    /// <param name="read">The switch as it reads now.</param>
    /// <param name="failure">Why the switch could not be written, or <see langword="null"/>.</param>
    public static PageNote Note(bool asked, OwnCodeReading read, string? failure) =>
        read.On != asked || failure is not null
            ? new PageNote($"BrowserAI could not switch that {(asked ? "on" : "off")}. {(read.On ? "It is on." : read.Unread is null ? "It is off." : "It counts as off for as long as BrowserAI cannot read it.")}", failure ?? read.Unread)
            : new PageNote(asked
                ? "Agents may run their own code on this PC now, in every open session too."
                : "Agents may not run their own code on this PC any more, in no open session either. Code that runs already goes on to its end.");
}
