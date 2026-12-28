// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The acceptance test for the vertical slice: a published NativeAOT binary
/// proxying a real <c>@playwright/mcp</c> child, driven by a client that shares
/// no protocol code with it.
/// </summary>
/// <remarks>
/// Every assertion here is aimed at something that would otherwise report
/// healthy -- a tool list quietly shortened by the SDK's convenience overload, a
/// navigation whose result is an error nobody reads, a node process left running
/// after the binary that owned it was killed.
/// </remarks>
internal sealed class VerticalSliceTests
{
    [Test]
    public async Task ToolsListReturnsTheChildsToolsWithUpstreamsOwnNames()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SliceRun.SharedAsync();

        // `initialize` has to advertise tools, and it only does so because
        // McpServerOptions.Capabilities.Tools is set: a server carrying tool
        // handlers but no declared capability tells the caller it has none, and
        // a caller that respects capabilities then never asks. The tool list
        // below would still be right, and the surface would still be invisible.
        await Assert.That(run.InitializeResult["capabilities"]?["tools"]).IsNotNull();

        // ⚠️ AND NOTHING ELSE. Added 2026-08-18, and it is the founding failure
        // shape caught in our own handshake: the SDK's McpServerImpl builds a
        // fresh ServerCapabilities and gates Tools, Prompts, Resources and
        // Completion on configuration -- but ConfigureLogging has no such guard
        // and sets `Logging = new()` unconditionally, so BrowserAI advertised MCP
        // logging it has never implemented, never declared, and would never emit
        // a single notifications/message for. A client that called
        // logging/setLevel got {} and then silence for ever.
        //
        // Asserted as the WHOLE object and not as "logging is absent",
        // because the next capability the SDK adds a guardless Configure* for
        // would be advertised the same silent way.
        //
        // BrowserProxy.UnadvertiseLogging is what removes it, from an outgoing
        // message filter -- the only route that neither lies nor suppresses
        // MCP9005 on an obsolete property the constructor overwrites anyway.
        //
        // ⚠️ ASSERTED AS A LITERAL SINCE 2026-09-21, previously
        // `IsEqualTo(UpstreamSurface.ServerCapabilities())`. The old remark
        // said the value "is byte-identical to the child's own snapshot, which
        // is the second thing this fixes: the two ends of the proxy now agree
        // about what this server is". THAT WAS A COINCIDENCE AND IT HAS ENDED,
        // and the coincidence ending is what makes the claim worth stating:
        // @playwright/mcp 0.0.82 advertises {"tools":{"listChanged":true}}
        // because ITS list genuinely changes -- the child appends the current
        // page's own WebMCP tools to tools/list and notifies when that set
        // moves. BrowserAI's does not, and must not say it does.
        //
        // WHY NOT, MEASURED , NOT ARGUED: BrowserAI answered tools/list
        // from the run's own child, which never navigated and so had no page to
        // collect from. Since 2026-10-08 it answers from the list compiled into
        // the binary, which no page can reach at all. Driven end to end on 2026-09-21 against a page
        // registering two WebMCP tools, BrowserAI's tools/list was 78 before and
        // 78 after while the child's went 72 -> 74
        // (internals/probes/2026-09-21-webmcp, re-verification row 133). So
        // forwarding listChanged would be advertising a capability this server
        // does not have, which is the same defect as the logging one this arm
        // was written for, in the opposite direction.
        //
        // THE OLD FORM IS NOT REPLACED BY NOTHING. The child's own value is
        // still pinned, by UpstreamSnapshotTests.TheDoubleAdvertisesWhatTheRealChildDoes
        // against the snapshot; what is no longer asserted is that the two ends
        // are the SAME, because they are not and should not be.
        await Assert.That(run.InitializeResult["capabilities"]?.ToJsonString())
            .IsEqualTo("""{"tools":{}}""")
            .Because(
                "BrowserAI advertises tools and nothing else. It deliberately does NOT mirror the child's "
                + "`listChanged`: the child's tool list changes with the page and BrowserAI's does not, because "
                + "tools/list is answered from the list compiled into the binary, which no page can reach.");

