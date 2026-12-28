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
/// <b>What has to be worked around</b>, named in the maintainer's 241 a of 2026-12-28
/// (<see cref="DeviceCatalogue"/>): Playwright closes the first page such a browser starts with
/// and opens one of its own, because the first page exists before it can be told that it is a
/// phone's. On a resume the first page is a tab of the session's, so one tab is lost at every
/// resume, and it is not always the same one: Chromium lists them in no order. Read in
/// <c>loadDefaultContext</c> of <c>playwright-core</c> 1.67.0-alpha-2026-12-17 and seen the same
/// day in every restart of three
/// ([kb](../../../internals/kb/playwright/provisioning-and-timings.md#a-chromium-session-that-acts-as-a-phone-loses-a-tab-at-every-restart-and-how-it-keeps-them----measured-2026-12-28)).
/// </para>
/// <para>
/// <b>So the first page is one of BrowserAI's</b>, an empty app window
/// (<see cref="FirstPageArgument"/>), which Chromium opens in place of the session's windows.
/// The page Playwright then opens is the first in an ordinary window, and Chromium reopens the
/// session's tabs into that window when the profile says to continue where the person left off.
/// Each of them waits until Playwright has made it the device's before it asks its server for
/// anything. The switch that reopens the tabs of every other session
/// (<see cref="BrowserConfiguration.RestoreLastSessionSwitch"/>) is read only while the browser
/// starts and does nothing here.
/// </para>
/// <para>
/// <b>That setting is the profile's own, and only Chromium can write it</b>: it is signed, and a
/// value written into the file by anybody else is put back. So the first resume starts a browser
/// without a window for it (<see cref="KeepAsync"/>), whose only page is the app window's. It
/// opens none of the session's tabs and leaves them recorded as they are, and it does the same
/// for a session that had been an ordinary one until then, and for one whose browser crashed.
/// </para>
/// <para>
/// <b>Firefox needs none of it</b>: Playwright closes no page of a Firefox that acts as a phone.
/// </para>
/// </remarks>
internal static class DeviceTabs
{
    /// <summary>
    /// The Chromium argument that makes the first page an empty app window.
    /// </summary>
    /// <remarks>
    /// <c>about:blank</c> would be the shorter page and is not taken as an app: Chromium then
    /// starts as it does without the switch, and the session loses a tab (measured 2026-12-28).
    /// </remarks>
    public const string FirstPageArgument = "--app=data:text/html,";

    /// <summary>Where Chromium keeps the settings it signs, under the profile directory.</summary>
    private static readonly string SignedSettings = Path.Combine("Default", "Secure Preferences");

    /// <summary>The value of <c>session.restore_on_startup</c> that continues where the person left off, <c>SessionStartupPref::kPrefValueLast</c>.</summary>
    private const int ContinueWhereYouLeftOff = 1;

    /// <summary>
    /// The snippet that sets it, on Chromium's own settings page and through the call that page
    /// makes when a person sets it.
    /// </summary>
    /// <remarks>
    /// Asked through the DevTools protocol, because the settings page's own policy refuses the
    /// evaluated text a Playwright function arrives as.
    /// </remarks>
    private const string SetIt =
        "async (page) => { await page.goto('chrome://settings/'); const devtools = await page.context().newCDPSession(page); "
        + "const { result } = await devtools.send('Runtime.evaluate', { awaitPromise: true, returnByValue: true, "
        + "expression: \"new Promise((done) => chrome.settingsPrivate.setPref('session.restore_on_startup', 1, '', done))\" }); return result.value; }";

    /// <summary>Whether a launch is one whose first page Playwright closes.</summary>
    /// <param name="browser">The family, as upstream names it.</param>
    /// <param name="run">The launch's settings.</param>
    /// <returns>Whether it is a Chromium that acts as a phone or a tablet.</returns>
    public static bool Concern(string browser, RunOptions run)
    {
        ArgumentNullException.ThrowIfNull(run);

        return !BrowserConfiguration.IsFirefox(browser) && run.Device is { } device && DeviceCatalogue.Find(device) is { IsMobile: true };
    }

    /// <summary>Whether a browser has run on a profile, so that there may be tabs to reopen.</summary>
    /// <param name="profileDirectory">The profile directory, Playwright's <c>userDataDir</c>.</param>
    /// <returns>Whether Chromium has made its own folder in it.</returns>
    public static bool MayHoldTabs(string profileDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);

        // A metadata query, which the file-system thread's ban leaves where it is.
        return Directory.Exists(Path.Combine(profileDirectory, "Default"));
    }

    /// <summary>Whether a profile already says to continue where the person left off.</summary>
    /// <param name="profileDirectory">The profile directory.</param>
    /// <returns>Whether it does. A file that is not there or cannot be read says no.</returns>
    public static async Task<bool> AreKeptAsync(string profileDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);

        try
        {
            var settings = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(profileDirectory, SignedSettings)).ConfigureAwait(false));

            return settings?["session"]?["restore_on_startup"] is JsonValue value && value.TryGetValue<int>(out var set) && set is ContinueWhereYouLeftOff;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// Has Chromium write the setting into a session's profile, in a run of its own without a
    /// window, which opens none of the session's tabs.
    /// </summary>
    /// <param name="environment">What the session's own browser server is started with.</param>
    /// <param name="location">The session, whose lock the caller holds and whose browser is not running.</param>
    /// <param name="logging">The session's own log.</param>
    /// <param name="requestIdPrefix">What this server's request ids begin with.</param>
    /// <param name="cancellationToken">The resume's own token.</param>
    /// <returns>The run, ended with the setting written.</returns>
    /// <exception cref="InvalidOperationException">The setting was not written, so opening the session would lose a tab.</exception>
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
                said = Said(await child.AskAsync(RequestMethods.ToolsCall, Call(FirefoxRestore.RunCodeTool, new JsonObject { ["code"] = SetIt }), cancellationToken).ConfigureAwait(false));

                // The clean close is what writes it, and it has the time every close has.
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

    /// <summary>What a call answered, on one line, for the refusal of a resume whose tabs would be lost.</summary>
    private static string Said(ChildAnswer answer) =>
        FirefoxRestore.FirstLine(
            answer.Response?.Result is JsonObject result
                ? WireJson.TextOf(result)
                : answer.ProtocolFailure?.Message ?? answer.TransportFailure?.Message ?? "the browser server gave no answer");
}

/// <summary>Source-generated log messages for the tabs of a session that acts as a phone.</summary>
internal static partial class DeviceTabsLog
{
    /// <summary>The profile keeps its tabs from here on.</summary>
    /// <param name="logger">The session's own logger.</param>
    /// <param name="session">The session directory.</param>
    /// <param name="elapsed">How long the run took.</param>
    [LoggerMessage(
        EventId = 7305,
        Level = LogLevel.Information,
        Message = "The profile of the session at {Session} now says to continue where the last run left off, set in a browser of its own without a window in {Elapsed}, so a session that acts as a phone or a tablet keeps every tab.")]
    public static partial void Kept(ILogger logger, string session, TimeSpan elapsed);
}
