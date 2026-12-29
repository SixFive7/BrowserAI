// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Runtime.InteropServices;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// How an update toast's text lies in its banner: how wide a line is, and how many lines a text
/// element takes once the banner wraps it.
/// </summary>
/// <remarks>
/// <para>
/// The width comes from screen crops of real toasts on Windows 11 build 26300 at 3840x2160,
/// measured with GDI's <c>GetTextExtentPoint32W</c> in Segoe UI at 14 px. Every line shown whole is
/// at most <see cref="LinePixels"/> wide, and every text that was cut or moved on is at least 337
/// px wide. <see cref="ShownWhole"/>, <see cref="DidNotFit"/>, <see cref="Wrapped"/> and
/// <see cref="WrappedExactly"/> are lines from those crops, so a test that uses this measures them
/// first. How to check it again is in <c>internals/kb/windows/notifications.md</c>.
/// </para>
/// <para>
/// The banner breaks a line at a space, which goes, and after a slash or a hyphen that a letter
/// follows, which stays at the end of the line. A piece wider than a line is cut where it stops
/// fitting. The banner also breaks inside a path, before a <c>%</c>, which this does not do, so it
/// can count more lines than the banner shows and never fewer.
/// </para>
/// <para>
/// Microsoft's <c>App notification content</c> page gives a title two lines, and the other two text
/// elements four lines between them.
/// </para>
/// </remarks>
internal static partial class BannerText
{
    /// <summary>The widest line the banner showed whole, in pixels of Segoe UI at 14 px.</summary>
    public const int LinePixels = 330;

    /// <summary>The lines a toast's title may take.</summary>
    public const int TitleLines = 2;

    /// <summary>The lines a toast's second and third text elements may take between them.</summary>
    public const int DescriptionLines = 4;

    private const int FontPixels = 14;
    private const int NormalWeight = 400;
    private const uint DefaultCharacterSet = 1;

    /// <summary>Lines the banner showed whole, each one line of a crop.</summary>
    public static IReadOnlyList<string> ShownWhole { get; } =
    [
        "In use by 3 agents, 2 hidden browsers and 1 visible wi",
        "It installs by itself once BrowserAI has been idle.",
        "After the update: 1 Claude Code terminal needs /mcp,",
        "What happened is in Velopack's log, %LocalAppData",
        @"BrowserAI's log in %LocalAppData%\BrowserAI\logs.",
        "After the update: 99 Claude Code terminals need /",
        "mcp, BrowserAI, Reconnect; 99 Codex conversations",
        "After the update: 1 Codex conversation needs a new",
        "one; new conversation in RegisterAI, \"Summarise the",
        "BrowserAI 1.1.1-alpha.0.323, older than 1.1.1-",
        "99 agents, 99 hidden browsers, 99 windows",
        "from the latest release and run it; your sessions and",
    ];

    /// <summary>
    /// Texts the banner did not fit on one line: it cut the first inside its last character, and
    /// moved the last piece of each of the others to the next line.
    /// </summary>
    public static IReadOnlyList<string> DidNotFit { get; } =
    [
        "In use by 3 agents, 2 hidden browsers and 1 visible win",
        "After the update: 1 Claude Code terminal needs /mcp, BrowserAI,",
        @"%\velopack\velopack_BrowserAI.log, and in BrowserAI's",
        "After the update: 99 Claude Code terminals need /mcp,",
        "mcp, BrowserAI, Reconnect; 99 Codex conversations need",
        "After the update: 1 Codex conversation needs a new one;",
        "one; new conversation in RegisterAI, \"Summarise the open",
        "BrowserAI 1.1.1-alpha.0.323, older than 1.1.1-alpha.0.325,",
    ];

    /// <summary>Two text elements with the number of lines each took on screen.</summary>
    public static IReadOnlyList<(string Text, int Lines)> Wrapped { get; } =
    [
        ("After the update: 1 Claude Code terminal needs /mcp, BrowserAI, Reconnect.", 2),
        (@"What happened is in Velopack's log, %LocalAppData%\velopack\velopack_BrowserAI.log, and in BrowserAI's log in %LocalAppData%\BrowserAI\logs.", 3),
    ];

    /// <summary>
    /// Text elements with the lines the banner gave each. The wrapping here must give the same
    /// lines.
    /// </summary>
    public static IReadOnlyList<(string Text, string[] Lines)> WrappedExactly { get; } =
    [
        (
            "After the update: 99 Claude Code terminals need /mcp, BrowserAI, Reconnect; 99 Codex conversations need a new one; 99 clients may need a reconnect.",
            ["After the update: 99 Claude Code terminals need /", "mcp, BrowserAI, Reconnect; 99 Codex conversations", "need a new one; 99 clients may need a reconnect."]
        ),
        (
            "After the update: 1 Codex conversation needs a new one; new conversation in RegisterAI, \"Summarise the open issues\" and 97 more may need a reconnect.",
            ["After the update: 1 Codex conversation needs a new", "one; new conversation in RegisterAI, \"Summarise the", "open issues\" and 97 more may need a reconnect."]
        ),
        (
            "BrowserAI 1.1.1-alpha.0.323, older than 1.1.1-alpha.0.325, is ready to install",
            ["BrowserAI 1.1.1-alpha.0.323, older than 1.1.1-", "alpha.0.325, is ready to install"]
        ),
        (
            @"Velopack's log is in %LocalAppData%\velopack, and BrowserAI's in %LocalAppData%\BrowserAI\logs.",
            [@"Velopack's log is in %LocalAppData%\velopack, and", @"BrowserAI's in %LocalAppData%\BrowserAI\logs."]
        ),
        (
            "Part of this install does not match the rest, so no browser session can open. Download BrowserAI.exe from the latest release and run it; your sessions and their files are kept.",
            ["Part of this install does not match the rest, so no", "browser session can open. Download BrowserAI.exe", "from the latest release and run it; your sessions and", "their files are kept."]
        ),
    ];