        // The control on the sentence above, and it is the reason this arm stopped
        // comparing the two: the child really does advertise something BrowserAI
        // does not, so a proxy that started copying the child's capabilities
        // wholesale would be caught here instead of passing by agreement.
        await Assert.That(await UpstreamSurface.ServerCapabilitiesAsync())
            .IsNotEqualTo(run.InitializeResult["capabilities"]?.ToJsonString())
            .Because(
                "if upstream's capabilities and BrowserAI's are identical again, the literal above has stopped "
                + "being a claim about this proxy and is agreeing with the child by accident -- which is how the "
                + "assertion this replaced went stale without failing");

        // Byte for byte, and in upstream's order. Renaming is settled as
        // forbidden, so this asserts identity instead of exercising a map; the
        // day a rename map appears, this is what says so. The expected list is
        // computed from the committed snapshot, which the build regenerates from
        // the resolved payload, so an upstream change is a snapshot diff first
        // and this test second.
        //
        // Compared as one joined string and not as a set, because order is
        // part of the contract: the spec asks for deterministic ordering for
        // prompt-cache hit rates, and a set comparison would pass a proxy that
        // shuffled the list.
        //
        // The seven authored tools come first; upstream's follow, and it is the
        // WHOLE exposable surface -- 69 and not the default 24 -- because the
        // list was taken from a child started with every capability upstream
        // declares, as every session's child is started. Corrected 2026-10-08
        // (previously "because the run's own child is started with every
        // capability"): that child is gone and the list is compiled in.
        // The spec forbids the tool set varying per connection, so one static
        // list is the only shape available and it has to be everything.
        //
        // ⚠️ Corrected 2026-08-20 (previously "the UNION surface -- 59 rather
        // than the default 24 -- every capability any MODE can have"). Session
        // modes were deleted and `network`, `pdf` and `testing` were granted for
        // the first time, so the list is ten longer.
        //
        // ⚠️ Minus every tool this build withholds. Corrected 2026-08-18
        // (previously the whole union, and `Names.Count + 59`): `browser_annotate`
        // is filtered out of `tools/list` because it blocks with no self-timeout.
        //
        // ⚠️ Corrected 2026-08-26 (previously "see
        // SessionToolPolicy.IsWithheldFromTheSurface"): the withholding is a
        // `deny` row in tool-verdicts.json now, and the predicate reads the
        // shipped file. The expected list is still computed from the committed
        // snapshot and not typed, and the filter is still applied through the
        // product's own predicate over the product's own file -- so the day the
        // decision is reversed, in the file, this test follows it.
        var expectedUpstream = (await UpstreamSurface.ForAsync(BrowserConfiguration.GrantedCapabilities))
            .Where(tool => !RepositoryVerdicts.Committed.IsWithheldFromTheSurface(tool))
            .ToList();

        await Assert.That(string.Join(", ", run.ToolNames))
            .IsEqualTo(string.Join(", ", [.. SessionToolSurface.Names, .. expectedUpstream]));

