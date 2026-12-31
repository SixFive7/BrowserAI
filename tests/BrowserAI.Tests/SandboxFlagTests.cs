// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The browser runs in its sandbox, read off the command lines of the running processes.
/// </summary>
/// <remarks>
/// BrowserAI asks for the sandbox with <see cref="ChildLaunch.SandboxFlag"/> on the child's command
/// line and leaves the config key out. Playwright has ignored the key before: up to
/// <c>@playwright/mcp</c> 0.0.79 a config file that asked for the sandbox still gave
/// <c>--no-sandbox</c>. So keep the flag, also while the last test shows that the key works.
/// <para>
/// Not looked for: a process that Chromium itself leaves outside the sandbox. On Windows its network
/// service is one, with <c>--service-sandbox-type=none</c> on its command line. See
/// <c>internals/facts/chromium.md</c>.
/// </para>
/// </remarks>
internal sealed class SandboxFlagTests
{
    private const string NoSandbox = "--no-sandbox";

    [Test]
    [Property("Ring", "Browser")]
    public async Task NoProcessOfOurBrowserRunsWithTheSandboxDisabled()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SliceRun.SharedAsync();
        var chromium = run.ChromiumProcesses(BrowserAiPaths.BrowsersDirectory);

        // A browser that never started would satisfy "no process runs --no-sandbox" too.
        await Assert.That(chromium.Count).IsGreaterThanOrEqualTo(3);

        // So would one whose command line nobody could read. This throws when the browser itself has none.
        _ = run.BrowserProcess(BrowserAiPaths.BrowsersDirectory);

        // Every process and not only the browser: each child has its own copy of the flag.
        var offenders = chromium
            .Where(process => process.CommandLine?.Contains(NoSandbox, StringComparison.Ordinal) is true)
            .Select(process => $"{process.ProcessId} {process.ImagePath}")
            .ToList();

        await Assert.That(string.Join(", ", offenders)).IsEmpty();

        // The check above would also pass if Playwright stopped adding --no-sandbox, so the flag is
        // read back from the running node process too. Only from the session's own server, the node
        // that started the browser: the node of the stray sweep's registry reap can be in the same job,
        // and carries no flag.
        var children = SliceRun.SessionServersIn(run.Processes, BrowserAiPaths.BrowsersDirectory);

        await Assert.That(children.Count).IsGreaterThanOrEqualTo(1);

        var unflagged = children
            .Where(process => process.CommandLine?.Contains(ChildLaunch.SandboxFlag, StringComparison.Ordinal) is not true)
            .Select(process => $"{process.ProcessId} {process.CommandLine}")
            .ToList();

        await Assert.That(string.Join(", ", unflagged)).IsEmpty();

