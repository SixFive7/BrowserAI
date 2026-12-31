// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Registration;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// RegisterAI in this process: it reads the command line BrowserAI builds, decides as RegisterAI
/// does, keeps the entries in memory, and answers with a document of RegisterAI 1.0.0's contract,
/// schema 1. It records every call.
/// </summary>
/// <remarks>
/// <para>
/// It is for BrowserAI's side: which command line goes out, and what BrowserAI makes of each
/// answer. <c>RegisterAiTests</c> runs the real one from the payload, and
/// <c>FakeRegisterAiTests</c> checks what this answers against the schema that
/// <c>RegisterAI.exe describe</c> prints, for every state, verb and approval modelled here. The
/// sentences are RegisterAI's too, and nothing checks those.
/// </para>
/// <para>
/// It knows the harnesses in <see cref="Knows"/>, to which a test can add one. A run that names
/// none is for all of them. An option that BrowserAI has no reason to pass throws, and a
/// combination that RegisterAI refuses is a usage error.
/// </para>
/// <para>
/// Ownership is RegisterAI's rule, reduced. An entry that names the command given, or a file under
/// an <c>--owned-root</c>, is ours. Ours is stale when its file is gone or when it names something
/// other than the command. Anything else is foreign. Claude Code's <c>${NAME}</c> is read from this
/// process's environment, and nothing is looked up on PATH.
/// </para>
/// <para>
/// The approval is RegisterAI's rule, reduced. Claude Code's is a rule in <see cref="Claude"/>.
/// DeepSeek Harness has no setting for it and always reads <c>approve</c>. Any other holds a word
/// beside its entry, in <see cref="Approvals"/>. A register with <c>--tool-approval approve</c>
/// writes it over any word, with <c>unset</c> takes it away, and without the option writes it where
/// there is none. When an entry is kept and only its approval is written, the action is
/// <c>updated</c>.
/// </para>
/// <para>
/// A change of an entry carries advice about when it is seen. A kept Claude Code entry whose rule
/// was written carries none, because an open session reads the rule at its next turn.
/// </para>
/// </remarks>
internal sealed class FakeRegisterAi : IRegisterAi
{
    /// <summary>The options BrowserAI passes, and whether each has a value.</summary>
    private static readonly Dictionary<string, bool> Allowed = new(StringComparer.Ordinal)
    {
        ["--name"] = true,
        ["--harness"] = true,
        ["--except-harness"] = true,
        ["--owned-root"] = true,
        ["--replace"] = false,
        ["--tool-approval"] = true,
        ["--timeout"] = true,
    };

    /// <summary>The exit codes other than 0, in the order RegisterAI looks for them.</summary>
    private static readonly int[] Precedence = [1, 4, 3, 5, 6];

    /// <summary>The harnesses this RegisterAI knows, in its fixed order.</summary>
    public List<FakeApp> Knows { get; } =
    [
        new("claude-code", "Claude Code", @"C:\fake\clients\claude.exe", @"C:\fake\profile\.claude.json", "claude mcp"),
        new("codex", "Codex", @"C:\fake\clients\codex.exe", @"C:\fake\profile\.codex\config.toml", "codex mcp"),
        new("deepseek-harness", "DeepSeek Harness", @"C:\fake\clients\dsh.cmd", @"C:\fake\profile\.dsh\cordis.patch.yml", null),
    ];

    public string Executable { get; set; } = @"C:\fake\current\payload\registerai\RegisterAI.exe";

    private readonly Dictionary<string, string> _entries = [with(StringComparer.Ordinal)];

    /// <summary>Harnesses whose program is not found, by id.</summary>
    public HashSet<string> Missing { get; } = [with(StringComparer.Ordinal)];

    /// <summary>Harnesses whose configuration cannot be read, by id.</summary>
    public HashSet<string> Unreadable { get; } = [with(StringComparer.Ordinal)];

    /// <summary>Harnesses whose write fails, by id.</summary>
    public HashSet<string> Failing { get; } = [with(StringComparer.Ordinal)];

