// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Registration;

/// <summary>What one pass over the apps concluded.</summary>
/// <param name="Clients">One per app RegisterAI answered about, in its order.</param>
/// <param name="Problem">
/// Why the pass, or part of it, says nothing about any app, or <see langword="null"/> when every
/// app was answered about.
/// </param>
/// <param name="ChangedNothing">
/// Whether there is nothing to say, by the rule in <see cref="McpRegistrar.ChangedNothing"/>.
/// </param>
/// <param name="Stopped">
/// Whether nothing was changed because the caller said stop, for the reason in
/// <paramref name="Problem"/>.
/// </param>
/// <param name="Removals">
/// Per app that a register left out, by id, whether an <c>unregister</c> still has to be made
/// there. <see langword="null"/> where the pass says nothing of it.
/// </param>
/// <param name="TryAgain">
/// Whether the same pass can do better a little later: RegisterAI gave no answer, BrowserAI's own program could not
/// be read, or an app failed for a reason that can pass (<see cref="ToolResult.MayPass"/>).
/// </param>
/// <remarks>
/// BrowserAI knows no app by itself, so an empty list is not a success: a RegisterAI that gave no
/// answer leaves <paramref name="Problem"/> as the only sign that something is wrong.
/// </remarks>
internal sealed record RegistrationPass(IReadOnlyList<ClientRegistration> Clients, string? Problem, bool ChangedNothing, bool Stopped = false, IReadOnlyDictionary<string, bool>? Removals = null, bool TryAgain = false)
{
    /// <summary>Whether every app was answered about and is as asked.</summary>
    public bool IsWhatWasAskedFor => IsAsAsked(Clients, Problem);

    /// <summary>Whether RegisterAI answered and found none of the apps it knows.</summary>
    public bool FoundNoApp => Problem is null && Clients.Count > 0 && Clients.All(static client => client.Report.Status is RegistrationStatus.ClientNotFound);

    /// <summary>Whether all of this is as asked: the one rule for a pass, a hook and the record.</summary>
    public static bool IsAsAsked(IReadOnlyList<ClientRegistration> clients, string? problem) =>
        problem is null && clients.All(static client => client.Report.IsWhatWasAskedFor);

    /// <summary>A pass that could say nothing about any app.</summary>
    public static RegistrationPass NotDone(string problem) => NotDone(problem, tryAgain: false);

    /// <summary>The same, with whether another pass can do better a little later (<see cref="TryAgain"/>).</summary>
    public static RegistrationPass NotDone(string problem, bool tryAgain) => new([], problem, ChangedNothing: false, TryAgain: tryAgain);

    /// <summary>A pass that changed nothing because the caller said stop.</summary>
    public static RegistrationPass StoppedBy(string why) => new([], why, ChangedNothing: true, Stopped: true);
}
