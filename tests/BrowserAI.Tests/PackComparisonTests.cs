// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.IO.Compression;
using System.Text;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// What the installer tests judge a pack with: whether two packs come from one publish, and whether a pack
/// carries the program this run tested.
/// </summary>
/// <remarks>
/// On small packages made here, so that it runs without an installer. A real pair that agrees looks the same
/// as a comparison that reads nothing.
/// </remarks>
internal sealed class PackComparisonTests
{
    /// <summary>
    /// A difference counts in every entry that names no id and no title of the suite's pack, and in no other.
    /// </summary>
    [Test]
    public async Task ADifferenceIsAllowedOnlyInAnEntryThatNamesThePack()
    {
        // A difference is reported in an entry that names no id, and allowed in one that does.
        var (_, caught) = PackComparison.Compare(One("nothing to see"), One("nothing to sea"));
        await Assert.That(caught.Count).IsEqualTo(1);

        var (moved, spared) = PackComparison.Compare(One($"id is {ReleaseLayout.PackId}"), One($"id is {ReleaseLayout.TestPackId}"));
        await Assert.That(spared.Count).IsEqualTo(0);
        await Assert.That(moved).IsEqualTo(1);

        // The suite pack's title allows a difference, and the shipping title does not.
        var (retitled, allowed) = PackComparison.Compare(One($"called {ReleaseLayout.PackTitle}"), One($"called {ReleaseLayout.TestPackTitle}"));
        await Assert.That(allowed.Count).IsEqualTo(0);
        await Assert.That(retitled).IsEqualTo(1);

        var (_, stillCaught) = PackComparison.Compare(One($"{ReleaseLayout.PackTitle} says see"), One($"{ReleaseLayout.PackTitle} says sea"));
        await Assert.That(stillCaught.Count).IsEqualTo(1);
    }

    /// <summary>
    /// The stub is the one entry that is renamed. Two entries that come to one name are refused, in either
    /// order, because only one of the two would be compared.
    /// </summary>
    [Test]
    public async Task ASecondEntryOfOneNameIsRefusedAndNotDropped()
    {
        // Velopack names a pack's stub after its title, so the two stubs' names have to come out equal.
        await Assert.That(PackComparison.NormaliseEntryName($"lib/app/{ReleaseLayout.PackTitle}_ExecutionStub.exe", ReleaseLayout.PackId))
            .IsEqualTo(PackComparison.NormaliseEntryName($"lib/app/{ReleaseLayout.TestPackTitle}_ExecutionStub.exe", ReleaseLayout.TestPackId));

        // Nothing else is renamed: an ordinary binary that carries the shipping title keeps its own key.
        await Assert.That(PackComparison.NormaliseEntryName($"lib/app/{ReleaseLayout.PackTitle}.exe", ReleaseLayout.PackId))
            .IsEqualTo($"lib/app/{ReleaseLayout.PackTitle}.exe");

        await Assert.That(PackComparison.NormaliseEntryName($"lib/app/{ReleaseLayout.PackTitle}.Server.exe", ReleaseLayout.PackId))
            .IsNotEqualTo(PackComparison.NormaliseEntryName($"lib/app/{ReleaseLayout.PackTitle}.exe", ReleaseLayout.PackId));

        using var scratch = await ScratchDirectory.CreateAsync("pack-entries");

        (string Entry, string Text) stub = ($"lib/app/{ReleaseLayout.PackTitle}_ExecutionStub.exe", "the stub");
        (string Entry, string Text) another = ("lib/app/Another_ExecutionStub.exe", "a stub nobody expects");

        // One stub is read, under the name both packs give it.
        var single = Path.Combine(scratch.Path, "single.nupkg");

        await PackageAsync(single, stub, ("lib/app/BrowserAI.exe", "the one executable"));
        await Assert.That(string.Join(", ", (await PackComparison.EntriesAsync(single, ReleaseLayout.PackId)).Keys.Order(StringComparer.Ordinal)))
            .IsEqualTo("lib/app/<stub>_ExecutionStub.exe, lib/app/BrowserAI.exe");

        // With a second one, the read says which two they are.
        (string Name, (string Entry, string Text)[] Entries)[] orders = [("after.nupkg", [stub, another]), ("before.nupkg", [another, stub])];

        foreach (var (name, entries) in orders)
        {
            var package = Path.Combine(scratch.Path, name);

            await PackageAsync(package, entries);

            var refused = await Assert.ThrowsAsync<InvalidDataException>(() => PackComparison.EntriesAsync(package, ReleaseLayout.PackId));

            await Assert.That(refused!.Message).Contains(stub.Entry).And.Contains(another.Entry);
        }
    }

    /// <summary>The content-types part may differ in its order and in nothing else, and no other part may.</summary>
    [Test]
    public async Task OnlyTheContentTypesMayStandInAnotherOrder()
    {
        const string Xml = """<Default Extension="xml" ContentType="application/octet" />""";
        const string Exe = """<Default Extension="exe" ContentType="application/octet" />""";
        const string Ico = """<Default Extension="ico" ContentType="application/octet" />""";

        var inOneOrder = $"<Types>{Ico}{Xml}{Exe}</Types>";
        var inTheOther = $"<Types>{Ico}{Exe}{Xml}</Types>";
        var missingOne = $"<Types>{Ico}{Exe}</Types>";
        const string Nothing = "<Types></Types>";

        // The same declarations in another order are no offence.
        await Assert.That(PackComparison.SameDeclarations(Bytes(inOneOrder), Bytes(inTheOther))).IsTrue();

        // A declaration that one side lacks is an offence.
        await Assert.That(PackComparison.SameDeclarations(Bytes(inOneOrder), Bytes(missingOne))).IsFalse();

        // Two empty reads are never the same, or a parse that stopped matching would allow everything.
        await Assert.That(PackComparison.SameDeclarations(Bytes(Nothing), Bytes(Nothing))).IsFalse();

        // Only that one part may be ordered otherwise.
        var (_, notExempt) = PackComparison.Compare(One(inOneOrder), One(inTheOther));
        await Assert.That(notExempt.Count).IsEqualTo(1);
    }

