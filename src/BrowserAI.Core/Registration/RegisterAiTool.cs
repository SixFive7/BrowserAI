// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Globalization;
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

    /// <summary>
    /// What a hook has left for the run at this moment (<see cref="RegistrationBudget.RunLeftAfter"/>), or
    /// <see langword="null"/> outside a hook, where a run gets its whole budget from its start on.
    /// </summary>
    /// <remarks>
    /// Seconds can go by before Windows has started the program, on a busy PC. Outside a hook they cost the run nothing: a
    /// RegisterAI that is stopped before its own limit cannot say which app was slow. In a hook they do, because Velopack
    /// ends the hook at a fixed moment.
    /// </remarks>
    public Func<TimeSpan>? HookLeft { get; init; }

    /// <summary>
    /// Starts the program: its path, what gives its arguments right before Windows is asked, its folder and its
    /// environment. The test suite gives its own, to let time go by there.
    /// </summary>
    internal Func<string, Func<IReadOnlyList<string>>, string, IReadOnlyDictionary<string, string>, Task<LaunchedProcess>> Start { get; init; } = JobLauncher.StartOutsideAnyJob;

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
    /// An image without a folder gives a relative path, which <see cref="RunAsync(IReadOnlyList{string}, TimeSpan)"/> refuses as not
    /// there, so nothing is looked for in the working directory or on PATH.
    /// </remarks>
    /// <param name="imagePath">The running image.</param>
    /// <param name="hookLeft">What the hook that runs it has left (<see cref="HookLeft"/>), or <see langword="null"/> outside a hook.</param>
    public static RegisterAiTool Beside(string? imagePath, Func<TimeSpan>? hookLeft = null) =>
        new(imagePath is { Length: > 0 } && Path.GetDirectoryName(imagePath) is { Length: > 0 } folder
            ? Path.Combine(folder, "payload", FolderName, FileName)
            : Path.Combine("payload", FolderName, FileName))
        {
            HookLeft = hookLeft,
        };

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
    public Task<ToolRun> RunAsync(IReadOnlyList<string> arguments, TimeSpan budget) => RunAsync(arguments, budget, static () => null);

    /// <inheritdoc />
    /// <remarks>Asked after the wait for the starts ahead of this one, which can take seconds on an overloaded PC.</remarks>
    public async Task<ToolRun> RunAsync(IReadOnlyList<string> arguments, TimeSpan budget, Func<string?> stopped)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(stopped);

        // A path that is not fully qualified would be looked for in the working directory, so it is refused
        // the way a missing file is.
        if (!Path.IsPathFullyQualified(Executable) || !File.Exists(Executable))
        {
            return new ToolRun(null, string.Empty, string.Empty, TimedOut: false, $"'{Executable}' is not there");
        }

        return await RunAndReadAsync(arguments, budget, stopped).ConfigureAwait(false);
    }

    private async Task<ToolRun> RunAndReadAsync(IReadOnlyList<string> arguments, TimeSpan budget, Func<string?> stopped)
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
        long started;
        string? stop = null;
        var listing = ListingOf(Executable);

        try
        {
            try
            {
                // Outside any job, because what an AI app starts during the run, such as its own updater, has to
                // keep running after RegisterAI has gone. Not through Process.Start, whose pipes are synchronous,
                // so that each read would hold a thread for the whole run.
                process = await StartListedAsync(() => (stop = stopped()) is null ? InTheTimeLeft(arguments) : throw new OperationCanceledException(stop), block, listing).ConfigureAwait(false);
                started = Clock.GetTimestamp();
            }
            catch (OperationCanceledException) when (stop is not null)
            {
                return ToolRun.StoppedBy(stop);
            }
            catch (TimeoutException)
            {
                return new ToolRun(null, string.Empty, string.Empty, TimedOut: false, "the installer leaves no time for it any more");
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

            if (!await WaitForTheEnd(process, LeftFor(budget, started)).ConfigureAwait(false))
            {
                timedOut = true;

                // The process this runner started, by its own handle.
                _ = process.TryTerminate();
            }

            // The wait for the pipes is bounded for the same reason, for both together, and by what is left of
            // the budget: a hook has no time beyond it.
            using var drain = new CancellationTokenSource(DrainFor(LeftFor(budget, started)), Clock);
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
    /// <param name="arguments">Gives the command line, right before the start. What it throws ends the start.</param>
    /// <param name="block">The run's environment.</param>
    /// <param name="listing">The gate of this RegisterAI's file.</param>
    private async Task<LaunchedProcess> StartListedAsync(Func<IReadOnlyList<string>> arguments, Dictionary<string, string> block, SemaphoreSlim listing)
    {
        await listing.WaitAsync().ConfigureAwait(false);

        try
        {
            var process = await Start(Executable, arguments, Path.GetDirectoryName(Executable)!, block).ConfigureAwait(false);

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
    /// The arguments, with a <c>--timeout</c> that ends inside what the hook has left. Whoever made them did not know yet
    /// how long everything before the start would take.
    /// </summary>
    /// <exception cref="TimeoutException">Nothing is left that a run could use.</exception>
    private IReadOnlyList<string> InTheTimeLeft(IReadOnlyList<string> arguments)
    {
        if (HookLeft is not { } hook)
        {
            return arguments;
        }

        // Less the two seconds in which RegisterAI stops what it started and answers.
        var most = Math.Floor((hook() - (ProcessBounds.RegisterAiBudget - ProcessBounds.RegisterAiTimeout)).TotalSeconds);

        if (most < 1)
        {
            throw new TimeoutException();
        }

        List<string> told = [.. arguments];
        var timeout = told.IndexOf(McpRegistrar.TimeoutOption) + 1;

        // A describe starts no app and is given none.
        if (timeout > 0 && double.Parse(told[timeout], CultureInfo.InvariantCulture) > most)
        {
            told[timeout] = most.ToString("F0", CultureInfo.InvariantCulture);
        }

        return told;
    }

    /// <summary>What a run that has started may still take: of its own budget, and of the hook's time when there is a hook.</summary>
    private TimeSpan LeftFor(TimeSpan budget, long started)
    {
        var elapsed = Clock.GetElapsedTime(started);
        var left = budget > elapsed ? budget - elapsed : TimeSpan.Zero;

        return HookLeft?.Invoke() is { } hook && hook < left ? hook : left;
    }

    /// <summary>
    /// How long the two pipes may still be read once the run has ended or was stopped:
    /// <see cref="ProcessBounds.RegisterAiOutputDrain"/>, or what the run has left when that is less.
    /// </summary>
    internal static TimeSpan DrainFor(TimeSpan left) =>
        left < ProcessBounds.RegisterAiOutputDrain ? left : ProcessBounds.RegisterAiOutputDrain;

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
