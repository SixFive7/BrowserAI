// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrowserAI.Hosting;

namespace BrowserAI.Tests.Harness;

/// <summary>What a run is, judged from what it read of the cut.</summary>
internal enum CutVerdict
{
    /// <summary>The commit, the tag or a file of the cut could not be read, so nothing is judged.</summary>
    NotEstablished,

    /// <summary>At least one thing a cut has to be is not so, which every ordinary run is.</summary>
    NotACut,

    /// <summary>The stamped, sealed and tagged commit, with every binary built and packed from it.</summary>
    Cut,
}

/// <summary>
/// The cut a run gates: what the run reads of it, what keeps it from being one, and the row
/// of the coverage block that names it.
/// </summary>
/// <remarks>
/// <para>
/// <b>The maintainer's 146, in his words of 2026-10-13 verbatim: <i>"146 your
/// recommendation"</i></b>: the arm that fails a release run away from the cut
/// (<c>ReleaseCutTests</c>), and this row later. The arm says nothing in a green run, so six
/// green logs of a release gate did not say which tag, version and commit they had gated.
/// Moved here from <c>ReleaseCutTests</c> with the row, 2026-12-25, and judged as before.
/// </para>
/// <para>
/// <b>One reading, rendered twice</b>, the way <see cref="PublishedSlice.Measure"/> is by the
/// <c>publish freshness</c> row and its guard: <see cref="ReadingAsync"/> is taken once in a
/// process, <see cref="Problems"/> is what the arm fails a release run with, and
/// <see cref="Judge"/> spells the row <see cref="CutState"/> exactly when there are none.
/// Nothing in a session moves the commit, the tag or a published file, and reading both
/// binaries and the package again for every block an arm renders would cost seconds each.
/// </para>
/// <para>
/// <b>The working tree is part of it since 2026-12-26</b>, because a commit names what was
/// tested only while nothing beside it was. It is read as the run finds it: a change that was
/// built in and taken out again before the run is in the binaries and not in this reading.
/// </para>
/// </remarks>
internal static partial class ReleaseCut
{
    /// <summary>The row's name in the block.</summary>
    public const string Title = "release cut";

    /// <summary>What the row says of a run at the cut.</summary>
    public const string CutState = "THE CUT";

    /// <summary>What the row says of every other run.</summary>
    public const string NotACutState = "NOT A CUT";

    /// <summary>What the row says when it could not be read.</summary>
    public const string NotEstablishedState = "NOT ESTABLISHED";

    private static readonly Lazy<Task<CutReading>> Live = new(MeasureAsync);

    /// <summary>How many uncommitted paths a problem names.</summary>
    private const int PathsNamed = 5;

    /// <summary>The one executable, as an entry inside a full package.</summary>
    private const string PackedExecutable = "lib/app/BrowserAI.exe";

    /// <summary>The changelog at the repository's root.</summary>
    internal static string ChangelogPath { get; } = Path.Combine(RepositoryLayout.Root.FullName, "CHANGELOG.md");

    /// <summary>The daily drift check, whose stamp is the day the dependencies were read.</summary>
    private static string DriftCheckPath { get; } = Path.Combine(RepositoryLayout.Root.FullName, "drift-check.json");

    /// <summary>The release publish's executable, which the full package is packed from.</summary>
    private static string ReleaseExecutable { get; } = Path.Combine(ReleaseLayout.ReleasePublish, "BrowserAI.exe");

    /// <summary>What this run read of the cut, taken once.</summary>
    /// <returns>The reading. Never throws.</returns>
    public static Task<CutReading> ReadingAsync() => Live.Value;

    /// <summary>This run's row.</summary>
    /// <returns>The row, without its line end.</returns>
    public static async Task<string> CoverageRowAsync() => RowFor(await ReadingAsync());

    /// <summary>What a reading is.</summary>
    /// <param name="reading">The reading.</param>
    /// <returns>The verdict: the cut exactly when <see cref="Problems"/> finds nothing.</returns>
    public static CutVerdict Judge(CutReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);

