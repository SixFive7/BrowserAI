// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// One process's own records out of the process log that every BrowserAI on the machine
/// shares. A record is on disk once it is logged; stderr goes through a queue that is lost
/// when the process is terminated, so a test that says "the product logged this" reads here.
/// </summary>
/// <remarks>
/// Selected by pid and creation time together: the log is kept for thirty days, and in that
/// time Windows gives a pid to another process.
/// </remarks>
internal static class ProcessLogRecords
{
    /// <summary>Every record the process wrote, or an empty string.</summary>
    public static async Task<string> ForAsync(int processId, long createdFileTime) =>
        await InAsync(BrowserAiPaths.Real.LogDirectory, processId, createdFileTime);

    /// <summary>
    /// The same, read only from the files for the UTC day the process was created or later,
    /// which are the only ones it can have written to. For a poll: the whole log can be
    /// hundreds of megabytes.
    /// </summary>
    public static async Task<string> SinceItsCreationAsync(int processId, long createdFileTime) =>
        await InAsync(BrowserAiPaths.Real.LogDirectory, processId, createdFileTime, FilesFrom(createdFileTime));

    /// <summary>
    /// Accepts the log files a process created at <paramref name="createdFileTime"/> can have
    /// written to, and every file whose name carries no day.
    /// </summary>
    public static Func<string, bool> FilesFrom(long createdFileTime)
    {
        var day = DateTime.FromFileTimeUtc(createdFileTime).ToString("yyyyMMdd", CultureInfo.InvariantCulture);

        return file => !NamedForADayBefore(file, day);
    }

    /// <summary>Whether a log file's name carries a UTC day before <paramref name="day"/>, spelled <c>yyyyMMdd</c>.</summary>
    private static bool NamedForADayBefore(string file, string day)
    {
        const string Prefix = "browserai-";
        var name = Path.GetFileName(file);

        if (name.Length < Prefix.Length + day.Length || !name.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var named = name.AsSpan(Prefix.Length, day.Length);

        foreach (var character in named)
        {
            if (!char.IsAsciiDigit(character))
            {
                return false;
            }
        }

        return named.CompareTo(day, StringComparison.Ordinal) < 0;
    }

    /// <summary>The same read against another log directory, for a test of this reader itself.</summary>
    public static async Task<string> InAsync(string directory, int processId, long createdFileTime, Func<string, bool>? reads = null)
    {
        if (!Directory.Exists(directory))
        {
            return string.Empty;
        }

        // The header FileLoggerProvider writes. The '@' keeps pid=1 from matching pid=1234, and
        // the two spaces at the end keep a creation time from matching a longer one.
        var marker = string.Create(CultureInfo.InvariantCulture, $"  pid={processId}@{createdFileTime}  ");
        var collected = new StringBuilder();

        foreach (var file in Directory.EnumerateFiles(directory, "browserai-*.log").Where(file => reads?.Invoke(file) ?? true).Order(StringComparer.Ordinal))
        {
            string text;

            try
            {
                // Shared for writing and deleting, because other BrowserAIs append to this file.
                await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
                using var reader = new StreamReader(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                text = await reader.ReadToEndAsync();
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // Rolled or removed since the listing. The records are in one of the other files.
                continue;
            }

            foreach (var line in text.Split('\n'))
            {
                if (line.Contains(marker, StringComparison.Ordinal))
                {
                    _ = collected.AppendLine(line.TrimEnd('\r'));
                }
            }
        }

        return collected.ToString();
    }
}
