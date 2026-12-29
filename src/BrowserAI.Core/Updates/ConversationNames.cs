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

/// <summary>
/// One VS Code window: the extension host that started the Claude Code of a relay's client. Two
/// windows on one folder are two groups with one label, which is what the person sees too.
/// </summary>
/// <param name="Key">What tells one window from another: the extension host's pid and creation time, as the relay read them.</param>
/// <param name="Folder">The folder the window has open, which is the folder the relay runs in, or <see langword="null"/>.</param>
internal sealed record ClientWindow(string Key, string? Folder)
{
    /// <summary>What a page calls the window. Every relay of this build sends its folder, so the form without one is a guard.</summary>
    public string Label() => ClientFolder.NameOf(Folder) is { } name ? $"VS Code window on {name}" : "VS Code window";
}

/// <summary>What BrowserAI's pages call a client: one wording on every page.</summary>
internal static class ClientNames
{
    /// <summary>What a client that gave no name is called.</summary>
    public const string Unnamed = "unnamed client";

    /// <summary>A client's name and version, its name alone, or <see cref="Unnamed"/>. A version without a name says nothing, so it is left out.</summary>
    public static string Of(string? name, string? version) =>
        (name, version) switch
        {
            ({ Length: > 0 }, { Length: > 0 }) => $"{name} {version}",
            ({ Length: > 0 }, _) => name,
            _ => Unnamed,
        };
}

/// <summary>What BrowserAI calls a client's folder in a label.</summary>
internal static class ClientFolder
{
    /// <summary>The folder's last part, or the whole of it for a drive's root.</summary>
    public static string? NameOf(string? folder)
    {
        if (folder is not { Length: > 0 })
        {
            return null;
        }

        var trimmed = folder.TrimEnd('\\', '/');
        var name = Path.GetFileName(trimmed);

        return name is { Length: > 0 } ? name : folder;
    }

    /// <summary>
    /// What a conversation without a title is called, before its folder. Not <i>new conversation</i>:
    /// in the update toast that reads as an instruction to start one.
    /// </summary>
    public const string UnnamedConversation = "unnamed conversation";

    /// <summary>
    /// BrowserAI's words for a conversation it could not name: <i>&lt;what&gt; in &lt;folder&gt;</i>.
    /// Every relay of this build sends its folder, so the form without one is a guard.
    /// </summary>
    public static ConversationName Unnamed(string what, string? folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(what);

        return new ConversationName(NameOf(folder) is { } name ? $"{what} in {name}" : what, IsTitle: false);
    }
}
