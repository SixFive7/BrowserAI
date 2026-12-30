// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Runtime;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A payload whose Node and <c>browsers.json</c> are the real ones and whose <c>cli.js</c> is a script of the test, so that
/// <see cref="NodeInstallerRun"/> runs whole, its preparation included, and downloads nothing.
/// </summary>
internal static class ScriptedPayload
{
    /// <summary>Lays the payload down in a folder.</summary>
    /// <param name="root">The payload's folder, which is made.</param>
    /// <param name="script">What stands in Playwright's place.</param>
    public static async Task<PayloadLayout> CreateAsync(string root, string script)
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var payload = new PayloadLayout(root);

        _ = Directory.CreateDirectory(Path.GetDirectoryName(payload.PlaywrightMcpCli)!);
        await PathAliases.JunctionAsync(Path.GetDirectoryName(payload.NodeExecutable)!, Path.GetDirectoryName(RepositoryPayload.Layout.NodeExecutable)!);
        await File.WriteAllTextAsync(payload.PlaywrightMcpCli, script);

        // They are there, as in a whole payload, and the test's own script loads none of them.
        foreach (var loaded in payload.PlaywrightFiles)
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(loaded)!);
            await File.WriteAllTextAsync(loaded, "{}");
        }

        await File.WriteAllBytesAsync(payload.BrowsersManifest, await File.ReadAllBytesAsync(RepositoryPayload.Layout.BrowsersManifest));

        return payload;
    }

    /// <summary>A script that brings folders with their markers into the browsers root, as an install that succeeds does.</summary>
    /// <param name="directories">The folders, by their names in the browsers root.</param>
    public static string Bringing(IEnumerable<string> directories) =>
        $$"""
        const fs = require('node:fs');
        const path = require('node:path');
        for (const name of [{{string.Join(", ", directories.Select(static name => $"'{name}'"))}}]) {
          const directory = path.join(process.env.PLAYWRIGHT_BROWSERS_PATH, name);
          fs.mkdirSync(directory, { recursive: true });
          fs.writeFileSync(path.join(directory, '{{BrowsersManifest.InstallationCompleteMarker}}'), '');
        }
        """;
}
