// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BrowserAI.Clients;

/// <summary>
/// The title the VS Code extension gives a Claude Code conversation, from the first and last 64 KB of its
/// record and Claude Code's own file for a rename.
/// </summary>
/// <remarks>
/// <para>
/// This copies the rule in the extension's <c>extension.js</c> (<c>fetchSessionsInDir</c>, read at 2.1.358),
/// so that BrowserAI calls a conversation what its tab does. The first of these that is not empty: the
/// custom title at the end, in <see cref="ClaudeCodeRecords.TitleFileName"/>, at the start; the AI title at the
/// end, at the start; the last prompt; the summary; the first real prompt; <c>Image</c> or <c>Document</c>.
/// The file matters because Claude Code repeats the title in the record only at the end of a turn, and a
/// long turn puts it further than 64 KB from both ends.
/// </para>
/// <para>
/// The quirks are copied on purpose: a field is found as text, the occurrence that starts last wins, and a
/// value whose closing quote the window cut off is skipped. Two differences: BrowserAI writes three full
/// stops where the extension writes an ellipsis character, and it finds the two titles anywhere in the
/// text, where the extension takes them from whole lines of their own <c>type</c>.
/// </para>
/// </remarks>
internal static partial class ClaudeCodeTitle
{
    /// <summary>How much of each end of a record is read: 64 KB, as the extension does.</summary>
    public const int Window = 64 * 1024;

    /// <summary>The longest first prompt that is kept whole, in characters, as in the extension.</summary>
    public const int PromptWidth = 200;

    /// <summary>Whether <see cref="Of"/> needs the title file: the end of the record holds no custom title, not even an empty one.</summary>
    public static bool AsksTheTitleFile(string tail) => Field(tail, "customTitle") is null;

    /// <summary>The title of a conversation and the rule that gave it, or <see langword="null"/> when nothing names it.</summary>
    /// <param name="head">The record's first <see cref="Window"/> bytes, as UTF-8 text.</param>
    /// <param name="tail">Its last bytes, the same text when the record is no longer than the window.</param>
    /// <param name="titleFile">The title in <see cref="ClaudeCodeRecords.TitleFileName"/>, or <see langword="null"/> when there is none or <see cref="AsksTheTitleFile"/> did not ask for it.</param>
    /// <returns>The title and its source, or <see langword="null"/>.</returns>
    public static (string Title, TitleSource Source)? Of(string head, string tail, string? titleFile)
    {
        ArgumentNullException.ThrowIfNull(head);
        ArgumentNullException.ThrowIfNull(tail);

        // An empty custom title at the end keeps the file from being asked, and hides nothing else.
        if (Field(tail, "customTitle") is { Length: > 0 } custom)
        {
            return (custom, TitleSource.CustomTitle);
        }

        if (titleFile is { Length: > 0 })
        {
            return (titleFile, TitleSource.CustomTitle);
        }

        if (Field(head, "customTitle") is { Length: > 0 } headCustom)
        {
            return (headCustom, TitleSource.CustomTitle);
        }

        if ((Field(tail, "aiTitle") is { Length: > 0 } ai ? ai : Field(head, "aiTitle")) is { Length: > 0 } model)
        {
            return (model, TitleSource.AiTitle);
        }

        if (Field(tail, "lastPrompt") is { Length: > 0 } lastPrompt)
        {
            return (lastPrompt, TitleSource.LastPrompt);
        }

        if (Field(tail, "summary") is { Length: > 0 } summary)
        {
            return (summary, TitleSource.Summary);
        }

        if (FirstPrompt(head) is { Length: > 0 } first)
        {
            return (first, TitleSource.FirstPrompt);
        }

        return ImageOrDocument(head) is { Length: > 0 } attachment ? (attachment, TitleSource.FirstPrompt) : null;
    }

    /// <summary>The value of the last occurrence of a string field, found as text; <see langword="null"/> when no occurrence has its closing quote.</summary>
    internal static string? Field(string text, string key)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(key);

        string? found = null;
        var foundAt = -1;

        foreach (var pattern in (string[])[$"\"{key}\":\"", $"\"{key}\": \""])
        {
            var from = 0;

            while (from <= text.Length)
            {
                var at = text.IndexOf(pattern, from, StringComparison.Ordinal);

                if (at < 0)
                {
                    break;
                }

                var start = at + pattern.Length;
                var index = start;

                while (index < text.Length)
                {
                    if (text[index] is '\\')
                    {
                        index += 2;
                        continue;
                    }

                    if (text[index] is '"')
                    {
                        if (at > foundAt)
                        {
                            found = Unescape(text[start..index]);
                            foundAt = at;
                        }

                        break;
                    }

                    index++;
                }

                from = index + 1;
            }
        }

