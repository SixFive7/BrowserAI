// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Interop;

/// <summary>
/// The client-liveness half of teardown: an <c>OpenProcess</c> handle on the
/// process that started BrowserAI, signalled the moment it exits.
/// </summary>
/// <remarks>
/// <para>
/// <b>A handle, never a ping.</b> There is no <c>ping</c> to send --
/// <see href="https://modelcontextprotocol.io">MCP</see> removed it at protocol
/// revision <c>2026-07-28</c> -- and a poll would be the wrong shape even if
/// there were one: a kernel object is an <i>event</i>, so this costs one thread
/// pool registration and nothing per second. Holding the handle is also what
/// stops Windows recycling the pid underneath the watch, which is the same
/// guarantee <see cref="BrowserProcesses.ScanFor"/> takes for the sweep.
/// </para>
/// <para>
/// ⚠️ <b>Corrected 2026-08-18 (previously the paragraph above stood alone).</b>
/// The guarantee it claims begins at the instant the handle is opened and says
/// nothing whatever about the interval before it -- which is the interval that
/// matters, because the pid comes from a field the kernel never invalidates. So
/// the handle is necessary and was not sufficient, and
/// <see cref="ForProcess"/> now proves the identity on that handle before it is
/// held. Read its remarks: a watch pointed at a recycled pid is not a missing
/// mechanism, it is an <i>active</i> one aimed at a stranger, and firing it
/// tears down every session on the machine.
/// </para>
/// <para>
/// <b>It is the second of two teardown mechanisms, and neither is a close
/// tool.</b> stdin EOF is the backstop and fires instantly when the parent
/// holding the pipe is <c>TerminateProcess</c>d; this covers the case EOF cannot
/// -- a client that started BrowserAI through a wrapper, so that the pipe outlives
/// the process that owns the conversation. The job object remains the guarantee
/// underneath both: nothing here has to run for a browser to go.
/// </para>
/// <para>
/// <b>It degrades instead of refusing to start.</b> A parent that cannot be
/// opened -- elevated, or already gone -- produces a warning and a null watcher,
/// and BrowserAI serves normally with EOF alone. A BrowserAI that would not start
/// because it could not watch its client would be worse than one that watches
/// nothing.
/// </para>
/// </remarks>
internal sealed partial class ClientLivenessWatcher : IDisposable
{
    private const uint ProcessQueryLimitedInformation = 0x00001000;

    /// <summary>
    /// Required to wait on a process handle, and <b>not</b> implied by
    /// <see cref="ProcessQueryLimitedInformation"/>.
    /// </summary>
    private const uint Synchronize = 0x00100000;

    /// <summary>The wait was satisfied: for a process handle, it has exited.</summary>
    private const uint WaitObject0 = 0x00000000;

    /// <summary>The wait timed out: for a process handle, it is still running.</summary>
    private const uint WaitTimeout = 0x00000102;

    private readonly ManualResetEvent _signal;
    private readonly RegisteredWaitHandle _registration;
    private readonly Action _onExit;
    private readonly ILogger _logger;

    private int _fired;
    private int _disposed;

    private ClientLivenessWatcher(int processId, long createdFileTime, ManualResetEvent signal, Action onExit, ILogger logger)
    {
        ProcessId = processId;
        CreatedFileTime = createdFileTime;
        _signal = signal;
        _onExit = onExit;
        _logger = logger;

        // Registered last, after every field the callback reads is set. An
        // already-dead client makes this fire on this very line, which is the
        // correct outcome and the reason the ordering matters.
        _registration = ThreadPool.RegisterWaitForSingleObject(
            signal,
            static (state, _) => ((ClientLivenessWatcher)state!).Fire(),
            this,
            Timeout.InfiniteTimeSpan,
            executeOnlyOnce: true);
    }

    /// <summary>The client process this watcher holds a handle on.</summary>
    public int ProcessId { get; }

    /// <summary>
    /// Its creation time, read off the handle this watcher holds -- the other
    /// half of the identity, because a pid on its own is not one.
    /// </summary>
    public long CreatedFileTime { get; }

