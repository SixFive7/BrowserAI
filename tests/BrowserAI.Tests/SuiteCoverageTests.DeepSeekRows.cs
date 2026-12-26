// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>The clearance's thirteenth reading: the lines about BrowserAI in DeepSeek Harness's own settings.</summary>
internal sealed partial class SuiteCoverageTests
{
    /// <summary>The heading the thirteenth reading stands under.</summary>
    private const string DeepSeekRowsHeading = "--- ~/.dsh, the lines naming browserai in cordis.patch.yml and profiles/desktop/cordis.patch.yml ---";

    /// <summary>
    /// The clearance names every line about BrowserAI in the user's own DeepSeek Harness settings,
    /// so that a run which leaves one behind or takes one away is a difference, and it names
    /// nothing else of those files.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-12-26 for RegisterAI 1.0.0</b>, which BrowserAI calls without naming an app
    /// since that day: a run that started one with the person's own home would write a row into
    /// <c>~/.dsh/cordis.patch.yml</c>, and no reading looked at it.
    /// </para>
    /// <para>
    /// <b>Driven against a scratch profile</b>, whose files each step writes whole: the real files
    /// are never written, by this arm or by the script. <c>DSH_HOME</c> names another folder with
    /// another file in it, because a gate's own environment may hold one, and the files a run must
    /// not change are the ones under the profile. Red against the script without the reading,
    /// which gave no line of it, so that both changes compared equal.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheClearanceNamesEveryLineAboutBrowserAiInDeepSeekHarnessesOwnSettings()
    {
        const string Home = "cordis.patch.yml";
        const string Desktop = "profiles/desktop/cordis.patch.yml";
        const string Theirs = "- { id: theirs, name: '@deepseek-ai/dsh-mcp-client', config: { serverName: theirs, env: { A_NAME_OF_THEIRS: secret } } }\n";
        const string Row = """- { id: browserai, config: { serverName: browserai, command: "C:\\somewhere\\BrowserAI.exe", args: ["--mcp"] } }""";

        using var profile = await ScratchDirectory.CreateAsync("clearance-dsh");
        using var elsewhere = await ScratchDirectory.CreateAsync("clearance-dsh-other");

        var folder = Path.Combine(profile.Path, ".dsh");

        await File.WriteAllTextAsync(Path.Combine(elsewhere.Path, Home), "- { id: browserai-elsewhere }\n");

        // Neither file.
        await Assert.That(await readingAsync()).IsEqualTo($"  {Home}: ABSENT\n  {Desktop}: ABSENT");

        // The person's own rows, and none about BrowserAI.
        _ = Directory.CreateDirectory(Path.Combine(folder, "profiles", "desktop"));
        await File.WriteAllTextAsync(Path.Combine(folder, Home), Theirs);
        await File.WriteAllTextAsync(Path.Combine(folder, "profiles", "desktop", Home), Theirs);

        var before = await readingAsync();

        await Assert.That(before).IsEqualTo($"  {Home}: no line naming browserai\n  {Desktop}: no line naming browserai");

        // A row left behind by a run, in the file RegisterAI writes.
        await File.WriteAllTextAsync(Path.Combine(folder, Home), Theirs + Row + "\n");

        var left = await readingAsync();

        await Assert.That(left).IsEqualTo($"  {Home}: {Row}\n  {Desktop}: no line naming browserai");

        // Everything around it moves, which is no change a run made.
        await File.WriteAllTextAsync(Path.Combine(folder, Home), Row + "\r\n" + Theirs + Theirs.Replace("theirs", "others", StringComparison.Ordinal));
        await Assert.That(await readingAsync()).IsEqualTo(left);

        // The program's path moves: a run that wrote its own scratch install into the row.
        await File.WriteAllTextAsync(Path.Combine(folder, Home), Theirs + Row.Replace("somewhere", "scratch", StringComparison.Ordinal) + "\n");
        await Assert.That(await readingAsync()).IsNotEqualTo(left);

        // Broken over several lines, as the app writes it, and in the desktop app's own file.
        await File.WriteAllTextAsync(Path.Combine(folder, Home), Theirs);
        await File.WriteAllTextAsync(
            Path.Combine(folder, "profiles", "desktop", Home),
            Theirs + "- id: browserai\n  config:\n    serverName: browserai\n    command: C:\\somewhere\\BrowserAI.exe\n    toolCallTimeoutMs: 60000\n");

        await Assert.That(await readingAsync()).IsEqualTo(string.Join(
            "\n",
            $"  {Home}: no line naming browserai",
            $"  {Desktop}: - id: browserai",
            $"  {Desktop}: serverName: browserai",
            $"  {Desktop}: command: C:\\somewhere\\BrowserAI.exe"));

        // One taken away again, which is the other half of what a run can do.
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
                    [HarnessVariables.DeepSeekHome] = elsewhere.Path,
                });

            try
            {
                var lines = await File.ReadAllLinesAsync(snapshot);

                // The person's own text is nowhere in the snapshot.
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
