// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using System.Text.Json;
using BrowserAI.Relay;

namespace BrowserAI.Clients;

/// <summary>
/// Where Claude Code keeps what BrowserAI reads to name a conversation: its file per running process,
/// each session's record, and its file for a session a person renamed.
/// </summary>
/// <remarks>
/// <para>
/// All of it is undocumented and may change in any release, so a read that fails answers
/// <see langword="null"/> and the caller falls back. Checked with Claude Code 2.1.288 to 2.1.358;
/// internals/kb/mcp/protocol.md says how to check it again.
/// </para>
/// <list type="bullet">
/// <item><c>&lt;config&gt;\sessions\&lt;pid&gt;.json</c>: every mode of Claude Code writes it and deletes it
/// at its exit, and its <c>sessionId</c> follows the live conversation through <c>/clear</c> and a resume. A
/// secret <c>.key</c> file lies beside it, so this class composes exactly that one name and never lists
/// the folder.</item>
/// <item><c>&lt;config&gt;\projects\&lt;slug&gt;\&lt;id&gt;.jsonl</c>: a session's record. It does not exist
/// before the first prompt.</item>
/// <item><c>&lt;config&gt;\projects\&lt;slug&gt;\&lt;id&gt;\custom-title.json</c>: the title a person gave the
/// session, in <c>customTitle</c>. The VS Code extension 2.1.358 reads it; 2.1.296 did not.</item>
/// </list>
/// </remarks>
internal static class ClaudeCodeRecords
{
    /// <summary>The longest slug before Claude Code cuts it and adds a hash of the whole path (VS Code extension 2.1.296).</summary>
    public const int SlugWidth = 200;

    /// <summary>Claude Code's file for a session a person renamed, in a folder named after the session beside its record.</summary>
    public const string TitleFileName = "custom-title.json";

    /// <summary>The session and folder that the client's per-process file names, or <see langword="null"/> when the file is not the client's.</summary>
    /// <remarks>
    /// Windows reuses pids, so the file counts only when its <c>procStart</c> is the creation time of the client
    /// that started the relay. Claude Code rewrites the file at every change of its status, so a read can meet
    /// it half written; a parse that fails is tried once more.
    /// </remarks>
    /// <param name="config">Claude Code's configuration folder.</param>
    /// <param name="clientPid">The client's pid.</param>
    /// <param name="clientStarted">The client's creation time, as a Windows FILETIME.</param>
    /// <param name="readAll">How a whole file is read.</param>
    /// <returns>The session id and the folder Claude Code runs in, or <see langword="null"/>.</returns>
    public static async Task<(string SessionId, string? Folder)?> FromProcessFileAsync(string config, int clientPid, long clientStarted, Func<string, Task<string?>> readAll)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(readAll);

        var path = Path.Combine(config, "sessions", clientPid.ToString(CultureInfo.InvariantCulture) + ".json");

        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (await readAll(path).ConfigureAwait(false) is not { } text)
            {
                return null;
            }

