// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Logging;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The processes this harness started, written to a file, so that the next run can end what a
/// killed run left behind.
/// </summary>
/// <remarks>
/// <para>
/// A row names a process and its owner, each by pid and creation time and never by image
/// name. The owner is the process that started it and holds the job around it. A process is
/// ended only when its owner is gone: without that check, a second harness would kill the
/// browsers of a run that is still going.
/// </para>
/// <para>
/// Only processes the harness itself starts are recorded. Their children are contained by the
/// job object. One gap is open: the pass rewrites the file, and a row that another process
/// appends in that same instant is lost.
/// </para>
/// </remarks>
internal static class SpawnRecord
{
    /// <summary>The log category of what the pass ended, so that one search finds all of it.</summary>
    private const string AnnouncementCategory = "BrowserAI.Tests.SpawnRecordReclaim";

    /// <summary>Guards the file within this process. A semaphore, because a lock cannot be held across an await.</summary>
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>This process, as the owner in every row it writes. A creation time of 0 means it could not be read.</summary>
    private static readonly Identity Self = new(Environment.ProcessId, OwnCreationTimeOrZero());

    /// <summary>
    /// <c>&lt;repo&gt;\.work\spawn-record.txt</c>. It lies outside the scratch root, because the
    /// sweep deletes that tree. A quick check has <c>quick-spawn-record.txt</c> beside it, so that its
    /// pass cannot lose a row of a gate that runs in the same checkout.
    /// </summary>
    public static string Path { get; } =
        System.IO.Path.Combine(RepositoryLayout.Root.FullName, ".work", QuickCheck.IsOn ? "quick-spawn-record.txt" : "spawn-record.txt");

    /// <summary>
    /// Records a process this run started. It never fails a test. When this process cannot read
    /// its own creation time it records nothing, because its rows would look as if their owner
    /// had gone.
    /// </summary>
    public static async Task AddAsync(int processId)
    {
        if (Self.Created is 0)
        {
            return;
        }

        try
        {
            var subject = new Identity(processId, ProcessIdentity.CreationTimeOf(processId));

            await Gate.WaitAsync();

            try
            {
                _ = Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                await File.AppendAllTextAsync(Path, Row(subject) + Environment.NewLine);
            }
            finally
            {
                _ = Gate.Release();
            }
        }
#pragma warning disable CA1031 // Bookkeeping never fails a test.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>
    /// Ends every recorded process whose owner is gone and that is still the same process, keeps
    /// the rows of living owners, and returns one line for each row. A row it cannot read is
    /// reported and dropped.
    /// </summary>
    public static async Task<List<string>> ReclaimAsync(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var report = new List<string>();
        var kept = new List<string>();
        var ended = new List<(Identity Subject, Identity Owner)>();

        await Gate.WaitAsync();

        try
        {
            if (!File.Exists(path))
            {
                return report;
            }

            foreach (var line in await ReadOrNothingAsync(path))
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                if (Parse(line) is not var (subject, owner))
                {
                    report.Add($"ignored {line.Trim()}: not a row this pass can read");
                    continue;
                }

                if (OwnerIsStillHere(owner))
                {
                    kept.Add(line);
                    report.Add($"left alone {subject}: its owner {owner} is still running");
                    continue;
                }

                if (!ProcessIdentity.IsAlive(subject.ProcessId, subject.Created))
                {
                    report.Add($"skipped {subject}: not that process any more");
                    continue;
                }

                try
                {
                    ProcessIdentity.Terminate(subject.ProcessId, subject.Created);

                    // Recorded right after the call that did not throw, because the log line says that this
                    // pass gave the process its exit code. That is also true of one that has not gone yet.
                    ended.Add((subject, owner));

                    // Waited for, because the sweep deletes the process's folder next and would otherwise
                    // report a locked file as the cause.
                    report.Add(await ProcessIdentity.WaitUntilGoneAsync(subject.ProcessId, subject.Created, TestDefaults.ProcessHang)
                        ? $"terminated {subject}: left over from a previous run owned by {owner}"
                        : $"could not terminate {subject}: it was asked to exit and has not");
                }
#pragma warning disable CA1031 // Reported and not thrown: the run has not started yet.
                catch (Exception failure)
#pragma warning restore CA1031
                {
                    report.Add($"could not terminate {subject}: {failure.Message}");
                }
            }

            await TryRewriteAsync(path, kept);
        }
        finally
        {
            _ = Gate.Release();
        }

        // Outside the gate, because writing the machine's log can take a while.
        Announce(path, ended);

        return report;
    }

