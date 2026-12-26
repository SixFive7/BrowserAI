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

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <inheritdoc/>
    public string Executable { get; } = executable;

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
        var clock = System.Diagnostics.Stopwatch.StartNew();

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
                process = await JobLauncher.StartOutsideAnyJob(Executable, arguments, Path.GetDirectoryName(Executable)!, block).ConfigureAwait(false);
            }
            catch (System.ComponentModel.Win32Exception failure)
            {
                return new ToolRun(null, string.Empty, string.Empty, TimedOut: false, failure.Message);
            }

            UnderWay[process.Id] = this;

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
            // Before the handle goes, which is what keeps the pid this run's.
            NoLongerUnderWay(process?.Id);
            process?.Dispose();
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

/// <summary>One entry as RegisterAI reports it.</summary>
/// <param name="State">absent, ours, ours-stale, foreign, unreadable or unknown.</param>
/// <param name="Command">The command the entry names.</param>
/// <param name="ResolvesTo">The file that command resolves to.</param>
/// <param name="ToolApproval">
/// Whether the client runs the server's tools without asking, in RegisterAI's one word for
/// every client: <c>approve</c>, <c>none</c> when its settings say nothing, <c>ask</c> or
/// <c>deny</c> when a rule of the person's makes it ask or refuses them, another word as the
/// client has it, or <see langword="null"/> where there is no entry of the caller's and where
/// the client's settings could not be read. <i>Added 2026-12-21 for RegisterAI 0.4.0, 231 b and
/// 232 b. Corrected 2026-12-25 (previously also "where this RegisterAI does not handle that
/// client or scope"), for RegisterAI 1.0.0</i>, which reads it for both clients: Claude Code's is
/// a permission rule in the user's settings.json, and a project's or a managed rule is not read.
/// </param>
internal sealed record ToolEntry(string State, string? Command, string? ResolvesTo, string? ToolApproval = null);

/// <summary>A condition RegisterAI tells the caller about.</summary>
/// <param name="Code">The published code.</param>
/// <param name="Text">RegisterAI's sentence.</param>
/// <param name="Command">A command a person can run about it, or null.</param>
internal sealed record ToolAdvice(string Code, string Text, string? Command);

/// <summary>The advice codes BrowserAI acts on, which are RegisterAI's own words.</summary>
/// <remarks>
/// Added 2026-12-25 for RegisterAI 1.0.0. <c>RegisterAiTests.ThePayloadsRegisterAiWritesTheSchemaThisReaderReads</c>
/// holds each to what the shipped tool publishes.
/// </remarks>
internal static class AdviceCodes
{
    /// <summary>Claude Code's approval does not read as asked: its settings.json could not be read or written, or a rule of the person's wins. Also when an unregister could not take the rule out.</summary>
    public const string ClaudeSettingsNotSet = "claude-settings-not-set";

    /// <summary>A Codex setting that was asked for does not read back.</summary>
    public const string CodexSettingsNotSet = "codex-settings-not-set";

    /// <summary>Claude Code sees the change in a session started after it.</summary>
    public const string ClaudeRestartSession = "claude-restart-session";

    /// <summary>Codex sees the change in a thread started after it.</summary>
    public const string CodexNewThread = "codex-new-thread";

    /// <summary>Every code above.</summary>
    public static IReadOnlyList<string> All { get; } = [ClaudeSettingsNotSet, CodexSettingsNotSet, ClaudeRestartSession, CodexNewThread];
}

