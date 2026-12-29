// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// What a session does when nobody can tell whether its browser is installed, because the look for it
/// throws: a browser call goes through, a resume leaves the start to the first browser call, and the
/// log says that the look failed.
/// </summary>
internal sealed class UnreadableBrowserInstallTests
{
    /// <summary>What the look throws with, which has to be the failure in the log.</summary>
    private const string Said = "the suite's browsers folder cannot be read";

    /// <summary>What the log says about a look that threw.</summary>
    private const string Undetermined = "is provisioned could not be determined";

    /// <summary>What the double answers a navigation with.</summary>
    private const string Navigated = "Page URL: data:text/html,<h1>ok</h1>";

    /// <summary>The browser may well be there, so the call reaches it and its answer comes back.</summary>
    [Test]
    public async Task ACallWhoseBrowserCannotBeLookedForGoesThrough()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(TheBrowserTools, provisioningProbe: static _ => throw new IOException(Said));
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var answer = await NavigateAsync(rig, rig.Session!);

        await Assert.That((bool?)answer["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(answer));
        await Assert.That(HostConnection.TextOf(answer)).Contains(Navigated);
        await Assert.That(rig.Child.ToolCallsReceived.Count(static tool => tool == "browser_navigate")).IsEqualTo(1);
        await Assert.That(TheFailureLogged(rig)).IsEqualTo(Said);
    }

    /// <summary>
    /// The resume of a Firefox session starts the browser itself, and would wait for a whole download when
    /// there is none. So it opens the session, starts nothing, and says that the first browser call does.
    /// </summary>
    [Test]
    public async Task AResumeWhoseBrowserCannotBeLookedForLeavesTheStartToTheFirstCall()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(TheBrowserTools, opensDefaultSession: false, provisioningProbe: static _ => throw new IOException(Said));

        // Marked as installed, so that the init starts no download, which this rig has no installer for.
        await InstallationMarker.WriteAsync(Path.Combine(sessions.Environment.Paths.BrowsersDirectory, $"firefox-{BrowserAiPaths.FirefoxRevision}"));

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "cannot-be-looked-for");

        await CallOkAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the Firefox session whose browser cannot be looked for",
            ["browser"] = ProvisionedBrowsers.Firefox,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await CallOkAsync(rig, SessionToolSurface.Close, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite closing the session so that a resume opens it again",
        });

        var resumed = await rig.Client.RoundTripAsync("tools/call", Call(SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite resuming a session whose browser cannot be looked for",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        }));

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(resumed));
        await Assert.That(HostConnection.TextOf(resumed)).Contains(SessionManager.WhatTheFirstBrowserCallReopens);
        await Assert.That(TheFailureLogged(rig)).IsEqualTo(Said);

        // No call of the resume's own reached the new child, so it started no browser.
        var child = sessions.SessionChildren[^1];

        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(2);
        await Assert.That(child.ToolCallsReceived).IsEmpty();

        // The first browser call starts it.
        await Assert.That(HostConnection.TextOf(await NavigateAsync(rig, directory))).Contains(Navigated);
        await Assert.That(child.BrowserIsOpen).IsTrue();
    }

    /// <summary>Programs each session's double with the two tools these tests need.</summary>
    private static void TheBrowserTools(FakePlaywrightChild child)
    {
        child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = $$"""{"content":[{"type":"text","text":"{{Navigated}}"}]}""" };
        child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
    }

    /// <summary>The failure beside the log's word about the look, or a sentence that says there is none.</summary>
    private static string TheFailureLogged(McpTestHarness rig) =>
        rig.Logs.Records.FirstOrDefault(static record => record.Message.Contains(Undetermined, StringComparison.Ordinal)) is { } logged
            ? logged.Exception?.Message ?? $"The record '{logged.Message}' carries no failure."
            : "The log says nothing about a look for a browser that failed.";

    private static Task<JsonObject> NavigateAsync(McpTestHarness rig, string directory) =>
        rig.Client.RoundTripAsync("tools/call", Call("browser_navigate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite calling a browser nobody can look for",
            ["url"] = "data:text/html,<h1>ok</h1>",
        }));

    /// <summary>Calls one tool that has to succeed for the test to mean anything.</summary>
    private static async Task CallOkAsync(McpTestHarness rig, string tool, JsonObject arguments)
    {
        var answer = await rig.Client.RoundTripAsync("tools/call", Call(tool, arguments));

        await Assert.That((bool?)answer["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(answer));
    }

    private static JsonObject Call(string tool, JsonObject arguments) => new()
    {
        ["name"] = tool,
        ["arguments"] = arguments,
    };
}
