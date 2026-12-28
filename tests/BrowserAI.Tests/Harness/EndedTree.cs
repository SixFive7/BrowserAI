// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using BrowserAI.Interop;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The end of everything in a job: what was in it, which process went last and how long after
/// the job was closed, and what is still there.
/// </summary>
/// <remarks>
/// <para>
/// <b>Added 2026-12-26, after
/// <c>LowPriorityTests.EveryProcessAroundABrowserIsLowHoweverHighItsStarterIs</c> was red in a full
/// run from each shell.</b> The arm ended a background by closing its job, waited for the one process
/// it had started itself, and opened the same sessions in a new background. Some 24 s later files of
/// the first browser's could still not be deleted, and a destroy named them. Closing a kill-on-close job
/// returns before its processes are gone, and a process that is going can have its files open
/// (<see href="../../../internals/kb/windows/processes.md">kb</see>), so an arm that uses a profile again, or
/// renames a folder, waits for every process here.
/// </para>
/// <para>
/// <b>A nested job's processes are among them</b>, because a job lists what the jobs inside it hold,
/// and a session's Node and browser run in one of their own. Each is held by a handle from before the
/// close, because a closed job answers nothing.
/// </para>
/// </remarks>
/// <param name="Held">Every process the job held when it was closed, as its image's name and its pid.</param>
/// <param name="Slowest">The one that went last, or <see langword="null"/> when the job held none.</param>
/// <param name="Took">How long after the close the last one went, or the bound where one is still there.</param>
/// <param name="StillThere">Those that had not gone within the bound.</param>
internal sealed record EndedTree(IReadOnlyList<string> Held, string? Slowest, TimeSpan Took, IReadOnlyList<string> StillThere)
{
    private static readonly Lock Gate = new();
    private static int _trees;
    private static EndedTree? _slowestOfTheRun;

    /// <summary>How long the processes of a closed job may take to go: a hang detector, and never a claim about how fast they go.</summary>
    public static TimeSpan Bound => TestDefaults.ProcessHang;

    /// <summary>The coverage block's row: the slowest end of the run, so that a gate's log says what the machine did.</summary>
    /// <remarks>What an arm that passed writes to its own output reaches no log of a <c>dotnet test</c> run.</remarks>
    public static string CoverageRow
    {
        get
        {
            lock (Gate)
            {
                return "  " + "ended trees".PadRight(20) + (_slowestOfTheRun is { } slowest
                    ? string.Create(CultureInfo.InvariantCulture, $"{_trees}        the slowest: {slowest}")
                    : "none     no arm of this run closed a job and waited for everything in it");
            }
        }
    }

    /// <summary>Closes a job and waits until every process it held is gone.</summary>
    /// <param name="job">The job, which is closed when this returns. One that is closed already has nothing left to wait for.</param>
    /// <param name="bound">How long to wait, or <see langword="null"/> for <see cref="Bound"/>.</param>
    /// <param name="counted">Whether it is one of the ends the coverage block speaks of. An arm that holds a process at its end itself says no, or its own wait would be the slowest of the run.</param>
    /// <returns>What was in it and what is left. It throws for nothing that is still there: the caller says what that means.</returns>
    public static async Task<EndedTree> CloseAsync(JobObject job, TimeSpan? bound = null, bool counted = true)
    {
        ArgumentNullException.ThrowIfNull(job);

        var members = HoldAll(job);
        var closed = Stopwatch.StartNew();

        job.Dispose();

        try
        {
            var ends = await Task.WhenAll(members.Select(async member =>
                (Name: NameOf(member), Gone: await HandleWaits.WhenSignaledAsync(member, bound ?? Bound), At: closed.Elapsed)));
            var (slowestName, _, slowestAt) = ends.OrderBy(static end => end.At).LastOrDefault();
            var tree = new EndedTree([.. ends.Select(static end => end.Name)], slowestName, slowestAt, [.. ends.Where(static end => !end.Gone).Select(static end => end.Name)]);

            if (counted)
            {
                lock (Gate)
                {
                    _trees++;
                    _slowestOfTheRun = _slowestOfTheRun is { } slowest && slowest.Took >= tree.Took ? slowest : tree;
                }
            }

            return tree;
        }
        finally
        {
            foreach (var member in members)
            {
                member.Dispose();
            }
        }
    }

    /// <inheritdoc />
    public override string ToString() =>
        Held.Count is 0 ? "nothing was in the job"
        : StillThere.Count > 0 ? string.Create(CultureInfo.InvariantCulture, $"of {Held.Count} processes {StillThere.Count} still there {Took.TotalSeconds:F1} s after the job was closed: {string.Join(", ", StillThere)}")
        : string.Create(CultureInfo.InvariantCulture, $"{Held.Count} processes, the last of them gone {Took.TotalSeconds:F2} s after the job was closed: {Slowest}");

    /// <summary>Holds every member, asking again until the job names no process that is not held yet.</summary>
    private static List<HeldProcess> HoldAll(JobObject job)
    {
        var held = new List<HeldProcess>();
        int before;

        do
        {
            before = held.Count;

            try
            {
                foreach (var member in BrowserProcesses.HoldMembersOf(job))
                {
                    // A handle that is held pins its pid, so the same pid is the same process.
                    if (held.Exists(known => known.ProcessId == member.ProcessId))
                    {
                        member.Dispose();
                    }
                    else
                    {
                        held.Add(member);
                    }
                }
            }
            catch (ObjectDisposedException)
            {
                // Closed before: whoever closed it waited.
            }
        }
        while (held.Count > before);

        return held;
    }

    private static string NameOf(HeldProcess member) =>
        string.Create(CultureInfo.InvariantCulture, $"{(Path.GetFileName(member.ImagePath) is { Length: > 0 } name ? name : "<no image>")} (pid {member.ProcessId})");
}
