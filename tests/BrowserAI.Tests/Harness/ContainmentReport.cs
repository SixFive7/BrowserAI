// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// What a containment test says about the <c>job-launcher</c> probe's report when it fails: the
/// processes counted as escaped, and where the report is kept.
/// </summary>
/// <remarks>
/// The report is in the test's scratch folder, which the run removes, so a failing test first
/// copies it to <c>.work\containment-reports\</c>. The suite's clean-up takes only what is under
/// <c>.work\test-scratch</c>.
/// </remarks>
internal static class ContainmentReport
{
    /// <summary>
    /// Where a failing test keeps the launcher's report: a path that no other test or run writes.
    /// </summary>
    public static string KeptPathFor(string label) =>
        Path.Combine(
            RepositoryLayout.Root.FullName,
            ".work",
            "containment-reports",
            $"{label}-{DateTimeOffset.UtcNow.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture)}-{Guid.NewGuid():N}.json");

    /// <summary>
    /// The processes the launcher counted as escaped, with their identity and image path, for the
    /// failure message.
    /// </summary>
    public static string EscapeesIn(JsonArray walk, string kept)
    {
        ArgumentNullException.ThrowIfNull(walk);

        var counted = walk
            .Where(row => (string?)row!["verdict"] is "Queried" && (bool?)row["inOurJob"] is false)
            .ToList();

        var text = new StringBuilder().Append(CultureInfo.InvariantCulture, $"the launcher counted {counted.Count} walked process(es) outside its job:");

        foreach (var row in counted)
        {
            _ = text.AppendLine().Append(
                CultureInfo.InvariantCulture,
                $"  pid {(int)row!["pid"]!}, created {(long)row["createdFileTime"]!}, parent {(int)row["parentPid"]!}, depth {(int)row["depth"]!}, in any job {(bool?)row["inAnyJob"]}: {(string?)row["imagePath"] ?? "<no image path>"}");

            _ = text.AppendLine().Append("    ").Append(row.ToJsonString());
        }

        return text.AppendLine().Append(Kept(kept)).ToString();
    }

    /// <summary>The sentence a failure message ends with.</summary>
    public static string Kept(string kept) =>
        $"The launcher's report is copied to '{kept}' when this arm fails.";

    /// <summary>
    /// Copies the launcher's report to where the failure message says it is kept. It never throws,
    /// because the test's own failure is on its way out.
    /// </summary>
    public static async Task KeepAsync(string report, string kept)
    {
        try
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
            await File.WriteAllBytesAsync(kept, await File.ReadAllBytesAsync(report));
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // The test's own failure is the one that counts.
        }
    }
}
