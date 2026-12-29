// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Globalization;
using System.Text;
using BrowserAI.Interop;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Logging;

/// <summary>
/// Routes <see cref="ILogger"/> records into an <see cref="ILogSink"/>, and owns the format of a
/// record.
/// </summary>
/// <param name="sink">Where records go.</param>
/// <param name="session">
/// The session directory every record is about, or <see langword="null"/> for the process's own
/// provider.
/// </param>
/// <remarks>
/// <para>
/// A record has two times. The first column is when it was written, taken by the sink inside the
/// file's write lock, so the file is sorted by it. <c>made=</c> is when it was created. The
/// difference is how long the writer waited for the lock.
/// </para>
/// <para>
/// The writer is <c>pid=&lt;n&gt;@&lt;createdFileTime&gt;</c>, spelled as in <c>browserai.lock</c>,
/// because the log outlives its processes and Windows reuses pids. <c>@0</c> means that a process
/// could not read its own creation time: such a pair must not go to
/// <see cref="ProcessLiveness.IsAlive(int, long)"/>, which would answer that the process has gone.
/// </para>
/// <para>
/// A provider made for one session names it on every record, because a timer or a browser's end
/// writes outside the scope that the session's lock began. Such a record also loses its secrets,
/// and its later lines are indented: an agent's free text must not begin a line that reads as a
/// record of its own.
/// </para>
/// </remarks>
internal sealed class FileLoggerProvider(ILogSink sink, string? session = null) : ILoggerProvider, ISupportExternalScope
{
    /// <summary>What a session's records carry, spelled as the scope its lock begins.</summary>
    private readonly string? _about = session is null ? null : $"session={session}";

    private IExternalScopeProvider? _scopes;

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => new FileLogger(sink, categoryName, _about, () => _scopes);

    /// <inheritdoc />
    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;

    /// <summary>
    /// The first column of a record, with its separator: the time it reached the file. Call it only
    /// inside a sink's write lock, or the file is no longer sorted by it.
    /// </summary>
    public static string WriteStamp(DateTime written) =>
        written.ToString("O", CultureInfo.InvariantCulture) + "  ";

    /// <inheritdoc />
    public void Dispose()
    {
        if (sink is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    /// <summary>A record that a sink writes about itself, in the form that a logger's records have.</summary>
    internal static string RecordOf(LogLevel level, string category, string message) =>
        FileLogger.Begin(level, category).Append("  ").Append(message).ToString();

    private sealed class FileLogger(ILogSink sink, string category, string? about, Func<IExternalScopeProvider?> scopes) : ILogger
    {
        private static readonly int ProcessId = Environment.ProcessId;
        private static readonly long ProcessCreatedFileTime = ReadOwnCreationTime();

        /// <summary>The start of a record: when it was made, its level, the process that made it and its category.</summary>
        public static StringBuilder Begin(LogLevel level, string category) =>
            new StringBuilder(256)
                .Append("made=")
                .Append(DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture))
                .Append("  ")
                .Append(Abbreviate(level))
                .Append("  pid=")
                .Append(ProcessId.ToString(CultureInfo.InvariantCulture))
                .Append('@')
                .Append(ProcessCreatedFileTime.ToString(CultureInfo.InvariantCulture))
                .Append("  ")
                .Append(category);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull =>
            scopes()?.Push(state);

        public bool IsEnabled(LogLevel logLevel) => logLevel is not LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);

            if (!IsEnabled(logLevel))
            {
                return;
            }

            var record = Begin(logLevel, category);

            if (eventId.Id is not 0)
            {
                record.Append('[').Append(eventId.Id.ToString(CultureInfo.InvariantCulture)).Append(']');
            }

            if (about is not null)
            {
                record.Append("  {").Append(about).Append('}');
            }

            // The scope a session's lock begins repeats what the line above wrote.
            scopes()?.ForEachScope(
                static (scope, written) =>
                {
                    if (scope is not string text || !string.Equals(text, written.about, StringComparison.Ordinal))
                    {
                        written.record.Append("  {").Append(scope).Append('}');
                    }
                },
                (record, about));

            var message = formatter(state, exception);

            record.Append("  ").Append(about is null ? message : Indented(SessionLogText.WithoutSecrets(message)));

            if (exception is not null)
            {
                // The whole exception and not its message alone, which is the part that is easiest to guess.
                var said = exception.ToString();

                record.Append('\n').Append("    ").Append(Indented(about is null ? said : SessionLogText.WithoutSecrets(said)));
            }

            sink.Write(logLevel, record.ToString());
        }

        /// <summary>
        /// The text with every line after its first indented, so that none of them reads as a record.
        /// </summary>
        private static string Indented(string text) => text.Replace("\n", "\n    ", StringComparison.Ordinal);

        /// <summary>Level names of one width, so that the columns line up.</summary>
        private static string Abbreviate(LogLevel level) => level switch
        {
            LogLevel.Trace => "TRACE",
            LogLevel.Debug => "DEBUG",
            LogLevel.Information => "INFO ",
            LogLevel.Warning => "WARN ",
            LogLevel.Error => "ERROR",
            LogLevel.Critical => "CRIT ",
            _ => "?????",
        };

        /// <summary>This process's creation time, a Windows FILETIME, or 0 when it could not be read.</summary>
        private static long ReadOwnCreationTime()
        {
            try
            {
                return ProcessLiveness.CreationTimeOfThisProcess();
            }
            catch (Win32Exception)
            {
                return 0;
            }
        }
    }
}
