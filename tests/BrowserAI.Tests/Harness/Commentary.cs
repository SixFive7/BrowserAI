// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;

namespace BrowserAI.Tests.Harness;

/// <summary>The comments of a file and its string literals, found by one lexer.</summary>
/// <remarks>
/// <para>
/// A pattern does not do. A URL in a string literal holds <c>//</c>, and one wrong quote character
/// shifts every quotation after it. Each language's literals are skipped by their own escape rules,
/// and a file without code, such as Markdown, is prose and comes back whole.
/// </para>
/// <para>
/// <see cref="Of"/> gives what a maintainer reads, and <see cref="LiteralsOf"/> what a user, a
/// model and a compiler read, so a rule about wording needs both.
/// </para>
/// </remarks>
internal static class Commentary
{
    /// <summary>
    /// The comments of a file, or its whole text when it is prose. <paramref name="suffix"/> is the
    /// extension in lower case, with its dot.
    /// </summary>
    public static string Of(string text, string suffix)
    {
        ArgumentNullException.ThrowIfNull(text);

        var found = new StringBuilder();

        foreach (var (start, end) in SpansOf(text, suffix))
        {
            _ = found.Append(text[start..end]).Append('\n');
        }

        return found.ToString();
    }

    /// <summary>
    /// Where the comments are, as half-open ranges into the text, for a reader that has to know
    /// whether one character is inside a comment.
    /// </summary>
    public static List<(int Start, int End)> SpansOf(string text, string suffix)
    {
        ArgumentNullException.ThrowIfNull(text);

        return suffix switch
        {
            ".cs" or ".js" or ".mjs" or ".cjs" or ".css" => CStyle(text),
            ".ps1" or ".psm1" => Shell(text, powershell: true),
            ".sh" => Shell(text, powershell: false),
            ".csproj" or ".props" or ".targets" or ".slnx" or ".xml" or ".manifest" => Xml(text),
            _ => [(0, text.Length)],
        };
    }

    /// <summary>Whether the character at <paramref name="index"/> is inside a comment.</summary>
    public static bool IsCommentary(string text, string suffix, int index) =>
        SpansOf(text, suffix).Any(span => index >= span.Start && index < span.End);

    /// <summary>Every <c>//</c> and <c>/* */</c> comment, skipping every literal.</summary>
    private static List<(int Start, int End)> CStyle(string text)
    {
        var found = new List<(int Start, int End)>();

        for (var i = 0; i < text.Length;)
        {
            var c = text[i];

            if (c is '"' && text.AsSpan(i).StartsWith("\"\"\""))
            {
                var fence = 0;
                while (i + fence < text.Length && text[i + fence] is '"')
                {
                    fence++;
                }

                var close = text.IndexOf(new string('"', fence), i + fence, StringComparison.Ordinal);
                i = close < 0 ? text.Length : close + fence;
                continue;
            }

            if (c is '@' && i + 1 < text.Length && text[i + 1] is '"')
            {
                i += 2;
                while (i < text.Length)
                {
                    if (text[i] is not '"')
                    {
                        i++;
                        continue;
                    }

                    if (i + 1 < text.Length && text[i + 1] is '"')
                    {
                        i += 2;
                        continue;
                    }

                    i++;
                    break;
                }

                continue;
            }

            if (c is '"' or '\'')
            {
                var quote = c;
                i++;
                while (i < text.Length && text[i] != quote)
                {
                    i += text[i] is '\\' ? 2 : 1;
                }

                i++;
                continue;
            }

            if (c is '/' && i + 1 < text.Length && text[i + 1] is '/')
            {
                var end = text.IndexOf('\n', i, StringComparison.Ordinal);
                end = end < 0 ? text.Length : end;
                found.Add((i, end));
                i = end;
                continue;
            }

            if (c is '/' && i + 1 < text.Length && text[i + 1] is '*')
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                end = end < 0 ? text.Length : end + 2;
                found.Add((i, end));
                i = end;
                continue;
            }

            i++;
        }

