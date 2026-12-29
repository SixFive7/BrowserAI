// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers.Binary;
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
    /// A failure keeps the rig's folder and says where it is. It holds the session's record with the
    /// reason of the close and the browser's exit code, which is what a crash during a large capture is
    /// found with.
    /// </remarks>
    [Test]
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
                ["url"] = $"data:text/html,<style>html,body{{margin:0}}</style><div style=\"height:{height}px;background:rgb(48,96,192)\"></div>",
            });

            await Assert.That((bool?)navigated["isError"]).IsNotEqualTo(true).Because(TextOf(navigated));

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
            await Assert.That(ScreenshotLimit.SizeOf(await File.ReadAllBytesAsync(file))).IsEqualTo(new ImageSize(BrowserConfiguration.DefaultViewport.Width, height));

            if (height > ScreenshotLimit.LargestFaithfulSide)
            {
                await Assert.That((bool?)inline["isError"]).IsTrue().Because(TextOf(inline));
                await Assert.That(ImagesIn(inline)).IsEqualTo(0);
                await Assert.That(TextOf(inline)).StartsWith("The screenshot was not returned.");
                await Assert.That(TextOf(inline)).Contains(ScreenshotLimit.ChromiumIssue);

                await Assert.That((bool?)filed["isError"]).IsTrue().Because(TextOf(filed));
                await Assert.That(TextOf(filed)).IsEqualTo(SessionErrors.ScreenshotPastChromiumsLimit(BrowserConfiguration.DefaultViewport.Width, height, file));
            }
            else
            {
                await Assert.That((bool?)inline["isError"]).IsNotEqualTo(true).Because(TextOf(inline));
                await Assert.That(ImagesIn(inline)).IsEqualTo(1);
                await Assert.That((bool?)filed["isError"]).IsNotEqualTo(true).Because(TextOf(filed));
            }
        }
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

    private static async Task<JsonObject> CallAsync(McpTestHarness rig, string tool, JsonObject arguments) =>
        await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        });

    private static int ImagesIn(JsonObject result) =>
        (result["content"]?.AsArray() ?? []).Count(block => (string?)block?["type"] is "image");

    private static string TextOf(JsonObject result) =>
        string.Concat((result["content"]?.AsArray() ?? [])
            .Select(block => (string?)block?["text"] ?? string.Empty));
}
