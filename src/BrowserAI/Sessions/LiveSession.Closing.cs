// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Storage;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Sessions;

/// <summary>How the browser is closed, by the agent, the countdown or a shutdown, and what the record says about it.</summary>
internal sealed partial class LiveSession
{
    /// <summary>
    /// Playwright's own tool, spelled as upstream spells it. The suite checks it against the
    /// committed tool list, because a rename would otherwise turn the idle close into nothing.
    /// </summary>
    public const string BrowserCloseTool = "browser_close";

    /// <summary>
    /// What <c>browser_close</c> of <c>@playwright/mcp</c> 0.0.88 writes into its answer, as the code it
    /// ran, once it has come to closing the browser.
    /// </summary>
    private const string TheClosingLine = "browser.close()";

    /// <summary>The reason the idle close records.</summary>
    /// <remarks>
    /// It has to name BrowserAI itself, because every other row of the log was written for a
    /// caller. The period is left out: tests set it to milliseconds.
    /// </remarks>
    public const string IdleCloseWhy =
        "BrowserAI closed this session's browser itself: no call had named the session for its idle period and, in a visible window, nobody had typed or clicked in it, "
        + "so it ended the browser server, node child included. Every browser call is refused until browserai_resume starts a new one, "
        + "and the browser's own session restore then reopens the tabs that were open.";

    /// <summary>Guards <see cref="_closesInFlight"/>.</summary>
    private readonly Lock _closing = new();

    /// <summary>
    /// Every clean close in flight, each until the browser has answered or the cap has run out.
    /// </summary>
    private readonly List<Task> _closesInFlight = [];

    /// <summary>Cancelled by a destroy, the one thing that may cut a close short.</summary>
    private readonly CancellationTokenSource _cutShort = new();

    /// <summary>
    /// The token of <see cref="_cutShort"/>, read once while the source is alive, because reading
    /// it after a teardown has disposed the source throws.
    /// </summary>
    private readonly CancellationToken _cutShortToken;

    private SessionClosure? _closed;

    /// <summary>
    /// Whether it is known how the close ended. That is before the close is over: the browser server is ended after its
    /// browser has answered.
    /// </summary>
    private bool _knowsHowItEnded;

    private readonly TaskCompletionSource _over = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Func<LiveSession, Task>? _afterIdle;

    /// <summary>
    /// How this session's browser was closed, or <c>null</c> while it has not been. From then on
    /// every call is refused until a resume, which replaces this object.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Set before anything is closed. A <c>browser_close</c> that meets an armed debugger pause
    /// never answers, and the next call must still be told to resume.
    /// </para>
    /// <para>
    /// A resume waits for the close first. A child that is ended through its stdin while its
    /// browser is closing kills that browser about a millisecond later.
    /// </para>
    /// </remarks>
    public SessionClosure? Closed => Volatile.Read(ref _closed);

    /// <summary>
    /// Completes once this object can serve no call any more. A call that waits for its browser's
    /// download ends by this, because it has nothing with the child.
    /// </summary>
    public Task Over => _over.Task;

    /// <summary>Whether it is a <c>browserai_destroy</c> that ends this session.</summary>
    public bool IsBeingDestroyed => _cutShortToken.IsCancellationRequested;

    /// <summary>
    /// Marks the session closed, and answers whether this call is what closed it.
    /// </summary>
    private bool ClosesNow(SessionClosure closure)
    {
        if (Interlocked.CompareExchange(ref _closed, closure, null) is not null)
        {
            return false;
        }

        _ = _over.TrySetResult();
        return true;
    }

    /// <summary>
    /// Whether a clean close has been sent that is neither answered nor out of its cap.
    /// </summary>
    public bool CloseIsInFlight
    {
        get
        {
            lock (_closing)
            {
                return _closesInFlight.Exists(close => !close.IsCompleted);
            }
        }
    }

    /// <summary>What a browser call is answered once this session is closed, also while its browser is still closing.</summary>
    /// <param name="tool">The tool that was not forwarded.</param>
    /// <param name="asking">The connection the refusal answers.</param>
    public string RefusalOfAClosedSession(string tool, CallerConnection asking)
    {
        // Asked before the close is read, which says how it ended by the time this is no longer so.
        var isClosing = CloseIsInFlight && HasHadABrowser && !Volatile.Read(ref _knowsHowItEnded);

        return SessionErrors.SessionWasClosed(tool, Location.FullPath, Closed!, asking, isClosing);
    }

