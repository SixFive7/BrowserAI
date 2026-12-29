// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.App.Page;
using BrowserAI.Background;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Logging;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using BrowserAI.Storage;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Sessions;

/// <summary>The session tools, and the live sessions they create.</summary>
/// <remarks>
/// The folder is a session's identity. There is no token, because a model that is compacted forgets
/// a token, while a path can always be found again. Every refusal names a way out that is not the
/// call that just failed, or a caller would repeat it for ever.
/// </remarks>
internal sealed class SessionManager : IAsyncDisposable
{
    /// <summary>The browser <c>browserai_init</c> uses when the caller names none.</summary>
    /// <remarks>
    /// Chromium, because it is the most widely used. <c>browserai_reinstall_browser</c> has no
    /// default on purpose: a family chosen by omission there would delete a working browser.
    /// </remarks>
    public const string DefaultBrowser = ProvisionedBrowsers.Chromium;

    /// <summary>
    /// The sentence <c>browserai_destroy</c> uses when it could not remove everything.
    /// </summary>
    /// <remarks>
    /// A constant so that tests find the exact words. Destroy does not promise that the folder is
    /// gone, because Windows keeps a file that a browser still has mapped, and releases it only
    /// some time after the browser ended. It promises to name what is left.
    /// </remarks>
    public const string SurvivorsHeading = "item(s) could not be removed, because something still has them open:";

    /// <summary>
    /// How many of the items that are left an answer names. The count in its sentence is always the
    /// full one.
    /// </summary>
    public const int SurvivorsNamed = 20;

    /// <summary>
    /// What a resume says when it found this session's browser server dead and started a new one.
    /// </summary>
    /// <remarks>
    /// A browser server that crashes loses the same as one that is killed: cookies and
    /// <c>localStorage</c> in Chromium, <c>localStorage</c> in Firefox. Which store it is cannot be
    /// foretold, so the caller is told to read back.
    /// </remarks>
    public const string ChildWasRelaunched =
        "the browser server for this session had died, and this resume started a new one with the per-run settings it asked for. The session's directory, profile and log are on disk and "
        + "unchanged -- but what is on disk is not everything that was written: a browser that did not shut down cleanly had no chance "
        + "to write it to disk, and measurement says recent cookie and localStorage writes may be gone, while IndexedDB and CacheStorage survive. "
        + "Read any stored value back before you rely on it. Nothing that lived only in the old process survived it: anything a previous call left on a page is gone.";

    /// <summary>
    /// What a resume says about the browser that the first browser call will start.
    /// </summary>
    /// <remarks>
    /// A resumed Firefox session gets this only when its browser is not installed yet. Otherwise
    /// the resume starts the browser itself, and <see cref="FirefoxRestore.Note"/> says what came
    /// back.
    /// </remarks>
    public const string WhatTheFirstBrowserCallReopens =
        "the first browser call after this starts the browser, and its own session restore reopens the tabs this profile last recorded, if any. "
        + "Refs from earlier snapshots do not carry over: call browser_tabs and browser_snapshot before you act, because the selected tab may not be the one you left.";

    /// <summary>
    /// The first line of a resume that asked for exactly what the live session runs with.
    /// </summary>
    /// <remarks>
    /// A purpose is the one thing such a resume changes, because it is a statement in the record
    /// and no setting of the run. No idle time is named, because the agent may have set another
    /// one.
    /// </remarks>
    /// <param name="browserUp">Whether the session's browser is up.</param>
    /// <param name="purposeChanged">Whether the call passed a purpose, which was recorded.</param>
    /// <param name="never">Whether the session's idle setting is never.</param>
    public static string AlreadyLive(bool browserUp, bool purposeChanged, bool never = false) =>
        $"The session is already live, so nothing changed{(purposeChanged ? " but its recorded purpose, which is now the one you passed" : string.Empty)}: "
        + (browserUp
            ? "its browser, its tabs and its settings are as they were."
            : "its browser has not started yet, and the first browser call starts it with the settings the session already has.")
        + (never
            ? " It has no idle countdown, because its idle setting is never."
            : " This call started its idle countdown again, as every call that names the session does.");

    /// <summary>What <c>browserai_close</c> answers once the browser has closed itself.</summary>
    public const string ClosedByTheAgent =
        "Closed. The browser closed itself, so what it held is written to disk, and the session is kept: its profile with the logins and cookies, its site storage, and its tabs with their history. "
        + "Every browser call that names this session is refused until browserai_resume opens it again. "
        + "The tabs reopen when the browser starts again: at that resume in a Firefox session, at the first browser call after it in a Chromium one.";

    /// <summary>What <c>browserai_close</c> answers when no browser was up.</summary>
    /// <remarks>
    /// The session is closed all the same, and no close is sent, because upstream would start a
    /// browser in order to close it.
    /// </remarks>
    public const string ClosedWithNoBrowserUp =
        "Closed. No browser had started in this session, so nothing was lost. "
        + "Every browser call that names this session is refused until browserai_resume opens it again.";

    /// <summary>
    /// What <c>browserai_close</c> answers when the browser did not finish closing within
    /// <see cref="SessionTimes.BrowserCloseCap"/>.
    /// </summary>
    /// <remarks>
    /// The browser is then killed, and Chromium can need 30 seconds to write a cookie to disk.
    /// </remarks>
    public const string ClosedWhenTheCapRanOut =
        "Closed, but the browser did not finish closing within a minute, so BrowserAI ended it: what it had not yet written to disk may be lost, recent cookie and localStorage writes first. "
        + "The session is kept with everything that reached the disk. Every browser call that names this session is refused until browserai_resume opens it again.";

    /// <summary>
    /// What <c>browserai_close</c> answers when the browser server ended before it had answered the
    /// close, so that nobody can say whether the browser finished.
    /// </summary>
    public const string ClosedWhenTheServerEnded =
        "Closed, but the session's browser server ended before the browser had finished closing: what the browser had not yet written to disk may be lost, recent cookie and localStorage writes first. "
        + "The session is kept with everything that reached the disk. Every browser call that names this session is refused until browserai_resume opens it again.";

    /// <summary>
    /// What <c>browserai_close</c> answers when the browser server answered the close with an error
    /// before it came to closing the browser.
    /// </summary>
    public const string ClosedWhenTheCloseFailed =
        "Closed, but the browser server answered the close with an error, so BrowserAI ended the browser: what it had not yet written to disk may be lost, recent cookie and localStorage writes first. "
        + "The session is kept with everything that reached the disk. Every browser call that names this session is refused until browserai_resume opens it again.";

    /// <summary>
    /// What is said of the network capture when a browser did not close properly. The browser
    /// writes the HTTP Archive only as it closes.
    /// </summary>
    public const string TheCaptureIsLost =
        "This run's network capture is written only when the browser closes properly, so it is lost.";

    /// <summary>
    /// <see cref="TheCaptureIsLost"/> with a space before it, or nothing for a run that captures
    /// nothing.
    /// </summary>
    private static string AboutTheCapture(LiveSession live) =>
        live.Settings.Run.CaptureNetwork ? $" {TheCaptureIsLost}" : string.Empty;

    /// <summary>What <c>browserai_close</c> answers when the session was closed already.</summary>
    public static string AlreadyClosed(string reason) =>
        $"Nothing was done: this session was already closed. {reason} {SessionToolSurface.Resume} opens it again.";

    /// <summary>
    /// What <c>browserai_close</c> answers when the session's browser server had ended on its own.
    /// </summary>
    public const string ServerHadAlreadyEnded =
        "Nothing was done: this session's browser server had already ended, so there was no browser to close. "
        + "browserai_resume starts a new one. A browser that ends without a clean close keeps only what it had already written to disk.";

    /// <summary>
    /// What <c>browserai_close</c> answers for a session that exists and that no BrowserAI holds.
    /// <c>lastClose</c> is <c>null</c> when the record knows of no close.
    /// </summary>
    public static string NotOpenSoNothingToClose(string path, string? lastClose) =>
        $"Nothing was done: '{path}' is not open, so it has no browser to close. "
        + (lastClose is null ? string.Empty : $"Its last close: {lastClose} ")
        + $"{SessionToolSurface.Resume} opens it again.";

    /// <summary>
    /// What a resume says when the close it made to change the settings ran out of time.
    /// </summary>
    public const string SwitchedWhenTheCapRanOut =
        "the browser did not finish closing within a minute, so BrowserAI ended it before opening it with the new settings: what it had not yet written to disk may be lost, recent cookie and localStorage writes first.";

    /// <summary>
    /// What a resume says when the browser server ended during the close it made to change the
    /// settings.
    /// </summary>
    public const string SwitchedWhenTheServerEnded =
        "the session's browser server ended before the browser had finished closing for the new settings: what the browser had not yet written to disk may be lost, recent cookie and localStorage writes first.";

    /// <summary>
    /// What a resume says when the browser server answered the close it made to change the settings
    /// with an error.
    /// </summary>
    public const string SwitchedWhenTheCloseFailed =
        "the browser server answered the close for the new settings with an error, so BrowserAI ended the browser before opening it with them: what it had not yet written to disk may be lost, recent cookie and localStorage writes first.";

    /// <summary>
    /// What a resume says when it applied its settings by starting a new child, in a session that
    /// had no browser up.
    /// </summary>
    public const string AppliedWithNoBrowserUp =
        "no browser was up in this session, so this resume applied the per-run settings it was asked for by starting a new browser server. No page was open to lose.";

    /// <summary>
    /// What a resume says when it took over a session whose client had gone and whose browser was
    /// kept.
    /// </summary>
    public const string KeptWhileItsClientWasAway =
        "the client that was driving this session went away, and BrowserAI kept its browser running, so nothing was closed and nothing needed restoring: "
        + "the pages, tabs and everything in them are as they were left. Refs from snapshots taken before are still valid only while those pages are unchanged; take a new snapshot if you are unsure.";

    /// <summary>
    /// What a resume says when it opened a session whose browser had been closed: why it was
    /// closed, and what is kept after that kind of close.
    /// </summary>
    /// <param name="closure">How and when the browser was closed.</param>
    /// <param name="asking">
    /// The connection resuming, so that a close it made itself reads as its own.
    /// </param>
    public static string ResumedAfterAClose(SessionClosure closure, CallerConnection? asking = null)
    {
        ArgumentNullException.ThrowIfNull(closure);

        var kept = CloseReasons.WasACleanClose(closure)
            ? "Measured after this kind of close, the reopened tabs keep their history, sessionStorage, typed text and session cookies, and the profile keeps persistent cookies, localStorage and IndexedDB. "
                + "A page that was the answer to a form POST does not come back as it was: Chromium shows an error page and Firefox fetches it again without its form data."
            : closure.Cause is SessionCloseCause.WindowClosed
                ? "Measured after a person closed the window, Chromium reopens its tabs with their typed text but without the session cookies or sessionStorage, and Firefox reopens only the first of its tabs, with the session cookies."
                : closure.Cause is SessionCloseCause.LastTabClosed or SessionCloseCause.BrowserEnded
                    ? "No tab was open when it ended, so none is reopened."
                    : "A browser that ends without a clean close keeps only what it had already written to disk, so read any stored value back before you rely on it.";

        return $"{CloseReasons.Of(closure, asking)} This resume started a new browser server with the per-run settings it asked for. {kept}";
    }

    /// <summary>
    /// What a resume answers when the session was closed again while the resume was starting its
    /// browser.
    /// </summary>
    /// <param name="path">The session directory.</param>
    /// <param name="reason">Why it was closed, from <see cref="CloseReasons"/>.</param>
    /// <param name="notes">The resume's own notes, each without its <c>NOTE: </c> prefix.</param>
    public static string ClosedWhileItsBrowserStarted(string path, string reason, IReadOnlyList<string> notes) =>
        $"The session at '{path}' was opened, and it was closed again while this resume was still starting its browser, so no browser is open in it. {reason} "
        + $"Call {SessionToolSurface.Resume} with directory='{path}' again to open it."
        + string.Concat(notes.Select(static note => $"\nNOTE: {note}"));

    /// <summary>
    /// What a resume says about a session this process did not hold: why its browser was last
    /// closed.
    /// </summary>
    public static string LastClosed(Statement<RecordedClose> close) =>
        $"why this session was last closed: {CloseReasons.Of(close)}";

    /// <summary>
    /// The line for a session whose record was last written by another version of BrowserAI.
    /// </summary>
    /// <remarks>
    /// A note and no refusal: only the caller's tool list can be out of date. It is on a resume and
    /// on <c>browserai_catch_up</c> and not on browser calls, where nobody would read it.
    /// </remarks>
    public static string ServedByADifferentVersion(string recorded) =>
        $"this session's record was last written by BrowserAI {recorded} and the BrowserAI serving you now is {BuildVersion.Current}. "
        + "Nothing is wrong and nothing needs repairing -- the directory, the profile and the log are unchanged and this session works normally. "
        + "What may be stale is the tool list you are calling from, because a tool name can have been added, removed or renamed between those two versions, and a call to a name that has gone reads as your mistake and not as a moved surface. "
        + "Your client keeps the list it fetched, so only a reconnect of BrowserAI or a new conversation brings the new one.";

    /// <summary>
    /// One line per item, up to <see cref="SurvivorsNamed"/>, and a sentence when the list was cut.
    /// </summary>
    /// <remarks>
    /// That sentence is not indented as the items are, or it would be read as one of them.
    /// </remarks>
    internal static string Listing(IReadOnlyList<string> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        var listing = string.Join("\n", items.Take(SurvivorsNamed));

        return items.Count <= SurvivorsNamed ? listing : $"{listing}\n{TruncationNote(items.Count)}";
    }

    /// <summary>The sentence a cut list ends with.</summary>
    internal static string TruncationNote(int total) =>
        $"Only the first {SurvivorsNamed.ToString(CultureInfo.InvariantCulture)} are listed; the "
        + $"{total.ToString(CultureInfo.InvariantCulture)} above is the whole tally, so "
        + $"{(total - SurvivorsNamed).ToString(CultureInfo.InvariantCulture)} more are not named here.";

    private readonly ConcurrentDictionary<string, LiveSession> _live = new(StringComparer.Ordinal);

    /// <summary>The sessions this process is deleting right now, by their key.</summary>
    private readonly ConcurrentDictionary<string, DestroyMark> _destroying = new(StringComparer.Ordinal);
    private readonly SessionEnvironment _environment;
    private readonly SessionIndex _index;
    private readonly ILogger _logger;
    private readonly BackgroundPageFolders _folders;
    private int _disposed;
    /// <summary>What <see cref="_shutdownCause"/> holds before anything was declared.</summary>
    private const int Undeclared = -1;

    private int _shutdownCause = Undeclared;

    /// <summary>What <see cref="WhenDestroyed"/> was given.</summary>
    private Action<SessionPath>? _destroyed;

    /// <summary>Whether this manager made the input check, and so disposes it.</summary>
    private readonly bool _ownsTheInputWatch;

    /// <summary>Creates the manager over one process's environment.</summary>
    public SessionManager(
        SessionEnvironment environment,
        ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        // One input check for the whole process. It starts nothing until a visible session joins
        // it.
        _ownsTheInputWatch = environment.InputWatch is null;
        _environment = _ownsTheInputWatch
            ? environment with { InputWatch = VisibleInputWatch.ForThisDesktop(loggerFactory.CreateLogger<VisibleInputWatch>()) }
            : environment;
        _logger = loggerFactory.CreateLogger<SessionManager>();
        _index = new SessionIndex(environment.Paths, _logger);

        // The one measurement of the session folders, which the page and browserai_list both read.
        _folders = new BackgroundPageFolders(_index, () => Held().Select(static session => session.Directory), _environment.Clock);
    }

    /// <summary>
    /// The measured sizes of the session folders, for <c>browserai_list</c> and the page.
    /// </summary>
    public IPageFolders Folders => _folders;

    /// <summary>The browsers root, so that a refusal can name the folder.</summary>
    public string BrowsersDirectory => _environment.Paths.BrowsersDirectory;

    /// <summary>The session that drives a folder in this process, if there is one.</summary>
    /// <remarks>
    /// Every forwarded call comes through here, so it does not resolve the path. A spelling that is
    /// not canonical misses, and <see cref="ExplainUnknownSessionAsync"/> then names the right one.
    /// </remarks>
    public LiveSession? Find(string? directory) =>
        Located(directory) is { } location && _live.TryGetValue(location.Key, out var session) ? session : null;

