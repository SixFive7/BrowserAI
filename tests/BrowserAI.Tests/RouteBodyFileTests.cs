// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// <c>browser_route</c>'s <c>bodyFile</c> answers a page with a file from the
/// session's output folder, and with no file from anywhere else.
/// </summary>
/// <remarks>
/// <para>
/// <b>Added 2026-12-21 with <c>@playwright/mcp</c> 0.0.88</b>, which gave
/// <c>browser_route</c> a <c>bodyFile</c>: the bytes of a file on this machine,
/// handed to a page as the answer to a request. A file a page is handed is a file
/// the page can send anywhere, so where such a file may come from is the whole of
/// the risk. Upstream resolves the name with the same <c>checkFile</c> that holds
/// a write, whose roots are <c>outputDir</c> and the child's working directory,
/// and BrowserAI writes both as <c>&lt;session&gt;\output</c>
/// (<see cref="FileAccessRootTests"/>). So the session's own record and its
/// browser profile, which sit beside <c>output</c>, are outside them, and that is
/// what this measures through the published binary and a real browser.
/// </para>
/// <para>
/// <b>Both directions, because either alone is satisfiable by a broken
/// product</b>: a child that refused every file would pass the refusals, and one
/// that refused none would pass the file that is served. The refusal is read for
/// upstream's own words, so an error of some other kind does not count as one.
/// </para>
/// </remarks>
internal sealed class RouteBodyFileTests
{
    /// <summary>The text the served file carries, which the page must then show.</summary>
    private const string Served = "served from a file in the session's output folder";

    /// <summary>
    /// A file in the output folder is served, and a file elsewhere in the session or
    /// outside it is refused before any route is set.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AFileInTheOutputFolderIsServedAndOneOutsideItIsRefused()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        PublishedSlice.EnsureFresh();

        using var scratch = await ScratchDirectory.CreateAsync("route-body-file");

        await using var client = await RawStdioClient.StartAsync(
            PublishedSlice.Executable,
            PublishedSlice.Mcp,
            scratch.Path,
            PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var session = Path.Combine(scratch.Path, "routed");
        var output = Path.Combine(session, SessionLayout.OutputFolderName);

        var created = await CallAsync(client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "the suite checking where browser_route may take a file from",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)created["isError"]).IsNotEqualTo(true).Because(TextOf(created));

        var started = await CallAsync(client, "browser_navigate", new JsonObject
        {
            ["url"] = SliceRun.TargetUrl,
            [SessionToolSurface.SessionParameter] = session,
            [SessionToolSurface.WhyParameter] = "the suite starting the session's browser",
        });

        await Assert.That((bool?)started["isError"]).IsNotEqualTo(true).Because(TextOf(started));

        // ── The file that must be SERVED ────────────────────────────────────
        await File.WriteAllTextAsync(Path.Combine(output, "served.html"), $"<!doctype html><title>served</title><h1>{Served}</h1>");

        var routed = await CallAsync(client, "browser_route", new JsonObject
        {
            ["pattern"] = "**/inside",
            ["bodyFile"] = "served.html",
            [SessionToolSurface.SessionParameter] = session,
            [SessionToolSurface.WhyParameter] = "the suite answering a request with a file from the output folder",
        });

        await Assert.That((bool?)routed["isError"])
            .IsNotEqualTo(true)
            .Because($"a relative name in the output folder was refused, so bodyFile cannot be used at all. The answer was: {TextOf(routed)}");

        var loaded = await CallAsync(client, "browser_navigate", new JsonObject
        {
            ["url"] = "http://route.invalid/inside",
            [SessionToolSurface.SessionParameter] = session,
            [SessionToolSurface.WhyParameter] = "the suite loading the page the route answers",
        });

        await Assert.That((bool?)loaded["isError"]).IsNotEqualTo(true).Because(TextOf(loaded));

        // Read off the page, because a navigation's snapshot goes to a file and
        // an evaluation's answer comes back in the call's own text.
        var shown = TextOf(await CallAsync(client, "browser_evaluate", new JsonObject
        {
            ["function"] = "() => document.querySelector('h1')?.textContent ?? 'no heading'",
            [SessionToolSurface.SessionParameter] = session,
            [SessionToolSurface.WhyParameter] = "the suite reading what the routed page shows",
        }));

        await Assert.That(shown)
            .Contains(Served)
            .Because($"the routed page should show the file's text, and the page said: {shown}");

        // ── The files that must be REFUSED ──────────────────────────────────
        //
        // The session's own record, beside the output folder, and a file in the
        // directory above the session, which this test owns. Each exists, so a
        // refusal is the roots refusing and not a missing file.
        var outsideTheSession = Path.Combine(scratch.Path, "outside-the-session.html");
        await File.WriteAllTextAsync(outsideTheSession, "<!doctype html><h1>outside the session</h1>");

        var record = Path.Combine(session, SessionLayout.DataFileName);

        await Assert.That(File.Exists(record)).IsTrue().Because($"the session's record should be at '{record}', so the refusal below is of a file that is there");

        var aimed = new (string BodyFile, string Pattern)[]
        {
            (Path.Combine("..", SessionLayout.DataFileName), "**/the-record"),
            (record, "**/the-record-by-its-full-name"),
            (outsideTheSession, "**/outside"),
            (@"..\..\outside-the-session.html", "**/outside-by-climbing"),
        };

        foreach (var (bodyFile, pattern) in aimed)
        {
            var refused = await CallAsync(client, "browser_route", new JsonObject
            {
                ["pattern"] = pattern,
                ["bodyFile"] = bodyFile,
                [SessionToolSurface.SessionParameter] = session,
                [SessionToolSurface.WhyParameter] = "the suite aiming bodyFile outside the output folder, which must not succeed",
            });

            var text = TextOf(refused);

            await Assert.That((bool?)refused["isError"])
                .IsTrue()
                .Because($"bodyFile '{bodyFile}' was NOT refused, so a route can hand a page a file from outside the session's output folder. The answer was: {text}");

            await Assert.That(text)
                .Contains("outside allowed roots")
                .Because($"bodyFile '{bodyFile}' produced an error that is not upstream's file-access refusal, so this arm proves nothing about where a file may come from. The answer was: {text}");
        }

        // No refused route was set: the one route standing is the served one.
        var listed = TextOf(await CallAsync(client, "browser_route_list", new JsonObject
        {
            [SessionToolSurface.SessionParameter] = session,
            [SessionToolSurface.WhyParameter] = "the suite reading which routes stand",
        }));

        foreach (var (_, pattern) in aimed)
        {
            await Assert.That(listed).DoesNotContain(pattern).Because($"a refused route should not stand, and the list was: {listed}");
        }

        await Assert.That(listed).Contains("**/inside").Because($"the served route should stand, and the list was: {listed}");

        var destroyed = await CallAsync(client, SessionToolSurface.Destroy, new JsonObject
        {
            ["directory"] = session,
            [SessionToolSurface.WhyParameter] = "the run is over",
        });

        await DestroyAnswer.AccountsForWhatItLeftAsync(TextOf(destroyed), (bool?)destroyed["isError"], session);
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
