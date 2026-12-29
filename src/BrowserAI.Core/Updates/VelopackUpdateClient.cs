// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;
using BrowserAI.Runtime;
using Velopack;
using Velopack.Locators;

namespace BrowserAI.Updates;

/// <summary>
/// The real <see cref="IBackgroundUpdateClient"/>, and the only type that makes an <see cref="UpdateManager"/>.
/// Making one is cheap and sends no request.
/// </summary>
/// <remarks>
/// <para>
/// The channel reaches Velopack through <see cref="UpdateOptions.ExplicitChannel"/> alone.
/// <see cref="UpdateFeed"/> has already refused a base URL that carries one.
/// </para>
/// <para>
/// BrowserAI only goes forward, so <see cref="UpdateOptions.AllowVersionDowngrade"/> is off, and it
/// is written out although that is Velopack's default. A bad release is followed by a repaired one
/// with a higher version. <c>build/release/Test-ReleaseVersion.ps1</c> holds the same rule for a release.
/// </para>
/// </remarks>
internal sealed class VelopackUpdateClient : IBackgroundUpdateClient
{
    private readonly UpdateManager _manager;
    private readonly UpdateFeed _feed;
    private readonly IVelopackLocator? _locator;

    /// <summary>Builds a client against a feed.</summary>
    /// <param name="feed">The feed, already validated.</param>
    /// <param name="locator">Where this install is, or <see langword="null"/> for Velopack's own reading of it: for tests.</param>
    public VelopackUpdateClient(UpdateFeed feed, IVelopackLocator? locator = null)
    {
        ArgumentNullException.ThrowIfNull(feed);

        _feed = feed;
        _locator = locator;
        _manager = new UpdateManager(
            feed.BaseUrl,
            new UpdateOptions
            {
                ExplicitChannel = feed.Channel,
                AllowVersionDowngrade = false,
            },
            locator);
    }

    /// <inheritdoc />
    public string ManifestUrl => _feed.ManifestUrl;

    /// <inheritdoc />
    public async Task<UpdateCandidate?> CheckAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // CheckForUpdatesAsync takes no token. The caller bounds it by no longer waiting for it.
        var info = await _manager.CheckForUpdatesAsync().ConfigureAwait(false);

        return info is null
            ? null
            : new UpdateCandidate
            {
                Version = info.TargetFullRelease.Version.ToFullString(),
                DeltaCount = info.DeltasToTarget.Length,
                FullPackageSize = info.TargetFullRelease.Size,
                PackId = info.TargetFullRelease.PackageId,
                Native = info,
            };
    }

    /// <inheritdoc />
    public Task DownloadAsync(UpdateCandidate candidate, Action<int> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        return candidate.Native is UpdateInfo info
            ? _manager.DownloadUpdatesAsync(info, progress, cancellationToken)
            : throw new InvalidOperationException("This candidate did not come from the Velopack client and cannot be downloaded by it.");
    }

    /// <inheritdoc />
    /// <remarks>
    /// It sends no request: <c>UpdatePendingRestart</c> reads the packages folder. In a process that is
    /// not installed the answer is always none.
    /// </remarks>
    public UpdateCandidate? Staged() =>
        _manager.UpdatePendingRestart is { } asset
            ? new UpdateCandidate
            {
                Version = asset.Version.ToFullString(),
                DeltaCount = 0,
                FullPackageSize = asset.Size,
                PackId = asset.PackageId,
                Native = asset,
            }
            : null;

    /// <inheritdoc />
    public void ApplyAndRestartAfterThisProcessExits(UpdateCandidate candidate, IReadOnlyList<string> restartArguments)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(restartArguments);

        var asset = AssetOf(candidate) ?? throw new InvalidOperationException("This candidate did not come from the Velopack client and cannot be applied by it.");

        // silent, because the background has no person in front of it. With a restart, so that BrowserAI
        // starts again after a failed install too, which is the only way anybody hears of the failure.
        //
        // At Normal priority, because the updater runs the hooks of the old and the new version, which take
        // its priority and which Velopack ends after 15 s each. What it starts afterwards lowers itself.
        _ = ProcessPriority.AtNormal(() =>
        {
            _manager.WaitExitThenApplyUpdates(asset, silent: true, restart: true, restartArgs: [.. restartArguments]);
            return true;
        });
    }

    /// <inheritdoc />
    /// <remarks>
    /// Only the package's file name counts, in Velopack's own folder, so a name that a feed made up
    /// deletes nothing anywhere else.
    /// </remarks>
    public Task DropAsync(UpdateCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        var asset = AssetOf(candidate) ?? throw new InvalidOperationException("This candidate did not come from the Velopack client and cannot be deleted by it.");

        return (_locator is null ? InstallLocation.PackagesDir : _locator.PackagesDir) is { Length: > 0 } packages
            && Path.GetFileName(asset.FileName) is { Length: > 0 } file
            ? FileSystemThread.DeleteFileAsync(Path.Combine(packages, file))
            : Task.CompletedTask;
    }

    /// <summary>Velopack's own description of a candidate's package, or <see langword="null"/> for a candidate this client did not make.</summary>
    private static VelopackAsset? AssetOf(UpdateCandidate candidate) => candidate.Native switch
    {
        UpdateInfo info => info.TargetFullRelease,
        VelopackAsset staged => staged,
        _ => null,
    };
}
