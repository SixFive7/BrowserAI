// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Runtime.CompilerServices;

namespace BrowserAI.Tests.Harness;

/// <summary>What the readings of the commit charge say about the run.</summary>
internal enum CommitChargeVerdict
{
    /// <summary>Windows would not answer at either end of the run.</summary>
    Unreadable,

    /// <summary>Room to spare.</summary>
    Healthy,

    /// <summary>Close enough to the limit that a large allocation could fail.</summary>
    Tight,

    /// <summary>At or near the limit, where Windows refuses allocations.</summary>
    Critical,
}

/// <summary>
/// One reading of the machine's commit charge, in bytes, with <see langword="null"/> where Windows
/// did not answer.
/// </summary>
internal readonly record struct CommitChargeReading(ulong? Committed, ulong? Limit)
{
    public static CommitChargeReading NotTaken => new(null, null);

    /// <summary>Whether Windows answered.</summary>
    public bool Answered => Committed is not null && Limit is { } limit && limit is not 0;

    /// <summary>How full the commit is, from 0 to 1.</summary>
    public double? Fraction => Answered ? (double)Committed!.Value / Limit!.Value : null;

    public static CommitChargeReading Take() =>
        MachineLoad.ReadCommitCharge() is { } pair ? new(pair.Committed, pair.Limit) : NotTaken;
}

/// <summary>
/// The machine's commit charge at the start and at the end of the run, for the coverage block.
/// </summary>
/// <remarks>
/// <para>
/// At the commit limit processes stall and hang detectors fire, and this row tells that apart from
/// a fault of the code. There are two readings, because the difference shows whether the suite
/// loaded the machine or found it loaded.
/// </para>
/// <para>
/// No test may assert the numbers, which depend on whatever else the machine runs. This is a row
/// and not a <see cref="SuiteCapability"/>, because no command makes it healthy.
/// </para>
/// </remarks>
internal static class CommitCharge
{
    public const string Title = "commit charge";

    /// <summary>
    /// Where <see cref="CommitChargeVerdict.Tight"/> begins. It only picks the words for the
    /// reader, and nothing fails at it.
    /// </summary>
    public const double TightFraction = 0.75;

    /// <summary>Where <see cref="CommitChargeVerdict.Critical"/> begins.</summary>
    public const double CriticalFraction = 0.90;

    /// <summary>
    /// The reading taken before the first test ran. It stays
    /// <see cref="CommitChargeReading.NotTaken"/> when the session hooks never ran, which must not
    /// read as zero bytes.
    /// </summary>
    public static CommitChargeReading AtStart { get; private set; } = CommitChargeReading.NotTaken;

    public static void TakeTheStartReading() => AtStart = CommitChargeReading.Take();

    /// <summary>The row the coverage block prints, with the end reading taken now.</summary>
    public static string CoverageRow
    {
        get
        {
            var end = CommitChargeReading.Take();

            if (Capture.Value is { } box)
            {
                box.Value = end;
            }

            return RowFor(AtStart, end);
        }
    }

    /// <summary>
    /// Asks the next <see cref="CoverageRow"/> of this flow, and of everything it awaits, to leave
    /// the end reading it printed in the returned box.
    /// </summary>
    /// <remarks>
    /// A test that takes a reading of its own can land in another band than the one the block
    /// printed a moment earlier. The box goes down the async flow and is not a thread static,
    /// because the row is printed on whatever thread the last await resumed on.
    /// </remarks>
    public static StrongBox<CommitChargeReading?> CapturePrinted()
    {
        var box = new StrongBox<CommitChargeReading?>();
        Capture.Value = box;
        return box;
    }

    /// <summary>Where a row printed in this flow leaves its reading.</summary>
    private static readonly AsyncLocal<StrongBox<CommitChargeReading?>?> Capture = new();

    /// <summary>
    /// What two readings amount to. A pure function, because a machine sits in one band and the
    /// others would never be tested.
    /// </summary>
    public static CommitChargeVerdict Classify(CommitChargeReading start, CommitChargeReading end)
    {
        // The worse of the two: a run that started at 95% and ended at 30% is suspect as well.
        var worst = Math.Max(start.Fraction ?? -1, end.Fraction ?? -1);

        return worst switch
        {
            < 0 => CommitChargeVerdict.Unreadable,
            >= CriticalFraction => CommitChargeVerdict.Critical,
            >= TightFraction => CommitChargeVerdict.Tight,
            _ => CommitChargeVerdict.Healthy,
        };
    }

    /// <summary>The state word, padded to the width of the other rows.</summary>
    public static string StateWord(CommitChargeVerdict verdict) => verdict switch
    {
        CommitChargeVerdict.Healthy => "HEALTHY  ",
        CommitChargeVerdict.Tight => "TIGHT    ",
        CommitChargeVerdict.Critical => "CRITICAL ",
        _ => "UNREADABLE",
    };

    /// <summary>The row for two readings, with extra lines in the bands that need them.</summary>
    public static string RowFor(CommitChargeReading start, CommitChargeReading end)
    {
        var verdict = Classify(start, end);
        var row = "  " + Title.PadRight(20) + StateWord(verdict) + "  " + Witness(start, end);

        // A number without its meaning is not enough: in these bands the run's own timings are
        // suspect, and the reader has to be told so here.
        return verdict switch
        {
            CommitChargeVerdict.Critical => row + "\n"
                + "      ⚠️  THIS MACHINE WAS AT OR PAST THE COMMIT LIMIT during this run. A hang\n"
                + "      detector reached here is evidence about the machine and not about the code:\n"
                + "      allocations fail outright in this band, and 'The paging file is too small' is\n"
                + "      what the suite reported the last time it happened. See internals/HAZARDS.md.",
            CommitChargeVerdict.Tight => row + "\n"
                + "      ⚠️  Commit was tight during this run. A timing failure here is not safely\n"
                + "      attributable to the code under test; re-run it on a quieter machine before\n"
                + "      recording it as a defect.",
            CommitChargeVerdict.Unreadable => row + "\n"
                + "      ⚠️  THIS RUN DID NOT ANSWER what the machine's commit charge was, so the one\n"
                + "      reading that separates a load-caused stall from a real one is missing from it.",
            _ => row,
        };
    }

    private static string Witness(CommitChargeReading start, CommitChargeReading end)
    {
        var limit = end.Limit ?? start.Limit;

        return $"start {Describe(start)} · end {Describe(end)} · limit {Mib(limit)} MiB"
            + $" · \\Memory\\Committed Bytes, {(start.Answered ? "both ends" : "end only")} read through GetPerformanceInfo";
    }

    private static string Describe(CommitChargeReading reading) =>
        reading.Answered
            ? $"{Mib(reading.Committed)} MiB ({(reading.Fraction!.Value * 100).ToString("F1", CultureInfo.InvariantCulture)}%)"
            : "<not read>";

    private static string Mib(ulong? bytes) =>
        bytes is { } value
            ? (value / (1024d * 1024d)).ToString("N0", CultureInfo.InvariantCulture)
            : "<unreadable>";
}
