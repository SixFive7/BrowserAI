// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Sessions;

/// <summary>Whether the browser that a call needs is installed, and the wait until it is.</summary>
/// <remarks>
/// A browser is downloaded when a session first needs it, which takes minutes. A call that needs it
/// waits here, and every other call goes on.
/// </remarks>
/// <param name="environment">What the sessions need from the process around them.</param>
/// <param name="logger">The process log.</param>
/// <param name="claims">Where a refused call is written down.</param>
internal sealed class BrowserReadiness(SessionEnvironment environment, ILogger logger, SessionClaims claims)
{
    private readonly SessionEnvironment _environment = environment;
    private readonly ILogger _logger = logger;

    /// <summary>
    /// Whether a call that needs a browser can run, has to wait for the download, or is refused
    /// because the browser could not be installed. Starts the download when nothing has.
    /// </summary>
    /// <remarks>
    /// Every upstream tool needs it, <c>browser_get_config</c> too: it looks for the browser's
    /// program before it answers (<c>@playwright/mcp</c> 0.0.79).
    /// </remarks>
    /// <param name="tool">The tool that was called.</param>
    /// <param name="alsoNeeds">The shared component this call needs as well, or <c>null</c>. See <see cref="ProvisionedBrowsers.NeededBy"/>.</param>
    /// <param name="session">The session it named.</param>
    public async Task<(string? WaitsFor, string? Refusal)> LookForTheBrowserAsync(string tool, string? alsoNeeds, LiveSession session)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(session);

        var browser = session.Lock.Record.Browser;

        ProvisioningStatus status;

        try
        {
            status = _environment.ProvisioningProbe?.Invoke(browser) ?? await _environment.Provisioner.EnsureAsync(browser, alsoNeeds).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // // The browser may well be there, and a launch that fails names its own cause.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            SessionToolLog.ProvisioningUnreadable(_logger, browser, failure);
            return (null, null);
        }

        if (status.State is not ProvisioningState.Failed)
        {
            return (status.State is ProvisioningState.Provisioning ? SessionErrors.WaitsForTheDownload(tool, status) : null, null);
        }

        SessionToolLog.CallRefusedWithoutItsBrowser(_logger, tool, status.OnlyMissing ?? browser);

