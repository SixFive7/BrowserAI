// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using BrowserAI.Runtime;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// Asserts that the four committed upstream snapshots are present, complete
/// and internally coherent.
/// </summary>
/// <remarks>
/// <para>
/// These do not regenerate anything. Regeneration and comparison belong to
/// <c>build/UpstreamSnapshots.targets</c>, which runs
/// <c>build/Update-UpstreamSnapshots.ps1</c> on every build and fails it with
/// the diff itself; a test that also regenerated would be a second opinion
/// from the same source. What is left to assert here is everything a hand-edit
/// could break that a diff against an absent payload could not catch: that all
/// four files exist, that nothing else is sitting in the directory pretending
/// to be diffed, and that the counts in <c>tools-list.json</c> agree with the
/// arrays they count.
/// </para>
/// <para>
/// The numbers themselves are deliberately not asserted. 24, 69 and 78 are
/// upstream's to change, and the snapshot is what makes a change visible; a
/// literal here would turn an upstream change into two red things to fix and
/// would be the second place a count lives.
/// </para>
/// </remarks>
internal sealed class UpstreamSnapshotTests
{
    private static readonly string[] TheFour =
    [
        "tools-list.json",
        "cli-help.txt",
        "config-schema.d.ts",
        "browsers.json",
    ];

    private static DirectoryInfo SnapshotDirectory { get; } =
        new(Path.Combine(RepositoryLayout.Root.FullName, "upstream-snapshots"));

    [Test]
    public async Task AllFourSnapshotsAreCommittedAndNonEmpty()
    {
        var missing = TheFour
            .Select(name => new FileInfo(Path.Combine(SnapshotDirectory.FullName, name)))
            .Where(file => !file.Exists || file.Length == 0)
            .Select(file => file.Name)
            .ToList();

        await Assert.That(string.Join(", ", missing)).IsEmpty();
    }

    [Test]
    public async Task TheSnapshotDirectoryHoldsNothingElse()
    {
        // A fifth file here is a snapshot nobody regenerates and nobody diffs,
        // which reads as covered and is not. The build script refuses one too;
        // this is the half that runs without a payload.
        var strays = SnapshotDirectory.EnumerateFiles()
            .Select(file => file.Name)
            .Where(name => !TheFour.Contains(name, StringComparer.Ordinal))
            .ToList();

        await Assert.That(string.Join(", ", strays)).IsEmpty();
    }

    [Test]
    public async Task TheCountsAgreeWithTheArraysTheyCount()
    {
        using var snapshot = await ReadToolsListAsync();
        var root = snapshot.RootElement;
        var counts = root.GetProperty("counts");

        var registry = root.GetProperty("toolsByCapability").EnumerateObject()
            .SelectMany(capability => Names(capability.Value))
            .ToList();

        await Assert.That(counts.GetProperty("internalRegistry").GetInt32()).IsEqualTo(registry.Count);
        await Assert.That(counts.GetProperty("exposedMaximum").GetInt32()).IsEqualTo(root.GetProperty("tools").GetArrayLength());
        await Assert.That(counts.GetProperty("defaultSurface").GetInt32()).IsEqualTo(Names(root.GetProperty("defaultSurface")).Count);
        await Assert.That(counts.GetProperty("skillOnly").GetInt32()).IsEqualTo(Names(root.GetProperty("skillOnly")).Count);

        // The one arithmetic relation upstream cannot break without meaning
        // something: everything in the registry is exposed unless it is
        // skill-only.
        await Assert.That(counts.GetProperty("internalRegistry").GetInt32() - counts.GetProperty("skillOnly").GetInt32())
            .IsEqualTo(counts.GetProperty("exposedMaximum").GetInt32());
    }

    [Test]
    public async Task TheDefaultSurfaceIsTheUnconditionalCapabilitiesMinusTheSkillOnlyTools()
    {
        // filteredTools() ors `capability.startsWith("core")` with the
        // configured capabilities, so the core family is on whatever the
        // caller asks for. That is why setting `capabilities: ["config"]`
        // yields 25 tools and not 1, and it is the mechanism a session
        // type cannot opt out of.
        using var snapshot = await ReadToolsListAsync();
        var root = snapshot.RootElement;

        var byCapability = root.GetProperty("toolsByCapability");
        var unconditional = Names(root.GetProperty("unconditionalCapabilities"));
        var skillOnly = Names(root.GetProperty("skillOnly")).ToHashSet(StringComparer.Ordinal);

        var expected = unconditional
            .SelectMany(capability => Names(byCapability.GetProperty(capability)))
            .Where(name => !skillOnly.Contains(name))
            .ToHashSet(StringComparer.Ordinal);

        var actual = Names(root.GetProperty("defaultSurface")).ToHashSet(StringComparer.Ordinal);

        await Assert.That(string.Join(", ", expected.Except(actual))).IsEmpty();
        await Assert.That(string.Join(", ", actual.Except(expected))).IsEmpty();
        await Assert.That(unconditional.Where(capability => !capability.StartsWith("core", StringComparison.Ordinal))).IsEmpty();
    }

