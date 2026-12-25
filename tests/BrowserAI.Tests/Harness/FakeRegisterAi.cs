// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Registration;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// RegisterAI in process: it reads the command line BrowserAI builds, decides the way
/// RegisterAI decides, keeps the entries in memory, and answers with a document
/// of RegisterAI 1.0.0's schema, 2. Every call is recorded.
/// </summary>
/// <remarks>
/// <para>
/// <b>Added 2026-10-03 with the switch to RegisterAI, in place of the double that
/// played each client's command line.</b> What RegisterAI does against real clients is
/// RegisterAI's own suite's to hold, and <c>RegisterAiTests</c> drives the real one
/// from the payload; what this models is enough of its contract for BrowserAI's side
/// to be driven: which command line goes out, and what BrowserAI makes of each answer.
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
/// <b>The approval is RegisterAI 0.4.0's rule, reduced, since 2026-12-21:</b> a client in
/// <see cref="ReportsApproval"/>, Codex alone by default as at 0.4.0, holds a word for its
/// user-scope entry in <see cref="Approvals"/> and reads <c>none</c> without one; every other
/// client, scope, absent entry and foreign one reads nothing. A register with
/// <c>--tool-approval approve</c> writes <c>approve</c> over any word, with <c>unset</c> takes
/// <c>approve</c> away and nothing else, and with the option left out writes <c>approve</c>
/// where there is none. A kept entry whose approval was written is <c>updated</c>; a client in
/// <see cref="NotKeeping"/> keeps none of it and the run carries the advice
/// <c>codex-settings-not-set</c>, the entry staying.
/// </para>
/// <para>
/// <b>User scope alone since 2026-12-25</b>, when BrowserAI's setup in one project went (235):
/// a run that names another scope, or a project, throws, because no BrowserAI makes one. The
/// documents carry no <c>project</c> and no <c>path</c>, the two keys schema 2 took away.
/// </para>
/// </remarks>
internal sealed class FakeRegisterAi : IRegisterAi
{
    /// <summary>Both clients RegisterAI knows, in its fixed order.</summary>
    private static readonly string[] ClientIds = ["claude-code", "codex"];

    /// <summary>Where the fake says it is.</summary>
    public string Executable { get; set; } = @"C:\fake\current\payload\registerai\RegisterAI.exe";

    /// <summary>Every client's user-scope entry, by client id: the command it names.</summary>
    private readonly Dictionary<string, string> _entries = [with(StringComparer.Ordinal)];

    /// <summary>Clients whose executable is not found.</summary>
    public HashSet<string> Missing { get; } = [with(StringComparer.Ordinal)];

    /// <summary>Clients whose configuration cannot be read.</summary>
    public HashSet<string> Unreadable { get; } = [with(StringComparer.Ordinal)];

    /// <summary>Clients whose write fails.</summary>
    public HashSet<string> Failing { get; } = [with(StringComparer.Ordinal)];

    /// <summary>Each client's user-scope approval, by client id: the word its entry holds; a client not named holds none.</summary>
    public Dictionary<string, string> Approvals { get; } = [];

    /// <summary>The clients RegisterAI reports an approval for: Codex alone, as at 0.4.0.</summary>
    public HashSet<string> ReportsApproval { get; } = [with(StringComparer.Ordinal), "codex"];

    /// <summary>Clients that keep no approval written to them: the write does not read back.</summary>
    public HashSet<string> NotKeeping { get; } = [with(StringComparer.Ordinal)];

    /// <summary>
    /// The advice a client in <see cref="NotKeeping"/> gives in place of 0.4.0's
    /// <c>codex-settings-not-set</c>, by client id: RegisterAI's candidate of 0.5.0 advises
    /// <c>claude-settings-not-set</c> when a deny rule of the person's stays.
    /// </summary>
    public Dictionary<string, JsonObject> NotKeptAdvice { get; } = [with(StringComparer.Ordinal)];

    /// <summary>Clients whose approval cannot be read back after a register: the run's <c>after</c> reads nothing.</summary>
    public HashSet<string> ReadBackSpent { get; } = [with(StringComparer.Ordinal)];

    /// <summary>A real file standing in for a client's executable, by client id, where an arm needs one on disk.</summary>
    public Dictionary<string, string> ClientPaths { get; } = [];

