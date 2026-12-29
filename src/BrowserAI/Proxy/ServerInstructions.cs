// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.Sessions;

namespace BrowserAI.Proxy;

/// <summary>The only text of BrowserAI that reaches a model before its first call.</summary>
/// <remarks>
/// <para>
/// An app may load the tools' descriptions later, so what a model needs for its first call stands here in full: that there
/// are sessions, and how to start one. Only rules that go for more than one tool belong here. Advice on one upstream tool
/// is a note in <c>tool-verdicts.json</c>, and the rest is in the descriptions of BrowserAI's own tools.
/// </para>
/// <para>
/// The line on a missing browser is here because models know <c>npx playwright install</c> from elsewhere. That installs a
/// browser BrowserAI never uses.
/// </para>
/// </remarks>
internal static class ServerInstructions
{
    /// <summary>What the client cuts this text at, without a word.</summary>
    public const int MaximumCharacters = ClientTruncationBudget.Characters;

    /// <summary>The instructions sent on <c>initialize</c>.</summary>
    /// <remarks>
    /// "To the browser tools", because some of BrowserAI's own tools take a <c>directory</c> and no <c>session</c>. "To an
    /// existing session", because the tools that are about none refuse a <c>why</c>, <c>browserai_init</c> among them.
    /// </remarks>
    public static string Text { get; } =
        $"""
        BrowserAI drives a real browser through sessions. A session is a directory holding the browser profile (logins, cookies), downloads, screenshots and a log of every call. Start with {SessionToolSurface.Init} for a new session or {SessionToolSurface.Resume} for an existing one; both answer with the session's directory path, which you pass as 'session' to the browser tools.

        Every call to an existing session takes a 'why': write why you are making it, not what it does. It goes in the session's record, and {SessionToolSurface.CatchUp} reads it back beside what the directory holds now: call it when you arrive at a session you did not create, and before you destroy one.

        BrowserAI manages its own browsers. If a browser is missing or broken, call {SessionToolSurface.ReinstallBrowser}.

        Nothing but {SessionToolSurface.Destroy} deletes a session: destroy yours when the work is done, and promptly if it held a login.
        """;

    /// <summary>How long <see cref="Text"/> is, in the unit the client counts.</summary>
    public static int CharacterCount { get; } = Text.Length;

    /// <summary>How many UTF-8 bytes <see cref="Text"/> is. Not what the client cuts on.</summary>
    public static int ByteCount { get; } = Encoding.UTF8.GetByteCount(Text);
}
