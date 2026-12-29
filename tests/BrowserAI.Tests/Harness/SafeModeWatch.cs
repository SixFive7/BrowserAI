// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Globalization;
using System.Text;
using BrowserAI.Interop;

namespace BrowserAI.Tests.Harness;

/// <summary>Why a process in safe mode counts as the suite's, or does not.</summary>
internal enum SafeModeOwnership
{
    /// <summary>Not started by the host, and its image is under no root of the suite's.</summary>
    NotOurs,

    /// <summary>Created before this session began.</summary>
    BeforeTheRun,

    /// <summary>A descendant of the test host by a live parent chain.</summary>
    Descendant,

    /// <summary>An image under a root only the suite runs from.</summary>
    UnderSuiteRoot,
}

/// <summary>What <see cref="SafeModeWatch"/> concluded about a whole run.</summary>
internal enum SafeModeVerdict
{
    /// <summary>No scan ever completed.</summary>
    Unwatched,

    /// <summary>No Firefox of the suite's started in safe mode.</summary>
    Clean,

    /// <summary>A Firefox of the suite's started in safe mode.</summary>
    SafeMode,
}

/// <summary>One process whose command line carries a safe-mode switch.</summary>
/// <param name="ProcessId">The pid.</param>
/// <param name="CreatedFileTime">Its creation time as a FILETIME.</param>
/// <param name="ImagePath">Its full image path.</param>
/// <param name="CommandLine">What it was started with.</param>
/// <param name="Switch">The switch, as the command line spells it.</param>
/// <param name="At">When the scan read it, UTC.</param>
/// <param name="Ancestry">The live parent chain above it, nearest first.</param>
internal sealed record SafeModeSighting(
    int ProcessId,
    long CreatedFileTime,
    string ImagePath,
    string CommandLine,
    string Switch,
    DateTime At,
    IReadOnlyList<ProcessMark> Ancestry);

/// <summary>What a sighting is judged against.</summary>
/// <param name="Host">The test host.</param>
/// <param name="SessionStartFileTime">When the session began. Nothing created before it is this run's.</param>
/// <param name="SuiteRoots">The roots only the suite runs images from.</param>
internal sealed record SafeModeWatchContext(
    ProcessMark Host,
    long SessionStartFileTime,
    IReadOnlyList<string> SuiteRoots);

/// <summary>Everything the watch saw, frozen at one moment.</summary>
/// <param name="Polls">How many scans completed.</param>
/// <param name="Failure">Why the last failed scan failed, or <see langword="null"/>.</param>
/// <param name="Examined">How many processes had their command line read.</param>
/// <param name="Sightings">Every process in safe mode, with whose it is.</param>
internal sealed record SafeModeWatchReading(
    int Polls,
    string? Failure,
    int Examined,
    IReadOnlyList<(SafeModeSighting Sighting, SafeModeOwnership Ownership)> Sightings);

/// <summary>
/// One scan: which processes it has read and what it found. Its roots and switches are
/// arguments, so that <c>SafeModeWatchTests</c> can point one at a real process with a
/// planted switch, which the session's own watch does not see.
/// </summary>
internal sealed class SafeModeScan(SafeModeWatchContext context, IReadOnlyList<string> scanRoots, IReadOnlyList<string> switches)
{
    private readonly HashSet<ProcessMark> _read = [];

    public int Examined => _read.Count;

    public SafeModeWatchContext Context => context;

    /// <summary>Reads every process under the roots that was not read before, and returns the new sightings.</summary>
    public List<(SafeModeSighting Sighting, SafeModeOwnership Ownership)> Poll()
    {
        var found = new List<(SafeModeSighting, SafeModeOwnership)>();

        foreach (var root in scanRoots)
        {
            foreach (var image in BrowserProcesses.RunningFrom(root))
            {
                var mark = new ProcessMark(image.ProcessId, image.CreatedFileTime);

                if (!_read.Add(mark))
                {
                    continue;
                }

                string? commandLine;

                try
                {
                    commandLine = ProcessCommandLine.Of(image.ProcessId);
                }
                catch (Win32Exception)
                {
                    // Gone since the listing, or refused. This run started no process it cannot read.
                    continue;
                }

                if (commandLine is null || SafeModeWatch.MatchedSwitch(commandLine, switches) is not { } matched)
                {
                    continue;
                }

                var sighting = new SafeModeSighting(
                    image.ProcessId,
                    image.CreatedFileTime,
                    image.ImagePath,
                    commandLine,
                    matched,
                    DateTime.UtcNow,
                    WindowWatch.AncestryOf(image.ProcessId));

                found.Add((sighting, SafeModeWatch.Classify(sighting, context)));
            }
        }

        return found;
    }
}

