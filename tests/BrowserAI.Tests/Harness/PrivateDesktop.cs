// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Runtime.InteropServices;
using BrowserAI.Interop;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A desktop of the suite's own that nobody is looking at, so that a child's window does not
/// show on the screen of the person using the machine or take the focus.
/// </summary>
/// <remarks>
/// Nothing else keeps a Windows-subsystem child's dialog off the screen:
/// <c>CREATE_NO_WINDOW</c> only covers a console, and <c>SW_SHOWNOACTIVATE</c> only a child's
/// first <c>ShowWindow(SW_SHOWDEFAULT)</c>. The product may not use this for a browser:
/// window enumeration, message-window search and WinEvent hooks see one desktop only, so the
/// stray sweep would not find it. The desktop lives until its last handle is closed and no
/// thread is attached to it.
/// </remarks>
internal sealed partial class PrivateDesktop : IDisposable
{
    // DESKTOP_SWITCHDESKTOP is left out: nothing here may put this desktop on the screen.
    private const uint DesktopReadObjects = 0x0001;
    private const uint DesktopCreateWindow = 0x0002;
    private const uint DesktopCreateMenu = 0x0004;
    private const uint DesktopHookControl = 0x0008;
    private const uint DesktopEnumerate = 0x0040;
    private const uint DesktopWriteObjects = 0x0080;
    private const uint ReadControl = 0x00020000;

    private const int UoiName = 2;
    private const uint WmClose = 0x0010;

    private nint _handle;

    private PrivateDesktop(nint handle, string name, string startupName)
    {
        _handle = handle;
        Name = name;
        StartupName = startupName;
    }

    public string Name { get; }

    /// <summary><c>station\desktop</c>, which is what <c>STARTUPINFO.lpDesktop</c> takes.</summary>
    public string StartupName { get; }

    /// <summary>Creates a desktop. <paramref name="purpose"/> goes into its name, so a leaked one says whose it was.</summary>
    public static PrivateDesktop Create(string purpose)
    {
        var name = $"BrowserAI-suite-{purpose}-{Guid.NewGuid():N}";

        var handle = CreateDesktopW(
            name,
            nint.Zero,
            nint.Zero,
            0,
            DesktopReadObjects | DesktopCreateWindow | DesktopCreateMenu | DesktopHookControl
                | DesktopEnumerate | DesktopWriteObjects | ReadControl,
            nint.Zero);

        return handle == nint.Zero
            ? throw new Win32Exception(Marshal.GetLastPInvokeError(), $"CreateDesktopW refused '{name}'.")
            : new PrivateDesktop(handle, name, $"{StationName()}\\{name}");
    }

    /// <summary>Starts a process on this desktop, in a job, through the product's own launcher.</summary>
    public async Task<LaunchedProcess> LaunchAsync(
        JobObject job,
        string command,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string> environment)
    {
        var launched = await JobLauncher.Start(job, command, arguments, workingDirectory, environment, StartupName);

        // If this run is killed together with the job, the next run finds the child by this record.
        await SpawnRecord.AddAsync(launched.Id);

        return launched;
    }

    public unsafe IReadOnlyList<nint> TopLevelWindows()
    {
        var collected = new List<nint>();
        var pinned = GCHandle.Alloc(collected);

        try
        {
            _ = EnumDesktopWindows(_handle, (delegate* unmanaged<nint, nint, int>)&Collect, GCHandle.ToIntPtr(pinned));
            return collected;
        }
        finally
        {
            pinned.Free();
        }
    }

    /// <summary>
    /// Asks a window on this desktop to close, and answers whether the message was posted.
    /// Window messages only pass between threads of one desktop, so a new thread joins this
    /// desktop first; <c>SetThreadDesktop</c> refuses a thread that has a window or a hook.
    /// </summary>
    public Task<bool> CloseAsync(nint window)
    {
        var posted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() =>
        {
            try
            {
                _ = posted.TrySetResult(SetThreadDesktop(_handle) && PostMessageW(window, WmClose, nint.Zero, nint.Zero));
            }
#pragma warning disable CA1031 // The thread's boundary: the failure goes to the caller, who awaits it.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                _ = posted.TrySetException(failure);
            }
        })
        {
            IsBackground = true,
            Name = "BrowserAI suite private-desktop close",
        };

        thread.Start();

        return posted.Task;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, nint.Zero);

        if (handle != nint.Zero)
        {
            _ = CloseDesktop(handle);
        }
    }

    private static unsafe string StationName()
    {
        var buffer = new char[256];

        fixed (char* start = buffer)
        {
            return GetUserObjectInformationW(GetProcessWindowStation(), UoiName, start, (uint)(buffer.Length * sizeof(char)), out _)
                ? new string(start)
                : throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not read this process's window station name.");
        }
    }

    [UnmanagedCallersOnly]
    private static int Collect(nint window, nint parameter)
    {
        if (GCHandle.FromIntPtr(parameter).Target is List<nint> collected)
        {
            collected.Add(window);
        }

        return 1;
    }

    // System32 only, on every P/Invoke in this repository (CA5392).
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateDesktopW(string desktop, nint device, nint devmode, uint flags, uint desiredAccess, nint attributes);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseDesktop(nint desktop);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool EnumDesktopWindows(nint desktop, delegate* unmanaged<nint, nint, int> callback, nint parameter);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetThreadDesktop(nint desktop);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint window, uint message, nint wParam, nint lParam);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint GetProcessWindowStation();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetUserObjectInformationW(nint handle, int index, char* information, uint length, out uint needed);
}
