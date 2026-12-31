// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Proxy;
using BrowserAI.Sessions;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.TestProbe;

/// <summary>
/// Stands in for an MCP client that started BrowserAI's relay through a wrapper, so that killing the
/// client does not close the relay's stdin.
/// </summary>
/// <remarks>
/// <para>
/// This is the only shape that tests the client-liveness watcher. The process that starts BrowserAI
/// normally holds the write end of its stdin pipe, so killing it ends stdin, and that alone explains the
/// teardown. A pipe signals its end when its last write handle closes, so this probe duplicates that
/// handle into the test process: once the probe is dead the pipe is still open, and only the handle
/// BrowserAI holds on this process can end it.
/// </para>
/// <para>
/// The job handle is duplicated too. The job is <c>KILL_ON_JOB_CLOSE</c>, and if this probe held its only
/// handle, killing the probe would kill BrowserAI through the kernel and prove nothing. The duplicate also
/// lets the test end everything when an assertion throws. The job holds the relay alone: the session's
/// processes live in the jobs of the background, which the test starts.
/// </para>
/// </remarks>
internal static partial class ClientProbe
{
    private const uint DuplicateSameAccess = 0x00000002;

    /// <summary>
    /// Starts BrowserAI against the test's background, opens a session, navigates, writes the report with the
    /// duplicated handles, and waits to be killed.
    /// </summary>
    public static async Task<int> StartAsync(string browserAi, string workingDirectory, int testProcessId, string reportPath, string backgroundPipe)
    {
        // CA2000 is off here and for the two stream wrappers below. Nothing is disposed, on purpose: this
        // process is killed from outside, and unwinding would close the handles the test needs to survive it.
        // The duplicated job handle ends everything afterwards.
#pragma warning disable CA2000
        var job = JobObject.CreateKillOnClose();
#pragma warning restore CA2000

        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string name && entry.Value is string value)
            {
                environment[name] = value;
            }
        }

        // The pipe leads the relay to the background the test started, and not to this PC's own.
        var process = await JobLauncher.Start(
            job,
            browserAi,
            [global::BrowserAI.Program.McpArgument, global::BrowserAI.Background.BackgroundPipe.PipeArgument, backgroundPipe],
            workingDirectory,
            environment);

        // Drained, or BrowserAI blocks on a full pipe once it has written enough diagnostics.
        _ = Task.Run(() => DrainAsync(process.StandardError));

