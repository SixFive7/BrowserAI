// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Registration;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Scratch folders for the settings of every AI app RegisterAI knows, with a scratch profile
/// for apps that keep files elsewhere. Every RegisterAI, app and BrowserAI the suite starts
/// gets them. It is always the whole set, so that no test forgets an app and writes into the
/// person's own; <c>HouseRuleTests</c> holds that. Claude Code's folder is seeded as
/// onboarded.
/// </summary>
internal sealed class ScratchHomes
{
    private readonly bool _registerAiWasAsked;

    private ScratchHomes(HarnessHomes homes, bool registerAiWasAsked)
    {
        Homes = homes;
        _registerAiWasAsked = registerAiWasAsked;
    }

    /// <summary>The folders, as the product takes them.</summary>
    public HarnessHomes Homes { get; }

    /// <summary>The folders, as the environment of a RegisterAI or an app.</summary>
    public IReadOnlyDictionary<string, string> Environment => Homes.Folders;

    /// <summary>Claude Code's configuration folder.</summary>
    public string ClaudeConfig => Homes.Folders[HarnessVariables.ClaudeConfigDir];

    /// <summary>The file Claude Code keeps its user-scoped entries in.</summary>
    public string ClaudeFile => Path.Combine(ClaudeConfig, OnboardedClientConfig.FileName);

    public string CodexHome => Homes.Folders[HarnessVariables.CodexHome];

    public string DeepSeekHome => Homes.Folders[HarnessVariables.DeepSeekHome];

    /// <summary>
    /// Makes the folders below a scratch directory, for every app the payload's RegisterAI says it knows.
    /// </summary>
    public static async Task<ScratchHomes> CreateAsync(string directory) =>
        await CreateAsync(directory, await HarnessVariables.AllAsync(), registerAiWasAsked: true);

    /// <summary>
    /// The same folders for the apps the suite knows without asking, for a test that starts no
    /// RegisterAI and no app. It needs no payload.
    /// </summary>
    /// <remarks>
    /// A RegisterAI that knows one more app would write into that app's real settings with this set, so
    /// <see cref="Tool"/> refuses it.
    /// </remarks>
    public static Task<ScratchHomes> CreateWithoutAskingAsync(string directory) =>
        CreateAsync(directory, HarnessVariables.KnownToday, registerAiWasAsked: false);

    private static async Task<ScratchHomes> CreateAsync(string directory, IReadOnlyList<string> variables, bool registerAiWasAsked)
    {
        var folders = HarnessVariables.FoldersIn(Path.GetFullPath(directory), variables);
        var homes = new ScratchHomes(HarnessHomes.Of(folders.Select(pair => $"{pair.Key}={pair.Value}")), registerAiWasAsked);

        if (homes.Homes.Problem is { } problem)
        {
            throw new InvalidOperationException($"The scratch folders below '{directory}' are no set BrowserAI takes: {problem}");
        }

        _ = await OnboardedClientConfig.SeedAsync(homes.ClaudeConfig);

        return homes;
    }

    /// <summary>A RegisterAI that is started with these folders.</summary>
    public RegisterAiTool Tool(string executable)
    {
        if (!_registerAiWasAsked)
        {
            throw new InvalidOperationException(
                $"These folders were made without asking RegisterAI which apps it knows, so '{executable}' could reach an app's real settings. Make them with {nameof(CreateAsync)}.");
        }

        return new(executable, Environment);
    }

    /// <summary>Puts every folder into a child's environment block and returns the block.</summary>
    public Dictionary<string, string> In(Dictionary<string, string> block)
    {
        ArgumentNullException.ThrowIfNull(block);

        foreach (var (variable, folder) in Environment)
        {
            block[variable] = folder;
        }

        return block;
    }
}
