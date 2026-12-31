// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using BrowserAI.Interop;

namespace BrowserAI.Registration;

/// <summary>The RegisterAI.exe of an install, started directly and never through a shell.</summary>
/// <param name="executable">The tool's full path.</param>
/// <param name="environment">
/// Variables every run gets on top of this process's own, or <see langword="null"/>: the settings
/// folders of the AI apps that this process was handed (<see cref="AppHomes.ToolFor"/>).
/// </param>
/// <remarks>
/// Both pipes are read as UTF-8, which RegisterAI writes whatever the console's code page is:
/// decoded with the code page, a profile path that is not ASCII would become another path. It never
/// reads stdin, so that is closed.
/// </remarks>
internal sealed class RegisterAiTool(string executable, IReadOnlyDictionary<string, string>? environment = null) : IRegisterAi
{
    /// <summary>The executable's file name.</summary>
    public const string FileName = "RegisterAI.exe";

    /// <summary>The folder it is in, under the payload.</summary>
    public const string FolderName = "registerai";

    /// <summary>The runs of this process that are under way, by pid.</summary>
    private static readonly ConcurrentDictionary<int, RegisterAiTool> UnderWay = new();

    /// <summary>
    /// One gate for each RegisterAI, by its path. It is held while a run of that file starts and is put on the
    /// list, while it leaves the list with its handle, and while a pass looks for the runs of other processes.
    /// Never held while a run is waited for.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Windows lists a new process before its pid can be on the list. A pass that looked in between
    /// would take this process's own run for another BrowserAI's, and wait for nothing.
    /// </para>
    /// <para>
    /// A look is for the runs of one install's file, so a start of another install's has no part in it. With one gate
    /// for all, a pass would also wait for each of those starts, which a busy PC can make last seconds.
    /// </para>
    /// </remarks>
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Listings = new(StringComparer.OrdinalIgnoreCase);

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <inheritdoc />
    public string Executable { get; } = executable;

    /// <summary>For the test suite: runs between a start and the moment the run is on the list.</summary>
    internal Func<Task>? BeforeListed { get; init; }

    /// <summary>For the test suite: gets an ended run's wait for its turn to leave the list.</summary>
    internal Action<Task>? WhenLeaving { get; init; }

    /// <summary>For the test suite: runs after each part of a run's output that was read and kept.</summary>
    internal Action? WhenRead { get; init; }

    /// <summary>
    /// What measures how much of a run's budget is left once it has started, and once it has ended. The test suite gives a
    /// clock that it moves itself.
    /// </summary>
    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>
    /// How a run's end is waited for: the run, and how long. The test suite gives its own, to see how long that is.
    /// </summary>
    internal Func<LaunchedProcess, TimeSpan, Task<bool>> WaitForTheEnd { get; init; } = static (run, wait) => run.WaitForExitAsync(wait);

    /// <summary>The tool an install ships, beside the image that is running.</summary>
    /// <remarks>
    /// An image without a folder gives a relative path, which <see cref="RunAsync"/> refuses as not
    /// there, so nothing is looked for in the working directory or on PATH.
    /// </remarks>
    public static RegisterAiTool Beside(string? imagePath) =>
        new(imagePath is { Length: > 0 } && Path.GetDirectoryName(imagePath) is { Length: > 0 } folder
            ? Path.Combine(folder, "payload", FolderName, FileName)
            : Path.Combine("payload", FolderName, FileName));

    /// <summary>
    /// Where an install's RegisterAI is: the file <see cref="Beside"/> gives for that install's own
    /// executable.
    /// </summary>
    public static string In(string installRoot) =>
        Path.Combine(installRoot, RegistrationTarget.CurrentDirectoryName, "payload", FolderName, FileName);

    /// <summary>
    /// Whether a run under way was started by this process. The caller holds the process open, so that
    /// the pid still names it.
    /// </summary>
    public static bool StartedByThisProcess(int processId) => UnderWay.ContainsKey(processId);

