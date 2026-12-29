// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Clients;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// BrowserAI gives a Claude Code conversation the title the VS Code extension gives it, read from the
/// first and the last 64 KB of its record and from Claude Code's own file for a rename.
/// </summary>
/// <remarks>
/// The rule is the one in the extension's <c>extension.js</c> 2.1.358: the custom title from the end, from
/// the rename's file, then from the start; the model's title from the end, then the start; the last
/// prompt; the summary; the first real prompt; and <c>Image</c> or <c>Document</c>. Read that file again
/// when Claude Code's titles change. Every record here is written by the suite, in the shapes of
/// Claude Code's own records.
/// </remarks>
internal sealed class ClaudeCodeTitleTests
{
    [Test]
    public async Task TheCustomTitleWinsThenTheAiTitleEachFromTheEndFirstAndTheLastOneInAWindow()
    {
        var head = Lines(Prompt("Fix the login bug"), Custom("Named at the start"), Ai("Model title at the start"));
        var tail = Lines(Ai("Model title one"), Custom("Renamed once"), Custom("Renamed twice"), Ai("Model title two"));

        await Assert.That(ClaudeCodeTitle.Of(head, tail, titleFile: null)).IsEqualTo(("Renamed twice", TitleSource.CustomTitle));

        // No custom title at the end: the start's.
        await Assert.That(ClaudeCodeTitle.Of(head, Lines(Ai("Model title one"), Ai("Model title two")), titleFile: null)).IsEqualTo(("Named at the start", TitleSource.CustomTitle));

        // No custom title anywhere: the end's AI title, the last of them.
        await Assert.That(ClaudeCodeTitle.Of(Lines(Prompt("Fix the login bug"), Ai("Model title at the start")), Lines(Ai("Model title one"), Ai("Model title two")), titleFile: null))
            .IsEqualTo(("Model title two", TitleSource.AiTitle));

        // And with none at the end, the start's.
        await Assert.That(ClaudeCodeTitle.Of(Lines(Prompt("Fix the login bug"), Ai("Model title at the start")), Lines(Prompt("and the tests")), titleFile: null))
            .IsEqualTo(("Model title at the start", TitleSource.AiTitle));
    }

    /// <summary>
    /// The extension asks the file only when the end of the record holds no custom title at all, and an
    /// empty one counts as one.
    /// </summary>
    [Test]
    public async Task ARenamesOwnFileAnswersBetweenTheRecordsTwoEnds()
    {
        var head = Lines(Prompt("Fix the login bug"), Custom("Named at the start"), Ai("Model title at the start"));
        var tail = Lines(Ai("Model title at the end"));

        await Assert.That(ClaudeCodeTitle.AsksTheTitleFile(tail)).IsTrue();
        await Assert.That(ClaudeCodeTitle.Of(head, tail, "Renamed in the middle")).IsEqualTo(("Renamed in the middle", TitleSource.CustomTitle));

        // The end's own custom title is the later one, and the file is not asked.
        var renamed = Lines(Ai("Model title at the end"), Custom("Renamed at the end"));

        await Assert.That(ClaudeCodeTitle.AsksTheTitleFile(renamed)).IsFalse();
        await Assert.That(ClaudeCodeTitle.Of(head, renamed, "Renamed in the middle")).IsEqualTo(("Renamed at the end", TitleSource.CustomTitle));

        // With no file, the start's custom title still comes before the model's.
        await Assert.That(ClaudeCodeTitle.Of(head, tail, titleFile: null)).IsEqualTo(("Named at the start", TitleSource.CustomTitle));

        // An empty custom title at the end keeps the file from being asked, and hides nothing else.
        var emptied = Lines(Ai("Model title at the end"), Custom(string.Empty));

        await Assert.That(ClaudeCodeTitle.AsksTheTitleFile(emptied)).IsFalse();
        await Assert.That(ClaudeCodeTitle.Of(head, emptied, titleFile: null)).IsEqualTo(("Named at the start", TitleSource.CustomTitle));
    }

