// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Registration;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The apps the tests speak of, by RegisterAI's ids and names. The product has no such list,
/// and <c>NoAppIsNamedTests</c> holds that.
/// </summary>
internal static class TestApps
{
    public static AiApp ClaudeCode { get; } = new("claude-code", "Claude Code");

    public static AiApp Codex { get; } = new("codex", "Codex");

    public static AiApp DeepSeek { get; } = new("deepseek-harness", "DeepSeek Harness");

    /// <summary>An app that neither BrowserAI nor RegisterAI knows, with a long name.</summary>
    public static AiApp Unheard { get; } = new("quietly-orchestrated-assistant", "The Quietly Orchestrated Assistant for Everyday Desktop Work");

    /// <summary>The three apps RegisterAI 1.0.0 knows, in its order.</summary>
    public static IReadOnlyList<AiApp> All { get; } = [ClaudeCode, Codex, DeepSeek];

    /// <summary><see cref="Unheard"/> as <see cref="FakeRegisterAi"/> knows it, without a command for an entry.</summary>
    public static FakeHarness UnheardHarness { get; } = new(Unheard.Key, Unheard.DisplayName, @"C:\fake\clients\quietly.exe", @"C:\fake\profile\.quietly\servers.json", null);

    /// <summary>Runs RegisterAI for one app and returns its report. It throws when the run says nothing about the app.</summary>
    public static async Task<RegistrationReport> ApplyAsync(AiApp app, RegistrationIntent intent, string? image, IRegisterAi tool, ILogger logger, bool replace = false, IReadOnlyList<string>? arguments = null)
    {
        var pass = await McpRegistrar.ApplyAsync([app.Key], intent, image, tool, logger, replace, arguments);

        return pass.Clients.SingleOrDefault(client => client.Key == app.Key)?.Report
            ?? throw new InvalidOperationException($"The run said nothing about {app.DisplayName}: {pass.Problem}");
    }

    /// <summary>What a run concluded for one app.</summary>
    public static RegistrationReport For(this RegistrationPass pass, AiApp app)
    {
        ArgumentNullException.ThrowIfNull(pass);
        return pass.Clients.Single(client => client.Key == app.Key).Report;
    }

    /// <summary>What a run of RegisterAI answered about one app, or <see langword="null"/> when it answered nothing about it.</summary>
    public static ToolResult? For(this ToolDocument document, string key)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.Results.FirstOrDefault(result => string.Equals(result.App.Key, key, StringComparison.Ordinal));
    }
}