    /// <summary>Whether the watched process has been observed to exit.</summary>
    public bool HasFired => Volatile.Read(ref _fired) is not 0;

    /// <summary>Watches the process that started this one.</summary>
    /// <remarks>
    /// The parent's pid arrives from <c>InheritedFromUniqueProcessId</c> with no
    /// creation time beside it anywhere, so this passes
    /// <see langword="null"/> for the recorded time and
    /// <see cref="ForProcess"/> falls back to the weaker -- and, for this one
    /// question, equally exact -- test that the process did not start after us.
    /// </remarks>
    /// <param name="onExit">What to do when it goes. Runs on a thread-pool thread.</param>
    /// <param name="logger">Where the watcher reports.</param>
    /// <returns>The watcher, or <see langword="null"/> when there is nothing to watch.</returns>
    public static ClientLivenessWatcher? ForParentProcess(Action onExit, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);

        var parent = ProcessLiveness.ParentProcessId();

        if (parent <= 0)
        {
            ClientLivenessLog.NoClientToWatch(logger);
            return null;
        }

        return ForProcess(parent, recordedCreation: null, onExit, logger);
    }

    /// <summary>Watches one named process, after proving it is that process.</summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>The identity check was added 2026-08-18; before it this opened a
    /// bare pid and held whatever answered.</b> The pid comes from
    /// <c>InheritedFromUniqueProcessId</c>, which the kernel writes once at
    /// creation and never invalidates. A client that started BrowserAI through a
    /// wrapper -- the arrangement this whole mechanism exists for -- leaves that
    /// number pointing at an exited process, and Windows reuses pids in seconds.
    /// The watch then fires when an <b>unrelated</b> process exits, and firing it
    /// takes every session's child, its browser and its job down while the log
    /// asserts a cause that is false. The mirror is as bad: if the recycler is
    /// long-lived the watch never fires at all, in precisely the case it was
    /// built for. Found by
    /// [the adversarial review](../../../internals/reviews/2026-08-18-adversarial-processes.md),
    /// finding 1; <c>Interop\AGENTS.md</c> had already stated the rule it broke.
    /// </para>
    /// <para>
    /// <b>The check runs on the handle that will be held, never on a re-opened
    /// one.</b> A second open would put a second recycling window between the
    /// proof and the use, which is the window being closed.
    /// </para>
    /// <para>
    /// ⚠️ <b>And a pid that opens is not a process that is still there -- 2026-09-15.</b>
    /// The identity pairing answers <i>is this the launcher</i> and nothing
    /// else; a corpse keeps answering <c>OpenProcess</c> for as long as any
    /// handle anywhere names it. A watch attached to one fires on the line that
    /// registers it, which is not merely useless: it tells
    /// <c>Program.Main</c> that the client <i>can</i> be watched, so the
    /// no-client fast exit is skipped and BrowserAI sweeps the machine and
    /// starts a node child for nobody. It is refused here, under a record of its
    /// own, and the caller sees the same <see langword="null"/> a pid that will
    /// not open produces.
    /// </para>
    /// </remarks>
    /// <param name="processId">The client's pid.</param>
    /// <param name="recordedCreation">
    /// The creation time recorded beside that pid, when the caller has one.
    /// <see langword="null"/> means there is no record -- the pid came from the
    /// parent field -- and the pairing is then
    /// <see cref="ProcessLiveness.StartedNoLaterThanThisProcess"/>.
    /// </param>
    /// <param name="onExit">What to do when it goes. Runs on a thread-pool thread.</param>
    /// <param name="logger">Where the watcher reports.</param>
    /// <returns>The watcher, or <see langword="null"/> when the process cannot be watched.</returns>
    public static ClientLivenessWatcher? ForProcess(int processId, long? recordedCreation, Action onExit, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(onExit);
        ArgumentNullException.ThrowIfNull(logger);

        if (processId <= 0)
        {
            ClientLivenessLog.NoClientToWatch(logger);
            return null;
        }

        var handle = OpenProcess(Synchronize | ProcessQueryLimitedInformation, bInheritHandle: false, (uint)processId);

        if (handle == nint.Zero)
        {
            ClientLivenessLog.ClientCannotBeWatched(
                logger,
                processId,
                new Win32Exception(Marshal.GetLastPInvokeError()).Message);

            return null;
        }

        // THE PAIRING, on the handle that is about to be held and not on a
        // second open of the same number.
        if (!GetProcessTimes(handle, out var created, out _, out _, out _))
        {
            // Read first, before CloseHandle can replace it with its own.
            var reason = new Win32Exception(Marshal.GetLastPInvokeError()).Message;

            _ = CloseHandle(handle);
            ClientLivenessLog.ClientCannotBeWatched(logger, processId, reason);

            return null;
        }

        if (recordedCreation is { } recorded
            ? created != recorded
            : !ProcessLiveness.StartedNoLaterThanThisProcess(handle, out _))
        {
            _ = CloseHandle(handle);
            ClientLivenessLog.ClientPidIsNotTheClient(logger, processId);
            return null;
        }

        // ⚠️ AND A PID THAT OPENS IS NOT A PROCESS THAT IS STILL THERE -- added
        // 2026-09-15. Windows keeps the process object for as long as ANY handle
        // anywhere names it, so a launcher that has exited goes on answering
        // OpenProcess while somebody holds one; for a launcher that ran in a
        // console, the console host is such a holder. The identity pairing above
        // says this IS the launcher and says nothing about whether it is alive.
        //
        // Read as a client, a corpse is worse than a pid that cannot be opened
        // at all, because it is worse in the direction of doing MORE: the watch
        // attaches to an already-signalled handle, `Program.Main`'s "can I be
        // watched" question answers YES, the no-client fast exit is skipped, and
        // BrowserAI goes on to sweep the machine, take the live marker and start
        // a node child for a conversation nobody is having. Measured 2026-09-15:
        // one full run in four met this and served nobody for ten minutes.
        //
        // So it takes the SAME path as a pid that will not open -- no watcher,
        // and Program.Main's console test decides -- and says which of the two
        // it saw, because the two are different things that happen to end the
        // same way.
        var alive = WaitForSingleObject(handle, 0);

        if (alive is WaitObject0)
        {
            _ = CloseHandle(handle);
            ClientLivenessLog.ClientHasAlreadyExited(logger, processId);
            return null;
        }

        if (alive is not WaitTimeout)
        {
            // A FAILED WAIT IS NEVER INTERPRETED -- the rule ProcessLiveness
            // states. It is not read as alive and not read as gone: it is an
            // identity that could not be established, which is the same answer
            // as a handle whose times could not be read, and it goes out under
            // the same record with what Windows said. Read before CloseHandle
            // can replace it with its own.
            //
            // WARNING: THE RAW WAIT VALUE GOES IN THE RECORD TOO -- 2026-09-16.
            // WaitForSingleObject answers one of four things and only one of
            // them sets a last error: WAIT_FAILED (0xFFFFFFFF). WAIT_ABANDONED
            // (0x00000080) reaches this branch carrying whatever error was in
            // the thread from some earlier call, so the message alone can be an
            // unrelated sentence -- or "The operation completed successfully",
            // which reads as a bug in the logging and not as a state. The
            // number is what distinguishes them and it costs one field.
            var unknown = new Win32Exception(Marshal.GetLastPInvokeError()).Message;

            _ = CloseHandle(handle);
            ClientLivenessLog.ClientWaitCannotBeInterpreted(logger, processId, alive, unknown);

            return null;
        }

        ManualResetEvent? signal = null;

        try
        {
            // The same handle swap LaunchedProcess uses, and for the same
            // reason: RegisterWaitForSingleObject needs a WaitHandle and a
            // process handle is a perfectly good waitable object. ownsHandle
            // is true here -- disposing this watcher is what closes it, which
            // is also what releases the pid.
            signal = new ManualResetEvent(initialState: false);
            var placeholder = signal.SafeWaitHandle;
            signal.SafeWaitHandle = new SafeWaitHandle(handle, ownsHandle: true);
            placeholder.Dispose();

            var watcher = new ClientLivenessWatcher(processId, created, signal, onExit, logger);
            ClientLivenessLog.WatchingClient(logger, processId);

            return watcher;
        }
        catch
        {
            signal?.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        // Before the event is disposed, which is what closes the process handle
        // underneath it.
        _ = _registration.Unregister(null);
        _signal.Dispose();
    }

    private void Fire()
    {
        if (Interlocked.Exchange(ref _fired, 1) is not 0)
        {
            return;
        }

        ClientLivenessLog.ClientExited(_logger, ProcessId);

        try
        {
            _onExit();
        }
#pragma warning disable CA1031 // This runs on a thread-pool callback; an exception escaping it would take the process down instead of shutting it down.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            ClientLivenessLog.TeardownFailed(_logger, ProcessId, failure);
        }
    }

    // System32 only, on every P/Invoke in this repository (CA5392). The raw
    // nint instead of SafeProcessHandle is deliberate: ownership moves to the
    // SafeWaitHandle above, and two wrappers over one handle is a double close.
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        uint dwProcessId);

    // Declared here and not reached through ProcessLiveness so that the
    // pairing is visible in the same twenty lines as the OpenProcess it pairs
    // with -- which is what ProcessLivenessTests.EveryProcessHandleOpenedInThe
    // ProductIsPairedWithACreationTimeRead reads for.
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(
        nint hProcess,
        out long lpCreationTime,
        out long lpExitTime,
        out long lpKernelTime,
        out long lpUserTime);

    // The liveness half of the same handle. SYNCHRONIZE is asked for at the
    // OpenProcess above precisely so this can be asked; without it this returns
    // WAIT_FAILED, which is the one answer that is never interpreted.
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint WaitForSingleObject(nint hHandle, uint dwMilliseconds);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint hObject);
}

