// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Protocol;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// What the product makes of variables in its own environment: which of them a session's browser server gets, and
/// when the installer is taken for the one that started it.
/// </summary>
/// <remarks>
/// Both have to be set in this process, so the class runs beside nothing: every program that another test starts
/// meanwhile would inherit them.
/// </remarks>
[NotInParallel]
internal sealed class HostEnvironmentTests
{
    /// <summary>
    /// A child sees the allowlist and nothing else, also when its host has variables set that would change it.
    /// </summary>
    [Test]
    public async Task TheChildsEnvironmentIsExactlyTheAllowlist()
    {
        // Set in this process, because an allowlist that forgets to clear the block first passes on a host
        // that has none of them.
        var planted = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["INIT_CWD"] = @"C:\some\npm\ancestor",
            ["NODE_OPTIONS"] = "--max-old-space-size=4096",
            ["NODE_PATH"] = @"C:\some\modules",
            ["DEBUG"] = "pw:*",
            ["DEBUG_FILE"] = @"C:\debug.log",
            ["PLAYWRIGHT_MCP_OUTPUT_MAX_SIZE"] = "1024",
            ["PLAYWRIGHT_DOWNLOAD_HOST"] = "https://mirror.invalid",
            ["PLAYWRIGHT_CHROMIUM_DOWNLOAD_HOST"] = "https://mirror.invalid",
            ["PLAYWRIGHT_FIREFOX_DOWNLOAD_HOST"] = "https://mirror.invalid",
            ["PLAYWRIGHT_WEBKIT_DOWNLOAD_HOST"] = "https://mirror.invalid",
            ["PLAYWRIGHT_SKIP_VALIDATE_HOST_REQUIREMENTS"] = "1",
            ["BROWSERAI_UNLISTED_VARIABLE"] = "should not survive",
        };

        using var host = new EnvironmentScope(planted);

        await using var child = await ProbeChild.StartAsync("client-environment");
        var environment = child.Environment;

        foreach (var name in planted.Keys)
        {
            await Assert.That(environment.ContainsKey(name)).IsFalse();
        }

        await Assert.That(environment["PLAYWRIGHT_SKIP_BROWSER_GC"]).IsEqualTo("1");
        await Assert.That(environment["PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD"]).IsEqualTo("1");

        // Nothing beyond the allowlist, which also covers a PLAYWRIGHT_MCP_ variable that a later Playwright
        // adds.
        var unexpected = environment.Keys
            .Where(name => !ChildEnvironment.InheritedWhenSet.Contains(name) && !ChildEnvironment.Forced.ContainsKey(name))
            .Order(StringComparer.Ordinal)
            .ToList();

        await Assert.That(string.Join(", ", unexpected)).IsEmpty();
    }

    /// <summary>
    /// Velopack writes the lower-case literal <c>true</c>. Another casing counts as the same value, and any other
    /// value is not the installer.
    /// </summary>
    [Test]
    [Arguments(null, false)]
    [Arguments("true", true)]
    [Arguments("TRUE", true)]
    [Arguments("1", false)]
    [Arguments("", false)]
    public async Task TheFirstRunVariableIsReadExactlyAsVelopackWritesIt(string? value, bool installer)
    {
        using var host = new EnvironmentScope(VelopackStartup.FirstRunVariable, value);

        await Assert.That(VelopackStartup.StartedByTheInstaller()).IsEqualTo(installer);
    }
}
