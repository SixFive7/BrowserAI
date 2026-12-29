// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Tests.Harness;

/// <summary>What a run can say about whether it was filtered.</summary>
internal enum SuiteFilterVerdict
{
    /// <summary>
    /// Nothing read the filter, or TUnit had not filled its contexts yet, so the run cannot say.
    /// It must never be printed as a full run.
    /// </summary>
    Unread,

    /// <summary>The platform gave no filter, so the whole assembly ran.</summary>
    NotFiltered,

    /// <summary>The platform gave a filter, so the run says something about what it selected only.</summary>
    Filtered,

    /// <summary>TUnit fills two contexts from one value and they differ, so the reading cannot be trusted.</summary>
    Disagreed,
}

/// <summary>What a verdict means for the run.</summary>
internal enum SuiteFilterDecision
{
    /// <summary>The run goes on.</summary>
    Proceed,

    /// <summary>The run fails, and <see cref="SuiteFilter.Refusal"/> says why.</summary>
    Refuse,
}

/// <summary>
/// What TUnit held about the filter when it was read. <c>Taken</c> is false until something
/// reads it. <c>SessionContextPopulated</c> is the proof that TUnit had filled its contexts:
/// <see cref="GlobalContext.Current"/> makes an empty instance for whoever asks first, so a
/// <see langword="null"/> filter alone proves nothing.
/// </summary>
internal sealed record SuiteFilterReading(bool Taken, bool SessionContextPopulated, string? Global, string? Session)
{
    /// <summary>The reading before anything has read.</summary>
    public static SuiteFilterReading NotTaken { get; } = new(false, false, null, null);
}

/// <summary>
/// Whether this run was filtered. The numbers of a filtered run look the same as those of a
/// full one, so the coverage block says it.
/// </summary>
/// <remarks>
/// It is read from the filter TUnit applied (<see cref="GlobalContext.TestFilter"/>), which
/// also covers a selection made in an IDE. The command line shows only one of the routes. The
/// platform's <c>ICommandLineOptions</c> cannot be reached from a test (TUnit 1.65.0, read in
/// its code).
/// </remarks>
internal static class SuiteFilter
{
    /// <summary>The row's label in the coverage block.</summary>
    public const string Title = "filter";

    /// <summary>The word for a run that could not tell.</summary>
    public const string UnreadState = "UNREAD";

    /// <summary>The word for a run without a filter.</summary>
    public const string FullRunState = "FULL RUN";

    /// <summary>The word for a filtered run.</summary>
    public const string FilteredState = "FILTERED";

    /// <summary>The word for two contexts that differ.</summary>
    public const string DisagreedState = "DISAGREED";

    /// <summary>
    /// The variable that names the file where a child run writes what it read, for the test that
    /// proves a filtered run is recognised. A process that has it set is the child and starts no
    /// child of its own.
    /// </summary>
    public const string ProbeVariable = "BROWSERAI_FILTER_PROBE";

    private static SuiteFilterReading _reading = SuiteFilterReading.NotTaken;

    /// <summary>What was read at the start of the session.</summary>
    public static SuiteFilterReading Reading => Volatile.Read(ref _reading);

    /// <summary>What that reading means.</summary>
    public static SuiteFilterVerdict Verdict => Judge(Reading);

    /// <summary>What this run does about it.</summary>
    public static SuiteFilterDecision Decision => Decide(Verdict, SuiteEnvironment.IsReleaseRun);

    /// <summary>The filter, only when the verdict is <see cref="SuiteFilterVerdict.Filtered"/>.</summary>
    public static string? Filter => Verdict is SuiteFilterVerdict.Filtered ? Reading.Global : null;

    /// <summary>The coverage block's row for this run.</summary>
    public static string CoverageRow => RowFor(Reading, SuiteEnvironment.IsReleaseRun);

    /// <summary>
    /// Takes the reading. It is called from a <c>[Before(TestSession)]</c> hook, because TUnit
    /// has filled both contexts by then. Read too early, a filter would look like none.
    /// </summary>
    public static void Take() => Volatile.Write(ref _reading, Observe());

