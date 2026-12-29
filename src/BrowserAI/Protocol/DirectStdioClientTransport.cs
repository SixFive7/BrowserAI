// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Protocol;

/// <summary>Starts a <c>@playwright/mcp</c> child: the named executable, directly, with nothing between the two processes.</summary>
/// <remarks>
/// <para>
/// The SDK's <c>StdioClientTransport</c> (2.2.0) starts every command on Windows through <c>cmd.exe /c</c>. BrowserAI
/// would then own the shell and not <c>node</c>, and cmd changes arguments: it expands <c>%NAME%</c>, and an
/// argument with a space and an <c>&amp;</c> makes the start fail.
/// </para>
/// <para>
/// <c>Process.Start</c> does not serve either: the child must be in its job object from its first moment, and
/// assigning it afterwards loses grandchildren. <see cref="JobLauncher"/> does that.
/// </para>
/// </remarks>
internal sealed class DirectStdioClientTransport : IClientTransport
{
    private readonly ChildProcessOptions _options;
    private readonly ILoggerFactory? _loggerFactory;

    /// <summary>Prepares a transport. Nothing is started until <see cref="ConnectAsync"/>.</summary>
    /// <param name="options">What to start, and how.</param>
    /// <param name="loggerFactory">Where the transport and its session log.</param>
    public DirectStdioClientTransport(ChildProcessOptions options, ILoggerFactory? loggerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        _options = options;
        _loggerFactory = loggerFactory;
        Name = options.Name ?? $"child ({Path.GetFileName(options.Command)})";
    }

    /// <inheritdoc />
    public string Name { get; }

    /// <inheritdoc />
    public async Task<ITransport> ConnectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var logger = _loggerFactory?.CreateLogger<DirectStdioClientTransport>();

        // One job per child, and BrowserAI in none of them: a shared job would end every session at once,
        // and BrowserAI with them.
        var job = JobObject.CreateKillOnCloseAtLowPriority(logger);
        LaunchedProcess? process = null;

        try
        {
            process = await JobLauncher.Start(
                job,
                _options.Command,
                _options.Arguments,
                // Always given: with null the child gets whatever directory the client was started from.
                _options.WorkingDirectory,
                // The complete block. Nothing of this process's own environment is added.
                _options.Environment).ConfigureAwait(false);

            if (logger is not null)
            {
                TransportLog.ChildStarted(logger, Name, _options.Command, process.Id, _options.WorkingDirectory);
            }

            return new ChildProcessSession(job, process, _options.StandardErrorLines, Name, _options.ShutdownTimeout, _options.TreeEndTimeout, _loggerFactory);
        }
        catch (Exception ex)
        {
            // Closing the job also ends any grandchild that was started before the failure.
            job.Dispose();
            process?.Dispose();

            throw new IOException($"Could not start '{_options.Command}' in '{_options.WorkingDirectory}'.", ex);
        }
    }
}

/// <summary>What <see cref="DirectStdioClientTransport"/> starts, and how.</summary>
internal sealed class ChildProcessOptions
{
    /// <summary>The executable to run. An absolute path; nothing resolves it.</summary>
    public required string Command { get; init; }

    /// <summary>The working directory. Required, because without one the child silently inherits its caller's.</summary>
    public required string WorkingDirectory { get; init; }

    /// <summary>The child's complete environment, normally from <see cref="ChildEnvironment.Build"/>.</summary>
    public required IReadOnlyDictionary<string, string> Environment { get; init; }

    /// <summary>The arguments, unquoted. <see cref="JobLauncher"/> does the quoting.</summary>
    public IReadOnlyList<string> Arguments { get; init; } = [];

    /// <summary>The default of <see cref="ShutdownTimeout"/>: 5 s, over three times the slowest child seen (<c>@playwright/mcp</c> 0.0.82).</summary>
    public static TimeSpan DefaultShutdownTimeout { get; } = SessionTimes.ChildShutdown;

    /// <summary>How long a child gets to exit after its stdin closes before its job is closed.</summary>
    public TimeSpan ShutdownTimeout { get; init; } = DefaultShutdownTimeout;

    /// <summary>The default of <see cref="TreeEndTimeout"/>: 30 s.</summary>
    public static TimeSpan DefaultTreeEndTimeout { get; } = SessionTimes.ChildTreeEnd;

    /// <summary>How long a teardown waits for the child's whole tree to be gone. After it the teardown goes on and the log names what is left.</summary>
    public TimeSpan TreeEndTimeout { get; init; } = DefaultTreeEndTimeout;

    /// <summary>Invoked for each line the child writes to stderr.</summary>
    public Action<string>? StandardErrorLines { get; init; }

    /// <summary>The transport's name in diagnostics. Defaults to the command's file name.</summary>
    public string? Name { get; init; }
}
