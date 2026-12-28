// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using BrowserAI.Interop;

namespace BrowserAI.Registration;

/// <summary>What one run of RegisterAI did, before anything is read out of it.</summary>
/// <param name="ExitCode">Its exit code, or <see langword="null"/> when it did not run to an exit.</param>
/// <param name="Output">What it wrote to stdout: one JSON document, when it ran.</param>
/// <param name="Error">What it wrote to stderr.</param>
/// <param name="TimedOut">Whether it ran past its budget and was stopped.</param>
/// <param name="Failure">Why it could not be started, when that is what happened.</param>
internal sealed record ToolRun(int? ExitCode, string Output, string Error, bool TimedOut, string? Failure);

/// <summary>
/// The one thing BrowserAI asks of RegisterAI: run this command line and hand back
/// what it printed.
/// </summary>
/// <remarks>
/// <b>A seam for the suite, and the only one registration has.</b> The product
/// passes <see cref="RegisterAiTool"/>; the in-process arms pass a fake that answers
/// the way the tool does, so a hook can be driven without a client, an install or a
/// configuration file. Added 2026-10-03 with the switch to RegisterAI (Q332, Q349 a).
/// </remarks>
internal interface IRegisterAi
{
    /// <summary>The executable, for a sentence a person reads.</summary>
    string Executable { get; }

    /// <summary>Runs the tool once.</summary>
    /// <param name="arguments">The command line, one element per argument.</param>
    /// <param name="budget">How long it may run.</param>
    /// <returns>What it did. Never throws for a tool that is missing, fails or hangs.</returns>
    Task<ToolRun> RunAsync(IReadOnlyList<string> arguments, TimeSpan budget);
}

/// <summary>
/// RegisterAI.exe, which ships in the payload, started directly and never through a
/// shell.
/// </summary>
/// <remarks>
/// <para>
/// <b>Where it is.</b> <c>build/Get-RegisterAi.ps1</c> puts it at
/// <c>payload\registerai\RegisterAI.exe</c>, and the payload lands in <c>current\</c>
/// beside the executable, so the file is found from the running image's own folder:
/// the hooks run as <c>current\BrowserAI.exe</c>. <i>Corrected 2026-10-09 (previously
/// "beside both executables"): one executable since D7 a, 2026-10-08.</i>
/// </para>
/// <para>
/// <b>UTF-8 on both pipes, no window, stdin closed.</b> The tool writes one JSON
/// document in UTF-8 whatever the console code page is, and a non-ASCII profile path
/// decoded with the code page would read as somebody else's path. It never reads
/// stdin, and closing it says so to anything that would.
/// </para>
/// </remarks>
/// <param name="executable">The tool's full path.</param>
/// <param name="environment">
/// Variables every run gets on top of this process's own, or <see langword="null"/>.
/// The product passes the folders of the AI apps' settings a start was handed, through
/// <see cref="HarnessHomes.ToolFor"/>, and none for the shipping pack; an arm that points a
/// client at a scratch home passes it here, so no other arm inherits it. <i>Corrected
/// 2026-12-21 (previously "The product passes none").</i>
/// </param>
internal sealed class RegisterAiTool(string executable, IReadOnlyDictionary<string, string>? environment = null) : IRegisterAi
{
    /// <summary>The executable's file name.</summary>
    public const string FileName = "RegisterAI.exe";

    /// <summary>The folder under the payload it lives in.</summary>
    public const string FolderName = "registerai";

    /// <summary>The runs of this process that are under way, by pid.</summary>
    private static readonly ConcurrentDictionary<int, RegisterAiTool> UnderWay = new();

    /// <summary>
    /// Held while a run starts and is put on the list, while it leaves the list with its handle,
    /// and while a pass looks which runs are another process's; never while a run is waited for.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> Windows lists a new process before its pid can be on the list, so
    /// a pass that looked in between took this process's own run for another BrowserAI's, and a
    /// change on the page then waited <see cref="ProcessBounds.AfterAnotherPass"/> for nothing.
    /// </remarks>
    private static readonly SemaphoreSlim Listing = new(1, 1);

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <inheritdoc/>
    public string Executable { get; } = executable;

    /// <summary>The suite's: run between a start and the moment the run is on the list, or <see langword="null"/> for nothing.</summary>
    internal Func<Task>? BeforeListed { get; init; }