        return reading.Unread is not null
            ? CutVerdict.NotEstablished
            : Problems(reading).Count is 0 ? CutVerdict.Cut : CutVerdict.NotACut;
    }

    /// <summary>The word for a verdict.</summary>
    /// <param name="verdict">The verdict.</param>
    /// <returns>The word.</returns>
    public static string StateWord(CutVerdict verdict) => verdict switch
    {
        CutVerdict.Cut => CutState,
        CutVerdict.NotACut => NotACutState,
        _ => NotEstablishedState,
    };

    /// <summary>One reading as the block's row: the tag, the version the test host was built as and the commit, in every state that has them.</summary>
    /// <param name="reading">The reading.</param>
    /// <returns>The row.</returns>
    public static string RowFor(CutReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);

        var verdict = Judge(reading);
        var row = "  " + Title.PadRight(20) + StateWord(verdict) + "  ";

        if (reading.Unread is { } unread)
        {
            return row + unread + "; this test host was built as " + reading.TestHostVersion;
        }

        var problems = Problems(reading).Count;
        var tree = reading.Uncommitted switch
        {
            null => "with a working tree git did not describe",
            { Count: 0 } => "with nothing uncommitted",
            { Count: 1 } => "with 1 uncommitted change",
            var changed => string.Create(CultureInfo.InvariantCulture, $"with {changed.Count} uncommitted changes"),
        };
        var where = $"{reading.TagAtHead ?? "no tag"} at {reading.Commit} {tree}, this test host built as {reading.TestHostVersion}";

        return verdict is CutVerdict.Cut
            ? row + where + ", the slice, the release publish and the full package all of it"
            : row + where + string.Create(CultureInfo.InvariantCulture, $"; {problems} of the things a cut has to be {(problems is 1 ? "is" : "are")} not so, which fails a release run and no other");
    }

    /// <summary>What keeps a reading from being the cut a release run gates, one sentence each.</summary>
    /// <param name="reading">What the run read.</param>
    /// <returns>The problems, in the order the running order would meet them; none for the cut.</returns>
    internal static List<string> Problems(CutReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);

        if (reading.Unread is { } unread)
        {
            return [$"This run could not read the cut it gates: {unread}."];
        }

        if (reading.NewestVersion is not { } version)
        {
            return ["CHANGELOG.md holds no dated section, so nothing has been stamped for a release run to gate."];
        }

        var problems = new List<string>();
        var tag = "v" + version;

        if (reading.TagAtHead is null)
        {
            problems.Add(
                $"No tag is exactly at HEAD, so this release run gates a commit no release is cut from. internals/RELEASING.md's running order stamps the changelog with build/Get-ReleaseNotes.ps1 -StampVersion, seals the section in the same commit and tags that commit before the publishes and the six runs. The newest dated section here is [{version}], whose tag would be {tag}.");
        }
        else if (!string.Equals(reading.TagAtHead, tag, StringComparison.Ordinal))
        {
            problems.Add($"The tag exactly at HEAD is {reading.TagAtHead} and the newest dated section of CHANGELOG.md is [{version}], so the stamp and the tag name two releases.");
        }

        if (reading.Uncommitted is not { } uncommitted)
        {
            problems.Add($"git did not say whether the working tree at {reading.Commit} holds a change, so what this run built and drove is not known to be that commit.");
        }
        else if (uncommitted.Count > 0)
        {
            problems.Add(
                $"The working tree holds {uncommitted.Count} uncommitted {(uncommitted.Count is 1 ? "change" : "changes")} beside {reading.Commit}, so this run gates files the tag does not hold: {string.Join(", ", uncommitted.Take(PathsNamed))}{(uncommitted.Count > PathsNamed ? " and more" : string.Empty)}. Commit them and make the cut again, or take them out, and build at the tagged commit.");
        }

        if (reading.UnreleasedEntries > 0)
        {
            problems.Add(
                $"'## [Unreleased]' holds {reading.UnreleasedEntries} {(reading.UnreleasedEntries is 1 ? "entry" : "entries")} at the cut, so {version} would ship them as not yet released. They landed after the stamp: make the cut again, so that they move under [{version}].");
        }

        if (!string.Equals(reading.NewestDate, reading.DriftCheckedOn, StringComparison.Ordinal))
        {
            problems.Add(
                $"[{version}] is dated {reading.NewestDate ?? "no day"} and drift-check.json was last taken on {reading.DriftCheckedOn ?? "no day it states"}, and both are the day of the cut. Take the drift check and then the stamp on one day, by the local clock.");
        }

        if (!IsVersion(reading.TestHostVersion, version))
        {
            problems.Add($"This test host was built as {reading.TestHostVersion} and the cut is {version}, so it was built before the tag. Build again at the tagged commit.");
        }

        AddBinary(problems, reading.Slice, version, "dotnet publish src/BrowserAI/BrowserAI.csproj -c Release -r win-x64 --self-contained");
        AddBinary(problems, reading.ReleasePublish, version, "pwsh -File build/New-Release.ps1");

        if (reading.ShippingPackageMismatch is { } mismatch)
        {
            problems.Add($"The full package that ships does not carry the release publish: {mismatch}. Delete the four files of the shipping feed and run pwsh -File build/New-Release.ps1 at the tagged commit.");
        }

        return problems;
    }

    /// <summary>Whether a binary carries a changelog as one run of its bytes.</summary>
    /// <param name="binary">The binary's bytes.</param>
    /// <param name="changelog">The changelog's bytes.</param>
    /// <returns>Whether it does.</returns>
    internal static bool Carries(byte[] binary, byte[] changelog) =>
        changelog.Length > 0 && binary.AsSpan().IndexOf(changelog) >= 0;

    /// <summary>One published binary's problems, said once each.</summary>
    /// <param name="problems">Where to add them.</param>
    /// <param name="binary">What was read of it.</param>
    /// <param name="version">The cut's version.</param>
    /// <param name="command">What makes it again.</param>
    private static void AddBinary(List<string> problems, BinaryReading binary, string version, string command)
    {
        if (binary.Version is not { } built)
        {
            problems.Add($"There is no {binary.What} at '{binary.Path}', which a release run drives or ships. Run {command} at the tagged commit.");
        }
        else if (!IsVersion(built, version))
        {
            problems.Add($"The {binary.What} at '{binary.Path}' was built as {built} and the cut is {version}, so it was built before the tag. Run {command} at the tagged commit.");
        }
        else if (!binary.CarriesTheChangelog)
        {
            problems.Add($"The {binary.What} at '{binary.Path}' does not carry this tree's CHANGELOG.md byte for byte, so its What is new page is not the stamped one. Run {command} after the stamp.");
        }
    }

    /// <summary>What this run can read of the cut it gates.</summary>
    /// <returns>The reading. Never throws: the block it is printed in is written when the session ends, where a throw is a red run that names no test.</returns>
    private static async Task<CutReading> MeasureAsync()
    {
        try
        {
            return await GitOracle.HeadAsync() is { } commit
                ? await MeasureAtAsync(commit)
                : CutReading.NotRead("git did not say which commit this run is at");
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or JsonException)
        {
            return CutReading.NotRead(failure.Message);
        }
    }

    /// <summary>The same, once git has named the commit.</summary>
    /// <param name="commit">The commit at HEAD.</param>
    /// <returns>The reading.</returns>
    private static async Task<CutReading> MeasureAtAsync(string commit)
    {
        var changelog = await File.ReadAllBytesAsync(ChangelogPath);
        var text = Encoding.UTF8.GetString(changelog);
        var (version, date) = NewestDated(text);
        var drift = JsonNode.Parse(await File.ReadAllTextAsync(DriftCheckPath))?["lastChecked"] is JsonValue stamp && stamp.TryGetValue<string>(out var day) ? day : null;
        var releasePublish = await BinaryAsync("release publish", ReleaseExecutable, changelog);
        var package = Path.Combine(ReleaseLayout.Directory, $"{ReleaseLayout.PackId}-{version}-full.nupkg");
        var mismatch = !File.Exists(package)
            ? $"there is no {Path.GetFileName(package)} in {ReleaseLayout.Directory}"
            : await ReleaseLayout.MismatchBetweenAsync(package, [(PackedExecutable, ReleaseExecutable)]);

        return new CutReading(
            commit,
            await GitOracle.TagExactlyAtHeadAsync(),
            await GitOracle.UncommittedAsync(),
            version,
            date,
            drift,
            UnreleasedEntries(text),
            BuildVersion.Current,
            await BinaryAsync("slice", PublishedSlice.Executable, changelog),
            releasePublish,
            mismatch);
    }

    /// <summary>What one published binary is: the version it was built as, and whether it carries the changelog.</summary>
    /// <param name="what">What the run calls it.</param>
    /// <param name="path">Where it is.</param>
    /// <param name="changelog">This tree's changelog, as bytes.</param>
    /// <returns>The reading; a binary that is not there carries no version.</returns>
    private static async Task<BinaryReading> BinaryAsync(string what, string path, byte[] changelog)
    {
        if (!File.Exists(path))
        {
            return new BinaryReading(what, path, null, CarriesTheChangelog: false);
        }

        var built = FileVersionInfo.GetVersionInfo(path).ProductVersion is { Length: > 0 } product ? product : "<none>";

        return new BinaryReading(what, path, built, Carries(await File.ReadAllBytesAsync(path), changelog));
    }

    /// <summary>Whether a binary's version is the cut's, build metadata after <c>+</c> left out.</summary>
    /// <param name="built">The version it reports.</param>
    /// <param name="version">The cut's version.</param>
    /// <returns>Whether they are one version.</returns>
    private static bool IsVersion(string built, string version) =>
        string.Equals(built.Split('+')[0], version, StringComparison.Ordinal);

    /// <summary>The newest dated section's version and date, the first such heading in the file.</summary>
    /// <param name="changelog">The whole changelog.</param>
    /// <returns>Both, or two nulls when the file holds no dated section.</returns>
    internal static (string? Version, string? Date) NewestDated(string changelog) =>
        DatedHeading().Match(changelog) is { Success: true } heading
            ? (heading.Groups["version"].Value, heading.Groups["date"].Value)
            : (null, null);

    /// <summary>How many entries <c>## [Unreleased]</c> holds, counted the way the stamp script counts them.</summary>
    /// <param name="changelog">The whole changelog.</param>
    /// <returns>The count; none when the heading is missing.</returns>
    private static int UnreleasedEntries(string changelog) =>
        UnreleasedSection().Match(changelog) is { Success: true } section ? EntryLine().Count(section.Groups["body"].Value) : 0;

    /// <summary>A dated section heading, <c>## [2.0.0] - 2026-10-13</c>, as <c>ChangelogTests</c> reads one.</summary>
    [GeneratedRegex(@"(?m)^\#\#[ \t]+\[(?<version>\d+\.\d+\.\d+(?:-[0-9A-Za-z][0-9A-Za-z.\-]*)?)\][ \t]+-[ \t]+(?<date>\d{4}-\d{2}-\d{2})[ \t]*\r?$")]
    private static partial Regex DatedHeading();

    /// <summary>The unreleased section, from its heading to the next section's, as the stamp script matches it.</summary>
    [GeneratedRegex(@"(?ms)^\#\#[ \t]+\[Unreleased\][ \t]*\r?$(?<body>.*?)(?=^\#\#[ \t]|\z)")]
    private static partial Regex UnreleasedSection();

    /// <summary>A changelog list item at the start of a line, as the stamp script counts one.</summary>
    [GeneratedRegex(@"(?m)^[ \t]*[-*][ \t]+\S")]
    private static partial Regex EntryLine();
}

