// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Proxy;
using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Reads the answer that a call is still running. It is a file of its own, because
/// <see cref="RawPipeClient"/> needs it and may not reach a type that starts a process.
/// </summary>
internal static class StillRunning
{
    /// <summary>The value to fetch a <c>still_running</c> answer's result with, or <see langword="null"/> for any other answer.</summary>
    public static string? Under(JsonObject envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        if (envelope["result"]?["content"] is not JsonArray { Count: 1 } content
            || TextOf(content[0]?["text"]) is not { } text
            || !text.StartsWith($$"""{"status":"{{StillRunningText.Status}}",""", StringComparison.Ordinal))
        {
            return null;
        }

        return (string?)JsonNode.Parse(text)?[SessionToolSurface.CallParameter];
    }

    /// <summary>The parameters of the call that fetches the result under a value.</summary>
    /// <param name="call">The value.</param>
    /// <param name="followed">
    /// The parameters of the call that is followed. Its <c>_meta</c> goes along, because MCP from revision 2026-07-28 on asks
    /// for the revision in every request.
    /// </param>
    public static JsonObject Fetching(string call, JsonNode? followed = null)
    {
        var parameters = new JsonObject
        {
            ["name"] = SessionToolSurface.WaitForResult,
            ["arguments"] = new JsonObject { [SessionToolSurface.CallParameter] = call },
        };

        if ((followed as JsonObject)?["_meta"] is { } meta)
        {
            parameters["_meta"] = meta.DeepClone();
        }

        return parameters;
    }

    /// <summary>The text, or <see langword="null"/> for one that holds half a character, which a child may send and BrowserAI never writes.</summary>
    private static string? TextOf(JsonNode? value)
    {
        try
        {
            return (string?)value;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