    /// <summary>
    /// Harnesses that are cut off while they write, by id, because RegisterAI's limit ran out. The entry stays as it was.
    /// </summary>
    public HashSet<string> OutOfTime { get; } = [with(StringComparer.Ordinal)];

    /// <summary>
    /// Those of <see cref="OutOfTime"/> and <see cref="Failing"/> in which a command went well before the one that did
    /// not, by id.
    /// </summary>
    public HashSet<string> InTheSecondCommand { get; } = [with(StringComparer.Ordinal)];

    /// <summary>
    /// Those of <see cref="Failing"/> whose entry is gone all the same, by id: a removal that
    /// failed after it had removed, or a replacement whose second half was not made.
    /// </summary>
    public HashSet<string> LosingTheEntry { get; } = [with(StringComparer.Ordinal)];

    /// <summary>
    /// Harnesses in which a person switched the entry off, by id: it reads <c>enabled</c> false,
    /// and a register says so.
    /// </summary>
    public HashSet<string> SwitchedOff { get; } = [with(StringComparer.Ordinal)];

    /// <summary>
    /// Harnesses whose entry names a program that is not there, by id: an entry of ours reads
    /// stale, before a register and after it.
    /// </summary>
    public HashSet<string> ProgramIsGone { get; } = [with(StringComparer.Ordinal)];

    /// <summary>
    /// More advice that a register gives, by harness id: a code and a text. The code can be one
    /// that BrowserAI does not know.
    /// </summary>
    public Dictionary<string, List<(string Code, string Text)>> Advises { get; } = [];

    /// <summary>
    /// What <c>status</c> says is wrong with a harness's settings, by id, while the entry itself
    /// was read.
    /// </summary>
    public Dictionary<string, string> StatusErrors { get; } = [];

    public Dictionary<string, string> Approvals { get; } = [];

    /// <summary>Claude Code's user settings.json, where its approval is a rule.</summary>
    public FakeClaudeSettings Claude { get; } = new();

    /// <summary>
    /// Harnesses that do not keep an approval that is written to them, by id. The result then has
    /// an error and exit code 6, and the entry stays.
    /// </summary>
    public HashSet<string> NotKeeping { get; } = [with(StringComparer.Ordinal)];

    /// <summary>Harnesses whose approval cannot be read back after a register, by id.</summary>
    public HashSet<string> ReadBackSpent { get; } = [with(StringComparer.Ordinal)];

    /// <summary>
    /// A real file in place of a harness's program, by id, for a test that needs one on disk.
    /// </summary>
    public Dictionary<string, string> ClientPaths { get; } = [];

    /// <summary>
    /// What a harness's command prints when it fails. RegisterAI repeats up to 300 characters of
    /// it.
    /// </summary>
    public string Printed { get; set; } = "the fake client failed";

    /// <summary>The answer to every call, in place of the model's, when set.</summary>
    public ToolRun? Answer { get; set; }

    /// <summary>The answer to <c>describe</c> alone, in place of the model's, when set.</summary>
    public ToolRun? Described { get; set; }

    /// <summary>Whether every call throws, as a mistake in the runner would.</summary>
    public bool Throws { get; set; }

    public List<IReadOnlyList<string>> Calls { get; } = [];

    /// <summary>
    /// How long the caller would have waited for each run, in the order of <see cref="Calls"/>.
    /// </summary>
    public List<TimeSpan> Waits { get; } = [];

    public List<string> Verbs => [.. Calls.Select(call => call[0])];

    public string? UserEntry(string client) => _entries.GetValueOrDefault(client);

    public void Register(string client, string command) => _entries[client] = command;

    /// <summary>
    /// The value of one option in a recorded call, or <see langword="null"/>. The option is given
    /// with its dashes.
    /// </summary>
    public static string? Option(IReadOnlyList<string> call, string option)
    {
        ArgumentNullException.ThrowIfNull(call);

        for (var index = 0; index < call.Count - 1 && call[index] is not "--"; index++)
        {
            if (call[index] == option)
            {
                return call[index + 1];
            }
        }

        return null;
    }