    [Test]
    public async Task WithNoTitleTheLastPromptThenTheSummaryThenTheFirstPromptAnswer()
    {
        var head = Lines(Prompt("Fix the login bug"), Prompt("and the tests too"));

        await Assert.That(ClaudeCodeTitle.Of(head, Lines(Record("last-prompt", "lastPrompt", "and the tests too"), Record("summary", "summary", "Login fixed")), titleFile: null))
            .IsEqualTo(("and the tests too", TitleSource.LastPrompt));

        await Assert.That(ClaudeCodeTitle.Of(head, Lines(Record("summary", "summary", "Login fixed")), titleFile: null))
            .IsEqualTo(("Login fixed", TitleSource.Summary));

        await Assert.That(ClaudeCodeTitle.Of(head, head, titleFile: null)).IsEqualTo(("Fix the login bug", TitleSource.FirstPrompt));

        var image = Line(new JsonObject
        {
            ["type"] = "user",
            ["message"] = new JsonObject { ["role"] = "user", ["content"] = new JsonArray(new JsonObject { ["type"] = "image", ["source"] = new JsonObject() }) },
        });

        await Assert.That(ClaudeCodeTitle.Of(image, image, titleFile: null)).IsEqualTo(("Image", TitleSource.FirstPrompt));

        var nothing = Lines(Record("system", "content", "started"));

        await Assert.That(ClaudeCodeTitle.Of(nothing, nothing, titleFile: null)).IsNull();
    }

    /// <summary>
    /// The first real prompt is a person's: Claude Code's own records, tool results, compacted summaries,
    /// tags and interruptions are passed over.
    /// </summary>
    [Test]
    public async Task TheFirstPromptIsTheFirstOneAPersonTyped()
    {
        var meta = Line(new JsonObject { ["type"] = "user", ["isMeta"] = true, ["message"] = new JsonObject { ["role"] = "user", ["content"] = "Caveat: written by Claude Code" } });
        var compact = Line(new JsonObject { ["type"] = "user", ["isCompactSummary"] = true, ["message"] = new JsonObject { ["role"] = "user", ["content"] = "This session continues" } });
        var toolResult = Line(new JsonObject
        {
            ["type"] = "user",
            ["message"] = new JsonObject { ["role"] = "user", ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_result", ["content"] = "ok" }) },
        });
        var command = Prompt("<command-name>/model</command-name>\n<command-args></command-args>");
        var tagged = Prompt("<local-command-stdout>Set model</local-command-stdout>");
        var interrupted = Prompt("[Request interrupted by user for tool use]");
        var typed = Line(new JsonObject
        {
            ["type"] = "user",
            ["message"] = new JsonObject
            {
                ["role"] = "user",
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "Open the page\nand read it" }),
            },
        });

        var head = Lines(meta, compact, toolResult, command, tagged, interrupted, typed);

        await Assert.That(ClaudeCodeTitle.FirstPrompt(head)).IsEqualTo("Open the page and read it");

        // A slash command names the conversation only when nothing else does.
        await Assert.That(ClaudeCodeTitle.FirstPrompt(Lines(meta, command, tagged))).IsEqualTo("/model");

        // A line typed with ! is shown after an exclamation mark.
        await Assert.That(ClaudeCodeTitle.FirstPrompt(Lines(Prompt("<bash-input>git status</bash-input>")))).IsEqualTo("! git status");

        // A long prompt is cut at 200 characters, with three full stops.
        var longPrompt = new string('a', 150) + " " + new string('b', 100);

        await Assert.That(ClaudeCodeTitle.FirstPrompt(Lines(Prompt(longPrompt)))).IsEqualTo(longPrompt[..ClaudeCodeTitle.PromptWidth] + "...");

