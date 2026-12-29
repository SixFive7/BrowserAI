// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using BrowserAI.Interop;

namespace BrowserAI.Registration;

/// <summary>What one run of RegisterAI did, before anything is read out of it.</summary>
/// <param name="ExitCode">Its exit code, or <see langword="null"/> when it did not run to an exit.</param>
/// <param name="Output">What it wrote to stdout: one JSON document, when it ran.</param>
/// <param name="Error">What it wrote to stderr.</param>
/// <param name="TimedOut">Whether it ran past its budget and was stopped.</param>
/// <param name="Failure">Why it could not be started, or <see langword="null"/>.</param>
internal sealed record ToolRun(int? ExitCode, string Output, string Error, bool TimedOut, string? Failure);

/// <summary>
/// Runs RegisterAI. An interface, so that the tests can drive the registration without an AI app,
/// an install or a settings file.
/// </summary>
internal interface IRegisterAi
{
    /// <summary>The executable, for a sentence a person reads.</summary>
    string Executable { get; }

    /// <summary>Runs the tool once. It never throws for a tool that is missing, fails or hangs.</summary>
    Task<ToolRun> RunAsync(IReadOnlyList<string> arguments, TimeSpan budget);
}

/// <summary>The RegisterAI.exe of an install, started directly and never through a shell.</summary>
/// <param name="executable">The tool's full path.</param>
/// <param name="environment">
/// Variables every run gets on top of this process's own, or <see langword="null"/>: the settings
/// folders of the AI apps that this process was handed (<see cref="HarnessHomes.ToolFor"/>).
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
    /// Held while a run starts and is put on the list, while it leaves the list with its handle, and
    /// while a pass looks for the runs of other processes. Never held while a run is waited for.
    /// </summary>
    /// <remarks>
    /// Windows lists a new process before its pid can be on the list. A pass that looked in between
    /// would take this process's own run for another BrowserAI's, and wait for nothing.
    /// </remarks>
    private static readonly SemaphoreSlim Listing = new(1, 1);

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <inheritdoc />
    public string Executable { get; } = executable;

    /// <summary>For the test suite: runs between a start and the moment the run is on the list.</summary>
    internal Func<Task>? BeforeListed { get; init; }

    /// <summary>
    /// What measures how much of a run's budget is left for reading its output. The test suite gives a
    /// clock that it moves itself.
    /// </summary>
    internal TimeProvider Clock { get; init; } = TimeProvider.System;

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

        try
        {
            try
            {
                // Outside any job, because what an AI app starts during the run, such as its own updater, has to
                // keep running after RegisterAI has gone. Not through Process.Start, whose pipes are synchronous,
                // so that each read would hold a thread for the whole run.
                process = await StartListedAsync(arguments, block, started).ConfigureAwait(false);
            }
            catch (System.ComponentModel.Win32Exception failure)
            {
                return new ToolRun(null, string.Empty, string.Empty, TimedOut: false, failure.Message);
            }

            await process.StandardInput.DisposeAsync().ConfigureAwait(false);

            // Each pipe's text is kept as it arrives. A process that inherited a pipe and outlives RegisterAI
            // holds it open, so a read to the end may never end.
            var output = new PipeText(process.StandardOutput);
            var error = new PipeText(process.StandardError);
            var timedOut = false;

            if (!await process.WaitForExitAsync(budget).ConfigureAwait(false))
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
            await Listing.WaitAsync().ConfigureAwait(false);

            try
            {
                // Before the handle closes: until then the pid cannot name another process.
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

    /// <summary>
    /// Starts a run and puts it on the list of those under way, as one step to a pass that looks.
    /// </summary>
    /// <param name="arguments">The command line.</param>
    /// <param name="block">The run's environment.</param>
    /// <param name="started">
    /// Gets what <see cref="Clock"/> reads once the run may start: a wait for another run's start is not
    /// part of this run's time.
    /// </param>
    private async Task<LaunchedProcess> StartListedAsync(IReadOnlyList<string> arguments, Dictionary<string, string> block, StrongBox<long> started)
    {
        await Listing.WaitAsync().ConfigureAwait(false);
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
            _ = Listing.Release();
        }
    }

    /// <summary>
    /// How long the two pipes may still be read once the run has ended or was stopped:
    /// <see cref="ProcessBounds.RegisterAiOutputDrain"/>, or what is left of the budget when that is less.
    /// </summary>
    internal static TimeSpan DrainFor(TimeSpan budget, TimeSpan elapsed)
    {
        var left = budget - elapsed;

        return left <= TimeSpan.Zero ? TimeSpan.Zero : left < ProcessBounds.RegisterAiOutputDrain ? left : ProcessBounds.RegisterAiOutputDrain;
    }

    /// <summary>One pipe, read to its end without holding a thread, its text kept as it arrives.</summary>
    private sealed class PipeText
    {
        private readonly StringBuilder _text = new();
        private readonly Lock _gate = new();
        private readonly Task _reading;

        /// <summary>Starts reading a pipe, which has to be overlapped at this end.</summary>
        public PipeText(Stream pipe) => _reading = DrainAsync(pipe);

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
#pragma warning disable CA1031 // A pipe disposed under its reader ends the read, and nothing may escape from here.
            catch (Exception)
#pragma warning restore CA1031
            {
                // What was read is kept.
            }
        }
    }
}

