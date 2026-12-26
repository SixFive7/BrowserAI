// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Registration;
using Microsoft.Extensions.Logging;

namespace BrowserAI.TestProbe;

/// <summary>
/// A background's side of a registration pass, in a process of its own: the product's
/// <see cref="SettingsFollower"/> over <see cref="SharedRegisterAi"/>, running one pass and
/// writing what it logged and what it concluded where the arm reads them.
/// </summary>
/// <remarks>
/// <b>Added 2026-12-25 for the lock between a hook's pass and a background's</b>
/// (<see cref="RegistrationPassLock"/>), which is only true between two processes: the arm runs
/// the hook in the test host and this is the other one.
/// </remarks>
internal static class RegistrationProbe
{
    /// <summary>The pass a start of the background asks for.</summary>
    public const string Start = "start";

    /// <summary>A person switching Codex off on the page.</summary>
    public const string CodexOff = "codex-off";

    /// <summary>Who this process is to <see cref="SharedRegisterAi"/>.</summary>
    public const string Who = "background";

    /// <summary>Where the pass logs, inside the folder the two processes share.</summary>
    /// <param name="shared">The shared folder.</param>
    /// <returns>The path.</returns>
    public static string LogIn(string shared) => Path.Combine(shared, "background.log");

    /// <summary>What the pass concluded, written once it has ended.</summary>
    /// <param name="shared">The shared folder.</param>
    /// <returns>The path.</returns>
    public static string OutcomeIn(string shared) => Path.Combine(shared, "background.outcome");

    /// <summary>Runs one pass and writes what it concluded.</summary>
    /// <param name="imagePath">The scratch install's executable, which the pass registers.</param>
    /// <param name="dataRoot">The scratch data root.</param>
    /// <param name="shared">The folder <see cref="SharedRegisterAi"/> keeps the entries in.</param>
    /// <param name="what"><see cref="Start"/> or <see cref="CodexOff"/>.</param>
    /// <returns>Zero once the pass has ended.</returns>
    public static async Task<int> FollowAsync(string imagePath, string dataRoot, string shared, string what)
    {
        var logger = new FileLogger(LogIn(shared));

        await using var follower = new SettingsFollower(imagePath, new SharedRegisterAi(shared, Who), dataRoot, "BrowserAI.app.scratch", "9.9.9", logger, new TimersAtOnce());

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
    /// The system's clock with every timer due at once: no Velopack ends this process, so
    /// nothing is gained by <see cref="ProcessBounds.AfterAnotherPass"/>, which an arm of its
    /// own holds.
    /// </summary>
    private sealed class TimersAtOnce : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, TimeSpan.Zero, period);
    }

    /// <summary>One line per record, each on disk soon after it is logged, so that an arm can wait for one.</summary>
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
/// A RegisterAI whose entries are files in a folder, so that two processes change the same
/// ones, and whose changing runs can be held until the arm lets them go. It knows two apps.
/// </summary>
/// <remarks>
/// <para>
/// <b>A run that changes an entry does so at its end</b>, as RegisterAI's does once the client's
/// own command has run, so what a second process reads meanwhile is the state before it.
/// </para>
/// <para>
/// <b>Every run says it is there and looks for another</b>, in that order, so that of two runs
/// at once at least one sees the other and writes it down (<see cref="Overlap"/>).
/// </para>
/// </remarks>
/// <param name="shared">The folder.</param>
/// <param name="who">Which process this is, for the files that name it.</param>
internal sealed class SharedRegisterAi(string shared, string who) : IRegisterAi
{
    /// <summary>Claude Code's id.</summary>
    public const string ClaudeCode = "claude-code";

    /// <summary>Codex's id.</summary>
    public const string Codex = "codex";

    /// <summary>The version its documents say.</summary>
    private const string Version = "9.9.9-shared-stand-in";

    /// <summary>The apps it knows, by id and name.</summary>
    private static readonly (string Id, string Name)[] Knows = [(ClaudeCode, "Claude Code"), (Codex, "Codex")];

    /// <summary>The longest a held run waits: a backstop, never a bound a test waits on.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(30);

    /// <summary>How often a held run looks whether it may go on. It can make a run slower and never redder.</summary>
    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(20);

    /// <inheritdoc/>
    public string Executable => @"C:\fake\current\payload\registerai\RegisterAI.exe";

    /// <summary>While this file is there, a run of <paramref name="who"/> that changes an entry waits.</summary>
    /// <param name="shared">The folder.</param>
    /// <param name="who">The process.</param>
    /// <returns>The path.</returns>
    public static string HoldOf(string shared, string who) => Path.Combine(shared, $"hold-{who}");

    /// <summary>Written once a run of <paramref name="who"/> that changes an entry has begun.</summary>
    /// <param name="shared">The folder.</param>
    /// <param name="who">The process.</param>
    /// <returns>The path.</returns>
    public static string BegunBy(string shared, string who) => Path.Combine(shared, $"begun-{who}");

    /// <summary>Written when two runs were under way at once.</summary>
    /// <param name="shared">The folder.</param>
    /// <returns>The path.</returns>
    public static string Overlap(string shared) => Path.Combine(shared, "overlap");

    /// <summary>The command a client's entry names, or <see langword="null"/> when it has none.</summary>
    /// <param name="shared">The folder.</param>
    /// <param name="client">RegisterAI's id for the client.</param>
    /// <returns>The command.</returns>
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