    /// <summary>
    /// The ids of the harnesses a recorded call names, joined with a space, and empty for a call
    /// that names none.
    /// </summary>
    public static string Named(IReadOnlyList<string> call)
    {
        ArgumentNullException.ThrowIfNull(call);

        return string.Join(' ', Options(call, "--harness"));
    }

    /// <summary>
    /// The ids of the harnesses a recorded call leaves out, joined with a space, and empty for a
    /// call that leaves none out.
    /// </summary>
    public static string LeftOutOf(IReadOnlyList<string> call)
    {
        ArgumentNullException.ThrowIfNull(call);

        return string.Join(' ', Options(call, "--except-harness"));
    }

    /// <summary>
    /// The command after <c>--</c> in a recorded call, or <see langword="null"/>.
    /// </summary>
    public static string? Command(IReadOnlyList<string> call)
    {
        ArgumentNullException.ThrowIfNull(call);

        var separator = call.ToList().IndexOf("--");

        return separator >= 0 && separator + 1 < call.Count ? call[separator + 1] : null;
    }

    /// <inheritdoc/>
    public Task<ToolRun> RunAsync(IReadOnlyList<string> arguments, TimeSpan budget)
    {
        Waits.Add(budget);
        return AnsweredAsync(arguments);
    }

    private async Task<ToolRun> AnsweredAsync(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        Calls.Add([.. arguments]);

        if (Throws)
        {
            throw new InvalidOperationException("The fake RegisterAI was asked to throw, the way a defect in the runner would.");
        }

        if (Answer is { } canned)
        {
            return canned;
        }

        var verb = arguments[0];

        if (verb is "describe")
        {
            return arguments.Count is 1
                ? Described ?? new ToolRun(0, (await DescribeAsync()).ToJsonString(), string.Empty, TimedOut: false, null)
                : throw new InvalidOperationException($"BrowserAI passes describe nothing: {string.Join(' ', arguments)}");
        }

        for (var index = 1; index < arguments.Count && arguments[index] is not "--"; index++)
        {
            if (!Allowed.TryGetValue(arguments[index], out var takesValue))
            {
                throw new InvalidOperationException($"BrowserAI passes RegisterAI no '{arguments[index]}': {string.Join(' ', arguments)}");
            }

            index += takesValue ? 1 : 0;
        }

        var command = Command(arguments);
        var roots = Options(arguments, "--owned-root");
        var asked = Options(arguments, "--harness");
        var leftOut = Options(arguments, "--except-harness");
        var forAll = asked.Count is 0 || asked.Contains("all");

        // The version of the committed stamp, which is the RegisterAI in the payload, so that a new
        // release needs no edit here.
        var document = new JsonObject
        {
            ["tool"] = "registerai",
            ["version"] = await ResolvedVersions.FromRegisterAiStampAsync(),
            ["schema"] = ToolDocuments.Schema,
            ["verb"] = verb,
            ["dryRun"] = false,
            ["exitCode"] = 2,
            ["error"] = null,
            ["server"] = null,
            ["results"] = new JsonArray(),
        };

        if (UsageError(verb, asked, leftOut) is { } misused)
        {
            document["error"] = misused;
            return new ToolRun(2, document.ToJsonString(), string.Empty, TimedOut: false, null);
        }

        var answers = Knows
            .Where(harness => forAll || asked.Contains(harness.Id))
            .Select(harness => leftOut.Contains(harness.Id)
                ? LeftOut(harness, command, roots)
                : Result(verb, harness, command, roots, arguments.Contains("--replace"), Option(arguments, "--tool-approval")))
            .ToList();
        var code = CodeOf(verb, forAll, [.. answers.Select(static answer => answer.Code)]);
        var separator = arguments.ToList().IndexOf("--");

        document["exitCode"] = code;
        document["server"] = new JsonObject
        {
            ["name"] = Option(arguments, "--name"),
            ["command"] = command,
            ["args"] = new JsonArray([.. separator < 0 ? [] : arguments.Skip(separator + 2).Select(static argument => (JsonNode)argument)]),
            ["env"] = new JsonArray(),
        };
        document["results"] = new JsonArray([.. answers.Select(static answer => (JsonNode)answer.Result)]);

        return new ToolRun(code, document.ToJsonString(), string.Empty, TimedOut: false, null);
    }

