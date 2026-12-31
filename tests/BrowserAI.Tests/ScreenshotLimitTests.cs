// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json.Nodes;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A Chromium screenshot larger than Chromium captures faithfully is refused, and every other
/// screenshot goes back as the browser server wrote it.
/// </summary>
/// <remarks>
/// Chromium 1247 returns a page 16,384 px tall whole. One of 16,385 px comes back with its last row
/// equal to its first, reported as a success.
/// </remarks>
internal sealed class ScreenshotLimitTests
{
    /// <summary>The end chunk of a PNG, which holds no data.</summary>
    private static readonly byte[] PngEnd = [0, 0, 0, 0, (byte)'I', (byte)'E', (byte)'N', (byte)'D', 0xAE, 0x42, 0x60, 0x82];

    /// <summary>
    /// The head of a PNG whose header says it is <paramref name="width"/> by
    /// <paramref name="height"/>: the signature and the IHDR chunk, which is all the size is read from.
    /// </summary>
    public static byte[] PngHead(int width, int height)
    {
        var head = new byte[33];

        new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(head, 0);
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(8, 4), 13);
        "IHDR"u8.CopyTo(head.AsSpan(12, 4));
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(16, 4), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(20, 4), (uint)height);

        // Bit depth 8, colour type 2, and the three methods. The CRC is left zero, because nothing
        // reads it.
        head[24] = 8;
        head[25] = 2;

        return head;
    }

    /// <summary>
    /// The head of a baseline JPEG whose start-of-frame says it is <paramref name="width"/> by
    /// <paramref name="height"/>, behind a JFIF segment and a quantisation table, the order Chromium's
    /// encoder writes them in.
    /// </summary>
    public static byte[] JpegHead(int width, int height)
    {
        var bytes = new List<byte> { 0xFF, 0xD8 };

        // APP0, JFIF, 16 bytes of segment.
        bytes.AddRange([0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00]);

        // DQT, one table of 64 entries.
        bytes.AddRange([0xFF, 0xDB, 0x00, 0x43, 0x00]);
        bytes.AddRange(Enumerable.Repeat((byte)1, 64));

        // SOF0: precision, height, width, three components.
        bytes.AddRange([0xFF, 0xC0, 0x00, 0x11, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 0x03, 0x01, 0x22, 0x00, 0x02, 0x11, 0x01, 0x03, 0x11, 0x01]);

        return [.. bytes];
    }

    /// <summary>
    /// What is wrong with a screenshot that should be a whole PNG, or <see langword="null"/>. Every part of a whole one is
    /// complete, up to its end, and its image can be read down to the last row.
    /// </summary>
    public static async Task<string?> WhatIsWrongWithAsync(byte[] png)
    {
        ArgumentNullException.ThrowIfNull(png);

        if (ScreenshotLimit.SizeOf(png) is null || !png.AsSpan(1, 3).SequenceEqual("PNG"u8))
        {
            return $"its {png.Length} bytes do not start as a PNG that names its size";
        }

        var ended = false;

        for (var at = 8; !ended;)
        {
            // The length, the type and the checksum stand around the data.
            if (png.Length - at < 12)
            {
                return $"it stops at byte {png.Length}, before its end chunk";
            }

            var length = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(at, 4));

            if (length > png.Length - at - 12)
            {
                return $"it stops at byte {png.Length}, inside a chunk of {length} bytes that starts at byte {at}";
            }

            ended = png.AsSpan(at + 4, 4).SequenceEqual("IEND"u8);
            at += (int)length + 12;
        }

        try
        {
            _ = await FirstAndLastRowAsync(png);
            return null;
        }
        catch (Exception cut) when (cut is EndOfStreamException or InvalidDataException)
        {
            return $"its image cannot be read down to the last row: {cut.Message}";
        }
    }

    /// <summary>
    /// The check that the tests of a real Firefox make on a screenshot takes a whole PNG, and none of four that are not:
    /// the signature with nothing behind it, a file cut inside its image, one whose parts are complete and whose image
    /// stops halfway, and one that says it has no rows.
    /// </summary>
    [Test]
    public async Task OnlyAWholePngPassesForAScreenshot()
    {
        var whole = await File.ReadAllBytesAsync(Path.Combine(RepositoryLayout.Root.FullName, "assets", "icon-128.png"));
        var image = whole.AsSpan().IndexOf("IDAT"u8) + 4;
        var length = BinaryPrimitives.ReadInt32BigEndian(whole.AsSpan(image - 8, 4));
        var half = new byte[4];

        BinaryPrimitives.WriteInt32BigEndian(half, length / 2);

        // The checksum of the shortened chunk is any four bytes, because nothing reads it.
        byte[] halfAnImage = [.. whole[..(image - 8)], .. half, .. whole[(image - 4)..(image + (length / 2) + 4)], .. PngEnd];

        await Assert.That(await WhatIsWrongWithAsync(whole)).IsNull();
        await Assert.That(await WhatIsWrongWithAsync(whole[..9])).IsNotNull();
        await Assert.That(await WhatIsWrongWithAsync(whole[..(image + (length / 2))])).IsNotNull();
        await Assert.That(await WhatIsWrongWithAsync(halfAnImage)).IsNotNull().And.Contains("last row");

        // The height is behind the signature, the length and the name of the first chunk, and the width.
        await Assert.That(await WhatIsWrongWithAsync([.. whole[..20], 0, 0, 0, 0, .. whole[24..]])).IsNotNull();
    }

    [Test]
    public async Task TheSizeIsReadOffAPngOrAJpegHeadAndNothingElse()
    {
        await Assert.That(ScreenshotLimit.SizeOf(PngHead(1920, 16385))).IsEqualTo(new ImageSize(1920, 16385));
        await Assert.That(ScreenshotLimit.SizeOf(JpegHead(20000, 2000))).IsEqualTo(new ImageSize(20000, 2000));

        // Too short to carry a size, and bytes that are neither format.
        await Assert.That(ScreenshotLimit.SizeOf(PngHead(1920, 16385).AsSpan(0, 20))).IsNull();
        await Assert.That(ScreenshotLimit.SizeOf(JpegHead(1920, 16385).AsSpan(0, 30))).IsNull();
        await Assert.That(ScreenshotLimit.SizeOf("RIFF\0\0\0\0WEBPVP8 "u8)).IsNull();
        await Assert.That(ScreenshotLimit.SizeOf([])).IsNull();

        // Without a width or a height it is no picture.
        await Assert.That(ScreenshotLimit.SizeOf(PngHead(1920, 0))).IsNull();
        await Assert.That(ScreenshotLimit.SizeOf(PngHead(0, 1080))).IsNull();
        await Assert.That(ScreenshotLimit.SizeOf(JpegHead(1920, 0))).IsNull();
        await Assert.That(ScreenshotLimit.SizeOf(JpegHead(0, 1080))).IsNull();
    }

    /// <summary>A block that is no image, or whose image is no text, is passed over.</summary>
    [Test]
    public async Task ABlockWithAnOddMemberIsNoImage()
    {
        using var scratch = await ScratchDirectory.CreateAsync("screenshot-odd-blocks");

        var tall = $"{{\"type\":\"image\",\"data\":\"{Convert.ToBase64String(PngHead(100, ScreenshotLimit.LargestFaithfulSide + 1))}\"}}";

        foreach (var odd in new[] { """{"type":7,"data":"x"}""", """{"type":null}""", "{}", "7", "null", """{"type":"image"}""", """{"type":"image","data":7}""", """{"type":"image","data":null}""", """{"type":"other","data":"\ud83d"}""" })
        {
            await Assert.That(await refusalOfAsync($"{odd},{tall}")).IsNotNull().Because(odd);
            await Assert.That(await refusalOfAsync(odd)).IsNull().Because(odd);
        }

        // The first image counts, also when its data is no image.
        await Assert.That(await refusalOfAsync("{\"type\":\"image\",\"data\":\"!\"}," + tall)).IsNull();
        await Assert.That(await Json.ReadingAsync(() => refusalOfAsync("""{"type":"image","data":"\ud83d"}"""))).IsEqualTo(nameof(InvalidOperationException));

        Task<string?> refusalOfAsync(string blocks) =>
            ScreenshotLimit.RefusalAsync(JsonNode.Parse("{\"content\":[" + blocks + "]}"), scratch.Path);
    }

    /// <summary>
    /// An inline image past the line, tall or wide, is refused with the bug's link and what to do
    /// instead, and recorded as a refused call. One at the line goes back as the browser server wrote
    /// it.
    /// </summary>
    [Test]
    public async Task AnInlineChromiumScreenshotPastTheLineIsRefusedAndOneAtTheLineIsNot()
    {
        foreach (var (width, height) in new[] { (1920, 16385), (16385, 2000) })
        {
            var (answer, directory) = await ScreenshotAsync(ProvisionedBrowsers.Chromium, InlineAnswer(width, height));

            await Assert.That((bool?)answer["isError"]).IsTrue();
            await Assert.That(ImagesIn(answer)).IsEqualTo(0);
            await Assert.That(TextOf(answer)).IsEqualTo(SessionErrors.ScreenshotPastChromiumsLimit(width, height, file: null));
            await Assert.That(TextOf(answer)).Contains(ScreenshotLimit.ChromiumIssue);

            var row = (await RecordedSession.LogOfAsync(directory)).Single(entry => entry.Tool == ScreenshotLimit.ScreenshotTool);

            await Assert.That(row.Outcome).IsEqualTo(SessionStore.Failed);
            await Assert.That(row.Failure).IsEqualTo(TextOf(answer));
        }

        var (whole, _) = await ScreenshotAsync(ProvisionedBrowsers.Chromium, InlineAnswer(1920, ScreenshotLimit.LargestFaithfulSide));

        await Assert.That((bool?)whole["isError"]).IsNotEqualTo(true);
        await Assert.That(ImagesIn(whole)).IsEqualTo(1);
    }

    /// <summary>
    /// The refusal says what Chromium can do past the line and not what is wrong with this picture:
    /// BrowserAI judges the size alone, and a Chromium that draws without a graphics card gives the
    /// page whole.
    /// </summary>
    [Test]
    public async Task TheRefusalClaimsNoMoreThanTheSizeShows()
    {
        var refusal = SessionErrors.ScreenshotPastChromiumsLimit(1920, 20000, file: null);

        await Assert.That(refusal).Contains("the image can start again from its own top");
        await Assert.That(refusal).DoesNotContain("the image starts again");
        await Assert.That(refusal).DoesNotContain("Chromium captures at most");
    }

    /// <summary>
    /// A screenshot written to a <c>filename</c> is judged by the file its answer names, and the
    /// refusal names that file, which stays where it is.
    /// </summary>
    [Test]
    public async Task AScreenshotWrittenToAFileIsJudgedByTheFileItsAnswerNames()
    {
        // The double answers with a link to the file it writes, so the path has to be known before the
        // rig exists.
        var directory = Path.Combine(await ScratchRoot.PathAsync(), $"tall-file-{Guid.NewGuid():N}");
        var file = Path.Combine(SessionPath.For(directory).FullPath, SessionLayout.OutputFolderName, "tall.png");

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child => child.Tools[ScreenshotLimit.ScreenshotTool] = new FakeToolBehaviour
            {
                WritesArtifactContent = PngHead(1920, 20000),
                // In two pieces, so that the documentation scan, which reads this file as text, does not
                // take the answer's link for one of the tree's own.
                RawResult = TextAnswer("### Result\n- [Screenshot of full page]" + $"({file})"),
            },
            opensDefaultSession: false);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        _ = await InitAsync(rig, directory, ProvisionedBrowsers.Chromium);

        var answer = await CallAsync(rig, ScreenshotLimit.ScreenshotTool, new JsonObject
        {
            [SessionToolSurface.SessionParameter] = directory,
            [SessionToolSurface.WhyParameter] = "the suite taking a screenshot into a file",
            ["fullPage"] = true,
            ["filename"] = "tall.png",
        });

        await Assert.That((bool?)answer["isError"]).IsTrue();
        await Assert.That(TextOf(answer)).IsEqualTo(SessionErrors.ScreenshotPastChromiumsLimit(1920, 20000, file));

        // Nothing in BrowserAI deletes an artifact.
        await Assert.That(File.Exists(file)).IsTrue();
    }

    /// <summary>
    /// A Firefox session's screenshot is never read: Firefox refuses past its own limit with an error,
    /// and below it the image is whole.
    /// </summary>
    [Test]
    public async Task AFirefoxSessionsScreenshotIsNeverRead()
    {
        var (answer, _) = await ScreenshotAsync(ProvisionedBrowsers.Firefox, InlineAnswer(1920, 16385));

        await Assert.That((bool?)answer["isError"]).IsNotEqualTo(true);
        await Assert.That(ImagesIn(answer)).IsEqualTo(1);
    }

    /// <summary>
    /// With a real Chromium, a page 16,385 px tall is refused, inline and into a file, and a page
    /// 16,384 px tall comes back whole.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It also fails once Chromium takes the taller page whole, because the refusal is then no longer needed. A
    /// page that no graphics card draws, as over Remote Desktop, is whole today already, so there it cannot tell.
    /// </para>
    /// <para>
    /// A failure keeps the rig's folder and says where it is. It holds the session's record with the
    /// reason of the close and the browser's exit code, which is what a crash during a large capture is
    /// found with.
    /// </para>
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    public async Task AgainstARealChromiumAPageOnePixelPastTheLineIsRefusedAndOneAtItIsNot()
    {
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, realSessionChildren: true);

        try
        {
            // Disposed before the catch below runs, so that the session has let go of its folder and its
            // record says how it closed.
            await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

            await TakeBothSidesOfTheLineAsync(rig, Path.Combine(sessions.Root, "real-tall"));
        }
        catch (Exception failure)
        {
            throw await KeptOnRed.KeepAsync(sessions.Root, failure, "screenshot-limit");
        }
    }

    /// <summary>
    /// A real browser's screenshot, asked for again while Playwright answers that its own time ran out
    /// (<see cref="AskedAgain"/>), which it does on a busy machine.
    /// </summary>
    private static async Task<JsonObject> ScreenshotAsync(McpTestHarness rig, JsonObject arguments) =>
        (await AskedAgain.WhileUpstreamsTimeRunsOutAsync(
            ScreenshotLimit.ScreenshotTool,
            async () => new JsonObject { ["result"] = (await CallAsync(rig, ScreenshotLimit.ScreenshotTool, arguments.DeepClone().AsObject())).DeepClone() })).Envelope["result"]!.AsObject();

    /// <summary>
    /// Takes the two pages whole, inline and into a file, and checks what each answer must be.
    /// </summary>
    private static async Task TakeBothSidesOfTheLineAsync(McpTestHarness rig, string directory)
    {
        _ = await InitAsync(rig, directory, ProvisionedBrowsers.Chromium);

        foreach (var height in new[] { ScreenshotLimit.LargestFaithfulSide + 1, ScreenshotLimit.LargestFaithfulSide })
        {
            var navigated = await CallAsync(rig, "browser_navigate", new JsonObject
            {
                [SessionToolSurface.SessionParameter] = directory,
                [SessionToolSurface.WhyParameter] = "the suite opening a page of an exact height",
                ["url"] = $"data:text/html,<style>html,body{{margin:0}}</style><div style=\"height:{height}px;background:linear-gradient(rgb(192,32,32) 100px,rgb(48,96,192) 100px)\"></div>",
            });

            await Assert.That((bool?)navigated["isError"]).IsNotEqualTo(true).Because(TextOf(navigated));

            var renderer = TextOf(await CallAsync(rig, "browser_evaluate", new JsonObject
            {
                [SessionToolSurface.SessionParameter] = directory,
                [SessionToolSurface.WhyParameter] = "the suite asking what draws the page",
                ["function"] = "() => { const gl = document.createElement('canvas').getContext('webgl'); const names = gl && gl.getExtension('WEBGL_debug_renderer_info'); return 'drawn by ' + (names ? gl.getParameter(names.UNMASKED_RENDERER_WEBGL) : 'no graphics card'); }",
            }));

            var inline = await ScreenshotAsync(rig, new JsonObject
            {
                [SessionToolSurface.SessionParameter] = directory,
                [SessionToolSurface.WhyParameter] = "the suite taking the page whole, inline",
                ["fullPage"] = true,
            });

            var named = $"page-{height}.png";

            var filed = await ScreenshotAsync(rig, new JsonObject
            {
                [SessionToolSurface.SessionParameter] = directory,
                [SessionToolSurface.WhyParameter] = "the suite taking the page whole, into a file",
                ["fullPage"] = true,
                ["filename"] = named,
            });

            var file = Path.Combine(SessionPath.For(directory).FullPath, SessionLayout.OutputFolderName, named);

            // What the browser server wrote is the page's own height either way. What changes is
            // whether it was handed over.
            var picture = await File.ReadAllBytesAsync(file);

            await Assert.That(ScreenshotLimit.SizeOf(picture)).IsEqualTo(new ImageSize(BrowserConfiguration.DefaultViewport.Width, height));
            await Assert.That(renderer).Contains("drawn by ");

            var (first, last) = await FirstAndLastRowAsync(picture);

            if (height > ScreenshotLimit.LargestFaithfulSide)
            {
                if (!DrawnInSoftware(renderer))
                {
                    await Assert.That(last).IsEqualTo(first).Because($"the page's last row is not its first again, so Chromium takes such a page whole now and ScreenshotLimit can go ({renderer})");
                }

                await Assert.That((bool?)inline["isError"]).IsTrue().Because(TextOf(inline));
                await Assert.That(ImagesIn(inline)).IsEqualTo(0);
                await Assert.That(TextOf(inline)).StartsWith("The screenshot was not returned.");
                await Assert.That(TextOf(inline)).Contains(ScreenshotLimit.ChromiumIssue);

                await Assert.That((bool?)filed["isError"]).IsTrue().Because(TextOf(filed));
                await Assert.That(TextOf(filed)).IsEqualTo(SessionErrors.ScreenshotPastChromiumsLimit(BrowserConfiguration.DefaultViewport.Width, height, file));
            }
            else
            {
                await Assert.That(last).IsNotEqualTo(first);
                await Assert.That((bool?)inline["isError"]).IsNotEqualTo(true).Because(TextOf(inline));
                await Assert.That(ImagesIn(inline)).IsEqualTo(1);
                await Assert.That((bool?)filed["isError"]).IsNotEqualTo(true).Because(TextOf(filed));
            }
        }
    }

    /// <summary>Whether Chromium draws without a graphics card: it then names its own renderer or that of Windows, or has none.</summary>
    private static bool DrawnInSoftware(string renderer) =>
        renderer.Contains("SwiftShader", StringComparison.OrdinalIgnoreCase)
        || renderer.Contains("Basic Render", StringComparison.OrdinalIgnoreCase)
        || renderer.Contains("no graphics card", StringComparison.Ordinal);

    /// <summary>The colour of the first pixel of a PNG's first row and of its last.</summary>
    private static async Task<(string First, string Last)> FirstAndLastRowAsync(byte[] png)
    {
        // Eight bits a channel, with or without transparency, and not interlaced, which is what Chromium writes.
        await Assert.That(png[24] is 8 && png[25] is 2 or 6 && png[28] is 0).IsTrue();

        var size = ScreenshotLimit.SizeOf(png)!.Value;
        var channels = png[25] is 6 ? 4 : 3;

        using var packed = new MemoryStream();

        for (var at = 8; at + 8 <= png.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at, 4));

            if (png.AsSpan(at + 4, 4).SequenceEqual("IDAT"u8))
            {
                await packed.WriteAsync(png.AsMemory(at + 8, length));
            }

            // The length, the type and the checksum stand around the data.
            at += length + 12;
        }

        packed.Position = 0;

        await using var rows = new ZLibStream(packed, CompressionMode.Decompress);

        var above = new byte[size.Width * channels];
        var row = new byte[above.Length];
        var filter = new byte[1];
        var first = string.Empty;

        for (var line = 0; line < size.Height; line++)
        {
            await rows.ReadExactlyAsync(filter);
            await rows.ReadExactlyAsync(row);
            Unfilter(filter[0], row, above, channels);

            if (line is 0)
            {
                first = Convert.ToHexString(row, 0, channels);
            }

            (above, row) = (row, above);
        }

        return (first, Convert.ToHexString(above, 0, channels));
    }

    /// <summary>Turns one row of a PNG back into colours: each byte was written as its difference from its neighbours.</summary>
    private static void Unfilter(byte filter, byte[] row, byte[] above, int channels)
    {
        for (var at = 0; at < row.Length; at++)
        {
            var left = at < channels ? 0 : row[at - channels];
            var corner = at < channels ? 0 : above[at - channels];

            row[at] += (byte)(filter switch
            {
                0 => 0,
                1 => left,
                2 => above[at],
                3 => (left + above[at]) / 2,
                4 => Nearest(left, above[at], corner),
                _ => throw new InvalidDataException($"A PNG has no row filter {filter}."),
            });
        }
    }

    /// <summary>The neighbour that is nearest to left plus above minus corner, the first of them when two are as near.</summary>
    private static int Nearest(int left, int above, int corner)
    {
        var (toLeft, toAbove, toCorner) = (Math.Abs(above - corner), Math.Abs(left - corner), Math.Abs(left + above - corner - corner));

        return toLeft <= toAbove && toLeft <= toCorner ? left : toAbove <= toCorner ? above : corner;
    }

    /// <summary>
    /// Opens a session with the given browser in a rig of its own and takes one full-page screenshot.
    /// Returns the answer and the session's directory.
    /// </summary>
    private static async Task<(JsonObject Answer, string Directory)> ScreenshotAsync(string browser, FakeToolBehaviour behaviour)
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child => child.Tools[ScreenshotLimit.ScreenshotTool] = behaviour,
            opensDefaultSession: false);

        // The rig puts only Chromium in its scratch browsers root, so Firefox is added the same way.
        // The double launches nothing.
        if (BrowserConfiguration.IsFirefox(browser))
        {
            await InstallationMarker.WriteAsync(Path.Combine(sessions.Environment.Paths.BrowsersDirectory, $"firefox-{BrowserAiPaths.FirefoxRevision}"));
        }

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, $"shot-{browser}");

        _ = await InitAsync(rig, directory, browser);

        var answer = await CallAsync(rig, ScreenshotLimit.ScreenshotTool, new JsonObject
        {
            [SessionToolSurface.SessionParameter] = directory,
            [SessionToolSurface.WhyParameter] = "the suite taking a full-page screenshot",
            ["fullPage"] = true,
        });

        return (answer, directory);
    }

    /// <summary>An answer with one inline PNG whose header says the given size.</summary>
    private static FakeToolBehaviour InlineAnswer(int width, int height) => new()
    {
        RawResult = $$"""{"content":[{"type":"text","text":"### Result\n- [Screenshot of full page](page.png)"},{"type":"image","data":"{{Convert.ToBase64String(PngHead(width, height))}}","mimeType":"image/png"}]}""",
    };

    /// <summary>An answer with one text block, as raw JSON.</summary>
    private static string TextAnswer(string text) =>
        new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        }.ToJsonString();

    /// <summary>Opens a session, and throws when that is refused.</summary>
    private static async Task<JsonObject> InitAsync(McpTestHarness rig, string directory, string browser)
    {
        var answer = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session whose screenshots the suite judges",
            ["browser"] = browser,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        if ((bool?)answer["isError"] is true)
        {
            throw new InvalidOperationException($"The arm could not open '{directory}': {TextOf(answer)}");
        }

        return answer;
    }

    private static int ImagesIn(JsonObject result) =>
        (result["content"]?.AsArray() ?? []).Count(block => (string?)block?["type"] is "image");
}
