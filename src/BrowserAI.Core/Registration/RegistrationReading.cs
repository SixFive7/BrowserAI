// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Registration;

/// <summary>What RegisterAI says one client has at user scope, for all of a person's projects.</summary>
/// <param name="Client">The client.</param>
/// <param name="ClientPath">The client's executable, or <see langword="null"/> when RegisterAI found none, or could not be asked.</param>
/// <param name="UserScope">The user-scope entry.</param>
/// <param name="Advice">What RegisterAI advises about the user-scope entry: restarts, a folder missing from PATH.</param>
/// <param name="Unanswered">
/// Why RegisterAI gave no answer about this client, or <see langword="null"/> when it
/// did. Set, nothing is known about the client, its executable included.
/// </param>
internal sealed record ClientReading(
    RegistrationClient Client,
    string? ClientPath,
    RegistrationView UserScope,
    IReadOnlyList<ToolAdvice> Advice,
    string? Unanswered = null);

/// <summary>
/// Reads what every client has registered, through RegisterAI's <c>status</c>, and
/// writes nothing.
/// </summary>
/// <remarks>
/// <para>
/// <b>One run for every client, at user scope, and no project is looked for</b>, since
/// 2026-12-25, the maintainer's words verbatim: <i>"235*"</i>. <i>Until that day a page's read
/// also walked up from the working directory to each client's project file and asked
/// RegisterAI about it.</i>
/// </para>
/// <para>
/// ⚠️ <b>A RegisterAI that could not be asked is never <i>nothing registered</i>.</b>
/// Every client then reads as unknown, with the reason in
/// <see cref="RegistrationView.Unreadable"/> and no client path, so the window says so
/// and offers no action.
/// </para>
/// </remarks>
internal static class RegistrationReader
{
    /// <summary>Reads every client.</summary>
    /// <param name="tool">RegisterAI.</param>
    /// <param name="clients">The clients, in the order a report lists them.</param>
    /// <param name="installRoot">The install root an entry is judged ours under, or null.</param>
    /// <param name="server">This install's server, absolute, or null when there is none to name.</param>
    /// <returns>One reading per client, in the order given. Never throws for a tool that fails.</returns>
    public static async Task<IReadOnlyList<ClientReading>> ReadAsync(
        IRegisterAi tool,
        IReadOnlyList<RegistrationClient> clients,
        string? installRoot,
        string? server)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(clients);

        var run = await tool.RunAsync(
            McpRegistrar.Arguments("status", clients, installRoot, replace: false, server),
            McpRegistrar.ToolBudget).ConfigureAwait(false);

        var answered = ToolDocuments.TryRead(run, out var document, out var problem);
        var readings = new List<ClientReading>(clients.Count);

        foreach (var who in clients)
        {
            var result = answered ? document!.For(who.ToolId) : null;

            if (result is null)
            {
                var unknown = Unknown(
                    $"<{who.DisplayName}'s own configuration>",
                    tool,
                    answered ? $"its answer carried nothing about {who.DisplayName}" : problem);

                readings.Add(new ClientReading(who, null, unknown, [], unknown.Unreadable));
                continue;
            }

            readings.Add(new ClientReading(who, result.ClientPath, ViewOf(result), result.Advice));
        }

        return readings;
    }

    /// <summary>An entry as BrowserAI names its states.</summary>
    private static RegistrationView ViewOf(ToolResult result)
    {
        var entry = result.Before;
        var file = result.Config ?? "<the client's own configuration>";

        return entry.State switch
        {
            "ours" => new RegistrationView(file, entry.Command, RegistrationOwnership.OursAndPresent, null, entry.ResolvesTo, entry.ToolApproval),
            "ours-stale" => new RegistrationView(file, entry.Command, RegistrationOwnership.OursAndStale, null, entry.ResolvesTo, entry.ToolApproval),
            "foreign" => new RegistrationView(file, entry.Command, RegistrationOwnership.Foreign, null, entry.ResolvesTo),
            "unreadable" => new RegistrationView(
                file,
                null,
                RegistrationOwnership.Absent,
                $"{result.Error ?? $"'{file}' could not be read."} What is registered there is unknown, which is not the same as nothing being registered."),
            _ => new RegistrationView(file, entry.Command, RegistrationOwnership.Absent, null),
        };
    }

    /// <summary>What a client reads as when RegisterAI gave no answer about it.</summary>
    private static RegistrationView Unknown(string file, IRegisterAi tool, string problem) =>
        new(
            file,
            null,
            RegistrationOwnership.Absent,
            $"BrowserAI could not ask RegisterAI at '{tool.Executable}' what is registered: {problem}. What is registered is unknown, which is not the same as nothing being registered.");
}
