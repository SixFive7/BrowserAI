// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Registration;

/// <summary>
/// One MCP client, as BrowserAI names it, spells its command for it and talks about
/// it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Added 2026-09-24 for Q258, and the shape is the point: there is ONE
/// registrar and one ownership rule, not one per client.</b> The two clients
/// disagree about almost everything, and the thing that must not be duplicated is
/// the decision about whether a registration is OURS. Duplicating that means two
/// answers to <i>may I delete this</i>, and the cost of disagreeing is somebody
/// else's registration.
/// </para>
/// <para>
/// ⚠️ <b>Narrowed 2026-10-03, with the switch to RegisterAI (Q332).</b> How each
/// client is found, asked and written to is RegisterAI's now, so the members that
/// said so are gone: the client search, the add and remove arguments, the readers and
/// what each client's exit codes mean. What stays is what makes the client
/// BrowserAI's to talk about: its name and key, RegisterAI's id for it, the line a person
/// can run by hand, and the sentences a person reads after a change. <i>Previously this
/// record carried every per-client difference the registrar acted on, and until 2026-12-25
/// what a project's file was given and said, which went with the setup in one project (the
/// maintainer's 235).</i>
/// </para>
/// </remarks>
internal sealed record RegistrationClient
{
    /// <summary>What to call this client in a sentence a person reads.</summary>
    public required string DisplayName { get; init; }

    /// <summary>A short, stable key for the record on disk.</summary>
    public required string Key { get; init; }

    /// <summary>RegisterAI's id for this client, as its <c>--client</c> option and its documents spell it.</summary>
    public required string ToolId { get; init; }

    /// <summary>The client's executable, by file name, for a sentence.</summary>
    public required string Executable { get; init; }

    /// <summary>
    /// The sentence a person is told after a registration changed, in this
    /// client's own terms.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Per client because the unit of staleness differs.</b> Claude Code
    /// reads its MCP configuration when a <b>session</b> starts. Codex does not
    /// pick up a change inside a <b>thread</b> that is already open: an edit to
    /// its <c>config.toml</c> on disk left a live thread unchanged 3/3 (W1-W3 in
    /// <c>docs/evidence/2026-09-23-client-reconnect</c>), while a new thread in the
    /// same process dialled fresh 3/3 (N1-N3). Telling a Codex user to restart a
    /// session is telling them to do something their client has no word for.
    /// <i>Corrected 2026-10-11 (previously Claude Code's "session" and Codex's "thread"),
    /// the maintainer's 42 a</i>: the page says <i>conversation</i> for both, as the mockups
    /// did, because a <i>session</i> on BrowserAI's page is the folder an agent made. The
    /// difference in what to do is kept: Claude Code's is started again, and Codex needs a new
    /// one. Only the page says these sentences.
    /// </remarks>
    public required string RestartHint { get; init; }

    /// <summary>The line a person can run by hand, from the command to register and its arguments.</summary>
    /// <remarks>
    /// ⚠️ <b>The arguments are the ones the registration itself was given, since
    /// 2026-10-10</b>, the texts review's #138 and #139: the line carried <c>--mcp</c>
    /// alone, so for an install made with a data root it set up a relay that no
    /// background serves. The dashboard's Register and Repair keep the data root the
    /// same way (the dashboard's fix of the same day).
    /// </remarks>
    public required Func<string, IReadOnlyList<string>, string> ManualCommandFor { get; init; }

    /// <summary>The line a person runs to remove BrowserAI's entry for this user by hand.</summary>
    /// <remarks>
    /// <b>Added 2026-10-10, round 2 of the texts review</b>: an unregister that was not
    /// done, from the dashboard's Unregister or the uninstall hook, was given
    /// <see cref="ManualCommandFor"/>'s line, which registers BrowserAI again. The client's
    /// own removal, at the scope the hooks and the page register at.
    /// </remarks>
    public required string ManualRemoveCommand { get; init; }

    /// <summary>Arguments as a person types them after the command: a flag as it is, anything else in quotes.</summary>
    /// <param name="arguments">The arguments.</param>
    /// <returns>The arguments, separated by spaces.</returns>
    internal static string Typed(IReadOnlyList<string> arguments) =>
        string.Join(' ', arguments.Select(static argument => argument.StartsWith("--", StringComparison.Ordinal) ? argument : $"\"{argument}\""));

    /// <summary>Claude Code, the client this product was written against first.</summary>
    public static RegistrationClient ClaudeCode { get; } = new()
    {
        DisplayName = "Claude Code",
        Key = "claude-code",
        ToolId = "claude-code",
        Executable = "claude.exe",
        RestartHint =
            "Claude Code reads the change when a conversation starts, so a conversation already open has to be started again to see it.",
        ManualCommandFor = static (command, arguments) => $"claude mcp add {McpRegistrar.ServerName} --scope user -- \"{command}\" {Typed(arguments)}",
        ManualRemoveCommand = $"claude mcp remove {McpRegistrar.ServerName} --scope user",
    };

    /// <summary>Codex, added 2026-09-24.</summary>
    public static RegistrationClient Codex { get; } = new()
    {
        DisplayName = "Codex",
        Key = "codex",
        ToolId = "codex",
        Executable = "codex.exe",
        RestartHint =
            "Codex does not pick up this change in a conversation that is already open; a new conversation does.",
        ManualCommandFor = static (command, arguments) => $"codex mcp add {McpRegistrar.ServerName} -- \"{command}\" {Typed(arguments)}",
        ManualRemoveCommand = $"codex mcp remove {McpRegistrar.ServerName}",
    };

    /// <summary>Both clients, in the order a report lists them.</summary>
    /// <remarks>
    /// <b>Claude Code first, because it is the one the product was written against
    /// and the one whose absence used to mean the product was unusable.</b> The
    /// order is stable so that a record on disk and a dialog read the same way, and
    /// it is RegisterAI's order too.
    /// </remarks>
    public static IReadOnlyList<RegistrationClient> All { get; } = [ClaudeCode, Codex];
}
