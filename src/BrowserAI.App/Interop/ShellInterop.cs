// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;
using BrowserAI.Interop;

namespace BrowserAI.App.Interop;

/// <summary>
/// The shell calls: open a folder in Explorer, and a URL in the browser registered for it.
/// </summary>
/// <remarks>
/// <b>Until 2026-12-25 this also showed Windows' folder picker</b>, <c>SHBrowseForFolderW</c>,
/// which the setup in one project asked for a folder with, and which went with it (the
/// maintainer's 235). Every shell call runs on a thread that asks for a single-threaded
/// apartment (<see cref="OnAShellThreadAsync"/>). <i>Corrected 2026-10-11 (previously "That is
/// why the entry point is <c>[STAThread]</c>"): <c>Main</c> is asynchronous since that day,
/// and an asynchronous <c>Main</c> is not given the apartment the attribute asks for.</i>
/// </remarks>
internal static partial class ShellInterop
{
    /// <summary>
    /// Opens Explorer at a directory.
    /// </summary>
    /// <param name="directory">The directory to show.</param>
    /// <returns>Whether the shell accepted the request.</returns>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>This is the one launch in the tree that does not set
    /// <c>CreateNoWindow</c>, and it cannot: it starts no process at all.</b>
    /// <c>ShellExecuteW</c> hands the verb to the shell, which opens a window in
    /// <b>Explorer's</b> process or in a new one of its own -- and a window is
    /// exactly what was asked for. The house scan that requires
    /// <c>CreateNoWindow</c> reads <c>ProcessStartInfo</c> construction sites,
    /// so it does not see this and is not being evaded: there is no
    /// <c>ProcessStartInfo</c> here, and <c>CreateNoWindow</c> is not a
    /// parameter this API has.
    /// </para>
    /// <para>
    /// <b><c>explore</c>, not <c>open</c></b>, because the verb decides
    /// whether the navigation pane is there, and a person who clicked
    /// <i>install location</i> is going to look around.
    /// </para>
    /// </remarks>
    public static bool OpenInExplorer(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        return HandOver("explore", directory);
    }

    /// <summary>
    /// Opens a URL with whatever is registered for it.
    /// </summary>
    /// <param name="url">The address.</param>
    /// <returns>Whether the shell accepted the request.</returns>
    /// <remarks>
    /// <b>On a thread of its own, in a single-threaded apartment, since 2026-10-11</b>, the
    /// maintainer's decision 54, in his words verbatim: <i>"Never block a worker
    /// anywhere."</i> <c>ShellExecuteW</c> returns when the shell has taken the request,
    /// which may take as long as it takes the browser to answer, and the shell's calls
    /// want the apartment <c>Main</c>'s thread had until that day
    /// (<see cref="OnAShellThreadAsync"/>). <i>Previously <c>OpenUrl</c>, called on the
    /// caller's thread.</i>
    /// </remarks>
    public static Task<bool> OpenUrlAsync(string url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);

        return OnAShellThreadAsync(() => HandOver("open", url), "BrowserAI shell open");
    }

    /// <summary>
    /// Hands one thing to the shell for the person, with this process at Normal priority
    /// for the length of the call.
    /// </summary>
    /// <remarks>
    /// <b>What opens is the person's own, and BrowserAI runs low since 2026-12-26</b>
    /// (<see cref="ProcessPriority"/>). Their browser, when it is not running, is started by
    /// the shell as this process's child and would keep Below Normal, and Low disk priority
    /// since 2026-12-28, for as long as they leave it open. <c>ShellExecuteW</c> returns once
    /// the shell has started what it starts, so the child has its levels before this process
    /// goes back down.
    /// <para>
    /// ⚠️ <b>And it works in the person's own folder, since 2026-12-28</b> (previously in none
    /// that was named, which gives it this process's). BrowserAI itself is started in its
    /// program folder, by the Start Menu shortcut and by the installer, and Windows renames no
    /// folder a process works in. A Firefox that opened the page kept that folder for as long as
    /// it stayed open, and no update could replace it.
    /// </para>
    /// </remarks>
    /// <param name="verb">The verb.</param>
    /// <param name="what">The address or the path.</param>
    /// <returns>Whether the shell accepted the request.</returns>
    internal static bool HandOver(string verb, string what) =>
        // Anything above 32 is success, which is this API's own convention and
        // is the reason the return value is not a BOOL.
        ProcessPriority.AtNormal(() => ShellExecuteW(0, verb, what, null, PersonsFolder, ShowNormal) > 32);

    /// <summary>The folder what opens for the person works in: their own, which no update replaces.</summary>
    private static string PersonsFolder { get; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>
    /// Runs one shell call on a thread of its own, in a single-threaded apartment, and
    /// completes with its answer.
    /// </summary>
    /// <remarks>
    /// <b>Why a thread and its apartment</b>: the shell's calls want a single-threaded
    /// apartment, and since 2026-10-11 no thread of this program is one on its own:
    /// <c>Main</c> is asynchronous, and <c>[STAThread]</c> on an asynchronous <c>Main</c> is
    /// not honoured (measured that day, .NET SDK 10.0). The call may wait for the shell,
    /// so it never runs on a thread-pool thread.
    /// </remarks>
    /// <typeparam name="T">What the call answers.</typeparam>
    /// <param name="call">The call.</param>
    /// <param name="name">The thread's name.</param>
    /// <returns>What the call answered.</returns>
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

    /// <summary>SW_SHOWNORMAL.</summary>
    private const int ShowNormal = 1;

    [LibraryImport("shell32.dll", EntryPoint = "ShellExecuteW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint ShellExecuteW(nint owner, string? verb, string file, string? parameters, string? directory, int show);
}
