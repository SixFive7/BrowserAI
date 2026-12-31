// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using System.Text.RegularExpressions;
using BrowserAI.Registration;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The variables that move the settings of every AI app the payload's RegisterAI knows, so that no
/// test reads or writes a person's own settings.
/// </summary>
/// <remarks>
/// <para>
/// The set comes from <c>RegisterAI.exe describe</c> and not from a list here. BrowserAI's own call
/// names no app, so a RegisterAI that knows one more app writes that app's settings too. Each app's
/// <c>config</c> begins with the variable that moves it, as <c>%NAME%</c>.
/// </para>
/// <para>
/// An app without such a variable stops every test that asks for the set
/// (<see cref="FromDescribe"/>). The set is also tried before it is handed out: RegisterAI's
/// <c>status</c> has to name every app's file below its scratch folder (<see cref="HoldAsync"/>).
/// </para>
/// <para>
/// The profile's own variables (<see cref="AppHomes.ProfileVariables"/>) are moved as well,
/// because an app writes files of its own where they point, also when it only prints its help.
/// </para>
/// </remarks>
internal static partial class AppVariables
{
    /// <summary>Claude Code's.</summary>
    public const string ClaudeConfigDir = "CLAUDE_CONFIG_DIR";

    /// <summary>Codex's.</summary>
    public const string CodexHome = "CODEX_HOME";

    /// <summary>DeepSeek Harness's.</summary>
    public const string DeepSeekHome = "DSH_HOME";

    /// <summary>
    /// The variables of the apps the suite knows without asking. <c>describe</c> itself is started
    /// with these, and the test host sets them in its own environment (<see cref="HomeCanaries"/>).
    /// A test takes the set from <see cref="AllAsync"/> and not from here.
    /// </summary>
    public static IReadOnlyList<string> KnownToday { get; } = [ClaudeConfigDir, CodexHome, DeepSeekHome];

    /// <summary>
    /// The profile's own variables. They move no app's settings for RegisterAI, which asks Windows
    /// where the profile is.
    /// </summary>
    internal static IReadOnlySet<string> OfTheProfile { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "USERPROFILE", "HOME", "HOMEDRIVE", "HOMEPATH", "APPDATA", "LOCALAPPDATA", "ALLUSERSPROFILE", "PROGRAMDATA", "PUBLIC", "SYSTEMDRIVE", "SYSTEMROOT", "WINDIR", "TEMP", "TMP",
    };

    /// <summary>
    /// The programs of those apps, by file name. <see cref="RefuseUnlessEverythingIsMoved"/> takes
    /// a path to one of them for the start of an app.
    /// </summary>
    internal static IReadOnlyList<string> ProgramsKnownToday { get; } = ["claude.exe", "codex.exe", "dsh.cmd"];

    private static readonly SemaphoreSlim Asking = new(1, 1);
    private static (IReadOnlyList<string> Variables, IReadOnlyList<AiApp> Apps)? _answer;

