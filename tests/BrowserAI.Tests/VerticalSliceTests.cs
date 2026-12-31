// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The published binary in front of a real <c>@playwright/mcp</c> child, driven by a client that shares no protocol
/// code with it.
/// </summary>
/// <remarks>
/// Each test aims at a fault that would otherwise look healthy: a shortened tool list, a navigation whose result is
/// an error, a process left running after the binary was killed.
/// </remarks>
internal sealed class VerticalSliceTests
{
    [Test]
    [Property("Ring", "Browser")]
    public async Task ToolsListReturnsTheChildsToolsWithUpstreamsOwnNames()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SliceRun.SharedAsync();

        // The SDK advertises tools only when McpServerOptions.Capabilities.Tools is set. Without it the list below would
        // still be right, and a client that goes by the capabilities would never ask for it.
        //
        // The whole object, because the SDK adds capabilities by itself: it advertises logging, which BrowserAI does not
        // have, whatever the options say. BrowserProxy.UnadvertiseLogging takes that out of the answer.
        //
        // `listChanged` is not there either, although the child has it. The child adds the WebMCP tools of the current
        // page to its list; BrowserAI's list is compiled into the binary, and no page changes it.
        await Assert.That(run.InitializeResult["capabilities"]?.ToJsonString())
            .IsEqualTo("""{"tools":{}}""")
            .Because(
                "BrowserAI advertises tools and nothing else. It deliberately does NOT mirror the child's "
                + "`listChanged`: the child's tool list changes with the page and BrowserAI's does not, because "
                + "tools/list is answered from the list compiled into the binary, which no page can reach.");

        // The child does advertise something BrowserAI does not, so a proxy that copied the child's capabilities would be
        // caught.
        await Assert.That(await UpstreamSurface.ServerCapabilitiesAsync())
            .IsNotEqualTo(run.InitializeResult["capabilities"]?.ToJsonString())
            .Because(
                "if upstream's capabilities and BrowserAI's are identical, the literal above says nothing about "
                + "this proxy: one that copies the child's capabilities would pass it too");

        // The same names in the same order, as one text and not as a set: a stable order keeps the client's prompt cache
        // usable. BrowserAI's own tools come first. Upstream's follow with every capability a session is granted, because
        // MCP does not let the list differ from one connection to the next, and without the tools that tool-verdicts.json
        // denies.
        var expectedUpstream = (await UpstreamSurface.ForAsync(BrowserConfiguration.GrantedCapabilities))
            .Where(tool => !RepositoryVerdicts.Committed.IsWithheldFromTheSurface(tool))
            .ToList();

        await Assert.That(string.Join(", ", run.ToolNames))
            .IsEqualTo(string.Join(", ", [.. SessionToolSurface.Names, .. expectedUpstream]));

        // A number as well, because both sides of the comparison above use the same filter. Upstream exposes 72 tools and
        // BrowserAI forwards 63 of them.
        await Assert.That(run.ToolNames.Count).IsEqualTo(SessionToolSurface.Names.Count + 63);

        // Each denied tool by name, so that a failure says which one is there.
        foreach (var denial in RepositoryVerdicts.TheDenials)
        {
            await Assert.That(run.ToolNames).DoesNotContain(denial.Name);
        }

        // The tools of the `network`, `pdf` and `testing` capabilities by name, except the five that are denied.
        // `ModelSurfaceTests` checks them inside this process, which does not show that they reach the pipe.
        var granted = (await UpstreamSurface.BroughtByAsync("network", "pdf", "testing"))
            .Where(tool => !RepositoryVerdicts.Committed.IsWithheldFromTheSurface(tool))
            .ToList();

        foreach (var tool in granted)
        {
            await Assert.That(run.ToolNames).Contains(tool);
        }

        await Assert.That(granted.Count).IsEqualTo(5);

