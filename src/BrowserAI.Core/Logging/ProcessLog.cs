// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Logging;

/// <summary>
/// The process-wide log: every record goes to stderr and to a rolling file, and none can reach
/// stdout, which carries the protocol. It also gives each session a log of its own over the same
/// file.
/// </summary>
/// <remarks>
/// <para>
/// The console logger sends every level to stderr by its configuration, and the banned-symbol list
/// stops writes to the console that go past the logger.
/// </para>
/// <para>
/// There is no flush at the process's end, because <see cref="RollingFileWriter"/> buffers nothing:
/// a record that has been logged is in the file already.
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

        // A finally cannot be relied on for the last record: Environment.FailFast and a stack overflow run
        // none, and neither runs this handler. For any other unhandled exception this runs first, before
        // the stack unwinds.

        _onUnhandled = (_, e) => CrashLog.Unhandled(log, e.IsTerminating, e.ExceptionObject as Exception);

        AppDomain.CurrentDomain.UnhandledException += _onUnhandled;
    }

    /// <summary>The factory every component takes its <see cref="ILogger"/> from.</summary>
    public ILoggerFactory Factory { get; }

    /// <summary>The file records are appended to now, for the test suite to read back.</summary>
    public string? CurrentFile => _writer.CurrentFile;

    /// <summary>Builds the log over the given paths.</summary>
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
                    // Everything, at every level, goes to stderr. This line is what keeps the log out of stdout.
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
    /// Builds one session's log: this process's own file, at a level this session chose, with the
    /// session named on every record.
    /// </summary>
    /// <param name="sessionDirectory">The session directory these records are about.</param>
    /// <param name="minimumLevel">
    /// The level for this session alone: Debug when its <c>debug</c> is on, and Warning otherwise.
    /// </param>
    /// <returns>The session's log. Dispose it when the session ends.</returns>
    /// <remarks>
    /// <para>
    /// No console here: the background has none, so what goes to its stderr is lost.
    /// </para>
    /// <para>
    /// The level is the session's own, so that <c>debug</c> on one session does not fill the log with
    /// every other one. See <see cref="SessionLogText"/> for what is left out of a session's record.
    /// </para>
    /// </remarks>
    public SessionLogging OpenSessionLog(string sessionDirectory, LogLevel minimumLevel)
    {
        ArgumentNullException.ThrowIfNull(sessionDirectory);

        // CA2000 for this one statement: the returned SessionLogging owns the factory and disposes it.
#pragma warning disable CA2000
        return new SessionLogging(LoggerFactory.Create(builder =>
        {
            _ = builder.SetMinimumLevel(minimumLevel);

            // This process's own writer, so that a session opens no second handle on the file. The factory
            // never disposes it, because it did not create the provider.
            _ = builder.AddProvider(new FileLoggerProvider(_writer, sessionDirectory));
        }));
#pragma warning restore CA2000
    }

    /// <inheritdoc />
    /// <remarks>
    /// Disposing the factory does not dispose a provider that was handed to it as an instance
    /// (Microsoft.Extensions.Logging 10), so the writer is closed here by name, or the file stays open.
    /// </remarks>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        AppDomain.CurrentDomain.UnhandledException -= _onUnhandled;

        // The factory first, so that nothing still sends records to a writer that is closing.
        Factory.Dispose();
        _writer.Dispose();
    }
}

/// <summary>
/// One session's log. It owns no file: the process's writer stays open when this is disposed.
/// </summary>
/// <param name="factory">Where every component of that session takes its logger from.</param>
internal sealed class SessionLogging(ILoggerFactory factory) : IDisposable
{
    /// <summary>The factory for this session.</summary>
    public ILoggerFactory Factory { get; } = factory;

    /// <inheritdoc />
    public void Dispose() => Factory.Dispose();
}

/// <summary>The log message of the crash path.</summary>
internal static partial class CrashLog
{
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Critical,
        Message = "Unhandled exception reached the process boundary. Terminating: {IsTerminating}.")]
    public static partial void Unhandled(ILogger logger, bool isTerminating, Exception? exception);
}
