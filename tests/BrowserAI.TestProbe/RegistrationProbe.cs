// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Registration;
using Microsoft.Extensions.Logging;

namespace BrowserAI.TestProbe;

/// <summary>
/// A background's registration pass in a process of its own: the product's <see cref="SettingsFollower"/>
/// over <see cref="SharedRegisterAi"/>, writing what it logged and what it concluded where a test reads them.
/// </summary>
/// <remarks>
/// <see cref="RegistrationPassLock"/> only holds between two processes. The test runs the hook's pass in the
/// test host, and this is the other one.
/// </remarks>
internal static class RegistrationProbe
{
    /// <summary>The pass a start of the background asks for.</summary>
    public const string Start = "start";

    /// <summary>A person switching Codex off on the page.</summary>
    public const string CodexOff = "codex-off";

    /// <summary>Who this process is to <see cref="SharedRegisterAi"/>.</summary>
    public const string Who = "background";

    /// <summary>How long the pass waits for a hook: longer than any hook that the tests hold up.</summary>
    private static readonly TimeSpan Patient = TimeSpan.FromMinutes(10);

    /// <summary>Where the pass logs, inside the folder the two processes share.</summary>
    public static string LogIn(string shared) => Path.Combine(shared, "background.log");

    /// <summary>What the pass concluded, written once it has ended.</summary>
    public static string OutcomeIn(string shared) => Path.Combine(shared, "background.outcome");

    /// <summary>Runs one pass, <see cref="Start"/> or <see cref="CodexOff"/>, and writes what it concluded.</summary>
    public static async Task<int> FollowAsync(string imagePath, string dataRoot, string shared, string what)
    {
        var logger = new FileLogger(LogIn(shared));

        await using var follower = new SettingsFollower(imagePath, new SharedRegisterAi(shared, Who), dataRoot, "BrowserAI.app.scratch", "9.9.9", logger, new TimersAtOnce(), passWait: Patient);

        var outcome = what is CodexOff
            ? await follower.ChangeAsync(settings => settings.With(SharedRegisterAi.Codex, on: false))
            : await follower.FollowAfterStartingAsync();

        await logger.WrittenAsync();

        var temporary = OutcomeIn(shared) + ".writing";
        await File.WriteAllTextAsync(temporary, outcome.NotFollowed ?? string.Join('\n', outcome.Clients.Select(client => $"{client.Key}={client.Report.Status}")));
        File.Move(temporary, OutcomeIn(shared), overwrite: true);

        return 0;
    }

