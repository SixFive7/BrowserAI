// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using BrowserAI.Interop;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Coordination;

internal enum BackgroundAnswerOutcome
{
    Answered,

    /// <summary>The background answered with a refusal, and <see cref="BackgroundAnswer.Sentence"/> says why.</summary>
    Refused,

    NoBackground,

    /// <summary>
    /// The pipe's name is another Windows account's, or closed to this process, so nothing was asked.
    /// <see cref="BackgroundAnswer.Sentence"/> says whose it is.
    /// </summary>
    NotOurs,

    /// <summary>
    /// A background serves the pipe and did not answer in time: it took the connection and said nothing, or
    /// every place on its pipe stayed taken.
    /// </summary>
    NoAnswer,
}

/// <summary>
/// What one question to the background came back with: the answer's <c>result</c> as JSON text, or the
/// sentence of a refusal or a silence, and the pid that serves the pipe where there was a connection.
/// </summary>
internal sealed record BackgroundAnswer(BackgroundAnswerOutcome Outcome, string? Result, string? Sentence, int? ServerProcessId)
{
    /// <summary>One string member of the result, or <see langword="null"/>.</summary>
    public string? ResultMember(string name)
    {
        if (Result is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(Result);

        return document.RootElement.ValueKind is JsonValueKind.Object
            && document.RootElement.TryGetProperty(name, out var value)
            && value.ValueKind is JsonValueKind.String
                ? value.GetString()
                : null;
    }
}

/// <summary>
/// One question to the background from a process that is not a relay: a person's <c>show</c>, the
/// uninstall hook's <c>stop</c>, a folder link's <c>link</c>.
/// </summary>
/// <remarks>
/// A pipe that stays busy for the whole bound counts as a background that does not answer, and not as no
/// background. The background itself makes the next place on its pipe, so one that hangs gives the first
/// to connect a silence and everybody after that a busy pipe. There is no connection to read a pid from
/// then, so the answer names none.
/// </remarks>
internal static class BackgroundClient
{
    /// <summary>How much of the answer one read takes: the size of the buffer that the background's pipe writes into.</summary>
    private const int ReadBufferBytes = NamedPipes.OutBufferBytes;

