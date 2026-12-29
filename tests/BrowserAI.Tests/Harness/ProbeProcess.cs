// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;

namespace BrowserAI.Tests.Harness;

/// <summary>Runs <c>BrowserAI.TestProbe.exe</c> and reports what it did.</summary>
internal static class ProbeProcess
{
    private static readonly string ExecutablePath =
        Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");

    internal readonly record struct Result(int ExitCode, string StandardOutput, string StandardError);

    public static Task<Result> RunAsync(params string[] arguments) =>
        RunInAsync(AppContext.BaseDirectory, arguments);

    /// <summary>
    /// Runs the probe to completion in a working directory of the caller's choice. What a
    /// relative path means depends on it, and changing the test host's own would reach every
    /// test that runs at the same time.
    /// </summary>
    public static async Task<Result> RunInAsync(string workingDirectory, params string[] arguments)
    {
        // Read as UTF-8: console output is otherwise decoded with the OEM code page.
        var run = await ChildRunner.RunAsync(
            ExecutablePath,
            arguments,
            workingDirectory,
            TestDefaults.ProcessHang,
            encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        return run.ExitCode is { } exitCode
            ? new Result(exitCode, run.StandardOutput, run.StandardError)
            : throw new TimeoutException(
                $"The probe '{string.Join(' ', arguments)}' did not exit within {TestDefaults.ProcessHang} and was terminated. It said: {run.StandardOutput}{run.StandardError}");
    }

    /// <summary>Everything the process logs under a scratch root hold.</summary>
    public static async Task<string> ReadProcessLogAsync(string root)
    {
        var directory = Path.Combine(root, "logs");

        if (!Directory.Exists(directory))
        {
            return string.Empty;
        }

        var builder = new StringBuilder();

        foreach (var file in Directory.EnumerateFiles(directory, "browserai-*.log").Order(StringComparer.Ordinal))
        {
            // Shared for writing, because a process may still be logging to it.
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
            using var reader = new StreamReader(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            _ = builder.Append(await reader.ReadToEndAsync());
        }

        return builder.ToString();
    }
}