/// <summary>Source-generated log messages for the client-liveness watcher.</summary>
/// <remarks>Event ids start at 70, after <see cref="Sessions.IdleLog"/>'s 60s.</remarks>
internal static partial class ClientLivenessLog
{
    /// <summary>A handle is held on the client, and the watch is live.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="processId">The client's pid.</param>
    [LoggerMessage(
        EventId = 70,
        Level = LogLevel.Information,
        Message = "Watching the MCP client, pid {ProcessId}, through an open process handle. It is signalled when the client exits; nothing polls and nothing is pinged.")]
    public static partial void WatchingClient(ILogger logger, int processId);

    /// <summary>There is no parent process to watch.</summary>
    /// <param name="logger">Where it goes.</param>
    [LoggerMessage(
        EventId = 71,
        Level = LogLevel.Warning,
        Message = "BrowserAI could not identify the process that started it, so there is no client-liveness watch. Teardown falls back to stdin EOF alone, which is the ordinary path anyway.")]
    public static partial void NoClientToWatch(ILogger logger);

    /// <summary>The client exists and cannot be opened.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="processId">The client's pid.</param>
    /// <param name="reason">What Windows said.</param>
    [LoggerMessage(
        EventId = 72,
        Level = LogLevel.Warning,
        Message = "A handle could not be opened on the MCP client, pid {ProcessId} ({Reason}), so there is no client-liveness watch. Teardown falls back to stdin EOF alone.")]
    public static partial void ClientCannotBeWatched(ILogger logger, int processId, string reason);

