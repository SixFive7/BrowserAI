// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;
using BrowserAI.Sessions;

namespace BrowserAI.Runtime;

/// <content>The reinstall of a family and of the shared components: delete, then install again.</content>
internal sealed partial class BrowserProvisioner
{
    /// <summary>Deletes a family's browser and installs it again.</summary>
    /// <remarks>
    /// <para>
    /// There is a time without a browser, because Windows does not rename a folder with open programs in it,
    /// so the new one cannot be put in place in one step. The caller makes sure that no browser runs from
    /// the folder.
    /// </para>
    /// <para>
    /// This method makes sure that no install writes into it, by holding the mutex across the delete.
    /// Otherwise a running installer would mark a folder complete from which files were just deleted: every
    /// check would then call it installed, and every launch would fail. The mutex is released before
    /// <see cref="WaitAsync"/>, or the install that this starts would wait for it.
    /// </para>
    /// </remarks>
    /// <param name="browser">The family, as upstream names it.</param>
    /// <param name="begins">Called when no install is in the way and the delete begins.</param>
    /// <param name="cancellationToken">
    /// The caller's token. Cancelled before the delete begins, it leaves the browser as it is; after that it
    /// ends the wait and not the install that replaces the browser.
    /// </param>
    /// <returns>What was removed, what would not go, and where the new browser stands.</returns>
    public async Task<ReinstallOutcome> ReinstallAsync(string browser, Action? begins = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(browser);

        var revision = (await ManifestAsync().ConfigureAwait(false)).For(browser);
        var directory = Path.Combine(BrowsersDirectory, revision.DirectoryName);

        var (removed, untouched, removedBytes, failures) = await RemoveForReinstallAsync(browser, directory, begins, cancellationToken).ConfigureAwait(false);

        if (!removed)
        {
            // An install is running, so nothing was deleted, and the answer has to say so.
            ProvisioningLog.ReinstallDeferred(_logger, browser, directory);

            return new ReinstallOutcome(
                browser,
                directory,
                Deleted: false,
                RemovedBytes: 0,
                Failures: [],
                new ProvisioningStatus(
                    browser,
                    ProvisioningState.Failed,
                    directory,
                    $"{browser} is being provisioned into '{directory}' right now, so nothing was deleted and nothing was downloaded. "
                    + "Deleting a tree an installer is extracting into produces a directory that is neither the old install nor the new one, and upstream then marks it complete."));
        }

        if (failures.Count is not 0)
        {
            // Installing over what is left would mark a mix of the old and the new browser complete.
            return new ReinstallOutcome(
                browser,
                directory,
                Deleted: true,
                removedBytes,
                failures,
                new ProvisioningStatus(
                    browser,
                    ProvisioningState.Failed,
                    directory,
                    $"'{directory}' was not fully removed, so nothing was re-downloaded on top of it."))
            {
                Untouched = untouched,
            };
        }

        var status = await WaitAsync(browser, cancellationToken).ConfigureAwait(false);

        if (status.State is ProvisioningState.Failed)
        {
            // The answer to this call tells the failure. So it is not kept for the next call to hear, and does
            // not hold the next download back.
            _ = _attempts.TryRemove(browser, out _);
        }

        return new ReinstallOutcome(browser, directory, Deleted: true, removedBytes, failures, status);
    }

    /// <summary>
    /// Why no install could follow when these folders were deleted, or <see langword="null"/> when one could. Asked before a
    /// reinstall deletes anything, and it asks all that an install is refused for.
    /// </summary>
    /// <param name="target">What is installed again: a family, or <see cref="ProvisionedBrowsers.Shared"/>.</param>
    /// <param name="directories">The folders that the reinstall deletes.</param>
    public async Task<string?> WhyNoInstallCouldFollowAsync(string target, IReadOnlyList<string> directories)
    {
        var downloads = DownloadDirectoryOf(BrowsersDirectory, ProvisionedBrowsers.IsShared(target) ? ProvisionedBrowsers.SharedInstallTarget : target);

        if (await FileSystemThread.RunAsync(_payload.WhyUnusableHere).ConfigureAwait(false) is { } unusable)
        {
            return unusable;
        }

        try
        {
            await FileSystemThread.RunAsync(() => TryToWriteInHere(downloads, BrowsersDirectory)).ConfigureAwait(false);
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            return $"a browser is downloaded into '{downloads}' and unpacked into '{BrowsersDirectory}', and Windows does not let BrowserAI make a file or a folder there. {refused.Message}";
        }

        return await JobLauncher.WhyNotAProgramAsync(_payload.NodeExecutable).ConfigureAwait(false)
            ?? await ASessionInTheWayAsync(await ManifestAsync().ConfigureAwait(false), directories).ConfigureAwait(false);
    }