    /// <summary>
    /// A pack is this run's build only when its executable is the published one, byte for byte. Another
    /// release's executable, and a pack without one, are each named.
    /// </summary>
    [Test]
    public async Task APackWithOtherBytesOrNoExecutableIsNotTheBuildThisRunTested()
    {
        using var scratch = await ScratchDirectory.CreateAsync("test-pack-bytes");

        var app = Path.Combine(scratch.Path, "app.bin");

        await File.WriteAllTextAsync(app, "the one executable's bytes");

        (string Entry, string Published)[] binaries = [("lib/app/BrowserAI.exe", app)];

        var same = Path.Combine(scratch.Path, "same.nupkg");
        var other = Path.Combine(scratch.Path, "other.nupkg");
        var missing = Path.Combine(scratch.Path, "missing.nupkg");

        await PackageAsync(same, ("lib/app/BrowserAI.exe", "the one executable's bytes"));
        await PackageAsync(other, ("lib/app/BrowserAI.exe", "the one executable's bytes, one release ago"));
        await PackageAsync(missing, ("lib/app/payload/payload.json", "a package with no executable"));

        await Assert.That(await ReleaseLayout.MismatchBetweenAsync(same, binaries)).IsNull();
        await Assert.That(await ReleaseLayout.MismatchBetweenAsync(other, binaries)).Contains("BrowserAI.exe");
        await Assert.That(await ReleaseLayout.MismatchBetweenAsync(missing, binaries)).Contains("carries no lib/app/BrowserAI.exe");
    }

    /// <summary>
    /// A release run reads the package that ships, also beside a twin of the test pack with the same name and a later time,
    /// because it counts for that package alone. Without that package it reads nothing. Any other run reads the twin.
    /// </summary>
    [Test]
    public async Task AReleaseRunReadsThePackageThatShipsAndNotItsTwin()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-packages");

        const string Full = "-9.9.9-full.nupkg";

        var ships = Path.Combine(scratch.Path, ReleaseLayout.PackId + Full);
        var twin = Path.Combine(scratch.Path, "test-pack", "twin", ReleaseLayout.PackId + Full);
        var testPackage = new FileInfo(Path.Combine(scratch.Path, "test-pack", ReleaseLayout.TestPackId + Full));

        foreach (var (at, package) in new[] { ships, twin }.Index())
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(package)!);
            await File.WriteAllTextAsync(package, "a package");
            File.SetLastWriteTimeUtc(package, DateTime.UnixEpoch.AddDays(at));
        }

        await Assert.That(read(isReleaseRun: false)).IsEqualTo((twin, twin));
        await Assert.That(read(isReleaseRun: true)).IsEqualTo((ships, ships));

        File.Delete(ships);

        await Assert.That(read(isReleaseRun: true)).IsEqualTo((null, null));

        (string? Compared, string? Notices) read(bool isReleaseRun) =>
            (ReleaseLayout.ShippingTwinOf(testPackage, scratch.Path, isReleaseRun)?.FullName, SuiteEnvironment.NewestPackageIn(scratch.Path, isReleaseRun));
    }

    /// <summary>A package that somebody keeps in the folder to compare with, under a name of his own, is never taken for the pack.</summary>
    [Test]
    public async Task APackageThatIsKeptToCompareWithIsNotTakenForThePack()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-packages-kept");

        var pack = $"{ReleaseLayout.TestPackId}-1.0.1-alpha.0.19-full.nupkg";

        foreach (var (at, name) in new[] { pack, $"{ReleaseLayout.TestPackId}-1.0.0 (local)-full.nupkg", $"{ReleaseLayout.TestPackId}-1.0.0_old-full.nupkg" }.Index())
        {
            var package = Path.Combine(scratch.Path, name);

            await File.WriteAllTextAsync(package, "a package");
            File.SetLastWriteTimeUtc(package, DateTime.UnixEpoch.AddDays(at));
        }

        await Assert.That(ReleaseLayout.FullPackageIn(scratch.Path, ReleaseLayout.TestPackId, SearchOption.TopDirectoryOnly)?.Name).IsEqualTo(pack);
    }

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    /// <summary>A pack of one entry that no rule treats apart, with this text.</summary>
    private static Dictionary<string, byte[]> One(string text) => new(StringComparer.Ordinal) { ["a.txt"] = Bytes(text) };

    /// <summary>Writes a package holding the given entries, in their order.</summary>
    private static async Task PackageAsync(string path, params (string Entry, string Text)[] entries)
    {
        await using var stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, bufferSize: 4096, FileOptions.Asynchronous);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);

        foreach (var (entry, text) in entries)
        {
            await using var writer = new StreamWriter(await archive.CreateEntry(entry).OpenAsync());
            await writer.WriteAsync(text);
        }
    }
}