    /// <summary>
    /// A wait on the client's handle answered something that is neither
    /// <c>WAIT_OBJECT_0</c> nor <c>WAIT_TIMEOUT</c>.
    /// </summary>
    /// <remarks>
    /// <b>The raw value is here because the message on its own can be
    /// meaningless.</b> Only <c>WAIT_FAILED</c> (0xFFFFFFFF) sets a last error;
    /// <c>WAIT_ABANDONED</c> (0x00000080) reaches this record carrying whatever
    /// error happened to be left in the thread, which can read as <i>The
    /// operation completed successfully</i> -- a sentence that looks like a
    /// defect in the logging and not a state of the client. The number is
    /// what tells them apart, and it costs one field. <i>Added 2026-09-16.</i>
    /// </remarks>
    /// <param name="logger">Where it goes.</param>
    /// <param name="processId">The client's pid.</param>
    /// <param name="wait">What <c>WaitForSingleObject</c> answered.</param>
    /// <param name="reason">The last error's message, which may belong to something else.</param>
    // ⚠️ 77, NOT 76, AND 76 IS WHY THIS COMMENT EXISTS. Corrected
    // 2026-09-22: this event was declared with EventId 76, which
    // `ClientHasAlreadyExited` below already held, so two different events in
    // one class shared one key. Read out of `git log -S` and not
    // remembered: `ClientHasAlreadyExited` took 76 in `ec6d858` on 2026-09-15,
    // and this event took the same 76 in `bf27512` on 2026-09-16, one day
    // later. THE LATER ONE MOVES, so 76 keeps the meaning it had first.
    //
    // ⚠️ BOTH ARE IN v1.0.0, so a log from a shipped binary carries 76 for TWO
    // events and NOTHING can tell them apart but the message text. That is not
    // repairable from here and is recorded, not closed. From this
    // version on, 76 is `ClientHasAlreadyExited` and 77 is this.
    //
    // ⚠️ THAT LAST SENTENCE IS NO LONGER TRUE, AND NEITHER IS "THE LATER ONE
    // MOVES" ABOVE IT. Corrected 2026-09-22 by addition *(previously "THE LATER
    // ONE MOVES, so 76 keeps the meaning it had first" and "From this version
    // on, 76 is `ClientHasAlreadyExited` and 77 is this")*. **Q226 c, the
    // maintainer's answer: 76 is RETIRED and nothing holds it.**
    // `ClientHasAlreadyExited` went on to 78. The sentence about v1.0.0 carrying
    // 76 for two events STANDS -- that is the fact retiring the id is a response
    // to. See the foot of this class for the retirement and the reason.
    //
    // It was found by `ProxyLogTests.EveryLogEventIdIsUniqueInItsClassAndNoRetiredIdIsInUse`
    // on the first run it ever had -- a test written for a DIFFERENT collision,
    // `ProxyLog`'s reuse of 16, which was found by reading. Two instances of one
    // defect class in one tree is the argument for the scan over the argument
    // that the first one was a one-off.
    [LoggerMessage(
        EventId = 77,
        Level = LogLevel.Warning,
        Message = "The MCP client's state, pid {ProcessId}, could not be read: WaitForSingleObject answered 0x{Wait:X8} and the thread's last error said '{Reason}'. It is read as neither alive nor gone, so there is no client-liveness watch and teardown falls back to stdin EOF alone.")]
    public static partial void ClientWaitCannotBeInterpreted(ILogger logger, int processId, uint wait, string reason);