        // A pasted block is shown as what was pasted, without its marks and the line breaks around them,
        // because the extension joins the parts that way.
        await Assert.That(ClaudeCodeTitle.FirstPrompt(Lines(Prompt("Look at this\n\n<pasted_content id=\"1a2b\">\nthe log line\n</pasted_content id=\"1a2b\">\n"))))
            .IsEqualTo("Look at thisthe log line");
    }

    /// <summary>A part of a record that is missing or of another kind is passed over, and half of a surrogate pair throws.</summary>
    [Test]
    [Arguments("""{"type":"user","message":{"content":7}}""", "(none)")]
    [Arguments("""{"type":"user","message":{"content":null}}""", "(none)")]
    [Arguments("""{"type":"user","message":{}}""", "(none)")]
    [Arguments("""{"type":"user","message":"typed"}""", "(none)")]
    [Arguments("""{"type":"user","type":7,"message":{"content":"typed"}}""", "(none)")]
    [Arguments("""{"type":7,"type":"user","message":{"content":"typed"}}""", "typed")]
    [Arguments("""{"type":"user","isMeta":"true","message":{"content":"typed"}}""", "typed")]
    [Arguments("""{"type":"user","message":{"content":"\ud83d"}}""", nameof(InvalidOperationException))]
    [Arguments("""{"type":"user","message":{"content":[7,{"type":7,"text":"a"},{"text":"b"},{"type":"text","text":7},{"type":"text"},{"type":"text","text":"typed"}]}}""", "typed")]
    [Arguments("""{"type":"user","message":{"content":[{"type":"\ud83d"},{"type":"text","text":"typed"}]}}""", nameof(InvalidOperationException))]
    [Arguments("""{"type":"user","message":{"content":[{"type":"text","text":"\ud83d"}]}}""", nameof(InvalidOperationException))]
    public async Task AnOddPartOfARecordIsPassedOver(string record, string reads) =>
        await Assert.That(await Json.ReadingAsync(() => ClaudeCodeTitle.FirstPrompt(record + "\n"))).IsEqualTo(reads);

    /// <summary>
    /// A field is found in either spacing with its escapes decoded, and the search reads on past an empty
    /// title, as the extension 2.1.358 does.
    /// </summary>
    [Test]
    public async Task AFieldIsFoundAsTextTheWayTheExtensionFindsIt()
    {
        await Assert.That(ClaudeCodeTitle.Field("{\"type\":\"ai-title\", \"aiTitle\": \"Spaced \\\"quoted\\\" caf\\u00e9\"}", "aiTitle"))
            .IsEqualTo("Spaced \"quoted\" café");

        // The last occurrence that closes wins; one cut off by the window does not.
        await Assert.That(ClaudeCodeTitle.Field(Lines(Ai("Whole title")) + "{\"type\":\"ai-title\",\"aiTitle\":\"Cut off by the win", "aiTitle"))
            .IsEqualTo("Whole title");

        // An empty custom title hides nothing, as || does in the extension.
        var empty = Lines(Prompt("Fix the login bug"), Custom(string.Empty), Ai("Model title"));

        await Assert.That(ClaudeCodeTitle.Of(empty, empty, titleFile: null)).IsEqualTo(("Model title", TitleSource.AiTitle));

        // And two empty titles leave the prompts to answer.
        var bothEmpty = Lines(Prompt("Fix the login bug"), Custom(string.Empty), Ai(string.Empty));

        await Assert.That(ClaudeCodeTitle.Of(bothEmpty, bothEmpty, titleFile: null)).IsEqualTo(("Fix the login bug", TitleSource.FirstPrompt));
    }

    private static string Lines(params string[] lines) => string.Join("\n", lines) + "\n";

    private static string Line(JsonObject record) => record.ToJsonString();

    private static string Prompt(string text) =>
        Line(new JsonObject { ["type"] = "user", ["message"] = new JsonObject { ["role"] = "user", ["content"] = text }, ["uuid"] = Guid.NewGuid().ToString() });

    private static string Custom(string title) => Record("custom-title", "customTitle", title);

    private static string Ai(string title) => Record("ai-title", "aiTitle", title);

    private static string Record(string type, string field, string value) =>
        Line(new JsonObject { ["type"] = type, [field] = value, ["sessionId"] = "aaaaaaaa-1111-4111-8111-111111111111" });
}
