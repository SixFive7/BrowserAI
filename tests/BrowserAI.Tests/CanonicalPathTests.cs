// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The one path function: what it normalises, what it refuses, and which questions it does not ask.
/// </summary>
/// <remarks>
/// <para>
/// Every alias is a real one that needs no administrator: a junction from <c>mklink /J</c>, a short name from
/// <c>GetShortPathNameW</c>, and <c>subst</c> and mapped drives from <c>DefineDosDeviceW</c>.
/// </para>
/// <para>
/// The refusals prevent a wait of 22 seconds on the network, and the tests assert which branch answered and
/// never a time, because a loaded PC can fail a time while the product is right.
/// </para>
/// <para>
/// A test that composes a path runs once per <see cref="DriveLetterCase"/>. The filesystem always answers
/// <c>C:</c>, and a composed path carries the casing of the shell that started the host, so a comparison
/// that minds the case fails in the lower-case run everywhere.
/// </para>
/// </remarks>
internal sealed class CanonicalPathTests
{
    /// <summary>
    /// A share that cannot be reached: an address with no route, which fails in milliseconds. A hostname that
    /// does not resolve costs 22 seconds, and one test below does open a path through the mapping.
    /// </summary>
    private const string UnreachableShare = @"10.255.255.1\share";

    [Test]
    [Arguments(DriveLetterCase.Upper)]
    [Arguments(DriveLetterCase.Lower)]
    public async Task EveryAliasPathGetFullPathLeavesAloneIsNormalisedToTheFilesystemsOwnSpelling(DriveLetterCase casing)
    {
        // Three spellings of one directory, each normalised to the filesystem's own.
        using var scratch = await ScratchDirectory.CreateAsync("canonical-aliases");

        // A name with a space in it, so that a volume with 8.3 names has something to shorten.
        var real = Path.Combine(casing.Spell(scratch.Path), "a real session directory");
        _ = Directory.CreateDirectory(real);

        var canonical = Named(real, "directory");

        // 1. The extended-length prefix, which `Path.GetFullPath` passes through untouched.
        await NormalisesTo(VolumeIdentity.ExtendedLengthPrefix + real, canonical);

        // 2. A junction. mklink /J needs no privilege; Directory.CreateSymbolicLink does.
        var link = Path.Combine(casing.Spell(scratch.Path), "junction");
        await PathAliases.JunctionAsync(link, real);
        await NormalisesTo(link, canonical);

        // 3. A subst drive, answered from the object manager without a filesystem call.
        using var substituted = DosDeviceAlias.Substituting(real);

        await NormalisesTo(substituted.PathTo("a session"), Path.Combine(canonical, "a session"));

        // And a leaf that does not exist yet, which is what `init` names: the tail goes back on.
        await NormalisesTo(Path.Combine(link, "not", "created", "yet"), Path.Combine(canonical, "not", "created", "yet"));
    }

