// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A file on another computer is refused before Playwright hears its name, in every argument of the built-in tool
/// list that names a file.
/// </summary>
internal sealed partial class FileArgumentTests
{
    /// <summary>The arguments that speak of a file or a path and name none.</summary>
    private static readonly HashSet<string> NameNoFile =
    [
        with(StringComparer.Ordinal),

        // The path of a cookie, which is a part of an address.
        "browser_cookie_list.path",
        "browser_cookie_set.path",
        "browser_cookie_delete.path",

        // "<file>:<line>" of a test that is being debugged, which is compared and not opened.
        "browser_resume.location",

        // A choice out of a few words.
        "browser_evaluate.format",
        "browser_take_screenshot.type",
    ];

    /// <summary>
    /// A new version of Playwright can bring a tool that opens a file under a new name. It is met here: the argument goes
    /// into <see cref="FileArguments.Names"/>, or into the list above with its reason.
    /// </summary>
    [Test]
    public async Task EveryArgumentOfTheBuiltInListThatNamesAFileIsKnown()
    {
        var speaksOfAFile = ToolsWithArguments()
            .SelectMany(static tool => tool.Arguments.Select(argument => (Tool: tool.Name, Argument: argument)))
            .Where(static each => SpeaksOfAFile().IsMatch(each.Argument.Key) || SpeaksOfAFile().IsMatch(WireJson.TextMember(each.Argument.Value, "description") ?? string.Empty))
            .Select(static each => (Name: $"{each.Tool}.{each.Argument.Key}", Argument: each.Argument.Key))
            .ToList();

        var unknown = speaksOfAFile.Where(static each => !FileArguments.Names.Contains(each.Argument) && !NameNoFile.Contains(each.Name)).Select(static each => each.Name);

        await Assert.That(string.Join(", ", unknown)).IsEmpty();

        // Neither list keeps a name that Playwright took away, and the search finds what is known to be there.
        await Assert.That(string.Join(", ", NameNoFile.Except(speaksOfAFile.Select(static each => each.Name)))).IsEmpty();
        await Assert.That(string.Join(", ", FileArguments.Names.Except(speaksOfAFile.Select(static each => each.Argument)))).IsEmpty();
        await Assert.That(speaksOfAFile.Select(static each => each.Name)).Contains("browser_take_screenshot.filename");
    }

    [Test]
    public async Task AFileOnAnotherComputerIsRefusedInEveryToolThatTakesOneAndNeverReachesPlaywright()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(toolsList: await UpstreamSurface.SnapshotToolsListResultAsync());
        await sessions.OwnCode.SwitchAsync(on: true);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        string[] elsewhere = [@"\\server\share\x.png", "//server/share/x.png", @"\/server/share/x.png", @"\\?\UNC\server\share\x.png", @"\\.\pipe\x"];
        List<string> tried = [];

        foreach (var (tool, arguments) in ToolsWithArguments())
        {
            foreach (var (argument, schema) in arguments.Where(static each => FileArguments.Names.Contains(each.Key)))
            {
                foreach (var name in elsewhere)
                {
                    // In a list it stands behind one that is fine.
                    JsonNode value = WireJson.TextMember(schema, "type") is "array" ? new JsonArray("page.png", name) : name;

                    var refused = await CallAsync(rig, tool, new JsonObject
                    {
                        ["session"] = rig.Session!,
                        ["why"] = "the suite naming a file on another computer",
                        [argument] = value,
                    });

                    await Assert.That((bool?)refused["isError"]).IsTrue().Because($"{tool}, {argument} = {name}");

                    // A tool that is not offered is refused for that, with any argument.
                    if (RepositoryVerdicts.Committed.Find(tool) is { Kind: ToolVerdictKind.Allow })
                    {
                        await Assert.That(TextOf(refused)).IsEqualTo(SessionErrors.FileOnAnotherComputer(tool, argument)).Because($"{tool}, {argument} = {name}");
                    }
                }

                tried.Add(tool);
            }
        }

        await Assert.That(tried.Count).IsGreaterThan(10);
        await Assert.That(string.Join(", ", sessions.SessionChildren.SelectMany(static child => child.ToolCallsReceived).Intersect(tried, StringComparer.Ordinal))).IsEmpty();
    }

    /// <summary>A drive letter that the person mapped to a share is their own choice, and a plain name is what the tools are for.</summary>
    [Test]
    [Arguments("browser_take_screenshot", "filename", "cart.png")]
    [Arguments("browser_take_screenshot", "filename", @"Z:\pictures\cart.png")]
    [Arguments("browser_file_upload", "paths", @"Z:\pictures\cart.png")]
    [Arguments("browser_route", "pattern", "//server/share/x.png")]
    public async Task AnyOtherNameGoesToPlaywright(string tool, string argument, string value)
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child => child.Tools[tool] = new FakeToolBehaviour { RawResult = """{"content":[{"type":"text","text":"the double's answer"}]}""" },
            toolsList: await UpstreamSurface.SnapshotToolsListResultAsync());
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var answered = await CallAsync(rig, tool, new JsonObject
        {
            ["session"] = rig.Session!,
            ["why"] = "the suite naming a file that may go to Playwright",
            [argument] = argument is "paths" ? new JsonArray(value) : value,
        });

        await Assert.That(TextOf(answered)).Contains("the double's answer");
    }

    private static IEnumerable<(string Name, JsonObject Arguments)> ToolsWithArguments() =>
        UpstreamToolList.Compiled.Result()["tools"]!.AsArray()
            .Select(static tool => (WireJson.TextMember(tool, "name")!, tool!["inputSchema"]?["properties"] as JsonObject ?? []));

    [GeneratedRegex("file|path|folder|director|disk", RegexOptions.IgnoreCase)]
    private static partial Regex SpeaksOfAFile();
}