/// <summary>What a release run reads of the cut it gates.</summary>
/// <param name="Commit">The commit at HEAD, or empty when nothing could be read.</param>
/// <param name="TagAtHead">The tag exactly at HEAD, or <see langword="null"/>.</param>
/// <param name="Uncommitted">What the working tree holds that the commit does not, or <see langword="null"/> when git did not say.</param>
/// <param name="NewestVersion">The newest dated section's version, or <see langword="null"/> when there is none.</param>
/// <param name="NewestDate">The date that section's heading gives.</param>
/// <param name="DriftCheckedOn">The day <c>drift-check.json</c> was last taken, its <c>lastChecked</c>.</param>
/// <param name="UnreleasedEntries">How many entries <c>## [Unreleased]</c> holds.</param>
/// <param name="TestHostVersion">The version this test host was built as.</param>
/// <param name="Slice">The published slice the slice arms drive.</param>
/// <param name="ReleasePublish">The release publish the full package and the suite's installer are packed from.</param>
/// <param name="ShippingPackageMismatch">Why the full package that ships does not carry the release publish, or <see langword="null"/> when it does.</param>
/// <param name="Unread">Why none of it could be read, or <see langword="null"/> when it was.</param>
internal sealed record CutReading(
    string Commit,
    string? TagAtHead,
    IReadOnlyList<string>? Uncommitted,
    string? NewestVersion,
    string? NewestDate,
    string? DriftCheckedOn,
    int UnreleasedEntries,
    string TestHostVersion,
    BinaryReading Slice,
    BinaryReading ReleasePublish,
    string? ShippingPackageMismatch,
    string? Unread = null)
{
    /// <summary>A reading that could not be taken.</summary>
    /// <param name="why">Why, as the middle of a sentence.</param>
    /// <returns>The reading.</returns>
    public static CutReading NotRead(string why) =>
        new(string.Empty, null, null, null, null, null, 0, BuildVersion.Current, new BinaryReading("slice", string.Empty, null, false), new BinaryReading("release publish", string.Empty, null, false), null, why);
}

/// <summary>One published binary a release run drives or ships.</summary>
/// <param name="What">What the run calls it.</param>
/// <param name="Path">Where it is.</param>
/// <param name="Version">The version it was built as, or <see langword="null"/> when it is not there.</param>
/// <param name="CarriesTheChangelog">Whether it carries this tree's <c>CHANGELOG.md</c> byte for byte.</param>
internal sealed record BinaryReading(string What, string Path, string? Version, bool CarriesTheChangelog);
