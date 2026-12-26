// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;

namespace BrowserAI.Interop;

/// <summary>
/// The one question BrowserAI ever asks a human, the few notices it ever shows, and the
/// only channel it has for them.
/// </summary>
/// <remarks>
/// <para>
/// <b>There are exactly three callers.</b> The uninstall hook
/// (<c>Registration.DataRootDisposal</c>) asks whether the data root should go with the
/// program; since 2026-10-10 a person's start of a shipping copy outside the
/// standard folder says why nothing was set up (<see cref="TellAsync"/>, the maintainer's 21);
/// and since 2026-12-26 a person's start says that the background has not answered yet, and
/// after that that no page came (<c>App.PersonStart</c>), the build's choice, for the
/// maintainer's review.
/// Nothing on the serving path may reach this: a dialog from a background MCP server is
/// an invisible hang, which is the whole reason <c>Runtime.BrowserConfiguration</c>
/// refuses the browser features that prompt. <i>Corrected 2026-10-10 (previously "There
/// is exactly one caller and it is the uninstall hook"), and 2026-12-26 (previously "exactly
/// two callers").</i>
/// </para>
/// <para>
/// <b>Why a message box at all.</b> The hook has no console -- Velopack starts it
/// with <c>CREATE_NO_WINDOW</c>, measured in its own launch flags -- and
/// <c>System.Console</c> is banned process-wide, so there is no text channel to
/// ask on. A window is what is left, and it is also the right shape: the person
/// who clicked <i>Uninstall</i> is looking at the screen.
/// </para>
/// <para>
/// <b>It is never reached when nobody is there.</b> Silence is established
/// before this is called, from the parent's own command line -- see
/// <c>Registration.DataRootDisposal.IsSilent</c>. A dialog inside a
/// <c>--silent</c> uninstall would be a 60-second stall ending in the hook being
/// killed.
/// </para>
/// <para>
/// <b>The default answer is the safe one, twice over.</b> The dialog opens with
/// the second button -- <i>No</i> -- focused, and a call that fails for any reason
/// answers <see langword="false"/>. Every path that cannot ask keeps the data.
/// </para>
/// <para>
/// ⚠️ <b>The box is shown on a thread of its own, and the caller awaits it</b>, since
/// 2026-10-11, the maintainer's decision 54, in his words verbatim: <i>"Never block a
/// worker anywhere."</i> <c>MessageBoxW</c> returns when the person answers, which may be
/// a minute later, and has no asynchronous form; its own modal loop runs on that thread,
/// and no thread-pool thread waits for a human. <i>Previously the caller's own thread
/// showed it.</i>
/// </para>
/// </remarks>
internal static partial class UserPrompt
{
    private const uint YesNo = 0x00000004;
    private const uint IconQuestion = 0x00000020;
    private const uint IconWarning = 0x00000030;

    /// <summary>The second button is the default one, so Enter keeps.</summary>
    private const uint DefaultButtonTwo = 0x00000100;

    /// <summary>
    /// Task-modal, not application-modal: this process has no window of
    /// its own to be modal to.
    /// </summary>
    private const uint TaskModal = 0x00002000;

    private const uint SetForeground = 0x00010000;
    private const uint TopMost = 0x00040000;
    private const int IdYes = 6;

    /// <summary>Asks a yes/no question, with <i>no</i> as the default.</summary>
    /// <param name="title">The window title.</param>
    /// <param name="message">The question, already composed.</param>
    /// <returns>
    /// Whether the answer was <i>yes</i>. Anything else -- <i>no</i>, a closed
    /// window, a failed call -- is <see langword="false"/>.
    /// </returns>
    public static Task<bool> AskYesNoAsync(string title, string message) =>
        OnAThreadOfItsOwnAsync(() => MessageBoxW(
            IntPtr.Zero,
            message,
            title,
            YesNo | IconQuestion | DefaultButtonTwo | TaskModal | SetForeground | TopMost) == IdYes);

    /// <summary>Shows a notice with one button, and completes when it is closed.</summary>
    /// <param name="title">The window title.</param>
    /// <param name="message">The notice, already composed.</param>
    /// <remarks>
    /// <b>Only a person's start reaches it</b>, and never a start nobody is watching:
    /// <c>App.Program.TellsThePersonItWasNotSetUp</c> decides that before this is called for
    /// a copy that was not set up, and the start that writes the page's address to a file is
    /// given no way here. A call that fails shows nothing and returns, because the line in the log says the
    /// same.
    /// </remarks>
    /// <returns>The notice, which completes once it is closed.</returns>
    public static Task TellAsync(string title, string message) =>
        OnAThreadOfItsOwnAsync(() => MessageBoxW(IntPtr.Zero, message, title, IconWarning | TaskModal | SetForeground | TopMost));

    /// <summary>Shows one box on a thread of its own, and completes with its answer.</summary>
    /// <typeparam name="T">What the box answers.</typeparam>
    /// <param name="show">The call that shows it.</param>
    /// <returns>Its answer, or the default one when the call failed.</returns>
    private static Task<T> OnAThreadOfItsOwnAsync<T>(Func<T> show)
    {
        var answered = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() =>
        {
            try
            {
                _ = answered.TrySetResult(show());
            }
#pragma warning disable CA1031 // A box that could not be shown answers the default, which keeps the data: the remarks' second safe default.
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

        // The apartment the box was shown in until 2026-10-11, Main's own.
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return answered.Task;
    }

    // System32 only, on every P/Invoke in this repository (CA5392). user32 is a
    // KnownDLL, so the attribute cannot change this one's outcome; the rule is
    // every declaration, and the audit that plants a fake user32.dll beside the
    // binary and sees nothing happen is the trap, not the rule.
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(IntPtr hWnd, string lpText, string lpCaption, uint uType);
}