/// <summary>
/// Watches the whole session for a Firefox of the suite's that starts in safe mode, and
/// fails the run. Such a Firefox opens a modal window before any browser window, headless
/// or not, and never answers Playwright, so its launch waits out the 180 seconds.
/// </summary>
/// <remarks>
/// A Shift key held down at the start, <c>MOZ_SAFE_MODE_RESTART</c> and <c>-safe-mode</c>
/// each cause it. Playwright switches off only the key, with
/// <c>MOZ_DISABLE_SAFE_MODE_KEY</c> (<c>SafeModeKeyTests</c>). The browser process itself
/// shows nothing for the first two, but it starts its content processes with
/// <c>-safeMode</c>, so those are read (Firefox build 1549). Processes are found by image
/// path and judged by <see cref="WindowWatch"/>'s rules, so another BrowserAI's Firefox is
/// printed and does not fail the run.
/// </remarks>
internal static class SafeModeWatch
{
    /// <summary>The row's label in the coverage block.</summary>
    public const string Title = "firefox safe mode";

    /// <summary>The word for a watched run without a Firefox in safe mode.</summary>
    public const string CleanState = "CLEAN  ";

    /// <summary>The word for a run with one.</summary>
    public const string SafeModeState = "SAFE   ";

    /// <summary>The word for a run no scan covered.</summary>
    public const string UnwatchedState = "UNWATCH";

    /// <summary>A sentence that only the refusal carries.</summary>
    public const string RefusalMarker = "No suite run may start a Firefox in safe mode.";

    /// <summary>The time between two scans. A Firefox in safe mode stays until Playwright's 180 seconds are over.</summary>
    public static TimeSpan PollInterval { get; } = TimeSpan.FromSeconds(2);

    /// <summary>The arguments that mean safe mode: a content process's and a user's.</summary>
    public static IReadOnlyList<string> Switches { get; } = ["-safeMode", "-safe-mode"];

    private static readonly Lock Gate = new();
    private static readonly List<(SafeModeSighting Sighting, SafeModeOwnership Ownership)> SightingList = [];
    /// <summary>Ends the scan loop's wait.</summary>
    private static readonly CancellationTokenSource Stopping = new();

    private static SafeModeScan? _scan;
    private static Task? _loop;
    private static int _polls;
    private static string? _failure;
    private static bool _stopped;

    /// <summary>This run's reading, as it stands now.</summary>
    public static SafeModeWatchReading Reading
    {
        get
        {
            lock (Gate)
            {
                return new SafeModeWatchReading(_polls, _failure, _scan?.Examined ?? 0, [.. SightingList]);
            }
        }
    }

    /// <summary>This run's row in the coverage block.</summary>
    public static string CoverageRow => RowFor(Reading);

    /// <summary>Starts the scan loop. Called once, from the session hook.</summary>
    public static void Start()
    {
        lock (Gate)
        {
            if (_loop is not null || _failure is not null)
            {
                return;
            }

            try
            {
                var context = new SafeModeWatchContext(
                    new ProcessMark(Environment.ProcessId, ProcessIdentity.CreationTimeOf(Environment.ProcessId)),
                    DateTime.UtcNow.ToFileTimeUtc(),
                    SuiteRoots());

                _scan = new SafeModeScan(context, [BrowserAiPaths.BrowsersDirectory, .. context.SuiteRoots], Switches);
            }
            catch (Exception failure) when (failure is Win32Exception or InvalidOperationException or IOException)
            {
                _failure = $"the watch could not be set up: {failure.Message}";
                return;
            }

            _loop = Task.Run(LoopAsync);
        }
    }

