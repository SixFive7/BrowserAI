// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Logging;

/// <summary>
/// The process-wide logging stack: an <see cref="ILoggerFactory"/> whose every
/// record reaches stderr and a rolling file, and neither of which can reach
/// stdout; and each session's own stack over the same file.
/// </summary>
/// <remarks>
/// <para>
/// <b>stderr is enforced by configuration, not by rule.</b>
/// <c>LogToStandardErrorThreshold</c> is set to the lowest level that exists,
/// so no severity has a path to stdout at all -- not <c>Information</c>, not
/// <c>Trace</c>, and not a line added in three months by someone who never read
/// a design document. The banned-symbol list stops direct console writes that
/// never reach a logger; this stops everything that does. Both are kept,
/// because only one of them is enforcement.
/// </para>
/// <para>
/// <b>The file is outside <c>current\</c>.</b> Applying an update is itself one
/// of the events that logs here, so the destination has to outlive the update
/// by construction. See <see cref="IAppPaths"/>.
/// </para>
/// <para>
/// <b>Disposal closes the file, and it takes an explicit call to do it.</b> The
/// obvious reading -- the factory disposes its providers, the provider owns the
/// sink -- is false, and was measured false: see <see cref="Dispose"/>.
/// </para>
/// <para>
/// <b>There is no flush-on-exit hook, and that is deliberate.</b>
/// <see cref="RollingFileWriter"/> buffers nothing: each record is one
/// unbuffered write against a synchronous handle, so a record that has been
/// logged is already on disk. A <c>ProcessExit</c> handler here would be a
/// mechanism that only looks like one, and the property it appears to provide
/// would silently stop being true the day the sink gained a queue.
/// </para>
/// </remarks>
internal sealed class ProcessLog : IDisposable
{
    private readonly RollingFileWriter _writer;
    private readonly UnhandledExceptionEventHandler _onUnhandled;
    private int _disposed;

    private ProcessLog(ILoggerFactory factory, RollingFileWriter writer)
    {
        Factory = factory;
        _writer = writer;

        var log = factory.CreateLogger("BrowserAI.Crash");

        // The crash path, and it is about ORDERING and not about unwinding. An
        // ordinary unhandled exception runs this handler FIRST and then does
        // unwind, `finally` and Dispose included; Environment.FailFast and a
        // StackOverflowException run none of the three. Measured 2026-09-23 @
        // .NET 10.0.401 CoreCLR
        // ([kb](../../../internals/kb/windows/processes.md#an-unhandled-exception-does-unwind-and-failfast-and-a-stack-overflow-do-not----measured-2026-09-23)).
        // So a `finally` cannot be relied on, this handler runs before
        // anything that might, and the record it writes survives the process
        // dying because RollingFileWriter buffers nothing -- durable in that
        // sense and not in the power-cut sense the kb reserves the word for
        // ([kb](../../../internals/kb/windows/processes.md#files-durable-writes-and-deletes)).
        // *Corrected 2026-09-23 (previously "An unhandled exception is not
        // guaranteed to unwind the stack ... this handler is the only thing that
        // runs, and the record it writes is durable the moment it is written".)*

        _onUnhandled = (_, e) => CrashLog.Unhandled(log, e.IsTerminating, e.ExceptionObject as Exception);

        AppDomain.CurrentDomain.UnhandledException += _onUnhandled;
    }

    /// <summary>The factory every component takes its <see cref="ILogger"/> from.</summary>
    public ILoggerFactory Factory { get; }

    /// <summary>The file records are currently appended to, for the suite to read back.</summary>
    public string? CurrentFile => _writer.CurrentFile;

    /// <summary>Builds the stack over the given paths.</summary>
    public static ProcessLog Create(IAppPaths paths, LogLevel minimumLevel)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var writer = new RollingFileWriter(paths.LogDirectory);

