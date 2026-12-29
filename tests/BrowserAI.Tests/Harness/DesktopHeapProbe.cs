// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Runtime.InteropServices;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// One <c>CreateWindowExW</c> on this desktop at the moment a browser was found dead, so that a
/// death nothing else explains can say whether the desktop heap was full.
/// </summary>
/// <remarks>
/// <para>
/// On a full desktop heap Chromium dies before it has a window and logs nothing, because a refused
/// <c>CreateWindowExW</c> ends in a check in <c>ui/gfx/win/window_impl.cc</c>. Windows reports the
/// size of a desktop heap (<c>UOI_HEAPSIZE</c>) and not its use, so trying an allocation is the
/// only reading there is. It has to be taken at that moment, because the windows that filled the
/// heap come and go.
/// </para>
/// <para>
/// This is for failure messages only. A test may assert that the reading was taken and never what
/// it says, which depends on what else is on the desktop.
/// </para>
/// <para>
/// The title has 2,048 characters, because window text lives in the desktop heap. A heap with 4 KB
/// left still kills a browser, and a short title would fit in it.
/// </para>
/// <para>
/// With long titles, a refusal for want of desktop heap sets no last error, so a zero has a verdict
/// of its own. The zero is this call's own answer: .NET clears the error before it calls a function
/// with <c>SetLastError</c>.
/// </para>
/// <para>
/// It reads the desktop of this thread, which is the one a browser started by the suite inherits. A
/// heap that has room again by then reads clean. How to check all this again is in
/// <c>internals/kb/windows/processes.md</c>.
/// </para>
/// </remarks>
internal static partial class DesktopHeapProbe
{
    /// <summary>The heading of the block, which a test looks for in a message.</summary>
    public const string Heading = "--- one CreateWindowExW of our own, on this desktop, at this instant ---";

    /// <summary>The window was created: this desktop's heap had room.</summary>
    public const string NotDesktopHeapVerdict = "NOT DESKTOP HEAP";

    /// <summary>Refused, and the refusal named the shortage.</summary>
    public const string ExhaustedVerdict = "DESKTOP HEAP EXHAUSTED, named by the refusal";

    /// <summary>
    /// Refused without a last error, which is what a full heap answers to a long title.
    /// </summary>
    public const string ExhaustedSilentlyVerdict = "DESKTOP HEAP EXHAUSTED, and the refusal named nothing";

    /// <summary>Refused for a reason that is not one of the known ones.</summary>
    public const string RefusedElsewhereVerdict = "REFUSED FOR SOMETHING ELSE";

    /// <summary>The probe itself could not run.</summary>
    public const string NotTakenVerdict = "READING NOT TAKEN";

    /// <summary>
    /// Every verdict, so that a test can require exactly one in a message. None may be a part of
    /// another.
    /// </summary>
    public static IReadOnlyList<string> Verdicts { get; } =
    [
        NotDesktopHeapVerdict,
        ExhaustedVerdict,
        ExhaustedSilentlyVerdict,
        RefusedElsewhereVerdict,
        NotTakenVerdict,
    ];

    private const int TitleLength = 2048;

    private const int ErrorNotEnoughMemory = 8;

    private const int ErrorNoMoreUserHandles = 1158;

    /// <summary>
    /// <c>HWND_MESSAGE</c>, the parent that makes a window message-only: invisible, and on this
    /// desktop.
    /// </summary>
    private static readonly nint HwndMessage = -3;

