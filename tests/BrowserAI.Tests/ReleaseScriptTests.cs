// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.IO.Enumeration;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BrowserAI.Protocol;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The release scripts under <c>build</c>, and the packaging decisions that must never change
/// unseen.
/// </summary>
/// <remarks>
/// Every script that can run by itself is run here for real. A full pack takes a publish and
/// minutes, so most of what <c>New-Release.ps1</c> does is read out of its text. That shows the
/// decisions are still in the file, not that a pack behaves. The installer itself is never run
/// here: it renames a non-empty install root aside and deletes it.
/// </remarks>
internal sealed partial class ReleaseScriptTests
{
    private static string ValidationScript => RepositoryLayout.Script("Test-ReleaseVersion.ps1");

    private static string ReleaseScript => RepositoryLayout.Script("New-Release.ps1");

    private static string ManifestScript => RepositoryLayout.Script("Write-ReleaseManifest.ps1");

    private static string NotesScript => RepositoryLayout.Script("New-ReleaseNotes.ps1");

    private static string IlcPassScript => RepositoryLayout.Script("Test-IlcFullPass.ps1");

    private static string ClearScript => RepositoryLayout.Script("Clear-TestPackFeed.ps1");

    private static string ShippingFilesScript => RepositoryLayout.Script("Test-ShippingFiles.ps1");

    private static string PublishCommandScript => RepositoryLayout.Script("Get-PublishCommand.ps1");

    private static string UploadAssetsScript => RepositoryLayout.Script("Set-UploadAssets.ps1");

    private static string DriftCheckScript => RepositoryLayout.Script("Test-DriftCheck.ps1");

    /// <summary>
    /// A release is refused while the drift check is older than today or any of its rows, the vendored
    /// one included, records a drift. A current one passes.
    /// </summary>
    /// <remarks>
    /// Each case is a copy of the real <c>upstream/check.json</c> with one field changed, so the script
    /// reads the shape the tree really keeps. The current copy is the positive control.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task TheDriftCheckRefusesAStaleStampAndEveryDriftedRowAndPassesACurrentOne()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-drift-check");
        const string Today = "2026-10-10";

        var current = await WriteDriftCheckAsync(scratch.Path, "current", Today, _ => { });
        var (passed, verdict, said) = await RunAsync(DriftCheckScript, "-DriftCheck", current, "-Today", Today);

        await Assert.That(passed).IsEqualTo(0).Because(said);
        await Assert.That(verdict.Trim()).IsEqualTo("current");

        var stale = await WriteDriftCheckAsync(scratch.Path, "stale", "2026-10-09", _ => { });
        var (staleExit, _, staleSaid) = await RunAsync(DriftCheckScript, "-DriftCheck", stale, "-Today", Today);

        await Assert.That(staleExit).IsNotEqualTo(0);
        await Assert.That(staleSaid).Contains("was last taken on 2026-10-09 and today is 2026-10-10");

        var upstream = await WriteDriftCheckAsync(scratch.Path, "upstream", Today, check => check["resolved"]!["@playwright/mcp"]!["drift"] = true);
        var (upstreamExit, _, upstreamSaid) = await RunAsync(DriftCheckScript, "-DriftCheck", upstream, "-Today", Today);

        await Assert.That(upstreamExit).IsNotEqualTo(0);
        await Assert.That(upstreamSaid).Contains("The resolved row '@playwright/mcp' records a drift");

        var vendored = await WriteDriftCheckAsync(scratch.Path, "vendored", Today, check => check["vendored"]!["sqlite-amalgamation"]!["drift"] = true);
        var (vendoredExit, _, vendoredSaid) = await RunAsync(DriftCheckScript, "-DriftCheck", vendored, "-Today", Today);

        await Assert.That(vendoredExit).IsNotEqualTo(0);
        await Assert.That(vendoredSaid).Contains("The vendored row 'sqlite-amalgamation' records a drift");

        var silent = await WriteDriftCheckAsync(scratch.Path, "silent", Today, check => _ = check["resolved"]!["Velopack"]!.AsObject().Remove("drift"));
        var (silentExit, _, silentSaid) = await RunAsync(DriftCheckScript, "-DriftCheck", silent, "-Today", Today);

        await Assert.That(silentExit).IsNotEqualTo(0);
        await Assert.That(silentSaid).Contains("The resolved row 'Velopack' does not say whether it drifted");

        // The flag is written by hand beside two versions, so a row that contradicts itself is refused
        // whatever its flag says. The versions are compared as text.
        (string Name, Action<JsonNode> Change, string Said)[] contradictions =
        [
            ("newer", check => check["resolved"]!["Velopack"]!["resolved"] = "9.9.9", "The resolved row 'Velopack' says it did not drift, and it names two versions: upstream is at 9.9.9, the tree is reviewed at "),
            ("spelling", check => check["resolved"]!["node"]!["reviewed"] = "V1.2.3", "The resolved row 'node' says it did not drift, and it names two versions: "),
            ("vendored-newer", check => check["vendored"]!["sqlite-amalgamation"]!["resolved"] = "9.9.9", "The vendored row 'sqlite-amalgamation' says it did not drift, and it names two versions: upstream is at 9.9.9, the tree is pinned at "),
            ("blank", check => check["resolved"]!["Velopack"]!["resolved"] = string.Empty, "The resolved row 'Velopack' says it did not drift and leaves out a version: it needs 'resolved' and 'reviewed'."),
            ("word", check => check["resolved"]!["Velopack"]!["drift"] = "false", "The resolved row 'Velopack' does not say whether it drifted, as true or false"),
        ];

        foreach (var (name, change, expected) in contradictions)
        {
            var contradiction = await WriteDriftCheckAsync(scratch.Path, name, Today, change);
            var (contradictionExit, _, contradictionSaid) = await RunAsync(DriftCheckScript, "-DriftCheck", contradiction, "-Today", Today);

            await Assert.That(contradictionExit).IsNotEqualTo(0).Because(name);
            await Assert.That(contradictionSaid).Contains(expected).Because(contradictionSaid);
        }

        // Each reason has to read as a sentence whatever a row leaves out, and to name the file that
        // was read.
        var sectionless = await WriteDriftCheckAsync(scratch.Path, "sectionless", Today, check => _ = check.AsObject().Remove("vendored"));
        var (sectionlessExit, _, sectionlessSaid) = await RunAsync(DriftCheckScript, "-DriftCheck", sectionless, "-Today", Today);

        await Assert.That(sectionlessExit).IsNotEqualTo(0);
        // The header names the file, and a reason does not repeat it.
        await Assert.That(sectionlessSaid).Contains($"and '{sectionless}' does not show that they are").Because(sectionlessSaid);
        await Assert.That(sectionlessSaid).Contains("There is no 'vendored' section, so its rows were never read.").Because(sectionlessSaid);
        await Assert.That(sectionlessSaid).DoesNotContain("upstream/check.json has no").Because(sectionlessSaid);

        var empty = await WriteDriftCheckAsync(scratch.Path, "empty", Today, check =>
        {
            check["resolved"] = new JsonObject();
            check["vendored"] = new JsonObject();
        });
        var (emptyExit, _, emptySaid) = await RunAsync(DriftCheckScript, "-DriftCheck", empty, "-Today", Today);

        await Assert.That(emptyExit).IsNotEqualTo(0);
        await Assert.That(emptySaid).Contains("There are no rows at all, so nothing was checked.").Because(emptySaid);

        var bare = await WriteDriftCheckAsync(scratch.Path, "bare", Today, check =>
        {
            check["resolved"]!["@playwright/mcp"]!["drift"] = true;
            _ = check["resolved"]!["@playwright/mcp"]!.AsObject().Remove("resolved");
            _ = check["resolved"]!["@playwright/mcp"]!.AsObject().Remove("reviewed");
        });
        var (bareExit, _, bareSaid) = await RunAsync(DriftCheckScript, "-DriftCheck", bare, "-Today", Today);

