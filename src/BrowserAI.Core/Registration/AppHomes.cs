// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Immutable;
using System.Text.RegularExpressions;
using BrowserAI.Hosting;

namespace BrowserAI.Registration;

/// <summary>
/// The folders the AI apps keep their settings in, when a start was handed them: one for each
/// environment variable that names such a folder. RegisterAI and every app it starts get them in
/// their environment.
/// </summary>
/// <remarks>
/// <para>
/// For a test install and a build that is not installed. They keep RegisterAI away from the
/// person's own apps, so a test install that was handed none, or a set with one entry that cannot
/// be used, starts no RegisterAI at all. The shipping pack ignores them.
/// </para>
/// <para>
/// The install hook reads them from the installer's environment and writes each into the logon task
/// as <c>--app-home</c>, because a process that the Task Scheduler starts never sees that
/// environment.
/// </para>
/// <para>
/// No app is named here: RegisterAI's own <c>describe</c> says which variables there are. Every set
/// must also name the profile's variables (<see cref="ProfileVariables"/>), because an app keeps
/// files beside its settings and finds the profile through them.
/// </para>
/// </remarks>
internal sealed partial class AppHomes : IEquatable<AppHomes>
{
    /// <summary>
    /// The argument that names one folder, as <c>VARIABLE=folder</c>. It may occur more than once.
    /// </summary>
    public const string Argument = "--app-home";

    /// <summary>
    /// The name of <see cref="Argument"/> in the sign-in task that an older test install wrote. It is read
    /// the same way, and nothing writes it.
    /// </summary>
    public const string OlderArgument = "--harness-home";

    /// <summary>
    /// The installer's variable that names every folder, each as <c>VARIABLE=folder</c>, with
    /// <see cref="Separator"/> between them.
    /// </summary>
    public const string InstallerVariable = "BROWSERAI_APP_HOMES";

    /// <summary>
    /// The name of <see cref="InstallerVariable"/> for an older installer. This one reads it when the other
    /// is not set, so that one environment serves both.
    /// </summary>
    public const string OlderInstallerVariable = "BROWSERAI_HARNESS_HOMES";

    /// <summary>
    /// What stands between two folders in <see cref="InstallerVariable"/>: a character no Windows path
    /// can hold.
    /// </summary>
    public const char Separator = '|';

    /// <summary>
    /// The variables by which every app finds the person's profile and its temporary files. A set that
    /// names a folder names one for each of these too.
    /// </summary>
    public static ImmutableArray<string> ProfileVariables { get; } = ["USERPROFILE", "HOME", "APPDATA", "LOCALAPPDATA", "TEMP", "TMP"];

    private AppHomes(ImmutableSortedDictionary<string, string> folders, string? problem)
    {
        Folders = folders;
        Problem = problem;
    }

    /// <summary>No folder named.</summary>
    public static AppHomes None { get; } = new(ImmutableSortedDictionary.Create<string, string>(StringComparer.OrdinalIgnoreCase), null);

    /// <summary>The folder of each variable, and so the variables RegisterAI is started with.</summary>
    public ImmutableSortedDictionary<string, string> Folders { get; }

    /// <summary>
    /// Why what was handed over is no set of folders, or <see langword="null"/>. When it is set, there
    /// are no folders.
    /// </summary>
    public string? Problem { get; }

    /// <summary>Whether a folder is named.</summary>
    public bool Any => !Folders.IsEmpty;

    /// <summary>The folders as <see cref="InstallerVariable"/> holds them.</summary>
    public string InstallerValue => string.Join(Separator, Entries);

    /// <summary>The folders as a command line names them, one element for each argument.</summary>
    public IReadOnlyList<string> Arguments => [.. Entries.SelectMany(entry => new[] { Argument, entry })];

    /// <summary>Each folder as <c>VARIABLE=folder</c>, in the order of the variables' names.</summary>
    public IReadOnlyList<string> Entries => [.. Folders.Select(pair => $"{pair.Key}={pair.Value}")];

