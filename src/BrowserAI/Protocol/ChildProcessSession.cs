// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using BrowserAI.Interop;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Protocol;

/// <summary>
/// The live half of <see cref="DirectStdioClientTransport"/>: one child process, the job object that contains it,
/// its three pipes, and its exit code.
/// </summary>
/// <remarks>
/// It holds the job handle for the child's whole life. However BrowserAI ends, a crash included, Windows then
/// closes the handle and ends every process in the job; no cleanup code has to run for it.
/// </remarks>
internal sealed class ChildProcessSession : JsonLinesTransport
{
    private static readonly ReadOnlyMemory<byte> Terminator = "\n"u8.ToArray();

    /// <summary>Replaces bytes it cannot decode, because these are only log lines and must not end the session.</summary>
    private static readonly UTF8Encoding LenientUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    /// <summary>How long the stderr reader may drain after the child exits. A grandchild that inherited the pipe can hold it open.</summary>
    private static readonly TimeSpan StandardErrorDrainTimeout = SessionTimes.ChildStandardErrorDrain;

    private readonly LaunchedProcess _process;
    private readonly Action<string>? _standardErrorLines;
    private readonly TimeSpan _shutdownTimeout;
    private readonly TimeSpan _treeEndTimeout;

    /// <summary>The processes of the child's tree, held open from the start of the teardown, because a closed job can no longer be asked about them.</summary>
    private readonly List<HeldProcess> _tree = [];
    private readonly ILogger? _logger;
    private readonly Stream _standardInput;
    private readonly Task _standardErrorPump;

    private int _disposed;

    /// <summary>Adopts a child that has already been launched into a job.</summary>
    /// <param name="job">The job the child was created in. This object owns it.</param>
    /// <param name="process">The started child. This object owns it.</param>
    /// <param name="standardErrorLines">Invoked for each line the child writes to stderr.</param>
    /// <param name="name">The transport's name in diagnostics.</param>
    /// <param name="shutdownTimeout">How long the child gets to exit on its own.</param>
    /// <param name="treeEndTimeout">How long the teardown waits for every process of the tree to be gone.</param>
    /// <param name="loggerFactory">Where the session logs.</param>
    public ChildProcessSession(
        JobObject job,
        LaunchedProcess process,
        Action<string>? standardErrorLines,
        string name,
        TimeSpan shutdownTimeout,
        TimeSpan treeEndTimeout,
        ILoggerFactory? loggerFactory)
        : base(name, JsonLinesRole.ChildFacing, loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(process);

        Job = job;
        _process = process;
        _standardErrorLines = standardErrorLines;
        _shutdownTimeout = shutdownTimeout;
        _treeEndTimeout = treeEndTimeout;
        _logger = loggerFactory?.CreateLogger<ChildProcessSession>();

        // Kept here, because it is still needed after the process object is gone.
        ProcessId = process.Id;
        _standardInput = process.StandardInput;

        // The pipe exists before the process, so nothing the child writes at its start is missed. Lines can
        // be lost at the end: the drain timeout gives this reader up when a grandchild holds the pipe open.
        _standardErrorPump = Task.Run(PumpStandardErrorAsync, CancellationToken.None);

        StartReading(process.StandardOutput);
    }

    /// <summary>The child's process id, readable for the life of this object.</summary>
    public int ProcessId { get; }

    /// <summary>The child's exit code, once it has one. Still readable after disposal.</summary>
    public int? ExitCode { get; private set; }

    /// <summary>Whether the child has ended.</summary>
    /// <remarks>
    /// Asked of the handle this object holds and not of the pid, which Windows could have given to another process. A
    /// failed query answers <see langword="false"/>, because it does not show that the child is gone.
    /// </remarks>
    public bool HasExited
    {
        get
        {
            if (Volatile.Read(ref _disposed) is not 0)
            {
                return true;
            }

            try
            {
                return _process.HasExited;
            }
            catch (Win32Exception)
            {
                return false;
            }
            catch (ObjectDisposedException)
            {
                return true;
            }
        }
    }

    /// <summary>The job containing the child and every process it starts. The tests read its flags.</summary>
    internal JobObject Job { get; }

