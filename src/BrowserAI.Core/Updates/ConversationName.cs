// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Updates;

/// <summary>What a person sees one conversation of a client called, as the background read it.</summary>
/// <remarks>
/// A title is what a person typed or what a model wrote about it, so it appears on the page and in
/// the update toast only. No log, record or answer carries one.
/// </remarks>
/// <param name="Text">The words.</param>
/// <param name="IsTitle">
/// Whether they are the conversation's own title, which is shown in quotes. Otherwise they are
/// BrowserAI's words for a conversation it could not name.
/// </param>
internal sealed record ConversationName(string Text, bool IsTitle)
{
    /// <summary>
    /// The most a Claude Code tab in VS Code shows of a title, in characters, read in the extension at
    /// 2.1.292. The toast cuts a title the same way, so it names what the tab says.
    /// </summary>
    public const int TabWidth = 25;

    /// <summary>
    /// A title as one line, or <see langword="null"/> when nothing is left of it. A title can be a
    /// prompt with line breaks and tabs, which would break the toast's line.
    /// </summary>
    public static ConversationName? Titled(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var line = new System.Text.StringBuilder(text.Length);
        var gap = false;

        foreach (var character in text)
        {
            if (char.IsWhiteSpace(character) || char.IsControl(character))
            {
                gap = true;
                continue;
            }

            if (gap && line.Length > 0)
            {
                _ = line.Append(' ');
            }

            gap = false;
            _ = line.Append(character);
        }

        return line.Length > 0 ? new ConversationName(line.ToString(), IsTitle: true) : null;
    }

    /// <summary>The name as a page shows it.</summary>
    public string Shown() => IsTitle ? $"\"{Text}\"" : Text;

    /// <summary>The name as the toast shows it: a title cut as a VS Code tab cuts it.</summary>
    public string ShownAsATab() => IsTitle ? $"\"{Cut(Text)}\"" : Text;

    internal static string Cut(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (text.Length <= TabWidth)
        {
            return text;
        }

        var kept = TabWidth - 1;

        // Never half a surrogate pair: the character it begins goes with the cut.
        if (char.IsHighSurrogate(text[kept - 1]))
        {
            kept--;
        }

        return text[..kept] + "...";
    }
}
