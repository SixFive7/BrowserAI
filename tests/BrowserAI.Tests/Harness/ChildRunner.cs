// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections;
using System.Text;
using BrowserAI.Interop;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Runs a child to its end through the product's launcher, and returns how it ended and what it
/// wrote.
/// </summary>
/// <remarks>
/// <para>
/// The launcher and not <c>Process.Start</c>: the redirected streams of a
/// <c>System.Diagnostics.Process</c> are synchronous, so every read parks a pool thread for as long
/// as the child is quiet. <c>JobLauncher</c> reads through overlapped pipes, which park none.
/// </para>
/// <para>
/// The child runs outside any job, because it is awaited and not contained, and some leave a
/// process behind on purpose, as an installer leaves the app it installed.
/// </para>
/// <para>
/// Its standard input is closed at once, or after the text the caller gives. The launcher gives
/// every child a pipe, and a child that reads an open one waits for ever.
/// </para>
/// </remarks>
internal static class ChildRunner
{
    internal sealed record Result(int? ExitCode, string StandardOutput, string StandardError)
    {
        public bool Exited => ExitCode is not null;
    }

    /// <summary>Runs a child to its end.</summary>
    /// <param name="command">
    /// The executable: a full path, or a name that is looked up on <c>PATH</c>, with or without
    /// <c>.exe</c>.
    /// </param>
    /// <param name="arguments">Its arguments, each passed whole.</param>
    /// <param name="workingDirectory">Its working directory. It is never inherited.</param>
    /// <param name="patience">
    /// A hang detector. After it the child is ended, and the result has no exit code.
    /// </param>
    /// <param name="changes">
    /// Variables to set on top of this process's own. A <see langword="null"/> value removes one.
    /// </param>
    /// <param name="standardInput">
    /// What to write to its standard input before closing it, or <see langword="null"/> for
    /// nothing.
    /// </param>
    /// <param name="encoding">
    /// What its output is read in, or <see langword="null"/> for the console's encoding, which is
    /// also what <c>Process</c> uses.
    /// </param>
    public static async Task<Result> RunAsync(
        string command,
        IEnumerable<string> arguments,
        string workingDirectory,
        TimeSpan patience,
        IReadOnlyDictionary<string, string?>? changes = null,
        string? standardInput = null,
        Encoding? encoding = null)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        SuiteRings.HoldACommand(command);

        using var process = await JobLauncher.StartOutsideAnyJob(Resolve(command), [.. arguments], workingDirectory, EnvironmentWith(changes));

        // Outside a job object nothing ends it when this run is killed. The record names it for the
        // next run.
        await SpawnRecord.AddAsync(process.Id);

        var reading = encoding ?? Console.OutputEncoding;
        var said = new StringBuilder();
        var complained = new StringBuilder();
        var output = ReadAllAsync(process.StandardOutput, reading, said);
        var error = ReadAllAsync(process.StandardError, reading, complained);

        try
        {
            if (standardInput is not null)
            {
                await process.StandardInput.WriteAsync(new UTF8Encoding(false).GetBytes(standardInput));
                await process.StandardInput.FlushAsync();
            }
        }
        catch (IOException)
        {
            // The child ended without reading its input. Its exit code below says how.
        }
        finally
        {
            await process.StandardInput.DisposeAsync();
        }

        var exited = await process.WaitForExitAsync(patience);

        if (!exited)
        {
            _ = process.TryTerminate();
            _ = await process.WaitForExitAsync(patience);
        }

        // A reader ends when the last writer of its pipe is gone, which a process the child left
        // behind can put off. After the patience, what was read so far is returned.
        var standardOutput = await Bounded(output, said, patience);
        var standardError = await Bounded(error, complained, patience);

        return new Result(exited ? process.TryReadExitCode() : null, standardOutput, standardError);
    }

    /// <summary>
    /// The full path the launcher needs, from a full path or a name on <c>PATH</c>.
    /// </summary>
    public static string Resolve(string command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);

        if (Path.IsPathFullyQualified(command))
        {
            return command;
        }

        var name = Path.HasExtension(command) ? command : command + ".exe";

        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory.Trim('"'), name);

            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException($"'{command}' is on no directory of PATH.", name);
    }

    /// <summary>
    /// This process's environment with some variables changed. A <see langword="null"/> value
    /// removes one.
    /// </summary>
    public static Dictionary<string, string> EnvironmentWith(IReadOnlyDictionary<string, string?>? changes)
    {
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string name && entry.Value is string value)
            {
                environment[name] = value;
            }
        }

        foreach (var (name, value) in changes ?? new Dictionary<string, string?>())
        {
            if (value is null)
            {
                _ = environment.Remove(name);
            }
            else
            {
                environment[name] = value;
            }
        }

        return environment;
    }

    private static async Task ReadAllAsync(Stream stream, Encoding encoding, StringBuilder into)
    {
        try
        {
            using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
            var buffer = new char[4096];
            int read;

            while ((read = await reader.ReadAsync(buffer)) > 0)
            {
                lock (into)
                {
                    _ = into.Append(buffer, 0, read);
                }
            }
        }
        catch (IOException)
        {
            // A pipe that breaks during the read is an end like any other.
        }
    }

    private static async Task<string> Bounded(Task reading, StringBuilder text, TimeSpan patience)
    {
        var ended = true;

        try
        {
            await reading.WaitAsync(patience);
        }
        catch (TimeoutException)
        {
            ended = false;
        }

        lock (text)
        {
            return ended
                ? text.ToString()
                : text + $"<the stream did not end within {patience}: something the child started still holds it>";
        }
    }
}
