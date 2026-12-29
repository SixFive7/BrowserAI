// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Interop;

/// <summary>Watches the process that started BrowserAI, and acts the moment it exits.</summary>
/// <remarks>
/// <para>
/// This covers what the end of stdin does not: a client that started BrowserAI through a wrapper, so that the
/// pipe outlives the client. It waits on an open process handle, which costs nothing per second and keeps
/// Windows from giving the pid to another process.
/// </para>
/// <para>
/// A client that cannot be opened, because it is elevated or already gone, gives a warning and no watcher.
/// BrowserAI then serves with the end of stdin alone; that is better than not starting.
/// </para>
/// </remarks>
internal sealed partial class ClientLivenessWatcher : IDisposable
{
    private const uint ProcessQueryLimitedInformation = 0x00001000;

    /// <summary>Needed to wait on a process handle. <see cref="ProcessQueryLimitedInformation"/> does not include it.</summary>
    private const uint Synchronize = 0x00100000;

    /// <summary>The process has exited.</summary>
    private const uint WaitObject0 = 0x00000000;

    /// <summary>The process is still running.</summary>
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

        // Registered last, after every field the callback reads is set: a client that is already dead fires it
        // on this very line.
        _registration = ThreadPool.RegisterWaitForSingleObject(
            signal,
            static (state, _) => ((ClientLivenessWatcher)state!).Fire(),
            this,
            Timeout.InfiniteTimeSpan,
            executeOnlyOnce: true);
    }

    /// <summary>The client's pid.</summary>
    public int ProcessId { get; }

    /// <summary>The client's creation time, read off the held handle. A pid without it identifies nothing.</summary>
    public long CreatedFileTime { get; }

    /// <summary>Whether the client has been seen to exit.</summary>
    public bool HasFired => Volatile.Read(ref _fired) is not 0;

    /// <summary>Watches the process that started this one, or returns <see langword="null"/> when there is nothing to watch.</summary>
    /// <param name="onExit">What to do when it goes. Runs on a thread-pool thread.</param>
    /// <param name="logger">Where the watcher reports.</param>
    /// <returns>The watcher, or <see langword="null"/>.</returns>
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

    /// <summary>Watches one process, after proving that it is the process the pid was meant for and that it still runs.</summary>
    /// <remarks>
    /// The parent's pid stays recorded after the parent has exited, and Windows reuses pids in seconds, so an
    /// unchecked watch would fire when a stranger exits, or never. The check runs on the handle that is then
    /// held: a second open would bring the same risk back.
    /// </remarks>
    /// <param name="processId">The client's pid.</param>
    /// <param name="recordedCreation">
    /// The creation time recorded beside that pid. <see langword="null"/> when there is no record, because the pid
    /// came from the parent field; the process then has to have started no later than this one.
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

        // A pid that opens can belong to a process that has exited: Windows keeps the process object while any
        // handle names it, and the console host holds one for a launcher that ran in a console. A watch on it
        // would tell the caller that there is a client to serve.
        var alive = WaitForSingleObject(handle, 0);

        if (alive is WaitObject0)
        {
            _ = CloseHandle(handle);
            ClientLivenessLog.ClientHasAlreadyExited(logger, processId);
            return null;
        }

        if (alive is not WaitTimeout)
        {
            // A failed wait says neither alive nor gone. The raw answer is logged too, because only WAIT_FAILED sets
            // a last error; with WAIT_ABANDONED the message belongs to an earlier call.
            var unknown = new Win32Exception(Marshal.GetLastPInvokeError()).Message;

            _ = CloseHandle(handle);
            ClientLivenessLog.ClientWaitCannotBeInterpreted(logger, processId, alive, unknown);

            return null;
        }

        ManualResetEvent? signal = null;

        try
        {
            // RegisterWaitForSingleObject needs a WaitHandle, so the event's own handle is swapped for the process's.
            // Disposing the watcher closes it.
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

        // Before the event is disposed, which closes the process handle under it.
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

    // A raw nint and no SafeProcessHandle: the SafeWaitHandle above takes ownership, and two owners would
    // close the handle twice.
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        uint dwProcessId);

    // Declared here and not in ProcessLiveness, because ProcessLivenessTests reads the source for a
    // creation time check close to every OpenProcess.
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(
        nint hProcess,
        out long lpCreationTime,
        out long lpExitTime,
        out long lpKernelTime,
        out long lpUserTime);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint WaitForSingleObject(nint hHandle, uint dwMilliseconds);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint hObject);
}

