// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Registration;

/// <summary>What RegisterAI says one app has, for all of a person's projects.</summary>
/// <param name="Client">The app, as RegisterAI names it.</param>
/// <param name="ClientPath">
/// The app's executable, or <see langword="null"/> when RegisterAI found none.
/// </param>
/// <param name="UserScope">The entry.</param>
/// <param name="Advice">What RegisterAI advises about it.</param>
/// <param name="Error">
/// Why this is not all that was asked for, in RegisterAI's words, or <see langword="null"/>.
/// </param>
internal sealed record ClientReading(
    AiApp Client,
    string? ClientPath,
    RegistrationView UserScope,
    IReadOnlyList<ToolAdvice> Advice,
    string? Error = null);

/// <summary>
/// What one read of every app found. A RegisterAI that gave no answer is never read as nothing
/// registered, or as no app at all.
/// </summary>
/// <param name="Clients">
/// One per app RegisterAI knows, in its order. Empty when <paramref name="Unanswered"/> is set.
/// </param>
/// <param name="Unanswered">
/// Why RegisterAI gave no answer, as a whole sentence, or <see langword="null"/> when it did.
/// </param>
internal sealed record RegistrationReadings(IReadOnlyList<ClientReading> Clients, string? Unanswered);

/// <summary>The apps RegisterAI knows, by the ids its options take.</summary>
/// <param name="Ids">The ids, in its order. Empty when <paramref name="Unanswered"/> is set.</param>
/// <param name="Unanswered">
/// Why RegisterAI gave no answer, as a whole sentence, or <see langword="null"/> when it did.
/// </param>
internal sealed record KnownApps(IReadOnlyList<string> Ids, string? Unanswered);

/// <summary>
/// Asks RegisterAI what every app has registered and which apps it knows. It writes nothing.
/// </summary>
internal static class RegistrationReader
{
    /// <summary>Reads every app. It never throws for a tool that fails.</summary>
    /// <param name="tool">RegisterAI.</param>
    /// <param name="installRoot">
    /// The install root under which an entry is ours, or <see langword="null"/>.
    /// </param>
    /// <param name="server">This install's server, or <see langword="null"/> when there is none to name.</param>
    /// <param name="budget">
    /// What the run may take, or <see langword="null"/> for <see cref="RegistrationBudget.Unbounded"/>.
    /// </param>
    public static async Task<RegistrationReadings> ReadAsync(IRegisterAi tool, string? installRoot, string? server, RegistrationBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(tool);

        var limit = budget ?? RegistrationBudget.Unbounded;
        var run = await tool.RunAsync(
            McpRegistrar.Arguments("status", apps: null, installRoot, replace: false, server, timeout: limit.Timeout),
            limit.Wait).ConfigureAwait(false);

        if (!ToolDocuments.TryRead(run, out var document, out var problem))
        {
            return Unanswered(tool, problem);
        }

        return document!.Results.Count is 0
            ? Unanswered(tool, document.Error is { Length: > 0 } error ? $"it said {error.TrimEnd('.')}" : "its answer named no app")
            : new RegistrationReadings([.. document.Results.Select(static result => new ClientReading(result.App, result.ClientPath, ViewOf(result), result.Advice, result.Error))], null);
    }

    /// <summary>
    /// Asks RegisterAI which apps it knows, on this PC or not. It starts no app and reads no app's
    /// settings. It never throws for a tool that fails.
    /// </summary>
    public static async Task<KnownApps> KnownAsync(IRegisterAi tool, RegistrationBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(tool);

        var run = await tool.RunAsync(["describe"], (budget ?? RegistrationBudget.Unbounded).Wait).ConfigureAwait(false);

        return ToolDocuments.TryReadKnown(run, out var ids, out var problem)
            ? new KnownApps(ids, null)
            : new KnownApps([], $"BrowserAI could not ask RegisterAI at '{tool.Executable}' which AI apps it knows: {problem.TrimEnd('.')}.");
    }

    private static RegistrationReadings Unanswered(IRegisterAi tool, string problem) =>
        new([], $"BrowserAI could not ask RegisterAI at '{tool.Executable}' what is registered: {problem}. What is registered is unknown, which is not the same as nothing being registered.");

    /// <summary>An entry, with its state as BrowserAI names it.</summary>
    private static RegistrationView ViewOf(ToolResult result)
    {
        var entry = result.Before;
        var file = result.Config ?? "<the app's own configuration>";

        return entry.State switch
        {
            "ours" => new RegistrationView(file, entry.Command, RegistrationOwnership.OursAndPresent, null, entry.ResolvesTo, entry.ToolApproval, entry.Enabled),
            "ours-stale" => new RegistrationView(file, entry.Command, RegistrationOwnership.OursAndStale, null, entry.ResolvesTo, entry.ToolApproval, entry.Enabled),
            "foreign" => new RegistrationView(file, entry.Command, RegistrationOwnership.Foreign, null, entry.ResolvesTo, Enabled: entry.Enabled),
            "absent" => new RegistrationView(file, entry.Command, RegistrationOwnership.Absent, null),

            // Unreadable, unknown, or a word of a later RegisterAI: nobody may act on it. An app that was not
            // found reads unknown as well, and its missing path tells it apart.
            _ => new RegistrationView(
                file,
                null,
                RegistrationOwnership.Absent,
                $"{result.Error ?? $"'{file}' could not be read."} What is registered there is unknown, which is not the same as nothing being registered."),
        };
    }
}
