// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Updates;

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
