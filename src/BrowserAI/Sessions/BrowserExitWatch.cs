// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;
using BrowserAI.Proxy;

namespace BrowserAI.Sessions;

/// <summary>
/// Waits on a session's browser's main process, so the session knows the moment the browser ends
/// and with which exit code.
/// </summary>
/// <remarks>
/// Nothing on the child's wire says that a browser went: <c>@playwright/mcp</c> 0.0.83 drops its
/// backend when the browser disconnects and starts a new one at the next call, without a
/// notification. The exit code separates the ways out: Chromium and Firefox end with 0 when a
/// person closes the window or Playwright closes the browser, and with the given code when they are
/// killed.
/// </remarks>
internal sealed class BrowserExitWatch : IDisposable, IWatchedBrowser
{
    private readonly HeldProcess _browser;
    private readonly RegisteredWaitHandle _registration;
    private readonly Action<int?> _ended;
    private int _fired;
    private int _disposed;

    private BrowserExitWatch(HeldProcess browser, Action<int?> ended)
    {
        _browser = browser;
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

    /// <summary>The browser's main process, by pid and creation time.</summary>
    public (int ProcessId, long CreatedFileTime) Browser => (_browser.ProcessId, _browser.CreatedFileTime);

    /// <inheritdoc />
    int IWatchedBrowser.ProcessId => _browser.ProcessId;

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
    /// Starts watching the browser that runs <c>executable</c> in a session child's job, or answers
    /// <c>null</c> when the job holds none. <c>ended</c> is called once, on a thread-pool thread,
    /// when the browser ends.
    /// </summary>
    public static BrowserExitWatch? Start(ChildConnection child, string executable, Action<int?> ended)
    {
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(ended);

        IReadOnlyList<int> members;

        try
        {
            members = child.JobProcessIds();
        }
        catch (Exception failure) when (failure is System.ComponentModel.Win32Exception or ObjectDisposedException)
        {
            return null;
        }

        return BrowserProcesses.HoldTheEarliest(members, executable) is { } browser
            ? new BrowserExitWatch(browser, ended)
            : null;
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

/// <summary>
/// A session's browser by its main process, which the visible-input check compares with the window
/// in front.
/// </summary>
/// <remarks>
/// The pid is safe to compare because the implementation holds the process open: Windows gives the
/// number to no other process while a handle is held.
/// </remarks>
internal interface IWatchedBrowser
{
    /// <summary>The browser's main process.</summary>
    int ProcessId { get; }

    /// <summary>
    /// Whether the browser has ended, asked without waiting. The exit code is <c>null</c> while it
    /// runs and when it cannot be read.
    /// </summary>
    bool HasEnded(out int? exitCode);
}
