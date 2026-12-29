// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.Globalization;
using System.Text;

namespace BrowserAI.Sessions;

/// <summary>Cleans free text that one model writes and another model reads.</summary>
/// <remarks>
/// <para>
/// A purpose, a <c>why</c> and even a tool name come from a caller and are later put into another model's
/// context. They must not carry the characters that a terminal, a renderer or a prompt acts on: a line break
/// in a recorded tool name, for example, puts a forged line into the log.
/// </para>
/// <para>
/// The text is read by code point and not by <see cref="char"/>. Either half of a surrogate pair has the
/// category Surrogate and never Format, so a loop over <see cref="char"/> lets the invisible tag characters
/// around U+E0000 through, which can hide a whole message.
/// </para>
/// </remarks>
internal static class RecordText
{
    /// <summary>U+2028, a line break that <see cref="char.IsControl(char)"/> does not see.</summary>
    private const char LineSeparator = '\u2028';

    /// <summary>U+2029, a paragraph break that <see cref="char.IsControl(char)"/> does not see.</summary>
    private const char ParagraphSeparator = '\u2029';

    /// <summary>Cleans free text for the record.</summary>
    /// <remarks>
    /// <c>\n</c> stays and <c>\r</c> goes. Every other control character and both separators become a space. An
    /// invisible format character, such as U+200B or U+202E, is dropped, because a space there would be one
    /// nobody typed. So is half a surrogate pair. The text is decoded by hand, because <c>EnumerateRunes</c> gives
    /// U+FFFD for half a pair and for a U+FFFD that somebody typed.
    /// </remarks>
    public static string Sanitise(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var cleaned = new StringBuilder(text.Length);
        var remaining = text.AsSpan();

        // Outside the loop: a stackalloc inside one is not released until the method returns.
        Span<char> encoded = stackalloc char[2];

        while (!remaining.IsEmpty)
        {
            var status = Rune.DecodeFromUtf16(remaining, out var rune, out var consumed);

            remaining = remaining[consumed..];

            // Half a surrogate pair, such as a cut UTF-16 text ends with.
            if (status is not OperationStatus.Done)
            {
                continue;
            }

            switch (rune.Value)
            {
                case '\n':
                    _ = cleaned.Append('\n');
                    break;

                case '\r':
                    break;

                case LineSeparator or ParagraphSeparator:
                    _ = cleaned.Append(' ');
                    break;

                default:
                    if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Format)
                    {
                        break;
                    }

                    if (Rune.IsControl(rune))
                    {
                        _ = cleaned.Append(' ');
                        break;
                    }

                    _ = cleaned.Append(encoded[..rune.EncodeToUtf16(encoded)]);
                    break;
            }
        }

        return cleaned.ToString().Trim();
    }

    /// <summary>The same on one line, for a text that stands inside a line of BrowserAI's own.</summary>
    /// <remarks>
    /// A record is an ordinary file, and whoever made it can have put any text into it. A line break would let the rest of
    /// that text pass for BrowserAI's own words.
    /// </remarks>
    public static string OneLine(string text) => Sanitise(text).Replace('\n', ' ');

    /// <summary>The same text with every character a renderer acts on shown as its code point, for quoting in a refusal.</summary>
    /// <remarks>
    /// A refusal quotes the caller's own text straight into a model's context. Nothing is dropped, so that the
    /// caller sees which character was the problem. <c>\n</c> is shown as well, or a path with a line break in
    /// it could read as lines of the server's own.
    /// </remarks>
    public static string Escape(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var shown = new StringBuilder(text.Length);
        var remaining = text.AsSpan();

        Span<char> encoded = stackalloc char[2];

        while (!remaining.IsEmpty)
        {
            var status = Rune.DecodeFromUtf16(remaining, out var rune, out var consumed);

            // Half a surrogate pair is shown too: it is what a caller sees when something cut its text.
            if (status is not OperationStatus.Done)
            {
                _ = shown.Append(CultureInfo.InvariantCulture, $"<U+{(int)remaining[0]:X4}>");
                remaining = remaining[consumed..];
                continue;
            }

            remaining = remaining[consumed..];

            if (Rune.IsControl(rune)
                || Rune.GetUnicodeCategory(rune)
                    is UnicodeCategory.Format
                    or UnicodeCategory.LineSeparator
                    or UnicodeCategory.ParagraphSeparator)
            {
                // The spelling CanonicalPath uses, in brackets so that it does not read as a part of the name.
                _ = shown.Append(CultureInfo.InvariantCulture, $"<U+{rune.Value:X4}>");
                continue;
            }

            _ = shown.Append(encoded[..rune.EncodeToUtf16(encoded)]);
        }

        return shown.ToString();
    }
}
