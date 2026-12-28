// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security.AccessControl;
using System.Text.Json;
using BrowserAI.Hosting;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging.Abstractions;
using Velopack.Locators;
using Velopack.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// The update path: the feed URL, the apply gate, the three timers, and the
/// things that must never appear in the product's source.
/// </summary>
/// <remarks>
/// <para>
/// <b>Everything here runs without an install, which is the whole reason the
/// seams exist.</b> Under a test host this process is not a Velopack install and
/// <c>VelopackLocator.Current</c> has never been set, so <c>UpdateService</c> is
/// driven through <see cref="IUpdateClient"/> and the install-shaped facts are
/// asserted on the source instead. What the seams cannot cover -- that a real
/// package applies, and that the browsers beside
/// <c>current\</c> survive it -- was run by hand against a real install and is
/// recorded in
/// [kb](../../internals/kb/packaging/velopack.md#the-update-lane-end-to-end-against-a-real-feed),
/// because it needs an installer this suite must never run.
/// </para>
/// <para>
/// <i>Corrected 2026-10-10 by addition: the apply gate's arms that drove the
/// live-instance census, <c>LiveInstances.Join</c> and <c>LiveInstances.Census</c>,
/// are retired, because the census was deleted that day by the maintainer's decision
/// "9 a", and each keeps a <c>RETIRED</c> remark where it stood. What is left of the
/// live set here is the gate's name and the reclaim of the markers builds before
/// 2026-10-08 left, which the stray sweep runs.</i>
/// </para>
/// </remarks>
internal sealed class UpdateTests
{
    // ---- The feed URL: the worst hazard in the section -----------------------

    /// <summary>
    /// The shipped channel-in-the-URL bug, refused and not reproduced.
    /// </summary>
    /// <remarks>
    /// A base URL ending in the channel makes Velopack fetch
    /// <c>{base}/{channel}/releases.{channel}.json</c>, which 404s and surfaces
    /// as *"no update available"*. It bricked auto-update for three shipped
    /// versions of a sibling project and the only recovery was a manual
    /// reinstall of every client -- which is why this is a refusal at
    /// construction and not a comment.
    /// </remarks>
    [Test]
    public async Task AFeedUrlCarryingTheChannelIsRefused()
    {
        var failure = Assert.Throws<ArgumentException>(
            () => UpdateFeed.Create("https://example.invalid/browserai/win", "win"));

        await Assert.That(failure!.Message).Contains("releases.win.json");
        await Assert.That(failure.Message).Contains("ExplicitChannel");

        // Case does not save it: the composed path is what 404s, and NTFS would
        // resolve the directory either way.
        _ = Assert.Throws<ArgumentException>(() => UpdateFeed.Create("https://example.invalid/browserai/WIN/", "win"));
    }

    /// <summary>An empty channel is a channel, not "unset".</summary>
    /// <remarks>
    /// Velopack null-coalesces <c>ExplicitChannel</c>, so an empty string
    /// reaches the composer and produces <c>releases..json</c>.
    /// </remarks>
    [Test]
    public async Task AnEmptyChannelIsRefusedBecauseItComposesReleasesDotDotJson()
    {
        var failure = Assert.Throws<ArgumentException>(() => UpdateFeed.Create("https://example.invalid/browserai", " "));

        await Assert.That(failure!.Message).Contains("releases..json");
    }

    /// <summary>
    /// <c>vpk</c> lower-cases the channel and the client does not.
    /// </summary>
    /// <remarks>
    /// The two therefore agree on NTFS and disagree on a case-sensitive object
    /// store, which is exactly a sibling project's S3 setup -- a feed that works
    /// on the developer's machine and 404s in production.
    /// </remarks>
    [Test]
    public async Task AChannelThatIsNotLowerCaseIsRefused()
    {
        var failure = Assert.Throws<ArgumentException>(() => UpdateFeed.Create("https://example.invalid/browserai", "Beta"));

        await Assert.That(failure!.Message).Contains("beta");
    }

    /// <summary>The composed URL is the one Velopack will actually request.</summary>
    [Test]
    public async Task TheManifestUrlIsComposedTheWayVelopackComposesIt()
    {
        var feed = UpdateFeed.Create("https://example.invalid/browserai/", "win");

        await Assert.That(feed.BaseUrl).IsEqualTo("https://example.invalid/browserai");
        await Assert.That(feed.ManifestUrl).IsEqualTo("https://example.invalid/browserai/releases.win.json");
        await Assert.That(feed.IsLocalDirectory).IsFalse();
    }

    /// <summary>
    /// A directory feed is accepted and says so, because a green update test
    /// against one has not tested the feed.
    /// </summary>
    [Test]
    public async Task ALocalDirectoryFeedIsAcceptedAndDeclaresItself()
    {
        using var scratch = await ScratchDirectory.CreateAsync("update-feed");
        var feed = UpdateFeed.Create(scratch.Path);

        await Assert.That(feed.IsLocalDirectory).IsTrue();
        await Assert.That(feed.Channel).IsEqualTo("win");
    }

    /// <summary>
    /// The real production feed URL must resolve over HTTP and return a manifest.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Corrected 2026-09-15 (previously "It is skipped rather than absent,
    /// and rather than faked. <c>UpdateConfiguration.ProductionBaseUrl</c> is
    /// <c>null</c>: the feed will be a public GitHub repository ... and nothing
    /// has been published. There is no URL to resolve").</b> There is a URL and
    /// it resolves; the skip is gone and so is the debt it carried.
    /// </para>
    /// <para>
    /// <b>A 200 is not the assertion any more, because a 200 was measured
    /// carrying the WRONG BODY.</b> On 2026-09-15, for about two minutes after
    /// the release assets were replaced,
    /// <c>releases/latest/download/releases.win.json</c> answered 200 with the
    /// <b>previous</b> manifest -- <c>Age: 2701</c> on the response, the API
    /// correct throughout -- so a check that read only the status code would have
    /// reported a feed that was serving a package nobody could download. The
    /// body is therefore read for what it names: the pack id this build installs
    /// under, and a version no older than the first release published under that
    /// id.
    /// </para>
    /// <para>
    /// <b>The positive control is the body that was actually served.</b> It is
    /// the August manifest, pack id <c>BrowserAI</c> at version <c>1.0.0</c>,
    /// recovered verbatim from the archived release evidence
    /// (<c>Releases/archive/BrowserAI-1.0.0-manifest/release-evidence.md</c>,
    /// where it was recorded when the id changed) and not reconstructed -- and
    /// it fails on the id while passing every other check, which is exactly the
    /// shape the stale response had.
    /// </para>
    /// <para>
    /// <b>A local HTTP server would satisfy this test and prove nothing</b>, which
    /// is why one is not used. [TESTING.md](../../internals/TESTING.md) is explicit that
    /// this assertion cannot be made hermetically: a directory source composes
    /// paths differently and will pass where production 404s, and a served
    /// stand-in composes them the same way as the real one *by construction*
    /// and not by evidence. What has to be checked is the URL somebody
    /// actually typed, against the storage somebody actually configured -- the
    /// exact pair that bricked a production deployment's auto-update for three
    /// shipped versions.
    /// </para>
    /// <para>
    /// <i>Corrected 2026-12-28 (previously two paragraphs that said a feed was still to be
    /// published and that this arm's skip held up the first release)</i>: the feed is
    /// published, and the arm has asked it on every run since 2026-08-17. The pack, the
    /// delta, the apply, the rollback and the survival of the browsers are in
    /// [kb](../../internals/kb/packaging/velopack.md#the-update-lane-end-to-end-against-a-real-feed).
    /// </para>
    /// </remarks>
    [Test]
    public async Task TheProductionFeedUrlResolvesOverHttpAndReturnsAManifest()
    {
        await Assert.That(UpdateConfiguration.ProductionBaseUrl).IsNotNull();

        var feed = UpdateFeed.Create(UpdateConfiguration.ProductionBaseUrl!);
        using var http = new HttpClient();

        using var answer = await http.GetAsync(new Uri(feed.ManifestUrl));

        await Assert.That((int)answer.StatusCode).IsEqualTo(200);

        var body = await answer.Content.ReadAsStringAsync();

        await Assert.That(body).Contains("\"Assets\"");

        // ⚠️ THE CONTENT, not the status. A 200 carrying the previous manifest
        // is what the CDN served for about two minutes after the assets were
        // replaced.
        await Assert.That(string.Join(Environment.NewLine, FeedComplaints(body))).IsEmpty();

        // ⚠️ THE POSITIVE CONTROL. The body that really was served, recovered
        // from the archived release evidence. It parses, it carries `Assets`,
        // its version is exactly the floor -- and it names the OLD pack id, which
        // is the one thing that tells a stale feed from a current one. Without
        // this, a check that had stopped reading the id would report the live
        // feed correct and pass.
        var stale = FeedComplaints(StaleAugustManifest);

        await Assert.That(stale.Count).IsEqualTo(1);
        await Assert.That(stale[0]).Contains(FirstPackId);
        await Assert.That(stale[0]).Contains("BrowserAI'");
    }