    /// <summary>The tool an install ships, beside the image that is running.</summary>
    /// <param name="imagePath">The running image, normally <see cref="Environment.ProcessPath"/>.</param>
    /// <returns>
    /// The tool at <c>&lt;image folder&gt;\payload\registerai\RegisterAI.exe</c>. An image
    /// with no folder gives the same path without one, which <c>RunAsync</c> refuses as not
    /// there, so nothing is looked for in a working directory or on PATH.
    /// </returns>
    /// <remarks>
    /// <i>Corrected 2026-10-03 (previously an image with no folder fell back to
    /// <c>AppContext.BaseDirectory</c>)</i>: that directory is inside <c>current\</c>,
    /// and <c>UpdateTests.NoProductPathIsResolvedFromAppContextBaseDirectory</c> keeps it
    /// for the payload's own type. The gate found it.
    /// </remarks>
    public static RegisterAiTool Beside(string? imagePath) =>
        new(imagePath is { Length: > 0 } && Path.GetDirectoryName(imagePath) is { Length: > 0 } folder
            ? Path.Combine(folder, "payload", FolderName, FileName)
            : Path.Combine("payload", FolderName, FileName));

    /// <summary>Where an install's RegisterAI is: the file <see cref="Beside"/> gives for the install's own executable.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <returns>The path.</returns>
    public static string In(string installRoot) =>
        Path.Combine(installRoot, RegistrationTarget.CurrentDirectoryName, "payload", FolderName, FileName);

    /// <summary>Whether a run under way was started by this process.</summary>
    /// <param name="processId">The pid of a process that is held open, so that it names that process still.</param>
    /// <returns>Whether it was.</returns>
    public static bool StartedByThisProcess(int processId) => UnderWay.ContainsKey(processId);

