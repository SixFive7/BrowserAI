// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.RegularExpressions;

namespace BrowserAI.Logging;

/// <summary>
/// Takes secrets out of a session's log line, because the shared log outlives the session by a
/// month and <c>browserai_destroy</c> does not touch it.
/// </summary>
/// <remarks>
/// <para>
/// BrowserAI's own lines carry none. Two kinds pass on somebody else's words: what the browser
/// server writes to its standard error, and an exception's text. Playwright 1.67 writes the whole
/// message of a promise nobody handled, with the full address, every request header as <c>- name:
/// value</c>, and typed text as <c>fill("...")</c>, <c>type("...")</c> or <c>press("...")</c>.
/// </para>
/// <para>
/// So an address keeps its scheme and host, a <c>data:</c> address loses its content, a header
/// loses its value, and typed text goes. A secret in any other shape is not seen.
/// </para>
/// </remarks>
internal static partial class SessionLogText
{
    /// <summary>What stands where something was taken out.</summary>
    public const string LeftOut = "...";

    /// <summary>The text without the paths of addresses, the values of headers and typed text.</summary>
    public static string WithoutSecrets(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var clean = Address().Replace(text, static address =>
            address.Groups["scheme"].Value
            + address.Groups["host"].Value
            + (address.Groups["rest"].Value is { Length: > 1 } ? "/" + LeftOut : address.Groups["rest"].Value));

        clean = DataAddress().Replace(clean, "data:" + LeftOut);
        clean = Header().Replace(clean, "${name}" + LeftOut);

        return TypedText().Replace(clean, "${call}\"" + LeftOut + "\")");
    }

    [GeneratedRegex("""(?<scheme>\b(?:https?|wss?|ftp)://)(?:[^\s/?#@]*@)?(?<host>[^\s/?#@"'<>]*)(?<rest>[/?#][^\s"<>]*)?""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex Address();

    [GeneratedRegex("""\bdata:(?=[a-z]+/|[,;]).*""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DataAddress();

    [GeneratedRegex("""(?<name>\s{2}- [\w-]+: |\b(?:cookie|authorization)["']?\s*[:=]\s*).+""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex Header();

    // Typed text may span lines, so it ends at the quote and bracket that close a line, or at the end
    // of its own line when none does.
    [GeneratedRegex("""(?<call>\b(?:fill|type|press)\()"(?:[\s\S]*?"\)(?=[ \t]*(?:\r?\n|\z))|.*)""", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex TypedText();
}