    /// <summary>
    /// The set some entries name, each <c>VARIABLE=folder</c> with a full path. One entry that cannot
    /// be used leaves none, with <see cref="Problem"/> set.
    /// </summary>
    public static AppHomes Of(IEnumerable<string> entries)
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
                return new AppHomes(None.Folders, $"'{entry}' is not a variable's name, an equals sign and a full path");
            }

            if (folders.ContainsKey(name))
            {
                return new AppHomes(None.Folders, $"'{name}' is named twice");
            }

            folders = folders.Add(name, folder);
        }

        return new AppHomes(folders, null);
    }

    /// <summary>The set the installer's variable names.</summary>
    public static AppHomes InInstallerValue(string? value) =>
        value is { Length: > 0 } ? Of(value.Split(Separator)) : None;

    /// <summary>The set a command line names, whatever the pack.</summary>
    public static AppHomes In(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var entries = new List<string>();

        for (var index = 0; index < args.Count; index++)
        {
            if (args[index] is Argument or OlderArgument)
            {
                // The argument at the end with nothing after it is a problem, and not one folder fewer.
                entries.Add(index + 1 < args.Count ? args[++index] : string.Empty);
            }
        }

        return Of(entries);
    }

    /// <summary>The set a process of a pack uses: none for the shipping pack.</summary>
    public static AppHomes For(string? packId, AppHomes handed)
    {
        ArgumentNullException.ThrowIfNull(handed);

        return StandardLocation.IsShipping(packId) ? None : handed;
    }

    /// <summary>
    /// The set a start uses: what it was handed, or else what the install's hooks wrote into its task.
    /// </summary>
    public static async Task<AppHomes> ForStartAsync(AppHomes handed, string? installRoot, string? packId)
    {
        ArgumentNullException.ThrowIfNull(handed);

        if (StandardLocation.IsShipping(packId))
        {
            return None;
        }

        return handed.Any || handed.Problem is not null || installRoot is not { Length: > 0 }
            ? handed
            : SignInTask.AppHomesIn(await SignInTask.SavedDefinitionAsync(installRoot).ConfigureAwait(false));
    }

    /// <summary>The RegisterAI a process of a pack runs.</summary>
    /// <param name="imagePath">The running image, beside which RegisterAI is.</param>
    /// <param name="packId">The pack id the process was installed from, or <see langword="null"/>.</param>
    /// <param name="homes">The folders it uses (<see cref="For"/>).</param>
    /// <param name="hookLeft">What the hook that runs it has left (<see cref="RegisterAiTool.HookLeft"/>), or <see langword="null"/> outside a hook.</param>
    /// <returns>
    /// RegisterAI as it is for the shipping pack; RegisterAI with the folders in its environment for a
    /// test pack and a build that is not installed; and one that never starts
    /// (<see cref="RefusingRegisterAi"/>) for a test pack without folders, and for folders that cannot be
    /// used or leave out a profile variable.
    /// </returns>
    public static IRegisterAi ToolFor(string? imagePath, string? packId, AppHomes homes, Func<TimeSpan>? hookLeft = null)
    {
        ArgumentNullException.ThrowIfNull(homes);

        var beside = RegisterAiTool.Beside(imagePath, hookLeft);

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

        return homes.Any ? new RegisterAiTool(beside.Executable, homes.Folders) { HookLeft = hookLeft } : beside;
    }

    /// <inheritdoc/>
    public bool Equals(AppHomes? other) =>
        other is not null
        && string.Equals(Problem, other.Problem, StringComparison.Ordinal)
        && Folders.Count == other.Folders.Count
        && Folders.All(pair => other.Folders.TryGetValue(pair.Key, out var folder) && string.Equals(folder, pair.Value, StringComparison.Ordinal));

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as AppHomes);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Problem, Folders.Count);

    /// <summary>The folders, for a message, or why there are none.</summary>
    public override string ToString() => Problem ?? (Any ? InstallerValue : "none");

    /// <summary>Letters, digits and underscores.</summary>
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
