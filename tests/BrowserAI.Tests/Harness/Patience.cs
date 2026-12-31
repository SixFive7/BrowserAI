// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// What this run waited for, and what it asked again because a limit of the program had run out.
/// </summary>
/// <remarks>
/// A test is red for a wrong answer, a missing one or a hang, and never because the PC was slow. So the
/// helpers of the suite are patient, and a program that became slow would pass unseen. Every patient
/// helper reports here, and the coverage block prints it. There is no limit in it: the rows are for a
/// person, and no run is red because of them.
/// </remarks>
internal sealed class Patience
{
    /// <summary>The label of the rows with what was asked again.</summary>
    public const string AskedTitle = "asked again";

    /// <summary>The label of the rows with the longest waits.</summary>
    public const string WaitsTitle = "longest waits";

    /// <summary>How many waits the coverage block names.</summary>
    private const int WaitsShown = 5;

    /// <summary>How much of a condition a row shows.</summary>
    private const int LongestText = 120;

    private static readonly Patience OfTheRun = new();
    private static readonly AsyncLocal<Patience?> OfTheTest = new();
    private static readonly Lock Output = new();

    private readonly ConcurrentDictionary<string, Wait> _waits = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string What, string Limit), int> _asked = new();

    /// <summary>The rows of this run for the coverage block.</summary>
    public static string CoverageRows => OfTheRun.Rows();

    private static Patience Ledger => OfTheTest.Value ?? OfTheRun;

    /// <summary>
    /// Gives the running test a ledger of its own, for a test that makes a helper wait or ask again on
    /// purpose. What it reports says nothing about the PC and stays out of the run's rows.
    /// </summary>
    public static Patience KeepApart() => OfTheTest.Value = new Patience();

    /// <summary>
    /// Reports a wait that is over, however it ended. The coverage block has one row for each place in the
    /// code, with its longest wait.
    /// </summary>
    /// <param name="what">What was waited for.</param>
    /// <param name="waited">How long.</param>
    /// <param name="file">The file that waited.</param>
    /// <param name="line">Its line.</param>
    public static void WaitedFor(string what, TimeSpan waited, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        var wait = new Wait(waited, OneLine(what), RunningTest());

        _ = Ledger._waits.AddOrUpdate(PlaceOf(file, line), wait, (_, longest) => longest.Took >= waited ? longest : wait);
    }

    /// <summary>
    /// Reports a wait that ran out, says so in the test's own output, and returns that sentence for the
    /// test's failure.
    /// </summary>
    /// <param name="what">What was waited for.</param>
    /// <param name="waited">How long.</param>
    /// <param name="limit">How long it was allowed to take.</param>
    /// <param name="file">The file that waited.</param>
    /// <param name="line">Its line.</param>
    public static string RanOut(string what, TimeSpan waited, TimeSpan limit, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        WaitedFor(what, waited, file, line);

        var sentence = $"`{OneLine(what)}` at {PlaceOf(file, line)} did not come in {Seconds(waited)}, and the limit is {Seconds(limit)}";

        Say(sentence);
        return sentence;
    }

    /// <summary>
    /// Reports that something was asked again because a limit ran out, and says so in the test's own output.
    /// </summary>
    /// <param name="what">What was asked, in the same words each time, because the row counts them.</param>
    /// <param name="limit">The limit it went past, such as <c>45 s</c>.</param>
    public static void AskedAgain(string what, string limit)
    {
        _ = Ledger._asked.AddOrUpdate((what, limit), 1, static (_, times) => times + 1);

        Say($"asked again: {what}, past {limit}");
    }

    /// <inheritdoc cref="AskedAgain(string, string)"/>
    public static void AskedAgain(string what, TimeSpan limit) => AskedAgain(what, Seconds(limit));

    /// <summary>
    /// The rows of this ledger. Each line starts with its label, so that a gate script finds them all with
    /// one pattern.
    /// </summary>
    public string Rows()
    {
        var asked = _asked
            .OrderByDescending(static entry => entry.Value)
            .ThenBy(static entry => entry.Key.What, StringComparer.Ordinal)
            .ThenBy(static entry => entry.Key.Limit, StringComparer.Ordinal)
            .Select(static entry => $"{entry.Value.ToString(CultureInfo.InvariantCulture)}x {entry.Key.What}, past {entry.Key.Limit}")
            .DefaultIfEmpty("nothing");

        var waits = _waits
            .OrderByDescending(static entry => entry.Value.Took)
            .ThenBy(static entry => entry.Key, StringComparer.Ordinal)
            .Take(WaitsShown)
            .Select(static entry => $"{Seconds(entry.Value.Took)}  `{entry.Value.What}` at {entry.Key}{(entry.Value.Test is { } test ? $", in {test}" : string.Empty)}")
            .DefaultIfEmpty("none");

        return string.Join('\n', asked.Select(static row => Row(AskedTitle, row)).Concat(waits.Select(static row => Row(WaitsTitle, row))));
    }

    /// <summary>A row of the coverage block.</summary>
    public static string Row(string title, string text) => "  " + title.PadRight(20) + text;

    /// <summary>A time as the rows show it.</summary>
    public static string Seconds(TimeSpan span) => $"{span.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture)} s";

    /// <summary>The place of a wait in the code, without the folder.</summary>
    private static string PlaceOf(string file, int line) => $"{Path.GetFileName(file)}:{line.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>A condition as it stands in the code, on one line and not longer than a row can hold.</summary>
    private static string OneLine(string text)
    {
        var words = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        return words.Length <= LongestText ? words : words[..LongestText] + "...";
    }

    private static string? RunningTest() =>
        TestContext.Current?.Metadata.TestDetails is { } test ? $"{test.ClassType.Name}.{test.TestName}" : null;

    /// <summary>Says something in the running test's own output, where one runs.</summary>
    public static void Say(string line)
    {
        if (TestContext.Current?.OutputWriter is not { } writer)
        {
            return;
        }

        // A test can wait for several things at once, and the writer is one for them all.
        lock (Output)
        {
            writer.WriteLine(line);
        }
    }

    /// <summary>The longest wait of one place.</summary>
    private sealed record Wait(TimeSpan Took, string What, string? Test);
}
