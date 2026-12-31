// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A real Playwright server from the repository's payload, launched as the product launches one, without a session
/// around it. It starts a browser when a page is opened, so a test that opens none needs none.
/// </summary>
internal static class BrowserlessChild
{
    /// <summary>What the product starts such a server with.</summary>
    /// <param name="root">The scratch folder. The session's folder is <c>work</c> in it.</param>
    /// <param name="name">What the log calls the server.</param>
    /// <param name="saveSession">Whether Playwright writes its own log of the session.</param>
    /// <param name="payload">Another payload than the repository's.</param>
    public static async Task<ChildProcessOptions> OptionsAsync(string root, string name, bool saveSession = false, PayloadLayout? payload = null)
    {
        var work = Directory.CreateDirectory(Path.Combine(root, "work")).FullName;

        return await ChildLaunch.CreateAsync(
            payload ?? RepositoryPayload.Layout,
            BrowserAiPaths.BrowsersDirectory,
            work,
            Path.Combine(work, "playwright-mcp.config.json"),
            BrowserConfiguration.Generate(new BrowserConfigurationRequest
            {
                Browser = ProvisionedBrowsers.Chromium,
                Headless = true,
                UserDataDirectory = Path.Combine(work, SessionLayout.ProfileFolderName),
                OutputDirectory = Path.Combine(work, SessionLayout.OutputFolderName),
                DownloadsDirectory = Path.Combine(work, SessionLayout.DownloadsFolderName),
                Capabilities = BrowserConfiguration.GrantedCapabilities,
                SaveSession = saveSession,
            }),
            name: $"playwright-mcp[{name}]").ConfigureAwait(false);
    }

    /// <summary>Starts one and connects to it. The caller ends it.</summary>
    /// <remarks>Its teardown waits for the end of its processes as long as a test does.</remarks>
    /// <param name="root">The scratch folder.</param>
    /// <param name="name">What the log calls the server and its calls.</param>
    public static async Task<ChildConnection> ConnectAsync(string root, string name)
    {
        var options = await OptionsAsync(root, name).ConfigureAwait(false);

        return await ChildConnection.ConnectAsync(
            new DirectStdioClientTransport(
                new ChildProcessOptions
                {
                    Command = options.Command,
                    Arguments = options.Arguments,
                    WorkingDirectory = options.WorkingDirectory,
                    Environment = options.Environment,
                    ShutdownTimeout = options.ShutdownTimeout,
                    TreeEndTimeout = TestDefaults.ProcessHang,
                    StandardErrorLines = options.StandardErrorLines,
                    Name = options.Name,
                },
                NullLoggerFactory.Instance),
            NullLoggerFactory.Instance,
            name + "/",
            (_, _) => ValueTask.CompletedTask).ConfigureAwait(false);
    }
}