    /// <summary>
    /// Why a command line is not understood, in RegisterAI's words and in the order it looks, or
    /// <see langword="null"/>.
    /// </summary>
    private string? UsageError(string verb, List<string> asked, List<string> leftOut)
    {
        var ids = Knows.ConvertAll(static harness => harness.Id);

        return leftOut.Count > 0 && verb is not "register" ? $"--except-harness is not an option of {verb}. Run 'registerai help {verb}'."
            : asked.Find(id => id is not "all" && !ids.Contains(id)) is { } unknown ? $"'{unknown}' is not a harness. Use {either([.. ids, "all"])}."
            : leftOut.Find(id => !ids.Contains(id)) is { } stranger ? $"'{stranger}' is not a harness that can be left out. Use {either(ids)}."
            : leftOut.Count > 0 && asked.Count > 0 ? "--except-harness and --harness do not go together. Pass one of the two."
            : null;

        static string either(List<string> words) => $"{string.Join(", ", words[..^1])} or {words[^1]}";
    }

    /// <summary>What <c>describe</c> prints, reduced to which harnesses there are.</summary>
    private async Task<JsonObject> DescribeAsync() => new()
    {
        ["tool"] = "registerai",
        ["version"] = await ResolvedVersions.FromRegisterAiStampAsync(),
        ["schema"] = ToolDocuments.Schema,
        ["verb"] = "describe",
        ["harnesses"] = new JsonArray([.. Knows.Select(static harness => (JsonNode)new JsonObject { ["id"] = harness.Id, ["name"] = harness.Name })]),
    };

    /// <summary>
    /// A harness that a register leaves out: it is read, and nothing is written, whatever is there.
    /// </summary>
    private (JsonObject Result, int Code) LeftOut(FakeApp harness, string? command, List<string> roots)
    {
        var client = harness.Id;
        var state = StateOf(client, command, roots);
        var place = PlaceOf(harness);

        place["before"] = Entry(state, client, ApprovalReading(client, state));
        place["action"] = "excepted";
        place["after"] = Entry(state, client, ApprovalReading(client, state));
        place["ran"] = new JsonArray();
        place["said"] = null;
        place["advice"] = new JsonArray();
        place["manual"] = null;
        place["error"] = null;

        return (place, Missing.Contains(client) ? 5 : 0);
    }

    /// <summary>One command of a harness: with its exit code, or cut off without one.</summary>
    private static JsonObject Ran(FakeApp harness, int? exitCode) => new()
    {
        ["argv"] = new JsonArray(harness.Program, "mcp"),
        ["exitCode"] = exitCode,
        ["timedOut"] = exitCode is null,
    };

    /// <summary>Which harness a result is about, and where its program and its entry are.</summary>
    private JsonObject PlaceOf(FakeApp harness) => new()
    {
        ["harness"] = harness.Id,
        ["harnessName"] = harness.Name,
        ["harnessPath"] = Missing.Contains(harness.Id) ? null : ClientPaths.GetValueOrDefault(harness.Id) ?? harness.Program,
        ["config"] = harness.Config,
    };

    /// <summary>
    /// What a harness's entry is. Claude Code's is read from its file, which needs no program. The
    /// others are asked.
    /// </summary>
    private string StateOf(string client, string? command, List<string> roots) =>
        Missing.Contains(client) && client is not "claude-code" ? "unknown"
        : Unreadable.Contains(client) ? "unreadable"
        : _entries.TryGetValue(client, out var entry) ? Classify(client, entry, command, roots)
        : "absent";

