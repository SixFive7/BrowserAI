// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Tests.Harness;
using Microsoft.Win32;

namespace BrowserAI.Tests;

/// <summary>The entry under Installed apps that a stopped run of this suite leaves.</summary>
internal sealed class StoppedRunsEntryTests
{
    /// <summary>
    /// An entry whose install lay under the suite's scratch root and is gone is removed, and
    /// every other entry stays.
    /// </summary>
    /// <remarks>
    /// <b>On a key of this arm's own and never the real one</b>, the way
    /// <see cref="ReleaseLayout.Judge"/> is held: planting the real entry would make a run that
    /// is stopped here leave the very thing the arm is about.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task OnlyAnEntryWhoseInstallLayUnderTheScratchRootAndIsGoneIsRemoved()
    {
        using var scratch = await ScratchDirectory.CreateAsync("stopped-runs-entry");
        using var elsewhere = await ScratchDirectory.CreateAsync("stopped-runs-entry-elsewhere");

        var beside = $"{scratch.Path}-beside";

        // What stays: an install that is there, which may be under way; a folder that is gone and
        // was not the suite's, or only begins with the root's name; and no location at all.
        await Assert.That(await IsRemovedAsync(Path.Combine(scratch.Path, "went-away"), scratch.Path)).IsTrue();
        await Assert.That(await IsRemovedAsync(scratch.Path, scratch.Path)).IsFalse();
        await Assert.That(await IsRemovedAsync(Path.Combine(elsewhere.Path, "went-away"), scratch.Path)).IsFalse();
        await Assert.That(await IsRemovedAsync(Path.Combine(beside, "went-away"), scratch.Path)).IsFalse();
        await Assert.That(await IsRemovedAsync(string.Empty, scratch.Path)).IsFalse();
        await Assert.That(await IsRemovedAsync(null, scratch.Path)).IsFalse();

        // No entry at all is a clean machine, and nothing is made of it.
        await Assert.That(ReleaseLayout.RemoveAStoppedRunsEntry($@"Software\BrowserAI.Tests\Uninstall-{Guid.NewGuid():N}", scratch.Path)).IsFalse();
    }

    /// <summary>Writes an entry with one location, runs the removal over it, and says whether it went.</summary>
    /// <param name="installLocation">The entry's <c>InstallLocation</c>, or <see langword="null"/> for an entry without one.</param>
    /// <param name="scratchRoot">The root the removal is handed.</param>
    /// <returns>Whether the entry is gone, which the removal's own answer has to say too.</returns>
    private static async Task<bool> IsRemovedAsync(string? installLocation, string scratchRoot)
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

            var said = ReleaseLayout.RemoveAStoppedRunsEntry(path, scratchRoot);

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