        return found;
    }

    /// <summary>Every <c>#</c> comment, and PowerShell's block form.</summary>
    private static List<(int Start, int End)> Shell(string text, bool powershell)
    {
        var found = new List<(int Start, int End)>();

        for (var i = 0; i < text.Length;)
        {
            var c = text[i];

            if (powershell && c is '<' && text.AsSpan(i).StartsWith("<#"))
            {
                var end = text.IndexOf("#>", i + 2, StringComparison.Ordinal);
                end = end < 0 ? text.Length : end + 2;
                found.Add((i, end));
                i = end;
                continue;
            }

            if (c is '"' or '\'')
            {
                var quote = c;
                i++;
                while (i < text.Length && text[i] != quote)
                {
                    i += (powershell ? text[i] is '`' : text[i] is '\\') ? 2 : 1;
                }

                i++;
                continue;
            }

            if (c is '#')
            {
                var end = text.IndexOf('\n', i, StringComparison.Ordinal);
                end = end < 0 ? text.Length : end;
                found.Add((i, end));
                i = end;
                continue;
            }

            i++;
        }

        return found;
    }

    private static List<(int Start, int End)> Xml(string text)
    {
        var found = new List<(int Start, int End)>();

        for (var i = 0; ;)
        {
            var start = text.IndexOf("<!--", i, StringComparison.Ordinal);

            if (start < 0)
            {
                return found;
            }

            var end = text.IndexOf("-->", start + 4, StringComparison.Ordinal);
            end = end < 0 ? text.Length : end + 3;
            found.Add((start, end));
            i = end;
        }
    }

    /// <summary>
    /// The string literals of a file, or its whole text when it is prose: what the file says at run
    /// time.
    /// </summary>
    /// <remarks>
    /// A character literal is left out, because it holds no sentence. For a project file these are
    /// the attribute values and the element bodies, which is where an
    /// <c>&lt;Error Text="..." /&gt;</c> stands.
    /// </remarks>
    public static IReadOnlyList<string> LiteralsOf(string text, string suffix)
    {
        ArgumentNullException.ThrowIfNull(text);

        return suffix switch
        {
            ".cs" => CStyleLiterals(text, script: false),
            ".js" or ".mjs" or ".cjs" => CStyleLiterals(text, script: true),
            ".ps1" or ".psm1" => ShellLiterals(text, powershell: true),
            ".sh" => ShellLiterals(text, powershell: false),
            ".csproj" or ".props" or ".targets" or ".slnx" or ".xml" or ".manifest" => XmlText(text),
            _ => [text],
        };
    }

    /// <summary>Every string literal without its delimiters, skipping every comment.</summary>
    /// <remarks>
    /// In JavaScript (<paramref name="script"/>) a single-quoted run and a backtick template are
    /// strings as well. In C# they are stepped over. A mistake here fails nothing: the reader
    /// returns less than the file says.
    /// </remarks>
    private static List<string> CStyleLiterals(string text, bool script)
    {
        var found = new List<string>();

        for (var i = 0; i < text.Length;)
        {
            var c = text[i];

            if (c is '"' && text.AsSpan(i).StartsWith("\"\"\""))
            {
                var fence = 0;
                while (i + fence < text.Length && text[i + fence] is '"')
                {
                    fence++;
                }

                var close = text.IndexOf(new string('"', fence), i + fence, StringComparison.Ordinal);

                if (close < 0)
                {
                    break;
                }

                found.Add(text[(i + fence)..close]);
                i = close + fence;
                continue;
            }

            if (c is '@' && i + 1 < text.Length && text[i + 1] is '"')
            {
                var j = i + 2;
                while (j < text.Length)
                {
                    if (text[j] is not '"')
                    {
                        j++;
                        continue;
                    }

                    if (j + 1 < text.Length && text[j + 1] is '"')
                    {
                        j += 2;
                        continue;
                    }

                    break;
                }

                found.Add(text[(i + 2)..Math.Min(j, text.Length)]);
                i = j + 1;
                continue;
            }

            if (c is '"')
            {
                var j = i + 1;
                while (j < text.Length && text[j] is not '"')
                {
                    j += text[j] is '\\' ? 2 : 1;
                }

                found.Add(text[(i + 1)..Math.Min(j, text.Length)]);
                i = j + 1;
                continue;
            }

            if (c is '\'' or '`')
            {
                var quote = c;
                var j = i + 1;
                while (j < text.Length && text[j] != quote)
                {
                    j += text[j] is '\\' ? 2 : 1;
                }

                if (script)
                {
                    found.Add(text[(i + 1)..Math.Min(j, text.Length)]);
                }

                i = j + 1;
                continue;
            }

            if (c is '/' && i + 1 < text.Length && text[i + 1] is '/')
            {
                var end = text.IndexOf('\n', i, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end;
                continue;
            }

            if (c is '/' && i + 1 < text.Length && text[i + 1] is '*')
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + 2;
                continue;
            }

            i++;
        }

        return found;
    }

    /// <summary>
    /// Every quoted string and here-string without its delimiters, skipping every comment.
    /// </summary>
    private static List<string> ShellLiterals(string text, bool powershell)
    {
        var found = new List<string>();

        for (var i = 0; i < text.Length;)
        {
            var c = text[i];

            if (powershell && c is '<' && text.AsSpan(i).StartsWith("<#"))
            {
                var end = text.IndexOf("#>", i + 2, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + 2;
                continue;
            }

            if (powershell && c is '@' && i + 1 < text.Length && text[i + 1] is '"' or '\'')
            {
                var close = text[i + 1] is '\'' ? "'@" : "\"@";
                var end = text.IndexOf(close, i + 2, StringComparison.Ordinal);
                found.Add(text[(i + 2)..(end < 0 ? text.Length : end)]);
                i = end < 0 ? text.Length : end + 2;
                continue;
            }

            if (c is '"' or '\'')
            {
                var quote = c;
                var j = i + 1;
                while (j < text.Length && text[j] != quote)
                {
                    j += (powershell ? text[j] is '`' : text[j] is '\\') ? 2 : 1;
                }

                found.Add(text[(i + 1)..Math.Min(j, text.Length)]);
                i = j + 1;
                continue;
            }

            if (c is '#')
            {
                var end = text.IndexOf('\n', i, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end;
                continue;
            }

            i++;
        }

        return found;
    }

    /// <summary>Every attribute value and element body outside a comment.</summary>
    private static List<string> XmlText(string text)
    {
        var without = new StringBuilder();

        for (var i = 0; i < text.Length;)
        {
            var start = text.IndexOf("<!--", i, StringComparison.Ordinal);

            if (start < 0)
            {
                _ = without.Append(text[i..]);
                break;
            }

            _ = without.Append(text[i..start]);
            var end = text.IndexOf("-->", start + 4, StringComparison.Ordinal);
            i = end < 0 ? text.Length : end + 3;
        }

        var body = without.ToString();
        var found = new List<string>();

        for (var i = body.IndexOf('"', 0, StringComparison.Ordinal); i >= 0; i = body.IndexOf('"', i + 1, StringComparison.Ordinal))
        {
            var close = body.IndexOf('"', i + 1, StringComparison.Ordinal);

            if (close < 0)
            {
                break;
            }

            found.Add(body[(i + 1)..close]);
            i = close;
        }

        foreach (var between in body.Split('>'))
        {
            var at = between.IndexOf('<', StringComparison.Ordinal);
            var inner = at < 0 ? between : between[..at];

            if (inner.Trim().Length > 0)
            {
                found.Add(inner);
            }
        }

        return found;
    }
}
