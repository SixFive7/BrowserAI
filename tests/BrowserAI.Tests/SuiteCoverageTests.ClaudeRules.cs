// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>The clearance's twelfth reading: the permission rules about BrowserAI in Claude Code's own settings.</summary>
internal sealed partial class SuiteCoverageTests
{
    /// <summary>The heading the twelfth reading stands under.</summary>
    private const string ClaudeRulesHeading = "--- ~/.claude/settings.json, the permission rules naming mcp__browserai ---";

    /// <summary>
    /// The clearance names every permission rule about BrowserAI in the user's own Claude Code
    /// settings, so that a run which leaves one behind or takes one away is a difference, and it
    /// names nothing else of that file.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-12-25 for RegisterAI 1.0.0</b>, whose register writes the rule
    /// <c>mcp__browserai__*</c> into the user's <c>settings.json</c> and whose unregister takes it
    /// out. A run that started one with the person's own home would change that file, and no
    /// reading looked at it.
    /// </para>
    /// <para>
    /// <b>Driven against a scratch profile</b>, whose file each step writes whole: the real file is
    /// never written, by this arm or by the script. <c>CLAUDE_CONFIG_DIR</c> names another folder
    /// with another file in it, because a gate's own environment may hold one, and the file a run
    /// must not change is the one under the profile. Red against the script without the reading,
    /// which gave no line of it, so that both changes compared equal.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheClearanceNamesEveryRuleAboutBrowserAiInClaudeCodesOwnSettings()
    {
        using var profile = await ScratchDirectory.CreateAsync("clearance-claude-rules");
        using var elsewhere = await ScratchDirectory.CreateAsync("clearance-claude-rules-other");

        var settings = Path.Combine(Directory.CreateDirectory(Path.Combine(profile.Path, ".claude")).FullName, "settings.json");

        await File.WriteAllTextAsync(Path.Combine(elsewhere.Path, "settings.json"), """{ "permissions": { "allow": ["mcp__browserai__elsewhere"] } }""");

        // No file at all.
        await Assert.That(await readingAsync()).IsEqualTo("  ~/.claude/settings.json ABSENT");

        // The person's own rules, and none about BrowserAI: a server whose name only begins the
        // same way is another server.
        await File.WriteAllTextAsync(settings, settingsWith(allow: string.Empty, model: "one"));

        var before = await readingAsync();

        await Assert.That(before).IsEqualTo("  no rule naming mcp__browserai");

        // A rule left behind by a run.
        await File.WriteAllTextAsync(settings, settingsWith(allow: "\"mcp__browserai__*\", ", model: "one"));

        var left = await readingAsync();

        await Assert.That(left).IsEqualTo("  allow: mcp__browserai__*");

        // Everything around it moves, which is no change a run made.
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

        // One taken away again, which is the other half of what a run can do.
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

                // The person's own text is nowhere in the snapshot, whatever the reading made of it.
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