/// <summary>
/// One AI app as RegisterAI names it. It always comes out of an answer of RegisterAI's: BrowserAI
/// keeps no list of apps, so that a newer RegisterAI can add one without a change here.
/// </summary>
/// <param name="Key">
/// RegisterAI's <c>harness</c>: the key in the settings file and in the record, and what
/// <c>--harness</c> and <c>--except-harness</c> take.
/// </param>
/// <param name="DisplayName">RegisterAI's <c>harnessName</c>, the name a person reads.</param>
internal sealed record AiApp(string Key, string DisplayName);

/// <summary>One entry as RegisterAI reports it.</summary>
/// <param name="State">absent, ours, ours-stale, foreign, unreadable or unknown.</param>
/// <param name="Command">The command the entry names.</param>
/// <param name="ResolvesTo">The file that command resolves to.</param>
/// <param name="ToolApproval">
/// Whether the app runs the server's tools without asking: <c>approve</c>; <c>none</c> when its
/// settings say nothing; <c>ask</c> or <c>deny</c> when a rule of the person's says so; or another
/// word of the app's. <see langword="null"/> where there is no entry of ours and where the settings
/// could not be read.
/// </param>
/// <param name="Enabled">
/// Whether the app has the entry switched on, or <see langword="null"/> where there is none and
/// where the app does not say.
/// </param>
internal sealed record ToolEntry(string State, string? Command, string? ResolvesTo, string? ToolApproval = null, bool? Enabled = null);

/// <summary>A condition RegisterAI tells the caller about.</summary>
/// <param name="Code">The published code.</param>
/// <param name="Text">RegisterAI's sentence, for a person.</param>
internal sealed record ToolAdvice(string Code, string Text);

/// <summary>
/// The advice codes BrowserAI acts on, in RegisterAI's own words. Any other advice is shown to a
/// person as its text.
/// </summary>
internal static class AdviceCodes
{
    /// <summary>
    /// What is open in the app does not see the change yet. The page says this one in its own words.
    /// </summary>
    public const string RestartSession = "restart-session";

    /// <summary>
    /// The approval of the tools does not read as asked. The page stops saying so once a later reading
    /// agrees with the setting.
    /// </summary>
    public const string SettingsNotSet = "settings-not-set";

    /// <summary>
    /// A rule outside the person's own settings wins over the approval, so the page must not call it a
    /// rule of the person's.
    /// </summary>
    public const string ApprovalOverridden = "approval-overridden";

    /// <summary>
    /// The entry is switched off in the app, and the text says how to switch it on, so the page does
    /// not say it as well.
    /// </summary>
    public const string EntryDisabled = "entry-disabled";

    /// <summary>Every code above.</summary>
    public static IReadOnlyList<string> All { get; } = [RestartSession, SettingsNotSet, ApprovalOverridden, EntryDisabled];
}

