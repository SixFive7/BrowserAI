// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Proxy;

/// <summary>Log messages for the calls that take long. None of them holds a value.</summary>
internal static partial class SlowCallLog
{
    [LoggerMessage(
        EventId = 90,
        Level = LogLevel.Information,
        Message = "'{Tool}' was not done after {Seconds} s. Its caller was told that it is still running, and its result is kept for whoever asks for it.")]
    public static partial void TurnedLate(ILogger logger, string tool, double seconds);

    [LoggerMessage(
        EventId = 91,
        Level = LogLevel.Information,
        Message = "Nobody fetched the result of '{Tool}' in the {KeptFor} after it was ready, so it is released.")]
    public static partial void NeverFetched(ILogger logger, string tool, TimeSpan keptFor);

    [LoggerMessage(
        EventId = 92,
        Level = LogLevel.Error,
        Message = "'{Tool}' failed inside BrowserAI after its caller was told that it is still running. Whoever asks for its result gets an internal error.")]
    public static partial void FailedLate(ILogger logger, string tool, Exception failure);

    [LoggerMessage(
        EventId = 96,
        Level = LogLevel.Error,
        Message = "'{Tool}' failed inside BrowserAI after its session was deleted. Its caller was told that its result is gone, and nobody hears of the failure.")]
    public static partial void FailedWithoutItsSession(ILogger logger, string tool, Exception failure);

    [LoggerMessage(
        EventId = 93,
        Level = LogLevel.Warning,
        Message = "{Calls} call(s) still ran {Bound} after the background began to end. The sessions are closed all the same.")]
    public static partial void StillRunAtTheEnd(ILogger logger, int calls, TimeSpan bound);

    [LoggerMessage(
        EventId = 94,
        Level = LogLevel.Information,
        Message = "'{Tool}' was not done after {Seconds} s, and its session was deleted meanwhile. Its caller was told that its result is gone.")]
    public static partial void TurnedLateWithoutItsSession(ILogger logger, string tool, double seconds);
}