    /// <summary>The runs of an install's RegisterAI that another process started, each held open.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <param name="cancellationToken">Ends the wait for a run of this process that is just starting or leaving.</param>
    /// <returns>The runs, which the caller owns.</returns>
    /// <exception cref="System.ComponentModel.Win32Exception">The process list could not be read at all.</exception>
    /// <exception cref="OperationCanceledException">The token came first.</exception>
    public static async Task<IReadOnlyList<HeldProcess>> HoldRunsOfOthersAsync(string installRoot, CancellationToken cancellationToken)
    {
        await Listing.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var others = new List<HeldProcess>();

            foreach (var run in BrowserProcesses.HoldRunning(In(installRoot)))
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
            _ = Listing.Release();
        }
    }

    /// <inheritdoc/>
    public async Task<ToolRun> RunAsync(IReadOnlyList<string> arguments, TimeSpan budget)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        // A path that is not fully qualified would be looked for in the working
        // directory, so it is refused the way a missing file is.
        if (!Path.IsPathFullyQualified(Executable) || !File.Exists(Executable))
        {
            return new ToolRun(null, string.Empty, string.Empty, TimedOut: false, $"'{Executable}' is not there");
        }

        return await RunAndReadAsync(arguments, budget).ConfigureAwait(false);
    }

    private async Task<ToolRun> RunAndReadAsync(IReadOnlyList<string> arguments, TimeSpan budget)
    {
        // This process's environment, as Process.Start passed it, with the run's own
        // variables on top.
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
        var clock = new System.Diagnostics.Stopwatch();

        try
        {
            try
            {
                // ⚠️ OUTSIDE ANY JOB, AND OVER PIPES THAT ARE OVERLAPPED AT THIS END -- since
                // 2026-10-11, the maintainer's decision 54. Until that day this ran under
                // Process.Start, whose redirected streams Windows makes synchronous, so each of
                // the two reads held a thread for as long as RegisterAI ran. No job, because
                // what RegisterAI's clients start, a client's own updater among them, must keep
                // running after it has gone, as it did.
                process = await StartListedAsync(arguments, block, clock).ConfigureAwait(false);
            }
            catch (System.ComponentModel.Win32Exception failure)
            {
                return new ToolRun(null, string.Empty, string.Empty, TimedOut: false, failure.Message);
            }

            await process.StandardInput.DisposeAsync().ConfigureAwait(false);

            // ⚠️ EACH PIPE'S TEXT IS KEPT AS IT ARRIVES -- since 2026-10-10, after the gate at
            // a557aa0f read no document from a RegisterAI that had written its entry (the
            // hazard index). A process that inherited a pipe and outlived RegisterAI holds
            // the pipe open, so a read to the end may not end: what was read by the time the
            // drain bound runs out is the text RegisterAI wrote. The reads are overlapped
            // since 2026-10-11 and hold no thread while they wait (previously a thread of
            // its own each).
            var output = new PipeText(process.StandardOutput);
            var error = new PipeText(process.StandardError);
            var timedOut = false;

            if (!await process.WaitForExitAsync(budget).ConfigureAwait(false))
            {
                timedOut = true;

                // The process this runner started, and nothing else, by its own handle.
                _ = process.TryTerminate();
            }

            // A child that kept the pipes open would hold them for ever, so the wait is
            // bounded, and shared by the two. ⚠️ By what is left of the budget since
            // 2026-11-18, the maintainer's 174 (previously a fixed 5 s on top of it, which took
            // a stopped run to 19 s inside the update hook's 15).
            using var drain = new CancellationTokenSource(DrainFor(budget, clock.Elapsed));
            var said = await output.WithinAsync(drain.Token).ConfigureAwait(false);
            var complained = await error.WithinAsync(drain.Token).ConfigureAwait(false);

            return timedOut
                ? new ToolRun(null, said, complained, TimedOut: true, null)
                : new ToolRun(process.TryReadExitCode(), said, complained, TimedOut: false, null);
        }
        finally
        {
            // Off the list and its handle gone, as one step to a pass that looks.
            await Listing.WaitAsync().ConfigureAwait(false);

            try
            {
                // Before the handle goes, which is what keeps the pid this run's.
                NoLongerUnderWay(process?.Id);
            }
            finally
            {
                process?.Dispose();
                _ = Listing.Release();
            }
        }
    }

    /// <summary>Takes a run off the list of those under way, when there was one.</summary>
    private static void NoLongerUnderWay(int? processId)
    {
        if (processId is { } ended)
        {
            _ = UnderWay.TryRemove(ended, out _);
        }
    }

    /// <summary>Starts a run and puts it on the list of those under way, as one step to a pass that looks.</summary>
    /// <param name="arguments">The command line.</param>
    /// <param name="block">The run's environment.</param>
    /// <param name="clock">The run's time, which begins here once it may start: a wait for another run's start is none of it.</param>
    /// <returns>The run.</returns>
    /// <exception cref="System.ComponentModel.Win32Exception">Windows did not start it.</exception>
    private async Task<LaunchedProcess> StartListedAsync(IReadOnlyList<string> arguments, Dictionary<string, string> block, System.Diagnostics.Stopwatch clock)
    {
        await Listing.WaitAsync().ConfigureAwait(false);
        clock.Start();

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
            _ = Listing.Release();
        }
    }

    /// <summary>How long the two pipes may still be drained once the run is over or stopped.</summary>
    /// <param name="budget">What the caller gave the whole run.</param>
    /// <param name="elapsed">How long the run has taken so far.</param>
    /// <returns><see cref="ProcessBounds.RegisterAiOutputDrain"/>, or what is left of the budget when that is less, and never less than nothing.</returns>
    /// <remarks>
    /// <b>Added 2026-11-18, the maintainer's 174.</b> A run stopped at its budget has nothing
    /// left, so what its pipes had delivered by then is what is read; a run that ended early
    /// keeps the full drain for a client that still holds a pipe.
    /// </remarks>
    internal static TimeSpan DrainFor(TimeSpan budget, TimeSpan elapsed)
    {
        var left = budget - elapsed;

        return left <= TimeSpan.Zero ? TimeSpan.Zero : left < ProcessBounds.RegisterAiOutputDrain ? left : ProcessBounds.RegisterAiOutputDrain;
    }

    /// <summary>One pipe, read to its end without a thread, its text kept as it arrives.</summary>
    private sealed class PipeText
    {
        private readonly StringBuilder _text = new();
        private readonly Lock _gate = new();
        private readonly Task _reading;

        /// <summary>Starts reading a pipe.</summary>
        /// <param name="pipe">The pipe, overlapped at this end.</param>
        public PipeText(Stream pipe) => _reading = DrainAsync(pipe);

        /// <summary>The text read by the time the token is cancelled: all of it when the pipe ended first.</summary>
        /// <remarks>
        /// A pipe that has not ended by then is left reading: the read is a pending I/O
        /// request and holds nothing, and it ends with the pipe.
        /// </remarks>
        /// <param name="cancellationToken">The drain bound.</param>
        /// <returns>The text.</returns>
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

        private async Task DrainAsync(Stream pipe)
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
                }
            }
