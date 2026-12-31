// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Runtime;

namespace BrowserAI.Sessions;

/// <summary>The session's browser: its start, the watch on its main process and on a person's input, and what its own end means.</summary>
internal sealed partial class LiveSession
{
    /// <summary>Playwright's tab tool.</summary>
    private const string TabsTool = "browser_tabs";

    private readonly Func<ChildConnection, bool> _browserIsOpen;
    private readonly Func<ChildConnection, string?, Action<int?>, IDisposable?> _watchTheBrowser;

    /// <summary>
    /// The start of this session's browser by its resume. Completed when there is none.
    /// </summary>
    private Task _browserStart = Task.CompletedTask;

    /// <summary>The wait on the browser's main process, once it is found.</summary>
    private IDisposable? _browserWatch;

    /// <summary>1 once a forwarded call has left a browser up in this session.</summary>
    private int _browserSeenUp;

    /// <summary>
    /// 1 once this session's Chromium was seen on the session's own profile folder.
    /// </summary>
    private int _profileIsOurs;

    /// <summary>
    /// The folder this session's Chromium keeps its profile in, once it is known to be another one.
    /// </summary>
    private string? _profileElsewhere;

    /// <summary>
    /// 1 while the last forwarded call was a <c>browser_tabs</c> close whose answer listed no open
    /// tab.
    /// </summary>
    private int _lastCallLeftNoTab;

    /// <summary>
    /// 1 once the line about a browser that ended during a call has been written, or decided
    /// against.
    /// </summary>
    private int _endDuringACallSaid;

    /// <summary>The end of a browser server that ended on its own, once it has been recorded.</summary>
    private SessionClosure? _serversEnd;

    /// <summary>
    /// What runs once the browser ended without BrowserAI closing it: the release of a session
    /// nobody drives.
    /// </summary>
    private Func<LiveSession, Task>? _afterTheBrowserEnded;

    /// <summary>
    /// The check of the person's input, for a visible session; otherwise <c>null</c>.
    /// </summary>
    private readonly VisibleInputWatch? _inputWatch;

    /// <summary>
    /// This session's registration with <see cref="_inputWatch"/>, once its browser is watched.
    /// </summary>
    private IDisposable? _inputRegistration;

    /// <summary>
    /// How this session came to its end, also when its browser server ended on its own, or
    /// <c>null</c> while it can serve a call.
    /// </summary>
    public SessionClosure? Ended => Closed ?? Volatile.Read(ref _serversEnd);

    /// <summary>
    /// Completes once no start of this session's browser by its resume is running.
    /// </summary>
    /// <remarks>
    /// A forwarded call and the agent's own close wait for it. A call that reached the child first
    /// would act on Playwright's blank page or on a tab that is being closed, and a tab list sent
    /// after a close would start the browser again. The start bounds itself and never waits on a
    /// call, so the two cannot block each other.
    /// </remarks>
    public Task BrowserStartSettled => Volatile.Read(ref _browserStart);

    /// <summary>
    /// Marks the start of this session's browser as running. Called before the session is
    /// published, so that no call can reach the child ahead of it; the resume completes what it
    /// returns on every path.
    /// </summary>
    public TaskCompletionSource BeginTheBrowserStart()
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Volatile.Write(ref _browserStart, start.Task);

