// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Logging;

/// <summary>Somewhere a formatted log record can be written.</summary>
/// <remarks>
/// The sink stamps the write time itself with
/// <see cref="FileLoggerProvider.WriteStamp(System.DateTime)"/>, inside its own write lock, because only
/// it knows when the bytes go down. The rest of the format is <see cref="FileLoggerProvider"/>'s.
/// </remarks>
internal interface ILogSink
{
    /// <summary>
    /// Appends one formatted record, given without its line terminator. Never throws. The level is in the
    /// record already; the sink is told it because a day that wrote too much takes the worse ones only.
    /// </summary>
    void Write(LogLevel level, string record);
}
