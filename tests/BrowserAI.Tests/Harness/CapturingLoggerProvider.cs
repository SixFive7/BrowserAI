// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests.Harness;

internal sealed record LogRecord(string Category, LogLevel Level, EventId EventId, string Message, Exception? Exception);

/// <summary>Keeps every log record, so that a test can assert what was logged.</summary>
internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly List<LogRecord> _records = [];

    public IReadOnlyList<LogRecord> Records
    {
        get
        {
            lock (_records)
            {
                return [.. _records];
            }
        }
    }

    /// <summary>What happens as a record is written, on the thread that wrote it, if anything.</summary>
    public Action<LogRecord>? Written { get; set; }

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => new CapturingLogger(this, categoryName);

    public bool Logged(string text) =>
        Records.Any(record => record.Message.Contains(text, StringComparison.Ordinal));

    /// <inheritdoc />
    public void Dispose() => GC.SuppressFinalize(this);

    private void Add(LogRecord record)
    {
        lock (_records)
        {
            _records.Add(record);
        }

        Written?.Invoke(record);
    }

    private sealed class CapturingLogger(CapturingLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel is not LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);

            provider.Add(new LogRecord(category, logLevel, eventId, formatter(state, exception), exception));
        }
    }
}