    /// <summary>
    /// The feed body that was served with HTTP 200 for about two minutes after
    /// the 2026-09-15 release replaced the assets, recorded verbatim.
    /// </summary>
    /// <remarks>
    /// Recovered from <c>Releases/archive/BrowserAI-1.0.0-manifest/release-evidence.md</c>,
    /// which is a sealed dated record, and not reconstructed from its shape:
    /// a control assembled by hand tests the assembler.
    /// </remarks>
    private const string StaleAugustManifest =
        "{\"Assets\":[{\"PackageId\":\"BrowserAI\",\"Version\":\"1.0.0\",\"Type\":\"Full\","
        + "\"FileName\":\"BrowserAI-1.0.0-full.nupkg\",\"SHA1\":\"3F5A924DCA12B9BA1B4BCD4C7C7AFBAE1465156E\","
        + "\"SHA256\":\"D4BCCF54BB6F3BEF2FC8237E40307024880708053B4A43D1A54A3A4AE0ED9074\",\"Size\":49106362}]}";

    /// <summary>
    /// The pack id the first release under the current layout was published
    /// under, and the version it carried.
    /// </summary>
    /// <remarks>
    /// <b>The floor is a published fact and not a policy</b>: 1.0.0 is the
    /// first version ever published under <c>BrowserAI.app</c>, so a feed naming
    /// anything older is serving something from before the layout split.
    /// </remarks>
    private static string FirstPackId => ReleaseLayout.PackId;

    private static readonly Version FirstPublishedVersion = new(1, 0, 0);

    /// <summary>
    /// Everything wrong with a feed manifest body, as sentences.
    /// </summary>
    /// <remarks>
    /// A list and not a bool, so the live arm and the control can be the
    /// same reading: the control asserts <i>which</i> complaint the stale body
    /// produces, which a boolean could not distinguish from a body that was
    /// wrong in three ways at once.
    /// </remarks>
    /// <param name="body">The manifest as served.</param>
    /// <returns>One sentence per complaint; empty when the feed is current.</returns>
    private static List<string> FeedComplaints(string body)
    {
        var complaints = new List<string>();

        JsonDocument parsed;

        try
        {
            parsed = JsonDocument.Parse(body);
        }
        catch (JsonException failure)
        {
            return [$"the feed did not parse as JSON: {failure.Message}"];
        }

        using (parsed)
        {
            if (!parsed.RootElement.TryGetProperty("Assets", out var assets) || assets.GetArrayLength() is 0)
            {
                return ["the feed carries no Assets, so there is nothing for an installed BrowserAI to resolve"];
            }

            var ids = new List<string>();
            var newest = new Version(0, 0, 0);

            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.TryGetProperty("PackageId", out var id) && id.GetString() is { } named)
                {
                    ids.Add(named);
                }

                if (asset.TryGetProperty("Version", out var version)
                    && Version.TryParse(version.GetString()?.Split('-')[0], out var parsedVersion)
                    && parsedVersion is not null
                    && parsedVersion > newest)
                {
                    newest = parsedVersion;
                }
            }

            if (!ids.Contains(FirstPackId, StringComparer.OrdinalIgnoreCase))
            {
                complaints.Add(
                    $"the feed names {(ids.Count is 0 ? "no package id at all" : $"'{string.Join("', '", ids)}'")}"
                    + $" rather than '{FirstPackId}', so an installed BrowserAI would find nothing to update from"
                    + " -- which is what a stale cached response looks like");
            }

