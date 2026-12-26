// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using System.Text.RegularExpressions;
using BrowserAI.Registration;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The variables that move the settings of every AI app the payload's RegisterAI knows, worked out
/// from what that RegisterAI says of itself, so that no test ever reads or writes a person's own.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why it is worked out and not listed, 2026-12-26.</b> BrowserAI's own call names no app, so a
/// RegisterAI that learns one more writes that app's settings as well, and an arm that moved only
/// the apps somebody had thought of would write the person's own file of the new one. The set comes
/// from <c>RegisterAI.exe describe</c>: each app's <c>config</c> opens with the variable that moves it,
/// as <c>%NAME%</c>.
/// </para>
/// <para>
/// <b>It fails, and never leaves one out.</b> An app whose <c>config</c> opens with no variable, or
/// with one of the profile's own, which RegisterAI and the app find the profile by and which moves
/// nothing (<see cref="OfTheProfile"/>), stops every arm that asks for the set, by name
/// (<see cref="FromDescribe"/>). And the set is tried before it is handed out: RegisterAI's
/// <c>status</c> under a scratch folder for each variable has to name every app's file below its
/// own folder, with no app's program started (<see cref="HoldAsync"/>).
/// </para>
/// <para>
/// ⚠️ <b>And the profile's own variables beside them, for every start, since later the same day</b>
/// (<see cref="HarnessHomes.ProfileVariables"/>): an app writes files of its own where they point, a
/// start that only prints its help included. <see cref="FoldersIn"/> makes one scratch profile below
/// the set's directory for all of them, and <see cref="RefuseUnlessEverythingIsMoved"/> stands in
/// front of every client an arm starts.
/// </para>
/// </remarks>
internal static partial class HarnessVariables
{
    /// <summary>Claude Code's.</summary>
    public const string ClaudeConfigDir = "CLAUDE_CONFIG_DIR";

    /// <summary>Codex's.</summary>
    public const string CodexHome = "CODEX_HOME";

    /// <summary>DeepSeek Harness's.</summary>
    public const string DeepSeekHome = "DSH_HOME";

    /// <summary>
    /// The three known on 2026-12-26: what <c>describe</c> itself is started with, which reads no
    /// app's settings, and what the test host's own environment names from its first moment
    /// (<see cref="HomeCanaries"/>). The set an arm is handed is <see cref="AllAsync"/>, never this.
    /// </summary>
    public static IReadOnlyList<string> KnownToday { get; } = [ClaudeConfigDir, CodexHome, DeepSeekHome];

    /// <summary>
    /// The profile's own variables, which move no app's settings: RegisterAI asks Windows for the
    /// profile and does not read them.
    /// </summary>
    internal static IReadOnlySet<string> OfTheProfile { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "USERPROFILE", "HOME", "HOMEDRIVE", "HOMEPATH", "APPDATA", "LOCALAPPDATA", "ALLUSERSPROFILE", "PROGRAMDATA", "PUBLIC", "SYSTEMDRIVE", "SYSTEMROOT", "WINDIR", "TEMP", "TMP",
    };

    /// <summary>
    /// The programs of the apps known on 2026-12-26, by file name, as <c>describe</c> names them:
    /// what <see cref="RefuseUnlessEverythingIsMoved"/> takes for the start of an app.
    /// </summary>
    internal static IReadOnlyList<string> ProgramsKnownToday { get; } = ["claude.exe", "codex.exe", "dsh.cmd"];

    private static readonly Lazy<Task<(IReadOnlyList<string> Variables, IReadOnlyList<AiApp> Apps)>> Asked = new(AskAsync);

