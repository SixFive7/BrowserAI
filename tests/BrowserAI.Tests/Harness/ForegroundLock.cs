// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Runtime.InteropServices;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Whether a run could have seen a browser take the foreground. That depends on the machine and not
/// on the product.
/// </summary>
internal enum ForegroundLockVerdict
{
    /// <summary>Windows gave no answer.</summary>
    Unreadable,

    /// <summary>
    /// The foreground lock never applies, so a browser that takes the foreground is seen at once.
    /// </summary>
    Unlocked,

    /// <summary>
    /// The lock ends within the time an experiment here may take, so it can be seen on a machine
    /// nobody is typing at.
    /// </summary>
    Waitable,

    /// <summary>
    /// The lock lasts longer than any experiment here, so nothing can be seen, and an experiment
    /// that sees nothing looks like a pass.
    /// </summary>
    Blind,
}

/// <summary>What Windows answered for <c>SPI_GETFOREGROUNDLOCKTIMEOUT</c>.</summary>
/// <param name="Timeout">The timeout, or <see langword="null"/> when the call failed.</param>
/// <param name="Error">
/// The Win32 error, which means something only when <paramref name="Timeout"/> is
/// <see langword="null"/>.
/// </param>
internal sealed record ForegroundLockReading(TimeSpan? Timeout, int Error);

/// <summary>
/// Says in the coverage block whether this run could have seen a browser take the foreground when
/// it starts.
/// </summary>
/// <remarks>
/// <para>
/// With a long lock timeout Windows refuses a change of the foreground. A change that made the
/// browser take the focus would then pass on this machine and fail on a user's, so the run has to
/// say that it did not answer the question. <c>internals/facts/windows-processes.md</c> says how to try it so that
/// the lock does not hide the answer.
/// </para>
/// <para>
/// It only reads. The timeout is a setting of the whole machine, and a test must not change the
/// developer's desktop.
/// </para>
/// <para>
/// It is a row and not a <see cref="SuiteCapability"/>. A release run fails on a missing
/// capability, and the only cure here would be to change that setting.
/// </para>
/// </remarks>
internal static partial class ForegroundLock
{
    /// <summary>
    /// <c>SPI_GETFOREGROUNDLOCKTIMEOUT</c>: how many milliseconds after the last user input Windows
    /// refuses to let a program take the foreground.
    /// </summary>
    public const uint GetForegroundLockTimeout = 0x2000;

    public const string Title = "foreground lock";

    /// <summary>
    /// The state a run prints when it could not have seen a browser take the foreground.
    /// </summary>
    public const string BlindState = "BLIND";

    private static readonly Lazy<ForegroundLockReading> Once = new(Read, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// This run's reading, taken once, so that every caller gets the same answer.
    /// </summary>
    public static ForegroundLockReading Reading => Once.Value;

    /// <summary>
    /// The longest a focus experiment here could wait for the lock to end: the bound for anything
    /// with a real browser.
    /// </summary>
    public static TimeSpan Budget => TestDefaults.BrowserHang;

    public static string CoverageRow => RowFor(Reading);

    /// <summary>
    /// What a timeout means against a budget. A pure function, because a machine is in one band and
    /// the others would never be tested.
    /// </summary>
    public static ForegroundLockVerdict Classify(TimeSpan? timeout, TimeSpan budget) => timeout switch
    {
        null => ForegroundLockVerdict.Unreadable,
        { Ticks: 0 } => ForegroundLockVerdict.Unlocked,
        var value when value <= budget => ForegroundLockVerdict.Waitable,
        _ => ForegroundLockVerdict.Blind,
    };

    public static ForegroundLockReading Read()
    {
        var milliseconds = 0u;

        return SystemParametersInfoW(GetForegroundLockTimeout, 0, ref milliseconds, 0)
            ? new ForegroundLockReading(TimeSpan.FromMilliseconds(milliseconds), 0)
            : new ForegroundLockReading(null, Marshal.GetLastPInvokeError());
    }

    /// <summary>
    /// The rows for a reading, so that a made-up reading and the live one are written by the same
    /// code.
    /// </summary>
    public static string RowFor(ForegroundLockReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);

        var verdict = Classify(reading.Timeout, Budget);
        var row = "  " + Title.PadRight(20) + StateWord(verdict) + "  " + WitnessFor(reading, verdict);

        // Only in the band that cannot answer: a reader has to be told that this run did not answer
        // the question.
        return verdict is not ForegroundLockVerdict.Blind
            ? row
            : row + "\n"
                + "      ⚠️  THIS RUN DID NOT ANSWER whether a browser takes the foreground on launch.\n"
                + "      A focus experiment answers 'no steal' on BOTH arms here unless the foreground\n"
                + "      window belongs to an ancestor of the launching process, so a change that stole\n"
                + "      focus on a default install would read as clean on this machine. It is a blind\n"
                + "      spot in the checking and not a defect to repair, and nothing here may\n"
                + "      change the setting: see internals/hazards.md and internals/facts/windows-processes.md.";
    }

    /// <summary>The state word, padded to the width of the other rows.</summary>
    public static string StateWord(ForegroundLockVerdict verdict) => verdict switch
    {
        ForegroundLockVerdict.Unlocked => "CAN SEE",
        ForegroundLockVerdict.Waitable => "IF IDLE",
        ForegroundLockVerdict.Blind => BlindState + "  ",
        _ => "UNREAD ",
    };

    public static string WitnessFor(ForegroundLockReading reading, ForegroundLockVerdict verdict)
    {
        ArgumentNullException.ThrowIfNull(reading);

        if (reading.Timeout is not { } timeout)
        {
            return $"SystemParametersInfoW(SPI_GETFOREGROUNDLOCKTIMEOUT) failed with Win32 error {reading.Error.ToString(CultureInfo.InvariantCulture)}";
        }

        var value = $"SPI_GETFOREGROUNDLOCKTIMEOUT is {timeout.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture)} ms";

        return verdict switch
        {
            ForegroundLockVerdict.Unlocked =>
                $"{value} -- the lock never applies, so a browser taking the foreground is visible here",
            ForegroundLockVerdict.Waitable =>
                $"{value} ({Humanise(timeout)}) -- it expires inside the {Humanise(Budget)} an experiment here may take, so an idle machine sees a steal",
            _ =>
                $"{value} ({Humanise(timeout)}) -- it outlasts the {Humanise(Budget)} an experiment here may take, so Windows refuses a foreground change in the general case",
        };
    }

    /// <summary>A duration in the largest unit that gives a readable number.</summary>
    public static string Humanise(TimeSpan span) => span.TotalDays >= 1
        ? $"{span.TotalDays.ToString("F1", CultureInfo.InvariantCulture)} days"
        : span.TotalMinutes >= 1
            ? $"{span.TotalMinutes.ToString("F0", CultureInfo.InvariantCulture)} min"
            : $"{span.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)} s";

    // It only reads: SPI_SETFOREGROUNDLOCKTIMEOUT must not be called here. The last argument is
    // zero because nothing is written.
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfoW(uint action, uint parameter, ref uint value, uint update);
}