    /// <summary>Stops the scan loop and scans once more. Called once, from the session hook.</summary>
    public static async Task StopAsync()
    {
        Task? loop;

        lock (Gate)
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
            loop = _loop;
        }

        await Stopping.CancelAsync();

        if (loop is not null)
        {
            try
            {
                await loop.WaitAsync(TestDefaults.ProcessHang);
            }
            catch (TimeoutException)
            {
                // The scan hangs. The closing scan below still runs.
            }
        }

        // Reads a process that started after the last scan.
        PollOnce();
    }

    /// <summary>Whether a command line carries one of the switches as a whole argument, ignoring case.</summary>
    public static bool CarriesASwitch(string commandLine, IReadOnlyList<string> switches) =>
        MatchedSwitch(commandLine, switches) is not null;

    /// <summary>The first switch a command line carries as a whole argument, as it spells it, or <see langword="null"/>.</summary>
    public static string? MatchedSwitch(string commandLine, IReadOnlyList<string> switches)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        ArgumentNullException.ThrowIfNull(switches);

        foreach (var argument in commandLine.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            var bare = argument.Trim('"');

            foreach (var wanted in switches)
            {
                if (string.Equals(bare, wanted, StringComparison.OrdinalIgnoreCase))
                {
                    return bare;
                }
            }
        }

        return null;
    }

    /// <summary>Whose a process in safe mode is, judged only from what was read about it.</summary>
    public static SafeModeOwnership Classify(SafeModeSighting sighting, SafeModeWatchContext context)
    {
        ArgumentNullException.ThrowIfNull(sighting);
        ArgumentNullException.ThrowIfNull(context);

        if (sighting.CreatedFileTime < context.SessionStartFileTime)
        {
            return SafeModeOwnership.BeforeTheRun;
        }

        if (WindowWatch.DescendsFrom(new ProcessMark(sighting.ProcessId, sighting.CreatedFileTime), sighting.Ancestry, context.Host))
        {
            return SafeModeOwnership.Descendant;
        }

        return context.SuiteRoots.Any(root => WindowWatch.IsUnder(sighting.ImagePath, root))
            ? SafeModeOwnership.UnderSuiteRoot
            : SafeModeOwnership.NotOurs;
    }

    /// <summary>Whether this run has to answer for it.</summary>
    public static bool IsOffence(SafeModeOwnership ownership) =>
        ownership is SafeModeOwnership.Descendant or SafeModeOwnership.UnderSuiteRoot;

    /// <summary>What a reading says about the run.</summary>
    public static SafeModeVerdict Judge(SafeModeWatchReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);

        return reading.Polls is 0
            ? SafeModeVerdict.Unwatched
            : reading.Sightings.Any(sighting => IsOffence(sighting.Ownership)) ? SafeModeVerdict.SafeMode : SafeModeVerdict.Clean;
    }

    /// <summary>The state's word, padded to seven characters.</summary>
    public static string StateWord(SafeModeVerdict verdict) => verdict switch
    {
        SafeModeVerdict.Clean => CleanState,
        SafeModeVerdict.SafeMode => SafeModeState,
        _ => UnwatchedState,
    };

    /// <summary>The row, and under it one line for each process in safe mode.</summary>
    public static string RowFor(SafeModeWatchReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);

        var verdict = Judge(reading);
        var row = new StringBuilder("  ").Append(Title.PadRight(20)).Append(StateWord(verdict)).Append("  ");

        _ = verdict switch
        {
            SafeModeVerdict.Clean => row.Append(CultureInfo.InvariantCulture, $"no Firefox this run started carried -safeMode or -safe-mode: {reading.Polls} scans, {reading.Examined} processes read under the browsers root and the scratch roots"),
            SafeModeVerdict.SafeMode => row.Append(CultureInfo.InvariantCulture, $"⚠️ {reading.Sightings.Count(sighting => IsOffence(sighting.Ownership))} process(es) of this run's own in safe mode, over {reading.Polls} scans:"),
            _ => row.Append(reading.Failure ?? "no scan completed").Append(", so this run cannot say whether a Firefox it started was in safe mode, and it fails for it"),
        };

        foreach (var (sighting, ownership) in reading.Sightings)
        {
            _ = row.Append('\n').Append("      ").Append(Describe(sighting, ownership));
        }

        if (verdict is SafeModeVerdict.SafeMode)
        {
            _ = row.Append('\n')
                .Append("      ⚠️  A FIREFOX THIS RUN STARTED WAS IN SAFE MODE, and the run fails for it (Q312 b).\n")
                .Append("      A held Shift key is switched off by MOZ_DISABLE_SAFE_MODE_KEY, which Playwright sets (SafeModeKeyTests);\n")
                .Append("      MOZ_SAFE_MODE_RESTART and a -safe-mode argument are not, so look for those first.");
        }

        return row.ToString();
    }

    /// <summary>The sentence the session hook fails a run with, or <see langword="null"/>.</summary>
    public static string? Refusal(SafeModeWatchReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);

        var verdict = Judge(reading);

        if (verdict is SafeModeVerdict.Clean)
        {
            return null;
        }

        if (verdict is SafeModeVerdict.Unwatched)
        {
            return $"The safe-mode watch completed no scan ({reading.Failure ?? "never started"}), so this run cannot say whether a Firefox it started was in safe mode (Q312 b).";
        }

        var offences = string.Join(
            "; ",
            reading.Sightings
                .Where(sighting => IsOffence(sighting.Ownership))
                .Select(sighting => Describe(sighting.Sighting, sighting.Ownership)));

        return $"This run started a Firefox in safe mode: {offences}. "
            + RefusalMarker
            + " A Firefox in safe mode opens a modal window before any browser window and never answers Playwright, so its launch waits out the 180 s timeout. "
            + $"Q312 b, the maintainer's words verbatim: \"Q312 b\". The coverage block's {Title} row names each process.";
    }

    /// <summary>One process, as the row prints it.</summary>
    public static string Describe(SafeModeSighting sighting, SafeModeOwnership ownership)
    {
        ArgumentNullException.ThrowIfNull(sighting);

        var why = ownership switch
        {
            SafeModeOwnership.Descendant => "a descendant of the test host",
            SafeModeOwnership.UnderSuiteRoot => "an image under a suite root",
            SafeModeOwnership.BeforeTheRun => "created before this run began, not this run's",
            _ => "not this run's",
        };

        var commandLine = sighting.CommandLine.Length > 160 ? sighting.CommandLine[..160] + " [cut]" : sighting.CommandLine;

        return $"pid {sighting.ProcessId.ToString(CultureInfo.InvariantCulture)}@{sighting.CreatedFileTime.ToString(CultureInfo.InvariantCulture)} "
            + $"{sighting.ImagePath} at {sighting.At.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}Z, {why}, carries {sighting.Switch}: {commandLine}";
    }

    /// <summary>The roots only the suite runs images from.</summary>
    private static List<string> SuiteRoots() =>
    [
        // The composed paths: asking for the roots themselves would sweep them, which a session
        // hook may not do.
        ScratchRoot.PathAsComposed,
        ScratchRoot.ProfileScratchAsComposed,
    ];

    private static async Task LoopAsync()
    {
        while (true)
        {
            PollOnce();

            try
            {
                await Task.Delay(PollInterval, Stopping.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>One scan, recorded. It does not throw.</summary>
    private static void PollOnce()
    {
        SafeModeScan? scan;

        lock (Gate)
        {
            scan = _scan;
        }

        if (scan is null)
        {
            return;
        }

        try
        {
            List<(SafeModeSighting, SafeModeOwnership)> found;

            // The closing scan and the last tick may not both read the same process.
            lock (scan)
            {
                found = scan.Poll();
            }

            lock (Gate)
            {
                _polls++;
                SightingList.AddRange(found);
            }
        }
#pragma warning disable CA1031 // A scan that fails is recorded in the row and never ends the test host.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            lock (Gate)
            {
                _failure = $"a scan failed: {failure.GetType().Name}: {failure.Message}";
            }
        }
    }
}
