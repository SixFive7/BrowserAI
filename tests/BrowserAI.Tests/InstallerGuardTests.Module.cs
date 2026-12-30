// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.RegularExpressions;
using BrowserAI.Runtime;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// What the module that is loaded before Playwright's installer lets out. These tests change nothing of this process, so
/// they run beside others.
/// </summary>
internal sealed partial class InstallerGuardTests
{
    /// <summary>Whatever runs in the installer's process, no request goes out to another site or past the module.</summary>
    /// <remarks>A script stands in the installer's place, on the payload's own Node.</remarks>
    [Test]
    public async Task NoOtherRequestLeavesTheInstaller()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var scratch = await ScratchDirectory.CreateAsync("installer-guard-others");
        await using var stranger = LocalServer.Answering(Download());

        var payload = new PayloadLayout(Path.Combine(scratch.Path, "payload"));

        _ = Directory.CreateDirectory(Path.GetDirectoryName(payload.PlaywrightMcpCli)!);
        await PathAliases.JunctionAsync(Path.GetDirectoryName(payload.NodeExecutable)!, Path.GetDirectoryName(RepositoryPayload.Layout.NodeExecutable)!);

        await File.WriteAllTextAsync(
            payload.PlaywrightMcpCli,
            $$"""
            const { fork } = require('node:child_process');
            const plain = '{{stranger.Address}}';
            const ways = {
              'http.request': () => require('node:http').request(plain),
              'http.get': () => require('node:http').get(plain),
              'https.get': () => require('node:https').get('https://cdn.playwright.dev/'),
              'https.request': () => require('node:https').request('https://127.0.0.1:9/', {}, () => {}),
              'another port': () => require('node:https').request('https://cdn.playwright.dev:444/', {}, () => {}),
              'http2': () => require('node:http2').connect(plain),
              'fetch': () => fetch(plain),
            };
            for (const [name, ask] of Object.entries(ways)) {
              let said = 'went out';
              try { ask(); } catch (failure) { said = failure.message; }
              console.log(`${process.argv[2] === 'again' ? 'its child' : 'itself'}, ${name}: ${said}`);
            }
            if (process.argv[2] !== 'again') fork(__filename, ['again']);
            """);

        using var run = await NodeInstallerRun.StartAsync(payload, ProvisionedBrowsers.Chromium, Path.Combine(scratch.Path, "browsers"), NullLogger.Instance, _ => null);

        await WaitUntilAsync(() => run.HasExited, "the script in the installer's place never ended");
        await run.OutputEndedAsync();

        var said = run.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        await Assert.That(said.Length).IsEqualTo(14).Because(run.Output);
        await Assert.That(said.Where(static line => !line.Contains(": BrowserAI refused this download: ", StringComparison.Ordinal))).IsEmpty();
        await Assert.That(stranger.Asked).IsEmpty();
    }

    /// <summary>The module lets out what the Playwright in the payload asks for, and nothing beside it.</summary>
    /// <remarks>An upgrade of Playwright that downloads from another site fails here, before a user finds no browser.</remarks>
    [Test]
    public async Task TheSitesAreThoseOfThePlaywrightInThePayload()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var bundle = await File.ReadAllTextAsync(Path.Combine(RepositoryPayload.Layout.Root, "mcp", "node_modules", "playwright-core", "lib", "coreBundle.js"));
        var module = await File.ReadAllTextAsync(RepositoryLayout.ProductFile("Runtime", InstallerGuard.FileName).FullName);

        var mirrors = Sites(Between(bundle, "PLAYWRIGHT_CDN_MIRRORS = [", "];"));
        var chromiums = Sites(Between(Between(bundle, "function cftUrl(", "\n}"), "mirrors: [", "]"));

        // The control: both lists were found.
        await Assert.That(mirrors).IsNotEmpty();
        await Assert.That(chromiums).IsNotEmpty();

        var let = Between(module, "const sites = [", "];").Split(',').Select(static site => site.Trim(' ', '\''));

        await Assert.That(let).IsEquivalentTo(mirrors.Union(chromiums));
    }

    private static string Between(string text, string first, string last)
    {
        var from = text.IndexOf(first, StringComparison.Ordinal);

        return from < 0 ? string.Empty : text[(from + first.Length)..text.IndexOf(last, from + first.Length, StringComparison.Ordinal)];
    }

    private static List<string> Sites(string list) =>
        [.. Address().Matches(list).Select(static found => new Uri(found.Value).Authority).Distinct()];

    [GeneratedRegex(@"https?://[^""\s]+")]
    private static partial Regex Address();
}
