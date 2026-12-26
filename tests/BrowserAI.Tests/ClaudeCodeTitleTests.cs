// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Clients;

namespace BrowserAI.Tests;

/// <summary>
/// The title BrowserAI gives a Claude Code conversation is the one the VS Code
/// extension gives it, read from the first and the last 64 KB of its record and from
/// Claude Code's own file for a rename, by the extension's own rule.
/// </summary>
/// <remarks>
/// <para>
/// <b>1.2 a, the maintainer's answer of 2026-10-10, verbatim: <i>"1.1-2.3 I accept all
/// your recommendations"</i></b>: custom title from the end, then the start; AI title
/// from the end, then the start; the last prompt; the summary; the first real prompt; and
/// <i>Image</i> or <i>Document</i>. Read in the extension's <c>extension.js</c> at 2.1.292
/// and 2.1.296. <i>Added 2026-12-26</i>: read again at 2.1.358, where a rename's own file
/// answers between the record's two ends and an empty title no longer ends the search.
/// </para>
/// <para>
/// <b>Every record here is written by the suite</b>, in the shapes the measurement of
/// 2026-10-08 read in Claude Code's own records; none is the maintainer's.
/// </para>
/// </remarks>
internal sealed class ClaudeCodeTitleTests
{
    /// <summary>
    /// A title the person gave wins over one the model gave, from the end before the
    /// start, and of several in one window the last wins.
    /// </summary>
    /// <remarks>
    /// <b>Planted red 2026-10-10</b> against a rule that read the start before the end,
    /// and against one that kept the first occurrence in a window.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// Claude Code's own file for a rename answers between the record's two ends: after a
    /// custom title in the last 64 KB, before one in the first, and before every title the
    /// model gave.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The extension's order at 2.1.358</b>, read in its <c>extension.js</c> on 2026-12-26
    /// and not measured on a screen: the file is asked only when the end holds no custom
    /// title at all, an empty one included, and the first of the five that is not empty is
    /// the title.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-12-26</b> against the rule of 2.1.296, which had no such file, and
    /// against one that asked the start of the record before the file.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

    /// <summary>
    /// With no title, the last prompt answers, then the summary, then the first real
    /// prompt, then the attachment a first prompt was.
    /// </summary>
    /// <remarks>
    /// <b>Planted red 2026-10-10</b> against a rule that went to the first prompt before
    /// the last.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // A record that names nothing at all names nothing.
        var nothing = Lines(Record("system", "content", "started"));

        await Assert.That(ClaudeCodeTitle.Of(nothing, nothing, titleFile: null)).IsNull();
    }

    /// <summary>
    /// The first real prompt is a person's: Claude Code's own records, tool results,
    /// compacted summaries, tags and interruptions are passed over, a <c>!</c> line is
    /// shown after an exclamation mark, a slash command only names it when nothing else
    /// does, and a long prompt is cut at 200 characters.
    /// </summary>
    /// <remarks>
    /// <b>Planted red 2026-10-10</b> against a rule that took a line Claude Code wrote
    /// itself, a tag first or an interruption, for the person's prompt.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // A pasted block is shown as what was pasted, its marks and the line breaks
        // around them gone, as the extension joins the parts.
        await Assert.That(ClaudeCodeTitle.FirstPrompt(Lines(Prompt("Look at this\n\n<pasted_content id=\"1a2b\">\nthe log line\n</pasted_content id=\"1a2b\">\n"))))
            .IsEqualTo("Look at thisthe log line");
    }

    /// <summary>
    /// A field is found as the extension finds it: in either spacing, escapes decoded, a
    /// value the window cut before its closing quote passed over, and an empty title is
    /// passed over for the next one.
    /// </summary>
    /// <remarks>
    /// <b>Planted red 2026-10-10</b> against a reader that took a value with no closing
    /// quote to the end of the window. ⚠️ <i>Corrected 2026-12-26 (previously "and an empty
    /// title stops the search for one, so the prompts answer", planted red 2026-10-10
    /// against a reader that read on to the AI title past an empty custom title)</i>: the
    /// extension at 2.1.358 reads on, with <c>||</c> where 2.1.296 had <c>??</c>, and this half
    /// was planted red that day against the rule of 2.1.296.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AFieldIsFoundAsTextTheWayTheExtensionFindsIt()
    {
        await Assert.That(ClaudeCodeTitle.Field("{\"type\":\"ai-title\", \"aiTitle\": \"Spaced \\\"quoted\\\" caf\\u00e9\"}", "aiTitle"))
            .IsEqualTo("Spaced \"quoted\" café");

        // The last occurrence that closes wins; one cut off by the window does not.
        await Assert.That(ClaudeCodeTitle.Field(Lines(Ai("Whole title")) + "{\"type\":\"ai-title\",\"aiTitle\":\"Cut off by the win", "aiTitle"))
            .IsEqualTo("Whole title");

        // An empty custom title hides nothing, as `||` does in the extension.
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
