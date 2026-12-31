// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Text;
using BrowserAI.Background;
using BrowserAI.Hosting;
using BrowserAI.Interop;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The background a published relay of the suite talks to. A build that is not installed
/// starts none itself, so the harness starts one in the relay's own job, and closing the job
/// ends both with every browser. Each relay gets a pipe of its own: the tests share one data
/// root, and one background for all would end with the first test that finished.
/// </summary>
internal static class PublishedBackground
{
    /// <summary>How long a started background may take to open its pipe and write its record: a hang detector.</summary>
    public static TimeSpan StartBound => TestDefaults.ProcessHang;

    /// <summary>A pipe no other background of this run uses.</summary>
    public static string NewPipeName() =>
        $"{BackgroundPipe.NamePrefix}suite-{Environment.ProcessId}-{Guid.NewGuid():N}";

    /// <summary>Whether this command is a published relay that needs a background started beside it.</summary>
    public static bool IsAPublishedRelay(string command, IReadOnlyList<string> arguments) =>
        string.Equals(Path.GetFullPath(command), Path.GetFullPath(PublishedSlice.Executable), StringComparison.OrdinalIgnoreCase)
        && arguments.Contains(Program.McpArgument, StringComparer.Ordinal)
        && !arguments.Contains(BackgroundPipe.PipeArgument, StringComparer.Ordinal);

    /// <summary>Starts a background in the relay's job and waits until it is ready.</summary>
    public static async Task<LaunchedProcess> StartAsync(
        JobObject job,
        string workingDirectory,
        IReadOnlyDictionary<string, string> environment,
        string pipe,
        IReadOnlyList<string> relayArguments) =>
        (await StartAsync(job, workingDirectory, environment, pipe, relayArguments, standardError: null)).Process;

    /// <summary>
    /// The same, and keeps what the background writes to stderr in
    /// <paramref name="standardError"/>, each line with the moment it was read when
    /// <paramref name="stampEachLine"/> is set. The returned pump ends when every holder of the
    /// write end has gone.
    /// </summary>
    /// <remarks>
    /// Both streams are always read: the console logger blocks once its queue is full, and an
    /// unread pipe holds only a few KiB, so a background nobody reads stops on its own logging.
    /// It waits for the pipe and for the record, because the background takes its pipe first. A
    /// relay that connects in between finds no record and says that no background runs.
    /// </remarks>
    public static async Task<(LaunchedProcess Process, Task StandardErrorPump)> StartAsync(
        JobObject job,
        string workingDirectory,
        IReadOnlyDictionary<string, string> environment,
        string pipe,
        IReadOnlyList<string> relayArguments,
        StringBuilder? standardError,
        bool stampEachLine = false)
    {
        PublishedSlice.EnsureFresh();

        List<string> arguments = [Program.BackgroundArgument, BackgroundPipe.PipeArgument, pipe];

        if (StartArguments.ValueOf(relayArguments, Program.DataRootArgument) is { Length: > 0 } root)
        {
            arguments.AddRange([Program.DataRootArgument, root]);
        }

        // Scratch homes for every AI app: a build that is not installed passes these folders to
        // RegisterAI, and without them the page would read the person's own apps.
        arguments.AddRange((await HomesAsync()).Homes.Arguments);

        var background = await JobLauncher.Start(job, PublishedSlice.Executable, arguments, workingDirectory, environment);

        _ = PumpAsync(background.StandardOutput, into: null, stamp: false);
        var standardErrorPump = PumpAsync(background.StandardError, standardError, stampEachLine);

        var record = RecordFor(relayArguments, pipe);
        var created = ProcessIdentity.CreationTimeOf(background.Id);
        var waited = Stopwatch.StartNew();

        while (!PipeState.HasFreeInstanceNow(pipe) || !await NamesAsync(record, background.Id, created))
        {
            if (background.HasExited)
            {
                throw new InvalidOperationException(
                    $"The published background (pid {background.Id}) ended with {background.TryReadExitCode()} before it opened {pipe} and wrote its record. Its log is under the data root's logs folder.");
            }

            if (waited.Elapsed > StartBound)
            {
                throw new InvalidOperationException(
                    $"The published background (pid {background.Id}) had not both opened {pipe} and written its record at {record} within {StartBound}: "
                    + $"the pipe {(PipeState.HasFreeInstanceNow(pipe) ? "has" : "has no")} free instance, and the record {(await NamesAsync(record, background.Id, created) ? "names it" : "does not name it")}.");
            }

            await Task.Delay(25);
        }

        Patience.WaitedFor("the start of a published background, up to its pipe and its record", waited.Elapsed);

        return (background, standardErrorPump);
    }

    /// <summary>The scratch folders for the AI apps' settings, made once per run.</summary>
    public static Task<ScratchHomes> HomesAsync() => Homes.Value;

    private static readonly Lazy<Task<ScratchHomes>> Homes = new(MakeHomesAsync);

    private static async Task<ScratchHomes> MakeHomesAsync() =>
        await ScratchHomes.CreateAsync(Path.Combine(await ScratchRoot.PathAsync(), "app-homes"));

    /// <summary>Whether the record names this process as a background that has not ended.</summary>
    private static async Task<bool> NamesAsync(string record, int processId, long created) =>
        await BackgroundRecord.ReadAsync(record) is { Ended: null } state
            && state.ProcessId == processId
            && state.CreatedFileTime == created;

    /// <summary>Reads a stream line by line to its end, and keeps the lines when asked to.</summary>
    private static async Task PumpAsync(Stream stream, StringBuilder? into, bool stamp)
    {
        try
        {
            using var reader = new StreamReader(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (into is not null)
                {
                    var kept = stamp ? DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture) + " " + line : line;

                    lock (into)
                    {
                        _ = into.AppendLine(kept);
                    }
                }
            }
        }
        catch (Exception failure) when (failure is IOException or ObjectDisposedException)
        {
            // The launched process was disposed first, which closes the pipe under the read.
        }
    }

    /// <summary>The record a background on this pipe keeps, under the data root the relay's arguments name.</summary>
    public static string RecordFor(IReadOnlyList<string> relayArguments, string pipe)
    {
        var root = StartArguments.ValueOf(relayArguments, Program.DataRootArgument) ?? LocalAppDataPaths.Default;

        return BackgroundRecord.PathFor(root, pipe);
    }
}