    /// <inheritdoc />
    /// <remarks>
    /// It returns once every process of the tree is gone, or after <see cref="ChildProcessOptions.TreeEndTimeout"/>.
    /// The caller goes on to delete or reopen the profile, and a process that was told to end holds its files until
    /// its disk requests are done; a browser's last process can be 2.3 s behind the child.
    /// </remarks>
    public override async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        try
        {
            // Ends the read loop and calls ShutdownPeerAsync, which stops the child.
            await base.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            // For a shutdown that threw before it did this.
            CacheExitCode();

            await DrainStandardErrorAsync().ConfigureAwait(false);

            // Holds what was started since the teardown began, before the job can no longer be asked.
            HoldTheTree();

            // Only after the exit code has been read: this ends everything still alive in the job.
            Job.Dispose();

            try
            {
                // Told to end is not gone, and the caller is about to use what the tree held.
                await WaitForTheTreeToBeGoneAsync().ConfigureAwait(false);
            }
            finally
            {
                // Last, because a slow child has an exit code only now, and it is read through this handle.
                CacheExitCode();
                _process.Dispose();
            }
        }
    }

    /// <inheritdoc />
    protected override async ValueTask WriteFrameAsync(ReadOnlyMemory<byte> utf8Payload, CancellationToken cancellationToken)
    {
        await _standardInput.WriteAsync(utf8Payload, cancellationToken).ConfigureAwait(false);
        await _standardInput.WriteAsync(Terminator, cancellationToken).ConfigureAwait(false);
        await _standardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks><see langword="true"/>, because this transport owns the peer: the child's end closes the pipe the read loop waits on.</remarks>
    protected override async ValueTask<bool> ShutdownPeerAsync()
    {
        // Before anything is asked to end, while the job still lists every process the browser has.
        HoldTheTree();

        // Closing stdin is the only signal on which `@playwright/mcp` closes its browser cleanly. A kill
        // first would leave the profile half written.
        CloseStandardInput();

        if (!await _process.WaitForExitAsync(_shutdownTimeout).ConfigureAwait(false))
        {
            await TerminateThroughTheJobAsync().ConfigureAwait(false);
        }

        CacheExitCode();

        // The child is gone either way, so its end of the pipe is closed and the read loop ends by itself.
        return true;
    }

    private async Task TerminateThroughTheJobAsync()
    {
        if (_logger is not null)
        {
            TransportLog.ChildKilled(_logger, Name, ProcessId, _shutdownTimeout);
        }

        // Close the job and never walk a process tree: parent links change, pids are reused, and a walk
        // misses what starts meanwhile. The kernel ends every member of the job at once.
        HoldTheTree();
        Job.Dispose();

        // The result is ignored: nothing more can be done about a process that the kernel was told to end,
        // and DisposeAsync waits for the rest of the tree.
        _ = await _process.WaitForExitAsync(_shutdownTimeout).ConfigureAwait(false);
    }

    /// <summary>Holds open every process of the child's tree that is not held yet.</summary>
    private void HoldTheTree()
    {
        IReadOnlyList<HeldProcess> members;

        try
        {
            members = BrowserProcesses.HoldMembersOf(Job);
        }
        catch (Exception failure) when (failure is Win32Exception or ObjectDisposedException)
        {
            // The job is closed already, and its processes were held before that; or Windows would not say.
            return;
        }

        foreach (var member in members)
        {
            // A held handle pins its pid, so the same pid is the same process.
            if (_tree.Exists(held => held.ProcessId == member.ProcessId))
            {
                member.Dispose();
            }
            else
            {
                _tree.Add(member);
            }
        }
    }

    /// <summary>Waits until the child and every held process are gone, for <see cref="_treeEndTimeout"/> in all, and lets their handles go.</summary>
    private async Task WaitForTheTreeToBeGoneAsync()
    {
        var waited = Stopwatch.StartNew();
        List<int> left = [];

        // The child by its own handle, because the job may not have listed it any more.
        if (!await _process.WaitForExitAsync(_treeEndTimeout).ConfigureAwait(false))
        {
            left.Add(ProcessId);
        }

        foreach (var member in _tree)
        {
            if (member.ProcessId == ProcessId)
            {
                member.Dispose();
                continue;
            }

            var patience = _treeEndTimeout - waited.Elapsed;

            if (!await HandleWaits.WhenSignaledAsync(member, patience > TimeSpan.Zero ? patience : TimeSpan.Zero).ConfigureAwait(false))
            {
                left.Add(member.ProcessId);
            }

            member.Dispose();
        }

        _tree.Clear();

        if (left.Count is not 0 && _logger is not null)
        {
            TransportLog.TreeStillEnding(_logger, Name, string.Join(", ", left), _treeEndTimeout);
        }
    }

    private void CloseStandardInput()
    {
        try
        {
            _standardInput.Close();
        }
#pragma warning disable CA1031 // A child that already exited has already closed it for us.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>Reads the child's exit code the first time there is one, and logs it.</summary>
    private void CacheExitCode()
    {
        if (ExitCode is not null)
        {
            return;
        }

        try
        {
            ExitCode = _process.TryReadExitCode();

            if (_logger is not null && ExitCode is { } exitCode)
            {
                TransportLog.ChildExited(_logger, Name, ProcessId, exitCode);
            }
        }
#pragma warning disable CA1031 // A process that cannot report an exit code leaves this null.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    private async Task DrainStandardErrorAsync()
    {
        try
        {
            await _standardErrorPump.WaitAsync(StandardErrorDrainTimeout).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A stderr reader that will not finish must not turn a teardown into a hang.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    private async Task PumpStandardErrorAsync()
    {
        try
        {
            using var reader = new StreamReader(_process.StandardError, LenientUtf8);

            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                OnStandardErrorLine(line);
            }
        }
#pragma warning disable CA1031 // The pipe closing under a read in flight is how this loop normally ends.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>Logs one line of the child's stderr, at the level <see cref="StandardErrorClassifier"/> decides, and passes it on.</summary>
    private void OnStandardErrorLine(string line)
    {
        if (_logger is not null)
        {
            if (StandardErrorClassifier.LooksLikeError(line))
            {
                TransportLog.ChildStandardErrorDiagnostic(_logger, Name, line);
            }
            else
            {
                TransportLog.ChildStandardError(_logger, Name, line);
            }
        }

        try
        {
            _standardErrorLines?.Invoke(line);
        }
#pragma warning disable CA1031 // This runs on the stderr reader; an exception escaping it would take down the process.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            if (_logger is not null)
            {
                TransportLog.StandardErrorCallbackFailed(_logger, Name, ex);
            }
        }
    }
}
