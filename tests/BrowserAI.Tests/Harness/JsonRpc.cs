// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The messages that the suite's hand-written clients send. It uses no type of the product, as they do
/// not, and starts no process, which <see cref="RawPipeClient"/> may not reach.
/// </summary>
internal static class JsonRpc
{
    /// <summary>A request. One without parameters has no member for them, which is not the same as an empty one.</summary>
    public static JsonObject Request(int id, string method, JsonNode? parameters)
    {
        var request = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
        };

        if (parameters is not null)
        {
            request["params"] = parameters;
        }

        return request;
    }

    /// <summary>A notification, which has no id and gets no answer.</summary>
    public static JsonObject Notification(string method, JsonNode? parameters = null)
    {
        var notification = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = method,
        };

        if (parameters is not null)
        {
            notification["params"] = parameters;
        }

        return notification;
    }
}