        // Stated as a number as well, because 63 of 72 is what DECISIONS records
        // and a list comparison that both sides got wrong the same way would not
        // say so. *(Corrected 2026-10-08, previously 64 of 72: F1 a denied
        // browser_close, which BrowserAI's own browserai_close replaces, so the
        // denominator held still and this number lost one while Names gained
        // one. Found by the gate at 6694dda8, because the gate on
        // the commit that made the change never finished.)* *(Corrected 2026-10-04 a second time, previously 65 of 72: the
        // maintainer's Q365.1 a denied browser_set_storage_state.)* *(Corrected
        // 2026-10-04, previously 70 of 72: the maintainer
        // dropped the five test-writing helpers, Q365.2 a, so five `allow` rows
        // became `deny` rows, the denominator held still and this number lost
        // five. The second move here that a decision made.)* *(Corrected
        // 2026-09-21, previously 72 of 74, and this is the
        // first time it has gone DOWN: @playwright/mcp 0.0.82 marked
        // browser_webmcp_list and browser_webmcp_call `skillOnly`, so both left
        // the exposed surface while keeping capability `core`. The pair that
        // moved the denominator by two and this number by one on the way in did
        // exactly the same on the way out, because only the `allow` was ever
        // counted here. Nobody reversed the deny: a tool upstream takes off the
        // wire takes its verdict row with it. Corrected 2026-09-17, previously
        // 71 of 73 -- the dated
        // playwright-core override added browser_emulate_media, `core` and so
        // unconditional, judged `allow`, so denominator and numerator moved
        // together. Corrected 2026-09-15 a second time the same day, previously
        // 70 of 71 -- @playwright/mcp 0.0.81 added browser_webmcp_list and
        // browser_webmcp_call, both `core`, and they were judged in OPPOSITE
        // directions: the list `allow`, the call `deny` on liveness. So the
        // denominator moved by two and this number by one. Corrected earlier the
        // same day from 68 of 69 -- 0.0.80 added browser_start_recording and
        // browser_stop_recording and both were judged `allow`; corrected
        // 2026-08-20 before that, previously 58 of 59.)* *(Corrected 2026-10-03,
        // previously 71 of 72: the maintainer removed browser_resume, so the
        // denominator held still and this number lost one. It is the first move
        // here that a decision made and not an upstream release.)*
        await Assert.That(run.ToolNames.Count).IsEqualTo(SessionToolSurface.Names.Count + 63);

        // ⚠️ And every withheld tool is absent from the REAL binary's real
        // answer, named individually. The list comparison above would also catch
        // it, but only as one differing string in a list of 78: this is the
        // assertion that says what happened, and it is the off-the-wire half of
        // the decision. *(A loop since 2026-09-15, previously the single
        // `TheOneDenial` -- browser_webmcp_call is the second denial and the
        // off-the-wire half is exactly what a count would not have caught.
        // Corrected earlier the same day from "among 74" -- the list is the 7
        // authored names plus the advertised upstream ones, which was 75 when
        // that number was written and is 78 now.)* *(Corrected 2026-10-04,
        // previously "in a list of 78": the list is the 8 authored names and the
        // 64 advertised upstream ones, 72, since the five test-writing helpers
        // and browser_set_storage_state were denied.)*
        foreach (var denial in RepositoryVerdicts.TheDenials)
        {
            await Assert.That(run.ToolNames).DoesNotContain(denial.Name);
        }

        // ⚠️ And the ten that arrived on 2026-08-20 are in the REAL binary's
        // real answer, named individually for the same reason. This is the
        // off-the-wire half of the grant: `ModelSurfaceTests` asserts it in
        // process, and a rewrite that dropped them between there and the pipe
        // would pass that and fail this.
        //
        // ⚠️ Except the five of them the maintainer denied on 2026-10-03,
        // Q365.2 a, the test-writing helpers: they are granted to the child and
        // kept out of the list by their `deny` rows, so the loop above already
        // holds them absent and this one holds the other five present.
        foreach (var granted in SessionToolSurface.NewlyGrantedTools
            .Where(tool => !RepositoryVerdicts.Committed.IsWithheldFromTheSurface(tool)))
        {
            await Assert.That(run.ToolNames).Contains(granted);
        }

        await Assert.That(SessionToolSurface.NewlyGrantedTools
            .Count(tool => !RepositoryVerdicts.Committed.IsWithheldFromTheSurface(tool))).IsEqualTo(5);

        // Not vacuous -- the child really does have each of them, so the absence
        // above is BrowserAI's filter and not an upstream that never shipped
        // the tool.
        foreach (var denial in RepositoryVerdicts.TheDenials)
        {
            await Assert.That(await UpstreamSurface.ForAsync(BrowserConfiguration.GrantedCapabilities))
                .Contains(denial.Name);
        }

