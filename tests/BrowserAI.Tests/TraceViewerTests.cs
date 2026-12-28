// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using BrowserAI.App.Page;
using BrowserAI.Coordination;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The link on the conversations page that opens a session's trace in Playwright's own
/// trace viewer (Q317 c): what it opens, what the viewer may read, from where, and until
/// when.
/// </summary>
/// <remarks>
/// <b>The protocol arms stand a few small files in for the viewer</b>, because what they
/// hold is the server's; <see cref="InARealBrowserATraceOpensFromItsLinkAndReplaysWhatTheAgentDid"/>
/// opens the payload's viewer on a trace the published server recorded.
/// </remarks>
internal sealed class TraceViewerTests
{
    private const string Secret = "what no trace viewer may hand out";

    /// <summary>
    /// Each trace is a link on the page that opens the viewer in a tab of its own, on a port
    /// and a token that are not the page's, with the trace's own files listed for it and the
    /// next trace of the folder left out.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ATraceIsALinkThatOpensItInTheViewerOnAPortOfItsOwn()
    {
        await using var served = await ServedAsync();

        var rig = await RigAsync(served);

        var page = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Sessions));
        var trace = (await rig.TracesAsync()).Single(entry => entry.Name is "trace-1.trace");

        // In the inspector and in the list, each with an id of its own.
        foreach (var prefix in new[] { "it-", "lt-" })
        {
            await Assert.That(page.Body).Contains($"<a id=\"{prefix}{trace.Id}\" href=\"trace?id={trace.Id}\" target=\"_blank\" rel=\"noopener\">trace-1.trace</a>");
        }

        await Assert.That(page.Body).Contains("Recordings Playwright can replay, in the session's output folder. Each opens in Playwright's trace viewer, in a new tab.");

        var opened = await rig.OpenAsync(trace);

        await Assert.That(opened.Status).IsEqualTo(303).Because(opened.Raw);
        await Assert.That(opened.Values("Set-Cookie")).IsEmpty();

        var address = new Uri(opened.Header("Location")!);

        await Assert.That(address.Host).IsEqualTo("127.0.0.1");
        await Assert.That(address.Port).IsNotEqualTo(rig.Gate.Port);
        await Assert.That(address.AbsoluteUri).DoesNotContain(rig.Gate.Token);
        await Assert.That(address.AbsoluteUri).EndsWith("/index.html?localServer=&trace=file%3Fpath%3Dtrace-1.json%26opened%3D1");

        // The page's port is another origin on the same site, which is what a browser says of
        // the link's own navigation. The token leaves the address as the page's own does.
        string[] fromThePage = ["Sec-Fetch-Site: same-site", "Sec-Fetch-Mode: navigate", "Sec-Fetch-Dest: document"];

        var traded = await SendAsync(address, address.PathAndQuery, fromThePage);

        await Assert.That(traded.Status).IsEqualTo(303).Because(traded.Raw);
        await Assert.That(traded.Header("Set-Cookie")!).StartsWith($"browserai-{address.Port}=").And.EndsWith("; HttpOnly; SameSite=Strict");

        var plain = traded.Header("Location")!;

        await Assert.That(plain).DoesNotContain(address.Segments[1]);
        await Assert.That(plain).IsEqualTo("/" + address.Segments[2] + "index.html?localServer=&trace=file%3Fpath%3Dtrace-1.json%26opened%3D1");

        var viewer = await SendAsync(address, plain, [.. fromThePage, "Cookie: " + traded.Header("Set-Cookie")!.Split(';')[0]]);

        await Assert.That(viewer.Status).IsEqualTo(200).Because(viewer.Raw);
        await Assert.That(viewer.Body).IsEqualTo("the viewer");
        await Assert.That(viewer.Header("Content-Type")).IsEqualTo("text/html; charset=utf-8");
        await Assert.That(viewer.Header("X-Content-Type-Options")).IsEqualTo("nosniff");
        await Assert.That(viewer.Header("Referrer-Policy")).IsEqualTo("no-referrer");
        await Assert.That(viewer.Header("X-Frame-Options")).IsEqualTo("SAMEORIGIN");
        await Assert.That(viewer.Header("Content-Security-Policy")).Contains("default-src 'none'; script-src 'self';").And.Contains("; frame-src 'self' data:;");

        var script = await FileAsync(address, "assets/viewer.js", route: string.Empty);

        await Assert.That(script.Body).IsEqualTo("the viewer's script");
        await Assert.That(script.Header("Content-Type")).IsEqualTo("text/javascript; charset=utf-8");

        // The list the viewer reads the trace from: its own files and what lies beside it,
        // and not the folder's other trace.
        var listed = JsonNode.Parse((await FileAsync(address, "trace-1.json")).Body)!["entries"]!.AsArray();

        await Assert.That(listed.Select(entry => (string)entry!["name"]!).ToArray()).IsEquivalentTo(
            ["resources/page.html", "screencast/frame.jpeg", "trace-1.network", "trace-1.stacks", "trace-1.trace"]);

        foreach (var entry in listed)
        {
            var file = await SendAsync(address, Prefix(address) + (string)entry!["path"]!, "Sec-Fetch-Site: same-origin", "Sec-Fetch-Dest: empty");

            await Assert.That(file.Status).IsEqualTo(200).Because((string)entry["name"]!);
            await Assert.That(file.Body).IsEqualTo("in " + (string)entry["name"]!);
            await Assert.That(file.Header("Content-Security-Policy")).IsEqualTo("sandbox");
        }

        // The same folder is served once, whatever number of its traces is opened.
        var second = await rig.OpenAsync((await rig.TracesAsync()).Single(entry => entry.Name is "trace-12.trace"));

        await Assert.That(new Uri(second.Header("Location")!).Port).IsEqualTo(address.Port);
        await Assert.That(rig.Viewers.Count).IsEqualTo(1);

        // The same trace opened again has another address: the viewer keeps what it read under
        // each, and an agent may have recorded more since. The list behind it is the same one.
        var again = new Uri((await rig.OpenAsync(trace)).Header("Location")!);

        await Assert.That(again.Query).IsNotEqualTo(address.Query);
        await Assert.That(again.Segments.SequenceEqual(address.Segments)).IsTrue();

        var relisted = await SendAsync(again, Prefix(again) + "file?path=trace-1.json&opened=3", "Sec-Fetch-Site: same-origin", "Sec-Fetch-Dest: empty");

        await Assert.That(JsonNode.Parse(relisted.Body)!["entries"]!.AsArray().Count).IsEqualTo(listed.Count);
    }

    /// <summary>
    /// The viewer reads the trace's own folder and nothing else: no spelling of a path leads
    /// out of it, and neither does a link inside it.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheViewerIsHandedNothingOutsideTheTracesOwnFolder()
    {
        await using var served = await ServedAsync();

        var rig = await RigAsync(served);

        var outside = Directory.CreateDirectory(Path.Combine(rig.Page.Folder, "outside")).FullName;

        await File.WriteAllTextAsync(Path.Combine(outside, "secret.txt"), Secret);
        await File.WriteAllTextAsync(Path.Combine(outside, "trace-9.trace"), Secret);
        await File.WriteAllTextAsync(Path.Combine(rig.Session, "output", "secret.txt"), Secret);
        await PathAliases.JunctionAsync(Path.Combine(rig.Traces, "attachments"), outside);

        var trace = (await rig.TracesAsync()).Single(entry => entry.Name is "trace-1.trace");
        var address = new Uri((await rig.OpenAsync(trace)).Header("Location")!);

        // The control: a name the folder holds is handed out.
        await Assert.That((await FileAsync(address, "trace-1.trace")).Status).IsEqualTo(200);

        string[] refused =
        [
            @"..\secret.txt",
            "../secret.txt",
            "resources/../../secret.txt",
            Path.Combine(rig.Session, "output", "secret.txt"),
            Path.Combine(outside, "secret.txt"),
            Path.Combine(rig.Traces, "trace-1.trace"),
            @"\\127.0.0.1\" + outside.Replace(':', '$') + @"\secret.txt",
            @"\\?\" + Path.Combine(outside, "secret.txt"),
            "attachments/secret.txt",
            @"attachments\secret.txt",
            "trace-1.trace::$DATA",
            "TRACE-1.TRACE",
            "../../../outside/trace-9.json",
            Path.Combine(outside, "trace-9.json"),
            "traces.dir",
            string.Empty,
        ];

        foreach (var name in refused)
        {
            var answer = await FileAsync(address, name);

            await Assert.That(answer.Status).IsEqualTo(404).Because(name);
            await Assert.That(answer.Body).IsEmpty().Because(name);
        }

        await Assert.That((await FileAsync(address, "trace-1.json")).Body).DoesNotContain("secret");

        // And the viewer's own files are the viewer's: no route walks out of its folder.
        foreach (var route in new[] { "../outside/secret.txt", "..%2Foutside%2Fsecret.txt", "assets/../../outside/secret.txt", "C:/outside/secret.txt" })
        {
            await Assert.That((await FileAsync(address, route, route: string.Empty)).Status).IsEqualTo(404).Because(route);
        }

        // A trace folder that is itself a link is not opened at all.
        var linked = Directory.CreateDirectory(Path.Combine(rig.Page.Folder, "linked", "output")).Parent!.FullName;

        await PathAliases.JunctionAsync(Path.Combine(linked, "output", "traces"), outside);
        await rig.ShowAsync(linked);

        var answered = await rig.OpenAsync((await rig.TracesAsync()).Single());

        await Assert.That(answered.Status).IsEqualTo(404);
        await Assert.That(answered.Body).IsEqualTo(PageService.TraceIsGone);
        await Assert.That(rig.Viewers.Count).IsEqualTo(1);
    }

    /// <summary>
    /// The viewer answers its own address and no other: without the token nothing, its root
    /// included; from another site nothing; and a recorded file is never a document in a
    /// frame.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheViewerAnswersOnlyTheAddressItsLinkOpened()
    {
        await using var served = await ServedAsync();

        var rig = await RigAsync(served);

        var trace = (await rig.TracesAsync()).Single(entry => entry.Name is "trace-1.trace");
        var address = new Uri((await rig.OpenAsync(trace)).Header("Location")!);
        var root = Prefix(address);

        // The control: the same request with the address the link opened.
        await Assert.That((await SendAsync(address, root + "assets/viewer.js", "Sec-Fetch-Site: none")).Status).IsEqualTo(200);

        // Its cookie is for its own path: a browser sends one for every path to every port of
        // this PC, and enough of them would fill the requests of BrowserAI's own page.
        await Assert.That((await SendAsync(address, root + "index.html", "Sec-Fetch-Site: none")).Header("Set-Cookie")!)
            .IsEqualTo($"browserai-{address.Port}={address.Segments[1].TrimEnd('/')}; Path=/{address.Segments[2]}; HttpOnly; SameSite=Strict");

        // Every opening after the first in Chromium: the viewer's own service worker passes the
        // link's navigation on, and what it passes on no longer says it is for a document.
        await Assert.That((await SendAsync(
            address, "/" + address.Segments[2] + "index.html", "Sec-Fetch-Site: same-site", "Sec-Fetch-Mode: navigate", "Sec-Fetch-Dest: empty", $"Cookie: browserai-{address.Port}={address.Segments[1].TrimEnd('/')}")).Status).IsEqualTo(200);

        // The tab that waited because BrowserAI was busy, in Firefox: it went on by itself, and
        // Firefox calls that step from another site (2026-12-28).
        await Assert.That((await SendAsync(
            address, "/" + address.Segments[2] + "index.html", "Sec-Fetch-Site: cross-site", "Sec-Fetch-Mode: navigate", "Sec-Fetch-Dest: document", $"Cookie: browserai-{address.Port}={address.Segments[1].TrimEnd('/')}")).Status).IsEqualTo(200);

        foreach (var (target, headers) in new (string, string[])[]
        {
            ("/", []),
            ("/index.html", []),
            ("/" + address.Segments[2] + "index.html", []),
            ("/" + address.Segments[2] + "file?path=trace-1.trace", []),
            ("/" + address.Segments[2] + "file?path=trace-1.trace", [$"Cookie: browserai-{rig.Gate.Port}={rig.Gate.Token}"]),
            ("/" + address.Segments[1] + "file?path=trace-1.trace", []),
            ($"/{rig.Gate.Token}/{address.Segments[2]}index.html", []),
            ("/" + address.Segments[2] + "index.html", ["Sec-Fetch-Site: cross-site", "Sec-Fetch-Mode: navigate", "Sec-Fetch-Dest: document"]),
            (root + "index.html", ["Sec-Fetch-Site: cross-site", "Sec-Fetch-Mode: navigate", "Sec-Fetch-Dest: iframe"]),
            (root + "file?path=trace-1.trace", ["Sec-Fetch-Site: cross-site", "Sec-Fetch-Dest: empty"]),

            // Another port of this PC may open the viewer, as the page's link does, and read nothing.
            (root + "file?path=trace-1.trace", ["Sec-Fetch-Site: same-site", "Sec-Fetch-Mode: cors", "Sec-Fetch-Dest: empty"]),
            (root + "file?path=trace-1.trace", ["Sec-Fetch-Site: same-site", "Sec-Fetch-Mode: no-cors", "Sec-Fetch-Dest: empty"]),
            (root + "index.html", ["Sec-Fetch-Site: same-site", "Sec-Fetch-Dest: empty"]),
            (root + "index.html", ["Sec-Fetch-Site: same-site", "Sec-Fetch-Mode: navigate", "Sec-Fetch-Dest: iframe"]),
        })
        {
            var refused = await SendAsync(address, target, headers);

            await Assert.That(refused.Status).IsEqualTo(404).Because(target + " " + string.Join(", ", headers));
            await Assert.That(refused.Values("Location")).IsEmpty();
            await Assert.That(refused.Body).IsEmpty();
        }

        var framed = await SendAsync(address, root + "file?path=resources%2Fpage.html", "Sec-Fetch-Site: same-origin", "Sec-Fetch-Dest: iframe");

        await Assert.That(framed.Status).IsEqualTo(403);
        await Assert.That(framed.Body).IsEmpty();

        // The viewer has no action, and the page's own link takes no request from another port.
        var posted = await RawHttp.SendAsync(address.Port, RawHttp.Post(root + "action", "{}", $"Host: 127.0.0.1:{address.Port}", $"Origin: http://127.0.0.1:{address.Port}", "Sec-Fetch-Site: same-origin", "Content-Type: application/json"));

        await Assert.That(posted.Status).IsEqualTo(404);

        var fromAnotherPort = await RawHttp.SendAsync(rig.Gate.Port, RawHttp.Get(
            rig.Gate.Port, $"/{rig.Gate.Token}/trace?id={trace.Id}", $"Host: {rig.Gate.Host}", "Sec-Fetch-Site: same-site", "Sec-Fetch-Mode: navigate", "Sec-Fetch-Dest: document"));

        await Assert.That(fromAnotherPort.Status).IsEqualTo(404);
    }

    /// <summary>
    /// The viewer stops an hour after its last request and not before, a request starts that
    /// hour again, and the link opens it once more on another token.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheViewerEndsAnHourAfterItsLastRequest()
    {
        await using var served = await ServedAsync();

        var rig = await RigAsync(served);

        var trace = (await rig.TracesAsync()).Single(entry => entry.Name is "trace-1.trace");
        var address = new Uri((await rig.OpenAsync(trace)).Header("Location")!);

        rig.Page.Clock.Advance(SessionTimes.TraceViewerLinger - TimeSpan.FromMinutes(1));

        await Assert.That((await FileAsync(address, "trace-1.trace")).Status).IsEqualTo(200);

        // The first hour is over, and the request a minute before its end keeps the viewer.
        rig.Page.Clock.Advance(TimeSpan.FromMinutes(2));

        await Assert.That((await SendAsync(address, "/", [])).Status).IsEqualTo(404);
        await Assert.That(rig.Viewers.Count).IsEqualTo(1);

        rig.Page.Clock.Advance(SessionTimes.TraceViewerLinger);

        // The count goes down before the listener has stopped, so the port is waited for as well.
        await Assert.That(await WaitForAsync(() => rig.Viewers.Count is 0)).IsTrue();
        await Assert.That(await WaitForAsync(() => RefusesAsync(address.Port))).IsTrue();

        var again = new Uri((await rig.OpenAsync(trace)).Header("Location")!);

        // Another name as well as another token: the browser may still hold the first one's service worker.
        await Assert.That(again.Segments[1]).IsNotEqualTo(address.Segments[1]);
        await Assert.That(again.Segments[2]).IsNotEqualTo(address.Segments[2]);
        await Assert.That((await FileAsync(again, "trace-1.trace")).Status).IsEqualTo(200);

        // With the page goes every viewer it opened.
        await rig.Page.Page.DisposeAsync();
        await Assert.That(await RefusesAsync(again.Port)).IsTrue();
    }

    /// <summary>A trace whose file went since the page was read says so in the tab its link opened, and starts nothing.</summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ALinkToATraceThatIsGoneSaysSo()
    {
        await using var served = await ServedAsync();

        var rig = await RigAsync(served);

        var trace = (await rig.TracesAsync()).Single(entry => entry.Name is "trace-1.trace");

        File.Delete(trace.Path);

        foreach (var answer in new[] { await rig.OpenAsync(trace), await rig.OpenAsync(trace with { Id = "0000000000000000" }) })
        {
            await Assert.That(answer.Status).IsEqualTo(404);
            await Assert.That(answer.Header("Content-Type")).IsEqualTo("text/plain; charset=utf-8");
            await Assert.That(answer.Body).IsEqualTo(PageService.TraceIsGone);
        }
    }

    /// <summary>
    /// The link of a trace whose session has closed since the page listed it opens nothing, and the
    /// tab says that this can be the reason and where the trace is.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28 for a text corrected that day</b>, which said that such a trace was
    /// deleted or renamed. Red with the words about the session taken out of
    /// <c>PageService.TraceIsGone</c>, and with a page that goes on opening the traces of a session
    /// that has closed, which makes them false.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ALinkToATraceOfASessionThatHasClosedSaysWhereTheTraceIs()
    {
        await using var served = await ServedAsync();

        var rig = await RigAsync(served);
        var trace = (await rig.TracesAsync()).Single(entry => entry.Name is "trace-1.trace");

        await Assert.That((await rig.OpenAsync(trace)).Status).IsEqualTo(303);

        served.Sessions.Snapshot = CensusPageSessions.Compose(DateTimeOffset.UnixEpoch, [("background", DashboardTests.Description(900, ServerDescription.Roles.Host, []))], []);
        _ = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Sessions));

        var answer = await rig.OpenAsync(trace);

        await Assert.That(answer.Status).IsEqualTo(404);
        await Assert.That(answer.Body).Contains("or its session has closed since the page listed it.");
        await Assert.That(answer.Body).Contains("A closed session's traces are still in its folder.");
    }

    /// <summary>
    /// A build whose payload carries no trace viewer names its traces and links none, and a
    /// link on a page drawn while it had one says what is missing.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task WithNoViewerInThePayloadATraceIsNamedAndNotLinked()
    {
        await using var served = await ServedAsync("no-viewer");

        var rig = await RigAsync(served);

        var page = (await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Sessions))).Body;

        await Assert.That(page).Contains("trace-1.trace");
        await Assert.That(page).DoesNotContain("href=\"trace?id=");
        await Assert.That(page).DoesNotContain("trace viewer");

        var followed = await rig.OpenAsync((await rig.TracesAsync()).Single(entry => entry.Name is "trace-1.trace"));

        await Assert.That(followed.Status).IsEqualTo(404);
        await Assert.That(followed.Body).IsEqualTo(PageService.ViewerIsMissing);
        await Assert.That(rig.Viewers.Count).IsEqualTo(0);
    }

    /// <summary>
    /// The published background links a session's trace on its own page, and the link opens
    /// the payload's viewer on it.
    /// </summary>
    /// <remarks>
    /// <b>The one arm that holds the product's own wiring</b>: every other hands the page a
    /// viewer itself. The trace is a file laid in the session's folder, so no browser starts.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ThePublishedBackgroundOpensATraceInThePayloadsOwnViewer()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();
        PublishedSlice.EnsureFresh();

        using var scratch = await ScratchDirectory.CreateAsync("published-trace");

        var session = Path.Combine(scratch.Path, "traced");

        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, PublishedSlice.Mcp, scratch.Path, PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var opened = await client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Init,
            ["arguments"] = new JsonObject
            {
                ["directory"] = session,
                ["purpose"] = "the suite reading a trace's link on the published background's page",
                ["browser"] = ProvisionedBrowsers.Chromium,
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            },
        });

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(opened.ToJsonString());

        var traces = Directory.CreateDirectory(Path.Combine(session, "output", "traces")).FullName;

        await File.WriteAllTextAsync(Path.Combine(traces, "trace-1.trace"), "recorded");

        var trace = (await CensusPageSessions.TracesOfAsync([session]))[session].Single();
        var address = await PageOfAsync(client.BackgroundPipe!);
        var page = string.Empty;

        // The page reads its sessions when it is opened and draws them when they are in.
        await Assert.That(await WaitForAsync(async () => (page = (await RawHttp.OpenPageAsync(address)).Body).Contains("trace-1.trace", StringComparison.Ordinal))).IsTrue().Because(page);
        await Assert.That(page).Contains($"href=\"trace?id={trace.Id}\"");

        var uri = new Uri(address);
        RawHttpAnswer? followed = null;

        // A 200 is the page that says BrowserAI is still busy, which the browser asks again from by itself.
        await Assert.That(await WaitForAsync(async () => (followed = await RawHttp.SendAsync(uri.Port, RawHttp.Get(
            uri.Port, $"/{uri.Segments[1]}trace?id={trace.Id}", $"Host: 127.0.0.1:{uri.Port}", "Sec-Fetch-Site: same-origin", "Sec-Fetch-Mode: navigate", "Sec-Fetch-Dest: document"))).Status is not 200)).IsTrue();
        await Assert.That(followed!.Status).IsEqualTo(303).Because(followed.Raw);

        var location = new Uri(followed.Header("Location")!);

        await Assert.That((await RawHttp.OpenPageAsync(location.AbsoluteUri)).Body).IsEqualTo(await File.ReadAllTextAsync(Path.Combine(RepositoryPayload.Layout.TraceViewer, "index.html")));
        await Assert.That((await FileAsync(location, "trace-1.trace")).Body).IsEqualTo("recorded");
    }

    /// <summary>
    /// In a real browser, the link on the conversations page opens a trace the published
    /// server recorded, in a tab of its own, and Playwright's viewer shows what the agent
    /// did and the page it did it on. Opened while the trace held less, it shows what the
    /// trace holds when it is opened again.
    /// </summary>
    /// <remarks>
    /// <b>What only a browser says</b>: that the link's navigation arrives as this suite
    /// writes it, that the viewer's service worker starts under the headers, that it opens a
    /// trace that is not a ZIP archive through the list, and that the page's own tab stays.
    /// The browser is headless and is the session's own, so nothing opens on the screen.
    /// <b>And since 2026-12-28 that the page a tab shows while the trace is not in yet asks again
    /// by itself</b> and is let through the gate, which stays red with the <c>refresh</c> line taken
    /// out of <c>PageService.TraceIsOpening</c>.
    /// </remarks>
    /// <param name="browser">The browser.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task InARealBrowserATraceOpensFromItsLinkAndReplaysWhatTheAgentDid(string browser)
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

        var busy = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var served = await ServedAsync(RepositoryPayload.Layout.TraceViewer, busy.Task, asked);

        var rig = await RigAsync(served);

        var session = Path.Combine(rig.Page.Folder, "traced");

        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, PublishedSlice.Mcp, rig.Page.Folder, PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        async Task<string> callAsync(string tool, JsonObject arguments)
        {
            var named = tool is SessionToolSurface.Init or SessionToolSurface.Destroy;

            arguments[named ? "directory" : SessionToolSurface.SessionParameter] = session;

            if (tool is not SessionToolSurface.Init)
            {
                arguments[SessionToolSurface.WhyParameter] = "the suite opening a trace from BrowserAI's own page";
            }

            var answer = await client.RoundTripAsync("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments });
            var text = string.Join("\n", (answer["content"]?.AsArray() ?? []).Where(block => (string?)block!["type"] == "text").Select(block => (string?)block!["text"]));

            await Assert.That((bool?)answer["isError"]).IsNotEqualTo(true).Because($"{tool}: {text}");
            return text;
        }

        Task<string> readAsync(string function) => callAsync("browser_evaluate", new JsonObject { ["function"] = function });

        _ = await callAsync(SessionToolSurface.Init, new JsonObject
        {
            ["purpose"] = "the suite recording a trace and opening it from BrowserAI's own page",
            ["browser"] = browser,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        try
        {
            _ = await callAsync("browser_start_tracing", []);
            _ = await callAsync("browser_navigate", new JsonObject { ["url"] = "data:text/html,<title>Shop</title><h1>Shop</h1><button onclick=\"this.textContent='Paid'\">Pay</button>" });
            _ = await callAsync("browser_click", new JsonObject { ["target"] = "button" });
            _ = await callAsync("browser_stop_tracing", []);

            await rig.ShowAsync(session);

            var trace = (await rig.TracesAsync()).Single();

            // The trace as it was before the click, which is what a person finds who opens it
            // while the agent is still recording.
            var whole = await File.ReadAllLinesAsync(trace.Path);
            var early = whole.TakeWhile(line => !line.Contains("\"method\":\"click\"", StringComparison.Ordinal)).ToArray();

            await Assert.That(early.Length).IsBetween(1, whole.Length - 1);
            await File.WriteAllLinesAsync(trace.Path, early);

            _ = await callAsync("browser_navigate", new JsonObject { ["url"] = await rig.HandOutAsync(PageKind.Sessions) + "&id=" + CensusPageSessions.IdOf(session) });
            await Assert.That(await WaitForAsync(() => rig.Page.Page.Tabs?.Connected is 1)).IsTrue();

            // The link, and the tab it opened in front: the page's own tab is the first. A tab
            // the viewer refused holds Chromium's own error page.
            async Task followAsync(int tab)
            {
                const string Viewer = "/index.html?localServer=&trace=";

                var opened = string.Empty;
                var clicked = callAsync("browser_click", new JsonObject { ["target"] = $"a[href='trace?id={trace.Id}']:visible" });

                // The first time BrowserAI is busy with other files: the tab says so, and goes on
                // to the viewer by itself once it is not (2026-12-28). The clock stands still until
                // the tab has asked, because a page whose clock runs is drawn again under the click.
                if (!busy.Task.IsCompleted)
                {
                    await Assert.That(await WaitForAsync(() => asked.Task.IsCompleted || clicked.IsFaulted)).IsTrue();
                    await Assert.That(await WaitForAsync(async () =>
                    {
                        if (clicked.IsFaulted)
                        {
                            _ = await clicked;
                        }

                        rig.Page.Clock.Advance(ProcessBounds.PageReadPatience);

                        return clicked.IsCompleted
                            && (await callAsync("browser_tabs", new JsonObject { ["action"] = "list" })).Contains("Opening the trace", StringComparison.Ordinal);
                    })).IsTrue();

                    busy.SetResult();
                }

                _ = await clicked;
                await Assert.That(await WaitForAsync(async () =>
                {
                    opened = (await callAsync("browser_tabs", new JsonObject { ["action"] = "list" })).Split('\n').FirstOrDefault(line => line.StartsWith($"- {tab}: ", StringComparison.Ordinal)) ?? string.Empty;
                    return opened.Contains(Viewer, StringComparison.Ordinal) || opened.Contains("chrome-error:", StringComparison.Ordinal);
                })).IsTrue();
                await Assert.That(opened).Contains(Viewer);
                _ = await callAsync("browser_tabs", new JsonObject { ["action"] = "select", ["index"] = tab });
            }

            // The viewer's own list of actions, once it is drawn: every trace here begins with a navigation.
            async Task<string> actionsAsync()
            {
                var read = string.Empty;

                await Assert.That(await WaitForAsync(async () => (read = await readAsync("() => document.body.innerText")).Contains("Navigate", StringComparison.Ordinal))).IsTrue().Because(read);
                return read;
            }

            await followAsync(1);
            await Assert.That(await actionsAsync()).DoesNotContain("Click");

            await File.WriteAllLinesAsync(trace.Path, whole);
            _ = await callAsync("browser_tabs", new JsonObject { ["action"] = "select", ["index"] = 0 });
            await followAsync(2);

            // Everything the agent did, and not what the viewer read the first time.
            await Assert.That(await actionsAsync()).Contains("Click");

            // The address bar holds the name made for the folder, and no token.
            await Assert.That(await readAsync("() => 'path parts: ' + location.pathname.split('/').length + ', secret: ' + (location.pathname.length > 50)")).Contains("path parts: 3, secret: false");

            // Its frame starts on a blank page of the viewer's own, which the policy lets it show.
            await Assert.That(await callAsync("browser_console_messages", new JsonObject { ["level"] = "error" })).DoesNotContain("frame-src");

            // And the page it did it on, replayed in the viewer's frame as the last action left it.
            _ = await readAsync("() => [...document.querySelectorAll('[role=tab]')].find(tab => tab.textContent.trim() === 'After').click()");

            const string Replayed = "() => 'replayed: ' + [...document.querySelectorAll('iframe')].map(frame => frame.contentDocument?.querySelector('h1')?.textContent + ' ' + frame.contentDocument?.querySelector('button')?.textContent).join(', ')";

            await Assert.That(await WaitForAsync(async () => (await readAsync(Replayed)).Contains("Shop Paid", StringComparison.Ordinal)))
                .IsTrue()
                .Because(await readAsync(Replayed));

            // The page's own tab was not replaced by it.
            await Assert.That(rig.Page.Page.Tabs?.Connected).IsEqualTo(1);
        }
        finally
        {
            _ = await client.RoundTripAsync("tools/call", new JsonObject
            {
                ["name"] = SessionToolSurface.Destroy,
                ["arguments"] = new JsonObject { ["directory"] = session, [SessionToolSurface.WhyParameter] = "the run is over" },
            });
        }
    }

    // ---- The rig ------------------------------------------------------------------

    /// <summary>The address the published background's page hands a person's start for the conversations.</summary>
    private static async Task<string> PageOfAsync(string pipe)
    {
        string? address = null;
        WireFrame? answer = null;

        await Assert.That(await WaitForAsync(async () =>
        {
            using var start = await BackgroundPipeClient.ConnectAsync(pipe);

            await start.SendAsync(new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = BackgroundPipe.IdPrefix + "start-1",
                ["method"] = BackgroundPipe.Show,
                ["params"] = new JsonObject { ["page"] = "sessions" },
            }.ToJsonString());

            answer = await start.NextAsync();
            address = Json.Text(answer.Result, "address");
            return address is not null;
        })).IsTrue().Because(answer?.Text ?? "no answer");

        return address!;
    }

    /// <summary>The page with the trace viewer of a folder, which is made in the rig's own unless it is another's.</summary>
    /// <param name="viewer">The folder; <c>viewer</c> is the one <see cref="RigAsync"/> makes.</param>
    /// <param name="busyWith">What every opening waits for first, as it waits for the file-system thread's other work, or <see langword="null"/> for nothing.</param>
    /// <param name="asked">Set once a tab has asked for a trace, or <see langword="null"/>.</param>
    private static Task<PageRig> ServedAsync(string viewer = "viewer", Task? busyWith = null, TaskCompletionSource? asked = null) =>
        PageRig.CreateAsync(
            traces: page => new TraceViewers(Path.Combine(page.Folder, viewer), page.Clock, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance),
            opensTrace: busyWith is null ? null : async (page, trace) =>
            {
                _ = asked?.TrySetResult();
                await busyWith;
                return await page.Page.Traces.AddressOfAsync(trace);
            });

    private static async Task<TraceRig> RigAsync(PageRig page)
    {
        var rig = new TraceRig(page);

        foreach (var (name, text) in new[]
        {
            (Path.Combine(rig.Page.Folder, "viewer", "index.html"), "the viewer"),
            (Path.Combine(rig.Page.Folder, "viewer", "assets", "viewer.js"), "the viewer's script"),
            (Path.Combine(rig.Traces, "trace-1.trace"), "in trace-1.trace"),
            (Path.Combine(rig.Traces, "trace-1.network"), "in trace-1.network"),
            (Path.Combine(rig.Traces, "trace-1.stacks"), "in trace-1.stacks"),
            (Path.Combine(rig.Traces, "trace-12.trace"), "in trace-12.trace"),
            (Path.Combine(rig.Traces, "resources", "page.html"), "in resources/page.html"),
            (Path.Combine(rig.Traces, "screencast", "frame.jpeg"), "in screencast/frame.jpeg"),
        })
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(name)!);
            await File.WriteAllTextAsync(name, text);
        }

        await rig.ShowAsync(rig.Session);
        return rig;
    }

    /// <summary>The page over one session whose traces lie on disk.</summary>
    private sealed class TraceRig(PageRig page)
    {
        private string _shown = Path.Combine(page.Folder, "traced-shop");

        public PageRig Page { get; } = page;

        public string Session { get; } = Path.Combine(page.Folder, "traced-shop");

        public string Traces => Path.Combine(Session, "output", "traces");

        public PageGate Gate => Page.Gate;

        public TraceViewers Viewers => Page.Page.Traces;

        public Task<string> HandOutAsync(PageKind kind) => Page.HandOutAsync(kind);

        /// <summary>Has the page show one session, its traces listed as the product lists them.</summary>
        public async Task ShowAsync(string directory)
        {
            _shown = directory;

            Page.Sessions.Snapshot = CensusPageSessions.Compose(
                DateTimeOffset.UnixEpoch,
                [("background", DashboardTests.Description(900, ServerDescription.Roles.Host, [new HeldSession(directory, "paying in the shop", BrowserOpen: true, Kept: true)]))],
                [],
                await CensusPageSessions.TracesOfAsync([directory]));

            // The page reads its sessions when it is opened.
            _ = await PageRig.GetAsync(await HandOutAsync(PageKind.Sessions));
        }

        public async Task<IReadOnlyList<TraceEntry>> TracesAsync() => (await CensusPageSessions.TracesOfAsync([_shown]))[_shown];

        /// <summary>Follows a trace's link as the browser does from the page: the page's own request, not yet the viewer's.</summary>
        public Task<RawHttpAnswer> OpenAsync(TraceEntry trace) =>
            RawHttp.SendAsync(Gate.Port, RawHttp.Get(Gate.Port, $"/{Gate.Token}/trace?id={trace.Id}", $"Host: {Gate.Host}", "Sec-Fetch-Site: same-origin", "Sec-Fetch-Mode: navigate", "Sec-Fetch-Dest: document"));
    }

    /// <summary>The viewer's address up to its files: the token, and the name made for the folder.</summary>
    private static string Prefix(Uri address) => "/" + address.Segments[1] + address.Segments[2];

    private static Task<RawHttpAnswer> SendAsync(Uri address, string target, params string[] headers) =>
        RawHttp.SendAsync(address.Port, RawHttp.Get(address.Port, target, [$"Host: 127.0.0.1:{address.Port}", .. headers]));

    /// <summary>Asks the viewer's server for a file as the viewer does, or for one of the viewer's own by an empty route.</summary>
    private static Task<RawHttpAnswer> FileAsync(Uri address, string name, string route = "file?path=") =>
        SendAsync(address, Prefix(address) + route + (route.Length is 0 ? name : Uri.EscapeDataString(name)), "Sec-Fetch-Site: same-origin", "Sec-Fetch-Dest: empty");

    private static async Task<bool> RefusesAsync(int port)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

        try
        {
            await socket.ConnectAsync(IPAddress.Loopback, port);
            return false;
        }
        catch (SocketException)
        {
            return true;
        }
    }

    private static Task<bool> WaitForAsync(Func<bool> condition) => WaitForAsync(() => Task.FromResult(condition()));

    private static async Task<bool> WaitForAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + TestDefaults.BrowserHang;

        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                return false;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100));
        }

        return true;
    }
}