#pragma warning disable CA1031 // A pipe disposed under its reader ends the read; nothing may escape the drain.
            catch (Exception)
#pragma warning restore CA1031
            {
                // What was read is kept.
            }
        }
    }
}

/// <summary>
/// One AI app as RegisterAI names it: the id its options and its documents spell, and the name a
/// person reads.
/// </summary>
/// <remarks>
/// <b>Out of an answer of RegisterAI's, always.</b> BrowserAI keeps no list of apps, the
/// maintainer's words of 2026-12-26, verbatim: <i>"If at a later date we add more providers and
/// harnesses to registerai I do not want to have to change the code of browserai or outlookai
/// other than including the latest registerai."</i> <i>Corrected 2026-12-26 (previously
/// <c>RegistrationClient</c>, a type with two members that carried each app's name, id, executable,
/// command lines and the sentence about when a change is seen).</i> RegisterAI's documents call it a
/// harness; the page says app.
/// </remarks>
/// <param name="Key">RegisterAI's <c>harness</c>: the key of the settings file and of the record, and what <c>--harness</c> and <c>--except-harness</c> take.</param>
/// <param name="DisplayName">RegisterAI's <c>harnessName</c>.</param>
internal sealed record AiApp(string Key, string DisplayName);

/// <summary>One entry as RegisterAI reports it.</summary>
/// <param name="State">absent, ours, ours-stale, foreign, unreadable or unknown.</param>
/// <param name="Command">The command the entry names.</param>
/// <param name="ResolvesTo">The file that command resolves to.</param>
/// <param name="ToolApproval">
/// Whether the app runs the server's tools without asking, in RegisterAI's one word for
/// every app: <c>approve</c>, <c>none</c> when its settings say nothing, <c>ask</c> or
/// <c>deny</c> when a rule of the person's makes it ask or refuses them, another word as the
/// app has it, or <see langword="null"/> where there is no entry of the caller's and where
/// the app's settings could not be read. <i>Added 2026-12-21 for RegisterAI 0.4.0, 231 b and
/// 232 b. Corrected 2026-12-25 (previously also "where this RegisterAI does not handle that
/// client or scope"), for RegisterAI 1.0.0.</i>
/// </param>
/// <param name="Enabled">
/// Whether the app has the entry switched on, or <see langword="null"/> where there is none and
/// where the app does not say. Added 2026-12-26, for RegisterAI 1.0.0.
/// </param>
internal sealed record ToolEntry(string State, string? Command, string? ResolvesTo, string? ToolApproval = null, bool? Enabled = null);

/// <summary>A condition RegisterAI tells the caller about.</summary>
/// <param name="Code">The published code.</param>
/// <param name="Text">RegisterAI's sentence, for a person.</param>
/// <remarks>
/// <i>Corrected 2026-12-26 (previously also a <c>Command</c> a person could run), for
/// RegisterAI 1.0.0, which has none.</i>
/// </remarks>
internal sealed record ToolAdvice(string Code, string Text);

/// <summary>The advice codes BrowserAI acts on, which are RegisterAI's own words.</summary>
/// <remarks>
/// <para>
/// <b>Every other advice is its text, shown to a person as it is</b>, a code of a later
/// RegisterAI's included. Added 2026-12-25 for RegisterAI 1.0.0, <i>corrected 2026-12-26
/// (previously four codes, each one app's own: <c>claude-settings-not-set</c>,
/// <c>codex-settings-not-set</c>, <c>claude-restart-session</c> and <c>codex-new-thread</c>)</i>:
/// one word for every app since the released contract.
/// </para>
/// <para>
/// <c>RegisterAiTests.ThePayloadsRegisterAiWritesTheSchemaThisReaderReads</c> holds each to what
/// the shipped tool publishes.
/// </para>
/// </remarks>
internal static class AdviceCodes
{
    /// <summary>What is open in the app does not see the change yet. The page says this one in its own words, which say conversation for every app (the maintainer's 42 a).</summary>
    public const string RestartSession = "restart-session";

