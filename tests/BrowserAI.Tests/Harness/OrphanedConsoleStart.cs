// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using BrowserAI.Updates;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Starts the published binary as Velopack does after an install: the launcher is already gone, and
/// standard input is a console.
/// </summary>
/// <remarks>
/// <para>
/// Nothing shows on the screen. The launcher is the test probe, started with <c>CreateNoWindow</c>,
/// and it starts the product with <c>CREATE_NO_WINDOW</c>. The product then has a console without a
/// window, and <see cref="Interop.StandardInput.IsAPipe"/> says no to it.
/// </para>
/// <para>
/// No stream may be redirected. .NET then sets <c>STARTF_USESTDHANDLES</c> and fills in the other
/// handles from the test host, which has a console under PowerShell and a pipe under Git Bash, so
/// the result would depend on the shell. The product's records are read from its log file
/// (<see cref="ProcessLogRecords"/>).
/// </para>
/// <para>
/// A launcher that is gone can look two ways to the product, and <see cref="LauncherCorpse"/> picks
/// one. <c>VELOPACK_FIRSTRUN</c> is set or removed at every start, so that the test host's own
/// environment decides nothing.
/// </para>
/// </remarks>
internal sealed partial class OrphanedConsoleStart : IAsyncDisposable
{
    /// <summary>
    /// The line of a start that ends because of the installer's variable, which no build may write.
    /// </summary>
    public const string RetiredInstallerExitSentence = "started by the installer";

    private readonly string _executable;
    private readonly string _appRoot;

    /// <summary>
    /// The launcher, kept for <see cref="LauncherCorpse.Openable"/>: its handle keeps its pid open
    /// after it has exited.
    /// </summary>
    private Process? _launcher;

    /// <summary>
    /// Where the launcher reports the product's pid and main thread. It is outside the product's
    /// data root, which must hold nothing of the rig's.
    /// </summary>
    private ScratchDirectory? _launcherReport;

    /// <summary>The job of a launcher that hands on pipes, and of the product it starts.</summary>
    private BrowserAI.Interop.JobObject? _job;

    /// <summary>
    /// The launcher that hands on pipes. Its handle keeps its pid open, and its three pipes are the
    /// product's.
    /// </summary>
    private BrowserAI.Interop.LaunchedProcess? _handingOn;

    private OrphanedConsoleStart(string executable, string appRoot)
    {
        _executable = executable;
        _appRoot = appRoot;
    }

    /// <summary>The product's pid, once its first record has been read.</summary>
    public int ProcessId { get; private set; }

    public long CreatedFileTime { get; private set; }

    /// <summary>Whether the product got as far as its first record.</summary>
    public bool Started => ProcessId is not 0;

    /// <summary>
    /// Starts the published binary with a launcher that is gone and a console as standard input,
    /// and waits for its first record. It returns the rig also when the product wrote none.
    /// </summary>
    /// <param name="appRoot">
    /// The scratch data root. It has to be under the user's profile, or the product refuses it.
    /// </param>
    /// <param name="startedByTheInstaller">
    /// Whether <c>VELOPACK_FIRSTRUN</c> is set to <c>true</c>. Otherwise it is removed.
    /// </param>
    /// <param name="patience">A hang detector for the start. No test may assert on it.</param>
    /// <param name="corpse">
    /// How the launcher that is gone looks. The default is what an installer leaves.
    /// </param>
    public static Task<OrphanedConsoleStart> BeginAsync(
        string appRoot,
        bool startedByTheInstaller,
        TimeSpan patience,
        LauncherCorpse corpse = LauncherCorpse.Freed) =>
        BeginAsync(PublishedSlice.Executable, appRoot, startedByTheInstaller, patience, corpse);

