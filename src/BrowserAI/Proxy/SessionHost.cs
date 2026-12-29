// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Proxy;

/// <summary>What every connection of one process shares: the sessions, the running calls, the tool list and the verdicts.</summary>
/// <remarks>
/// The sessions are here and not in a proxy, so that a session outlives the connection that opened it. Disposing this ends
/// every session; the end of a connection only lets go of what it drove.
/// </remarks>
internal sealed class SessionHost : IAsyncDisposable
{
    private int _disposed;

    private SessionHost(SessionManager sessions, SessionEnvironment environment, ILoggerFactory loggerFactory)
    {
        Sessions = sessions;
        Verdicts = environment.Verdicts;
        UpstreamTools = environment.UpstreamTools;
        OwnCode = OwnCodeSwitch.In(environment.Paths.RootAppDir);
        LoggerFactory = loggerFactory;
        SlowCalls = new SlowCalls(sessions, environment.Clock, loggerFactory.CreateLogger<SlowCalls>());
    }

    public ILoggerFactory LoggerFactory { get; }

    public SessionManager Sessions { get; }

    /// <summary>Every running call, and the results of those that took longer than their caller could wait.</summary>
    public SlowCalls SlowCalls { get; }

    /// <summary>What this build does with a call to each tool.</summary>
    public ToolVerdicts Verdicts { get; }

    /// <summary>Upstream's tools as they are compiled into this build.</summary>
    public UpstreamToolList UpstreamTools { get; }

    /// <summary>The person's switch for the tools that <see cref="ToolVerdict.Switch"/> names, read for each call of one.</summary>
    public OwnCodeSwitch OwnCode { get; }

    public static SessionHost Create(ILoggerFactory loggerFactory, SessionEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        ArgumentNullException.ThrowIfNull(environment);

        // The host owns the manager from here and disposes it.
#pragma warning disable CA2000
        return new SessionHost(new SessionManager(environment, loggerFactory), environment, loggerFactory);
#pragma warning restore CA2000
    }

    /// <summary>A proxy for one more connection. Disposing it leaves the host and its sessions running.</summary>
    public BrowserProxy Accept(CallerConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        return BrowserProxy.For(this, connection, ownsHost: false);
    }

    /// <summary>Lets go of what a connection drove, once it has ended.</summary>
    public Task EndAsync(CallerConnection connection) => Sessions.DetachAsync(connection);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        // The calls first: they go on without their client, and one that was opening a session would open it
        // after the sessions were closed. Each call's row also has to be settled while its record is open.
        await SlowCalls.DisposeAsync().ConfigureAwait(false);

        await Sessions.DisposeAsync().ConfigureAwait(false);
    }
}