    /// <summary>
    /// Waits until every clean close in flight has finished, so that nothing cuts one short.
    /// Returns at once when there is none.
    /// </summary>
    /// <remarks>
    /// Everything that ends the child calls this first, except a destroy, which deletes the profile
    /// the close would save. Every close bounds itself, so this waits at most the cap and the end
    /// of a child.
    /// </remarks>
    public async Task WaitForTheCloseInFlightAsync()
    {
        Task[] closes;

        lock (_closing)
        {
            closes = [.. _closesInFlight];
        }

        if (closes.Length is 0)
        {
            return;
        }

        try
        {
            await Task.WhenAll(closes).WaitAsync(_cutShortToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_cutShortToken.IsCancellationRequested)
        {
            // The destroy ends the child itself.
        }
    }

    /// <summary>
    /// Lets a destroy end whatever clean close is in flight without waiting for it.
    /// </summary>
    /// <remarks>
    /// The one exception to waiting for a close: a destroy deletes the profile that the close would
    /// save.
    /// </remarks>
    public void CutTheCloseShort()
    {
        if (CloseIsInFlight && !_cutShortToken.IsCancellationRequested)
        {
            IdleLog.CloseCutShortByDestroy(Logger, Location.FullPath);
        }

        try
        {
            _cutShort.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The teardown has finished, and every close with it.
        }
    }

    /// <summary>
    /// Marks the session closed and its clean close as in flight, and answers <c>null</c> when
    /// something else has closed it. The caller completes what it returns once the close is over,
    /// on every path.
    /// </summary>
    /// <remarks>
    /// Both in one step, because the close's reason is written to disk before its request goes out.
    /// Whoever reads <see cref="Closed"/> in between and sees no close in flight ends the child
    /// before the browser was asked to save.
    /// </remarks>
    private TaskCompletionSource? BeginACleanClose(SessionClosure closure)
    {
        var close = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_closing)
        {
            if (!ClosesNow(closure))
            {
                return null;
            }

            _ = _closesInFlight.RemoveAll(finished => finished.IsCompleted);
            _closesInFlight.Add(close.Task);
        }

        return close;
    }