    /// <summary>
    /// The session folder a call named, or <c>null</c> when what it named cannot be one.
    /// </summary>
    public static SessionPath? Located(string? directory)
    {
        if (CanonicalPath.Of(directory, PathOrigin.Read, SessionToolSurface.SessionParameter).Canonical is not { } canonical)
        {
            return null;
        }

        try
        {
            return SessionPath.For(canonical);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Sets what runs when a session has been deleted: the results of its calls go with it. Set
    /// once.
    /// </summary>
    public void WhenDestroyed(Action<SessionPath> destroyed) => Volatile.Write(ref _destroyed, destroyed);

    /// <summary>
    /// Every session this process holds, in no particular order. Read from memory without a lock,
    /// so that it never waits on a session.
    /// </summary>
    public IReadOnlyList<Coordination.HeldSession> Held() =>
        [.. _live.Values.Select(static live =>
        {
            var driving = live.AttachedTo;

            return new Coordination.HeldSession(
                live.Location.FullPath,
                live.Lock.Record.Purpose,
                live.BrowserIsOpen,
                Headed: live.Settings.Headed,
                Kept: live.IsDetached,
                DrivenBy: driving?.ClientName,
                DrivenThrough: driving?.ClientProcessId,
                IdleCloseAt: live.Idle?.ClosesAt,
                LastUsedAt: live.LastActivity,
                NeverCloses: live.Idle is null);
        })];

    /// <summary>
    /// Every held session's folder and its child's job, for the page's CPU and memory reading.
    /// </summary>
    /// <remarks>
    /// The job is <c>null</c> where the child is no process. A session that closes during the
    /// reading closes its job, and the reading leaves it out.
    /// </remarks>
    public IReadOnlyList<(string Directory, Interop.JobObject? Job)> Jobs() =>
        [.. _live.Values.Select(static live => (live.Location.FullPath, live.Child.Job))];

    /// <summary>
    /// Every open session's idle countdown, for the updater and the dashboard. Read from memory,
    /// because it is asked every second. A closed session is not listed.
    /// </summary>
    public IReadOnlyList<SessionCountdown> Countdowns() =>
        [.. _live.Values.Select(static live => live.Countdown()).OfType<SessionCountdown>()];

    /// <summary>
    /// A call named a session: when this process has it open, its countdown starts again. Called
    /// before anything can refuse the call.
    /// </summary>
    public void NoteActivity(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        Find(directory)?.NoteActivity();
    }

    /// <summary>
    /// Whether a session this caller drives has its window on the person's screen.
    /// </summary>
    public bool HasAVisibleWindow(string? directory, CallerConnection connection) =>
        !string.IsNullOrWhiteSpace(directory) && Find(directory) is { WindowIsVisible: true } session && session.IsDrivenBy(connection);

    /// <summary>
    /// Why a <c>session</c> argument led to nothing: no usable path, no session there, or a session
    /// that this process is not driving. Apart, because each has another way out.
    /// </summary>
    public static async Task<string> ExplainUnknownSessionAsync(string tool, string session)
    {
        SessionPath location;

        try
        {
            location = Resolve(session, SessionToolSurface.SessionParameter);
        }
        catch (SessionToolException failure)
        {
            return failure.Message;
        }

        try
        {
            if (await SessionLock.ReadRecordAsync(location).ConfigureAwait(false) is not { } record)
            {
                return SessionErrors.SessionNamesNoSession(tool, location.FullPath);
            }

            // Only a session that nobody holds has a last close.
            var lastClose = SessionLock.ProbeLiveness(location).State is SessionLiveness.NotHeld && record.LastClose is { } close
                ? CloseReasons.Of(close)
                : null;

            return SessionErrors.SessionNotOpen(tool, location.FullPath, lastClose);
        }
        catch (SessionRecordException failure)
        {
            // A record that cannot be read is still a session. Calling it absent would send the
            // caller to an init over it.
            return $"'{location.FullPath}' holds a record this build cannot read, so '{tool}' was not run and nothing was changed. {failure.Message}";
        }
    }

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

        if (session.Closed is { } closure)
        {
            return SessionErrors.SessionWasClosed(tool, path, closure, caller);
        }

        // Every other end of a session records a close first.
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
    /// Turns a <c>browserai_page_tool</c> call into the <c>tools/call</c> for the session's child,
    /// or into a refusal.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Asked of the live tab at every call and never cached, because after a navigation the same
    /// name is another page's code. The page is checked before the name, because a caller whose tab
    /// has moved must hear that and not that the tool is missing.
    /// </para>
    /// <para>
    /// The page's arguments go to the child as they are, because their schema is the page's.
    /// </para>
    /// </remarks>
    public static async Task<PageToolResolution> ResolvePageToolAsync(
        LiveSession live,
        JsonObject? arguments,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(live);

        string name;
        string? page;
        JsonNode? sending;

        try
        {
            name = Required(arguments, SessionToolSurface.NameParameter);
            page = Optional(arguments, SessionToolSurface.PageParameter);
            sending = ArgumentObject(arguments);
        }
        catch (SessionToolException wrongShape)
        {
            return PageToolResolution.Refused(wrongShape.Message);
        }

        var listed = await live.Child.AskAsync(ToolsListMethod, new JsonObject(), cancellationToken).ConfigureAwait(false);

        if (listed.Response?.Result is not JsonObject list)
        {
            return PageToolResolution.Refused(
                SessionErrors.PageToolIsNotOnThePage(name, []));
        }

        var present = PageTools.In(list);

        if (page is { Length: > 0 } expected)
        {
            var tabs = await live.Child.AskAsync(
                ToolsCallMethod,
                new JsonObject
                {
                    ["name"] = TabsTool,
                    ["arguments"] = new JsonObject { ["action"] = TabsList },
                },
                cancellationToken).ConfigureAwait(false);

            var listing = WireJson.TextOf(tabs.Response?.Result);

            if (PageTools.CurrentTabUrl(listing) is not { } actual)
            {
                return PageToolResolution.Refused(
                    SessionErrors.PageToolCurrentPageIsUnknown(
                        name,
                        expected,
                        listing is { Length: > 0 } said ? $"\"{said}\"" : "it said nothing this build could read"));
            }

            if (!string.Equals(actual, expected, StringComparison.Ordinal))
            {
                return PageToolResolution.Refused(SessionErrors.PageToolPageHasMoved(name, expected, actual));
            }
        }

        var wanted = PageTools.WireNameFor(name);
        var matches = present.Where(tool => PageTools.WireNameMatches(tool.WireName, wanted)).ToList();

        if (matches.Count is 0)
        {
            // Only when the rule found nothing: the tool is there under the page's own name, so
            // upstream has changed how it builds the wire names.
            var titled = present.Where(tool => string.Equals(tool.Title, name, StringComparison.Ordinal)).ToList();

            return PageToolResolution.Refused(
                titled is [var only]
                    ? SessionErrors.PageToolNameDoesNotFollowTheRule(name, wanted, only.WireName)
                    : SessionErrors.PageToolIsNotOnThePage(name, present));
        }

        if (matches.Count > 1)
        {
            return PageToolResolution.Refused(SessionErrors.PageToolIsAmbiguous(name, matches));
        }

        return PageToolResolution.Forwarding(
            name,
            matches[0].WireName,
            new JsonObject
            {
                ["name"] = matches[0].WireName,
                ["arguments"] = sending,
            });
    }

    /// <summary>Runs one of BrowserAI's own tools.</summary>
    /// <param name="call">
    /// The call, with the connection that a session it opens or takes over is attached to.
    /// </param>
    /// <param name="tool">The tool's name.</param>
    /// <param name="arguments">Its arguments, as they arrived.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    public async Task<ToolOutcome> InvokeAsync(CallInHand call, string tool, JsonObject? arguments, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);

        var connection = call.Connection;

        try
        {
            return tool switch
            {
                SessionToolSurface.Init => await InitAsync(call, arguments, cancellationToken).ConfigureAwait(false),
                SessionToolSurface.Resume => await ResumeAsync(call, arguments, cancellationToken).ConfigureAwait(false),
                SessionToolSurface.Close => await CloseAsync(connection, arguments, cancellationToken).ConfigureAwait(false),
                SessionToolSurface.CatchUp => await CatchUpAsync(connection, arguments).ConfigureAwait(false),
                SessionToolSurface.List => await ListAsync(arguments).ConfigureAwait(false),
                SessionToolSurface.Destroy => await DestroyAsync(connection, arguments).ConfigureAwait(false),
                SessionToolSurface.ChangePurpose => await ChangePurposeAsync(connection, arguments).ConfigureAwait(false),
                SessionToolSurface.ReinstallBrowser => await ReinstallBrowserAsync(call, arguments, cancellationToken).ConfigureAwait(false),
                _ => new ToolOutcome(SessionToolSurface.NotOneOfOurs(tool), IsError: true),
            };
        }
        catch (SessionToolException failure)
        {
            // A look writes its own row, also when it is refused, once it has a reason to write in it.
            var hasItsRow = tool is SessionToolSurface.CatchUp && !string.IsNullOrWhiteSpace(WireJson.Text(WireJson.Member(arguments, SessionToolSurface.WhyParameter)));

            return new ToolOutcome(failure.Message, IsError: true) { IsUnrecorded = !hasItsRow };
        }
        catch (SessionRecordException failure)
        {
            return new ToolOutcome(failure.Message, IsError: true);
        }
        catch (SqliteException failure) when ((Optional(arguments, "session") ?? Optional(arguments, "directory")) is { } named)
        {
            // Some tools write a row before they change anything. Without this a row that cannot be
            // written would reach the caller as "An error occurred."
            return new ToolOutcome(
                SessionErrors.SessionLogCouldNotBeWritten(tool, Resolve(named, "session").DataFile, failure.Message),
                IsError: true);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// All sessions at once and each browser asked to close first, because the client may kill this
    /// process soon: Claude Code 2.1.288 does about a second after it closes the input. A close
    /// that never answers is bounded by <see cref="SessionTimes.BrowserCloseCap"/>.
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        await CloseEverySessionAsync(Declared ?? SessionCloseCause.ServerShutDown).ConfigureAwait(false);

        // After every session has left it.
        if (_ownsTheInputWatch)
        {
            _environment.InputWatch?.Dispose();
        }
    }

    /// <summary>Closes every session this process holds, at once, and goes on serving.</summary>
    /// <remarks>
    /// Apart from <see cref="DisposeAsync"/>, because an update that fails to hand over leaves this
    /// process running, and new sessions still need the manager.
    /// </remarks>
    public async Task CloseEverySessionAsync(SessionCloseCause cause)
    {
        var sessions = new List<LiveSession>();

        foreach (var key in _live.Keys)
        {
            if (_live.TryRemove(key, out var session))
            {
                sessions.Add(session);
            }
        }

        await Task.WhenAll(sessions.Select(session => shutDownAsync(session, cause))).ConfigureAwait(false);

        static async Task shutDownAsync(LiveSession session, SessionCloseCause cause)
        {
            await session.CloseTheBrowserForShutdownAsync(cause).ConfigureAwait(false);
            await session.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Says why this process's shutdown closes its sessions, which each session records. Unsaid, it
    /// is <see cref="SessionCloseCause.ServerShutDown"/>.
    /// </summary>
    public void ShuttingDownBecause(SessionCloseCause cause)
    {
        if (cause is not (SessionCloseCause.Updating or SessionCloseCause.Stopped or SessionCloseCause.Failed or SessionCloseCause.ServerShutDown))
        {
            throw new ArgumentOutOfRangeException(nameof(cause), cause, "A shutdown closes its sessions for an update, a stop, a failure or a client that went away.");
        }

        Volatile.Write(ref _shutdownCause, (int)cause);
    }

    /// <summary>The cause <see cref="ShuttingDownBecause"/> was told, or <c>null</c>.</summary>
    private SessionCloseCause? Declared =>
        Volatile.Read(ref _shutdownCause) is var declared and not Undeclared ? (SessionCloseCause)declared : null;

    /// <summary>How many sessions this process holds right now.</summary>
    public int HeldCount => _live.Count;

    /// <summary>What a call that names a session found open at its folder.</summary>
    private sealed record ClaimedSession
    {
        /// <summary>The session, claimed for the call's connection, or <c>null</c> when none is open here.</summary>
        /// <remarks>The call goes on with this object. Looked up once more, the folder can give another one.</remarks>
        public LiveSession? Live { get; init; }

        /// <summary>Whether its own client had gone, and the call's connection has taken it over.</summary>
        public bool TakenOver { get; init; }

        /// <summary>
        /// The <see cref="SessionRecord.Origin"/> of the session that was open when the call first
        /// looked, or <c>null</c> when none was.
        /// </summary>
        public string? Origin { get; init; }

        /// <summary>Why the call cannot go on, or <c>null</c>.</summary>
        public string? Refusal { get; init; }
    }

    /// <summary>
    /// Claims the session that is open at a folder for a connection, or says why it cannot. Every
    /// tool that does something with an open session gets it here.
    /// </summary>
    /// <remarks>
    /// One that is being let go is waited for, because this process holds its lock until then. Then
    /// the folder is looked at again, because another chat can have opened the session meanwhile, or
    /// deleted it and made a new one. A new one is refused: the caller asked about the first.
    /// </remarks>
    /// <param name="tool">The tool that names the session.</param>
    /// <param name="why">Its reason, for the log of a session that another conversation drives.</param>
    /// <param name="location">The folder.</param>
    /// <param name="connection">The connection that asks.</param>
    /// <param name="cutTheCloseShort">
    /// Whether a release that waits for a close is to end that close, which only a destroy asks for:
    /// it deletes what the close would save.
    /// </param>
    /// <param name="origin">What an earlier look of the same call found, or <c>null</c>.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    private async Task<ClaimedSession> ClaimAsync(string tool, string why, SessionPath location, CallerConnection connection, bool cutTheCloseShort, string? origin, CancellationToken cancellationToken)
    {
        while (_live.TryGetValue(location.Key, out var found))
        {
            // Under any spelling of the folder. The look by the call's own text, before this, finds
            // only the canonical one.
            found.NoteActivity();

            origin ??= found.Lock.Record.Origin;

            if (!string.Equals(found.Lock.Record.Origin, origin, StringComparison.Ordinal))
            {
                return new ClaimedSession { Origin = origin, Refusal = SessionErrors.SessionWasDeletedWhileTheCallWaited(location.FullPath, another: true) };
            }

            switch (found.Claim(connection, out var holder))
            {
                case SessionClaim.Releasing:
                    if (cutTheCloseShort)
                    {
                        found.CutTheCloseShort();
                    }

                    await found.Released.WaitAsync(cancellationToken).ConfigureAwait(false);
                    continue;

                case SessionClaim.HeldElsewhere:
                    var driven = SessionErrors.SessionDrivenByAnotherClient(tool, location.FullPath, holder!.Conversation());

                    await RecordTheRefusalAsync(found.Lock, found.Logger, tool, why, driven).ConfigureAwait(false);

                    return new ClaimedSession { Origin = origin, Refusal = driven };

                case SessionClaim.TakenOver:
                    if (found.Logger.IsEnabled(LogLevel.Information))
                    {
                        var taking = connection.Describe();

                        SessionToolLog.TakenOver(found.Logger, location.FullPath, taking);
                    }

                    return new ClaimedSession { Live = found, Origin = origin, TakenOver = true };

                default:
                    return new ClaimedSession { Live = found, Origin = origin };
            }
        }

        return new ClaimedSession { Origin = origin };
    }

    /// <summary>
    /// Detaches every session a connection drove, once that connection has ended, and lets each one
    /// go or keeps it for a client that comes back.
    /// </summary>
    public async Task DetachAsync(CallerConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        _ = connection.End();

        foreach (var live in _live.Values)
        {
            if (live.DetachFrom(connection))
            {
                await JudgeDetachedAsync(live, connection).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// What happens to a session whose client went: let go when there is nothing to keep, and
    /// otherwise kept with something that will end it.
    /// </summary>
    /// <remarks>
    /// The idle countdown ends a kept session. One with a window, or set to never, is also looked
    /// at every <see cref="LiveSession.DetachedWindowLook"/>, and let go once its browser has gone.
    /// </remarks>
    private async Task JudgeDetachedAsync(LiveSession live, CallerConnection connection)
    {
        // Judged once more as the release is reserved. Until then a chat that comes back can take the
        // session over, and then nothing of this may be recorded or ended.
        if (NothingToKeepOf(live) is { } nothingToKeep
            && (await ReleaseDetachedAsync(live, nothingToKeep, () => NothingToKeepOf(live) is not null, recordItsEndAsync).ConfigureAwait(false) || !live.IsDetached))
        {
            return;
        }

        // The clauses are built only when the line is written.
        if (live.Logger.IsEnabled(LogLevel.Information))
        {
            var ended = connection.Describe();
            var until = live.Idle is { } idle
                ? $"until it has gone {SessionErrors.Duration(idle.Period)} with no call{(live.Settings.Headed ? " and nobody using its window, or until its window is closed" : string.Empty)}, when the session is let go"
                : $"for as long as its browser is up: its idle setting is never, so it is looked at every {SessionErrors.Duration(LiveSession.DetachedWindowLook)} and let go once its browser has gone";

            SessionToolLog.KeptWithoutAClient(live.Logger, live.Location.FullPath, ended, until);
        }

        // The look catches a window that the person closed and that the wait on the browser missed.
        if (live.Idle is null || live.Settings.Headed)
        {
            // Recorded as a window that a person closed, as for a session that has a client.
            live.WatchTheWindowWhileDetached(session =>
            {
                session.TheBrowserEnded(exitCode: null);
                return ReleaseDetachedAsync(session, "its window was closed");
            });
        }

        // The background's own end and not a client that went: an update told the relay to end, or
        // the shutdown has said why it closes.
        Task recordItsEndAsync() =>
            live.Child.ChildHasGone ? live.RecordTheServerEndedAsync()
            : (connection.EndedFor ?? Declared) is { } ending ? live.RecordTheBackgroundsEndAsync(ending, connection.Conversation())
            : live.RecordTheReleaseAsync(connection.Conversation(), "no browser was open");
    }

    /// <summary>
    /// Why there is nothing to keep of a session whose client went, or <c>null</c> when there is.
    /// </summary>
    private static string? NothingToKeepOf(LiveSession live) =>
        live.Closed is not null ? "its browser had already been closed, so there was nothing to keep"
            : live.Child.ChildHasGone ? "its browser server had ended, so there was nothing to keep"
            // A call that still runs may be starting the browser, and it goes on without its
            // client.
            : !live.BrowserIsOpen && !live.HasACallRunning ? "no browser was up, so there was nothing to keep"
            : null;

    /// <summary>The idle timer fired: a session nobody drives is let go.</summary>
    private async Task OnIdleFiredAsync(LiveSession live)
    {
        if (!live.IsDetached)
        {
            return;
        }

        await ReleaseDetachedAsync(
            live,
            live.Closed is not null
                ? "the idle close ended its browser"
                : "the idle timer fired and found no browser up").ConfigureAwait(false);
    }

    /// <summary>Tears a detached session down and lets its folder go.</summary>
    /// <remarks>
    /// It stays in the dictionary as <see cref="SessionClaim.Releasing"/> until the teardown has
    /// finished, so that a resume waits for this process's own lock and does not take it for
    /// another holder's.
    /// </remarks>
    /// <param name="live">The session.</param>
    /// <param name="why">Why it is let go, for the log.</param>
    /// <param name="still">Whether that is still so, asked as the release is reserved.</param>
    /// <param name="first">
    /// What is recorded before the teardown. Only once the release is reserved: recorded earlier, it
    /// would close a session that a chat takes over in between.
    /// </param>
    /// <returns>Whether the release was this call's to do.</returns>
    private async Task<bool> ReleaseDetachedAsync(LiveSession live, string why, Func<bool>? still = null, Func<Task>? first = null)
    {
        if (!live.TryBeginRelease(still))
        {
            return false;
        }

        try
        {
            try
            {
                if (first is not null)
                {
                    await first().ConfigureAwait(false);
                }
            }
            finally
            {
                await live.TearDownAsync().ConfigureAwait(false);
            }

            SessionToolLog.ReleasedWithoutAClient(_logger, live.Location.FullPath, why);
        }
#pragma warning disable CA1031 // // The child's job still ends its browser when this process ends.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            SessionToolLog.ReleaseFailed(_logger, live.Location.FullPath, failure);
        }
        finally
        {
            _ = _live.TryRemove(new KeyValuePair<string, LiveSession>(live.Location.Key, live));
            live.ReleaseFinished();
        }

        return true;
    }

    private async Task<ToolOutcome> InitAsync(CallInHand call, JsonObject? arguments, CancellationToken cancellationToken)
    {
        var connection = call.Connection;

        // First, and held until the session's browser is closed: this claim is what keeps a
        // reinstall from deleting the browsers. A call that meets a running reinstall is checked
        // first and then waits for its end.
        var shared = await MaintenanceLock.TakeSharedAsync(_environment.Paths.BrowsersDirectory).ConfigureAwait(false);
        var claim = shared.Lock;
        var (denial, denialDetail) = (shared.Denial, shared.Detail);

        // The claim passes to the session when OpenAsync is reached and the local is set to null
        // there, so that the finally covers every path that does not get that far. CA2000
        // understands only this shape, so a flag would not do.

        try
        {
            if (claim is null && denial is MaintenanceDenial.Unreachable)
            {
                return await TheRootCouldNotBeOpenedAsync(SessionToolSurface.Init, arguments, denialDetail).ConfigureAwait(false);
            }

            var named = Required(arguments, "directory");
            var location = Resolve(named, "directory", out var verdict);
            var purpose = Required(arguments, "purpose");
            var browser = Browser(arguments, "browser", DefaultBrowser, ProvisionedBrowsers.Families);

            var asked = Asked(SessionToolSurface.Init, arguments);

            // Asked without a lock, and only to give the full answer for a session that exists,
            // open here or not. A record that appears after this look is caught by
            // `RefuseAnExistingRecord` below, under the folder's gate. Moving this look under the
            // gate would answer for a live session with a shorter sentence about who holds the
            // file.
            if (await ExistingAsync(location).ConfigureAwait(false) is { } existing)
            {
                return await RefuseAsync(SessionToolSurface.Init, arguments, existing).ConfigureAwait(false);
            }

            if (FolderWithoutSessionsAround(location) is { } emptied)
            {
                return new ToolOutcome(SessionErrors.NoSessionInAFolderBrowserAiEmpties(location.FullPath, emptied), IsError: true);
            }

            if (ProgramFolderAround(location) is { } program)
            {
                return new ToolOutcome(SessionErrors.NoSessionInTheProgramFolder(location.FullPath, program), IsError: true);
            }

            // A folder that holds anything is held back once, before anything is made in it. One
            // answer carries this and the warning about the idle time, because the same call sent
            // again must go through.
            var holds = await FolderContents.OfAsync(location).ConfigureAwait(false);

            // Refused every time: a second try would tell BrowserAI nothing more.
            if (holds.CannotBeListed is { } said)
            {
                return new ToolOutcome(SessionErrors.FolderCannotBeRead(location.FullPath, said), IsError: true);
            }

            if (SessionLayout.FolderThatIsALink(location) is { } link)
            {
                return new ToolOutcome(SessionErrors.SessionFolderIsALink(link), IsError: true);
            }

            // A session is its whole folder, so one inside another is told of with its path.
            var others = await NestedSessions.OfAsync(location, _index, holds.IsEmpty).ConfigureAwait(false);

            // An init has no last run to compare with, so of the settings only an idle time longer
            // than the default is held back.
            var longerIdle = asked.Idle.IsLongerThanTheDefaultFor(asked.Headed) ? asked : null;
            var regretted = holds.IsEmpty && longerIdle is null && !others.Any
                ? null
                : HeldBackCall.OfAnInit(location.Key, browser, asked, holds, others);

            if (regretted is not null && !connection.HeldBack.WasTold(regretted, call.Came))
            {
                return HoldBack(regretted, others.Any
                    ? SessionErrors.SessionBesideOthersHeldBack(location.FullPath, holds, others, longerIdle)
                    : holds.IsEmpty
                        ? SessionErrors.LongerIdleHeldBack(asked)
                        : SessionErrors.FolderWithFilesHeldBack(location.FullPath, holds, longerIdle));
            }

            // After everything that can refuse the call or hold it back, and before anything is
            // made. Then from the start, because the folder can hold something else by then.
            if (claim is null)
            {
                return await OnceTheReinstallIsOverAsync(call, SessionToolSurface.Init, arguments, () => InitAsync(call, arguments, cancellationToken), cancellationToken).ConfigureAwait(false);
            }

            // A folder that was there can hold a profile with tabs, for which the same goes as in a
            // resume.
            if (await TheTabsNeedAMissingBrowserAsync(location, browser, asked.Run).ConfigureAwait(false))
            {
                claim.Dispose();
                claim = null;

                return await OnceTheBrowserIsThereAsync(call, SessionToolSurface.Init, arguments, location, browser, () => InitAsync(call, arguments, cancellationToken), cancellationToken).ConfigureAwait(false);
            }

            try
            {
                await SessionLayout.CreateAsync(location).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return new ToolOutcome(
                    $"'{location.FullPath}' could not be created ({failure.Message}). Nothing was changed. Name a directory BrowserAI can write to.",
                    IsError: true);
            }

            // The claim now belongs to the session.
            var held = claim;
            claim = null;

            var opened = await OpenAsync(
                connection,
                location,
                new SessionLockRequest
                {
                    Browser = browser,
                    Purpose = purpose,

                    // The purpose is the first row of the log. An init has no `why`, because two
                    // fields for the same reason get one thoughtful answer and one repetition.
                    Entry = new SessionCall(SessionToolSurface.Init, purpose),

                    // The half of the refusal above that the look without a lock cannot guarantee.
                    RefuseAnExistingRecord = true,
                },
                asked,
                createdHere: true,
                SpellingNote(named, location, verdict) is { } note ? [note] : [],
                held,
                cancellationToken).ConfigureAwait(false);

            // One that did not open is not held back again: its caller was told.
            if (!opened.IsError)
            {
                connection.HeldBack.WentThrough(regretted);
            }

            return opened;
        }
        finally
        {
            claim?.Dispose();
        }
    }

    /// <summary>
    /// The folder a session's folder is or lies in that may hold no session, or <c>null</c>. Both paths
    /// have every link and every other spelling resolved.
    /// </summary>
    private string? FolderWithoutSessionsAround(SessionPath location) =>
        _environment.FoldersWithoutSessions.FirstOrDefault(folder =>
            CanonicalPath.PrefixOf(location.FullPath).StartsWith(
                CanonicalPath.PrefixOf(CanonicalPath.Of(folder, PathOrigin.Named, "directory").Canonical ?? folder),
                StringComparison.Ordinal));

    /// <summary>
    /// Holds a call back once. That a connection was told is noted only when the answer goes out, and for the
    /// connection it goes to.
    /// </summary>
    private ToolOutcome HoldBack(HeldBackCall held, string text)
    {
        SessionToolLog.CallHeldBack(_logger, held.Tool, held.Session);

        return new(text, IsError: true) { GoesOut = reader => reader.HeldBack.Tell(held, reader.NextMoment()) };
    }

    private async Task<ToolOutcome> ResumeAsync(CallInHand call, JsonObject? arguments, CancellationToken cancellationToken)
    {
        var connection = call.Connection;

        // First, as in an init and for the same reason.
        var shared = await MaintenanceLock.TakeSharedAsync(_environment.Paths.BrowsersDirectory).ConfigureAwait(false);
        var claim = shared.Lock;
        var (denial, denialDetail) = (shared.Denial, shared.Detail);

        // Passed on as in an init.

        try
        {
            if (claim is null && denial is MaintenanceDenial.Unreachable)
            {
                return await TheRootCouldNotBeOpenedAsync(SessionToolSurface.Resume, arguments, denialDetail).ConfigureAwait(false);
            }

            var named = Required(arguments, "directory");
            var location = Resolve(named, "directory", out var verdict);
            var why = Why(arguments, SessionToolSurface.Resume);
            var appended = Optional(arguments, "purpose");

            var requested = Asked(SessionToolSurface.Resume, arguments);

            if (SessionLayout.FolderThatIsALink(location) is { } link)
            {
                return await RefuseAsync(SessionToolSurface.Resume, arguments, SessionErrors.SessionFolderIsALink(link)).ConfigureAwait(false);
            }

            var notes = new List<string>();
            var createdHere = false;
            var noticeGiven = false;

            // What this call changes, when it is one that is held back once.
            HeldBackCall? regretted = null;

            // Who drives it comes first. Another open connection's session is refused, one whose
            // client went is taken over, and one that is being let go is waited for, because this
            // process holds its lock until then.
            var claimed = await ClaimAsync(SessionToolSurface.Resume, why, location, connection, cutTheCloseShort: false, origin: null, cancellationToken).ConfigureAwait(false);

            if (claimed.Refusal is { } notToHave)
            {
                return new ToolOutcome(notToHave, IsError: true);
            }

            var already = claimed.Live;

            // Only when the browser really was kept. A session can also be taken over after its close
            // or its browser server's end, and then the answer below says what the reopen did.
            if (claimed.TakenOver && already is { Closed: null, Child.ChildHasGone: false })
            {
                notes.Add(KeptWhileItsClientWasAway);
            }

            if (already is not null)
            {
                // That this process holds the session does not say that its child lives, or that a
                // browser is up. A child reads its settings once, so they can change only with a
                // new child, which ends a browser that is up. Asked once, because two readings
                // either side of a browser that starts would differ.
                var browserUp = already.BrowserIsOpen;
                var stillLive = already.Closed is null && !already.Child.ChildHasGone;

                // A setting the call left out counts as its default. A call that differs from the
                // last run is held back once.
                var differences = SettingsHoldBack.Differences(already.Settings, requested, arguments);

                // Going back to no window is not held back, because the answers of a visible
                // session ask for exactly that call.
                var onlyHides = SettingsHoldBack.OnlyHidesTheWindow(already.Settings, requested, differences);

                regretted = differences.Count is 0 || onlyHides ? null : HeldBackCall.OfAResume(location.Key, requested, differences);

                if (regretted is not null && !connection.HeldBack.WasTold(regretted, call.Came))
                {
                    SessionToolLog.Why(already.Logger, SessionToolSurface.Resume, why);

                    var heldRow = await already.Lock.AppendAsync(SessionToolSurface.Resume, why).ConfigureAwait(false);
                    var heldBack = SessionErrors.SettingsHeldBack(
                        differences,
                        already.Settings,
                        requested,
                        !stillLive ? ResumeFinds.NotLive : browserUp ? ResumeFinds.LiveWithItsBrowserUp : ResumeFinds.LiveWithNoBrowserYet);

                    // Held back and not failed in the session's record; the client is still told
                    // that it did not go through.
                    await already.Lock.SettleAsync(heldRow, SessionStore.HeldBack, Encoding.UTF8.GetBytes(heldBack)).ConfigureAwait(false);

                    return HoldBack(regretted, heldBack);
                }

                if (stillLive && differences.Count is 0)
                {
                    SessionToolLog.Why(already.Logger, SessionToolSurface.Resume, why);

                    // Written in flight and settled after, as a forwarded call's row is, so that
                    // browserai_catch_up can say "no answer was recorded" without knowing the tool.
                    var row = await already.Lock.AppendAsync(SessionToolSurface.Resume, why).ConfigureAwait(false);

                    if (appended is not null && await PurposeRefusedAsync(already, row, RecordText.Sanitise(appended)).ConfigureAwait(false) is { } unchanged)
                    {
                        return new ToolOutcome(unchanged, IsError: true);
                    }

                    await already.Lock.SettleAsync(row, SessionStore.Successful, failure: null).ConfigureAwait(false);

                    // An entry that could not be written when the session was opened, or was lost since.
                    if (!_index.Knows(location))
                    {
                        await _index.RecordAsync(location).ConfigureAwait(false);
                    }

                    return new ToolOutcome(
                        await DescribeAsync(already, notes, lead: AlreadyLive(browserUp, purposeChanged: appended is not null, never: already.Settings.Idle.IsNever)).ConfigureAwait(false),
                        IsError: false);
                }

                // A closed session holds no browsers, so a reinstall can run beside it. Nothing of
                // the session is touched before that has ended.
                if (claim is null)
                {
                    return await OnceTheReinstallIsOverAsync(call, SessionToolSurface.Resume, arguments, () => ResumeAsync(call, arguments, cancellationToken), cancellationToken).ConfigureAwait(false);
                }

                // Nothing of the session is touched before the browser that prepares its tabs is
                // there.
                if (await TheTabsNeedAMissingBrowserAsync(location, already.Lock.Record.Browser, requested.Run).ConfigureAwait(false))
                {
                    // A reinstall asked for meanwhile would meet this claim, find no session behind
                    // it and report that another reinstall is running.
                    claim.Dispose();
                    claim = null;

                    return await OnceTheBrowserIsThereAsync(call, SessionToolSurface.Resume, arguments, location, already.Lock.Record.Browser, () => ResumeAsync(call, arguments, cancellationToken), cancellationToken).ConfigureAwait(false);
                }

                // A resume sent again after its settings were held back closes the browser itself,
                // cleanly, and the path below opens it with them.
                if (stillLive && browserUp)
                {
                    var switched = await already.CloseForTheAgentAsync(connection, why, cancellationToken, SessionCloseCause.SettingsChanged).ConfigureAwait(false);

                    var unsaved = switched switch
                    {
                        AgentClose.CapRanOut => SwitchedWhenTheCapRanOut,
                        AgentClose.ServerEnded => SwitchedWhenTheServerEnded,
                        AgentClose.Failed => SwitchedWhenTheCloseFailed,
                        _ => null,
                    };

                    if (unsaved is not null)
                    {
                        notes.Add(unsaved + AboutTheCapture(already));
                    }
                }

                // The whole session is torn down and opened again. It first waits for a close in
                // flight, because ending the child now would kill a browser that is still saving.
                // The session stays in `_live` meanwhile, so another call is told that it is
                // closed. For an instant the folder is held by nobody, and a process that takes it
                // then is named by the acquisition below.
                if (already.CloseIsInFlight)
                {
                    IdleLog.ReopenWaitsForTheClose(already.Logger, location.FullPath, SessionTimes.BrowserCloseCap);

                    await already.WaitForTheCloseInFlightAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
                }

                notes.Add(already.Closed is { } closure
                    ? ResumedAfterAClose(closure, connection)
                    : already.Child.ChildHasGone ? ChildWasRelaunched : AppliedWithNoBrowserUp);

                // Recorded before the teardown ends what is left of the session.
                if (already.Closed is null && already.Child.ChildHasGone)
                {
                    await already.RecordTheServerEndedAsync().ConfigureAwait(false);
                }

                createdHere = already.CreatedHere;
                noticeGiven = already.NoticeGiven;

                if (_live.TryRemove(new KeyValuePair<string, LiveSession>(location.Key, already)))
                {
                    await already.TearDownAsync().ConfigureAwait(false);
                }
            }

            var found = await SessionLock.ReadRecordAsync(location).ConfigureAwait(false);

            // The session that was open when this call came is the one it means.
            if (claimed.Origin is { } origin && !string.Equals(found?.Origin, origin, StringComparison.Ordinal))
            {
                return new ToolOutcome(SessionErrors.SessionWasDeletedWhileTheCallWaited(location.FullPath, another: found is not null), IsError: true);
            }

            var record = found
                ?? throw new SessionToolException(File.Exists(location.DataFile)
                    ? $"The {SessionToolSurface.Init} of '{location.FullPath}' was cut off before anything was recorded, so there is nothing to resume. "
                        + $"Call {SessionToolSurface.Init} on it to make the session, or {SessionToolSurface.Destroy} to delete the directory."
                    : $"'{location.FullPath}' has no '{SessionLayout.DataFileName}', so it is not a BrowserAI session and there is nothing to resume. "
                        + $"Call {SessionToolSurface.Init} to create one there, or name the directory of a session that exists -- {SessionToolSurface.List} will show what is under a path.");

            // Asked of the connection too. A resume whose open was refused has torn the session
            // down, and the next one would then call it somebody else's.
            createdHere = createdHere || connection.HasCreated(location.Key, record.Created);

            // Where the session was at its last opening. A purpose changed since then, or an opening that
            // failed, has already written this folder into the record, and nobody was told.
            var before = record.DirectoryWhenLastOpened;
            var isWhereItWasMade = SamePath(before, location);

            // Compared with the last run in the record. Older records have none, and then only a
            // longer idle time is held back. The guard is asked first: for a session that another
            // process holds, a hold-back would promise that the same call opens it.
            if (already is null && SessionLock.ProbeLiveness(location).State is not SessionLiveness.Held)
            {
                var madeAt = isWhereItWasMade || IsKnownHere(location, before) ? null : before;
                var opening = madeAt is null ? null : SessionErrors.SessionFromElsewhereHeldBack(location.FullPath, madeAt);
                var lastRun = record.LastRunSettings;
                var differences = lastRun is null ? [] : SettingsHoldBack.Differences(lastRun, requested, arguments);

                // One answer carries every reason, because the same call sent again must go through.
                var told = lastRun is not null && differences.Count > 0 && !SettingsHoldBack.OnlyHidesTheWindow(lastRun, requested, differences)
                    ? SessionErrors.SettingsHeldBack(differences, lastRun, requested, ResumeFinds.NotLive, opening)
                    : lastRun is null && requested.Idle.IsLongerThanTheDefaultFor(requested.Headed)
                        ? SessionErrors.LongerIdleHeldBack(requested, opening)
                        : opening is null ? null : opening + SettingsHoldBack.SendItAgain;

                if (told is not null)
                {
                    regretted = HeldBackCall.OfAResume(location.Key, requested, differences, madeAt);

                    if (!connection.HeldBack.WasTold(regretted, call.Came))
                    {
                        return HoldBack(regretted, told);
                    }
                }
            }

            if (claim is null)
            {
                return await OnceTheReinstallIsOverAsync(call, SessionToolSurface.Resume, arguments, () => ResumeAsync(call, arguments, cancellationToken), cancellationToken).ConfigureAwait(false);
            }

            // After the hold-back, which answers at once: a call that waited first would hear only
            // minutes later that it did not go through.
            if (already is null
                && await TheTabsNeedAMissingBrowserAsync(location, record.Browser, requested.Run).ConfigureAwait(false))
            {
                claim.Dispose();
                claim = null;

                return await OnceTheBrowserIsThereAsync(call, SessionToolSurface.Resume, arguments, location, record.Browser, () => ResumeAsync(call, arguments, cancellationToken), cancellationToken).ConfigureAwait(false);
            }

            string? movedFrom = null;

            if (SpellingNote(named, location, verdict) is { } spelling)
            {
                notes.Add(spelling);
            }

            // An init there is refused, and a folder can still be moved there. The resume goes on,
            // because it is the way to the logins in it.
            if (ProgramFolderAround(location) is { } program)
            {
                notes.Add(SessionErrors.SessionLiesInTheProgramFolder(program));
            }

            // Read before OpenAsync, which writes this build's version into the record. A record
            // without a version is older than that field.
            if (record.BrowserAiVersionWhenLastOpened is { Length: > 0 } stamped
                && !string.Equals(stamped, BuildVersion.Current, StringComparison.Ordinal))
            {
                notes.Add(ServedByADifferentVersion(stamped));
            }

            // The folder is the identity and the recorded path only says where it was. After a copy
            // the original still stands, and after a move it does not, which tells the two apart. A
            // copy is told and not refused: its record keeps the original's path.
            if (!isWhereItWasMade)
            {
                var original = await TheSessionAtAsync(before).ConfigureAwait(false);

                notes.Add(original is SessionThere.Stands
                    ? $"This directory is a copy of the session at '{before}', which still exists. The two are now separate sessions, and the process named in the copied record may still be using the original. Its recorded purpose and history describe the original, not this copy: read them below before acting on them, and call {SessionToolSurface.ChangePurpose} to say what this copy is for."
                    : original is SessionThere.CannotBeAsked
                        ? $"This directory was moved, or it is a copy: its record said '{RecordText.Escape(before)}', and the drive or volume of that path cannot be reached now. If the original is still there, the two are now separate sessions, and the recorded purpose and history describe the original, not this copy: read them below before acting on them. The record now says '{location.FullPath}'."
                        : $"This directory was moved or renamed: its record said '{RecordText.Escape(before)}', and there is no session there on this computer. The record has been repaired to '{location.FullPath}'.");

                // Told later, because the session's own log exists only once OpenAsync has opened
                // it.
                movedFrom = original is SessionThere.Gone ? before : null;
            }

            // Why a session this process did not hold was last closed. An opening that no close
            // followed is written down by the open below.
            Statement<RecordedClose>? unrecorded = null;

            // First, because such a session's profile can be empty while its log speaks of a login.
            if (record.DestroyLeftUnfinished is { } unfinished)
            {
                notes.Add(ADestroyHasNotFinished(unfinished, PageRoom.Widest));
            }

            if (already is null && record.LastClose is { } lastClose)
            {
                notes.Add(LastClosed(lastClose));

                if (lastClose.Value.Cause is SessionCloseCause.Unrecorded)
                {
                    unrecorded = lastClose;
                }
            }

            // A Firefox, and a Chromium that acts as a phone or a tablet, start on a blank page
            // beside the session's tabs, so the resume starts the browser itself and says what came
            // back. See FirefoxRestore and DeviceTabs.
            var startTheBrowser = BrowserConfiguration.IsFirefox(record.Browser) || DeviceTabs.Concern(record.Browser, requested.Run);

            if (!startTheBrowser)
            {
                notes.Add(WhatTheFirstBrowserCallReopens);
            }

            // Passed on as in an init.
            var held = claim;
            claim = null;

            var opened = await OpenAsync(
                connection,
                location,
                new SessionLockRequest
                {
                    Browser = record.Browser,

                    // A new statement in the record and never added to the old text. Without one the
                    // newest stays, also one that somebody gave while this call waited.
                    Purpose = appended,
                    Entry = new SessionCall(SessionToolSurface.Resume, why),
                    Origin = record.Origin,
                },
                requested,
                createdHere,
                notes,
                held,
                cancellationToken,
                movedFrom,
                why,
                noticeGiven,
                unrecorded,
                startTheBrowser).ConfigureAwait(false);

            if (!opened.IsError)
            {
                connection.HeldBack.WentThrough(regretted);
            }

            return opened;
        }
        finally
        {
            claim?.Dispose();
        }
    }

    /// <summary><c>browserai_close</c>: ends a session's browser and keeps the session.</summary>
    /// <remarks>
    /// Who may drive a session may close it, so one whose client went is taken over first. Nothing
    /// to close is an answer and no refusal. A session that another process holds is refused,
    /// because only its holder can close the browser.
    /// </remarks>
    private async Task<ToolOutcome> CloseAsync(CallerConnection connection, JsonObject? arguments, CancellationToken cancellationToken)
    {
        var location = Resolve(Required(arguments, SessionToolSurface.SessionParameter), SessionToolSurface.SessionParameter);
        var why = Why(arguments, SessionToolSurface.Close);

        var claimed = await ClaimAsync(SessionToolSurface.Close, why, location, connection, cutTheCloseShort: false, origin: null, cancellationToken).ConfigureAwait(false);

        if (claimed.Refusal is { } refused)
        {
            return new ToolOutcome(refused, IsError: true);
        }

        if (claimed.Live is not { } live)
        {
            return await NothingHereToCloseAsync(location, why).ConfigureAwait(false);
        }

        SessionToolLog.Why(live.Logger, SessionToolSurface.Close, why);

        long? row = null;
        var unrecorded = string.Empty;

        try
        {
            row = await live.Lock.AppendAsync(SessionToolSurface.Close, why).ConfigureAwait(false);
        }
        catch (SqliteException failure)
        {
            // The close goes on, as the idle one does, and its answer says that the log misses it.
            ProxyLog.LogEntryRefused(live.Logger, SessionToolSurface.Close, live.Location.FullPath, failure);
            unrecorded = SessionErrors.CloseIsNotInTheLog(live.Lock.Location.DataFile, failure.Message);
        }
        catch (ObjectDisposedException failure)
        {
            return new ToolOutcome(
                SessionErrors.SessionLogCouldNotBeWritten(SessionToolSurface.Close, live.Lock.Location.DataFile, failure.Message),
                IsError: true);
        }

        var settled = false;

        try
        {
            string answer;

            if (live.Closed is { } closure)
            {
                answer = AlreadyClosed(CloseReasons.Of(closure, connection));
            }
            else if (live.Child.ChildHasGone)
            {
                // Recorded as the close. What is left of its job goes too, so that this session
                // blocks no reinstall.
                await live.RecordTheServerEndedAsync().ConfigureAwait(false);
                await live.EndTheChildAndLetTheBrowsersGoAsync().ConfigureAwait(false);
                answer = ServerHadAlreadyEnded;
            }
            else
            {
                answer = await live.CloseForTheAgentAsync(connection, why, cancellationToken).ConfigureAwait(false) switch
                {
                    AgentClose.Closed => ClosedByTheAgent,
                    AgentClose.NothingWasOpen => ClosedWithNoBrowserUp,
                    AgentClose.CapRanOut => ClosedWhenTheCapRanOut + AboutTheCapture(live),
                    AgentClose.ServerEnded => ClosedWhenTheServerEnded + AboutTheCapture(live),
                    AgentClose.Failed => ClosedWhenTheCloseFailed + AboutTheCapture(live),

                    // Another close got there first. `Closed` is set then, and nothing sets it
                    // back.
                    _ => AlreadyClosed(CloseReasons.Of(live.Closed!, connection)),
                };
            }

            if (row is { } written)
            {
                await live.Lock.SettleAsync(written, SessionStore.Successful, failure: null).ConfigureAwait(false);
            }

            settled = true;

            return new ToolOutcome(answer + unrecorded, IsError: false);
        }
        finally
        {
            if (!settled && row is { } left)
            {
                await live.Lock.SettleAsync(
                    left,
                    SessionStore.Failed,
                    Encoding.UTF8.GetBytes("The caller stopped waiting before the close was over. The close went on, and the session's browser server was ended once it was.")).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// What <c>browserai_close</c> answers for a session this process does not hold.
    /// </summary>
    private async Task<ToolOutcome> NothingHereToCloseAsync(SessionPath location, string why)
    {
        SessionRecord? record;

        try
        {
            record = await SessionLock.ReadRecordAsync(location).ConfigureAwait(false);
        }
        catch (SessionRecordException failure)
        {
            return new ToolOutcome(failure.Message, IsError: true);
        }

        if (record is null)
        {
            return new ToolOutcome(SessionErrors.SessionNamesNoSession(SessionToolSurface.Close, location.FullPath), IsError: true);
        }

        var liveness = SessionLock.ProbeLiveness(location).State;

        if (liveness is SessionLiveness.Held)
        {
            return new ToolOutcome(SessionErrors.SessionHeldByAnotherBrowserAi(location.FullPath), IsError: true);
        }

        SessionToolLog.WhyForClosedSession(_logger, SessionToolSurface.Close, location.FullPath, why);

        // Only a session that nobody holds has a last close.
        var last = liveness is SessionLiveness.NotHeld && record.LastClose is { } close ? CloseReasons.Of(close) : null;

        return new ToolOutcome(NotOpenSoNothingToClose(location.FullPath, last), IsError: false);
    }

    /// <summary>
    /// Refuses a call of BrowserAI's own tools, and writes it into the log of the session that is
    /// open in the folder it names, when there is one.
    /// </summary>
    /// <remarks>
    /// For a refusal that comes before the call has claimed a session. A person reads that log to
    /// learn what was tried, so a refused call is in it as every other is.
    /// </remarks>
    /// <param name="tool">The tool.</param>
    /// <param name="arguments">The call's arguments, which may be what is refused.</param>
    /// <param name="refusal">What the caller is told.</param>
    private async Task<ToolOutcome> RefuseAsync(string tool, JsonObject? arguments, string refusal)
    {
        if (NamedBy(arguments) is { } location && _live.TryGetValue(location.Key, out var open))
        {
            // An init gives its reason as the session's purpose.
            var why = Said(arguments, tool is SessionToolSurface.Init ? "purpose" : SessionToolSurface.WhyParameter) ?? string.Empty;

            await RecordTheRefusalAsync(open.Lock, open.Logger, tool, why, refusal).ConfigureAwait(false);
        }

        return new ToolOutcome(refusal, IsError: true);
    }

    /// <summary>The folder a call names, or <c>null</c> when what it names cannot be one.</summary>
    private static SessionPath? NamedBy(JsonObject? arguments)
    {
        try
        {
            return (Said(arguments, SessionToolSurface.SessionParameter) ?? Said(arguments, "directory")) is { } named ? Resolve(named, "directory") : null;
        }
        catch (SessionToolException)
        {
            return null;
        }
    }

    /// <summary>An argument's text, or <c>null</c> when it is missing or is no text.</summary>
    private static string? Said(JsonObject? arguments, string name) =>
        arguments?[name] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;

    /// <summary>
    /// Writes a refused call of BrowserAI's own tools into a session's log. The refusal goes out
    /// all the same when that fails.
    /// </summary>
    private static async Task RecordTheRefusalAsync(SessionLock session, ILogger logger, string tool, string why, string refusal)
    {
        try
        {
            var row = await session.AppendAsync(tool, why).ConfigureAwait(false);

            await session.SettleAsync(row, SessionStore.Failed, Encoding.UTF8.GetBytes(refusal)).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is SqliteException or ObjectDisposedException)
        {
            ProxyLog.LogEntryRefused(logger, tool, session.Location.FullPath, failure);
        }
    }

    /// <summary>
    /// <c>browserai_catch_up</c>: what a session was doing, and what is in its folder now.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The log says what BrowserAI did, and the folder what is there. They differ, because cookies
    /// come from navigation and not from tools, so the answer keeps them apart.
    /// </para>
    /// <para>
    /// It takes no lock, because a session in use is what it exists for. It writes one row, the
    /// look itself, after the answer was read, and a look that cannot be recorded is answered all
    /// the same. After a crashed holder, reading the store also recovers its write-ahead log; where
    /// that is not allowed the read is refused, because an answer from the last checkpoint would be
    /// wrong.
    /// </para>
    /// <para>The log is numbered from its oldest entry, so a page once read never moves.</para>
    /// </remarks>
    private async Task<ToolOutcome> CatchUpAsync(CallerConnection connection, JsonObject? arguments)
    {
        var location = Resolve(Required(arguments, SessionToolSurface.SessionParameter), SessionToolSurface.SessionParameter);
        var why = Why(arguments, SessionToolSurface.CatchUp);
        var at = DateTimeOffset.Now;
        SessionRecord record;

        try
        {
            record = await SessionLock.ReadRecordAsync(location).ConfigureAwait(false)
                ?? throw new SessionToolException(
                    $"'{location.FullPath}' has no '{SessionLayout.DataFileName}', so it is not a BrowserAI session and there is nothing to catch up on. "
                    + $"Call {SessionToolSurface.List} with a directory to see the sessions beneath it, or {SessionToolSurface.Init} to create one here.");
        }
        catch (SessionRecordException unreadable)
        {
            // A record this build cannot read is one it cannot write a row into either.
            SessionToolLog.LookNotRecorded(_logger, SessionLook.Naming(connection), location.FullPath, why, unreadable.Message);
            throw;
        }

        // A look's reason goes into the session's log too, as every call's does, while this process
        // has one open.
        if (_live.TryGetValue(location.Key, out var held))
        {
            // Under any spelling of the folder, as in every other call that names an open session.
            held.NoteActivity();
            SessionToolLog.Why(held.Logger, SessionToolSurface.CatchUp, why);
        }

        // First, because it says how things stood when the call came, and reading a long log takes
        // time.
        var look = await LookByAsync(connection, location).ConfigureAwait(false);

        ToolOutcome answer;
        int page;
        long from;
        long to;

        try
        {
            (answer, page, from, to) = await ReadBackAsync(location, record, arguments).ConfigureAwait(false);
        }
        catch (SessionToolException refused)
        {
            _ = await recordAsync(SessionStore.Failed, look with { Page = PageAskedFor(arguments) }, refused.Message).ConfigureAwait(false);
            throw;
        }

        // The row is the last thing this call does with the session, so it also tells whether the
        // record, the log and the folder it has read were one session's.
        return await recordAsync(SessionStore.Successful, look with { Page = page, From = from, To = to }, refusal: null).ConfigureAwait(false)
            ? answer
            : throw new SessionToolException(RemovedWhileItWasRead(location));

        // Whether the session is still the one this call began with. A row that cannot be written
        // says nothing about that.
        async Task<bool> recordAsync(string outcome, SessionLook looked, string? refusal)
        {
            var row = new StoredLook(
                SessionRecordReader.Stamp(at),
                RecordText.Sanitise(why),
                outcome,
                SessionRecordReader.Stamp(DateTimeOffset.Now),
                refusal is null ? null : Encoding.UTF8.GetBytes(refusal),
                looked.Write());

            try
            {
                if (await SessionStore.RecordLookAsync(location.DataFile, row, record.Origin).ConfigureAwait(false))
                {
                    return true;
                }

                SessionToolLog.LookNotRecorded(_logger, looked.By, location.FullPath, why, "The session was deleted during the look, and another has been made in its directory.");
                return false;
            }
            catch (SqliteException unwritten)
            {
                // The caller has its answer, so the reason goes to the log, where somebody can
                // still find it.
                SessionToolLog.LookNotRecorded(_logger, looked.By, location.FullPath, why, unwritten.Message);
                return true;
            }
        }
    }

    /// <summary>What a look says when the session it was reading has gone.</summary>
    private static string RemovedWhileItWasRead(SessionPath location) =>
        $"The session at '{location.FullPath}' was removed while this call was reading it: "
        + (File.Exists(location.DataFile)
            ? $"another session has been made in the same directory since. Call {SessionToolSurface.CatchUp} again to read that one."
            : $"its '{SessionLayout.DataFileName}' is gone, so there is nothing to catch up on.");

    /// <summary>
    /// Who looks into a session, and who has it open at this moment. Without what the look read.
    /// </summary>
    private async Task<SessionLook> LookByAsync(CallerConnection connection, SessionPath location)
    {
        var by = SessionLook.Naming(connection);

        if (_live.TryGetValue(location.Key, out var live))
        {
            // Closed: the folder is still this process's, and nobody uses it until a resume.
            if (live.Closed is not null)
            {
                return new SessionLook(by, SessionLookState.Closed);
            }

            return live.AttachedTo switch
            {
                null => new SessionLook(by, SessionLookState.NoChat),
                { } holder when ReferenceEquals(holder, connection) => new SessionLook(by, SessionLookState.SameChat),
                { } holder => new SessionLook(by, SessionLookState.AnotherChat, SessionLook.NameOf(holder)),
            };
        }

        switch (SessionLock.ProbeLiveness(location).State)
        {
            case SessionLiveness.NotHeld:
                return new SessionLook(by, SessionLookState.Closed);

            case SessionLiveness.Held:
                break;

            default:
                return new SessionLook(by, SessionLookState.Unknown);
        }

        // By another process, or by this one while it takes the session or lets it go, which the
        // pid in the guard tells.
        try
        {
            return await LockFile.ReadAsync(location.LockFile).ConfigureAwait(false) switch
            {
                null => new SessionLook(by, SessionLookState.Unknown),
                { ProcessId: var holder } when holder == Environment.ProcessId => new SessionLook(by, SessionLookState.OpeningOrClosing),
                _ => new SessionLook(by, SessionLookState.AnotherBrowserAi),
            };
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new SessionLook(by, SessionLookState.Unknown);
        }
    }

    /// <summary>
    /// The page a refused look asked for, or <c>null</c> when it was no page number.
    /// </summary>
    private static long? PageAskedFor(JsonObject? arguments)
    {
        try
        {
            return Number(arguments, SessionToolSurface.PageParameter) ?? 1;
        }
        catch (SessionToolException)
        {
            return null;
        }
    }

    /// <summary>One page of a session's log, the oldest entry first.</summary>
    /// <remarks>
    /// Throws a <see cref="SessionToolException"/>, with a sentence of its own for a record that a
    /// destroy removed since the call found it. A page of another session made there since is never
    /// served under the first one's record.
    /// </remarks>
    /// <param name="location">The session directory.</param>
    /// <param name="origin">The <see cref="SessionRecord.Origin"/> of the record the call began with.</param>
    /// <param name="skip">How many entries stand before the page.</param>
    /// <param name="page">The page's number, for a refusal.</param>
    internal static async Task<IReadOnlyList<SessionLogRow>> PageOfAsync(SessionPath location, string origin, long skip, int page)
    {
        IReadOnlyList<SessionLogRow>? rows;

        try
        {
            rows = await SessionLock.ReadStoreAsync(
                location,
                opened => string.Equals(opened.Origin(), origin, StringComparison.Ordinal) ? SessionRecordReader.Log(opened, skip, PageSize) : null,
                RenameWindow.Budget).ConfigureAwait(false);
        }
        catch (SqliteException refused)
        {
            throw new SessionToolException(File.Exists(location.DataFile)
                ? $"'{location.DataFile}' could not be read for page {page.ToString(CultureInfo.InvariantCulture)}: {refused.Message}"
                : RemovedWhileItWasRead(location));
        }

        return rows ?? throw new SessionToolException(RemovedWhileItWasRead(location));
    }

    /// <summary>
    /// What <c>browserai_catch_up</c> answers: the log page asked for, and on page 1 the folder as
    /// it is now. With the page's number, and its first and last entry.
    /// </summary>
    private async Task<(ToolOutcome Answer, int Page, long From, long To)> ReadBackAsync(SessionPath location, SessionRecord record, JsonObject? arguments)
    {
        var asked = Number(arguments, SessionToolSurface.PageParameter);

        // Page 1 carries the folder too, so it holds the first entries that fit in a room of their
        // own. Counted from the log alone, so that the same entries are on the same page at every
        // look.
        var first = await PageOfAsync(location, record.Origin, skip: 0, page: 1).ConfigureAwait(false);
        var onPageOne = FitsOnPageOne(first);

        // An entry can have arrived since the record was read.
        var total = Math.Max(record.LogLength, first.Count);
        var pages = 1 + ((total - onPageOne + PageSize - 1) / PageSize);

        // Compared as a long and narrowed only after the check, or a huge page number wraps round
        // and another page is served.
        var wanted = asked ?? 1;

        if (wanted < 1 || wanted > pages)
        {
            throw new SessionToolException(
                $"'{SessionToolSurface.PageParameter}' = {wanted.ToString(CultureInfo.InvariantCulture)} is outside this session's log, which is "
                + $"{total.ToString(CultureInfo.InvariantCulture)} entr(ies) over {pages.ToString(CultureInfo.InvariantCulture)} page(s) of at most {PageSize.ToString(CultureInfo.InvariantCulture)}. "
                + $"Pages are numbered from the OLDEST end, so page 1 is where the session started and page {pages.ToString(CultureInfo.InvariantCulture)} is what happened most recently. Nothing was changed.");
        }

        var page = (int)wanted;
        var skip = page is 1 ? 0 : onPageOne + ((long)(page - 2) * PageSize);

        var rows = page is 1 ? [.. first.Take(onPageOne)] : await PageOfAsync(location, record.Origin, skip, page).ConfigureAwait(false);

        var text = page is 1
            ? await AroundTheLogAsync(theLog, location, record).ConfigureAwait(false)
            : theLog(int.MaxValue);

        return (new ToolOutcome(text, IsError: false), page, skip + 1, skip + rows.Count);

        string theLog(int forFailures)
        {
            var log = new StringBuilder();

            AppendTheLog(log, location, rows, page, pages, skip, total, forFailures);

            return log.ToString();
        }
    }

    /// <summary>
    /// How many of a session's first entries fit in <see cref="LogOnPageOne"/>, and one at least.
    /// </summary>
    /// <remarks>
    /// Only what never changes in an entry is counted, or an answer that comes in later would move
    /// where page 2 starts. So the text of a failure is not, and shares what is left of the page.
    /// </remarks>
    private static int FitsOnPageOne(IReadOnlyList<SessionLogRow> first)
    {
        var used = 0;

        for (var index = 0; index < first.Count; index++)
        {
            used += LengthOf(index + 1, first[index]);

            if (used > LogOnPageOne)
            {
                return Math.Max(1, index);
            }
        }

        return first.Count;
    }

    /// <summary>
    /// What an entry takes of a page, in characters, without the text of a failure and with how it
    /// ended at its longest.
    /// </summary>
    private static int LengthOf(long number, SessionLogRow row)
    {
        var alone = new StringBuilder();

        Render(alone, number, row with { Outcome = SessionStore.Successful, SettledAt = null, Failure = null });

        return alone.Length + OutcomeAtItsLongest;
    }

    /// <summary>What the text of a failure takes of a page, in characters.</summary>
    private static int LengthOfItsFailure(SessionLogRow row)
    {
        var alone = new StringBuilder();

        AppendTheFailure(alone, row, int.MaxValue);

        return alone.Length;
    }

    /// <summary>
    /// How long each failure's text may be so that all of them take no more than <c>room</c>: a
    /// short one is whole, and the long ones get an equal part of what the short ones leave.
    /// </summary>
    private static Dictionary<long, int> Shares(IReadOnlyList<SessionLogRow> rows, int room)
    {
        var shares = new Dictionary<long, int>();
        var failed = rows.Where(static row => row.Failure is { Length: > 0 }).OrderBy(LengthOfItsFailure).ToList();

        for (var index = 0; index < failed.Count; index++)
        {
            var whole = LengthOfItsFailure(failed[index]);
            var share = Math.Max(0, room) / (failed.Count - index);

            shares[failed[index].Id] = whole <= share ? int.MaxValue : Math.Max(0, share - HeldBackWith.Length - LeftOutAtItsLongest);
            room -= Math.Min(whole, share);
        }

        return shares;
    }

    /// <summary>Page 1 whole, within <see cref="PageOneLength"/>.</summary>
    /// <remarks>
    /// When it is too long it is written again with less room: fewer folders by name, and long
    /// names and texts shortened. What is left out is counted where it would have stood. The folder
    /// and the guard are read once, so that every attempt speaks of the same moment. The texts of
    /// failures get what the rest leaves, and only when that is little is the rest shortened too.
    /// </remarks>
    /// <param name="log">The log's half of the page, for a number of characters its failures may take.</param>
    /// <param name="location">The session directory.</param>
    /// <param name="record">Its record.</param>
    private async Task<string> AroundTheLogAsync(Func<int, string> log, SessionPath location, SessionRecord record)
    {
        var now = DateTimeOffset.Now;
        var destroy = DestroyOf(location, record);
        var inUse = InUse(location, record);

        // While somebody holds the session it is open, so then this is the newest close that was
        // recorded, and nothing is concluded from it.
        var held = _live.ContainsKey(location.Key) || SessionLock.ProbeLiveness(location).State is not SessionLiveness.NotHeld;
        var lastClose = held ? (record.ClosedHistory.Count is 0 ? null : record.ClosedHistory[^1]) : record.LastClose;

        var contents = await SessionInventory.OfAsync(location).ConfigureAwait(false);
        var output = await OutputSizeAsync(location).ConfigureAwait(false);
        var page = string.Empty;

        foreach (var room in PageRoom.FromTheWidest)
        {
            var rest = new StringBuilder();

            WhatIsHereNowInto(rest, location, contents, output, now, destroy, room);
            _ = rest.Append(HowItGotHere(record, room));

            var head = new StringBuilder()
                .Append("Session: ").Append(location.FullPath).Append('\n')
                .Append("  browser: ").Append(record.Browser).Append('\n')
                .Append("  created: ").Append(Stamp(record.Created)).Append("   (").Append(Age(now - record.Created)).Append(" ago)\n")
                .Append("  last touched: ").Append(Stamp(record.LastUsed)).Append("   (").Append(Age(now - record.LastUsed)).Append(" ago)\n")
                .Append("  ").Append(inUse).Append('\n')
                .Append("  ").Append(SessionErrors.Recorded(record.Purpose)).Append('\n');

            if (lastClose is { } close)
            {
                _ = head.Append("  ").Append(held ? "last recorded close" : "last close").Append(": ").Append(room.Cut(CloseReasons.Of(close))).Append('\n');
            }

            if (destroy is DestroyStands.CutOff && record.DestroyBegun is { } begun)
            {
                _ = head.Append("  NOTE: ").Append(ADestroyHasNotFinished(begun, room)).Append('\n');
            }

            // On page 1 only, because it is about the server and not about the page.
            if (record.BrowserAiVersion is { Length: > 0 } stamped
                && !string.Equals(stamped, BuildVersion.Current, StringComparison.Ordinal))
            {
                _ = head.Append("  NOTE: ").Append(ServedByADifferentVersion(stamped)).Append('\n');
            }

            if (room != PageRoom.Widest)
            {
                _ = head.Append("  ").Append(PageRoom.Marker).Append(" stands where a long name or text was shortened, so that this page is not cut on its way to you.\n");
            }

            page = $"{head}{log(int.MaxValue)}{rest}";

            if (page.Length <= PageOneLength)
            {
                return page;
            }

            // What is left beside everything else, when the failures alone made it too long.
            var left = PageOneLength - head.Length - rest.Length - log(0).Length;

            page = $"{head}{log(Math.Max(0, left))}{rest}";

            if (left >= FailuresOnPageOne && page.Length <= PageOneLength)
            {
                return page;
            }
        }

        return WholeLinesWithin(page);
    }

    /// <summary>
    /// A page as far as <see cref="PageOneLength"/> goes, with a last line that counts what is left
    /// out. The least important parts stand last.
    /// </summary>
    private static string WholeLinesWithin(string page)
    {
        if (page.Length <= PageOneLength)
        {
            return page;
        }

        const string Left = " more line(s) about this session did not fit on this page and are left out here.\n";

        var lines = page.TrimEnd('\n').Split('\n');
        var kept = new StringBuilder();
        var shown = 0;

        // Room for the last line and the digits of its count.
        while (shown < lines.Length && kept.Length + lines[shown].Length + 1 <= PageOneLength - Left.Length - PageRoom.Marker.Length - 10)
        {
            _ = kept.Append(lines[shown]).Append('\n');
            shown++;
        }

        return kept.Append("  ").Append(PageRoom.Marker).Append(' ').Append((lines.Length - shown).ToString(CultureInfo.InvariantCulture)).Append(Left).ToString();
    }

    /// <summary>
    /// The log half of a page: which page it is, its entries, and the call that fetches the next.
    /// </summary>
    private static void AppendTheLog(StringBuilder text, SessionPath location, IReadOnlyList<SessionLogRow> rows, int page, long pages, long skip, long total, int forFailures)
    {
        // What changes from one moment to the next is on page 1 only. The folder and the guard are
        // read anew at each call, so two pages that repeated them could disagree. The log only
        // grows at its end, so an append changes the last page and no other.
        _ = text.Append('\n')
            .Append("WHAT WAS DONE HERE -- the session's own log, oldest first. This is what BrowserAI did; it says nothing about what a page wrote to disk.\n")
            .Append("  page ").Append(page.ToString(CultureInfo.InvariantCulture))
            .Append(" of ").Append(pages.ToString(CultureInfo.InvariantCulture))
            .Append(", entries ").Append((total is 0 ? 0 : skip + 1).ToString(CultureInfo.InvariantCulture))
            .Append('-').Append((skip + rows.Count).ToString(CultureInfo.InvariantCulture))
            .Append(" of ").Append(total.ToString(CultureInfo.InvariantCulture)).Append('\n');

        // Said once, above the rows, so that nobody takes a look for work of the chat that had the
        // session.
        if (rows.Any(IsALook))
        {
            _ = text.Append("  LOOKED AT marks somebody reading this session with ").Append(SessionToolSurface.CatchUp)
                .Append(": no work was done in it, and what it is for did not change.\n");
        }

        // Said once too: behind every such entry it would make a page of them several times as
        // long.
        if (rows.Any(HasNoAnswer))
        {
            _ = text.Append("  'no answer was recorded' says that the call is still running, or that it hung, or that the browser server or BrowserAI ended before it answered.\n");
        }

        if (rows.Count is 0)
        {
            _ = text.Append("  (nothing: this session's record carries no entries at all, which means no browser call was ever forwarded through it)\n");
        }
        else
        {
            var number = skip;
            var shares = Shares(rows, forFailures);

            foreach (var row in rows)
            {
                number++;

                // An entry that is longer by itself than page 1 has room for stands there alone,
                // with its reason cut and what is missing counted.
                var forTheReason = page is 1 && LengthOf(number, row) > LogOnPageOne
                    ? LogOnPageOne - LengthOf(number, row with { Why = string.Empty }) - LeftOutAtItsLongest
                    : int.MaxValue;

                Render(text, number, row, forTheReason, shares.GetValueOrDefault(row.Id, int.MaxValue));
            }
        }

        if (page < pages)
        {
            _ = text.Append("  → ").Append(pages - page).Append(" more page(s). The next is ")
                .Append(SessionToolSurface.CatchUp).Append("(session='").Append(location.FullPath)
                .Append("', ").Append(SessionToolSurface.PageParameter).Append('=').Append(page + 1)
                .Append(", ").Append(SessionToolSurface.WhyParameter).Append("='...'). Page numbers count from the OLDEST entry, so a page you have already read never changes when the session goes on working.\n");
        }
        else if (pages > 1)
        {
            _ = text.Append("  → this is the last page; it is the only one that can change while the session is live.\n");
        }
    }

    /// <summary>
    /// How long page 1 of <c>browserai_catch_up</c> may be, in characters, for a client to hand it
    /// to its model whole.
    /// </summary>
    /// <remarks>
    /// Codex cuts a tool result from 12,000 characters on, some thirty of its own included, and
    /// takes out the middle, where page 1 names the files with credentials. Claude Code hands over
    /// up to 50,000. See internals/kb/ai-apps.md.
    /// </remarks>
    internal const int PageOneLength = 11_900;

    /// <summary>
    /// How much of <see cref="PageOneLength"/> the entries of the log take, in characters, the texts
    /// of failures aside.
    /// </summary>
    /// <remarks>
    /// Room for twenty-five to thirty entries with a reason of one short sentence. The rest is for
    /// what the session is and what its folder holds, which is a line for each of thirteen kinds of
    /// files when it has them all.
    /// </remarks>
    internal const int LogOnPageOne = 4_500;

    /// <summary>
    /// The longest text that says how an entry ended, in characters: that no answer was recorded,
    /// or a failure after hours.
    /// </summary>
    private const int OutcomeAtItsLongest = 28;

    /// <summary>
    /// The longest note that counts what is left out of a text, in characters.
    /// </summary>
    private const int LeftOutAtItsLongest = 70;

    /// <summary>
    /// The least room, in characters, that page 1 gives the texts of failures before what is in the
    /// folder is shortened for them.
    /// </summary>
    private const int FailuresOnPageOne = 1_000;

    /// <summary>What stands before the text of a call that was held back. The longest such label.</summary>
    private const string HeldBackWith = "      it was held back with: ";

    /// <summary>How much room the parts of page 1 beside the log have.</summary>
    /// <param name="Folders">
    /// How many folders that a call or a page named get a line in the breakdown.
    /// </param>
    /// <param name="FoldersPerKind">
    /// How many folders, and how many endings, a line about one kind of file names.
    /// </param>
    /// <param name="Name">How long a name may be.</param>
    /// <param name="Logins">How many characters the names of saved logins take together.</param>
    /// <param name="Text">How long a quoted text may be.</param>
    /// <param name="Statements">How many values of one field of the record are printed.</param>
    private sealed record PageRoom(int Folders, int FoldersPerKind, int Name, int Logins, int Text, int Statements)
    {
        /// <summary>What stands where something was shortened.</summary>
        public const string Marker = "[...]";

        /// <summary>The room every part has as long as the page fits.</summary>
        public static PageRoom Widest { get; } = new(FoldersInTheBreakdown, FoldersNamedPerKind, int.MaxValue, SavedLoginNamesLength, int.MaxValue, int.MaxValue);

        /// <summary>The rooms that are tried one after the other until the page fits.</summary>
        public static IReadOnlyList<PageRoom> FromTheWidest { get; } =
        [
            Widest,
            new(FoldersInTheBreakdown, FoldersNamedPerKind, Name: 60, SavedLoginNamesLength, Text: 300, Statements: 6),
            new(Folders: 3, FoldersPerKind: 1, Name: 40, Logins: 100, Text: 120, Statements: 3),
        ];

        /// <summary>
        /// A path or a name, with its middle taken out when it is too long: its start says where it
        /// is and its end what it is.
        /// </summary>
        public string Shown(string name) =>
            name.Length <= Name ? name : $"{name[..Whole(name, Name / 3)]}{Marker}{name[Whole(name, name.Length - (Name - (Name / 3) - Marker.Length))..]}";

        /// <summary>A text, ended early when it is too long.</summary>
        public string Cut(string text) => text.Length <= Text ? text : $"{text[..Whole(text, Text)]} {Marker}";

        /// <summary>
        /// A place to cut at that is not inside a surrogate pair: <c>at</c>, or the one before it.
        /// </summary>
        internal static int Whole(string text, int at) => at > 0 && at < text.Length && char.IsLowSurrogate(text[at]) ? at - 1 : at;
    }

    /// <summary>
    /// How many log entries a page of <c>browserai_catch_up</c> carries. Page 1 holds fewer, as
    /// many as <see cref="LogOnPageOne"/> has room for.
    /// </summary>
    /// <remarks>
    /// Nothing is left out: every entry is on some page. They are counted from the oldest, so that
    /// an entry keeps its page while the log grows. Counted from the newest, every boundary would
    /// move at every call.
    /// </remarks>
    internal const int PageSize = 100;

    /// <summary>
    /// The two JSON-RPC methods that finding the page of a page tool sends to the child.
    /// </summary>
    private const string ToolsListMethod = "tools/list";

    /// <inheritdoc cref="ToolsListMethod"/>
    private const string ToolsCallMethod = "tools/call";

    /// <summary>The upstream tool that says which page a page tool would run in.</summary>
    /// <remarks>
    /// A name and an argument value of upstream's own, not a schema. When upstream renames the
    /// tool, the snapshot diff says so.
    /// </remarks>
    private const string TabsTool = "browser_tabs";

    /// <inheritdoc cref="TabsTool"/>
    private const string TabsList = "list";

    /// <summary>Renders one log row into the answer.</summary>
    /// <remarks>
    /// A row that nothing settled says that no answer was recorded. The call can still be running,
    /// or it hung, or its process ended, and nothing here can tell which. Only a failure's text is
    /// stored and printed; a successful answer went to its caller and is not kept.
    /// </remarks>
    /// <param name="text">Where it goes.</param>
    /// <param name="number">Its position in the whole log, counted from the oldest.</param>
    /// <param name="row">The row.</param>
    /// <param name="forTheReason">How long the reason may be.</param>
    /// <param name="forTheFailure">How long the text of a failure may be.</param>
    private static void Render(StringBuilder text, long number, SessionLogRow row, int forTheReason = int.MaxValue, int forTheFailure = int.MaxValue)
    {
        _ = text.Append("  ").Append(number.ToString(CultureInfo.InvariantCulture)).Append(". ")
            .Append(Stamp(row.At)).Append("  ").Append(IsALook(row) ? "LOOKED AT" : row.Tool);

        _ = row.Outcome switch
        {
            // BrowserAI 2.0.0 recorded a look at a session it held as an ordinary call, without who
            // looked.
            _ when IsALook(row) => row.Look is { } look ? text.Append(' ').Append(look.Describe()) : text.Append("; who looked was not recorded"),
            SessionStore.Successful => text.Append("   ✓").Append(Took(row)),
            SessionStore.Failed => text.Append("   ✗ FAILED").Append(Took(row)),

            SessionStore.HeldBack => text.Append("   HELD BACK").Append(Took(row)),
            _ => text.Append("   -- no answer was recorded"),
        };

        _ = text.Append('\n');

        Indented(text, "      why: ", row.Why, forTheReason);
        AppendTheFailure(text, row, forTheFailure);
    }

    /// <summary>The text of a call that failed or was held back, when there is one.</summary>
    private static void AppendTheFailure(StringBuilder text, SessionLogRow row, int most)
    {
        if (row.Failure is { Length: > 0 } failure)
        {
            Indented(text, row.Outcome is SessionStore.HeldBack ? HeldBackWith : "      it failed with: ", failure, most);
        }
    }

    /// <summary>
    /// Whether a row is somebody reading the session back, and not work done in it.
    /// </summary>
    private static bool IsALook(SessionLogRow row) => string.Equals(row.Tool, SessionToolSurface.CatchUp, StringComparison.Ordinal);

    /// <summary>Whether a row is a call that nothing settled.</summary>
    private static bool HasNoAnswer(SessionLogRow row) =>
        !IsALook(row) && row.Outcome is not (SessionStore.Successful or SessionStore.Failed or SessionStore.HeldBack);

    /// <summary>How long a settled call took, as a clause, or nothing.</summary>
    private static string Took(SessionLogRow row) =>
        row.SettledAt is { } settled
            ? $" after {Math.Max(0, (settled - row.At).TotalSeconds).ToString("F2", CultureInfo.InvariantCulture)}s"
            : string.Empty;

    /// <summary>
    /// Writes free text under a label, with every line after the first indented to match.
    /// </summary>
    /// <remarks>
    /// A reason may have more than one line, and an unindented second line would read as an entry
    /// of its own.
    /// </remarks>
    /// <param name="text">Where it goes.</param>
    /// <param name="label">The label, which sets the indent.</param>
    /// <param name="value">The text.</param>
    /// <param name="most">
    /// How long it may be, each line's indent included. What is left out is counted behind it.
    /// </param>
    private static void Indented(StringBuilder text, string label, string value, int most)
    {
        var indent = new string(' ', label.Length);
        var first = true;
        var used = 0;

        for (var at = 0; at < value.Length; at++)
        {
            used += value[at] is '\n' ? label.Length + 1 : 1;

            if (used > most)
            {
                var kept = PageRoom.Whole(value, at);

                value = $"{value[..kept]} {PageRoom.Marker} {(value.Length - kept).ToString(CultureInfo.InvariantCulture)} more characters, which '{SessionLayout.DataFileName}' holds";
                break;
            }
        }

        foreach (var line in value.Split('\n'))
        {
            _ = text.Append(first ? label : indent).Append(line).Append('\n');
            first = false;
        }
    }

    /// <summary>The folder as it is right now, walked at the moment of asking.</summary>
    internal static async Task AppendWhatIsHereNowAsync(StringBuilder text, SessionPath location, DateTimeOffset now) =>
        WhatIsHereNowInto(
            text,
            location,
            await SessionInventory.OfAsync(location).ConfigureAwait(false),
            await OutputSizeAsync(location).ConfigureAwait(false),
            now,
            DestroyStands.None,
            PageRoom.Widest);

    /// <summary>The same, from a walk that was already made.</summary>
    private static void WhatIsHereNowInto(StringBuilder text, SessionPath location, SessionContents contents, string output, DateTimeOffset now, DestroyStands destroy, PageRoom room)
    {
        _ = text.Append('\n').Append("WHAT IS HERE NOW -- the directory, walked just now. This is what is true; it does not know why any of it exists.\n");

        // A destroy can come between the page of the log and this walk, because nothing keeps them
        // apart.
        if (contents.Failure is not null && !Directory.Exists(location.FullPath))
        {
            _ = text.Append("  the directory is gone: the session was removed while this call was reading it. What is above is what its record said just before, and nothing of the session is on disk any more.\n");

            return;
        }

        if (contents.Failure is { } failure)
        {
            _ = text.Append("  ⚠️ the directory could not be read (").Append(failure)
                .Append("), so this half of the answer is UNKNOWN, not empty. Do not read it as 'nothing here'.\n");

            return;
        }

        _ = text
            .Append("  total: ").Append(Sizes.Describe(contents.Bytes)).Append(" in ")
            .Append(contents.Files.ToString(CultureInfo.InvariantCulture)).Append(" file(s)\n")
            .Append("  ").Append(output).Append('\n');

        if (contents.LastWritten is { } written)
        {
            _ = text.Append("  last file written: ").Append(Stamp(written.ToLocalTime()))
                .Append("   (").Append(Age(now - written)).Append(" ago -- a browser writes into the profile continuously while a page is open, so this moves when the record does not)\n");
        }

        AppendBreakdown(text, contents.Kinds, room);

        // A profile is named even without a cookie store: it holds history, the cache, the sites'
        // storage and the tabs to restore. And nothing is concluded from a missing cookie store
        // that a destroy can have deleted.
        var signedIn = destroy switch
        {
            DestroyStands.UnderWay => $"which does not say that nothing signed in (a {SessionToolSurface.Destroy} call is deleting the session right now)",
            DestroyStands.CutOff => $"which does not say that nothing signed in (the {SessionToolSurface.Destroy} that has not finished can have deleted it)",
            _ => "so nothing has signed in through this session yet",
        };

        _ = text.Append((contents.Profile, contents.CookieStore) switch
        {
            ({ } profile, { } store) => $"  ⚠️ CREDENTIALS: '{profile.RelativePath}' is the browser profile ({Sizes.Describe(profile.Bytes)}). It holds the cookie store at '{store}', so this session may be signed in to something, whether or not any cookie tool appears above -- cookies arrive from navigation -- and the sites' stored data, the history of the pages visited, the cache of what they served, and the tabs that were open with what was typed into their fields, passwords left out. {SessionToolSurface.Destroy} is what removes it.\n",
            ({ } profile, null) => $"  ⚠️ SENSITIVE: '{profile.RelativePath}' is the browser profile ({Sizes.Describe(profile.Bytes)}). It has no cookie store, {signedIn}, and it can still hold the sites' stored data, the history of the pages visited, the cache of what they served, and the tabs that were open with what was typed into their fields, passwords left out. {SessionToolSurface.Destroy} is what removes it.\n",
            _ => $"  no cookie store in the profile, {signedIn}.\n",
        });

        // One line for each kind, with how many there are and where. See Sensitive.
        foreach (var group in contents.Sensitive)
        {
            _ = text.Append("  ").Append(Sensitive(group, room)).Append('\n');
        }
    }

    /// <summary>What is in each folder of a session, the largest first.</summary>
    /// <remarks>
    /// BrowserAI's own folders each get a line, and so do the first
    /// <see cref="FoldersInTheBreakdown"/> that a call or a page named, or fewer where the page has
    /// no room. One line counts the others. It is bounded because a session can have hundreds of
    /// folders, and a client that cuts the answer would cut the lines about credentials after them.
    /// </remarks>
    private static void AppendBreakdown(StringBuilder text, IReadOnlyList<ArtifactKind> kinds, PageRoom room)
    {
        var named = 0;
        var more = 0;
        var files = 0;
        long bytes = 0;

        foreach (var kind in kinds)
        {
            if (kind.Chosen && ++named > room.Folders)
            {
                more++;
                files += kind.Files;
                bytes += kind.Bytes;
                continue;
            }

            _ = text.Append("  ").Append(kind with { Name = room.Shown(kind.Name) }).Append('\n');
        }

        if (more is not 0)
        {
            _ = text
                .Append("  ").Append(more.ToString(CultureInfo.InvariantCulture)).Append(more is 1 ? " more folder: " : " more folders: ")
                .Append(files.ToString(CultureInfo.InvariantCulture)).Append(" file(s), ").Append(Sizes.Describe(bytes)).Append('\n');
        }
    }

    /// <summary>
    /// The line about all files of one sensitive kind: how many there are, where, and what can be
    /// in them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It names the folder and not the files, because a session holds hundreds of page snapshots
    /// whose names say nothing more. A saved login is named, because it looks like any other
    /// <c>.json</c> file and is told by its contents alone.
    /// </para>
    /// <para>
    /// PLAINTEXT CREDENTIALS is for a kind that holds what the session typed or sent, such as a
    /// password, a cookie or an authorisation header. SENSITIVE is for one that holds what a page
    /// showed, logged or served, which carries a credential only where a page put one there. What
    /// each kind holds is in internals/kb/playwright.md.
    /// </para>
    /// <para>
    /// A file under a name that a call or a page chose is SENSITIVE, because its name cannot say
    /// which kind it is.
    /// </para>
    /// </remarks>
    private static string Sensitive(SensitiveFiles group, PageRoom room)
    {
        var size = Sizes.Describe(group.Bytes);

        // The record is one thing, however many files SQLite keeps it in.
        if (group.Kind is SensitiveKind.Record)
        {
            var record = group.Files.FirstOrDefault(file => string.Equals(file.RelativePath, SessionLayout.DataFileName, StringComparison.OrdinalIgnoreCase))
                ?? group.Files[0];
            var journal = group.Files.Count > 1 ? ", with its journal" : string.Empty;

            return $"⚠️ SENSITIVE: '{record.RelativePath}' is this session's record ({size}{journal}). "
                + "It holds every call's 'why', the session's purposes and the text of every failure, which can quote a page, in clear text. "
                + $"{SessionToolSurface.Destroy} is what removes it.";
        }

        // The folder is named whole: its files are the browser's, under names nobody chose, and
        // deleting one that the browser has open would fail, so the line does not ask for that.
        if (group.Kind is SensitiveKind.Temporary)
        {
            return $"⚠️ SENSITIVE: '{group.Files[0].RelativePath}' is the temporary folder of this session's browser ({size}). "
                + "It holds the browser's temporary files, images included. "
                + $"Treat it as a secret; {SessionToolSurface.Destroy} removes it with the session.";
        }

        var one = group.Files.Count is 1;

        // Every kind's words, singular and plural, in one place.
        var (label, what, whats, holds, hold) = group.Kind switch
        {
            SensitiveKind.HttpArchive => (
                "PLAINTEXT CREDENTIALS",
                "HTTP Archive",
                "HTTP Archives",
                "It holds every request and response with its headers, so every bearer token and session cookie that crossed the wire, in clear text.",
                "They hold every request and response with its headers, so every bearer token and session cookie that crossed the wire, in clear text."),
            SensitiveKind.SavedLogin => (
                "PLAINTEXT CREDENTIALS",
                "saved login written by browser_storage_state",
                "saved logins written by browser_storage_state",
                "It holds the cookies and site storage needed to sign in as this session, in clear text.",
                "They hold the cookies and site storage needed to sign in as this session, in clear text."),
            SensitiveKind.Trace => (
                "PLAINTEXT CREDENTIALS",
                "Playwright trace",
                "Playwright traces",
                "It holds every action with the text it typed, passwords included, what the pages showed and logged, every request with its headers, cookies included, and what the pages served, in clear text.",
                "They hold every action with the text it typed, passwords included, what the pages showed and logged, every request with its headers, cookies included, and what the pages served, in clear text."),
            SensitiveKind.Transcript => (
                "PLAINTEXT CREDENTIALS",
                "transcript",
                "transcripts",
                "It holds every call's arguments, so text typed into the page, passwords included, in clear text.",
                "They hold every call's arguments, so text typed into the page, passwords included, in clear text."),
            SensitiveKind.NetworkCapture => (
                "PLAINTEXT CREDENTIALS",
                "request or response saved by browser_network_request",
                "requests and responses saved by browser_network_request",
                "It can hold headers or a body as they crossed the wire, so cookies, tokens and what the server sent back, in clear text.",
                "They can hold headers or bodies as they crossed the wire, so cookies, tokens and what the server sent back, in clear text."),
            SensitiveKind.Log => (
                "SENSITIVE",
                "log a browser tool wrote",
                "logs the browser tools wrote",
                "It can hold what the pages wrote to their console, or the addresses they requested, with any token in them, in clear text.",
                "They can hold what the pages wrote to their console, or the addresses they requested, with any token in them, in clear text."),
            SensitiveKind.PageSnapshot => (
                "PLAINTEXT CREDENTIALS",
                "page snapshot",
                "page snapshots",
                "It can hold the text of the page and what was typed into its fields, passwords included, in clear text.",
                "They can hold the text of the pages and what was typed into their fields, passwords included, in clear text."),
            SensitiveKind.Image => (
                "SENSITIVE",
                "image",
                "images",
                "It is a screenshot, or a picture a page served, and shows whatever was on the page.",
                "They are screenshots, or pictures a page served, and show whatever was on the pages."),
            SensitiveKind.Pdf => (
                "SENSITIVE",
                "PDF",
                "PDFs",
                "It is a page saved as one, or one a page served, and holds the page as printed.",
                "They are pages saved as PDFs, or PDFs a page served, and hold the pages as printed."),
            SensitiveKind.Video => (
                "SENSITIVE",
                "video the browser recorded",
                "videos the browser recorded",
                "It shows everything the pages showed while it recorded.",
                "They show everything the pages showed while they recorded."),
            SensitiveKind.OtherOutput => (
                "SENSITIVE",
                "file under a name a call or a page chose",
                "files under names a call or a page chose",
                "It is a download, or a tool's answer saved with 'filename', and can hold whatever the page served or the tool returned; a saved request holds its headers, cookies and tokens included, in clear text.",
                "They are downloads, or tools' answers saved with 'filename', and can hold whatever the pages served or the tools returned; a saved request holds its headers, cookies and tokens included, in clear text."),
            SensitiveKind.Download => (
                "SENSITIVE",
                "file the browser downloaded",
                "files the browser downloaded",
                "It can hold whatever the page served.",
                "They can hold whatever the pages served."),
            _ => throw new System.Diagnostics.UnreachableException($"No words for {group.Kind}."),
        };

        // What a trace and a transcript are made of has names of upstream's own, so those two say
        // the pattern. Every other file is told by its folder and its ending, and a saved login by
        // nothing but its contents, so it is named.
        var where = group.Kind switch
        {
            SensitiveKind.SavedLogin => $" ({Endings(group.Files, room)}, {size}): {Named(group.Files, room)}",
            SensitiveKind.Trace => $" ({size} with all that belongs to {(one ? "it" : "them")}) {InFolders(group.Files, file => FolderOf(file.RelativePath), room)}, named '{PatternOfTraces(group.Files)}'",
            SensitiveKind.Transcript => $" ({Endings(group.Files, room)}, {size}) {InFolders(group.Files, file => FolderOf(FolderOf(file.RelativePath)), room)}, named '{Path.Combine("session-*", "session.md")}'",
            _ => $" ({Endings(group.Files, room)}, {size}) {InFolders(group.Files, file => FolderOf(file.RelativePath), room)}",
        };

        // A trace's folder goes whole, because the network log and the saved pages beside it belong
        // to it.
        var ending = group.Kind is SensitiveKind.Trace && group.Files.All(file => !string.Equals(FolderOf(file.RelativePath), SessionLayout.OutputFolderName, StringComparison.OrdinalIgnoreCase))
            ? $"Treat {(one ? "it as a secret" : "them as secrets")} and delete the whole folder when you are done."
            : one
                ? "Treat it as a secret and delete it when you are done."
                : "Treat them as secrets and delete them when you are done.";

        return $"⚠️ {label}: {group.Files.Count.ToString(CultureInfo.InvariantCulture)} {(one ? what : whats)}{where}. {(one ? holds : hold)} {ending}";
    }

    /// <summary>
    /// How many folders, and how many file endings, a line about one kind of file names before it
    /// counts the rest.
    /// </summary>
    /// <remarks>
    /// BrowserAI's tools write one kind into one folder, so a second and a third are folders a call
    /// named.
    /// </remarks>
    internal const int FoldersNamedPerKind = 3;

    /// <summary>
    /// How many folders that a call or a page named get a line of their own in the breakdown,
    /// before the rest is counted.
    /// </summary>
    /// <remarks>
    /// Ten lines of some 70 characters are a small part of the 12,000 that Codex hands its model of
    /// one result. BrowserAI's own folders are always named.
    /// </remarks>
    internal const int FoldersInTheBreakdown = 10;

    /// <summary>
    /// How many characters an answer spends on naming saved logins before it counts the rest: some
    /// twenty names of the length <c>browser_storage_state</c> gives.
    /// </summary>
    internal const int SavedLoginNamesLength = 1_000;

    /// <summary>The saved logins by path, until their names fill the room there is.</summary>
    /// <param name="files">The files.</param>
    /// <param name="room">How much room their names have.</param>
    /// <returns>For example "'a'", "'a' and 'b'", or the first of them and "and 12 more".</returns>
    private static string Named(IReadOnlyList<SessionFile> files, PageRoom room)
    {
        var quoted = new List<string>();
        var length = 0;

        foreach (var file in files)
        {
            var name = $"'{room.Shown(file.RelativePath)}'";

            // The comma and the space after it are part of what a name costs.
            length += name.Length + 2;

            if (quoted.Count > 0 && length > room.Logins)
            {
                break;
            }

            quoted.Add(name);
        }

        return Listed(quoted, files.Count - quoted.Count, "more");
    }

    /// <summary>
    /// The folders that the files of one kind are in, the fullest first, each with its count when
    /// there is more than one.
    /// </summary>
    /// <param name="files">The files.</param>
    /// <param name="folderOf">The folder a file is counted under.</param>
    /// <param name="room">How many of them there is room for.</param>
    /// <returns>
    /// For example "in the folder 'output'", or "in the folders 'output' (200), 'output\shots' (12)
    /// and 2 more folders (9)".
    /// </returns>
    private static string InFolders(IReadOnlyList<SessionFile> files, Func<SessionFile, string> folderOf, PageRoom room)
    {
        var folders = files
            .CountBy(folderOf, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(folder => folder.Value)
            .ThenBy(folder => folder.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (folders.Count is 1)
        {
            return $"in the folder '{room.Shown(folders[0].Key)}'";
        }

        var named = folders.Take(room.FoldersPerKind).ToList();
        var rest = files.Count - named.Sum(folder => folder.Value);
        var more = folders.Count - named.Count;

        return "in the folders " + Listed(
            [.. named.Select(folder => $"'{room.Shown(folder.Key)}' ({folder.Value.ToString(CultureInfo.InvariantCulture)})")],
            more,
            $"{(more is 1 ? "more folder" : "more folders")} ({rest.ToString(CultureInfo.InvariantCulture)})");
    }

    /// <summary>The endings that the files of one kind have, the commonest first.</summary>
    /// <param name="files">The files.</param>
    /// <param name="room">How many of them there is room for.</param>
    /// <returns>
    /// For example ".yml", ".json and .txt", "no ending", or the first three "and 2 more endings".
    /// </returns>
    private static string Endings(IReadOnlyList<SessionFile> files, PageRoom room)
    {
        var endings = files
            .CountBy(file => Path.GetExtension(file.RelativePath) is { Length: > 1 } ending ? ending : "no ending", StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(ending => ending.Value)
            .ThenBy(ending => ending.Key, StringComparer.OrdinalIgnoreCase)
            .Select(ending => room.Shown(ending.Key))
            .ToList();
        var more = endings.Count - room.FoldersPerKind;

        return Listed([.. endings.Take(room.FoldersPerKind)], Math.Max(0, more), more is 1 ? "more ending" : "more endings");
    }

    /// <summary>
    /// The name pattern of a session's traces: upstream's own <c>trace-*</c> where every one has
    /// it, and the ending alone where a call chose a name.
    /// </summary>
    private static string PatternOfTraces(IReadOnlyList<SessionFile> traces)
    {
        var ending = Path.GetExtension(traces[0].RelativePath);

        return traces.All(trace => Path.GetFileName(trace.RelativePath).StartsWith("trace-", StringComparison.OrdinalIgnoreCase))
            ? $"trace-*{ending}"
            : $"*{ending}";
    }

    /// <summary>The folder that a path is in, both relative to the session.</summary>
    private static string FolderOf(string path) => Path.GetDirectoryName(path) ?? string.Empty;

    /// <summary>A few things in a sentence, and how many more there are.</summary>
    /// <param name="named">The ones that are named.</param>
    /// <param name="more">How many are not.</param>
    /// <param name="mores">What those are called.</param>
    /// <returns>For example "a and b", "a, b and c", or "a, b, c and 4 more".</returns>
    private static string Listed(IReadOnlyList<string> named, int more, string mores)
    {
        var all = more > 0 ? (IReadOnlyList<string>)[.. named, $"{more.ToString(CultureInfo.InvariantCulture)} {mores}"] : named;

        return all.Count is 1 ? all[0] : $"{string.Join(", ", all.Take(all.Count - 1))} and {all[^1]}";
    }

    /// <summary>
    /// The line that says how much a session wrote to <c>output\</c> and who removes it.
    /// </summary>
    /// <remarks>
    /// BrowserAI deletes no artifact by itself, not on a schedule, not at a size and not when a
    /// session closes. A caller gets the number and decides.
    /// </remarks>
    private static async Task<string> OutputSizeAsync(SessionPath location)
    {
        var output = Path.Combine(location.FullPath, SessionLayout.OutputFolderName);
        var (bytes, files) = await SessionLayout.SizeAndFilesAsync(output).ConfigureAwait(false);

        return OutputLine(bytes, files);
    }

    /// <summary>The same line, from a size and a count that are already known.</summary>
    private static string OutputLine(long bytes, int files) =>
        $"output: {Sizes.Describe(bytes)} in {files.ToString(CultureInfo.InvariantCulture)} file(s) -- "
        + $"BrowserAI never deletes any of it, on any schedule or at any size; {SessionToolSurface.Destroy} is what removes a session and everything under it.";

    /// <summary>
    /// A duration in the largest unit that does not round to zero. Whole minutes and seconds take
    /// the singular at one; days and hours carry a decimal and stay plural.
    /// </summary>
    internal static string Age(TimeSpan span) =>
        span switch
        {
            { TotalDays: >= 1 } => $"{span.TotalDays.ToString("F1", CultureInfo.InvariantCulture)} days",
            { TotalHours: >= 1 } => $"{span.TotalHours.ToString("F1", CultureInfo.InvariantCulture)} hours",
            { TotalMinutes: >= 1 } => Whole(span.TotalMinutes, "minute"),
            _ => Whole(Math.Max(0, span.TotalSeconds), "second"),
        };

    /// <summary>
    /// A figure rounded to a whole number of a unit, for example <c>1 minute</c> or <c>3
    /// minutes</c>.
    /// </summary>
    private static string Whole(double figure, string unit)
    {
        var whole = figure.ToString("F0", CultureInfo.InvariantCulture);
        return whole is "1" ? $"1 {unit}" : $"{whole} {unit}s";
    }

    private async Task<ToolOutcome> ListAsync(JsonObject? arguments)
    {
        var (root, prefix) = Subtree(Required(arguments, "directory"));
        var lines = new List<string>();
        var found = 0;

        var followed = await _index.FollowUnderAsync(prefix).ConfigureAwait(false);
        var listed = followed
            .Where(static entry => entry.Session is not null && entry.Record is not null)
            .Select(static entry => (Session: entry.Session!, Record: entry.Record!))
            .ToList();

        // The sizes come from the background's measurement of the session folders, and the listing
        // walks nothing. It waits only when no measurement has weighed a session it names, and says
        // how old the sizes are when they are not fresh.
        var measured = listed.Count is 0
            ? null
            : await _folders.ForAsync([.. listed.Select(static item => item.Session)], SessionTimes.FolderSizesFreshFor).ConfigureAwait(false);

        foreach (var (session, record) in listed)
        {
            found++;
            var folder = measured?.ById(CensusPageSessions.IdOf(session.FullPath));
            var size = folder?.Bytes is { } bytes ? Megabytes(bytes) : "could not be measured";
            var output = folder is { Bytes: not null } ? OutputLine(folder.OutputBytes, folder.OutputFiles) : "output: could not be measured";

            lines.Add(
                $"{session.FullPath}\n"
                + $"  browser: {record.Browser}   size on disk: {size}\n"
                + $"  created: {Stamp(record.Created)}   last used: {Stamp(record.LastUsed)}\n"
                + $"  {output}\n"
                + $"  {InUse(session, record)}\n"
                + (record.DestroyLeftUnfinished is { } unfinished && DestroyOf(session, record) is DestroyStands.CutOff
                    ? $"  NOTE: {ADestroyHasNotFinished(unfinished, PageRoom.Widest)}\n"
                    : string.Empty)
                + $"  {SessionErrors.Recorded(record.Purpose)}");
        }

        // A session whose record cannot be read is listed too, with the reason, because its folder
        // can hold a profile with logins. A folder that is gone, or holds no record, is no session
        // and stays out.
        foreach (var entry in followed)
        {
            if (entry is { Session: { } unread, Record: null, IsRemovable: false })
            {
                found++;
                lines.Add(
                    $"{unread.FullPath}\n"
                    + $"  its record could not be read: {entry.Problem}"
                    + (entry.State is SessionIndexEntryState.VolumeMissing ? string.Empty : $"\n  {InUse(unread, record: null)}"));
            }
        }

        var age = measured is null ? TimeSpan.Zero : _environment.Clock.GetUtcNow() - measured.MeasuredAt;
        var sizesAre = age > SessionTimes.FolderSizesFreshFor
            ? $"Sizes were measured {Age(age)} ago, and are being measured again.\n"
            : string.Empty;

        // Asked on the empty answer only, because a listing that found sessions has shown that the
        // folder is there. Nothing here is created, so no other message would tell a caller that
        // the drive letter is wrong. The path is known to be local by now, so this cannot wait on a
        // network.
        if (found is 0 && !Directory.Exists(root))
        {
            return new ToolOutcome(
                $"No BrowserAI sessions under '{root}' -- and there is no directory at '{root}' on this machine, so there could not be. "
                + "Check the path: a drive letter with nothing mounted on it and a directory that was never created both look like this from here. "
                + $"Call {SessionToolSurface.List} with a directory that exists to see the sessions beneath it, or {SessionToolSurface.Init} with an absolute path to create one.",
                IsError: false);
        }

        return found is 0
            ? new ToolOutcome(
                $"No BrowserAI sessions under '{root}'. Sessions live wherever a caller put them, and this tool reports only what is under the path you named.",
                IsError: false)
            : new ToolOutcome(
                $"{found.ToString(CultureInfo.InvariantCulture)} session(s) under '{root}':\n{sizesAre}\n" + string.Join("\n\n", lines),
                IsError: false);
    }

    /// <summary>
    /// The line <c>browserai_list</c> prints about whether a session is being driven right now.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It asks the kernel about <c>browserai.lock</c>, through
    /// <see cref="SessionLock.ProbeLiveness"/>. Asking about the process would need a handle that
    /// this user may not be allowed, on a pid that Windows may have reused. Opening the record
    /// costs far more, and can create a file in a folder nobody asked it to touch.
    /// </para>
    /// <para>
    /// The answer is one of three, because a guard that cannot be read is an open question. Calling
    /// it free could cost a caller a session it is about to destroy.
    /// </para>
    /// <para>
    /// The holder is not named: a sharing violation says that the file is held and not by whom, and
    /// the record inside can describe an earlier holder.
    /// </para>
    /// <para>
    /// A session that is being destroyed is told as that, because the destroy is what holds it.
    /// </para>
    /// </remarks>
    /// <param name="session">The canonicalised session directory.</param>
    /// <param name="record">Its record, or <c>null</c> when it could not be read.</param>
    private string InUse(SessionPath session, SessionRecord? record)
    {
        if (DestroyOf(session, record) is DestroyStands.UnderWay)
        {
            return $"in use: no, it is being destroyed -- a {SessionToolSurface.Destroy} call is deleting it right now, so its files go while you read this, and what is missing was deleted.";
        }

        if (_live.ContainsKey(session.Key))
        {
            return "in use: YES -- this BrowserAI process is driving it right now.";
        }

        var answer = SessionLock.ProbeLiveness(session);

        return answer.State switch
        {
            SessionLiveness.Held =>
                $"in use: YES -- something holds '{session.LockFile}' right now. That is the kernel's answer about the file, not about who: the guard names whoever took the directory, so this does not say which process.",

            SessionLiveness.NotHeld =>
                $"in use: no -- nothing held '{session.LockFile}'. It is a snapshot, not a reservation: another agent can open the session immediately afterwards.",

            _ =>
                $"in use: UNKNOWN -- {answer.Why} Treat it as possibly in use; this is not the same answer as 'no'.",
        };
    }

    /// <summary>
    /// Whether a <c>browserai_destroy</c> has touched a session that is still there.
    /// </summary>
    private enum DestroyStands
    {
        /// <summary>None has.</summary>
        None,

        /// <summary>One is deleting it at this moment.</summary>
        UnderWay,

        /// <summary>One began and did not finish.</summary>
        CutOff,
    }

    /// <summary>
    /// A destroy of this process, in <c>_destroying</c> from the moment it takes the session apart
    /// until the last file it can delete is gone.
    /// </summary>
    private sealed class DestroyMark(ConcurrentDictionary<string, DestroyMark> destroying, string key) : IDisposable
    {
        /// <summary>Says that the destroy has begun. A second call changes nothing.</summary>
        public void Begin() => destroying[key] = this;

        /// <summary>Says that it is over, and leaves the mark of a later destroy alone.</summary>
        public void Dispose() => destroying.TryRemove(new KeyValuePair<string, DestroyMark>(key, this));
    }

    /// <summary>What a destroy has to do with a session at this moment.</summary>
    /// <remarks>
    /// This process knows its own destroys, and the record tells of the others. A destroy of
    /// another BrowserAI is under way while the guard is held and nobody took the session since it
    /// began. Once that one lets the guard go for its last pass it reads as cut off, and the words
    /// for that, "has not finished", are true of both.
    /// </remarks>
    /// <param name="session">The canonicalised session directory.</param>
    /// <param name="record">Its record, or <c>null</c> when it could not be read.</param>
    private DestroyStands DestroyOf(SessionPath session, SessionRecord? record)
    {
        if (_destroying.ContainsKey(session.Key))
        {
            return DestroyStands.UnderWay;
        }

        if (record?.DestroyBegun is null)
        {
            return DestroyStands.None;
        }

        return record.ItsHolderBeganADestroy && SessionLock.ProbeLiveness(session).State is SessionLiveness.Held
            ? DestroyStands.UnderWay
            : DestroyStands.CutOff;
    }

    /// <summary>
    /// What an answer about a session says of a destroy that began and has not finished.
    /// </summary>
    private static string ADestroyHasNotFinished(Statement<string> begun, PageRoom room) =>
        $"A {SessionToolSurface.Destroy} of this session began at {SessionErrors.When(begun.At)}, which gave the reason \"{room.Cut(begun.Value.Replace('\n', ' '))}\", and it has not finished. "
        + "What it had deleted is gone, which can include the browser profile with its logins, the downloads and the output. "
        + $"If the session was meant to go, call {SessionToolSurface.Destroy} on it again.";

    /// <summary>
    /// What a refused <c>browserai_destroy</c> adds when it had already closed the session.
    /// </summary>
    internal const string ClosedBeforeTheRefusal =
        " The session was open, and this call had already closed it and its browser before it met this. Nothing in the directory was deleted.";

    /// <summary>
    /// Takes a session's folder so that it can be deleted: by writing this process into it where
    /// that can be done, and as it stands where the volume has no room for the write.
    /// </summary>
    /// <remarks>
    /// <para>
    /// On a full volume the record cannot be read, because SQLite makes a file of 32 KB beside it,
    /// and the holder cannot be written. Without the second way, the one tool that frees the room
    /// would refuse. <see cref="SessionLock.TryTakeWithoutWritingAsync"/> says why that is safe.
    /// </para>
    /// <para>
    /// The first read does not wait, because a full volume answers with the same code as a holder
    /// that is just ending. The read that waits comes when the take without a write was refused
    /// too.
    /// </para>
    /// </remarks>
    /// <param name="location">The canonicalised session directory.</param>
    /// <param name="closedFirst">
    /// Whether this call already closed the session, which a refusal then says.
    /// </param>
    /// <param name="origin">
    /// Which session the call means, from the moment it came, or <c>null</c> when none was open
    /// here. Then the first look at the record says it. Another session that stands in the folder
    /// by the time it can be taken is never deleted.
    /// </param>
    /// <returns>Why it could not be taken, or the lock.</returns>
    private async Task<(string Refusal, SessionLock? Taken)> TakeToDestroyAsync(SessionPath location, bool closedFirst, string? origin)
    {
        var closed = closedFirst ? ClosedBeforeTheRefusal : string.Empty;
        SessionRecord? record;

        try
        {
            record = await SessionLock.ReadRecordAsync(location, TimeSpan.Zero).ConfigureAwait(false);
        }
        catch (SessionRecordException)
        {
            var asItStands = await SessionLock.TryTakeWithoutWritingAsync(location, _logger, origin).ConfigureAwait(false);

            if (asItStands.Acquired is { } unwritten)
            {
                return (string.Empty, unwritten);
            }

            try
            {
                record = await SessionLock.ReadRecordAsync(location).ConfigureAwait(false);
            }
            catch (SessionRecordException failure)
            {
                return (failure.Message + closed, null);
            }
        }

        if (record is null)
        {
            // An init that was cut off leaves its lock file and a store with nothing in it. That is taken as it
            // stands, and a folder without BrowserAI's own lock file is not. An init that finishes meanwhile
            // has made a session, which this call did not mean.
            var started = File.Exists(location.DataFile)
                ? await SessionLock.TryTakeWithoutWritingAsync(location, _logger, origin ?? string.Empty).ConfigureAwait(false)
                : null;

            if (started?.Acquired is { } unrecorded)
            {
                return (string.Empty, unrecorded);
            }

            return (started is null
                ? $"'{location.FullPath}' has no '{SessionLayout.DataFileName}', so it is not a BrowserAI session and {SessionToolSurface.Destroy} will not touch it. "
                    + $"This refusal is what makes the tool safe: it deletes session directories and nothing else.{(closedFirst ? closed : " Nothing was changed.")}"
                : $"'{location.FullPath}' was not destroyed: nothing is recorded in its '{SessionLayout.DataFileName}'. {started.Message}{closed}", null);
        }

        var taken = await SessionLock.TryAcquireAsync(
            location,
            // Without an entry, which would go into a file that is about to be deleted. The reason
            // is in the answer, and in the `destroyBegun` statement for a destroy that is cut off.
            new SessionLockRequest { Browser = record.Browser, Purpose = null, Origin = origin ?? record.Origin },
            _logger).ConfigureAwait(false);

        // The one outcome that a refused write has.
        if (taken.Outcome is SessionLockOutcome.Unreadable
            && await SessionLock.TryTakeWithoutWritingAsync(location, _logger, origin ?? record.Origin).ConfigureAwait(false) is { Acquired: { } held })
        {
            return (string.Empty, held);
        }

        return ($"'{location.FullPath}' was not destroyed. {taken.Message}{closed}", taken.Acquired);
    }

    private async Task<ToolOutcome> DestroyAsync(CallerConnection connection, JsonObject? arguments)
    {
        var location = Resolve(Required(arguments, "directory"), "directory");

        // Read before anything is torn down: a missing reason has to be a refusal that changed
        // nothing.
        var why = Why(arguments, SessionToolSurface.Destroy);

        // Says nothing until the session is this call's to delete.
        using var mark = new DestroyMark(_destroying, location.Key);

        LiveSession? live;
        string? origin = null;

        while (true)
        {
            // A session that another open client drives is refused. One whose client went is taken
            // over and destroyed, and one that is being let go is waited for, after which the path
            // below finds the folder free.
            var claimed = await ClaimAsync(SessionToolSurface.Destroy, why, location, connection, cutTheCloseShort: true, origin, CancellationToken.None).ConfigureAwait(false);

            if (claimed.Refusal is { } refused)
            {
                return new ToolOutcome(refused, IsError: true);
            }

            (live, origin) = (claimed.Live, claimed.Origin);

            // Before the session is torn down, so that this refusal changes nothing. Only a folder that is
            // a session itself is looked through: any other is refused below, however large it is.
            if (File.Exists(location.DataFile)
                && await NestedSessions.InTheWayOfADestroyAsync(location, _index).ConfigureAwait(false) is { Inside: { Count: > 0 } inTheWay })
            {
                var others = SessionErrors.SessionsInTheWayOfADestroy(location.FullPath, inTheWay);

                if (live is not null)
                {
                    await RecordTheRefusalAsync(live.Lock, live.Logger, SessionToolSurface.Destroy, why, others).ConfigureAwait(false);
                }

                return new ToolOutcome(others, IsError: true);
            }

            // Exactly the session that was claimed. When another call closed it or opened one while
            // the folder was looked through, this begins again.
            if (live is null ? !_live.ContainsKey(location.Key) : _live.TryRemove(new KeyValuePair<string, LiveSession>(location.Key, live)))
            {
                break;
            }
        }

        if (live is not null)
        {
            mark.Begin();

            // First, because the browser writes into the tree, and this process's own handles on
            // the guard and the record would keep them from being deleted. It is called by name for
            // the argument, which cuts a close in flight short: that close saves a profile this
            // call deletes. The disposal at the end of the scope does nothing more.
            await using (live)
            {
                await live.TearDownAsync(cutTheCloseShort: true).ConfigureAwait(false);
            }
        }

        // What keeps this tool, which deletes trees, off a folder that is no session. Asked before
        // the read, which cannot answer it: a folder with a record of the old format is a session,
        // but not one this build can open, and it must not delete a tree whose contents it cannot
        // recognise.
        if (SessionLayout.OldFormatRefusal(location) is { } notThisFormat)
        {
            return new ToolOutcome(
                $"{notThisFormat}\n\nI cannot clean this up -- remove the entire directory yourself.{(live is null ? string.Empty : ClosedBeforeTheRefusal)}",
                IsError: true);
        }

        var (refusal, taken) = await TakeToDestroyAsync(location, closedFirst: live is not null, origin).ConfigureAwait(false);

        if (taken is not { } held)
        {
            return new ToolOutcome(refusal, IsError: true);
        }

        var record = held.Record;

        held.ScopeTheCallersRecords();

        // Once more, now that nobody can take the folder: a session can have been made in it while its
        // browser closed.
        var (madeMeanwhile, size) = await NestedSessions.InTheWayOfADestroyAsync(location, _index).ConfigureAwait(false);

        if (madeMeanwhile.Count > 0)
        {
            var others = SessionErrors.SessionsInTheWayOfADestroy(location.FullPath, madeMeanwhile) + (live is null ? string.Empty : ClosedBeforeTheRefusal);

            // It was open when the call named it, and its log is what says who closed its browser.
            if (live is not null)
            {
                await RecordTheRefusalAsync(held, _logger, SessionToolSurface.Destroy, why, others).ConfigureAwait(false);
            }

            await held.DisposeAsync().ConfigureAwait(false);

            return new ToolOutcome(others, IsError: true);
        }

        mark.Begin();

        // Before the first file goes, so that a destroy that is cut off can be told of. One that
        // cannot be written stops nothing.
        try
        {
            await held.AppendLifecycleAsync(RecordFields.DestroyBegun, RecordText.Sanitise(why)).ConfigureAwait(false);
        }
        catch (SqliteException refused)
        {
            SessionLog.DestroyNotRecorded(_logger, location.FullPath, refused);
        }

        // The guard stays held until the delete is done. Let go here, a peer could take the folder
        // while the tree is being walked, launch a browser into the profile and have it removed
        // underneath.
        var failures = new List<string>();

        // A walk that goes on after a file it cannot delete, so that one file somebody holds open
        // does not leave half a tree. The guard and the record are still open here, so this pass
        // cannot remove them or the folder, and its failures are thrown away. The next pass tries
        // everything again, and the caller is told what that one could not remove.
        await TreeDelete.RemoveAsync(location.FullPath, []).ConfigureAwait(false);

        // The guard is let go and deleted inside one hold of the folder's gate, so that no peer can
        // take the folder in between. Whether the record still stands is asked in there too,
        // because after it a record there can be a new session's.
        var theRecordStands = true;

        var deleted = await held.ReleaseAndDeleteAsync(async () =>
        {
            theRecordStands = await RemoveWithItsRecordAsync(location, failures, _environment.HeldRecordPatience).ConfigureAwait(false);

            // Inside the gate too: after it, a session here can be a new one, and then its entry in
            // the index and the results of its calls would go.
            if (!theRecordStands)
            {
                await _index.ForgetAsync(location).ConfigureAwait(false);
                Volatile.Read(ref _destroyed)?.Invoke(location);
            }

            mark.Dispose();
        }).ConfigureAwait(false);

        // Nothing is deleted without the gate, because whoever has it may be taking the folder. The
        // record still stands, so another destroy finishes this one.
        if (!deleted)
        {
            SessionToolLog.NotDestroyedWithoutTheGate(_logger, location.FullPath, LockScopes.PerDirectoryGate);

            return new ToolOutcome(
                $"Destroying the session at '{location.FullPath}' ({Megabytes(size)}) removed what it could. {WhatItWasFor(record)}\nYou said it was being destroyed because: {why}"
                + $"\n\nBUT the session is NOT destroyed yet: another BrowserAI was at the directory for the {LockScopes.PerDirectoryGate.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture)} s this call waited to delete the rest of it, so its record, '{SessionLayout.DataFileName}', is still there. Its browser is closed."
                + $"\nCall {SessionToolSurface.Destroy} on '{location.FullPath}' again: that call removes the rest. Until then {SessionToolSurface.List} still shows the session.",
                IsError: true);
        }

        // A record that is still there is a session that is still there. Something had it open for
        // the whole wait, so the session keeps its entry in the index, and asking again finishes
        // the destroy.
        if (theRecordStands)
        {
            SessionToolLog.NotYetDestroyed(_logger, location.FullPath, _environment.HeldRecordPatience, failures.Count);

            return new ToolOutcome(
                $"Destroying the session at '{location.FullPath}' ({Megabytes(size)}) removed what it could. {WhatItWasFor(record)}\nYou said it was being destroyed because: {why}"
                + $"\n\nBUT {failures.Count.ToString(CultureInfo.InvariantCulture)} {SurvivorsHeading}\n"
                + Listing(failures)
                + $"\n\nThe session is NOT destroyed yet: its record, '{SessionLayout.DataFileName}', is still there, because something kept it open for the {_environment.HeldRecordPatience.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture)} s this call waited. A program that reads the record does that. Its browser is closed, and everything that is not listed above is gone."
                + $"\nCall {SessionToolSurface.Destroy} on '{location.FullPath}' again once no other program has the record open: that call removes the rest. Until then {SessionToolSurface.List} still shows the session.",
                IsError: true);
        }

        SessionToolLog.Destroyed(_logger, location.FullPath, failures.Count);

        var summary =
            $"Destroyed the session at '{location.FullPath}' ({Megabytes(size)}). {WhatItWasFor(record)}\nYou said it was being destroyed because: {why}";

        // An error, because a call that did only part of what it is named for must not look like
        // one that did all of it. An error invites a retry, and a retry would find no session and
        // be refused, so the text says that the session is gone and that the tool is not to be
        // called again. It is written here and not in SessionErrors because it is a report of work
        // done and no refusal.
        return failures.Count is 0
            ? new ToolOutcome(summary, IsError: false)
            : new ToolOutcome(
                $"{summary}\n\nBUT {failures.Count.ToString(CultureInfo.InvariantCulture)} {SurvivorsHeading}\n"
                + Listing(failures)
                + "\n\nThe session itself IS destroyed: its record is gone and BrowserAI's index has forgotten it, so what is listed above is residue on disk, not a session."
                + $"\nDo NOT call {SessionToolSurface.Destroy} on '{location.FullPath}' again -- there is no session there for it to destroy, and it will refuse."
                + "\nWhat is left is outside BrowserAI: wait for whatever still holds those files to exit and then delete them yourself, or leave them. Nothing in BrowserAI reads them again.",
                IsError: true);
    }

    /// <summary>The purpose of a session that is gone, or why it had none.</summary>
    private static string WhatItWasFor(SessionRecord record) =>
        record.IsEmpty
            ? $"Its {SessionToolSurface.Init} had been cut off before anything was recorded."
            : $"Its purpose was: {record.Purpose}";

    /// <summary>
    /// The last pass of a destroy, made again for as long as something has one of BrowserAI's own
    /// files in the session open.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A look takes no lock, and SQLite opens the record and the two files beside it without
    /// sharing their deletion. While somebody reads the record, which takes milliseconds, Windows
    /// refuses to delete the three. A look that writes while the record is being deleted also makes
    /// the two files again, and SQLite removes them when that look closes. See
    /// internals/kb/windows.md.
    /// </para>
    /// <para>
    /// Only BrowserAI's own files are waited for. Nothing says when a browser lets go of its
    /// profile, and without the record what is left is no session, so a file of the browser's that
    /// will not go is named in the answer after one pass.
    /// </para>
    /// </remarks>
    /// <param name="location">
    /// The session directory, which the caller has let go of inside its gate.
    /// </param>
    /// <param name="failures">What the last of the passes could not remove.</param>
    /// <param name="patience">How long to go on.</param>
    /// <returns>Whether the session's record is still there.</returns>
    private static async Task<bool> RemoveWithItsRecordAsync(SessionPath location, List<string> failures, TimeSpan patience)
    {
        string[] ours = [SessionLayout.LockFileName, SessionLayout.DataFileName, .. SessionLayout.DataCompanionFileNames];

        var clock = Stopwatch.StartNew();
        var delay = SessionTimes.RenameRetryFirstDelayMilliseconds;

        while (true)
        {
            failures.Clear();
            await TreeDelete.RemoveAsync(location.FullPath, failures).ConfigureAwait(false);

            if (!ours.Any(name => File.Exists(Path.Combine(location.FullPath, name))) || clock.Elapsed >= patience)
            {
                return File.Exists(location.DataFile);
            }

            await Task.Delay(delay).ConfigureAwait(false);
            delay = Math.Min(delay * 2, SessionTimes.RenameRetryLongestDelayMilliseconds);
        }
    }

    /// <summary>What to look for when a session's record takes no more writes.</summary>
    private const string WhatStopsARecord =
        "The volume is full, the directory has become read-only, or the record has been damaged, and no call on this session will work until that is fixed.";

    /// <summary>
    /// Writes an open session's new purpose behind the entry of the call that gives it, or says why
    /// it could not.
    /// </summary>
    /// <remarks>
    /// The entry is written first, so when the purpose is refused the call is in the log all the
    /// same. That half of the work was done is why this is an answer and not a refusal in
    /// <c>SessionErrors</c>.
    /// </remarks>
    /// <param name="live">The session.</param>
    /// <param name="row">The call's entry, which is settled as failed when this is refused.</param>
    /// <param name="purpose">The new purpose.</param>
    /// <returns>The answer, or <c>null</c> when the purpose was written.</returns>
    private static async Task<string?> PurposeRefusedAsync(LiveSession live, long row, string purpose)
    {
        try
        {
            await live.Lock.AppendPurposeAsync(purpose).ConfigureAwait(false);

            return null;
        }
        catch (SqliteException refused)
        {
            var told = $"The purpose of '{live.Location.FullPath}' was NOT changed. It is still: {live.Lock.Record.Purpose}\n"
                + $"This call is in the session's log, but the new purpose could not be written to '{live.Location.DataFile}' ({refused.Message}). {WhatStopsARecord}";

            await live.Lock.SettleAsync(row, SessionStore.Failed, Encoding.UTF8.GetBytes(told)).ConfigureAwait(false);

            return told;
        }
    }

    private async Task<ToolOutcome> ChangePurposeAsync(CallerConnection connection, JsonObject? arguments)
    {
        var location = Resolve(Required(arguments, "session"), "session");
        var purpose = RecordText.Sanitise(Required(arguments, "purpose"));
        var why = Why(arguments, SessionToolSurface.ChangePurpose);

        var claimed = await ClaimAsync(SessionToolSurface.ChangePurpose, why, location, connection, cutTheCloseShort: false, origin: null, CancellationToken.None).ConfigureAwait(false);

        if (claimed.Refusal is { } refused)
        {
            return new ToolOutcome(refused, IsError: true);
        }

        if (claimed.Live is { } live)
        {
            var previous = live.Lock.Record.Purpose;

            // The row first and the statement second. A reader that comes between the two finds the
            // explanation before the change, and in the other order it would find a purpose that
            // nothing accounts for.
            var row = await live.Lock.AppendAsync(SessionToolSurface.ChangePurpose, why).ConfigureAwait(false);

            if (await PurposeRefusedAsync(live, row, purpose).ConfigureAwait(false) is { } unchanged)
            {
                return new ToolOutcome(unchanged, IsError: true);
            }

            await live.Lock.SettleAsync(row, SessionStore.Successful, failure: null).ConfigureAwait(false);

            SessionToolLog.Why(live.Logger, SessionToolSurface.ChangePurpose, why);
            SessionToolLog.PurposeChanged(_logger, location.FullPath, previous, purpose);

            return new ToolOutcome($"Purpose of '{location.FullPath}' is now: {purpose}\nIt was: {previous}", IsError: false);
        }

        var recorded = await SessionLock.ReadRecordAsync(location).ConfigureAwait(false)
            ?? throw new SessionToolException(
                $"'{location.FullPath}' has no '{SessionLayout.DataFileName}', so it is not a BrowserAI session and has no purpose to set. Nothing was changed.");

        SessionLockResult taken;

        try
        {
            taken = await SessionLock.TryAcquireAsync(
                location,
                new SessionLockRequest
                {
                    Browser = recorded.Browser,
                    Purpose = purpose,
                    Entry = new SessionCall(SessionToolSurface.ChangePurpose, why),
                    Origin = claimed.Origin ?? recorded.Origin,
                },
                _logger).ConfigureAwait(false);
        }
        catch (SqliteException halfway)
        {
            // The new purpose goes in as the folder is taken, and the call's entry after it. When
            // the entry fails, the purpose has changed, which is an answer and no exception.
            return new ToolOutcome(
                $"Purpose of '{location.FullPath}' is now: {purpose}\nIt was: {recorded.Purpose}\n"
                + $"But this call's entry could not be written to '{location.DataFile}' ({halfway.Message}), so the session's log does not show the change or why it was made. {WhatStopsARecord}",
                IsError: true);
        }

        if (taken.Acquired is not { } held)
        {
            return new ToolOutcome($"The purpose of '{location.FullPath}' was not changed. {taken.Message}", IsError: true);
        }

        held.ScopeTheCallersRecords();
        await held.SettleOpeningAsync(SessionStore.Successful, failure: null).ConfigureAwait(false);
        await held.DisposeAsync().ConfigureAwait(false);

        // The process log, because a closed session has no log of its own open. The line names the
        // folder, because it stands beside those of every other session.
        SessionToolLog.WhyForClosedSession(_logger, SessionToolSurface.ChangePurpose, location.FullPath, why);
        var previously = taken.Holder?.Purpose ?? recorded.Purpose;

        SessionToolLog.PurposeChanged(_logger, location.FullPath, previously, purpose);

        return new ToolOutcome(
            $"Purpose of '{location.FullPath}' is now: {purpose}\nIt was: {previously}\nThe session was not running, so it was updated in place and left closed.",
            IsError: false);
    }

    /// <summary>
    /// <c>browserai_reinstall_browser</c>: deletes one shared browser tree and downloads it again,
    /// or refuses and says what is using it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The caller has to name the browser. Reinstalling both would delete one that works, and a
    /// default would let a caller with a broken Firefox hear that a reinstall succeeded while its
    /// Firefox is as broken as before.
    /// </para>
    /// <para>
    /// It refuses while any session is open on this machine, whatever its browser. The browsers are
    /// shared, so making room would mean ending browsers that other agents drive, which is also why
    /// there is no argument to force it. What ends by itself is waited for: another reinstall, an
    /// install that is running, and the browser of a session that was closed.
    /// </para>
    /// <para>
    /// The new tree cannot be downloaded beside the old one and swapped in, because Windows does
    /// not rename a folder that holds open executables. So for a while there is no browser
    /// installed, and the answer says so.
    /// </para>
    /// <para>
    /// The claim taken first keeps a peer from opening a session during the delete, see
    /// <see cref="MaintenanceLock"/>. An install that is writing into the tree is met later, under
    /// the provisioning mutex.
    /// </para>
    /// </remarks>
    private async Task<ToolOutcome> ReinstallBrowserAsync(CallInHand call, JsonObject? arguments, CancellationToken cancellationToken)
    {
        var target = Browser(arguments, "browser", fallback: null, ProvisionedBrowsers.ReinstallTargets);
        var root = _environment.Paths.BrowsersDirectory;
        BrowsersHeldBy? toldOf = null;
        long? unknownSince = null;

        try
        {
            while (true)
            {
                // First, and held for the whole reinstall. Every open session holds the same file
                // shared, so the kernel refuses this open while any of them lives, in any process
                // on this machine. The provisioning mutexes are taken inside it and never the other
                // way round, or two calls could wait for each other. See MaintenanceLock.
                var claim = await MaintenanceLock.TryTakeExclusiveAsync(root, target).ConfigureAwait(false);
                BrowsersHeldBy? heldBy = BrowsersHeldBy.AnInstall;

                using (var maintenance = claim.Lock)
                {
                    if (maintenance is null)
                    {
                        (var refusal, heldBy) = await WhoHoldsTheRootAsync(claim.Denial, claim.Detail).ConfigureAwait(false);

                        if (refusal is not null)
                        {
                            return new ToolOutcome(refusal, IsError: true);
                        }
                    }
                    else if (await (ProvisionedBrowsers.IsShared(target)
                        ? ReinstallSharedAsync(call, cancellationToken)
                        : ReinstallFamilyAsync(call, target, cancellationToken)).ConfigureAwait(false) is { } outcome)
                    {
                        return outcome;
                    }
                }

                // What ends by itself is waited for. The claim is let go first, so that a call that
                // only waits keeps nobody from starting.
                if (heldBy is { } by)
                {
                    unknownSince = null;
                    call.WaitsFor(SessionErrors.WaitsForTheBrowsers(SessionToolSurface.ReinstallBrowser, by, await HowFarItIsAsync(by).ConfigureAwait(false)));

                    if (toldOf != by)
                    {
                        var what = await WhatHoldsThemAsync(by).ConfigureAwait(false);

                        toldOf = by;
                        SessionToolLog.WaitsForTheBrowsers(_logger, SessionToolSurface.ReinstallBrowser, what);
                    }
                }
                else
                {
                    // Mostly a session that is just being opened or closed, which the next look
                    // finds or no longer meets. This wait has an end, because it could be some
                    // other program.
                    unknownSince ??= _environment.Clock.GetTimestamp();

                    if (_environment.Clock.GetElapsedTime(unknownSince.Value) >= SessionTimes.BrowserCloseCap)
                    {
                        return new ToolOutcome(
                            $"{SessionToolSurface.ReinstallBrowser} was not run and nothing was changed: something has '{MaintenanceLock.PathIn(root)}' open, and it is neither a reinstall nor a session BrowserAI knows of. "
                            + $"Every session that is open in any conversation has to be closed first, and when that does not help, the person has to find the program that has the file open. Then call {SessionToolSurface.ReinstallBrowser} again.",
                            IsError: true);
                    }
                }

                if (!await StillThereAfterAMomentAsync(call, cancellationToken).ConfigureAwait(false))
                {
                    return new ToolOutcome(SessionErrors.TheClientWentWhileTheCallWaited(SessionToolSurface.ReinstallBrowser), IsError: true);
                }
            }
        }
        finally
        {
            call.WaitsFor(null);
        }
    }

    /// <summary>
    /// The refusal for a tool that needs this machine's browsers folder and cannot open its claim.
    /// </summary>
    /// <remarks>
    /// For what does not end by itself, such as no access, a full volume or a path that is too
    /// long. A sharing violation is another holder, and that is waited for.
    /// </remarks>
    /// <param name="tool">The tool being refused.</param>
    /// <param name="arguments">The call's arguments.</param>
    /// <param name="detail">Windows' own message.</param>
    private Task<ToolOutcome> TheRootCouldNotBeOpenedAsync(string tool, JsonObject? arguments, string detail) =>
        RefuseAsync(tool, arguments, SessionErrors.TheBrowsersRootCouldNotBeClaimed(tool, _environment.Paths.BrowsersDirectory, detail));

    /// <summary>
    /// Waits until no reinstall holds this machine's browsers, and then makes the call from its
    /// start.
    /// </summary>
    /// <remarks>
    /// It asks by taking the shared claim, which is what a session needs anyway, and lets it go
    /// again, because the call takes it itself. A call that meets the next reinstall then waits for
    /// that one.
    /// </remarks>
    /// <param name="call">The call.</param>
    /// <param name="tool">Its tool.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <param name="again">The call, from its start.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>The call's own answer, or why it was not made.</returns>
    private async Task<ToolOutcome> OnceTheReinstallIsOverAsync(CallInHand call, string tool, JsonObject? arguments, Func<Task<ToolOutcome>> again, CancellationToken cancellationToken)
    {
        var logged = false;
        long? unknownSince = null;

        try
        {
            do
            {
                var shared = await MaintenanceLock.TakeSharedAsync(_environment.Paths.BrowsersDirectory).ConfigureAwait(false);
                var isOver = shared.Lock is not null;

                shared.Lock?.Dispose();

                if (isOver)
                {
                    call.WaitsFor(null);
                    return await again().ConfigureAwait(false);
                }

                if (shared.Denial is MaintenanceDenial.Unreachable)
                {
                    return await TheRootCouldNotBeOpenedAsync(tool, arguments, shared.Detail).ConfigureAwait(false);
                }

                if (await MaintenanceLock.IsHeldByAReinstallAsync(_environment.Paths.BrowsersDirectory).ConfigureAwait(false))
                {
                    unknownSince = null;
                    call.WaitsFor(SessionErrors.WaitsForTheBrowsers(tool, BrowsersHeldBy.AReinstall, await HowFarItIsAsync(BrowsersHeldBy.AReinstall).ConfigureAwait(false)));

                    if (!logged)
                    {
                        var what = await WhatHoldsThemAsync(BrowsersHeldBy.AReinstall).ConfigureAwait(false);

                        logged = true;
                        SessionToolLog.WaitsForTheBrowsers(_logger, tool, what);
                    }
                }
                else
                {
                    // Some other program, for as long as a reinstall gives one; or a reinstall in the
                    // moment it begins or ends, which the next look tells.
                    call.WaitsFor(null);
                    unknownSince ??= _environment.Clock.GetTimestamp();

                    if (_environment.Clock.GetElapsedTime(unknownSince.Value) >= SessionTimes.BrowserCloseCap)
                    {
                        return await RefuseAsync(tool, arguments, SessionErrors.TheBrowsersClaimIsHeldByAStranger(tool, _environment.Paths.BrowsersDirectory)).ConfigureAwait(false);
                    }
                }
            }
            while (await StillThereAfterAMomentAsync(call, cancellationToken).ConfigureAwait(false));
        }
        finally
        {
            call.WaitsFor(null);
        }

        return await RefuseAsync(tool, arguments, SessionErrors.TheClientWentWhileTheCallWaited(tool)).ConfigureAwait(false);
    }

    /// <summary>
    /// Waits until the next look at what a call waits for, and says whether its client is still
    /// there.
    /// </summary>
    private async Task<bool> StillThereAfterAMomentAsync(CallInHand call, CancellationToken cancellationToken)
    {
        _ = await Task.WhenAny(Task.Delay(SessionTimes.ProvisioningPoll, _environment.Clock, cancellationToken), call.Connection.Gone).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        return call.Connection.IsOpen;
    }

    /// <summary>
    /// How far the reinstall is that a call waits for, or <c>null</c> for anything else, which is
    /// not measured.
    /// </summary>
    private async Task<MaintenanceProgress?> HowFarItIsAsync(BrowsersHeldBy by) =>
        by is BrowsersHeldBy.AReinstall ? await MaintenanceLock.ProgressOfAsync(_environment.Paths.BrowsersDirectory).ConfigureAwait(false) : null;

    /// <summary>What a call waits for, as half a sentence for the log.</summary>
    private async Task<string> WhatHoldsThemAsync(BrowsersHeldBy by) => by switch
    {
        BrowsersHeldBy.AReinstall => $"a reinstall holds them, and their claim says: {await MaintenanceLock.DescribeAsync(_environment.Paths.BrowsersDirectory).ConfigureAwait(false)}",
        BrowsersHeldBy.AnInstall => "a download is running",
        _ => "the browser of a closed session is still ending",
    };

    /// <summary>
    /// What a reinstall that could not take the exclusive claim does about it: the refusal, or what
    /// it waits for.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The kernel has answered by now, because every open session holds the claim shared. This only
    /// finds out which cause it was. A claim that could not be opened at all is asked first,
    /// because a count of no sessions would then be taken for another reinstall.
    /// </para>
    /// <para>
    /// A reinstall is asked of the kernel too: it holds the claim alone, so a shared open is refused
    /// while one is running, and the claim's own line says that a reinstall is what refuses it. When
    /// the shared open succeeds, something else has the claim: a session, the browser of a closed
    /// one that is still ending, or something without a name, for which no call may wait without an
    /// end.
    /// </para>
    /// <para>
    /// An open session is refused for and not waited for, because when it closes is somebody's
    /// choice. Nothing stops new sessions from opening meanwhile, so a reinstall can be kept
    /// waiting. All sessions are listed, whatever their browser, because the claim does not know
    /// about browsers. A close frees the claim, so that is what the refusal asks for.
    /// </para>
    /// </remarks>
    /// <param name="denial">What the kernel said.</param>
    /// <param name="detail">Windows' own message, for a claim that could not be opened.</param>
    /// <returns>
    /// The whole refusal, or what to wait for, or neither when what holds the claim has no name.
    /// </returns>
    private async Task<(string? Refusal, BrowsersHeldBy? WaitsFor)> WhoHoldsTheRootAsync(MaintenanceDenial denial, string detail)
    {
        var root = _environment.Paths.BrowsersDirectory;

        if (denial is MaintenanceDenial.Unreachable)
        {
            return (SessionErrors.TheBrowsersRootCouldNotBeClaimed(SessionToolSurface.ReinstallBrowser, root, detail), null);
        }

        // Let go at once: it is asked and not used.
        var shared = await MaintenanceLock.TakeSharedAsync(root).ConfigureAwait(false);
        var noReinstall = shared.Lock is not null;

        shared.Lock?.Dispose();

        if (!noReinstall)
        {
            return (null, await MaintenanceLock.IsHeldByAReinstallAsync(root).ConfigureAwait(false) ? BrowsersHeldBy.AReinstall : null);
        }

        var claimants = await LiveSessionsAsync().ConfigureAwait(false);

        if (claimants.Count is not 0)
        {
            return (
                $"{SessionToolSurface.ReinstallBrowser} was not run: it needs this machine's browsers root to itself, and {claimants.Count.ToString(CultureInfo.InvariantCulture)} session(s) are holding it:\n"
                + Listing(claimants)
                + "\nNothing was changed and nothing was terminated. "
                + "A session of either browser holds these installs until its browser is closed. "
                + $"Call {SessionToolSurface.Close} on each of them: it keeps the session, and {SessionToolSurface.Resume} opens it again afterwards. One that another conversation is driving can be closed only there, or by the person. Then call {SessionToolSurface.ReinstallBrowser} again. "
                + "There is no force option, because it would end browsers other agents are driving.",
                null);
        }

        // Closed, and it gives its claim up as soon as its browser has ended.
        return (null, _live.Values.Any(static session => session.BrowsersClaim.IsHeld) ? BrowsersHeldBy.AClosingBrowser : null);
    }

    /// <summary>
    /// <c>browserai_reinstall_browser</c> for <c>ffmpeg</c> and <c>winldd</c>, which both browsers
    /// use.
    /// </summary>
    /// <remarks>
    /// Asking for processes that run out of the tree is not enough here. <c>ffmpeg</c> runs only
    /// while a video is recorded and <c>winldd</c> only while a browser starts, so with ten
    /// sessions open nothing may be running, and the delete would succeed under them. What protects
    /// these trees is the claim on the browsers folder, which the caller holds alone.
    /// </remarks>
    /// <param name="call">The call, whose wait is over when the delete begins.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>
    /// What to tell the caller, or <c>null</c> when an install is running and nothing was done.
    /// </returns>
    private async Task<ToolOutcome?> ReinstallSharedAsync(CallInHand call, CancellationToken cancellationToken)
    {
        var directories = await _environment.Provisioner.SharedComponentDirectoriesAsync().ConfigureAwait(false);
        var named = string.Join("' and '", directories);
        var running = new List<RunningImage>();

        // No question about open sessions here: the caller holds the browsers folder alone, and
        // every open session holds the same file shared.
        foreach (var directory in directories)
        {
            if (await ASessionIsInTheWayAsync(directory).ConfigureAwait(false) is { } refusal)
            {
                return refusal;
            }

            try
            {
                running.AddRange(BrowserProcesses.RunningFrom(directory));
            }
            catch (Win32Exception failure)
            {
                return new ToolOutcome(
                    $"{SessionToolSurface.ReinstallBrowser} was not run: BrowserAI could not enumerate processes to check whether anything is still using '{directory}' ({failure.Message}). Nothing was changed. "
                    + "It refuses instead of guessing, because deleting a tree that something is running from leaves a directory that is neither the old install nor the new one.",
                    IsError: true);
            }
        }

        if (running.Count is not 0)
        {
            // Processes that run out of a shared tree and belong to no session. Reported by full
            // path and never ended.
            return new ToolOutcome(
                SessionErrors.UnattributableBrowserRunning(
                    SessionToolSurface.ReinstallBrowser,
                    named,
                    [.. running.Select(entry => (entry.ProcessId, entry.ImagePath))]),
                IsError: true);
        }

        var outcome = await _environment.Provisioner.ReinstallSharedAsync(() => call.WaitsFor(null), cancellationToken).ConfigureAwait(false);

        return outcome.Deleted ? AnswerFor(ProvisionedBrowsers.Shared, outcome) : null;
    }

    /// <summary>The refusal of a reinstall that would delete a session together with a browser, or <c>null</c>.</summary>
    private static async Task<ToolOutcome?> ASessionIsInTheWayAsync(string directory) =>
        await BrowserProvisioner.ASessionIsInAsync(directory).ConfigureAwait(false) is { } inTheWay
            ? new ToolOutcome($"{SessionToolSurface.ReinstallBrowser} was not run and nothing was changed: {inTheWay}", IsError: true)
            : null;

    private async Task<ToolOutcome?> ReinstallFamilyAsync(CallInHand call, string browser, CancellationToken cancellationToken)
    {
        var directory = await _environment.Provisioner.DirectoryForAsync(browser).ConfigureAwait(false);

        // No question about open sessions here either, see ReinstallSharedAsync. What is looked for
        // is every process that runs an executable out of the tree, found by its full path and
        // never by its name.
        IReadOnlyList<RunningImage> running;

        if (await ASessionIsInTheWayAsync(directory).ConfigureAwait(false) is { } refusal)
        {
            return refusal;
        }

        try
        {
            running = BrowserProcesses.RunningFrom(directory);
        }
        catch (Win32Exception failure)
        {
            return new ToolOutcome(
                $"{SessionToolSurface.ReinstallBrowser} was not run: BrowserAI could not enumerate processes to check whether a browser is still using '{directory}' ({failure.Message}). Nothing was changed. "
                + "It refuses instead of guessing, because deleting a browser tree that something is running from leaves a directory that is neither the old install nor the new one.",
                IsError: true);
        }

        if (running.Count is not 0)
        {
            // Browsers that belong to no session, because the claim is held. Reported and never
            // ended.
            return new ToolOutcome(
                SessionErrors.UnattributableBrowserRunning(
                    SessionToolSurface.ReinstallBrowser,
                    directory,
                    [.. running.Select(entry => (entry.ProcessId, entry.ImagePath))]),
                IsError: true);
        }

        var outcome = await _environment.Provisioner.ReinstallAsync(browser, () => call.WaitsFor(null), cancellationToken).ConfigureAwait(false);

        return outcome.Deleted ? AnswerFor(browser, outcome) : null;
    }

    /// <summary>The answer of both reinstall paths.</summary>
    /// <param name="target">What the caller named.</param>
    /// <param name="outcome">
    /// What happened. A reinstall that met a running install does not come here: it is waited for.
    /// </param>
    private static ToolOutcome AnswerFor(string target, ReinstallOutcome outcome)
    {
        var removed = outcome.RemovedBytes < 0
            ? "an amount that could not be measured"
            : Megabytes(outcome.RemovedBytes);

        if (outcome.Untouched)
        {
            return new ToolOutcome(
                $"'{outcome.Named}' was left as it was, and nothing was downloaded: the file that marks an install as complete is deleted first, and it would not go:\n"
                + Listing(outcome.Failures)
                + $"\nSomething still has that file open. Once it has exited, call {SessionToolSurface.ReinstallBrowser} again.",
                IsError: true);
        }

        if (outcome.Failures.Count is not 0)
        {
            return new ToolOutcome(
                $"'{outcome.Named}' was only partly removed, so nothing was downloaded on top of it and the {target} install is now incomplete. {outcome.Failures.Count.ToString(CultureInfo.InvariantCulture)} item(s) survived:\n"
                + Listing(outcome.Failures)
                + $"\nSomething still has those files open. Once it has exited, call {SessionToolSurface.ReinstallBrowser} again -- it will delete what is left and download a complete tree.",
                IsError: true);
        }

        return outcome.Status.State is ProvisioningState.Installed
            ? new ToolOutcome(
                $"Re-provisioned {target}. '{outcome.Named}' was deleted ({removed}) and downloaded again. {outcome.Status.Detail}",
                IsError: false)
            : new ToolOutcome(
                $"'{outcome.Named}' was deleted ({removed}) and the download that should have replaced it did not complete, so there is no {target} installed now. {outcome.Status.Detail} "
                + $"Call {SessionToolSurface.ReinstallBrowser} again once the cause is fixed; {SessionToolSurface.Init} also starts a download and returns immediately.",
                IsError: true);
    }

    /// <summary>Every session that is open on this machine, as lines a refusal can name.</summary>
    /// <remarks>
    /// From two sources: the sessions of this process are known, and those of another BrowserAI are
    /// found through the index. The list explains a refusal and decides nothing, so a session it
    /// cannot see costs the refusal a line and no more.
    /// </remarks>
    /// <returns>
    /// One line for each open session, whatever its browser. A closed one whose browser is still
    /// ending is left out, because that ends by itself and a reinstall waits for it.
    /// </returns>
    private async Task<List<string>> LiveSessionsAsync()
    {
        var lines = new List<string>();

        foreach (var session in _live.Values)
        {
            // A closed session has given its claim up, or does so when its browser has ended, and
            // closing it once more would not help.
            if (session.BrowsersClaim.IsHeld && session.Closed is null)
            {
                lines.Add($"  {session.Location.FullPath} -- open in this BrowserAI (browser '{session.Lock.Record.Browser}')");
            }
        }

        foreach (var entry in await _index.FollowAsync().ConfigureAwait(false))
        {
            if (entry.Session is not { } session || entry.Record is not { } record)
            {
                continue;
            }

            if (_live.ContainsKey(session.Key))
            {
                continue;
            }

            // The guard and not the record's pid: the record says who took the folder, and not
            // whether anybody still has it. The kernel answers that without a handle on a process,
            // whose pid may have been reused.
            if (SessionLock.ProbeLiveness(session).State is SessionLiveness.Held)
            {
                lines.Add($"  {session.FullPath} -- held by another process since {Stamp(record.LastUsed)}");
            }
        }

        return lines;
    }

    private async Task<ToolOutcome> OpenAsync(
        CallerConnection connection,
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
        // Nobody owns what is made below until the session is in the dictionary, and the finally
        // disposes what is left. Otherwise a session that is half built could leave a locked
        // folder, a running child or an open log file.
        var handedOver = false;
        SessionLogging? logging = null;
        SessionLock? acquired = null;
        ChildConnection? child = null;
        LiveSession? session = null;

        // What the calls wait for while a resume starts the browser. Completed on every path.
        TaskCompletionSource? browserStart = null;

        try
        {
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
            }

            // The browser comes from the session's own record, because a profile belongs to the
            // browser that made it. The monitor and the theme are read for this launch and kept
            // nowhere.
            var look = WindowsLook.Read();
            var config = BrowserConfiguration.ForSession(location, settings.Headed, request.Browser, settings.Transcript, settings.Run, await HiddenUserAgentAsync(request.Browser, settings.Headed, sessionLogger, cancellationToken).ConfigureAwait(false), _environment.HostRegion().TimeZone, look);

            WindowsLookLog.Starting(sessionLogger, look, request.Browser, settings.Headed, settings.Run);

            // Before a browser that acts as a phone or a tablet starts on a profile that holds
            // tabs, Chromium is told to reopen them, or a tab would be lost. Once for each profile,
            // with this session's lock held. See DeviceTabs.
            var mayReopen = DeviceTabs.Concern(request.Browser, settings.Run) && DeviceTabs.MayHoldTabs(config.ProfileDirectory);

            if (mayReopen
                && !await DeviceTabs.AreKeptAsync(config.ProfileDirectory).ConfigureAwait(false)
                && await TheBrowserIsInstalledAsync(request.Browser).ConfigureAwait(false))
            {
                await DeviceTabs.KeepAsync(_environment, location, logging, ChildRequestIdPrefix(location), cancellationToken).ConfigureAwait(false);
            }

            var configFile = Path.Combine(
                _environment.InstanceDirectory,
                $"playwright-mcp-{location.Hash[..16]}.json");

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

#pragma warning disable CA2000
            child = await _environment.ConnectChild(
                options,
                logging.Factory,
                ChildRequestIdPrefix(location),
                relay,
                cancellationToken).ConfigureAwait(false);

            // `tools/list` is answered from the list compiled into this binary, so a child that
            // lists anything else is a broken install and the session does not open. Asked before
            // any call: no page exists yet, so none of a page's own tools can be in the answer.
            await _environment.UpstreamTools.CheckSessionChildAsync(child, location.FullPath, cancellationToken).ConfigureAwait(false);

            // Ends the notice of a broken install, once a later session's child lists the right
            // tools again.
            if (_environment.InstallHealth is { } intact)
            {
                await intact.IntactAsync().ConfigureAwait(false);
            }

            session = new LiveSession(location, held, claim, child, settings, logging, config, configFile, createdHere, _environment, await BrowserExecutableForAsync(request.Browser).ConfigureAwait(false))
            {
                NoticeGiven = noticeGiven,
            };
#pragma warning restore CA2000

            // Marked before the session is published, so that a call that names it waits for the
            // start below and does not reach the child ahead of it.
            if (startTheBrowser)
            {
                browserStart = session.BeginTheBrowserStart();
            }

            // Attached before it is published too, so that no other connection finds it with nobody
            // driving it and takes it over.
            session.AttachTo(connection);
            session.WhenIdleFires(OnIdleFiredAsync);
            session.WhenTheBrowserEndsOnItsOwn(OnTheBrowserEndedAsync);
            Volatile.Write(ref relayTo.Value, session);

            if (!_live.TryAdd(location.Key, session))
            {
                return new ToolOutcome(
                    $"'{location.FullPath}' was opened by another call on this connection while this one was starting. Nothing was changed by this call; use the session that exists.",
                    IsError: true);
            }

            // The dictionary owns everything above from here on.
            handedOver = true;

            // The call that opened the session named it, so its countdown starts now, and the
            // answer below can say so.
            session.NoteActivity();

            // The row that taking the lock wrote is settled here and not earlier. It is written
            // before the child is launched, so that a launch that hangs still leaves a record of
            // what the folder was for.
            await held.SettleOpeningAsync(SessionStore.Successful, failure: null).ConfigureAwait(false);
            await _index.RecordAsync(location).ConfigureAwait(false);
            SessionToolLog.Opened(sessionLogger, location.FullPath, settings.Headed, createdHere);

            // The close that nobody recorded is written first, dated when it was found, and then
            // this opening. The session is open whether or not this succeeds.
            await RecordTheOpeningAsync(
                held,
                request.Entry?.Tool ?? SessionToolSurface.Init,

                // As the record stood when the lock was taken. Another BrowserAI can have written that
                // close since this call read it.
                unrecorded is not null && taken.Holder?.LastClose is { Value.Cause: SessionCloseCause.Unrecorded } nobodyRecorded ? nobodyRecorded : null,
                settings,
                sessionLogger).ConfigureAwait(false);

            if (why is not null)
            {
                SessionToolLog.Why(sessionLogger, SessionToolSurface.Resume, why);
            }

            // The resume starts the browser itself and says what it reopened. A browser that is not
            // installed cannot be started, and then the first browser call starts it. See
            // FirefoxRestore.
            (string Note, SessionClosure? Closed)? started = null;

            if (startTheBrowser)
            {
                // The caller's token ends the caller's wait and not the start: the session is open
                // and recorded by now, and the start also closes the blank page. It has a limit of
                // its own.
                var starting = StartTheBrowserAsync(session, request.Browser, mayReopen, browserStart!);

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
                    FirefoxRestoreLog.CallerLeftTheStart(session.Logger, location.FullPath);
                    throw;
                }
            }

            // A session that was closed while its browser started is not ready. The start stopped
            // looking then, so what it found says nothing, and the reason of the close is the
            // answer.
            var answer = started?.Closed is { } closure
                ? new ToolOutcome(ClosedWhileItsBrowserStarted(location.FullPath, CloseReasons.Of(closure, connection), notes), IsError: true)
                : new ToolOutcome(
                    await DescribeAsync(
                        session,
                        started is { } start ? [.. notes, start.Note] : notes,
                        closing: settings.Headed ? SettingsHoldBack.HeadedHint : null).ConfigureAwait(false),
                    IsError: false);

            return answer;
        }
        catch (InstallIsBrokenException broken)
        {
            // The child's tools differ from the list in this binary. That is a broken install and
            // no runtime that failed to start, and the exception's own message names the first tool
            // that differs.
            SessionToolLog.CouldNotOpen(_logger, location.FullPath, broken);
            await FailedAsync(acquired, broken).ConfigureAwait(false);

            // The person is told too, by a toast and a notice on the dashboard. The model reads the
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
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            SessionToolLog.CouldNotOpen(_logger, location.FullPath, failure);
            await FailedAsync(acquired, failure).ConfigureAwait(false);

            return new ToolOutcome(
                SessionErrors.BrowserRuntimeDidNotStart(location.FullPath, failure.Message),
                IsError: true);
        }
        finally
        {
            // A start that never ran lets every waiting call go on.
            _ = browserStart?.TrySetResult();

            // A connection that ended while this open ran has already detached what it found in the
            // dictionary, and this session was not in it yet. Asked after the add, so that one of
            // the two always sees the other, after the opening is settled, so that the record says
            // it opened, and also when the open was cut short after that.
            if (handedOver && !connection.IsOpen && session!.DetachFrom(connection))
            {
                await JudgeDetachedAsync(session, connection).ConfigureAwait(false);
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
    }

    /// <summary>
    /// Starts the browser of a resumed session, says what it reopened, and lets the calls that wait
    /// for it go on, however it ended.
    /// </summary>
    /// <remarks>
    /// It takes no token of the caller's, see where it is called. After
    /// <see cref="SessionTimes.BrowserStartCap"/> it stops waiting for a browser server that does not
    /// answer, because every call on the session waits for this, its close included.
    /// </remarks>
    /// <param name="session">The session, published and gated.</param>
    /// <param name="browser">Its browser family.</param>
    /// <param name="mayReopen">
    /// Whether a Chromium's profile may hold tabs to reopen. A Firefox's is asked itself.
    /// </param>
    /// <param name="settled">
    /// What the waiting calls wait for, from <see cref="LiveSession.BeginTheBrowserStart"/>.
    /// </param>
    /// <returns>
    /// The note for the resume's answer, and how the session was closed while the browser started,
    /// or <c>null</c> when it was not. The close is read before the waiting calls go on, so that
    /// one they make is not taken for one made during the start.
    /// </returns>
    private async Task<(string Note, SessionClosure? Closed)> StartTheBrowserAsync(LiveSession session, string browser, bool mayReopen, TaskCompletionSource settled)
    {
        using var limit = new CancellationTokenSource(SessionTimes.BrowserStartCap, _environment.Clock);

        try
        {
            var note = !await TheBrowserIsInstalledAsync(browser).ConfigureAwait(false)
                ? WhatTheFirstBrowserCallReopens
                : BrowserConfiguration.IsFirefox(browser)
                    ? FirefoxRestore.Note(await FirefoxRestore.StartAsync(session, _environment.Clock, limit.Token).ConfigureAwait(false))
                    : FirefoxRestore.Note(await FirefoxRestore.ReopenAsync(session, mayReopen, readsErrorPages: false, _environment.Clock, limit.Token).ConfigureAwait(false), "Chromium");

            return (note, session.Closed);
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
            FirefoxRestoreLog.NoAnswer(session.Logger, session.Location.FullPath, SessionTimes.BrowserStartCap);

            return (FirefoxRestore.NoAnswer, session.Closed);
        }
        finally
        {
            _ = settled.TrySetResult();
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

    /// <summary>Whether a browser is installed, asked without starting anything.</summary>
    /// <remarks>
    /// A resume that started a browser that is still being downloaded would wait for the whole
    /// download inside the child's launch. A probe that cannot answer is read as not installed, and
    /// then the session's first browser call waits for the download or says why there is none.
    /// </remarks>
    private async Task<bool> TheBrowserIsInstalledAsync(string browser)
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
    /// Whether an init or a resume would lose a tab if it went on now: a Chromium session that is to
    /// act as a phone or a tablet for the first time, whose browser has to keep its tabs first and is
    /// not installed. See <see cref="DeviceTabs"/>.
    /// </summary>
    /// <param name="location">The session.</param>
    /// <param name="browser">Its browser's family.</param>
    /// <param name="run">The settings the call asks for.</param>
    private async Task<bool> TheTabsNeedAMissingBrowserAsync(SessionPath location, string browser, RunOptions run)
    {
        var profile = Path.Combine(location.FullPath, SessionLayout.ProfileFolderName);

        return DeviceTabs.Concern(browser, run)
            && DeviceTabs.MayHoldTabs(profile)
            && !await DeviceTabs.AreKeptAsync(profile).ConfigureAwait(false)
            && !await TheBrowserIsInstalledAsync(browser).ConfigureAwait(false);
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
    private async Task<ToolOutcome> OnceTheBrowserIsThereAsync(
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
            return await RefuseAsync(tool, arguments, SessionErrors.TheClientWentWhileTheCallWaited(tool)).ConfigureAwait(false);
        }

        return status.State is ProvisioningState.Installed
            ? await again().ConfigureAwait(false)
            : await RefuseAsync(tool, arguments, SessionErrors.DeviceNeedsTheBrowser(tool, location.FullPath, status.Detail, status.NextAttemptIn)).ConfigureAwait(false);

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
    /// What a browser that ended by itself means for a session nobody drives: the session is let
    /// go, with its close already recorded. A session that a client drives stays.
    /// </summary>
    private async Task OnTheBrowserEndedAsync(LiveSession live)
    {
        if (!live.IsDetached)
        {
            return;
        }

        await ReleaseDetachedAsync(live, "its browser ended with nobody asking").ConfigureAwait(false);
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
    /// Settles the row of a call that took the folder and did not end well, with the exception and
    /// its stack.
    /// </summary>
    /// <remarks>
    /// It runs before the lock is let go. The session never opened, so this row is the only lasting
    /// trace of the attempt, and the next resume can read why the browser would not start.
    /// </remarks>
    private static Task FailedAsync(SessionLock? acquired, Exception failure) =>
        acquired?.SettleOpeningAsync(SessionStore.Failed, Encoding.UTF8.GetBytes(failure.ToString())) ?? Task.CompletedTask;

    /// <summary>The prefix of the ids that this session's requests to its child carry.</summary>
    private static string ChildRequestIdPrefix(SessionPath location) => $"browserai-{location.Hash[..8]}-";

    /// <summary>
    /// The line that says what size the session's pages have: its viewport, or the device that
    /// brings one.
    /// </summary>
    private static string Size(LiveSession session) =>
        session.Settings.Run.Device is { } device
            ? $"  device: {device} -- its page size, screen, sharpness, touch and user agent, in this session's {session.Lock.Record.Browser} and not in the device's own browser\n"
            : $"  viewport: {session.Settings.Run.Viewport} -- a screenshot arrives at this size unscaled, so it is what one costs you\n";

    private async Task<string> DescribeAsync(LiveSession session, IReadOnlyList<string> notes, string? lead = null, string? closing = null)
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
            .Append("  purpose: ").Append(record.Purpose).Append('\n')
            .Append("  created: ").Append(Stamp(record.Created)).Append("   last used: ").Append(Stamp(record.LastUsed)).Append('\n')
            .Append(Size(session))
            .Append("  browserProvisioning: ").Append(await ProvisioningAsync(record.Browser).ConfigureAwait(false)).Append('\n');

        if (session.Config.HarPath is { } har)
        {
            _ = text
                .Append("  ⚠️ NETWORK CAPTURE IS ON for this run: '").Append(har)

                // The browser writes the file when it closes, so a caller that reads it earlier
                // finds nothing.
                .Append("'. Every request and response, headers included, is recorded, and that file is written in clear text when the browser closes properly, with every bearer token and session cookie that crossed the wire. ")
                .Append("Close with ").Append(SessionToolSurface.Close).Append(" before you read it: a browser that is killed loses the recording. Service workers are BLOCKED while it is on, so the site may behave differently from an ordinary run. Delete the file when you are done with it.\n");
        }

        _ = text.Append(HowItGotHere(record, PageRoom.Widest));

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

        return text.ToString();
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
    private async Task<string> ProvisioningAsync(string browser)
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

    private static async Task<string?> ExistingAsync(SessionPath location)
    {
        SessionRecord? record;

        try
        {
            record = await SessionLock.ReadRecordAsync(location).ConfigureAwait(false);
        }
        catch (SessionRecordException failure)
        {
            return $"'{location.FullPath}' already holds a BrowserAI record, and it cannot be read: {failure.Message} "
                + $"{SessionToolSurface.Init} will not overwrite a session record it does not understand.";
        }

        return record is null
            ? null
            : SessionErrors.SessionAlreadyExists(
                location.FullPath,
                record.Browser,
                record.Created,
                record.LastUsed,
                record.Purpose)
                + (record.DestroyLeftUnfinished is { } unfinished ? $" {ADestroyHasNotFinished(unfinished, PageRoom.Widest)}" : string.Empty);
    }

    /// <summary>
    /// Whether a path that a record carries names the folder the record was found in.
    /// </summary>
    /// <remarks>
    /// The record may have been written on another machine. A path this build would not have
    /// written is not this folder, and the caller then decides between a move and a copy.
    /// </remarks>
    private static bool SamePath(string recorded, SessionPath location) =>
        Recorded(recorded) is { } path && string.Equals(path.Key, location.Key, StringComparison.Ordinal);

    /// <summary>
    /// A path out of a record as a session's folder, or <c>null</c> when this build would not have
    /// written it. It compares text and asks no disk.
    /// </summary>
    private static SessionPath? Recorded(string recorded)
    {
        if (CanonicalPath.Of(recorded, PathOrigin.Read, RecordFields.Directory).Canonical is not { } canonical)
        {
            return null;
        }

        try
        {
            return SessionPath.For(canonical);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>What is at the path a record names.</summary>
    private enum SessionThere
    {
        /// <summary>A session.</summary>
        Stands,

        /// <summary>None on this computer.</summary>
        Gone,

        /// <summary>The drive or the mounted volume of that path is away, so nobody can say.</summary>
        CannotBeAsked,
    }

    /// <summary>
    /// Whether a session still stands at the path a record names.
    /// </summary>
    /// <remarks>
    /// Whoever prepared a record chose its path, and a network path would make Windows sign in to
    /// that server. So only a path on a local volume is asked for. A folder there without a record
    /// is not the original.
    /// </remarks>
    private static async Task<SessionThere> TheSessionAtAsync(string recorded)
    {
        if (Recorded(recorded) is not { } path)
        {
            return SessionThere.Gone;
        }

        return VolumeIdentity.Of(path.FullPath).Kind switch
        {
            VolumeKind.NoSuchDrive => SessionThere.CannotBeAsked,
            VolumeKind.Local when File.Exists(path.DataFile) => SessionThere.Stands,
            VolumeKind.Local when await SessionIndex.VolumeThatIsAwayAsync(path.FullPath).ConfigureAwait(false) is not null => SessionThere.CannotBeAsked,
            _ => SessionThere.Gone,
        };
    }

    /// <summary>
    /// The folder of BrowserAI's own program that a session's folder is or lies in, or <c>null</c>.
    /// Both paths have every link and every other spelling resolved.
    /// </summary>
    private string? ProgramFolderAround(SessionPath location) =>
        _environment.InstallRoots.FirstOrDefault(root =>
            CanonicalPath.PrefixOf(location.FullPath).StartsWith(
                CanonicalPath.PrefixOf(CanonicalPath.Of(root, PathOrigin.Named, "directory").Canonical ?? root),
                StringComparison.Ordinal));

    /// <summary>
    /// Whether this install has opened the session in a folder, or the one at the path its record
    /// names, from which a person then moved or copied it.
    /// </summary>
    private bool IsKnownHere(SessionPath location, string recorded) =>
        _index.Knows(location) || (Recorded(recorded) is { } path && _index.Knows(path));

    /// <summary>
    /// The subtree that <c>browserai_list</c> was pointed at, as a path to show and as a prefix to
    /// compare with.
    /// </summary>
    /// <remarks>
    /// Through <see cref="CanonicalPath"/>, as at every other tool, so that a junction or a
    /// <c>subst</c> drive finds the sessions under the real path. Without it the answer would be
    /// that there are none. A volume root is allowed here, and only <see cref="SessionPath.For"/>
    /// refuses one, because it may not be a session.
    /// </remarks>
    private static (string Root, string Prefix) Subtree(string directory)
    {
        var verdict = CanonicalPath.Of(directory, PathOrigin.Named, "directory");

        if (verdict.Refusal is { } refusal)
        {
            throw new SessionToolException(refusal);
        }

        return (verdict.Canonical!, CanonicalPath.PrefixOf(verdict.Canonical!));
    }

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

    private static string Megabytes(long bytes) =>
        ((double)bytes / (1024 * 1024)).ToString("F1", CultureInfo.InvariantCulture) + " MiB";

    /// <summary>
    /// How this session got here: every field of its record that has been more than one thing, the
    /// oldest statement first.
    /// </summary>
    /// <remarks>
    /// A resumed copy is not refused, because nothing in the record is overwritten: the
    /// <c>directory</c> field has the original's path beside the new one, each with its time, so
    /// the answer can tell the caller. An ordinary session has one statement for each field and
    /// prints nothing here.
    /// </remarks>
    /// <param name="record">The record, as read.</param>
    /// <param name="room">
    /// How many statements of a field there is room for. Those between the first and the last ones
    /// are counted.
    /// </param>
    /// <returns>The block, or an empty string when nothing has changed.</returns>
    private static string HowItGotHere(SessionRecord record, PageRoom room)
    {
        var fields = new List<string>();

        line(fields, room, RecordFields.Directory, record.DirectoryHistory, static value => $"'{value}'");
        line(fields, room, RecordFields.Browser, record.BrowserHistory, static value => value);
        line(fields, room, RecordFields.Purpose, record.PurposeHistory, static value => value);
        line(fields, room, RecordFields.BrowserAiVersion, record.BrowserAiVersionHistory, static value => value);
        line(
            fields,
            room,
            RecordFields.Holder,
            record.HolderHistory,
            static holder => $"PID {holder.ProcessId.ToString(CultureInfo.InvariantCulture)}");

        return fields.Count is 0
            ? string.Empty
            : "  how this session got here -- every field of browserai.data is an ordered list of timestamped statements, and these are the ones that have been more than one thing:\n"
                + string.Join(string.Empty, fields);

        static void line<T>(List<string> into, PageRoom room, string name, IReadOnlyList<Statement<T>> statements, Func<T, string> render)
        {
            if (statements.Count < 2)
            {
                return;
            }

            var shown = statements.Select(statement => $"{Stamp(statement.At)} {room.Cut(render(statement.Value))}").ToList();
            var between = shown.Count - room.Statements;

            // The first says where it began and the last where it stands.
            if (between > 0)
            {
                shown = [shown[0], $"({between.ToString(CultureInfo.InvariantCulture)} more)", .. shown.Skip(between + 1)];
            }

            into.Add($"    {name}: {string.Join(" → ", shown)}\n");
        }
    }

    private static string Stamp(DateTimeOffset moment) => moment.ToString("O", CultureInfo.InvariantCulture);

    /// <summary>
    /// Resolves a path that a caller named to a session path, or refuses it with a
    /// <see cref="SessionToolException"/>.
    /// </summary>
    /// <remarks>
    /// <see cref="CanonicalPath.Of"/> returns a verdict and does not throw, because the index also
    /// reads its entries through it, and there a refusal is only a problem of one entry. Every tool
    /// goes through here, so that a path on a share is refused before anything touches it, which
    /// could take twenty seconds.
    /// </remarks>
    /// <param name="directory">The path the caller named.</param>
    /// <param name="argument">Which argument it arrived in.</param>
    private static SessionPath Resolve(string directory, string argument) => Resolve(directory, argument, out _);

    /// <inheritdoc cref="Resolve(string, string)"/>
    /// <param name="directory">The path the caller named.</param>
    /// <param name="argument">Which argument it arrived in.</param>
    /// <param name="verdict">
    /// What was made of it, so that <c>init</c> and <c>resume</c> can say in their answer that the
    /// spelling moved.
    /// </param>
    private static SessionPath Resolve(string directory, string argument, out PathVerdict verdict)
    {
        verdict = CanonicalPath.Of(directory, PathOrigin.Named, argument);

        if (verdict.Refusal is { } refusal)
        {
            throw new SessionToolException(refusal);
        }

        try
        {
            return SessionPath.For(verdict.Canonical!);
        }
        catch (ArgumentException failure)
        {
            throw new SessionToolException(SessionErrors.DirectoryUnusable(argument, directory, failure.Message));
        }
    }

    /// <summary>
    /// The line an answer carries when the folder a caller named is not what the filesystem calls
    /// it, or when that could not be found out.
    /// </summary>
    /// <remarks>
    /// A note and no refusal, because the caller often did not choose the other spelling: a
    /// <c>subst</c> drive, a redirected profile or a junction.
    /// </remarks>
    /// <param name="named">What the caller wrote.</param>
    /// <param name="location">What it resolved to.</param>
    /// <param name="verdict">The verdict, for a spelling that could not be confirmed.</param>
    /// <returns>The note, or <c>null</c> when there is nothing to say.</returns>
    private static string? SpellingNote(string named, SessionPath location, PathVerdict verdict)
    {
        if (verdict.Unestablished is { } unestablished)
        {
            return $"BrowserAI could not confirm this directory's spelling: {unestablished}.";
        }

        // Without regard to case, because a difference in case is no second spelling: Git Bash
        // writes the drive letter in lower case, and every session opened from it would get this
        // note.
        return string.Equals(named.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), location.FullPath, StringComparison.OrdinalIgnoreCase)
            ? null
            : $"The directory you named is a second spelling: the session is at '{location.FullPath}', which is what the filesystem calls it. That is the path BrowserAI records and the one to pass back.";
    }

    /// <summary>The <c>why</c> that a call of BrowserAI's own about a session must carry.</summary>
    /// <remarks>
    /// Its refusal is the one the upstream tools use, and not that of <see cref="Required"/>,
    /// because it has to say what a reason is for.
    /// </remarks>
    private static string Why(JsonObject? arguments, string tool) =>
        Optional(arguments, SessionToolSurface.WhyParameter)
        ?? throw new SessionToolException(SessionErrors.WhyMissing(tool));

    /// <summary>
    /// The argument object of <c>browserai_page_tool</c>, checked for being an object and for
    /// nothing else.
    /// </summary>
    /// <remarks>
    /// The page wrote the schema for what is inside, which BrowserAI has never seen, and upstream
    /// hands the object to the page's handler unchecked too. It is a copy, because the SDK may
    /// still read the caller's own after this call.
    /// </remarks>
    private static JsonNode ArgumentObject(JsonObject? arguments)
    {
        if (arguments?[SessionToolSurface.ArgumentsParameter] is not { } value
            || value.GetValueKind() is JsonValueKind.Null)
        {
            throw new SessionToolException(
                $"'{SessionToolSurface.ArgumentsParameter}' is required and was not given. Pass an empty object for a page tool that takes nothing: BrowserAI will not invent one, because what reaches the page is exactly what you wrote here.");
        }

        return value.GetValueKind() is JsonValueKind.Object
            ? value.DeepClone()
            : throw new SessionToolException(
                $"'{SessionToolSurface.ArgumentsParameter}' must be an object, and it arrived as {ArgumentKind.Of(value)}. Nothing was done.");
    }

    internal static string Required(JsonObject? arguments, string name) =>
        Optional(arguments, name)
        ?? throw new SessionToolException(
            $"'{name}' is required and was not given. BrowserAI has no default for it, because a default is a decision made on the caller's behalf that the caller never notices making.");

    private static string? Optional(JsonObject? arguments, string name)
    {
        if (arguments?[name] is not { } value || value.GetValueKind() is JsonValueKind.Null)
        {
            return null;
        }

        if (value.GetValueKind() is not JsonValueKind.String)
        {
            throw new SessionToolException($"'{name}' must be a string, and it arrived as {ArgumentKind.Of(value)}. Nothing was done.");
        }

        var text = value.GetValue<string>();

        return string.IsNullOrWhiteSpace(text)
            ? throw new SessionToolException($"'{name}' was given as an empty string, which names nothing. Give it a value or leave it out.")
            : text;
    }

    /// <summary>
    /// A whole number that an argument carried, or <c>null</c> when it carried none.
    /// </summary>
    /// <remarks>
    /// A string such as "3" and a fraction are refused, because the schema says <c>integer</c>, and
    /// accepting them would teach a model that the schema does not count.
    /// </remarks>
    private static long? Number(JsonObject? arguments, string name)
    {
        if (arguments?[name] is not { } value || value.GetValueKind() is JsonValueKind.Null)
        {
            return null;
        }

        if (value.GetValueKind() is not JsonValueKind.Number)
        {
            throw new SessionToolException(
                $"'{name}' must be a whole number, and it arrived as {ArgumentKind.Of(value)}. Nothing was done.");
        }

        return value.GetValue<JsonElement>().TryGetInt64(out var number)
            ? number
            : throw new SessionToolException(
                $"'{name}' must be a whole number, and it arrived as {ArgumentKind.Of(value)}. Nothing was done.");
    }

    private static bool? Flag(JsonObject? arguments, string name)
    {
        if (arguments?[name] is not { } value || value.GetValueKind() is JsonValueKind.Null)
        {
            return null;
        }

        return value.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new SessionToolException($"'{name}' must be true or false, and it arrived as {ArgumentKind.Of(value)}. Nothing was done."),
        };
    }

    /// <summary>The browser a call named, in the spelling upstream uses.</summary>
    /// <remarks>
    /// The comparison ignores case, and what is returned is the member of the accepted set, because
    /// it is written into the record and into the config.
    /// </remarks>
    /// <param name="arguments">The call's arguments.</param>
    /// <param name="name">The parameter to read, which differs between the two callers.</param>
    /// <param name="fallback">What an absent argument means, or <c>null</c> to require one.</param>
    /// <param name="accepted">
    /// What this caller accepts, which the refusal lists. <c>browserai_init</c> passes
    /// <see cref="ProvisionedBrowsers.Families"/>, and a reinstall
    /// <see cref="ProvisionedBrowsers.ReinstallTargets"/>, which also has <c>shared</c>. No session
    /// can be opened against that one.
    /// </param>
    private static string Browser(JsonObject? arguments, string name, string? fallback, IReadOnlyList<string> accepted)
    {
        var asked = (fallback is null ? Required(arguments, name) : Optional(arguments, name)) ?? fallback;

        foreach (var value in accepted)
        {
            if (string.Equals(asked, value, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        throw new SessionToolException(
            $"'{asked}' is not something this build provisions. The {accepted.Count.ToString(CultureInfo.InvariantCulture)} accepted values are: "
            + $"{string.Join(", ", accepted)}. Nothing was changed.");
    }

    /// <summary>
    /// The settings for one run that an <c>init</c> or a <c>resume</c> gave, read the same way on
    /// both.
    /// </summary>
    /// <remarks>
    /// A setting that is left out gets its default and never what the session had before.
    /// </remarks>
    private RunOptions Run(JsonObject? arguments)
    {
        // The machine as it is at this call, because this process can outlive a journey to another
        // time zone. See HostRegion.
        var machine = _environment.HostRegion();

        return new()
        {
            Viewport = Viewport(arguments),
            Device = Device(arguments),
            Locale = Optional(arguments, "locale") ?? machine.Locale,
            TimeZone = Optional(arguments, "timezone") ?? machine.TimeZone,
            IgnoreHttpsErrors = Flag(arguments, "ignoreHTTPSErrors") ?? false,
            CaptureNetwork = Flag(arguments, "captureNetwork") ?? false,
        };
    }

    /// <summary>
    /// The settings that an <c>init</c> or a <c>resume</c> asks for, every optional one it left out
    /// at its default.
    /// </summary>
    /// <remarks>
    /// A call that leaves out a setting that has to be stated is refused with all of those it left
    /// out, before anything is read or created. Throws a <see cref="SessionToolException"/> for
    /// that, and for a value of the wrong type.
    /// </remarks>
    private SessionRunSettings Asked(string tool, JsonObject? arguments)
    {
        var missing = RunSettingNames.Stated.Where(name => arguments?[name] is null).ToList();

        if (missing.Count is not 0)
        {
            throw new SessionToolException(SessionErrors.SettingsNotStated(tool, missing));
        }

        return new SessionRunSettings(
            Flag(arguments, RunSettingNames.Headed) ?? false,
            Flag(arguments, RunSettingNames.Transcript) ?? false,
            Flag(arguments, RunSettingNames.Debug) ?? false,
            Run(arguments),
            IdleSetting.From(arguments) ?? throw new SessionToolException(SessionErrors.SettingsNotStated(tool, [IdleSetting.ParameterName])));
    }

    /// <summary>
    /// Playwright's name for the device a call named, or <c>null</c> when it named none.
    /// </summary>
    /// <remarks>
    /// Throws a <see cref="SessionToolException"/> for a name Playwright does not have, and for a
    /// call that names a viewport as well.
    /// </remarks>
    private static string? Device(JsonObject? arguments)
    {
        if (Optional(arguments, RunSettingNames.Device) is not { } asked)
        {
            return null;
        }

        if (DeviceCatalogue.Find(asked) is not { } device)
        {
            throw new SessionToolException(SessionErrors.DeviceUnknown(asked, DeviceCatalogue.Near(asked)));
        }

        return arguments?[RunSettingNames.Viewport] is null ? device.Name : throw new SessionToolException(SessionErrors.DeviceAndViewport());
    }

    /// <summary>The viewport a call named, or the default.</summary>
    /// <remarks>
    /// Refused and not rounded: a caller that got another size than it wrote would take every
    /// screenshot at a size it never chose.
    /// </remarks>
    private static ViewportSize Viewport(JsonObject? arguments)
    {
        if (Optional(arguments, "viewport") is not { } asked)
        {
            return BrowserConfiguration.DefaultViewport;
        }

        return ViewportSize.TryParse(asked, out var size)
            ? size
            : throw new SessionToolException(
                $"'viewport' = '{asked}' is not a size BrowserAI accepts. Write it as WIDTHxHEIGHT in CSS pixels -- '{BrowserConfiguration.DefaultViewport}' is the default -- with each side between "
                + $"{ViewportSize.Smallest.ToString(CultureInfo.InvariantCulture)} and {ViewportSize.Largest.ToString(CultureInfo.InvariantCulture)}. "
                + "Nothing was created and nothing was changed. It is refused, not rounded to the nearest thing that works, because a size you did not choose is one every later screenshot is silently taken at.");
    }
}

/// <summary>What one of BrowserAI's own tools produced.</summary>
/// <param name="Text">What to tell the caller.</param>
/// <param name="IsError">Whether this is a refusal or a failure and not an answer.</param>
internal sealed record ToolOutcome(string Text, bool IsError)
{
    /// <summary>
    /// Told in the moment before the answer goes out: <see cref="Proxy.CallAnswer.GoesOut"/>.
    /// </summary>
    public Action<CallerConnection>? GoesOut { get; init; }

    /// <summary>
    /// Whether the call was refused for its arguments, before it wrote a row into the log of the
    /// session it names.
    /// </summary>
    public bool IsUnrecorded { get; init; }
}

/// <summary>
/// One of BrowserAI's own tools refusing what it was asked, with what to do about it in its
/// message.
/// </summary>
internal sealed class SessionToolException : Exception
{
    /// <summary>Creates the exception with no message.</summary>
    public SessionToolException()
    {
    }

    /// <summary>Creates the exception with what is wrong and how to recover.</summary>
    public SessionToolException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Creates the exception with what is wrong, how to recover, and what went wrong underneath.
    /// </summary>
    public SessionToolException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>The log messages of the session tools.</summary>
internal static partial class SessionToolLog
{
    /// <summary>A session was opened, by an init or by a resume.</summary>
    [LoggerMessage(EventId = 40, Level = LogLevel.Information, Message = "Session open at {Directory}, headed: {Headed}; created by this connection: {CreatedHere}.")]
    public static partial void Opened(ILogger logger, string directory, bool headed, bool createdHere);

    /// <summary>The <c>why</c> that a caller gave for one call about a session.</summary>
    /// <remarks>
    /// It is free text of a model's, written as it came. The session's record keeps every
    /// <c>why</c>; this line is for the shared log, and gets there only with the session's
    /// <c>debug</c> on.
    /// </remarks>
    [LoggerMessage(EventId = 47, Level = LogLevel.Information, Message = "{Tool}: {Why}")]
    public static partial void Why(ILogger logger, string tool, string why);

    /// <summary>
    /// The <c>why</c> that a caller gave for a call about a session that is not open.
    /// </summary>
    /// <remarks>
    /// It names the folder, because a closed session has no log of its own open, and in the process
    /// log the line could be about any session.
    /// </remarks>
    [LoggerMessage(EventId = 48, Level = LogLevel.Information, Message = "{Tool} on the closed session at {Directory}: {Why}")]
    public static partial void WhyForClosedSession(ILogger logger, string tool, string directory, string why);

    /// <summary>A resume found the recorded path gone and repaired the record.</summary>
    [LoggerMessage(
        EventId = 41,
        Level = LogLevel.Warning,
        Message = "Session directory moved: browserai.data recorded '{Recorded}', where no session is any more, and the session was opened at '{Actual}'. The record has been repaired.")]
    public static partial void DirectoryMoved(ILogger logger, string recorded, string actual);

    /// <summary>A session directory was deleted.</summary>
    [LoggerMessage(EventId = 42, Level = LogLevel.Information, Message = "Session destroyed at {Directory}; {CouldNotRemove} item(s) could not be removed.")]
    public static partial void Destroyed(ILogger logger, string directory, int couldNotRemove);

    /// <summary>A session's purpose was replaced.</summary>
    [LoggerMessage(EventId = 43, Level = LogLevel.Information, Message = "Purpose of {Directory} changed from '{Previous}' to '{Purpose}'.")]
    public static partial void PurposeChanged(ILogger logger, string directory, string previous, string purpose);

    /// <summary>The folder was locked and the child could not be started.</summary>
    [LoggerMessage(EventId = 44, Level = LogLevel.Error, Message = "Session at {Directory} was locked but its browser runtime could not be started; the lock has been released.")]
    public static partial void CouldNotOpen(ILogger logger, string directory, Exception failure);

    /// <summary>
    /// A call that needs the browser was refused because its browser could not be installed.
    /// </summary>
    [LoggerMessage(
        EventId = 45,
        Level = LogLevel.Information,
        Message = "'{Tool}' was refused because {Browser} could not be installed. The session stays open.")]
    public static partial void CallRefusedWithoutItsBrowser(ILogger logger, string tool, string browser);

    /// <summary>A call waits for its browser's download, and goes on by itself after it.</summary>
    [LoggerMessage(
        EventId = 57,
        Level = LogLevel.Information,
        Message = "'{Tool}' on the session at {Directory} waits until {Browser} is downloaded, and goes on by itself after that.")]
    public static partial void WaitsForItsBrowser(ILogger logger, string tool, string directory, string browser);

    /// <summary>The session index could not be listed, so an answer says nothing about other sessions.</summary>
    [LoggerMessage(
        EventId = 72,
        Level = LogLevel.Warning,
        Message = "The session index could not be listed. The session opened all the same; its answer says nothing about other sessions.")]
    public static partial void IndexCouldNotBeListed(ILogger logger, Exception failure);

    /// <summary>The provisioning state could not be read at all.</summary>
    /// <remarks>
    /// No refusal, because the browser may well be installed. When it is missing, the launch says
    /// so with its own cause.
    /// </remarks>
    [LoggerMessage(
        EventId = 46,
        Level = LogLevel.Warning,
        Message = "Whether {Browser} is provisioned could not be determined; the call was allowed through, not refused on a guess.")]
    public static partial void ProvisioningUnreadable(ILogger logger, string browser, Exception failure);

    /// <summary>A connection took over a session whose client had gone.</summary>
    [LoggerMessage(
        EventId = 51,
        Level = LogLevel.Information,
        Message = "The session at {Directory} was kept while no client drove it, and {Connection} drives it now; its browser never closed.")]
    public static partial void TakenOver(ILogger logger, string directory, string connection);

    /// <summary>
    /// A session's client went, and the host keeps the session. <c>until</c> is a clause that says
    /// what ends it.
    /// </summary>
    [LoggerMessage(
        EventId = 52,
        Level = LogLevel.Information,
        Message = "The client driving the session at {Directory} went away ({Connection}). Its browser is kept {Until}.")]
    public static partial void KeptWithoutAClient(ILogger logger, string directory, string connection, string until);

    /// <summary>
    /// A session whose client went was released, and why. Into the process log, because the
    /// session's own log is being torn down.
    /// </summary>
    [LoggerMessage(
        EventId = 53,
        Level = LogLevel.Information,
        Message = "Released the session at {Directory}, which no client drove: {Why}")]
    public static partial void ReleasedWithoutAClient(ILogger logger, string directory, string why);

    /// <summary>
    /// Releasing a session whose client went failed, and the session is left to the shutdown of
    /// this process.
    /// </summary>
    [LoggerMessage(
        EventId = 54,
        Level = LogLevel.Error,
        Message = "Releasing the session at {Directory}, which no client drove, failed. Its child's job still ends its browser when this process ends.")]
    public static partial void ReleaseFailed(ILogger logger, string directory, Exception failure);

    /// <summary>
    /// A look into a session was answered or refused, and its row is not in that session's record.
    /// </summary>
    /// <remarks>
    /// This line is then the only place where the look is kept, so it carries who looked and why,
    /// as the row would.
    /// </remarks>
    [LoggerMessage(
        EventId = 55,
        Level = LogLevel.Warning,
        Message = "{By} looked at the session at {Directory}, and the look could not be written into the session's record. Their why: {Why} The reason: {Reason}")]
    public static partial void LookNotRecorded(ILogger logger, string by, string directory, string why, string reason);

    /// <summary>
    /// A destroy ended with the session's record still there, because something kept it open.
    /// </summary>
    [LoggerMessage(
        EventId = 56,
        Level = LogLevel.Warning,
        Message = "The session at {Directory} is not destroyed yet: something kept its record open for the {Patience} the destroy waited. {CouldNotRemove} item(s) could not be removed, and the session stays in the index.")]
    public static partial void NotYetDestroyed(ILogger logger, string directory, TimeSpan patience, int couldNotRemove);

    /// <summary>
    /// A destroy could not get the folder's gate for its last pass, and deleted nothing more.
    /// </summary>
    [LoggerMessage(
        EventId = 61,
        Level = LogLevel.Warning,
        Message = "The session at {Directory} is not destroyed yet: another BrowserAI held the directory's gate for the {Patience} the destroy waited, so the rest was left where it is and the session stays in the index.")]
    public static partial void NotDestroyedWithoutTheGate(ILogger logger, string directory, TimeSpan patience);

    /// <summary>
    /// A call waits for this machine's browsers, and goes on by itself after that.
    /// </summary>
    [LoggerMessage(
        EventId = 58,
        Level = LogLevel.Information,
        Message = "'{Tool}' waits for this machine's browsers and goes on by itself after that: {Why}.")]
    public static partial void WaitsForTheBrowsers(ILogger logger, string tool, string why);

    /// <summary>A valid call was held back once, and its caller told how to go on.</summary>
    [LoggerMessage(
        EventId = 59,
        Level = LogLevel.Information,
        Message = "'{Tool}' on {Directory} was held back once. The same call goes through when it comes again.")]
    public static partial void CallHeldBack(ILogger logger, string tool, string directory);

    // Event ids that an older build wrote. They are used for nothing else.
    // RETIRED-EVENT-IDS: 49, 50
}