    /// <summary>
    /// The runs of an install's RegisterAI that another process started, each held open. The caller
    /// owns them.
    /// </summary>
    public static async Task<IReadOnlyList<HeldProcess>> HoldRunsOfOthersAsync(string installRoot, CancellationToken cancellationToken)
    {
        var executable = In(installRoot);
        var listing = ListingOf(executable);

        await listing.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var others = new List<HeldProcess>();

            foreach (var run in BrowserProcesses.HoldRunning(executable))
            {
                if (StartedByThisProcess(run.ProcessId))
                {
                    run.Dispose();
                }
                else
                {
                    others.Add(run);
                }
            }

            return others;
        }
        finally
        {
            _ = listing.Release();
        }
    }

    /// <inheritdoc />
    public async Task<ToolRun> RunAsync(IReadOnlyList<string> arguments, TimeSpan budget)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        // A path that is not fully qualified would be looked for in the working directory, so it is refused
        // the way a missing file is.
        if (!Path.IsPathFullyQualified(Executable) || !File.Exists(Executable))
        {
            return new ToolRun(null, string.Empty, string.Empty, TimedOut: false, $"'{Executable}' is not there");
        }

        return await RunAndReadAsync(arguments, budget).ConfigureAwait(false);
    }

    private async Task<ToolRun> RunAndReadAsync(IReadOnlyList<string> arguments, TimeSpan budget)
    {
        // This process's environment, with the run's own variables on top.
        var block = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string name && entry.Value is string value)
            {
                block[name] = value;
            }
        }

        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            block[name] = value;
        }

        LaunchedProcess? process = null;
        var started = new StrongBox<long>();
        var listing = ListingOf(Executable);

        try
        {
            try
            {
                // Outside any job, because what an AI app starts during the run, such as its own updater, has to
                // keep running after RegisterAI has gone. Not through Process.Start, whose pipes are synchronous,
                // so that each read would hold a thread for the whole run.
                process = await StartListedAsync(arguments, block, listing, started).ConfigureAwait(false);
            }
            catch (System.ComponentModel.Win32Exception failure)
            {
                return new ToolRun(null, string.Empty, string.Empty, TimedOut: false, failure.Message);
            }

            await process.StandardInput.DisposeAsync().ConfigureAwait(false);

            // Each pipe's text is kept as it arrives. A process that inherited a pipe and outlives RegisterAI
            // holds it open, so a read to the end may never end.
            var output = new PipeText(process.StandardOutput, WhenRead);
            var error = new PipeText(process.StandardError);
            var timedOut = false;

            // What the start took is no longer there for the run: Windows can take seconds over it on a busy PC, and a
            // hook has no time beyond the budget.
            if (!await WaitForTheEnd(process, LeftOf(budget, Clock.GetElapsedTime(started.Value))).ConfigureAwait(false))
            {
                timedOut = true;

                // The process this runner started, by its own handle.
                _ = process.TryTerminate();
            }

            // The wait for the pipes is bounded for the same reason, for both together, and by what is left of
            // the budget: a hook has no time beyond it.
            using var drain = new CancellationTokenSource(DrainFor(budget, Clock.GetElapsedTime(started.Value)), Clock);
            var said = await output.WithinAsync(drain.Token).ConfigureAwait(false);
            var complained = await error.WithinAsync(drain.Token).ConfigureAwait(false);

            return timedOut
                ? new ToolRun(null, said, complained, TimedOut: true, null)
                : new ToolRun(process.TryReadExitCode(), said, complained, TimedOut: false, null);
        }
        finally
        {
            // Off the list and its handle closed, as one step to a pass that looks.
            var turn = listing.WaitAsync();
            WhenLeaving?.Invoke(turn);
            await turn.ConfigureAwait(false);

            try
            {
                // Before the handle closes: until then the pid cannot name another process.
                NoLongerUnderWay(process?.Id);
            }
            finally
            {
                process?.Dispose();
                _ = listing.Release();
            }
        }
    }

    private static SemaphoreSlim ListingOf(string executable) => Listings.GetOrAdd(executable, static _ => new SemaphoreSlim(1, 1));

    /// <summary>Takes a run off the list of those under way, when there was one.</summary>
    private static void NoLongerUnderWay(int? processId)
    {
        if (processId is { } ended)
        {
            _ = UnderWay.TryRemove(ended, out _);
        }
    }

    /// <summary>
    /// Starts a run and puts it on the list of those under way, as one step to a pass that looks.
    /// </summary>
    /// <param name="arguments">The command line.</param>
    /// <param name="block">The run's environment.</param>
    /// <param name="listing">The gate of this RegisterAI's file.</param>
    /// <param name="started">
    /// Gets what <see cref="Clock"/> reads once the run may start: a wait for another run's start is not
    /// part of this run's time.
    /// </param>
    private async Task<LaunchedProcess> StartListedAsync(IReadOnlyList<string> arguments, Dictionary<string, string> block, SemaphoreSlim listing, StrongBox<long> started)
    {
        await listing.WaitAsync().ConfigureAwait(false);
        started.Value = Clock.GetTimestamp();

        try
        {
            var process = await JobLauncher.StartOutsideAnyJob(Executable, arguments, Path.GetDirectoryName(Executable)!, block).ConfigureAwait(false);

            if (BeforeListed is { } before)
            {
                await before().ConfigureAwait(false);
            }

            UnderWay[process.Id] = this;
            return process;
        }
        finally
        {
            _ = listing.Release();
        }
    }

    /// <summary>
    /// How long the two pipes may still be read once the run has ended or was stopped:
    /// <see cref="ProcessBounds.RegisterAiOutputDrain"/>, or what is left of the budget when that is less.
    /// </summary>
    internal static TimeSpan DrainFor(TimeSpan budget, TimeSpan elapsed)
    {
        var left = LeftOf(budget, elapsed);

        return left < ProcessBounds.RegisterAiOutputDrain ? left : ProcessBounds.RegisterAiOutputDrain;
    }

    /// <summary>What is left of a budget, and never less than nothing.</summary>
    private static TimeSpan LeftOf(TimeSpan budget, TimeSpan elapsed) => budget > elapsed ? budget - elapsed : TimeSpan.Zero;

    /// <summary>One pipe, read to its end without holding a thread, its text kept as it arrives.</summary>
    private sealed class PipeText
    {
        private readonly StringBuilder _text = new();
        private readonly Lock _gate = new();
        private readonly Task _reading;

        /// <summary>Starts reading a pipe, which has to be overlapped at this end.</summary>
        public PipeText(Stream pipe, Action? whenRead = null) => _reading = DrainAsync(pipe, whenRead);

        /// <summary>
        /// The text read by the time the token is cancelled, or all of it when the pipe ended first. A read
        /// that is still pending holds no thread and ends with the pipe.
        /// </summary>
        public async Task<string> WithinAsync(CancellationToken cancellationToken)
        {
            try
            {
                await _reading.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The bound ran out first: what was read is the answer.
            }

            lock (_gate)
            {
                return _text.ToString();
            }
        }

        private async Task DrainAsync(Stream pipe, Action? whenRead)
        {
            var decoder = Utf8.GetDecoder();
            var bytes = new byte[4096];
            var characters = new char[Utf8.GetMaxCharCount(bytes.Length)];

            try
            {
                int read;

                while ((read = await pipe.ReadAsync(bytes).ConfigureAwait(false)) > 0)
                {
                    var decoded = decoder.GetChars(bytes, 0, read, characters, 0, flush: false);

                    lock (_gate)
                    {
                        _ = _text.Append(characters, 0, decoded);
                    }

                    whenRead?.Invoke();
                }
            }
#pragma warning disable CA1031 // A pipe disposed under its reader ends the read, and nothing may escape from here.
            catch (Exception)
#pragma warning restore CA1031
            {
                // What was read is kept.
            }
        }
    }
}
