// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A process that a test starts for a real client, or for what drives or answers one. It runs in a
/// kill-on-close job of the test's own, inherits its three pipes and nothing else, and its streams
/// are kept in files beside its working directory.
/// </summary>
/// <remarks>
/// <c>Process.Start</c> would hand every inheritable handle of the test host to the client. A
/// process that the client leaves behind would then hold the test host's standard output open and
/// outlive the test. <see cref="JobLauncher.Start"/> puts the child in the job from its first
/// instruction and hands it its pipes only.
/// </remarks>
internal sealed class ClientRun : IDisposable
{
    /// <summary>
    /// The variables that say the suite runs underneath a real client. They are taken out before
    /// anything is added, because a client that reads them takes itself for a nested one and may
    /// exit without a turn.
    /// </summary>
    public static IReadOnlyList<string> ParentClientVariables { get; } =
    [
        "CLAUDECODE",
        "CLAUDE_CODE_ENTRYPOINT",
        "CLAUDE_CODE_SESSION_ID",
        "CLAUDE_CODE_CHILD_SESSION",
        "ANTHROPIC_BASE_URL",
        "ANTHROPIC_API_KEY",
        "ANTHROPIC_AUTH_TOKEN",

        // Which MCP revision each client opens with, where its user chose one. A test about what a
        // client does by itself must not inherit that choice.
        "MCP_PROTOCOL_NEGOTIATION",
        "CODEX_MCP_PROTOCOL_VERSION",
    ];

    /// <summary>How much of each stream's end <see cref="SaidAsync"/> quotes, in characters.</summary>
    private const int SaidTail = 1200;

    private readonly JobObject _job;
    private readonly LaunchedProcess _process;

    private ClientRun(JobObject job, LaunchedProcess process, string standardOutputFile, string standardErrorFile)
    {
        _job = job;
        _process = process;
        StandardOutputFile = standardOutputFile;
        StandardErrorFile = standardErrorFile;
    }

    public string StandardOutputFile { get; }

    public string StandardErrorFile { get; }

    public int Id => _process.Id;

    public bool HasExited => _process.HasExited;

    /// <summary>
    /// Every process in the job: the client and whatever it started, also in a nested job of its
    /// own.
    /// </summary>
    public IReadOnlyList<int> JobProcessIds() => _job.ProcessIds();

    /// <summary>
    /// Starts a process in a job of its own, with no console. Disposing the run ends the process
    /// and everything it started.
    /// </summary>
    /// <remarks>
    /// <paramref name="environment"/> is added to the inherited environment, and
    /// <paramref name="without"/> is taken out of it, beside <see cref="ParentClientVariables"/>.
    /// </remarks>
    public static async Task<ClientRun> StartAsync(
        string executable,
        string workingDirectory,
        IReadOnlyDictionary<string, string> environment,
        IReadOnlyList<string> arguments,
        IReadOnlyList<string>? without = null)
    {
        ArgumentNullException.ThrowIfNull(executable);
        ArgumentNullException.ThrowIfNull(workingDirectory);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(arguments);

        // The whole environment of the test host, without the variables that would make the client
        // a nested one.
        var block = PublishedSlice.InheritedEnvironment();

        foreach (var inherited in ParentClientVariables.Concat(without ?? []))
        {
            _ = block.Remove(inherited);
        }

        foreach (var (name, value) in environment)
        {
            block[name] = value;
        }

        HarnessVariables.RefuseUnlessEverythingIsMoved(executable, block, environment);

        var job = JobObject.CreateKillOnClose();

        try
        {
            var process = await JobLauncher.Start(job, executable, arguments, workingDirectory, block);

            // If this run is killed, the next run finds this process by the record.
            await SpawnRecord.AddAsync(process.Id);

            // The streams have to be drained, because a child whose pipe is full stops. Into files,
            // because the client's own complaint may be the only thing that explains a run that did
            // nothing.
            var stem = StemOf(workingDirectory, executable);
            var output = $"{stem}.stdout.txt";
            var error = $"{stem}.stderr.txt";

            _ = Drain(process.StandardOutput, output);
            _ = Drain(process.StandardError, error);
            await process.StandardInput.DisposeAsync();

            return new ClientRun(job, process, output, error);
        }
        catch
        {
            job.Dispose();
            throw;
        }
    }

    /// <summary>Where a run's two streams are kept, without their suffixes.</summary>
    public static string StemOf(string workingDirectory, string executable) =>
        Path.Combine(workingDirectory, Path.GetFileNameWithoutExtension(executable));

    /// <summary>
    /// The end of both streams as kept so far, standard error first, for a failure message.
    /// </summary>
    /// <remarks>
    /// It does not wait for more. The message is composed on every run, and a stream that a child
    /// of the client still holds open would hold up a run that passes.
    /// </remarks>
    public async Task<string> SaidAsync()
    {
        var parts = new List<string>();

        foreach (var (what, file) in new[] { ("stderr", StandardErrorFile), ("stdout", StandardOutputFile) })
        {
            parts.Add($"{what} ({file}): {await EndOfAsync(file)}");
        }

        return string.Join(Environment.NewLine, parts);
    }

    public Task<bool> WaitForExitAsync(TimeSpan timeout) => _process.WaitForExitAsync(timeout);

    /// <summary>
    /// Closes the job first, which ends the client and every process it started. Disposing the
    /// process object only closes handles.
    /// </summary>
    public void Dispose()
    {
        _job.Dispose();
        _process.Dispose();
    }

    /// <summary>The end of a kept stream, read while the drain may still be writing it.</summary>
    private static async Task<string> EndOfAsync(string file)
    {
        if (!File.Exists(file))
        {
            return "<no file>";
        }

        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
        using var reader = new StreamReader(stream);
        var text = await reader.ReadToEndAsync();

        return text.Length is 0 ? "<empty>" : text.Length > SaidTail ? text[^SaidTail..] : text;
    }

    /// <summary>Copies a stream into a file that can be read as it grows.</summary>
    private static async Task Drain(Stream stream, string path)
    {
        await using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0, FileOptions.Asynchronous);

        try
        {
            await stream.CopyToAsync(file);
        }
        catch (Exception failure) when (failure is IOException or ObjectDisposedException)
        {
            // The job's close ended the writer, or the disposal closed the stream under the read.
            // What was copied stays.
        }
    }
}
