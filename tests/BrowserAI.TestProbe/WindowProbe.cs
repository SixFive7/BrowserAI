// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace BrowserAI.TestProbe;

/// <summary>
/// Publishes a message-only window in another process, so the cross-process
/// window read can be measured against a window that is <b>trying to defeat
/// it</b>.
/// </summary>
/// <remarks>
/// <para>
/// <b>The whole sweep rests on undocumented behaviour of a documented
/// function</b>, and this is the discriminator that pins it.
/// <c>GetWindowTextW</c>'s contract says a window with no caption returns a null
/// string; a <c>Chrome_MessageWindow</c> has no caption and returns its name
/// anyway, because cross-process the call never sends <c>WM_GETTEXT</c> at all --
/// it reads the kernel-side name set at <c>CreateWindowExW</c>.
/// </para>
/// <para>
/// A window whose WndProc <b>suppresses</b> <c>WM_GETTEXT</c> is the sharpest
/// available proof: same-process the read comes back empty, cross-process it
/// comes back with the real name. Nothing but a bypass of the message queue can
/// produce both answers about one window, and the probe reports the same-process
/// half itself so the test does not have to take the suppression on trust.
/// </para>
/// <para>
/// <b>It also stands in for a browser.</b> Window classes are per-process, so a
/// plain console application can register <c>Chrome_MessageWindow</c> and publish
/// any path it likes -- which is simultaneously how the sweep's attribution half
/// is tested without a browser, and why attribution can never be allowed to
/// decide anything on its own.
/// </para>
/// </remarks>
internal static partial class WindowProbe
{
    private const uint WmGetText = 0x000D;
    private const uint WmClose = 0x0010;
    private const uint PmRemove = 0x0001;

    /// <summary><c>QS_ALLINPUT</c>: any message wakes the wait.</summary>
    private const uint QsAllInput = 0x04FF;

    // HWND_MESSAGE: the parent that makes a window message-only -- invisible,
    // never enumerated by EnumWindows, and scoped to this window station and
    // desktop.
    private static readonly nint HwndMessage = -3;

    /// <remarks>
    /// ⚠️ <b>Corrected 2026-08-18 (previously two minutes).</b> A self-destruct
    /// backstop that can fire while its test is still running is a promptness
    /// assertion on the test host wearing a leak guard's name. Containment is the
    /// job object, not this; see <c>SessionProbe.Patience</c> for the full note.
    /// </remarks>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(30);

    private static bool _suppressWindowText;

    /// <summary>
    /// Registers two window classes, publishes one message-only window titled as
    /// asked and one top-level window that is never shown, reports, and stays
    /// alive.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>The second window was added 2026-08-18, and it exists to take a
    /// property of the developer's screen out of an assertion.</b>
    /// <c>MessageWindowTests.EnumWindowsFindsNoMessageWindowsAtAllWhileTheWalkFindsThem</c>
    /// proved <c>EnumWindows</c> had really enumerated by requiring it to return
    /// more than fifty windows -- true of a desktop somebody is using, and
    /// <b>false on a CI agent with no interactive desktop</b>, where a service
    /// window station holds a handful. <c>internals/kb/windows/detection.md</c> already
    /// carried that floor as a <c>[MACHINE]</c> property.
    /// </para>
    /// <para>
    /// A window of our own is the honest control: it is <b>ours</b>, so finding
    /// it proves the enumeration ran, whatever else is on the machine. It takes
    /// its own class, because the assertion beside it counts windows of the
    /// singleton class that <c>EnumWindows</c> returns and requires zero -- a
    /// second window of the same class would make that count one and the test
    /// would be asserting the opposite of what it means.
    /// </para>
    /// <para>
    /// <b>Never shown, and that is deliberate</b>: style zero carries no
    /// <c>WS_VISIBLE</c> and no <c>WS_EX_APPWINDOW</c>, so nothing appears on a
    /// screen or in a taskbar. The suite stopped putting windows in front of the
    /// developer on purpose and this does not undo it.
    /// </para>
    /// </remarks>
    /// <param name="className">The class to register. Per-process, so any name works.</param>
    /// <param name="title">The window's kernel-side name.</param>
    /// <param name="reportPath">Where to write what was created.</param>
    /// <param name="suppress">
    /// <c>suppress</c> to make the WndProc answer <c>WM_GETTEXT</c> with an empty
    /// string; anything else to let <c>DefWindowProc</c> answer it.
    /// </param>
    /// <returns>Zero once it is asked to stop, or one if a window could not be made.</returns>
    public static Task<int> PublishAsync(string className, string title, string reportPath, string suppress) =>
        OnAWindowThreadAsync(reportPath, report => Publish(className, title, suppress, report));

