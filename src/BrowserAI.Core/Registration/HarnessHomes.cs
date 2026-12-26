// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Immutable;
using System.Text.RegularExpressions;
using BrowserAI.Hosting;

namespace BrowserAI.Registration;

/// <summary>
/// The folders the AI apps keep their settings in, when a start was handed them: one folder for
/// each environment variable that names such a folder, which RegisterAI and every app it starts
/// are given in their environment.
/// </summary>
/// <remarks>
/// <para>
/// <b>It names no app and no app's variable</b>, since 2026-12-26: which variables there are is
/// what RegisterAI's own <c>describe</c> says, and the suite works the set out from that, so an app
/// that RegisterAI learns later needs no change here. <i>Previously <c>ClientHomes</c>, with a
/// member, an argument and a variable each for Claude Code and for Codex.</i>
/// </para>
/// <para>
/// <b>Arguments of the task's action, like the data root, since 2026-12-21.</b> The install hook
/// reads them once from the installer's environment, in <see cref="InstallerSettings.ReadAsync"/>,
/// out of one variable, <see cref="InstallerVariable"/>, and writes each into the task's action as
/// <c>--harness-home</c> (<see cref="SignInTask.ArgumentsFor"/>), because a process the Task
/// Scheduler starts never sees its starter's environment. The build's choice, for his review.
/// </para>
/// <para>
/// <b>Only the test pack and a build that is not installed honour them</b>; the shipping pack
/// ignores them, as it ignores <c>--data-root</c>, and RegisterAI reads a person's own apps where
/// they are. <b>A test pack handed none runs no RegisterAI at all</b>, its page's reads included
/// (<see cref="ToolFor"/>): a background the suite installed and the Task Scheduler started would
/// otherwise read and write the person's own apps. A set with one entry that cannot be used is no
/// set, for the same reason: what is missing from it would be the person's own.
/// </para>
/// <para>
/// <b>What it cannot know is whether the set covers every app RegisterAI knows.</b> The suite holds
/// that for every set it hands over, against the RegisterAI in the payload.
/// </para>
/// <para>
/// ⚠️ <b>And the person's profile, in every set, since 2026-12-26</b> (<see cref="ProfileVariables"/>).
/// An app keeps files of its own beside its settings and finds the profile through its environment:
/// one started that day with its settings folder left out wrote into the person's own. The variables
/// are the same for every app, so a set that leaves one out is refused here by name
/// (<see cref="ToolFor"/>).
/// </para>
/// </remarks>
internal sealed partial class HarnessHomes : IEquatable<HarnessHomes>
{
    /// <summary>The argument that names one folder, as <c>VARIABLE=folder</c>; it may stand on a command line more than once.</summary>
    public const string Argument = "--harness-home";

    /// <summary>The installer's variable that names every folder, each as <c>VARIABLE=folder</c>, with <see cref="Separator"/> between them.</summary>
    public const string InstallerVariable = "BROWSERAI_HARNESS_HOMES";

    /// <summary>What stands between two folders in <see cref="InstallerVariable"/>: a character no Windows path can hold.</summary>
    public const char Separator = '|';

    /// <summary>
    /// The variables an app finds the person's profile and its temporary files by, whatever app it
    /// is. A set that names a folder names one for each of these as well.
    /// </summary>
    public static ImmutableArray<string> ProfileVariables { get; } = ["USERPROFILE", "HOME", "APPDATA", "LOCALAPPDATA", "TEMP", "TMP"];

    private HarnessHomes(ImmutableSortedDictionary<string, string> folders, string? problem)
    {
        Folders = folders;
        Problem = problem;
    }

    /// <summary>No folder named.</summary>
    public static HarnessHomes None { get; } = new(ImmutableSortedDictionary.Create<string, string>(StringComparer.OrdinalIgnoreCase), null);

    /// <summary>The folder of each variable, and so the variables RegisterAI is started with.</summary>
    public ImmutableSortedDictionary<string, string> Folders { get; }

    /// <summary>Why what was handed over is no set of folders, or <see langword="null"/>. Set, there are no folders.</summary>
    public string? Problem { get; }

    /// <summary>Whether a folder is named.</summary>
    public bool Any => !Folders.IsEmpty;

    /// <summary>The folders as <see cref="InstallerVariable"/> holds them.</summary>
    public string InstallerValue => string.Join(Separator, Entries);

    /// <summary>The folders as a command line names them, one element for each argument.</summary>
    public IReadOnlyList<string> Arguments => [.. Entries.SelectMany(entry => new[] { Argument, entry })];

    /// <summary>Each folder as <c>VARIABLE=folder</c>, in the order of the variables' names.</summary>
    public IReadOnlyList<string> Entries => [.. Folders.Select(pair => $"{pair.Key}={pair.Value}")];

    /// <summary>The set some entries name.</summary>
    /// <param name="entries">The entries, each <c>VARIABLE=folder</c> with a full path.</param>
    /// <returns>The folders; or none, with <see cref="Problem"/>, when one entry cannot be used.</returns>
    public static HarnessHomes Of(IEnumerable<string> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var folders = None.Folders;

        foreach (var entry in entries)
        {
            var at = entry.IndexOf('=', StringComparison.Ordinal);
            var name = at > 0 ? entry[..at] : string.Empty;
            var folder = at > 0 ? entry[(at + 1)..] : string.Empty;

            if (!VariableName().IsMatch(name) || !Path.IsPathFullyQualified(folder))
            {
                return new HarnessHomes(None.Folders, $"'{entry}' is not a variable's name, an equals sign and a full path");
            }

            if (folders.ContainsKey(name))
            {
                return new HarnessHomes(None.Folders, $"'{name}' is named twice");
            }

            folders = folders.Add(name, folder);
        }

        return new HarnessHomes(folders, null);
    }