        return start;
    }

    /// <summary>
    /// Whether this session's browser server has a browser up: anything in the child's job beyond
    /// the child's own processes.
    /// </summary>
    /// <remarks>
    /// The one question everything that ends a browser asks. A child torn down meanwhile has no browser.
    /// A job that Windows will not read says nothing: then the watch on the browser answers, and without
    /// one what was last seen, because a "no" would end a session whose browser is up.
    /// </remarks>
    public bool BrowserIsOpen
    {
        get
        {
            try
            {
                return _browserIsOpen(Child);
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return Volatile.Read(ref _browserWatch) is IWatchedBrowser watched ? !watched.HasEnded(out _) : BrowserWasSeenUp;
            }
        }
    }

    /// <summary>Whether this session has a window on the person's screen.</summary>
    public bool WindowIsVisible => Settings.Headed && Closed is null && BrowserIsOpen;

    /// <summary>Whether a forwarded call has left a browser up in this session.</summary>
    public bool BrowserWasSeenUp => Volatile.Read(ref _browserSeenUp) is 1;

    /// <summary>
    /// Starts watching the browser's main process once a call has left a browser up. Asked after
    /// every forwarded call, so a browser that could not be told from its helpers is looked for again
    /// at the next one.
    /// </summary>
    /// <remarks>
    /// Without it a person who closes the window goes unnoticed: <c>@playwright/mcp</c> starts a
    /// new browser at the next call, and in Firefox the tabs are gone.
    /// </remarks>
    public void WatchTheBrowser()
    {
        if (Closed is not null || Volatile.Read(ref _disposed) is not 0 || Volatile.Read(ref _browserWatch) is not null || !BrowserIsOpen)
        {
            return;
        }

        Volatile.Write(ref _browserSeenUp, 1);

        var watch = _watchTheBrowser(Child, BrowserExecutable, TheBrowserEnded);

        if (watch is not null && Interlocked.CompareExchange(ref _browserWatch, watch, null) is not null)
        {
            watch.Dispose();
            return;
        }

        // A visible session joins the input check only now, because the watched pid is what the
        // window in front is compared with.
        if (watch is not null && _inputWatch is { } inputs)
        {
            var registration = inputs.Watch(this);

            if (Interlocked.CompareExchange(ref _inputRegistration, registration, null) is not null)
            {
                registration.Dispose();
            }
        }

        // A close or a teardown can have come by since the question at the top. It let go of the watches that were
        // there and does not come back, so these would stay until BrowserAI ends.
        if (Closed is not null || Volatile.Read(ref _disposed) is not 0)
        {
            StopWatchingInput();
        }

        if (Volatile.Read(ref _disposed) is not 0)
        {
            StopWatchingTheBrowser();
        }
    }

    private void StopWatchingTheBrowser() => Interlocked.Exchange(ref _browserWatch, null)?.Dispose();

    /// <summary>Whether the session's browser is watched and up, asked without waiting.</summary>
    private bool TheWatchedBrowserIsUp() =>
        Volatile.Read(ref _browserWatch) is IWatchedBrowser watched && !watched.HasEnded(out _);

    /// <summary>
    /// Sets what runs once the browser ended without BrowserAI closing it: the release of a session
    /// whose client went. Set once.
    /// </summary>
    public void WhenTheBrowserEndsOnItsOwn(Func<LiveSession, Task> afterTheBrowserEnded) =>
        Volatile.Write(ref _afterTheBrowserEnded, afterTheBrowserEnded);

    /// <summary>
    /// Closes the session when the browser that was up has gone and the watch on it has not said so yet. A call asks
    /// this before it relies on that browser, because it can be faster than the watch.
    /// </summary>
    public void SeeWhetherTheBrowserWent()
    {
        if (Closed is null && BrowserWasSeenUp && !BrowserIsOpen && !Child.ChildHasGone)
        {
            TheBrowserEnded(exitCode: null);
        }
    }

    /// <summary>
    /// The browser ended and BrowserAI had not asked it to: closes the session, records the reason
    /// and ends its browser server.
    /// </summary>
    /// <remarks>
    /// 0 is a clean exit, as when a person closes the window or Firefox closes its last tab; any
    /// other code is a crash or a kill. Every close of BrowserAI's own marks the session first, so
    /// its exits are passed over here.
    /// </remarks>
    /// <param name="exitCode">
    /// The browser's exit code. <c>null</c> when it cannot be read, or from who only sees that the
    /// browser has gone.
    /// </param>
    public void TheBrowserEnded(int? exitCode)
    {
        if (Volatile.Read(ref _disposed) is not 0 || Closed is not null || CloseIsInFlight)
        {
            return;
        }

        if (Child.ChildHasGone)
        {
            _ = RecordTheServerEndedAsync();
            return;
        }

        if (exitCode is null && Volatile.Read(ref _browserWatch) is IWatchedBrowser watched && watched.HasEnded(out var endedWith))
        {
            exitCode = endedWith;
        }

        var cause = exitCode is { } code && code is not 0 ? SessionCloseCause.BrowserCrashed
            : Volatile.Read(ref _lastCallLeftNoTab) is 1 || Volatile.Read(ref _tabClosesRunning) is not 0 ? SessionCloseCause.LastTabClosed
            : Settings.Headed ? SessionCloseCause.WindowClosed
            : SessionCloseCause.BrowserEnded;

        var closure = new SessionClosure(cause, _clock.GetUtcNow(), Idle?.Period) { ExitCode = exitCode };

        if (!ClosesNow(closure))
        {
            return;
        }

        // Not awaited, because this is the callback of the wait on the browser. The record is
        // queued before the call returns, so it is written ahead of the release below, and it logs
        // its own failure.
        _ = RecordAsync(closure, writeRow: true);

        _ = EndTheChildOnceTheCloseIsOverAsync();

        if (Volatile.Read(ref _afterTheBrowserEnded) is { } after)
        {
            _ = Task.Run(() => after(this), CancellationToken.None);
        }
    }

    /// <summary>Records once that this session's browser server ended on its own.</summary>
    /// <remarks>
    /// It does not mark the session closed: a call that meets it is answered with
    /// <see cref="SessionErrors.BrowserServerHasGone"/>. A server that a teardown ended did not end
    /// on its own, and the calls under it meet the same end.
    /// </remarks>
    public Task RecordTheServerEndedAsync()
    {
        if (Closed is not null || Volatile.Read(ref _disposed) is not 0)
        {
            return Task.CompletedTask;
        }

        var end = new SessionClosure(SessionCloseCause.ServerEnded, _clock.GetUtcNow(), Idle?.Period);

        return Interlocked.CompareExchange(ref _serversEnd, end, null) is null
            ? RecordAsync(end, writeRow: true)
            : Task.CompletedTask;
    }

    /// <summary>
    /// Logs once that this session's browser ended while calls were running, when nothing asked it
    /// to end.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Asked when a call ends and not when the wait on the browser fires, because the browser
    /// server's answer can come first and no call would be left by then.
    /// </para>
    /// <para>
    /// A tab close beside the call accounts for a clean exit, because Firefox exits with 0 when its
    /// last tab closes. Calls of one session do run at the same time.
    /// </para>
    /// </remarks>
    private void SayIfTheBrowserEndedDuringACall(bool besideATabClose)
    {
        if (Volatile.Read(ref _disposed) is not 0
            || CloseIsInFlight
            || (Closed is { } closed && !EndedWithNobodyAsking(closed.Cause))
            || Volatile.Read(ref _browserWatch) is not IWatchedBrowser watched
            || !watched.HasEnded(out var exitCode)
            || Interlocked.Exchange(ref _endDuringACallSaid, 1) is not 0
            || (besideATabClose && exitCode is 0))
        {
            return;
        }

        SessionLog.BrowserEndedDuringACall(Logger, Location.FullPath, CloseReasons.ExitCodeText(exitCode), WhatWasRunning([.. _callsOverTheBrowser.Values]));
    }

    /// <summary>Whether a close's cause is a browser that ended with nobody asking.</summary>
    internal static bool EndedWithNobodyAsking(SessionCloseCause cause) =>
        cause is SessionCloseCause.BrowserCrashed or SessionCloseCause.BrowserEnded or SessionCloseCause.WindowClosed or SessionCloseCause.ServerEnded;

    /// <summary>
    /// The running calls in words, for example <c>'browser_take_screenshot' was running</c>.
    /// </summary>
    private static string WhatWasRunning(IReadOnlyList<string> tools)
    {
        string[] quoted = [.. tools.Order(StringComparer.Ordinal).Select(static tool => $"'{tool}'")];

        return quoted.Length switch
        {
            0 => "a call was running",
            1 => $"{quoted[0]} was running",
            _ => $"{string.Join(", ", quoted[..^1])} and {quoted[^1]} were running",
        };
    }

    /// <summary>
    /// A forwarded call is about to go out, so an earlier close of the last tab no longer explains
    /// a browser that ends.
    /// </summary>
    public void NoteTheCall() => Volatile.Write(ref _lastCallLeftNoTab, 0);

    /// <summary>
    /// Notes whether a <c>browser_tabs</c> close left no tab. Firefox exits when its last tab
    /// closes, and the reason then has to say that the agent did it and not a person.
    /// </summary>
    public void NoteWhatATabCloseLeft(string tool, JsonObject? arguments, JsonNode? result)
    {
        if (ClosesATab(tool, arguments) && result is JsonObject answered && UpstreamTab.ParseList(WireJson.TextOf(answered)).Count is 0)
        {
            Volatile.Write(ref _lastCallLeftNoTab, 1);
        }
    }

    private static bool ClosesATab(string tool, JsonObject? arguments) =>
        string.Equals(tool, TabsTool, StringComparison.Ordinal)
            && WireJson.TextMember(arguments, "action") is "close";

    /// <summary>
    /// The folder this session's Chromium keeps its profile in when that is not the session's own,
    /// or <c>null</c>.
    /// </summary>
    /// <remarks>
    /// A Windows policy named <c>UserDataDir</c> moves the profile, whatever the command line says.
    /// A Chromium on the session's folder holds its lock file there. When that file is missing,
    /// only the browser's own word for another folder counts; without one the next call asks again.
    /// </remarks>
    public string? ProfileElsewhere()
    {
        if (Volatile.Read(ref _profileElsewhere) is { } known)
        {
            return known;
        }

        if (Volatile.Read(ref _profileIsOurs) is 1
            || BrowserConfiguration.IsFirefox(Config.Browser)
            || Volatile.Read(ref _browserWatch) is not IWatchedBrowser watched)
        {
            return null;
        }

        if (ProfileFolder.HoldsAChromium(Config.ProfileDirectory))
        {
            Volatile.Write(ref _profileIsOurs, 1);
            return null;
        }

        if (ProfileFolder.OfTheChromium(watched.ProcessId) is not { } folder
            || string.Equals(folder, Config.ProfileDirectory, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        Volatile.Write(ref _profileElsewhere, folder);
        return folder;
    }

    /// <inheritdoc />
    /// <remarks>
    /// <see cref="BrowserExitWatch"/> answers it, and no window is a closed session's, or one of a session
    /// whose browser is not watched.
    /// </remarks>
    bool IVisibleWindowOwner.HasAWindowOf(int processId) =>
        Closed is null && Volatile.Read(ref _browserWatch) is IWatchedBrowser watched && watched.HasAWindowOf(processId);

    /// <inheritdoc />
    void IVisibleWindowOwner.PersonWasActive() => NoteActivity();

    private void StopWatchingInput() => Interlocked.Exchange(ref _inputRegistration, null)?.Dispose();
}
