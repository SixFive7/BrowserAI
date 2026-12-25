// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;

namespace BrowserAI.Registration;

/// <summary>
/// The folders the clients keep their settings in, when a start was handed them: Claude Code's
/// configuration folder and Codex's home, which RegisterAI and every client it starts are given
/// as <c>CLAUDE_CONFIG_DIR</c> and <c>CODEX_HOME</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Arguments of the task's action, like the data root, since 2026-12-21.</b> The install hook
/// reads <c>CLAUDE_CONFIG_DIR</c> and <c>CODEX_HOME</c> once from the installer's environment, in
/// <see cref="InstallerSettings.ReadAsync"/>, and writes them into the task's action as
/// <c>--claude-config-dir</c> and <c>--codex-home</c> (<see cref="SignInTask.ArgumentsFor"/>),
/// because a process the Task Scheduler starts never sees its starter's environment. The build's
/// choice, for his review.
/// </para>
/// <para>
/// <b>Only the test pack and a build that is not installed honour them</b>; the shipping pack
/// ignores both, as it ignores <c>--data-root</c>, and RegisterAI reads a person's own clients
/// where they are. <b>A test pack handed neither runs no RegisterAI at all</b>, its page's reads
/// included (<see cref="ToolFor"/>): a background the suite installed and the Task Scheduler
/// started would otherwise read and write the person's own clients. One home of the two is not
/// enough for the test pack either, for the same reason.
/// </para>
/// </remarks>
/// <param name="ClaudeConfigDir">Claude Code's configuration folder, or <see langword="null"/>.</param>
/// <param name="CodexHome">Codex's home, or <see langword="null"/>.</param>
internal sealed record ClientHomes(string? ClaudeConfigDir, string? CodexHome)
{
    /// <summary>The argument that names Claude Code's configuration folder.</summary>
    public const string ClaudeConfigDirArgument = "--claude-config-dir";

    /// <summary>The argument that names Codex's home.</summary>
    public const string CodexHomeArgument = "--codex-home";

    /// <summary>The variable Claude Code reads its configuration folder from.</summary>
    public const string ClaudeConfigDirVariable = "CLAUDE_CONFIG_DIR";

    /// <summary>The variable Codex reads its home from.</summary>
    public const string CodexHomeVariable = "CODEX_HOME";

    /// <summary>No home named.</summary>
    public static ClientHomes None { get; } = new(null, null);

    /// <summary>Whether either home is named.</summary>
    public bool Any => ClaudeConfigDir is { Length: > 0 } || CodexHome is { Length: > 0 };

    /// <summary>Whether both are named.</summary>
    public bool Both => ClaudeConfigDir is { Length: > 0 } && CodexHome is { Length: > 0 };

    /// <summary>The variables RegisterAI is started with, one per home that is named.</summary>
    public IReadOnlyDictionary<string, string> Environment
    {
        get
        {
            var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (ClaudeConfigDir is { Length: > 0 } claude)
            {
                variables[ClaudeConfigDirVariable] = claude;
            }

            if (CodexHome is { Length: > 0 } codex)
            {
                variables[CodexHomeVariable] = codex;
            }

            return variables;
        }
    }

    /// <summary>The homes a process of a pack honours: none for the shipping pack.</summary>
    /// <param name="packId">The pack id the process was installed from, or <see langword="null"/> for a build that is not installed.</param>
    /// <param name="claudeConfigDir">The Claude Code folder it was handed, or <see langword="null"/>.</param>
    /// <param name="codexHome">The Codex home it was handed, or <see langword="null"/>.</param>
    /// <returns>The homes, each only when it is a full path.</returns>
    public static ClientHomes For(string? packId, string? claudeConfigDir, string? codexHome) =>
        StandardLocation.IsShipping(packId) ? None : new(FullPath(claudeConfigDir), FullPath(codexHome));