    /// <summary>
    /// <c>browserai_close</c>: marks the session closed by the agent, records why, asks the browser
    /// to close itself, and ends the child once the browser has answered or the cap has run out.
    /// </summary>
    /// <remarks>
    /// The order matters: with the session closed first, a browser that never answers still leaves
    /// a session that a resume recovers. With no browser up no close is sent, because
    /// <c>browser_close</c> would start a browser in order to close it.
    /// </remarks>
    /// <param name="by">The connection the close arrived on, which the reason names.</param>
    /// <param name="why">What the call gave as its reason.</param>
    /// <param name="cancellationToken">Ends the caller's wait and never the close.</param>
    /// <param name="cause">
    /// The reason to record: <see cref="SessionCloseCause.Caller"/>, or
    /// <see cref="SessionCloseCause.SettingsChanged"/> for a resume that opens the browser again
    /// with other settings.
    /// </param>
    public async Task<AgentClose> CloseForTheAgentAsync(CallerConnection by, string why, CancellationToken cancellationToken, SessionCloseCause cause = SessionCloseCause.Caller)
    {
        ArgumentNullException.ThrowIfNull(by);

        // First, or the resume's tab list could go out after the close and start the browser again.
        if (!BrowserStartSettled.IsCompleted)
        {
            ProxyLog.WaitsForTheBrowserStart(Logger, cause is SessionCloseCause.SettingsChanged ? SessionToolSurface.Resume : SessionToolSurface.Close, Location.FullPath);
        }

        await BrowserStartSettled.WaitAsync(cancellationToken).ConfigureAwait(false);

        var closure = new SessionClosure(cause, _clock.GetUtcNow(), Idle?.Period)
        {
            ClosedBy = by,

            // The client and its folder and not a pid, because a model reads this back.
            By = by.Conversation(),
            Why = why,
        };

        if (BeginACleanClose(closure) is not { } finished)
        {
            return AgentClose.AlreadyClosed;
        }

        Task<ChildAnswer>? asked = null;

        try
        {
            var hadABrowser = HasHadABrowser;

            // No row here: the call has a row of its own.
            await RecordAsync(closure with { Unconfirmed = hadABrowser }, writeRow: false).ConfigureAwait(false);

            if (!hadABrowser)
            {
                await EndTheChildAndLetTheBrowsersGoAsync().ConfigureAwait(false);
                return AgentClose.NothingWasOpen;
            }

            asked = SendTheCloseAsync(CancellationToken.None);
        }
        finally
        {
            // From here on the wait below marks it over.
            if (asked is null)
            {
                _ = finished.TrySetResult();
            }
        }

        // Observed, because this task faults when the child is ended before it answers.
        _ = asked.ContinueWith(
            static task => _ = task.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        // The answer is how the wait ended, not how the close stands when this reads it. A resume
        // behind the same close can end the child the moment the cap runs out, and that would read
        // as a browser server that ended on its own.
        var letGo = LetTheAgentsCloseGoAtTheCapAsync(asked, closure, finished);

        AgentClose ended;

        try
        {
            ended = await letGo.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The close goes on without its caller, and the child is ended once it is over.
            IdleLog.CallerLeftItsClose(Logger, Location.FullPath, SessionTimes.BrowserCloseCap);
            _ = EndTheChildOnceTheCloseIsOverAsync();
            throw;
        }

        await EndTheChildAndLetTheBrowsersGoAsync().ConfigureAwait(false);

        return ended;
    }

    /// <summary>
    /// Marks the agent's close as over once it is answered or the cap has run out, and says which.
    /// </summary>
    /// <remarks>
    /// It ends nothing itself. A dead child comes back from <see cref="ChildConnection.AskAsync"/>
    /// as an answer with a transport failure and never as an exception.
    /// </remarks>
    private async Task<AgentClose> LetTheAgentsCloseGoAtTheCapAsync(Task<ChildAnswer> close, SessionClosure closure, TaskCompletionSource finished)
    {
        try
        {
            var answer = await close.WaitAsync(SessionTimes.BrowserCloseCap, _clock).ConfigureAwait(false);

            var confirmed = Confirms(answer);

            await RecordHowItEndedAsync(closure, confirmed).ConfigureAwait(false);

            return confirmed ? AgentClose.Closed
                : answer.TransportFailure is null ? AgentClose.Failed
                : AgentClose.ServerEnded;
        }
        catch (TimeoutException)
        {
            IdleLog.CallersCloseUnanswered(Logger, Location.FullPath, SessionTimes.BrowserCloseCap, TheCaptureThatIsLost);
            await RecordHowItEndedAsync(closure, confirmed: false).ConfigureAwait(false);

            return AgentClose.CapRanOut;
        }
#pragma warning disable CA1031 // // The answer says that the close failed; this only marks it over.
        catch (Exception)
#pragma warning restore CA1031
        {
            return AgentClose.ServerEnded;
        }
        finally
        {
            _ = finished.TrySetResult();
        }
    }

    /// <summary>
    /// At a shutdown: marks the session closed, records why, and lets the browser save and close
    /// itself, for at most <see cref="SessionTimes.BrowserCloseCap"/>. Does nothing for a session
    /// that is closed or closing.
    /// </summary>
    /// <param name="cause">
    /// Why this process is shutting down, as <see cref="SessionManager.ShuttingDownBecause"/> was
    /// told.
    /// </param>
    public async Task CloseTheBrowserForShutdownAsync(SessionCloseCause cause = SessionCloseCause.ServerShutDown)
    {
        var closure = new SessionClosure(cause, _clock.GetUtcNow(), Idle?.Period)
        {
            By = AttachedTo?.Conversation(),
        };

        if (BeginACleanClose(closure) is not { } finished)
        {
            return;
        }

        try
        {
            // Recorded first, and also without a browser, so that whoever opens the session next
            // can say why it was closed.
            if (!HasHadABrowser)
            {
                await RecordAsync(closure, writeRow: true).ConfigureAwait(false);
                return;
            }

            await RecordAsync(closure with { Unconfirmed = true }, writeRow: false).ConfigureAwait(false);

            var row = await AppendRowAsync(CloseReasons.Of(closure, asking: null)).ConfigureAwait(false);
            var confirmed = await AskTheBrowserToCloseAsync(IdleLog.ShutdownCloseUnanswered).ConfigureAwait(false);

            await RecordHowItEndedAsync(closure, confirmed).ConfigureAwait(false);
            await SettleAsync(row, confirmed).ConfigureAwait(false);
        }
        finally
        {
            _ = finished.TrySetResult();
        }
    }

    /// <summary>
    /// Sets what runs once the idle timer has fired, whatever it found: the release of a session
    /// whose client went. Set once.
    /// </summary>
    public void WhenIdleFires(Func<LiveSession, Task> afterIdle) => Volatile.Write(ref _afterIdle, afterIdle);

    /// <summary>
    /// The idle timer's close, and then the release of a session whose client went.
    /// </summary>
    /// <remarks>
    /// The release is started and not awaited: it tears this session down, and that teardown waits
    /// for the very close this runs in.
    /// </remarks>
    private async Task<BrowserCloseResult?> FireIdleAsync()
    {
        try
        {
            return await CloseForIdleAsync().ConfigureAwait(false);
        }
        finally
        {
            if (Volatile.Read(ref _afterIdle) is { } after)
            {
                _ = Task.Run(() => after(this), CancellationToken.None);
            }
        }
    }

    /// <summary>
    /// The idle close: ends the whole browser server when a browser is up, and does nothing when
    /// none is.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The browser is asked to close itself first, so that it saves everything. That wait has a
    /// cap, because a browser stopped at an armed debugger pause never answers; its child still
    /// ends when its stdin closes.
    /// </para>
    /// <para>
    /// A record that cannot be written does not stop this close: nobody could be refused, and the
    /// browser would stay up to protect a log line.
    /// </para>
    /// </remarks>
    private async Task<BrowserCloseResult?> CloseForIdleAsync()
    {
        if (Volatile.Read(ref _disposed) is not 0 || Closed is not null || CloseIsInFlight || !BrowserIsOpen)
        {
            return null;
        }

        var before = ProcessesInTheJob();

        var idle = new SessionClosure(SessionCloseCause.Idle, _clock.GetUtcNow(), Idle?.Period)
        {
            Detail = Settings.Headed ? CloseReasons.NobodyUsedTheWindow : null,
        };

        if (BeginACleanClose(idle) is not { } finished)
        {
            // The agent's own close got there first.
            return null;
        }

        try
        {
            await RecordAsync(idle with { Unconfirmed = true }, writeRow: false).ConfigureAwait(false);

            // Before the close, so that a teardown that hangs shows as a call without an answer.
            var row = await AppendRowAsync(IdleCloseWhy).ConfigureAwait(false);
            var confirmed = await AskTheBrowserToCloseAsync(IdleLog.IdleCloseUnanswered).ConfigureAwait(false);

            await RecordHowItEndedAsync(idle, confirmed).ConfigureAwait(false);
            await EndTheChildAndLetTheBrowsersGoAsync().ConfigureAwait(false);

            await SettleAsync(row, confirmed).ConfigureAwait(false);

            return new BrowserCloseResult(before, ProcessesInTheJob());
        }
        finally
        {
            // Only now, with the child ended, so that a resume waiting on this opens a folder
            // nothing writes into any more.
            _ = finished.TrySetResult();
        }
    }

    /// <summary>
    /// BrowserAI's own close of the browser, by the idle countdown or at a shutdown: waits until the
    /// browser answers, the cap runs out or a destroy cuts it short. The child is ended next either
    /// way.
    /// </summary>
    /// <remarks>
    /// The agent's close does not wait here: its caller can leave while the close goes on, and its
    /// answer tells a cap that ran out from a server that ended.
    /// </remarks>
    /// <param name="logUnanswered">Writes the log line for a cap that ran out, which names what asked.</param>
    /// <returns>Whether the browser said that it closed.</returns>
    private async Task<bool> AskTheBrowserToCloseAsync(Action<ILogger, string, TimeSpan, string> logUnanswered)
    {
        using var cap = new CancellationTokenSource(SessionTimes.BrowserCloseCap, _clock);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cap.Token, _cutShortToken);

        try
        {
            return Confirms(await SendTheCloseAsync(either.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (_cutShortToken.IsCancellationRequested)
        {
            return false;
        }
        catch (OperationCanceledException)
        {
            logUnanswered(Logger, Location.FullPath, SessionTimes.BrowserCloseCap, TheCaptureThatIsLost);
            return false;
        }
    }

    /// <summary>
    /// How many processes the child's job holds, for the log, or zero once the job cannot be read.
    /// </summary>
    private int ProcessesInTheJob()
    {
        try
        {
            return Child.JobProcessIds().Count;
        }
        catch (Exception failure) when (failure is System.ComponentModel.Win32Exception or ObjectDisposedException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Writes the row of a close of BrowserAI's own, before the browser is asked. A record that takes none
    /// does not stop the close.
    /// </summary>
    private async Task<long?> AppendRowAsync(string why)
    {
        try
        {
            return await Lock.AppendAsync(CloseReasons.LogRowTool, why).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is SqliteException or ObjectDisposedException)
        {
            SessionLog.IdleCloseNotRecorded(Lock.Logger, Lock.Location.FullPath, failure);
            return null;
        }
    }

    /// <summary>Settles that row, when one was written.</summary>
    private Task SettleAsync(long? row, bool confirmed) =>
        row is not { } id ? Task.CompletedTask
            : confirmed ? Lock.SettleAsync(id, SessionStore.Successful, failure: null)
            : Lock.SettleAsync(id, SessionStore.Failed, Encoding.UTF8.GetBytes(CloseReasons.NotConfirmed));

    /// <summary>
    /// Sends the browser server its <c>browser_close</c>, and answers for a server or a browser that
    /// has gone.
    /// </summary>
    /// <remarks>
    /// A request that is sent after the server's end is never answered, so each close would wait for
    /// its whole cap. A server whose browser has gone starts another one in order to close it.
    /// </remarks>
    private Task<ChildAnswer> SendTheCloseAsync(CancellationToken cancellationToken) =>
        Child.ChildHasGone || !BrowserIsOpen
            ? Task.FromResult(new ChildAnswer { TransportFailure = new IOException("The browser or its browser server had ended before it was asked to close.") })
            : Child.AskAsync(
                RequestMethods.ToolsCall,
                new JsonObject
                {
                    ["name"] = BrowserCloseTool,
                    ["arguments"] = new JsonObject(),
                },
                cancellationToken);

    /// <summary>Whether a browser server's answer to a close says that the browser closed.</summary>
    /// <remarks>
    /// An answer can be an error and the close have gone well: <c>@playwright/mcp</c> 0.0.88 puts the
    /// errors of a page into the next answer. Then the line of code that closed the browser stands in
    /// it. Without that line the tool failed before it came to the close.
    /// </remarks>
    private bool Confirms(ChildAnswer answer)
    {
        if (answer.TransportFailure is not null)
        {
            return false;
        }

        var said = answer.ProtocolFailure?.Message ?? WireJson.TextOf(answer.Response?.Result);
        var failed = answer.ProtocolFailure is not null || (answer.Response?.Result is JsonObject result && WireJson.Value<bool>(result["isError"]) is true);

        if (!failed || said.Contains(TheClosingLine, StringComparison.Ordinal))
        {
            return true;
        }

        IdleLog.CloseAnsweredWithAnError(Logger, Location.FullPath, said, TheCaptureThatIsLost);
        return false;
    }

    /// <summary>
    /// Whether this session has a browser, or had one that has gone since. Read once for a close,
    /// which with one is recorded as unconfirmed before the browser is asked.
    /// </summary>
    /// <remarks>
    /// A browser can crash at any moment of its close, and BrowserAI can end before the browser has
    /// answered. Then the unconfirmed close is all that the next resume has to say whether something
    /// may be lost. Only a session that never had a browser has nothing to lose.
    /// </remarks>
    private bool HasHadABrowser => BrowserIsOpen || BrowserWasSeenUp;

    /// <summary>
    /// Records what came of the close that the browser was asked for, so that whoever opens the session next
    /// is told to read a stored value back when the browser did not say that it had closed.
    /// </summary>
    /// <remarks>
    /// The record holds the close as unconfirmed already, so only a confirmation is written there: a second
    /// statement, and the newest one holds. Called before the close is marked over: a resume that waits for
    /// it reads <see cref="Closed"/> next. After a destroy cut the close short there is nobody to tell.
    /// </remarks>
    private async Task RecordHowItEndedAsync(SessionClosure closure, bool confirmed)
    {
        if (_cutShortToken.IsCancellationRequested)
        {
            return;
        }

        if (!confirmed)
        {
            _ = Interlocked.CompareExchange(ref _closed, closure with { Unconfirmed = true }, closure);
        }

        Volatile.Write(ref _knowsHowItEnded, true);

        if (confirmed)
        {
            await RecordAsync(closure, writeRow: false).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// What a log line about an unanswered close adds when this run captures the network, or
    /// nothing.
    /// </summary>
    private string TheCaptureThatIsLost =>
        Settings.Run.CaptureNetwork ? $" {SessionAnswers.TheCaptureIsLost}" : string.Empty;

    /// <summary>
    /// Ends the child, and the browser with it, and then gives up the claim on the installed
    /// browsers.
    /// </summary>
    /// <remarks>
    /// In this order, because a reinstall that gets the claim deletes the browser's files. A child
    /// whose end failed keeps the claim until the teardown.
    /// </remarks>
    public async Task EndTheChildAndLetTheBrowsersGoAsync()
    {
        await Child.DisposeAsync().ConfigureAwait(false);

        BrowsersClaim.Dispose();
    }

    /// <summary>
    /// Ends the child once every close in flight is over, for a caller that did not wait.
    /// </summary>
    private async Task EndTheChildOnceTheCloseIsOverAsync()
    {
        try
        {
            await WaitForTheCloseInFlightAsync().ConfigureAwait(false);
            await EndTheChildAndLetTheBrowsersGoAsync().ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is ObjectDisposedException or InvalidOperationException or IOException)
        {
            // A teardown got there first. It waits for the same close and ends the same child.
        }
    }

    /// <summary>
    /// Records that this session was let go with nothing to keep, unless its end is recorded
    /// already.
    /// </summary>
    /// <param name="cause">
    /// <see cref="SessionCloseCause.Released"/>, or why the background ended.
    /// </param>
    /// <param name="by">The client that drove it and went away.</param>
    /// <param name="detail">Why there was nothing to keep, in one clause.</param>
    public Task RecordTheReleaseAsync(SessionCloseCause cause, string? by, string? detail)
    {
        var closure = new SessionClosure(cause, _clock.GetUtcNow(), Idle?.Period) { By = by, Detail = detail };

        return Ended is null && ClosesNow(closure)
            ? RecordAsync(closure, writeRow: true)
            : Task.CompletedTask;
    }

    /// <summary>
    /// Writes a close's reason into the session's record. A record that cannot be written stops
    /// nothing, because the close has happened.
    /// </summary>
    /// <remarks>
    /// <see cref="SessionLock.RecordCloseAsync"/> queues it before this returns, so a caller that
    /// cannot await it still has it written ahead of the release.
    /// </remarks>
    /// <param name="closure">The close.</param>
    /// <param name="writeRow">
    /// Whether to write a log row, for a close that has no call of its own.
    /// </param>
    private async Task RecordAsync(SessionClosure closure, bool writeRow)
    {
        // Nobody can use a closed session's window.
        StopWatchingInput();

        try
        {
            await Lock.RecordCloseAsync(closure.Recorded.Write(), writeRow ? CloseReasons.Of(closure, asking: null) : null).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is SqliteException or ObjectDisposedException)
        {
            SessionLog.CloseNotRecorded(Lock.Logger, Lock.Location.FullPath, closure.Cause.ToString(), failure);
        }
    }
}