    /// <summary>
    /// Refuses to start an app, or a program that is handed one to start, whose environment leaves a
    /// folder of the person's where it is.
    /// </summary>
    /// <param name="executable">What is about to be started.</param>
    /// <param name="block">Its whole environment.</param>
    /// <param name="handed">
    /// What the arm itself put into it, where a program that starts an app is told which one. What
    /// is inherited does not count: a suite started from Claude Code has that client's path in it.
    /// </param>
    /// <exception cref="InvalidOperationException">An app would be started with a variable that names no folder below this repository's scratch.</exception>
    internal static void RefuseUnlessEverythingIsMoved(string executable, IReadOnlyDictionary<string, string> block, IReadOnlyDictionary<string, string>? handed = null)
    {
        if (!StartsAnApp(executable) && handed?.Values.Any(StartsAnApp) is not true)
        {
            return;
        }

        var scratch = Path.Combine(RepositoryLayout.Root.FullName, ".work") + Path.DirectorySeparatorChar;
        var folders = new Dictionary<string, string>(block, StringComparer.OrdinalIgnoreCase);
        var left = KnownToday.Concat(HarnessHomes.ProfileVariables)
            .Where(variable => !folders.TryGetValue(variable, out var folder) || !Path.GetFullPath(folder).StartsWith(scratch, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (left.Count > 0)
        {
            throw new InvalidOperationException(
                $"'{executable}' is an AI app, or starts one, and {string.Join(", ", left)} would name folders of the person at this machine, where it writes files of its own. Nothing was started. Hand it {nameof(ScratchHomes)}.{nameof(ScratchHomes.Environment)}.");
        }
    }

    /// <summary>Whether a text is the path of an app's program.</summary>
    private static bool StartsAnApp(string path) =>
        path.IndexOfAny(Path.GetInvalidPathChars()) < 0
        && ProgramsKnownToday.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Every variable, asked of the payload's RegisterAI once in a run and tried before it is handed out.</summary>
    /// <returns>The variables, by name.</returns>
    /// <exception cref="InvalidOperationException">An app yields none, or its file does not move with it.</exception>
    public static async Task<IReadOnlyList<string>> AllAsync() => (await Asked.Value).Variables;

    /// <summary>Every app the payload's RegisterAI knows, in its order, from the same question.</summary>
    /// <returns>The apps, by id and name.</returns>
    public static async Task<IReadOnlyList<AiApp>> AppsAsync() => (await Asked.Value).Apps;

    /// <summary>The variable of each app a <c>describe</c> document names.</summary>
    /// <param name="described">The document.</param>
    /// <returns>The variable for each app's id.</returns>
    /// <exception cref="InvalidOperationException">An app yields none, or the document names no app.</exception>
    internal static IReadOnlyDictionary<string, string> FromDescribe(string described)
    {
        using var document = JsonDocument.Parse(described);

        if (!document.RootElement.TryGetProperty("harnesses", out var harnesses) || harnesses.ValueKind is not JsonValueKind.Array || harnesses.GetArrayLength() is 0)
        {
            throw new InvalidOperationException("RegisterAI's describe names no app under 'harnesses', so which variables keep the suite away from a person's own settings is not known, and nothing is started.");
        }

        var variables = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var harness in harnesses.EnumerateArray())
        {
            var id = harness.GetProperty("id").GetString()!;
            var config = harness.TryGetProperty("config", out var written) && written.ValueKind is JsonValueKind.String ? written.GetString()! : string.Empty;

            if (Head().Match(config) is not { Success: true } head || OfTheProfile.Contains(head.Groups["name"].Value))
            {
                throw new InvalidOperationException(
                    $"RegisterAI's app '{id}' names no variable of its own that moves its settings (its config reads '{config}'), so a test that starts RegisterAI would read and write the person's own. Nothing is started until {nameof(HarnessVariables)} knows how to move them.");
            }

            variables.Add(id, head.Groups["name"].Value);
        }

        return variables;
    }

    /// <summary>Holds that every app's file is below the folder its variable names.</summary>
    /// <param name="tool">RegisterAI, started with <paramref name="folders"/>.</param>
    /// <param name="variables">The variable of each app.</param>
    /// <param name="folders">The scratch folder of each variable.</param>
    /// <returns>The check.</returns>
    /// <exception cref="InvalidOperationException">An app's file is elsewhere, or RegisterAI does not say where it is.</exception>
    internal static async Task HoldAsync(IRegisterAi tool, IReadOnlyDictionary<string, string> variables, IReadOnlyDictionary<string, string> folders)
    {
        // A program that is not there for every app, so that none is started: a status then still
        // names the file each app's entry is in.
        var missing = Path.Combine(folders.Values.First(), "no-app-here");
        List<string> arguments = ["status", "--name", McpRegistrar.ServerName, "--timeout", "10"];

        foreach (var id in variables.Keys)
        {
            arguments.AddRange(["--harness-exe", $"{id}={Path.Combine(missing, id + ".exe")}"]);
        }

        var run = await tool.RunAsync(arguments, McpRegistrar.ToolBudget);

        if (run.Failure is { } failure)
        {
            throw new InvalidOperationException($"RegisterAI at '{tool.Executable}' could not be asked where the apps' settings are: {failure}");
        }

        using var document = JsonDocument.Parse(run.Output);

        var places = document.RootElement.GetProperty("results").EnumerateArray()
            .ToDictionary(result => result.GetProperty("harness").GetString()!, result => result.GetProperty("config").GetString(), StringComparer.Ordinal);

        foreach (var (id, variable) in variables)
        {
            var folder = folders[variable];

            if (!places.TryGetValue(id, out var place) || place is null || !place.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"RegisterAI says the settings of '{id}' are in '{place ?? "<not said>"}' with {variable} at '{folder}', so that variable does not keep the suite away from the person's own. Nothing is started.");
            }
        }
    }