    /// <summary>The homes a command line names, before any pack's judgement.</summary>
    /// <param name="args">The command line.</param>
    /// <returns>What it names.</returns>
    public static ClientHomes In(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        return new(FullPath(ValueOf(args, ClaudeConfigDirArgument)), FullPath(ValueOf(args, CodexHomeArgument)));
    }

    /// <summary>
    /// The homes a start honours: what it was handed, and for an install handed neither, what the
    /// install's hooks wrote into its task.
    /// </summary>
    /// <param name="handed">What the start was handed.</param>
    /// <param name="installRoot">The install root, or <see langword="null"/> for a build that is not installed.</param>
    /// <param name="packId">The pack id.</param>
    /// <returns>The homes.</returns>
    public static async Task<ClientHomes> ForStartAsync(ClientHomes handed, string? installRoot, string? packId)
    {
        ArgumentNullException.ThrowIfNull(handed);

        if (StandardLocation.IsShipping(packId))
        {
            return None;
        }

        if (handed.Any || installRoot is not { Length: > 0 })
        {
            return For(packId, handed.ClaudeConfigDir, handed.CodexHome);
        }

        var saved = await SignInTask.SavedDefinitionAsync(installRoot).ConfigureAwait(false);

        return For(packId, SignInTask.ClaudeConfigDirIn(saved), SignInTask.CodexHomeIn(saved));
    }

    /// <summary>The RegisterAI a process of a pack runs, with the homes it honours.</summary>
    /// <param name="imagePath">The running image, beside which the payload's RegisterAI is.</param>
    /// <param name="packId">The pack id the process was installed from, or <see langword="null"/>.</param>
    /// <param name="homes">The homes it honours (<see cref="For"/>).</param>
    /// <returns>
    /// RegisterAI as it is for the shipping pack; RegisterAI with the homes in its environment
    /// for a test pack handed both and for a build that is not installed; and for a test pack
    /// handed fewer, a RegisterAI that is never started (<see cref="RefusingRegisterAi"/>).
    /// </returns>
    public static IRegisterAi ToolFor(string? imagePath, string? packId, ClientHomes homes)
    {
        ArgumentNullException.ThrowIfNull(homes);

        var beside = RegisterAiTool.Beside(imagePath);

        if (StandardLocation.IsShipping(packId))
        {
            return beside;
        }

        if (packId is { Length: > 0 } && !homes.Both)
        {
            return new RefusingRegisterAi(
                beside.Executable,
                $"this BrowserAI is installed from the pack '{packId}' and was handed {(homes.Any ? "one client home of the two" : "no client homes")} ({ClaudeConfigDirArgument} and {CodexHomeArgument}), so RegisterAI is not started and no client is read or changed");
        }

        return homes.Any ? new RegisterAiTool(beside.Executable, homes.Environment) : beside;
    }

    private static string? FullPath(string? path) =>
        path is { Length: > 0 } && Path.IsPathFullyQualified(path) ? path : null;

    private static string? ValueOf(IReadOnlyList<string> args, string name)
    {
        for (var index = 0; index < args.Count - 1; index++)
        {
            if (string.Equals(args[index], name, StringComparison.Ordinal))
            {
                return args[index + 1];
            }
        }

        return null;
    }
}

/// <summary>A RegisterAI that is never started, and says why each time it is asked.</summary>
/// <param name="executable">Where RegisterAI would have been, for a sentence a person reads.</param>
/// <param name="why">Why it is not started.</param>
internal sealed class RefusingRegisterAi(string executable, string why) : IRegisterAi
{
    /// <inheritdoc/>
    public string Executable { get; } = executable;

    /// <summary>Why it is not started.</summary>
    public string Why { get; } = why;

    /// <inheritdoc/>
    public Task<ToolRun> RunAsync(IReadOnlyList<string> arguments, TimeSpan budget) =>
        Task.FromResult(new ToolRun(null, string.Empty, string.Empty, TimedOut: false, Why));
}
