// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Sessions;

namespace BrowserAI.Proxy;

/// <summary>Finds a Chromium screenshot that is too large to be right, although it comes back as a success.</summary>
/// <remarks>
/// <para>
/// Past 16,384 px on a side Chromium repeats the image from its start (Chrome for Testing 155.0.8059.12, headless and
/// headed), and nothing in the answer says so. Firefox reports an error of its own past its limit, so it is not checked.
/// A WebP cannot be that large and is not read.
/// </para>
/// <para>
/// Delete this check once a Chromium with <see cref="ChromiumIssue"/> fixed ships.
/// internals/kb/playwright/tools-and-artifacts.md says how to measure it.
/// </para>
/// </remarks>
internal static class ScreenshotLimit
{
    /// <summary>Upstream's screenshot tool, spelled as upstream spells it.</summary>
    public const string ScreenshotTool = "browser_take_screenshot";

    /// <summary>The largest side, in pixels, that Chromium captures right: 16,384 is whole and 16,385 is not.</summary>
    public const int LargestFaithfulSide = 16_384;

    /// <summary>Chromium's own issue for the limit, which the refusal names.</summary>
    public const string ChromiumIssue = "https://issues.chromium.org/issues/41347676";

    /// <summary>Playwright's issue for the same limit, closed as Chromium's.</summary>
    public const string PlaywrightIssue = "https://github.com/microsoft/playwright/issues/32373";

    /// <summary>How much of an image is read for its size. A PNG needs 24 bytes; a JPEG says it after its tables, which can be longer.</summary>
    private const int HeadBytes = 64 * 1024;

    /// <summary>The refusal for a <c>browser_take_screenshot</c> answer of a Chromium session, or <see langword="null"/> when the answer is right.</summary>
    /// <remarks>
    /// Reads the image in the answer, or else the file the answer names, and only inside the session's output folder.
    /// </remarks>
    public static async Task<string?> RefusalAsync(JsonNode? result, string outputDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);

        if (result is not JsonObject answer || answer["content"] is not JsonArray content)
        {
            return null;
        }

        var file = LinkedFile(content, outputDirectory);
        var size = InlineImageSize(content) ?? (file is null ? null : await FileImageSizeAsync(file).ConfigureAwait(false));

        return size is { } measured && (measured.Width > LargestFaithfulSide || measured.Height > LargestFaithfulSide)
            ? SessionErrors.ScreenshotPastChromiumsLimit(measured.Width, measured.Height, file)
            : null;
    }

    /// <summary>The size a PNG or a JPEG says it has, or <see langword="null"/> when the bytes are neither or too few.</summary>
    public static ImageSize? SizeOf(ReadOnlySpan<byte> head)
    {
        // PNG: a signature of eight bytes, then the IHDR chunk, whose data starts with the width and the height
        // as big-endian 32-bit integers.
        if (head.Length >= 24
            && head[..8].SequenceEqual(PngSignature)
            && head.Slice(12, 4).SequenceEqual("IHDR"u8))
        {
            var width = BinaryPrimitives.ReadUInt32BigEndian(head.Slice(16, 4));
            var height = BinaryPrimitives.ReadUInt32BigEndian(head.Slice(20, 4));

            return width > int.MaxValue || height > int.MaxValue ? null : new ImageSize((int)width, (int)height);
        }

        // JPEG: segments, each a marker and a length, up to a start-of-frame marker. Its data holds the
        // precision, then the height and the width as big-endian 16-bit integers.
        if (head.Length >= 4 && head[0] is 0xFF && head[1] is 0xD8)
        {
            var at = 2;

            while (at + 4 <= head.Length)
            {
                if (head[at] is not 0xFF)
                {
                    return null;
                }

                var marker = head[at + 1];

                // Fill bytes between segments.
                if (marker is 0xFF)
                {
                    at++;
                    continue;
                }

                var length = BinaryPrimitives.ReadUInt16BigEndian(head.Slice(at + 2, 2));

                if (IsStartOfFrame(marker))
                {
                    return at + 9 <= head.Length
                        ? new ImageSize(
                            BinaryPrimitives.ReadUInt16BigEndian(head.Slice(at + 7, 2)),
                            BinaryPrimitives.ReadUInt16BigEndian(head.Slice(at + 5, 2)))
                        : null;
                }

                if (length < 2)
                {
                    return null;
                }

                at += 2 + length;
            }
        }

        return null;
    }

    private static ReadOnlySpan<byte> PngSignature => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Whether a JPEG marker is a start of frame: C0 to CF without DHT, JPG and DAC.</summary>
    private static bool IsStartOfFrame(byte marker) =>
        marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC;

    /// <summary>The size of the first image in the answer, read off the start of its base64.</summary>
    private static ImageSize? InlineImageSize(JsonArray content)
    {
        foreach (var block in content)
        {
            if (block is not JsonObject image
                || image["type"] is not JsonValue type
                || type.GetValueKind() is not JsonValueKind.String
                || !string.Equals(type.GetValue<string>(), "image", StringComparison.Ordinal)
                || image["data"] is not JsonValue data
                || data.GetValueKind() is not JsonValueKind.String)
            {
                continue;
            }

            var text = data.GetValue<string>();

            // Base64 makes four characters of three bytes, so this is cut to a whole group of four.
            var characters = Math.Min(text.Length, HeadBytes / 3 * 4) & ~3;
            var head = new byte[characters / 4 * 3];

            return Convert.TryFromBase64Chars(text.AsSpan(0, characters), head, out var written)
                ? SizeOf(head.AsSpan(0, written))
                : null;
        }

        return null;
    }

    /// <summary>The size of an image file, or <see langword="null"/> when it cannot be read.</summary>
    private static async Task<ImageSize?> FileImageSizeAsync(string path)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.Asynchronous);

            var head = new byte[HeadBytes];
            var read = await RandomAccess.ReadAsync(handle, head, 0).ConfigureAwait(false);

            return SizeOf(head.AsSpan(0, read));
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // A file that cannot be read is not judged: the answer goes back as upstream wrote it.
            return null;
        }
    }

    /// <summary>The image file a screenshot answer links to, when it is inside the session's output folder.</summary>
    /// <remarks>
    /// Upstream writes the link as one line, <c>- [Screenshot of full page](C:\...\name.png)</c>, with the path unescaped. So
    /// the path runs to the last closing parenthesis of the line: a folder name can hold one too.
    /// </remarks>
    private static string? LinkedFile(JsonArray content, string outputDirectory)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory)) + Path.DirectorySeparatorChar;

        foreach (var block in content)
        {
            // Through `WireJson`, which gives nothing for text that holds half a character, where a plain read throws.
            if (block is not JsonObject text || WireJson.Text(text["text"]) is not { } said)
            {
                continue;
            }

            foreach (var line in said.Split('\n'))
            {
                var trimmed = line.TrimEnd('\r', ' ');
                var label = trimmed.IndexOf("[Screenshot", StringComparison.Ordinal);
                var opens = label < 0 ? -1 : trimmed.IndexOf("](", label, StringComparison.Ordinal);

                if (opens < 0 || !trimmed.EndsWith(')', StringComparison.Ordinal))
                {
                    continue;
                }

                var target = trimmed[(opens + 2)..^1];

                if (!Path.IsPathFullyQualified(target))
                {
                    continue;
                }

                var full = Path.GetFullPath(target);

                if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                {
                    return full;
                }
            }
        }

        return null;
    }
}

internal readonly record struct ImageSize(int Width, int Height);