    /// <summary>The approval of the tools does not read as asked, and the text says why. Read so that the page stops saying it once a later reading agrees with the setting.</summary>
    public const string SettingsNotSet = "settings-not-set";

    /// <summary>A rule outside the person's own settings wins over the approval, and the text names it. Read so that the page does not call it a rule of the person's, added 2026-12-26.</summary>
    public const string ApprovalOverridden = "approval-overridden";

    /// <summary>The entry is switched off in the app, and the text says how to switch it on. Read so that the page does not say it as well, added 2026-12-26.</summary>
    public const string EntryDisabled = "entry-disabled";

    /// <summary>Every code above.</summary>
    public static IReadOnlyList<string> All { get; } = [RestartSession, SettingsNotSet, ApprovalOverridden, EntryDisabled];
}

/// <summary>What RegisterAI found and did for one app.</summary>
/// <param name="App">The app.</param>
/// <param name="ClientPath">The app's executable, or null when none was found.</param>
/// <param name="Config">The file the entry lives in.</param>
/// <param name="Before">The entry before anything ran; for status, the answer.</param>
/// <param name="Action">What was done, or null for status.</param>
/// <param name="After">The entry afterwards.</param>
/// <param name="Said">What the app printed while writing.</param>
/// <param name="Advice">Conditions worth telling a person.</param>
/// <param name="Manual">The line that makes the same change by hand, or null for an app that has none.</param>
/// <param name="Error">Why the result is not what was asked for, or null.</param>
internal sealed record ToolResult(
    AiApp App,
    string? ClientPath,
    string? Config,
    ToolEntry Before,
    string? Action,
    ToolEntry After,
    string? Said,
    IReadOnlyList<ToolAdvice> Advice,
    string? Manual,
    string? Error);

/// <summary>The document one run wrote, as far as BrowserAI reads it.</summary>
/// <param name="Verb">The verb it answers.</param>
/// <param name="ExitCode">The exit code it states.</param>
/// <param name="Error">Why the whole run failed, or null.</param>
/// <param name="Results">One per app RegisterAI knows, or per app it was asked about, in its order.</param>
/// <param name="Version">The RegisterAI version that wrote it, or <see langword="null"/>.</param>
internal sealed record ToolDocument(string? Verb, int ExitCode, string? Error, IReadOnlyList<ToolResult> Results, string? Version = null)
{
    /// <summary>The result for one app, or null when the document carries none.</summary>
    /// <param name="key">The app's <see cref="AiApp.Key"/>.</param>
    /// <returns>The result.</returns>
    public ToolResult? For(string key) =>
        Results.FirstOrDefault(result => string.Equals(result.App.Key, key, StringComparison.Ordinal));
}

/// <summary>
/// Reads RegisterAI's documents, and refuses one written to a schema this build was
/// not written against.
/// </summary>
/// <remarks>
/// <para>
/// <b>Schema 1 with the keys of RegisterAI 1.0.0 is the contract, and the only one read.</b>
/// RegisterAI publishes it with <c>describe</c> and promises a new number for any key or word it
/// renames or removes after 1.0.0; new keys, words and apps can arrive within a number, so
/// everything not read here is ignored and a word nobody knows is an answer like any other.
/// ⚠️ <b>RegisterAI 0.4.0 wrote the number 1 as well, with other keys</b>, so a result that lacks
/// one of the keys below is refused by that key's name and by the version that wrote it, and never
/// read as an app with nothing registered. <i>Corrected 2026-12-26 (previously "Schema 2 is the
/// contract, and the only one read.")</i>, for the released contract: 2 was the number of a draft.
/// <c>RegisterAiTests.ThePayloadsRegisterAiWritesTheSchemaThisReaderReads</c> holds the
/// shipped tool to it (Q350 a).
/// </para>
/// <para>
/// <b>Never throws.</b> A document that cannot be read is an answer, a sentence saying
/// why, and the caller turns it into a registration that did not happen.
/// </para>
/// </remarks>
internal static class ToolDocuments
{
    /// <summary>The schema number this reader was written for.</summary>
    public const int Schema = 1;

    /// <summary>The first RegisterAI whose documents this reader reads.</summary>
    public const string FirstVersion = "1.0.0";

