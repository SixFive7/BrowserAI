// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Interop;

namespace BrowserAI.Tests.Harness;

/// <summary>What one run of a script gave.</summary>
internal sealed record ScriptRun(int ExitCode, string StandardOutput, string StandardError)
{
    /// <summary>All of it as one text, for the message of a failed assertion.</summary>
    public string Said =>
        $"exit code {ExitCode}{Environment.NewLine}--- output ---{Environment.NewLine}{StandardOutput}{Environment.NewLine}--- error ---{Environment.NewLine}{StandardError}";
}

/// <summary>
/// One PowerShell that runs many scripts, so that a test of a script does not pay for a start of
/// <c>pwsh</c>. <see cref="RunAsync"/> uses the one that all tests of a run share.
/// </summary>
/// <remarks>
/// <para>
/// A script gets a PowerShell session of its own and answers as it does under <c>pwsh -File</c>:
/// the exit code, what it wrote, and its errors. <c>ScriptShell.ps1</c> is the other end.
/// </para>
/// <para>
/// The scripts share a process and its environment. A script that changes an environment
/// variable, hands out its process id, or has to run beside a child of its own is started
/// through <see cref="ChildRunner"/> or <see cref="JobObjectScope"/>.
/// </para>
/// <para>
/// When the PowerShell ends early, every run that waits for it and every later one fails with a
/// message that says so. It is not started again: the script that ended it is one of those that
/// were running, and a second start would hide that.
/// </para>
/// </remarks>
internal sealed class ScriptShell : IAsyncDisposable
{
    private static readonly Lazy<Task<ScriptShell>> Shared = new(static () => StartAsync(isShared: true, otherEnd: null, TestDefaults.ProcessHang));

    private readonly string _pipeName;
    private readonly NamedPipeServerStream _pipe;
    private readonly JobObjectScope _job;
    private readonly TimeSpan _patience;
    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly ConcurrentDictionary<int, Awaited> _waiting = [];

    private Task _reading = Task.CompletedTask;
    private LaunchedProcess? _process;
    private volatile string? _ended;
    private int _lastId;

    private ScriptShell(bool isShared, string pipeName, TimeSpan patience)
    {
        _job = new JobObjectScope(isShared);
        _pipeName = pipeName;
        _patience = patience;
        _pipe = new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    }

    /// <summary>Runs a script in the PowerShell that all tests share, in the repository's root.</summary>
    /// <param name="script">The script's full path.</param>
    /// <param name="arguments">
    /// As <c>pwsh -File</c> takes them: each parameter's name with its dash, and after it the
    /// value, or nothing for a switch.
    /// </param>
    public static async Task<ScriptRun> RunAsync(string script, params string[] arguments) =>
        await (await Shared.Value).AnswerAsync(script, arguments);

    /// <summary>Ends the PowerShell that all tests share, when one was started.</summary>
    public static async Task EndTheSharedOneAsync()
    {
        if (Shared.IsValueCreated && Shared.Value.IsCompletedSuccessfully)
        {
            await (await Shared.Value).DisposeAsync();
        }
    }

    /// <summary>The script at the other end of the pipe.</summary>
    private static string TheOtherEnd { get; } = Path.Combine(RepositoryLayout.Root.FullName, "tests", "BrowserAI.Tests", "Harness", "ScriptShell.ps1");

    /// <summary>Starts one apart from the shared one. That is a PowerShell of the test's own, which its mark has to allow.</summary>
    /// <param name="otherEnd">Another script for the other end of the pipe.</param>
    /// <param name="patience">How long each run is waited for, when it is not as long as every other program of the suite.</param>
    public static Task<ScriptShell> StartAsync(string? otherEnd = null, TimeSpan? patience = null) =>
        StartAsync(isShared: false, otherEnd, patience ?? TestDefaults.ProcessHang);

