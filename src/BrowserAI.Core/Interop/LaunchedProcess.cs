// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Interop;

/// <summary>
/// A child process started by <see cref="JobLauncher"/>: its id, its three streams and its exit
/// code.
/// </summary>
/// <param name="handle">The process handle. This object owns it.</param>
/// <param name="id">The child's process id.</param>
/// <param name="standardInput">The write end of the child's stdin pipe.</param>
/// <param name="standardOutput">The read end of the child's stdout pipe.</param>
/// <param name="standardError">The read end of the child's stderr pipe.</param>
/// <remarks>
/// Not a <see cref="System.Diagnostics.Process"/>, which cannot start a process in a job. The open
/// handle keeps Windows from giving the child's pid to another process.
/// </remarks>
internal sealed partial class LaunchedProcess(
    SafeProcessHandle handle,
    int id,
    Stream standardInput,
    Stream standardOutput,
    Stream standardError) : IDisposable
{
    private const uint WaitObject0 = 0x00000000;
    private const uint WaitTimeout = 0x00000102;
    private const uint WaitFailed = 0xFFFFFFFF;

    private int _disposed;

    /// <summary>The child's process id.</summary>
    public int Id { get; } = id;

    /// <summary>The child's standard input, for this process to write.</summary>
    public Stream StandardInput { get; } = standardInput;

    /// <summary>The child's standard output, for this process to read.</summary>
    public Stream StandardOutput { get; } = standardOutput;

    /// <summary>The child's standard error, for this process to read.</summary>
    public Stream StandardError { get; } = standardError;

    /// <summary>Whether the child has exited.</summary>
    public bool HasExited => IsSignaledNow();

    /// <summary>
    /// Ends the child by its own handle, and answers whether it did. <see langword="false"/> when it
    /// had already exited.
    /// </summary>
    /// <remarks>For a child in no job, whose starter has to end it when its time is up.</remarks>
    public bool TryTerminate() => TerminateProcess(handle, TerminatedExitCode);

    /// <summary>
    /// The exit code of a child that <see cref="TryTerminate"/> ended. Not zero, so that it never reads
    /// as a clean exit.
    /// </summary>
    public const uint TerminatedExitCode = 1;

    /// <summary>
    /// The child's exit code, or <see langword="null"/> while it runs. Read it before this object is
    /// disposed.
    /// </summary>
    public int? TryReadExitCode()
    {
        if (!HasExited)
        {
            return null;
        }

        if (!GetExitCodeProcess(handle, out var code))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), $"Could not read the exit code of process {Id}.");
        }

        return (int)code;
    }

    /// <summary>Waits for the child to exit, or for the timeout to pass, and answers whether it exited.</summary>
    public async Task<bool> WaitForExitAsync(TimeSpan timeout)
    {
        if (HasExited)
        {
            return true;
        }

        // A thread-pool wait registration, so that no thread is blocked for the length of the wait.
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        // The wait below is built over the raw handle value, and Dispose may close the handle during the
        // wait. Windows reuses handle values, so without this reference the wait could report the end of
        // some other object as this child's.
        var counted = false;
        handle.DangerousAddRef(ref counted);

        try
        {
            using var signal = new ManualResetEvent(initialState: false);
            var placeholder = signal.SafeWaitHandle;

            // ownsHandle: false, because the handle belongs to this object, and the reference above keeps it
            // open for the wait.
            signal.SafeWaitHandle = new SafeWaitHandle(handle.DangerousGetHandle(), ownsHandle: false);
            placeholder.Dispose();

            var registration = ThreadPool.RegisterWaitForSingleObject(
                signal,
                static (state, timedOut) => ((TaskCompletionSource<bool>)state!).TrySetResult(!timedOut),
                completion,
                timeout,
                executeOnlyOnce: true);

            try
            {
                return await completion.Task.ConfigureAwait(false);
            }
            finally
            {
                // Before the ManualResetEvent above is disposed, which is why this is a finally.
                _ = registration.Unregister(null);
            }
        }
        finally
        {
            if (counted)
            {
                handle.DangerousRelease();
            }
        }
    }

    /// <summary>
    /// Closes the streams and the process handle. It does not end the child: that is the job's part.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        StandardInput.Dispose();
        StandardOutput.Dispose();
        StandardError.Dispose();
        handle.Dispose();
    }

    /// <summary>Whether the process has exited, asked with a zero timeout so that it never waits.</summary>
    private bool IsSignaledNow()
    {
        var result = WaitForSingleObject(handle, 0);
        GC.KeepAlive(handle);

        return result switch
        {
            WaitObject0 => true,
            WaitTimeout => false,
            WaitFailed => throw new Win32Exception(Marshal.GetLastPInvokeError(), $"Waiting on process {Id} failed."),
            _ => throw new Win32Exception($"Waiting on process {Id} returned an unexpected result 0x{result:X8}."),
        };
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint WaitForSingleObject(SafeProcessHandle hHandle, uint dwMilliseconds);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetExitCodeProcess(SafeProcessHandle hProcess, out uint lpExitCode);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(SafeProcessHandle hProcess, uint uExitCode);
}
