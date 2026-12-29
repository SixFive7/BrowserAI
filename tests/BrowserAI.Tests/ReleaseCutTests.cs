// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.App.Page;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A release run tests the commit a release is cut from, stamped, sealed and tagged, and the
/// program built from it, with the version and the changelog that ship.
/// </summary>
/// <remarks>
/// The order of a release is a sequence of commands, and a run can read only the state they leave.
/// In a release run that state is judged here, and the coverage block prints the same reading
/// (<see cref="ReleaseCut"/>). An ordinary run is no release, so it judges readings it builds
/// itself. It cannot see whether the tag is pushed, how many release runs there were, or whether
/// the lookups behind the drift check were really made.
/// </remarks>
internal sealed class ReleaseCutTests
{
    /// <summary>The version a build of any commit but the tagged one derives.</summary>
    private const string Development = "1.1.1-alpha.0.430";

    /// <summary>A cut as a release run reads it, with nothing wrong with it.</summary>
    internal static CutReading TheCut { get; } = new(
        Commit: "0123456789abcdef0123456789abcdef01234567",
        TagAtHead: "v2.0.0",
        Uncommitted: [],
        NewestVersion: "2.0.0",
        NewestDate: "2026-10-13",
        DriftCheckedOn: "2026-10-13",
        UnreleasedEntries: 0,
        TestHostVersion: "2.0.0",
        Slice: new BinaryReading("slice", "BrowserAI.exe", "2.0.0", CarriesTheChangelog: true),
        ReleasePublish: new BinaryReading("release publish", "artifacts/publish-release/BrowserAI.exe", "2.0.0", CarriesTheChangelog: true),
        ShippingPackageMismatch: null);

    /// <summary>
    /// A release run gates the stamped and tagged commit and the program built from it. An ordinary run
    /// holds the judgement over readings it builds and the search over its own assembly.
    /// </summary>
    /// <remarks>
    /// The controls run always, or the judgement would run for the first time on the day of a release.
    /// Each fault is planted alone, so a judgement that refuses them only together fails.
    /// </remarks>
    [Test]
    public async Task AReleaseRunGatesTheStampedTaggedCommitAndTheProgramThatShips()
    {
        var cut = TheCut;

        await Assert.That(string.Join(Environment.NewLine, ReleaseCut.Problems(cut))).IsEmpty().Because("the cut itself: stamped, tagged, then published and packed");

        // Release runs made at the commit before the stamp, with every binary a pre-release built from
        // it.
        var beforeTheStamp = cut with
        {
            TagAtHead = null,
            NewestVersion = "1.1.0",
            NewestDate = "2026-09-23",
            UnreleasedEntries = 48,
            TestHostVersion = Development,
            Slice = cut.Slice with { Version = Development },
            ReleasePublish = cut.ReleasePublish with { Version = Development },
        };

        var refused = ReleaseCut.Problems(beforeTheStamp);

        await Assert.That(refused.Count).IsEqualTo(6).Because(string.Join(Environment.NewLine, refused));
        await Assert.That(refused[0]).Contains("No tag is exactly at HEAD");

        foreach (var (what, reading, says) in Faults(cut))
        {
            var problems = ReleaseCut.Problems(reading);

            await Assert.That(problems.Count).IsEqualTo(1).Because($"{what}: {string.Join(" | ", problems)}");
            await Assert.That(problems[0]).Contains(says).Because(what);
        }

        // Nothing stamped at all: said once, and nothing else is judged against no version.
        await Assert.That(ReleaseCut.Problems(cut with { NewestVersion = null, NewestDate = null }).Count).IsEqualTo(1);

        // The search runs always, over the test host's own assembly, which carries this tree's
        // changelog as a resource. A copy one byte different is not found in it.
        var changelog = await File.ReadAllBytesAsync(ReleaseCut.ChangelogPath);
        var assembly = typeof(ShippedChangelog).Assembly.Location;

        await Assert.That(assembly).IsNotEmpty();

        var own = await File.ReadAllBytesAsync(assembly);
        byte[] altered = [.. changelog];

        altered[^2] ^= 0x01;

        await Assert.That(ReleaseCut.Carries(own, changelog)).IsTrue().Because($"the positive control: '{assembly}' carries this tree's CHANGELOG.md as a resource");
        await Assert.That(ReleaseCut.Carries(own, altered)).IsFalse().Because("the negative control: a copy one byte different is in no binary");

        // And the reading of the newest release agrees with the page's own.
        var text = Encoding.UTF8.GetString(changelog);

        await Assert.That(ReleaseCut.NewestDated(text).Version).IsNotNull().Because("the positive control: this tree's changelog holds a dated section");
        await Assert.That(ReleaseCut.NewestDated(text).Version).IsEqualTo(ChangelogPageContent.Releases(text).First(static release => release.Version is not null).Version);

        if (!SuiteEnvironment.IsReleaseRun)
        {
            return;
        }

        // The reading the coverage block's `release cut` row renders, and no second one.
        var live = await ReleaseCut.ReadingAsync();

        await Assert.That(string.Join(Environment.NewLine, ReleaseCut.Problems(live)))
            .IsEmpty()
            .Because("a release run gates the cut it ships, which internals/RELEASING.md's running order stamps, seals and tags before the publishes and the six runs");
    }

    /// <summary>
    /// One reading per way a run can miss the cut, each with that one fault and no other: what it is,
    /// the reading, and what its one problem says.
    /// </summary>
    internal static (string What, CutReading Reading, string Says)[] Faults(CutReading cut) =>
    [
        ("stamped and not tagged", cut with { TagAtHead = null }, "No tag is exactly at HEAD"),
        ("tagged at another release", cut with { TagAtHead = "v1.1.0" }, "name two releases"),
        ("a change that is not committed", cut with { Uncommitted = ["src/BrowserAI/Program.cs"] }, "this run gates files the tag does not hold: src/BrowserAI/Program.cs"),
        ("more changes than are named", cut with { Uncommitted = ["a", "b", "c", "d", "e", "f"] }, "6 uncommitted changes"),
        ("a working tree git did not describe", cut with { Uncommitted = null }, "git did not say whether the working tree"),
        ("an entry left after the stamp", cut with { UnreleasedEntries = 1 }, "as not yet released"),
        ("stamped on another day than the drift check", cut with { NewestDate = "2026-10-12" }, "the day of the cut"),
        ("a test host built before the tag", cut with { TestHostVersion = Development }, "This test host was built as"),
        ("a slice published before the tag", cut with { Slice = cut.Slice with { Version = Development } }, "The slice at"),
        ("a slice published before the stamp", cut with { Slice = cut.Slice with { CarriesTheChangelog = false } }, "What is new page"),
        ("no release publish", cut with { ReleasePublish = cut.ReleasePublish with { Version = null } }, "There is no release publish"),
        ("a release publish made before the stamp", cut with { ReleasePublish = cut.ReleasePublish with { CarriesTheChangelog = false } }, "What is new page"),
        ("a full package of another publish", cut with { ShippingPackageMismatch = "its lib/app/BrowserAI.exe is not the release publish" }, "The full package that ships"),
    ];
}
