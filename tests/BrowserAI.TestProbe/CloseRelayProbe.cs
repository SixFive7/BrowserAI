// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Threading.Channels;

namespace BrowserAI.TestProbe;

/// <summary>
/// Stands between BrowserAI and a real <c>@playwright/mcp</c> child and holds the child's
/// <c>browser_close</c> back until a file appears, so that a test can have a slow close.
/// </summary>
/// <remarks>
/// A real browser closes in a few hundred milliseconds, too fast to land a resume inside it on every run.
/// Every other frame passes byte for byte in both directions. When its own stdin closes it closes the
/// child's, which <c>@playwright/mcp</c> takes as the end of the session, drops a close it still holds,
/// and exits with the child's exit code. It runs inside the session's own job in place of
/// <c>node.exe</c>, and the child it starts joins that job.
/// </remarks>
internal static class CloseRelayProbe
{
    /// <summary>What a held request carries: the tool's name as JSON spells it.</summary>
    private const string HeldTool = "\"browser_close\"";

    /// <summary>How often a held close looks for its release file.</summary>
    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(20);

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Starts the child and relays until it has gone. A close waits until <paramref name="releaseFile"/>
    /// exists. Answers the child's exit code.
    /// </summary>
    public static async Task<int> RelayAsync(string releaseFile, string command, string[] arguments)
    {
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string name && entry.Value is string value)
            {
                environment[name] = value;
            }
        }

        using var child = await global::BrowserAI.Interop.JobLauncher.StartOutsideAnyJob(command, arguments, Environment.CurrentDirectory, environment);
        using var channel = global::BrowserAI.Protocol.StdioChannel.OpenStandardStreams();

        var down = CopyAsync(child.StandardOutput, channel.Output);
        var errors = CopyToStandardErrorAsync(child.StandardError);

        var lines = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        var reading = ReadAsync(channel.Input, lines.Writer);

        var toChild = child.StandardInput;

        try
        {
            await foreach (var line in lines.Reader.ReadAllAsync())
            {
                if (line.Contains(HeldTool, StringComparison.Ordinal) && !await WaitForTheReleaseAsync(releaseFile, lines.Reader))
                {
                    break;
                }

                await toChild.WriteAsync(Utf8NoBom.GetBytes(line + "\n"));
                await toChild.FlushAsync();
            }
        }
        catch (IOException)
        {
            // The child went first; its exit below is the report.
        }

        try
        {
            await toChild.DisposeAsync();
        }
        catch (IOException)
        {
            // Already closed by the child's exit.
        }

        _ = await child.WaitForExitAsync(Timeout.InfiniteTimeSpan);
        await down;
        await errors;

        return child.TryReadExitCode() ?? 1;
    }

    private static async Task CopyToStandardErrorAsync(Stream from)
    {
        // Console's handle, and not a logger: what is under test is the pipe.
#pragma warning disable CA2000 // The pump disposes the stream it wraps.
        await using var error = global::BrowserAI.Protocol.StdioChannel.PumpWrites(Console.OpenStandardError());
#pragma warning restore CA2000
        await CopyAsync(from, error);
    }

    private static async Task ReadAsync(Stream input, ChannelWriter<string> lines)
    {
        try
        {
            using var reader = new StreamReader(input, Utf8NoBom, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);

            while (await reader.ReadLineAsync() is { } line)
            {
                _ = lines.TryWrite(line);
            }
        }
        catch (IOException)
        {
            // A pipe that broke is an end of input like any other.
        }
        finally
        {
            _ = lines.TryComplete();
        }
    }

    /// <summary>Waits until the release file exists. Answers false when this process's stdin ended first.</summary>
    private static async Task<bool> WaitForTheReleaseAsync(string releaseFile, ChannelReader<string> lines)
    {
        while (!File.Exists(releaseFile))
        {
            if (lines.Completion.IsCompleted)
            {
                return false;
            }

            await Task.Delay(Look);
        }

        return true;
    }

    private static async Task CopyAsync(Stream from, Stream to)
    {
        var buffer = new byte[64 * 1024];

        try
        {
            while (await from.ReadAsync(buffer) is var read and > 0)
            {
                await to.WriteAsync(buffer.AsMemory(0, read));
                await to.FlushAsync();
            }
        }
        catch (IOException)
        {
            // Either end going away is how a copy ends.
        }
    }
}