    [Test]
    public async Task NoSkillOnlyToolIsExposedAndEveryDefaultToolIs()
    {
        using var snapshot = await ReadToolsListAsync();
        var root = snapshot.RootElement;

        var exposed = root.GetProperty("tools").EnumerateArray()
            .Select(tool => tool.GetProperty("name").GetString()!)
            .ToList();

        await Assert.That(exposed.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(exposed.Count);
        await Assert.That(string.Join(", ", Names(root.GetProperty("skillOnly")).Intersect(exposed, StringComparer.Ordinal))).IsEmpty();
        await Assert.That(string.Join(", ", Names(root.GetProperty("defaultSurface")).Except(exposed, StringComparer.Ordinal))).IsEmpty();
    }

    [Test]
    public async Task EveryCapabilityInTheSnapshotIsOneUpstreamDeclares()
    {
        using var snapshot = await ReadToolsListAsync();
        var root = snapshot.RootElement;

        var declared = Names(root.GetProperty("declaredCapabilities")).ToHashSet(StringComparer.Ordinal);
        var carrying = root.GetProperty("toolsByCapability").EnumerateObject().Select(property => property.Name).ToList();
        var carryingNone = Names(root.GetProperty("capabilitiesCarryingNoTool"));

        await Assert.That(declared).IsNotEmpty();
        await Assert.That(string.Join(", ", carrying.Where(capability => !declared.Contains(capability)))).IsEmpty();
        await Assert.That(string.Join(", ", carryingNone.Where(capability => !declared.Contains(capability)))).IsEmpty();
        // A capability that carries no tool does nothing when set. It is
        // recorded so the day upstream gives it one is a diff, not a surprise.
        await Assert.That(string.Join(", ", carryingNone.Intersect(carrying, StringComparer.Ordinal))).IsEmpty();
    }

    [Test]
    public async Task EveryExposedToolCarriesANameADescriptionAndASchema()
    {
        using var snapshot = await ReadToolsListAsync();

        var defective = snapshot.RootElement.GetProperty("tools").EnumerateArray()
            .Where(tool =>
                string.IsNullOrWhiteSpace(tool.GetProperty("name").GetString())
                || string.IsNullOrWhiteSpace(tool.GetProperty("description").GetString())
                || tool.GetProperty("inputSchema").ValueKind is not JsonValueKind.Object)
            .Select(tool => tool.GetProperty("name").GetString() ?? "(unnamed)")
            .ToList();

        await Assert.That(string.Join(", ", defective)).IsEmpty();
    }

    /// <summary>
    /// The test double advertises exactly what the real child advertises.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The double was more capable than the thing it doubles, and nothing
    /// said so.</b> Until 2026-08-18 <c>FakePlaywrightChild</c> answered
    /// <c>initialize</c> with <c>{"tools":{"listChanged":true},"logging":{}}</c>
    /// while the snapshot recorded <c>{"tools":{}}</c>. Every test in the
    /// in-process layer therefore ran against a child that could send
    /// <c>notifications/tools/list_changed</c> and <c>notifications/message</c> --
    /// two things production can never produce. That is coverage of a branch
    /// nothing will take, which reads as coverage and is not.
    /// </para>
    /// <para>
    /// <b>Asserted against the snapshot and not against a literal</b>, so the
    /// day upstream starts advertising something the diff moves both the record
    /// and the double's obligation at once, and a hand-edit of the double is a
    /// red build and not a fidelity gap nobody measures.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheDoubleAdvertisesWhatTheRealChildDoes() =>
        await Assert.That(FakePlaywrightChild.AdvertisedCapabilities)
            .IsEqualTo(await UpstreamSurface.ServerCapabilitiesAsync())
            .Because("the fake child must not advertise a capability @playwright/mcp does not, or the in-process layer covers behaviour production cannot reach.");

    /// <summary>The snapshot's provenance is the marker test's idea of "resolved".</summary>
    [Test]
    public async Task TheSnapshotProvenanceMatchesTheCommittedPayloadLock()
    {
        // Two records of the same resolve, written by different steps: the
        // payload build copies the lock back, and the snapshot generator reads
        // the assembled tree. They can only disagree if a payload was built
        // from a lock that was never committed, and then every version this
        // repository reports is a version nobody resolved.
        using var snapshot = await ReadToolsListAsync();
        var resolvedFrom = snapshot.RootElement.GetProperty("resolvedFrom");

        foreach (var package in new[] { "@playwright/mcp", "playwright-core" })
        {
            await Assert.That(resolvedFrom.GetProperty(package).GetString())
                .IsEqualTo(await ResolvedVersions.FromPayloadLockAsync(package));
        }

        await Assert.That(resolvedFrom.GetProperty("node").GetString()).StartsWith("v");
    }

    /// <summary>
    /// The suite's own capability filter reproduces the snapshot's recorded
    /// default surface, and BrowserAI's two capability sets are the 42 and 59
    /// [kb](../../internals/kb/playwright/tools-and-artifacts.md#the-per-capability-breakdown-counted)
    /// records -- upstream's numbers, before this product's own filtering.
    /// </summary>
    /// <remarks>
    /// Without the first half, <c>UpstreamSurface</c> is a second implementation
    /// of upstream's filter that nothing checks, and every surface assertion
    /// built on it would be measuring the helper and not the product. The
    /// second half is what turns two numbers in a design document into something
    /// a build can be wrong about.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheCapabilityFilterReproducesTheRecordedSurfaces()
    {
        await Assert.That(string.Join(", ", await UpstreamSurface.ForAsync([])))
            .IsEqualTo(string.Join(", ", await UpstreamSurface.DefaultSurfaceAsync()));

        // ⚠️ Corrected 2026-08-20 (previously 42 for `BaseCapabilities` and 59
        // for `UnionCapabilities`, the two lists a session's mode chose
        // between). Session modes are gone and there is one list; the numbers
        // that survive are the two ends of the range this helper has to
        // reproduce -- upstream's default with nothing configured, and the whole
        // exposable surface with everything granted.
        //
        // ⚠️ Corrected 2026-09-14 @ playwright-core 1.63.0-alpha-2026-08-31
        // (previously 42 and 69). RE-COUNTED OFF THE ACCEPTED SNAPSHOT RATHER
        // THAN INCREMENTED, and the whole of the move is in one capability:
        // `devtools` went 11 -> 13 when upstream added `browser_start_recording`
        // and `browser_stop_recording`, and every other capability's count is
        // unchanged to the tool. Both numbers here are properties of the
        // SNAPSHOT and not of `tool-verdicts.json` -- they are what a
        // fully-capable child exposes, before this product withholds anything --
        // so they do not move again when those two tools are finally judged.
        //
        // ⚠️ Corrected 2026-09-15 @ playwright-core 1.64.0-alpha-2026-09-14
        // (previously 44 and 71). RE-COUNTED OFF THE ACCEPTED SNAPSHOT AGAIN,
        // and again the whole of the move is in ONE capability -- but a
        // different one, and that is why neither number could be incremented
        // from last time's reasoning: `core` went 21 -> 23 when upstream added
        // `browser_webmcp_list` and `browser_webmcp_call`, `devtools` did NOT
        // move and is still 13, and every other capability is unchanged to the
        // tool. Because the two arrivals are `core` and not `devtools`, they
        // land in the DEFAULT surface as well (24 -> 26), which the `devtools`
        // pair did not -- so the first number here moves for a reason the
        // previous correction would not have predicted. Both remain properties
        // of the SNAPSHOT and not of `tool-verdicts.json`.
        //
        // ⚠️ Corrected 2026-09-17 @ playwright-core 1.64.0-alpha-2026-09-17
        // (previously 46 and 73). RE-COUNTED OFF THE ACCEPTED SNAPSHOT a third
        // time, and a third time the whole of the move is in `core` -- 23 -> 24
        // with browser_emulate_media, every other capability unchanged to the
        // tool, and the default surface moving with it (26 -> 27) because `core`
        // is unconditional.
        // ⚠️ Corrected 2026-09-21 @ @playwright/mcp 0.0.82 (previously 47 and
        // 74), and this is the first time either has gone DOWN. RE-COUNTED OFF
        // THE ACCEPTED SNAPSHOT a fourth time: upstream marked
        // browser_webmcp_list and browser_webmcp_call `skillOnly` while leaving
        // them `core`, so they left the exposed surface entirely and `core`'s
        // exposed count went 24 -> 22. Every other capability is unchanged to
        // the tool, `storage` is still 17, and both figures move by the same two
        // because `core` is unconditional and so is in every set. The default
        // surface moved with them, 27 -> 25, for the same reason.
        await Assert.That((await UpstreamSurface.ForAsync(["config", "vision", "devtools"])).Count).IsEqualTo(45);
        await Assert.That((await UpstreamSurface.ForAsync(BrowserConfiguration.GrantedCapabilities)).Count).IsEqualTo(72);
    }

    private static async Task<JsonDocument> ReadToolsListAsync() =>
        JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(SnapshotDirectory.FullName, "tools-list.json")));

    private static List<string> Names(JsonElement array) =>
        [.. array.EnumerateArray().Select(element => element.GetString()!)];
}
