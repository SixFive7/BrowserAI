// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace BrowserAI.TestProbe;

/// <summary>
/// Publishes a message-only window in another process, for the tests of the cross-process window read.
/// </summary>
/// <remarks>
/// <para>
/// The stray sweep relies on behaviour of <c>GetWindowTextW</c> that is not documented: for a window of
/// another process it sends no <c>WM_GETTEXT</c> and reads the name the kernel kept from
/// <c>CreateWindowExW</c>. A window whose procedure suppresses <c>WM_GETTEXT</c> proves that: it reads empty
/// from its own process and with its real name from another.
/// </para>
/// <para>
/// It also stands in for a browser. Window classes are per process, so any program can register
/// <c>Chrome_MessageWindow</c> and publish any path, which is why the window alone may never decide that a
/// process is BrowserAI's.
/// </para>
/// </remarks>
internal static partial class WindowProbe
{
    private const uint WmGetText = 0x000D;
    private const uint WmClose = 0x0010;
    private const uint PmRemove = 0x0001;

    /// <summary><c>QS_ALLINPUT</c>: any message wakes the wait.</summary>
    private const uint QsAllInput = 0x04FF;

    // HWND_MESSAGE: the parent that makes a window message-only, so never shown and never found by
    // EnumWindows.
    private static readonly nint HwndMessage = -3;

    /// <summary>
    /// The longest the window lives. The test's job object is what ends it; see <c>SessionProbe.Patience</c>.
    /// </summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(30);

    private static bool _suppressWindowText;

    /// <summary>
    /// Publishes one message-only window titled as asked and one top-level window that is never shown, writes the
    /// report, and stays alive. With <c>suppress</c> the windows answer <c>WM_GETTEXT</c> with an empty string.
    /// </summary>
    /// <remarks>
    /// The top-level window is the control for <c>EnumWindows</c>: finding it proves that the enumeration ran,
    /// also on a PC with no desktop. It has a class of its own, because the test counts the windows of the
    /// singleton class that <c>EnumWindows</c> returns and requires none. It is never shown, so nothing appears
    /// on the screen or in the taskbar.
    /// </remarks>
    public static Task<int> PublishAsync(string className, string title, string reportPath, string suppress) =>
        OnAWindowThreadAsync(reportPath, report => Publish(className, title, suppress, report));

    /// <summary>The window thread's half of <see cref="PublishAsync"/>.</summary>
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

        // The GUID makes the class this process's alone: several tests publish a probe of the same singleton
        // class at once, and a count of the control class would count all of them.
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

            // The control window: top-level, never shown, and of a class nothing else registers.
            ["topLevelWindow"] = topLevelWindow.ToInt64(),
            ["topLevelClassName"] = topLevelClassName,

            // Read from the window's own thread, where both go through its procedure.
            ["sameProcessGetWindowText"] = SameProcessWindowText(window),
            ["sameProcessSendMessage"] = SameProcessSendMessage(window),
        });

        // A pump, or a SendMessage to the window would hang.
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

            // Waits for the next message for at most 10 ms, so that the patience is still looked at.
            _ = MsgWaitForMultipleObjects(0, nint.Zero, waitAll: false, 10, QsAllInput);
        }

        return 0;
    }

    /// <summary>
    /// Shows one ordinary top-level window, writes the report, and stays alive: what the suite's own window watch
    /// has to catch.
    /// </summary>
    /// <remarks>
    /// Start it on a private desktop only, as <c>WindowWatchTests</c> does, so that it never reaches the screen.
    /// It is created hidden and shown with <c>SW_SHOWNOACTIVATE</c>, so it never asks for the foreground.
    /// </remarks>
    public static Task<int> ShowAsync(string className, string title, string reportPath) =>
        OnAWindowThreadAsync(reportPath, report => Show(className, title, report));

    /// <summary>The window thread's half of <see cref="ShowAsync"/>.</summary>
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

            // Waits for the next message for at most 10 ms, so that the patience is still looked at.
            _ = MsgWaitForMultipleObjects(0, nint.Zero, waitAll: false, 10, QsAllInput);
        }

        return 0;
    }

    /// <summary><c>WS_OVERLAPPEDWINDOW</c>, without <c>WS_VISIBLE</c>.</summary>
    private const uint OverlappedWindow = 0x00CF0000;

    /// <summary><c>SW_SHOWNOACTIVATE</c>.</summary>
    private const int ShowNoActivate = 4;

    /// <summary>
    /// The window procedure, which answers <c>WM_GETTEXT</c> with an empty string when asked to. Only a caller in
    /// this process ever gets that answer.
    /// </summary>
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
    /// Writes a report the host polls for. It is renamed into place, or the host could read it half-written, and
    /// the rename is tried again: see <c>SessionProbe.PublishAsync</c>.
    /// </summary>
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
    /// Runs a window's whole life on a thread of its own, writes the report it hands over, and completes with the
    /// window thread's exit code. A window's messages go to the thread that made it, and the continuations of an
    /// asynchronous <c>Main</c> run on any thread of the pool.
    /// </summary>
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
