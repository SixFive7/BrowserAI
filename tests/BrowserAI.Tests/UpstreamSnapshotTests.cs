// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using BrowserAI.Runtime;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>The four committed upstream snapshots are there, complete, and agree with themselves.</summary>
/// <remarks>
/// Nothing is generated here: <c>build/UpstreamSnapshots.targets</c> does that when this project is built, each time the
/// payload or a snapshot has changed, and fails on a difference. These tests catch what an edit by hand can break
/// and that comparison cannot see without a payload. Upstream's counts are not written here, because a change of
/// theirs is already a difference in the snapshot.
/// </remarks>
internal sealed class UpstreamSnapshotTests
{
    /// <summary>The snapshots, by file name.</summary>
    internal static readonly string[] TheFour =
    [
        "tools-list.json",
        "cli-help.txt",
        "config-schema.d.ts",
        "browsers.json",
    ];

    private static DirectoryInfo SnapshotDirectory { get; } =
        new(Path.Combine(RepositoryLayout.Root.FullName, "upstream", "snapshots"));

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
        // A fifth file is a snapshot that nobody generates or compares. The build script refuses one as well, but only
        // with a payload.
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

        // Every tool in the registry is exposed unless it is skill-only.
        await Assert.That(counts.GetProperty("internalRegistry").GetInt32() - counts.GetProperty("skillOnly").GetInt32())
            .IsEqualTo(counts.GetProperty("exposedMaximum").GetInt32());
    }

    [Test]
    public async Task TheDefaultSurfaceIsTheUnconditionalCapabilitiesMinusTheSkillOnlyTools()
    {
        // Upstream's filteredTools() lets every capability that starts with "core" through, whatever the caller
        // configures, so a session cannot leave the core tools out.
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
        // A capability without a tool does nothing when it is set. It is recorded, so that the day it gets a tool
        // shows as a difference.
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

    /// <summary>The fake child advertises exactly what the real one advertises.</summary>
    /// <remarks>
    /// A fake that advertised more would have the tests that run in this process cover behaviour the product can
    /// never meet. It is compared with the snapshot, so an upstream change moves both at once.
    /// </remarks>
    [Test]
    public async Task TheDoubleAdvertisesWhatTheRealChildDoes() =>
        await Assert.That(FakePlaywrightChild.AdvertisedCapabilities)
            .IsEqualTo(await UpstreamSurface.ServerCapabilitiesAsync())
            .Because("the fake child must not advertise a capability @playwright/mcp does not, or the in-process layer covers behaviour production cannot reach.");

    /// <summary>The snapshot was made from the versions the committed payload lock holds.</summary>
    [Test]
    public async Task TheSnapshotProvenanceMatchesTheCommittedPayloadLock()
    {
        // The payload build copies the lock back, and the snapshot generator reads the assembled payload. They
        // disagree when a payload was built from a lock that was never committed.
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
    /// The suite's own copy of upstream's capability filter gives the default surface the snapshot records, and
    /// BrowserAI's capabilities give the whole exposable surface.
    /// </summary>
    /// <remarks>
    /// Other tests build on <c>UpstreamSurface</c>. Without this one, nothing checks that it filters as upstream
    /// does.
    /// </remarks>
    [Test]
    public async Task TheCapabilityFilterReproducesTheRecordedSurfaces()
    {
        await Assert.That(string.Join(", ", await UpstreamSurface.ForAsync([])))
            .IsEqualTo(string.Join(", ", await UpstreamSurface.DefaultSurfaceAsync()));

        // Both numbers are counted in the snapshot, before BrowserAI leaves out any tool, so a verdict does not move
        // them. A new `core` tool moves both, because every core tool is always on.
        await Assert.That((await UpstreamSurface.ForAsync(["config", "vision", "devtools"])).Count).IsEqualTo(45);
        await Assert.That((await UpstreamSurface.ForAsync(BrowserConfiguration.GrantedCapabilities)).Count).IsEqualTo(72);
    }

    private static async Task<JsonDocument> ReadToolsListAsync() =>
        JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(SnapshotDirectory.FullName, "tools-list.json")));

    private static List<string> Names(JsonElement array) =>
        [.. array.EnumerateArray().Select(element => element.GetString()!)];
}
