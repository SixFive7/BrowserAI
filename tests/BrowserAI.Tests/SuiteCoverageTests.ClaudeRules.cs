// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>The clearance snapshot's reading of the permission rules about BrowserAI in Claude Code's own settings.</summary>
internal sealed partial class SuiteCoverageTests
{
    private const string ClaudeRulesHeading = "--- ~/.claude/settings.json, the permission rules naming mcp__browserai ---";

    /// <summary>
    /// The clearance names every permission rule about BrowserAI in the user's own Claude Code
    /// settings, so that a run which leaves one behind or takes one away shows as a difference,
    /// and it names nothing else of that file.
    /// </summary>
    /// <remarks>
    /// RegisterAI 1.0.0 writes the rule <c>mcp__browserai__*</c> into the user's
    /// <c>settings.json</c> and takes it out again, so a run that starts it with the user's own
    /// home changes that file. Driven against a scratch profile. <c>CLAUDE_CONFIG_DIR</c> names
    /// another folder with another file in it, because a gate's environment may hold one, and
    /// the file a run must not change is the one under the profile.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task TheClearanceNamesEveryRuleAboutBrowserAiInClaudeCodesOwnSettings()
    {
        using var profile = await ScratchDirectory.CreateAsync("clearance-claude-rules");
        using var elsewhere = await ScratchDirectory.CreateAsync("clearance-claude-rules-other");

        var settings = Path.Combine(Directory.CreateDirectory(Path.Combine(profile.Path, ".claude")).FullName, "settings.json");

        await File.WriteAllTextAsync(Path.Combine(elsewhere.Path, "settings.json"), """{ "permissions": { "allow": ["mcp__browserai__elsewhere"] } }""");

        // No file at all.
        await Assert.That(await readingAsync()).IsEqualTo("  ~/.claude/settings.json ABSENT");

        // The user's own rules, and none about BrowserAI: a server whose name only begins the same
        // way is another server.
        await File.WriteAllTextAsync(settings, settingsWith(allow: string.Empty, model: "one"));

        var before = await readingAsync();

        await Assert.That(before).IsEqualTo("  no rule naming mcp__browserai");

        // A rule left behind by a run.
        await File.WriteAllTextAsync(settings, settingsWith(allow: "\"mcp__browserai__*\", ", model: "one"));

        var left = await readingAsync();

        await Assert.That(left).IsEqualTo("  allow: mcp__browserai__*");

        // Everything around it changes, and the reading stays the same.
        await File.WriteAllTextAsync(settings, settingsWith(allow: "\"mcp__browserai__*\", ", model: "two"));
        await Assert.That(await readingAsync()).IsEqualTo(left);

        // Every list and every shape of the rule, each as the file has it, in the file's order.
        await File.WriteAllTextAsync(
            settings,
            """
            {
              "permissions": {
                "deny": ["mcp__browserai", "Bash(curl:*)"],
                "allow": ["mcp__browserai__browser_navigate", "mcp__browserai__*"],
                "ask": ["mcp__browserai__browser_run_code_unsafe", "mcp__*"]
              }
            }
            """);

        await Assert.That(await readingAsync()).IsEqualTo(string.Join(
            "\n",
            "  allow: mcp__browserai__browser_navigate",
            "  allow: mcp__browserai__*",
            "  ask: mcp__browserai__browser_run_code_unsafe",
            "  deny: mcp__browserai"));

        // The rule is taken away again.
        await File.WriteAllTextAsync(settings, settingsWith(allow: string.Empty, model: "two"));
        await Assert.That(await readingAsync()).IsEqualTo(before);

        // A file that is no JSON says so, and quotes none of it.
        await File.WriteAllTextAsync(settings, """{ "env": { "A_NAME_OF_THEIRS": tr""");

        var broken = await readingAsync();

        await Assert.That(broken).IsEqualTo("  UNREADABLE: it is not JSON");

        async Task<string> readingAsync()
        {
            var tag = $"suite-claude-rules-{Guid.NewGuid():N}";
            var snapshot = Path.Combine(RepositoryLayout.Root.FullName, ".work", "clearance", $"{tag}.txt");

            await RunTheClearanceScriptAsync(
                ["-Tag", tag],
                new Dictionary<string, string?>
                {
                    ["USERPROFILE"] = profile.Path,
                    ["APPDATA"] = Path.Combine(profile.Path, "AppData", "Roaming"),
                    ["CLAUDE_CONFIG_DIR"] = elsewhere.Path,
                });

            try
            {
                var lines = await File.ReadAllLinesAsync(snapshot);

                // The user's own text is nowhere in the snapshot.
                await Assert.That(lines.Any(line => line.Contains("OF_THEIRS", StringComparison.Ordinal) || line.Contains("WebSearch", StringComparison.Ordinal))).IsFalse();

                return string.Join(
                    "\n",
                    lines.SkipWhile(line => line != ClaudeRulesHeading).Skip(1).TakeWhile(line => line.StartsWith("  ", StringComparison.Ordinal)));
            }
            finally
            {
                File.Delete(snapshot);
            }
        }

        static string settingsWith(string allow, string model) =>
            $$"""
            {
              "model": "{{model}}",
              "env": { "A_NAME_OF_THEIRS": "a value of theirs {{model}}" },
              "permissions": {
                "allow": [{{allow}}"WebSearch", "mcp__browserai2__*"],
                "deny": []
              }
            }
            """;
    }
}