    /// <summary>How wide a text is on one line, in pixels.</summary>
    public static int Width(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return Measured(width => width(text));
    }

    /// <summary>The lines a text element wraps into at <see cref="LinePixels"/>.</summary>
    public static IReadOnlyList<string> Lines(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return [.. Measured(width => Wrap(text, width)).Select(line => text[line.Start..line.End])];
    }

    /// <summary>
    /// Every one of the given pieces that a line ends inside, once for each place where that
    /// happens, in the order given.
    /// </summary>
    /// <param name="text">The text element's text.</param>
    /// <param name="pieces">What must not be split: a command, a version, a quoted name.</param>
    public static IReadOnlyList<string> SplitInside(string text, IEnumerable<string> pieces)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(pieces);

        var starts = Measured(width => Wrap(text, width)).Skip(1).Select(line => line.Start).ToList();
        var split = new List<string>();

        foreach (var piece in pieces.Where(piece => piece.Length > 0))
        {
            for (var at = text.IndexOf(piece, StringComparison.Ordinal); at >= 0; at = text.IndexOf(piece, at + piece.Length, StringComparison.Ordinal))
            {
                if (starts.Exists(start => start > at && start < at + piece.Length))
                {
                    split.Add(piece);
                }
            }
        }

        return split;
    }

    /// <summary>
    /// Breaks a text into lines no wider than <see cref="LinePixels"/>, where the banner breaks
    /// them. A line is given as where it starts and ends in the text.
    /// </summary>
    private static List<(int Start, int End)> Wrap(string text, Func<string, int> width)
    {
        var lines = new List<(int Start, int End)>();
        (int Start, int End)? line = null;

        foreach (var (start, end) in Pieces(text))
        {
            if (line is not { } current)
            {
                line = (start, end);
            }
            else if (width(text[current.Start..end]) <= LinePixels)
            {
                line = (current.Start, end);
            }
            else
            {
                lines.Add(current);
                line = (start, end);
            }

            while (line is { } wide && width(text[wide.Start..wide.End]) > LinePixels)
            {
                var fits = 1;

                while (wide.Start + fits < wide.End && width(text[wide.Start..(wide.Start + fits + 1)]) <= LinePixels)
                {
                    fits++;
                }

                lines.Add((wide.Start, wide.Start + fits));
                line = (wide.Start + fits, wide.End);
            }
        }

        if (line is { } last && last.End > last.Start)
        {
            lines.Add(last);
        }

        return lines;
    }

    /// <summary>
    /// The pieces a line is built of: what lies between two places where the banner may break. A
    /// space is dropped, and a slash or a hyphen stays at the end of its piece.
    /// </summary>
    private static IEnumerable<(int Start, int End)> Pieces(string text)
    {
        var start = 0;

        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] is ' ')
            {
                yield return (start, index);
                start = index + 1;
            }
            else if (text[index] is '/' or '-' && index + 1 < text.Length && char.IsLetter(text[index + 1]))
            {
                yield return (start, index + 1);
                start = index + 1;
            }
        }

        yield return (start, text.Length);
    }

    private static readonly Lock Gate = new();

    /// <summary>Measures with Segoe UI at 14 px selected into a memory device context.</summary>
    /// <remarks>
    /// One at a time, under <see cref="Gate"/>: a width read on one thread is sometimes wrong while
    /// another thread creates and selects a font of its own. Why GDI does this is not known.
    /// </remarks>
    private static T Measured<T>(Func<Func<string, int>, T> measure)
    {
        lock (Gate)
        {
            return MeasuredAlone(measure);
        }
    }

    private static T MeasuredAlone<T>(Func<Func<string, int>, T> measure)
    {
        var context = CreateCompatibleDC(nint.Zero);

        if (context == nint.Zero)
        {
            throw new Win32Exception("CreateCompatibleDC returned no device context.");
        }

        try
        {
            var font = CreateFontW(-FontPixels, 0, 0, 0, NormalWeight, 0, 0, 0, DefaultCharacterSet, 0, 0, 0, 0, "Segoe UI");

            if (font == nint.Zero)
            {
                throw new Win32Exception("CreateFontW returned no font for Segoe UI.");
            }

            var previous = SelectObject(context, font);

            try
            {
                return measure(text => WidthIn(context, text));
            }
            finally
            {
                _ = SelectObject(context, previous);
                _ = DeleteObject(font);
            }
        }
        finally
        {
            _ = DeleteDC(context);
        }
    }

    private static int WidthIn(nint context, string text) =>
        text.Length is 0
            ? 0
            : GetTextExtentPoint32W(context, text, text.Length, out var size)
                ? size.Width
                : throw new Win32Exception($"GetTextExtentPoint32W could not measure '{text}'.");

    [StructLayout(LayoutKind.Sequential)]
    private struct TextSize
    {
        public int Width;
        public int Height;
    }

    // System32 only, on every P/Invoke in this repository (CA5392).
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleDC(nint context);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(nint context);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("gdi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateFontW(
        int height,
        int width,
        int escapement,
        int orientation,
        int weight,
        uint italic,
        uint underline,
        uint strikeOut,
        uint characterSet,
        uint outputPrecision,
        uint clipPrecision,
        uint quality,
        uint pitchAndFamily,
        string faceName);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("gdi32.dll")]
    private static partial nint SelectObject(nint context, nint graphicsObject);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint graphicsObject);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("gdi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTextExtentPoint32W(nint context, string text, int count, out TextSize size);
}