    /// <summary>
    /// Asks the background one thing, with <paramref name="parameters"/> as a JSON object's text. The bound
    /// covers the wait for a free place on the pipe and the answer together, and a cancellation ends the
    /// question with the outcome of a bound that ran out. A caller that asks again within one bound gives in
    /// <paramref name="rest"/> what remains of it, and the sentence about a silence names the whole bound. The
    /// bound runs on <paramref name="clock"/>, and on the PC's own when there is none.
    /// </summary>
    public static async Task<BackgroundAnswer> AskAsync(string pipeName, string method, string? parameters, TimeSpan bound, TimeSpan? rest = null, TimeProvider? clock = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        ArgumentException.ThrowIfNullOrWhiteSpace(method);

        var time = clock ?? TimeProvider.System;
        var began = time.GetTimestamp();

        while (true)
        {
            var handle = NamedPipes.OpenClient(pipeName, out var error, out var other);

            try
            {
                if (!handle.IsInvalid)
                {
                    var owned = handle;

                    // ConverseAsync owns the handle from here, and closes it on every path.
                    handle = null;

                    return await ConverseAsync(owned, method, parameters, bound, remaining(), time, cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                handle?.Dispose();
            }

            var left = remaining();

            if (other is not null)
            {
                return new BackgroundAnswer(BackgroundAnswerOutcome.NotOurs, null, BackgroundPipe.TakenBy(other), null);
            }

            if (error is not NamedPipes.ErrorPipeBusy)
            {
                return new BackgroundAnswer(BackgroundAnswerOutcome.NoBackground, null, new Win32Exception(error).Message, null);
            }

            if (left <= TimeSpan.Zero)
            {
                return Busy(bound);
            }

            // Every place on the pipe is taken, usually for the instant between a connection and the
            // background's next place. When the pipe has gone, the next open fails with another error.
            try
            {
                await Task.Delay(left < ProcessBounds.PipeBusyRetry ? left : ProcessBounds.PipeBusyRetry, time, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return Busy(bound);
            }
        }

        TimeSpan remaining()
        {
            var left = (rest ?? bound) - time.GetElapsedTime(began);

            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    private static BackgroundAnswer Busy(TimeSpan bound) =>
        new(BackgroundAnswerOutcome.NoAnswer, null, string.Create(CultureInfo.InvariantCulture, $"No answer came within {bound.TotalSeconds:0.#} s, because every place on its pipe was taken."), null);

    /// <summary>
    /// One request and its answer over a connection that this method owns. <paramref name="bound"/> is the
    /// whole question's, for the sentence about a silence, and <paramref name="left"/> what remains of it.
    /// </summary>
    private static async Task<BackgroundAnswer> ConverseAsync(SafeFileHandle handle, string method, string? parameters, TimeSpan bound, TimeSpan left, TimeProvider clock, CancellationToken cancellationToken)
    {
        var server = NamedPipes.ServerProcessIdOf(handle);
        FileStream stream;

        try
        {
            stream = new FileStream(handle, FileAccess.ReadWrite, bufferSize: 0, isAsync: true);
        }
        catch
        {
            // The stream did not take the handle, so nothing else closes it.
            handle.Dispose();
            throw;
        }

        await using (stream.ConfigureAwait(false))
        using (var over = new CancellationTokenSource(left, clock))
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(over.Token, cancellationToken))
        {
            try
            {
                var request = $$"""{"jsonrpc":"2.0","id":"{{BackgroundPipe.IdPrefix}}start-1","method":"{{method}}","params":{{parameters ?? "{}"}}}""" + "\n";
                await stream.WriteAsync(Encoding.UTF8.GetBytes(request), timeout.Token).ConfigureAwait(false);
                await stream.FlushAsync(timeout.Token).ConfigureAwait(false);

                var line = await ReadLineAsync(stream, timeout.Token).ConfigureAwait(false);

                if (line is null)
                {
                    return new BackgroundAnswer(BackgroundAnswerOutcome.NoAnswer, null, "The connection closed without an answer.", server);
                }

                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;

                if (root.TryGetProperty("result", out var result))
                {
                    return new BackgroundAnswer(BackgroundAnswerOutcome.Answered, result.GetRawText(), null, server);
                }

                var sentence = root.TryGetProperty("error", out var refusal) && refusal.TryGetProperty("message", out var message)
                    ? message.GetString()
                    : "The answer carried neither a result nor an error.";

                return new BackgroundAnswer(BackgroundAnswerOutcome.Refused, null, sentence, server);
            }
            catch (OperationCanceledException)
            {
                return new BackgroundAnswer(BackgroundAnswerOutcome.NoAnswer, null, string.Create(CultureInfo.InvariantCulture, $"No answer came within {bound.TotalSeconds:0.#} s."), server);
            }
            catch (Exception failure) when (failure is IOException or JsonException)
            {
                return new BackgroundAnswer(BackgroundAnswerOutcome.NoAnswer, null, failure.Message, server);
            }
        }
    }

    /// <summary>
    /// The answer's one line without its newline, or <see langword="null"/> when the connection closed with
    /// nothing. It is read in buffers, because nothing follows the line on the connection.
    /// </summary>
    private static async Task<string?> ReadLineAsync(Stream stream, CancellationToken cancellationToken)
    {
        var line = new ArrayBufferWriter<byte>();
        var buffer = new byte[ReadBufferBytes];

        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);

            if (read is 0)
            {
                return line.WrittenCount is 0 ? null : Encoding.UTF8.GetString(line.WrittenSpan);
            }

            var newline = Array.IndexOf(buffer, (byte)'\n', 0, read);

            line.Write(buffer.AsSpan(0, newline < 0 ? read : newline));

            if (newline >= 0)
            {
                return Encoding.UTF8.GetString(line.WrittenSpan);
            }
        }
    }
}