    /// <summary>The set the installer's variable names.</summary>
    /// <param name="value">The variable's value, or <see langword="null"/>.</param>
    /// <returns>The folders.</returns>
    public static HarnessHomes InInstallerValue(string? value) =>
        value is { Length: > 0 } ? Of(value.Split(Separator)) : None;

    /// <summary>The set a command line names, before any pack's judgement.</summary>
    /// <param name="args">The command line.</param>
    /// <returns>The folders.</returns>
    public static HarnessHomes In(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var entries = new List<string>();

        for (var index = 0; index < args.Count; index++)
        {
            if (string.Equals(args[index], Argument, StringComparison.Ordinal))
            {
                // The last argument with nothing after it names no folder, which is a problem and
                // not one folder fewer.
                entries.Add(index + 1 < args.Count ? args[++index] : string.Empty);
            }
        }

        return Of(entries);
    }

    /// <summary>The set a process of a pack honours: none for the shipping pack.</summary>
    /// <param name="packId">The pack id the process was installed from, or <see langword="null"/> for a build that is not installed.</param>
    /// <param name="handed">What it was handed.</param>
    /// <returns>The folders.</returns>
    public static HarnessHomes For(string? packId, HarnessHomes handed)
    {
        ArgumentNullException.ThrowIfNull(handed);

        return StandardLocation.IsShipping(packId) ? None : handed;
    }

    /// <summary>
    /// The set a start honours: what it was handed, and for an install handed nothing, what the
    /// install's hooks wrote into its task.
    /// </summary>
    /// <param name="handed">What the start was handed.</param>
    /// <param name="installRoot">The install root, or <see langword="null"/> for a build that is not installed.</param>
    /// <param name="packId">The pack id.</param>
    /// <returns>The folders.</returns>
    public static async Task<HarnessHomes> ForStartAsync(HarnessHomes handed, string? installRoot, string? packId)
    {
        ArgumentNullException.ThrowIfNull(handed);

        if (StandardLocation.IsShipping(packId))
        {
            return None;
        }

        return handed.Any || handed.Problem is not null || installRoot is not { Length: > 0 }
            ? handed
            : SignInTask.HarnessHomesIn(await SignInTask.SavedDefinitionAsync(installRoot).ConfigureAwait(false));
    }

    /// <summary>The RegisterAI a process of a pack runs, with the folders it honours.</summary>
    /// <param name="imagePath">The running image, beside which the payload's RegisterAI is.</param>
    /// <param name="packId">The pack id the process was installed from, or <see langword="null"/>.</param>
    /// <param name="homes">The folders it honours (<see cref="For"/>).</param>
    /// <returns>
    /// RegisterAI as it is for the shipping pack; RegisterAI with the folders in its environment for
    /// a test pack and a build that is not installed; and a RegisterAI that is never started
    /// (<see cref="RefusingRegisterAi"/>) for a test pack handed none, and for either when what it
    /// was handed is no set of folders or leaves the person's profile where it is
    /// (<see cref="ProfileVariables"/>).
    /// </returns>
    public static IRegisterAi ToolFor(string? imagePath, string? packId, HarnessHomes homes)
    {
        ArgumentNullException.ThrowIfNull(homes);

        var beside = RegisterAiTool.Beside(imagePath);

        if (StandardLocation.IsShipping(packId))
        {
            return beside;
        }

        if (homes.Problem is { } problem)
        {
            return new RefusingRegisterAi(
                beside.Executable,
                $"this BrowserAI was handed folders for the AI apps' settings that cannot be used ({Argument}: {problem}), so RegisterAI is not started and no app is read or changed");
        }

        if (packId is { Length: > 0 } && !homes.Any)
        {
            return new RefusingRegisterAi(
                beside.Executable,
                $"this BrowserAI is installed from the pack '{packId}' and was handed no folder for the AI apps' settings ({Argument}), so RegisterAI is not started and no app is read or changed");
        }

        if (homes.Any && ProfileVariables.Where(variable => !homes.Folders.ContainsKey(variable)).ToList() is { Count: > 0 } missing)
        {
            return new RefusingRegisterAi(
                beside.Executable,
                $"this BrowserAI was handed folders for the AI apps' settings and none for {string.Join(", ", missing)} ({Argument}), where an app keeps files of its own, so RegisterAI is not started and no app is read or changed");
        }

        return homes.Any ? new RegisterAiTool(beside.Executable, homes.Folders) : beside;
    }

    /// <inheritdoc/>
    public bool Equals(HarnessHomes? other) =>
        other is not null
        && string.Equals(Problem, other.Problem, StringComparison.Ordinal)
        && Folders.Count == other.Folders.Count
        && Folders.All(pair => other.Folders.TryGetValue(pair.Key, out var folder) && string.Equals(folder, pair.Value, StringComparison.Ordinal));

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as HarnessHomes);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Problem, Folders.Count);

    /// <summary>The folders, for a message.</summary>
    /// <returns>The entries, or why there are none.</returns>
    public override string ToString() => Problem ?? (Any ? InstallerValue : "none");

    /// <summary>A variable's name, as every app's is spelled: letters, digits and underscores.</summary>
    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex VariableName();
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
