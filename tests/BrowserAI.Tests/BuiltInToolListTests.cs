// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The tool list compiled into the binary: answered with no Playwright running, each session's child held to
/// it byte for byte, and what a difference says.
/// </summary>
internal sealed class BuiltInToolListTests
{
    /// <summary>
    /// It looks for Playwright's <c>cli.js</c> by command line and not for the payload's <c>node.exe</c>, because
    /// the server's own stray sweep can run that <c>node.exe</c> in this job for its registry reap.
    /// </summary>
    [Test]
    [Property("Ring", "Program")]
    public async Task ThePublishedServerAnswersTheToolListWithNoPlaywrightServerRunning()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        PublishedSlice.EnsureFresh();

        using var scratch = await ScratchDirectory.CreateAsync("built-in-list");

        await using var client = await RawStdioClient.StartAsync(
            PublishedSlice.Executable,
            PublishedSlice.Mcp,
            scratch.Path,
            PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion, listsTools: false);

        var listed = await client.RoundTripAsync("tools/list", new JsonObject());

        var payload = Path.Combine(PublishedSlice.Directory, "payload") + Path.DirectorySeparatorChar;
        var cli = Path.Combine("mcp", "node_modules", "@playwright", "mcp", "cli.js");

        var playwrightServers = client.JobProcessIds()
            .Where(processId => processId != client.ProcessId)
            .Select(processId => (Id: processId, Image: ProcessCommandLine.ImagePathOf(processId), CommandLine: ProcessCommandLine.Of(processId)))
            .Where(member => member.Image?.StartsWith(payload, StringComparison.OrdinalIgnoreCase) is true
                && member.CommandLine?.Contains(cli, StringComparison.OrdinalIgnoreCase) is true)
            .Select(member => $"{member.Id} {member.CommandLine}")
            .ToList();

        await Assert.That(string.Join("; ", playwrightServers)).IsEmpty();

        var expected = SessionToolSurface.Rewrite(UpstreamToolList.Compiled.Result(), RepositoryVerdicts.Committed);

