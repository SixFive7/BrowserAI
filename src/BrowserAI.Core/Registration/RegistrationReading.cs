// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Registration;

/// <summary>What RegisterAI says one app has, for all of a person's projects.</summary>
/// <param name="Client">The app, as RegisterAI names it.</param>
/// <param name="ClientPath">The app's executable, or <see langword="null"/> when RegisterAI found none.</param>
/// <param name="UserScope">The entry.</param>
/// <param name="Advice">What RegisterAI advises about it, in its own words.</param>
/// <param name="Error">Why this is not all that was asked for, in RegisterAI's words, or <see langword="null"/>.</param>
internal sealed record ClientReading(
    AiApp Client,
    string? ClientPath,
    RegistrationView UserScope,
    IReadOnlyList<ToolAdvice> Advice,
    string? Error = null);

/// <summary>What one read of every app found.</summary>
/// <param name="Clients">One per app RegisterAI knows, in its order; empty when <paramref name="Unanswered"/> is set.</param>
/// <param name="Unanswered">
/// Why RegisterAI gave no answer about any app, as a whole sentence, or <see langword="null"/> when
/// it did.
/// </param>
/// <remarks>
/// ⚠️ <b>A RegisterAI that could not be asked is never <i>nothing registered</i>, and never no app
/// at all.</b> Which apps there are is RegisterAI's answer, so without one there is nothing to list,
/// and the reason stands here for whoever reads it. <i>Corrected 2026-12-26 (previously every app of
/// BrowserAI's own list then read as unknown, with the reason in each).</i>
/// </remarks>
internal sealed record RegistrationReadings(IReadOnlyList<ClientReading> Clients, string? Unanswered);

/// <summary>The apps RegisterAI knows, by the ids its options take.</summary>
/// <param name="Ids">The ids, in its order; empty when <paramref name="Unanswered"/> is set.</param>
/// <param name="Unanswered">Why RegisterAI gave no answer, as a whole sentence, or <see langword="null"/> when it did.</param>
internal sealed record KnownApps(IReadOnlyList<string> Ids, string? Unanswered);

/// <summary>
/// Reads what every app has registered, through RegisterAI's <c>status</c>, and which apps
/// RegisterAI knows, through its <c>describe</c>, and writes nothing.
/// </summary>
/// <remarks>
/// <b>One run for every app RegisterAI knows, and no app is named in it</b>, since 2026-12-26, the
/// maintainer's words verbatim: <i>"I'd rather have outlookai and browserai not specify any speccific
/// harness and just call registerai."</i> <i>Until 2026-12-25 a page's read also asked about a
/// project's files, which went with the setup in one project (the maintainer's 235).</i>
/// </remarks>
internal static class RegistrationReader
{
    /// <summary>Reads every app.</summary>
    /// <param name="tool">RegisterAI.</param>
    /// <param name="installRoot">The install root an entry is judged ours under, or null.</param>
    /// <param name="server">This install's server, absolute, or null when there is none to name.</param>
    /// <param name="budget">What the run may take, or <see langword="null"/> for <see cref="RegistrationBudget.Unbounded"/>.</param>
    /// <returns>What it found. Never throws for a tool that fails.</returns>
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

    /// <summary>Asks RegisterAI which apps it knows, on this PC or not. It starts no app and reads no settings for it.</summary>
    /// <param name="tool">RegisterAI.</param>
    /// <param name="budget">What the run may take, or <see langword="null"/> for <see cref="RegistrationBudget.Unbounded"/>.</param>
    /// <returns>The ids. Never throws for a tool that fails.</returns>
    /// <remarks>Added 2026-12-27: only a run that leaves an app out needs it (<see cref="RegistrationRuns"/>).</remarks>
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

    /// <summary>An entry as BrowserAI names its states.</summary>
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

            // Unreadable, unknown, and a word of a later RegisterAI's: nobody may act on it.
            // An app that was not found reads unknown as well, and is told apart by its path.
            _ => new RegistrationView(
                file,
                null,
                RegistrationOwnership.Absent,
                $"{result.Error ?? $"'{file}' could not be read."} What is registered there is unknown, which is not the same as nothing being registered."),
        };
    }
}