#pragma warning disable CA2000 // Killed and not unwound: closing these would close BrowserAI's stdin.
        var writer = new StreamWriter(process.StandardInput, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
        var reader = new StreamReader(process.StandardOutput, new UTF8Encoding(false));
#pragma warning restore CA2000

        var session = Path.Combine(workingDirectory, "watcher-session");

        _ = await ExchangeAsync(writer, reader, 1, "initialize", new JsonObject
        {
            ["protocolVersion"] = "2025-11-25",
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "client-liveness probe", ["version"] = "1" },
        });

        await writer.WriteLineAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }.ToJsonString());

        // Every real client asks for the tool list. BrowserAI refuses the first `tools/call` of a connection
        // that never listed, so without this line the `browserai_init` below is refused and no session opens.
        _ = await ExchangeAsync(writer, reader, 2, "tools/list", new JsonObject());

        var opened = await CallAsync(writer, reader, 3, new JsonObject
        {
            ["name"] = "browserai_init",
            ["arguments"] = new JsonObject
            {
                ["directory"] = session,
                ["purpose"] = "the session a killed client's relay leaves to the background",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            },
        });

        var navigate = await CallAsync(writer, reader, 4, new JsonObject
        {
            ["name"] = "browser_navigate",
            ["arguments"] = new JsonObject
            {
                ["url"] = "data:text/html,<h1>ok</h1>",
                ["session"] = session,
                ["why"] = "the suite exercising this call",
            },
        });

        var navigated = navigate["result"] is not null && (bool?)navigate["result"]!["isError"] is not true;

        // Read while the browser is up.
        var members = job.ProcessIds();

        var report = new JsonObject
        {
            ["browserAiPid"] = process.Id,

            // BrowserAI's parent, so the pid its client-liveness watcher must have opened.
            ["wrapperPid"] = Environment.ProcessId,
            ["navigated"] = navigated,

            // For the test's failure: a navigate that was refused says little without the init before it.
            ["opened"] = opened.DeepClone(),
            ["navigate"] = navigate.DeepClone(),
            ["session"] = session,
            ["why"] = "the suite exercising this call",
            ["jobPids"] = new JsonArray([.. members.Select(pid => (JsonNode)pid)]),

            // Valid in the test's handle table, not in this one.
            ["standardInputHandle"] = Duplicate(StandardInputHandleOf(process), testProcessId),
            ["jobHandle"] = Duplicate(job.Handle.DangerousGetHandle(), testProcessId),
        };

        await WriteAsync(reportPath, report);

        // Nothing is shut down cleanly: the kill from outside is what the test observes.
        await Task.Delay(Timeout.Infinite);
        return 0;
    }

    /// <summary>Writes the report so that it appears complete or not at all.</summary>
    /// <remarks>
    /// The host waits for the file's name and reads it at once, so a report written in place is refused as in
    /// use, or read half-written. The rename is retried because something outside this repository can hold a
    /// file for a moment after it was closed, and the rename then fails with <c>ACCESS_DENIED</c>.
    /// </remarks>
    private static async Task WriteAsync(string path, JsonObject report)
    {
        var temp = $"{path}.writing";

        await File.WriteAllTextAsync(temp, report.ToJsonString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var waited = System.Diagnostics.Stopwatch.StartNew();

        while (true)
        {
            try
            {
                File.Move(temp, path, overwrite: true);
                return;
            }
            catch (Exception failure) when (failure is UnauthorizedAccessException or IOException)
            {
                if (waited.Elapsed > PublishPatience)
                {
                    throw new InvalidOperationException(
                        $"'{path}' could not be replaced by a rename within {PublishPatience}. Something outside this repository is holding it.",
                        failure);
                }

                await Task.Delay(10);
            }
        }
    }

    /// <summary>
    /// How long the rename above may be refused before it is a failure. A virus scanner can hold the file longer than a
    /// person expects, and this ends before the test stops waiting for the report.
    /// </summary>
    private static readonly TimeSpan PublishPatience = TimeSpan.FromMinutes(5);

    private static nint StandardInputHandleOf(LaunchedProcess process) =>
        process.StandardInput is FileStream file
            ? file.SafeFileHandle.DangerousGetHandle()
            : throw new InvalidOperationException(
                $"The launched process's stdin is a {process.StandardInput.GetType().Name} rather than a FileStream, so its handle cannot be duplicated into the test.");

    /// <summary>Duplicates one handle into another process, and answers its value there.</summary>
    private static long Duplicate(nint handle, int intoProcessId)
    {
        const uint ProcessDupHandle = 0x00000040;

        using var target = OpenProcess(ProcessDupHandle, bInheritHandle: false, (uint)intoProcessId);

        if (target.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), $"Could not open process {intoProcessId} to duplicate a handle into it.");
        }

        if (!DuplicateHandle(
                GetCurrentProcess(),
                handle,
                target.DangerousGetHandle(),
                out var duplicate,
                dwDesiredAccess: 0,
                bInheritHandle: false,
                DuplicateSameAccess))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), $"Could not duplicate a handle into process {intoProcessId}.");
        }

        return duplicate;
    }

    private static async Task DrainAsync(Stream stream)
    {
        var buffer = new byte[4096];

        try
        {
            while (await stream.ReadAsync(buffer) > 0)
            {
                // Discarded.
            }
        }
#pragma warning disable CA1031 // The pipe closing under a read in flight is how this loop normally ends.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>
    /// Calls a tool and returns its result. A call that takes longer than the relay lets a client wait is answered with
    /// <c>still_running</c>, and its result is fetched, as a real client does.
    /// </summary>
    private static async Task<JsonObject> CallAsync(StreamWriter writer, StreamReader reader, int id, JsonObject parameters)
    {
        var answer = await ExchangeAsync(writer, reader, id, "tools/call", parameters);

        // Ids of its own, a thousand for each call. The test ends this process when it has waited long enough.
        for (var again = 1; StillRunningUnder(answer) is { } call; again++)
        {
            answer = await ExchangeAsync(writer, reader, (id * 1000) + again, "tools/call", new JsonObject
            {
                ["name"] = SessionToolSurface.WaitForResult,
                ["arguments"] = new JsonObject { [SessionToolSurface.CallParameter] = call },
            });
        }

        return answer;
    }

    /// <summary>The value to fetch a call's result with, or <see langword="null"/> for an answer that is the result.</summary>
    private static string? StillRunningUnder(JsonObject answer) =>
        answer["result"]?["content"] is JsonArray { Count: 1 } content
        && (string?)content[0]?["text"] is { } text
        && text.StartsWith($$"""{"status":"{{StillRunningText.Status}}",""", StringComparison.Ordinal)
            ? (string?)JsonNode.Parse(text)?[SessionToolSurface.CallParameter]
            : null;

    /// <summary>Sends one request and reads until the answer with the same id.</summary>
    private static async Task<JsonObject> ExchangeAsync(StreamWriter writer, StreamReader reader, int id, string method, JsonNode parameters)
    {
        await writer.WriteLineAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters,
        }.ToJsonString());

        while (await reader.ReadLineAsync() is { } line)
        {
            if (line.Length is 0)
            {
                continue;
            }

            var envelope = JsonNode.Parse(line)?.AsObject();

            if (envelope is null || (int?)envelope["id"] != id)
            {
                continue;
            }

            return envelope;
        }

        throw new InvalidOperationException(
            $"BrowserAI closed its stdout before answering '{method}' (id {id.ToString(CultureInfo.InvariantCulture)}).");
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        uint dwProcessId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DuplicateHandle(
        nint hSourceProcessHandle,
        nint hSourceHandle,
        nint hTargetProcessHandle,
        out nint lpTargetHandle,
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        uint dwOptions);
}