    /// <summary>
    /// Writes what the pass ended to the machine's process log, which is where somebody looks
    /// who finds a process gone with exit code 1. It writes nothing when it ended nothing, and it
    /// never fails a run.
    /// </summary>
    private static void Announce(string path, List<(Identity Subject, Identity Owner)> ended)
    {
        if (ended.Count is 0)
        {
            return;
        }

        try
        {
            using var log = ProcessLog.Create(BrowserAiPaths.Real, LogLevel.Information);
            var logger = log.Factory.CreateLogger(AnnouncementCategory);

            foreach (var (subject, owner) in ended)
            {
                ReclaimAnnouncement.Ended(
                    logger,
                    subject.ToString(),
                    ProcessIdentity.TerminationExitCode,
                    owner.ToString(),
                    path);
            }
        }
#pragma warning disable CA1031 // A log line that cannot be written does not fail a run.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    private static bool OwnerIsStillHere(Identity owner) =>
        owner == Self || ProcessIdentity.IsAlive(owner.ProcessId, owner.Created);

    private static long OwnCreationTimeOrZero()
    {
        try
        {
            return ProcessIdentity.CreationTimeOf(Environment.ProcessId);
        }
#pragma warning disable CA1031 // A process that cannot name itself records nothing.
        catch (Exception)
#pragma warning restore CA1031
        {
            return 0;
        }
    }

    private static string Row(Identity subject) => $"{subject} {Self}";

    private static (Identity Subject, Identity Owner)? Parse(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return parts.Length is 2 && Identity.Parse(parts[0]) is { } subject && Identity.Parse(parts[1]) is { } owner
            ? (subject, owner)
            : null;
    }

    private static async Task<string[]> ReadOrNothingAsync(string path)
    {
        try
        {
            return await File.ReadAllLinesAsync(path);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// Writes back the rows the pass left alone. Emptying the file would also drop the rows of a
    /// living run, and nothing would know its processes if it were killed later.
    /// </summary>
    private static async Task TryRewriteAsync(string path, List<string> kept)
    {
        try
        {
            await File.WriteAllTextAsync(
                path,
                kept.Count is 0 ? string.Empty : string.Join(Environment.NewLine, kept) + Environment.NewLine);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// A process, written as <c>pid@createdFileTime</c>, the same as in the process log.
    /// </summary>
    private readonly record struct Identity(int ProcessId, long Created)
    {
        /// <summary>Reads a process back from its text, or <see langword="null"/> when it is none.</summary>
        public static Identity? Parse(string text)
        {
            var at = text.IndexOf('@', StringComparison.Ordinal);

            return at > 0
                && int.TryParse(text.AsSpan(..at), NumberStyles.Integer, CultureInfo.InvariantCulture, out var processId)
                && long.TryParse(text.AsSpan((at + 1)..), NumberStyles.Integer, CultureInfo.InvariantCulture, out var created)
                && processId > 0
                    ? new Identity(processId, created)
                    : null;
        }

        /// <inheritdoc />
        public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{ProcessId}@{Created}");
    }
}

/// <summary>The record the pass writes to the process log.</summary>
internal static partial class ReclaimAnnouncement
{
    /// <summary>One process the pass ended. A warning, because it means that a run was killed and something outlived it.</summary>
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Warning,
        Message = "The test harness's spawn-record reclaim terminated {Subject} with exit code {ExitCode}, because its owner {Owner} is no longer running. The row was in {Record}.")]
    public static partial void Ended(ILogger logger, string subject, int exitCode, string owner, string record);
}
