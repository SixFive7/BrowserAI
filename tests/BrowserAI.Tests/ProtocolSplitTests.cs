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

/// <summary>
/// The protocol revisions: two offered upward to the caller, one pinned downward
/// to the child.
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ <b>Changed 2026-10-08 (previously "The protocol split: newest upward to the
/// caller, pinned downward to the child").</b> The caller is offered exactly
/// <c>2025-11-25</c>, the one revision whose answers BrowserAI writes correctly,
/// and the child is pinned to its own ceiling, which is the same value today for
/// a different reason. The two are still two negotiations and the code still
/// keeps them apart.
/// </para>
/// <para>
/// ⚠️ <i>Corrected 2026-12-25 (previously "The caller is offered exactly
/// <c>2025-11-25</c>, the one revision whose answers BrowserAI writes correctly", and
/// "one offered upward to the caller" above):</i> the caller is offered
/// <c>2026-07-28</c> as well, by a build that writes its answers for it. A caller chooses
/// by how it opens, and the child stays where it was.
/// </para>
/// <para>
/// <b>The child never rejects a version.</b> It caps a newer one and echoes an
/// older one, both silently -- verified from both directions, so a mis-negotiation
/// produces nothing to catch and the negotiated value has to be asserted
/// instead. That is why the product checks it at startup and why this exists.
/// </para>
/// <para>
/// <b>Pinning the client half is not optional.</b> Left unset, the SDK client
/// prefers <c>2026-07-28</c> and probes with <c>server/discover</c> first,
/// bounded by a five-second <c>DiscoverProbeTimeout</c>. Against a child that
/// drops the unknown method that is a flat five seconds per spawn, against a
/// ~300 ms baseline, presenting as "browser automation got slow" with no error
/// anywhere. The child here answers <c>-32601</c> instead of dropping it, so
/// the cost would be small today and is one upstream refactor away from being
/// large.
/// </para>
/// </remarks>
internal sealed class ProtocolSplitTests
{
    /// <summary>
    /// A revision older than the child's ceiling, and older than anything
    /// BrowserAI would choose on its own.
    /// </summary>
    private const string OlderRevision = "2025-06-18";

    /// <summary>The revision Claude Code opens with since 2026-09-30, by <c>server/discover</c>.</summary>
    private const string NewOpeningRevision = "2026-07-28";

    private const int MethodNotFound = -32601;

    /// <summary>SEP-2575's <c>UnsupportedProtocolVersionError</c>.</summary>
    private const int UnsupportedProtocolVersion = -32022;

    /// <summary>
    /// The published binary serves a client that opens with <c>initialize</c> and one that
    /// opens with <c>server/discover</c>: each lists the same tools, the whole surface, and
    /// each has a call answered.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Both openings are the ones Claude Code sends</b>, the second by default since
    /// 2026-09-30, and Codex since 0.180. From that day until 2026-10-08 the installed
    /// 1.1.0 accepted <c>2026-07-28</c> and then answered <c>tools/list</c> without the
    /// <c>resultType</c> the revision requires, and 145 of 153 connections to it listed no
    /// tool at all. So what this holds is every answer after the opening and not the
    /// opening alone: a revision may be offered only by a build whose every answer is
    /// written for it
    /// ([kb](../../internals/kb/mcp/protocol.md#both-revisions-served----measured-2026-12-25)).
    /// </para>
    /// <para>
    /// ⚠️ <b>Changed 2026-12-25 (previously
    /// <c>TheNewOpeningRequestIsRefusedWithTheOneRevisionBrowserAiOffersAndTheOldOneListsTheTools</c>,
    /// which held <c>server/discover</c> to a <c>-32022</c> naming <c>2025-11-25</c> alone
    /// and the <c>initialize</c> after it to a list).</b> That was the pin of 2026-10-08,
    /// which stood until the answers were written. Watched red against the build that
    /// refused the new opening.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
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

            // The same tools, schemas and all, and the whole surface: BrowserAI's own and
            // upstream's, by the names of both.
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
            await Assert.That(unknown["error"]?["data"]?["supported"]?.ToJsonString()).IsEqualTo($"[\"{NewOpeningRevision}\",\"{TestDefaults.CallerProtocolVersion}\"]");
        }

        async Task<RawStdioClient> startAsync() => await RawStdioClient.StartAsync(
            PublishedSlice.Executable,
            PublishedSlice.Mcp,
            scratch.Path,
            PublishedSlice.InheritedEnvironment());
    }

    [Test]
    public async Task TheChildNegotiatesItsCeilingAndTheProductRecordsWhichVersionThatWas()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SliceRun.SharedAsync();

        // The caller half: what BrowserAI told the raw client.
        await Assert.That((string?)run.InitializeResult["protocolVersion"])
            .IsEqualTo(SliceRun.OfferedProtocolVersion);

        // The child half. It is not visible on the wire at all: the caller sees only its
        // own negotiation.
        //
        // ⚠️ READ FROM A CONNECTION OF THE TEST'S OWN since 2026-12-28. Corrected
        // (previously read from the line "child protocol:" of the init answer, and until
        // 2026-10-08 from the process log): that line told a model nothing and is gone. So
        // the payload's own child is connected to through the product's connection, which
        // keeps the revision the handshake ended at and gives up on any other.
        await Assert.That(await NegotiatedWithTheChildAsync()).IsEqualTo(BrowserProxy.ChildProtocolVersion);

        // And the published binary got past that same check with its own child: a session
        // whose child negotiated anything else is not opened.
        await Assert.That(run.InitText).Contains("Session ready.");
        await Assert.That(run.InitText).DoesNotContain("child protocol");

        // And the pin itself is the child's measured ceiling and not a
        // number somebody liked: the same value the snapshot generator recorded
        // by probing the child from both directions on every build.
        await Assert.That(BrowserProxy.ChildProtocolVersion).IsEqualTo(await SnapshotCeilingAsync());

        // And the run every arm on it shares read a stderr that ended. From 2026-10-09 to
        // 2026-12-26 it read the relay's, which outlives its background and so held the
        // pipe open, and the run waited out the hang detector, 5 minutes, for a text no
        // arm reads.
        await Assert.That(run.StandardError).DoesNotContain("INCOMPLETE CAPTURE");
    }

    /// <summary>Starts the payload's child through the product's connection, with no browser, and reads what it negotiated.</summary>
    /// <returns>The revision.</returns>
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
    /// A caller offering an older revision is answered with the one BrowserAI
    /// offers, which is the caller's to accept.
    /// </summary>
    /// <remarks>
    /// <b>Changed 2026-10-08 with the pin (previously
    /// <c>ACallerMayNegotiateARevisionOlderThanTheOneUsedWithTheChild</c>, which held
    /// the answer to be the caller's own <c>2025-06-18</c>).</b> With
    /// <c>ProtocolVersion</c> set, the SDK's <c>initialize</c> answers the configured
    /// revision and echoes a caller's only when none is configured, which the
    /// 2025-11-25 lifecycle allows a server whose one revision that is. Codex offers
    /// <c>2025-06-18</c> and accepts the answer: <c>rmcp</c> 3.2.0's handshake keeps
    /// whatever revision the server names, read in its own code and served by the
    /// suite's real Codex arms. Watched both ways on 2026-10-08: this assertion red
    /// against the unpinned build, which answered <c>2025-06-18</c>, and the old one
    /// red against the pinned build.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ACallerOfferingAnOlderRevisionIsAnsweredWithTheOneBrowserAiOffers()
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

        await Assert.That((string?)initialize["protocolVersion"]).IsEqualTo(BrowserProxy.CallerProtocolVersion);
        await Assert.That(OlderRevision).IsNotEqualTo(BrowserProxy.CallerProtocolVersion);
    }

    /// <summary>
    /// Both ends are asked for <c>server/discover</c> with no revision named: the
    /// server knows the method and refuses the request, and the child has no such
    /// method.
    /// </summary>
    /// <remarks>
    /// <b>Renamed 2026-10-08 (previously
    /// <c>TheServerReachesARevisionTheChildDoesNotImplement</c>).</b> The server no
    /// longer serves that revision: it refuses every request naming one, as the arm
    /// above holds. What this still shows is that the two ends differ by a method,
    /// which a version string cannot show because a version can be echoed. <i>Added
    /// 2026-12-25 by addition:</i> the server serves that revision again, to a request
    /// that names it, and the request here names none.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheServerKnowsTheNewOpeningMethodAndTheChildDoesNot()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        PublishedSlice.EnsureFresh();

        // `server/discover` exists only from 2026-07-28, the revision that
        // removed `initialize`, and asking both ends the same question tells
        // the two apart by method.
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

        // The child does not have the method.
        await Assert.That(ErrorCode(fromChild)).IsEqualTo(MethodNotFound);

        // BrowserAI does. It refuses this particular call for a different reason
        // -- the request carries no per-request metadata naming a protocol
        // version -- and the assertion is deliberately "not method-not-found"
        // and not the exact code, because the code is the SDK's to change
        // and the routing is the fact under test.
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

        // Sent as the very first frame, before `initialize`, which is what a
        // 2026-07-28 client does.
        return await client.EnvelopeAsync("server/discover", new JsonObject());
    }

    /// <summary>A request's parameters with the metadata the new revision requires beside them.</summary>
    /// <param name="parameters">The request's own parameters, or <see langword="null"/> for none.</param>
    /// <param name="revision">The revision to name.</param>
    /// <returns>A fresh object.</returns>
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
            Path.Combine(RepositoryLayout.Root.FullName, "upstream-snapshots", "tools-list.json")));

        return snapshot.RootElement.GetProperty("protocol").GetProperty("ceiling").GetString()!;
    }
}
