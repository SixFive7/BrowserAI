// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Registration;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The user's settings.json of Claude Code as <see cref="FakeRegisterAi"/> keeps it: its
/// permission rules about BrowserAI, and what RegisterAI 1.0.0 makes of them.
/// </summary>
/// <remarks>
/// <para>
/// <b>Read from RegisterAI's contract and engine at 693f41c</b>, reduced to the server
/// <c>browserai</c>: the sentences are RegisterAI's own, with a path of this fake's, <i>those of
/// bdc7ac5 since 2026-12-26</i>, which wrote each for the person who reads it, read again at 6b827f6 on
/// 2026-12-27. A deny rule covering the server wins over an ask rule, that over an allow
/// rule, and RegisterAI reports the one word that wins. A register writes the allow rule where
/// nothing is said, over any word with <c>--tool-approval approve</c>, which also takes out an
/// ask rule of BrowserAI's own name, and takes every allow rule for the server out with
/// <c>unset</c>. A deny rule and an ask rule for every server stay, and win.
/// </para>
/// <para>
/// <b>Not modelled</b>: another entry of the same name in Claude Code's file, for which
/// RegisterAI leaves the rule in place at an unregister.
/// </para>
/// </remarks>
internal sealed class FakeClaudeSettings
{
    /// <summary>The file the sentences name.</summary>
    public const string File = @"C:\fake\profile\.claude\settings.json";

    /// <summary>The rule RegisterAI writes.</summary>
    public const string Rule = "mcp__browserai__*";

    /// <summary>Whether the allow rule for the whole server is in the file.</summary>
    public bool Allows { get; set; }

    /// <summary>Whether a person's ask rule names BrowserAI alone, which <c>approve</c> takes out.</summary>
    public bool AsksForBrowserAi { get; set; }

    /// <summary>Whether a person's ask rule covers every server, which stays.</summary>
    public bool AsksForEveryServer { get; set; }

    /// <summary>Whether a person's deny rule covers the server, which stays.</summary>
    public bool Denies { get; set; }

    /// <summary>Why the file cannot be read, or <see langword="null"/> when it can.</summary>
    public string? Unreadable { get; set; }

    /// <summary>Why a write to the file fails, or <see langword="null"/> when it does not.</summary>
    public string? WriteProblem { get; set; }

    /// <summary>What RegisterAI reports for the file: one word, or <see langword="null"/> when it cannot be read.</summary>
    public string? Word =>
        Unreadable is not null ? null
        : Denies ? ApprovalWords.Deny
        : AsksForBrowserAi || AsksForEveryServer ? ApprovalWords.Ask
        : Allows ? ApprovalWords.Approve
        : ApprovalWords.None;

    /// <summary>What a register does to the file.</summary>
    /// <param name="approval">The value of <c>--tool-approval</c>, or <see langword="null"/> when it was left out.</param>
    /// <returns>Whether the file was written, what is not as asked, if anything, and whether that is a problem and not a person's own rule.</returns>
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
    /// What an unregister does to the file, with an entry before it and without one: the rule goes, a
    /// person's own of the same name included, or the answer says why it may still be there. A file
    /// that cannot be read is said whether the rule is in it or not, as RegisterAI cannot tell.
    /// </summary>
    /// <returns>Why, or <see langword="null"/>.</returns>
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
