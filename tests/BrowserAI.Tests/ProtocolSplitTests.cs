// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>The MCP revisions: the caller's own choice among those BrowserAI has, and one fixed for the child.</summary>
/// <remarks>
/// <para>
/// The child never refuses a revision: it lowers a newer one and repeats an older one, both without
/// a word. So a wrong negotiation gives nothing to catch, and the negotiated revision is asserted.
/// </para>
/// <para>
/// The revision asked of the child has to be set. Left unset, the SDK's client opens with
/// <c>server/discover</c> and waits five seconds for it, which a child that drops the unknown method
/// costs at every start.
/// </para>
/// </remarks>
internal sealed class ProtocolSplitTests
{
    /// <summary>A revision older than the one the background and the child speak.</summary>
    private const string OlderRevision = "2025-06-18";

    /// <summary>The revision whose clients open with <c>server/discover</c>, as Claude Code and Codex do.</summary>
    private const string NewOpeningRevision = "2026-07-28";

    private const int MethodNotFound = -32601;

    /// <summary>SEP-2575's <c>UnsupportedProtocolVersionError</c>.</summary>
    private const int UnsupportedProtocolVersion = -32022;

    /// <summary>
    /// A client that opens with <c>initialize</c> and one that opens with <c>server/discover</c> each
    /// list the same tools and have a call answered.
    /// </summary>
    /// <remarks>
    /// Every answer after the opening counts. A server that accepts <c>2026-07-28</c> and answers
    /// <c>tools/list</c> without the <c>resultType</c> that revision requires gives Claude Code no tools
    /// at all, so a revision may be offered only when every answer is written for it. See
    /// <c>internals/facts/ai-apps.md</c>.
    /// </remarks>
    [Test]
    [Property("Ring", "Program")]
    public async Task BothOpeningsAreServedAndEachListsEveryToolAndHasACallAnswered()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        PublishedSlice.EnsureFresh();

        using var scratch = await ScratchDirectory.CreateAsync("protocol-both-openings");

        var call = new JsonObject
        {
            ["name"] = SessionToolSurface.List,
            ["arguments"] = new JsonObject { ["directory"] = scratch.Path },
        };

        JsonObject oldList;
        JsonObject oldAnswer;

        await using (var client = await startAsync())
        {
            var initialize = await client.InitializeAsync(SliceRun.OfferedProtocolVersion, listsTools: false);

            await Assert.That((string?)initialize["protocolVersion"]).IsEqualTo("2025-11-25");
            await Assert.That(initialize.ContainsKey("resultType")).IsFalse();

            oldList = await client.RoundTripAsync("tools/list", new JsonObject());
            oldAnswer = await client.RoundTripAsync("tools/call", call.DeepClone());

            // The one method the old revision has and the new one took away.
            await Assert.That((await client.RoundTripAsync("ping")).ToJsonString()).IsEqualTo("{}");
        }

        await using (var client = await startAsync())
        {
            var discover = await client.EnvelopeAsync("server/discover", AtTheNewRevision());

            await Assert.That(discover["result"]?["supportedVersions"]?.ToJsonString())
                .IsEqualTo($"[\"{NewOpeningRevision}\"]")
                .Because($"the server answered {discover.ToJsonString()}");

            await IsAtTheNewRevisionAsync(discover["result"]!);

            var newList = await client.RoundTripAsync("tools/list", AtTheNewRevision());

            await IsAtTheNewRevisionAsync(newList);
            await Assert.That((int?)newList["ttlMs"]).IsEqualTo(0);
            await Assert.That((string?)newList["cacheScope"]).IsEqualTo("private");

            // The same tools, schemas and all, with BrowserAI's own and upstream's among them.
            await Assert.That(JsonNode.DeepEquals(newList["tools"], oldList["tools"])).IsTrue();

            var names = (newList["tools"]?.AsArray() ?? []).Select(tool => (string?)tool?["name"]).ToList();

            await Assert.That(names.Count).IsGreaterThan(SessionToolSurface.Names.Count);
            await Assert.That(names).Contains(SessionToolSurface.Init);
            await Assert.That(names).Contains("browser_navigate");

            var newAnswer = await client.RoundTripAsync("tools/call", AtTheNewRevision(call));

            await IsAtTheNewRevisionAsync(newAnswer);
            await Assert.That((bool?)newAnswer["isError"] ?? false).IsFalse().Because(newAnswer.ToJsonString());
            await Assert.That(JsonNode.DeepEquals(newAnswer["content"], oldAnswer["content"])).IsTrue().Because($"{newAnswer.ToJsonString()} against {oldAnswer.ToJsonString()}");

            // A method the revision took away is refused, and so is a revision nobody has.
            await Assert.That(ErrorCode(await client.EnvelopeAsync("ping", AtTheNewRevision()))).IsEqualTo(MethodNotFound);

            var unknown = await client.EnvelopeAsync("tools/list", AtTheNewRevision(revision: "2027-01-01"));

            await Assert.That(ErrorCode(unknown)).IsEqualTo(UnsupportedProtocolVersion);
            await Assert.That(unknown["error"]?["data"]?["supported"]?.ToJsonString()).IsEqualTo($"[\"{NewOpeningRevision}\",\"{TestDefaults.CallerProtocolVersion}\",\"{OlderRevision}\",\"2025-03-26\",\"2024-11-05\"]");
        }