    /// <summary>
    /// The one exit code of a run: the first of 1, 4, 3, 5 and 6 that applies, or 0.
    /// </summary>
    private static int CodeOf(string verb, bool forAll, IReadOnlyList<int> codes)
    {
        // In a run for every harness, a harness that is not there does not count, unless it is a
        // register and none is there.
        var counted = forAll && (verb is not "register" || !codes.All(static code => code is 5)) ? codes.Where(static code => code is not 5).ToList() : [.. codes];

        return Precedence.FirstOrDefault(counted.Contains);
    }

    private static List<string> Options(IReadOnlyList<string> call, string option)
    {
        var values = new List<string>();

        for (var index = 0; index < call.Count - 1 && call[index] is not "--"; index++)
        {
            if (call[index] == option)
            {
                values.Add(call[index + 1]);
            }
        }

        return values;
    }

    private (JsonObject Result, int Code) Result(string verb, FakeApp harness, string? command, List<string> roots, bool replace, string? approval)
    {
        var client = harness.Id;
        var missing = Missing.Contains(client);
        var place = PlaceOf(harness);
        var state = StateOf(client, command, roots);
        var before = Entry(state, client, verb is "unregister" ? null : ApprovalReading(client, state));
        var notFound = $"{Path.GetFileName(harness.Program)} was not found on PATH or in '{Path.GetDirectoryName(harness.Program)}', so {(verb is "status" ? $"what {harness.Name} has registered is not known" : $"nothing was run for {harness.Name}")}.";
        var notReadable = $"'{harness.Config}' is not readable JSON (reading stops at line 1, byte 2), so what is registered there is not known.";

        if (verb is "status")
        {
            var wrong = state is "ours" or "ours-stale" ? StatusErrors.GetValueOrDefault(client) : null;

            foreach (var (name, value) in before)
            {
                place[name] = value?.DeepClone();
            }

            place["advice"] = new JsonArray([.. SwitchedOff.Contains(client) && state is "ours" or "ours-stale" ? [Advice("entry-disabled", SwitchedOffText(harness))] : Array.Empty<JsonNode>()]);
            place["error"] = state switch { "unknown" => notFound, "unreadable" => notReadable, _ => wrong };

            return (place, state switch { "unknown" => 5, "unreadable" => 4, _ => wrong is null ? 0 : 6 });
        }

        var action = (verb, state) switch
        {
            (_, "unknown") => "harness-not-found",
            (_, "unreadable") => "refused-unreadable",
            ("register", "absent") => "added",
            ("register", "ours") => replace ? "replaced" : "none",
            ("register", "ours-stale") => string.Equals(_entries[client], command, StringComparison.OrdinalIgnoreCase) && !replace ? "none" : "replaced",
            (_, "foreign") => "refused-foreign",
            ("unregister", "absent") => "none",
            _ => "removed",
        };

        if (missing && action is "added" or "replaced" or "removed")
        {
            action = "harness-not-found";
        }

        var (error, code) = action switch
        {
            "harness-not-found" => (notFound, 5),
            "refused-unreadable" => ($"{notReadable} Nothing was changed.", 4),
            "refused-foreign" => ($"{harness.Name} has an entry named 'browserai' that starts '{_entries.GetValueOrDefault(client)}'. It is not known to belong to this server. Nothing was changed.", 3),
            _ => ((string?)null, 0),
        };

        string? said = null;
        var advice = new List<JsonObject>();
        var ran = new JsonArray([.. InTheSecondCommand.Contains(client) ? [Ran(harness, exitCode: 0)] : Array.Empty<JsonNode>()]);

        if (action is "added" or "replaced" or "removed" && OutOfTime.Contains(client))
        {
            error = $"{Path.GetFileName(harness.Program)} did not finish in time and was stopped while {(action is "removed" ? "removing" : "writing")} the entry.";
            ran.Add(Ran(harness, exitCode: null));
            action = "failed";
            code = 1;
        }
        else if (action is "added" or "replaced" or "removed" && Failing.Contains(client))
        {
            ran.Add(Ran(harness, exitCode: 1));
            said = Printed;

            var words = string.Join(' ', Printed.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).TrimEnd('.');

            error = $"{Path.GetFileName(harness.Program)} exited 1 while {(action is "removed" ? "removing" : "writing")} the entry, saying: {(words.Length <= 300 ? words : words[..300] + " (cut)")}.";
            action = "failed";
            code = 1;

            if (LosingTheEntry.Contains(client))
            {
                _ = _entries.Remove(client);
                _ = Approvals.Remove(client);
            }
        }
        else if (action is "added" or "replaced")
        {
            _entries[client] = command!;
        }
        else if (action is "removed")
        {
            _ = _entries.Remove(client);
            _ = Approvals.Remove(client);
        }

        if (action is "added" or "replaced" or "removed")
        {
            advice.Add(SeenWhen(harness));
        }

        if (verb is "register" && action is "added" or "replaced" or "none")
        {
            // What could not be written or read is an error too, with exit code 6. A person's rule
            // that wins, and an app without the setting, are advice only.
            var (written, notTaken, problem) = client switch
            {
                "claude-code" => Claude.Register(approval),
                "deepseek-harness" => (false, approval is ApprovalWords.Unset ? $"{harness.Name} runs a server's tools without asking, and has no setting per server for that." : null, false),
                _ => BesideTheEntry(client, approval),
            };

            if (written && action is "none")
            {
                action = "updated";

                if (client is not "claude-code")
                {
                    advice.Add(SeenWhen(harness));
                }
            }

            if (notTaken is not null)
            {
                advice.Add(Advice("settings-not-set", notTaken));
                (error, code) = problem ? (notTaken, 6) : (error, code);
            }

            if (SwitchedOff.Contains(client))
            {
                advice.Add(Advice("entry-disabled", SwitchedOffText(harness)));
            }

            advice.AddRange(Advises.GetValueOrDefault(client, []).Select(static more => Advice(more.Code, more.Text)));
        }
        else if (client is "claude-code" && verb is "unregister" && action is "removed" or "none" && Claude.Unregister() is { } stayed)
        {
            advice.Add(Advice("settings-not-set", stayed));
            (error, code) = (stayed, 6);
        }

        var afterState = _entries.TryGetValue(client, out var now) ? Classify(client, now, command, roots) : state is "unknown" or "unreadable" ? state : "absent";
        var afterApproval = verb is "unregister" || action is "failed" || ReadBackSpent.Contains(client) ? null : ApprovalReading(client, afterState);

        place["before"] = before;
        place["action"] = action;
        place["after"] = Entry(afterState, client, afterApproval);
        place["ran"] = ran;
        place["said"] = said;
        place["advice"] = new JsonArray([.. advice]);
        place["manual"] = harness.ByHand is { } line ? verb is "register" ? $"{line} add browserai '--' '{command}'" : $"{line} remove browserai" : null;
        place["error"] = error;

        return (place, code);
    }

