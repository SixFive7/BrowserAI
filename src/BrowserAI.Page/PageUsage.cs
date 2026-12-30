// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Page;

/// <summary>
/// What the page reads of the CPU and memory of BrowserAI's own processes. The Windows calls are all synchronous,
/// so the reader runs on a thread of its own and the page awaits it.
/// </summary>
internal interface IPageUsage
{
    Task<UsageReading> ReadAsync();
}

/// <summary>
/// What one process used, as Windows reported it: CPU time since it started, kernel and user together, in
/// ticks of 100 nanoseconds; its private working set in bytes; and the bytes it shares with others.
/// </summary>
internal readonly record struct ProcessCounters(long CpuTicks, long OwnBytes, long SharedBytes);

/// <summary>One relay, as one reading found it. The creation time with the id makes it this process and no other.</summary>
internal sealed record RelayReading(int ProcessId, long CreatedFileTime, ProcessCounters Counters);

/// <summary>
/// One open session's processes, as one reading found them. The CPU time is that of every process its job
/// has held, ended ones included. The server's memory includes its console host, and the shared memory is
/// the largest that any one process holds.
/// </summary>
internal sealed record SessionReading(string Id, long CpuTicks, long BrowserBytes, long ServerBytes, long SharedBytes)
{
    /// <summary>The job itself, only to tell it from another one: a session that was closed and opened again has a new job and the old id.</summary>
    public object? Job { get; init; }
}

/// <summary>One reading of every one of BrowserAI's processes. The processors are the PC's logical ones.</summary>
internal sealed record UsageReading(
    ProcessCounters Background,
    IReadOnlyList<RelayReading> Relays,
    IReadOnlyList<SessionReading> Sessions,
    int Processors)
{
    /// <summary>
    /// Whether Windows would not report the background's own figures. A Windows without
    /// <c>PROCESS_MEMORY_COUNTERS_EX2</c> reports no process, and the page then says that the figures are not
    /// measured, and never zero.
    /// </summary>
    public bool Unreadable { get; init; }
}

/// <summary>
/// The memory that only BrowserAI's processes hold, in four parts. A browser server's part includes its
/// console host, and the connections are the relays, one per conversation.
/// </summary>
internal sealed record UsageMemory(long Browsers, long BrowserServers, long Background, long Connections)
{
    public static UsageMemory None { get; } = new(0, 0, 0, 0);

    public long Total => Browsers + BrowserServers + Background + Connections;
}

/// <summary>
/// What one open session uses. The CPU is the share of this PC's processor between the last two readings,
/// from 0 to 1 over all cores, or <see langword="null"/> without a reading to compare with.
/// </summary>
internal sealed record SessionUsage(double? Cpu, long BrowserBytes, long ServerBytes)
{
    public long OwnBytes => BrowserBytes + ServerBytes;
}

/// <summary>One reading on the charts, with the CPU as in <see cref="SessionUsage"/> and the own memory of all four parts.</summary>
internal readonly record struct UsagePoint(DateTimeOffset At, double? Cpu, long OwnBytes);

/// <summary>What the page draws of the CPU and memory of BrowserAI's own processes.</summary>
/// <remarks>
/// <para>
/// A process's own memory is its private working set, which no other process holds, so adding those up counts
/// nothing twice. Windows says how much of a process's memory is shared and not with whom, so shared memory
/// cannot be added up. The page shows the largest that any one process holds, as an estimate, with
/// <i>about</i>.
/// </para>
/// <para>
/// CPU is what was used between two readings, as a share of the whole PC's processor. A first reading has none, and
/// neither has one that comes later than the window after the one before, or after one that Windows would not give.
/// </para>
/// </remarks>
internal sealed record PageUsage
{
    public required DateTimeOffset At { get; init; }

    /// <summary>The CPU of all of BrowserAI's processes, as in <see cref="SessionUsage"/>.</summary>
    public double? Cpu { get; init; }

    public UsageMemory Own { get; init; } = UsageMemory.None;

    /// <summary>The largest shared memory that any one of BrowserAI's processes holds.</summary>
    public long Shared { get; init; }

    /// <summary>Each open session's figures, by its opaque name.</summary>
    public IReadOnlyDictionary<string, SessionUsage> Sessions { get; init; } = new Dictionary<string, SessionUsage>(StringComparer.Ordinal);