/// <summary>Log messages for the client watch.</summary>
internal static partial class ClientLivenessLog
{
    [LoggerMessage(
        EventId = 70,
        Level = LogLevel.Information,
        Message = "Watching the MCP client, pid {ProcessId}, through an open process handle. It is signalled when the client exits; nothing polls and nothing is pinged.")]
    public static partial void WatchingClient(ILogger logger, int processId);

    [LoggerMessage(
        EventId = 71,
        Level = LogLevel.Warning,
        Message = "BrowserAI could not identify the process that started it, so there is no client-liveness watch. Teardown falls back to stdin EOF alone, which is the ordinary path anyway.")]
    public static partial void NoClientToWatch(ILogger logger);

    [LoggerMessage(
        EventId = 72,
        Level = LogLevel.Warning,
        Message = "A handle could not be opened on the MCP client, pid {ProcessId} ({Reason}), so there is no client-liveness watch. Teardown falls back to stdin EOF alone.")]
    public static partial void ClientCannotBeWatched(ILogger logger, int processId, string reason);

    /// <summary>A wait on the client's handle answered neither "exited" nor "running".</summary>
    [LoggerMessage(
        EventId = 77,
        Level = LogLevel.Warning,
        Message = "The MCP client's state, pid {ProcessId}, could not be read: WaitForSingleObject answered 0x{Wait:X8} and the thread's last error said '{Reason}'. It is read as neither alive nor gone, so there is no client-liveness watch and teardown falls back to stdin EOF alone.")]
    public static partial void ClientWaitCannotBeInterpreted(ILogger logger, int processId, uint wait, string reason);

    [LoggerMessage(
        EventId = 73,
        Level = LogLevel.Information,
        Message = "The MCP client, pid {ProcessId}, has exited, so this relay ends without waiting for the end of its input. It holds no session: each one it drove is the background's, which keeps it while its browser is up.")]
    public static partial void ClientExited(ILogger logger, int processId);

    [LoggerMessage(
        EventId = 74,
        Level = LogLevel.Error,
        Message = "The MCP client, pid {ProcessId}, exited and asking this relay to stop threw. The end of its input still ends it.")]
    public static partial void TeardownFailed(ILogger logger, int processId, Exception failure);

    [LoggerMessage(
        EventId = 78,
        Level = LogLevel.Warning,
        Message = "The process that started BrowserAI, pid {ProcessId}, could be opened and has already exited, so there is no client-liveness watch. A dead pid goes on answering OpenProcess for as long as anything anywhere still holds a handle to it -- the console host does, for a launcher that ran in a console -- so this is the same 'nobody to watch' as a pid that cannot be opened at all, arriving by the other route. Teardown falls back to stdin EOF alone.")]
    public static partial void ClientHasAlreadyExited(ILogger logger, int processId);

    [LoggerMessage(
        EventId = 75,
        Level = LogLevel.Warning,
        Message = "Pid {ProcessId} was opened as the MCP client and is a different process from the one that number named -- it started after this one, so it cannot be the process that launched BrowserAI. Windows had reused the number. Nothing is watched: teardown falls back to stdin EOF alone, which is correct, where firing this watch on a stranger's exit would have ended this relay under a client that still runs.")]
    public static partial void ClientPidIsNotTheClient(ILogger logger, int processId);

    // 76 stays unused: version 1.0.0 wrote it for two different events. ProxyLogTests reads the next line.
    // RETIRED-EVENT-IDS: 76
}
