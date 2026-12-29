// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;

namespace BrowserAI.Interop;

/// <summary>
/// The message boxes BrowserAI shows a person: one question, which the uninstall hook asks about
/// the data root, and the notices of a person's start.
/// </summary>
/// <remarks>
/// <para>
/// Never show one from the background or a relay: nobody would see it, and the process would hang
/// on it. The uninstall hook asks only when the uninstall is not silent
/// (<c>Registration.DataRootDisposal.IsSilent</c>), or Velopack would end the hook after 60
/// seconds.
/// </para>
/// <para>
/// The hook has no console, so a window is the only way to ask. "No" is the default button, and a
/// call that fails answers no, so that the data stays when in doubt.
/// </para>
/// <para>
/// <c>MessageBoxW</c> returns when the person answers and has no asynchronous form, so it gets a
/// thread of its own.
/// </para>
/// </remarks>
internal static partial class UserPrompt
{
    private const uint YesNo = 0x00000004;
    private const uint IconQuestion = 0x00000020;
    private const uint IconWarning = 0x00000030;

    /// <summary>The second button, No, is the default one.</summary>
    private const uint DefaultButtonTwo = 0x00000100;

    /// <summary>Modal to the task, because this process has no window of its own to be modal to.</summary>
    private const uint TaskModal = 0x00002000;

    private const uint SetForeground = 0x00010000;
    private const uint TopMost = 0x00040000;
    private const int IdYes = 6;

    /// <summary>
    /// Asks a yes/no question. Everything but a yes is <see langword="false"/>: no, a closed window, a
    /// call that failed.
    /// </summary>
    public static Task<bool> AskYesNoAsync(string title, string message) =>
        OnAThreadOfItsOwnAsync(() => MessageBoxW(
            IntPtr.Zero,
            message,
            title,
            YesNo | IconQuestion | DefaultButtonTwo | TaskModal | SetForeground | TopMost) == IdYes);

    /// <summary>
    /// Shows a notice with one button, and completes when it is closed. A call that fails shows nothing
    /// and returns, because the log says the same.
    /// </summary>
    public static Task TellAsync(string title, string message) =>
        OnAThreadOfItsOwnAsync(() => MessageBoxW(IntPtr.Zero, message, title, IconWarning | TaskModal | SetForeground | TopMost));

    /// <summary>
    /// Shows one box on a thread of its own, and completes with its answer, or with the default when
    /// the call failed.
    /// </summary>
    private static Task<T> OnAThreadOfItsOwnAsync<T>(Func<T> show)
    {
        var answered = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() =>
        {
            try
            {
                _ = answered.TrySetResult(show());
            }
#pragma warning disable CA1031 // A box that could not be shown answers the default, which keeps the data.
            catch (Exception)
#pragma warning restore CA1031
            {
                _ = answered.TrySetResult(default!);
            }
        })
        {
            IsBackground = true,
            Name = "BrowserAI message box",
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return answered.Task;
    }

    // System32 only, on every P/Invoke in this repository (CA5392).
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(IntPtr hWnd, string lpText, string lpCaption, uint uType);
}