    /// <summary>
    /// The system's clock with every timer due at once: no Velopack ends this process, so waiting
    /// <see cref="ProcessBounds.AfterAnotherPass"/> gains nothing.
    /// </summary>
    private sealed class TimersAtOnce : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, TimeSpan.Zero, period);
    }

    /// <summary>One line per record, on disk soon after it is logged, so that a test can wait for one.</summary>
    private sealed class FileLogger(string path) : ILogger
    {
        private readonly Lock _lock = new();
        private Task _writing = Task.CompletedTask;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel is not LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var line = $"{logLevel} {eventId.Id} {formatter(state, exception)}\n";

            lock (_lock)
            {
                _writing = AppendAfterAsync(_writing, line);
            }
        }

        /// <summary>Waits for every line logged so far to be on disk.</summary>
        public Task WrittenAsync()
        {
            lock (_lock)
            {
                return _writing;
            }
        }

        private async Task AppendAfterAsync(Task before, string line)
        {
            await before.ConfigureAwait(false);
            await File.AppendAllTextAsync(path, line).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// A RegisterAI for two apps whose entries are files in a folder, so that two processes change the same ones,
/// and whose changing runs can be held until the test lets them go.
/// </summary>
/// <remarks>
/// A run changes an entry at its end, as RegisterAI does once the client's own command has run, so another
/// process reads the old state meanwhile. Every run first says that it is there and then looks for another, so
/// of two runs at once at least one sees the other and writes <see cref="Overlap"/>.
/// </remarks>
internal sealed class SharedRegisterAi(string shared, string who) : IRegisterAi
{
    public const string ClaudeCode = "claude-code";

    public const string Codex = "codex";

    private const string Version = "9.9.9-shared-stand-in";

    private static readonly (string Id, string Name)[] Knows = [(ClaudeCode, "Claude Code"), (Codex, "Codex")];

    /// <summary>The longest a held run waits. No test waits for this.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(30);

    /// <summary>How often a held run looks whether it may go on.</summary>
    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(20);

    /// <inheritdoc/>
    public string Executable => @"C:\fake\current\payload\registerai\RegisterAI.exe";

    /// <summary>While this file is there, a run of <paramref name="who"/> that changes an entry waits.</summary>
    public static string HoldOf(string shared, string who) => Path.Combine(shared, $"hold-{who}");

    /// <summary>Written once a run of <paramref name="who"/> that changes an entry has begun.</summary>
    public static string BegunBy(string shared, string who) => Path.Combine(shared, $"begun-{who}");

    /// <summary>Written when two runs were under way at once.</summary>
    public static string Overlap(string shared) => Path.Combine(shared, "overlap");

    /// <summary>The command a client's entry names, or <see langword="null"/> when it has none.</summary>
    public static async Task<string?> EntryAsync(string shared, string client) =>
        File.Exists(EntryOf(shared, client)) ? await File.ReadAllTextAsync(EntryOf(shared, client)) : null;

    /// <inheritdoc/>
    public async Task<ToolRun> RunAsync(IReadOnlyList<string> arguments, TimeSpan budget)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        var inside = Path.Combine(shared, $"inside-{who}");

        await File.WriteAllTextAsync(inside, arguments[0]);

        try
        {
            if (Directory.EnumerateFiles(shared, "inside-*").Any(other => !string.Equals(other, inside, StringComparison.OrdinalIgnoreCase)))
            {
                await File.WriteAllTextAsync(Overlap(shared), $"{who} ran {arguments[0]} beside another run");
            }

            if (arguments[0] is not ("status" or "describe"))
            {
                await File.WriteAllTextAsync(BegunBy(shared, who), arguments[0]);
                await WhileHeldAsync();
            }

            return await AnsweredAsync(arguments);
        }
        finally
        {
            File.Delete(inside);
        }
    }

    private static string EntryOf(string shared, string client) => Path.Combine(shared, $"entry-{client}");

    private async Task WhileHeldAsync()
    {
        var began = Stopwatch.GetTimestamp();

        while (File.Exists(HoldOf(shared, who)))
        {
            if (Stopwatch.GetElapsedTime(began) > Patience)
            {
                throw new TimeoutException($"{HoldOf(shared, who)} was never taken away.");
            }

            await Task.Delay(Look);
        }
    }

    private async Task<ToolRun> AnsweredAsync(IReadOnlyList<string> arguments)
    {
        var verb = arguments[0];
        var separator = arguments.ToList().IndexOf("--");
        var command = separator >= 0 ? arguments[separator + 1] : null;
        var asked = arguments.Where((_, index) => index > 0 && arguments[index - 1] is "--harness").ToList();
        var leftOut = arguments.Where((_, index) => index > 0 && arguments[index - 1] is "--except-harness").ToList();
        var results = new JsonArray();

        if (verb is "describe")
        {
            return new ToolRun(0, new JsonObject
            {
                ["tool"] = "registerai",
                ["version"] = Version,
                ["schema"] = ToolDocuments.Schema,
                ["verb"] = verb,
                ["harnesses"] = new JsonArray([.. Knows.Select(static app => (JsonNode)new JsonObject { ["id"] = app.Id, ["name"] = app.Name })]),
            }.ToJsonString(), string.Empty, TimedOut: false, null);
        }

        foreach (var (client, name) in Knows.Where(app => asked.Count is 0 || asked.Contains(app.Id)))
        {
            var before = await EntryAsync(shared, client);

            if (verb is "status")
            {
                var status = Described(before);

                status["harness"] = client;
                status["harnessName"] = name;
                status["harnessPath"] = $@"C:\fake\clients\{client}.exe";
                status["config"] = $@"C:\fake\profile\{client}";
                status["advice"] = new JsonArray();
                status["error"] = null;
                results.Add(status);
                continue;
            }

            if (leftOut.Contains(client))
            {
                // Read, and not written.
            }
            else if (verb is "register")
            {
                await File.WriteAllTextAsync(EntryOf(shared, client), command, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            else
            {
                File.Delete(EntryOf(shared, client));
            }

            results.Add(new JsonObject
            {
                ["harness"] = client,
                ["harnessName"] = name,
                ["harnessPath"] = $@"C:\fake\clients\{client}.exe",
                ["config"] = $@"C:\fake\profile\{client}",
                ["before"] = Described(before),
                ["action"] = leftOut.Contains(client) ? "excepted" : (verb, before) switch { ("register", null) => "added", ("register", _) => "none", (_, null) => "none", _ => "removed" },
                ["after"] = Described(await EntryAsync(shared, client)),
                ["ran"] = new JsonArray(),
                ["said"] = null,
                ["advice"] = new JsonArray(),
                ["manual"] = null,
                ["error"] = null,
            });
        }

        var document = new JsonObject
        {
            ["tool"] = "registerai",
            ["version"] = Version,
            ["schema"] = ToolDocuments.Schema,
            ["verb"] = verb,
            ["dryRun"] = false,
            ["exitCode"] = 0,
            ["error"] = null,
            ["server"] = null,
            ["results"] = results,
        };

        return new ToolRun(0, document.ToJsonString(), string.Empty, TimedOut: false, null);
    }

    /// <summary>An entry as a document names it: only this install's own are ever here.</summary>
    private static JsonObject Described(string? command) => new()
    {
        ["state"] = command is null ? "absent" : "ours",
        ["command"] = command,
        ["args"] = new JsonArray(),
        ["env"] = new JsonArray(),
        ["resolvesTo"] = command,
        ["enabled"] = command is null ? null : true,
        ["toolApproval"] = null,
        ["settings"] = null,
    };
}