        // The flag is there instead of the key and not beside it.
        await Assert.That(await BrowserAiConfigOmitsTheSandboxKeyAsync()).IsTrue();
    }

    /// <summary>
    /// The flag check reads a session's own server, the node that started the browser, and never the
    /// node of a registry reap or of an installer beside it in the job.
    /// </summary>
    /// <remarks>
    /// The processes are written out, because a reap's node lives too short to be met in a real job on
    /// purpose.
    /// </remarks>
    [Test]
    public async Task OnlyASessionsOwnServerIsReadForTheFlagAndNoReapersNodeBesideIt()
    {
        const string Browsers = @"C:\Users\someone\AppData\Local\BrowserAI\browsers";
        const string Node = @"C:\Users\someone\AppData\Local\BrowserAI.app\current\payload\node\node.exe";
        const string Chrome = Browsers + @"\chromium-1247\chrome-win64\chrome.exe";

        ObservedProcess[] processes =
        [
            new(100, 1, @"C:\Users\someone\AppData\Local\BrowserAI.app\current\BrowserAI.exe", "BrowserAI.exe --background", 50),
            new(200, 2, Node, $"node.exe cli.js --config session.json {ChildLaunch.SandboxFlag}", 100),
            new(300, 3, Chrome, "chrome.exe --remote-debugging-pipe --user-data-dir=profile", 200),
            new(301, 4, Chrome, "chrome.exe --type=renderer", 300),
            new(400, 5, Node, "node.exe -e \"require('registry').reap()\"", 100),
            new(500, 6, Node, "node.exe cli.js install-browser chromium --no-shell", 100),
        ];

        var servers = SliceRun.SessionServersIn(processes, Browsers);

        await Assert.That(string.Join(", ", servers.Select(server => server.ProcessId))).IsEqualTo("200");
    }

    [Test]
    [Property("Ring", "Browser")]
    public async Task TheConfigKeyIsHonouredByUpstreamNow()
    {
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        using var scratch = await ScratchDirectory.CreateAsync("sandbox-config-key");

        // Written by hand, because BrowserAI's own generator does not write this key.
        //
        // `userDataDir` has to be here: without it Playwright puts the profile into
        // %LOCALAPPDATA%\ms-playwright-mcp\, outside the scratch directory.
        var config = new JsonObject
        {
            ["browser"] = new JsonObject
            {
                ["browserName"] = BrowserConfiguration.BrowserName,
                ["userDataDir"] = Path.Combine(scratch.Path, SessionLayout.ProfileFolderName),
                ["launchOptions"] = new JsonObject
                {
                    ["channel"] = BrowserConfiguration.Channel,
                    ["headless"] = true,
                    ["chromiumSandbox"] = true,
                },
            },
        };

        var configPath = Path.Combine(scratch.Path, "config.json");
        await File.WriteAllTextAsync(configPath, config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        await using var client = await RawStdioClient.StartAsync(
            RepositoryPayload.Layout.NodeExecutable,

            // No --sandbox: the config key is the only thing that asks for one.
            [RepositoryPayload.Layout.PlaywrightMcpCli, "--config", configPath],
            scratch.Path,
            ChildEnvironment.Build(
                [new KeyValuePair<string, string>(ChildLaunch.BrowsersPathVariable, BrowserAiPaths.BrowsersDirectory)]));

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var navigate = await client.EnvelopeAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_navigate",
            ["arguments"] = new JsonObject { ["url"] = SliceRun.TargetUrl },
        });

        // An error of the protocol has no result, and then no page was opened either.
        await Assert.That(navigate["result"] is JsonObject answer && (bool?)answer["isError"] is not true).IsTrue().Because(navigate.ToJsonString());

        var browserProcesses = client.JobProcessIds()
            .Where(processId => ProcessCommandLine.ImagePathOf(processId) is { } path
                && path.StartsWith(BrowserAiPaths.BrowsersDirectory, StringComparison.OrdinalIgnoreCase))
            .ToList();

        // With no browser running, "nothing carries --no-sandbox" would be true of nothing at all.
        await Assert.That(browserProcesses.Count).IsGreaterThan(0);

        var commandLines = browserProcesses.Select(ProcessCommandLine.Of).OfType<string>().ToList();

        // Nor would a line that nobody could read. The browser itself lives as long as this test, and hands its flag to every
        // process that it starts.
        await Assert.That(commandLines.Count(static line => line.Contains("--remote-debugging-pipe", StringComparison.Ordinal) && !line.Contains("--type=", StringComparison.Ordinal)))
            .IsEqualTo(1)
            .Because($"{browserProcesses.Count} processes run out of the browser's folder, and {commandLines.Count} of them have a command line that could be read");

        var unsandboxed = commandLines.Count(static line => line.Contains(NoSandbox, StringComparison.Ordinal));

        // Red here means that Playwright ignores the key. BrowserAI's sessions are safe then, because of
        // the flag. internals/facts/playwright.md has to follow.
        await Assert.That(unsandboxed).IsEqualTo(0);
    }

    /// <summary>
    /// Whether the config the product generates for a session leaves the sandbox key out.
    /// </summary>
    private static async Task<bool> BrowserAiConfigOmitsTheSandboxKeyAsync()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sandbox-generated-config");

        var path = Path.Combine(scratch.Path, "config.json");
        await BrowserConfiguration.WriteToAsync(
            path,
            BrowserConfiguration.ForSession(SessionPath.For(Path.Combine(scratch.Path, "session")), headed: false, BrowserConfiguration.BrowserName, transcript: false, RunOptions.Default));

        using var generated = JsonDocument.Parse(await File.ReadAllTextAsync(path));

        return !generated.RootElement
            .GetProperty("browser")
            .GetProperty("launchOptions")
            .TryGetProperty("chromiumSandbox", out _);
    }
}