    /// <summary>The readings of the last window, oldest first, the newest among them.</summary>
    public IReadOnlyList<UsagePoint> History { get; init; } = [];

    /// <summary>The reading these figures come from, with which the next one is compared.</summary>
    public UsageReading? Reading { get; init; }

    /// <summary>Whether Windows would not report the figures (<see cref="UsageReading.Unreadable"/>).</summary>
    public bool Unreadable { get; init; }

    /// <summary>
    /// The same figures with their moment moved, and every point of the charts along with it. The PC's clock can have been
    /// set since they were read, and this puts them as far back from now as they are.
    /// </summary>
    public PageUsage MovedTo(DateTimeOffset at) => this with { At = at, History = [.. History.Select(point => point with { At = point.At + (at - At) })] };

    /// <summary>The figures after one more reading; <paramref name="window"/> is how far back the charts reach.</summary>
    public static PageUsage Next(PageUsage? before, UsageReading reading, DateTimeOffset at, TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(reading);

        // A relay stands in a reading twice while its lost connection still ends and it has dialled again.
        reading = reading with { Relays = [.. reading.Relays.DistinctBy(static relay => (relay.ProcessId, relay.CreatedFileTime))] };

        // A reading that Windows would not give says zero of everything, and the next one would count each process
        // from its start.
        var previous = before is { Unreadable: true } ? null : before?.Reading;
        var elapsed = before is null ? TimeSpan.Zero : at - before.At;
        var compared = previous is not null && elapsed > TimeSpan.Zero && elapsed <= window;
        var processors = Math.Max(1, reading.Processors);

        double? shareOf(long ticks) => compared ? Math.Clamp(ticks / (double)elapsed.Ticks / processors, 0, 1) : null;

        var relaysBefore = previous?.Relays.ToDictionary(static relay => (relay.ProcessId, relay.CreatedFileTime), static relay => relay.Counters.CpuTicks) ?? [];
        var sessionsBefore = previous?.Sessions.ToDictionary(static session => session.Id, StringComparer.Ordinal) ?? [];

        var background = Added(reading.Background.CpuTicks, previous?.Background.CpuTicks);
        var sessions = new Dictionary<string, SessionUsage>(StringComparer.Ordinal);
        var used = background;

        // A relay that was there already at the reading before, and not in it, had lost its connection. What it used
        // since is not known, and everything it used since its start would be a peak that never was.
        var began = before?.At.ToFileTime() ?? 0;

        foreach (var relay in reading.Relays)
        {
            used += relaysBefore.TryGetValue((relay.ProcessId, relay.CreatedFileTime), out var ticks) ? Added(relay.Counters.CpuTicks, ticks)
                : relay.CreatedFileTime < began ? 0
                : relay.Counters.CpuTicks;
        }

        foreach (var session in reading.Sessions)
        {
            var added = Added(session.CpuTicks, sessionsBefore.TryGetValue(session.Id, out var last) && ReferenceEquals(last.Job, session.Job) ? last.CpuTicks : null);

            used += added;
            sessions[session.Id] = new SessionUsage(shareOf(added), session.BrowserBytes, session.ServerBytes);
        }

        var own = new UsageMemory(
            reading.Sessions.Sum(static session => session.BrowserBytes),
            reading.Sessions.Sum(static session => session.ServerBytes),
            reading.Background.OwnBytes,
            reading.Relays.Sum(static relay => relay.Counters.OwnBytes));

        var shared = Math.Max(
            reading.Background.SharedBytes,
            Math.Max(
                reading.Relays.Select(static relay => relay.Counters.SharedBytes).DefaultIfEmpty().Max(),
                reading.Sessions.Select(static session => session.SharedBytes).DefaultIfEmpty().Max()));

        var cpu = shareOf(used);
        var since = at - window;

        return new PageUsage
        {
            At = at,
            Cpu = cpu,
            Own = own,
            Shared = shared,
            Sessions = sessions,
            History = reading.Unreadable
                ? []
                : [.. (before?.History ?? []).Where(point => point.At > since && point.At < at), new UsagePoint(at, cpu, own.Total)],
            Reading = reading,
            Unreadable = reading.Unreadable,
        };
    }

    /// <summary>
    /// The CPU time added since the reading before. A job that the reading before did not see counts from its start, and
    /// so does one whose time went down, which is a new one under an old name.
    /// </summary>
    private static long Added(long now, long? before) => before is { } then && now >= then ? now - then : now;
}