    /// <summary>A run that replaces the model's answer for every call, when set.</summary>
    public ToolRun? Answer { get; set; }

    /// <summary>Whether every call throws, the way a defect in the runner would.</summary>
    public bool Throws { get; set; }

    /// <summary>Every command line, in order.</summary>
    public List<IReadOnlyList<string>> Calls { get; } = [];

    /// <summary>How long the caller would have waited for each run, in the order of <see cref="Calls"/>.</summary>
    public List<TimeSpan> Waits { get; } = [];

    /// <summary>The verb of each call.</summary>
    public List<string> Verbs => [.. Calls.Select(call => call[0])];

    /// <summary>The user-scope entry a client has, or null.</summary>
    /// <param name="client">The client id.</param>
    /// <returns>The command.</returns>
    public string? UserEntry(string client) => _entries.GetValueOrDefault(client);

    /// <summary>Gives a client a user-scope entry, as somebody would have registered it.</summary>
    /// <param name="client">The client id.</param>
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

        if (Option(arguments, "--scope") is not "user" || arguments.Contains("--project") || arguments.Contains("--path-folder"))
        {
            throw new InvalidOperationException($"BrowserAI registers at user scope and nowhere else, and this run asks for another: {string.Join(' ', arguments)}");
        }

        var command = Command(arguments);
        var roots = Options(arguments, "--owned-root");
        var replace = arguments.Contains("--replace");
        var approval = Option(arguments, "--tool-approval");
        var asked = Options(arguments, "--client");
        var clients = ClientIds
            .Where(client => asked.Count is 0 || asked.Contains("all") || asked.Contains(client))
            .ToList();

        var results = new JsonArray();

        foreach (var client in clients)
        {
            results.Add(Result(verb, client, command, roots, replace, approval));
        }

        // The version is the one the committed stamp names, so the fake reports the
        // RegisterAI the payload carries and a new release needs no edit here.
        var document = new JsonObject
        {
            ["tool"] = "registerai",
            ["version"] = await ResolvedVersions.FromRegisterAiStampAsync(),
            ["schema"] = ToolDocuments.Schema,
            ["verb"] = verb,
            ["dryRun"] = false,
            ["exitCode"] = 0,
            ["error"] = null,
            ["server"] = new JsonObject { ["name"] = Option(arguments, "--name"), ["command"] = command, ["args"] = new JsonArray(), ["env"] = new JsonArray() },
            ["results"] = results,
        };

        return new ToolRun(0, document.ToJsonString(), string.Empty, TimedOut: false, null);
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

