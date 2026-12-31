// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using BrowserAI.Logging;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using BrowserAI.Storage;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using static BrowserAI.Sessions.CatchUpText;
using static BrowserAI.Sessions.SessionAnswers;

namespace BrowserAI.Sessions;

/// <summary>Opens a session for an init or a resume, and writes the answer that says what is open.</summary>
/// <remarks>
/// The order of the steps, and who gives back what when one of them fails, is one subject. Both tools
/// open a session in the same way.
/// </remarks>
/// <param name="environment">What the sessions need from the process around them.</param>
/// <param name="live">The sessions this process has open, by their key.</param>
/// <param name="index">Where the sessions of this PC are found.</param>
/// <param name="logger">The process log.</param>
/// <param name="claims">What becomes of a session whose client goes away.</param>
/// <param name="browsers">Whether the session's browser is installed.</param>
/// <param name="openings">The openings under way, which an install waits for and lets publish nothing.</param>
internal sealed class SessionOpening(
    SessionEnvironment environment,
    ConcurrentDictionary<string, LiveSession> live,
    SessionIndex index,
    ILogger logger,
    SessionClaims claims,
    BrowserReadiness browsers,
    OpeningsUnderWay openings)
{
    private readonly SessionEnvironment _environment = environment;
    private readonly ConcurrentDictionary<string, LiveSession> _live = live;
    private readonly SessionIndex _index = index;
    private readonly ILogger _logger = logger;

    public async Task<ToolOutcome> OpenAsync(
        CallInHand call,
        SessionPath location,
        SessionLockRequest request,
        SessionRunSettings settings,
        bool createdHere,
        IReadOnlyList<string> notes,
        MaintenanceLock claim,
        CancellationToken cancellationToken,
        string? movedFrom = null,
        string? why = null,
        bool noticeGiven = false,
        Statement<RecordedClose>? unrecorded = null,
        bool startTheBrowser = false)
    {
        var connection = call.Connection;

        // Nobody owns what is made below until the session is in the dictionary, and the finally
        // disposes what is left. Otherwise a session that is half built could leave a locked
        // folder, a running child or an open log file.
        var handedOver = false;
        SessionLogging? logging = null;
        SessionLock? acquired = null;
        ChildConnection? child = null;
        LiveSession? session = null;
        string? configFile = null;

        // What the calls wait for while a resume starts the browser. Completed on every path.
        TaskCompletionSource? browserStart = null;

        // A resume that starts the browser runs on the session as a call does, until its row is settled,
        // and holds its countdown as one.
        LiveSession.RunningScope? running = null;
        IDisposable? countdown = null;

        // A browser server can hang at any of its answers, and no call can close a session that is not
        // published yet. So the opening has the limit itself, and what is left of it is the browser's.
        var began = _environment.Clock.GetTimestamp();
        using var limit = new CancellationTokenSource(SessionTimes.BrowserStartCap, _environment.Clock);
        using var untilOpen = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);

        // What the answer names when that limit runs out: the servers may have answered all that was asked before.
        var waitsFor = "the browser to say what it calls itself";

        // Ends after the finally below, so that whoever waits for it finds nothing of an opening that failed.
        using var underWay = openings.Begin();

        try
        {
            // Before anything is made. One that began earlier is asked again where it publishes its session.
            if (openings.AreRefused)
            {
                return new ToolOutcome(SessionErrors.NotOpenedForAnUpdate(request.Entry?.Tool ?? SessionToolSurface.Init, location.FullPath), IsError: true);
            }

            // The session's log is opened before the lock is taken, so that taking the lock is
            // recorded in it at the level this call asked for.
            logging = _environment.OpenSessionLog(location.FullPath, settings.Debug ? LogLevel.Debug : LogLevel.Warning);
            var sessionLogger = logging.Factory.CreateLogger<SessionManager>();

            if (movedFrom is not null)
            {
                SessionToolLog.DirectoryMoved(sessionLogger, movedFrom, location.FullPath);
            }

            var taken = await SessionLock.TryAcquireAsync(location, request, sessionLogger).ConfigureAwait(false);

            if (taken.Acquired is not { } held)
            {
                return new ToolOutcome(taken.Message, IsError: true);
            }

            held.ScopeTheCallersRecords();
            acquired = held;

            // The connection keeps who created the session, because the live session is torn down
            // by the next resume, and an open that is then refused leaves none. Recorded once the
            // record exists, so that an init whose open fails later is still this connection's. See
            // CallerConnection.Created.
            if (createdHere)
            {
                connection.Created(location.Key, held.Record.Created);
                call.MadeItsSession = true;
            }

            // The browser comes from the session's own record, because a profile belongs to the
            // browser that made it. The monitor and the theme are read for this launch and kept
            // nowhere.
            var look = WindowsLook.Read();
            var config = BrowserConfiguration.ForSession(location, settings.Headed, request.Browser, settings.Transcript, settings.Run, await HiddenUserAgentAsync(request.Browser, settings.Headed, sessionLogger, untilOpen.Token).ConfigureAwait(false), _environment.HostRegion().TimeZone, look);

            WindowsLookLog.Starting(sessionLogger, look, request.Browser, settings.Headed, settings.Run);

            // Before a browser that acts as a phone or a tablet starts on a profile that holds
            // tabs, Chromium is told to reopen them, or a tab would be lost. Once for each profile,
            // with this session's lock held. See DeviceTabs.
            var mayReopen = DeviceTabs.Concern(request.Browser, settings.Run) && DeviceTabs.MayHoldTabs(config.ProfileDirectory);

            if (mayReopen
                && !await DeviceTabs.AreKeptAsync(config.ProfileDirectory).ConfigureAwait(false)
                && await browsers.TheBrowserIsInstalledAsync(request.Browser).ConfigureAwait(false))
            {
                waitsFor = "the browser that prepares the tabs of a phone or a tablet";
                await DeviceTabs.KeepAsync(_environment, location, logging, ChildRequestIdPrefix(location), untilOpen.Token).ConfigureAwait(false);
            }

            configFile = ChildLaunch.ConfigFileIn(_environment.InstanceDirectory, $"playwright-mcp-{location.Hash[..16]}");

            var options = await ChildLaunch.CreateAsync(
                _environment.Payload,
                _environment.Paths.BrowsersDirectory,

                // This folder is what contains the files a caller names. Upstream resolves a
                // relative `filename` against the child's working folder, and refuses what lies
                // outside that folder and `outputDir`. Both are this one folder, and
                // `allowUnrestrictedFileAccess: false` keeps that check on.
                Path.Combine(location.FullPath, SessionLayout.OutputFolderName),
                configFile,
                config,
                name: $"playwright-mcp[{location.Hash[..8]}]",

                // The browser's temporary files are part of the session, so browserai_catch_up
                // names them and a destroy removes them. A launch that is killed leaves an empty
                // `playwright-artifacts-*` folder each time, which would otherwise stay in the
                // user's %TEMP%.
                temporaryDirectory: Path.Combine(location.FullPath, SessionLayout.TemporaryFolderName)).ConfigureAwait(false);

            // CA2000 is off for the two statements below: the session takes the child over, the
            // dictionary takes the session, and the finally covers every other path, but the rule
            // does not follow an `await x.DisposeAsync()` in a finally. The child's notifications
            // go to whoever drives the session when they arrive, because that can change while the
            // child lives, so the session is asked each time.
            var relayTo = new StrongBox<LiveSession?>();

            ValueTask relay(JsonRpcNotification notification, CancellationToken token) =>
                Volatile.Read(ref relayTo.Value)?.AttachedTo is { } driving
                    ? driving.RelayAsync(notification, token)
                    : ValueTask.CompletedTask;

            waitsFor = "the browser server to start";

#pragma warning disable CA2000
            child = await _environment.ConnectChild(
                options,
                logging.Factory,
                ChildRequestIdPrefix(location),
                relay,
                untilOpen.Token).ConfigureAwait(false);

            // `tools/list` is answered from the list compiled into this binary, so a child that
            // lists anything else is a broken install and the session does not open. Asked before
            // any call: no page exists yet, so none of a page's own tools can be in the answer.
            waitsFor = "the browser server to list its tools";
            await _environment.UpstreamTools.CheckSessionChildAsync(child, location.FullPath, untilOpen.Token).ConfigureAwait(false);

            // Ends the notice of a broken install, once a later session's child lists the right
            // tools again.
            if (_environment.InstallHealth is { } intact)
            {
                await intact.IntactAsync().ConfigureAwait(false);
            }

            session = new LiveSession(location, held, claim, child, settings, logging, config, configFile, _environment, await BrowserExecutableForAsync(request.Browser).ConfigureAwait(false))
            {
                NoticeGiven = noticeGiven,
            };
#pragma warning restore CA2000

            // Marked before the session is published, so that a call that names it waits for the
            // start below and does not reach the child ahead of it, and so that a client that goes
            // does not take the session with it for having no browser yet.
            if (startTheBrowser)
            {
                browserStart = session.BeginTheBrowserStart();
                running = session.Running(onlyWaits: false);
                countdown = session.Idle?.Call();
            }

            // Attached before it is published too, so that no other connection finds it with nobody
            // driving it and takes it over.
            session.AttachTo(connection);
            session.WhenIdleFires(claims.OnIdleFiredAsync);
            session.WhenTheBrowserEndsOnItsOwn(claims.OnTheBrowserEndedAsync);
            Volatile.Write(ref relayTo.Value, session);

            // The folder was free, so an entry that still stands is of a session that has been let go
            // and only has to leave the dictionary. Waited for before the opening is recorded, because
            // a call that ends here has opened nothing.
            while (_live.TryGetValue(location.Key, out var going))
            {
                waitsFor = "the end of the browser that was open in this folder before";
                await going.Released.WaitAsync(untilOpen.Token).ConfigureAwait(false);
            }

            // The close that nobody recorded is written first, dated when it was found, and then
            // this opening. Both before the session is published: from then on a call can close it, and a
            // close that stood before the opening would read as an opening that nobody closed. The session
            // opens whether or not this succeeds.
            await RecordTheOpeningAsync(
                held,
                request.Entry?.Tool ?? SessionToolSurface.Init,

                // As the record stood when the lock was taken. Another BrowserAI can have written that
                // close since this call read it.
                unrecorded is not null && taken.Holder?.LastClose is { Value.Cause: SessionCloseCause.Unrecorded } nobodyRecorded ? nobodyRecorded : null,
                settings,
                sessionLogger).ConfigureAwait(false);

            // It can have ended since it listed its tools, and a session without it serves no call.
            if (child.ChildHasGone)
            {
                await session.RecordTheServerEndedAsync().ConfigureAwait(false);
                throw new IOException("The browser server ended before the session was open.");
            }

            // The dictionary owns everything above from here on. Only a call that holds the folder's lock
            // adds an entry, so none stands here.
            if (!underWay.TryPublish(session))
            {
                // The opening is in the record, so its end has to be too.
                await session.RecordTheReleaseAsync(SessionCloseCause.Updating, by: null, detail: null).ConfigureAwait(false);

                // By a resume, also after an init: the folder has its record by now.
                var refused = SessionErrors.NotOpenedForAnUpdate(SessionToolSurface.Resume, location.FullPath);

                SessionToolLog.NotOpenedForAnUpdate(sessionLogger, location.FullPath);
                await held.SettleOpeningAsync(SessionStore.Failed, Encoding.UTF8.GetBytes(refused)).ConfigureAwait(false);

                // A session is there now, so it is on the list like any other.
                await _index.RecordAsync(location).ConfigureAwait(false);

                return new ToolOutcome(refused, IsError: true);
            }

            handedOver = true;

            // The call that opened the session named it, so its countdown starts now, and the
            // answer below can say so.
            session.NoteActivity();

            // The row that taking the lock wrote is settled here and not earlier. It is written
            // before the child is launched, so that a launch that hangs still leaves a record of
            // what the folder was for. How a resume that starts the browser itself ends is known only
            // after that start. A close that comes before the answer is no failure of the opening: it has
            // a row of its own after this one.
            if (!startTheBrowser)
            {
                await held.SettleOpeningAsync(SessionStore.Successful, failure: null).ConfigureAwait(false);
            }

            await _index.RecordAsync(location).ConfigureAwait(false);
            SessionToolLog.Opened(sessionLogger, location.FullPath, settings.Headed, createdHere);

            if (why is not null)
            {
                SessionToolLog.Why(sessionLogger, SessionToolSurface.Resume, why);
            }

            // The resume starts the browser itself and says what it reopened. A browser that is not
            // installed cannot be started, and then the first browser call starts it. See
            // TabRestore.
            (string Note, SessionClosure? Ended)? started = null;

            if (startTheBrowser)
            {
                // The caller's token ends the caller's wait and not the start: the session is open
                // and recorded by now, and the start also closes the blank page. It has a limit of
                // its own: what the opening left of the one above.
                var left = SessionTimes.BrowserStartCap - _environment.Clock.GetElapsedTime(began);
                var starting = StartTheBrowserAsync(session, request.Browser, mayReopen, browserStart!, left > TimeSpan.Zero ? left : TimeSpan.Zero);

                // The start lets the waiting calls go itself, possibly after this method has ended,
                // so the finally below must not.
                browserStart = null;

                // Observed, so that the failure of a start whose caller has gone is not an
                // exception nobody read.
                _ = starting.ContinueWith(
                    static task => _ = task.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);

                try
                {
                    started = await starting.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    TabRestoreLog.CallerLeftTheStart(session.Logger, location.FullPath);
                    await held.SettleOpeningAsync(
                        SessionStore.Failed,
                        Encoding.UTF8.GetBytes($"The caller stopped waiting while the browser was starting. The start went on{(session.Ended is null ? ", and the session is open" : string.Empty)}.")).ConfigureAwait(false);
                    throw;
                }
            }

            // A session that came to its end while its browser started is not ready. What the start
            // found says nothing then, and the reason of the end is the answer. A destroy records
            // none, because the record goes with it.
            var answer = started?.Ended is { } end && !session.IsBeingDestroyed
                ? new ToolOutcome(ClosedBeforeTheAnswer(location.FullPath, CloseReasons.Of(end, connection), notes), IsError: true)
                : await DescribeAsync(
                    session,
                    started is { } start ? [.. notes, start.Note] : notes,
                    closing: settings.Headed ? SettingsHoldBack.HeadedHint : null).ConfigureAwait(false);

            if (_environment.BeforeAnOpeningIsAnswered is { } hold)
            {
                await hold().ConfigureAwait(false);
            }

            // Its browser server can have ended since it was published or since its browser started, and nothing else
            // asks for that here.
            if (session.Child.ChildHasGone)
            {
                await session.RecordTheServerEndedAsync().ConfigureAwait(false);
            }

            // Nor is one that has been closed since. Where this call starts the browser, a close that somebody asked for
            // waits for the start and comes after it, so there only an end that nobody asked for counts. Asked last,
            // because the answer is made from the disk, and that takes a while.
            if (!answer.IsError && session.Ended is { } closed && (!startTheBrowser || LiveSession.EndedWithNobodyAsking(closed.Cause)))
            {
                session.NoticeGiven = noticeGiven;
                answer = new ToolOutcome(ClosedBeforeTheAnswer(location.FullPath, CloseReasons.Of(closed, connection), notes), IsError: true);
            }

            // Nothing is left to settle for a call that started no browser.
            await held.SettleOpeningAsync(
                answer.IsError ? SessionStore.Failed : SessionStore.Successful,
                answer.IsError ? Encoding.UTF8.GetBytes(answer.Text) : null).ConfigureAwait(false);

            return answer;
        }
        catch (InstallIsBrokenException broken)
        {
            // The child's tools differ from the list in this binary. That is a broken install and
            // no runtime that failed to start, and the exception's own message names the first tool
            // that differs.
            SessionToolLog.CouldNotOpen(_logger, location.FullPath, broken);
            await FailedAsync(acquired, broken).ConfigureAwait(false);

            // The person is told too, by a toast and a notice on the page. The model reads the
            // refusal below either way, because this never throws.
            if (_environment.InstallHealth is { } health)
            {
                await health.BrokenAsync(broken.Difference ?? "a difference the check did not name").ConfigureAwait(false);
            }

            return new ToolOutcome(broken.Message, IsError: true);
        }
        catch (Exception collision) when (collision is FirefoxProfileLockedException or ProfileUnusableException)
        {
            // Not told as a runtime that failed to start: nothing was started, on purpose, and the
            // exception's message already says what to do.
            SessionToolLog.CouldNotOpen(_logger, location.FullPath, collision);
            await FailedAsync(acquired, collision).ConfigureAwait(false);

            return new ToolOutcome(collision.Message, IsError: true);
        }
        catch (OperationCanceledException) when (!handedOver && cancellationToken.IsCancellationRequested)
        {
            // Before the finally lets go of the record: a row without an outcome reads as a call that still runs,
            // or whose BrowserAI ended.
            if (acquired is not null)
            {
                await acquired.SettleOpeningAsync(
                    SessionStore.Failed,
                    Encoding.UTF8.GetBytes("The caller stopped waiting before the session was open, so it was not opened.")).ConfigureAwait(false);
            }

            throw;
        }
        catch (OperationCanceledException) when (!handedOver && limit.IsCancellationRequested)
        {
            return await didNotStartAsync(new TimeoutException($"The opening was not done after {SessionErrors.Duration(SessionTimes.BrowserStartCap)}, and BrowserAI still waited for {waitsFor}.")).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return await didNotStartAsync(failure).ConfigureAwait(false);
        }
        finally
        {
            // A start that never ran lets every waiting call go on.
            _ = browserStart?.TrySetResult();

            // Before the session is judged or disposed below, because both ask whether a call runs on it.
            running?.Dispose();
            countdown?.Dispose();

            // A connection that ended while this open ran has already detached what it found in the
            // dictionary, and this session was not in it yet. Asked after the add, so that one of
            // the two always sees the other, after the opening is settled, so that the record says
            // it opened, and also when the open was cut short after that.
            if (handedOver && !connection.IsOpen && session!.DetachFrom(connection))
            {
                await claims.JudgeDetachedAsync(session, connection).ConfigureAwait(false);
            }

            if (!handedOver)
            {
                if (session is not null)
                {
                    // Built, but it never reached the dictionary. Disposing it releases the lock,
                    // the child, the claim and the log.
                    await session.DisposeAsync().ConfigureAwait(false);
                }
                else
                {
                    if (child is not null)
                    {
                        await child.DisposeAsync().ConfigureAwait(false);
                    }

                    if (configFile is not null)
                    {
                        await ChildLaunch.DeleteFilesAsync(configFile).ConfigureAwait(false);
                    }

                    // A failed open must not leave the folder owned. The record stays on disk, so
                    // the next resume can say who had it.
                    if (acquired is not null)
                    {
                        await acquired.DisposeAsync().ConfigureAwait(false);
                    }

                    // Nor may it leave the browsers folder claimed: a shared claim that nobody
                    // releases would keep every reinstall away for as long as this process runs.
                    claim.Dispose();

                    // Last, so that the release above is still recorded in it.
                    logging?.Dispose();
                }
            }
        }

        async Task<ToolOutcome> didNotStartAsync(Exception failure)
        {
            SessionToolLog.CouldNotOpen(_logger, location.FullPath, failure);
            await FailedAsync(acquired, failure).ConfigureAwait(false);

            return new ToolOutcome(
                SessionErrors.BrowserRuntimeDidNotStart(location.FullPath, InWords(failure)),
                IsError: true);
        }
    }

    /// <summary>
    /// Starts the browser of a resumed session, says what it reopened, and lets the calls that wait
    /// for it go on, however it ended.
    /// </summary>
    /// <remarks>
    /// It takes no token of the caller's, see where it is called. After <paramref name="cap"/> it
    /// stops waiting for a browser server that does not answer, because every call on the session waits
    /// for this, its close included.
    /// </remarks>
    /// <param name="session">The session, published and gated.</param>
    /// <param name="browser">Its browser family.</param>
    /// <param name="mayReopen">
    /// Whether a Chromium's profile may hold tabs to reopen. A Firefox's is asked itself.
    /// </param>
    /// <param name="settled">
    /// What the waiting calls wait for, from <see cref="LiveSession.BeginTheBrowserStart"/>.
    /// </param>
    /// <param name="cap">What the opening left of <see cref="SessionTimes.BrowserStartCap"/>.</param>
    /// <returns>
    /// The note for the resume's answer, and how the session came to its end while the browser
    /// started, or <c>null</c> when it did not. The end is read before the waiting calls go on, so
    /// that a close they make is not taken for one made during the start.
    /// </returns>
    private async Task<(string Note, SessionClosure? Ended)> StartTheBrowserAsync(LiveSession session, string browser, bool mayReopen, TaskCompletionSource settled, TimeSpan cap)
    {
        // Of its own, because the start goes on when its caller has gone.
        using var running = session.Running(onlyWaits: false);
        using var limit = new CancellationTokenSource(cap, _environment.Clock);
        var cameUp = false;

        try
        {
            var note = await startAsync(limit.Token).ConfigureAwait(false);

            // Once more for a browser that came up and could not be found, or told from its helpers. A person can
            // use its window from now on, and that counts only for one that is watched. Not after a start that failed:
            // that browser can still be ending, and its end would close the session that the next call can still use.
            if (cameUp || session.BrowserWasSeenUp)
            {
                session.WatchTheBrowser();
            }

            // However the start ended, a session without a browser server can serve no call.
            if (session.Child.ChildHasGone)
            {
                await session.RecordTheServerEndedAsync().ConfigureAwait(false);
            }

            return (note, session.Ended);
        }
        finally
        {
            _ = settled.TrySetResult();
        }

        async Task<string> startAsync(CancellationToken cancellationToken)
        {
            try
            {
                if (!await browsers.TheBrowserIsInstalledAsync(browser).ConfigureAwait(false))
                {
                    return WhatTheFirstBrowserCallReopens;
                }

                var isFirefox = BrowserConfiguration.IsFirefox(browser);
                var start = isFirefox
                    ? await TabRestore.StartFirefoxAsync(session, _environment.Clock, cancellationToken).ConfigureAwait(false)
                    : await TabRestore.ReopenAsync(session, mayReopen, readsErrorPages: false, _environment.Clock, cancellationToken).ConfigureAwait(false);

                cameUp = start.Outcome is not BrowserStartOutcome.DidNotStart;

                return TabRestore.Note(start, isFirefox ? "Firefox" : "Chromium");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                TabRestoreLog.OutOfTime(session.Logger, session.Location.FullPath, session.BrowserWasSeenUp, SessionTimes.BrowserStartCap);

                return TabRestore.OutOfTime(session.BrowserWasSeenUp);
            }
        }
    }

    /// <summary>
    /// The full path of a browser's executable, by which a session's exit watch finds the browser's
    /// main process, or <c>null</c> for a browser this build does not provision.
    /// </summary>
    private async Task<string?> BrowserExecutableForAsync(string browser) =>
        ProvisionedBrowsers.ExecutableWithin(browser) is { } within
            ? Path.Combine(await _environment.Provisioner.DirectoryForAsync(browser).ConfigureAwait(false), within)
            : null;

    /// <summary>
    /// Writes the opening's statement into the record the open has just taken, after the close
    /// nobody recorded when there is one.
    /// </summary>
    /// <param name="held">The open's lock.</param>
    /// <param name="tool">The tool that opened it.</param>
    /// <param name="unrecorded">
    /// The close nobody recorded, read before the open, or <c>null</c>.
    /// </param>
    /// <param name="settings">
    /// What this run uses, written when it differs from the newest in the record. A later resume is
    /// compared with it.
    /// </param>
    /// <param name="logger">The session's own logger.</param>
    private static async Task RecordTheOpeningAsync(SessionLock held, string tool, Statement<RecordedClose>? unrecorded, SessionRunSettings settings, ILogger logger)
    {
        try
        {
            if (unrecorded is { } found)
            {
                await held.RecordCloseAsync(found.Value.Write(), CloseReasons.Of(found)).ConfigureAwait(false);
            }

            await held.AppendLifecycleAsync(RecordFields.Opened, tool).ConfigureAwait(false);
            _ = await held.AppendSettingsAsync(settings.Write()).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is SqliteException or ObjectDisposedException)
        {
            SessionLog.CloseNotRecorded(logger, held.Location.FullPath, "opening", failure);
        }
    }

    /// <summary>
    /// The user agent that a hidden Chromium sends in place of its own, or <c>null</c> for a headed
    /// launch or a Firefox one.
    /// </summary>
    /// <remarks>
    /// A hidden Chromium sends what a visible one sends, read off the browser itself. The first
    /// session on a new PC opens while its browser is still being downloaded, so there is none to
    /// ask. It then sends what this build's Playwright gives a visible Chromium, see
    /// <see cref="HeadedUserAgent.Expected"/>, and the next resume asks again.
    /// </remarks>
    /// <param name="browser">The session's browser.</param>
    /// <param name="headed">Whether this launch has a window.</param>
    /// <param name="logger">The session's own logger.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    private async Task<string?> HiddenUserAgentAsync(string browser, bool headed, ILogger logger, CancellationToken cancellationToken)
    {
        if (headed || BrowserConfiguration.IsFirefox(browser))
        {
            return null;
        }

        if (_environment.HeadedUserAgent is { } seam)
        {
            return seam(browser);
        }

        if ((await _environment.Provisioner.PeekAsync(browser).ConfigureAwait(false)).State is not ProvisioningState.Installed
            || ProvisionedBrowsers.ExecutableWithin(browser) is not { } within)
        {
            UserAgentLog.NotInstalledYet(logger, browser);
            return HeadedUserAgent.Expected();
        }

        return await HeadedUserAgent.ForAsync(
            Path.Combine(await _environment.Provisioner.DirectoryForAsync(browser).ConfigureAwait(false), within),
            _environment.InstanceDirectory,
            logger,
            cancellationToken).ConfigureAwait(false) ?? HeadedUserAgent.Expected();
    }

    /// <summary>
    /// Settles the row of a call that took the folder and did not end well, with what went wrong in
    /// words.
    /// </summary>
    /// <remarks>
    /// It runs before the lock is let go. The session never opened, so this row is the only trace of
    /// the attempt in its record, and an agent that reads the session back learns here why the
    /// browser would not start. The exception with its stack is in BrowserAI's log, through
    /// <see cref="SessionToolLog.CouldNotOpen"/>.
    /// </remarks>
    private static Task FailedAsync(SessionLock? acquired, Exception failure) =>
        acquired?.SettleOpeningAsync(SessionStore.Failed, Encoding.UTF8.GetBytes(InWords(failure))) ?? Task.CompletedTask;

    /// <summary>What an exception and its causes say, each once, without type names or a stack.</summary>
    /// <remarks>
    /// The causes too, because the first message can name only what failed, such as the program that
    /// could not be started. What Windows said about it is then in the inner one.
    /// </remarks>
    private static string InWords(Exception failure)
    {
        var words = SessionErrors.Sentence(failure.Message);

        for (var cause = failure.InnerException; cause is not null; cause = cause.InnerException)
        {
            // An exception can quote its cause in its own message.
            if (!words.Contains(cause.Message.TrimEnd(), StringComparison.Ordinal))
            {
                words = $"{words} {SessionErrors.Sentence(cause.Message)}";
            }
        }

        return words;
    }

    /// <summary>The prefix of the ids that this session's requests to its child carry.</summary>
    private static string ChildRequestIdPrefix(SessionPath location) => $"browserai-{location.Hash[..8]}-";

    /// <summary>What a call answers that has opened a session or found it open, or that the session is gone when a destroy came first.</summary>
    /// <param name="session">The session.</param>
    /// <param name="notes">What the call has to tell of it, each without its <c>NOTE: </c> prefix.</param>
    /// <param name="lead">The answer's first line, when there is one.</param>
    /// <param name="closing">The answer's last line, when there is one.</param>
    public async Task<ToolOutcome> DescribeAsync(LiveSession session, IReadOnlyList<string> notes, string? lead = null, string? closing = null)
    {
        var record = session.Lock.Record;
        var text = new StringBuilder();

        // The answer's first line, when the call has one thing to say before anything else.
        if (lead is not null)
        {
            _ = text.Append(lead).Append('\n');
        }

        foreach (var note in notes)
        {
            _ = text.Append("NOTE: ").Append(note).Append('\n');
        }

        if (!session.CreatedHere && !session.NoticeGiven)
        {
            session.NoticeGiven = true;

            _ = text.Append("NOTE: you are driving a session this connection did not create; it was opened ")
                .Append(Stamp(record.Created))
                .Append(". Another agent may be using it.\n");
        }

        if (session.Lock.GateWasAbandoned)
        {
            _ = text.Append("NOTE: the per-directory lock was found abandoned by a process that died holding it. The session was taken, but whatever that process was writing may be incomplete.\n");
        }

        if (text.Length is not 0)
        {
            _ = text.Append('\n');
        }

        _ = text
            .Append("Session ready. Pass session='").Append(session.Location.FullPath).Append("' on every browser tool call.\n")
            .Append("  directory: ").Append(session.Location.FullPath).Append('\n')
            .Append("  browser: ").Append(record.Browser).Append('\n')

            // The parameter's own words, and not that a window is open: mostly no browser has
            // started yet when this is answered.
            .Append("  headed: ").Append(session.Settings.Headed ? "true -- this run's browser has a visible window" : "false")
            .Append('\n')

            // The idle setting that the countdown runs on.
            .Append("  ").Append(IdleSetting.ParameterName).Append(": ").Append(session.Settings.Idle.ToString())
            .Append(session.Settings.Idle.IsNever
                ? " -- this browser is never closed for being idle"
                : session.Settings.Headed
                    ? $" -- the browser closes after {session.Settings.Idle.InWords()} with no call naming this session and nobody using its window"
                    : $" -- the browser closes after {session.Settings.Idle.InWords()} with no call naming this session")
            .Append('\n')
            .Append("  profile: ").Append(Path.Combine(session.Location.FullPath, SessionLayout.ProfileFolderName)).Append('\n')
            .Append("  output: ").Append(Path.Combine(session.Location.FullPath, SessionLayout.OutputFolderName))
            .Append(" -- the files the tools write land here, a trace and a transcript in folders of their own. Pass a plain 'filename' such as login.png: a path outside this directory is refused by the browser server. A name that already exists is OVERWRITTEN.\n")
            .Append("  downloads: ").Append(Path.Combine(session.Location.FullPath, SessionLayout.DownloadsFolderName)).Append('\n')
            .Append("  purpose: ").Append(RecordText.OneLine(record.Purpose)).Append('\n')
            .Append("  created: ").Append(Stamp(record.Created)).Append("   last used: ").Append(Stamp(record.LastUsed)).Append('\n')
            .Append(Size(session))
            .Append("  browserProvisioning: ").Append(await browsers.ProvisioningAsync(record.Browser).ConfigureAwait(false)).Append('\n');

        if (session.Config.HarPath is { } har)
        {
            _ = text
                .Append("  ⚠️ NETWORK CAPTURE IS ON for this run: '").Append(har)

                // The browser writes the file when it closes, so a caller that reads it earlier
                // finds nothing.
                .Append("'. Every request and response, headers included, is recorded, and that file is written in clear text when the browser closes properly, with every bearer token and session cookie that crossed the wire. ")
                .Append("Close with ").Append(SessionToolSurface.Close).Append(" before you read it: a browser that is killed loses the recording. Service workers are BLOCKED while it is on, so the site may behave differently from an ordinary run. Delete the file when you are done with it.\n");
        }

        _ = text.Append(HowItGotHere(record));

        // Only the sessions under the same folder, and never all of this machine's, which would
        // bring other projects' sessions into the conversation.
        if (Path.GetDirectoryName(session.Location.FullPath) is { Length: > 0 } root
            && await BeneathAsync(root).ConfigureAwait(false) is { } beneath)
        {
            var siblings = beneath
                .Where(directory => !string.Equals(directory, session.Location.FullPath, StringComparison.OrdinalIgnoreCase))
                .ToList();

            _ = text.Append("  other sessions under ").Append(root).Append(": ")
                .Append(siblings.Count.ToString(CultureInfo.InvariantCulture));

            if (siblings.Count is not 0)
            {
                _ = text.Append(" -- ").Append(string.Join(", ", siblings.Take(10).Select(directory => Path.GetFileName(directory))));
            }

            _ = text.Append('\n');
        }

        // The answer's last line, when the call has one thing to leave the caller with.
        if (closing is not null)
        {
            _ = text.Append(closing).Append('\n');
        }

        // Asked last, because what is above is read from the disk, and that takes a while.
        return session.IsBeingDestroyed
            ? new ToolOutcome(SessionErrors.SessionWasDeletedWhileTheCallWaited(session.Location.FullPath, another: false), IsError: true)
            : new ToolOutcome(text.ToString(), IsError: false);
    }

    /// <summary>
    /// The line that says what size the session's pages have: its viewport, or the device that
    /// brings one.
    /// </summary>
    private static string Size(LiveSession session) =>
        session.Settings.Run.Device is { } device
            ? $"  device: {device} -- its page size, screen, sharpness, touch and user agent, in this session's {session.Lock.Record.Browser} and not in the device's own browser\n"
            : $"  viewport: {session.Settings.Run.Viewport} -- a screenshot arrives at this size unscaled, so it is what one costs you\n";

    /// <summary>
    /// The directories of the sessions under a root, newest use first, for the line in the answer
    /// of an <c>init</c> or a resume that names the others.
    /// </summary>
    /// <remarks>
    /// <see cref="CanonicalPath"/> makes the prefix, as everywhere, so that this and the index
    /// cannot disagree about what is under a root.
    /// </remarks>
    /// <param name="root">The canonical directory the sessions sit under.</param>
    /// <returns>
    /// The directories, or <c>null</c> when the index cannot be listed: the session is open all the
    /// same, and its answer then says nothing about others.
    /// </returns>
    private async Task<List<string>?> BeneathAsync(string root)
    {
        var prefix = CanonicalPath.PrefixOf(root);
        var entries = new List<(string Directory, DateTimeOffset LastUsed)>();
        IReadOnlyList<SessionIndexEntry> followed;

        try
        {
            followed = await _index.FollowUnderAsync(prefix).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            SessionToolLog.IndexCouldNotBeListed(_logger, failure);
            return null;
        }

        foreach (var entry in followed)
        {
            if (entry.Session is not { } session || entry.Record is not { } record)
            {
                continue;
            }

            entries.Add((session.FullPath, record.LastUsed));
        }

        entries.Sort((left, right) => right.LastUsed.CompareTo(left.LastUsed));

        return [.. entries.Select(entry => entry.Directory)];
    }
}
