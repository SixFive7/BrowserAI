// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Updates;

namespace BrowserAI.Relay;

/// <summary>
/// Where the relay's client keeps the conversation it serves, for the background to read when it
/// draws the dashboard or a toast.
/// </summary>
/// <remarks>
/// <para>
/// Only the relay can read these facts: the client's environment and process reach the relay, and
/// the Task Scheduler starts the background without either. The relay says where to look, and the
/// background looks when somebody opens what it draws.
/// </para>
/// <para>
/// Never log them: a session id names a conversation. They go over the pipe, which only this user
/// can open.
/// </para>
/// </remarks>
/// <param name="ClaudeConfig">Claude Code's configuration folder, <c>CLAUDE_CONFIG_DIR</c> or else <c>%USERPROFILE%\.claude</c>; <see langword="null"/> for another client.</param>
/// <param name="ClientStarted">The creation time of the process that started the relay, as a Windows FILETIME. Claude Code's file for that process is accepted only when it names the same time.</param>
/// <param name="SessionId">The session id from <c>CLAUDE_CODE_SESSION_ID</c>, which is stale after a <c>/clear</c>.</param>
/// <param name="CommandLineSessionId">The session id the client's command line named with <c>--resume</c> or <c>--session-id</c>.</param>
/// <param name="CodexHome">Codex's home, always <c>%USERPROFILE%\.codex</c>, because Codex 0.180 does not pass <c>CODEX_HOME</c> to a server; <see langword="null"/> for another client.</param>
internal sealed record ConversationFacts(
    string? ClaudeConfig,
    long? ClientStarted,
    string? SessionId,
    string? CommandLineSessionId,
    string? CodexHome)
{
    public const string Member = "conversation";

    /// <summary>The greeting's member for the VS Code window, when the client is a tab of one.</summary>
    public const string WindowMember = "window";

    private const string ClaudeConfigMember = "claudeConfig";
    private const string ClientStartedMember = "clientStarted";
    private const string SessionIdMember = "sessionId";
    private const string CommandLineSessionIdMember = "commandLineSessionId";
    private const string CodexHomeMember = "codexHome";

    /// <summary>The facts as the greeting carries them, without the ones that were not read.</summary>
    /// <remarks>The creation time is text, because a FILETIME is larger than a JSON number that every reader holds exactly.</remarks>
    public JsonObject ToJson()
    {
        var json = new JsonObject();

        Add(json, ClaudeConfigMember, ClaudeConfig);
        Add(json, ClientStartedMember, ClientStarted?.ToString(CultureInfo.InvariantCulture));
        Add(json, SessionIdMember, SessionId);
        Add(json, CommandLineSessionIdMember, CommandLineSessionId);
        Add(json, CodexHomeMember, CodexHome);

        return json;
    }

    /// <summary>The facts a greeting carried, or <see langword="null"/> when it carried none.</summary>
    public static ConversationFacts? From(JsonNode? node)
    {
        if (node is not JsonObject json)
        {
            return null;
        }

        var started = Text(json, ClientStartedMember) is { } text
            && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                ? value
                : (long?)null;

        var facts = new ConversationFacts(
            Text(json, ClaudeConfigMember),
            started,
            SessionIds.Valid(Text(json, SessionIdMember)),
            SessionIds.Valid(Text(json, CommandLineSessionIdMember)),
            Text(json, CodexHomeMember));

        return facts == Empty ? null : facts;
    }

    private static ConversationFacts Empty { get; } = new(null, null, null, null, null);

    private static void Add(JsonObject json, string name, string? value)
    {
        if (value is { Length: > 0 })
        {
            json[name] = value;
        }
    }

    private static string? Text(JsonObject json, string name) =>
        json.TryGetPropertyValue(name, out var node) && node is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0
            ? text
            : null;
}

/// <summary>What a relay read about its client once the client had said who it is.</summary>
/// <param name="Reconnect">What the client needs once an update has ended the relay.</param>
/// <param name="Conversation">Where the client keeps the conversation, or <see langword="null"/>.</param>
/// <param name="Window">The VS Code window the client is a tab of, as a key, or <see langword="null"/> for any other client.</param>
internal sealed record ClientReading(RelayReconnect Reconnect, ConversationFacts? Conversation = null, string? Window = null);

/// <summary>What a Claude Code session id looks like.</summary>
/// <remarks>
/// The background composes a file path from an id, so a value of any other shape is dropped where it
/// is read. The shape is the one Claude Code's VS Code extension 2.1.296 tests for in its
/// <c>extension.js</c>: 8, 4, 4, 4 and 12 hexadecimal digits joined by hyphens, in either case.
/// </remarks>
internal static class SessionIds
{
    /// <summary>The value when it is a session id, and <see langword="null"/> otherwise.</summary>
    public static string? Valid(string? value)
    {
        if (value is not { Length: 36 })
        {
            return null;
        }

        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            var valid = index is 8 or 13 or 18 or 23 ? character is '-' : char.IsAsciiHexDigit(character);

            if (!valid)
            {
                return null;
            }
        }

        return value;
    }
}