    /// <summary>
    /// Does the same with another server binary, such as one that a real installer put in a scratch
    /// folder.
    /// </summary>
    /// <param name="executable">The server's absolute path.</param>
    /// <param name="appRoot">The scratch data root, under the user's profile.</param>
    /// <param name="startedByTheInstaller">
    /// Whether <c>VELOPACK_FIRSTRUN</c> is set to <c>true</c>. Otherwise it is removed.
    /// </param>
    /// <param name="patience">A hang detector for the start. No test may assert on it.</param>
    /// <param name="corpse">How the launcher that is gone looks.</param>
    public static async Task<OrphanedConsoleStart> BeginAsync(
        string executable,
        string appRoot,
        bool startedByTheInstaller,
        TimeSpan patience,
        LauncherCorpse corpse = LauncherCorpse.Freed)
    {
        ArgumentNullException.ThrowIfNull(executable);
        ArgumentNullException.ThrowIfNull(appRoot);

        var rig = new OrphanedConsoleStart(executable, appRoot);

        await rig.LaunchAsync(startedByTheInstaller, corpse);
        await rig.WaitUntilItSaysWhoItIsAsync(patience);

        return rig;
    }

    /// <summary>
    /// Starts the published binary with a launcher that is gone and pipes on its three standard
    /// handles, and waits for its first record. The rig holds the other ends of the pipes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// With <c>--mcp</c> and a console the product ends before it looks at its launcher, so only a
    /// start with pipes tests what it makes of one that is gone. The launcher runs in a job of the
    /// rig's and hands its own three pipes to the product, which is in the same job.
    /// </para>
    /// <para>
    /// The launcher's pid stays open here, because the rig holds the launcher's handle together
    /// with the pipes.
    /// </para>
    /// </remarks>
    /// <param name="appRoot">The scratch data root, under the user's profile.</param>
    /// <param name="patience">A hang detector for the start. No test may assert on it.</param>
    /// <param name="arguments">
    /// The product's arguments: <c>--mcp</c>, and whatever else the test needs.
    /// </param>
    public static async Task<OrphanedConsoleStart> BeginHandingOnPipesAsync(string appRoot, TimeSpan patience, IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(appRoot);
        ArgumentNullException.ThrowIfNull(arguments);

        var rig = new OrphanedConsoleStart(PublishedSlice.Executable, appRoot);

        try
        {
            await rig.LaunchHandingOnPipesAsync(arguments, patience);
            await rig.WaitUntilItSaysWhoItIsAsync(patience);
        }
        catch
        {
            await rig.DisposeAsync();
            throw;
        }

        return rig;
    }

    /// <summary>
    /// The write end of the product's standard input. Closing it ends the product's input. It
    /// throws when the rig was started with a console.
    /// </summary>
    public Stream StandardInput =>
        _handingOn?.StandardInput ?? throw new InvalidOperationException("This rig gave the product a console, so there is no pipe to write to.");

    /// <summary>
    /// The read end of the product's standard output. It throws when the rig was started with a
    /// console.
    /// </summary>
    public Stream StandardOutput =>
        _handingOn?.StandardOutput ?? throw new InvalidOperationException("This rig gave the product a console, so there is no pipe to read.");