    /// <summary>The window thread's half of <see cref="PublishAsync"/>.</summary>
    /// <param name="className">The singleton class to register.</param>
    /// <param name="title">The title it publishes.</param>
    /// <param name="suppress">Whether the WndProc answers <c>WM_GETTEXT</c> with an empty string.</param>
    /// <param name="report">Hands what was created to the caller, which writes it.</param>
    /// <returns>Zero once it is asked to stop, or one if a window could not be made.</returns>
    private static unsafe int Publish(string className, string title, string suppress, Action<JsonObject> report)
    {
        _suppressWindowText = string.Equals(suppress, "suppress", StringComparison.Ordinal);

        var classNameBuffer = Marshal.StringToHGlobalUni(className);
        var titleBuffer = Marshal.StringToHGlobalUni(title);
        var instance = GetModuleHandleW(nint.Zero);

        var registration = new WindowClass
        {
            Size = (uint)Unsafe.SizeOf<WindowClass>(),
            WindowProcedure = (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&Procedure,
            Instance = instance,
            ClassName = classNameBuffer,
        };

        if (RegisterClassExW(ref registration) is 0)
        {
            report(new JsonObject
            {
                ["pid"] = Environment.ProcessId,
                ["error"] = $"RegisterClassExW failed with {Marshal.GetLastPInvokeError()}",
            });

            return 1;
        }

        var window = CreateWindowExW(0, classNameBuffer, titleBuffer, 0, 0, 0, 0, 0, HwndMessage, nint.Zero, instance, nint.Zero);

        if (window == nint.Zero)
        {
            report(new JsonObject
            {
                ["pid"] = Environment.ProcessId,
                ["error"] = $"CreateWindowExW failed with {Marshal.GetLastPInvokeError()}",
            });

            return 1;
        }

        // The top-level half: parent NULL instead of HWND_MESSAGE, which is the
        // entire difference between the two windows.
        //
        // Its own class, and a GUID in the name so the class is unique to THIS
        // probe process. The suite runs unbounded-parallel and several tests
        // publish a probe of the same singleton class at once; without the GUID,
        // a count of windows carrying the control class is a count of however
        // many probes happen to be alive, which is not a number a test can
        // assert on.
        var topLevelClassName = $"{className}_TopLevel_{Guid.NewGuid():N}";
        var topLevelClassBuffer = Marshal.StringToHGlobalUni(topLevelClassName);

        var topLevelRegistration = new WindowClass
        {
            Size = (uint)Unsafe.SizeOf<WindowClass>(),
            WindowProcedure = (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&Procedure,
            Instance = instance,
            ClassName = topLevelClassBuffer,
        };

        if (RegisterClassExW(ref topLevelRegistration) is 0)
        {
            report(new JsonObject
            {
                ["pid"] = Environment.ProcessId,
                ["error"] = $"RegisterClassExW failed for '{topLevelClassName}' with {Marshal.GetLastPInvokeError()}",
            });

            return 1;
        }

        var topLevelWindow = CreateWindowExW(0, topLevelClassBuffer, titleBuffer, 0, 0, 0, 0, 0, nint.Zero, nint.Zero, instance, nint.Zero);

        if (topLevelWindow == nint.Zero)
        {
            report(new JsonObject
            {
                ["pid"] = Environment.ProcessId,
                ["error"] = $"CreateWindowExW failed for the top-level window with {Marshal.GetLastPInvokeError()}",
            });

            return 1;
        }

        report(new JsonObject
        {
            ["pid"] = Environment.ProcessId,
            ["window"] = window.ToInt64(),
            ["className"] = className,
            ["title"] = title,
            ["suppressing"] = _suppressWindowText,

            // The control window: top-level, never shown, and of a class nothing
            // else on the machine registers.
            ["topLevelWindow"] = topLevelWindow.ToInt64(),
            ["topLevelClassName"] = topLevelClassName,

            // The same-process halves, measured here because they cannot be
            // measured anywhere else: from this thread both of these DO go
            // through the WndProc, so a suppressing one answers "" to both while
            // a reader in another process still sees the real name.
            ["sameProcessGetWindowText"] = SameProcessWindowText(window),
            ["sameProcessSendMessage"] = SameProcessSendMessage(window),
        });

        // A pump, so the window behaves like a real one -- and so that a
        // same-process SendMessage from a test would be answered instead of
        // hanging. The probe exits on its own after Patience whatever happens to
        // the host, on top of the job object the host holds it in.
        var clock = Stopwatch.StartNew();

        while (clock.Elapsed < Patience)
        {
            while (PeekMessageW(out var message, nint.Zero, 0, 0, PmRemove))
            {
                if (message.Message is WmClose)
                {
                    return 0;
                }

                _ = DispatchMessageW(ref message);
            }

            // The window thread's wait for its next message, at most 10 ms, as the
            // sleep it replaces was (2026-10-11, decision 54).
            _ = MsgWaitForMultipleObjects(0, nint.Zero, waitAll: false, 10, QsAllInput);
        }

        return 0;
    }

    /// <summary>
    /// Shows one ordinary top-level window of a class the caller names, reports,
    /// and stays alive -- the planted offence for the suite's own window watch.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>The one mode in this probe that puts a window on a desktop, and it is
    /// only ever started on a private one.</b> Its single caller is the child test
    /// host <c>WindowWatchTests</c> starts on a desktop nobody is looking at, so the
    /// window exists, is visible to that desktop's hooks, and never reaches the
    /// screen. Everything else in this file creates windows that are never shown,
    /// and that is still the rule: the suite stopped putting windows in front of
    /// the developer on purpose.
    /// </para>
    /// <para>
    /// <b>Shown with <c>SW_SHOWNOACTIVATE</c> and created without
    /// <c>WS_VISIBLE</c></b>, so the show is one explicit call this code makes and
    /// never asks for the foreground: what is planted is a window appearing, which
    /// is enough to make the watch refuse the run.
    /// </para>
    /// </remarks>
    /// <param name="className">The class to register. A GUID in it makes it this run's alone.</param>
    /// <param name="title">The window's caption.</param>
    /// <param name="reportPath">Where to write what was shown.</param>
    /// <returns>Zero once it is asked to stop, or one if the window could not be made.</returns>
    public static Task<int> ShowAsync(string className, string title, string reportPath) =>
        OnAWindowThreadAsync(reportPath, report => Show(className, title, report));

    /// <summary>The window thread's half of <see cref="ShowAsync"/>.</summary>
    /// <param name="className">The class to register.</param>
    /// <param name="title">The window's caption.</param>
    /// <param name="report">Hands what was shown to the caller, which writes it.</param>
    /// <returns>Zero once it is asked to stop, or one if the window could not be made.</returns>
    private static unsafe int Show(string className, string title, Action<JsonObject> report)
    {
        var classNameBuffer = Marshal.StringToHGlobalUni(className);
        var titleBuffer = Marshal.StringToHGlobalUni(title);
        var instance = GetModuleHandleW(nint.Zero);

        var registration = new WindowClass
        {
            Size = (uint)Unsafe.SizeOf<WindowClass>(),
            WindowProcedure = (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&Procedure,
            Instance = instance,
            ClassName = classNameBuffer,
        };

        if (RegisterClassExW(ref registration) is 0)
        {
            report(new JsonObject
            {
                ["pid"] = Environment.ProcessId,
                ["error"] = $"RegisterClassExW failed with {Marshal.GetLastPInvokeError()}",
            });

            return 1;
        }

        var window = CreateWindowExW(0, classNameBuffer, titleBuffer, OverlappedWindow, 40, 40, 320, 200, nint.Zero, nint.Zero, instance, nint.Zero);

        if (window == nint.Zero)
        {
            report(new JsonObject
            {
                ["pid"] = Environment.ProcessId,
                ["error"] = $"CreateWindowExW failed with {Marshal.GetLastPInvokeError()}",
            });

            return 1;
        }

        _ = ShowWindow(window, ShowNoActivate);

        report(new JsonObject
        {
            ["pid"] = Environment.ProcessId,
            ["window"] = window.ToInt64(),
            ["className"] = className,
            ["title"] = title,
            ["visible"] = IsWindowVisible(window),
        });

        var clock = Stopwatch.StartNew();

        while (clock.Elapsed < Patience)
        {
            while (PeekMessageW(out var message, nint.Zero, 0, 0, PmRemove))
            {
                if (message.Message is WmClose)
                {
                    return 0;
                }

                _ = DispatchMessageW(ref message);
            }

            // The window thread's wait for its next message, at most 10 ms, as the
            // sleep it replaces was (2026-10-11, decision 54).
            _ = MsgWaitForMultipleObjects(0, nint.Zero, waitAll: false, 10, QsAllInput);
        }

        return 0;
    }

    /// <summary><c>WS_OVERLAPPEDWINDOW</c>, without <c>WS_VISIBLE</c>.</summary>
    private const uint OverlappedWindow = 0x00CF0000;

    /// <summary><c>SW_SHOWNOACTIVATE</c>.</summary>
    private const int ShowNoActivate = 4;

    /// <summary>
    /// The WndProc, which lies about <c>WM_GETTEXT</c> when asked to.
    /// </summary>
    /// <remarks>
    /// Returning zero and writing a terminator is what a real hostile or
    /// mid-crash owner does. It is answered from this thread for a same-process
    /// caller and never consulted at all for a cross-process one, which is the
    /// whole measurement.
    /// </remarks>
    [UnmanagedCallersOnly]
    private static unsafe nint Procedure(nint window, uint message, nint wParam, nint lParam)
    {
        if (message is WmGetText && _suppressWindowText)
        {
            if (wParam.ToInt64() > 0 && lParam != nint.Zero)
            {
                ((char*)lParam)[0] = '\0';
            }

            return nint.Zero;
        }

        return DefWindowProcW(window, message, wParam, lParam);
    }

    private static unsafe string SameProcessWindowText(nint window)
    {
        var buffer = new char[512];

        fixed (char* start = buffer)
        {
            var copied = GetWindowTextW(window, start, buffer.Length);

            return copied <= 0 ? string.Empty : new string(buffer, 0, copied);
        }
    }

    private static unsafe string SameProcessSendMessage(nint window)
    {
        var buffer = new char[512];

        fixed (char* start = buffer)
        {
            var copied = SendMessageW(window, WmGetText, buffer.Length, (nint)start);

            return copied.ToInt64() <= 0 ? string.Empty : new string(buffer, 0, (int)copied.ToInt64());
        }
    }

    /// <summary>
    /// Writes a report the host polls for, published by rename so a host that
    /// reads the instant it appears cannot read a partly-written one.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>The rename is retried, added 2026-08-18</b>, for the reason spelled
    /// out on <c>SessionProbe.PublishAsync</c>: a file this process has just closed is
    /// briefly held by something outside this repository, and
    /// <c>MOVEFILE_REPLACE_EXISTING</c> is refused <c>ACCESS_DENIED</c> and not
    /// as a sharing violation. An unretried rename kills the probe and the
    /// host reports the wrong cause.
    /// </remarks>
    /// <param name="path">Where the host is looking.</param>
    /// <param name="report">What to write.</param>
    private static async Task WriteAsync(string path, JsonObject report)
    {
        var temp = $"{path}.writing";
        await File.WriteAllTextAsync(temp, report.ToJsonString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var waited = Stopwatch.StartNew();

        while (true)
        {
            try
            {
                File.Move(temp, path, overwrite: true);
                return;
            }
            catch (Exception failure) when (failure is UnauthorizedAccessException or IOException)
            {
                if (waited.Elapsed > Patience)
                {
                    throw new InvalidOperationException(
                        $"'{path}' could not be replaced by a rename within {Patience}. Something outside this repository is holding it.",
                        failure);
                }

                await Task.Delay(10);
            }
        }
    }

    /// <summary>
    /// Runs a window's whole life on a thread of its own, writes the report it hands
    /// over, and completes with the window thread's exit code.
    /// </summary>
    /// <remarks>
    /// <b>A thread of its own since 2026-10-11</b>: a window's messages go to the thread
    /// that made it, and <c>Main</c> is asynchronous since that day, so its continuations
    /// run on whichever pool thread is free. The report is written by the caller, with
    /// asynchronous writes, while the window thread goes on to pump.
    /// </remarks>
    /// <param name="reportPath">Where the report goes.</param>
    /// <param name="body">The window thread's body, handed the way to report.</param>
    /// <returns>The window thread's exit code.</returns>
    private static async Task<int> OnAWindowThreadAsync(string reportPath, Func<Action<JsonObject>, int> body)
    {
        var reported = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() =>
        {
            try
            {
                _ = ended.TrySetResult(body(report => reported.TrySetResult(report)));
            }
#pragma warning disable CA1031 // The window thread's boundary: the failure goes to the caller, who awaits it.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                _ = ended.TrySetException(failure);
            }
        })
        {
            IsBackground = true,
            Name = "window probe",
        };

        thread.Start();

        _ = await Task.WhenAny(reported.Task, ended.Task);

        if (reported.Task.IsCompleted)
        {
            await WriteAsync(reportPath, await reported.Task);
        }

        return await ended.Task;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowClass
    {
        public uint Size;
        public uint Style;
        public nint WindowProcedure;
        public int ClassExtra;
        public int WindowExtra;
        public nint Instance;
        public nint Icon;
        public nint Cursor;
        public nint Background;
        public nint MenuName;
        public nint ClassName;
        public nint SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowMessage
    {
        public nint Window;
        public uint Message;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public int X;
        public int Y;
        public uint Private;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial ushort RegisterClassExW(ref WindowClass windowClass);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint CreateWindowExW(
        uint exStyle,
        nint className,
        nint windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        nint parent,
        nint menu,
        nint instance,
        nint param);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PeekMessageW(out WindowMessage message, nint window, uint filterMin, uint filterMax, uint remove);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial uint MsgWaitForMultipleObjects(uint count, nint handles, [MarshalAs(UnmanagedType.Bool)] bool waitAll, uint milliseconds, uint wakeMask);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial nint DispatchMessageW(ref WindowMessage message);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static unsafe partial int GetWindowTextW(nint window, char* text, int maxCount);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial nint SendMessageW(nint window, uint message, nint wParam, nint lParam);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial nint GetModuleHandleW(nint moduleName);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint window, int command);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint window);
}