        // The child has each denied tool, so it is BrowserAI's filter that leaves it out.
        foreach (var denial in RepositoryVerdicts.TheDenials)
        {
            await Assert.That(await UpstreamSurface.ForAsync(BrowserConfiguration.GrantedCapabilities))
                .Contains(denial.Name);
        }
    }

    /// <summary>
    /// Every upstream tool gets BrowserAI's two parameters, after its own and in a fixed order, and is otherwise what
    /// upstream made it: with the two taken out again, its schema is the snapshot's, character for character.
    /// </summary>
    /// <remarks>
    /// Without <c>session</c> a call could not be sent to the right session. With another type or another word in a
    /// schema a model sends what upstream refuses, and nothing else in a run shows it.
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    public async Task EveryUpstreamToolGainsBothInjectedParametersAndNoneLosesItsOwn()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SliceRun.SharedAsync();
        var upstream = await SnapshotSchemasAsync();
        var forwarded = run.ToolList.Where(tool => !SessionToolSurface.IsAuthored((string)tool!["name"]!)).ToList();

        await Assert.That(string.Join(Environment.NewLine, forwarded.SelectMany(tool => DifferencesFrom(upstream, (string)tool!["name"]!, tool["inputSchema"]!)))).IsEmpty();

        // Not vacuous: there are forwarded tools, and some of them have no argument of their own.
        await Assert.That(forwarded.Count).IsGreaterThan(0);
        await Assert.That(forwarded.Any(tool => tool!["inputSchema"]!["properties"]!.AsObject().Count is 2)).IsTrue();
    }

    /// <summary>The control for the test above: each kind of difference in a schema is found, with the name of its tool.</summary>
    [Test]
    public async Task EachWayInWhichAForwardedSchemaCanDifferFromUpstreamsIsFound()
    {
        const string Select = "browser_select_option";
        const string Back = "browser_navigate_back";

        var upstream = await SnapshotSchemasAsync();

        await Assert.That(found(Select, static _ => { })).IsEmpty();
        await Assert.That(found(Back, static _ => { })).IsEmpty();

        await Assert.That(found(Select, static schema => schema["properties"]!["values"]!["items"]!["type"] = "number"))
            .StartsWith($"{Select}: without session,why its schema is ");
        await Assert.That(found(Select, static schema => schema["properties"]!.AsObject().Remove("values")))
            .StartsWith($"{Select}: without session,why its schema is ");
        await Assert.That(found(Select, static schema => schema["required"]!.AsArray().RemoveAt(0)))
            .StartsWith($"{Select}: without session,why its schema is ");

        await Assert.That(found(Back, static schema =>
        {
            var properties = schema["properties"]!.AsObject();
            var session = properties["session"]!.DeepClone();

            _ = properties.Remove("session");
            properties["session"] = session;
        })).IsEqualTo($"{Back}: the last two properties are why,session and not session,why");
        await Assert.That(found(Back, static schema => schema["properties"]!.AsObject().Remove("session")))
            .IsEqualTo($"{Back}: the last two properties are why and not session,why");
        await Assert.That(found(Back, static schema => schema["required"]!.AsArray().RemoveAt(1)))
            .IsEqualTo($"{Back}: the last two required names are session and not session,why");

        string found(string tool, Action<JsonObject> change)
        {
            var published = SessionToolSurface.Rewrite(UpstreamToolList.Compiled.Result(), RepositoryVerdicts.Committed)["tools"]!.AsArray()
                .Single(entry => (string)entry!["name"]! == tool)!["inputSchema"]!.AsObject();

            change(published);

            return string.Join(Environment.NewLine, DifferencesFrom(upstream, tool, published));
        }
    }

    /// <summary>Upstream's schema of every tool, by name, from the committed snapshot.</summary>
    private static async Task<Dictionary<string, string>> SnapshotSchemasAsync() =>
        JsonNode.Parse(await UpstreamSurface.SnapshotToolsListResultAsync())!["tools"]!.AsArray()
            .ToDictionary(tool => (string)tool!["name"]!, tool => tool!["inputSchema"]!.ToJsonString(), StringComparer.Ordinal);

    /// <summary>
    /// What a published schema has other than upstream's with <c>session</c> and <c>why</c> behind it. The order
    /// counts too: another one makes the client's prompt cache miss, and nothing else shows it.
    /// </summary>
    private static List<string> DifferencesFrom(Dictionary<string, string> upstream, string tool, JsonNode published)
    {
        const string Added = $"{SessionToolSurface.SessionParameter},{SessionToolSurface.WhyParameter}";

        if (!upstream.TryGetValue(tool, out var theirs))
        {
            return [$"{tool}: the snapshot has no such tool"];
        }

        var differences = new List<string>();
        var schema = published.DeepClone().AsObject();
        var properties = schema["properties"]!.AsObject();
        var required = schema["required"]!.AsArray();
        var lastProperties = string.Join(",", properties.TakeLast(2).Select(static property => property.Key));
        var lastRequired = string.Join(",", required.TakeLast(2).Select(static name => (string?)name));

        if (lastProperties is not Added)
        {
            differences.Add($"{tool}: the last two properties are {lastProperties} and not {Added}");
        }

        if (lastRequired is not Added)
        {
            differences.Add($"{tool}: the last two required names are {lastRequired} and not {Added}");
        }

        if (differences.Count is not 0)
        {
            return differences;
        }

        properties.RemoveAt(properties.Count - 1);
        properties.RemoveAt(properties.Count - 1);
        required.RemoveAt(required.Count - 1);
        required.RemoveAt(required.Count - 1);

        // Upstream leaves the list out when nothing is required, and BrowserAI has to make one.
        if (required.Count is 0)
        {
            _ = schema.Remove("required");
        }

        var ours = schema.ToJsonString();

        if (!string.Equals(ours, theirs, StringComparison.Ordinal))
        {
            differences.Add($"{tool}: without {Added} its schema is {ours} and the snapshot has {theirs}");
        }

        return differences;
    }

    [Test]
    [Property("Ring", "Browser")]
    public async Task NavigatingToADataUrlReturnsANonErrorResultThatNamesThePage()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SliceRun.SharedAsync();

        // A JSON-RPC error would mean the call never reached the child.
        await Assert.That(run.NavigateEnvelope.ContainsKey("error")).IsFalse().Because(run.NavigateEnvelope.ToJsonString());

        // A tool that fails still sends a valid result, with isError in it.
        await Assert.That((bool?)run.NavigateEnvelope["result"]!["isError"] is true).IsFalse().Because(run.NavigateText);

        // A page was really loaded.
        await Assert.That(run.NavigateText).Contains("Page URL: data:text/html");
    }

    /// <summary>A screenshot comes back as a file and as the image in the answer.</summary>
    /// <remarks>
    /// Upstream sends the image only when the call has no <c>filename</c>, so BrowserAI must not add one. A real child
    /// is used, because a fake one could not show that these are the bytes upstream made.
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    public async Task AScreenshotComesBackInlineAsWellAsAsAFileWithALegibleName()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SliceRun.SharedAsync();
        var content = run.ScreenshotEnvelope["result"]?["content"]?.AsArray() ?? [];

        await Assert.That(run.ScreenshotEnvelope.ContainsKey("error")).IsFalse().Because(run.ScreenshotEnvelope["error"]?.ToJsonString() ?? string.Empty);
        await Assert.That((bool?)run.ScreenshotEnvelope["result"]!["isError"] is true).IsFalse().Because(LinesOf(run.ScreenshotEnvelope["result"]!.AsObject()));

        // Upstream names the file and writes it straight into the output folder. The answer has the path it is at.
        await Assert.That(run.ScreenshotFile).EndsWith(".png");
        await Assert.That(Path.GetDirectoryName(run.ScreenshotFile))
            .IsEqualTo(Path.Combine(run.SessionDirectory, SessionLayout.OutputFolderName));
        await Assert.That(run.ScreenshotBytes.Length).IsGreaterThan(0);

        // The first bytes of a PNG, because the file's extension proves nothing.
        await Assert.That(run.ScreenshotBytes.Take(8))
            .IsEquivalentTo(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A });

        // The image in the answer, which upstream (playwright-core 1.63.0-alpha-2026-08-31 and later) sends without
        // scaling it.
        var images = content.Where(block => (string?)block?["type"] is "image").ToList();

        await Assert.That(images.Count).IsEqualTo(1);
        await Assert.That((string?)images[0]!["mimeType"]).IsEqualTo("image/png");

        var inline = Convert.FromBase64String((string)images[0]!["data"]!);

        await Assert.That(inline.Take(8))
            .IsEquivalentTo(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A });

        var (inlineWidth, inlineHeight) = PngSize(inline);
        var (fileWidth, fileHeight) = PngSize(run.ScreenshotBytes);

        // The file is as large as the page.
        await Assert.That(fileWidth).IsEqualTo(BrowserConfiguration.DefaultViewport.Width);
        await Assert.That(fileHeight).IsEqualTo(BrowserConfiguration.DefaultViewport.Height);

        // And so is the image in the answer, by the PNG's own header.
        await Assert.That(inlineWidth).IsEqualTo(BrowserConfiguration.DefaultViewport.Width);
        await Assert.That(inlineHeight).IsEqualTo(BrowserConfiguration.DefaultViewport.Height);

        // The same bytes, so nothing encoded the image again.
        await Assert.That(inlineWidth).IsEqualTo(fileWidth);
        await Assert.That(inlineHeight).IsEqualTo(fileHeight);
        await Assert.That(inline).IsEquivalentTo(run.ScreenshotBytes);

        // Nothing of BrowserAI's is in the answer: the session's folder is there once, in upstream's own link to the
        // file. A line that BrowserAI added about the file would name it a second time.
        var texts = content.Where(block => (string?)block?["type"] is "text").ToList();

        var answerText = string.Join("\n", texts.Select(block => (string?)block!["text"]));

        await Assert.That(texts.Count).IsGreaterThanOrEqualTo(1);
        await Assert.That(answerText).Contains(run.ScreenshotFile);

        await Assert.That(answerText.Split(run.SessionDirectory, StringSplitOptions.None).Length - 1)
            .IsEqualTo(1)
            .Because($"upstream names the file once, absolutely; a second mention would be a note of ours. The answer was: {answerText}");

        // Printed and not checked: the image costs the caller tokens and the number is in no file. In a method of its own
        // that is not async, because CA1849 refuses a synchronous write inside an async one.
        Report(run, (string)images[0]!["data"]!);
    }

    /// <summary>A PNG's width and height in pixels.</summary>
    /// <remarks>
    /// The IHDR chunk is always first, with both numbers at offsets 16 and 20, so no image library is needed.
    /// </remarks>
    private static (int Width, int Height) PngSize(byte[] png) =>
        (System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)),
         System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)));

    private static void Report(SliceRun run, string base64)
    {
        var (width, height) = PngSize(run.ScreenshotBytes);

        TestContext.Current?.OutputWriter.WriteLine(
            $"inline screenshot: {run.ScreenshotBytes.Length} bytes on disk, {base64.Length} base64 characters, "
            + $"{width}x{height} pixels, file {run.ScreenshotFile}");
    }

    [Test]
    [Property("Ring", "Browser")]
    public async Task KillingThePublishedBinaryLeavesNoNodeAndNoBrowser()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SliceRun.SharedAsync();

        // The binary, its node child and a real browser with processes of its own were there. Without them, no survivors
        // would mean nothing.
        await Assert.That(run.Processes.Any(process =>
            process.ImagePath?.EndsWith(@"payload\node\node.exe", StringComparison.OrdinalIgnoreCase) is true)).IsTrue();

        await Assert.That(run.ChromiumProcesses(BrowserAiPaths.BrowsersDirectory).Count).IsGreaterThanOrEqualTo(3);

        // BrowserAI was killed from outside and ran no code after that, so only Windows, closing the last handle of its
        // job, can have ended the rest.
        var survivors = string.Join(
            ", ",
            run.Survivors.Select(process => $"{process.ProcessId} {process.ImagePath ?? "<unknown>"}"));

        await Assert.That(survivors).IsEmpty();
    }

}
