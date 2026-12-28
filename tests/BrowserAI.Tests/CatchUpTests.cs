// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// <c>browserai_catch_up</c>: what the session was doing, and what is in its
/// directory now.
/// </summary>
/// <remarks>
/// <para>
/// <b>The test that matters is the disagreement one.</b> The two halves of this
/// answer come from different places and are expected to differ -- a log-only
/// answer would say <i>"no credential tools were used"</i> about a directory
/// full of live session cookies, because cookies arrive from navigation and
/// not from tools. So the arm below plants a cookie store the log knows nothing
/// about and requires the answer to report it anyway.
/// </para>
/// <para>
/// <b>And the read-only claim is asserted, not described.</b> The tool
/// runs against a session this BrowserAI is driving, and the record is compared
/// byte for byte before and after: a version that appended its own entry, or took
/// the per-directory gate, would fail the one case the tool exists for.
/// </para>
/// </remarks>
internal sealed class CatchUpTests
{
    [Test]
    public async Task ItReportsWhatWasDoneAndWhatIsHereAndTheTwoAreSeparate()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child => child.Tools["browser_navigate"] = new FakeToolBehaviour(),
            opensDefaultSession: false);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "catch-up");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "reproducing the checkout 500 on staging",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        _ = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["url"] = "data:text/html,ok",
            ["session"] = directory,
            ["why"] = "establishing that the page loads at all",
        });

        // ⚠️ PLANTED BEHIND THE LOG'S BACK, which is the whole point: a browser
        // writes a cookie store from NAVIGATION, so nothing in the log will ever
        // mention it. A log-only answer reports "no credential tools were used"
        // about exactly this directory.
        var store = Path.Combine(directory, SessionLayout.ProfileFolderName, "Default", "Network");
        _ = Directory.CreateDirectory(store);
        await File.WriteAllBytesAsync(Path.Combine(store, "Cookies"), new byte[4096]);

        // And a HAR, which is the file the answer has to call out by name.
        var har = Path.Combine(directory, SessionLayout.OutputFolderName, "network-2026-08-20.har");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(har)!);
        await File.WriteAllTextAsync(har, """{"log":{"entries":[]}}""");

        var text = TextOf(await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject
        {
            ["why"] = "the suite reading back what this session did",
            ["session"] = directory,
        }));

        // The two halves are labelled and separate, because a reader has to know
        // which source each fact came from before it can act on a disagreement.
        await Assert.That(text).Contains("WHAT WAS DONE HERE");
        await Assert.That(text).Contains("WHAT IS HERE NOW");

        // The log half: both entries, with what each was for.
        await Assert.That(text).Contains(SessionToolSurface.Init);
        await Assert.That(text).Contains("reproducing the checkout 500 on staging");
        await Assert.That(text).Contains("browser_navigate");
        await Assert.That(text).Contains("establishing that the page loads at all");

        // ⚠️ THE DISAGREEMENT. Nothing in the log mentions a cookie, and the
        // answer says the profile holds a cookie store anyway.
        await Assert.That(text).DoesNotContain("browser_cookie");
        await Assert.That(text).Contains("CREDENTIALS");
        await Assert.That(text).Contains("cookies arrive from navigation");

        // The HAR, with its folder and what it is and not only that it exists. Its own name is
        // not given since the maintainer's 239.3 of 2026-12-28.
        await Assert.That(text).Contains($"1 HTTP Archive (.har, 22 B) in the folder '{SessionLayout.OutputFolderName}'. It holds every request and response");
        await Assert.That(text).DoesNotContain("network-2026-08-20.har");
        await Assert.That(text).Contains("PLAINTEXT CREDENTIALS");
        await Assert.That(text).Contains("in clear text");

        // Age, last touched, size and a breakdown by kind.
        await Assert.That(text).Contains("created:");
        await Assert.That(text).Contains("last touched:");
        await Assert.That(text).Contains("total:");
        await Assert.That(text).Contains("profile:");
        await Assert.That(text).Contains($"{SessionLayout.OutputFolderName} (unfiled):");

        // ⚠️ Q100e. The output size, and the sentence that says whose decision
        // retention is: nothing here is ever deleted on a schedule or at a size,
        // so the number is the whole of what a caller has to act on.
        await Assert.That(text).Contains("output:");
        await Assert.That(text).Contains("BrowserAI never deletes any of it");
        await Assert.That(text).Contains(SessionToolSurface.Destroy);

        // Every page says which one it is, how many there are, and where in the
        // whole log its entries sit.
        await Assert.That(text).Contains("page 1 of 1");

        // And whether anything is driving it right now, which is the fact that
        // decides whether the caller may act on any of the above.
        await Assert.That(text).Contains("in use: YES");
    }

    /// <summary>
    /// Every file that holds login data in clear text is spoken of: the saved login
    /// <c>browser_storage_state</c> writes by its path, a Playwright trace and a transcript
    /// by their folder -- and a file that only looks like one of them is not.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Q365.4 a, decided 2026-10-03 by the maintainer, in his words: <i>"Now
    /// about Q365.4. Let's mention all files."</i></b> Until then the answer named
    /// the profile's cookie store and any HTTP Archive, and nothing else -- while a
    /// saved login holds the cookie values, a trace's network log holds every
    /// header, and a transcript holds every argument a call was given, so a typed
    /// password. The three lines are asserted whole. ⚠️ <i>Corrected 2026-12-28 (previously
    /// "are his approved wording"): since that day they say how many files of a kind there
    /// are and where, the maintainer's 239.3, and the saved login alone keeps its name.</i>
    /// </para>
    /// <para>
    /// <b>The saved login is recognised by what it holds and not by its
    /// name</b>, because <c>browser_storage_state</c> writes whatever
    /// <c>filename</c> it is given: Playwright's storage state is an object with a
    /// <c>cookies</c> array and an <c>origins</c> array. The controls are a JSON
    /// file of another shape and a <c>session.md</c> outside a
    /// <c>session-&lt;milliseconds&gt;</c> folder.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryFileThatHoldsLoginDataInClearTextIsNamed()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "all-the-files");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "holds every kind of file with login data in it",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var output = Path.Combine(directory, SessionLayout.OutputFolderName);

        // A saved login under a name the caller chose, and a JSON of another shape.
        var saved = Path.Combine(output, "login-state.json");
        await File.WriteAllTextAsync(saved, """{"cookies":[{"name":"sid","value":"secret","domain":"127.0.0.1","path":"/","expires":-1,"httpOnly":true,"secure":false,"sameSite":"Lax"}],"origins":[]}""");
        await File.WriteAllTextAsync(Path.Combine(output, "report.json"), """{"cookies":3,"rows":[1,2,3]}""");

        // A trace, as browser_start_tracing lays one out.
        var traces = Path.Combine(output, "traces");
        _ = Directory.CreateDirectory(Path.Combine(traces, "resources"));
        await File.WriteAllTextAsync(Path.Combine(traces, "trace-1791000000000.trace"), "{}");
        await File.WriteAllTextAsync(Path.Combine(traces, "trace-1791000000000.network"), "{}");
        await File.WriteAllTextAsync(Path.Combine(traces, "resources", "0a1b2c"), "body");

        // A transcript, and a session.md somewhere a transcript never is.
        var transcript = Path.Combine(output, "session-1791000000000", "session.md");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(transcript)!);
        await File.WriteAllTextAsync(transcript, "### Tool call: browser_type\n- Args\n");
        _ = Directory.CreateDirectory(Path.Combine(output, "notes"));
        await File.WriteAllTextAsync(Path.Combine(output, "notes", "session.md"), "notes");

        var text = TextOf(await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject
        {
            ["why"] = "the suite reading back what this session did",
            ["session"] = directory,
        }));

        static long sizeOf(string path) => new FileInfo(path).Length;

        var traceBytes = Directory.EnumerateFiles(traces, "*", SearchOption.AllDirectories).Sum(sizeOf);

        await Assert.That(text).Contains(
            $"  ⚠️ PLAINTEXT CREDENTIALS: 1 saved login written by browser_storage_state (.json, {Sizes.Describe(sizeOf(saved))}): '{Path.Combine(SessionLayout.OutputFolderName, "login-state.json")}'. "
            + "It holds the cookies and site storage needed to sign in as this session, in clear text. Treat it as a secret and delete it when you are done.\n");

        // ⚠️ The trace's line names its action log since 2026-10-04, 4 a
        // (previously "Its network log holds every request and response with their
        // headers, so session cookies and tokens are in it in clear text."): the
        // action log held the typed password in both families' runs that day.
        await Assert.That(text).Contains(
            $"  ⚠️ PLAINTEXT CREDENTIALS: 1 Playwright trace ({Sizes.Describe(traceBytes)} with all that belongs to it) in the folder '{Path.Combine(SessionLayout.OutputFolderName, "traces")}', named 'trace-*.trace'. "
            + TraceHolds + " Treat it as a secret and delete the whole folder when you are done.\n");

        await Assert.That(text).Contains(
            $"  ⚠️ PLAINTEXT CREDENTIALS: 1 transcript (.md, {Sizes.Describe(sizeOf(transcript))}) in the folder '{SessionLayout.OutputFolderName}', named '{Path.Combine("session-*", "session.md")}'. "
            + "It holds every call's arguments, so text typed into the page, passwords included, in clear text. Treat it as a secret and delete it when you are done.\n");

        // ⚠️ THE CONTROLS: a JSON of another shape is not a saved login and a
        // session.md outside a transcript folder is not a transcript, and the trace
        // is spoken of once and not once per file in it. *Since 2026-10-04 both
        // controls are counted (previously "are not named"), as files saved under a
        // name a call chose, which is what 4 a asks: every file that can hold
        // something sensitive.*
        await Assert.That(text).DoesNotContain("report.json");
        await Assert.That(text).Contains(
            $"2 files under names a call or a page chose (.json and .md, {Sizes.Describe(sizeOf(Path.Combine(output, "report.json")) + sizeOf(Path.Combine(output, "notes", "session.md")))}) "
            + $"in the folders '{SessionLayout.OutputFolderName}' (1) and '{Path.Combine(SessionLayout.OutputFolderName, "notes")}' (1).");
        await Assert.That(text.Split("Playwright trace").Length - 1).IsEqualTo(1);
    }

    /// <summary>
    /// Every kind of file in a session that can hold something sensitive is one line: how
    /// many there are, where, and what can be in them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>4 a, decided 2026-10-04 by the maintainer, in his words: <i>"1 a / 2 b /
    /// 3 a / 4 a - is there not also sessions.md or other logs? Name everythign
    /// sensitive."</i></b> One file of every kind BrowserAI and
    /// <c>@playwright/mcp</c> 0.0.83 write into a session, laid out as they lay them
    /// out and named as they name them, measured the same day against headless
    /// Chromium and Firefox: the profile with its cookie store, an HTTP Archive, a
    /// saved login, a trace, a transcript, a request the network tools saved, a
    /// console log, two page snapshots, twelve screenshots, a PDF, a video, two
    /// files saved by name, a download, and BrowserAI's own record.
    /// </para>
    /// <para>
    /// <b>Two videos since 2026-12-21</b>, the WebM Firefox records and the MP4
    /// Chromium records: <c>@playwright/mcp</c> 0.0.88 names a Chromium video
    /// <c>video-&lt;moment&gt;.mp4</c> where it wrote <c>.webm</c> before, and an MP4
    /// read as a file saved under a name of the caller's choosing until that day.
    /// </para>
    /// <para>
    /// ⚠️ <b>The files' names are gone since 2026-12-28</b>, the maintainer's 239.3, in his
    /// words verbatim: <i>"239.3 can we also just name the container folder? or something
    /// else generic? thoughts?"</i> and then <i>"239.3*"</i>: one line per kind with the
    /// folder, how many there are and what can be in them, and a name for a saved login
    /// alone, because it looks like any other <c>.json</c> file. His <i>"239.4*"</i> of the
    /// same day keeps the two labels. <i>Corrected that day (previously "Twelve screenshots,
    /// because ten are named by path and the rest by count").</i> The lock file is the
    /// control: it holds a process id and nothing a page wrote, and it is not named.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryFileThatCanHoldSomethingSensitiveIsNamedKindByKind()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "every-kind");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "holds every kind of file that can hold something sensitive",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var output = Path.Combine(directory, SessionLayout.OutputFolderName);

        async Task<string> write(string relative, string content)
        {
            var path = Path.Combine(directory, relative);
            _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, content);
            return relative;
        }

        // The profile, with Chromium's cookie store and history where Chromium keeps them.
        var cookies = await write(Path.Combine(SessionLayout.ProfileFolderName, "Default", "Network", "Cookies"), "cookies");
        _ = await write(Path.Combine(SessionLayout.ProfileFolderName, "Default", "History"), "history");

        var har = await write(Path.Combine(SessionLayout.OutputFolderName, "network-20261004-160219349.har"), "{\"log\":{}}");
        var saved = await write(Path.Combine(SessionLayout.OutputFolderName, "storage-state-2026-10-04T14-02-25-098Z.json"), "{\"cookies\":[],\"origins\":[]}");
        _ = await write(Path.Combine(SessionLayout.OutputFolderName, "traces", "trace-1791122541386.trace"), "{}");
        _ = await write(Path.Combine(SessionLayout.OutputFolderName, "traces", "trace-1791122541386.network"), "{}");
        _ = await write(Path.Combine(SessionLayout.OutputFolderName, "traces", "screencast", "page@0541cd-1791122541403.jpeg"), "jpeg");
        var transcript = await write(Path.Combine(SessionLayout.OutputFolderName, "session-1791122540247", "session.md"), "### Tool call: browser_type\n");
        var request = await write(Path.Combine(SessionLayout.OutputFolderName, "request-2026-10-04T14-02-24-001Z.txt"), "authorization: Bearer x");
        var console = await write(Path.Combine(SessionLayout.OutputFolderName, "console-2026-10-04T14-02-20-258Z.log"), "[     12ms] [LOG] x");
        var snapshot = await write(Path.Combine(SessionLayout.OutputFolderName, "page-2026-10-04T14-02-20-356Z.yml"), "- textbox \"User\" [ref=e5]: x");
        var named = await write(Path.Combine(SessionLayout.OutputFolderName, "snapshot-after-typing.yml"), "- textbox \"User\" [ref=e5]: x");
        var images = new List<string>();

        for (var index = 0; index < 12; index++)
        {
            images.Add(await write(Path.Combine(SessionLayout.OutputFolderName, $"page-2026-10-04T14-02-{index + 10}-215Z.png"), "png"));
        }

        var pdf = await write(Path.Combine(SessionLayout.OutputFolderName, "page-2026-10-04T14-02-22-372Z.pdf"), "%PDF");
        var video = await write(Path.Combine(SessionLayout.OutputFolderName, "video-2026-10-04T14-02-21-399Z.webm"), "webm");
        var chromiumVideo = await write(Path.Combine(SessionLayout.OutputFolderName, "video-2026-12-21T09-02-21-399Z.mp4"), "mp4");
        var download = await write(Path.Combine(SessionLayout.OutputFolderName, "q371-sample.txt"), "downloaded");
        var evaluation = await write(Path.Combine(SessionLayout.OutputFolderName, "evaluation.json"), "{\"ls\":1}");
        var inFlight = await write(Path.Combine(SessionLayout.DownloadsFolderName, "0f1e2d3c-4b5a"), "downloading");

        var text = TextOf(await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject
        {
            ["why"] = "the suite reading back every kind of file",
            ["session"] = directory,
        }));

        long sizeOf(string relative) => new FileInfo(Path.Combine(directory, relative)).Length;
        long folder(string relative) => Directory.EnumerateFiles(Path.Combine(directory, relative), "*", SearchOption.AllDirectories).Sum(path => new FileInfo(path).Length);

        var missing = new List<string>();

        void expect(string line)
        {
            if (!text.Contains("  " + line + "\n", StringComparison.Ordinal))
            {
                missing.Add(line);
            }
        }

        expect($"⚠️ CREDENTIALS: '{SessionLayout.ProfileFolderName}' is the browser profile ({Sizes.Describe(folder(SessionLayout.ProfileFolderName))}). It holds the cookie store at '{cookies}', "
            + "so this session may be signed in to something, whether or not any cookie tool appears above -- cookies arrive from navigation -- "
            + $"and the sites' stored data, the history of the pages visited, the cache of what they served, and the tabs that were open with what was typed into their fields, passwords left out. {SessionToolSurface.Destroy} is what removes it.");
        const string InOutput = $"in the folder '{SessionLayout.OutputFolderName}'";

        expect($"⚠️ PLAINTEXT CREDENTIALS: 1 HTTP Archive (.har, {Sizes.Describe(sizeOf(har))}) {InOutput}. It holds every request and response with its headers, so every bearer token and session cookie that crossed the wire, in clear text. Treat it as a secret and delete it when you are done.");
        expect($"⚠️ PLAINTEXT CREDENTIALS: 1 saved login written by browser_storage_state (.json, {Sizes.Describe(sizeOf(saved))}): '{saved}'. It holds the cookies and site storage needed to sign in as this session, in clear text. Treat it as a secret and delete it when you are done.");
        expect($"⚠️ PLAINTEXT CREDENTIALS: 1 Playwright trace ({Sizes.Describe(folder(Path.Combine(SessionLayout.OutputFolderName, "traces")))} with all that belongs to it) in the folder '{Path.Combine(SessionLayout.OutputFolderName, "traces")}', named 'trace-*.trace'. {TraceHolds} Treat it as a secret and delete the whole folder when you are done.");
        expect($"⚠️ PLAINTEXT CREDENTIALS: 1 transcript (.md, {Sizes.Describe(sizeOf(transcript))}) {InOutput}, named '{Path.Combine("session-*", "session.md")}'. It holds every call's arguments, so text typed into the page, passwords included, in clear text. Treat it as a secret and delete it when you are done.");
        expect($"⚠️ PLAINTEXT CREDENTIALS: 1 request or response saved by browser_network_request (.txt, {Sizes.Describe(sizeOf(request))}) {InOutput}. It can hold headers or a body as they crossed the wire, so cookies, tokens and what the server sent back, in clear text. Treat it as a secret and delete it when you are done.");
        expect($"⚠️ PLAINTEXT CREDENTIALS: 2 page snapshots (.yml, {Sizes.Describe(sizeOf(snapshot) + sizeOf(named))}) {InOutput}. They can hold the text of the pages and what was typed into their fields, passwords included, in clear text. Treat them as secrets and delete them when you are done.");
        expect($"⚠️ SENSITIVE: 1 log a browser tool wrote (.log, {Sizes.Describe(sizeOf(console))}) {InOutput}. It can hold what the pages wrote to their console, or the addresses they requested, with any token in them, in clear text. Treat it as a secret and delete it when you are done.");
        expect($"⚠️ SENSITIVE: 12 images (.png, {Sizes.Describe(images.Sum(sizeOf))}) {InOutput}. They are screenshots, or pictures a page served, and show whatever was on the pages. Treat them as secrets and delete them when you are done.");
        expect($"⚠️ SENSITIVE: 1 PDF (.pdf, {Sizes.Describe(sizeOf(pdf))}) {InOutput}. It is a page saved as one, or one a page served, and holds the page as printed. Treat it as a secret and delete it when you are done.");
        expect($"⚠️ SENSITIVE: 2 videos the browser recorded (.mp4 and .webm, {Sizes.Describe(sizeOf(video) + sizeOf(chromiumVideo))}) {InOutput}. They show everything the pages showed while they recorded. Treat them as secrets and delete them when you are done.");
        expect($"⚠️ SENSITIVE: 2 files under names a call or a page chose (.json and .txt, {Sizes.Describe(sizeOf(evaluation) + sizeOf(download))}) {InOutput}. They are downloads, or tools' answers saved with 'filename', and can hold whatever the pages served or the tools returned; a saved request holds its headers, cookies and tokens included, in clear text. Treat them as secrets and delete them when you are done.");
        expect($"⚠️ SENSITIVE: 1 file the browser downloaded (no ending, {Sizes.Describe(sizeOf(inFlight))}) in the folder '{SessionLayout.DownloadsFolderName}'. It can hold whatever the page served. Treat it as a secret and delete it when you are done.");

        await Assert.That(string.Join(Environment.NewLine, missing)).IsEmpty();

        // BrowserAI's own record, one thing however many files SQLite keeps it in,
        // named by what it holds; and the lock beside it, which holds a process id,
        // is not named. Its size is not asserted: the read writes the call's own row
        // after the walk, so the record is larger once the answer is back.
        var record = text.Split('\n').SingleOrDefault(line => line.StartsWith($"  ⚠️ SENSITIVE: '{SessionLayout.DataFileName}' is this session's record (", StringComparison.Ordinal));

        await Assert.That(record).IsNotNull();
        await Assert.That(record!).EndsWith(
            $"). It holds every call's 'why', the session's purposes and the text of every failure, which can quote a page, in clear text. {SessionToolSurface.Destroy} is what removes it.");
        await Assert.That(text).DoesNotContain($"'{SessionLayout.LockFileName}'");
    }

    /// <summary>
    /// Hundreds of files of every kind are still one line per kind, with their folders and
    /// not their names, and only a saved login is named, up to a bound of its own.
    /// </summary>
    /// <remarks>
    /// <b>239.3, 2026-12-28, the maintainer's words on
    /// <see cref="EveryFileThatCanHoldSomethingSensitiveIsNamedKindByKind"/>.</b> What the
    /// lines must stay under is what Codex hands its model of one tool result, about 12,000
    /// characters measured 2026-10-03 (<c>internals/kb/mcp/protocol.md</c>), with a page of the log and
    /// the rest of the answer beside them.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task HundredsOfFilesOfEveryKindAreOneLineEachWithTheirFoldersAndNoNames()
    {
        const int OfEach = 300;

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "hundreds-of-every-kind");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "holds hundreds of files of every kind",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var output = SessionLayout.OutputFolderName;
        var shots = Path.Combine(output, "shots");

        async Task write(string relative, string content)
        {
            var path = Path.Combine(directory, relative);
            _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, content);
        }

        for (var index = 0; index < OfEach; index++)
        {
            var number = $"{index:D3}";

            await write(Path.Combine(output, $"unlisted-{number}.har"), "{}");
            await write(Path.Combine(output, $"login-{number}.json"), "{\"cookies\":[],\"origins\":[]}");
            await write(Path.Combine(output, "traces", $"trace-1791122541{number}.trace"), "{}");
            await write(Path.Combine(output, "traces", $"trace-1791122541{number}.network"), "{}");
            await write(Path.Combine(output, $"session-1791122540{number}", "session.md"), "### Tool call\n");
            await write(Path.Combine(output, $"request-2026-10-04T14-02-24-{number}Z.txt"), "authorization: x");
            await write(Path.Combine(output, $"unlisted-{number}.log"), "x");

            // Snapshots in two folders, two thirds of them in the first; and images in five.
            await write(Path.Combine(index % 3 is 0 ? shots : output, $"unlisted-{number}.yml"), "- text: x");
            await write(Path.Combine(output, $"round-{(index < 200 ? 0 : 1 + (index % 4))}", $"unlisted-{number}.png"), "png");
            await write(Path.Combine(output, $"unlisted-{number}.pdf"), "%PDF");
            await write(Path.Combine(output, $"unlisted-{number}.webm"), "webm");
            await write(Path.Combine(output, $"unlisted-{number}.x{index % 5}"), "x");
            await write(Path.Combine(SessionLayout.DownloadsFolderName, $"unlisted-{number}.zip"), "zip");
        }

        var text = TextOf(await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject
        {
            ["why"] = "the suite reading back hundreds of files of every kind",
            ["session"] = directory,
        }));

        var lines = text.Split('\n').Where(line => line.StartsWith("  ⚠️ PLAINTEXT CREDENTIALS: ", StringComparison.Ordinal) || line.StartsWith("  ⚠️ SENSITIVE: ", StringComparison.Ordinal)).ToList();
        var logins = lines.Where(line => line.Contains($"{OfEach} saved logins", StringComparison.Ordinal)).ToList();

        // Twelve kinds and the session's own record, and not one name of a file but the logins'.
        await Assert.That(lines.Count).IsEqualTo(13).Because(string.Join(Environment.NewLine, lines));
        await Assert.That(text).DoesNotContain("unlisted-");
        await Assert.That(text).DoesNotContain("trace-1791122541");
        await Assert.That(text).DoesNotContain("session-1791122540");
        await Assert.That(text).DoesNotContain("request-2026");

        // Two folders, and more than are named.
        await Assert.That(text).Contains($"{OfEach} page snapshots (.yml, {Sizes.Describe(OfEach * 9)}) in the folders '{output}' (200) and '{shots}' (100). They");
        await Assert.That(text).Contains(
            $"{OfEach} images (.png, {Sizes.Describe(OfEach * 3)}) in the folders '{Path.Combine(output, "round-0")}' (200), '{Path.Combine(output, "round-1")}' (25), '{Path.Combine(output, "round-2")}' (25) and 2 more folders (50). They");

        // The endings a call chose, the first of them and a count of the rest.
        await Assert.That(text).Contains($"{OfEach} files under names a call or a page chose (.x0, .x1, .x2 and 2 more endings, ");

        // The saved logins are named one by one until their bound, and the rest are counted.
        await Assert.That(logins.Count).IsEqualTo(1).Because(string.Join(Environment.NewLine, lines));

        var named = logins[0].Split($"'{output}").Length - 1;

        await Assert.That(logins[0]).Contains($"'{Path.Combine(output, "login-000.json")}', '{Path.Combine(output, "login-001.json")}'");
        await Assert.That(logins[0]).Contains($" and {OfEach - named} more. They hold the cookies");
        await Assert.That(named).IsGreaterThan(10);

        // Every kind at once leaves half of what Codex passes on to the log above it.
        var here = text[text.IndexOf("WHAT IS HERE NOW", StringComparison.Ordinal)..];

        await Assert.That(here.Length).IsLessThan(CodexPassesOn / 2).Because($"what is here takes {here.Length} characters of an answer of {text.Length}");

        // Seven folders of the callers' own fit in the breakdown, so each has its line and none is counted.
        await Assert.That(Breakdown(text).Count(line => line.StartsWith($"  {Path.Combine(output, "round-")}", StringComparison.Ordinal))).IsEqualTo(5);
        await Assert.That(string.Join('\n', Breakdown(text))).DoesNotContain("more folder");
    }

    /// <summary>
    /// Hundreds of folders under <c>output\</c> are ten lines and a count: the largest are
    /// named, the rest are one line with their files and their size, and BrowserAI's own
    /// folders keep their lines however small they are.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> The lines about sensitive files were bounded that day by the
    /// maintainer's 239.3, and the breakdown above them still had a line per folder, so a
    /// session whose calls named a folder a round answered with more than Codex hands its
    /// model of one tool result, about 12,000 characters measured 2026-10-03
    /// (<c>internals/kb/mcp/protocol.md</c>).
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task HundredsOfFoldersAreTheLargestOfThemAndOneLineForTheRest()
    {
        const int Folders = 300;
        const int ImageBytes = 1_000;
        const string Snapshot = "- text: x";

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "hundreds-of-folders");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "holds hundreds of folders",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var output = SessionLayout.OutputFolderName;

        async Task write(string relative, string content)
        {
            var path = Path.Combine(directory, relative);
            _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, content);
        }

        static string named(int index) => $"customer-portal-walkthrough-round-{index:D3}";

        // Every folder a snapshot and an image, and each a byte larger than the one before it,
        // so which ten are the largest is known.
        for (var index = 0; index < Folders; index++)
        {
            await write(Path.Combine(output, named(index), "page.yml"), Snapshot);
            await write(Path.Combine(output, named(index), "page.png"), new string('p', ImageBytes + index));
        }

        // Smaller than any of them, and still each on a line of its own.
        await write(Path.Combine(output, "loose.txt"), "x");
        await write(Path.Combine(output, "session-1791122540000", "session.md"), "x");
        await write(Path.Combine(SessionLayout.DownloadsFolderName, "download.zip"), "x");

        var text = TextOf(await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject
        {
            ["why"] = "the suite reading back hundreds of folders",
            ["session"] = directory,
        }));

        await Assert.That(text.Length).IsLessThan(CodexPassesOn).Because(text);

        var breakdown = Breakdown(text);
        var walked = breakdown.Where(line => line.StartsWith($"  {Path.Combine(output, "customer-portal-")}", StringComparison.Ordinal)).ToList();
        var left = Folders - SessionManager.FoldersInTheBreakdown;

        await Assert.That(string.Join('\n', walked)).IsEqualTo(string.Join('\n', Enumerable
            .Range(0, SessionManager.FoldersInTheBreakdown)
            .Select(place => Folders - 1 - place)
            .Select(index => $"  {Path.Combine(output, named(index))}: 2 file(s), {Sizes.Describe(Snapshot.Length + ImageBytes + index)}")));

        // The rest, with everything that is in them, and after every line that names a folder.
        var bytes = Enumerable.Range(0, left).Sum(index => (long)(Snapshot.Length + ImageBytes + index));

        await Assert.That(breakdown[^1]).IsEqualTo($"  {left} more folders: {2 * left} file(s), {Sizes.Describe(bytes)}").Because(text);

        // BrowserAI's own, whatever their size.
        await Assert.That(breakdown).Contains($"  {output} (unfiled): 1 file(s), 1 B");
        await Assert.That(breakdown).Contains($"  {Path.Combine(output, "session-*")}: 1 file(s), 1 B");
        await Assert.That(breakdown).Contains($"  {SessionLayout.DownloadsFolderName}: 1 file(s), 1 B");
        await Assert.That(breakdown.Count(line => line.StartsWith("  session files: ", StringComparison.Ordinal))).IsEqualTo(1).Because(text);
    }

    /// <summary>
    /// A trace somebody saved in <c>output\</c> itself is one line, and the files beside it
    /// keep theirs.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28 with the maintainer's 239.3</b>: a trace takes its whole folder,
    /// so one in <c>output\</c> took every file of the session with it, and a saved login
    /// beside it was not spoken of at all.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ATraceInTheOutputFolderItselfHidesNothingBesideIt()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "trace-in-output");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a trace saved beside a saved login",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var output = Path.Combine(directory, SessionLayout.OutputFolderName);

        await File.WriteAllTextAsync(Path.Combine(output, "mine.trace"), "{}");
        await File.WriteAllTextAsync(Path.Combine(output, "login.json"), "{\"cookies\":[],\"origins\":[]}");
        await File.WriteAllTextAsync(Path.Combine(output, "page.yml"), "- text: x");

        var text = TextOf(await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject
        {
            ["why"] = "the suite reading back a trace beside a saved login",
            ["session"] = directory,
        }));

        await Assert.That(text).Contains($"1 saved login written by browser_storage_state (.json, 27 B): '{Path.Combine(SessionLayout.OutputFolderName, "login.json")}'.");
        await Assert.That(text).Contains($"1 page snapshot (.yml, 9 B) in the folder '{SessionLayout.OutputFolderName}'.");
        await Assert.That(text).Contains($"1 Playwright trace (2 B with all that belongs to it) in the folder '{SessionLayout.OutputFolderName}', named '*.trace'. {TraceHolds} Treat it as a secret and delete it when you are done.\n");
    }

    /// <summary>
    /// A profile with no cookie store is named too, for what else a profile holds;
    /// and a profile with no file in it is not.
    /// </summary>
    /// <remarks>
    /// <b>4 a, the maintainer's words of 2026-10-04: <i>"Name everythign
    /// sensitive."</i></b> Until then a profile was named only beside its cookie
    /// store, while history, the cache, the sites' storage and the tabs to restore
    /// are not cookies: the run of 2026-10-04 found the token in a page's address
    /// in Chromium's history, and the typed user name in the tabs it keeps to
    /// restore. The control is a session whose profile holds no file, which
    /// is still answered with the line that says nothing has signed in.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AProfileWithNoCookieStoreIsNamedForWhatElseItHolds()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var browsed = Path.Combine(sessions.Root, "browsed-without-cookies");
        var untouched = Path.Combine(sessions.Root, "never-browsed");

        foreach (var directory in new[] { browsed, untouched })
        {
            _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
            {
                ["directory"] = directory,
                ["purpose"] = "a profile without a cookie store",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            });
        }

        // Chromium's history and one of the tabs it keeps to restore, and no cookie store.
        var history = Path.Combine(browsed, SessionLayout.ProfileFolderName, "Default", "History");
        var tabs = Path.Combine(browsed, SessionLayout.ProfileFolderName, "Default", "Sessions", "Tabs_13435601225400354");

        foreach (var file in new[] { history, tabs })
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, "visited");
        }

        async Task<string> catchUp(string directory) => TextOf(await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject
        {
            ["why"] = "the suite reading back a profile without a cookie store",
            ["session"] = directory,
        }));

        const string NothingSignedIn = "  no cookie store in the profile, so nothing has signed in through this session yet.\n";

        var named = await catchUp(browsed);

        await Assert.That(named).Contains(
            $"  ⚠️ SENSITIVE: '{SessionLayout.ProfileFolderName}' is the browser profile ({Sizes.Describe(new FileInfo(history).Length + new FileInfo(tabs).Length)}). "
            + "It has no cookie store, so nothing has signed in through this session yet, and it can still hold the sites' stored data, the history of the pages visited, "
            + $"the cache of what they served, and the tabs that were open with what was typed into their fields, passwords left out. {SessionToolSurface.Destroy} is what removes it.\n");
        await Assert.That(named).DoesNotContain(NothingSignedIn);

        // The control: a profile with no file in it holds nothing to name.
        var empty = await catchUp(untouched);

        await Assert.That(empty).Contains(NothingSignedIn);
        await Assert.That(empty).DoesNotContain("is the browser profile");
    }

    /// <summary>
    /// The browser's temporary folder is one of the session's folders: catch_up
    /// names it with what it holds, and destroy removes it with the session.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>4.1 a, the maintainer's words of 2026-10-10, verbatim: "4.1 a - but why
    /// hidden? Keep it visible. It is a legitimate parts of the session."</b> The
    /// privacy census of 2026-10-08 found three Chromium temporary files in the
    /// folder a session's child was given, one of them a 160 by 160 picture a page
    /// served, in a folder outside every session. The folder is the session's now,
    /// so the answer that names every file in a session that can hold something
    /// sensitive names this one too.
    /// </para>
    /// <para>
    /// <b>The fixture is what was found</b>: a Chromium temporary file that is a
    /// picture, one that is not, and an empty <c>playwright-artifacts-*</c> folder
    /// beside them, the shape a killed launch leaves. The control is the second
    /// session, whose temporary folder holds no file and is not named.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheBrowsersTemporaryFolderIsNamedWithWhatItHoldsAndGoesWithTheSession()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var used = Path.Combine(sessions.Root, "temporary-files");
        var clean = Path.Combine(sessions.Root, "no-temporary-files");

        foreach (var directory in new[] { used, clean })
        {
            _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
            {
                ["directory"] = directory,
                ["purpose"] = "a session whose browser wrote temporary files",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            });
        }

        var temporary = Path.Combine(used, SessionLayout.TemporaryFolderName);

        // The PNG signature and an IHDR, the 26 header bytes the census read.
        byte[] picture = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 0xA0, 0, 0, 0, 0xA0, 8, 6];

        _ = Directory.CreateDirectory(Path.Combine(temporary, "playwright-artifacts-x1y2z3"));
        await File.WriteAllBytesAsync(Path.Combine(temporary, "{6F9619FF-8B86-D011-B42D-00C04FC964FF}.tmp"), picture);
        await File.WriteAllTextAsync(Path.Combine(temporary, "{0B8A4F21-77E2-4B19-9C55-3A1E6B0D2C44}.tmp"), "chromium");

        async Task<string> catchUp(string directory) => TextOf(await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject
        {
            ["why"] = "the suite reading back a session's temporary folder",
            ["session"] = directory,
        }));

        var named = await catchUp(used);
        var bytes = Directory.EnumerateFiles(temporary, "*", SearchOption.AllDirectories).Sum(path => new FileInfo(path).Length);

        await Assert.That(named).Contains(
            $"  ⚠️ SENSITIVE: '{SessionLayout.TemporaryFolderName}' is the temporary folder of this session's browser ({Sizes.Describe(bytes)}). "
            + "It holds the browser's temporary files, images included. "
            + $"Treat it as a secret; {SessionToolSurface.Destroy} removes it with the session.\n");

        // The control: a temporary folder with no file in it holds nothing to name.
        await Assert.That(Directory.Exists(Path.Combine(clean, SessionLayout.TemporaryFolderName))).IsTrue();
        await Assert.That(await catchUp(clean)).DoesNotContain("is the temporary folder");

        // And it goes with the session.
        var destroyed = await CallAsync(rig, SessionToolSurface.Destroy, new JsonObject
        {
            ["directory"] = used,
            ["why"] = "the suite checking that the temporary folder goes with the session",
        });

        await Assert.That((bool?)destroyed["isError"]).IsNotEqualTo(true).Because(TextOf(destroyed));
        await Assert.That(Directory.Exists(temporary)).IsFalse();
    }

    /// <summary>
    /// Page 1 stays within what Codex hands its model when a session has everything at once, a
    /// long log, files of every kind and folders with very long names, and what is not on it is
    /// said: the entries are on the pages after it, the folders counted and the names marked as
    /// shortened.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> The lines about files and the breakdown were bounded that day,
    /// and the page was still past the limit with a hundred entries of ordinary reasons beside
    /// them, and with ten folders whose names are long. Codex then takes the middle out, which
    /// is where the files with credentials are named, and says nothing of what they were.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task PageOneStaysWithinWhatCodexPassesOnWhateverTheSessionHolds()
    {
        const int Folders = 12;
        const int Planted = 230;

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "everything-at-once");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "holds everything at once",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var output = SessionLayout.OutputFolderName;
        var longName = string.Concat(Enumerable.Repeat("what-the-customer-asked-for-", 6));

        for (var index = 0; index < Folders; index++)
        {
            var folder = Path.Combine(directory, output, $"{longName}{index:D2}");

            _ = Directory.CreateDirectory(folder);

            foreach (var (name, content) in new (string Name, string Content)[]
            {
                ("capture.har", "{}"),
                ("login.json", "{\"cookies\":[],\"origins\":[]}"),
                ("page.yml", "- text: x"),
                ("page.png", "png"),
                ("page.pdf", "%PDF"),
                ("page.webm", "webm"),
                ("page.log", "x"),
                ("page.x1", "x"),
            })
            {
                await File.WriteAllTextAsync(Path.Combine(folder, name), content);
            }
        }

        // A log of ordinary length, written as the calls of a session write it. The last of
        // them has no answer.
        await using (var store = await SessionStore.OpenForWritingAsync(SessionPath.For(directory).DataFile))
        {
            for (var index = 0; index < Planted; index++)
            {
                var row = await store.AppendLogAsync(
                    SessionRecordReader.Stamp(DateTimeOffset.Now),
                    "browser_navigate",
                    $"opening the page of order {index:D3}, to read what the customer was told about its delivery",
                    SessionStore.InFlight);

                if (index < Planted - 1)
                {
                    _ = await store.SettleAsync(row, SessionStore.Successful, SessionRecordReader.Stamp(DateTimeOffset.Now), null);
                }
            }
        }

        async Task<string> read(int page) => TextOf(await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject
        {
            ["why"] = "the suite reading back a session that holds everything at once",
            ["session"] = directory,
            [SessionToolSurface.PageParameter] = page,
        }));

        var first = await read(1);

        await Assert.That(first.Length).IsLessThanOrEqualTo(SessionManager.PageOneLength).Because(first);
        await Assert.That(first.Length).IsLessThan(CodexPassesOn).Because(first);

        // Ordinary entries stand whole, and the line of each kind of file is there.
        await Assert.That(first).Contains("opening the page of order 000, to read what the customer was told about its delivery\n");
        await Assert.That(first.Split('\n').Count(line => line.StartsWith("  ⚠️ ", StringComparison.Ordinal))).IsGreaterThanOrEqualTo(8).Because(first);

        // What was shortened or left out is said, and the names are recognisable.
        await Assert.That(first).Contains("[...] stands where a long name or text was shortened").Because(first);
        await Assert.That(first).Contains("more folders: ").Because(first);
        await Assert.That(first).Contains("[...]").Because(first);
        await Assert.That(first).DoesNotContain(longName).Because(first);
        await Assert.That(first).DoesNotContain("did not fit on this page").Because(first);

        // Every entry is on one page, and on one only: the init, the planted ones and this look's own.
        var pages = 1 + ((1 + Planted + 1 - Entries(first).Count + SessionManager.PageSize - 1) / SessionManager.PageSize);
        var numbers = new List<string>();

        for (var page = 1; page <= pages; page++)
        {
            var text = page is 1 ? first : await read(page);

            await Assert.That(text).Contains($"page {page} of {pages}").Because(text);
            numbers.AddRange(Entries(text).Select(line => line.Trim().Split('.')[0]));
        }

        await Assert.That(string.Join(' ', numbers.Take(Planted + 1))).IsEqualTo(string.Join(' ', Enumerable.Range(1, Planted + 1)));

        // The one call with no answer says so, and what that means is said once above it.
        var last = await read(pages);

        await Assert.That(last).Contains("browser_navigate   -- no answer was recorded\n").Because(last);
        await Assert.That(last.Split("the call is still running").Length - 1).IsEqualTo(1).Because(last);
    }

    /// <summary>
    /// An entry that is longer by itself than page 1 has room for stands on it with its text cut,
    /// how much was left out and where the whole of it is.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> The first entry of a session is its init, whose reason is the
    /// purpose, and a purpose has no limit.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AFirstEntryLongerThanPageOneSaysHowMuchOfItIsLeftOut()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "a-very-long-purpose");
        var purpose = string.Concat(Enumerable.Repeat("everything the customer asked for, ", 500));

        var opened = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = purpose,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

        var text = TextOf(await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject
        {
            ["why"] = "the suite reading back a very long purpose",
            ["session"] = directory,
        }));

        await Assert.That(text.Length).IsLessThanOrEqualTo(SessionManager.PageOneLength).Because(text);
        await Assert.That(Entries(text).Count).IsEqualTo(1).Because(text);
        await Assert.That(text).Contains($" more characters, which '{SessionLayout.DataFileName}' holds\n").Because(text);
        await Assert.That(text).Contains("WHAT IS HERE NOW").Because(text);
        await Assert.That(text).DoesNotContain("did not fit on this page").Because(text);
    }

    /// <summary>
    /// What the trace's line says it holds, since 4 a named its action log.
    /// </summary>
    private const string TraceHolds =
        "It holds every action with the text it typed, passwords included, what the pages showed and logged, every request with its headers, cookies included, and what the pages served, in clear text.";

    /// <summary>How much of one tool result Codex hands its model, in characters, measured 2026-10-03 (<c>internals/kb/mcp/protocol.md</c>).</summary>
    private const int CodexPassesOn = 12_000;

    /// <summary>
    /// It changes nothing -- not the record, not the log -- and works on a session
    /// something else is holding.
    /// </summary>
    /// <remarks>
    /// <b>Byte-for-byte, because "the log did not grow" is a weaker claim.</b> An
    /// implementation that took the per-directory gate and rewrote the record
    /// with identical content would pass a count check, still refuse a session a
    /// live peer holds, and still move the record's mtime.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ItIsReadOnlyAndAnswersForASessionSomethingElseIsDriving()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "read-only");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session that is being held while it is read",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        // Read the way a bystander has to: the holder keeps the file open
        // `FileShare.Read`, so `File.ReadAllBytes` -- which asks for a share
        // mode of None -- is refused.
        var file = Path.Combine(directory, SessionLayout.LockFileName);
        var before = await ReadSharingAsync(file);
        var written = File.GetLastWriteTimeUtc(file);

        // This BrowserAI is driving the session, so the per-directory gate is
        // exactly what a writing implementation would have to contend for.
        var text = TextOf(await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject
        {
            ["why"] = "the suite reading back what this session did",
            ["session"] = directory,
        }));

        await Assert.That(text).Contains("a session that is being held while it is read");
        await Assert.That(await ReadSharingAsync(file)).IsEquivalentTo(before);
        await Assert.That(File.GetLastWriteTimeUtc(file)).IsEqualTo(written);

        // ⚠️ AND THE LOG GAINS THE READ'S OWN ROW SINCE 2026-10-04, written after
        // the answer was read so the answer does not report itself -- the
        // maintainer's words of 2026-10-03: "browserai_catch_up should take a
        // why." Previously the log gained nothing, and this arm asserted that.
        // The guard file above is still untouched: the row goes into the record
        // this BrowserAI already holds open.
        var log = await RecordedSession.LogOfAsync(directory);

        await Assert.That(log.Count).IsEqualTo(2);
        await Assert.That(text).DoesNotContain("the suite reading back what this session did");
        await Assert.That(log[^1].Tool).IsEqualTo(SessionToolSurface.CatchUp);
        await Assert.That(log[^1].Why).IsEqualTo("the suite reading back what this session did");
        await Assert.That(log[^1].Outcome).IsEqualTo(SessionStore.Successful);
    }

    /// <summary>
    /// <c>browserai_catch_up</c> refuses a call with no <c>why</c>, and a call with one
    /// leaves its row also in a session this BrowserAI does not hold.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Decided 2026-10-03 by the maintainer, in his words:</b> <i>"browserai_catch_up
    /// should take a why. All other tool calls are fine like they are now when it
    /// comes to the why argument."</i> It is required, as on every other call that
    /// names a session, and recorded on the session the way every call is.
    /// </para>
    /// <para>
    /// ⚠️ <b>The row is in the session's own record whoever holds it, since 2026-12-28</b>,
    /// the maintainer's 239.2, whose words are on <see cref="SessionLookTests"/>.
    /// <i>Corrected that day (previously "Only the holder writes a session's record, so a
    /// session nobody in this process holds is read and not written: the why goes to this
    /// BrowserAI's own log instead").</i>
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ItTakesARequiredWhyAndRecordsItInASessionItDoesNotHold()
    {
        var root = Path.Combine(await ScratchRoot.PathAsync(), $"catch-up-why-{Guid.NewGuid():N}");
        var directory = Path.Combine(root, "held-elsewhere-then-released");

        // Made by one BrowserAI, which then goes away and releases it.
        await using (var first = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false))
        await using (var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: first))
        {
            _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
            {
                ["directory"] = directory,
                ["purpose"] = "a session read by a BrowserAI that does not hold it",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            });
        }

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var reader = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var refused = await CallAsync(reader, SessionToolSurface.CatchUp, new JsonObject { ["session"] = directory });

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused)).IsEqualTo(SessionErrors.WhyMissing(SessionToolSurface.CatchUp));

        var before = (await RecordedSession.LogOfAsync(directory)).Count;

        var read = await CallAsync(reader, SessionToolSurface.CatchUp, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite reading a session this BrowserAI does not hold",
        });

        await Assert.That((bool?)read["isError"]).IsNotEqualTo(true);
        await Assert.That(TextOf(read)).Contains("a session read by a BrowserAI that does not hold it");

        var log = await RecordedSession.LogOfAsync(directory);

        await Assert.That(log.Count).IsEqualTo(before + 1);
        await Assert.That(log[^1].Why).IsEqualTo("the suite reading a session this BrowserAI does not hold");
    }

    /// <summary>
    /// <c>browserai_init</c>'s purpose is printed <b>once</b>, in full, and
    /// never a second time as a stump.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The defect this holds against was not an aesthetic one.</b>
    /// <c>browserai_init</c> is the one call whose <c>why</c> and whose
    /// <c>purpose</c> are the same string -- it takes no separate <c>why</c>, so
    /// the purpose <i>is</i> the why. The entry printed it in full under
    /// <c>why:</c> and then again directly beneath under <c>with: purpose=...</c>,
    /// cut at 200 characters with <c>(+N more characters)</c> after it.
    /// <b>Two adjacent lines, the second one shorter and different</b>: nothing
    /// in the answer said the second was a truncation of the first and not a
    /// value that disagreed with it.
    /// </para>
    /// <para>
    /// ⚠️ <b>The mechanism that produced it is gone (2026-08-26): log rows carry
    /// no arguments at all.</b> So this is kept as a regression and not as
    /// the fix's own test -- what it now holds is that no cut marker of any kind
    /// reaches this answer, which is the property a caller relies on when it
    /// reads a <c>why</c> back and acts on it.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnInitPurposeIsPrintedInFullOnceAndNeverAgainAsATruncatedArgument()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "printed-once");

        const string Purpose =
            "reproducing the checkout 500 on staging: the cart posts to /checkout, the response is a 500 with an "
            + "empty body, and it only happens for accounts whose default address is outside the billing country, "
            + "which is why the fixture needs a Norwegian address on a UK account";

        // The precondition that made a failure possible at all: under the old
        // 200-character argument cap this string was cut, and a shorter one
        // would make this test pass against the defect it exists for.
        await Assert.That(Purpose.Length).IsGreaterThan(200);

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = Purpose,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var text = TextOf(await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject
        {
            ["why"] = "the suite reading back what this session did",
            ["session"] = directory,
        }));

        // Printed, in full, as the row's own reason.
        await Assert.That(text).Contains($"why: {Purpose}");

        // ⚠️ THE CLAIM. Nothing anywhere in the answer is a cut.
        await Assert.That(text).DoesNotContain("more characters)");
        await Assert.That(text).DoesNotContain($"{SessionToolSurface.PurposeParameter}=");

        // At the record, not only in the rendering: the row carries the whole
        // string, so nothing downstream can print a stump of it either.
        var log = await RecordedSession.LogOfAsync(directory);

        await Assert.That(log[0].Tool).IsEqualTo(SessionToolSurface.Init);
        await Assert.That(log[0].Why).IsEqualTo(Purpose);
    }

    /// <summary>
    /// A purpose set by <c>browserai_resume</c> or <c>browserai_change_purpose</c>
    /// is still recoverable, and still dated, from the record alone.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Corrected 2026-08-26 (previously
    /// <c>ResumeAndSetPurposeStillRecordPurposeBesideTheirOwnWhy</c>, asserting
    /// a <c>with: purpose=...</c> line on the log entry).</b> Log rows carry no
    /// arguments, so the new purpose is no longer <i>in</i> the entry -- and that
    /// is the one thing the argument drop genuinely cost, named as a cost and
    /// not glossed. What replaces it is the <c>purpose</c> statement history:
    /// every value the session has been for, each with the instant it was
    /// recorded, so its <b>position in the stream</b> survives as a timestamp
    /// even though it is no longer a line beside the <c>why</c>.
    /// </para>
    /// <para>
    /// <b>Both tools, because the standing description and the disposable reason
    /// say different things</b> -- one lasts, one explains a moment -- and an
    /// implementation that recorded only one of them would lose the fact that
    /// the purpose moved.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ResumeAndSetPurposeRecordTheNewPurposeAsADatedStatement()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "two-values");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "reproducing the checkout 500 on staging",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        _ = await CallAsync(rig, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "and the same 500 on the mobile checkout",
            ["why"] = "picking this up after the overnight run stopped",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        _ = await CallAsync(rig, SessionToolSurface.ChangePurpose, new JsonObject
        {
            ["session"] = directory,
            ["purpose"] = "tracking the checkout redirect loop on staging",
            ["why"] = "the 500 turned out to be a redirect loop",
        });

        var text = TextOf(await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject
        {
            ["why"] = "the suite reading back what this session did",
            ["session"] = directory,
        }));

        // The disposable reasons, one per row.
        await Assert.That(text).Contains("why: picking this up after the overnight run stopped");
        await Assert.That(text).Contains("why: the 500 turned out to be a redirect loop");

        // And the standing descriptions, in the block that prints every field
        // that has been more than one thing.
        await Assert.That(text).Contains("how this session got here");
        await Assert.That(text).Contains("and the same 500 on the mobile checkout");
        await Assert.That(text).Contains("tracking the checkout redirect loop on staging");

        var record = (await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!;

        await Assert.That(record.PurposeHistory.Select(statement => statement.Value).ToArray())
            .IsEquivalentTo([
                "reproducing the checkout 500 on staging",
                "and the same 500 on the mobile checkout",
                "tracking the checkout redirect loop on staging",
            ]);

        // Dated, and in order, which is what carries "its position in the
        // stream" now that it is not a line in the stream.
        foreach (var (earlier, later) in record.PurposeHistory.Zip(record.PurposeHistory.Skip(1)))
        {
            await Assert.That(earlier.At).IsLessThanOrEqualTo(later.At);
        }

        // ⚠️ And the catch_up above, since 2026-10-04: it takes a why and writes
        // its own row after it has read.
        await Assert.That((await RecordedSession.LogOfAsync(directory)).Select(entry => entry.Tool).ToArray())
            .IsEquivalentTo([SessionToolSurface.Init, SessionToolSurface.Resume, SessionToolSurface.ChangePurpose, SessionToolSurface.CatchUp]);
    }

    /// <summary>
    /// The log is paged, numbered from the OLDEST entry, and a page a caller has
    /// already read never changes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Oldest-first is what makes a page stable, and it is the whole reason
    /// the numbering runs that way.</b> The log only ever grows at the newest
    /// end and nothing evicts, so under this numbering an append can change the
    /// last page and no other. Numbering from the newest end -- the shape the old
    /// truncation used, which cut from the front -- shifts every boundary on
    /// every call, so page 2 of a live session would be a different set of
    /// entries each time it was fetched.
    /// </para>
    /// <para>
    /// <b>The stability is asserted by appending between two fetches</b>, which
    /// is the only way to tell a stable numbering from one that happens to have
    /// been quiet.
    /// </para>
    /// <para>
    /// <b>And the volatile half is on page 1 alone.</b> The inventory is a fresh
    /// directory walk and the in-use line is a fresh probe, so repeating them
    /// would let two pages of one answer disagree about one session in one
    /// minute -- about information that has nothing to do with the page being
    /// fetched.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheLogIsPagedFromTheOldestEndAndAnEarlierPageNeverMoves()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child => child.Tools["browser_navigate"] = new FakeToolBehaviour(),
            opensDefaultSession: false);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "paged");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session with more entries than fit on one page",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        // ⚠️ More than page 1 has room for and less than a page more, so there are exactly
        // two pages (corrected 2026-12-28, previously "One past the page size"): page 1 holds
        // as many of the first entries as fit beside the directory, and every other a hundred.
        const int Calls = 120;

        for (var i = 0; i < Calls; i++)
        {
            _ = await CallAsync(rig, "browser_navigate", new JsonObject
            {
                ["url"] = "data:text/html,ok",
                ["session"] = directory,
                ["why"] = $"call number {i.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            });
        }

        var first = TextOf(await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject { ["why"] = "the suite reading back what this session did", ["session"] = directory }));

        // Page 1 by default, and it says which page it is, how many there are,
        // and the call that fetches the next.
        var onPageOne = Entries(first).Count;

        await Assert.That(onPageOne).IsGreaterThan(20);
        await Assert.That(onPageOne).IsLessThan(SessionManager.PageSize);
        await Assert.That(first).Contains("page 1 of 2");
        await Assert.That(first).Contains($"entries 1-{onPageOne} of 121");
        await Assert.That(first).Contains($"{SessionToolSurface.CatchUp}(session='{directory}', {SessionToolSurface.PageParameter}=2, {SessionToolSurface.WhyParameter}='...')");

        // Numbered from the oldest, so entry 1 is the init.
        await Assert.That(first).Contains($"1. ");
        await Assert.That(first).Contains(SessionToolSurface.Init);
        await Assert.That(first).Contains("call number 0");

        // The volatile half is here and nowhere else.
        await Assert.That(first).Contains("WHAT IS HERE NOW");
        await Assert.That(first).Contains("in use:");
        await Assert.That(first).Contains("created:");

        var second = TextOf(await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject
        {
            ["why"] = "the suite reading back what this session did",
            ["session"] = directory,
            [SessionToolSurface.PageParameter] = 2,
        }));

        // ⚠️ 122 and not 121 since 2026-10-04: each catch_up writes its own row
        // AFTER it has read, so the first read above is the 122nd entry by now.
        await Assert.That(second).Contains("page 2 of 2");
        await Assert.That(second).Contains($"entries {onPageOne + 1}-122 of 122");
        await Assert.That(second).Contains("this is the last page");
        await Assert.That(second).Contains($"call number {(Calls - 1).ToString(System.Globalization.CultureInfo.InvariantCulture)}");

        // ⚠️ AND NOT THE VOLATILE HALF. Two pages of one answer must not be able
        // to disagree about one session in one minute.
        await Assert.That(second).DoesNotContain("WHAT IS HERE NOW");
        await Assert.That(second).DoesNotContain("in use:");
        await Assert.That(second).DoesNotContain("created:");

        // ⚠️ THE STABILITY CLAIM, and it needs an append between the fetches.
        _ = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["url"] = "data:text/html,ok",
            ["session"] = directory,
            ["why"] = "a call that lands after page 1 was read",
        });

        var again = TextOf(await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject { ["why"] = "the suite reading back what this session did", ["session"] = directory }));

        // The one thing on page 1 that MAY move is the total, because there is a
        // new entry; the entries themselves are the same set in the same order.
        await Assert.That(Entries(again)).IsEquivalentTo(Entries(first));
        await Assert.That(again).Contains($"entries 1-{onPageOne} of 124");
        await Assert.That(again).DoesNotContain("a call that lands after page 1 was read");

        // Out of range is a refusal that names the range and says which end the
        // numbering starts from.
        var refused = await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject
        {
            ["why"] = "the suite reading back what this session did",
            ["session"] = directory,
            [SessionToolSurface.PageParameter] = 9,
        });

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused)).Contains("outside this session's log");
        await Assert.That(TextOf(refused)).Contains("numbered from the OLDEST end");
    }

    /// <summary>
    /// A page number outside <c>int</c> is refused, quoting the number the
    /// caller sent.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>It was narrowed with an unchecked cast until 2026-08-26, so an
    /// out-of-range page was served as a DIFFERENT page.</b> Measured that day
    /// through the published binary: <c>page=2</c> on a six-entry session was
    /// correctly refused, and <c>page=4294967297</c> came back
    /// <c>isError=false</c> reading <i>"page 1 of 1, entries 1-6 of 6"</i> --
    /// 2^32 + 1 truncates to 1, and the range check then passed. A caller was
    /// told it was reading the page it asked for.
    /// </para>
    /// <para>
    /// <b>The mirror case is the one that makes this a refusal and not a
    /// clamp:</b> <c>2147483648</c> wraps to <c>-2147483648</c>, so the refusal
    /// quoted a number the caller never sent. Both arms are here because a fix
    /// that only widened the comparison would still misquote.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task APageNumberOutsideIntIsRefusedQuotingTheNumberTheCallerSent()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "paged-past-int");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session asked for a page number no page could ever have",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        // 2^32 + 1, which truncates to 1 -- the page that exists.
        var wrapped = await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject
        {
            ["why"] = "the suite reading back what this session did",
            ["session"] = directory,
            [SessionToolSurface.PageParameter] = 4294967297L,
        });

        await Assert.That((bool?)wrapped["isError"]).IsTrue();
        await Assert.That(TextOf(wrapped)).Contains("4294967297");
        await Assert.That(TextOf(wrapped)).Contains("outside this session's log");

        // int.MaxValue + 1, which wraps NEGATIVE. The refusal has to quote what
        // arrived and not what the cast made of it.
        var negative = await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject
        {
            ["why"] = "the suite reading back what this session did",
            ["session"] = directory,
            [SessionToolSurface.PageParameter] = 2147483648L,
        });

        await Assert.That((bool?)negative["isError"]).IsTrue();
        await Assert.That(TextOf(negative)).Contains("2147483648");
        await Assert.That(TextOf(negative)).DoesNotContain("-2147483648");

        // ⚠️ THE POSITIVE CONTROL. Page 1 of this session is still served, so a
        // paging path that had started refusing everything would satisfy both
        // arms above.
        var page1 = await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject
        {
            ["why"] = "the suite reading back what this session did",
            ["session"] = directory,
            [SessionToolSurface.PageParameter] = 1,
        });

        await Assert.That((bool?)page1["isError"]).IsNotEqualTo(true);
        await Assert.That(TextOf(page1)).Contains("page 1 of 1");
    }

    /// <summary>
    /// A row nothing settled renders as <i>no answer was recorded</i>, and a row
    /// that failed carries what failed.
    /// </summary>
    /// <remarks>
    /// <b>A stale <c>in-flight</c> row is the whole of what a hung call, a dead
    /// child or a killed process leaves</b> -- the row is written before the call
    /// is forwarded, precisely so that those three leave something. What a
    /// reader must never be given is a <c>false</c> there, which is a lie, or a
    /// <c>true</c>, which is worse.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AStaleInFlightRowSaysNoAnswerWasRecordedAndAFailureCarriesWhy()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "stale-in-flight");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session with a call that never came back",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        // ⚠️ Planted directly, because the state this renders is one no
        // cooperating process produces: it is what is left when a call was
        // forwarded and the process that forwarded it never returned. Writing it
        // through the store is the same thing that would be on disk afterwards.
        var path = SessionPath.For(directory);

        await using (var store = await SessionStore.OpenForWritingAsync(path.DataFile))
        {
            _ = await store.AppendLogAsync(
                SessionRecordReader.Stamp(DateTimeOffset.Now),
                "browser_navigate",
                "loading the page the process died on",
                SessionStore.InFlight);

            var failed = await store.AppendLogAsync(
                SessionRecordReader.Stamp(DateTimeOffset.Now),
                "browser_click",
                "clicking something that was not there",
                SessionStore.InFlight);

            _ = await store.SettleAsync(
                failed,
                SessionStore.Failed,
                SessionRecordReader.Stamp(DateTimeOffset.Now),
                System.Text.Encoding.UTF8.GetBytes("Error: locator.click: no element matches '#submit'"));
        }

        var text = TextOf(await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject
        {
            ["why"] = "the suite reading back what this session did",
            ["session"] = directory,
        }));

        // ⚠️ THE CLAIM. Not "false", not "true", and not a blank: the true
        // statement about a call whose answer nobody recorded.
        await Assert.That(text).Contains("no answer was recorded");

        // Added 2026-12-28: a session another conversation drives is read while it works.
        await Assert.That(text).Contains("the call is still running");
        await Assert.That(text).Contains("loading the page the process died on");

        // The failure beside it, with what failed and not a summary.
        await Assert.That(text).Contains("FAILED");
        await Assert.That(text).Contains("it failed with: Error: locator.click: no element matches '#submit'");

        // And the control: the call that worked says so, and stores nothing.
        await Assert.That(text).Contains("✓");
    }

    /// <summary>
    /// A resume the hold-back holds is an error to the client and <i>held back</i> in the
    /// session's own record and in <c>browserai_catch_up</c>, never <i>failed</i>.
    /// </summary>
    /// <remarks>
    /// <b>The maintainer's 23.2 c of 2026-10-10, verbatim: <i>"23 b - explain 2 and
    /// 3. ratify the rest"</i>, then <i>"23.2 c"</i></b>, as the root relayed them: a
    /// resume held back by the hold-back stays flagged as an error in the protocol, but
    /// the session's own record and <c>browserai_catch_up</c> list it as <i>held back</i>.
    /// A hold-back is a valid call held once (F2 d), and until that day its row was
    /// settled <c>failed</c> and listed <i>FAILED</i> beside the calls that really failed.
    /// <b>Planted red 2026-10-10</b> against the row settled <c>failed</c>, which the store
    /// read back and the answer listed as <i>FAILED</i>.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AHeldBackResumeIsListedAsHeldBackAndNotAsFailed()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "held-back");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session resumed with another setting",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var held = await CallAsync(rig, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite asking for a window the last run did not have",
            ["headed"] = true,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        // The protocol half is unchanged: the client is told it did not go through.
        await Assert.That((bool?)held["isError"]).IsTrue();
        await Assert.That(TextOf(held)).StartsWith(SettingsHoldBack.HeldBackOnce);

        // The session's own record says held back.
        await using (var store = await SessionStore.OpenForReadingAsync(SessionPath.For(directory).DataFile))
        {
            var row = (await store.LogAsync()).Single(entry => entry.Tool == SessionToolSurface.Resume);

            await Assert.That(row.Outcome).IsEqualTo(SessionStore.HeldBack);
            await Assert.That(row.Outcome).IsEqualTo("held-back");
        }

        var text = TextOf(await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject
        {
            ["why"] = "the suite reading back what this session did",
            ["session"] = directory,
        }));

        var line = text.Split('\n').Single(entry => entry.Contains($"  {SessionToolSurface.Resume}   ", StringComparison.Ordinal));

        await Assert.That(line).Contains($"{SessionToolSurface.Resume}   HELD BACK");
        await Assert.That(line).DoesNotContain("FAILED");
        await Assert.That(text).Contains("      it was held back with: " + SettingsHoldBack.HeldBackOnce);
        await Assert.That(text).DoesNotContain("it failed with:");
    }

    /// <summary>The numbered log lines of one page, for a stability comparison.</summary>
    /// <param name="text">The page.</param>
    /// <returns>Its entry lines.</returns>
    private static IReadOnlyList<string> Entries(string text) =>
        [.. text.Split('\n').Where(line => line.StartsWith("  ", StringComparison.Ordinal) && line.Contains(". 20", StringComparison.Ordinal))];

    [Test]
    public async Task ADirectoryThatIsNotASessionIsRefusedWithSomewhereToGo()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "never-a-session");
        _ = Directory.CreateDirectory(directory);

        var answer = await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject
        {
            ["why"] = "the suite reading back what this session did",
            ["session"] = directory,
        });

        await Assert.That((bool?)answer["isError"]).IsTrue();

        var text = TextOf(answer);

        await Assert.That(text).Contains(SessionLayout.DataFileName);
        await Assert.That(text).Contains(SessionToolSurface.List);
        await Assert.That(text).Contains(SessionToolSurface.Init);
    }

    /// <summary>
    /// The last file written is the newest file in the directory that is not one of
    /// BrowserAI's own record files: the guard, the record and the files SQLite keeps beside
    /// it. A file of the same name inside the profile is the browser's, and counts.
    /// </summary>
    /// <remarks>
    /// <b>86 a, the maintainer's words verbatim: <i>"86 a"</i></b>, after a measurement on
    /// 2026-10-12 on the installed 1.1.1-alpha.0.346: <c>browserai_catch_up</c> on two closed
    /// sessions with no browser said the last file was written 0 seconds ago, while the only
    /// file written at that second was the record's shared-memory index, built by the read of
    /// the record <c>browserai_catch_up</c> makes itself. The record's files are given the
    /// newest times here, so the walk answers with the profile's time only when it leaves
    /// them out.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheLastFileWrittenLeavesOutBrowserAisOwnRecordFiles()
    {
        using var scratch = await ScratchDirectory.CreateAsync("last-written");

        var directory = Path.Combine(scratch.Path, "planted");
        var profileFile = Path.Combine(directory, SessionLayout.ProfileFolderName, "Default", "Network", "Cookies");
        var outputFile = Path.Combine(directory, SessionLayout.OutputFolderName, "page.png");
        var sameNameInTheProfile = Path.Combine(directory, SessionLayout.ProfileFolderName, SessionLayout.DataFileName + "-shm");
        var browsers = DateTime.UtcNow.AddHours(-2);
        var older = browsers.AddHours(-1);
        var records = DateTime.UtcNow;

        string[] recordFiles =
        [
            SessionLayout.LockFileName,
            SessionLayout.LockFileName + ".new-0f4c",
            SessionLayout.DataFileName,
            .. SessionLayout.DataCompanionFileNames,
        ];

        foreach (var file in new[] { profileFile, outputFile })
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllBytesAsync(file, new byte[64]);
        }

        foreach (var name in recordFiles)
        {
            await File.WriteAllBytesAsync(Path.Combine(directory, name), new byte[16]);
            File.SetLastWriteTimeUtc(Path.Combine(directory, name), records);
        }

        File.SetLastWriteTimeUtc(profileFile, browsers);
        File.SetLastWriteTimeUtc(outputFile, older);

        var contents = await SessionInventory.OfAsync(SessionPath.For(directory));

        await Assert.That(contents.Failure).IsNull();
        await Assert.That(contents.LastWritten).IsEqualTo(new DateTimeOffset(browsers, TimeSpan.Zero))
            .Because("every record file is newer than the profile, and none of them is the session's work");

        // The positive control: the same name below the root is the browser's file, and it
        // is the newest now.
        _ = Directory.CreateDirectory(Path.GetDirectoryName(sameNameInTheProfile)!);
        await File.WriteAllBytesAsync(sameNameInTheProfile, new byte[8]);
        File.SetLastWriteTimeUtc(sameNameInTheProfile, records);

        var again = await SessionInventory.OfAsync(SessionPath.For(directory));

        await Assert.That(again.LastWritten).IsEqualTo(new DateTimeOffset(records, TimeSpan.Zero));
    }

    /// <summary>
    /// <c>browserai_catch_up</c> on a session whose browser is closed reports the profile's
    /// last write, however recently the session's own record files were written.
    /// </summary>
    /// <remarks>
    /// <b>86 a</b>, the case the maintainer's measurement met, through the tool: the session is
    /// closed, every file of the session's work is dated hours back, and the record's files
    /// are dated now, as a read of the record leaves its index.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task CatchUpOnAClosedSessionSaysWhenTheProfileWasLastWrittenAndNotTheRecord()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child => child.Tools["browser_navigate"] = new FakeToolBehaviour(),
            opensDefaultSession: false);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "closed-catch-up");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session whose browser is closed when it is caught up on",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        _ = await CallAsync(rig, SessionToolSurface.Close, new JsonObject
        {
            ["why"] = "closing the browser so the session is caught up on with none running",
            ["session"] = directory,
        });

        var cookies = Path.Combine(directory, SessionLayout.ProfileFolderName, "Default", "Network", "Cookies");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(cookies)!);
        await File.WriteAllBytesAsync(cookies, new byte[512]);

        var browsers = DateTime.UtcNow.AddHours(-2);
        var older = browsers.AddHours(-1);

        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            var atTheRoot = string.Equals(Path.GetDirectoryName(file), directory, StringComparison.OrdinalIgnoreCase);

            File.SetLastWriteTimeUtc(file, atTheRoot && SessionLayout.IsOwnRecordFile(Path.GetFileName(file)) ? DateTime.UtcNow : older);
        }

        File.SetLastWriteTimeUtc(cookies, browsers);

        var text = TextOf(await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject
        {
            ["why"] = "the suite reading when the closed session's profile was last written",
            ["session"] = directory,
        }));

        var expected = new DateTimeOffset(browsers, TimeSpan.Zero).ToLocalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture);

        await Assert.That(text).Contains("  last file written: " + expected + "   (2.0 hours ago").Because(text);
    }

    /// <summary>Reads a file its holder has open.</summary>
    /// <param name="path">The file.</param>
    /// <returns>Its bytes.</returns>
    private static async Task<byte[]> ReadSharingAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
        using var buffer = new MemoryStream();

        await stream.CopyToAsync(buffer);

        return buffer.ToArray();
    }

    private static async Task<JsonObject> CallAsync(McpTestHarness rig, string tool, JsonObject arguments) =>
        await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        });

    /// <summary>The lines of an answer that say what is in each folder, as printed.</summary>
    private static List<string> Breakdown(string text) =>
        [.. text[text.IndexOf("WHAT IS HERE NOW", StringComparison.Ordinal)..]
            .Split('\n')
            .Where(line => line.Contains(" file(s), ", StringComparison.Ordinal))];

    private static string TextOf(JsonObject result) =>
        string.Concat((result["content"]?.AsArray() ?? [])
            .Select(block => (string?)block?["text"] ?? string.Empty));
}