    private static async Task<(IReadOnlyList<string> Variables, IReadOnlyList<AiApp> Apps)> AskAsync()
    {
        // As composed and never swept, for the reason SuiteEnvironment's own question gives: this
        // may be the first thing a child test host asks.
        var scratch = Path.Combine(ScratchRoot.PathAsComposed, $"harness-variables-{Guid.NewGuid():N}");

        try
        {
            var described = await new RegisterAiTool(RepositoryPayload.RegisterAi, FoldersIn(scratch, KnownToday)).RunAsync(["describe"], McpRegistrar.ToolBudget);

            if (described.Failure is { } failure)
            {
                throw new InvalidOperationException($"The payload's RegisterAI could not be asked which apps it knows: {failure}. Run: pwsh -File build/Get-RegisterAi.ps1");
            }

            var variables = FromDescribe(described.Output);
            var all = KnownToday.Union(variables.Values, StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
            var folders = FoldersIn(scratch, all);

            await HoldAsync(new RegisterAiTool(RepositoryPayload.RegisterAi, folders), variables, folders);

            using var document = JsonDocument.Parse(described.Output);

            return (all, [.. document.RootElement.GetProperty("harnesses").EnumerateArray().Select(static app => new AiApp(app.GetProperty("id").GetString()!, app.GetProperty("name").GetString()!))]);
        }
        finally
        {
            _ = ScratchDirectory.RemoveTree(scratch);
        }
    }

    /// <summary>
    /// A folder below a directory for each app's variable, and one scratch profile there for the
    /// profile's own, laid out as Windows lays one out. All of them are made.
    /// </summary>
    /// <param name="directory">The scratch directory.</param>
    /// <param name="variables">The apps' variables.</param>
    /// <returns>The folder of each variable.</returns>
    internal static Dictionary<string, string> FoldersIn(string directory, IReadOnlyList<string> variables)
    {
        var folders = variables.ToDictionary(variable => variable, variable => Path.Combine(directory, variable), StringComparer.OrdinalIgnoreCase);
        var profile = Path.Combine(directory, "profile");

        foreach (var variable in HarnessHomes.ProfileVariables)
        {
            folders.Add(variable, variable switch
            {
                "APPDATA" => Path.Combine(profile, "AppData", "Roaming"),
                "LOCALAPPDATA" => Path.Combine(profile, "AppData", "Local"),
                "TEMP" or "TMP" => Path.Combine(profile, "AppData", "Local", "Temp"),
                _ => profile,
            });
        }

        foreach (var folder in folders.Values)
        {
            _ = Directory.CreateDirectory(folder);
        }

        return folders;
    }

    /// <summary>The variable at the head of an app's <c>config</c>.</summary>
    [GeneratedRegex(@"^%(?<name>[A-Za-z_][A-Za-z0-9_]*)%\\")]
    private static partial Regex Head();
}