    private static async Task<ScriptShell> StartAsync(bool isShared, string? otherEnd, TimeSpan patience)
    {
        var shell = new ScriptShell(isShared, $"BrowserAI.suite-scripts-{Environment.ProcessId}-{Guid.NewGuid():N}", patience);

        try
        {
            await shell.ConnectAsync(otherEnd ?? TheOtherEnd);

            return shell;
        }
        catch
        {
            await shell.DisposeAsync();
            throw;
        }
    }

    /// <summary>Runs one script and returns what it gave.</summary>
    /// <param name="script">The script's full path.</param>
    /// <param name="arguments">See <see cref="RunAsync"/>.</param>
    /// <exception cref="InvalidOperationException">
    /// The PowerShell ended before it answered, or could not run the script at all.
    /// </exception>
    /// <exception cref="TimeoutException">
    /// There was no answer in time, and the message says whether the script had begun. The turn to write, the write
    /// and the wait for a free place share one patience: a PowerShell that has stopped reading holds up the first two
    /// for good. The script has one of its own, because others can hold the places for long.
    /// </exception>
    public async Task<ScriptRun> AnswerAsync(string script, params string[] arguments)
    {
        var id = Interlocked.Increment(ref _lastId);
        var waiting = new Awaited();

        var request = new JsonObject
        {
            ["id"] = id,
            ["script"] = script,
            ["folder"] = RepositoryLayout.Root.FullName,
            ["parameters"] = ByName(arguments),
        };

        // Listed before the end is looked at. So an end that comes now is seen here, or finds this
        // run on the list.
        _waiting[id] = waiting;

        JsonObject? answer;

        using var patience = new CancellationTokenSource(_patience);

        try
        {
            await SendAsync(request, patience.Token);

            if (_ended is not null)
            {
                waiting.Give(null);
            }

            await waiting.Begun.Task.WaitAsync(patience.Token);
            answer = await waiting.Answer.Task.WaitAsync(_patience);
        }
        catch (Exception slow) when (slow is OperationCanceledException or TimeoutException)
        {
            throw new TimeoutException(
                $"The PowerShell that the script tests share gave no answer for '{script}' within {_patience}, "
                + (waiting.Begun.Task.IsCompleted
                    ? "counted from when the script began."
                    : "and the script had not begun: the others had its four places, or it does not read."),
                slow);
        }
        finally
        {
            _ = _waiting.TryRemove(id, out _);
        }

        if (answer is null)
        {
            throw new InvalidOperationException($"The PowerShell that the script tests share ended early, so there is no answer for '{script}'. {_ended}");
        }

        return (int?)answer["exit"] is { } exit
            ? new ScriptRun(exit, (string?)answer["output"] ?? string.Empty, (string?)answer["error"] ?? string.Empty)
            : throw new InvalidOperationException($"'{script}' did not run. {(string?)answer["error"]}");
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        // The end of the pipe ends the PowerShell, and its end ends the reading.
        await _pipe.DisposeAsync();

        try
        {
            await _reading.WaitAsync(TestDefaults.ProcessHang);
        }
        finally
        {
            _job.Dispose();
            _writing.Dispose();
        }
    }

    private async Task ConnectAsync(string otherEnd)
    {
        var process = _process = await _job.LaunchWithAsync(
            ChildRunner.Resolve("pwsh"),
            RepositoryLayout.Root.FullName,
            ChildRunner.EnvironmentWith(null),
            "-NoProfile",
            "-NonInteractive",
            "-File",
            otherEnd,
            "-Pipe",
            _pipeName);

        // A program that a script starts inherits this input. It has to find its end there, and not wait.
        await process.StandardInput.DisposeAsync();

        using var givenUp = new CancellationTokenSource();
        var connected = _pipe.WaitForConnectionAsync(givenUp.Token);

        if (await Task.WhenAny(connected, process.WaitForExitAsync(TestDefaults.ProcessHang)) != connected)
        {
            await givenUp.CancelAsync();
            throw new InvalidOperationException($"The PowerShell for the script tests never connected. {await EndOfAsync()}");
        }

        await connected;
        _reading = ReadAnswersAsync();
    }

