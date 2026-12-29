// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;
using BrowserAI.Interop;

namespace BrowserAI.App.Interop;

/// <summary>
/// The shell calls: open a folder in Explorer, and a URL in the browser registered for it. They
/// need a single-threaded apartment, which <see cref="OnAShellThreadAsync"/> gives them.
/// </summary>
internal static partial class ShellInterop
{
    /// <summary>
    /// Opens Explorer at a directory. The verb is <c>explore</c> and not <c>open</c>, because it shows
    /// the navigation pane to somebody who is going to look around.
    /// </summary>
    public static bool OpenInExplorer(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        return HandOver("explore", directory);
    }

    /// <summary>
    /// Opens a URL with whatever is registered for it, on a thread of its own:
    /// <c>ShellExecuteW</c> may take as long as the browser takes to answer.
    /// </summary>
    public static Task<bool> OpenUrlAsync(string url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);

        return OnAShellThreadAsync(() => HandOver("open", url), "BrowserAI shell open");
    }

    /// <summary>
    /// Hands one thing to the shell for the person, and says whether the shell accepted it.
    /// </summary>
    /// <remarks>
    /// What opens belongs to the person, so it must not inherit two things of BrowserAI. BrowserAI runs
    /// at a low priority (<see cref="ProcessPriority"/>), and a browser the shell starts as its child
    /// would keep that for as long as it is open; this process is at Normal for the length of the call,
    /// which returns when the child has been started. And BrowserAI works in its program folder: a
    /// browser that worked there too would stop every update, because Windows renames no folder a
    /// process works in.
    /// </remarks>
    internal static bool HandOver(string verb, string what) =>
        // Above 32 is success: ShellExecuteW's own convention.
        ProcessPriority.AtNormal(() => ShellExecuteW(0, verb, what, null, PersonsFolder, ShowNormal) > 32);

    /// <summary>The folder that what opens works in: the person's own, which no update replaces.</summary>
    private static string PersonsFolder { get; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>
    /// Runs one shell call on a thread of its own, in a single-threaded apartment. No other thread of
    /// this program has that apartment: .NET ignores <c>[STAThread]</c> on an asynchronous <c>Main</c>
    /// (.NET SDK 10.0). The call may wait for the shell, so it stays off the thread pool.
    /// </summary>
    public static Task<T> OnAShellThreadAsync<T>(Func<T> call, string name)
    {
        ArgumentNullException.ThrowIfNull(call);

        var answered = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() =>
        {
            try
            {
                _ = answered.TrySetResult(call());
            }
#pragma warning disable CA1031 // The thread's boundary: the failure goes to the caller, who awaits it.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                _ = answered.TrySetException(failure);
            }
        })
        {
            IsBackground = true,
            Name = name,
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        return answered.Task;
    }

    private const int ShowNormal = 1;

    [LibraryImport("shell32.dll", EntryPoint = "ShellExecuteW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint ShellExecuteW(nint owner, string? verb, string file, string? parameters, string? directory, int show);
}