    /// <summary>The keys that say which app a result is about, in every result.</summary>
    public static IReadOnlyList<string> PlaceKeys { get; } = ["harness", "harnessName", "harnessPath", "config"];

    /// <summary>The keys of an entry that this reader needs.</summary>
    public static IReadOnlyList<string> EntryKeys { get; } = ["state", "command", "resolvesTo", "enabled", "toolApproval"];

    /// <summary>The keys a status result carries that this reader needs: the entry's at its own level.</summary>
    public static IReadOnlyList<string> StatusResultKeys { get; } = [.. PlaceKeys, .. EntryKeys, "advice", "error"];

    /// <summary>The keys every register and unregister result carries that this reader needs.</summary>
    public static IReadOnlyList<string> ChangeResultKeys { get; } = [.. PlaceKeys, "before", "action", "after", "said", "advice", "manual", "error"];

    /// <summary>The keys of an advice.</summary>
    public static IReadOnlyList<string> AdviceKeys { get; } = ["code", "text"];

    /// <summary>The key of <c>describe</c>'s document that lists the apps RegisterAI knows.</summary>
    public const string KnownKey = "harnesses";

    /// <summary>The key of an app's id in that list: what <c>--except-harness</c> takes.</summary>
    public const string KnownIdKey = "id";

    /// <summary>Reads the ids of the apps RegisterAI knows out of what <c>describe</c> printed.</summary>
    /// <param name="run">The run.</param>
    /// <param name="ids">The ids, in RegisterAI's order, when there is a document this build can read.</param>
    /// <param name="problem">Why there is not, as the middle of a sentence.</param>
    /// <returns>Whether at least one was read.</returns>
    /// <remarks>Added 2026-12-27, for <c>register --except-harness</c>, which refuses an id RegisterAI does not know.</remarks>
    public static bool TryReadKnown(ToolRun run, out IReadOnlyList<string> ids, out string problem)
    {
        ArgumentNullException.ThrowIfNull(run);

        ids = [];

        if (NotRun(run) is { } start)
        {
            problem = start;
            return false;
        }

        try
        {
            using var parsed = JsonDocument.Parse(run.Output);
            var root = parsed.RootElement;

            if (NotRead(run, root) is { } refusal)
            {
                problem = refusal;
                return false;
            }

            if (!root.TryGetProperty(KnownKey, out var known))
            {
                problem = Older(root, KnownKey);
                return false;
            }

            ids = [.. known.EnumerateArray().Select(static app => app.GetProperty(KnownIdKey).GetString()!)];
            problem = ids.Count > 0 ? string.Empty : "its answer named no app";

            return ids.Count > 0;
        }
        catch (Exception failure) when (failure is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            problem = Unreadable(run, failure);
            return false;
        }
    }

    /// <summary>Reads one run's output.</summary>
    /// <param name="run">The run.</param>
    /// <param name="document">The document, when there is one this build can read.</param>
    /// <param name="problem">Why there is not, as the middle of a sentence.</param>
    /// <returns>Whether a document was read.</returns>
    public static bool TryRead(ToolRun run, out ToolDocument? document, out string problem)
    {
        ArgumentNullException.ThrowIfNull(run);

        document = null;

        if (NotRun(run) is { } start)
        {
            problem = start;
            return false;
        }

        try
        {
            using var parsed = JsonDocument.Parse(run.Output);
            var root = parsed.RootElement;

            if (NotRead(run, root) is { } refusal)
            {
                problem = refusal;
                return false;
            }

            var exitCode = root.GetProperty("exitCode").GetInt32();

            if (exitCode is 2)
            {
                problem = $"it did not understand the command line BrowserAI gave it: {Text(root, "error") ?? "<no reason given>"}";
                return false;
            }

            var results = root.GetProperty("results").EnumerateArray().ToList();

            if (results.Select(Missing).FirstOrDefault(static key => key is not null) is { } missing)
            {
                problem = Older(root, missing);
                return false;
            }

            document = new ToolDocument(
                Text(root, "verb"),
                exitCode,
                Text(root, "error"),
                [.. results.Select(Result)],
                Text(root, "version"));
            problem = string.Empty;

            return true;
        }
        catch (Exception failure) when (failure is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            problem = Unreadable(run, failure);
            return false;
        }
    }