    private JsonObject Result(string verb, string client, string? command, List<string> roots, bool replace, string? approval)
    {
        var missing = Missing.Contains(client);
        var clientPath = missing ? null : ClientPaths.GetValueOrDefault(client) ?? $@"C:\fake\clients\{(client is "codex" ? "codex" : "claude")}.exe";
        var config = client is "codex" ? @"C:\fake\profile\.codex\config.toml" : @"C:\fake\profile\.claude.json";

        var state = missing && client is "codex" ? "unknown"
            : Unreadable.Contains(client) ? "unreadable"
            : _entries.TryGetValue(client, out var entry) ? Classify(client, entry, command, roots)
            : "absent";

        var before = Entry(state, _entries.GetValueOrDefault(client), client, ApprovalReading(client, state));

        if (verb is "status")
        {
            var status = new JsonObject
            {
                ["client"] = client,
                ["scope"] = "user",
                ["clientPath"] = clientPath,
                ["config"] = config,
            };

            foreach (var (name, value) in before)
            {
                status[name] = value?.DeepClone();
            }

            status["advice"] = new JsonArray();
            status["error"] = state switch
            {
                "unknown" => "codex.exe was not found, so what Codex has registered is not known.",
                "unreadable" => $"'{config}' is not readable JSON, so what is registered there is unknown.",
                _ => null,
            };

            return status;
        }

        var action = (verb, state) switch
        {
            (_, "unknown") => "client-not-found",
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
            action = "client-not-found";
        }

        var error = action switch
        {
            "client-not-found" => $"{(client is "codex" ? "codex.exe" : "claude.exe")} was not found on PATH, so nothing was run.",
            "refused-unreadable" => $"'{config}' is not readable JSON, so what is registered there is unknown. Nothing was changed.",
            "refused-foreign" => $"The entry names '{_entries.GetValueOrDefault(client)}', which is not under an owned root and is not the command given. Nothing was changed.",
            _ => null,
        };

        string? said = null;
        var advice = new JsonArray();

        if (action is "added" or "replaced" or "removed" && Failing.Contains(client))
        {
            action = "failed";
            said = "the fake client failed";
            error = $"{(client is "codex" ? "codex.exe" : "claude.exe")} exited 1 while writing the entry. What it printed is in 'said'.";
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

        // RegisterAI 0.4.0's approval: written beside the entry for a client it reports one
        // for, and kept or not by the client.
        if (verb is "register" && ReportsApproval.Contains(client) && action is "added" or "replaced" or "none")
        {
            var held = Approvals.GetValueOrDefault(client);
            var wanted = approval switch
            {
                ApprovalWords.Approve => ApprovalWords.Approve,
                ApprovalWords.Unset => held is ApprovalWords.Approve ? null : held,
                null => held ?? ApprovalWords.Approve,
                _ => approval,
            };

            if (!string.Equals(wanted, held, StringComparison.Ordinal))
            {
                if (NotKeeping.Contains(client))
                {
                    advice.Add(NotKeptAdvice.TryGetValue(client, out var own) ? (JsonObject)own.DeepClone() : SettingsNotSet());
                }
                else
                {
                    if (wanted is null)
                    {
                        _ = Approvals.Remove(client);
                    }
                    else
                    {
                        Approvals[client] = wanted;
                    }

                    if (action is "none")
                    {
                        action = "updated";
                    }
                }
            }

            if (ReadBackSpent.Contains(client) && advice.Count is 0)
            {
                advice.Add(SettingsNotSet());
            }
        }

        var afterState = _entries.TryGetValue(client, out var now) ? Classify(client, now, command, roots) : "absent";
        var afterApproval = verb is "register" && ReadBackSpent.Contains(client) ? null : ApprovalReading(client, afterState);

        return new JsonObject
        {
            ["client"] = client,
            ["scope"] = "user",
            ["clientPath"] = clientPath,
            ["config"] = config,
            ["before"] = before,
            ["action"] = action,
            ["after"] = action is "failed" ? before.DeepClone() : Entry(afterState, _entries.GetValueOrDefault(client), client, afterApproval),
            ["ran"] = new JsonArray(),
            ["said"] = said,
            ["advice"] = advice,
            ["manual"] = $"{(client is "codex" ? "codex" : "claude")} mcp {(verb is "register" ? "add" : "remove")} browserai",
            ["error"] = error,
        };
    }

    private static JsonObject Entry(string state, string? command, string client, string? toolApproval) => new()
    {
        ["state"] = state,
        ["command"] = command,
        ["args"] = new JsonArray(),
        ["env"] = new JsonArray(),
        ["resolvesTo"] = command is null ? null : Resolve(command, client),
        ["toolApproval"] = toolApproval,
    };

    /// <summary>What an entry reads about its approval, as RegisterAI 0.4.0 reports it.</summary>
    private string? ApprovalReading(string client, string state) =>
        ReportsApproval.Contains(client) && state is "ours" or "ours-stale"
            ? Approvals.GetValueOrDefault(client) ?? ApprovalWords.None
            : null;

    /// <summary>The advice RegisterAI 0.4.0 gives when a setting it wrote does not read back.</summary>
    private static JsonObject SettingsNotSet() => new()
    {
        ["code"] = "codex-settings-not-set",
        ["text"] = "A Codex setting that was asked for does not read back as written. The entry itself is registered.",
        ["command"] = null,
    };

    private static string Classify(string client, string entry, string? command, List<string> roots)
    {
        var resolved = Resolve(entry, client);
        var namesCommand = command is not null && string.Equals(entry, command, StringComparison.OrdinalIgnoreCase);
        var underRoot = resolved is not null && roots.Any(root =>
            resolved.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

        if (!namesCommand && !underRoot)
        {
            return "foreign";
        }

        return resolved is null || !File.Exists(resolved) || (command is not null && !namesCommand) ? "ours-stale" : "ours";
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