        return (null, NotInstalled(tool, session.Location.FullPath, status));
    }

    /// <summary>The refusal of a call whose browser, or whose recorder beside a browser that is there, could not be installed.</summary>
    private static string NotInstalled(string tool, string path, ProvisioningStatus status) =>
        status.OnlyMissing is ProvisionedBrowsers.Recorder
            ? SessionErrors.RecorderNotInstalled(tool, status.Browser, status.Detail, status.NextAttemptIn)
            : SessionErrors.BrowserNotInstalled(tool, path, status.Detail, status.NextAttemptIn);

    /// <summary>
    /// Waits, for a call that is about to be forwarded, until its session's browser is there.
    /// </summary>
    /// <remarks>
    /// The wait ends with the download, with the session, or with the token. The last two leave the
    /// download running.
    /// </remarks>
    /// <param name="tool">The tool that waits.</param>
    /// <param name="alsoNeeds">The shared component this call needs as well, or <c>null</c>.</param>
    /// <param name="session">The session it named.</param>
    /// <param name="caller">The connection it came on.</param>
    /// <param name="waits">
    /// Told what the call waits for, and <c>null</c> once it waits no more.
    /// </param>
    /// <param name="cancellationToken">The call's own token.</param>
    /// <returns>Why the call cannot run after all, or <c>null</c> when it goes on.</returns>
    public async Task<string?> WaitForTheBrowserAsync(string tool, string? alsoNeeds, LiveSession session, CallerConnection caller, Action<string?> waits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(caller);

        var browser = session.Lock.Record.Browser;
        var path = session.Location.FullPath;

        SessionToolLog.WaitsForItsBrowser(session.Logger, tool, path, browser);

        var status = await WaitForTheDownloadAsync(tool, browser, alsoNeeds, session.Over, waits, cancellationToken).ConfigureAwait(false);

        // Not for a resume that closed it for other settings: that resume opens it again itself, and the answer
        // below says so.
        if (session.Closed is { Cause: not SessionCloseCause.SettingsChanged } closure)
        {
            return SessionErrors.SessionWasClosed(tool, path, closure, caller);
        }

        // A resume opened it again, or a destroy took it.
        if (session.Over.IsCompleted)
        {
            return SessionErrors.SessionWentWhileTheCallWaited(tool, path, session.IsBeingDestroyed);
        }

        if (status is { State: ProvisioningState.Failed })
        {
            return NotInstalled(tool, path, status);
        }

        // Asked again, because the wait can be long.
        if (session.Child.ChildHasGone)
        {
            await session.RecordTheServerEndedAsync().ConfigureAwait(false);
            return SessionErrors.BrowserServerHasGone(tool, path);
        }

        return null;
    }

    /// <summary>
    /// Waits until a browser can be started or cannot be installed, or until something else is over
    /// first.
    /// </summary>
    /// <param name="tool">The tool that waits, for the sentence its caller reads.</param>
    /// <param name="browser">The family.</param>
    /// <param name="alsoNeeds">The shared component the call needs as well, or <c>null</c>.</param>
    /// <param name="over">Ends the wait and not the download.</param>
    /// <param name="waits">
    /// Told what the call waits for, and <c>null</c> once it waits no more.
    /// </param>
    /// <param name="cancellationToken">Ends the wait too, and is thrown.</param>
    /// <returns>Where the install ended, or <c>null</c> when <c>over</c> was first.</returns>
    private async Task<ProvisioningStatus?> WaitForTheDownloadAsync(string tool, string browser, string? alsoNeeds, Task over, Action<string?> waits, CancellationToken cancellationToken)
    {
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        var download = TheDownloadsEndAsync(browser, alsoNeeds, status => waits(SessionErrors.WaitsForTheDownload(tool, status)), ended.Token);

        if (await Task.WhenAny(download, over).ConfigureAwait(false) == over)
        {
            await ended.CancelAsync().ConfigureAwait(false);
        }

        try
        {
            return await download.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            waits(null);
        }
    }

    private async Task<ProvisioningStatus> TheDownloadsEndAsync(string browser, string? alsoNeeds, Action<ProvisioningStatus> standing, CancellationToken cancellationToken)
    {
        if (_environment.ProvisioningProbe is not { } probe)
        {
            return await _environment.Provisioner.WaitUntilUsableAsync(browser, alsoNeeds, standing, cancellationToken).ConfigureAwait(false);
        }

        while (true)
        {
            var status = probe(browser);

            if (status.State is not ProvisioningState.Provisioning)
            {
                return status;
            }

            standing(status);
            await Task.Delay(SessionTimes.ProvisioningPoll, _environment.Clock, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Waits for the browser an init or a resume needs before it may touch anything, and then makes
    /// the call from its start.
    /// </summary>
    /// <remarks>
    /// From its start, because the session may have been closed, destroyed or taken over while this
    /// waited. Nothing was changed before the wait, so nothing is done twice. The caller is not
    /// told a second time what it was warned of, because a hold-back is used up only when the call
    /// has gone through, see <see cref="HeldBackCalls"/>.
    /// </remarks>
    /// <param name="call">The call.</param>
    /// <param name="tool">Its tool.</param>
    /// <param name="arguments">Its arguments, for the log of the session it names.</param>
    /// <param name="location">The session.</param>
    /// <param name="browser">Its browser's family.</param>
    /// <param name="again">The call, from its start.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>The call's own answer, or why the browser is not there.</returns>
    public async Task<ToolOutcome> OnceTheBrowserIsThereAsync(
        CallInHand call,
        string tool,
        JsonObject? arguments,
        SessionPath location,
        string browser,
        Func<Task<ToolOutcome>> again,
        CancellationToken cancellationToken)
    {
        var logged = false;

        var status = await WaitForTheDownloadAsync(tool, browser, alsoNeeds: null, call.Connection.Gone, waits, cancellationToken).ConfigureAwait(false);

        // Nobody is left to open it for.
        if (status is null || !call.Connection.IsOpen)
        {
            return await claims.RefuseAsync(tool, arguments, SessionErrors.TheClientWentWhileTheCallWaited(tool)).ConfigureAwait(false);
        }

        return status.State is ProvisioningState.Installed
            ? await again().ConfigureAwait(false)
            : await claims.RefuseAsync(tool, arguments, SessionErrors.DeviceNeedsTheBrowser(tool, location.FullPath, status.Detail, status.NextAttemptIn)).ConfigureAwait(false);

        void waits(string? sentence)
        {
            call.WaitsFor(sentence);

            if (sentence is not null && !logged)
            {
                logged = true;
                SessionToolLog.WaitsForItsBrowser(_logger, tool, location.FullPath, browser);
            }
        }
    }

    /// <summary>
    /// Whether an init or a resume would lose a tab if it went on now: a Chromium session that is to
    /// act as a phone or a tablet for the first time, whose browser has to keep its tabs first and is
    /// not installed. See <see cref="DeviceTabs"/>.
    /// </summary>
    /// <param name="location">The session.</param>
    /// <param name="browser">Its browser's family.</param>
    /// <param name="run">The settings the call asks for.</param>
    public async Task<bool> TheTabsNeedAMissingBrowserAsync(SessionPath location, string browser, RunOptions run)
    {
        var profile = Path.Combine(location.FullPath, SessionLayout.ProfileFolderName);

        return DeviceTabs.Concern(browser, run)
            && DeviceTabs.MayHoldTabs(profile)
            && !await DeviceTabs.AreKeptAsync(profile).ConfigureAwait(false)
            && !await TheBrowserIsInstalledAsync(browser).ConfigureAwait(false);
    }

    /// <summary>Whether a browser is installed, asked without starting anything.</summary>
    /// <remarks>
    /// A resume that started a browser that is still being downloaded would wait for the whole
    /// download inside the child's launch. A probe that cannot answer is read as not installed, and
    /// then the session's first browser call waits for the download or says why there is none.
    /// </remarks>
    public async Task<bool> TheBrowserIsInstalledAsync(string browser)
    {
        try
        {
            var status = _environment.ProvisioningProbe?.Invoke(browser) ?? await _environment.Provisioner.PeekAsync(browser).ConfigureAwait(false);

            return status.State is ProvisioningState.Installed;
        }
#pragma warning disable CA1031 // // A probe that throws leaves the start to the first browser call, which names its own cause.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            SessionToolLog.ProvisioningUnreadable(_logger, browser, failure);
            return false;
        }
    }

    /// <summary>
    /// Starts the download of a session's browser if that has not happened, and answers without
    /// waiting for it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An <c>init</c> that waited here would hold its caller for minutes with nothing to read. The
    /// calls that need the browser wait for it instead, see <see cref="WaitForTheBrowserAsync"/>,
    /// and BrowserAI's own tools work meanwhile.
    /// </para>
    /// <para>
    /// The answer starts with the state in one word, so that a caller need not read English to know
    /// whether a navigation will work. <c>provisioning</c> covers waiting for another process's
    /// download, clearing away an abandoned folder, downloading, extracting and pruning. The
    /// sentence behind it, <see cref="ProvisioningStatus.Detail"/>, says which.
    /// </para>
    /// </remarks>
    /// <param name="browser">The browser this session was created for.</param>
    /// <returns>The state, in lower case, and one sentence of detail.</returns>
    public async Task<string> ProvisioningAsync(string browser)
    {
        try
        {
            var status = await _environment.Provisioner.EnsureAsync(browser).ConfigureAwait(false);

            // Written out and not made from the enum's name, because a caller reads this word, and
            // renaming a member must not change it.
            var word = status.State switch
            {
                ProvisioningState.Installed => "installed",
                ProvisioningState.Provisioning => "provisioning",
                _ => "failed",
            };

            // A failure says what the next browser call does, as the refusal of such a call does.
            return status.State is ProvisioningState.Failed
                ? $"{word} -- {SessionErrors.Sentence(status.Detail)} {SessionErrors.NextDownload(status.NextAttemptIn)}"
                : $"{word} -- {status.Detail}";
        }
#pragma warning disable CA1031 // // The session is usable without this answer, and the answer says what could not be read.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            return $"unknown -- the browsers root '{_environment.Paths.BrowsersDirectory}' could not be examined: {failure.Message}";
        }
    }
}