        return found;
    }

    /// <summary>The first real prompt in a record's first window, cut at <see cref="PromptWidth"/>; a command's name when no prompt is real; or <see langword="null"/>.</summary>
    internal static string? FirstPrompt(string head)
    {
        ArgumentNullException.ThrowIfNull(head);

        string? commandFallback = null;

        foreach (var line in head.Split('\n'))
        {
            if (!IsAUsersLine(line)
                || line.Contains("\"isCompactSummary\":true", StringComparison.Ordinal)
                || line.Contains("\"isCompactSummary\": true", StringComparison.Ordinal))
            {
                continue;
            }

            JsonElement record;

            try
            {
                using var document = JsonDocument.Parse(line);
                record = document.RootElement.Clone();
            }
            catch (JsonException)
            {
                continue;
            }

            if (PromptOf(record, ref commandFallback) is { } prompt)
            {
                return prompt;
            }
        }

        return commandFallback is { Length: > 0 } ? commandFallback : null;
    }

    /// <summary><c>Image</c> or <c>Document</c>, when the first prompt in a record's first window was one.</summary>
    internal static string? ImageOrDocument(string head)
    {
        ArgumentNullException.ThrowIfNull(head);

        foreach (var line in head.Split('\n'))
        {
            if (!IsAUsersLine(line))
            {
                continue;
            }

            if (line.Contains("\"type\":\"image\"", StringComparison.Ordinal) || line.Contains("\"type\": \"image\"", StringComparison.Ordinal))
            {
                return "Image";
            }

            if (line.Contains("\"type\":\"document\"", StringComparison.Ordinal) || line.Contains("\"type\": \"document\"", StringComparison.Ordinal))
            {
                return "Document";
            }
        }

        return null;
    }

    /// <summary>Whether a line is a user's prompt: it carries no tool result, and Claude Code did not write it for itself.</summary>
    private static bool IsAUsersLine(string line) =>
        (line.Contains("\"type\":\"user\"", StringComparison.Ordinal) || line.Contains("\"type\": \"user\"", StringComparison.Ordinal))
        && !line.Contains("\"tool_result\"", StringComparison.Ordinal)
        && !line.Contains("\"isMeta\":true", StringComparison.Ordinal)
        && !line.Contains("\"isMeta\": true", StringComparison.Ordinal);

    /// <summary>The prompt a user record carries, or <see langword="null"/>. Keeps the first command's name for when no prompt is real.</summary>
    private static string? PromptOf(JsonElement record, ref string? commandFallback)
    {
        if (record.ValueKind is not JsonValueKind.Object
            || !record.TryGetProperty("type", out var type) || type.ValueKind is not JsonValueKind.String || type.GetString() is not "user"
            || IsTrue(record, "isMeta") || IsTrue(record, "isCompactSummary")
            || !record.TryGetProperty("message", out var message) || message.ValueKind is not JsonValueKind.Object
            || !message.TryGetProperty("content", out var content))
        {
            return null;
        }

        var texts = new List<string>();

        if (content.ValueKind is JsonValueKind.String)
        {
            texts.Add(content.GetString()!);
        }
        else if (content.ValueKind is JsonValueKind.Array)
        {
            foreach (var block in content.EnumerateArray())
            {
                if (block.ValueKind is not JsonValueKind.Object || !block.TryGetProperty("type", out var blockType) || blockType.ValueKind is not JsonValueKind.String)
                {
                    continue;
                }

                if (blockType.GetString() is "tool_result")
                {
                    return null;
                }

                if (blockType.GetString() is "text" && block.TryGetProperty("text", out var text) && text.ValueKind is JsonValueKind.String)
                {
                    texts.Add(text.GetString()!);
                }
            }
        }

        foreach (var raw in texts)
        {
            var prompt = WithPastesOpened(raw).Replace('\n', ' ').Trim();

            if (prompt.Length is 0)
            {
                continue;
            }

            if (CommandName().Match(prompt) is { Success: true } command)
            {
                if (string.IsNullOrEmpty(commandFallback))
                {
                    commandFallback = command.Groups[1].Value;
                }

                continue;
            }

            if (BashInput().Match(prompt) is { Success: true } bash)
            {
                return "! " + bash.Groups[1].Value.Trim();
            }

            if (NotAPrompt().IsMatch(prompt))
            {
                continue;
            }

            return CutPrompt(prompt);
        }

        return null;
    }

    /// <summary>A prompt cut as the extension cuts a first prompt: to <see cref="PromptWidth"/> characters and three full stops.</summary>
    internal static string CutPrompt(string prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        return prompt.Length > PromptWidth ? Cut(prompt, PromptWidth).Trim() + "..." : prompt;
    }

    private static bool IsTrue(JsonElement record, string name) =>
        record.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True;

    /// <summary>The first characters of a text, never half a surrogate pair.</summary>
    private static string Cut(string text, int width)
    {
        var kept = text[..width];

        return char.IsHighSurrogate(kept[^1]) ? kept[..^1] : kept;
    }

    /// <summary>A JSON string's escapes decoded; the text as it is when it does not parse.</summary>
    private static string Unescape(string value)
    {
        if (!value.Contains('\\', StringComparison.Ordinal))
        {
            return value;
        }

        try
        {
            using var document = JsonDocument.Parse("\"" + value + "\"");
            return document.RootElement.GetString() ?? value;
        }
        catch (JsonException)
        {
            return value;
        }
    }

    /// <summary>A prompt with the marks around each pasted block removed, as the extension shows it.</summary>
    /// <remarks>
    /// A block opens with <c>&lt;pasted_content id="abcd"&gt;</c> and a line break, its id four lower-case hex
    /// digits, and closes with a line holding <c>&lt;/pasted_content id="abcd"&gt;</c>. Up to two line breaks
    /// either side go with the marks (extension 2.1.296).
    /// </remarks>
    private static string WithPastesOpened(string text)
    {
        const string Open = "<pasted_content id=\"";

        var parts = new StringBuilder();
        var blocks = 0;
        var kept = 0;
        var from = 0;

        while (true)
        {
            var at = text.IndexOf(Open, from, StringComparison.Ordinal);

            if (at < 0)
            {
                break;
            }

            var idAt = at + Open.Length;

            if (idAt + 4 > text.Length || !IsAPasteId(text.AsSpan(idAt, 4)) || !text.AsSpan(idAt + 4).StartsWith("\">\n", StringComparison.Ordinal))
            {
                from = idAt;
                continue;
            }

            var id = text.Substring(idAt, 4);
            var bodyAt = idAt + 4 + 3;
            var close = $"</pasted_content id=\"{id}\">";
            var closeAt = text.IndexOf("\n" + close, bodyAt - 1, StringComparison.Ordinal) + 1;

            if (closeAt is 0)
            {
                break;
            }

            var before = at;

            for (var step = 0; step < 2 && before > kept && text[before - 1] is '\n'; step++)
            {
                before--;
            }

            if (before > kept)
            {
                _ = parts.Append(text, kept, before - kept);
            }

            _ = parts.Append(text, bodyAt, Math.Max(0, closeAt - 1 - bodyAt));
            blocks++;

            kept = closeAt + close.Length;

            for (var step = 0; step < 2 && kept < text.Length && text[kept] is '\n'; step++)
            {
                kept++;
            }

            from = kept;
        }

        if (blocks is 0)
        {
            return text;
        }

        if (kept < text.Length)
        {
            _ = parts.Append(text, kept, text.Length - kept);
        }

        return parts.ToString();
    }

    private static bool IsAPasteId(ReadOnlySpan<char> id)
    {
        foreach (var character in id)
        {
            if (character is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The record of a slash command.</summary>
    [GeneratedRegex("<command-name>(.*?)</command-name>", RegexOptions.CultureInvariant)]
    private static partial Regex CommandName();

    /// <summary>A line typed with <c>!</c>: the extension shows it after an exclamation mark.</summary>
    [GeneratedRegex(@"<bash-input>([\s\S]*?)</bash-input>", RegexOptions.CultureInvariant)]
    private static partial Regex BashInput();

    /// <summary>Text Claude Code wrote into a user record itself: a tag first, or an interruption.</summary>
    [GeneratedRegex(@"^(?:\s*<[a-z][\w-]*[\s>]|\[Request interrupted by user[^\]]*\])", RegexOptions.CultureInvariant)]
    private static partial Regex NotAPrompt();
}

/// <summary>Which rule named a conversation. The log says this and not the title.</summary>
internal enum TitleSource
{
    /// <summary>A title the person gave it.</summary>
    CustomTitle,

    /// <summary>A title the model gave it.</summary>
    AiTitle,

    /// <summary>The last prompt Claude Code recorded.</summary>
    LastPrompt,

    /// <summary>A summary Claude Code wrote.</summary>
    Summary,

    /// <summary>The first real prompt, or the attachment it was.</summary>
    FirstPrompt,
}
