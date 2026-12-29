// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// What a session's Chromium looks like from outside with one plain page open, read once and shared by the tests
/// that only look at it.
/// </summary>
/// <param name="Threads">The names of the browser process's threads.</param>
/// <param name="CrashHandlers">The command line of each crash handler among the session's processes.</param>
/// <param name="CrashSettings">What Crashpad's settings file in the profile holds.</param>
/// <remarks>
/// Each reading is a task of its own, so that one that failed is the failure of the test that asks for it and of
/// no other. All three have ended before the browser is closed.
/// </remarks>
internal sealed record PlainChromium(
    Task<IReadOnlyList<string>> Threads,
    Task<IReadOnlyList<string>> CrashHandlers,
    Task<byte[]> CrashSettings)
{
    private static readonly Lazy<Task<PlainChromium>> Shared = new(CaptureAsync);

    /// <summary>
    /// The one capture, made at most once per test process, by the first test that asks. The caller has made sure
    /// that the Chromium is there.
    /// </summary>
    public static Task<PlainChromium> SharedAsync() => Shared.Value;

    private static async Task<PlainChromium> CaptureAsync()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, realSessionChildren: true);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "real-plain-chromium");

        await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session whose browser the suite reads from outside",
            ["browser"] = ProvisionedBrowsers.Chromium,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await CallAsync(rig, "browser_navigate", new JsonObject
        {
            [SessionToolSurface.SessionParameter] = directory,
            [SessionToolSurface.WhyParameter] = "the suite starting the session's browser",
            ["url"] = "data:text/html,<p>a plain page</p>",
        });

        var child = sessions.RealSessionChildren.Single();
        var processes = child.JobProcessIds();
        var executable = Path.Combine(BrowserAiPaths.BrowsersDirectory, $"chromium-{BrowserAiPaths.ChromiumRevision}", ProvisionedBrowsers.ExecutableWithin(ProvisionedBrowsers.Chromium)!);

        var captured = new PlainChromium(
            Task.Run(() => ThreadsOfTheBrowser(child, executable)),
            Task.Run(() => CrashHandlersAmong(processes, executable)),
            ReadAsync(Path.Combine(directory, "profile", "Crashpad", "settings.dat")));

        await Task.WhenAll(captured.Threads, captured.CrashHandlers, captured.CrashSettings).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        return captured;
    }

    private static IReadOnlyList<string> ThreadsOfTheBrowser(ChildConnection child, string executable)
    {
        using var browser = BrowserProcesses.HoldStartedBy(child.Job!, child.ProcessId!.Value, executable)
            ?? throw new InvalidOperationException($"No process in the session's job runs '{executable}'.");

        return ThreadDescriptions.Of(browser.ProcessId);
    }

    private static IReadOnlyList<string> CrashHandlersAmong(IReadOnlyList<int> processes, string executable) =>
    [
        .. processes
            .Where(pid => string.Equals(ProcessCommandLine.ImagePathOf(pid), executable, StringComparison.OrdinalIgnoreCase))
            .Select(ProcessCommandLine.Of)
            .OfType<string>()
            .Where(line => line.Contains("--type=crashpad-handler", StringComparison.Ordinal)),
    ];

    /// <summary>Reads a file that the browser holds open.</summary>
    private static async Task<byte[]> ReadAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
        var bytes = new byte[stream.Length];
        await stream.ReadExactlyAsync(bytes);
        return bytes;
    }

    /// <summary>Makes a call that has to succeed.</summary>
    private static async Task CallAsync(McpTestHarness rig, string tool, JsonObject arguments)
    {
        var answer = await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        });

        if ((bool?)answer["isError"] is true)
        {
            throw new InvalidOperationException($"{tool} failed: {string.Concat((answer["content"]?.AsArray() ?? []).Select(block => (string?)block?["text"] ?? string.Empty))}");
        }
    }
}