            if (newest < FirstPublishedVersion)
            {
                complaints.Add(
                    $"the newest version in the feed is {newest}, older than {FirstPublishedVersion},"
                    + " which is the first version ever published under this pack id");
            }
        }

        return complaints;
    }

    // ---- The apply gate ------------------------------------------------------

    // RETIRED 2026-10-10: ASecondLiveInstanceIsSeenAndTheFirstThenRefusesToApply,
    // which held that one process that had joined the live set was alone, that two
    // were not, and that releasing one handle made the other alone again. It drove
    // LiveInstances.Join and AmIAlone, which no product path called after the
    // one-binary build of 2026-10-08, and they were deleted with the census by the
    // maintainer's decision "9 a". The handle the arm turned on is the reclaim's
    // too, and AHeldMarkerSurvivesTheReclaimAndTheSameMarkerGoesOnceItIsReleased
    // holds it below.

    // RETIRED 2026-10-10: AMarkerWhoseHolderIsGoneIsReclaimedRatherThanCountedForever,
    // which held that a join and a census next to a marker nobody held answered
    // alone and removed the marker. It drove LiveInstances.Join and AmIAlone,
    // deleted with the census that day. The removal is the reclaim's, held below by
    // AHeldMarkerSurvivesTheReclaimAndTheSameMarkerGoesOnceItIsReleased and by the
    // positive control of AReclaimWhosePeerHoldsTheGateSkipsAtOnceAndRemovesNothing.

    /// <summary>
    /// The live-instance name comes out of the same canonicalisation every other
    /// directory-keyed name does.
    /// </summary>
    [Test]
    public async Task TheLiveSetIsKeyedOnTheInstallRootWithTheOneCanonicalisation()
    {
        var name = LiveInstances.MutexNameFor(@"C:\Users\x\AppData\Local\BrowserAI.app");
        var other = LiveInstances.MutexNameFor(@"c:\users\x\appdata\local\browserai.app\");

        await Assert.That(name).StartsWith(LockScopes.PerDirectoryPrefix);
        await Assert.That(name).IsEqualTo(other);
    }

    // ---- Liveness is three-valued -------------------------------------------

    // RETIRED 2026-10-10: EveryCensusAnswerOtherThanAloneStillReadsAsNotAloneToTheUpdater,
    // which drove the census through Alone, NotAlone and Undetermined with real
    // joins and required AmIAlone to read true for the first alone. The census, its
    // three answers and AmIAlone were deleted that day by the maintainer's decision
    // "9 a": nothing called them after the one-binary build of 2026-10-08, when the
    // background's update core began to decide when an update installs.

    // RETIRED 2026-10-10: AMarkerThatCannotBeOpenedIsLeftAloneAndMakesTheCensusUndeterminedRatherThanAlone,
    // which held that a marker this token could not open made the census
    // undetermined, naming the marker, and that the reclaim left it where it was.
    // The census half went with the census that day; the reclaim half is carried
    // over below as AMarkerThatCannotBeOpenedIsLeftAloneByTheReclaimAndNamedInItsReason.

    // ---- Reclaiming the markers ---------------------------------------------

    /// <summary>
    /// A marker whose held-ness cannot be established is left exactly where it is,
    /// counted as undetermined, and named in the pass's reason.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Carried over 2026-10-10 from
    /// <c>AMarkerThatCannotBeOpenedIsLeftAloneAndMakesTheCensusUndeterminedRatherThanAlone</c></b>,
    /// whose census half went with the census. A file this pass cannot open is a
    /// file it knows nothing about, and removing one on that basis is how a live
    /// instance would become invisible. The assertion is on the <i>reason</i> as much
    /// as on the count, for the reason the census half gave: a pass that cannot say
    /// which path it could not read leaves a maintainer nothing to act on.
    /// </para>
    /// <para>
    /// <b>Watched red 2026-10-10</b> against a walk that removed a marker it could
    /// not settle as though it were free.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AMarkerThatCannotBeOpenedIsLeftAloneByTheReclaimAndNamedInItsReason()
    {
        using var scratch = await ScratchDirectory.CreateAsync("update-live-denied");
        var paths = new LocalAppDataPaths(scratch.Path);

        _ = Directory.CreateDirectory(LiveInstances.DirectoryUnder(paths.RootAppDir));

        var stranger = Path.Combine(LiveInstances.DirectoryUnder(paths.RootAppDir), "4242-cannot-be-read.live");
        await File.WriteAllTextAsync(stranger, string.Empty);

        LiveMarkerReclaim reclaim;

        // WriteData and not ReadData: the probe asks for ReadWrite, so denying
        // the write half refuses it while leaving the directory enumerable and
        // the file readable -- which is what makes this an unanswered question
        // and not a directory that vanished. The pass runs INSIDE the denial,
        // because the denial is the whole condition.
        using (DirectoryDenial.Apply(
            LiveInstances.DirectoryUnder(paths.RootAppDir),
            FileSystemRights.WriteData,
            InheritanceFlags.ObjectInherit,
            PropagationFlags.InheritOnly))
        {
            reclaim = await LiveInstances.ReclaimStaleMarkersAsync(paths.RootAppDir, NullLogger.Instance);
        }

        await Assert.That(reclaim.Outcome).IsEqualTo(LiveMarkerReclaimOutcome.Ran);
        await Assert.That(reclaim.Reclaimed).IsEqualTo(0);
        await Assert.That(reclaim.Undetermined).IsEqualTo(1);
        await Assert.That(reclaim.Why!).Contains(stranger);
        await Assert.That(File.Exists(stranger)).IsTrue();

        // The positive control: with the denial lifted the same marker is
        // reclaimed, so the answer above came from the ACL and not from
        // something structural about this directory.
        await Assert.That((await LiveInstances.ReclaimStaleMarkersAsync(paths.RootAppDir, NullLogger.Instance)).Reclaimed).IsEqualTo(1);
        await Assert.That(File.Exists(stranger)).IsFalse();
    }

    /// <summary>
    /// The reclaim removes a marker nobody holds and <b>leaves a held one
    /// exactly where it is</b> -- proved in both directions with the same file.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This is the positive control the reclaim is not allowed to ship
    /// without.</b> Reclaiming another process's live marker would make a running
    /// instance invisible to every later census and therefore killable by an
    /// update apply, so <i>it did not delete the held one</i> has to be
    /// distinguished from <i>it did not delete anything</i>. The same marker is
    /// released and the pass is run again: a reclaim that removed nothing at all
    /// fails the second half, and a reclaim that removed everything fails the
    /// first.
    /// </para>
    /// <para>
    /// <b>The handle is the product's own</b> --
    /// <c>FileAccess.ReadWrite, FileShare.Read</c>, byte for byte what
    /// <c>LiveInstances.Join</c> takes -- so what is being asserted is the
    /// kernel's sharing rule and not a convention this test invented.
    /// <i>Corrected 2026-10-10 by addition: that join was deleted with the census
    /// that day, and the open is what a build from before 2026-10-08 still holds its
    /// marker with.</i>
    /// </para>
    /// <para>
    /// <b>In-process, deliberately.</b> Sharing modes are enforced by the kernel
    /// against handles, not against processes, so a second holder is refused
    /// whether it is in this process or another one -- which is the same argument
    /// <c>ASecondLiveInstanceIsSeenAndTheFirstThenRefusesToApply</c>
    /// already makes. <i>Corrected 2026-10-10 by addition: that arm was retired
    /// that day with the census it drove.</i>
    /// </para>
    /// </remarks>
    [Test]
    public async Task AHeldMarkerSurvivesTheReclaimAndTheSameMarkerGoesOnceItIsReleased()
    {
        using var scratch = await ScratchDirectory.CreateAsync("update-live-reclaim");
        var paths = new LocalAppDataPaths(scratch.Path);

        _ = Directory.CreateDirectory(LiveInstances.DirectoryUnder(paths.RootAppDir));

        var held = Path.Combine(LiveInstances.DirectoryUnder(paths.RootAppDir), "1234-held-by-a-peer.live");
        var stale = Path.Combine(LiveInstances.DirectoryUnder(paths.RootAppDir), "4242-nobody-is-there.live");

        await File.WriteAllTextAsync(stale, string.Empty);

        var peer = new FileStream(held, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, bufferSize: 1, FileOptions.Asynchronous);

        try
        {
            var first = await LiveInstances.ReclaimStaleMarkersAsync(paths.RootAppDir, NullLogger.Instance);

            await Assert.That(first.Outcome).IsEqualTo(LiveMarkerReclaimOutcome.Ran);
            await Assert.That(first.Held).IsEqualTo(1);
            await Assert.That(first.Reclaimed).IsEqualTo(1);
            await Assert.That(first.Undetermined).IsEqualTo(0);

            // THE INVARIANT. A peer's marker is another process's proof of life.
            await Assert.That(File.Exists(held)).IsTrue();
            await Assert.That(File.Exists(stale)).IsFalse();
        }
        finally
        {
            await peer.DisposeAsync();
        }

        // The other half of the control: nothing about that file made it
        // un-reclaimable except the handle, and the handle is gone.
        var second = await LiveInstances.ReclaimStaleMarkersAsync(paths.RootAppDir, NullLogger.Instance);

        await Assert.That(second.Outcome).IsEqualTo(LiveMarkerReclaimOutcome.Ran);
        await Assert.That(second.Held).IsEqualTo(0);
        await Assert.That(second.Reclaimed).IsEqualTo(1);
        await Assert.That(File.Exists(held)).IsFalse();
    }

    /// <summary>
    /// The live-instance set's gate is in a namespace of its <b>own</b>, so a
    /// session opened on the install root cannot collide with it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>It used to be the same name.</b> <c>LiveInstances.MutexNameFor</c> was
    /// <c>SessionPath.For(rootAppDir).MutexName</c> -- the same construction
    /// and the same namespace a session's per-directory gate uses -- so a session
    /// opened on <c>%LOCALAPPDATA%\BrowserAI</c> collided <i>exactly</i>, and
    /// nothing refuses that path: <c>CanonicalPath</c> refuses network
    /// paths and aliased spellings, and the install root is neither.
    /// </para>
    /// <para>
    /// <b>What that cost was silent and permanent.</b>
    /// <c>LiveInstances.Join</c> waits
    /// <c>LockScopes.LiveInstanceGate</c>, five seconds (both deleted 2026-10-10,
    /// with the census); queued behind a
    /// hold of the 120-second <see cref="LockScopes.PerDirectoryGate"/> it
    /// expires, and a failed join costs that process <b>its whole ability to
    /// update, for its whole life</b>, with one log line. Found by
    /// <a href="../../internals/reviews/2026-08-18-adversarial-locking.md">the
    /// adversarial review</a>, B3, and triaged 2026-08-23.
    /// </para>
    /// <para>
    /// <b>The remedy is the one the review named and the one this product had
    /// already used once</b> -- <c>BrowserProvisioner.MutexPrefix</c> is
    /// <c>Global\BrowserAI-Provision-</c> for the same reason. Asserted as
    /// <i>different from</i> the per-directory name and not as a literal, so
    /// it stays true if either construction is ever changed.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheLiveSetsGateCannotCollideWithASessionOpenedOnTheInstallRoot()
    {
        using var scratch = await ScratchDirectory.CreateAsync("update-live-namespace");

        // ⚠️ AN INSTALL ROOT, SPELLED AS ONE -- 2026-09-15. It used to be
        // `new LocalAppDataPaths(scratch.Path).RootAppDir`, which is the DATA
        // root, and the two were the same directory until the layout split. The
        // live set is keyed to the install root because that is the set
        // force_stop_package terminates, so a scratch install root is what this
        // arm is about and the data seam does not appear in it at all.
        var installRoot = scratch.Path;

        var live = LiveInstances.MutexNameFor(installRoot);
        var asASession = SessionPath.For(installRoot).MutexName;

        // ⚠️ THE CLAIM. One directory, two scopes, two names.
        await Assert.That(live).IsNotEqualTo(asASession);

        // Still machine-wide, and still in this product's namespace: a fix that
        // reached for Local\ would satisfy the line above and remove the lock
        // precisely where it is needed.
        await Assert.That(live).StartsWith(LockScopes.GlobalPrefix);
        await Assert.That(asASession).StartsWith(LockScopes.GlobalPrefix);

        // And it is still a function of the root, so two roots do not share one
        // live set -- which is the property the old name did have.
        using var other = await ScratchDirectory.CreateAsync("update-live-namespace-other");

        await Assert.That(LiveInstances.MutexNameFor(other.Path)).IsNotEqualTo(live);
    }

    /// <summary>
    /// A peer holding the gate makes the reclaim <b>skip instantly</b> and
    /// not wait, and nothing is touched while it does.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This is what stops a hundred starting processes becoming a thundering
    /// herd.</b> The gate is taken at <see cref="LockScopes.NeverWaits"/> -- one
    /// process reclaims and the rest pay an acquire and leave -- which is the
    /// discipline the stray sweep already applies machine-wide, reused and
    /// not reinvented. The mutex is held on <i>another thread</i> because a
    /// Windows mutex is owned by the thread that waited on it, so this thread
    /// would otherwise be granted it recursively and the test would prove
    /// nothing.
    /// </para>
    /// <para>
    /// ⚠️ <b>There is no clock in this test, and there was one until
    /// 2026-08-23.</b> It bounded <c>Stopwatch.Elapsed</c> by
    /// <c>LockScopes.LiveInstanceGate</c>, deleted 2026-10-10, and said, in as many words,
    /// <i>"nothing about a machine's load can approach it, because the work
    /// bounded is one zero-timeout acquire"</i>. <b>That sentence was falsified:
    /// one full-suite run in seven on 2026-08-20 measured 5 s 248 ms</b> -- not
    /// in the acquire, which structurally cannot block at a zero timeout, but in
    /// the thread being descheduled while the same tree's suite duration varied
    /// between 1 m 56 s and 5 m 59 s from load outside the repository. <b>A
    /// wall-clock bound of five seconds sat inside that noise.</b>
    /// </para>
    /// <para>
    /// <b>What replaced it is the gate's own record of the wait it was asked
    /// for</b> -- <see cref="MachineMutex.LastAcquireTimeout"/>, surfaced on
    /// <see cref="LiveMarkerReclaim.GateWait"/> -- which a starved thread cannot
    /// move. <b>It is a weaker claim and that is stated, not glossed:</b>
    /// the assertion is now <i>the pass asked not to wait</i> and not <i>the
    /// pass did not wait</i>. An edit that passed a real timeout is still caught;
    /// an edit that slept beside the acquire is not, and no clock this suite can
    /// run on this machine would have caught it either. See
    /// <c>internals/QUESTIONS.md</c> §15.
    /// </para>
    /// </remarks>
    [Test]
    public async Task AReclaimWhosePeerHoldsTheGateSkipsAtOnceAndRemovesNothing()
    {
        using var scratch = await ScratchDirectory.CreateAsync("update-live-contended");
        var paths = new LocalAppDataPaths(scratch.Path);

        _ = Directory.CreateDirectory(LiveInstances.DirectoryUnder(paths.RootAppDir));
        var stale = Path.Combine(LiveInstances.DirectoryUnder(paths.RootAppDir), "4242-nobody-is-there.live");
        await File.WriteAllTextAsync(stale, string.Empty);

        // Kept, not discarded, because it is the PRECONDITION: a peer that did
        // not take the gate would leave the assertions below measuring a skip
        // that happened for some other reason. Held by the hold's own thread
        // since 2026-10-11, decision 54 (previously a thread of this arm's own,
        // signalled and joined, whose release of a mutex it did not own would
        // have thrown on a background thread).
        using var gate = MachineMutex.Create(LiveInstances.MutexNameFor(paths.RootAppDir));

        // Corrected 2026-10-10 (previously "LockScopes.LiveInstanceGate", deleted
        // that day with the census): the peer waits for a free gate by a hang
        // detector, and the precondition below says whether it got it.
        var hold = await gate.HoldAsync(TestDefaults.InProcessHang);
        var acquisition = hold.Acquisition;

        LiveMarkerReclaim skipped;

        try
        {
            skipped = await LiveInstances.ReclaimStaleMarkersAsync(paths.RootAppDir, NullLogger.Instance);
        }
        finally
        {
            await hold.DisposeAsync();
        }

        // The precondition is asserted before anything that depends on it.
        await Assert.That(acquisition).IsNotEqualTo(MutexAcquisition.NotAcquired);

        await Assert.That(skipped.Outcome).IsEqualTo(LiveMarkerReclaimOutcome.Skipped);
        await Assert.That(skipped.Reclaimed).IsEqualTo(0);
        await Assert.That(File.Exists(stale)).IsTrue();

        // ⚠️ THE ONLY THING THAT SEPARATES "skipped at once" FROM "waited five
        // seconds and then skipped" -- both of which return Skipped. It is the
        // timeout the acquire was HANDED, recorded by the acquire itself and read
        // back off the gate the pass used, so a descheduled thread cannot move it
        // and no wall clock is consulted. A version that passed
        // LockScopes.LiveInstanceGate here would report five seconds and fail.
        // (That wait was deleted on 2026-10-10 with the census; any real timeout
        // passed here would be reported the same way.)
        //
        // It proves the ARGUMENT, not the absence of a delay: a Thread.Sleep
        // beside the acquire would still pass. That is a real weakening of the
        // claim the old stopwatch made, and it is taken deliberately, because the
        // stopwatch's own claim -- "nothing about a machine's load can approach
        // it" -- was measured false at 5.2 s on 2026-08-20.
        await Assert.That(skipped.GateWait).IsEqualTo(LockScopes.NeverWaits);

        // The positive control: the same call, the same directory, nothing
        // holding the gate. A skip that was really a no-op would fail here.
        await Assert.That((await LiveInstances.ReclaimStaleMarkersAsync(paths.RootAppDir, NullLogger.Instance)).Reclaimed).IsEqualTo(1);
        await Assert.That(File.Exists(stale)).IsFalse();
    }

    // ---- The service ---------------------------------------------------------

    // RETIRED 2026-10-08: AnUpdateIsStagedButNotAppliedWhileAnotherInstanceIsLive, which drove UpdateService, a server's own
    // update lane. That update lane went with the in-process server when the one resident
    // background took its place (S a); BackgroundUpdates is the only update core.

    // RETIRED 2026-10-08: AnUndeterminedCensusStagesTheUpdateExactlyAsANotAloneOneDoes, which drove UpdateService, a server's own
    // update lane. That update lane went with the in-process server when the one resident
    // background took its place (S a); BackgroundUpdates is the only update core.

    // RETIRED 2026-10-08: TheStagedLineSaysHowManyItIsWaitingOnAndWhatWasAlreadyFetched, which drove UpdateService, a server's own
    // update lane. That update lane went with the in-process server when the one resident
    // background took its place (S a); BackgroundUpdates is the only update core.

    // RETIRED 2026-10-08: AloneTheSamePassAppliesAndAsksForShutdownRatherThanExiting, which drove UpdateService, a server's own
    // update lane. That update lane went with the in-process server when the one resident
    // background took its place (S a); BackgroundUpdates is the only update core.

    // RETIRED 2026-10-08: AStagedUpdateThatIsBlockedWakesTheCoordinatorAndNoOtherOutcomeDoes, which drove UpdateService, a server's own
    // update lane. That update lane went with the in-process server when the one resident
    // background took its place (S a); BackgroundUpdates is the only update core.

    // RETIRED 2026-10-08: NothingOnOfferIsAQuietPass, which drove UpdateService, a server's own
    // update lane. That update lane went with the in-process server when the one resident
    // background took its place (S a); BackgroundUpdates is the only update core.

    // RETIRED 2026-10-08: AFeedThatThrowsDoesNotTakeTheProcessWithIt, which drove UpdateService, a server's own
    // update lane. That update lane went with the in-process server when the one resident
    // background took its place (S a); BackgroundUpdates is the only update core.

    // RETIRED 2026-10-08: ProgressResetsTheStallTimerSoASlowButMovingDownloadSurvives, which drove UpdateService, a server's own
    // update lane. That update lane went with the in-process server when the one resident
    // background took its place (S a); BackgroundUpdates is the only update core.

    /// <summary>
    /// The three budgets are ordered, and the tripwire is outside the other two
    /// combined.
    /// </summary>
    /// <remarks>
    /// Asserted, not commented, because the outer deadline stops being a
    /// crash tripwire the moment it is small enough to fire on a slow link -- at
    /// which point it is a second absolute timeout and the design has silently
    /// become the one-timer version it was written against.
    /// </remarks>
    [Test]
    public async Task TheOuterDeadlineIsATripwireRatherThanASecondBudget()
    {
        await Assert.That(UpdateBudgets.StallBudget).IsLessThan(UpdateBudgets.AbsoluteBudget);
        await Assert.That(UpdateBudgets.CrashTripwire).IsGreaterThan(UpdateBudgets.AbsoluteBudget + UpdateBudgets.StallBudget);

        // ⚠️ AND THE CHECK IS INSIDE IT TOO, added 2026-09-24. This is the
        // arithmetic the tripwire's own remarks claim, and until the check had a
        // budget it was FALSE: 30 minutes of unbounded check plus a 30-minute
        // download is 60 against a 45-minute tripwire, so a pass in which every
        // timer behaved could reach the deadline that exists to prove one did not.
        await Assert.That(UpdateBudgets.CheckBudget + UpdateBudgets.AbsoluteBudget)
            .IsLessThanOrEqualTo(UpdateBudgets.CrashTripwire)
            .Because("the tripwire says reaching it means an inner timer failed; that is only true while the inner timers fit inside it");

        // And the budgets record is the product's own four and nothing else, so a
        // test that scales them is scaling what ships.
        await Assert.That(UpdateBudgets.Default.Check).IsEqualTo(UpdateBudgets.CheckBudget);
        await Assert.That(UpdateBudgets.Default.Absolute).IsEqualTo(UpdateBudgets.AbsoluteBudget);
        await Assert.That(UpdateBudgets.Default.Stall).IsEqualTo(UpdateBudgets.StallBudget);
        await Assert.That(UpdateBudgets.Default.Tripwire).IsEqualTo(UpdateBudgets.CrashTripwire);
    }

    /// <summary>
    /// Running uninstalled is a supported configuration and must not warn -- and
    /// a genuine locator failure still must.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The record this demotes fired on every startup of a binary Velopack did
    /// not install</b> -- <c>dotnet run</c>, every test host, and the configuration
    /// CI runs in -- at <c>Warning</c>, on stderr, which is the stream this project
    /// relies on for diagnosis. A hundred of them per saturation run, every one
    /// of them saying that nothing was wrong.
    /// </para>
    /// <para>
    /// <b>What makes the demotion safe is that the two cases ARE distinguishable
    /// from outside Velopack, and the arms below are the proof.</b> The
    /// not-installed notice is one sentence emitted from one branch at
    /// <c>Warn</c>; upstream's other warnings and all of its errors carry
    /// different text and different levels. The <c>Error</c> arm matters most:
    /// upstream's message admits it cannot tell <i>not installed</i> from
    /// <i>packaged improperly</i>, and the record that DOES tell them apart --
    /// <i>"unable to locate a valid manifest file"</i> -- is logged at
    /// <c>Error</c> and is untouched.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task OnlyTheNotInstalledNoticeIsDemotedAndOnlyWhenNotInstalled()
    {
        const string Notice =
            "Failed to initialize WindowsVelopackLocator. This could be because the program is not installed or packaged properly.";

        // The one routine case: warning level, upstream's own sentence, and a
        // process that really is not an install.
        await Assert.That(VelopackStartup.IsRoutineNotInstalledNotice(VelopackLogLevel.Warning, Notice, installed: false)).IsTrue();

        // An INSTALLED process saying it cannot locate itself is a real problem,
        // whatever the text.
        await Assert.That(VelopackStartup.IsRoutineNotInstalledNotice(VelopackLogLevel.Warning, Notice, installed: true)).IsFalse();

        // Error is never demoted. This is the arm that keeps a genuinely broken
        // package loud: upstream logs "unable to locate a valid manifest file" at
        // Error from the branch that distinguishes broken from absent.
        await Assert.That(VelopackStartup.IsRoutineNotInstalledNotice(VelopackLogLevel.Error, Notice, installed: false)).IsFalse();

        await Assert.That(VelopackStartup.IsRoutineNotInstalledNotice(
            VelopackLogLevel.Error,
            @"Update.exe in parent dir, but unable to locate a valid manifest file at: C:\x\sq.version",
            installed: false)).IsFalse();

        // Upstream's other WARNINGS are not this one and stay at Warning.
        foreach (var other in new[]
        {
            "Update.exe in parent dir, Legacy app-* directory detected, sq.version not found. Using directory name for AppId and Version.",
            "Running in deeply nested directory. This is not an advised use-case.",
        })
        {
            await Assert.That(VelopackStartup.IsRoutineNotInstalledNotice(VelopackLogLevel.Warning, other, installed: false)).IsFalse();
        }

        // A null message must not be treated as the notice, and the matched
        // clause is upstream's leading sentence and not the whole record --
        // so a reword of the second half changes nothing and a reword of the
        // first half sends it back to Warning, which is the safe direction.
        await Assert.That(VelopackStartup.IsRoutineNotInstalledNotice(VelopackLogLevel.Warning, null, installed: false)).IsFalse();
        await Assert.That(Notice).StartsWith(VelopackStartup.NotInstalledNotice);
    }

    // RETIRED 2026-10-08: ShutdownAbandonsThePassQuietly, which drove UpdateService, a server's own
    // update lane. That update lane went with the in-process server when the one resident
    // background took its place (S a); BackgroundUpdates is the only update core.

    // ---- The single lines, each of which survived its own deletion green -----

    /// <summary>
    /// <c>SetAutoApplyOnStartup(false)</c> is there, and the call carrying it is
    /// still the first thing <c>Main</c> does.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The code calls this "the single most important line in this file" and
    /// nothing asserted it.</b> Its default is <see langword="true"/>: an
    /// installed BrowserAI would <c>exit(0)</c> at handshake time and relaunch
    /// detached with dead pipes, which presents to the client as a server that
    /// started and vanished -- the exact failure shape this project exists to
    /// remove.
    /// </para>
    /// <para>
    /// <b>Order is asserted as well as presence, because the hazard is a
    /// reorder.</b> The same call serves the installer's own fast-exit hooks, so
    /// anything placed above it runs inside every hook too -- and a line moved
    /// above it breaks nothing that any other test looks at. The four names
    /// checked below are the startup steps that must come after it, each read
    /// from <c>Program.cs</c> by position.
    /// </para>
    /// <para>
    /// A source scan and not a behavioural one, for the reason this whole
    /// file states: under a test host this process is not an install, and
    /// <c>VelopackApp.Build().Run()</c> cannot be driven twice in one process.
    /// It is the same mechanism <c>MachineMutex</c> and the never-by-image-name
    /// rule are guarded with.
    /// </para>
    /// </remarks>
    [Test]
    public async Task AutoApplyIsOffAndTheVelopackCallIsStillTheFirstThingMainDoes()
    {
        var startup = await RepositoryLayout.ReadCodeAsync(ProductFile("Updates", "VelopackStartup.cs"));

        await Assert.That(startup).Contains(".SetAutoApplyOnStartup(false)");

        var program = await RepositoryLayout.ReadCodeAsync(ProductFile("Program.cs"));

        // ⚠️ RE-POINTED 2026-09-15 (previously `VelopackStartup.Run(`), and again
        // on 2026-10-08. From 2026-09-15 the server registered no lifecycle
        // callback and the configuration app served all four hooks, because
        // Velopack invokes them on the main exe. Since 2026-10-08, D7 a, the main
        // exe is the one executable, and its one Main serves them, first, before
        // the arguments decide anything (previously this arm required
        // `RunWithoutLifecycleHooks` here and `RunAndServeLifecycleHooks` in the
        // configuration app's Program.cs).
        //
        // ⚠️ RE-POINTED 2026-10-11 (previously "VelopackStartup.RunAndServeLifecycleHooks("),
        // the maintainer's decision 54: Main is asynchronous and awaits the hooks' call.
        var velopack = program.IndexOf("VelopackStartup.RunAndServeLifecycleHooksAsync(", StringComparison.Ordinal);

        await Assert.That(velopack).IsGreaterThan(-1);
        await Assert.That(program).DoesNotContain("VelopackStartup.RunWithoutLifecycleHooks(");

        // And the configuration app no longer calls it: a second Run() in one
        // process would serve the hooks twice and read variables the first one
        // already cleared.
        var app = await RepositoryLayout.ReadCodeAsync(
            new FileInfo(Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI.App", "Program.cs")));

        await Assert.That(app).DoesNotContain("VelopackStartup.RunAndServeLifecycleHooks");

        var late = new List<string>();

        // ⚠️ RE-TARGETED 2026-09-15, AND THE PRESENCE CHECK IS THE HALF THAT WAS
        // MISSING. Two of these four moved that day: `InstallLocation.RootAppDir`
        // stopped feeding the data root and now resolves the live-marker census's
        // install root instead, and the environment read moved inside
        // `LocalAppDataPaths.Overridden` so that a hook and `Main` cannot answer
        // it differently. The loop below used to skip a name it could not find,
        // so either move would have left this arm green while guarding nothing --
        // which is what "must not silently lose an arm" means. A name that is no
        // longer in Program.cs is now a red test that says so, and whoever moves
        // one next has to re-point it deliberately.
        //
        // ⚠️ RE-POINTED AGAIN 2026-10-08 (previously `LocalAppDataPaths.Overridden(`),
        // step 5 of the one-binary build: no running BrowserAI reads the variable, and
        // the data root is read from --data-root, the read that took its place.
        string[] afterTheVelopackCall =
        [
            "InstallLocation.RootAppDir",
            "new LocalAppDataPaths(",
            "ProcessLog.Create(",
            "ValueOf(args, DataRootArgument)",
        ];

        foreach (var after in afterTheVelopackCall)
        {
            var at = program.IndexOf(after, StringComparison.Ordinal);

            if (at < 0)
            {
                late.Add($"'{after}' is no longer in Program.cs at all, so this arm is guarding nothing. Re-point it at whatever took its place -- the property is that every startup step runs AFTER VelopackStartup.Run, which also serves the installer's fast-exit hooks.");
                continue;
            }

            if (at < velopack)
            {
                late.Add($"'{after}' now runs BEFORE VelopackStartup.Run, which also serves the installer's fast-exit hooks");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, late)).IsEmpty();
    }

    /// <summary>
    /// The product's own client is offered nothing by a source whose newest version is older
    /// than the installed one, nor by one that has the installed version, and is offered a newer
    /// one; and an older package on disk is not one that waits.
    /// </summary>
    /// <remarks>
    /// <b>His question 265 of 2026-12-28, in his words verbatim: <i>"265*"</i></b>: BrowserAI
    /// only goes forward. The real <see cref="VelopackUpdateClient"/>, over folders this arm
    /// writes, with the locator Velopack has for tests, so nothing is installed.
    /// <i>Corrected that day (previously <c>BothHalvesOfTheRollbackMechanismAreThereAndTheyAgree</c>,
    /// which held that the client accepted an older version and the release script could emit
    /// one).</i> The script's half is <c>ReleaseScriptTests.ALowerVersionIsAlwaysRefusedAndNoSwitchLetsItThrough</c>.
    /// </remarks>
    [Test]
    public async Task AnOlderVersionInTheSourceIsNotOfferedAndANewerOneIs()
    {
        using var scratch = await ScratchDirectory.CreateAsync("update-only-forward");
        var packages = Path.Combine(scratch.Path, "packages");

        _ = Directory.CreateDirectory(packages);

        await Assert.That(await offeredAsync("older", "1.1.0")).IsNull();
        await Assert.That(await offeredAsync("two-older", "1.0.0", "1.1.0")).IsNull();
        await Assert.That(await offeredAsync("installed", "2.0.0")).IsNull();

        // The control in the other direction: the same client, the same shape of source.
        await Assert.That(await offeredAsync("newer", "2.0.1")).IsEqualTo("2.0.1");
        await Assert.That(await offeredAsync("older-and-newer", "1.1.0", "2.0.1")).IsEqualTo("2.0.1");

        async Task<string?> offeredAsync(string name, params string[] versions)
        {
            var feed = Path.Combine(scratch.Path, name);
            var assets = versions.Select(static version =>
                $$"""{"PackageId":"BrowserAI.app.scratch","Version":"{{version}}","Type":"Full","FileName":"BrowserAI.app.scratch-{{version}}-full.nupkg","SHA1":"{{new string('0', 40)}}","SHA256":"{{new string('0', 64)}}","Size":1}""");

            _ = Directory.CreateDirectory(feed);
            await File.WriteAllTextAsync(Path.Combine(feed, "releases.win.json"), "{\"Assets\":[" + string.Join(',', assets) + "]}");

            var client = new VelopackUpdateClient(UpdateFeed.Create(feed), new TestVelopackLocator("BrowserAI.app.scratch", "2.0.0", packages));

            return (await client.CheckAsync(CancellationToken.None))?.Version;
        }
    }

    /// <summary>
    /// The channel reaches Velopack through <c>UpdateOptions.ExplicitChannel</c>
    /// and through nothing else.
    /// </summary>
    /// <remarks>
    /// <b>§G calls this its worst hazard because it is unrecoverable in the
    /// field</b> -- a client that cannot reach the feed cannot be sent a repaired
    /// version either, and the only fix is a manual reinstall of every machine. The
    /// three feed-URL shapes are asserted above; <b>the assignment that consumes
    /// them was asserted by nothing</b>, so a deletion would leave every URL
    /// test green while Velopack composed the default channel's manifest name.
    /// </remarks>
    [Test]
    public async Task TheChannelReachesVelopackThroughExplicitChannelAndNothingElse()
    {
        var client = await RepositoryLayout.ReadCodeAsync(ProductFile("Updates", "VelopackUpdateClient.cs"));

        await Assert.That(client).Contains("ExplicitChannel = feed.Channel");

        // And assigned nowhere else in the product: a second assignment is a
        // second place the channel can be got wrong.
        //
        // ⚠️ The needle is the ASSIGNMENT and not the name, and the first
        // draft of this test proved why: `UpdateFeed`'s refusal messages name
        // `UpdateOptions.ExplicitChannel` in the sentence that tells a caller
        // where the channel belongs, so a scan for the bare name fails on the
        // documentation of the very rule it is enforcing -- which trains the next
        // person to delete the explanation to make a test pass.
        var offenders = new List<string>();

        foreach (var file in RepositoryLayout.ProductSourceFiles)
        {
            var code = await RepositoryLayout.ReadCodeAsync(file);

            if (code.Contains("ExplicitChannel =", StringComparison.Ordinal)
                && !file.Name.Equals("VelopackUpdateClient.cs", StringComparison.Ordinal))
            {
                offenders.Add($"{file.Name} assigns ExplicitChannel; VelopackUpdateClient is the one place that may");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();
    }

    /// <summary>
    /// Nothing the product ships resolves a path from
    /// <c>AppContext.BaseDirectory</c>, except the one type for which it is
    /// correct.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>It reads as "next to the binary" and resolves inside
    /// <c>current\</c></b>, which an update replaces wholesale -- so a log, a
    /// cache or a browser tree placed there is deleted by the event most likely
    /// to have produced the line somebody came to read. A shipped product
    /// examined for this project does exactly this and carries a 10-day log
    /// retention policy that can therefore never once have applied.
    /// </para>
    /// <para>
    /// <b><c>PayloadLayout</c> is the sanctioned exception and is named,
    /// not excluded silently.</b> The payload is the one thing that
    /// <i>should</i> be replaced wholesale by an update: it is the vendored copy
    /// of upstream the running build was tested against, and a payload surviving
    /// an update would mean the new binary driving the old upstream.
    /// </para>
    /// </remarks>
    [Test]
    public async Task NoProductPathIsResolvedFromAppContextBaseDirectory()
    {
        var offenders = new List<string>();

        foreach (var file in RepositoryLayout.ProductSourceFiles)
        {
            var code = await RepositoryLayout.ReadCodeAsync(file);

            if (!code.Contains("AppContext.BaseDirectory", StringComparison.Ordinal))
            {
                continue;
            }

            if (!file.Name.Equals("PayloadLayout.cs", StringComparison.Ordinal))
            {
                offenders.Add(
                    $"{file.Name} resolves a path from AppContext.BaseDirectory, which is inside current\\ and is replaced by every update. PayloadLayout is the one type for which that is correct.");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();
    }

    /// <summary>
    /// <b>No path BrowserAI keeps data in resolves under an install root</b> --
    /// not under the one Velopack creates for this pack id, and not under one
    /// <c>--installto</c> chose.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The install root is destroyed twice over, by design.</b>
    /// <c>Setup.exe</c> renames a non-empty root aside and deletes it on success
    /// -- a repair or overwrite install is exactly that path -- and uninstall
    /// calls <c>remove_dir_contents</c> on the whole root
    /// ([kb](../../internals/kb/packaging/velopack.md#where-state-may-live----the-finding-the-provisioning-design-rests-on)).
    /// Until 2026-09-15 every member of <see cref="IAppPaths"/> was a child of
    /// that root, so a re-run of the installer cost 768 MB of provisioned
    /// browsers and the session index with them. The <c>current\</c> swap that
    /// this seam was originally written against is the <i>weaker</i> of the two
    /// reasons and is still true; these are the ones that bite.
    /// </para>
    /// <para>
    /// <b>Two halves, and the first is the one that could be planted red.</b>
    /// The scan pins the rule that makes the second half true -- a
    /// <see cref="LocalAppDataPaths"/> may only be composed from nothing or from
    /// the override, never from a located install root -- and it fails against the
    /// wiring that shipped before this date, where <c>Program</c> passed
    /// <c>InstallLocation.RootAppDir</c> and the registration hook passed the
    /// grandparent of its own image path. The second half is the standing
    /// invariant stated directly: it costs nothing and it is what a reader came
    /// here for.
    /// </para>
    /// <para>
    /// <b>Never derive the data root from the install root or from the image
    /// path.</b> Both are available and both are wrong: the portable zip has no
    /// install root at all, and a hook's image path is
    /// <c>&lt;root&gt;\current\BrowserAI.exe</c> -- so a data root derived from it
    /// moves with <c>--installto</c>, and the uninstall hook would then offer to
    /// delete a directory the running product never used.
    /// </para>
    /// <para>
    /// <b>The override arrives as an argument too, since 2026-10-08.</b> The install
    /// and update hooks read the installer's environment once and write it into the
    /// task's action and every registration as <c>--data-root</c>, and both
    /// <c>Program</c>s read that argument into the same <c>overridden</c> local the
    /// variable fills when there is none. It is still the override and nothing else,
    /// and the scan reads it the same way.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task NoDataPathResolvesUnderAnyInstallRoot()
    {
        var offenders = new List<string>();

        foreach (var file in RepositoryLayout.ProductSourceFiles)
        {
            var code = await RepositoryLayout.ReadCodeAsync(file);
            var at = code.IndexOf(Composition, StringComparison.Ordinal);

            while (at >= 0)
            {
                var close = code.IndexOf(')', at + Composition.Length, StringComparison.Ordinal);
                var argument = close > 0 ? code[(at + Composition.Length)..close].Trim() : "<unterminated>";

                // Case-insensitively, because the local a call site reads it into
                // is `overridden` and the member it comes from is `Overridden`.
                if (argument.Length is not 0 && !argument.Contains("overridden", StringComparison.OrdinalIgnoreCase))
                {
                    offenders.Add(
                        $"{file.Name} composes the data seam as '{Composition}{argument})'. The data root is a constant that only {Program.AppRootVariable} moves, so the argument may be nothing at all or the override and nothing else -- an install root reaching it puts the browsers, the session index and the log inside a directory Setup.exe renames aside and deletes.");
                }

                at = code.IndexOf(Composition, at + Composition.Length, StringComparison.Ordinal);
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();

        // And the invariant itself, against the root this build would really
        // use and three install roots it could really have: the default for this
        // pack id, the maintainer's own release-candidate root, and an
        // --installto somewhere else entirely.
        var paths = new LocalAppDataPaths();
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);

        string[] installRoots =
        [
            Path.Combine(local, "BrowserAI.app"),
            Path.Combine(local, "BrowserAI-rc"),
            @"D:\Tools\BrowserAI.app",
        ];

        (string Name, string Value)[] data =
        [
            (nameof(IAppPaths.RootAppDir), paths.RootAppDir),
            (nameof(IAppPaths.LogDirectory), paths.LogDirectory),
            (nameof(IAppPaths.BrowsersDirectory), paths.BrowsersDirectory),
            (nameof(IAppPaths.IndexDirectory), paths.IndexDirectory),
            (nameof(IAppPaths.InstanceRoot), paths.InstanceRoot),
        ];

        var inside = new List<string>();

        foreach (var root in installRoots)
        {
            foreach (var (name, value) in data)
            {
                var prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

                if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    || value.Equals(root, StringComparison.OrdinalIgnoreCase))
                {
                    inside.Add($"IAppPaths.{name} resolves to '{value}', which is inside the install root '{root}'.");
                }
            }
        }

        await Assert.That(string.Join(Environment.NewLine, inside)).IsEmpty();

        // The five members are the whole seam, so a sixth arriving under the
        // install root would pass the loop above by not being in it.
        await Assert.That(typeof(IAppPaths).GetProperties().Length).IsEqualTo(data.Length);
    }

    /// <summary>
    /// The release script archives the full <c>.nupkg</c>, and refuses when
    /// there is none to archive.
    /// </summary>
    /// <remarks>
    /// <b>Velopack prunes <c>packages\</c> to the current full package</b> -- watched
    /// happening at step 19: after 0.9.0 → 0.9.1, the 0.9.0 package was gone. So the
    /// archive holds the only copy of what a release was, once a later one has replaced
    /// it. The refusal is asserted with the
    /// copy, because an archive step that silently skips a missing package is the
    /// same defect wearing a green tick.
    /// </remarks>
    [Test]
    public async Task TheReleaseScriptArchivesTheFullPackageAndRefusesWhenThereIsNone()
    {
        var script = await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "build", "New-Release.ps1"));

        await Assert.That(script).Contains("Copy-Item -LiteralPath $full -Destination $ArchiveDir -Force");
        await Assert.That(script).Contains("there is nothing to archive and nothing to publish for this release");
    }

    private static FileInfo ProductFile(params string[] segments) =>
        RepositoryLayout.ProductFile(segments);

    /// <summary>
    /// How the data seam is composed, spelled once so the scan and the failure
    /// message cannot drift apart.
    /// </summary>
    private const string Composition = "new LocalAppDataPaths(";

    // RETIRED 2026-10-08: ACheckThatNeverAnswersEndsOnItsOwnBudgetAndSaysSo, which drove UpdateService, a server's own
    // update lane. That update lane went with the in-process server when the one resident
    // background took its place (S a); BackgroundUpdates is the only update core.

}