        // And every one of them gains BrowserAI's `session` parameter, asserted
        // against the list the published binary answers with. Corrected
        // 2026-10-08 (previously "against the REAL child's list and not against
        // the snapshot the build regenerates from it"): the binary answers from
        // that snapshot since that day, and each session's child is held to it
        // byte for byte when it starts. Routing is the one thing this proxy cannot
        // get wrong, and a tool upstream added that slipped through the rewrite
        // would be answerable by a session's child.
        //
        // Corrected 2026-08-18 (previously this asserted every name carried a
        // row in `SessionToolPolicy.Classification`, deny-by-default). That
        // table was part of the (tool, mode) permission matrix, which was never
        // a boundary against the caller -- who chooses the session directory and
        // reads the profile inside it as the same user -- and change detection
        // for a tool upstream adds now lives in the golden `tools-list.json`
        // snapshot, which diffs each tool's inputSchema as well as its name.
        var unrouted = run.ToolList
            .Where(tool => !SessionToolSurface.IsAuthored((string)tool!["name"]!))
            .Where(tool => tool!["inputSchema"]?["properties"]?[SessionToolSurface.SessionParameter] is null)
            .Select(tool => (string)tool!["name"]!)
            .ToList();

        await Assert.That(string.Join(", ", unrouted)).IsEmpty();
    }

    /// <summary>
    /// Every upstream tool gains BrowserAI's two injected parameters, in order,
    /// and loses none of its own.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Two since 2026-08-20 (previously <c>session</c> alone, and the test
    /// was named <c>EveryUpstreamToolGainsTheSessionParameterAndNoneLosesItsOwn</c>).</b>
    /// <c>why</c> rides the same path, and the ORDER is asserted and not
    /// mere presence: both are appended, upstream's own properties keep their
    /// positions, and <c>session</c> comes before <c>why</c> -- a rewrite that
    /// reordered would cost a prompt-cache miss per call with nothing failing.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryUpstreamToolGainsBothInjectedParametersAndNoneLosesItsOwn()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SliceRun.SharedAsync();
        var offenders = new List<string>();

        foreach (var tool in run.ToolList)
        {
            var name = (string)tool!["name"]!;

            if (SessionToolSurface.Names.Contains(name, StringComparer.Ordinal))
            {
                continue;
            }

            var schema = tool["inputSchema"]!.AsObject();
            var properties = schema["properties"]?.AsObject();
            var required = schema["required"]?.AsArray().Select(entry => (string)entry!).ToList() ?? [];

            foreach (var injected in new[] { SessionToolSurface.SessionParameter, SessionToolSurface.WhyParameter })
            {
                if (properties?[injected] is null)
                {
                    offenders.Add($"{name}: no {injected} property");
                }

                if (!required.Contains(injected, StringComparer.Ordinal))
                {
                    offenders.Add($"{name}: {injected} is not required");
                }
            }

            // Appended, never inserted: upstream's own properties keep their
            // order, and the two injected ones are last in that order. A rewrite
            // that reordered would cost a prompt-cache miss per call with
            // nothing failing.
            if (properties is { Count: > 2 })
            {
                var tail = properties.TakeLast(2).Select(property => property.Key).ToList();

                if (string.Join(",", tail) != $"{SessionToolSurface.SessionParameter},{SessionToolSurface.WhyParameter}")
                {
                    offenders.Add($"{name}: the last two properties are {string.Join(",", tail)} rather than session,why");
                }
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();
    }

    [Test]
    public async Task NavigatingToADataUrlReturnsANonErrorResultThatNamesThePage()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SliceRun.SharedAsync();

        // A JSON-RPC error would mean the call never reached the child.
        await Assert.That(run.NavigateEnvelope.ContainsKey("error")).IsFalse();

        // isError is the other half, and it is the one that looks like success:
        // a tool failure travels as a perfectly valid result.
        await Assert.That((bool?)run.NavigateEnvelope["result"]!["isError"] is true).IsFalse();

        // The proof that a page was really loaded and not that a result
        // shaped like one came back.
        await Assert.That(run.NavigateText).Contains("Page URL: data:text/html");
    }

    /// <summary>
    /// A screenshot comes back as a legible file <b>and</b> as the image
    /// upstream would have sent.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>The defect this closed was ours, and 2026-08-26 removed its cause
    /// and not its symptom.</b> Upstream's handler ends
    /// <c>await response.addFileResult(resolvedFile, data); if (!params.filename)
    /// await response.registerImageResult(data, fileType);</c> -- the only
    /// <c>registerImageResult</c> call site in the resolved bundle. BrowserAI
    /// used to rewrite <c>arguments["filename"]</c> on every screenshot, to give
    /// the file a name a human could read a month later, so <b>the guard was
    /// never true and no screenshot ever came back inline</b>; the repair was to
    /// append the block ourselves. Nothing rewrites the argument now, so the
    /// guard is true again on its own and there is no restoration left in the
    /// product -- <b>the block in the answer is upstream's own</b>.
    /// </para>
    /// <para>
    /// <b>Against the real child, off the wire, because a double proves the
    /// wrong thing here.</b> The claim is that the bytes in the answer are the
    /// bytes upstream produced -- a fake child writes whatever a test told it to,
    /// so it can only show that the plumbing moves bytes, not that these are the
    /// right ones. This drives the published NativeAOT binary, a real Chromium
    /// and a real <c>@playwright/mcp</c>, and compares the block against the file
    /// on disk.
    /// </para>
    /// </remarks>
    [Test]
    public async Task AScreenshotComesBackInlineAsWellAsAsAFileWithALegibleName()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SliceRun.SharedAsync();
        var content = run.ScreenshotEnvelope["result"]?["content"]?.AsArray() ?? [];

        await Assert.That(run.ScreenshotEnvelope.ContainsKey("error")).IsFalse();
        await Assert.That((bool?)run.ScreenshotEnvelope["result"]!["isError"] is true).IsFalse();

        // The file half. ⚠️ *Corrected 2026-08-26 (previously "a name derived
        // from the page, not a timestamp, in the folder its generator
        // prefix names", asserting the path contained `output\page\`).* There
        // is no generator folder and no derived name: upstream chooses the name,
        // upstream writes the file, and it lands at the output ROOT because that
        // is upstream's own working directory. What survives from the old claim
        // is the half that was ever a claim about the product -- the path in the
        // answer is the path the file is at.
        await Assert.That(run.ScreenshotFile).EndsWith(".png");
        await Assert.That(Path.GetDirectoryName(run.ScreenshotFile))
            .IsEqualTo(Path.Combine(run.SessionDirectory, SessionLayout.OutputFolderName));
        await Assert.That(run.ScreenshotBytes.Length).IsGreaterThan(0);

        // ⚠️ It is a PNG, checked at the file's own magic number and not at
        // its extension: the whole point is that these bytes are an image a
        // client can render, and an extension is a claim about that and not
        // evidence of it.
        await Assert.That(run.ScreenshotBytes.Take(8))
            .IsEquivalentTo(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A });

        // ⚠️ THE INLINE HALF IS UPSTREAM'S OWN IMAGE SINCE 2026-08-26, AND IT IS
        // THE FILE'S IMAGE AGAIN SINCE 2026-09-15 -- for a different reason than
        // it was before. *Corrected 2026-09-15 (previously "AND IT IS NOT THE
        // FILE'S BYTES ... upstream puts its bytes through
        // `scaleImageToFitMessage` first, which shrinks anything over 1,568 px
        // on a side and re-encodes ... at the 1920x1080 default the file is the
        // full capture and the inline block is scaled DOWN in pixels while being
        // several times LARGER in bytes -- 9,379 on disk against 379,731 inline
        // on 2026-08-26, because a re-encode is not Chromium's own encoder",
        // asserting `Math.Max(inlineWidth, inlineHeight) <= 1568`; and corrected
        // 2026-08-26 before that, previously asserting
        // `inline.SequenceEqual(run.ScreenshotBytes)` because BrowserAI produced
        // the block itself by reading the file back off disk.)*
        //
        // BrowserAI still supplies no `filename`, so the block is still the one
        // upstream sends -- what changed is upstream: `playwright-core`
        // 1.63.0-alpha-2026-08-31 DELETED `scaleImageToFitMessage`, so there is
        // no scaler left anywhere in the path and the block is the capture at
        // its own size.
        //
        // **Measured here, not assumed, because the sameness is now the
        // finding.** The bound below WAS 1,568 and was watched red at exactly
        // this line, receiving 1920 -- which is the viewport, which is the point.
        // What is asserted now is the viewport on both sides: the file is the
        // capture and the block is the same capture, and neither has been
        // touched on the way to the caller.
        var images = content.Where(block => (string?)block?["type"] is "image").ToList();

        await Assert.That(images.Count).IsEqualTo(1);
        await Assert.That((string?)images[0]!["mimeType"]).IsEqualTo("image/png");

        var inline = Convert.FromBase64String((string)images[0]!["data"]!);

        await Assert.That(inline.Take(8))
            .IsEquivalentTo(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A });

        var (inlineWidth, inlineHeight) = PngSize(inline);
        var (fileWidth, fileHeight) = PngSize(run.ScreenshotBytes);

        // The file is the viewport, unscaled: that is what a caller reading the
        // path gets, and it is the number the instructions' cost sentence is
        // about.
        await Assert.That(fileWidth).IsEqualTo(BrowserConfiguration.DefaultViewport.Width);
        await Assert.That(fileHeight).IsEqualTo(BrowserConfiguration.DefaultViewport.Height);

        // ⚠️ THE BLOCK IS THE VIEWPORT, and the dimensions are read from the
        // PNG and not taken from the argument that asked for them. The
        // product constant is the bound -- never a number written here -- so a
        // viewport default that moved would move this assertion with it, which
        // is the property the old literal 1,568 could not have.
        await Assert.That(inlineWidth).IsEqualTo(BrowserConfiguration.DefaultViewport.Width);
        await Assert.That(inlineHeight).IsEqualTo(BrowserConfiguration.DefaultViewport.Height);

        // Not vacuous, and this is the stronger half: the block is not merely
        // the same SIZE as the file, it is the same BYTES. Nothing re-encoded
        // it, which is what "no scaler anywhere in the path" actually means and
        // what a dimension check alone would let a re-encode walk past.
        await Assert.That(inlineWidth).IsEqualTo(fileWidth);
        await Assert.That(inlineHeight).IsEqualTo(fileHeight);
        await Assert.That(inline).IsEquivalentTo(run.ScreenshotBytes);

        // ⚠️ AND NOTHING OF OURS IS IN THE ANSWER. *Corrected 2026-09-17
        // (previously "this asserts the file name and NOT the absolute path,
        // because an absolute path here would mean somebody had started
        // rewriting answers again", asserting `DoesNotContain(SessionDirectory)`).*
        // THE PREMISE WAS THE PART THAT AGED, NOT THE CLAIM. The link is
        // `- [Screenshot of viewport](C:\...\output\page-....png)` since
        // `filePaths: "absolute"` was adopted, so an absolute path in the answer
        // is now UPSTREAM'S OWN and says nothing about whether anybody rewrote
        // anything. *Corrected 2026-08-26 before that (previously "the note that
        // names the file is still there, after the child's own text and before
        // the image", asserting two text blocks and the absolute path in the
        // last of them).*
        //
        // What replaces it keeps the claim and drops the proxy for it: the
        // session directory appears EXACTLY ONCE, inside upstream's own link.
        // A note of ours naming the file would be a second occurrence, which is
        // the shape the deleted note had and the shape a re-added one would
        // have.
        var texts = content.Where(block => (string?)block?["type"] is "text").ToList();

        var answerText = string.Join("\n", texts.Select(block => (string?)block!["text"]));

        await Assert.That(texts.Count).IsGreaterThanOrEqualTo(1);
        await Assert.That(answerText).Contains(run.ScreenshotFile);

        await Assert.That(answerText.Split(run.SessionDirectory, StringSplitOptions.None).Length - 1)
            .IsEqualTo(1)
            .Because($"upstream names the file once, absolutely; a second mention would be a note of ours. The answer was: {answerText}");

        // The cost, reported and not asserted. An inline image is the one
        // thing in an answer that costs the caller tokens and appears in no
        // file, so the number belongs somewhere a reader can find it; a
        // threshold on it would be a policy upstream does not have.
        Report(run, (string)images[0]!["data"]!);
    }

    /// <summary>Prints what the inline image costs, on a passing run.</summary>
    /// <remarks>
    /// A separate non-async method for the reason
    /// <c>ModelSurfaceTests.ReportAsync</c> is one: <c>TextWriter.WriteLine</c> is a
    /// synchronous call and CA1849 refuses it inside an <c>async</c> method,
    /// which is right -- and awaiting a diagnostic write in the middle of an
    /// assertion sequence is the wrong fix.
    /// </remarks>
    /// <summary>A PNG's pixel dimensions, read out of its own IHDR chunk.</summary>
    /// <remarks>
    /// <b>Eight bytes at a fixed offset, and no image library.</b> The IHDR is
    /// the first chunk of every PNG by the format's own rule, so width and
    /// height are big-endian integers at offsets 16 and 20. Decoding the image
    /// to ask its size would mean a second image pipeline in the suite, which is
    /// the thing the scope boundary uses as its own example.
    /// </remarks>
    /// <param name="png">The whole file.</param>
    /// <returns>Width and height in pixels.</returns>
    private static (int Width, int Height) PngSize(byte[] png) =>
        (System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)),
         System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)));

    private static void Report(SliceRun run, string base64) =>
        TestContext.Current?.OutputWriter.WriteLine(
            $"inline screenshot: {run.ScreenshotBytes.Length} bytes on disk, {base64.Length} base64 characters, "
            + $"{PngDimensions(run.ScreenshotBytes)} pixels, file {run.ScreenshotFile}");

    /// <summary>Width × height, out of a PNG's <c>IHDR</c>.</summary>
    /// <remarks>
    /// Thirteen bytes of header and not an image library: the suite has no
    /// decoder and does not need one, and the dimensions are reported and
    /// not asserted.
    /// </remarks>
    private static string PngDimensions(byte[] png) =>
        png.Length < 24
            ? "unknown"
            : $"{System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16, 4))}x{System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20, 4))}";

    [Test]
    public async Task KillingThePublishedBinaryLeavesNoNodeAndNoBrowser()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SliceRun.SharedAsync();

        // A tree that never came up would satisfy "no survivors" vacuously, so
        // the shape of what was contained is asserted first: the binary, its
        // node child, and a real browser with children of its own.
        await Assert.That(run.Processes.Any(process =>
            process.ImagePath?.EndsWith(@"payload\node\node.exe", StringComparison.OrdinalIgnoreCase) is true)).IsTrue();

        await Assert.That(run.ChromiumProcesses(BrowserAiPaths.BrowsersDirectory).Count).IsGreaterThanOrEqualTo(3);

        // The contract. BrowserAI was terminated from outside and ran no code
        // afterwards; the only thing that can have cleaned this up is the kernel
        // closing its last job handle.
        var survivors = string.Join(
            ", ",
            run.Survivors.Select(process => $"{process.ProcessId} {process.ImagePath ?? "<unknown>"}"));

        await Assert.That(survivors).IsEmpty();
    }

}
