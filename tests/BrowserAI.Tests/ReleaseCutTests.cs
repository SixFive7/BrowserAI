// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.App.Page;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A release run gates the commit a release is cut from, stamped, sealed and tagged, and the
/// program built from it: the version every binary it drives and ships carries, and the
/// changelog each carries for its What is new page.
/// </summary>
/// <remarks>
/// <para>
/// <b>The maintainer's 103 e, in his words of 2026-10-12 verbatim: <i>"103 your
/// recommendation"</i></b>, which was b for 2.0.0 and e afterwards: the release checklist's
/// [running order](../../internals/RELEASING.md#the-order-the-last-six-steps-are-executed-in----and-it-is-not-the-numbering)
/// changed so that the six release runs follow the stamp, and the gate tests the program that
/// ships, the What is new page with the stamped heading included. Since 2026-10-08 the
/// changelog is compiled into the binary, so in the order before 2026-10-13 the gated binary
/// carried <c>[Unreleased]</c> and a pre-release version, and the shipped one the stamped
/// section, the release's own version and links at its tag, which no run saw.
/// </para>
/// <para>
/// <b>This arm is what holds the order.</b> The order is a sequence of commands, and what a
/// run can read of it is the state they leave. In a release run the tag exactly at HEAD must
/// name the newest dated section of <c>CHANGELOG.md</c>; the working tree must hold nothing
/// that is not committed, since 2026-12-26; <c>[Unreleased]</c> must hold no entry; that section must be dated the day <c>drift-check.json</c> was last taken; the test
/// host, the published slice and the release publish must each have been built as that
/// version; the two published binaries must each carry this tree's <c>CHANGELOG.md</c> byte for
/// byte; and the full package that ships must carry the release publish. A release run in the
/// order before 2026-10-13, at the commit before the stamp, fails on the first of those. The
/// maintainer chose the tag before the runs and this arm to hold it, in his words of 2026-10-13
/// verbatim: <i>"143 a"</i> and <i>"146 your recommendation"</i>, the second with a row of the
/// coverage block naming the cut to follow. That row is there since 2026-12-25, rendered from
/// the reading this arm judges (<see cref="ReleaseCut"/>), and
/// <c>SuiteCoverageTests.TheRunStatesTheCutItGated</c> ties the two.
/// </para>
/// <para>
/// <b>An ordinary run gates no cut</b>, so it holds the judgement over readings it builds, one
/// fault at a time, and the byte search over the test host's own <c>BrowserAI.App</c>
/// assembly, which carries the changelog as a resource, with a copy one byte different as the
/// control that the search can come back empty. That the search finds the changelog in a
/// published binary was measured on 2026-10-13
/// ([kb](../../internals/kb/toolchain.md#a-resource-the-build-compiles-in-is-one-run-of-its-bytes-in-the-published-binary----measured-2026-10-13)).
/// </para>
/// <para>
/// <b>What it cannot see</b>: whether the tag is pushed, which comes after the go; whether
/// the six runs were six, since each run reads only itself; and whether the lookups behind
/// the drift check's stamp were taken, which is the honesty rule <c>drift-check.json</c>
/// carries.
/// </para>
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
    /// A release run gates the stamped and tagged commit and the program built from it; an
    /// ordinary run holds the judgement over readings it builds and the search over its own
    /// assembly.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The controls first, and unconditionally.</b> No ordinary run is a cut, so a judgement
    /// read only in a release run would run for the first time on the day it matters. Each
    /// fault is planted alone, so a judgement that only refused them together would fail here.
    /// </para>
    /// <para>
    /// <b>Watched red and green on 2026-10-13, each as a filtered release run</b>, which the
    /// session refuses as well. Red over this branch in the order of that morning: no tag at
    /// HEAD, two entries under <c>[Unreleased]</c>, the test host and the slice built as
    /// <c>2.0.1-alpha.0.6</c>, and no release publish and no 2.0.0 package, six problems with
    /// the tag's first. Green in a scratch clone of the same commit, stamped 9.9.9 and tagged
    /// <c>v9.9.9</c> in the clone only, its slice published and its release published and
    /// packed by <c>build/New-Release.ps1</c>, which uploaded nothing.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AReleaseRunGatesTheStampedTaggedCommitAndTheProgramThatShips()
    {
        var cut = TheCut;

        await Assert.That(string.Join(Environment.NewLine, ReleaseCut.Problems(cut))).IsEmpty().Because("the cut itself: stamped, tagged, then published and packed");

        // The order before 2026-10-13: the six runs at the commit before the stamp, with every
        // binary a pre-release built from it.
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

        // The search, on every run, over the test host's own assembly, which carries this
        // tree's changelog as a resource; and a copy one byte different is not found in it.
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

    /// <summary>One reading per way a run can miss the cut, each with that one fault and no other.</summary>
    /// <param name="cut">The cut they are made from.</param>
    /// <returns>What each is, the reading, and what its one problem says.</returns>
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