    /// <summary>
    /// The approval of a harness that holds a word beside its entry. It returns whether it was
    /// written, what is not as asked, and whether that is a problem.
    /// </summary>
    private (bool Written, string? NotTaken, bool Problem) BesideTheEntry(string client, string? approval)
    {
        const string NotSet = "Codex did not take this setting for the entry: default_tools_approval_mode should be \"approve\" and is not set: Codex took the write and does not show it afterwards, as a Codex does that does not know the setting. The server itself is registered.";

        var held = Approvals.GetValueOrDefault(client);
        var wanted = approval switch
        {
            ApprovalWords.Approve => ApprovalWords.Approve,
            ApprovalWords.Unset => held is ApprovalWords.Approve ? null : held,
            null => held ?? ApprovalWords.Approve,
            _ => approval,
        };

        if (string.Equals(wanted, held, StringComparison.Ordinal))
        {
            return (false, ReadBackSpent.Contains(client) ? NotSet : null, true);
        }

        if (NotKeeping.Contains(client))
        {
            return (false, NotSet, true);
        }

        if (wanted is null)
        {
            _ = Approvals.Remove(client);
        }
        else
        {
            Approvals[client] = wanted;
        }

        return (true, ReadBackSpent.Contains(client) ? NotSet : null, true);
    }

