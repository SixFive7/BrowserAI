// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// Tracing records a tab in an isolated context into a trace and a network log of
/// its own, which is what the refusal of an isolated context in a capture session
/// sends the model to.
/// </summary>
/// <remarks>
/// <para>
/// <b>The maintainer's 228 b, 2026-12-21, in his words verbatim: <i>"228*"</i>.</b>
/// A session with <c>captureNetwork</c> on refuses <c>browser_tabs</c>'
/// <c>isolatedContext</c> for good, because Playwright writes every context's
/// traffic to the one HTTP Archive and the default context's write erases the
/// rest, and upstream closed microsoft/playwright#44199 as not planned. The
/// refusal's words and the tool's note send the model to
/// <c>browser_start_tracing</c> instead, and a text may promise only what was
/// measured, so this is the measurement, through the published binary and a real
/// browser of each family.
/// </para>
/// <para>
/// <b>What is asserted is what the words promise</b>: the stop's answer names a
/// trace and a network log for the isolated context, both files are there, the
/// isolated context's network log holds the page its tab loaded, and the default
/// context's holds the page the default tab loaded and not the isolated one's.
/// <c>playwright-core</c> 1.67.0-alpha-2026-12-17 names an isolated context's
/// trace after the session's trace and the context
/// (<c>trace-&lt;ms&gt;-&lt;name&gt;</c>, <c>Context._startContextTracing</c>) and
/// starts it when the context is created while tracing runs.
/// </para>
/// </remarks>
internal sealed partial class IsolatedContextTracingTests
{
    /// <summary>The isolated context the arm opens.</summary>
    private const string Apart = "apart";

    /// <summary>
    /// A tab in an isolated context, opened while tracing runs, gets a trace and a
    /// network log of its own, and the default context's log does not hold its page.
    /// </summary>
    /// <param name="browser">The provisioned family.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task ATabInAnIsolatedContextIsTracedOnItsOwn(string browser)
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        if (browser is ProvisionedBrowsers.Firefox)
        {
            await SuiteEnvironment.RequireProvisionedFirefoxAsync();
        }
        else
        {
            await SuiteEnvironment.RequireProvisionedChromiumAsync();
        }

        PublishedSlice.EnsureFresh();

        using var scratch = await ScratchDirectory.CreateAsync($"isolated-tracing-{browser}");
        using var site = LoopbackSite.Start();

        await using var client = await RawStdioClient.StartAsync(
            PublishedSlice.Executable,
            PublishedSlice.Mcp,
            scratch.Path,
            PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var session = Path.Combine(scratch.Path, "traced");

        var created = await CallAsync(client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "the suite checking what tracing records of a tab in an isolated context",
            ["browser"] = browser,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)created["isError"]).IsNotEqualTo(true).Because(TextOf(created));

        await SucceedsAsync(client, session, "browser_navigate", new JsonObject { ["url"] = site.Url("before-tracing") }, "the suite starting the session's browser");
        await SucceedsAsync(client, session, "browser_start_tracing", [], "the suite starting a trace before the isolated tab opens");
        await SucceedsAsync(client, session, "browser_tabs", new JsonObject { ["action"] = "new", ["isolatedContext"] = Apart, ["url"] = site.Url("isolated-page") }, "the suite opening a tab in an isolated context while tracing runs");
        await SucceedsAsync(client, session, "browser_tabs", new JsonObject { ["action"] = "select", ["index"] = 0 }, "the suite going back to the default context's tab");
        await SucceedsAsync(client, session, "browser_navigate", new JsonObject { ["url"] = site.Url("default-page") }, "the suite loading a page in the default context while tracing runs");

        var stopped = await SucceedsAsync(client, session, "browser_stop_tracing", [], "the suite stopping the trace and reading what it names");

        var named = FileLink().Matches(stopped).ToDictionary(link => link.Groups["title"].Value, link => link.Groups["path"].Value, StringComparer.Ordinal);
        var said = $"{browser}: the stop's answer was: {stopped}";

        await (TestContext.Current?.OutputWriter.WriteLineAsync(said) ?? Task.CompletedTask);

        var isolatedTrace = named.GetValueOrDefault($"Trace (isolatedContext: {Apart})");
        var isolatedNetwork = named.GetValueOrDefault($"Network log (isolatedContext: {Apart})");
        var defaultNetwork = named.GetValueOrDefault("Network log");

        await Assert.That(isolatedTrace).IsNotNull().Because($"the stop should name a trace of the isolated context, and {said}");
        await Assert.That(isolatedNetwork).IsNotNull().Because($"the stop should name a network log of the isolated context, and {said}");
        await Assert.That(defaultNetwork).IsNotNull().Because($"the stop should name the default context's network log, and {said}");

        await Assert.That(File.Exists(isolatedTrace!)).IsTrue().Because($"the isolated context's trace should be at '{isolatedTrace}'");
        await Assert.That(isolatedTrace!.StartsWith(Path.Combine(session, SessionLayout.OutputFolderName), StringComparison.OrdinalIgnoreCase))
            .IsTrue()
            .Because($"a trace should be inside the session's output folder, and it is at '{isolatedTrace}'");

        var isolatedLog = await File.ReadAllTextAsync(isolatedNetwork!);
        var defaultLog = await File.ReadAllTextAsync(defaultNetwork!);

        await Assert.That(isolatedLog).Contains(site.Url("isolated-page")).Because($"the isolated context's network log at '{isolatedNetwork}' should hold the page its tab loaded");
        await Assert.That(defaultLog).Contains(site.Url("default-page")).Because($"the default context's network log at '{defaultNetwork}' should hold the page the default tab loaded");
        await Assert.That(defaultLog).DoesNotContain(site.Url("isolated-page")).Because($"the default context's network log at '{defaultNetwork}' should not hold the isolated tab's page");
        await Assert.That(isolatedLog).DoesNotContain(site.Url("default-page")).Because($"the isolated context's network log at '{isolatedNetwork}' should not hold the default tab's page");

        var destroyed = await CallAsync(client, SessionToolSurface.Destroy, new JsonObject
        {
            ["directory"] = session,
            [SessionToolSurface.WhyParameter] = "the run is over",
        });

        await DestroyAnswer.AccountsForWhatItLeftAsync(TextOf(destroyed), (bool?)destroyed["isError"], session);
    }

    /// <summary>A file link in an answer: a list item whose text is a title in square brackets, then a path in parentheses.</summary>
    [GeneratedRegex(@"^- \[(?<title>[^\]]+)\]\((?<path>[^)]+)\)", RegexOptions.Multiline)]
    private static partial Regex FileLink();

    private static async Task<string> SucceedsAsync(RawStdioClient client, string session, string tool, JsonObject arguments, string why)
    {
        arguments[SessionToolSurface.SessionParameter] = session;
        arguments[SessionToolSurface.WhyParameter] = why;

        var answer = await CallAsync(client, tool, arguments);
        var text = TextOf(answer);

        await Assert.That((bool?)answer["isError"]).IsNotEqualTo(true).Because($"{tool} failed: {text}");

        return text;
    }

    private static async Task<JsonObject> CallAsync(RawStdioClient client, string tool, JsonObject arguments) =>
        await client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        });

    private static string TextOf(JsonObject answer) =>
        string.Join(
            "\n",
            (answer["content"]?.AsArray() ?? [])
                .Where(block => (string?)block!["type"] == "text")
                .Select(block => (string?)block!["text"] ?? string.Empty));
}
