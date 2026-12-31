// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Protocol;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A job object that the suite owns, so that a failed test leaves no process behind. Closing it
/// ends every process in it.
/// </summary>
/// <remarks>
/// It also puts the code under test inside the job of another process. An MCP client that starts
/// BrowserAI through Node does the same, so containment has to work in nested jobs.
/// </remarks>
/// <param name="isShared">
/// Whether every test uses what it starts. The first test that comes by starts that one, and its mark says
/// nothing about it.
/// </param>
internal sealed class JobObjectScope(bool isShared = false) : IDisposable
{
    /// <summary>
    /// How long <see cref="SaidByAsync"/> waits for the streams to end when its caller does not say. It can
    /// run out for good reason: a grandchild that inherited the pipe keeps it open.
    /// </summary>
    private static readonly TimeSpan DrainPatience = TimeSpan.FromSeconds(10);

    private readonly List<LaunchedProcess> _started = [];
    private readonly ConcurrentDictionary<int, StringBuilder> _said = [];
    private readonly ConcurrentDictionary<int, Task[]> _drains = [];

    /// <summary>The job itself, for a test of what asks about one.</summary>
    public JobObject Job { get; } = JobObject.CreateKillOnClose();

    /// <summary>Starts a process in this job. The scope owns it.</summary>
    public async Task<LaunchedProcess> LaunchAsync(string command, string workingDirectory, params string[] arguments) =>
        await LaunchWithAsync(command, workingDirectory, ChildEnvironment.Build(), arguments);

    /// <summary>
    /// Starts a process in this job with exactly this environment. A caller that wants to change
    /// one variable passes the result of <see cref="ChildEnvironment.Build"/> with that change.
    /// The test's mark has to allow a shell or a compiler, as <see cref="ChildRunner"/> asks too.
    /// </summary>
    public async Task<LaunchedProcess> LaunchWithAsync(string command, string workingDirectory, IReadOnlyDictionary<string, string> environment, params string[] arguments)
    {
        if (!isShared)
        {
            SuiteRings.HoldACommand(command);
        }

        var process = await JobLauncher.Start(Job, command, arguments, workingDirectory, environment);
        _started.Add(process);

        // If this run is killed, the next run finds this process by the record.
        await SpawnRecord.AddAsync(process.Id);

        // Read, because a child whose pipe is full stops. Kept, because what a browser wrote before
        // it died is often the only thing that says why.
        var said = _said.GetOrAdd(process.Id, _ => new StringBuilder());

        // The tasks are kept so that SaidByAsync can wait for them. On a busy thread pool a read
        // may not have started yet, and the child would seem to have written nothing.
        _drains[process.Id] = [Drain(process.StandardOutput, said), Drain(process.StandardError, said)];

        return process;
    }

    /// <summary>
    /// Everything that a process of this scope has written to its two streams, or a note that there
    /// was nothing. Assert only on what a program of this repository says: what a browser writes to stderr
    /// changes between versions.
    /// </summary>
    /// <param name="processId">The process.</param>
    /// <param name="patience">
    /// How long to wait for both streams to end. A test that asserts on what comes back gives a limit that finds a
    /// hang, because without one a slow read gives a part of the text and does not say so.
    /// </param>
    /// <param name="lastLine">
    /// What the process says last, or <see langword="null"/>. With it the wait also ends once that is there and the
    /// streams have had the ordinary time to end, for a process whose pipe a child of its own can keep open.
    /// </param>
    public async Task<string> SaidByAsync(int processId, TimeSpan? patience = null, string? lastLine = null)
    {
        if (!_said.TryGetValue(processId, out var said))
        {
            return "<this scope never started that pid>";
        }

        // A pipe keeps what was written after the writer has gone, so a child that died can still
        // be read here.
        var drained = false;
        var limit = patience ?? DrainPatience;

        if (_drains.TryGetValue(processId, out var drains))
        {
            var waited = Stopwatch.StartNew();
            var ended = Task.WhenAll(drains);

            // Not in time is said below, so that it does not look as if the child wrote nothing.
            _ = await Waits.WaitForAsync(() => ended.IsCompleted || (waited.Elapsed >= DrainPatience && saysItsLastLine()), limit);
            drained = ended.IsCompleted;

            // A part of the text looks like all of it.
            if (!drained)
            {
                Patience.Say($"process {processId.ToString(CultureInfo.InvariantCulture)} had not closed its two streams after {Patience.Seconds(waited.Elapsed)}, so what it said can be cut off");
            }
        }

        lock (said)
        {
            if (said.Length is not 0)
            {
                return said.ToString();
            }

            // Two kinds of nothing: a child that wrote nothing, and a read that has not finished.
            return drained
                ? "<it wrote nothing to either stream, and both pipes reached end-of-file>"
                : $"<nothing captured, and the drains had NOT reached end-of-file after {limit.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)}s: this is the harness's reading, not the child's silence>";
        }

        bool saysItsLastLine()
        {
            lock (said)
            {
                return lastLine is not null && said.ToString().Contains(lastLine, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>
    /// Reads the report of a process of this scope. One that ended without it fails at once, with its exit code and
    /// what it said.
    /// </summary>
    public Task<JsonNode> ReportOfAsync(LaunchedProcess process, string path, TimeSpan patience)
    {
        ArgumentNullException.ThrowIfNull(process);

        return ProbeReport.ReadAsync(path, patience, async () => process.HasExited
            ? $"It ended with exit code {process.TryReadExitCode()?.ToString(CultureInfo.InvariantCulture) ?? "<not readable>"} and said: {await SaidByAsync(process.Id)}"
            : null);
    }

    /// <summary>Every process that Windows says is in this job now.</summary>
    public IReadOnlyList<int> ProcessIds() => Job.ProcessIds();

    /// <inheritdoc />
    public void Dispose()
    {
        // The job first: its close is what ends the processes. Disposing the process objects only
        // closes handles.
        Job.Dispose();

        foreach (var process in _started)
        {
            process.Dispose();
        }

        _started.Clear();
    }

    private static Task Drain(Stream stream, StringBuilder said) =>
        Task.Run(async () =>
        {
            var buffer = new byte[4096];

            try
            {
                int read;

                while ((read = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                {
                    var text = Encoding.UTF8.GetString(buffer, 0, read);

                    lock (said)
                    {
                        // Capped, to keep a failure message readable. The first lines say why
                        // something did not start.
                        if (said.Length < 16 * 1024)
                        {
                            _ = said.Append(text);
                        }
                    }
                }
            }
#pragma warning disable CA1031 // The stream closing under a read in flight is how this loop normally ends.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        });
}
