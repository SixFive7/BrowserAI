// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Interop;

/// <summary>
/// A periodic timer that Windows may run late by a stated tolerance, so that its wake-up can share one with
/// other timers and costs less battery.
/// </summary>
/// <remarks>
/// <para>
/// <c>SetWaitableTimerEx</c> with a tolerable delay is the timer that coalesces; the framework's timers and
/// <c>Sleep</c> do not.
/// </para>
/// <para>
/// The timer is made without <c>CREATE_WAITABLE_TIMER_MANUAL_RESET</c>, because a manual-reset timer stays
/// signalled after its first tick and the registered wait then fires without pause. It has no completion
/// routine, because Windows cancels a timer with one when the thread that set it ends, and pool threads come
/// and go. Microsoft's page contradicts itself on that; <c>internals/facts/windows-processes.md</c> has what Windows does.
/// </para>
/// </remarks>
internal sealed partial class CoalescableTimer : IDisposable
{
    /// <summary>Needed by <c>SetWaitableTimerEx</c> and <c>CancelWaitableTimer</c>.</summary>
    private const uint TimerModifyState = 0x0002;

    /// <summary>Needed to wait on the timer at all.</summary>
    private const uint Synchronize = 0x00100000;

    private readonly TimerHandle _timer;
    private readonly Action _tick;
    private readonly RegisteredWaitHandle _registration;
    private int _disposed;

    private CoalescableTimer(TimerHandle timer, Action tick)
    {
        _timer = timer;
        _tick = tick;

        // Registered last, after every field the callback reads is set.
        _registration = ThreadPool.RegisterWaitForSingleObject(
            timer,
            static (state, _) => ((CoalescableTimer)state!).Fire(),
            this,
            Timeout.InfiniteTimeSpan,
            executeOnlyOnce: false);
    }

    /// <summary>Starts a timer that calls <paramref name="tick"/> once a period, the first time one period from now.</summary>
    /// <param name="period">How often it fires.</param>
    /// <param name="tolerance">How late Windows may run each firing to share a wake-up with another timer.</param>
    /// <param name="tick">What it calls, on a thread-pool thread. It must not throw.</param>
    /// <returns>The timer, which the caller disposes to stop it.</returns>
    /// <exception cref="Win32Exception">Windows would not create or set the timer.</exception>
    public static CoalescableTimer Start(TimeSpan period, TimeSpan tolerance, Action tick) => Start(period, tolerance, tick, new CallOfWindows(SetWaitableTimerEx));

    /// <summary>
    /// The same with what stands for the call of Windows itself. Only a test gives another one, to read what Windows is
    /// given.
    /// </summary>
    internal static CoalescableTimer Start(TimeSpan period, TimeSpan tolerance, Action tick, CallOfWindows windows)
    {
        ArgumentNullException.ThrowIfNull(tick);
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentOutOfRangeException.ThrowIfLessThan(period, ProcessBounds.ShortestTimerPeriod);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(period, TimeSpan.FromMilliseconds(int.MaxValue));
        ArgumentOutOfRangeException.ThrowIfLessThan(tolerance, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(tolerance, TimeSpan.FromMilliseconds(int.MaxValue));

        var handle = CreateWaitableTimerExW(nint.Zero, null, 0, TimerModifyState | Synchronize);

        if (handle.IsInvalid)
        {
            // Read first, before Dispose can replace it with its own.
            var error = Marshal.GetLastPInvokeError();

            handle.Dispose();
            throw new Win32Exception(error, "Windows would not create the timer for the check of a person's input in visible sessions.");
        }

        var timer = new TimerHandle(handle);

        // Negative means relative, in units of 100 ns.
        var due = -period.Ticks;

        if (!windows.SetWaitableTimerEx(handle, in due, (int)period.TotalMilliseconds, nint.Zero, nint.Zero, nint.Zero, (uint)tolerance.TotalMilliseconds))
        {
            // Read right behind the call, before Dispose can replace it with its own.
            var refusal = Marshal.GetLastPInvokeError();

            timer.Dispose();
            throw new Win32Exception(refusal, "Windows would not set the timer for the check of a person's input in visible sessions.");
        }

        try
        {
            return new CoalescableTimer(timer, tick);
        }
        catch
        {
            _ = CancelWaitableTimer(handle);
            timer.Dispose();
            throw;
        }
    }

    /// <summary>Stops the timer: no call starts after this returns, and the handle is closed.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        // The wait first, so the pool dispatches nothing new; then the timer; then the handle.
        _ = _registration.Unregister(null);
        _ = CancelWaitableTimer(_timer.SafeWaitHandle);
        _timer.Dispose();
    }

    private void Fire()
    {
        if (Volatile.Read(ref _disposed) is not 0)
        {
            return;
        }

        _tick();
    }

    /// <summary>The shape of <see cref="SetWaitableTimerEx"/>.</summary>
    internal delegate bool SetsATimer(
        SafeWaitHandle hTimer,
        in long lpDueTime,
        int lPeriod,
        nint pfnCompletionRoutine,
        nint lpArgToCompletionRoutine,
        nint wakeContext,
        uint tolerableDelay);

    /// <summary>The one call that a test can stand in for.</summary>
    /// <param name="SetWaitableTimerEx">
    /// The call. It has the name of the declaration, by which the house rule about the last error finds whether that keeps
    /// the error.
    /// </param>
    internal sealed record CallOfWindows(SetsATimer SetWaitableTimerEx);

    /// <summary>The timer as a <see cref="WaitHandle"/> the thread pool can wait on. It owns the handle.</summary>
    private sealed class TimerHandle : WaitHandle
    {
        public TimerHandle(SafeWaitHandle handle) => SafeWaitHandle = handle;
    }

    // No security attributes, so the handle is not inherited; no name, so no other process can open it.
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeWaitHandle CreateWaitableTimerExW(
        nint lpTimerAttributes,
        string? lpTimerName,
        uint dwFlags,
        uint dwDesiredAccess);

    // No wake context: the timer never wakes a sleeping PC.
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWaitableTimerEx(
        SafeWaitHandle hTimer,
        in long lpDueTime,
        int lPeriod,
        nint pfnCompletionRoutine,
        nint lpArgToCompletionRoutine,
        nint wakeContext,
        uint tolerableDelay);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CancelWaitableTimer(SafeWaitHandle hTimer);
}