    /// <summary>
    /// Makes a folder, and a file in it, a folder beside it and one in the browsers folder, which go at once. The start of
    /// an installer deletes the first and makes it again, and Playwright makes the one of the browser. Whether that may be
    /// is the right of the folder above.
    /// </summary>
    /// <remarks>
    /// What is in the folder stays, because another process may be downloading into it. The file is empty: a full disk is
    /// no reason to refuse, because the delete makes room.
    /// </remarks>
    private static void TryToWriteInHere(string directory, string browsers)
    {
        _ = FileSystemThread.Here.CreateDirectory(directory);

        File.OpenHandle(Path.Combine(directory, $"{Guid.NewGuid():N}.tmp"), FileMode.CreateNew, FileAccess.Write, FileShare.None, FileOptions.Asynchronous | FileOptions.DeleteOnClose).Dispose();

        foreach (var tried in (string[])[$"{directory}-{Guid.NewGuid():N}.tmp", Path.Combine(browsers, $"{Guid.NewGuid():N}.tmp")])
        {
            _ = FileSystemThread.Here.CreateDirectory(tried);
            TreeDelete.RemoveHere(tried, []);
        }
    }

    /// <summary>Where each shared component is, or would be, in the order of <see cref="ProvisionedBrowsers.SharedComponents"/>.</summary>
    public async Task<IReadOnlyList<string>> SharedComponentDirectoriesAsync()
    {
        var manifest = await ManifestAsync().ConfigureAwait(false);

        return [.. ProvisionedBrowsers.SharedComponents.Select(component => Path.Combine(BrowsersDirectory, manifest.For(component).DirectoryName))];
    }