    /// <summary>
    /// Throws when a process that is an app, or that starts one, would get an environment in which
    /// a variable still points at one of the person's folders.
    /// </summary>
    /// <param name="executable">What is about to be started.</param>
    /// <param name="block">Its whole environment.</param>
    /// <param name="handed">
    /// What the test itself put into that environment, which can name the app to start. Inherited
    /// variables do not count: a suite started from Claude Code has that client's path in them.
    /// </param>
    internal static void RefuseUnlessEverythingIsMoved(string executable, IReadOnlyDictionary<string, string> block, IReadOnlyDictionary<string, string>? handed = null)
    {
        if (!StartsAnApp(executable) && handed?.Values.Any(StartsAnApp) is not true)
        {
            return;
        }

        var scratch = Path.Combine(RepositoryLayout.Root.FullName, ".work") + Path.DirectorySeparatorChar;
        var folders = new Dictionary<string, string>(block, StringComparer.OrdinalIgnoreCase);
        var left = KnownToday.Concat(AppHomes.ProfileVariables)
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

    /// <summary>
    /// Every variable. RegisterAI is asked once in a run, and the answer is tried before it is
    /// handed out.
    /// </summary>
    public static async Task<IReadOnlyList<string>> AllAsync() => (await AnswerAsync()).Variables;

    /// <summary>Every app the payload's RegisterAI knows, in its order.</summary>
    public static async Task<IReadOnlyList<AiApp>> AppsAsync() => (await AnswerAsync()).Apps;

    /// <summary>
    /// The one answer of this run. A failure is not kept, or one stall would turn every later test red that needs the
    /// folders.
    /// </summary>
    private static async Task<(IReadOnlyList<string> Variables, IReadOnlyList<AiApp> Apps)> AnswerAsync()
    {
        await Asking.WaitAsync();

        try
        {
            return _answer ??= await AskAsync();
        }
        finally
        {
            _ = Asking.Release();
        }
    }

    /// <summary>
    /// The variable of each app that a <c>describe</c> document names, by the app's id. It throws
    /// when an app has none or the document names no app.
    /// </summary>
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
                    $"RegisterAI's app '{id}' names no variable of its own that moves its settings (its config reads '{config}'), so a test that starts RegisterAI would read and write the person's own. Nothing is started until {nameof(AppVariables)} knows how to move them.");
            }

            variables.Add(id, head.Groups["name"].Value);
        }

        return variables;
    }

    /// <summary>
    /// Checks that every app's file is below the folder its variable names, and throws when one is
    /// not. <paramref name="tool"/> is a RegisterAI that is started with
    /// <paramref name="folders"/>.
    /// </summary>
    internal static async Task HoldAsync(IRegisterAi tool, IReadOnlyDictionary<string, string> variables, IReadOnlyDictionary<string, string> folders)
    {
        // Every app gets a program that is not there, so that none is started. A status still names
        // the file each app's entry is in.
        var missing = Path.Combine(folders.Values.First(), "no-app-here");
        List<string> arguments = ["status", "--name", McpRegistrar.ServerName, "--timeout", "10"];

        foreach (var id in variables.Keys)
        {
            arguments.AddRange(["--harness-exe", $"{id}={Path.Combine(missing, id + ".exe")}"]);
        }

        var run = await tool.RunAsync(arguments, TestDefaults.RegisterAiWait);

        if (WhyNoAnswer(run) is { } failure)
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

    /// <summary>Why a run of RegisterAI gave no answer to read, or <see langword="null"/> when it gave one.</summary>
    internal static string? WhyNoAnswer(ToolRun run) =>
        run.Failure ?? (run.TimedOut ? $"it had not ended after {Patience.Seconds(TestDefaults.RegisterAiWait)} and was stopped" : null);

    private static async Task<(IReadOnlyList<string> Variables, IReadOnlyList<AiApp> Apps)> AskAsync()
    {
        var scratch = await ScratchRoot.CreateForAQuestionAsync("harness-variables");

        try
        {
            var described = await new RegisterAiTool(RepositoryPayload.RegisterAi, FoldersIn(scratch, KnownToday)).RunAsync(["describe"], TestDefaults.RegisterAiWait);

            if (WhyNoAnswer(described) is { } failure)
            {
                throw new InvalidOperationException($"The payload's RegisterAI could not be asked which apps it knows: {failure}. Run: pwsh -File build/payload/Get-RegisterAi.ps1 -FromLock");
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
            _ = ScratchRoot.RemoveOwned(scratch);
        }
    }

    /// <summary>
    /// Makes a folder for each app's variable, and one scratch profile, laid out as Windows does
    /// it, for the profile's own variables.
    /// </summary>
    internal static Dictionary<string, string> FoldersIn(string directory, IReadOnlyList<string> variables)
    {
        var folders = variables.ToDictionary(variable => variable, variable => Path.Combine(directory, variable), StringComparer.OrdinalIgnoreCase);
        var profile = Path.Combine(directory, "profile");

        foreach (var variable in AppHomes.ProfileVariables)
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

    /// <summary>The variable at the start of an app's <c>config</c>.</summary>
    [GeneratedRegex(@"^%(?<name>[A-Za-z_][A-Za-z0-9_]*)%\\")]
    private static partial Regex Head();
}
