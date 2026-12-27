// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Registration;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// RegisterAI in process: it reads the command line BrowserAI builds, decides the way
/// RegisterAI decides, keeps the entries in memory, and answers with a document
/// of RegisterAI 1.0.0's contract, schema 1. Every call is recorded.
/// </summary>
/// <remarks>
/// <para>
/// <b>Added 2026-10-03 with the switch to RegisterAI, in place of the double that
/// played each client's command line.</b> What RegisterAI does against real apps is
/// RegisterAI's own suite's to hold, and <c>RegisterAiTests</c> drives the real one
/// from the payload; what this models is enough of its contract for BrowserAI's side
/// to be driven: which command line goes out, and what BrowserAI makes of each answer.
/// </para>
/// <para>
/// ⚠️ <b>Held to the contract the shipped tool publishes</b>, since 2026-12-26:
/// <c>FakeRegisterAiTests</c> checks what this answers against the schema
/// <c>RegisterAI.exe describe</c> prints, for every state, verb and approval it models, so a
/// fake that drifts from the tool is a red run.
/// </para>
/// <para>
/// <b>It knows the harnesses in <see cref="Knows"/></b>, the three of RegisterAI 1.0.0 by default,
/// and an arm adds one nobody has heard of. A run that names none is for all of them; one that names
/// a harness it does not know is a usage error. ⚠️ <b>An option BrowserAI has no business
/// passing throws</b>, a time limit and the draft contract's <c>--client</c> and <c>--scope</c>
/// among them.
/// </para>
/// <para>
/// <b><c>--except-harness</c> is a register's alone</b>, since 2026-12-27: the harness it names is
/// read and not written, its action is <c>excepted</c>, and <c>describe</c> says which ids there are.
/// An id it does not know, the option beside <c>--harness</c> and the option on another verb are usage
/// errors, which <c>FakeRegisterAiTests</c> holds each to. <i>Corrected the same day (previously "in the
/// shipped tool's own words, which <c>FakeRegisterAiTests</c> holds each to")</i>: the sentences here
/// are copied from RegisterAI's source at 6b827f6 and are held to nothing, because its words are its own
/// to change.
/// </para>
/// <para>
/// <b>Ownership is RegisterAI's rule, reduced:</b> an entry naming exactly the command
/// given, case aside, or naming a file under an <c>--owned-root</c>, is ours; ours and
/// naming a file that is gone, or naming something other than the command, is stale;
/// anything else is foreign. Claude Code's <c>${NAME}</c> is expanded from this
/// process's environment; nothing is looked up on PATH, so a bare name is ours only by
/// naming the command, and stale.
/// </para>
/// <para>
/// <b>The approval is RegisterAI 1.0.0's rule, reduced.</b> Claude Code's is a rule in its
/// user's settings.json, <see cref="Claude"/>. DeepSeek Harness has no setting for it and always
/// reads <c>approve</c>, and says so when asked to take it away. Any other holds a word beside its
/// entry, in <see cref="Approvals"/>, and reads <c>none</c> without one. An absent entry and a
/// foreign one read nothing.
/// A register with <c>--tool-approval approve</c> writes the approval over any word, with
/// <c>unset</c> takes it away and nothing else, and with the option left out writes it where
/// there is none. A kept entry whose approval was written is <c>updated</c>. One in
/// <see cref="NotKeeping"/> keeps none of it: the entry stays, the result's <c>error</c> and the
/// advice <c>settings-not-set</c> say so, and the exit code is 6.
/// </para>
/// <para>
/// <b>A change of an entry carries the advice about when it is seen</b>, as
/// RegisterAI's does, and a kept Claude Code entry whose rule was written carries none: an open
/// session reads the rule at its next turn.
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
    public List<FakeHarness> Knows { get; } =
    [
        new("claude-code", "Claude Code", @"C:\fake\clients\claude.exe", @"C:\fake\profile\.claude.json", "claude mcp"),
        new("codex", "Codex", @"C:\fake\clients\codex.exe", @"C:\fake\profile\.codex\config.toml", "codex mcp"),
        new("deepseek-harness", "DeepSeek Harness", @"C:\fake\clients\dsh.cmd", @"C:\fake\profile\.dsh\cordis.patch.yml", null),
    ];

    /// <summary>Where the fake says it is.</summary>
    public string Executable { get; set; } = @"C:\fake\current\payload\registerai\RegisterAI.exe";

    /// <summary>Every harness's entry, by its id: the command it names.</summary>
    private readonly Dictionary<string, string> _entries = [with(StringComparer.Ordinal)];

    /// <summary>Harnesses whose program is not found, by id.</summary>
    public HashSet<string> Missing { get; } = [with(StringComparer.Ordinal)];

    /// <summary>Harnesses whose configuration cannot be read, by id.</summary>
    public HashSet<string> Unreadable { get; } = [with(StringComparer.Ordinal)];

    /// <summary>Harnesses whose write fails, by id.</summary>
    public HashSet<string> Failing { get; } = [with(StringComparer.Ordinal)];

    /// <summary>
    /// Of those in <see cref="Failing"/>, the ones whose entry is gone all the same, by id: a removal that
    /// ended in an error after it had removed, and a replacement whose second half was not made. RegisterAI
    /// then looks at no approval.
    /// </summary>
    public HashSet<string> LosingTheEntry { get; } = [with(StringComparer.Ordinal)];

    /// <summary>Harnesses in which a person switched the entry off, by id: it reads <c>enabled</c> false, and a register says so.</summary>
    public HashSet<string> SwitchedOff { get; } = [with(StringComparer.Ordinal)];

    /// <summary>Harnesses whose entry names a program that is not there, by id: an entry of ours reads stale, before a register and after it.</summary>
    public HashSet<string> ProgramIsGone { get; } = [with(StringComparer.Ordinal)];

    /// <summary>More that a register advises, by harness id: a code and a text, one of a later RegisterAI included.</summary>
    public Dictionary<string, List<(string Code, string Text)>> Advises { get; } = [];

    /// <summary>What <c>status</c> says is wrong with a harness's settings, by id, the entry itself read.</summary>
    public Dictionary<string, string> StatusErrors { get; } = [];

    /// <summary>The approval of a harness that keeps it beside its entry, by id: the word the entry holds, or none when it is not named. Claude Code's is in <see cref="Claude"/>.</summary>
    public Dictionary<string, string> Approvals { get; } = [];

    /// <summary>Claude Code's user settings.json, where its approval is a rule.</summary>
    public FakeClaudeSettings Claude { get; } = new();

    /// <summary>Harnesses that keep no approval written to them, by id: the write does not read back.</summary>
    public HashSet<string> NotKeeping { get; } = [with(StringComparer.Ordinal)];

    /// <summary>Harnesses whose approval cannot be read back after a register, by id: the run's <c>after</c> reads nothing.</summary>
    public HashSet<string> ReadBackSpent { get; } = [with(StringComparer.Ordinal)];

    /// <summary>A real file standing in for a harness's program, by id, where an arm needs one on disk.</summary>
    public Dictionary<string, string> ClientPaths { get; } = [];

    /// <summary>What a harness's command prints when it fails, which RegisterAI repeats up to 300 characters of.</summary>
    public string Printed { get; set; } = "the fake client failed";

    /// <summary>A run that replaces the model's answer for every call, when set.</summary>
    public ToolRun? Answer { get; set; }

    /// <summary>A run that replaces the model's answer to <c>describe</c> alone, when set.</summary>
    public ToolRun? Described { get; set; }

    /// <summary>Whether every call throws, the way a defect in the runner would.</summary>
    public bool Throws { get; set; }

    /// <summary>Every command line, in order.</summary>
    public List<IReadOnlyList<string>> Calls { get; } = [];

    /// <summary>How long the caller would have waited for each run, in the order of <see cref="Calls"/>.</summary>
    public List<TimeSpan> Waits { get; } = [];

    /// <summary>The verb of each call.</summary>
    public List<string> Verbs => [.. Calls.Select(call => call[0])];

    /// <summary>The entry a harness has, or null.</summary>
    /// <param name="client">The harness's id.</param>
    /// <returns>The command.</returns>
    public string? UserEntry(string client) => _entries.GetValueOrDefault(client);

    /// <summary>Gives a harness an entry, as somebody would have registered it.</summary>
    /// <param name="client">The harness's id.</param>
    /// <param name="command">The command.</param>
    public void Register(string client, string command) => _entries[client] = command;

    /// <summary>The value of one option in a recorded call, or null.</summary>
    /// <param name="call">The call.</param>
    /// <param name="option">The option, with its dashes.</param>
    /// <returns>Its value.</returns>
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

    /// <summary>The harnesses a recorded call names, by id and joined with a space; empty for a call that names none.</summary>
    /// <param name="call">The call.</param>
    /// <returns>The ids.</returns>
    public static string Named(IReadOnlyList<string> call)
    {
        ArgumentNullException.ThrowIfNull(call);

        return string.Join(' ', Options(call, "--harness"));
    }

    /// <summary>The harnesses a recorded call leaves out, by id and joined with a space; empty for a call that leaves none out.</summary>
    /// <param name="call">The call.</param>
    /// <returns>The ids.</returns>
    public static string LeftOutOf(IReadOnlyList<string> call)
    {
        ArgumentNullException.ThrowIfNull(call);

        return string.Join(' ', Options(call, "--except-harness"));
    }

    /// <summary>The command after <c>--</c> in a recorded call, or null.</summary>
    /// <param name="call">The call.</param>
    /// <returns>The command.</returns>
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

    /// <summary>What a run answers, decided the way RegisterAI decides.</summary>
    /// <param name="arguments">The command line.</param>
    /// <returns>The run.</returns>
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

        // The version is the one the committed stamp names, so the fake reports the
        // RegisterAI the payload carries and a new release needs no edit here.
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

    /// <summary>Why a command line is not understood, in RegisterAI's words and in the order it looks, or <see langword="null"/>.</summary>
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

    /// <summary>What <c>describe</c> prints, reduced to what says which harnesses there are.</summary>
    private async Task<JsonObject> DescribeAsync() => new()
    {
        ["tool"] = "registerai",
        ["version"] = await ResolvedVersions.FromRegisterAiStampAsync(),
        ["schema"] = ToolDocuments.Schema,
        ["verb"] = "describe",
        ["harnesses"] = new JsonArray([.. Knows.Select(static harness => (JsonNode)new JsonObject { ["id"] = harness.Id, ["name"] = harness.Name })]),
    };

    /// <summary>A harness a register leaves out: read, and neither written nor judged, whatever is there.</summary>
    private (JsonObject Result, int Code) LeftOut(FakeHarness harness, string? command, List<string> roots)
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

    /// <summary>Which harness a result is about, and where its program and its entry are.</summary>
    private JsonObject PlaceOf(FakeHarness harness) => new()
    {
        ["harness"] = harness.Id,
        ["harnessName"] = harness.Name,
        ["harnessPath"] = Missing.Contains(harness.Id) ? null : ClientPaths.GetValueOrDefault(harness.Id) ?? harness.Program,
        ["config"] = harness.Config,
    };

    /// <summary>What a harness's entry is. Claude Code's is read from its file, which needs no program; the others are asked.</summary>
    private string StateOf(string client, string? command, List<string> roots) =>
        Missing.Contains(client) && client is not "claude-code" ? "unknown"
        : Unreadable.Contains(client) ? "unreadable"
        : _entries.TryGetValue(client, out var entry) ? Classify(client, entry, command, roots)
        : "absent";

    /// <summary>The one exit code of a run: the first of 1, 4, 3, 5, 6 and 0 that applies.</summary>
    private static int CodeOf(string verb, bool forAll, IReadOnlyList<int> codes)
    {
        // For every harness, one that is not there changes the code only when none is, and never for a read.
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

    private (JsonObject Result, int Code) Result(string verb, FakeHarness harness, string? command, List<string> roots, bool replace, string? approval)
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

        if (action is "added" or "replaced" or "removed" && Failing.Contains(client))
        {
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
            // What could not be written or read is the error too, and exit code 6; a rule of the
            // person's that wins, and an app without a setting, are an advice alone.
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
        place["ran"] = new JsonArray();
        place["said"] = said;
        place["advice"] = new JsonArray([.. advice]);
        place["manual"] = harness.ByHand is { } line ? verb is "register" ? $"{line} add browserai '--' '{command}'" : $"{line} remove browserai" : null;
        place["error"] = error;

        return (place, code);
    }

    /// <summary>The approval of a harness that holds a word beside its entry, kept or not by it.</summary>
    /// <returns>Whether it was written, what is not as asked, and whether that is a problem.</returns>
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

    /// <summary>What an entry reads about its approval, as RegisterAI 1.0.0 reports it.</summary>
    private string? ApprovalReading(string client, string state) =>
        state is not ("ours" or "ours-stale") ? null
        : client switch
        {
            "claude-code" => Claude.Word,
            "deepseek-harness" => ApprovalWords.Approve,
            _ => Approvals.GetValueOrDefault(client) ?? ApprovalWords.None,
        };

    /// <summary>The advice a change of an entry carries about when it is seen, in RegisterAI's words for that harness.</summary>
    private static JsonObject SeenWhen(FakeHarness harness) => Advice("restart-session", harness.Id switch
    {
        "codex" => "Start a new Codex thread to use the change.",
        _ => $"Start a new {harness.Name} session to use the change.",
    });

    private static string SwitchedOffText(FakeHarness harness) =>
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

    /// <summary>What a command names, the way RegisterAI resolves it.</summary>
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

/// <summary>One harness <see cref="FakeRegisterAi"/> knows.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">The name a person reads.</param>
/// <param name="Program">Where its program is, when it is found.</param>
/// <param name="Config">The file its entry is in.</param>
/// <param name="ByHand">What the line that changes an entry by hand starts with, or <see langword="null"/> for a harness that has no command for it.</param>
internal sealed record FakeHarness(string Id, string Name, string Program, string Config, string? ByHand);