            try
            {
                using var document = JsonDocument.Parse(text);
                var file = document.RootElement;

                if (file.ValueKind is not JsonValueKind.Object || !TheClients(file, clientStarted))
                {
                    return null;
                }

                if (!file.TryGetProperty("sessionId", out var id) || id.ValueKind is not JsonValueKind.String || SessionIds.Valid(id.GetString()) is not { } sessionId)
                {
                    return null;
                }

                var folder = file.TryGetProperty("cwd", out var cwd) && cwd.ValueKind is JsonValueKind.String ? cwd.GetString() : null;

                return (sessionId, folder);
            }
            catch (JsonException)
            {
                // Read half written: once more, and then the next source.
            }
        }

        return null;
    }

    /// <summary>Where a session's record is, or <see langword="null"/> when it has none yet.</summary>
    /// <remarks>
    /// When the folder the slug names is not there, every project folder is searched: a session id is unique,
    /// and the slug's rule is Claude Code's to change.
    /// </remarks>
    /// <param name="config">Claude Code's configuration folder.</param>
    /// <param name="sessionId">The session, a valid id.</param>
    /// <param name="folder">The folder Claude Code runs in, which the slug is made of, or <see langword="null"/>.</param>
    /// <param name="foldersIn">How the folders inside a folder are listed.</param>
    /// <returns>The record's path, or <see langword="null"/>.</returns>
    public static string? RecordOf(string config, string sessionId, string? folder, Func<string, IReadOnlyList<string>> foldersIn)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(foldersIn);

        var projects = Path.Combine(config, "projects");
        var name = sessionId + ".jsonl";

        if (folder is { Length: > 0 })
        {
            var project = Path.Combine(projects, Slug(folder));

            // The folder is there: the record is in it, or there is none yet.
            if (Directory.Exists(project))
            {
                var record = Path.Combine(project, name);

                return File.Exists(record) ? record : null;
            }
        }

        foreach (var project in foldersIn(projects))
        {
            var record = Path.Combine(project, name);

            if (File.Exists(record))
            {
                return record;
            }
        }

        return null;
    }

    /// <summary>The title a person gave the session of a record, from Claude Code's own file for it, or <see langword="null"/>.</summary>
    /// <remarks>
    /// A blank title is none, as it is to the VS Code extension. A parse that fails is tried once more, because
    /// the file can be read half written.
    /// </remarks>
    /// <param name="record">The session's record, as <see cref="RecordOf"/> found it.</param>
    /// <param name="readAll">How a whole file is read.</param>
    /// <returns>The title, or <see langword="null"/> when there is no such file or it holds none.</returns>
    public static async Task<string?> TitleFileOfAsync(string record, Func<string, Task<string?>> readAll)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(readAll);

        var path = Path.Combine(Path.GetDirectoryName(record) ?? string.Empty, Path.GetFileNameWithoutExtension(record), TitleFileName);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (await readAll(path).ConfigureAwait(false) is not { } text)
            {
                return null;
            }

            try
            {
                using var document = JsonDocument.Parse(text);

                return document.RootElement is { ValueKind: JsonValueKind.Object } file
                    && file.TryGetProperty("customTitle", out var title) && title.ValueKind is JsonValueKind.String
                    && title.GetString() is { } named && !string.IsNullOrWhiteSpace(named)
                        ? named
                        : null;
            }
            catch (JsonException)
            {
                // Read half written: once more, and then the record's own titles.
            }
        }

        return null;
    }

    /// <summary>The name Claude Code gives a folder's project folder: every character that is no ASCII letter or digit becomes a hyphen.</summary>
    internal static string Slug(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);

        var slug = new StringBuilder(folder.Length);

        foreach (var character in folder)
        {
            _ = slug.Append(char.IsAsciiLetterOrDigit(character) ? character : '-');
        }

        if (slug.Length <= SlugWidth)
        {
            return slug.ToString();
        }

        // The extension's own hash: a 32-bit string hash over the UTF-16 code units of the whole path, its
        // absolute value in base 36.
        var hash = 0;

        foreach (var character in folder)
        {
            hash = unchecked((hash << 5) - hash + character);
        }

        return slug.ToString(0, SlugWidth) + "-" + Base36(Math.Abs((long)hash));
    }

    private static string Base36(long value)
    {
        const string Digits = "0123456789abcdefghijklmnopqrstuvwxyz";

        if (value is 0)
        {
            return "0";
        }

        var text = new StringBuilder();

        while (value > 0)
        {
            _ = text.Insert(0, Digits[(int)(value % 36)]);
            value /= 36;
        }

        return text.ToString();
    }

    /// <summary>Whether a per-process file is the client's: its <c>procStart</c> is the client's creation time, to the tick.</summary>
    private static bool TheClients(JsonElement file, long clientStarted)
    {
        if (!file.TryGetProperty("procStart", out var start))
        {
            return false;
        }

        // Claude Code writes text; a number is read too, in case a release changes that.
        return start.ValueKind switch
        {
            JsonValueKind.String => long.TryParse(start.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var text) && text == clientStarted,
            JsonValueKind.Number => start.TryGetInt64(out var number) && number == clientStarted,
            _ => false,
        };
    }
}