    private JsonObject Entry(string state, string client, string? toolApproval)
    {
        var command = state is "unknown" or "unreadable" ? null : _entries.GetValueOrDefault(client);

        return new JsonObject
        {
            ["state"] = state,
            ["command"] = command,
            ["args"] = new JsonArray(),
            ["env"] = new JsonArray(),
            ["resolvesTo"] = command is null ? null : Resolve(command, client),

            // Claude Code does not say.
            ["enabled"] = command is null || (client is "claude-code" && !SwitchedOff.Contains(client)) ? null : !SwitchedOff.Contains(client),
            ["toolApproval"] = toolApproval,
            ["settings"] = client is not "claude-code" && state is "ours" or "ours-stale"
                ? new JsonObject { ["startupTimeout"] = null, ["toolTimeout"] = null, ["error"] = null }
                : null,
        };
    }

    /// <summary>What an entry reads about its approval.</summary>
    private string? ApprovalReading(string client, string state) =>
        state is not ("ours" or "ours-stale") ? null
        : client switch
        {
            "claude-code" => Claude.Word,
            "deepseek-harness" => ApprovalWords.Approve,
            _ => Approvals.GetValueOrDefault(client) ?? ApprovalWords.None,
        };

    /// <summary>
    /// The advice about when a change of an entry is seen, in RegisterAI's words for that harness.
    /// </summary>
    private static JsonObject SeenWhen(FakeApp harness) => Advice("restart-session", harness.Id switch
    {
        "codex" => "Start a new Codex thread to use the change.",
        _ => $"Start a new {harness.Name} session to use the change.",
    });

    private static string SwitchedOffText(FakeApp harness) =>
        $"The entry is switched off in {harness.Name}, so {harness.Name} does not start the server. To switch it on, {(harness.Id is "deepseek-harness" ? "take \"disabled\": true or \"enabled\": false out of its row" : "set enabled = true for it")} in '{harness.Config}'.";

    private static JsonObject Advice(string code, string text) => new() { ["code"] = code, ["text"] = text };

    private string Classify(string client, string entry, string? command, List<string> roots)
    {
        var resolved = Resolve(entry, client);
        var namesCommand = command is not null && string.Equals(entry, command, StringComparison.OrdinalIgnoreCase);
        var underRoot = resolved is not null && roots.Any(root =>
            resolved.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

        if (!namesCommand && !underRoot)
        {
            return "foreign";
        }

        return resolved is null || ProgramIsGone.Contains(client) || !File.Exists(resolved) || (command is not null && !namesCommand) ? "ours-stale" : "ours";
    }

    /// <summary>What a command names, resolved as RegisterAI does it.</summary>
    private static string? Resolve(string command, string client)
    {
        var text = command;

        if (client is "claude-code" && text.Contains("${", StringComparison.Ordinal))
        {
            var open = text.IndexOf("${", StringComparison.Ordinal);
            var close = text.IndexOf('}', open, StringComparison.Ordinal);
            var name = text[(open + 2)..close];

            text = text[..open] + (Environment.GetEnvironmentVariable(name) ?? text[open..(close + 1)]) + text[(close + 1)..];
        }

        try
        {
            return Path.IsPathFullyQualified(text) ? Path.GetFullPath(text) : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}

/// <summary>One harness that <see cref="FakeRegisterAi"/> knows.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">The name a person reads.</param>
/// <param name="Program">Where its program is, when it is found.</param>
/// <param name="Config">The file its entry is in.</param>
/// <param name="ByHand">
/// How the line begins that changes an entry by hand, or <see langword="null"/> for a harness that
/// has no command for it.
/// </param>
internal sealed record FakeApp(string Id, string Name, string Program, string Config, string? ByHand);