    private async Task LaunchHandingOnPipesAsync(IReadOnlyList<string> arguments, TimeSpan patience)
    {
        var environment = PublishedSlice.InheritedEnvironment();

        _ = environment.Remove(VelopackStartup.FirstRunVariable);

        _launcherReport = await ScratchDirectory.CreateAsync("orphan-launcher");
        _job = BrowserAI.Interop.JobObject.CreateKillOnClose();

        var report = Path.Combine(_launcherReport.Path, "launched.txt");

        // Kept, because the process handle in it keeps the launcher's pid open after the exit, and
        // its pipes are the product's.
        _handingOn = await BrowserAI.Interop.JobLauncher.Start(
            _job,
            Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe"),
            ["launch-suspended-handing-on", _executable, report, .. arguments, BrowserAiPaths.DataRootArgument, _appRoot],
            _appRoot,
            environment);

        // The product writes its records there too, and a pipe that nobody reads stops its writer
        // once it is full.
        _ = DrainAsync(_handingOn.StandardError);

        if (!await _handingOn.WaitForExitAsync(patience))
        {
            throw new InvalidOperationException($"The launcher probe did not exit within {patience}.");
        }

        var exitCode = _handingOn.TryReadExitCode();
        var said = File.Exists(report) ? (await File.ReadAllTextAsync(report)).Trim() : "<no report>";
        var parts = said.Split(' ');

        if (exitCode is not 0
            || parts.Length is not 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var processId)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var threadId))
        {
            throw new InvalidOperationException(
                $"The launcher probe exited {exitCode?.ToString(CultureInfo.InvariantCulture) ?? "<unreadable>"} and reported '{said}' for '{_executable}'.");
        }

        // Only now that the launcher is gone.
        Resume(processId, threadId);
    }

    private static async Task DrainAsync(Stream stream)
    {
        try
        {
            await stream.CopyToAsync(Stream.Null).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or ObjectDisposedException)
        {
            // The disposal closed the stream during the read.
        }
    }

    /// <summary>
    /// Everything the product recorded in its log file, or an empty string when there is nothing.
    /// It is selected by pid and creation time, so that it is this process's and no other's.
    /// </summary>
    public async Task<string> RecordsAsync() =>
        Started
            ? await ProcessLogRecords.InAsync(Path.Combine(_appRoot, "logs"), ProcessId, CreatedFileTime)
            : string.Empty;

    /// <summary>Waits until the product exits by itself, and returns whether it did.</summary>
    public async Task<bool> WaitUntilItExitsAsync(TimeSpan patience) =>
        !Started || await ProcessIdentity.WaitUntilGoneAsync(ProcessId, CreatedFileTime, patience);

    /// <summary>
    /// Holds that the product found nobody to serve and then ended by itself, and not at the hand of this rig.
    /// </summary>
    public async Task HoldThatItEndsWithNobodyToServeAsync()
    {
        await Assert.That(Started).IsTrue();

        // The other outcomes are awaited as well, so that a wrong decision is a named failure at once, and not
        // a wait for a sentence that never arrives.
        const string Decision = "standard input is not a pipe, so there is no client to serve";

        await Assert.That(await WaitUntilItSaysOneOfAsync(TestDefaults.ProcessHang, Decision, RetiredInstallerExitSentence, "Watching the MCP client"))
            .IsEqualTo(Decision)
            .Because(await RecordsAsync());

        await Assert.That(await WaitUntilItExitsAsync(TestDefaults.ProcessHang)).IsTrue();
    }

    public bool IsAlive() => Started && ProcessIdentity.IsAlive(ProcessId, CreatedFileTime);

    /// <summary>
    /// Waits until the product's records hold a text, and returns whether they did in time.
    /// </summary>
    public async Task<bool> WaitUntilItSaysAsync(string sentence, TimeSpan patience)
    {
        var deadline = Stopwatch.StartNew();

        while (deadline.Elapsed < patience)
        {
            if ((await RecordsAsync()).Contains(sentence, StringComparison.Ordinal))
            {
                return true;
            }

            await Task.Delay(PollInterval);
        }

        return (await RecordsAsync()).Contains(sentence, StringComparison.Ordinal);
    }

    /// <summary>
    /// Waits until the product's records hold one of several texts, and returns that one, or
    /// <see langword="null"/> when the time ran out.
    /// </summary>
    /// <remarks>
    /// A test that waits only for the outcome it expects would wait for the whole hang detector
    /// when the product decides otherwise. With both outcomes given, it fails at once and says
    /// which one came.
    /// </remarks>
    public async Task<string?> WaitUntilItSaysOneOfAsync(TimeSpan patience, params string[] sentences)
    {
        ArgumentNullException.ThrowIfNull(sentences);

        var deadline = Stopwatch.StartNew();

        while (true)
        {
            var said = await RecordsAsync();
            var seen = sentences.FirstOrDefault(sentence => said.Contains(sentence, StringComparison.Ordinal));

            if (seen is not null || deadline.Elapsed >= patience)
            {
                return seen;
            }

            await Task.Delay(PollInterval);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// The product is ended by the pid and creation time from its own first record, and never by
    /// its image name. Without this, a product that does not exit by itself would outlive the run
    /// together with its node child.
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        try
        {
            await TerminateTheProductAsync();
        }
        finally
        {
            // After the product has gone. The handle keeps the launcher's pid from being given to
            // another process while the product still takes it for its client.
            _launcher?.Dispose();
            _launcher = null;

            // The pipes and the launcher's handle, and then the job, which ends whatever is still
            // in it.
            _handingOn?.Dispose();
            _handingOn = null;
            _job?.Dispose();
            _job = null;

            _launcherReport?.Dispose();
            _launcherReport = null;
        }
    }

    private async Task TerminateTheProductAsync()
    {
        if (!IsAlive())
        {
            return;
        }

        try
        {
            ProcessIdentity.Terminate(ProcessId, CreatedFileTime);
        }
        catch (Win32Exception failure)
        {
            // The product exits by itself when it has nobody to serve, so it can be on its way out
            // when TerminateProcess reaches it, and Windows then answers with an error. Waiting
            // tells that apart from a process that stays: one look right away can still find a
            // process that is going.
            if (await ProcessIdentity.WaitUntilGoneAsync(ProcessId, CreatedFileTime, TestDefaults.ProcessHang))
            {
                return;
            }

            throw new InvalidOperationException(
                $"Process {ProcessId} could not be terminated and is still running: {failure.Message} "
                + "It is a BrowserAI started with no client, so it is holding a node child and a job object, "
                + "and it will outlive this run.",
                failure);
        }

        _ = await ProcessIdentity.WaitUntilGoneAsync(ProcessId, CreatedFileTime, TestDefaults.ProcessHang);
    }

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);

    private async Task LaunchAsync(bool startedByTheInstaller, LauncherCorpse corpse)
    {
        // The data root goes in through --data-root, where the launcher is told the arguments.
        var environment = PublishedSlice.InheritedEnvironment();

        if (startedByTheInstaller)
        {
            environment[VelopackStartup.FirstRunVariable] = "true";
        }
        else
        {
            _ = environment.Remove(VelopackStartup.FirstRunVariable);
        }

        // The two shapes differ only in whether this rig keeps the launcher's handle after it has
        // exited.
        await LaunchSuspendedThenResumeAsync(environment, keepTheLauncher: corpse is LauncherCorpse.Openable);
    }

    /// <summary>
    /// The launcher starts the product suspended and exits, and only then is the product resumed.
    /// So the launcher is always gone when the product looks at its parent.
    /// </summary>
    /// <param name="environment">The environment the product gets.</param>
    /// <param name="keepTheLauncher">
    /// Whether the rig keeps the handle of the exited launcher, so that its pid stays open, or lets
    /// it go before the product is resumed.
    /// </param>
    private async Task LaunchSuspendedThenResumeAsync(Dictionary<string, string> environment, bool keepTheLauncher)
    {
        _launcherReport = await ScratchDirectory.CreateAsync("orphan-launcher");

        var report = Path.Combine(_launcherReport.Path, "launched.txt");
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe"))
        {
            WorkingDirectory = _appRoot,
            UseShellExecute = false,

            // The launcher gets a console without a window.
            CreateNoWindow = true,
        };

        start.ArgumentList.Add("launch-suspended");
        start.ArgumentList.Add(_executable);
        start.ArgumentList.Add(report);

        // Without --mcp this would be a person's start, which opens a browser tab.
        start.ArgumentList.Add(Program.McpArgument);
        start.ArgumentList.Add(BrowserAiPaths.DataRootArgument);
        start.ArgumentList.Add(_appRoot);
        start.Environment.Clear();

        foreach (var (name, value) in environment)
        {
            start.Environment[name] = value;
        }

        // Not disposed here: `Process` holds the handle, and that keeps the pid open after the
        // exit.
        var launcher = Process.Start(start)
            ?? throw new InvalidOperationException("The launcher probe did not start.");

        await launcher.WaitForExitAsync();

        var exitCode = launcher.ExitCode;

        if (keepTheLauncher)
        {
            _launcher = launcher;
        }
        else
        {
            // Let go before the product can look, so that nothing of this rig keeps the pid open.
            launcher.Dispose();
        }

        var said = File.Exists(report) ? (await File.ReadAllTextAsync(report)).Trim() : "<no report>";
        var parts = said.Split(' ');

        if (exitCode is not 0
            || parts.Length is not 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var processId)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var threadId))
        {
            throw new InvalidOperationException(
                $"The launcher probe exited {exitCode.ToString(CultureInfo.InvariantCulture)} and reported '{said}' for '{_executable}'.");
        }

        // Only now that the launcher is gone, so the product looks at its parent after that.
        Resume(processId, threadId);
    }

    /// <summary>
    /// Resumes a suspended process's main thread, after a check that the thread is that process's.
    /// </summary>
    private static void Resume(int processId, int threadId)
    {
        var thread = OpenThread(ThreadSuspendResume | ThreadQueryLimitedInformation, bInheritHandle: false, (uint)threadId);

        if (thread == nint.Zero)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), $"Could not open thread {threadId.ToString(CultureInfo.InvariantCulture)} to resume process {processId.ToString(CultureInfo.InvariantCulture)}.");
        }

        try
        {
            // Windows gives thread ids out again, as it does with pids.
            if (GetProcessIdOfThread(thread) != (uint)processId)
            {
                throw new InvalidOperationException(
                    $"Thread {threadId.ToString(CultureInfo.InvariantCulture)} does not belong to process {processId.ToString(CultureInfo.InvariantCulture)}.");
            }

            if (ResumeThread(thread) == uint.MaxValue)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), $"Could not resume process {processId.ToString(CultureInfo.InvariantCulture)}.");
            }
        }
        finally
        {
            _ = CloseHandle(thread);
        }
    }

    /// <summary><c>THREAD_SUSPEND_RESUME</c>.</summary>
    private const uint ThreadSuspendResume = 0x0002;

    /// <summary>
    /// <c>THREAD_QUERY_LIMITED_INFORMATION</c>, which <c>GetProcessIdOfThread</c> needs.
    /// </summary>
    private const uint ThreadQueryLimitedInformation = 0x0800;

    // System32 only, on every P/Invoke in this repository (CA5392).
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenThread(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        uint dwThreadId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint GetProcessIdOfThread(nint thread);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint ResumeThread(nint hThread);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint hObject);

    private async Task WaitUntilItSaysWhoItIsAsync(TimeSpan patience)
    {
        var deadline = Stopwatch.StartNew();

        while (deadline.Elapsed < patience && !await ReadIdentityAsync())
        {
            await Task.Delay(PollInterval);
        }
    }

    /// <summary>
    /// Reads the product's pid and creation time from its own first record, and returns whether it
    /// was there. The record names the image too, so the product says itself who it is.
    /// </summary>
    private async Task<bool> ReadIdentityAsync()
    {
        var logs = Path.Combine(_appRoot, "logs");

        if (!Directory.Exists(logs))
        {
            return false;
        }

        foreach (var file in Directory.EnumerateFiles(logs, "browserai-*.log").Order(StringComparer.Ordinal))
        {
            string text;

            try
            {
                await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
                using var reader = new StreamReader(stream);

                text = await reader.ReadToEndAsync();
            }
            catch (IOException)
            {
                continue;
            }

            foreach (var line in text.Split('\n'))
            {
                if (line.Contains("BrowserAI.Startup[1]", StringComparison.Ordinal)
                    && line.Contains("image=" + _executable, StringComparison.Ordinal)
                    && TryReadHeaderIdentity(line, out var processId, out var created))
                {
                    ProcessId = processId;
                    CreatedFileTime = created;

                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Reads the pid and creation time from a record's header, which has the form
    /// <c>" pid=&lt;n&gt;@&lt;creation&gt; "</c>.
    /// </summary>
    private static bool TryReadHeaderIdentity(string line, out int processId, out long created)
    {
        processId = 0;
        created = 0;

        var opens = line.IndexOf("  pid=", StringComparison.Ordinal);

        if (opens < 0)
        {
            return false;
        }

        var digits = opens + "  pid=".Length;
        var at = line.IndexOf('@', digits, StringComparison.Ordinal);

        if (at < 0)
        {
            return false;
        }

        var closes = line.IndexOf("  ", at, StringComparison.Ordinal);

        return closes > at
            && int.TryParse(line.AsSpan(digits, at - digits), NumberStyles.None, CultureInfo.InvariantCulture, out processId)
            && long.TryParse(line.AsSpan(at + 1, closes - at - 1), NumberStyles.None, CultureInfo.InvariantCulture, out created);
    }
}

internal enum LauncherCorpse
{
    /// <summary>
    /// The launcher's pid is free: nothing holds a handle to it, so <c>OpenProcess</c> answers
    /// <c>ERROR_INVALID_PARAMETER</c>. This is what an installer leaves that starts the app and
    /// exits.
    /// </summary>
    Freed,

    /// <summary>The launcher's pid still opens, although its process has exited.</summary>
    /// <remarks>
    /// Any handle anywhere keeps a pid open, and the console host holds one for a process that ran
    /// in a console, so the product meets this too. Here the rig keeps the launcher's handle, so
    /// that it is always so.
    /// </remarks>
    Openable,
}