    /// <summary>
    /// Takes the reading and says what it means, as a block for a failure message.
    /// </summary>
    /// <remarks>
    /// The class is <c>STATIC</c>, which every process has. Registering a class of its own would be
    /// another allocation in the same heap, which could fail first.
    /// </remarks>
    public static string Describe()
    {
        string verdict;
        string reading;

        try
        {
            var window = CreateWindowExW(
                0,
                "STATIC",
                new string('W', TitleLength),
                0,
                0,
                0,
                0,
                0,
                HwndMessage,
                nint.Zero,
                nint.Zero,
                nint.Zero);

            var error = Marshal.GetLastPInvokeError();

            if (window != nint.Zero)
            {
                // Destroyed at once: a leaked window would use up what this measures.
                _ = DestroyWindow(window);

                verdict = NotDesktopHeapVerdict;
                reading =
                    $"A message-only window carrying a {TitleLength.ToString(CultureInfo.InvariantCulture)}-character title was created "
                    + "on this desktop and destroyed again. Its heap had room for the allocation an exhausted one refuses a "
                    + "starting Chromium, so whatever killed the browser, it was not this. That is information: it retires the "
                    + "one ceiling none of the figures above can see.";
            }
            else
            {
                (verdict, reading) = Refusal(error);
            }
        }
#pragma warning disable CA1031 // Whatever stops the reading is part of the finding, and must not replace the failure being reported.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            verdict = NotTakenVerdict;
            reading =
                $"The probe itself could not run: {failure.GetType().Name}: {failure.Message}. "
                + "The desktop-heap question is therefore open on this failure rather than answered either way.";
        }

        return string.Join(
            Environment.NewLine,
            Heading,
            $"  verdict: {verdict}",
            $"  reading: {reading}");
    }

    /// <summary>
    /// Reads the error of a refused <c>CreateWindowExW</c> against the known ones.
    /// </summary>
    private static (string Verdict, string Reading) Refusal(int error) => error switch
    {
        0 => (
            ExhaustedSilentlyVerdict,
            "CreateWindowExW was refused and set no last error at all (GetLastError = 0). READ THAT AS THE DIAGNOSIS "
            + "RATHER THAN AS A GAP: measured 2026-08-27 on the desktop-heap rig, a refusal for want of desktop heap "
            + $"does not reliably set one, and with a {TitleLength.ToString(CultureInfo.InvariantCulture)}-character title it reported 0 on both a 512 KB heap and a "
            + "20,480 KB one, where one-character titles reported ERROR_NOT_ENOUGH_MEMORY -- and the long-title regime is "
            + "the one that reproduces the shape seen in the wild. The zero is this call's own answer rather than a "
            + "stale one: on .NET the error is cleared before a SetLastError import is invoked. This is also the branch "
            + "Chromium crashes on rather than reports, which is why the browser said nothing."),
        ErrorNotEnoughMemory => (
            ExhaustedVerdict,
            $"CreateWindowExW was refused with ERROR_NOT_ENOUGH_MEMORY ({ErrorNotEnoughMemory.ToString(CultureInfo.InvariantCulture)}) on this desktop. "
            + "THAT IS THE DIAGNOSIS, and this is the only moment it can be taken: a Chromium that cannot create a window "
            + "object dies before it makes one, silently, because the path has no error return."),
        ErrorNoMoreUserHandles => (
            ExhaustedVerdict,
            $"CreateWindowExW was refused with ERROR_NO_MORE_USER_HANDLES ({ErrorNoMoreUserHandles.ToString(CultureInfo.InvariantCulture)}) on this desktop. "
            + "This desktop is out of USER handles rather than out of heap bytes, which the rig produced by filling with "
            + "many small windows instead of few large ones -- 23,718 against 4,637 -- and it kills a browser earlier still, "
            + "with no log file at all. Same subsystem, same outcome for the browser, different number."),
        _ => (
            RefusedElsewhereVerdict,
            $"CreateWindowExW was refused with {error.ToString(CultureInfo.InvariantCulture)} on this desktop, which is none of the three "
            + $"signatures measured on 2026-08-27: exhaustion by large allocations reports 0, by small ones ERROR_NOT_ENOUGH_MEMORY ({ErrorNotEnoughMemory.ToString(CultureInfo.InvariantCulture)}), "
            + $"and a desktop out of USER handles ERROR_NO_MORE_USER_HANDLES ({ErrorNoMoreUserHandles.ToString(CultureInfo.InvariantCulture)}). "
            + "Something is wrong with this desktop and it is not the shape this probe was written for; read the number."),
    };

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowExW(
        uint exStyle,
        string className,
        string windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        nint parent,
        nint menu,
        nint instance,
        nint parameter);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint window);
}
