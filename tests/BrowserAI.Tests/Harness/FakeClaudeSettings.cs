// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Registration;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Claude Code's user settings.json as <see cref="FakeRegisterAi"/> keeps it: the permission rules
/// about BrowserAI, and what RegisterAI 1.0.0 makes of them.
/// </summary>
/// <remarks>
/// <para>
/// This is RegisterAI's contract, reduced to the server <c>browserai</c>, and the sentences are
/// RegisterAI's own. A deny rule that covers the server wins over an ask rule, and that wins over
/// an allow rule. RegisterAI reports the one word that wins.
/// </para>
/// <para>
/// A register writes the allow rule where the file says nothing. <c>--tool-approval approve</c>
/// writes it over any word and takes out an ask rule that names BrowserAI alone. <c>unset</c> takes
/// the allow rule out. A deny rule, and an ask rule for every server, stay and win.
/// </para>
/// <para>
/// Not modelled: another entry of the same name in Claude Code's file, for which RegisterAI leaves
/// the rule in place at an unregister.
/// </para>
/// </remarks>
internal sealed class FakeClaudeSettings
{
    public const string File = @"C:\fake\profile\.claude\settings.json";

    public const string Rule = "mcp__browserai__*";

    /// <summary>Whether the allow rule for the whole server is in the file.</summary>
    public bool Allows { get; set; }

    /// <summary>
    /// Whether a person's ask rule names BrowserAI alone. <c>approve</c> takes that one out.
    /// </summary>
    public bool AsksForBrowserAi { get; set; }

    /// <summary>Whether a person's ask rule covers every server. That one stays.</summary>
    public bool AsksForEveryServer { get; set; }

    public bool Denies { get; set; }

    public string? Unreadable { get; set; }

    public string? WriteProblem { get; set; }

    /// <summary>
    /// What RegisterAI reports for the file: one word, or <see langword="null"/> when it cannot be
    /// read.
    /// </summary>
    public string? Word =>
        Unreadable is not null ? null
        : Denies ? ApprovalWords.Deny
        : AsksForBrowserAi || AsksForEveryServer ? ApprovalWords.Ask
        : Allows ? ApprovalWords.Approve
        : ApprovalWords.None;

    /// <summary>
    /// What a register does to the file. It returns whether the file was written, what is not as
    /// asked, if anything, and whether that is a problem and not a person's own rule.
    /// </summary>
    /// <param name="approval">
    /// The value of <c>--tool-approval</c>, or <see langword="null"/> when it was left out.
    /// </param>
    public (bool Written, string? NotTaken, bool Problem) Register(string? approval)
    {
        // Without the option a word the file has stays, and so does a file that cannot be read.
        var quiet = approval is null && Word is not ApprovalWords.None;
        var wanted = quiet || Unreadable is not null
            ? (Allows, AsksForBrowserAi)
            : approval switch
            {
                ApprovalWords.Unset => (false, AsksForBrowserAi),
                ApprovalWords.Approve => (true, false),
                _ => (true, AsksForBrowserAi),
            };
        var written = false;
        var failed = approval is null ? null : Unreadable;

        if (wanted != (Allows, AsksForBrowserAi))
        {
            if (WriteProblem is { } problem)
            {
                failed = problem;
            }
            else
            {
                (Allows, AsksForBrowserAi) = wanted;
                written = true;
            }
        }

        var taken = approval switch
        {
            ApprovalWords.Approve => Word is ApprovalWords.Approve,
            ApprovalWords.Unset => Word is not (null or ApprovalWords.Approve),
            _ => Word is not (null or ApprovalWords.None),
        };

        return (written, taken && failed is null ? null : NotTaken(failed, written), failed is not null || Unreadable is not null);
    }

    /// <summary>
    /// What an unregister does to the file, whether there was an entry or not: the rule goes, also
    /// when a person wrote it, or the answer says why it may still be there. RegisterAI cannot tell
    /// what is in a file it cannot read, so it always reports such a file.
    /// </summary>
    public string? Unregister()
    {
        if ((Unreadable ?? (Allows ? WriteProblem : null)) is { } problem)
        {
            return $"RegisterAI could not make sure that the approval {Rule} is out of '{File}': {problem}. While it is there, Claude Code runs the tools of a server named 'browserai' without asking.";
        }

        Allows = false;
        return null;
    }

    private string NotTaken(string? failed, bool written)
    {
        if (failed is not null)
        {
            return $"Claude Code's approval of this server's tools was not written: {failed}. The server's entry is not affected by that.";
        }

        if (Unreadable is { } unread)
        {
            return $"RegisterAI cannot tell how Claude Code approves this server's tools, and wrote nothing: {unread}. The server's entry is not affected by that.";
        }

        var wrote = $"RegisterAI wrote the rule {Rule} into '{File}'";

        return (Word, written) switch
        {
            (ApprovalWords.Deny, true) => $"{wrote}, and a deny rule there that covers this server wins over it, so Claude Code does not offer its tools. A deny rule is a person's, and RegisterAI leaves it.",
            (ApprovalWords.Deny, _) => $"A deny rule in '{File}' covers this server, so Claude Code does not offer its tools. A deny rule is a person's, and RegisterAI leaves it.",
            (_, true) => $"{wrote}, and an ask rule there that covers other servers as well covers this one and wins over it, so Claude Code asks before each of its tools. RegisterAI takes out only the server's own ask rules, mcp__browserai and {Rule}.",
            _ => $"An ask rule in '{File}' that covers other servers as well covers this one, so Claude Code asks before each of its tools. RegisterAI takes out only the server's own ask rules, mcp__browserai and {Rule}.",
        };
    }
}
