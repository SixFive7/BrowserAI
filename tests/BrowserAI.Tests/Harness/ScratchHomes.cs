// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Registration;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Scratch folders for the settings of every AI app the payload's RegisterAI knows, made below one
/// directory: what every RegisterAI, every app and every BrowserAI the suite starts is handed.
/// </summary>
/// <remarks>
/// <b>Always the whole set</b> (<see cref="HarnessVariables.AllAsync"/>), and made here alone, so an
/// arm cannot hand over one app's folder and forget another's.
/// <see cref="HouseRuleTests.EveryScratchClientConfigurationIsSeededAsOnboardedBeforeTheClientRuns"/>
/// holds that. Claude Code's is seeded as an onboarded configuration (<see cref="OnboardedClientConfig"/>).
/// </remarks>
internal sealed class ScratchHomes
{
    private ScratchHomes(HarnessHomes homes) => Homes = homes;

    /// <summary>The folders, as the product takes them.</summary>
    public HarnessHomes Homes { get; }

    /// <summary>The folders as the environment of a RegisterAI or an app.</summary>
    public IReadOnlyDictionary<string, string> Environment => Homes.Folders;

    /// <summary>Claude Code's configuration folder.</summary>
    public string ClaudeConfig => Homes.Folders[HarnessVariables.ClaudeConfigDir];

    /// <summary>The file Claude Code keeps its user-scoped entries in.</summary>
    public string ClaudeFile => Path.Combine(ClaudeConfig, OnboardedClientConfig.FileName);

    /// <summary>Codex's home.</summary>
    public string CodexHome => Homes.Folders[HarnessVariables.CodexHome];

    /// <summary>DeepSeek Harness's home.</summary>
    public string DeepSeekHome => Homes.Folders[HarnessVariables.DeepSeekHome];

    /// <summary>Makes the folders.</summary>
    /// <param name="directory">The scratch directory they are made below.</param>
    /// <returns>The set.</returns>
    public static async Task<ScratchHomes> CreateAsync(string directory)
    {
        var entries = new List<string>();

        foreach (var variable in await HarnessVariables.AllAsync())
        {
            entries.Add($"{variable}={Directory.CreateDirectory(Path.Combine(directory, variable)).FullName}");
        }

        var homes = new ScratchHomes(HarnessHomes.Of(entries));

        if (homes.Homes.Problem is { } problem)
        {
            throw new InvalidOperationException($"The scratch folders below '{directory}' are no set BrowserAI takes: {problem}");
        }

        _ = await OnboardedClientConfig.SeedAsync(homes.ClaudeConfig);

        return homes;
    }

    /// <summary>A RegisterAI that is started with these folders.</summary>
    /// <param name="executable">The RegisterAI.</param>
    /// <returns>The tool.</returns>
    public RegisterAiTool Tool(string executable) => new(executable, Environment);

    /// <summary>Puts every folder into an environment block that is handed to a child.</summary>
    /// <param name="block">The block.</param>
    /// <returns>The same block.</returns>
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