    /// <summary>The client exited and teardown was asked for.</summary>
    /// <remarks>
    /// ⚠️ <b>Corrected 2026-10-09</b> (previously "so BrowserAI is closing its own
    /// protocol channel -- which ends the conversation exactly as stdin EOF would,
    /// without waiting for it. Every session's child, its browser and its job go down
    /// with this process."). The one process that watches its client is the relay
    /// since S a, and a relay holds no session: what it drove is the background's,
    /// which keeps a session whose browser is up when its relay goes. The record
    /// said the opposite of what happens next.
    /// </remarks>
    /// <param name="logger">Where it goes.</param>
    /// <param name="processId">The client's pid.</param>
    [LoggerMessage(
        EventId = 73,
        Level = LogLevel.Information,
        Message = "The MCP client, pid {ProcessId}, has exited, so this relay ends without waiting for the end of its input. It holds no session: each one it drove is the background's, which keeps it while its browser is up.")]
    public static partial void ClientExited(ILogger logger, int processId);

    /// <summary>Asking for teardown threw.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="processId">The client's pid.</param>
    /// <param name="failure">Why.</param>
    [LoggerMessage(
        EventId = 74,
        Level = LogLevel.Error,
        Message = "The MCP client, pid {ProcessId}, exited and asking BrowserAI to stop threw. stdin EOF and the job object are what remain.")]
    public static partial void TeardownFailed(ILogger logger, int processId, Exception failure);

