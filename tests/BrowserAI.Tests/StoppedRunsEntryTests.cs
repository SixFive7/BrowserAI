// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Tests.Harness;
using Microsoft.Win32;

namespace BrowserAI.Tests;

/// <summary>The entry under Installed apps that a stopped run of this suite leaves.</summary>
internal sealed class StoppedRunsEntryTests
{
    /// <remarks>
    /// On a scratch registry key: planting the real entry would leave it behind when a run is stopped here.
    /// </remarks>
    [Test]
    public async Task OnlyAnEntryWhoseInstallLayUnderTheScratchRootAndIsGoneIsRemoved()
    {
        using var scratch = await ScratchDirectory.CreateAsync("stopped-runs-entry");
        using var elsewhere = await ScratchDirectory.CreateAsync("stopped-runs-entry-elsewhere");

        var beside = $"{scratch.Path}-beside";

        // What stays: an install that is still there, which may be under way; a folder that is gone
        // and was not the suite's, or only begins with the root's name; and no location at all.
        await Assert.That(await IsRemovedAsync(Path.Combine(scratch.Path, "went-away"), scratch.Path)).IsTrue();
        await Assert.That(await IsRemovedAsync(scratch.Path, scratch.Path)).IsFalse();
        await Assert.That(await IsRemovedAsync(Path.Combine(elsewhere.Path, "went-away"), scratch.Path)).IsFalse();
        await Assert.That(await IsRemovedAsync(Path.Combine(beside, "went-away"), scratch.Path)).IsFalse();
        await Assert.That(await IsRemovedAsync(string.Empty, scratch.Path)).IsFalse();
        await Assert.That(await IsRemovedAsync(null, scratch.Path)).IsFalse();

        // Another run holds the installer lock, and the entry can be its own.
        await Assert.That(await IsRemovedAsync(Path.Combine(scratch.Path, "went-away"), scratch.Path, holdsTheLock: false)).IsFalse();

        // No entry at all is a clean machine.
        await Assert.That(ReleaseLayout.RemoveAStoppedRunsEntry($@"Software\BrowserAI.Tests\Uninstall-{Guid.NewGuid():N}", scratch.Path, holdsTheLock: true)).IsFalse();
    }

    /// <summary>
    /// An entry of an install that is there is the suite's own only when it lies under the scratch root, and not
    /// when its folder's name only begins like that root's.
    /// </summary>
    [Test]
    public async Task AnInstallBesideTheScratchRootIsAPersonsOwn()
    {
        using var scratch = await ScratchDirectory.CreateAsync("judged-entry");

        var root = Directory.CreateDirectory(Path.Combine(scratch.Path, "root")).FullName;
        var under = Directory.CreateDirectory(Path.Combine(root, "install")).FullName;
        var beside = Directory.CreateDirectory(Path.Combine(scratch.Path, "root-kept", "install")).FullName;

        await Assert.That(ReleaseLayout.Judge(under, root)).IsEqualTo(ReleaseLayout.UninstallKeyState.Dangling);
        await Assert.That(ReleaseLayout.Judge(beside, root)).IsEqualTo(ReleaseLayout.UninstallKeyState.Real);
    }

    /// <summary>
    /// The entry of an install that this run has under way is no leftover, whatever its values are so far. It is
    /// one as soon as the install is over, and so is the entry of any other install.
    /// </summary>
    /// <remarks>
    /// An installer test may be under way beside this one, so the judgement is held on sets made here, and this
    /// run's own set is only asked for a root of this test's.
    /// </remarks>
    [Test]
    public async Task TheEntryOfAnInstallUnderWayIsNoLeftover()
    {
        using var scratch = await ScratchDirectory.CreateAsync("install-under-way");

        var mine = Path.Combine(scratch.Path, "mine");
        var others = Path.Combine(scratch.Path, "others");

        await Assert.That(ReleaseLayout.Leftover(mine, [mine])).IsNull();
        await Assert.That(ReleaseLayout.Leftover(mine.ToUpperInvariant() + Path.DirectorySeparatorChar, [mine])).IsNull();
        await Assert.That(ReleaseLayout.Leftover(null, [mine])).IsNull();
        await Assert.That(ReleaseLayout.Leftover(others, [mine])).IsEqualTo(others);
        await Assert.That(ReleaseLayout.Leftover(mine, [])).IsEqualTo(mine);
        await Assert.That(ReleaseLayout.Leftover(null, [])).IsEqualTo(string.Empty);

        // A root is under way for as long as its test says so, and once at a time.
        await Assert.That(ReleaseLayout.RootsUnderWay.Contains(mine)).IsFalse();

        using (ReleaseLayout.InstallingInto(mine))
        {
            await Assert.That(ReleaseLayout.RootsUnderWay.Contains(mine)).IsTrue();

            _ = Assert.Throws<InvalidOperationException>(() => ReleaseLayout.InstallingInto(mine).Dispose());
        }

        await Assert.That(ReleaseLayout.RootsUnderWay.Contains(mine)).IsFalse();
    }

    /// <summary>Writes an entry with one location, runs the removal over it, and says whether it went.</summary>
    private static async Task<bool> IsRemovedAsync(string? installLocation, string scratchRoot, bool holdsTheLock = true)
    {
        var path = $@"Software\BrowserAI.Tests\Uninstall-{Guid.NewGuid():N}";

        try
        {
            using (var entry = Registry.CurrentUser.CreateSubKey(path, writable: true))
            {
                entry.SetValue("DisplayName", ReleaseLayout.TestPackTitle);

                if (installLocation is not null)
                {
                    entry.SetValue("InstallLocation", installLocation);
                }
            }

            var said = ReleaseLayout.RemoveAStoppedRunsEntry(path, scratchRoot, holdsTheLock);

            using var after = Registry.CurrentUser.OpenSubKey(path);

            await Assert.That(said).IsEqualTo(after is null).Because($"the removal said {said} about '{installLocation ?? "<none>"}'");

            return after is null;
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
        }
    }
}