    private async Task SendAsync(JsonObject request, CancellationToken patience)
    {
        await _writing.WaitAsync(patience);

        try
        {
            await _pipe.WriteAsync(Encoding.UTF8.GetBytes(request.ToJsonString() + "\n"), patience);
        }
        catch (OperationCanceledException)
        {
            // A part of the line may have gone, and the next one would be read behind it. So nothing is
            // sent any more, and the end of the pipe ends the PowerShell.
            await _pipe.DisposeAsync();
            throw;
        }
        catch (Exception gone) when (gone is IOException or ObjectDisposedException)
        {
            // The PowerShell has ended. The reader sees that too, and says so to every run that waits.
        }
        finally
        {
            _ = _writing.Release();
        }
    }

    /// <summary>Hands every answer to the run that waits for it, until the pipe ends.</summary>
    private async Task ReadAnswersAsync()
    {
        try
        {
            using var answers = new StreamReader(_pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);

            while (await answers.ReadLineAsync() is { } line)
            {
                var answer = JsonNode.Parse(line)!.AsObject();

                if (answer["begins"] is not null)
                {
                    if (_waiting.TryGetValue((int)answer["id"]!, out var begun))
                    {
                        _ = begun.Begun.TrySetResult();
                    }

                    continue;
                }

                if (_waiting.TryRemove((int)answer["id"]!, out var waiting))
                {
                    waiting.Give(answer);
                }
            }
        }
        catch (Exception broken) when (broken is IOException or ObjectDisposedException or OperationCanceledException or JsonException or InvalidOperationException)
        {
            // Whatever stops the reading is the end, and is said below.
        }

        // Also after a line that is no answer: then this is what ends the PowerShell.
        await _pipe.DisposeAsync();
        _ended = await EndOfAsync();

        foreach (var id in _waiting.Keys)
        {
            if (_waiting.TryRemove(id, out var waiting))
            {
                waiting.Give(null);
            }
        }
    }

    /// <summary>How the PowerShell ended, and what it wrote to its own streams.</summary>
    private async Task<string> EndOfAsync()
    {
        var process = _process!;
        var code = await process.WaitForExitAsync(TestDefaults.ProcessHang) ? process.TryReadExitCode() : null;
        var ending = code is { } value ? $"It ended with exit code {value}" : "It still runs";

        return $"{ending} and wrote: {await _job.SaidByAsync(process.Id)}";
    }

    /// <summary>Pairs each parameter's name with its value, as <c>pwsh -File</c> does.</summary>
    private static JsonObject ByName(string[] arguments)
    {
        var named = new JsonObject();

        for (var index = 0; index < arguments.Length; index++)
        {
            if (arguments[index] is not ['-', _, ..] name)
            {
                throw new ArgumentException($"'{arguments[index]}' stands where the name of a parameter belongs, such as -Path.", nameof(arguments));
            }

            var hasValue = index + 1 < arguments.Length && arguments[index + 1] is not ['-', ..];

            named[name[1..]] = hasValue ? JsonValue.Create(arguments[++index]) : JsonValue.Create(true);
        }

        return named;
    }

    /// <summary>A run that somebody waits for.</summary>
    private sealed class Awaited
    {
        /// <summary>Done when the script has a place and begins, or when there is an answer.</summary>
        public TaskCompletionSource Begun { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>The answer, or <see langword="null"/> when the PowerShell ended before it gave one.</summary>
        public TaskCompletionSource<JsonObject?> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Give(JsonObject? answer)
        {
            _ = Answer.TrySetResult(answer);
            _ = Begun.TrySetResult();
        }
    }
}

/// <summary>Ends the shared PowerShell with the session, whatever ran in it.</summary>
internal static class ScriptShellEnd
{
    /// <summary>A session hook, so no filter can deselect it.</summary>
    [After(TestSession)]
    public static async Task EndTheSharedPowerShellAsync() => await ScriptShell.EndTheSharedOneAsync();
}
