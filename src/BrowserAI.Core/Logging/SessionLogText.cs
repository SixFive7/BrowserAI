// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.RegularExpressions;

namespace BrowserAI.Logging;

/// <summary>
/// Takes out of a session's log line what the session's own record does not keep either.
/// </summary>
/// <remarks>
/// <para>
/// <b>The maintainer's 256 a brought a session's lines into the shared log</b>, which outlives
/// the session by a month and which <c>browserai_destroy</c> does not touch. The session's own
/// record holds each call's name and the <c>why</c> its caller gave, and never an argument or
/// an answer, so no address and nothing a page was told is in it.
/// </para>
/// <para>
/// <b>No line of BrowserAI's own carries one. Two that pass on somebody else's words can</b>:
/// a line the browser server wrote to its standard error, and an exception's text. Read in
/// <c>playwright-core</c> 1.67.0-alpha-2026-12-17 on 2026-12-28: a healthy start writes nothing
/// that is secret, and a promise nobody handled is written there with its whole message, which
/// for a page's or a request's failure holds the address in full, every header of the request
/// and of its answer as <c>- name: value</c>, and what was typed as <c>fill("...")</c>,
/// <c>type("...")</c> or <c>press("...")</c>.
/// </para>
/// <para>
/// So an address keeps its scheme and host and loses the rest, a <c>data:</c> address loses its
/// content, a header of such a list loses its value, as a cookie or an authorization does
/// anywhere, and typed text goes.
/// ⚠️ <b>What this cannot see</b> is a secret in any other shape, such as one that code an agent
/// ran in the browser server printed itself.
/// </para>
/// </remarks>
internal static partial class SessionLogText
{
    /// <summary>What stands where something was taken out.</summary>
    public const string LeftOut = "...";

    /// <summary>The text without addresses' paths, sign-in headers and typed text.</summary>
    /// <param name="text">A message or an exception's text.</param>
    /// <returns>The text to write.</returns>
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

    // Typed text may itself span lines, so it ends at the quote and bracket that close a line,
    // and where none does, at the end of its own.
    [GeneratedRegex("""(?<call>\b(?:fill|type|press)\()"(?:[\s\S]*?"\)(?=[ \t]*(?:\r?\n|\z))|.*)""", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex TypedText();
}
