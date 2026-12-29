// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Writes every <see cref="ILogger"/> record into the running test's output. A test of objects
/// in this process has no log file or stderr, so this is where a failure shows what the
/// product did.
/// </summary>
internal sealed class TUnitLoggerProvider : ILoggerProvider
{
    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => new TUnitLogger(categoryName);

    /// <inheritdoc />
    public void Dispose() => GC.SuppressFinalize(this);

    private sealed class TUnitLogger(string category) : ILogger
    {
        /// <summary>One lock for all loggers. The writer is TUnit's, and other code could lock on it too.</summary>
        private static readonly Lock OutputLock = new();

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

            var writer = TestContext.Current?.OutputWriter;

            if (writer is null)
            {
                // Logged outside a test, by a hook or by a task that outlived its test. The record is
                // dropped, because a logger that throws would fail something else.
                return;
            }

            var line = string.Create(
                CultureInfo.InvariantCulture,
                $"[{logLevel}] {category}[{eventId.Id}] {formatter(state, exception)}");

            lock (OutputLock)
            {
                writer.WriteLine(line);

                if (exception is not null)
                {
                    writer.WriteLine(exception.ToString());
                }
            }
        }
    }
}