        await Assert.That(bareExit).IsNotEqualTo(0);
        await Assert.That(bareSaid).Contains("The resolved row '@playwright/mcp' records a drift").Because(bareSaid);
        await Assert.That(bareSaid).DoesNotContain("records a drift:").Because(bareSaid);
    }

    /// <summary>
    /// The release script refuses a release over a drift check that is not current, before it does
    /// anything else, and a test pack does not read the check at all.
    /// </summary>
    /// <remarks>
    /// The script runs for real as far as the refusal, and with a current copy as far as the version.
    /// The test pack's half is read off the script, because running it to its end is a publish and a
    /// pack.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task AReleaseIsRefusedFirstWhenTheDriftCheckIsNotCurrentAndATestPackDoesNotReadIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-drift-refusal");

        var stale = await WriteDriftCheckAsync(scratch.Path, "stale", "2000-01-01", _ => { });
        var (exit, _, said) = await RunAsync(ReleaseScript, "-DriftCheckFile", stale, "-OutputDir", Path.Combine(scratch.Path, "Releases"));

        await Assert.That(exit).IsNotEqualTo(0);
        await Assert.That(said).Contains("A release needs every dependency at its latest version").Because(said);
        await Assert.That(said).Contains("was last taken on 2000-01-01");
        await Assert.That(said).DoesNotContain("matches Velopack").Because(said);

        // The check's refusal is a terminating error under $ErrorActionPreference Stop, so without a
        // catch the release script ends before it can say that no release was cut.
        await Assert.That(said).Contains("No release was cut.").Because(said);

        // Only the check's own reasons say what to do.
        await Assert.That(said).DoesNotContain("adopt every drift it finds").Because(said);

        // The positive control: a current check lets the release go on. Test-DriftCheck.ps1 has to end
        // with an explicit exit code, or $LASTEXITCODE is not set when no native command ran before it
        // and the release script dies on reading it. The version 0.0.0 is refused at the step after the
        // tool check, so nothing is published or packed.
        const string Today = "2026-10-10";

        var current = await WriteDriftCheckAsync(scratch.Path, "current", Today, _ => { });
        var (currentExit, _, currentSaid) = await RunAsync(
            ReleaseScript,
            "-DriftCheckFile", current,
            "-DriftCheckToday", Today,
            "-PackVersion", "0.0.0",
            "-OutputDir", Path.Combine(scratch.Path, "Releases"));

        await Assert.That(currentSaid).Contains("Drift check: every dependency is the latest").Because(currentSaid);
        await Assert.That(currentSaid).DoesNotContain("LASTEXITCODE").Because(currentSaid);
        await Assert.That(currentExit).IsNotEqualTo(0).Because("0.0.0 is refused after the tool check, so the run ends before a publish");

        var script = await File.ReadAllTextAsync(ReleaseScript);
        var check = script.IndexOf("(Join-Path $PSScriptRoot 'Test-DriftCheck.ps1')", StringComparison.Ordinal);
        var firstStep = script.IndexOf("--- 1. vpk and Velopack must agree", StringComparison.Ordinal);

        await Assert.That(check).IsGreaterThan(0);
        await Assert.That(firstStep).IsGreaterThan(check).Because("the drift check is the release's first refusal, ahead of the vpk check");

        var branch = script[..check];
        var testPackBranch = branch.LastIndexOf("if ($TestPackOnly)", StringComparison.Ordinal);
        var otherwise = branch.LastIndexOf("else", StringComparison.Ordinal);

        await Assert.That(testPackBranch).IsGreaterThan(0).Because("the call sits in the branch a test pack does not take");
        await Assert.That(otherwise).IsGreaterThan(testPackBranch);
        await Assert.That(script[testPackBranch..otherwise]).Contains("the drift check is for a release");
    }

    /// <summary>
    /// In a checkout that was never restored, a fresh clone or a new worktree, the release script
    /// derives its version and goes on to the next step.
    /// </summary>
    /// <remarks>
    /// MinVer's targets arrive with the restore, so without one the version query fails with MSB4057,
    /// and that looks like a checkout with no tags. The test clones this tree and copies this tree's
    /// scripts over the clone's. The run stops for want of a publish, so nothing is packed.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task TheVersionIsDerivedInACheckoutThatWasNeverRestored()
    {
        await SuiteEnvironment.RequireGitAsync();
        _ = await SuiteEnvironment.RequirePackagedReleaseAsync();

        using var scratch = await ScratchDirectory.CreateAsync("release-fresh-checkout");

        var checkout = Path.Combine(scratch.Path, "checkout");
        // Long paths, because some file names pass 260 characters under a scratch root, and a checkout
        // that stops half way is no fresh clone. Shared, because a clone that takes the objects over file by file stops
        // when another program commits or packs in this repository meanwhile. This one only reads them where they are.
        var (cloned, clonedSaid) = await RunGitAsync(scratch.Path, "-c", "core.longpaths=true", "clone", "-c", "core.longpaths=true", "--shared", "--quiet", RepositoryLayout.Root.FullName, checkout);

        await Assert.That(cloned).IsEqualTo(0).Because(clonedSaid);

        foreach (var script in Directory.EnumerateFiles(Path.Combine(RepositoryLayout.Root.FullName, "build"), "*.ps1", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(checkout, Path.GetRelativePath(RepositoryLayout.Root.FullName, script));

            _ = Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            await TestFiles.CopyAsync(script, copy, overwrite: true);
        }

        await Assert.That(Directory.Exists(Path.Combine(checkout, "src", "BrowserAI", "obj"))).IsFalse().Because("the checkout must be one no restore has touched");

        var (exit, _, said) = await RunAsync(
            Path.Combine(checkout, RepositoryLayout.ScriptPath("New-Release.ps1")),
            "-TestPackOnly",
            "-OutputDir", Path.Combine(scratch.Path, "Releases"),
            "-PackDir", Path.Combine(scratch.Path, "packdir"));

        await Assert.That(said).DoesNotContain("Could not derive a version").Because(said);
        await Assert.That(said).Contains("Packing version ").Because(said);
        await Assert.That(said).Contains("There is no published BrowserAI.exe").Because("a checkout with no publish stops at the publish, after the version");
        await Assert.That(exit).IsNotEqualTo(0);
    }

    /// <summary>
    /// A gate driver whose test pack stops with an error says so, with what the pack said, lets go of
    /// the installer lock it took, and exits 1.
    /// </summary>
    /// <remarks>
    /// A script that a driver runs in its own process with <c>&amp;</c> ends the driver too when it
    /// stops with a terminating error, before the driver's own test of the exit code. The drivers run
    /// here in a scratch tree, beside a release script that only throws.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task AGateWhoseTestPackStopsWithAnErrorSaysSoAndLetsGoOfTheLock()
    {
        (string Driver, string Aborted)[] drivers =
        [
            ("Invoke-OrdinaryGate.ps1", "ORDINARY-PS-ABORTED-ON-TEST-PACK"),
            ("Invoke-ReleaseGate.ps1", "RELEASE-PS-ABORTED-ON-TEST-PACK"),
        ];

        foreach (var (driver, aborted) in drivers)
        {
            await TheDriverSaysItStoppedOnTheTestPackAsync(driver, aborted);
        }
    }

    /// <summary>One driver of the test above, in a scratch tree of its own.</summary>
    private static async Task TheDriverSaysItStoppedOnTheTestPackAsync(string driver, string aborted)
    {
        using var scratch = await ScratchDirectory.CreateAsync("gate-test-pack-error");

        foreach (var name in new[] { driver, "InstallerLock.ps1" })
        {
            await TestFiles.CopyAsync(RepositoryLayout.Script(name), RepositoryLayout.ScriptIn(scratch.Path, name));
        }

        await File.WriteAllTextAsync(
            RepositoryLayout.ScriptIn(scratch.Path, "New-Release.ps1"),
            "$ErrorActionPreference = 'Stop'\nWrite-Host 'The planted release script starts.'\nthrow 'The planted release script stops with an error.'\n");

        // A clean PC, or the driver would stop before it packs.
        await File.WriteAllTextAsync(
            RepositoryLayout.ScriptIn(scratch.Path, "Get-ClearanceSnapshot.ps1"),
            "param([string] $Tag)\n$null = New-Item -ItemType Directory -Force -Path (Join-Path $PSScriptRoot '..' '..' '.work' 'clearance')\n"
            + "Set-Content -LiteralPath (Join-Path $PSScriptRoot '..' '..' '.work' 'clearance' \"$Tag.txt\") -Value 'a clean machine'\nexit 0\n");

        var (exit, _, said) = await RunAsync(RepositoryLayout.ScriptIn(scratch.Path, driver));

        await Assert.That(said).Contains(aborted).Because(said);
        await Assert.That(said).Contains("The planted release script stops with an error.").Because(said);
        await Assert.That(File.Exists(Path.Combine(scratch.Path, ".work", "installer.lock"))).IsFalse().Because($"{driver} left the lock it took: {said}");
        await Assert.That(exit).IsEqualTo(1).Because(said);
    }

    /// <summary>Runs git in one directory, waits for it, and returns its exit code and what it said.</summary>
    private static async Task<(int ExitCode, string Output)> RunGitAsync(string directory, params string[] arguments)
    {
        var git = await ChildRunner.RunAsync(
            "git",
            arguments,
            directory,
            TestDefaults.ProcessHang,
            new Dictionary<string, string?> { ["GIT_TERMINAL_PROMPT"] = "0" });

        return git.ExitCode is { } exitCode
            ? (exitCode, git.StandardOutput + git.StandardError)
            : throw new TimeoutException($"git did not exit within {TestDefaults.ProcessHang} and was terminated. It said: {git.StandardOutput}{git.StandardError}");
    }

    /// <summary>
    /// Writes a copy of the real <c>upstream/check.json</c> with the stamp <paramref name="stamped"/>,
    /// every row set to no drift and to one version, and then one change made to it, and returns the copy's path.
    /// </summary>
    private static async Task<string> WriteDriftCheckAsync(string directory, string name, string stamped, Action<JsonNode> change)
    {
        var check = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "upstream", "check.json")))!;

        check["lastChecked"] = stamped;

        foreach (var section in new[] { "resolved", "vendored" })
        {
            foreach (var (_, row) in check[section]!.AsObject())
            {
                row!["drift"] = false;
                row[section == "resolved" ? "reviewed" : "pinned"] = row["resolved"]!.GetValue<string>();
            }
        }

        change(check);

        var path = Path.Combine(directory, $"drift-check-{name}.json");

        await File.WriteAllTextAsync(path, check.ToJsonString());

        return path;
    }

    /// <summary>
    /// An empty channel accepts anything, because there is nothing to be older than. A channel that
    /// was never published has no manifest at all, so this state is ordinary.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task AnEmptyChannelAcceptsTheFirstRelease()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-first");
        var (exit, verdict, _) = await ValidateAsync(Path.Combine(scratch.Path, "releases.win.json"), "0.1.0");

        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(verdict.Trim()).IsEqualTo("first");
    }

    [Test]
    [Property("Ring", "Scripts")]
    public async Task AHigherVersionIsMonotonicAndPasses()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-monotonic");
        var manifest = await WriteFeedAsync(scratch.Path, "0.9.0");

        var (exit, verdict, _) = await ValidateAsync(manifest, "0.9.1");

        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(verdict.Trim()).IsEqualTo("monotonic");
    }

    /// <summary>
    /// A lower version is refused, always: over a published release and over a published pre-release
    /// alike. BrowserAI only goes forward, and a bad release is followed by a repaired one with a
    /// higher version.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task ALowerVersionIsAlwaysRefusedAndNoSwitchLetsItThrough()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-lower");
        var manifest = await WriteFeedAsync(scratch.Path, "0.9.0", "0.9.1");

        foreach (var lower in (string[])["0.9.0", "0.8.0", "0.9.1-alpha.0.3"])
        {
            var (exit, verdict, output) = await ValidateAsync(manifest, lower);

            await Assert.That(exit).IsNotEqualTo(0).Because($"{lower} is older than 0.9.1");
            await Assert.That(verdict.Trim()).IsEmpty();
            await Assert.That(output).Contains("BrowserAI only goes forward");
            await Assert.That(output).Contains("0.9.1");
        }

        // There is no switch for it: PowerShell refuses the name.
        var (switchedExit, switchedVerdict, switchedOutput) = await ValidateAsync(manifest, "0.9.0", "-RollbackRepublish");

        await Assert.That(switchedExit).IsNotEqualTo(0);
        await Assert.That(switchedVerdict.Trim()).IsEmpty();
        await Assert.That(switchedOutput).Contains("RollbackRepublish");

        // And the script that cuts a release has no parameter for it either.
        await Assert.That(await File.ReadAllTextAsync(ReleaseScript)).DoesNotContain("RollbackRepublish");
    }

    /// <summary>
    /// A lower version than one whose package is in the archive is refused, also without a feed. The feed
    /// is emptied before every release, so at a real release the archive is the only one of the two that
    /// can say it.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task ALowerVersionThanAnArchivedReleaseIsRefusedAlsoWithoutAFeed()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-archive");
        var archive = Directory.CreateDirectory(Path.Combine(scratch.Path, "archive")).FullName;
        var noFeed = Path.Combine(scratch.Path, "releases.win.json");

        // Two ids, and names that are no release: a pre-release, a package set aside and a manifest.
        foreach (var name in (string[])["BrowserAI-1.0.0-full.nupkg", "BrowserAI.app-2.2.0-full.nupkg", "BrowserAI.app-2.10.0-alpha.0.3-full.nupkg", "BrowserAI.app-2.3.0-first-cut-full.nupkg", "BrowserAI-9.9.9-manifest.zip"])
        {
            await File.WriteAllTextAsync(Path.Combine(archive, name), string.Empty);
        }

        var (lowerExit, lowerVerdict, lowerSaid) = await ValidateAgainstAsync(noFeed, archive, "2.1.1");

        await Assert.That(lowerExit).IsNotEqualTo(0);
        await Assert.That(lowerVerdict.Trim()).IsEmpty();
        await Assert.That(lowerSaid).Contains("2.2.0").Because(lowerSaid);
        await Assert.That(lowerSaid).Contains("BrowserAI only goes forward").Because(lowerSaid);

        // The highest of both counts: a feed that is behind the archive lets nothing older through.
        var behind = await WriteFeedAsync(Path.Combine(scratch.Path, "behind"), "1.0.0");
        var (behindExit, _, behindSaid) = await ValidateAgainstAsync(behind, archive, "2.1.1");

        await Assert.That(behindExit).IsNotEqualTo(0);
        await Assert.That(behindSaid).Contains("2.2.0").Because(behindSaid);

        // A higher one passes.
        var (higherExit, higherVerdict, higherSaid) = await ValidateAgainstAsync(noFeed, archive, "2.2.1");

        await Assert.That(higherExit).IsEqualTo(0).Because(higherSaid);
        await Assert.That(higherVerdict.Trim()).IsEqualTo("monotonic");

        // The release script hands its archive over.
        await Assert.That(await File.ReadAllTextAsync(ReleaseScript)).Contains("-Manifest $feedManifest -Archive $ArchiveDir -Version $PackVersion");
    }

    /// <summary>
    /// A version whose package is in the archive can be cut again until its tag is pushed, and not after:
    /// the second cut would write over the only record of a published release.
    /// </summary>
    /// <remarks>
    /// The checkout is a scratch one with a scratch repository beside it as its <c>origin</c>. A tag that is
    /// only in the checkout is the state of a cut that is not published yet.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task AnArchivedReleaseIsCutAgainOnlyWhileItIsNotPublished()
    {
        await SuiteEnvironment.RequireGitAsync();

        using var scratch = await ScratchDirectory.CreateAsync("release-published");
        var archive = Directory.CreateDirectory(Path.Combine(scratch.Path, "archive")).FullName;
        var noFeed = Path.Combine(scratch.Path, "releases.win.json");
        var origin = Path.Combine(scratch.Path, "origin");
        var checkout = Path.Combine(scratch.Path, "checkout");

        await File.WriteAllTextAsync(Path.Combine(archive, "BrowserAI.app-2.2.0-full.nupkg"), string.Empty);

        await gitAsync("init", "--quiet", "--bare", origin);
        await gitAsync("init", "--quiet", checkout);
        await gitAsync("-C", checkout, "-c", "user.name=t", "-c", "user.email=t@example.invalid", "-c", "commit.gpgsign=false", "commit", "--quiet", "--allow-empty", "-m", "a commit");
        await gitAsync("-C", checkout, "-c", "tag.gpgsign=false", "tag", "v2.2.0");

        // Nobody could be asked, so the answer is not known and nothing goes on.
        var (unknownExit, unknownVerdict, unknownSaid) = await ValidateAgainstAsync(noFeed, archive, "2.2.0", "-Repository", checkout);

        await Assert.That(unknownExit).IsNotEqualTo(0);
        await Assert.That(unknownVerdict.Trim()).IsEmpty();
        await Assert.That(unknownSaid).Contains("could not be asked whether 2.2.0 is published").Because(unknownSaid);

        await gitAsync("-C", checkout, "remote", "add", "origin", origin);

        var (againExit, againVerdict, againSaid) = await ValidateAgainstAsync(noFeed, archive, "2.2.0", "-Repository", checkout);

        await Assert.That(againExit).IsEqualTo(0).Because(againSaid);
        await Assert.That(againVerdict.Trim()).IsEqualTo("monotonic");

        await gitAsync("-C", checkout, "push", "--quiet", "origin", "v2.2.0");

        var (publishedExit, publishedVerdict, publishedSaid) = await ValidateAgainstAsync(noFeed, archive, "2.2.0", "-Repository", checkout);

        await Assert.That(publishedExit).IsNotEqualTo(0);
        await Assert.That(publishedVerdict.Trim()).IsEmpty();
        await Assert.That(publishedSaid).Contains("2.2.0 is published").Because(publishedSaid);

        async Task gitAsync(params string[] arguments)
        {
            var (exit, said) = await RunGitAsync(scratch.Path, arguments);
            await Assert.That(exit).IsEqualTo(0).Because(said);
        }
    }

    /// <summary>
    /// What was published is asked of <c>origin</c>, so a release is not cut again, or a lower one after it, on a PC whose
    /// archive has lost a package. A pre-release is never published, and asks nobody.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task APublishedVersionIsRefusedAlsoWhenItsPackageIsNotInTheArchive()
    {
        await SuiteEnvironment.RequireGitAsync();

        using var scratch = await ScratchDirectory.CreateAsync("release-no-package");
        var archive = Directory.CreateDirectory(Path.Combine(scratch.Path, "archive")).FullName;
        var noFeed = Path.Combine(scratch.Path, "releases.win.json");
        var checkout = await CheckoutWithAnOriginAsync(scratch.Path, "v2.1.0", "v2.2.0", "v3.0.0-first-try", "v2.3.0-alpha.0.1");

        // The record of the release is there, and only an older package.
        _ = Directory.CreateDirectory(Path.Combine(archive, "BrowserAI-2.2.0-manifest"));
        await File.WriteAllTextAsync(Path.Combine(archive, "BrowserAI.app-2.1.0-full.nupkg"), string.Empty);

        var (publishedExit, publishedVerdict, publishedSaid) = await ValidateAgainstAsync(noFeed, archive, "2.2.0", "-Repository", checkout);

        await Assert.That(publishedExit).IsNotEqualTo(0).Because(publishedSaid);
        await Assert.That(publishedVerdict.Trim()).IsEmpty();
        await Assert.That(publishedSaid).Contains("2.2.0 is published").Because(publishedSaid);

        var (lowerExit, _, lowerSaid) = await ValidateAgainstAsync(noFeed, archive, "2.1.5", "-Repository", checkout);

        await Assert.That(lowerExit).IsNotEqualTo(0).Because(lowerSaid);
        await Assert.That(lowerSaid).Contains("2.1.5 is older than 2.2.0").Because(lowerSaid);
        await Assert.That(lowerSaid).Contains("BrowserAI only goes forward").Because(lowerSaid);

        // A tag that is no version of a release counts for nothing.
        var (higherExit, higherVerdict, higherSaid) = await ValidateAgainstAsync(noFeed, archive, "2.2.1", "-Repository", checkout);

        await Assert.That(higherExit).IsEqualTo(0).Because(higherSaid);
        await Assert.That(higherVerdict.Trim()).IsEqualTo("monotonic");

        var nowhere = Directory.CreateDirectory(Path.Combine(scratch.Path, "no checkout")).FullName;
        var (packExit, _, packSaid) = await ValidateAgainstAsync(noFeed, archive, "2.2.1-alpha.0.3", "-Repository", nowhere);

        await Assert.That(packExit).IsEqualTo(0).Because(packSaid);
    }

    /// <summary>
    /// The release script empties no folder that somebody named, and refuses switches that do not go
    /// together before it deletes anything.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task TheReleaseScriptEmptiesNoFolderThatSomebodyNamed()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-named-folder");
        var named = Directory.CreateDirectory(Path.Combine(scratch.Path, "my publish")).FullName;
        var kept = Path.Combine(named, "kept.txt");
        await File.WriteAllTextAsync(kept, "mine");

        (string[] Switches, string Said)[] cases =
        [
            (["-TestPackOnly", "-SkipPublish", "-PackDir", named], "Give one of the two."),
            (["-TestPackOnly", "-PackDir", named], "is not empty"),
            (["-PackDir", named], "is not empty"),
            (["-FromReleasePublish", "-PackDir", named], "means nothing without -TestPackOnly"),
        ];

        foreach (var (switches, expected) in cases)
        {
            // The version ends a run that gets past the refusal before it deletes, so a tree without the
            // refusal loses nothing here.
            var (exit, _, said) = await RunAsync(
                ReleaseScript,
                [.. switches, "-PackVersion", "0.0.0", "-OutputDir", Path.Combine(scratch.Path, "Releases")]);

            await Assert.That(exit).IsNotEqualTo(0);
            await Assert.That(said).Contains(expected).Because(said);
            await Assert.That(said).DoesNotContain("matches Velopack").Because(said);
            await Assert.That(await File.ReadAllTextAsync(kept)).IsEqualTo("mine");
        }
    }

    /// <summary>
    /// The release script takes no folder that it empties itself, or one inside or around it: what somebody has there
    /// would go. It says so before it starts anything.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task TheReleaseScriptTakesNoFolderThatItEmptiesItself()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-emptied-folder");
        var root = RepositoryLayout.Root.FullName;
        var artifacts = Path.Combine(root, "artifacts");
        var releases = Path.Combine(scratch.Path, "Releases");
        const string Refusal = "is a folder that this script empties, or lies in one or around one";

        (string[] Switches, bool Refused)[] cases =
        [
            (["-PackDir", Path.Combine(artifacts, "publish-BrowserAI")], true),
            (["-PackDir", Path.Combine(artifacts, "publish-BrowserAI", "mine")], true),
            (["-PackDir", artifacts.ToUpperInvariant() + @"\"], true),
            (["-PackDir", Path.Combine(root, "src", "BrowserAI", "obj", "Release", "native")], true),
            (["-TestPackOnly", "-PackDir", Path.Combine(releases, "test-pack", "twin")], true),
            (["-OutputDir", Path.Combine(artifacts, "publish-release")], true),
            (["-ArchiveDir", Path.Combine(artifacts, "publish-release", "archive")], true),

            // The controls: a publish that is there already is packed and not emptied, and a name that only begins
            // the same is another folder.
            (["-SkipPublish", "-PackDir", Path.Combine(artifacts, "publish-release")], false),
            (["-PackDir", Path.Combine(root, "artifacts-of-mine")], false),
        ];

        foreach (var (switches, refused) in cases)
        {
            // Without a drift check to read, a run that gets past the refusal ends before it deletes.
            var (exit, _, said) = await RunAsync(
                ReleaseScript,
                [
                    .. switches,
                    .. switches.Contains("-OutputDir") ? (string[])[] : ["-OutputDir", releases],
                    "-PackVersion", "0.0.0",
                    "-DriftCheckFile", Path.Combine(scratch.Path, "no-check.json"),
                ]);

            var why = $"{string.Join(' ', switches)}: {said}";

            await Assert.That(exit).IsNotEqualTo(0).Because(why);
            await Assert.That(said.Contains(Refusal, StringComparison.Ordinal)).IsEqualTo(refused).Because(why);
            await Assert.That(said.Contains("matches Velopack", StringComparison.Ordinal)).IsFalse().Because(why);
        }
    }

    /// <summary>
    /// The packer looks into a folder that somebody named when it starts, and fills it minutes later. A file that came in
    /// between stays, and nothing is packed. Where none came, the folder is filled and packed. What lies beside the folder
    /// stays as it is, and a test pack whose making changed a release ends in an error and leaves no twin. What somebody
    /// left in the folder of the twin stays there.
    /// </summary>
    /// <remarks>
    /// The script runs for real in a scratch tree, with stand-ins for <c>vpk</c> and <c>dotnet</c>. One of them saves
    /// the file, while the script waits for it. The program that is packed is a small one with a version of its own. The
    /// stand-in for <c>vpk</c> packs in the row where the packing itself changes a file of the release, and refuses to in
    /// the others. Like the real one, it packs nothing into a folder that holds another version.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    [Arguments(true, "vpk")]
    [Arguments(false, "vpk")]
    [Arguments(false, "the publish")]
    [Arguments(true, "nobody")]
    [Arguments(false, "nobody")]
    [Arguments(true, "the packing")]
    public async Task AFileThatArrivesInANamedFolderStaysAndStopsThePack(bool testPack, string savedBy)
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-named-late");
        var tree = Path.Combine(scratch.Path, "tree");
        var standIn = Directory.CreateDirectory(Path.Combine(scratch.Path, "bin")).FullName;
        var project = Directory.CreateDirectory(Path.Combine(tree, "src", "BrowserAI")).FullName;
        var named = Path.Combine(scratch.Path, "my folder");
        var kept = Path.Combine(named, "kept.txt");
        var beside = named + "-release-files.txt";
        var releases = Directory.CreateDirectory(Path.Combine(scratch.Path, "Releases")).FullName;
        var packs = savedBy is "the packing";
        var program = SmallRealExecutable();
        var version = System.Diagnostics.FileVersionInfo.GetVersionInfo(program).ProductVersion!;
        var save = $"@mkdir \"{named}\" 2>nul\r\n@>\"{kept}\" echo mine\r\n";

        await File.WriteAllTextAsync(beside, "mine");

        // What the last test pack left, and what a person put beside it.
        var twin = Path.Combine(releases, "test-pack", "twin");

        _ = Directory.CreateDirectory(Path.Combine(twin, "my results"));
        await File.WriteAllTextAsync(Path.Combine(twin, "my results", "sizes.txt"), "mine");
        await File.WriteAllTextAsync(Path.Combine(twin, $"{ReleaseLayout.PackId}-0.0.1-full.nupkg"), "the last one");

        // The last four have names like those of a pack, which gives none of them to a file of the twin.
        string[] notes = ["my note.txt", $"{ReleaseLayout.DownloadId}-notes.txt", $"{ReleaseLayout.DownloadId}-installer.exe", $"{ReleaseLayout.DownloadId}-portable.zip", $"{ReleaseLayout.PackId}-comparison.nupkg", "releases.saved.json"];

        foreach (var note in notes)
        {
            await File.WriteAllTextAsync(Path.Combine(twin, note), "mine");
        }

        // The folder is there and empty, or it comes with the file.
        if (savedBy is not "the publish")
        {
            _ = Directory.CreateDirectory(named);
        }

        foreach (var name in (string[])["New-Release.ps1", "Test-DriftCheck.ps1", "Test-ReleaseVersion.ps1", "Clear-TestPackFeed.ps1", "Test-ShippingFiles.ps1"])
        {
            await TestFiles.CopyAsync(RepositoryLayout.Script(name), RepositoryLayout.ScriptIn(tree, name));
        }

        var published = Directory.CreateDirectory(Path.Combine(project, "bin", "Release", "net", "win-x64", "publish")).FullName;
        var staged = Path.Combine(tree, "artifacts", "publish-BrowserAI");

        await TestFiles.CopyAsync(program, Path.Combine(published, "BrowserAI.exe"));
        await File.WriteAllTextAsync(Path.Combine(project, "packages.lock.json"), """{"dependencies":{"net":{"Velopack":{"resolved":"1.2.3"}}}}""");
        await File.WriteAllTextAsync(RepositoryLayout.ScriptIn(tree, "Test-IlcFullPass.ps1"), "param([string] $Log)\nexit 0\n");
        await File.WriteAllTextAsync(Path.Combine(standIn, "git.cmd"), "@exit /b 0\r\n");
        await File.WriteAllTextAsync(
            Path.Combine(standIn, "vpk.cmd"),
            $"@if \"%~1\"==\"pack\" echo the stand-in was asked to pack\r\n@if \"%~1\"==\"pack\" {(packs ? "goto pack" : "exit /b 1")}\r\n{(savedBy is "vpk" ? save : string.Empty)}@echo Velopack CLI 1.2.3, for distributing applications\r\n"
            + "@exit /b 0\r\n:pack\r\n@if \"%~1\"==\"--packId\" set id=%~2\r\n@if \"%~1\"==\"--outputDir\" set out=%~2\r\n@shift\r\n@if not \"%~1\"==\"\" goto pack\r\n"
            + "@mkdir \"%out%\" 2>nul\r\n@if exist \"%out%\\*-full.nupkg\" exit /b 1\r\n@>\"%out%\\%id%-9.9.9-full.nupkg\" echo packed\r\n@>\"%out%\\%id%-win-Setup.exe\" echo packed\r\n@>\"%out%\\%id%-win-Portable.zip\" echo packed\r\n"
            + $"@>\"{Path.Combine(releases, "RELEASES")}\" echo another release\r\n@exit /b 0\r\n");
        await File.WriteAllTextAsync(
            Path.Combine(standIn, "dotnet.cmd"),
            $"@mkdir \"{staged}\"\r\n@copy /y \"{Path.Combine(published, "BrowserAI.exe")}\" \"{staged}\" >nul\r\n@echo one line\r\n@echo and another\r\n{(savedBy is "the publish" ? save : string.Empty)}@exit /b 0\r\n");

        const string Today = "2026-10-10";

        var run = await ChildRunner.RunAsync(
            "pwsh",
            [
                "-NoProfile", "-NonInteractive", "-File", RepositoryLayout.ScriptIn(tree, "New-Release.ps1"),
                .. testPack
                    ? (string[])["-TestPackOnly"]
                    : ["-AllowPreRelease", "-DriftCheckFile", await WriteDriftCheckAsync(scratch.Path, "current", Today, _ => { }), "-DriftCheckToday", Today],
                "-PackVersion", version,
                "-PackDir", named,
                "-OutputDir", releases,
            ],
            scratch.Path,
            TestDefaults.ProcessHang,
            new Dictionary<string, string?> { ["PATH"] = standIn + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH") });

        var said = run.StandardOutput + run.StandardError;

        await Assert.That(run.ExitCode).IsEqualTo(1).Because(said);

        using (Assert.Multiple())
        {
            await Assert.That(await File.ReadAllTextAsync(beside)).IsEqualTo("mine");

            if (packs)
            {
                await Assert.That(said).Contains("  new: RELEASES").Because(said);
                await Assert.That(EntriesOf(Path.Combine(releases, "test-pack")))
                    .IsEqualTo(Listed([$"{ReleaseLayout.TestPackId}-9.9.9-full.nupkg", $"{ReleaseLayout.TestDownloadId}-installer.exe", $"{ReleaseLayout.TestDownloadId}-portable.zip", "twin"]));
                await Assert.That(EntriesOf(twin)).IsEqualTo(Listed([.. notes, "my results"]));
                await Assert.That(string.Concat(await Task.WhenAll(notes.Select(note => File.ReadAllTextAsync(Path.Combine(twin, note)))))).IsEqualTo(string.Concat(notes.Select(static _ => "mine")));
                await Assert.That(PackedIn(twin)).IsEmpty();
                await Assert.That(PackedIn(Path.Combine(releases, "test-pack"))).IsEqualTo(EntriesOf(Path.Combine(releases, "test-pack")));
                await Assert.That(File.Exists(Path.Combine(twin, "my results", "sizes.txt"))).IsTrue();
            }
        }

        if (savedBy is "nobody" or "the packing")
        {
            await Assert.That(said).Contains("the stand-in was asked to pack").Because(said);
            await Assert.That(string.Join(", ", Directory.EnumerateFileSystemEntries(named).Select(Path.GetFileName))).IsEqualTo("BrowserAI.exe");
            return;
        }

        await Assert.That(File.Exists(kept)).IsTrue().Because(said);
        await Assert.That((await File.ReadAllTextAsync(kept)).Trim()).IsEqualTo("mine");
        await Assert.That(string.Join(", ", Directory.EnumerateFileSystemEntries(named).Select(Path.GetFileName))).IsEqualTo("kept.txt");
        await Assert.That(said).DoesNotContain("the stand-in was asked to pack").Because(said);
        await Assert.That(said).Contains($"'{named}' is not empty").Because(said);
    }

    /// <summary>
    /// A process that the publish leaves behind does not hold the release script up.
    /// </summary>
    /// <remarks>
    /// The script runs for real in a scratch tree, with stand-ins for <c>vpk</c> and <c>dotnet</c>. The
    /// publish starts a process that inherits its output and lives on. The next step of the script is a
    /// stand-in as well, and says whether that process is still there: a script that waited for it finds it
    /// gone. It looks by the process id and the start time, because Windows gives an id out again. The process
    /// lives longer than any test waits, and the end of the test's own job is what ends it.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task AProcessThatThePublishLeavesBehindDoesNotHoldTheReleaseUp()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-left-o'behind");
        var tree = Path.Combine(scratch.Path, "tree");
        var standIn = Directory.CreateDirectory(Path.Combine(scratch.Path, "bin")).FullName;
        var project = Directory.CreateDirectory(Path.Combine(scratch.Path, "tree", "src", "BrowserAI")).FullName;
        var left = Path.Combine(scratch.Path, "left.txt");
        var document = Path.Combine(scratch.Path, "document.txt");
        var hold = (TestDefaults.ProcessHang * 2).TotalSeconds.ToString("F0", CultureInfo.InvariantCulture);

        // Before the scratch folder in what is disposed last, so that nothing in it is open when it goes.
        using var scope = new JobObjectScope();

        foreach (var name in (string[])["New-Release.ps1", "Test-DriftCheck.ps1", "Test-ReleaseVersion.ps1"])
        {
            await TestFiles.CopyAsync(RepositoryLayout.Script(name), RepositoryLayout.ScriptIn(tree, name));
        }

        await File.WriteAllTextAsync(Path.Combine(project, "packages.lock.json"), """{"dependencies":{"net":{"Velopack":{"resolved":"1.2.3"}}}}""");
        await File.WriteAllTextAsync(Path.Combine(standIn, "vpk.cmd"), "@echo Velopack CLI 1.2.3, for distributing applications\r\n");
        await File.WriteAllTextAsync(Path.Combine(standIn, "git.cmd"), "@exit /b 0\r\n");
        await File.WriteAllTextAsync(document, "the publish wrote this line\r\n");
        await File.WriteAllTextAsync(
            Path.Combine(standIn, "dotnet.cmd"),
            $"@\"{OutputHolder.Program}\" output-holder \"{document}\" {hold} \"{left}\"\r\n@exit /b %errorlevel%\r\n");
        await File.WriteAllTextAsync(
            RepositoryLayout.ScriptIn(tree, "Test-IlcFullPass.ps1"),
            $$"""
            param([string] $Log)
            $id, $created = (Get-Content -LiteralPath {{Shells.Quoted(left)}}).Split(' ')
            $process = Get-Process -Id $id -ErrorAction SilentlyContinue
            $alive = $null -ne $process -and $process.StartTime.ToFileTimeUtc() -eq [long] $created
            Write-Host "the process left behind is alive: $alive"
            Get-Content -LiteralPath $Log | Where-Object { $_ -match 'the publish wrote' } | Write-Host
            exit 1
            """);

        const string Today = "2026-10-10";

        var run = await scope.LaunchWithAsync(
            ChildRunner.Resolve("pwsh"),
            scratch.Path,
            ChildEnvironment.Build([new("PATH", standIn + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"))]),
            "-NoProfile", "-NonInteractive", "-File", RepositoryLayout.ScriptIn(tree, "New-Release.ps1"),
            "-DriftCheckFile", await WriteDriftCheckAsync(scratch.Path, "current", Today, _ => { }),
            "-DriftCheckToday", Today,
            "-PackVersion", "9.9.9",
            "-OutputDir", Path.Combine(scratch.Path, "Releases"));

        var finished = await run.WaitForExitAsync(TestDefaults.ProcessHang);

        // The script's last words, because the process that is left can keep the script's own output open.
        var said = await scope.SaidByAsync(run.Id, TestDefaults.ProcessHang, "shows no full ILC pass");

        await Assert.That(finished).IsTrue().Because(said);
        await Assert.That(said).Contains("the process left behind is alive: True").Because(said);
        await Assert.That(said).Contains("the publish wrote this line").Because(said);
        await Assert.That(run.TryReadExitCode()).IsEqualTo(1).Because(said);

        // Ended by the job and not by its number: closing the scope ends whatever is in it.
        await Assert.That(scope.ProcessIds()).IsNotEmpty().Because("the process that the publish left behind is in the job that ends it");
    }

    /// <summary>
    /// The payload build lets no package run an install script, and still refuses a package that has one.
    /// </summary>
    /// <remarks>
    /// The build takes the newest version of what it vendors, so a script of a bad version would run with the
    /// rights of whoever makes the release. The lock says which package has a script, so the refusal needs no
    /// script to have run. The payload that ships is held to have none as well: with a package that relies on
    /// its script, the switch would leave something out.
    /// </remarks>
    [Test]
    public async Task ThePayloadBuildRunsNoInstallScriptAndRefusesAPackageThatHasOne()
    {
        var script = await File.ReadAllTextAsync(RepositoryLayout.Script("Build-Payload.ps1"));
        var calls = script.Split('\n').Where(line => line.TrimStart().StartsWith("& $npm ", StringComparison.Ordinal)).ToList();

        await Assert.That(calls.Count).IsEqualTo(2);
        await Assert.That(calls.TrueForAll(line => line.Contains(" --ignore-scripts", StringComparison.Ordinal))).IsTrue().Because(string.Join("; ", calls));

        // An optional package counts when npm put it on the disk, which it does not for one of another system.
        await Assert.That(script).Contains("$entry['hasInstallScript'] -and");
        await Assert.That(script).Contains("(Test-Path -LiteralPath (Join-Path $mcpDir $_.Key))");

        var packages = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "upstream", "payload", "package-lock.json")))!["packages"]!.AsObject();

        await Assert.That(packages.Count).IsGreaterThan(1);
        await Assert.That(packages.Where(package => package.Value?["hasInstallScript"] is not null).Select(package => package.Key)).IsEmpty();
    }

    /// <summary>
    /// A release cut over a local feed that still holds this machine's own pre-release packs is
    /// refused, and the refusal names the files to clear.
    /// </summary>
    /// <remarks>
    /// This is the ordinary state between releases: every gate that installs a real installer packs a
    /// pre-release past the last tag into <c>Releases/</c>. Nothing pre-release is ever published, so
    /// the answer is to clear those files, and not that the version is too low.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task AReleaseCutOverLocalPreReleasePacksIsRefusedAndNamesWhatToClear()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-stale-feed");
        var manifest = await WriteFeedAsync(scratch.Path, "1.0.0", "1.0.1-alpha.0.2", "1.0.1-alpha.0.19");

        var (exit, _, output) = await ValidateAsync(manifest, "1.0.0");

        await Assert.That(exit).IsNotEqualTo(0);

        // The version that is in the way, by name.
        await Assert.That(output).Contains("1.0.1-alpha.0.19");

        // And exactly what to clear, with the two directories that must stay.
        await Assert.That(output).Contains("Releases");
        await Assert.That(output).Contains(".nupkg");
        await Assert.That(output).Contains("releases.win.json");
        await Assert.That(output).Contains("RELEASES");
        await Assert.That(output).Contains("assets.win.json");
        await Assert.That(output).Contains("archive");
        await Assert.That(output).Contains("test-pack");

        await Assert.That(output).DoesNotContain("BrowserAI only goes forward");

        // Control 1: a lower version than a published release is refused in that rule's own words.
        var released = await WriteFeedAsync(Path.Combine(scratch.Path, "b"), "1.0.0", "1.0.1");
        var (lowerExit, _, lowerOutput) = await ValidateAsync(released, "1.0.0");

        await Assert.That(lowerExit).IsNotEqualTo(0);
        await Assert.That(lowerOutput).Contains("BrowserAI only goes forward");

        // Control 2: a pre-release over the same feed is the ordinary gate pack. It is newer, so it
        // passes.
        var (gateExit, gateVerdict, _) = await ValidateAsync(manifest, "1.0.1-alpha.0.20");

        await Assert.That(gateExit).IsEqualTo(0);
        await Assert.That(gateVerdict.Trim()).IsEqualTo("monotonic");

        // Control 3: a release over a feed with only older pre-releases passes.
        var behind = await WriteFeedAsync(Path.Combine(scratch.Path, "c"), "0.9.0", "0.9.1-alpha.0.3");
        var (cutExit, cutVerdict, _) = await ValidateAsync(behind, "1.0.0");

        await Assert.That(cutExit).IsEqualTo(0);
        await Assert.That(cutVerdict.Trim()).IsEqualTo("monotonic");
    }

    [Test]
    [Property("Ring", "Scripts")]
    public async Task RepublishingTheNewestVersionOverItselfIsRefused()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-same");
        var manifest = await WriteFeedAsync(scratch.Path, "0.9.1");

        var (exit, _, output) = await ValidateAsync(manifest, "0.9.1");

        await Assert.That(exit).IsNotEqualTo(0);
        await Assert.That(output).Contains("already the newest release");
    }

    /// <summary>
    /// A four-part version and a <c>0.0.0</c> are both refused. <c>vpk</c> takes no four-part version,
    /// and says so only minutes into a publish. <c>0.0.0</c> is what a derivation that found no git tag
    /// gives.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task AFourPartVersionAndAZeroVersionAreBothRefused()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-shape");
        var manifest = Path.Combine(scratch.Path, "releases.win.json");

        var (fourPartExit, _, fourPartOutput) = await ValidateAsync(manifest, "0.9.1.0");
        await Assert.That(fourPartExit).IsNotEqualTo(0);
        await Assert.That(fourPartOutput).Contains("four-part");

        var (noTagExit, _, noTagOutput) = await ValidateAsync(manifest, "0.0.0-alpha.0.71");
        await Assert.That(noTagExit).IsNotEqualTo(0);
        await Assert.That(noTagOutput).Contains("no git tag");
    }

    /// <summary>
    /// Four packaging decisions that each fail in silence when they change, read out of the script.
    /// </summary>
    /// <remarks>
    /// <c>--msi</c> installs to <c>Program Files</c> and makes the updater ask for administrator
    /// rights, which a background server cannot answer. The execution stub returns after 59 ms while
    /// the app runs on, so a client registered against it sees its server die. Shortcuts default to a
    /// desktop icon as well. And "will always throw" in ILC's output is not a diagnostic, so no
    /// MSBuild property can catch it.
    /// </remarks>
    [Test]
    public async Task TheFourPackagingDecisionsAreStillInTheReleaseScript()
    {
        var script = await File.ReadAllTextAsync(ReleaseScript);

        // Read out of the argument array, without its comments: the script explains why --msi is never
        // passed, and a scan of the whole file would match that explanation.
        var start = script.IndexOf("$packArgs = @(", StringComparison.Ordinal);
        await Assert.That(start).IsGreaterThan(-1);

        var end = script.IndexOf("\n)", start, StringComparison.Ordinal);
        await Assert.That(end).IsGreaterThan(start);

        var passed = string.Join(
            '\n',
            script[start..end].Split('\n').Where(line => !line.TrimStart().StartsWith('#', StringComparison.Ordinal)));

        // Never per machine.
        await Assert.That(passed).DoesNotContain("--msi");

        // This one name decides which binary Setup.exe starts after an install, which one the stub and
        // `Update.exe start` launch, which one all four hooks run on, and what the shortcut points at.
        await Assert.That(passed).Contains("'--mainExe', 'BrowserAI.exe'");

        // A Start Menu entry, or nobody could open BrowserAI's page again after the install.
        await Assert.That(passed).Contains("'--shortcuts', 'StartMenuRoot'");

        // Never the default Desktop,StartMenuRoot, which is what arrives when the argument is dropped.
        await Assert.That(passed).DoesNotContain("Desktop");

        await Assert.That(passed).Contains("'--icon', $icon");

        // Nothing hands start arguments to the installer: `Setup.exe -- <args>` panics, installs
        // nothing and never exits.
        await Assert.That(script).DoesNotContain("Setup.exe' --");
        await Assert.That(script).Contains("will always throw");
    }

    /// <summary>
    /// The one executable is published into the pack directory behind its ILC gate, and may not be
    /// missing when the pack runs.
    /// </summary>
    /// <remarks>
    /// Every guard sits inside the loop over the publishes, so a second binary would get its own full
    /// pass and its own scan. The intermediates are cleared as well: <c>IlcCompile</c> is skipped when
    /// its object file is newer than its inputs, and then the log holds nothing of ILC's.
    /// </remarks>
    [Test]
    public async Task TheOneExecutableIsPublishedIntoThePackDirectoryBehindItsIlcGate()
    {
        var script = await File.ReadAllTextAsync(ReleaseScript);

        await Assert.That(script).Contains("$project = Join-Path $root 'src' 'BrowserAI' 'BrowserAI.csproj'");
        await Assert.That(script).Contains("@{ Project = $project; Exe = 'BrowserAI.exe'; What = 'one executable' }");

        // Nothing publishes the retired server or a project of the configuration app's own.
        await Assert.That(script).DoesNotContain("Exe = 'BrowserAI.Server.exe'");
        await Assert.That(script).DoesNotContain("$appProject");

        // The publish, the full-pass refusal and the complaint scan are all inside one loop over
        // $publishes, so there can be no binary whose log nobody read.
        var loop = script.IndexOf("foreach ($publish in $publishes) {", StringComparison.Ordinal);

        await Assert.That(loop).IsGreaterThan(-1);

        var publishLoop = script.IndexOf(
            "        Write-Host \"Publishing the $($publish.What) (NativeAOT) to $stage ...\"",
            StringComparison.Ordinal);

        await Assert.That(publishLoop).IsGreaterThan(-1);

        var body = script[publishLoop..];
        var gate = body.IndexOf("Test-IlcFullPass.ps1", StringComparison.Ordinal);
        var complaints = body.IndexOf("$ilcComplaints = $ilc", StringComparison.Ordinal);
        var end = body.IndexOf("\n    }", StringComparison.Ordinal);

        await Assert.That(gate).IsGreaterThan(-1);
        await Assert.That(complaints).IsGreaterThan(gate);
        await Assert.That(end).IsGreaterThan(complaints);

        // One log per binary, named for it, or a second publish overwrites the first one's log.
        await Assert.That(script).Contains("[System.IO.Path]::GetFileNameWithoutExtension($publish.Exe)");

        // The intermediates of each project, or its IlcCompile can be skipped.
        await Assert.That(script).Contains("$obj = Join-Path (Split-Path -Parent $publish.Project) 'obj' 'Release'");

        // And the pack refuses a directory without the executable.
        await Assert.That(script).Contains("so the $($publish.What) is missing and there is nothing releasable to pack");

        // Each publish stages into a directory of its own and is copied in afterwards: two publishes
        // with `-o` at one directory can leave one of the two executables out.
        await Assert.That(script).Contains("$stage = Join-Path $root 'artifacts' (\"publish-\" + [System.IO.Path]::GetFileNameWithoutExtension($publish.Exe))");
        await Assert.That(script).Contains("Add-ToPack $stage");
    }

    [Test]
    public async Task ThePackIdIsTheInstallDirectoryAndTheDownloadsAreRenamedBack()
    {
        var script = await File.ReadAllTextAsync(ReleaseScript);

        await Assert.That(script).Contains("$packId = 'BrowserAI.app'");
        await Assert.That(script).Contains("$downloadId = 'BrowserAI'");

        // Velopack derives the install directory from the pack id and from nothing else, so the id
        // puts the install root beside the data root and not on top of it. That matters because
        // Setup.exe deletes a non-empty install root, and an uninstall empties it.
        var start = script.IndexOf("$packArgs = @(", StringComparison.Ordinal);
        var end = script.IndexOf("\n)", start, StringComparison.Ordinal);

        await Assert.That(script[start..end]).Contains("'--packId', $packId");

        // The channel is in a download's name on every channel but the default one, so two channels in
        // one directory do not collide. The parameter's default and the literal have to agree.
        await Assert.That(script).Contains("[string] $Channel = 'win'");
        await Assert.That(script).Contains("$defaultChannel = 'win'");
        await Assert.That(script).Contains("$downloadSuffix = if ($Channel -eq $defaultChannel) { '' } else { \"-$Channel\" }");

        // Both downloads are renamed back to the name a person looks for.
        await Assert.That(script).Contains("Packed = \"$packId-$Channel-Setup.exe\";    Download = \"$downloadId$downloadSuffix.exe\"");
        await Assert.That(script).Contains("Packed = \"$packId-$Channel-Portable.zip\"; Download = \"$downloadId$downloadSuffix.zip\"");
        await Assert.That(script).Contains("Move-Item -LiteralPath $packedPath -Destination $downloadPath -Force");

        // An artifact that was not produced fails the release. Without that, the previous run's file
        // would stay in place under the right name.
        await Assert.That(script).Contains("so there is no $($download.What) to rename or to publish");
        await Assert.That(script).Contains("Required = $true");
        await Assert.That(script).DoesNotContain("Required = $false");

        // The manifest directory keeps the version in its name, because it is a record and not a
        // download.
        await Assert.That(script).Contains("$manifestDir = Join-Path $ArchiveDir \"$downloadId-$PackVersion-manifest\"");

        // The packages keep the pack id: Velopack finds them by the names in releases.<channel>.json,
        // and a renamed one is a 404 at somebody's first update.
        await Assert.That(script).Contains("$full = Join-Path $OutputDir \"$packId-$PackVersion-full.nupkg\"");
        await Assert.That(script).Contains("$delta = Join-Path $OutputDir \"$packId-$PackVersion-delta.nupkg\"");
    }

    /// <summary>
    /// The release script calls the generator of the release body, hands it the version it packs, puts
    /// the body beside the manifest, and reports it. What the body looks like is held by
    /// <c>ChangelogTests</c>.
    /// </summary>
    [Test]
    public async Task TheReleaseBodyIsGeneratedFromTheSectionRatherThanCutFromIt()
    {
        var script = await File.ReadAllTextAsync(ReleaseScript);

        await Assert.That(File.Exists(NotesScript)).IsTrue();

        // The invocation and not the first mention of the name: the comment above it names the script
        // too.
        var call = script.IndexOf("& (Join-Path $PSScriptRoot 'New-ReleaseNotes.ps1')", StringComparison.Ordinal);
        await Assert.That(call).IsGreaterThan(-1);

        // The version it packs, never one it works out again, or the two can disagree.
        var invocation = script[call..Math.Min(script.Length, call + 600)];

        await Assert.That(invocation).Contains("-Version $PackVersion");
        await Assert.That(invocation).Contains("-Destination");

        // The destination is named a few lines above the call, so the step is read as a whole.
        var step = script[Math.Max(0, call - 400)..Math.Min(script.Length, call + 600)];

        await Assert.That(step).Contains("$manifestDir");

        // And a failure stops the release instead of leaving it without a body.
        await Assert.That(invocation).Contains("if ($LASTEXITCODE -ne 0) { exit 1 }");

        // Skipped for a pre-release version, which is what every test pack is: it has no changelog
        // section and never will. Only the lines above the call are read, because the script tests the
        // pre-release suffix earlier as well, for another reason.
        var guard = script[Math.Max(0, call - 400)..call];

        await Assert.That(guard).Contains("if ($PackVersion -match '-')");
        await Assert.That(guard).Contains("else");

        // Reported, so that the shape the size guard chose is in the release record. The last report
        // object: `-TestPackOnly` returns its own, earlier.
        var report = script.LastIndexOf("[pscustomobject]@{", StringComparison.Ordinal);
        await Assert.That(report).IsGreaterThan(call);
        await Assert.That(script[report..]).Contains("ReleaseBody");
        await Assert.That(script[report..]).Contains("ReleaseBodyShape");
    }

    [Test]
    [Property("Ring", "Scripts")]
    public async Task TheResolvedSetManifestIsEmittedWithAllEightFilesAndWhatEachStates()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-manifest");
        var root = await SyntheticRootAsync(scratch.Path);
        var destination = Path.Combine(scratch.Path, "manifest");

        var (exit, _, output) = await RunAsync(
            ManifestScript, "-Root", root, "-Destination", destination, "-Version", "0.9.1", "-Tag", "v0.9.0-3-gabc1234");

        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(output).Contains("Resolved-set manifest");

        string[] expected =
        [
            "src-BrowserAI.packages.lock.json",
            "src-BrowserAI.Page.packages.lock.json",
            "src-BrowserAI.Core.packages.lock.json",
            "tests-BrowserAI.Tests.packages.lock.json",
            "tests-BrowserAI.TestProbe.packages.lock.json",
            "payload.package-lock.json",
            "payload.package.json",
            "payload.json",
            "browsers.json",
            "tool-verdicts.json",
            "drift-check.json",
            "manifest.json",
        ];

        var missing = expected.Where(name => !File.Exists(Path.Combine(destination, name))).ToList();
        await Assert.That(string.Join(", ", missing)).IsEmpty();

        // And nothing else, so the suite's own installer can never get into a release's manifest. The
        // npm package.json is among them because it is the only record that an override is in
        // force: npm writes no `overrides` block into its lock.
        var extra = Directory.EnumerateFileSystemEntries(destination)
            .Select(Path.GetFileName)
            .Where(name => !expected.Contains(name, StringComparer.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToList();

        await Assert.That(string.Join(", ", extra)).IsEmpty();

        var manifest = await File.ReadAllTextAsync(Path.Combine(destination, "manifest.json"));

        await Assert.That(manifest).Contains("\"version\": \"0.9.1\"");
        await Assert.That(manifest).Contains("\"tag\": \"v0.9.0-3-gabc1234\"");

        // Every version the resolved set has to state, read back from the copies.
        await Assert.That(manifest).Contains("\"Velopack\": \"9.9.9\"");
        await Assert.That(manifest).Contains("\"TUnit\": \"8.8.8\"");
        await Assert.That(manifest).Contains("\"@playwright/mcp\": \"0.0.777\"");
        await Assert.That(manifest).Contains("\"version\": \"v24.0.0\"");
        await Assert.That(manifest).Contains("\"revision\": \"4321\"");

        // RegisterAI: the release the payload took and the hash it was checked against, out of the
        // copied payload.json.
        await Assert.That(manifest).Contains("\"registerai\"");
        await Assert.That(manifest).Contains("\"tag\": \"v9.0.9\"");
        await Assert.That(manifest).Contains("\"sha256\": \"def789\"");

        // SQLite is compiled in from source, so no lock has it. The tests' own package of it has another
        // version in this fixture.
        await Assert.That(manifest).Contains("\"version\": \"3.99.0\"");
        await Assert.That(manifest).Contains("\"third-party/sqlite/sqlite3.c\": \"5a11e0\"");
        await Assert.That(manifest).DoesNotContain("3.88.0");

        // What the verdicts were judged against. Which tools a build forwards says little without the
        // upstream version it was judged on.
        await Assert.That(manifest).Contains("\"@playwright/mcp\": \"0.0.778\"");

        // A dependency the payload ships ahead of what the wrapper declares, through an npm
        // `overrides` entry. `override` is the opposite: a version a person held back. Both keys are
        // always there. The fixture makes the shipped, pinned and declared versions differ, so each
        // value is shown to be read from its own place.
        await Assert.That(manifest).Contains("\"pulledForward\"");
        await Assert.That(manifest).DoesNotContain("\"pulledForward\": null");
        await Assert.That(manifest).Contains("\"shipped\": \"1.99.0-alpha-2026-01-01\"");
        await Assert.That(manifest).Contains("\"pinnedTo\": \"1.99.0-alpha-2026-01-01\"");
        await Assert.That(manifest).Contains("\"@playwright/mcp\": \"1.99.0-alpha-2025-12-31\"");
        await Assert.That(manifest).Contains("\"playwright\": \"1.99.0-alpha-2025-12-31\"");

        // And the schema text that tells the two fields apart.
        await Assert.That(manifest).Contains("_pulledForward");
        await Assert.That(manifest).Contains("PULLED FORWARD");
    }

    /// <summary>
    /// A payload with no override in force writes <c>"pulledForward": null</c>. A key that is left out
    /// would also be what a build writes that cannot say.
    /// </summary>
    /// <remarks>
    /// The fixture differs from the other one in one file. Its lock still holds a
    /// <c>playwright-core</c> whose version differs from what its dependants declare, as any lock may,
    /// so the claim has to come from the <c>overrides</c> in <c>upstream/payload/package.json</c> and from
    /// nothing else.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task APayloadWithNoOverrideInForceSaysSoRatherThanSayingNothing()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-manifest-no-override");
        var root = await SyntheticRootAsync(scratch.Path, withOverride: false);
        var destination = Path.Combine(scratch.Path, "manifest");

        var (exit, _, _) = await RunAsync(
            ManifestScript, "-Root", root, "-Destination", destination, "-Version", "0.9.1", "-Tag", "v0.9.0-3-gabc1234");

        await Assert.That(exit).IsEqualTo(0);

        var manifest = await File.ReadAllTextAsync(Path.Combine(destination, "manifest.json"));

        await Assert.That(manifest).Contains("\"pulledForward\": null");
        await Assert.That(manifest).DoesNotContain("\"shipped\"");
        await Assert.That(manifest).DoesNotContain("\"pinnedTo\"");

        // That file is copied either way: it is what says that no override is in force.
        await Assert.That(File.Exists(Path.Combine(destination, "payload.package.json"))).IsTrue();
    }

    /// <summary>
    /// A publish log with no ILC pass in it is refused. MSBuild skips <c>IlcCompile</c> when its inputs
    /// have not changed and links the previous object again, and then a scan of the log for ILC's
    /// complaints finds nothing because ILC never ran.
    /// </summary>
    /// <remarks>
    /// The marker is ILC's own line, <c>Generating native code</c>, which is printed only when the
    /// compilation happens. A line count would depend on the verbosity, the project and the SDK.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task APublishLogWithNoIlcPassIsRefusedAndOneWithAPassIsAccepted()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-ilc");

        var full = Path.Combine(scratch.Path, "full.log");
        var incremental = Path.Combine(scratch.Path, "incremental.log");

        // The shapes MSBuild writes at -v:normal, cut to the lines that decide.
        await File.WriteAllTextAsync(full, string.Join(
            '\n',
            "  Determining projects to restore...",
            "      IlcCompile:",
            "        Generating native code",
            "        \"C:\\ilc\" @\"obj\\Release\\net11.0-windows\\win-x64\\native\\BrowserAI.ilc.rsp\"",
            "  Build succeeded."));

        await File.WriteAllTextAsync(incremental, string.Join(
            '\n',
            "  Determining projects to restore...",
            "       Skipping target \"IlcCompile\" because all output files are up-to-date with respect to the input files.",
            "  Build succeeded."));

        var (accepted, _, acceptedOutput) = await RunAsync(IlcPassScript, "-Log", full);

        await Assert.That(accepted).IsEqualTo(0);
        await Assert.That(acceptedOutput).Contains("full pass");

        var (refused, _, refusedOutput) = await RunAsync(IlcPassScript, "-Log", incremental);

        await Assert.That(refused).IsNotEqualTo(0);
        await Assert.That(refusedOutput).Contains("did not compile");
        await Assert.That(refusedOutput).Contains("IlcCompile");
        await Assert.That(refusedOutput).Contains("native");

        // A log with neither marker is refused too, and not read as a pass.
        var silent = Path.Combine(scratch.Path, "silent.log");

        await File.WriteAllTextAsync(silent, "  Build succeeded.");

        var (quiet, _, _) = await RunAsync(IlcPassScript, "-Log", silent);

        await Assert.That(quiet).IsNotEqualTo(0);
    }

    /// <summary>
    /// The release script clears the ILC intermediates before it publishes, and asks whether the pass
    /// happened before it reads the pass's output.
    /// </summary>
    /// <remarks>
    /// The order is what matters. Clearing the pack directory is not enough, because the up-to-date
    /// check looks at <c>obj\...\native\BrowserAI.obj</c>, and no MSBuild property turns it off.
    /// </remarks>
    [Test]
    public async Task TheReleaseScriptRemovesTheIlcIntermediatesAndThenRequiresAFullPass()
    {
        var script = await File.ReadAllTextAsync(ReleaseScript);

        var cleared = script.IndexOf("-Filter 'native' -Recurse -Directory", StringComparison.Ordinal);
        var published = script.IndexOf("\"dotnet publish ' + (($publishArgs", StringComparison.Ordinal);
        // The call and not the name, which the script's own description says first.
        var checked_ = script.IndexOf("'Test-IlcFullPass.ps1') -Log", StringComparison.Ordinal);
        var scanned = script.IndexOf("$ilcComplaints = $ilc", StringComparison.Ordinal);

        await Assert.That(cleared).IsGreaterThan(-1);
        await Assert.That(published).IsGreaterThan(cleared);
        await Assert.That(checked_).IsGreaterThan(published);
        await Assert.That(scanned).IsGreaterThan(checked_);
    }

    /// <summary>
    /// The suite's installer is packed under a test-only id and title, into a directory of its own, and
    /// is otherwise built from the same arguments as the one that ships.
    /// </summary>
    /// <remarks>
    /// Velopack 1.2 writes one Add/Remove Programs key per pack id per user, whatever the install
    /// location, and an uninstall deletes that key without looking at the location. An installer of the
    /// suite under the shipping id would therefore delete a real install's entry.
    /// </remarks>
    [Test]
    public async Task TheSuitesInstallerIsPackedUnderATestIdIntoADirectoryOfItsOwn()
    {
        var script = await File.ReadAllTextAsync(ReleaseScript);

        await Assert.That(script).Contains("$testPackId = 'BrowserAI.app.test'");
        await Assert.That(script).Contains("$testDownloadId = 'BrowserAI.test'");
        await Assert.That(script).Contains("$testOutputDir = Join-Path $OutputDir 'test-pack'");

        // The shipping id plus a suffix, so an edit to one cannot point the two at unrelated packages.
        await Assert.That(ReleaseLayout.TestPackId).IsEqualTo(ReleaseLayout.PackId + ".test");

        // The title as well: Velopack names the Start Menu shortcut `<title>.lnk`, so two packs under
        // one title share a shortcut, and the suite's uninstall would delete the real install's. Both
        // literals are asserted, because "they differ" also holds when the shipping one is renamed.
        await Assert.That(script).Contains("$packTitle = 'BrowserAI'");
        await Assert.That(script).Contains("$testPackTitle = 'BrowserAI (suite)'");
        await Assert.That(ReleaseLayout.TestPackTitle).IsNotEqualTo(ReleaseLayout.PackTitle);

        // The argument list takes the title from the variable, so replacing the variable replaces what
        // vpk is handed.
        await Assert.That(script).Contains("'--packTitle', $packTitle");

        // The second pack is the first one's arguments with three elements replaced, and nothing else.
        var built = script.IndexOf("$testPackArgs = @()", StringComparison.Ordinal);

        await Assert.That(built).IsGreaterThan(-1);

        var loop = script[built..script.IndexOf("Write-Host \"vpk $($testPackArgs -join ' ')\"", StringComparison.Ordinal)];

        await Assert.That(loop).Contains("'--packId'");
        await Assert.That(loop).Contains("$testPackId");
        await Assert.That(loop).Contains("'--packTitle'");
        await Assert.That(loop).Contains("$testPackTitle");
        await Assert.That(loop).Contains("'--outputDir'");
        await Assert.That(loop).Contains("$testOutputDir");

        // The second feed is cleared before it is packed into. After the pack, the clear would delete
        // the installer the suite is about to run. Without it, a gate's pre-release refuses the next
        // release. What the step does is tested in
        // TheSecondFeedIsClearedBeforeItIsPackedIntoAndNothingElseIs.
        var clear = script.IndexOf("Clear-TestPackFeed.ps1", StringComparison.Ordinal);
        var testPack = script.IndexOf("& vpk @testPackArgs", StringComparison.Ordinal);

        await Assert.That(clear).IsGreaterThan(-1);
        await Assert.That(testPack).IsGreaterThan(-1);
        await Assert.That(clear)
            .IsLessThan(testPack)
            .Because("clearing the feed after packing into it would delete the installer the suite runs");

        // It is handed the same names the pack is, so an edit to one cannot point the two at different
        // packages.
        await Assert.That(script).Contains("-Directory $testOutputDir -PackId $testPackId -DownloadId $testDownloadId -Channel $Channel");

        // And the names it lands under cannot be mistaken for release artifacts.
        await Assert.That(script).Contains("Download = \"$testDownloadId-installer.exe\"");
        await Assert.That(script).Contains("Download = \"$testDownloadId-portable.zip\"");

        // The published installer still has the name a person looks for.
        await Assert.That(script).Contains("Packed = \"$packId-$Channel-Setup.exe\";    Download = \"$downloadId$downloadSuffix.exe\"");
    }

    /// <summary>
    /// The second feed is cleared before it is packed into, and nothing else is.
    /// </summary>
    /// <remarks>
    /// <c>Releases/test-pack/</c> is a Velopack feed of its own, and every gate writes a pre-release into
    /// it that is newer than the next release. <c>vpk</c> refuses to pack an older version into a feed,
    /// so a stale one stops a release after the shipping artifacts are built. The shipping feed,
    /// <c>archive/</c> and any other file under <c>test-pack/</c> have to stay as they are.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task TheSecondFeedIsClearedBeforeItIsPackedIntoAndNothingElseIs()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-clear-test-feed");

        var shipping = Path.Combine(scratch.Path, "Releases");
        var archive = Path.Combine(shipping, "archive");
        var testPack = Path.Combine(shipping, "test-pack");

        _ = Directory.CreateDirectory(archive);
        _ = Directory.CreateDirectory(testPack);

        // The stale test feed as a gate pack leaves it, with the two artifacts after their rename.
        string[] cleared =
        [
            Path.Combine(testPack, $"{ReleaseLayout.TestPackId}-1.0.1-alpha.0.19-full.nupkg"),
            Path.Combine(testPack, $"{ReleaseLayout.TestPackId}-1.0.1-alpha.0.19-delta.nupkg"),
            Path.Combine(testPack, $"releases.{ReleaseLayout.Channel}.json"),
            Path.Combine(testPack, "RELEASES"),
            Path.Combine(testPack, $"assets.{ReleaseLayout.Channel}.json"),
            Path.Combine(testPack, $"{ReleaseLayout.TestDownloadId}-installer.exe"),
            Path.Combine(testPack, $"{ReleaseLayout.TestDownloadId}-portable.zip"),

            // And the names before the rename, which a run that died in between leaves.
            Path.Combine(testPack, $"{ReleaseLayout.TestPackId}-{ReleaseLayout.Channel}-Setup.exe"),
            Path.Combine(testPack, $"{ReleaseLayout.TestPackId}-{ReleaseLayout.Channel}-Portable.zip"),
        ];

        foreach (var file in cleared)
        {
            await File.WriteAllTextAsync(file, "stale");
        }

        // What must survive.
        string[] survivors =
        [
            // The shipping feed: its packages, its manifests, its artifacts.
            Path.Combine(shipping, $"{ReleaseLayout.PackId}-1.0.0-full.nupkg"),
            Path.Combine(shipping, $"releases.{ReleaseLayout.Channel}.json"),
            Path.Combine(shipping, "RELEASES"),
            Path.Combine(shipping, $"assets.{ReleaseLayout.Channel}.json"),
            Path.Combine(shipping, $"{ReleaseLayout.DownloadId}.exe"),

            // archive/, which holds the only copy of an older release.
            Path.Combine(archive, $"{ReleaseLayout.PackId}-1.0.0-full.nupkg"),

            // Files under test-pack/ that no pack writes: the step clears what is about to be rewritten,
            // and does not wipe the directory. The second has no version in its name, and the others have more than one.
            Path.Combine(testPack, "a-note-somebody-left.txt"),
            Path.Combine(testPack, $"{ReleaseLayout.TestPackId}-comparison.nupkg"),
            Path.Combine(testPack, $"{ReleaseLayout.TestPackId}-1.0.0 (local)-full.nupkg"),
            Path.Combine(testPack, $"{ReleaseLayout.TestPackId}-1.0.0_old-delta.nupkg"),
        ];

        foreach (var file in survivors)
        {
            await File.WriteAllTextAsync(file, $"keep {Path.GetFileName(file)}");
        }

        var (exit, _, output) = await RunAsync(
            ClearScript,
            "-Directory", testPack,
            "-PackId", ReleaseLayout.TestPackId,
            "-DownloadId", ReleaseLayout.TestDownloadId,
            "-Channel", ReleaseLayout.Channel);

        await Assert.That(exit).IsEqualTo(0);

        var stillThere = cleared.Where(File.Exists).Select(Path.GetFileName).ToArray();

        await Assert.That(string.Join(", ", stillThere!))
            .IsEqualTo(string.Empty)
            .Because("every file the next pack regenerates must be gone before vpk looks at the feed");

        foreach (var file in survivors)
        {
            await Assert.That(File.Exists(file))
                .IsTrue()
                .Because($"{file} is not the test pack's regenerated output and nothing may delete it");

            await Assert.That(await File.ReadAllTextAsync(file))
                .IsEqualTo($"keep {Path.GetFileName(file)}")
                .Because("a survivor must be untouched rather than merely present");
        }

        // It says what it did, or nobody can tell a deletion from a step that did not run.
        await Assert.That(output).Contains("test-pack");

        // An empty directory is no refusal: the first release on a machine meets one.
        var empty = Path.Combine(scratch.Path, "empty", "test-pack");
        _ = Directory.CreateDirectory(empty);

        var (emptyExit, _, _) = await RunAsync(
            ClearScript,
            "-Directory", empty,
            "-PackId", ReleaseLayout.TestPackId,
            "-DownloadId", ReleaseLayout.TestDownloadId,
            "-Channel", ReleaseLayout.Channel);

        await Assert.That(emptyExit).IsEqualTo(0);

        // Nor is a directory that does not exist, the state before the first gate pack.
        var (absentExit, _, _) = await RunAsync(
            ClearScript,
            "-Directory", Path.Combine(scratch.Path, "never", "test-pack"),
            "-PackId", ReleaseLayout.TestPackId,
            "-DownloadId", ReleaseLayout.TestDownloadId,
            "-Channel", ReleaseLayout.Channel);

        await Assert.That(absentExit).IsEqualTo(0);
    }

    /// <summary>
    /// The comparison around the test pack finds a file of a release that is gone, new or changed, also when its
    /// times say nothing, and looks at nothing under <c>test-pack</c>.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task AFileOfAReleaseThatChangesWhileTheTestPackIsMadeIsFound()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-files-left-o'alone");

        var releases = Path.Combine(scratch.Path, "Releases");
        var driver = Path.Combine(scratch.Path, "driver.ps1");
        var feed = Path.Combine(releases, $"releases.{ReleaseLayout.Channel}.json");
        var archived = Path.Combine(releases, "archive", "a package-1.0.0-full.nupkg");
        var pack = Path.Combine(releases, "test-pack", "RELEASES");

        foreach (var file in (string[])[feed, archived, pack])
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, $"keep {Path.GetFileName(file)}");
        }

        await Assert.That(await meanwhileAsync($"Set-Content -LiteralPath {Shells.Quoted(pack)} -Value 'another pack'")).IsEqualTo((0, string.Empty));

        await Assert.That(await meanwhileAsync($"Set-Content -LiteralPath {Shells.Quoted(archived + ".new")} -Value 'more'"))
            .IsEqualTo((1, $"new: {Path.GetRelativePath(releases, archived)}.new"));

        await Assert.That(await meanwhileAsync(
            $"""
            $file = Get-Item -LiteralPath {Shells.Quoted(feed)}
            $made, $written = $file.CreationTimeUtc, $file.LastWriteTimeUtc
            [System.IO.File]::WriteAllText($file.FullName, [System.IO.File]::ReadAllText($file.FullName).ToUpperInvariant())
            $file.CreationTimeUtc = $made
            $file.LastWriteTimeUtc = $written
            """)).IsEqualTo((1, $"other bytes: {Path.GetFileName(feed)}"));

        await Assert.That(await meanwhileAsync($"Remove-Item -LiteralPath {Shells.Quoted(archived)}"))
            .IsEqualTo((1, $"gone: {Path.GetRelativePath(releases, archived)}"));

        // Both looks in one PowerShell, as in the release script, with a change in between: the exit code, and which
        // files are named.
        async Task<(int Exit, string Named)> meanwhileAsync(string change)
        {
            await File.WriteAllTextAsync(
                driver,
                $"""
                $ErrorActionPreference = 'Stop'
                $before = & {Shells.Quoted(ShippingFilesScript)} -Directory {Shells.Quoted(releases)}
                {change}
                & {Shells.Quoted(ShippingFilesScript)} -Directory {Shells.Quoted(releases)} -Before $before
                exit $LASTEXITCODE
                """);

            var (exit, output, _) = await RunAsync(driver);
            var named = output.ReplaceLineEndings("\n").Split('\n').Where(static line => line.StartsWith("  ", StringComparison.Ordinal));

            return (exit, string.Join(", ", named.Select(static line => line.Trim())));
        }
    }

    /// <summary>
    /// A test-pack-only run packs the suite's installer and its shipping-id twin from this tree's
    /// publish, and leaves everything a release is made of alone.
    /// </summary>
    /// <remarks>
    /// Every gate builds the installer this way first, so that the tests with a real installer run
    /// this tree's hooks and not those of the last release. That run of the script is the one looked at
    /// here, when what it left is of this tree. Only without one does this test run the script itself, which
    /// takes a minute and gives the same answer.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task ATestPackOnlyRunPacksTheSuitesInstallerAndItsTwinAndNothingElse()
    {
        _ = await SuiteEnvironment.RequirePackagedReleaseAsync();
        await SuiteEnvironment.RequirePublishedSliceAsync();

        if (await TheGatesPackAsync() is { } made)
        {
            await (TestContext.Current?.OutputWriter.WriteLineAsync($"Looked at the pack under {ReleaseLayout.TestDirectory}, made from {made.From:O} to {made.To:O}, and made none.") ?? Task.CompletedTask);

            await HoldsTheInstallerAndItsTwinAsync(ReleaseLayout.TestDirectory, ReleaseLayout.PackedBinaries, isFresh: false);

            // The run itself compared the files of a release from before it with those after it, and takes the twin
            // away when one changed. A release that was cut since may stand there, so they are not compared again.
            // What that run said is in the gate's own log, so the lines with the times are looked for in the
            // script.
            var script = await File.ReadAllTextAsync(ReleaseScript);

            // Before the first step that writes beside the release, and after the last one.
            string[] order =
            [
                "$releaseFiles = & (Join-Path $PSScriptRoot 'Test-ShippingFiles.ps1') -Directory $OutputDir",
                "'Clear-TestPackFeed.ps1') `",
                "& vpk @testPackArgs",
                "& vpk @twinPackArgs",
                "Remove-Item -LiteralPath $path -Force",
                "'Test-ShippingFiles.ps1') -Directory $OutputDir -Before $releaseFiles\n    if ($LASTEXITCODE -ne 0) {",
                "    exit 0",
            ];

            var places = order.Select(step => script.ReplaceLineEndings("\n").LastIndexOf(step, StringComparison.Ordinal)).ToList();

            await Assert.That(places).DoesNotContain(-1);
            await Assert.That(places).IsInOrder();

            await Assert.That(script).Contains("Write-Host \"vpk pack of $testPackId took");
            await Assert.That(script).Contains("Write-Host \"vpk pack of the twin took");
            return;
        }

        using var scratch = await ScratchDirectory.CreateAsync("release-test-pack-only");

        var releases = Path.Combine(scratch.Path, "Releases");
        var archive = Directory.CreateDirectory(Path.Combine(releases, "archive")).FullName;

        // What a release is made of, planted with bytes that name themselves.
        string[] shipping =
        [
            Path.Combine(releases, $"{ReleaseLayout.PackId}-1.0.0-full.nupkg"),
            Path.Combine(releases, $"releases.{ReleaseLayout.Channel}.json"),
            Path.Combine(releases, "RELEASES"),
            Path.Combine(releases, $"assets.{ReleaseLayout.Channel}.json"),
            Path.Combine(releases, $"{ReleaseLayout.DownloadId}.exe"),
            Path.Combine(releases, $"{ReleaseLayout.DownloadId}.zip"),
            Path.Combine(archive, $"{ReleaseLayout.PackId}-1.0.0-full.nupkg"),
        ];

        foreach (var file in shipping)
        {
            await File.WriteAllTextAsync(file, $"keep {Path.GetFileName(file)}");
        }

        // The version is that of the program that is packed. A commit that touches nothing the program is made from
        // moves the tree's version and leaves the program good for every run but a release's, and with the tree's
        // the script would refuse it. That the script works the version out by itself is held by every gate, which
        // names none, and by the test of a fresh checkout.
        var (exit, _, output) = await RunAsync(
            ReleaseScript,
            "-TestPackOnly",
            "-PackVersion", PublishedSlice.BakedVersion(),
            "-OutputDir", releases,
            "-PackDir", Path.Combine(scratch.Path, "packdir"));

        await Assert.That(exit).IsEqualTo(0).Because(output);

        // Nothing a release is made of moved, and nothing was added beside it.
        foreach (var file in shipping)
        {
            await Assert.That(await File.ReadAllTextAsync(file)).IsEqualTo($"keep {Path.GetFileName(file)}");
        }

        await Assert.That(string.Join(", ", Directory.EnumerateFileSystemEntries(releases).Select(Path.GetFileName).Order(StringComparer.Ordinal)))
            .IsEqualTo(string.Join(", ", shipping.Where(file => Path.GetDirectoryName(file) == releases).Select(Path.GetFileName).Append("archive").Append("test-pack").Order(StringComparer.Ordinal)));
        await Assert.That(Directory.EnumerateFileSystemEntries(archive).Count()).IsEqualTo(1);

        await HoldsTheInstallerAndItsTwinAsync(Path.Combine(releases, "test-pack"), ReleaseLayout.PackedBinariesFor(fromReleasePublish: false), isFresh: true);

        // It says how long each pack took.
        await Assert.That(output).Contains($"vpk pack of {ReleaseLayout.TestPackId} took");
        await Assert.That(output).Contains("vpk pack of the twin took");
    }

    /// <summary>
    /// When the test pack that lies there was made, or <see langword="null"/> when it says nothing about this
    /// tree and this script.
    /// </summary>
    /// <remarks>
    /// The script copies the publish, packs, and packs the twin, in that order. So the copy's folder and the
    /// twin's package give the two ends. The pack counts when it has this tree's version and the bytes of the
    /// program this run tests, and when no script under <c>build</c> was changed after it.
    /// </remarks>
    private static async Task<(DateTime From, DateTime To)?> TheGatesPackAsync()
    {
        var root = RepositoryLayout.Root.FullName;
        var copy = new DirectoryInfo(Path.Combine(root, "artifacts", "publish-test-pack"));
        var package = new FileInfo(Path.Combine(ReleaseLayout.TestDirectory, $"{ReleaseLayout.TestPackId}-{PublishedSlice.BakedVersion()}-full.nupkg"));
        var twin = new FileInfo(Path.Combine(ReleaseLayout.TwinDirectory, $"{ReleaseLayout.PackId}-{PublishedSlice.BakedVersion()}-full.nupkg"));

        if (!copy.Exists || !package.Exists || !twin.Exists)
        {
            return null;
        }

        var (from, to) = (copy.LastWriteTimeUtc, twin.LastWriteTimeUtc);
        var changed = new DirectoryInfo(Path.Combine(root, "build")).EnumerateFiles("*.ps1", SearchOption.AllDirectories).Max(static script => script.LastWriteTimeUtc);

        return changed < from
            && from < package.LastWriteTimeUtc
            && package.LastWriteTimeUtc < to
            && await ReleaseLayout.MismatchBetweenAsync(package.FullName, ReleaseLayout.PackedBinaries) is null
                ? (from, to)
                : null;
    }

    /// <summary>
    /// Holds what a test-pack-only run leaves in its folder: the suite's installer at this tree's version with
    /// these binaries, its twin, and nothing else.
    /// </summary>
    /// <param name="testPack">The folder.</param>
    /// <param name="binaries">What the package has to carry.</param>
    /// <param name="isFresh">
    /// Whether the run made the folder. In one that was there, a pack leaves alone what somebody put beside its
    /// files, so only the names that a pack writes count.
    /// </param>
    private static async Task HoldsTheInstallerAndItsTwinAsync(string testPack, IReadOnlyList<(string Entry, string Published)> binaries, bool isFresh)
    {
        var version = PublishedSlice.BakedVersion();
        var package = $"{ReleaseLayout.TestPackId}-{version}-full.nupkg";
        string[] feed = ["RELEASES", $"assets.{ReleaseLayout.Channel}.json", $"releases.{ReleaseLayout.Channel}.json"];

        await Assert.That(isFresh ? EntriesOf(testPack) : PackedIn(testPack))
            .IsEqualTo(Listed([.. feed, package, $"{ReleaseLayout.TestDownloadId}-installer.exe", $"{ReleaseLayout.TestDownloadId}-portable.zip", "twin"]));
        await Assert.That(await ReleaseLayout.MismatchBetweenAsync(Path.Combine(testPack, package), binaries)).IsNull();

        // The twin is under the shipping id, with nothing an installer could run.
        await Assert.That(isFresh ? EntriesOf(Path.Combine(testPack, "twin")) : PackedIn(Path.Combine(testPack, "twin")))
            .IsEqualTo(Listed([.. feed, $"{ReleaseLayout.PackId}-{version}-full.nupkg"]));
    }

    /// <summary>What a test pack wrote directly in a folder, as one comparable string, by the names that it gives.</summary>
    private static string PackedIn(string folder) =>
        Listed(Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName).Where(static name => NameOfAPack().IsMatch(name!)));

    [GeneratedRegex(@"^(?:twin|RELEASES|(?:assets|releases)\." + ReleaseLayout.Channel + @"\.json|BrowserAI\.test-(?:installer\.exe|portable\.zip)|BrowserAI\.app(?:\.test)?-(?:\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?-(?:full|delta)\.nupkg|" + ReleaseLayout.Channel + @"-(?:Setup\.exe|Portable\.zip)))$")]
    private static partial Regex NameOfAPack();

    /// <summary>The files and folders directly in a folder, as one comparable string.</summary>
    private static string EntriesOf(string folder) =>
        Listed(Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName));

    /// <summary>Names as one comparable string.</summary>
    private static string Listed(IEnumerable<string?> names) => string.Join(", ", names.Order(StringComparer.Ordinal));

    /// <summary>
    /// What an Add/Remove entry is, decided from its recorded location: a real install is never
    /// refused, and a leftover of the suite's own always is.
    /// </summary>
    /// <remarks>
    /// Tested over made-up locations, because planting a real uninstall key is what the check exists to
    /// prevent. The suite judges only its own test id, where every key that outlives a run is a run
    /// that did not clean up.
    /// </remarks>
    [Test]
    public async Task ARealInstallIsNeverDanglingAndTheSuitesOwnLeftoversAlwaysAre()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-arp");
        var elsewhere = await ScratchDirectory.CreateAsync("release-arp-real");

        using (elsewhere)
        {
            // No key: a clean machine.
            await Assert.That(ReleaseLayout.Judge(null, scratch.Path))
                .IsEqualTo(ReleaseLayout.UninstallKeyState.Absent);

            // A location that is gone: the tree was removed and the removal of the key was interrupted.
            await Assert.That(ReleaseLayout.Judge(Path.Combine(scratch.Path, "went-away"), scratch.Path))
                .IsEqualTo(ReleaseLayout.UninstallKeyState.Dangling);

            // A key with no location at all reads the same way.
            await Assert.That(ReleaseLayout.Judge(string.Empty, scratch.Path))
                .IsEqualTo(ReleaseLayout.UninstallKeyState.Dangling);

            // A location that exists under the suite's scratch root is still the suite's: a test that was
            // killed between the install and the uninstall leaves this.
            await Assert.That(ReleaseLayout.Judge(scratch.Path, scratch.Path))
                .IsEqualTo(ReleaseLayout.UninstallKeyState.Dangling);

            // A directory that exists and is not the suite's is a real install. Reading it as a leftover
            // would stop every run on a machine that has BrowserAI installed.
            await Assert.That(ReleaseLayout.Judge(elsewhere.Path, scratch.Path))
                .IsEqualTo(ReleaseLayout.UninstallKeyState.Real);
        }

        // The coverage block names the key and the command that clears it.
        await Assert.That(ReleaseLayout.TestUninstallKey).Contains(ReleaseLayout.TestPackId);
        await Assert.That(ReleaseLayout.ClearTheLeftoverKey).Contains("reg delete");
        await Assert.That(ReleaseLayout.ClearTheLeftoverKey).Contains(ReleaseLayout.TestUninstallKey);

        // And it judges the test id and nothing else.
        await Assert.That(ReleaseLayout.TestUninstallKey.EndsWith(ReleaseLayout.PackId, StringComparison.Ordinal)).IsFalse();
    }

    /// <summary>
    /// A missing file refuses the manifest instead of writing a partial one, which would read like a
    /// complete one later. The refusal names the file.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task AMissingFileRefusesTheManifestRatherThanWritingAPartialOne()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-manifest-partial");
        var root = await SyntheticRootAsync(scratch.Path);
        File.Delete(Path.Combine(root, "payload", "payload.json"));

        var destination = Path.Combine(scratch.Path, "manifest");

        var (exit, _, output) = await RunAsync(
            ManifestScript, "-Root", root, "-Destination", destination, "-Version", "0.9.1");

        await Assert.That(exit).IsNotEqualTo(0);
        await Assert.That(output).Contains("payload/payload.json");
        await Assert.That(output).Contains("Build-Payload.ps1");
        await Assert.That(Directory.Exists(destination)).IsFalse();
    }

    /// <summary>
    /// A payload that carries no RegisterAI refuses the manifest and writes nothing: such a release
    /// could not register BrowserAI in any client.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task APayloadWithoutRegisterAiRefusesTheManifestAndWritesNothing()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-manifest-registerai");
        var root = await SyntheticRootAsync(scratch.Path);

        await File.WriteAllTextAsync(Path.Combine(root, "payload", "payload.json"), """
            {"node":{"version":"v24.0.0","lts":"Synthetic","sha256":"abc123"},
             "npm":{"@playwright/mcp":"0.0.777"}}
            """);

        var destination = Path.Combine(scratch.Path, "manifest");

        var (exit, _, output) = await RunAsync(
            ManifestScript, "-Root", root, "-Destination", destination, "-Version", "0.9.1");

        await Assert.That(exit).IsNotEqualTo(0);
        await Assert.That(output).Contains("registerai");
        await Assert.That(output).Contains("Get-RegisterAi.ps1");
        await Assert.That(Directory.Exists(destination)).IsFalse();
    }

    /// <summary>
    /// A file that names a user's folder refuses the manifest and writes nothing, because the manifest
    /// is committed. The refusal names the file.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task AFileThatNamesAUsersFolderRefusesTheManifestAndWritesNothing()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-manifest-personal");
        var root = await SyntheticRootAsync(scratch.Path);

        await File.WriteAllTextAsync(Path.Combine(root, "payload", "payload.json"), """
            {"node":{"version":"v24.0.0","lts":"Synthetic","sha256":"abc123"},
             "npm":{"@playwright/mcp":"0.0.777"},
             "browsers":{"root":"C:\\Users\\someone\\AppData\\Local\\BrowserAI\\browsers"},
             "registerai":{"version":"9.0.9","tag":"v9.0.9","source":"release","sha256":"def789"}}
            """);

        var destination = Path.Combine(scratch.Path, "manifest");

        var (exit, _, output) = await RunAsync(
            ManifestScript, "-Root", root, "-Destination", destination, "-Version", "0.9.1");

        await Assert.That(exit).IsNotEqualTo(0);
        await Assert.That(output).Contains("payload/payload.json names a user's folder");
        await Assert.That(output).DoesNotContain("tool-verdicts.json");
        await Assert.That(Directory.Exists(destination)).IsFalse();
    }

    /// <summary>
    /// The manifest states whether a dependency was held back for the release, and an ordinary release
    /// says <c>null</c>. A key that is left out would also be what a build writes that cannot say.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task TheManifestStatesWhetherTheReleaseWasACrunchOverride()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-manifest-override");
        var root = await SyntheticRootAsync(scratch.Path);

        var ordinary = Path.Combine(scratch.Path, "ordinary");

        var (plainExit, _, _) = await RunAsync(
            ManifestScript, "-Root", root, "-Destination", ordinary, "-Version", "0.9.1", "-Tag", "v0.9.0-3-gabc1234");

        await Assert.That(plainExit).IsEqualTo(0);

        var plain = await File.ReadAllTextAsync(Path.Combine(ordinary, "manifest.json"));

        await Assert.That(plain).Contains("\"override\": null");

        // And one with a version held back: what was held, at what version, against what newest, why,
        // and who decided.
        var overridden = Path.Combine(scratch.Path, "overridden");

        var (overrideExit, _, _) = await RunAsync(
            ManifestScript,
            "-Root", root,
            "-Destination", overridden,
            "-Version", "0.9.1",
            "-Tag", "v0.9.0-3-gabc1234",
            "-OverriddenPackage", "@playwright/mcp",
            "-OverrideHeldAt", "0.0.700",
            "-OverrideNewest", "0.0.777",
            "-OverrideReason", "0.0.777 renamed browser_click and the release could not wait",
            "-OverrideDecidedBy", "the owner");

        await Assert.That(overrideExit).IsEqualTo(0);

        var stated = await File.ReadAllTextAsync(Path.Combine(overridden, "manifest.json"));

        await Assert.That(stated).DoesNotContain("\"override\": null");
        await Assert.That(stated).Contains("\"package\": \"@playwright/mcp\"");
        await Assert.That(stated).Contains("\"heldAt\": \"0.0.700\"");
        await Assert.That(stated).Contains("\"newest\": \"0.0.777\"");
        await Assert.That(stated).Contains("renamed browser_click");
        await Assert.That(stated).Contains("\"decidedBy\": \"the owner\"");
    }

    /// <summary>
    /// An override stated in part is refused, naming what is missing: half of it would read like a
    /// complete account later.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task AnOverrideStatedInPartRefusesTheManifestRatherThanWritingHalfAClaim()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-manifest-half-override");
        var root = await SyntheticRootAsync(scratch.Path);
        var destination = Path.Combine(scratch.Path, "manifest");

        var (exit, _, output) = await RunAsync(
            ManifestScript,
            "-Root", root,
            "-Destination", destination,
            "-Version", "0.9.1",
            "-OverriddenPackage", "@playwright/mcp",
            "-OverrideHeldAt", "0.0.700");

        await Assert.That(exit).IsNotEqualTo(0);

        // It names what is missing, for the person who took the decision.
        await Assert.That(output).Contains("OverrideNewest");
        await Assert.That(output).Contains("OverrideReason");
        await Assert.That(output).Contains("OverrideDecidedBy");
        await Assert.That(Directory.Exists(destination)).IsFalse();
    }

    /// <summary>The release script writes the manifest itself. The tests above show what that script does.</summary>
    [Test]
    public async Task TheReleaseScriptEmitsTheResolvedSetManifest()
    {
        var script = await File.ReadAllTextAsync(ReleaseScript);

        await Assert.That(script).Contains("Write-ReleaseManifest.ps1");
        await Assert.That(script).Contains("-Package $full");
    }

    /// <summary>
    /// Builds a repository-shaped tree with the files of a manifest, holding versions no real resolve could
    /// give, so that a value in the manifest was read and is no default. Returns its root.
    /// </summary>
    /// <remarks>
    /// It is not the repository's own root, because <c>payload/payload.json</c> exists only on a
    /// machine that has built a payload. <paramref name="withOverride"/> says whether
    /// <c>upstream/payload/package.json</c> carries an npm <c>overrides</c> entry.
    /// </remarks>
    private static async Task<string> SyntheticRootAsync(string directory, bool withOverride = true)
    {
        var root = Path.Combine(directory, "root");

        async Task writeAsync(string relative, string content)
        {
            var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, content);
        }

        const string ProductLock = """
            {"version":1,"dependencies":{"net11.0-windows":{
              "ModelContextProtocol":{"type":"Direct","resolved":"7.7.7"},
              "Velopack":{"type":"Direct","resolved":"9.9.9"},
              "MinVer":{"type":"Direct","resolved":"6.6.6"}}}}
            """;

        await writeAsync("src/BrowserAI/packages.lock.json", ProductLock);
        await writeAsync("src/BrowserAI.Page/packages.lock.json", ProductLock);
        await writeAsync("src/BrowserAI.Core/packages.lock.json", ProductLock);
        await writeAsync("tests/BrowserAI.Tests/packages.lock.json", """
            {"version":1,"dependencies":{"net11.0-windows":{
              "TUnit":{"type":"Direct","resolved":"8.8.8"},
              "SourceGear.sqlite3":{"type":"Direct","resolved":"3.88.0"}}}}
            """);
        await writeAsync("tests/BrowserAI.TestProbe/packages.lock.json", """
            {"version":1,"dependencies":{"net11.0-windows":{}}}
            """);
        // The empty-string key is needed: npm records the root project under "", and PowerShell's
        // ConvertFrom-Json refuses an empty property name without -AsHashtable.
        //
        // The three playwright-core versions differ on purpose: the one that ships is the lock's own
        // entry, what the wrapper and `playwright` declare is a day earlier, and the pin is in
        // package.json. A fixture with one version could not tell which was read.
        await writeAsync("upstream/payload/package-lock.json", """
            {"name":"payload","lockfileVersion":3,"packages":{
              "":{"name":"payload","dependencies":{"@playwright/mcp":"latest"}},
              "node_modules/@playwright/mcp":{"version":"0.0.777",
                "dependencies":{"playwright":"1.99.0-alpha-2025-12-31","playwright-core":"1.99.0-alpha-2025-12-31"}},
              "node_modules/playwright":{"version":"1.99.0-alpha-2025-12-31",
                "dependencies":{"playwright-core":"1.99.0-alpha-2025-12-31"}},
              "node_modules/playwright-core":{"version":"1.99.0-alpha-2026-01-01"}}}
            """);
        // The only record that an override is in force. The `//` key is npm's convention for a comment,
        // and the real file has it too, so a parser has to take it.
        await writeAsync("upstream/payload/package.json", withOverride
            ? """
            {"name":"payload","version":"0.0.0","private":true,
             "//":["a note npm ignores"],
             "dependencies":{"@playwright/mcp":"latest"},
             "overrides":{"playwright-core":"1.99.0-alpha-2026-01-01"}}
            """
            : """
            {"name":"payload","version":"0.0.0","private":true,
             "//":["a note npm ignores"],
             "dependencies":{"@playwright/mcp":"latest"}}
            """);
        // The registerai block is what build/payload/Get-RegisterAi.ps1 writes, with values of no real release.
        await writeAsync("payload/payload.json", """
            {"node":{"version":"v24.0.0","lts":"Synthetic","sha256":"abc123"},
             "npm":{"@playwright/mcp":"0.0.777"},
             "registerai":{"version":"9.0.9","tag":"v9.0.9","source":"release","sha256":"def789"}}
            """);
        await writeAsync("upstream/snapshots/browsers.json", """
            {"browsers":[{"name":"chromium","revision":"4321","browserVersion":"999.0.0.0"},
                         {"name":"winldd","revision":"1007"}]}
            """);
        // 0.0.778 and not the 0.0.777 above: the manifest has to read this file's own judgedAgainst
        // and not the payload lock's version.
        await writeAsync("tool-verdicts.json", """
            {"schemaVersion":1,
             "judgedAgainst":{"@playwright/mcp":"0.0.778","playwright-core":"1.99.0-alpha-2026-01-01"},
             "upstream":{"browser_close":{"verdict":"allow"}},
             "browserai":{"browserai_list":{"verdict":"answer"}}}
            """);
        await writeAsync("upstream/check.json", """
            {"vendored":{"sqlite-amalgamation":{"pinned":"3.99.0",
              "files":{"third-party/sqlite/sqlite3.c":"5a11e0","third-party/sqlite/sqlite3.h":"5a11e1"}}}}
            """);

        return root;
    }

    /// <summary>Asks the version check about a feed, with an archive that holds nothing.</summary>
    private static Task<(int Exit, string Verdict, string Everything)> ValidateAsync(string manifest, string version, params string[] more) =>
        ValidateAgainstAsync(manifest, Path.Combine(Path.GetDirectoryName(manifest)!, "archive"), version, more);

    /// <summary>
    /// Asks the version check. Unless the test names a checkout, it is one whose <c>origin</c> has no tag, so that no test
    /// asks the origin of this one.
    /// </summary>
    private static async Task<(int Exit, string Verdict, string Everything)> ValidateAgainstAsync(string manifest, string archive, string version, params string[] more)
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-origin");

        string[] repository = more.Contains("-Repository", StringComparer.Ordinal) ? [] : ["-Repository", await CheckoutWithAnOriginAsync(scratch.Path)];

        return await RunAsync(ValidationScript, ["-Manifest", manifest, "-Archive", archive, "-Version", version, .. repository, .. more]);
    }

    /// <summary>A checkout with one commit, and beside it a repository as its <c>origin</c>, which has the tags named here.</summary>
    private static async Task<string> CheckoutWithAnOriginAsync(string directory, params string[] tags)
    {
        var origin = Path.Combine(directory, "origin");
        var checkout = Path.Combine(directory, "checkout");

        await gitAsync("init", "--quiet", "--bare", origin);
        await gitAsync("init", "--quiet", checkout);
        await gitAsync("-C", checkout, "remote", "add", "origin", origin);

        if (tags.Length > 0)
        {
            await gitAsync("-C", checkout, "-c", "user.name=t", "-c", "user.email=t@example.invalid", "-c", "commit.gpgsign=false", "commit", "--quiet", "--allow-empty", "-m", "a commit");

            foreach (var tag in tags)
            {
                await gitAsync("-C", checkout, "-c", "tag.gpgsign=false", "tag", tag);
            }

            await gitAsync("-C", checkout, "push", "--quiet", "origin", "--tags");
        }

        return checkout;

        async Task gitAsync(params string[] arguments)
        {
            var (exit, said) = await RunGitAsync(directory, arguments);
            await Assert.That(exit).IsEqualTo(0).Because(said);
        }
    }

    private static async Task<string> WriteFeedAsync(string directory, params string[] versions)
    {
        _ = Directory.CreateDirectory(directory);

        var manifest = Path.Combine(directory, "releases.win.json");
        var assets = versions.Select(version =>
            $$"""{"PackageId":"BrowserAI","Version":"{{version}}","Type":"Full","FileName":"BrowserAI-{{version}}-full.nupkg","SHA1":"","SHA256":"","Size":1}""");

        await File.WriteAllTextAsync(manifest, $$"""{"Assets":[{{string.Join(",", assets)}}]}""");
        return manifest;
    }

    /// <summary>
    /// Every release packs full packages only, and the feed it writes carries no <c>Delta</c> row: the
    /// packages are small enough that deltas are not worth their trouble.
    /// </summary>
    /// <remarks>
    /// Two halves: the script has to pass <c>--delta None</c>, and the option has to mean what the
    /// script assumes, which only a real <c>vpk</c> can say. <c>vpk pack --help</c> of 1.2.158 does not
    /// name the modes; a wrong value makes it list them. The pack is a small real executable and takes
    /// about a second.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task EveryReleasePacksFullPackagesOnlyAndTheFeedCarriesNoDeltaRow()
    {
        _ = await SuiteEnvironment.RequirePackagedReleaseAsync();

        // Half one: the script passes it, read out of the argument array.
        var script = await File.ReadAllTextAsync(ReleaseScript);
        var start = script.IndexOf("$packArgs = @(", StringComparison.Ordinal);

        await Assert.That(start).IsGreaterThan(-1);

        var end = script.IndexOf("\n)", start, StringComparison.Ordinal);
        var passed = string.Join(
            '\n',
            script[start..end].Split('\n').Where(line => !line.TrimStart().StartsWith('#', StringComparison.Ordinal)));

        await Assert.That(passed)
            .Contains("'--delta', 'None'")
            .Because("full packages only is a decision of record, and a release that stopped passing it would"
                + " start emitting deltas again with nothing to say so");

        // Half two: a real pack, twice, into a feed that already holds the previous full package.
        using var scratch = await ScratchDirectory.CreateAsync("release-full-only");

        var packDir = Path.Combine(scratch.Path, "packdir");
        var withOption = Path.Combine(scratch.Path, "with-option");
        var without = Path.Combine(scratch.Path, "without");

        foreach (var directory in new[] { packDir, withOption, without })
        {
            _ = Directory.CreateDirectory(directory);
        }

        await TestFiles.CopyAsync(SmallRealExecutable(), Path.Combine(packDir, "App.exe"));

        string[] common =
        [
            "pack",
            "--packId", ReleaseLayout.TestPackId,
            "--packDir", packDir,
            "--mainExe", "App.exe",
            "--channel", "win",
            "--legacyConsole",
        ];

        await Assert.That(await Vpk.RunAsync([.. common, "--packVersion", "1.0.0", "--outputDir", withOption])).IsEqualTo(0);

        // The same starting feed for both, so that only the option differs.
        foreach (var file in new DirectoryInfo(withOption).EnumerateFiles())
        {
            await TestFiles.CopyAsync(file.FullName, Path.Combine(without, file.Name));
        }

        await Assert.That(await Vpk.RunAsync([.. common, "--packVersion", "1.1.0", "--outputDir", withOption, "--delta", "None"])).IsEqualTo(0);
        await Assert.That(await Vpk.RunAsync([.. common, "--packVersion", "1.1.0", "--outputDir", without])).IsEqualTo(0);

        // With the option: full packages only, and the feed says so.
        await Assert.That(DeltaPackagesIn(withOption)).IsEmpty();
        await Assert.That(await DeltaRowsInAsync(withOption)).IsEqualTo(0);
        await Assert.That(FullPackagesIn(withOption).Count).IsEqualTo(2);

        // The positive control: the same two packs without the option do give a delta, so the empty
        // result above is not vpk having nothing to compare with.
        await Assert.That(DeltaPackagesIn(without)).IsNotEmpty();
        await Assert.That(await DeltaRowsInAsync(without)).IsEqualTo(1);
    }

    /// <summary>The path of a real executable small enough to pack in about a second.</summary>
    private static string SmallRealExecutable()
    {
        var probe = new DirectoryInfo(Path.Combine(RepositoryLayout.Root.FullName, "tests", "BrowserAI.TestProbe", "bin"));

        return probe.Exists
            ? (probe.EnumerateFiles("BrowserAI.TestProbe.exe", SearchOption.AllDirectories).FirstOrDefault()?.FullName
                ?? throw new InvalidOperationException(
                    $"No BrowserAI.TestProbe.exe under '{probe.FullName}'. It is the small real PE this arm packs;"
                    + " build the solution and run again."))
            : throw new InvalidOperationException($"'{probe.FullName}' does not exist, so there is nothing small to pack.");
    }

    /// <summary>The delta packages in a feed directory.</summary>
    private static List<string> DeltaPackagesIn(string feed) =>
        [.. new DirectoryInfo(feed).EnumerateFiles("*-delta.nupkg").Select(file => file.Name)];

    /// <summary>The full packages in a feed directory.</summary>
    private static List<string> FullPackagesIn(string feed) =>
        [.. new DirectoryInfo(feed).EnumerateFiles("*-full.nupkg").Select(file => file.Name)];

    /// <summary>How many rows of a feed's manifest say <c>Delta</c>.</summary>
    private static async Task<int> DeltaRowsInAsync(string feed)
    {
        var manifest = Path.Combine(feed, "releases.win.json");

        if (!File.Exists(manifest))
        {
            throw new InvalidOperationException($"'{manifest}' was not written, so the pack did not produce a feed at all.");
        }

        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(manifest));

        return document.RootElement.GetProperty("Assets").EnumerateArray()
            .Count(asset => string.Equals(asset.GetProperty("Type").GetString(), "Delta", StringComparison.Ordinal));
    }

    /// <summary>
    /// Runs a release script and returns its exit code, its verdict, which is stdout alone, and
    /// everything it said.
    /// </summary>
    /// <remarks>
    /// The verdict has to be stdout alone. <c>pwsh</c> writes a warning of its own to stderr on a
    /// machine with a drive letter it cannot reach, so an exact comparison over both would test the
    /// machine and not the script.
    /// </remarks>
    private static async Task<(int Exit, string Verdict, string Everything)> RunAsync(string script, params string[] arguments)
    {
        var run = await ChildRunner.RunAsync(
            "pwsh",
            ["-NoProfile", "-NonInteractive", "-File", script, .. arguments],
            Environment.CurrentDirectory,
            TestDefaults.ProcessHang);

        return run.ExitCode is { } exitCode
            ? (exitCode, run.StandardOutput, run.StandardOutput + run.StandardError)
            : throw new TimeoutException($"'{script}' did not exit within {TestDefaults.ProcessHang} and was terminated. It said: {run.StandardOutput}{run.StandardError}");
    }
    /// <summary>
    /// The shipped icon has the shape Windows needs: 16, 32 and 48 as 32-bit DIBs and 256 as a PNG.
    /// </summary>
    /// <remarks>
    /// Whether it is the right picture is a person's to check before a release. The controls take the
    /// real bytes and break one property each.
    /// </remarks>
    [Test]
    public async Task TheShippedIconIsTheChosenOne()
    {
        var assets = Path.Combine(RepositoryLayout.Root.FullName, "assets");
        var ico = await File.ReadAllBytesAsync(Path.Combine(assets, "BrowserAI.ico"));

        await Assert.That(string.Join(Environment.NewLine, IconOffences(ico))).IsEmpty();

        // The three published rasters, each at the size its name claims. GitHub silently letterboxes a
        // social preview of any other size.
        await Assert.That(PngSize(await File.ReadAllBytesAsync(Path.Combine(assets, "icon-256.png")))).IsEqualTo((256, 256));
        await Assert.That(PngSize(await File.ReadAllBytesAsync(Path.Combine(assets, "icon-128.png")))).IsEqualTo((128, 128));
        await Assert.That(PngSize(await File.ReadAllBytesAsync(Path.Combine(assets, "social-preview.png")))).IsEqualTo((1280, 640));

        // The controls: each takes the real bytes and breaks exactly one property.
        await Assert.That(string.Join(" ", IconOffences(Doctored(ico, 4, 3)))).Contains("4 entries");
        await Assert.That(string.Join(" ", IconOffences(Doctored(ico, EntryOffset(ico, 3), 0x42)))).Contains("is not PNG-compressed");
        await Assert.That(string.Join(" ", IconOffences(Doctored(ico, 6 + 6, 8)))).Contains("bits per pixel");
        await Assert.That(string.Join(" ", IconOffences(Doctored(ico, EntryOffset(ico, 0) + 8, 16)))).Contains("doubled height");

        // And the same for the raster.
        var png = await File.ReadAllBytesAsync(Path.Combine(assets, "icon-256.png"));

        await Assert.That(PngSize(Doctored(png, 19, 0xFF))).IsNotEqualTo((256, 256));
    }

    /// <summary>The four bytes every PNG opens with.</summary>
    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47];

    /// <summary>A copy of some bytes with the one at <paramref name="at"/> replaced.</summary>
    private static byte[] Doctored(byte[] bytes, int at, byte value)
    {
        var copy = bytes.ToArray();
        copy[at] = value;
        return copy;
    }

    /// <summary>Where the payload of one 0-based directory entry begins.</summary>
    private static int EntryOffset(byte[] ico, int index) =>
        (int)BitConverter.ToUInt32(ico, 6 + (16 * index) + 12);

    /// <summary>Everything wrong with an icon file, one sentence per defect.</summary>
    /// <remarks>
    /// Read out of the bytes and not through <c>System.Drawing</c>, whose loader is content with any
    /// usable entry. A file without the 256 entry loads fine and is blurred on a 4K screen.
    /// </remarks>
    private static List<string> IconOffences(byte[] ico)
    {
        var offences = new List<string>();

        if (ico.Length < 6)
        {
            return ["the file is too short to carry an icon directory at all"];
        }

        if (BitConverter.ToUInt16(ico, 0) is not 0 || BitConverter.ToUInt16(ico, 2) is not 1)
        {
            offences.Add("the header is not 'reserved 0, type 1', so this is not an icon file");
        }

        var count = BitConverter.ToUInt16(ico, 4);

        // Taskbar and Add/Remove list ask for 16, 32 and 48, and Windows scales from 256 above that.
        int[] expected = [16, 32, 48, 256];

        if (count != expected.Length)
        {
            offences.Add($"the directory declares {count} entries and this icon must carry {expected.Length} entries: {string.Join(", ", expected)}");
            return offences;
        }

        for (var index = 0; index < count; index++)
        {
            var at = 6 + (16 * index);
            var size = expected[index];

            // 0 in the width and height bytes means 256: the field is one byte.
            var declared = ico[at] is 0 ? 256 : ico[at];
            var declaredHeight = ico[at + 1] is 0 ? 256 : ico[at + 1];

            if (declared != size || declaredHeight != size)
            {
                offences.Add($"entry {index} declares {declared}x{declaredHeight} where {size}x{size} is required");
                continue;
            }

            if (BitConverter.ToUInt16(ico, at + 4) is not 1 || BitConverter.ToUInt16(ico, at + 6) is not 32)
            {
                offences.Add($"entry {index} ({size}) declares {BitConverter.ToUInt16(ico, at + 6)} bits per pixel in {BitConverter.ToUInt16(ico, at + 4)} planes, and every entry here is 32-bit in one plane");
                continue;
            }

            var length = (int)BitConverter.ToUInt32(ico, at + 8);
            var offset = (int)BitConverter.ToUInt32(ico, at + 12);

            if (offset < 0 || length < 0 || offset + length > ico.Length)
            {
                offences.Add($"entry {index} ({size}) points at bytes {offset}..{offset + length} and the file is {ico.Length} bytes long");
                continue;
            }

            var payload = ico.AsSpan(offset, length);

            if (size is 256)
            {
                // PNG-compressed, because a 256 DIB is a quarter of a megabyte by itself.
                if (!payload.StartsWith(PngSignature))
                {
                    offences.Add($"entry {index} (256) is not PNG-compressed, and a 256 written as a DIB is a quarter of a megabyte of icon");
                    continue;
                }

                var (width, height) = PngSize(payload.ToArray());

                if ((width, height) is not (256, 256))
                {
                    offences.Add($"entry {index}'s PNG says it is {width}x{height} and the directory says 256x256");
                }

                continue;
            }

            if (BitConverter.ToUInt32(ico, offset) is not 40)
            {
                offences.Add($"entry {index} ({size}) does not open with a 40-byte BITMAPINFOHEADER");
                continue;
            }

            if (BitConverter.ToUInt16(ico, offset + 14) is not 32)
            {
                offences.Add($"entry {index} ({size}) declares a bit depth of {BitConverter.ToUInt16(ico, offset + 14)} in its own header, and the directory says 32");
                continue;
            }

            // The doubled height says that an AND mask follows the colour rows. With `size` here,
            // Windows reads the bottom half of the image as the mask.
            if (BitConverter.ToInt32(ico, offset + 8) != size * 2)
            {
                offences.Add($"entry {index} ({size}) declares a height of {BitConverter.ToInt32(ico, offset + 8)} where a mask entry declares the doubled height {size * 2}");
            }
        }

        return offences;
    }

    /// <summary>What a PNG's own <c>IHDR</c> says its dimensions are, or zeros when it is no PNG.</summary>
    private static (int Width, int Height) PngSize(byte[] png)
    {
        if (png.Length < 24 || !png.AsSpan(0, 4).SequenceEqual(PngSignature))
        {
            return (0, 0);
        }

        return (
            System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)),
            System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)));
    }

    /// <summary>
    /// A release publishes the installer, the full package and the feed, and the script declares that
    /// set in one place, because the upload itself is a command a person runs.
    /// </summary>
    /// <remarks>
    /// The installer is what a person runs, the full package is what an update fetches, and
    /// <c>releases.&lt;channel&gt;.json</c> is the one file a Velopack client reads.
    /// </remarks>
    [Test]
    public async Task TheUploadSetIsDeclaredOnceAndIsTheInstallerTheFullPackageAndTheFeed()
    {
        var declared = ReleaseLayout.UploadSet;

        const string Version = "9.9.9";
        var resolved = declared.Select(name => Resolve(name, Version)).Order(StringComparer.Ordinal).ToArray();

        // Nothing is left unexpanded: a template with an unknown variable would resolve to itself and
        // slip past every comparison below.
        await Assert.That(string.Join(", ", resolved.Where(name => name.Contains('$', StringComparison.Ordinal)))).IsEmpty();

        // The four files a pack makes and a release leaves out, checked first and by name, so that a
        // failure says which one came back.
        string[] notPublished =
        [
            $"{ReleaseLayout.DownloadId}{ReleaseLayout.DownloadSuffix}.zip",
            $"{ReleaseLayout.DownloadId}-{Version}-manifest.zip",
            "RELEASES",
            $"assets.{ReleaseLayout.Channel}.json",
        ];

        await Assert.That(string.Join(", ", notPublished.Intersect(resolved, StringComparer.Ordinal)))
            .IsEmpty()
            .Because("each of these left the upload set by a decision, and a release that published one again would be that decision reversed by accident");

        await Assert.That(resolved).IsEquivalentTo([
            $"{ReleaseLayout.DownloadId}{ReleaseLayout.DownloadSuffix}.exe",
            $"{ReleaseLayout.PackId}-{Version}-full.nupkg",
            $"releases.{ReleaseLayout.Channel}.json",
        ]);

        // And the templates as the script writes them, so that the declaration keeps following the
        // naming rules above it.
        await Assert.That(declared).IsEquivalentTo([
            "$downloadId$downloadSuffix.exe",
            "$packId-$PackVersion-full.nupkg",
            "releases.$Channel.json",
        ]);

        // And nothing of the second pack or the archive.
        await Assert.That(string.Join(", ", declared.Where(name =>
            name.Contains("test", StringComparison.OrdinalIgnoreCase)
            || name.Contains("archive", StringComparison.OrdinalIgnoreCase))))
            .IsEmpty();

        // The positive control, through the real reader: a changed declaration comes back changed, and
        // a script without one is refused. An empty set would pass every "is not published" check.
        var doctored = ReleaseLayout.ReadUploadSet(
            "$packId = 'x'\n$uploadSet = @(\n    \"$downloadId$downloadSuffix.exe\"\n    \"$downloadId$downloadSuffix.zip\"\n)\n");

        await Assert.That(doctored).IsEquivalentTo(["$downloadId$downloadSuffix.exe", "$downloadId$downloadSuffix.zip"]);

        await Assert.That(() => ReleaseLayout.ReadUploadSet("$packId = 'x'\n"))
            .Throws<InvalidOperationException>();

        // The script refuses a declared file that is not on disk. That is read from its text.
        var script = await File.ReadAllTextAsync(ReleaseScript);

        await Assert.That(script).Contains("The upload set names $name and $path does not exist");
        await Assert.That(script).Contains("Upload           = $uploadPaths");
    }

    /// <summary>
    /// The line that publishes a release can be run as it is printed, and asks what the checklist asks.
    /// </summary>
    /// <remarks>
    /// PowerShell runs the line, with a <c>gh</c> that only writes down what it is given. The paths have a space, a
    /// quote and a dollar sign.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task ThePublishCommandRunsAsItIsPrintedAndIsTheOneOfTheChecklist()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-publish-command");

        const string Version = "9.9.9";
        const string Folder = @"C:\a folder\that's $here";
        string[] files = [.. ReleaseLayout.UploadSet.Select(name => Path.Combine(Folder, Resolve(name, Version)))];
        var notes = Path.Combine(Folder, $"{ReleaseLayout.DownloadId}-{Version}-release-body.md");

        var (exit, line, said) = await RunAsync(PublishCommandScript, "-Version", Version, "-NotesFile", notes, "-Files", string.Join(",", files));

        await Assert.That(exit).IsEqualTo(0).Because(said);
        await Assert.That(line.Trim()).DoesNotContain("\n");

        var recorder = Path.Combine(scratch.Path, "recorder.ps1");
        await File.WriteAllTextAsync(recorder, $"function gh {{ $args | ForEach-Object {{ \"[$_]\" }} }}\n{line.Trim()}\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var (ran, given, everything) = await RunAsync(recorder);

        await Assert.That(ran).IsEqualTo(0).Because(everything);
        await Assert.That(given.ReplaceLineEndings("\n").Trim())
            .IsEqualTo(string.Join("\n", new[] { "release", "create", $"v{Version}", "--verify-tag", "--title", Version, "--notes-file", notes }.Concat(files).Select(part => $"[{part}]")));

        // The checklist's own line asks for the same, and names the files from the root of the repository.
        var page = await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "internals", "releasing.md"));

        await Assert.That(page).Contains("gh release create v2.2.0 --verify-tag --title 2.2.0 `");

        // A pre-release is never published, so there is no line for it.
        var (refused, nothing, _) = await RunAsync(PublishCommandScript, "-Version", "9.9.9-alpha.1", "-NotesFile", notes, "-Files", files[0]);

        await Assert.That(refused).IsNotEqualTo(0);
        await Assert.That(nothing).DoesNotContain("gh release create");

        // And the release script prints this line and no other.
        var script = await File.ReadAllTextAsync(ReleaseScript);

        await Assert.That(script).Contains("Get-PublishCommand.ps1') -Version $PackVersion -NotesFile $bodyFile -Files $uploadPaths");
        await Assert.That(script).DoesNotContain("gh release create <");
    }

    /// <summary>The lock file of every project in the solution goes into the record of a release.</summary>
    [Test]
    public async Task EveryProjectsLockFileIsInTheRecordOfARelease()
    {
        var solution = XDocument.Parse(await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "BrowserAI.slnx")));
        var locks = solution.Descendants("Project")
            .Select(project => Path.GetDirectoryName(((string)project.Attribute("Path")!).Replace('\\', '/'))!.Replace('\\', '/') + "/packages.lock.json")
            .Where(file => File.Exists(Path.Combine(RepositoryLayout.Root.FullName, file)))
            .ToList();

        await Assert.That(locks.Count).IsGreaterThan(2);

        var script = await File.ReadAllTextAsync(ManifestScript);

        await Assert.That(string.Join(", ", locks.Where(file => !script.Contains($"= '{file}'", StringComparison.Ordinal)))).IsEmpty();
    }

    /// <summary>
    /// The packer's own asset list is rewritten to the declared upload set.
    /// </summary>
    /// <remarks>
    /// <c>vpk pack</c> writes everything it made into <c>assets.&lt;channel&gt;.json</c>, and
    /// <c>vpk upload github</c> of 1.2.158 uploads every file listed there, so without the rewrite it
    /// would publish the portable archive too. On the default Windows channel it also uploads a
    /// <c>RELEASES</c> file by itself, which this cannot stop. Releases are published with
    /// <c>gh release create</c> from the declared set.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task ThePackersOwnAssetListIsRewrittenToTheDeclaredUploadSet()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-upload-assets");

        const string Version = "9.9.9";
        var installer = $"{ReleaseLayout.DownloadId}{ReleaseLayout.DownloadSuffix}.exe";
        var portable = $"{ReleaseLayout.DownloadId}{ReleaseLayout.DownloadSuffix}.zip";
        var package = $"{ReleaseLayout.PackId}-{Version}-full.nupkg";
        var feed = $"releases.{ReleaseLayout.Channel}.json";
        var declared = ReleaseLayout.UploadSet.Select(name => Resolve(name, Version)).ToArray();

        // The shape vpk really writes: three entries, the portable archive in the middle.
        var asPacked = $$"""
            [{"RelativeFileName":"{{installer}}","Type":"Installer"},{"RelativeFileName":"{{portable}}","Type":"Portable"},{"RelativeFileName":"{{package}}","Type":"Full"}]
            """;

        var path = Path.Combine(scratch.Path, feed.Replace("releases.", "assets.", StringComparison.Ordinal));
        await File.WriteAllTextAsync(path, asPacked);

        var (exit, _, output) = await RunAsync(UploadAssetsScript, "-Path", path, "-Keep", string.Join(",", declared));

        await Assert.That(exit).IsEqualTo(0);

        var written = Names(await File.ReadAllTextAsync(path));

        // The portable archive first and by name, so that a failure says which file was kept.
        await Assert.That(written)
            .DoesNotContain(portable)
            .Because("vpk upload publishes every file this list names, and the portable archive is not published");

        await Assert.That(written).IsEquivalentTo([installer, package]);

        // It says what it did, or nobody can tell a rewrite from a step that did not run.
        await Assert.That(output).Contains(portable);

        // And a second run changes nothing.
        var (againExit, _, _) = await RunAsync(UploadAssetsScript, "-Path", path, "-Keep", string.Join(",", declared));

        await Assert.That(againExit).IsEqualTo(0);
        await Assert.That(Names(await File.ReadAllTextAsync(path))).IsEquivalentTo([installer, package]);

        // Written with no byte order mark and with LF.
        var bytes = await File.ReadAllBytesAsync(path);

        await Assert.That(bytes.Length > 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF).IsFalse();
        await Assert.That(Encoding.UTF8.GetString(bytes)).DoesNotContain("\r\n");

        // The control in the other direction: keeping the portable archive leaves it.
        var control = Path.Combine(scratch.Path, "assets.control.json");
        await File.WriteAllTextAsync(control, asPacked);

        var (controlExit, _, _) = await RunAsync(
            UploadAssetsScript, "-Path", control, "-Keep", string.Join(",", [installer, portable, package]));

        await Assert.That(controlExit).IsEqualTo(0);
        await Assert.That(Names(await File.ReadAllTextAsync(control))).IsEquivalentTo([installer, portable, package]);

        // Two refusals. A list with no Full entry gives a feed with no rows, because vpk builds
        // releases.<channel>.json from those entries.
        var noPackage = Path.Combine(scratch.Path, "assets.nopackage.json");
        await File.WriteAllTextAsync(noPackage, asPacked);

        var (noPackageExit, _, noPackageSays) = await RunAsync(
            UploadAssetsScript, "-Path", noPackage, "-Keep", installer);

        await Assert.That(noPackageExit).IsNotEqualTo(0);
        await Assert.That(noPackageSays).Contains("Full");

        // And a list that is not there at all is a refusal and not a step with nothing to do.
        var (absentExit, _, absentSays) = await RunAsync(
            UploadAssetsScript, "-Path", Path.Combine(scratch.Path, "never.json"), "-Keep", installer);

        await Assert.That(absentExit).IsNotEqualTo(0);
        await Assert.That(absentSays).Contains("no asset list");

        // And the release script really calls it.
        var script = await File.ReadAllTextAsync(ReleaseScript);

        await Assert.That(script).Contains("Set-UploadAssets.ps1");
        await Assert.That(script).Contains("-Keep $uploadSet");
    }

    /// <summary>The file names one <c>assets.&lt;channel&gt;.json</c> holds, in the order written.</summary>
    private static List<string> Names(string json) =>
    [
        .. JsonElement.Parse(json).EnumerateArray()
            .Select(entry => entry.GetProperty("RelativeFileName").GetString()!),
    ];

    /// <summary>
    /// Every top-level file in the release directory is either published or deliberately not, so a new
    /// output of a pack fails here until somebody decides about it.
    /// </summary>
    /// <remarks>
    /// It needs a machine with a shipping pack. A test pack alone leaves the top of the directory
    /// empty, so its capability is not enough here.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task NothingElseInTheReleaseDirectoryIsPublished()
    {
        _ = await SuiteEnvironment.RequireShippingReleaseAsync();

        var directory = new DirectoryInfo(ReleaseLayout.Directory);
        var present = directory.EnumerateFiles("*", SearchOption.TopDirectoryOnly).Select(file => file.Name).ToArray();

        await Assert.That(present.Length).IsGreaterThan(2);

        await Assert.That(string.Join(Environment.NewLine, Unclassified(present)))
            .IsEmpty()
            .Because("a file in the release directory that is neither in the upload set nor in the list of things deliberately kept out of it is one nobody has decided about");

        // The positive control: a stranger is named, and files that are deliberately kept out are not.
        await Assert.That(Unclassified(["a-signature-nobody-decided-about.sig"]).Count).IsEqualTo(1);
        await Assert.That(Unclassified(["a-signature-nobody-decided-about.sig"])[0]).Contains(".sig");
        await Assert.That(Unclassified(["RELEASES", $"assets.{ReleaseLayout.Channel}.json"])).IsEmpty();
    }

    /// <summary>Expands one declared upload-set name into the file it names at one version.</summary>
    private static string Resolve(string name, string version) => name
        .Replace("$downloadId", ReleaseLayout.DownloadId, StringComparison.Ordinal)
        .Replace("$downloadSuffix", ReleaseLayout.DownloadSuffix, StringComparison.Ordinal)
        .Replace("$packId", ReleaseLayout.PackId, StringComparison.Ordinal)
        .Replace("$PackVersion", version, StringComparison.Ordinal)
        .Replace("$Channel", ReleaseLayout.Channel, StringComparison.Ordinal);

    /// <summary>
    /// The names that are neither published nor recorded as deliberately kept out, one line each. It
    /// takes names and not a directory, so that a control needs no file in <c>Releases/</c>.
    /// </summary>
    private static List<string> Unclassified(IEnumerable<string> names)
    {
        var published = ReleaseLayout.UploadSet.Select(name => Resolve(name, "*")).ToArray();

        return
        [
            .. names
                .Where(name => !Matches(name, published) && !Matches(name, KeptOutOfTheRelease))
                .Select(name => $"{name}: in {ReleaseLayout.Directory} and classified neither way"),
        ];
    }

    /// <summary>
    /// What a pack leaves in the release directory that is not published.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>the portable archive;</item>
    /// <item>the resolved-set manifest, which is kept in the repository;</item>
    /// <item><c>RELEASES</c>, for a move from Squirrel, which nothing here needs;</item>
    /// <item><c>assets.&lt;channel&gt;.json</c>, which <c>vpk upload</c> reads from this directory and nobody fetches;</item>
    /// <item>a delta package, because releases carry full packages only.</item>
    /// </list>
    /// </remarks>
    private static string[] KeptOutOfTheRelease { get; } =
    [
        $"{ReleaseLayout.DownloadId}{ReleaseLayout.DownloadSuffix}.zip",
        $"{ReleaseLayout.DownloadId}-*-manifest.zip",
        "RELEASES",
        $"assets.{ReleaseLayout.Channel}.json",
        $"{ReleaseLayout.PackId}-*-delta.nupkg",
    ];

    /// <summary>Whether a name matches one of a set of patterns whose only wildcard is <c>*</c>.</summary>
    private static bool Matches(string name, IEnumerable<string> patterns) =>
        patterns.Any(pattern => FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: true));
}