    /// <summary>Why a run printed nothing to read, or <see langword="null"/> when it ran to an exit.</summary>
    private static string? NotRun(ToolRun run) =>
        run.Failure is { } start ? $"it could not be started: {start}"
        : run.TimedOut ? "it did not finish in time and was stopped"
        : null;

    /// <summary>Why what a run printed is no document of the schema this build reads, or <see langword="null"/> when it is one.</summary>
    private static string? NotRead(ToolRun run, JsonElement root)
    {
        if (root.ValueKind is not JsonValueKind.Object || Text(root, "tool") is not "registerai")
        {
            return $"it exited {Describe(run.ExitCode)} and printed something that is not a RegisterAI document: {Clip(run)}";
        }

        return !root.TryGetProperty("schema", out var schema) || schema.ValueKind is not JsonValueKind.Number || schema.GetInt32() is not Schema
            ? $"it writes schema {(root.TryGetProperty("schema", out var written) ? written.ToString() : "<none>")}, and this BrowserAI reads schema {Schema}"
            : null;
    }

    /// <summary>What is said of a RegisterAI whose answer lacks a key this build needs.</summary>
    private static string Older(JsonElement root, string missing) =>
        $"it is RegisterAI {Text(root, "version") ?? "<of no version>"}, whose answer carries no '{missing}', and this BrowserAI needs RegisterAI {FirstVersion} or later";

    /// <summary>What is said of a run whose output could not be read.</summary>
    private static string Unreadable(ToolRun run, Exception failure) =>
        $"it exited {Describe(run.ExitCode)} and printed no document BrowserAI could read ({failure.Message}): {Clip(run)}";

    /// <summary>The first key this reader needs that a result does not carry, or <see langword="null"/> when it carries every one.</summary>
    private static string? Missing(JsonElement result)
    {
        // Which app it is about comes first, since that is what an older RegisterAI called otherwise.
        if (Text(result, "harness") is not { Length: > 0 })
        {
            return "harness";
        }

        if (Text(result, "harnessName") is not { Length: > 0 })
        {
            return "harnessName";
        }

        if (!result.TryGetProperty("before", out var before))
        {
            return Lacks(result, StatusResultKeys);
        }

        return Lacks(result, ChangeResultKeys) ?? Lacks(before, EntryKeys) ?? Lacks(result.GetProperty("after"), EntryKeys);
    }

    private static string? Lacks(JsonElement element, IReadOnlyList<string> keys) =>
        keys.FirstOrDefault(key => !element.TryGetProperty(key, out _));

    private static ToolResult Result(JsonElement result)
    {
        // A status result carries the entry at its own level; a register or
        // unregister result carries it twice, before and after.
        var before = result.TryGetProperty("before", out var was) ? Entry(was) : Entry(result);
        var after = result.TryGetProperty("after", out var now) ? Entry(now) : before;

        return new ToolResult(
            new AiApp(Text(result, "harness")!, Text(result, "harnessName")!),
            Text(result, "harnessPath"),
            Text(result, "config"),
            before,
            Text(result, "action"),
            after,
            Text(result, "said"),
            [.. result.GetProperty("advice").EnumerateArray().Select(item => new ToolAdvice(Text(item, "code") ?? string.Empty, Text(item, "text") ?? string.Empty))],
            Text(result, "manual"),
            Text(result, "error"));
    }

    private static ToolEntry Entry(JsonElement entry) =>
        new(
            Text(entry, "state") ?? "unknown",
            Text(entry, "command"),
            Text(entry, "resolvesTo"),
            Text(entry, "toolApproval"),
            entry.TryGetProperty("enabled", out var enabled) && enabled.ValueKind is JsonValueKind.True or JsonValueKind.False ? enabled.GetBoolean() : null);

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String ? value.GetString() : null;

    private static string Describe(int? exitCode) =>
        exitCode is { } code ? code.ToString(CultureInfo.InvariantCulture) : "<none>";

    /// <summary>What a run printed, both streams, cut to a length a sentence can carry.</summary>
    private static string Clip(ToolRun run)
    {
        var said = string.Join(" | ", new[] { run.Output.Trim(), run.Error.Trim() }.Where(text => text.Length > 0));

        return said.Length is 0 ? "<nothing>" : said.Length <= 300 ? said : said[..300] + " (cut)";
    }
}