    /// <summary>
    /// The root of a volume ends with a separator of its own. This asks the joining itself, because a volume
    /// mounted in a folder needs an administrator.
    /// </summary>
    [Test]
    [Arguments(@"D:\", @"C:\mounted\session", @"C:\mounted", @"D:\session")]
    [Arguments(@"D:\", @"C:\mounted\one\two", @"C:\mounted", @"D:\one\two")]
    [Arguments(@"D:\", @"C:\mounted", @"C:\mounted", @"D:\")]
    [Arguments(@"D:\", @"D:\session", @"D:\", @"D:\session")]
    [Arguments(@"D:\real", @"C:\link\session", @"C:\link", @"D:\real\session")]
    [Arguments(@"D:\real", @"C:\link", @"C:\link", @"D:\real")]
    public async Task WhatDoesNotExistYetGoesBackOnWithOneSeparator(string final, string path, string existing, string whole) =>
        await Assert.That(VolumeIdentity.Rejoined(final, path, existing)).IsEqualTo(whole);

    [Test]
    [Arguments(DriveLetterCase.Upper)]
    [Arguments(DriveLetterCase.Lower)]
    public async Task EverySpellingOfOneDirectoryIsAdmittedUnderTheOneIdentity(DriveLetterCase casing)
    {
        // Every spelling is accepted, and all of them give the same identity.
        using var scratch = await ScratchDirectory.CreateAsync("canonical-invariant");

        var real = Path.Combine(casing.Spell(scratch.Path), "one real session directory");

        // The session is a folder below the aliased directory, so that also the form on the substituted drive,
        // whose root is a volume root, is a spelling of the same session.
        var session = Path.Combine(real, "the session");
        _ = Directory.CreateDirectory(session);

        var link = Path.Combine(casing.Spell(scratch.Path), "invariant-junction");
        await PathAliases.JunctionAsync(link, real);

        using var substituted = DosDeviceAlias.Substituting(real);

        var identity = SessionPath.For(Named(session, "directory")).Key;

        string[] spellings =
        [
            session,
            session + Path.DirectorySeparatorChar,
            session.ToUpperInvariant(),
            VolumeIdentity.ExtendedLengthPrefix + session,
            PathAliases.ShortNameOf(session),
            Path.Combine(link, "the session"),
            substituted.PathTo("the session"),
            Path.Combine(real, "elsewhere", "..", "the session"),
        ];

        foreach (var spelling in spellings)
        {
            var verdict = CanonicalPath.Of(spelling, PathOrigin.Named, "directory");

            await Assert.That(verdict.Refusal).IsNull();
            await Assert.That(SessionPath.For(verdict.Canonical!).Key).IsEqualTo(identity);
        }
    }

    [Test]
    public async Task ANetworkPathIsRefusedInEverySpellingItArrivesIn()
    {
        // All fully qualified, none of them touched by Path.GetFullPath, and refused before any syscall.
        string[] spellings =
        [
            @"\\10.255.255.1\share\session",
            @"//10.255.255.1/share/session",
            @"\\?\UNC\10.255.255.1\share\session",
            @"\\.\UNC\10.255.255.1\share\session",
        ];

        foreach (var spelling in spellings)
        {
            var verdict = CanonicalPath.Of(spelling, PathOrigin.Named, "directory");

            await Assert.That(verdict.Canonical).IsNull();
            await Assert.That(verdict.Refusal!).Contains("is on a network path");

            // Named, so that the caller can see which of several paths it was.
            await Assert.That(verdict.Refusal).Contains(spelling);
        }
    }

    [Test]
    [Arguments(DriveLetterCase.Upper)]
    [Arguments(DriveLetterCase.Lower)]
    public async Task AMappedDriveLetterIsRefusedAsANetworkPathThoughItIsSpelledLocally(DriveLetterCase casing)
    {
        // `Z:\work` reads as a local path in every character, and goes through the same redirector at the same
        // 22 seconds.
        using var mapped = DosDeviceAlias.MappedTo(UnreachableShare);

        var verdict = CanonicalPath.Of(mapped.PathTo("session"), PathOrigin.Named, "directory");

        await Assert.That(verdict.Canonical).IsNull();
        await Assert.That(verdict.Refusal!).Contains("is on a network path");

        // Without this clause a caller would think that BrowserAI had it wrong.
        await Assert.That(verdict.Refusal).Contains($"drive '{mapped.Letter}' is a mapped network drive");

        // The control: the same shape on a local letter is accepted.
        using var scratch = await ScratchDirectory.CreateAsync("canonical-local-control");

        await Assert.That(CanonicalPath.Of(Path.Combine(casing.Spell(scratch.Path), "session"), PathOrigin.Named, "directory").Refusal).IsNull();
    }

    [Test]
    public async Task ASubstOntoAMappedDriveIsRefusedAsNetworkRatherThanSentBackForASecondTurn()
    {
        // A subst onto a mapped drive is rewritten to its target and asked again, so the network question is
        // asked of the target. A refusal that named the target would send the caller to a path that is refused
        // on the next turn.
        using var mapped = DosDeviceAlias.MappedTo(UnreachableShare);
        using var substituted = DosDeviceAlias.Substituting(mapped.PathTo("dir"));

        var verdict = CanonicalPath.Of(substituted.PathTo("session"), PathOrigin.Named, "directory");

        await Assert.That(verdict.Canonical).IsNull();
        await Assert.That(verdict.Refusal!).Contains("is on a network path");

        // So nothing here offers a spelling to call back with: there is no local one.
        await Assert.That(verdict.Refusal).DoesNotContain("Call the same tool again with");
    }

    [Test]
    public async Task ASubstStraightOntoAShareIsOnANetworkForEveryoneWhoAsks()
    {
        // `subst X: \\host\share` needs no mapped letter in between.
        using var share = DosDeviceAlias.Substituting(@"\\" + UnreachableShare);

        var spelling = share.PathTo("session");

        await Assert.That(VolumeIdentity.Of(spelling).Kind).IsEqualTo(VolumeKind.Network);

        var refusal = CanonicalPath.Of(spelling, PathOrigin.Named, "directory").Refusal!;

        await Assert.That(refusal).Contains("is on a network path").And.Contains($@"drive '{share.Letter}' stands in for the network path '\\{UnreachableShare}'");
        await Assert.That(StraySweep.IsRootedLocalDriveLetterPath(spelling)).IsFalse();
        await Assert.That(VolumeIdentity.DosSpellingOf(spelling, CanonicalPath.AncestorWalkLimit).Why!).Contains("leads to a network drive");
    }

    [Test]
    public async Task NobodyOpensAFolderBehindALetterThatStandsForAMappedDrive()
    {
        using var mapped = DosDeviceAlias.MappedTo(UnreachableShare);
        using var substituted = DosDeviceAlias.Substituting(mapped.PathTo("dir"));

        var root = substituted.PathTo("BrowserAI");

        // Both say that the drive leads to a network. An answer that came from opening the folder, which waits
        // for as long as the share takes, would say that the file system would not name it.
        await Assert.That(VolumeIdentity.DosSpellingOf(root, CanonicalPath.AncestorWalkLimit).Why!).Contains("leads to a network drive");

        var verdict = InstallRootScope.Judge(root, installRoot: null);

        await Assert.That(verdict.MayServe).IsFalse();
        await Assert.That(verdict.Refusal!).Contains("leads to a network drive");
    }

    [Test]
    public async Task TheNetworkRefusalDoesNotComeFromTheCallThatOpensThings()
    {
        // The network question has to be answered before the one call that opens a directory. That call cannot
        // answer through a mapped drive: it returns null, which reads as accepted and unverified. So a refusal
        // shows that the object manager answered. It does not show that the open was not made as well.
        using var mapped = DosDeviceAlias.MappedTo(UnreachableShare);

        var spelling = mapped.PathTo("session");

        await Assert.That(VolumeIdentity.Of(spelling).Kind).IsEqualTo(VolumeKind.Network);
        await Assert.That(VolumeIdentity.FinalNameOf(spelling)).IsNull();

        var verdict = CanonicalPath.Of(spelling, PathOrigin.Named, "directory");

        await Assert.That(verdict.Refusal!).Contains("is on a network path");

        // The control: FinalNameOf does answer for a directory it can open.
        using var scratch = await ScratchDirectory.CreateAsync("canonical-final-name-control");

        await Assert.That(VolumeIdentity.FinalNameOf(scratch.Path)).IsNotNull();
    }

    [Test]
    [Arguments(DriveLetterCase.Upper)]
    [Arguments(DriveLetterCase.Lower)]
    public async Task TheDeviceNamespaceIsRefusedWhileTheExtendedPrefixIsNormalised(DriveLetterCase casing)
    {
        // `\\?\` is a prefix over an ordinary path, and stripping it loses nothing. `\\.\` is the device
        // namespace, where `\\.\NUL` and `\\.\PhysicalDrive0` name devices.
        using var scratch = await ScratchDirectory.CreateAsync("canonical-device-namespace");

        var real = Path.Combine(casing.Spell(scratch.Path), "device-namespace");
        _ = Directory.CreateDirectory(real);

        var refused = CanonicalPath.Of(@"\\.\" + real, PathOrigin.Named, "directory");

        await Assert.That(refused.Canonical).IsNull();
        await Assert.That(refused.Refusal!).Contains("the device namespace");

        // The accepted form is the same string without the prefix, so the refusal hands the next call over.
        await Assert.That(refused.Refusal).Contains($"directory='{real}'", StringComparison.OrdinalIgnoreCase);

        // The extended prefix over the same directory is not refused.
        await Assert.That(CanonicalPath.Of(VolumeIdentity.ExtendedLengthPrefix + real, PathOrigin.Named, "directory").Refusal).IsNull();
    }

    [Test]
    [Arguments(DriveLetterCase.Upper)]
    [Arguments(DriveLetterCase.Lower)]
    public async Task ANameWindowsWillNotKeepVerbatimIsRefusedBeforeAnythingCanSilentlyRewriteIt(DriveLetterCase casing)
    {
        // Refused on the string, before `Path.GetFullPath`, which rewrites these names and does not reject them:
        // the caller would get a directory with another name than it asked for.
        using var scratch = await ScratchDirectory.CreateAsync("canonical-hostile-names");

        var root = casing.Spell(scratch.Path);

        // The controls: what the framework makes of them.
        await Assert.That(Path.GetFullPath(Path.Combine(root, "sess."))).IsEqualTo(Path.Combine(root, "sess"), StringComparison.OrdinalIgnoreCase);
        await Assert.That(Path.GetFullPath(Path.Combine(root, "sess "))).IsEqualTo(Path.Combine(root, "sess"), StringComparison.OrdinalIgnoreCase);
        await Assert.That(Path.GetFullPath(Path.Combine(root, "NUL"))).IsEqualTo(@"\\.\NUL");

        (string Spelling, string Because)[] hostile =
        [
            (Path.Combine(root, "sess."), "ends with"),
            (Path.Combine(root, "sess "), "ends with"),
            (Path.Combine(root, "NUL"), "reserved device name"),
            (Path.Combine(root, "NUL.png"), "reserved device name"),
            (Path.Combine(root, "sess:stream"), "alternate data stream"),
            (Path.Combine(root, "sess*"), "cannot appear"),
        ];

        foreach (var (spelling, because) in hostile)
        {
            var verdict = CanonicalPath.Of(spelling, PathOrigin.Named, "directory");

            await Assert.That(verdict.Canonical).IsNull();
            await Assert.That(verdict.Refusal!).Contains(because);
        }

        // And ordinary names are accepted: a dot or a space inside a segment, and a `..` segment.
        await Assert.That(CanonicalPath.Of(Path.Combine(root, "sess.one", "..", "sess two"), PathOrigin.Named, "directory").Refusal).IsNull();
    }

    [Test]
    [Arguments(DriveLetterCase.Upper)]
    [Arguments(DriveLetterCase.Lower)]
    public async Task AReadNeverAsksAQuestionThatCostsASyscallAndRefusesWhatThisBuildWouldNotHaveWritten(DriveLetterCase casing)
    {
        // Only the object manager can tell that a mapped drive is on the network, so a `Read` that accepts one
        // has not asked.
        using var mapped = DosDeviceAlias.MappedTo(UnreachableShare);

        await Assert.That(CanonicalPath.Of(mapped.PathTo("session"), PathOrigin.Read, "session").Refusal).IsNull();

        // `Named` refuses the same string, so the line above is about the origin.
        await Assert.That(CanonicalPath.Of(mapped.PathTo("session"), PathOrigin.Named, "session").Refusal).IsNotNull();

        using var scratch = await ScratchDirectory.CreateAsync("canonical-read");

        var root = casing.Spell(scratch.Path);
        var real = Path.Combine(root, "recorded");
        _ = Directory.CreateDirectory(real);

        // What a stored path may be: the spelling this build writes, and that spelling with a separator that a
        // model appended.
        await Assert.That(CanonicalPath.Of(real, PathOrigin.Read, "session").Canonical).IsEqualTo(real);
        await Assert.That(CanonicalPath.Of(real + Path.DirectorySeparatorChar, PathOrigin.Read, "session").Canonical).IsEqualTo(real);

        // A tilde is accepted: `Read` never calls GetFullPath, so it expands no short name, and a folder that a
        // person named `my~project` has to stay findable.
        var tilde = Path.Combine(root, "my~project");
        _ = Directory.CreateDirectory(tilde);

        await Assert.That(CanonicalPath.Of(tilde, PathOrigin.Read, "session").Canonical).IsEqualTo(tilde);

        string[] notCanonical =
        [
            VolumeIdentity.ExtendedLengthPrefix + real,
            Path.Combine(root, "elsewhere", "..", "recorded"),
            real.Replace('\\', '/'),
            @"\\10.255.255.1\share\session",
            @"relative\path",
            Path.Combine(root, "sess."),
        ];

        foreach (var spelling in notCanonical)
        {
            var verdict = CanonicalPath.Of(spelling, PathOrigin.Read, "session");

            await Assert.That(verdict.Canonical).IsNull();
            await Assert.That(verdict.Refusal).IsNotNull();
        }
    }

    [Test]
    [Arguments(DriveLetterCase.Upper)]
    [Arguments(DriveLetterCase.Lower)]
    public async Task An83SpellingNeverReachesASecondIdentityOnEitherKindOfVolume(DriveLetterCase casing)
    {
        // `Path.GetFullPath` expands a short name through the filesystem for the part that exists (.NET 10). But
        // 8.3 names are a setting of each volume, so the second half holds what is true on every volume: a path
        // that the filesystem calls something else is answered with that name. The run says which half it took.
        using var scratch = await ScratchDirectory.CreateAsync("canonical-short-name");

        var real = Path.Combine(casing.Spell(scratch.Path), "a real session directory");
        _ = Directory.CreateDirectory(real);

        var canonical = Named(real, "directory");
        var shortName = PathAliases.ShortNameOf(real);
        var volumeGeneratesShortNames = !string.Equals(shortName, real, StringComparison.OrdinalIgnoreCase);

        if (TestContext.Current?.OutputWriter is { } report)
        {
            await report.WriteLineAsync(
                volumeGeneratesShortNames
                    ? $"8.3 names ON for this volume: '{real}' is also '{shortName}'."
                    : $"8.3 names OFF for this volume: GetShortPathNameW returned '{real}' unchanged, so no short alias exists here and the backstop is asserted instead.");
        }

        if (volumeGeneratesShortNames)
        {
            await Assert.That(shortName).Contains("~");
            await NormalisesTo(shortName, canonical);
            await NormalisesTo(Path.Combine(shortName, "not", "created", "yet"), Path.Combine(canonical, "not", "created", "yet"));

            return;
        }

        // The whole string and not only a tilde, which a partly shortened path would get past.
        await Assert.That(shortName).IsEqualTo(real, StringComparison.OrdinalIgnoreCase);

        var link = Path.Combine(casing.Spell(scratch.Path), "short-name-backstop");
        await PathAliases.JunctionAsync(link, real);
        await NormalisesTo(link, canonical);
    }

    [Test]
    [Arguments(DriveLetterCase.Upper)]
    [Arguments(DriveLetterCase.Lower)]
    public async Task CaseAndTrailingSeparatorsAreNotAliasesBecauseTheyAreOneSessionByDesign(DriveLetterCase casing)
    {
        // A change of case and a trailing separator are the same session, so refusing them would be wrong.
        using var scratch = await ScratchDirectory.CreateAsync("canonical-case");

        var root = casing.Spell(scratch.Path);
        var directory = Path.Combine(root, "Mixed Case Session");
        _ = Directory.CreateDirectory(directory);

        string[] spellings =
        [
            directory,
            directory + Path.DirectorySeparatorChar,
            directory.ToUpperInvariant(),
            Path.Combine(root, "mixed case session"),
            Path.Combine(root, "elsewhere", "..", "Mixed Case Session"),
        ];

        foreach (var spelling in spellings)
        {
            var verdict = CanonicalPath.Of(spelling, PathOrigin.Named, "directory");

            await Assert.That(verdict.Refusal).IsNull();

            // The filesystem's own spelling, which all five end at.
            await Assert.That(verdict.Canonical).IsEqualTo(directory, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Test]
    public async Task AVolumeRootIsCanonicalForAListingAndStillNotASessionDirectory()
    {
        // `browserai_list` may be pointed at a whole volume and `browserai_init` may not take one as a session
        // directory, so the path function accepts a root and `SessionPath.For` refuses it.
        var verdict = CanonicalPath.Of(@"C:\", PathOrigin.Named, "directory");

        await Assert.That(verdict.Refusal).IsNull();

        // `C:` means the current directory on C and is not the root.
        await Assert.That(verdict.Canonical).IsEqualTo(@"C:\");

        _ = Assert.Throws<ArgumentException>(() => _ = SessionPath.For(verdict.Canonical!));
    }

    [Test]
    public async Task ThePrefixIsDerivedInExactlyOnePlaceAndCoversAWholeVolume()
    {
        // The one place that makes this prefix; HouseRuleTests keeps it the only one.
        await Assert.That(CanonicalPath.PrefixOf(@"C:\work")).IsEqualTo(@"C:\WORK\");
        await Assert.That(CanonicalPath.PrefixOf(@"C:\work\")).IsEqualTo(@"C:\WORK\");

        // A volume root already ends with a separator, and with a second one nothing is ever under it.
        await Assert.That(CanonicalPath.PrefixOf(@"C:\")).IsEqualTo(@"C:\");
    }

    /// <summary>
    /// More levels that do not exist than <c>CanonicalPath.AncestorWalkLimit</c> exhaust the walk. The path is
    /// then served in the caller's own spelling, with a note that quotes both it and the ancestor where the walk
    /// stopped.
    /// </summary>
    [Test]
    public async Task TheAncestorWalkGivesUpExactlyPastItsLimitAndSaysSoWhileStillAnsweringAPath()
    {
        // Under the profile and not under the checkout: the path past the limit must stay within
        // SessionPath.LongestSessionDirectory, and a longer checkout path would break it.
        using var scratch = await ScratchDirectory.CreateUnderProfileAsync("walk-limit");

        // Composed from the product's own bound, so that it stays the boundary when the constant moves.
        var inside = Compose(scratch.Path, CanonicalPath.AncestorWalkLimit - 2);
        var past = Compose(scratch.Path, CanonicalPath.AncestorWalkLimit + 2);

        await Assert.That(past.Length).IsLessThanOrEqualTo(SessionPath.LongestSessionDirectory)
            .Because($"the path past the walk's limit must still be one a session may name, and under '{scratch.Path}' it is {past.Length} characters");

        var shallow = CanonicalPath.Of(inside, PathOrigin.Named, "directory");

        await Assert.That(shallow.Refusal).IsNull();
        await Assert.That(shallow.Unestablished).IsNull();
        await Assert.That(shallow.Canonical).IsEqualTo(inside, StringComparison.OrdinalIgnoreCase);

        var deep = CanonicalPath.Of(past, PathOrigin.Named, "directory");

        // No refusal: the path is served, and the reason it could not be verified travels beside it.
        await Assert.That(deep.Refusal).IsNull();
        await Assert.That(deep.Canonical).IsEqualTo(past, StringComparison.OrdinalIgnoreCase);
        await Assert.That(deep.Unestablished).IsNotNull();
        await Assert.That(deep.Unestablished!).Contains("would not say what it calls");
        await Assert.That(deep.Unestablished!).Contains(past, StringComparison.OrdinalIgnoreCase);

        // The walk climbed AncestorWalkLimit levels from a path two deeper, so it stopped two levels beneath the
        // scratch folder.
        await Assert.That(deep.Unestablished!)
            .Contains(Compose(scratch.Path, CanonicalPath.AncestorWalkLimit + 2 - CanonicalPath.AncestorWalkLimit), StringComparison.OrdinalIgnoreCase);

        // And the path is one a session accepts; SessionToolTests shows the note in an `init` answer.
        await Assert.That(SessionPath.For(deep.Canonical!).FullPath).IsEqualTo(past, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A path with a given number of levels that do not exist.</summary>
    private static string Compose(string root, int levels)
    {
        var path = root;

        for (var level = 0; level < levels; level++)
        {
            path = Path.Combine(path, "L");
        }

        return path;
    }

    private static string Named(string spelling, string argument)
    {
        var verdict = CanonicalPath.Of(spelling, PathOrigin.Named, argument);

        return verdict.Canonical
            ?? throw new InvalidOperationException($"'{spelling}' was refused, and this test needs its canonical form: {verdict.Refusal}");
    }

    private static async Task NormalisesTo(string spelling, string canonical)
    {
        var verdict = CanonicalPath.Of(spelling, PathOrigin.Named, "directory");

        await Assert.That(verdict.Refusal).IsNull();

        // Without regard to case: GetFinalPathNameByHandleW always reports the drive letter in upper case, and
        // `canonical` carries the casing of the shell that started the host.
        await Assert.That(verdict.Canonical!).IsEqualTo(canonical, StringComparison.OrdinalIgnoreCase);

        // One identity.
        await Assert.That(SessionPath.For(verdict.Canonical!).Key).IsEqualTo(SessionPath.For(canonical).Key);
    }
}
