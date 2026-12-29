// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Runtime.InteropServices;
using BrowserAI.Interop;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.TestProbe;

/// <summary>Launchers that start a program and hand it to a test in an exact state.</summary>
/// <remarks>
/// A program started suspended cannot run a line until its main thread is resumed, and the test resumes it
/// only after this process has exited. So every look the program takes at its parent finds one that is
/// gone, which <c>cmd /c start /b</c> does not guarantee. <c>CREATE_NO_WINDOW</c> gives the program a
/// console with no window, so its standard input is a real console and nothing reaches the screen.
/// </remarks>
internal static partial class LauncherProbe
{
    private const uint CreateSuspended = 0x00000004;

    private const uint CreateNoWindow = 0x08000000;

    private const uint StartFUseStdHandles = 0x00000100;

    private const int StdInputHandle = -10;

    private const int StdOutputHandle = -11;

    private const int StdErrorHandle = -12;

    /// <summary>
    /// Starts a program suspended, writes <c>&lt;pid&gt; &lt;thread id&gt;</c> to
    /// <paramref name="reportPath"/>, and exits. An argument that is empty or carries a space, a tab or a
    /// quote is refused, so nothing here has to quote one.
    /// </summary>
    public static async Task<int> LaunchSuspendedAsync(string executable, string reportPath, string[] arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        if (Array.Exists(arguments, argument => argument.Length is 0 || argument.AsSpan().IndexOfAny(" \t\"") >= 0))
        {
            await File.WriteAllTextAsync(reportPath, "error an argument is empty or carries a space, a tab or a quote");
            return 1;
        }

        var (created, information, error) = CreateSuspendedAlone(executable, arguments);

        if (!created)
        {
            await File.WriteAllTextAsync(reportPath, "error " + error.ToString(CultureInfo.InvariantCulture));
            return 1;
        }

        return await ReportAsync(reportPath, information);
    }

    private static (bool Created, ProcessInformation Information, int Error) CreateSuspendedAlone(string executable, string[] arguments)
    {
        // CreateProcessW writes into the command line, so it is a buffer and never a string.
        var spelled = "\"" + executable + "\"" + string.Concat(arguments.Select(argument => " " + argument));
        Span<char> commandLine = [.. spelled, '\0'];
        var startup = new StartupInfo { Cb = Marshal.SizeOf<StartupInfo>() };

        if (!CreateProcessW(
                executable,
                commandLine,
                nint.Zero,
                nint.Zero,
                bInheritHandles: false,
                CreateSuspended | CreateNoWindow,
                nint.Zero,
                null,
                ref startup,
                out var information))
        {
            return (false, default, Marshal.GetLastPInvokeError());
        }

        return (true, information, 0);
    }

    /// <summary>
    /// Does the same as <see cref="LaunchSuspendedAsync"/>, with this launcher's own three standard handles
    /// as the program's.
    /// </summary>
    /// <remarks>
    /// A relay with no pipe on its standard input ends before it looks at its launcher, so a test of that look
    /// has to give it a pipe. The caller starts this probe with pipes on all three handles and keeps the other
    /// ends after this launcher has gone. Nothing else is inherited, because <c>JobLauncher</c> gives this
    /// probe exactly three inheritable handles. The program also lands in this probe's job.
    /// </remarks>
    public static async Task<int> LaunchSuspendedHandingOnAsync(string executable, string reportPath, string[] arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        if (Array.Exists(arguments, argument => argument.Length is 0 || argument.AsSpan().IndexOfAny(" \t\"") >= 0))
        {
            await File.WriteAllTextAsync(reportPath, "error an argument is empty or carries a space, a tab or a quote");
            return 1;
        }

        var (created, information, error) = CreateSuspendedHandingOn(executable, arguments);

        if (!created)
        {
            await File.WriteAllTextAsync(reportPath, "error " + error.ToString(CultureInfo.InvariantCulture));
            return 1;
        }

        return await ReportAsync(reportPath, information);
    }