        try
        {
            var factory = LoggerFactory.Create(builder =>
            {
                _ = builder.SetMinimumLevel(minimumLevel);
                _ = builder.AddProvider(new FileLoggerProvider(writer));
                _ = builder.AddConsole(options =>
                    // Everything, at every level, to stderr. This single line is
                    // what makes stdout unreachable from the logging stack.
                    options.LogToStandardErrorThreshold = LogLevel.Trace);
            });

            return new ProcessLog(factory, writer);
        }
        catch
        {
            writer.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Builds one session's logging stack: this process's own log file, at a level
    /// this session chose, with the session named on every record.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Corrected 2026-12-28 with the maintainer's 256 a (previously "Builds one session's logging
    /// stack: stderr, at a level this session chose").</b> Since 2.0.0 one background serves
    /// every client. Windows' Task Scheduler starts it with no console, so its stderr goes
    /// nowhere: a session's warnings were lost, and <c>debug</c> on <c>browserai_init</c> and
    /// <c>browserai_resume</c> showed nobody anything. A session's records at Warning and above
    /// now always go to the shared log, and with <c>debug</c> on all of them at Debug and above
    /// do. Without it nothing below Warning is written anywhere, and no such record is even
    /// formatted, because its logger says that the level is off.
    /// </para>
    /// <para>
    /// <b>What the two corrections below decided about the shared log is narrowed and not
    /// undone.</b> They took a session's records out of it because every session's every record
    /// went there from about a hundred processes at once. One process writes them now, and only
    /// what is wrong with a session, or what somebody asked for. stderr is no destination of a
    /// session any more: nobody reads it, and each console provider starts a thread of its own.
    /// <see cref="SessionLogText"/> has what is left out of a session's record.
    /// </para>
    /// <para>
    /// ⚠️ <b>Corrected 2026-08-24 (previously "Three destinations rather than a
    /// redirect ... a session's records belong in the session directory ... and
    /// equally in the process log, because the interesting question is often
    /// 'what were the other ninety-five doing'").</b> The second destination is
    /// gone, at the maintainer's decision: <b>anything attributable to a session
    /// goes to that session's own log, and the central log keeps only what has
    /// none.</b> The duplicate was the bulk of the shared file's traffic -- every
    /// session's every record, from ~100 processes at once -- and every byte of it
    /// was already on disk somewhere a reader could find it by the session's own
    /// path. What answers *what were the other ninety-five doing* is now the
    /// session index and the per-session files it names, not one file a hundred
    /// writers queue at.
    /// </para>
    /// <para>
    /// ⚠️ <b>Corrected again 2026-08-26 (previously "anything attributable to a
    /// session goes to that session's own log").</b> There is no session log
    /// file any more: <c>browserai.log</c> is gone and this stack is stderr
    /// alone. Nothing was lost by deleting it -- every record it held was
    /// already going to stderr through the console provider beside it, and
    /// everything about the session's own calls, refusals included, is in
    /// <c>browserai.data</c>, which outlives the process the way a log file
    /// did and which <c>browserai_catch_up</c> can read.
    /// </para>
    /// <para>
    /// ⚠️ <b>This reduces the shared file's write rate; it does not dissolve the
    /// contention.</b> Six categories can never move because no session owns
    /// them -- the stray sweep (machine-wide by design: it hunts browsers
    /// belonging to <i>any</i> session), startup, updates, provisioning, the
    /// server transport and the MCP server itself -- and one more from the proxy:
    /// a call naming no session, and a call naming a session that does not exist.
    /// The gate in <see cref="RollingFileWriter"/> is what makes the remainder
    /// safe, not this.
    /// </para>
    /// <para>
    /// <b><paramref name="minimumLevel"/> is per session, which is the whole
    /// point of the <c>debug</c> argument.</b> Turning diagnostics on for the
    /// session that is misbehaving does not drown the ninety-five that are not,
    /// and it needs no restart, no environment variable and no second
    /// registration.
    /// </para>
    /// </remarks>
    /// <param name="sessionDirectory">The session directory these records are about.</param>
    /// <param name="minimumLevel">The level for this session alone: Debug when its <c>debug</c> is on, and Warning otherwise.</param>
    /// <returns>The session's logging stack. Dispose it when the session ends.</returns>
    public SessionLogging OpenSessionLog(string sessionDirectory, LogLevel minimumLevel)
    {
        ArgumentNullException.ThrowIfNull(sessionDirectory);

        // CA2000 is disabled for this one statement and nothing else.
        // Ownership moves into the returned SessionLogging, whose Dispose calls
        // Factory.Dispose -- the same transfer Create() above makes and the rule
        // accepts there. The difference the rule reacts to is that
        // SessionLogging is not the type this method belongs to, which is not a
        // difference in ownership.
#pragma warning disable CA2000
        return new SessionLogging(LoggerFactory.Create(builder =>
        {
            _ = builder.SetMinimumLevel(minimumLevel);

            // This process's own writer, so a session opens no second handle on the
            // file. The writer outlives the session: a container never disposes a
            // provider it did not create, which Dispose below measured.
            _ = builder.AddProvider(new FileLoggerProvider(_writer, sessionDirectory));
        }));
#pragma warning restore CA2000
    }

    /// <inheritdoc />
    /// <remarks>
    /// ⚠️ <b>Corrected 2026-08-16 (previously "The factory disposes its
    /// providers, and the file provider owns the writer, so this closes the
    /// handle too" -- and it did not).</b> Measured twice on
    /// <c>Microsoft.Extensions.Logging</c> 10.0.x, by planting a provider that
    /// counts its own disposals: <b><c>LoggerFactory.Create(b =&gt;
    /// b.AddProvider(instance))</c> followed by <c>factory.Dispose()</c> calls
    /// that provider's <c>Dispose</c> <i>zero</i> times</b> -- a container never
    /// disposes an instance it did not create -- so the rolling file handle
    /// survived every disposal, and opening the log afterwards with
    /// <c>FileShare.None</c> was refused. It cost nothing in <c>Main</c>, where
    /// the process exits immediately afterwards, and it was found the first time
    /// something short-lived opened one and then read it back: a Velopack hook.
    /// <see cref="SessionLogging"/> was already immune, because it disposes its
    /// file explicitly after the factory -- that belt-and-braces second call was
    /// the mechanism, not the redundancy it read as
    /// ([kb](../../../internals/kb/windows/processes.md#files-durable-writes-and-deletes)).
    /// </remarks>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        AppDomain.CurrentDomain.UnhandledException -= _onUnhandled;

        // The factory first, so nothing can still be routing records at a sink
        // that is about to close -- then the writer, explicitly, because the
        // factory does not reach it. See the remarks: this is measured, not
        // defensive.
        Factory.Dispose();
        _writer.Dispose();
    }
}

/// <summary>One session's logging stack.</summary>
/// <param name="factory">Where every component of that session takes its logger from.</param>
/// <remarks>
/// ⚠️ <b>It owns no file since 2026-08-26 (previously it also owned
/// <c>&lt;session-dir&gt;\browserai.log</c> and published its path).</b> The
/// type survives the deletion because what it really carries is *a factory
/// scoped to one session at one level*, which is what the <c>debug</c> argument
/// on <c>browserai_init</c> buys and what a bare <c>ILoggerFactory</c> would
/// not say. The file its records go to since the maintainer's 256 a is the
/// process's, and stays open when this is disposed.
/// </remarks>
internal sealed class SessionLogging(ILoggerFactory factory) : IDisposable
{
    /// <summary>The factory for this session.</summary>
    public ILoggerFactory Factory { get; } = factory;

    /// <inheritdoc />
    public void Dispose() => Factory.Dispose();
}

/// <summary>Source-generated log messages for the crash path.</summary>
internal static partial class CrashLog
{
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Critical,
        Message = "Unhandled exception reached the process boundary. Terminating: {IsTerminating}.")]
    public static partial void Unhandled(ILogger logger, bool isTerminating, Exception? exception);
}
