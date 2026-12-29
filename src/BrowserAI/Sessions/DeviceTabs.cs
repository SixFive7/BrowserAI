// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Logging;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Sessions;

/// <summary>
/// How a Chromium session that acts as a phone or a tablet keeps its tabs across a resume.
/// </summary>
/// <remarks>
/// <para>
/// Playwright closes the first page such a browser starts with and opens its own, because the first
/// page exists before it can be made a phone's (<c>loadDefaultContext</c> in <c>playwright-core</c>
/// 1.67.0-alpha-2026-12-17). At a resume the first page is one of the session's tabs, so every
/// resume would lose one.
/// </para>
/// <para>
/// So the first page is an empty app window of BrowserAI's. Chromium reopens the session's tabs
/// into the ordinary window that Playwright opens next, when the profile says to continue where the
/// person left off. The switch that does this for other sessions,
/// <see cref="BrowserConfiguration.RestoreLastSessionSwitch"/>, is read only while the browser
/// starts and does nothing here.
/// </para>
/// <para>
/// Chromium signs that setting and puts a value that somebody else wrote back, so
/// <see cref="KeepAsync"/> has Chromium itself write it, in a run without a window that leaves the
/// recorded tabs alone. Firefox needs none of this.
/// </para>
/// </remarks>
internal static class DeviceTabs
{
    /// <summary>
    /// The argument that makes the first page an empty app window. Chromium does not take
    /// <c>about:blank</c> as an app, and the session would lose a tab.
    /// </summary>
    public const string FirstPageArgument = "--app=data:text/html,";

    /// <summary>Where Chromium keeps the settings it signs, under the profile directory.</summary>
    private static readonly string SignedSettings = Path.Combine("Default", "Secure Preferences");

    /// <summary>
    /// The value of <c>session.restore_on_startup</c> that continues where the person left off:
    /// Chromium's <c>SessionStartupPref::kPrefValueLast</c>.
    /// </summary>
    private const int ContinueWhereYouLeftOff = 1;

    /// <summary>
    /// Sets it on Chromium's settings page through the call that page makes itself. Through the
    /// DevTools protocol, because the settings page's policy refuses the evaluated text that a
    /// Playwright function arrives as.
    /// </summary>
    private const string SetIt =
        "async (page) => { await page.goto('chrome://settings/'); const devtools = await page.context().newCDPSession(page); "
        + "const { result } = await devtools.send('Runtime.evaluate', { awaitPromise: true, returnByValue: true, "
        + "expression: \"new Promise((done) => chrome.settingsPrivate.setPref('session.restore_on_startup', 1, '', done))\" }); return result.value; }";

    /// <summary>
    /// Whether a launch is a Chromium that acts as a phone or a tablet, whose first page Playwright
    /// closes.
    /// </summary>
    public static bool Concern(string browser, RunOptions run)
    {
        ArgumentNullException.ThrowIfNull(run);

        return !BrowserConfiguration.IsFirefox(browser) && run.Device is { } device && DeviceCatalogue.Find(device) is { IsMobile: true };
    }

    /// <summary>
    /// Whether Chromium has run on a profile, so that there may be tabs to reopen.
    /// </summary>
    public static bool MayHoldTabs(string profileDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);

        return Directory.Exists(Path.Combine(profileDirectory, "Default"));
    }

    /// <summary>
    /// Whether a profile already says to continue where the person left off. A file that is missing
    /// or cannot be read says no.
    /// </summary>
    public static async Task<bool> AreKeptAsync(string profileDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);

        try
        {
            var settings = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(profileDirectory, SignedSettings)).ConfigureAwait(false));

            return WireJson.Value<int>(settings?["session"]?["restore_on_startup"]) is ContinueWhereYouLeftOff;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// Has Chromium write the setting into the profile, in a run without a window that opens none
    /// of the session's tabs. The caller holds the session's lock, and its browser is not running.
    /// Throws <see cref="InvalidOperationException"/> when the setting was not written, because
    /// opening the session would then lose a tab.
    /// </summary>
    public static async Task KeepAsync(SessionEnvironment environment, SessionPath location, SessionLogging logging, string requestIdPrefix, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(logging);

        var began = environment.Clock.GetTimestamp();
        var config = BrowserConfiguration.ForTheTabsOfADevice(location);
        var configFile = Path.Combine(environment.InstanceDirectory, $"playwright-mcp-{location.Hash[..16]}-tabs.json");
        var said = "the browser server gave no answer";

        try
        {
            var options = await ChildLaunch.CreateAsync(
                environment.Payload,
                environment.Paths.BrowsersDirectory,
                Path.Combine(location.FullPath, SessionLayout.OutputFolderName),
                configFile,
                config,
                name: $"playwright-mcp[{location.Hash[..8]} tabs]",
                temporaryDirectory: Path.Combine(location.FullPath, SessionLayout.TemporaryFolderName)).ConfigureAwait(false);

            var child = await environment.ConnectChild(options, logging.Factory, requestIdPrefix, static (_, _) => ValueTask.CompletedTask, cancellationToken).ConfigureAwait(false);

            await using (child.ConfigureAwait(false))
            {
                said = Said(await child.AskAsync(RequestMethods.ToolsCall, Call(TabRestore.RunCodeTool, new JsonObject { ["code"] = SetIt }), cancellationToken).ConfigureAwait(false));

                // The clean close is what writes the setting to disk.
                using var cap = new CancellationTokenSource(SessionTimes.BrowserCloseCap, environment.Clock);
                using var either = CancellationTokenSource.CreateLinkedTokenSource(cap.Token, cancellationToken);

                try
                {
                    _ = await child.AskAsync(RequestMethods.ToolsCall, Call(LiveSession.BrowserCloseTool, []), either.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    said = $"its browser did not close within {SessionErrors.Duration(SessionTimes.BrowserCloseCap)}";
                }
            }
        }
        finally
        {
            await FileSystemThread.DeleteFileAsync(configFile).ConfigureAwait(false);
        }

        if (!await AreKeptAsync(config.ProfileDirectory).ConfigureAwait(false))
        {
            throw new InvalidOperationException(SessionErrors.TabsOfADeviceNotKept(said));
        }

        var elapsed = environment.Clock.GetElapsedTime(began);

        var logger = logging.Factory.CreateLogger(typeof(DeviceTabs));

        DeviceTabsLog.Kept(logger, location.FullPath, elapsed);
    }

    private static JsonObject Call(string tool, JsonObject arguments) => new() { ["name"] = tool, ["arguments"] = arguments };

    /// <summary>
    /// What a call answered, on one line, for the refusal of a resume that would lose tabs.
    /// </summary>
    private static string Said(ChildAnswer answer) =>
        TabRestore.FirstLine(
            answer.Response?.Result is JsonObject result
                ? WireJson.TextOf(result)
                : answer.ProtocolFailure?.Message ?? answer.TransportFailure?.Message ?? "the browser server gave no answer");
}

/// <summary>Log messages for the tabs of a session that acts as a phone. Event id 7305; the rest of its range is <see cref="TabRestoreLog"/>'s.</summary>
internal static partial class DeviceTabsLog
{
    [LoggerMessage(
        EventId = 7305,
        Level = LogLevel.Information,
        Message = "The profile of the session at {Session} now says to continue where the last run left off, set in a browser of its own without a window in {Elapsed}, so a session that acts as a phone or a tablet keeps every tab.")]
    public static partial void Kept(ILogger logger, string session, TimeSpan elapsed);
}
