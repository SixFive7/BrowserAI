// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Text.Json.Nodes;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Reads what a probe wrote without racing the write. The probe renames its report into
/// place, so it is whole or absent, but something else on the machine can hold a new file
/// for a moment. So a read that fails is tried again, with the file shared for writing and
/// for deleting.
/// </summary>
internal static class ProbeReport
{
    /// <summary>Waits for a probe's report and parses it.</summary>
    /// <param name="path">The report.</param>
    /// <param name="patience">How long to wait at most.</param>
    /// <param name="ended">
    /// What the probe left when it has ended, or <see langword="null"/> while it runs. With it the wait is over as
    /// soon as nobody is left to write the report, and the failure has the probe's own words.
    /// </param>
    public static async Task<JsonNode> ReadAsync(string path, TimeSpan patience, Func<Task<string?>>? ended = null)
    {
        var clock = Stopwatch.StartNew();
        var lastFailure = "it never appeared";
        string? last = null;

        while (true)
        {
            // Asked before the read, because a probe can write its report and end in between.
            var left = ended is null ? null : await ended();

            try
            {
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
                using var reader = new StreamReader(stream);

                if (JsonNode.Parse(await reader.ReadToEndAsync()) is { } parsed)
                {
                    Patience.WaitedFor($"the report {Path.GetFileName(path)} of a probe", clock.Elapsed);
                    return parsed;
                }

                lastFailure = "it parsed as JSON null";
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                // Absent, half written, or held for a moment by another program. All three pass.
                lastFailure = failure.Message;
            }

            // Read once more after the probe was seen to have ended: something else can hold a new file for a moment.
            if (left is not null && last is not null && !File.Exists(path))
            {
                throw new InvalidOperationException($"The probe ended without its report '{path}'. {left}");
            }

            last = left;

            if (clock.Elapsed > patience)
            {
                throw new TimeoutException($"{Patience.RanOut($"the report {path} of a probe", clock.Elapsed, patience)}: {lastFailure}");
            }

            await Task.Delay(10);
        }
    }

    /// <summary>Reads a report's text once, or <see langword="null"/> while it is absent or held.</summary>
    public static async Task<string?> TryReadTextAsync(string path)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
            using var reader = new StreamReader(stream);

            return await reader.ReadToEndAsync();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static async Task<IReadOnlyList<JsonNode>> ReadAllAsync(IEnumerable<string> paths, TimeSpan patience)
    {
        var reports = new List<JsonNode>();

        foreach (var path in paths)
        {
            reports.Add(await ReadAsync(path, patience));
        }

        return reports;
    }
}