/// <summary>What RegisterAI found and did for one client.</summary>
/// <param name="Client">The client's id: <c>claude-code</c> or <c>codex</c>.</param>
/// <param name="ClientPath">The client executable used, or null when none was found.</param>
/// <param name="Config">The file the entry lives in.</param>
/// <param name="Before">The entry before anything ran; for status, the answer.</param>
/// <param name="Action">What was done, or null for status.</param>
/// <param name="After">The entry afterwards.</param>
/// <param name="Said">What the client printed while writing.</param>
/// <param name="Advice">Conditions worth telling a person.</param>
/// <param name="Manual">The line that makes the same change by hand.</param>
/// <param name="Error">Why the result is not what was asked for, or null.</param>
internal sealed record ToolResult(
    string Client,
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
/// <param name="Results">One per client.</param>
/// <param name="Version">The RegisterAI version that wrote it, or <see langword="null"/>.</param>
internal sealed record ToolDocument(string? Verb, int ExitCode, string? Error, IReadOnlyList<ToolResult> Results, string? Version = null)
{
    /// <summary>The result for one client, or null when the document carries none.</summary>
    /// <param name="client">The client's id.</param>
    /// <returns>The result.</returns>
    public ToolResult? For(string client) =>
        Results.FirstOrDefault(result => string.Equals(result.Client, client, StringComparison.Ordinal));
}

/// <summary>
/// Reads RegisterAI's documents, and refuses one written to a schema this build was
/// not written against.
/// </summary>
/// <remarks>
/// <para>
/// <b>Schema 2 is the contract, and the only one read.</b> RegisterAI publishes it with
/// <c>describe</c> and promises a new number for any key or word it renames or removes; new
/// keys can arrive within a number, so everything not read here is ignored. The payload
/// carries one RegisterAI, so a second number would be read for a program no install has.
/// <i>Corrected 2026-12-25 (previously "Schema 1 is the contract."), for RegisterAI 1.0.0</i>,
/// which took away the keys <c>project</c> and <c>path</c> and the words of the setup in one
/// project and of the PATH; no key or word read here was among them.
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
    public const int Schema = 2;

    /// <summary>The keys every result carries that this reader needs, by verb.</summary>
    public static IReadOnlyList<string> StatusResultKeys { get; } = ["client", "clientPath", "config", "state", "command", "resolvesTo", "toolApproval", "advice", "error"];

    /// <summary>The keys every register and unregister result carries that this reader needs.</summary>
    public static IReadOnlyList<string> ChangeResultKeys { get; } = ["client", "clientPath", "config", "before", "action", "after", "said", "advice", "manual", "error"];

    /// <summary>Reads one run's output.</summary>
    /// <param name="run">The run.</param>
    /// <param name="document">The document, when there is one this build can read.</param>
    /// <param name="problem">Why there is not, as the middle of a sentence.</param>
    /// <returns>Whether a document was read.</returns>
    public static bool TryRead(ToolRun run, out ToolDocument? document, out string problem)
    {
        ArgumentNullException.ThrowIfNull(run);

        document = null;

        if (run.Failure is { } start)
        {
            problem = $"it could not be started: {start}";
            return false;
        }

        if (run.TimedOut)
        {
            problem = "it did not finish in time and was stopped";
            return false;
        }

        try
        {
            using var parsed = JsonDocument.Parse(run.Output);
            var root = parsed.RootElement;

            if (root.ValueKind is not JsonValueKind.Object
                || !root.TryGetProperty("tool", out var tool) || tool.ValueKind is not JsonValueKind.String || tool.GetString() is not "registerai")
            {
                problem = $"it exited {Describe(run.ExitCode)} and printed something that is not a RegisterAI document: {Clip(run)}";
                return false;
            }

            if (!root.TryGetProperty("schema", out var schema) || schema.ValueKind is not JsonValueKind.Number || schema.GetInt32() is not Schema)
            {
                problem = $"it writes schema {(root.TryGetProperty("schema", out var written) ? written.ToString() : "<none>")}, and this BrowserAI reads schema {Schema}";
                return false;
            }

            var exitCode = root.GetProperty("exitCode").GetInt32();

            if (exitCode is 2)
            {
                problem = $"it did not understand the command line BrowserAI gave it: {Text(root, "error") ?? "<no reason given>"}";
                return false;
            }

            document = new ToolDocument(
                Text(root, "verb"),
                exitCode,
                Text(root, "error"),
                [.. root.GetProperty("results").EnumerateArray().Select(Result)],
                Text(root, "version"));
            problem = string.Empty;

            return true;
        }
        catch (Exception failure) when (failure is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            problem = $"it exited {Describe(run.ExitCode)} and printed no document BrowserAI could read ({failure.Message}): {Clip(run)}";
            return false;
        }
    }

    private static ToolResult Result(JsonElement result)
    {
        // A status result carries the entry at its own level; a register or
        // unregister result carries it twice, before and after.
        var before = result.TryGetProperty("before", out var was) ? Entry(was) : Entry(result);
        var after = result.TryGetProperty("after", out var now) ? Entry(now) : before;

        return new ToolResult(
            Text(result, "client") ?? string.Empty,
            Text(result, "clientPath"),
            Text(result, "config"),
            before,
            Text(result, "action"),
            after,
            Text(result, "said"),
            result.TryGetProperty("advice", out var advice) && advice.ValueKind is JsonValueKind.Array
                ? [.. advice.EnumerateArray().Select(item => new ToolAdvice(Text(item, "code") ?? string.Empty, Text(item, "text") ?? string.Empty, Text(item, "command")))]
                : [],
            Text(result, "manual"),
            Text(result, "error"));
    }

    private static ToolEntry Entry(JsonElement entry) =>
        new(Text(entry, "state") ?? "unknown", Text(entry, "command"), Text(entry, "resolvesTo"), Text(entry, "toolApproval"));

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