/// <summary>What RegisterAI found and did for one app.</summary>
/// <param name="App">The app.</param>
/// <param name="ClientPath">The app's executable, or <see langword="null"/> when none was found.</param>
/// <param name="Config">The file the entry lives in.</param>
/// <param name="Before">The entry before anything ran. For status, the answer.</param>
/// <param name="Action">What was done, or <see langword="null"/> for status.</param>
/// <param name="After">The entry afterwards.</param>
/// <param name="Said">What the app printed while writing.</param>
/// <param name="Advice">Conditions to tell a person about.</param>
/// <param name="Manual">
/// The line that makes the same change by hand, or <see langword="null"/> for an app that has none.
/// </param>
/// <param name="Error">Why the result is not what was asked for, or <see langword="null"/>.</param>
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
/// <param name="Error">Why the whole run failed, or <see langword="null"/>.</param>
/// <param name="Results">One per app, in RegisterAI's order.</param>
/// <param name="Version">The RegisterAI version that wrote it, or <see langword="null"/>.</param>
internal sealed record ToolDocument(string? Verb, int ExitCode, string? Error, IReadOnlyList<ToolResult> Results, string? Version = null)
{
    /// <summary>The result for one app, or <see langword="null"/> when the document has none.</summary>
    public ToolResult? For(string key) =>
        Results.FirstOrDefault(result => string.Equals(result.App.Key, key, StringComparison.Ordinal));
}

/// <summary>
/// Reads RegisterAI's documents, and refuses one written to a schema this build does not know. It
/// never throws: a document that cannot be read gives a sentence that says why.
/// </summary>
/// <remarks>
/// The contract is schema 1 with the keys of RegisterAI 1.0.0. RegisterAI gives any renamed or
/// removed key a new schema number, but may add keys, words and apps within one, so what is not
/// known here is ignored. RegisterAI 0.4.0 wrote schema 1 as well, with other keys. A result that
/// lacks a key is therefore refused by that key's name, and never read as an app with nothing
/// registered.
/// </remarks>
internal static class ToolDocuments
{
    /// <summary>The schema number this reader reads.</summary>
    public const int Schema = 1;

    /// <summary>The first RegisterAI whose documents this reader reads.</summary>
    public const string FirstVersion = "1.0.0";

    /// <summary>The keys that say which app a result is about, in every result.</summary>
    public static IReadOnlyList<string> PlaceKeys { get; } = ["harness", "harnessName", "harnessPath", "config"];

    /// <summary>The keys of an entry that this reader needs.</summary>
    public static IReadOnlyList<string> EntryKeys { get; } = ["state", "command", "resolvesTo", "enabled", "toolApproval"];

    /// <summary>
    /// The keys of a status result that this reader needs. It holds the entry's keys at its own level.
    /// </summary>
    public static IReadOnlyList<string> StatusResultKeys { get; } = [.. PlaceKeys, .. EntryKeys, "advice", "error"];

    /// <summary>The keys of a register or unregister result that this reader needs.</summary>
    public static IReadOnlyList<string> ChangeResultKeys { get; } = [.. PlaceKeys, "before", "action", "after", "said", "advice", "manual", "error"];

    /// <summary>The keys of an advice.</summary>
    public static IReadOnlyList<string> AdviceKeys { get; } = ["code", "text"];

    /// <summary>The key in <c>describe</c>'s document that lists the apps RegisterAI knows.</summary>
    public const string KnownKey = "harnesses";

    /// <summary>The key of an app's id in that list, which is what <c>--except-harness</c> takes.</summary>
    public const string KnownIdKey = "id";

    /// <summary>
    /// Reads the ids of the apps RegisterAI knows out of what <c>describe</c> printed. <c>register
    /// --except-harness</c> refuses an id that is not among them.
    /// </summary>
    /// <param name="run">The run.</param>
    /// <param name="ids">The ids, in RegisterAI's order, when at least one was read.</param>
    /// <param name="problem">Why none was read, as the middle of a sentence.</param>
    /// <returns>Whether at least one was read.</returns>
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
    /// <param name="problem">Why there is none, as the middle of a sentence.</param>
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

    /// <summary>
    /// Why what a run printed is no document of the schema this build reads, or <see langword="null"/>
    /// when it is one.
    /// </summary>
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

    /// <summary>The first key this reader needs that a result does not have, or <see langword="null"/>.</summary>
    private static string? Missing(JsonElement result)
    {
        // The app's own keys come first, because an older RegisterAI gives those another name.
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
        // A status result holds the entry at its own level. A register or unregister result holds it twice,
        // before and after.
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
