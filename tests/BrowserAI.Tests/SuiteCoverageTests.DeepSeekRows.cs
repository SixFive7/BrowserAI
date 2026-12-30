// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>The clearance snapshot's reading of the rows about BrowserAI in DeepSeek Harness's own settings.</summary>
internal sealed partial class SuiteCoverageTests
{
    private const string DeepSeekRowsHeading = "--- ~/.dsh, the rows naming browserai in cordis.patch.yml and profiles/desktop/cordis.patch.yml ---";

    /// <summary>
    /// The clearance names every row about BrowserAI in the user's own DeepSeek Harness settings,
    /// so that a run which leaves one behind, takes one away or changes a setting in it shows as a
    /// difference, and it names nothing else of those files.
    /// </summary>
    /// <remarks>
    /// RegisterAI 1.0.0 writes a row into <c>~/.dsh/cordis.patch.yml</c>, so a run that starts it
    /// with the user's own home changes that file. Driven against a scratch profile.
    /// <c>DSH_HOME</c> names another folder with another file in it, because a gate's environment
    /// may hold one, and the files a run must not change are the ones under the profile.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task TheClearanceNamesEveryRowAboutBrowserAiInDeepSeekHarnessesOwnSettings()
    {
        const string Home = "cordis.patch.yml";
        const string Desktop = "profiles/desktop/cordis.patch.yml";
        const string Theirs = """
            - { id: theirs, name: '@deepseek-ai/dsh-mcp-client', config: { serverName: theirs, env: { A_NAME_OF_THEIRS: secret } } }
            - { id: browserai-dev, config: { serverName: "browserai.dev", args: ['C:/Source/BrowserAI'], env: { A_NAME_OF_THEIRS: secret } } }
            - id: theirs-too
              # id: browserai
              config:
                # serverName: browserai
                serverName: theirs-too
                env: { A_NAME_OF_THEIRS: secret }

            """;
        const string Row = """- { id: browserai, config: { serverName: browserai, command: "C:\\somewhere\\BrowserAI.exe", args: ["--mcp"] } }""";

        using var profile = await ScratchDirectory.CreateAsync("clearance-dsh");
        using var elsewhere = await ScratchDirectory.CreateAsync("clearance-dsh-other");

        var folder = Path.Combine(profile.Path, ".dsh");

        await File.WriteAllTextAsync(Path.Combine(elsewhere.Path, Home), "- { id: browserai-elsewhere }\n");

        // Neither file.
        await Assert.That(await readingAsync()).IsEqualTo($"  {Home}: ABSENT\n  {Desktop}: ABSENT");

        // The user's own rows, and none about BrowserAI.
        _ = Directory.CreateDirectory(Path.Combine(folder, "profiles", "desktop"));
        await File.WriteAllTextAsync(Path.Combine(folder, Home), Theirs);
        await File.WriteAllTextAsync(Path.Combine(folder, "profiles", "desktop", Home), Theirs);

        var before = await readingAsync();

        await Assert.That(before).IsEqualTo($"  {Home}: no row naming browserai\n  {Desktop}: no row naming browserai");

        // A row left behind by a run, in the file RegisterAI writes.
        await File.WriteAllTextAsync(Path.Combine(folder, Home), Theirs + Row + "\n");

        var left = await readingAsync();

        await Assert.That(left).IsEqualTo($"  {Home}: {Row}\n  {Desktop}: no row naming browserai");

        // Everything around it changes, and the reading stays the same.
        await File.WriteAllTextAsync(Path.Combine(folder, Home), Row + "\r\n" + Theirs + Theirs.Replace("theirs", "others", StringComparison.Ordinal));
        await Assert.That(await readingAsync()).IsEqualTo(left);

        // The program's path moves: a run that wrote its own scratch install into the row.
        await File.WriteAllTextAsync(Path.Combine(folder, Home), Theirs + Row.Replace("somewhere", "scratch", StringComparison.Ordinal) + "\n");
        await Assert.That(await readingAsync()).IsNotEqualTo(left);

        // Broken over several lines, as the app writes it, and in the desktop app's own file. The user's own row stands on
        // both sides of it.
        const string Broken = "- id: browserai\n  config:\n    serverName: browserai\n    command: C:\\somewhere\\BrowserAI.exe\n    args:\n      - --mcp\n    toolCallTimeoutMs: 60000\n";

        await File.WriteAllTextAsync(Path.Combine(folder, Home), Theirs);
        await File.WriteAllTextAsync(Path.Combine(folder, "profiles", "desktop", Home), Theirs + Broken + Theirs);

        await Assert.That(await readingAsync()).IsEqualTo(string.Join(
            "\n",
            $"  {Home}: no row naming browserai",
            $"  {Desktop}: - id: browserai",
            $"  {Desktop}:   config:",
            $"  {Desktop}:     serverName: browserai",
            $"  {Desktop}:     command: C:\\somewhere\\BrowserAI.exe",
            $"  {Desktop}:     args:",
            $"  {Desktop}:       - --mcp",
            $"  {Desktop}:     toolCallTimeoutMs: 60000"));

        // An empty line and a comment do not end the row, and a setting that moves to another level is a change.
        const string Timeout = "    toolCallTimeoutMs: 60000";
        var apart = Broken.Replace(Timeout, "\n# as long as it takes\n" + Timeout, StringComparison.Ordinal);
        var readings = new List<string>();

        foreach (var row in (string[])[apart, apart.Replace("60000", "10000", StringComparison.Ordinal), apart.Replace(Timeout, Timeout[2..], StringComparison.Ordinal)])
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "profiles", "desktop", Home), Theirs + row + Theirs);
            readings.Add(await readingAsync());
        }

        await Assert.That(readings[0]).EndsWith($"\n  {Desktop}: # as long as it takes\n  {Desktop}: {Timeout}");
        await Assert.That(readings.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(readings.Count);

        await File.WriteAllTextAsync(Path.Combine(folder, "profiles", "desktop", Home), Theirs + Broken + Theirs);

        // One setting changes, on a line that does not name BrowserAI. The same row stands in the other file, inside
        // a list of a row of the user's.
        await File.WriteAllTextAsync(
            Path.Combine(folder, Home),
            "- id: group\n  config:\n    - id: theirs\n      secret: a\n    " + Broken.TrimEnd('\n').Replace("\n", "\n    ", StringComparison.Ordinal).Replace("60000", "10000", StringComparison.Ordinal) + "\n    - id: theirs\n      secret: b\n");

        var changed = await readingAsync();

        await Assert.That(changed).Contains($"  {Home}:         toolCallTimeoutMs: 10000\n  {Desktop}: - id: browserai");

        // The rows are taken away again.
        await File.WriteAllTextAsync(Path.Combine(folder, Home), Theirs);
        await File.WriteAllTextAsync(Path.Combine(folder, "profiles", "desktop", Home), Theirs);
        await Assert.That(await readingAsync()).IsEqualTo(before);

        async Task<string> readingAsync()
        {
            var tag = $"suite-dsh-{Guid.NewGuid():N}";
            var snapshot = Path.Combine(RepositoryLayout.Root.FullName, ".work", "clearance", $"{tag}.txt");

            await RunTheClearanceScriptAsync(
                ["-Tag", tag],
                new Dictionary<string, string?>
                {
                    ["USERPROFILE"] = profile.Path,
                    ["APPDATA"] = Path.Combine(profile.Path, "AppData", "Roaming"),
                    [AppVariables.DeepSeekHome] = elsewhere.Path,
                });

            try
            {
                var lines = await File.ReadAllLinesAsync(snapshot);

                // The user's own text is nowhere in the snapshot.
                await Assert.That(lines.Any(line => line.Contains("OF_THEIRS", StringComparison.Ordinal) || line.Contains("secret", StringComparison.Ordinal))).IsFalse();

                return string.Join(
                    "\n",
                    lines.SkipWhile(line => line != DeepSeekRowsHeading).Skip(1).TakeWhile(line => line.StartsWith("  ", StringComparison.Ordinal)));
            }
            finally
            {
                File.Delete(snapshot);
            }
        }
    }
}