    /// <summary>The pid opens and the process behind it has already exited.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="processId">The client's pid.</param>
    // ⚠️ 78, NOT 76, AND 76 IS RETIRED. Corrected 2026-09-22 under
    // Q226 c, the maintainer's choice *(previously `EventId = 76`, which this
    // event held from `ec6d858` on 2026-09-15 and shared with
    // `ClientWaitCannotBeInterpreted` from 2026-09-16 until both left it)*.
    // BOTH events moved, not one, so no release after v1.0.0 emits 76
    // at all and the ambiguity ends where it started. The retirement, the
    // history and the reason are at the foot of this class.
    [LoggerMessage(
        EventId = 78,
        Level = LogLevel.Warning,
        Message = "The process that started BrowserAI, pid {ProcessId}, could be opened and has already exited, so there is no client-liveness watch. A dead pid goes on answering OpenProcess for as long as anything anywhere still holds a handle to it -- the console host does, for a launcher that ran in a console -- so this is the same 'nobody to watch' as a pid that cannot be opened at all, arriving by the other route. Teardown falls back to stdin EOF alone.")]
    public static partial void ClientHasAlreadyExited(ILogger logger, int processId);

    /// <summary>The pid opened is not the process it was supposed to be.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="processId">The pid that answered.</param>
    [LoggerMessage(
        EventId = 75,
        Level = LogLevel.Warning,
        Message = "Pid {ProcessId} was opened as the MCP client and is a different process from the one that number named -- it started after this one, so it cannot be the process that launched BrowserAI. Windows had reused the number. Nothing is watched: teardown falls back to stdin EOF alone, which is correct, where firing this watch on a stranger's exit would have taken every session's browser down.")]
    public static partial void ClientPidIsNotTheClient(ILogger logger, int processId);

    // ⚠️ EVENT ID 76 IS RETIRED AND IS NOT TO BE REUSED, 2026-09-22. It is the
    // only id in this repository that TWO events held AT THE SAME TIME, and
    // both of them shipped.
    //
    // The history, read out of `git log -S` and not remembered:
    // `ClientHasAlreadyExited` took 76 in `ec6d858` on 2026-09-15, and
    // `ClientWaitCannotBeInterpreted` took the SAME 76 in `bf27512` on
    // 2026-09-16, one day later. Nothing caught it, because until 2026-09-22
    // nothing asserted that an id was used once. `ProxyLogTests` did, on the
    // first run it ever had, against a tree nobody had changed for it.
    //
    // ⚠️ SO A LOG FROM ANY v1.0.0 BINARY CARRIES 76 FOR TWO DIFFERENT EVENTS
    // and nothing but the message text tells them apart. That is not repairable
    // from here and is recorded, not closed.
    //
    // ⚠️ BOTH EVENTS LEFT THE ID AND THE ID IS RETIRED, WHICH IS Q226 c AND THE
    // MAINTAINER'S CHOICE. `ClientWaitCannotBeInterpreted` moved to 77 first,
    // and `ClientHasAlreadyExited` then moved to 78 instead of keeping 76.
    // *Corrected 2026-09-22 by addition (previously the comment above
    // `ClientWaitCannotBeInterpreted` said "THE LATER ONE MOVES, so 76 keeps
    // the meaning it had first" and `ClientHasAlreadyExited` stayed at 76).*
    // Keeping 76 for its first meaning would have left a query written against
    // a v1.0.0 log silently answerable by a v1.1.0 one, in the one direction a
    // reader cannot detect; retiring the id makes the ambiguity end at v1.0.0
    // instead of continuing into every release after it. It costs one id.
    //
    // ⚠️ THE LINE BELOW IS READ BY `ProxyLogTests`, per class since 2026-09-22.
    // It is the machine-readable half of the prose above, beside it and not
    // in place of it. Taking an id off it is how a deliberate reuse would be
    // recorded, and the prose above is where the reason would go.
    //
    // RETIRED-EVENT-IDS: 76
}
