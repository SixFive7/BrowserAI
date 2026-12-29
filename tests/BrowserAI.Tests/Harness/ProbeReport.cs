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
    public static async Task<JsonNode> ReadAsync(string path, TimeSpan patience)
    {
        var clock = Stopwatch.StartNew();
        var lastFailure = "it never appeared";

        while (clock.Elapsed < patience)
        {
            try
            {
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
                using var reader = new StreamReader(stream);

                if (JsonNode.Parse(await reader.ReadToEndAsync()) is { } parsed)
                {
                    return parsed;
                }

                lastFailure = "it parsed as JSON null";
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                // Absent, half written, or held for a moment by another program. All three pass.
                lastFailure = failure.Message;
            }

            await Task.Delay(10);
        }

        throw new TimeoutException($"'{path}' was not readable within {patience}: {lastFailure}");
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
