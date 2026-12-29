// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;
using BrowserAI.Proxy;

namespace BrowserAI.Sessions;

/// <summary>
/// Waits on the process whose end is the end of a session's browser, so the session knows that moment
/// and the exit code, and tells which windows are the browser's.
/// </summary>
/// <remarks>
/// <para>
/// Nothing on the child's wire says that a browser went: <c>@playwright/mcp</c> 0.0.83 drops its
/// backend when the browser disconnects and starts a new one at the next call, without a
/// notification. The exit code separates the ways out: Chromium and Firefox end with 0 when a
/// person closes the window or Playwright closes the browser, and with the given code when they are
/// killed.
/// </para>
/// <para>
/// The process that is waited on need not own the browser's windows: Firefox 162 starts as a launcher,
/// which starts the real browser from the same program and waits for it.
/// </para>
/// </remarks>
internal sealed class BrowserExitWatch : IDisposable, IWatchedBrowser
{
    private readonly HeldProcess _browser;
    private readonly JobObject _job;
    private readonly RegisteredWaitHandle _registration;
    private readonly Action<int?> _ended;
    private int _fired;
    private int _disposed;

    private BrowserExitWatch(HeldProcess browser, JobObject job, Action<int?> ended)
    {
        _browser = browser;
        _job = job;
        _ended = ended;

        // Last, after every field the callback reads is set: for a browser that has already gone
        // the callback fires on this very line.
        _registration = ThreadPool.RegisterWaitForSingleObject(
            browser,
            static (state, _) => ((BrowserExitWatch)state!).Fire(),
            this,
            Timeout.InfiniteTimeSpan,
            executeOnlyOnce: true);
    }

    /// <summary>The process that is waited on, by pid and creation time.</summary>
    public (int ProcessId, long CreatedFileTime) Browser => (_browser.ProcessId, _browser.CreatedFileTime);

    /// <inheritdoc />
    int IWatchedBrowser.ProcessId => _browser.ProcessId;

    /// <inheritdoc />
    /// <remarks>
    /// Another process of the same program in this session's job is the same browser. The path is compared
    /// with what Windows reported for the process that is held, so both are Windows' own spelling.
    /// </remarks>
    public bool HasAWindowOf(int processId) =>
        Volatile.Read(ref _disposed) is 0
        && (processId == _browser.ProcessId
            || BrowserProcesses.RunsIn(_job, processId, _browser.ImagePath));

    /// <inheritdoc />
    /// <remarks>
    /// Reads the handle this watch holds, so the answer is never about another process that took
    /// the same pid. The end of a call asks it, because the browser server's answer can arrive
    /// before this watch's wait fires.
    /// </remarks>
    public bool HasEnded(out int? exitCode)
    {
        exitCode = null;

        if (Volatile.Read(ref _disposed) is not 0)
        {
            return false;
        }

        try
        {
            return _browser.HasEnded(out exitCode);
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Starts watching the browser that a session's child started from <c>executable</c>, or answers
    /// <c>null</c> when there is none or when it is not certain which process that is. <c>ended</c> is
    /// called once, on a thread-pool thread, when the browser ends.
    /// </summary>
    public static BrowserExitWatch? Start(ChildConnection child, string executable, Action<int?> ended)
    {
        ArgumentNullException.ThrowIfNull(child);

        return child is { Job: { } job, ProcessId: { } node } ? Start(job, node, executable, ended) : null;
    }

    /// <summary>The same over a job, for the browser that one process in or outside it started.</summary>
    internal static BrowserExitWatch? Start(JobObject job, int parent, string executable, Action<int?> ended)
    {
        ArgumentNullException.ThrowIfNull(ended);

        try
        {
            return BrowserProcesses.HoldStartedBy(job, parent, executable) is { } browser
                ? new BrowserExitWatch(browser, job, ended)
                : null;
        }
        catch (Exception failure) when (failure is System.ComponentModel.Win32Exception or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        // Before the handle is closed underneath the wait.
        _ = _registration.Unregister(null);
        _browser.Dispose();
    }

    private void Fire()
    {
        if (Interlocked.Exchange(ref _fired, 1) is not 0 || Volatile.Read(ref _disposed) is not 0)
        {
            return;
        }

        int? code;

        try
        {
            code = _browser.ExitCodeOnceEnded();
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        _ended(code);
    }
}

/// <summary>A session's browser: the process that is waited on, and whose windows are the browser's.</summary>
/// <remarks>
/// The pid is safe to compare because the implementation holds the process open: Windows gives the
/// number to no other process while a handle is held.
/// </remarks>
internal interface IWatchedBrowser
{
    /// <summary>The process that is waited on. For a Chromium it is the main process.</summary>
    int ProcessId { get; }

    /// <summary>
    /// Whether a window of this process is a window of the browser. The process that owns the window need
    /// not be the one that is waited on.
    /// </summary>
    bool HasAWindowOf(int processId);

    /// <summary>
    /// Whether the browser has ended, asked without waiting. The exit code is <c>null</c> while it
    /// runs and when it cannot be read.
    /// </summary>
    bool HasEnded(out int? exitCode);
}
