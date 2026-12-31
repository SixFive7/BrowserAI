// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Proxy;

namespace BrowserAI.Tests.Harness;

/// <summary>The calls of a tool that most tests make, and the text of an answer.</summary>
/// <remarks>
/// The project file brings these names into every file, so a test writes them without the class. A class
/// that has a method of the same name gets its own.
/// </remarks>
internal static class ToolCalls
{
    /// <summary>ToolCalls one tool and returns its result. An error of the protocol is thrown.</summary>
    public static Task<JsonObject> CallAsync(McpTestHarness rig, string tool, JsonObject arguments) =>
        CallAsync(rig.Client, tool, arguments);

    /// <inheritdoc cref="CallAsync(McpTestHarness, string, JsonObject)"/>
    public static Task<JsonObject> CallAsync(RawPipeClient client, string tool, JsonObject arguments) =>
        client.RoundTripAsync("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments });

    /// <inheritdoc cref="CallAsync(McpTestHarness, string, JsonObject)"/>
    public static Task<JsonObject> CallAsync(RawStdioClient client, string tool, JsonObject arguments) =>
        client.RoundTripAsync("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments });

    /// <summary>Makes a call that has to succeed. A refusal is thrown, with its text.</summary>
    /// <remarks>
    /// A screenshot is asked for again while Playwright's own five seconds run out (<see cref="AskedAgain"/>). A click
    /// is not, because it may have done its work: a test that clicks on a real page looks at the page first.
    /// </remarks>
    public static Task<JsonObject> CallOkAsync(McpTestHarness rig, string tool, JsonObject arguments) =>
        CallOkAsync(rig.Client, tool, arguments);

    /// <inheritdoc cref="CallOkAsync(McpTestHarness, string, JsonObject)"/>
    public static async Task<JsonObject> CallOkAsync(RawPipeClient client, string tool, JsonObject arguments)
    {
        var answer = await AnsweredInTimeAsync(tool, arguments, sent => CallAsync(client, tool, sent));

        return (bool?)answer["isError"] is true
            ? throw new InvalidOperationException($"'{tool}' was refused: {TextOf(answer)}")
            : answer;
    }

    /// <summary>Makes a call that has to succeed. A refusal is thrown, with its text and the program's standard error.</summary>
    public static async Task<JsonObject> CallOkAsync(RawStdioClient client, string tool, JsonObject arguments)
    {
        var answer = await AnsweredInTimeAsync(tool, arguments, sent => CallAsync(client, tool, sent));

        return (bool?)answer["isError"] is true
            ? throw new InvalidOperationException($"'{tool}' was refused: {TextOf(answer)}{Environment.NewLine}{client.StandardErrorSoFar()}")
            : answer;
    }

    private static async Task<JsonObject> AnsweredInTimeAsync(string tool, JsonObject arguments, Func<JsonObject, Task<JsonObject>> call) =>
        tool is ScreenshotLimit.ScreenshotTool
            ? (await AskedAgain.WhileUpstreamsTimeRunsOutAsync(
                tool,
                async () => new JsonObject { ["result"] = (await call(arguments.DeepClone().AsObject())).DeepClone() })).Envelope["result"]!.AsObject()
            : await call(arguments);

    /// <summary>Opens a small page in a session, which starts its browser.</summary>
    public static Task<JsonObject> NavigateAsync(McpTestHarness rig, string directory, string why) =>
        CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = why,
            ["url"] = "data:text/html,<h1>ok</h1>",
        });

    /// <summary>The same, where the page has to open. A refusal is thrown, with its text.</summary>
    public static Task<JsonObject> NavigateOkAsync(RawPipeClient client, string directory) =>
        CallOkAsync(client, "browser_navigate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite bringing the session's browser up",
            ["url"] = "data:text/html,<h1>ok</h1>",
        });

    /// <summary>The merged configuration of a Playwright server, as <c>browser_get_config</c> reports it.</summary>
    /// <remarks>Playwright puts a heading around every text, so the JSON is cut out of the answer.</remarks>
    public static async Task<JsonObject> ResolvedConfigAsync(RawStdioClient child) =>
        ResolvedConfigIn(TextOf(await CallAsync(child, "browser_get_config", [])));

    /// <summary>The configuration in the text of an answer of <c>browser_get_config</c>.</summary>
    public static JsonObject ResolvedConfigIn(string text)
    {
        var start = text.IndexOf('{', StringComparison.Ordinal);
        var end = text.LastIndexOf('}', StringComparison.Ordinal);

        return (start >= 0 && end > start
            ? JsonNode.Parse(text[start..(end + 1)])?.AsObject()
            : null)
            ?? throw new InvalidOperationException($"browser_get_config returned no JSON object: {text}");
    }

    /// <summary>The text of an answer, with nothing between two blocks of it.</summary>
    public static string TextOf(JsonObject? result) =>
        string.Concat((result?["content"]?.AsArray() ?? []).Select(static block => (string?)block?["text"] ?? string.Empty));

    /// <summary>The text of an answer, with each block on a line of its own.</summary>
    public static string LinesOf(JsonObject? result) =>
        string.Join(
            "\n",
            (result?["content"]?.AsArray() ?? [])
                .Where(static block => (string?)block?["type"] is "text")
                .Select(static block => (string?)block?["text"] ?? string.Empty));
}
