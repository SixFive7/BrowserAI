// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Registration;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The apps the suite's arms speak of, by RegisterAI's ids and names, and a run of the registrar
/// for one of them.
/// </summary>
/// <remarks>
/// <b>The suite's own list, and the product has none</b> since 2026-12-26:
/// <c>NoAppIsNamedTests</c> holds that no file of the registration path names an app.
/// </remarks>
internal static class TestApps
{
    /// <summary>Claude Code.</summary>
    public static AiApp ClaudeCode { get; } = new("claude-code", "Claude Code");

    /// <summary>Codex.</summary>
    public static AiApp Codex { get; } = new("codex", "Codex");

    /// <summary>DeepSeek Harness.</summary>
    public static AiApp DeepSeek { get; } = new("deepseek-harness", "DeepSeek Harness");

    /// <summary>An app no version of BrowserAI or RegisterAI has heard of, with a long name.</summary>
    public static AiApp Unheard { get; } = new("quietly-orchestrated-assistant", "The Quietly Orchestrated Assistant for Everyday Desktop Work");

    /// <summary>The three RegisterAI 1.0.0 knows, in its order.</summary>
    public static IReadOnlyList<AiApp> All { get; } = [ClaudeCode, Codex, DeepSeek];

    /// <summary><see cref="Unheard"/> as <see cref="FakeRegisterAi"/> knows it: with no command of its own for an entry.</summary>
    public static FakeHarness UnheardHarness { get; } = new(Unheard.Key, Unheard.DisplayName, @"C:\fake\clients\quietly.exe", @"C:\fake\profile\.quietly\servers.json", null);

    /// <summary>One run of RegisterAI that names one app, and what it concluded for it.</summary>
    /// <param name="app">The app.</param>
    /// <param name="intent">What asks for the run.</param>
    /// <param name="image">The image that decides the command.</param>
    /// <param name="tool">RegisterAI.</param>
    /// <param name="logger">Where the run reports.</param>
    /// <param name="replace">Whether an entry that matches is rewritten.</param>
    /// <param name="arguments">The command's arguments, or null for the target's own.</param>
    /// <returns>The app's report; a run that says nothing about it throws with why.</returns>
    public static async Task<RegistrationReport> ApplyAsync(AiApp app, RegistrationIntent intent, string? image, IRegisterAi tool, ILogger logger, bool replace = false, IReadOnlyList<string>? arguments = null)
    {
        var pass = await McpRegistrar.ApplyAsync([app.Key], intent, image, tool, logger, replace, arguments);

        return pass.Clients.SingleOrDefault(client => client.Key == app.Key)?.Report
            ?? throw new InvalidOperationException($"The run said nothing about {app.DisplayName}: {pass.Problem}");
    }

    /// <summary>What a pass concluded for one app.</summary>
    /// <param name="pass">The pass.</param>
    /// <param name="app">The app.</param>
    /// <returns>Its report.</returns>
    public static RegistrationReport For(this RegistrationPass pass, AiApp app)
    {
        ArgumentNullException.ThrowIfNull(pass);
        return pass.Clients.Single(client => client.Key == app.Key).Report;
    }
}