        await Assert.That(string.Join(", ", Names(listed)))
            .IsEqualTo(string.Join(", ", Names(expected)));
    }

    /// <summary>
    /// <c>browserai_init</c> asks the session's child for its tools and refuses one whose list differs, so a
    /// session that opens has matched. No browser starts.
    /// </summary>
    /// <remarks>
    /// It cannot see a check that is gone altogether:
    /// <c>ErrorCatalogueTests.TheInstallIsBrokenRowIsEmittedByASessionChildWhoseListDiffers</c> does.
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    [Arguments("chromium")]
    [Arguments("firefox")]
    public async Task ASessionOpensInEachFamilyBecauseItsChildListsTheCompiledToolsByteForByte(string browser)
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        if (browser is "firefox")
        {
            await SuiteEnvironment.RequireProvisionedFirefoxAsync();
        }
        else
        {
            await SuiteEnvironment.RequireProvisionedChromiumAsync();
        }

        PublishedSlice.EnsureFresh();

        using var scratch = await ScratchDirectory.CreateAsync($"built-in-list-{browser}");

        await using var client = await RawStdioClient.StartAsync(
            PublishedSlice.Executable,
            PublishedSlice.Mcp,
            scratch.Path,
            PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var session = Path.Combine(scratch.Path, "session");

        var opened = await client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Init,
            ["arguments"] = new JsonObject
            {
                ["directory"] = session,
                ["browser"] = browser,
                ["purpose"] = "the built-in tool list's own check",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            },
        });

        var text = string.Concat((opened["content"]?.AsArray() ?? []).Select(block => (string?)block?["text"] ?? string.Empty));

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(text);
        await Assert.That(text).Contains("Session ready.");

        _ = await client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Destroy,
            ["arguments"] = new JsonObject
            {
                ["directory"] = session,
                ["why"] = "the suite's own session, done",
            },
        });
    }

    [Test]
    public async Task TheCompiledListIsTheCommittedSnapshotsToolsWithTheIndentationTakenOut()
    {
        var committed = await File.ReadAllBytesAsync(SnapshotPath);
        var reread = UpstreamToolList.Parse(committed, SnapshotPath);

        await Assert.That(UpstreamToolList.Compiled.ResultBytes.SequenceEqual(reread.ResultBytes)).IsTrue();

        // The same tools, in the same order, as the committed file's own parse.
        using var snapshot = System.Text.Json.JsonDocument.Parse(committed);
        var names = snapshot.RootElement.GetProperty("tools").EnumerateArray().Select(tool => tool.GetProperty("name").GetString()).ToList();

        await Assert.That(UpstreamToolList.Compiled.Count).IsEqualTo(names.Count);
        await Assert.That(string.Join(", ", Names(UpstreamToolList.Compiled.Result()))).IsEqualTo(string.Join(", ", names));

        // Nothing outside a string survived: no newline, no indent.
        await Assert.That(Encoding.UTF8.GetString(UpstreamToolList.Compiled.ResultBytes)).DoesNotContain("\n");
    }

    [Test]
    public async Task TheBinaryCarriesTheSnapshotByteForByte()
    {
        var snapshot = await File.ReadAllBytesAsync(SnapshotPath);

        var carried = (await ResourceAsync(typeof(UpstreamToolList).Assembly, UpstreamToolList.ResourceName)).AsSpan().SequenceEqual(snapshot);

        await Assert.That(carried).IsTrue();
    }

    [Test]
    public async Task EveryDifferenceNamesTheFirstToolItMeets()
    {
        var list = UpstreamToolList.Parse(Encoding.UTF8.GetBytes(Two), "two");

        // The same bytes are the same list; the snapshot's indentation is not part of it.
        await Assert.That(list.FirstDifference(Encoding.UTF8.GetBytes(Two))).IsNull();
        await Assert.That(UpstreamToolList.Parse(Encoding.UTF8.GetBytes("{\n  \"count\": 2,\n  \"tools\": " + Two[9..^1] + "\n}"), "indented").FirstDifference(Encoding.UTF8.GetBytes(Two))).IsNull();

        // A definition that differs, a name that differs, one more and one fewer.
        await Assert.That(list.FirstDifference(Encoding.UTF8.GetBytes(Two.Replace("\"b\"", "\"B\"", StringComparison.Ordinal))))
            .IsEqualTo("'second', whose definition differs");
        await Assert.That(list.FirstDifference(Encoding.UTF8.GetBytes(Two.Replace("\"second\"", "\"other\"", StringComparison.Ordinal))))
            .IsEqualTo("'second', where the browser server lists 'other'");
        await Assert.That(list.FirstDifference(Encoding.UTF8.GetBytes(Two[..^2] + ",{\"name\":\"third\",\"description\":\"c\"}]}")))
            .IsEqualTo("'third', which the browser server lists and this BrowserAI does not");
        await Assert.That(list.FirstDifference(Encoding.UTF8.GetBytes("{\"tools\":[" + Two[10..Two.IndexOf("},{", StringComparison.Ordinal)] + "}]}")))
            .IsEqualTo("'second', which this BrowserAI lists and the browser server does not");

        // The child's own whitespace is a difference.
        await Assert.That(list.FirstDifference(Encoding.UTF8.GetBytes(Two.Replace("[{", "[ {", StringComparison.Ordinal))))
            .IsNotNull();

        // A list with the same tools and something else beside them.
        await Assert.That(list.FirstDifference(Encoding.UTF8.GetBytes(Two[..^1] + ",\"nextCursor\":\"x\"}")))
            .IsEqualTo("in the answer outside the tools, which are the same");

        // An answer that is no list at all.
        await Assert.That(list.FirstDifference("{\"content\":[]}"u8)).IsEqualTo("its answer, which holds no list of tools");
    }

    private const string Two =
        """{"tools":[{"name":"first","description":"a","inputSchema":{"type":"object"}},{"name":"second","description":"b","inputSchema":{"type":"object"}}]}""";

    private static string SnapshotPath { get; } = Path.Combine(RepositoryLayout.Root.FullName, "upstream", "snapshots", "tools-list.json");

    private static async Task<byte[]> ResourceAsync(System.Reflection.Assembly assembly, string name)
    {
        using var stream = assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The build embedded no resource named '{name}'.");
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        return copy.ToArray();
    }

    private static List<string?> Names(JsonObject result) =>
        [.. (result["tools"]?.AsArray() ?? []).Select(tool => (string?)tool?["name"])];
}
