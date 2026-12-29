// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;
using BrowserAI.Registration;
using BrowserAI.Updates;

namespace BrowserAI.Page.Start;

/// <summary>
/// What is true about this install and the AI apps on this PC, as it was read. The page and
/// <c>--report</c> both show this type, so a support report describes the same state as the page.
/// </summary>
internal sealed record AppState
{
    public required string Version { get; init; }

    /// <summary>Where this install lives, or <see langword="null"/> for a build that is not installed.</summary>
    public required string? InstallRoot { get; init; }

    public required string DataRoot { get; init; }

    /// <summary>The command this install would register, or <see langword="null"/> when it could not compose one.</summary>
    public required string? ServerCommand { get; init; }

    public required string? ServerRefusal { get; init; }

    /// <summary>
    /// Every app RegisterAI knows, in RegisterAI's order; empty when <see cref="Unanswered"/> is set.
    /// </summary>
    public required IReadOnlyList<ClientState> Clients { get; init; }

    /// <summary>
    /// Why RegisterAI gave no answer about any app, or <see langword="null"/> when it did. An empty
    /// <see cref="Clients"/> means this, and never that there are no apps.
    /// </summary>
    public string? Unanswered { get; init; }

    /// <summary>
    /// Which apps BrowserAI keeps set up, and whether they may use its tools without asking;
    /// <see langword="null"/> where that was not read.
    /// </summary>
    public RegistrationSettingsReading? Settings { get; init; }

    /// <summary>
    /// What the last update check of this process concluded, or <see langword="null"/>. A check of
    /// another process is not reported here.
    /// </summary>
    public string? LastUpdateCheck { get; init; }

    /// <summary>
    /// One sentence per app, in order, or why there is none. The sentences are joined and never
    /// summed up, so an app with a problem does not disappear behind one that is fine.
    /// </summary>
    public string StatusSentence() =>
        Unanswered ?? string.Join(" ", Clients.Select(client => client.StatusSentence()));

    public ClientState For(string key) =>
        Clients.Single(client => string.Equals(client.Client.Key, key, StringComparison.Ordinal));

    public static async Task<AppState> ReadAsync(IRegisterAi tool, string dataRoot)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);

        var installRoot = InstallLocation.RootAppDir;
        var resolution = await RegistrationTarget.ResolveAsync(Environment.ProcessPath).ConfigureAwait(false);
        var target = resolution.Target;
        var readings = await RegistrationReader.ReadAsync(
            tool,
            installRoot ?? target?.InstallRoot,
            target?.Command).ConfigureAwait(false);

        return new AppState
        {
            Version = BuildVersion.Current,
            InstallRoot = installRoot,
            DataRoot = dataRoot,
            ServerCommand = target?.Command,
            ServerRefusal = resolution.Resolved ? null : resolution.Refusal,
            Clients = [.. readings.Clients.Select(reading => ClientState.From(reading, resolution.Resolved))],
            Unanswered = readings.Unanswered,
            Settings = await RegistrationSettingsFile.In(dataRoot).ReadAsync().ConfigureAwait(false),
        };
    }
}