    private static (bool Created, ProcessInformation Information, int Error) CreateSuspendedHandingOn(string executable, string[] arguments)
    {
        var spelled = "\"" + executable + "\"" + string.Concat(arguments.Select(argument => " " + argument));
        Span<char> commandLine = [.. spelled, '\0'];

        var handedOn = default(StartupInfo);
        handedOn.Cb = Marshal.SizeOf<StartupInfo>();
        handedOn.Flags = StartFUseStdHandles;
        handedOn.StdInput = GetStdHandle(StdInputHandle);
        handedOn.StdOutput = GetStdHandle(StdOutputHandle);
        handedOn.StdError = GetStdHandle(StdErrorHandle);

        if (!CreateProcessW(
                executable,
                commandLine,
                nint.Zero,
                nint.Zero,
                bInheritHandles: true,
                CreateSuspended | CreateNoWindow,
                nint.Zero,
                null,
                ref handedOn,
                out var information))
        {
            return (false, default, Marshal.GetLastPInvokeError());
        }

        return (true, information, 0);
    }

    /// <summary>
    /// Puts itself at Normal processor and disk priority, starts a program with its own three standard
    /// handles, writes the program's pid, stays until the program ends, and answers its exit code.
    /// </summary>
    /// <remarks>
    /// A child inherits Below Normal and Low from its starter, and the suite can run at that level itself, so a
    /// product started straight from the test host would be low whatever it did. The probe stays because the
    /// relay ends when the process that started it has gone.
    /// </remarks>
    public static async Task<int> RunAtNormalAsync(string executable, string reportPath, string[] arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        if (Array.Exists(arguments, argument => argument.Length is 0 || argument.AsSpan().IndexOfAny(" \t\"") >= 0))
        {
            await File.WriteAllTextAsync(reportPath, "error an argument is empty or carries a space, a tab or a quote");
            return 1;
        }

        PriorityProbe.BecomeNormal();

        var (created, information, error) = CreateSuspendedHandingOn(executable, arguments);

        if (!created)
        {
            await File.WriteAllTextAsync(reportPath, "error " + error.ToString(CultureInfo.InvariantCulture));
            return 1;
        }

        using var exited = new ManualResetEvent(initialState: false);

        exited.SafeWaitHandle.Dispose();
        exited.SafeWaitHandle = new SafeWaitHandle(information.Process, ownsHandle: true);

        _ = ResumeThread(information.Thread);
        _ = CloseHandle(information.Thread);

        await File.WriteAllTextAsync(reportPath + ".part", information.ProcessId.ToString(CultureInfo.InvariantCulture));
        File.Move(reportPath + ".part", reportPath);

        _ = await HandleWaits.WhenSignaledAsync(exited, Timeout.InfiniteTimeSpan);

        return GetExitCodeProcess(exited.SafeWaitHandle, out var code) ? (int)code : 1;
    }

    private static async Task<int> ReportAsync(string reportPath, ProcessInformation information)
    {
        try
        {
            await File.WriteAllTextAsync(
                reportPath,
                information.ProcessId.ToString(CultureInfo.InvariantCulture) + " "
                    + information.ThreadId.ToString(CultureInfo.InvariantCulture));
        }
        finally
        {
            _ = CloseHandle(information.Thread);
            _ = CloseHandle(information.Process);
        }

        return 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Cb;
        public nint Reserved;
        public nint Desktop;
        public nint Title;
        public int X;
        public int Y;
        public int XSize;
        public int YSize;
        public int XCountChars;
        public int YCountChars;
        public int FillAttribute;
        public uint Flags;
        public ushort ShowWindow;
        public ushort Reserved2Length;
        public nint Reserved2;
        public nint StdInput;
        public nint StdOutput;
        public nint StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process;
        public nint Thread;
        public int ProcessId;
        public int ThreadId;
    }

    // System32 only, on every P/Invoke in this repository (CA5392).
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcessW(
        string? lpApplicationName,
        Span<char> lpCommandLine,
        nint lpProcessAttributes,
        nint lpThreadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
        uint dwCreationFlags,
        nint lpEnvironment,
        string? lpCurrentDirectory,
        ref StartupInfo lpStartupInfo,
        out ProcessInformation lpProcessInformation);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint hObject);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GetStdHandle(int nStdHandle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint ResumeThread(nint hThread);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetExitCodeProcess(SafeWaitHandle hProcess, out uint lpExitCode);
}