        async Task<RawStdioClient> startAsync() => await RawStdioClient.StartAsync(
            PublishedSlice.Executable,
            PublishedSlice.Mcp,
            scratch.Path,
            PublishedSlice.InheritedEnvironment());
    }

    [Test]
    [Property("Ring", "Program")]
    public async Task TheChildNegotiatesItsCeilingAndTheProductRecordsWhichVersionThatWas()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SliceRun.SharedAsync();

        // What BrowserAI told the client.
        await Assert.That((string?)run.InitializeResult["protocolVersion"])
            .IsEqualTo(SliceRun.OfferedProtocolVersion);

        // What the child negotiated is not visible to the caller, so the test connects to the payload's
        // child through the product's own connection.
        await Assert.That(await NegotiatedWithTheChildAsync()).IsEqualTo(BrowserProxy.ChildProtocolVersion);

        // The published program made that same check on its own child: a session whose child negotiated
        // anything else does not open.
        await Assert.That(run.InitText).Contains("Session ready.");
        await Assert.That(run.InitText).DoesNotContain("child protocol");

        // The snapshot's ceiling is measured on the child itself at every build.
        await Assert.That(BrowserProxy.ChildProtocolVersion).IsEqualTo(await SnapshotCeilingAsync());

        // The shared run read a standard error that ended. The relay's never does, because its background
        // keeps the pipe open, and reading it would wait out the hang detector.
        await Assert.That(run.StandardError).DoesNotContain("INCOMPLETE CAPTURE");
    }

    /// <summary>Starts the payload's child through the product's connection, with no browser, and reads what it negotiated.</summary>
    private static async Task<string?> NegotiatedWithTheChildAsync()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var scratch = await ScratchDirectory.CreateAsync("child-revision");
        var work = Path.Combine(scratch.Path, "work");
        _ = Directory.CreateDirectory(work);

        var options = await ChildLaunch.CreateAsync(
            RepositoryPayload.Layout,
            BrowserAiPaths.BrowsersDirectory,
            work,
            Path.Combine(work, "playwright-mcp.config.json"),
            BrowserConfiguration.Generate(new BrowserConfigurationRequest
            {
                Browser = ProvisionedBrowsers.Chromium,
                Headless = true,
                UserDataDirectory = Path.Combine(work, SessionLayout.ProfileFolderName),
                OutputDirectory = Path.Combine(work, SessionLayout.OutputFolderName),
                DownloadsDirectory = Path.Combine(work, SessionLayout.DownloadsFolderName),
                Capabilities = BrowserConfiguration.GrantedCapabilities,
            }),
            name: "playwright-mcp[child-revision]");

        await using var child = await ChildConnection.ConnectAsync(
            new DirectStdioClientTransport(options, NullLoggerFactory.Instance),
            NullLoggerFactory.Instance,
            "child-revision/",
            (_, _) => ValueTask.CompletedTask);

        return child.NegotiatedProtocolVersion;
    }

    /// <summary>
    /// A caller whose library knows only an older revision ends the connection when it is answered with a newer one.
    /// It is answered at its own, and its calls reach the background, which speaks the newer one.
    /// </summary>
    [Test]
    [Property("Ring", "Program")]
    public async Task ACallerThatAsksForAnOlderRevisionIsServedAtThatRevision()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        PublishedSlice.EnsureFresh();

        using var scratch = await ScratchDirectory.CreateAsync("protocol-older");

        await using var client = await RawStdioClient.StartAsync(
            PublishedSlice.Executable,
            PublishedSlice.Mcp,
            scratch.Path,
            PublishedSlice.InheritedEnvironment());

        var initialize = await client.InitializeAsync(OlderRevision);

        await Assert.That((string?)initialize["protocolVersion"]).IsEqualTo(OlderRevision);
        await Assert.That(OlderRevision).IsNotEqualTo(BrowserProxy.CallerProtocolVersion);

        var answer = await client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.List,
            ["arguments"] = new JsonObject { ["directory"] = scratch.Path },
        });

        await Assert.That((bool?)answer["isError"] ?? false).IsFalse().Because(answer.ToJsonString());
    }

    /// <summary>
    /// Asked for <c>server/discover</c> with no revision named, the server knows the method and refuses
    /// the request, and the child has no such method.
    /// </summary>
    /// <remarks>A revision's name can be repeated by a child that does not know it, and a method cannot.</remarks>
    [Test]
    [Property("Ring", "Program")]
    public async Task TheServerKnowsTheNewOpeningMethodAndTheChildDoesNot()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        PublishedSlice.EnsureFresh();

        var fromServer = await DiscoverAsync(
            "protocol-discover-server",
            PublishedSlice.Executable,
            PublishedSlice.Mcp,
            PublishedSlice.InheritedEnvironment());

        var fromChild = await DiscoverAsync(
            "protocol-discover-child",
            RepositoryPayload.Layout.NodeExecutable,
            [RepositoryPayload.Layout.PlaywrightMcpCli],
            ChildEnvironment.Build());

        await Assert.That(ErrorCode(fromChild)).IsEqualTo(MethodNotFound);

        // Not the exact code: that is the SDK's to change, and what counts is that the method is known.
        await Assert.That(ErrorCode(fromServer)).IsNotEqualTo(MethodNotFound);
    }

    private static async Task<JsonObject> DiscoverAsync(
        string label,
        string command,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string> environment)
    {
        using var scratch = await ScratchDirectory.CreateAsync(label);

        await using var client = await RawStdioClient.StartAsync(command, arguments, scratch.Path, environment);

        // The very first frame, before any `initialize`, as a 2026-07-28 client sends it.
        return await client.EnvelopeAsync("server/discover", new JsonObject());
    }

    /// <summary>A request's parameters with the metadata the new revision requires beside them.</summary>
    private static JsonObject AtTheNewRevision(JsonObject? parameters = null, string revision = NewOpeningRevision)
    {
        var all = (JsonObject?)parameters?.DeepClone() ?? [];

        all["_meta"] = new JsonObject
        {
            ["io.modelcontextprotocol/protocolVersion"] = revision,
            ["io.modelcontextprotocol/clientInfo"] = new JsonObject { ["name"] = RawStdioClient.DefaultClientName, ["version"] = "1" },
            ["io.modelcontextprotocol/clientCapabilities"] = new JsonObject { ["roots"] = new JsonObject() },
        };

        return all;
    }

    private static async Task IsAtTheNewRevisionAsync(JsonNode result)
    {
        await Assert.That((string?)result["resultType"]).IsEqualTo("complete").Because(result.ToJsonString());
        await Assert.That((string?)result["_meta"]?["io.modelcontextprotocol/serverInfo"]?["name"]).IsEqualTo("BrowserAI");
    }

    private static int? ErrorCode(JsonObject envelope) => (int?)envelope["error"]?["code"];

    private static async Task<string> SnapshotCeilingAsync()
    {
        using var snapshot = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(RepositoryLayout.Root.FullName, "upstream", "snapshots", "tools-list.json")));

        return snapshot.RootElement.GetProperty("protocol").GetProperty("ceiling").GetString()!;
    }
}
