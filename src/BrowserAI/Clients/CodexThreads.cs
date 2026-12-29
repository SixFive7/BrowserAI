// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;

namespace BrowserAI.Clients;

/// <summary>What a Codex thread is called, from Codex's own files.</summary>
/// <remarks>
/// <c>session_index.jsonl</c> in Codex's home gets a line <c>{"id":...,"thread_name":...,"updated_at":...}</c> each
/// time a thread is named, and the last one counts. A thread it does not name is called by its first
/// message, from the state database (<see cref="CodexState"/>) or from its rollout
/// (<see cref="FirstMessage"/>). Checked with Codex 0.162.0; undocumented, and any release may change it.
/// </remarks>
internal static class CodexThreads
{
    /// <summary>How much of a rollout's start is read for the thread's first message.</summary>
    /// <remarks>
    /// With Codex 0.162.0 the first message began about 100 KB in, after Codex's and the project's instructions.
    /// The bound is ten times that, because the project's instructions can be longer.
    /// </remarks>
    public const int RolloutHead = 1024 * 1024;

    /// <summary>The thread's rollout, <c>&lt;home&gt;\sessions\&lt;year&gt;\&lt;month&gt;\&lt;day&gt;\rollout-&lt;time&gt;-&lt;thread&gt;.jsonl</c>.</summary>
    /// <param name="home">Codex's home.</param>
    /// <param name="threadId">The thread, a session id in form, so the pattern holds no wildcard of its own.</param>
    /// <param name="filesUnder">How the files under a folder are found by a pattern.</param>
    /// <returns>The first in ordinal order, or <see langword="null"/>.</returns>
    public static string? RolloutOf(string home, string threadId, Func<string, string, IReadOnlyList<string>> filesUnder)
    {
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(threadId);
        ArgumentNullException.ThrowIfNull(filesUnder);

        var found = filesUnder(Path.Combine(home, "sessions"), $"rollout-*-{threadId}.jsonl");

        return found.Count > 0 ? found[0] : null;
    }

    /// <summary>The first message a person sent in a thread, from the start of its rollout.</summary>
    /// <remarks>
    /// That is the first <c>event_msg</c> record whose <c>item_completed</c> payload carries a <c>UserMessage</c>
    /// with text. The <c>user</c>-role message before it is not the person's: Codex 0.162.0 writes the project's
    /// instructions and environment there. A record that does not parse is passed over.
    /// </remarks>
    /// <param name="head">The rollout's first <see cref="RolloutHead"/> bytes, as UTF-8 text.</param>
    /// <returns>The message, or <see langword="null"/>; and whether the last record was cut short, so that a second read may find more.</returns>
    internal static (string? Message, bool Torn) FirstMessage(string head)
    {
        ArgumentNullException.ThrowIfNull(head);

        var lines = head.Split('\n');

        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].Trim();

            // Skips parsing the tens of kilobytes of instructions that come first.
            if (line.Length is 0 || !line.Contains("\"UserMessage\"", StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                using var document = JsonDocument.Parse(line);

                if (MessageIn(document.RootElement) is { } message)
                {
                    return (message, false);
                }
            }
            catch (JsonException)
            {
                if (index == lines.Length - 1)
                {
                    return (null, true);
                }
            }
        }

        return (null, false);
    }

    private static string? MessageIn(JsonElement record)
    {
        if (record.ValueKind is not JsonValueKind.Object
            || Text(record, "type") is not "event_msg"
            || !record.TryGetProperty("payload", out var payload) || payload.ValueKind is not JsonValueKind.Object
            || Text(payload, "type") is not "item_completed"
            || !payload.TryGetProperty("item", out var item) || item.ValueKind is not JsonValueKind.Object
            || Text(item, "type") is not "UserMessage"
            || !item.TryGetProperty("content", out var content) || content.ValueKind is not JsonValueKind.Array)
        {
            return null;
        }

        var texts = new List<string>();

        foreach (var part in content.EnumerateArray())
        {
            if (part.ValueKind is JsonValueKind.Object && Text(part, "type") is "text" && Text(part, "text") is { Length: > 0 } text)
            {
                texts.Add(text);
            }
        }

        var joined = string.Join("\n", texts);

        return string.IsNullOrWhiteSpace(joined) ? null : joined;
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String ? value.GetString() : null;
    /// <summary>The name a thread was last given, or <see langword="null"/> when Codex's index has none.</summary>
    /// <remarks>The last line can be read half appended, so when it does not parse the file is read once more.</remarks>
    /// <param name="home">Codex's home.</param>
    /// <param name="threadId">The thread.</param>
    /// <param name="readAll">How a whole file is read.</param>
    /// <returns>The name, or <see langword="null"/>.</returns>
    public static async Task<string?> NameOfAsync(string home, string threadId, Func<string, Task<string?>> readAll)
    {
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(threadId);
        ArgumentNullException.ThrowIfNull(readAll);

        var path = Path.Combine(home, "session_index.jsonl");

        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (await readAll(path).ConfigureAwait(false) is not { } text)
            {
                return null;
            }

            string? name = null;
            var tornAtTheEnd = false;

            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();

                if (line.Length is 0)
                {
                    continue;
                }

                try
                {
                    using var document = JsonDocument.Parse(line);
                    var entry = document.RootElement;

                    tornAtTheEnd = false;

                    if (entry.ValueKind is JsonValueKind.Object
                        && entry.TryGetProperty("id", out var id) && id.ValueKind is JsonValueKind.String
                        && string.Equals(id.GetString(), threadId, StringComparison.OrdinalIgnoreCase)
                        && entry.TryGetProperty("thread_name", out var named) && named.ValueKind is JsonValueKind.String)
                    {
                        name = named.GetString();
                    }
                }
                catch (JsonException)
                {
                    tornAtTheEnd = true;
                }
            }

            if (!tornAtTheEnd || attempt is 1)
            {
                return name is { Length: > 0 } ? name : null;
            }
        }

        return null;
    }
}
