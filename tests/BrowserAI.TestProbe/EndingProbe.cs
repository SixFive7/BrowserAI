// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;

namespace BrowserAI.TestProbe;

/// <summary>
/// Holds another process at its end: every thread of it gone, its exit code set and its handle not
/// signalled, for as long as this probe lives.
/// </summary>
/// <remarks>
/// <para>
/// A real browser process stays in that state until its outstanding disk requests are done, which no test
/// can order. A debugger can: Windows tells it that the process is ending and lets it go no further until
/// the debugger answers. This one never answers that event; the test ends this probe, and Windows then
/// lets the held process finish. Every other event is answered at once. It is not all of a real one's
/// state: on Windows 11 build 26300 the files of a process held here can already be deleted.
/// </para>
/// <para>
/// The wait blocks a thread made for it, because Windows gives a process's debug events only to the thread
/// that attached to it. <c>build/BannedSymbols.txt</c> names it with the other waits that are kept.
/// </para>
/// </remarks>
internal static partial class EndingProbe
{
    private const uint ExceptionEvent = 1;
    private const uint ExitProcessEvent = 5;
    private const uint BreakpointException = 0x80000003;
    private const uint Continue = 0x00010002;
    private const uint ExceptionNotHandled = 0x80010001;
    private const uint Infinite = 0xFFFFFFFF;

    /// <summary>
    /// Attaches to a process the test started, writes <paramref name="attachedPath"/> once it runs on, and
    /// <paramref name="endingPath"/> once it is held at its end. Returns only when something failed.
    /// </summary>
    public static async Task<int> HoldAsync(int processId, string attachedPath, string endingPath)
    {
        var attached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var debugger = new Thread(() => Debug(processId, attached, ending)) { IsBackground = true, Name = "holds a process at its end" };
        debugger.Start();

        await attached.Task;
        await File.WriteAllTextAsync(attachedPath, "{}");

        await ending.Task;
        await File.WriteAllTextAsync(endingPath, "{}");

        await Task.Delay(Timeout.InfiniteTimeSpan);
        return 2;
    }

    private static void Debug(int processId, TaskCompletionSource attached, TaskCompletionSource ending)
    {
        if (!DebugActiveProcess((uint)processId))
        {
            var refusal = new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError(), $"Could not attach to pid {processId}.");
            attached.SetException(refusal);
            return;
        }

        while (WaitForDebugEvent(out var happened, Infinite))
        {
            if (happened.Code is ExitProcessEvent)
            {
                // Not answered, and this thread goes on waiting: it is the debugger, and its end would let the
                // process go.
                ending.SetResult();
                continue;
            }

            // The first exception is the breakpoint Windows sets off to say that the attach is complete.
            var isBreakpoint = happened.Code is ExceptionEvent && happened.FirstOfTheUnion is BreakpointException;

            _ = ContinueDebugEvent(happened.ProcessId, happened.ThreadId, happened.Code is ExceptionEvent && !isBreakpoint ? ExceptionNotHandled : Continue);

            if (isBreakpoint)
            {
                _ = attached.TrySetResult();
            }
        }

        _ = attached.TrySetException(new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError(), "Could not wait for a debug event."));
    }

    /// <summary>
    /// <c>DEBUG_EVENT</c>: three numbers and a union of 160 bytes, of which only the exception's code, its
    /// first field, is read.
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 176)]
    private struct DebugEvent
    {
        [FieldOffset(0)]
        public uint Code;

        [FieldOffset(4)]
        public uint ProcessId;

        [FieldOffset(8)]
        public uint ThreadId;

        [FieldOffset(16)]
        public uint FirstOfTheUnion;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DebugActiveProcess(uint dwProcessId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WaitForDebugEvent(out DebugEvent lpDebugEvent, uint dwMilliseconds);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ContinueDebugEvent(uint dwProcessId, uint dwThreadId, uint dwContinueStatus);
}