    /// <summary>Deletes every shared component and downloads them again.</summary>
    /// <remarks>
    /// <para>
    /// It holds three mutexes, both families' and one of its own, from the delete to the end of the install,
    /// because an install of either family writes into the same folders. It waits for none of them, so it
    /// cannot deadlock with a process that takes them in another order: it lets go of what it has and says
    /// that an install is running.
    /// </para>
    /// <para>
    /// Upstream's own lock on the browsers root does not make this unnecessary. It keeps two installs apart,
    /// and knows nothing of the delete that comes first here.
    /// </para>
    /// </remarks>
    /// <param name="begins">Called when no install is in the way and the delete begins.</param>
    /// <param name="cancellationToken">
    /// The caller's token. It is listened to until the delete begins and not after it: the caller holds the
    /// claim that keeps sessions away until this returns, and a session needs these components.
    /// </param>
    /// <returns>What was removed, what would not go, and where the components stand.</returns>
    public async Task<ReinstallOutcome> ReinstallSharedAsync(Action? begins = null, CancellationToken cancellationToken = default)
    {
        var directories = await SharedComponentDirectoriesAsync().ConfigureAwait(false);

        return await ReinstallSharedHeldAsync(directories, begins, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The deleting half of <see cref="ReinstallAsync"/>, with the machine-wide mutex held.</summary>
    /// <remarks>
    /// It does not wait for the mutex: while an install runs it deletes nothing and says so, and the tool
    /// asks again. A mutex whose holder died counts as taken, or one crashed installer would stop every
    /// reinstall until the machine restarts.
    /// </remarks>
    /// <param name="browser">The family.</param>
    /// <param name="directory">Its revision directory.</param>
    /// <param name="begins">Called when the delete begins.</param>
    /// <param name="cancellationToken">Listened to until the delete begins.</param>
    /// <returns>
    /// Whether an install was out of the way, whether the browser is still as it was, what was there, and
    /// what would not go.
    /// </returns>
    private async Task<(bool Removed, bool Untouched, long RemovedBytes, List<string> Failures)> RemoveForReinstallAsync(string browser, string directory, Action? begins, CancellationToken cancellationToken)
    {
        using var mutex = MachineMutex.Create(MutexNameFor(BrowsersDirectory, browser));

        var held = await mutex.HoldAsync(LockScopes.NeverWaits).ConfigureAwait(false);

        try
        {
            if (!held.Held)
            {
                return (false, true, 0, []);
            }

            var removedBytes = await FileSystemThread.RunAsync(() => WeighRemoved(directory)).ConfigureAwait(false);
            var failures = new List<string>();

            // After the weighing, which can take long: this is the last moment at which nothing has gone.
            cancellationToken.ThrowIfCancellationRequested();
            begins?.Invoke();

            ProvisioningLog.Reinstalling(_logger, browser, directory);

            var untouched = !await FileSystemThread.RunAsync(() => TreeDelete.RemoveMarkedHere(directory, BrowsersManifest.InstallationCompleteMarker, failures)).ConfigureAwait(false);

            // Or the finished attempt would make EnsureAsync believe that the browser is still there.
            _ = _attempts.TryRemove(browser, out _);

            return (true, untouched, removedBytes, failures);
        }
        finally
        {
            await held.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>The whole of <see cref="ReinstallSharedAsync"/>, which takes the three mutexes and holds them.</summary>
    private async Task<ReinstallOutcome> ReinstallSharedHeldAsync(IReadOnlyList<string> directories, Action? begins, CancellationToken cancellationToken)
    {
        // Two lists, because the one that was opened and not taken has to be disposed and must not be
        // released.
        var created = new List<MachineMutex>();
        var acquired = new List<MutexHold>();

        try
        {
            foreach (var name in ProvisionedBrowsers.Families.Append(ProvisionedBrowsers.Shared))
            {
                var mutex = MachineMutex.Create(MutexNameFor(BrowsersDirectory, name));
                created.Add(mutex);

                // A mutex whose holder died counts as taken, as for a family.
                var held = await mutex.HoldAsync(LockScopes.NeverWaits).ConfigureAwait(false);

                if (!held.Held)
                {
                    var kept = string.Join(", ", directories);

                    ProvisioningLog.ReinstallDeferred(_logger, name, kept);

                    return Unchanged(
                        directories,
                        $"{name} is being provisioned right now, and a {name} install also writes the shared components -- so nothing was deleted and nothing was downloaded. "
                        + "Deleting a tree an installer is extracting into produces a directory that is neither the old install nor the new one, and upstream then marks it complete.");
                }

                acquired.Add(held);
            }

            return await RebuildSharedAsync(directories, begins, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            for (var index = acquired.Count - 1; index >= 0; index--)
            {
                await acquired[index].DisposeAsync().ConfigureAwait(false);
            }

            for (var index = created.Count - 1; index >= 0; index--)
            {
                created[index].Dispose();
            }
        }
    }

    /// <summary>The delete and the install of the shared components, with every mutex held.</summary>
    /// <remarks>One run of the installer brings every component that is missing, and each is then checked by its own marker.</remarks>
    private async Task<ReinstallOutcome> RebuildSharedAsync(IReadOnlyList<string> directories, Action? begins, CancellationToken cancellationToken)
    {
        var sizes = await FileSystemThread.RunAsync(() => directories.Select(WeighRemoved).ToList()).ConfigureAwait(false);
        var removedBytes = sizes.Contains(-1) ? -1 : sizes.Sum();
        var failures = new List<string>();
        var touched = false;

        // After the weighing, as for a family.
        cancellationToken.ThrowIfCancellationRequested();
        begins?.Invoke();

        foreach (var directory in directories)
        {
            ProvisioningLog.Reinstalling(_logger, ProvisionedBrowsers.Shared, directory);

            touched |= await FileSystemThread.RunAsync(() => TreeDelete.RemoveMarkedHere(directory, BrowsersManifest.InstallationCompleteMarker, failures)).ConfigureAwait(false);

            // Nothing is downloaded after a failure, so what comes after this one has to stay usable.
            if (failures.Count is not 0)
            {
                break;
            }
        }

        if (failures.Count is not 0)
        {
            return new ReinstallOutcome(
                ProvisionedBrowsers.Shared,
                directories[0],
                Deleted: true,
                removedBytes,
                failures,
                new ProvisioningStatus(
                    ProvisionedBrowsers.Shared,
                    ProvisioningState.Failed,
                    directories[0],
                    "The shared components were not fully removed, so nothing was re-downloaded on top of them."))
            {
                Directories = directories,
                Untouched = !touched,
            };
        }

        var manifest = await ManifestAsync().ConfigureAwait(false);
        var revision = manifest.For(ProvisionedBrowsers.SharedInstallTarget);
        var target = Path.Combine(BrowsersDirectory, revision.DirectoryName);
        ProvisioningResult result;

        try
        {
            result = await RunInstallerAsync(ProvisionedBrowsers.SharedInstallTarget, manifest, target, new AttemptPhase()).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The components are gone by now, so whatever went wrong, the caller has to hear which ones.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            ProvisioningLog.Failed(_logger, ProvisionedBrowsers.Shared, failure);
            result = new ProvisioningResult(false, $"Installing the shared components failed: {failure.Message}");
        }

        // Every component's own marker, and not the exit code alone: an install that left one out would
        // otherwise be told as a success.
        var incomplete = directories.Where(directory => !IsComplete(directory)).ToList();

        var status = result.Succeeded && incomplete.Count is 0
            ? new ProvisioningStatus(
                ProvisionedBrowsers.Shared,
                ProvisioningState.Installed,
                target,
                $"The shared components ({string.Join(", ", ProvisionedBrowsers.SharedComponents)}) were downloaded again into '{BrowsersDirectory}'. {result.Detail}")
            : new ProvisioningStatus(
                ProvisionedBrowsers.Shared,
                ProvisioningState.Failed,
                target,
                incomplete.Count is 0
                    ? result.Detail
                    : $"{result.Detail} These are still incomplete and carry no '{BrowsersManifest.InstallationCompleteMarker}': {string.Join(", ", incomplete)}.");

        return new ReinstallOutcome(ProvisionedBrowsers.Shared, target, Deleted: true, removedBytes, failures, status)
        {
            Directories = directories,
        };
    }

    /// <summary>An outcome of the shared components that changed nothing, with the reason.</summary>
    private static ReinstallOutcome Unchanged(IReadOnlyList<string> directories, string detail) =>
        new(
            ProvisionedBrowsers.Shared,
            directories[0],
            Deleted: false,
            RemovedBytes: 0,
            Failures: [],
            new ProvisioningStatus(ProvisionedBrowsers.Shared, ProvisioningState.Failed, directories[0], detail))
        {
            Directories = directories,
        };
}
