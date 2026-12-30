// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json;

namespace BrowserAI.Tests;

/// <summary>
/// The version of each upstream that the build took in is the version somebody reviewed, as
/// <c>upstream/upstream-review.json</c> records it.
/// </summary>
/// <remarks>
/// A red test here is never repaired by editing that file. It means that a version nobody reviewed
/// came in, and the repair is <c>internals/upstream-review.md</c>. The golden snapshots catch a
/// surface that moved; this catches a version that moved behind the same surface.
/// </remarks>
internal sealed class UpstreamReviewTests
{
    /// <summary>The upstream whose package the four golden snapshots are taken from.</summary>
    private const string SnapshotOwner = "@playwright/mcp";

    [Test]
    public async Task EveryReviewedVersionEqualsTheVersionTheBuildResolved()
    {
        var mismatches = new List<string>();

        foreach (var upstream in await UpstreamsAsync())
        {
            var resolved = await ResolveAsync(upstream.Name);

            if (resolved != upstream.Reviewed)
            {
                mismatches.Add($"{upstream.Name}: reviewed {upstream.Reviewed}, the build has {resolved ?? "none"}");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, mismatches)).IsEmpty();
    }

    [Test]
    public async Task EveryEntryHasADateAndSaysWhatTheNextReviewerNeeds()
    {
        var defective = new List<string>();

        foreach (var upstream in await UpstreamsAsync())
        {
            if (upstream.Notes.Count is 0 || upstream.Notes.Any(string.IsNullOrWhiteSpace))
            {
                defective.Add($"{upstream.Name}: no notes, or an empty one");
            }

            if (!DateOnly.TryParseExact(upstream.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                defective.Add($"{upstream.Name}: the date '{upstream.Date}' is not written as year-month-day");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, defective)).IsEmpty();
    }

    /// <summary>
    /// An upstream in one file and not in the other moves unwatched, or is watched and never reviewed. And the version that
    /// the daily check calls reviewed is the one of the review, or the check compares upstream with something else.
    /// </summary>
    [Test]
    public async Task TheReviewedUpstreamsAreTheOnesTheDriftCheckResolves()
    {
        using var drift = JsonDocument.Parse(await ReadAsync("upstream/check.json"));

        var watched = drift.RootElement.GetProperty("resolved").EnumerateObject().Select(static upstream => $"{upstream.Name} {upstream.Value.GetProperty("reviewed").GetString()}").Order(StringComparer.Ordinal);
        var reviewed = (await UpstreamsAsync()).Select(static upstream => $"{upstream.Name} {upstream.Reviewed}").Order(StringComparer.Ordinal);

        await Assert.That(string.Join(", ", reviewed)).IsEqualTo(string.Join(", ", watched));
    }

    /// <summary>A review that looked at three of the four snapshots looks complete, so each of them is answered by name.</summary>
    [Test]
    public async Task TheReviewOfPlaywrightAnswersEveryGoldenSnapshotByName()
    {
        var golden = new DirectoryInfo(Path.Combine(RepositoryLayout.Root.FullName, "upstream", "snapshots"))
            .EnumerateFiles()
            .Select(file => file.Name)
            .Order(StringComparer.Ordinal)
            .ToList();

        using var review = JsonDocument.Parse(await ReadAsync("upstream/upstream-review.json"));

        var answers = review.RootElement.GetProperty("upstreams").GetProperty(SnapshotOwner).GetProperty("snapshots").EnumerateObject()
            .ToDictionary(answer => answer.Name, answer => answer.Value.GetString() ?? string.Empty, StringComparer.Ordinal);

        await Assert.That(golden.Count).IsEqualTo(4);
        await Assert.That(string.Join(", ", answers.Keys.Order(StringComparer.Ordinal))).IsEqualTo(string.Join(", ", golden));

        var unclear = answers
            .Where(answer => !answer.Value.StartsWith("unchanged", StringComparison.Ordinal) && !IsChangedAndSaysHow(answer.Value))
            .Select(answer => $"{answer.Key}: '{answer.Value}'");

        await Assert.That(string.Join(Environment.NewLine, unclear)).IsEmpty()
            .Because("an answer opens with 'unchanged', or with 'changed' and what changed");
        await Assert.That(IsChangedAndSaysHow("changed")).IsFalse();
    }

    private static bool IsChangedAndSaysHow(string answer) =>
        answer.StartsWith("changed", StringComparison.Ordinal) && answer.Length > "changed".Length + 20;

    private static async Task<string?> ResolveAsync(string upstream) => upstream switch
    {
        SnapshotOwner or "playwright-core" => await ResolvedVersions.FromPayloadLockAsync(upstream),
        "node" => await ResolvedVersions.FromSnapshotProvenanceAsync("node"),
        "RegisterAI" => await ResolvedVersions.FromRegisterAiStampAsync(),
        _ => await ResolvedVersions.FromNuGetLocksAsync(upstream),
    };

    private static async Task<List<Upstream>> UpstreamsAsync()
    {
        using var review = JsonDocument.Parse(await ReadAsync("upstream/upstream-review.json"));

        return
        [
            .. from entry in review.RootElement.GetProperty("upstreams").EnumerateObject()
               select new Upstream(
                   entry.Name,
                   entry.Value.GetProperty("reviewed").GetString(),
                   entry.Value.GetProperty("date").GetString(),
                   [.. entry.Value.GetProperty("notes").EnumerateArray().Select(note => note.GetString() ?? string.Empty)]),
        ];
    }

    private static Task<string> ReadAsync(string name) => File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, name));

    private sealed record Upstream(string Name, string? Reviewed, string? Date, IReadOnlyList<string> Notes);
}