    /// <summary>Reads both contexts now, without keeping the result.</summary>
    public static SuiteFilterReading Observe() => new(
        Taken: true,
        SessionContextPopulated: TestSessionContext.Current is not null,
        Global: GlobalContext.Current.TestFilter,
        Session: TestSessionContext.Current?.TestFilter);

    /// <summary>The verdict for a reading. A pure function, because a gate run shows only one of the four.</summary>
    public static SuiteFilterVerdict Judge(SuiteFilterReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);

        return reading switch
        {
            { Taken: false } or { SessionContextPopulated: false } => SuiteFilterVerdict.Unread,
            { Global: null, Session: null } => SuiteFilterVerdict.NotFiltered,
            _ when !string.Equals(reading.Global, reading.Session, StringComparison.Ordinal) => SuiteFilterVerdict.Disagreed,
            _ => SuiteFilterVerdict.Filtered,
        };
    }

    /// <summary>
    /// Whether a run may go on. A filtered run is fine for development and never for a release,
    /// and neither is one that cannot tell. A broken reading fails every run.
    /// </summary>
    public static SuiteFilterDecision Decide(SuiteFilterVerdict verdict, bool isReleaseRun) => verdict switch
    {
        SuiteFilterVerdict.Disagreed => SuiteFilterDecision.Refuse,
        SuiteFilterVerdict.NotFiltered => SuiteFilterDecision.Proceed,
        _ => isReleaseRun ? SuiteFilterDecision.Refuse : SuiteFilterDecision.Proceed,
    };

    /// <summary>The sentence a run fails with when it may not go on.</summary>
    public static string Refusal(SuiteFilterReading reading, bool isReleaseRun)
    {
        ArgumentNullException.ThrowIfNull(reading);

        return Judge(reading) switch
        {
            SuiteFilterVerdict.Filtered =>
                $"{SuiteEnvironment.ReleaseRunVariable} is set, so this run asked to be a release run -- and the platform handed the "
                + $"framework a filter: '{reading.Global}'. A filtered run is a correct run and every number it prints is true of what "
                + "it ran; it is not a gate. No release may be cut from it, and this is a failing test rather than a line nobody reads "
                + "because a filtered run's summary is character-for-character the shape a full one's is. "
                + "Re-run without a filter, or unset the variable and stop calling it a release.",

            SuiteFilterVerdict.Unread =>
                $"{SuiteEnvironment.ReleaseRunVariable} is set, so this run asked to be a release run -- and it CANNOT SAY whether it "
                + "was filtered. TUnit's session context was not populated when the reading was taken"
                + $" (taken={reading.Taken}, sessionContext={reading.SessionContextPopulated}), so a null filter "
                + "here means 'nothing was read' and not 'nothing was filtered'. That is not a premise a release may rest on. "
                + "Whatever populates GlobalContext.TestFilter and TestSessionContext.TestFilter has moved: see SuiteFilter.",

            SuiteFilterVerdict.Disagreed =>
                "TUnit fills GlobalContext.TestFilter and TestSessionContext.TestFilter from ONE value, and this run read two: "
                + $"global='{reading.Global}', session='{reading.Session}'. The instrument is broken, so this run may not be read as "
                + "filtered OR as unfiltered, and that is a failure in every run rather than only in a release one. See SuiteFilter.",

            _ =>
                $"The platform handed the framework no filter and {SuiteEnvironment.ReleaseRunVariable} is "
                + $"{(isReleaseRun ? "set" : "unset")}, so there is nothing here to refuse. This sentence is a defect if it is ever read.",
        };
    }

    /// <summary>The coverage block's row for any reading, with a warning below it when the run is no gate.</summary>
    public static string RowFor(SuiteFilterReading reading, bool isReleaseRun)
    {
        ArgumentNullException.ThrowIfNull(reading);

        var verdict = Judge(reading);
        var row = "  " + Title.PadRight(20) + StateWord(verdict).PadRight(9) + "  " + WitnessFor(reading, verdict);

        // The warning stands in the block itself, because no test can check what somebody writes
        // about a run afterwards.
        return verdict switch
        {
            SuiteFilterVerdict.Filtered => row + "\n"
                + "      ⚠️  THIS RUN IS A DEVELOPMENT CONVENIENCE AND NOT A VERIFICATION. It is evidence\n"
                + "      about what it selected and about nothing else, and its total/failed/succeeded\n"
                + "      block is character-for-character the shape a full run's is. --treenode-filter\n"
                + "      also reads '|' as an OR INSIDE one path segment and never between whole path\n"
                + "      patterns, so a filter can select far more or far less than it looks like it\n"
                + $"      selects -- see internals/facts/toolchain.md. {SuiteEnvironment.ReleaseRunVariable}=1 makes this state a failure.",

            SuiteFilterVerdict.Unread => row + "\n"
                + "      ⚠️  THIS RUN DID NOT ANSWER whether it was filtered, and 'FULL RUN' is therefore\n"
                + "      NOT what it says. TUnit had not populated its contexts when the reading was\n"
                + "      taken, so a null filter here means nothing was read rather than nothing was\n"
                + "      filtered. Treat this run's coverage as unknown: see SuiteFilter.",

            SuiteFilterVerdict.Disagreed => row + "\n"
                + "      ⚠️  THE INSTRUMENT IS BROKEN. Two seams the framework fills from one value carry\n"
                + "      different values, so this run may not be read as filtered or as unfiltered.\n"
                + "      This is a failing test in every run, release or not: see SuiteFilter.",

            _ => row,
        };
    }

    /// <summary>The word for a verdict.</summary>
    public static string StateWord(SuiteFilterVerdict verdict) => verdict switch
    {
        SuiteFilterVerdict.NotFiltered => FullRunState,
        SuiteFilterVerdict.Filtered => FilteredState,
        SuiteFilterVerdict.Disagreed => DisagreedState,
        _ => UnreadState,
    };

    /// <summary>The sentence beside the word, with the filter in it.</summary>
    public static string WitnessFor(SuiteFilterReading reading, SuiteFilterVerdict verdict)
    {
        ArgumentNullException.ThrowIfNull(reading);

        const string Source =
            "read from TUnit's GlobalContext.TestFilter, which carries the ITestExecutionFilter the platform put on the "
            + "execute request -- never this process's command line";

        return verdict switch
        {
            SuiteFilterVerdict.NotFiltered =>
                $"the platform handed the framework no filter, so this run discovered the whole assembly · {Source}",

            SuiteFilterVerdict.Filtered =>
                $"the platform handed the framework the filter '{reading.Global}' · this run selected a subset and is evidence about that subset only · {Source}",

            SuiteFilterVerdict.Disagreed =>
                $"global='{reading.Global}' and session='{reading.Session}' came from ONE value and differ · {Source}",

            _ =>
                $"nothing read the filter (taken={reading.Taken}, sessionContext={reading.SessionContextPopulated}), "
                + $"so this run cannot say whether it was filtered · {Source}",
        };
    }

    /// <summary>
    /// The reading as lines that a child run writes and its parent reads. The platform's own
    /// console text could change with a version.
    /// </summary>
    public static string Describe(SuiteFilterReading reading, bool isReleaseRun)
    {
        ArgumentNullException.ThrowIfNull(reading);

        var verdict = Judge(reading);

        return $"verdict={StateWord(verdict)}\n"
            + $"taken={reading.Taken}\n"
            + $"sessionContext={reading.SessionContextPopulated}\n"
            + $"global={reading.Global}\n"
            + $"session={reading.Session}\n"
            + $"releaseRun={isReleaseRun}\n"
            + $"decision={Decide(verdict, isReleaseRun)}\n"
            + $"commandLineCarriesIt={CommandLineCarries(reading.Global)}\n"
            + $"commandLine={string.Join(' ', Environment.GetCommandLineArgs())}\n";
    }

    /// <summary>
    /// Whether this process's command line has the filter in it. It goes into the child's file
    /// for comparison and never decides the verdict.
    /// </summary>
    public static bool CommandLineCarries(string? filter) =>
        filter is { Length: > 0 }
        && Environment.GetCommandLineArgs().Any(argument => argument.Contains(filter, StringComparison.Ordinal));
}
