// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;
using BrowserAI.Runtime;
using Velopack;
using Velopack.Locators;

namespace BrowserAI.Updates;

/// <summary>
/// The real <see cref="IUpdateClient"/>: the only type in the product that
/// constructs an <see cref="UpdateManager"/>.
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ <b>The channel reaches Velopack through
/// <see cref="UpdateOptions.ExplicitChannel"/> and through nothing else</b>, and
/// <see cref="UpdateFeed"/> has already refused a base URL that carries one.
/// Two independent guards on the same hazard, because it is the one that cannot
/// be recovered from in the field.
/// </para>
/// <para>
/// ⚠️ <b><see cref="UpdateOptions.AllowVersionDowngrade"/> stays off</b>, his question
/// 265 of 2026-12-28, in his words verbatim: <i>"265*"</i>. BrowserAI only goes forward: a
/// source whose newest version is older than the installed one offers nothing, and a bad
/// release is followed by a repaired one with a higher version. The release script has the
/// same rule, <c>build/Test-ReleaseVersion.ps1</c>, which refuses a lower version with no
/// switch to allow it. It is written out here, although it is Velopack's default, because it is
/// a decision. <i>Corrected 2026-12-28 (previously on, as the client's half of a rollback):</i>
/// BrowserAI went back by itself when its source did.
/// </para>
/// <para>
/// <b>Constructing this is cheap and issues no request.</b> The landmine list
/// this product was built against said an <c>UpdateManager</c> touches
/// the network on construction; that never applied to 1.2.0 and does not apply at
/// the resolved 1.2.158 either, re-read 2026-09-23 -- the constructor
/// only assigns fields
/// ([kb](../../../internals/kb/packaging/velopack.md#5-reading-the-installed-version-must-not-touch-the-network)).
/// The installed version is still read from
/// <see cref="InstallLocation"/> and not from here, because that is the type
/// that owns the locator.
/// </para>
/// </remarks>
internal sealed class VelopackUpdateClient : IBackgroundUpdateClient
{
    private readonly UpdateManager _manager;
    private readonly UpdateFeed _feed;
    private readonly IVelopackLocator? _locator;

    /// <summary>Builds a client against a feed.</summary>
    /// <param name="feed">The feed, already validated.</param>
    /// <param name="locator">Where this install is, or <see langword="null"/> for Velopack's own reading of it: the suite's seam.</param>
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

        // CheckForUpdatesAsync takes no token. The caller's timers are what bound
        // it, and they bound it by abandoning the wait and not by cancelling
        // the request -- which is honest about what this API can do, instead of
        // passing a token that is ignored.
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
    /// <para>
    /// <b>No request is made.</b> <c>UpdatePendingRestart</c> reads the packages
    /// directory through the locator and compares versions, read at Velopack
    /// 1.2.158 (<c>UpdateManager.cs</c>); in a process that is not installed the
    /// installed version is unknown and the answer is always none.
    /// </para>
    /// <para>
    /// ⚠️ <i>Corrected 2026-10-10 by addition: this was <c>Pending</c>, the
    /// coordinator's name for the reading, and <c>Staged</c> answered through it.
    /// <c>Pending</c> was deleted with <c>IStagedUpdates</c>, by the maintainer's
    /// decision "9 a", and the background's update core asks this one.</i>
    /// </para>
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

    // ⚠️ DELETED 2026-10-10, by the maintainer's decision "9 a":
    // ApplyAfterThisProcessExits, WaitExitThenApplyUpdates with silent: true and
    // restart: false, which took a candidate from a feed check (UpdateInfo) or from
    // the packages directory (VelopackAsset). A server's own update lane and the
    // coordinator called it, both went with S a on 2026-10-08, and nothing called it
    // after that day. The background applies with a restart, below.

    // ⚠️ DELETED 2026-10-10 too, by the same decision: ApplyAndRestart,
    // WaitExitThenApplyUpdates with silent: true and restart: true and no arguments,
    // the configuration app's own install and then the browser tab's (Q310 a), which
    // took a candidate from a feed check or a package already on disk. Its one
    // caller, the page's VelopackPageUpdates, was deleted the same day in c79af928,
    // so nothing called it after that commit.

    /// <inheritdoc />
    public void ApplyAndRestartAfterThisProcessExits(UpdateCandidate candidate, IReadOnlyList<string> restartArguments)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(restartArguments);

        var asset = AssetOf(candidate) ?? throw new InvalidOperationException("This candidate did not come from the Velopack client and cannot be applied by it.");

        // silent: no window and no dialog, the background has nobody at a
        // keyboard. restart: true, so Velopack starts BrowserAI again after the
        // apply, and after a failed one too, which is the only way a failure is
        // ever told. waitPid is this process, supplied by Velopack itself.
        //
        // At Normal processor priority since 2026-12-26, and at Normal disk priority as this
        // process's own is Low since 2026-12-28: the updater runs the hooks of the old and the
        // new version, which Velopack ends after 15 s each and gives no priority of their own,
        // and they take the updater's. The start it makes afterwards lowers itself.
        _ = ProcessPriority.AtNormal(() =>
        {
            _manager.WaitExitThenApplyUpdates(asset, silent: true, restart: true, restartArgs: [.. restartArguments]);
            return true;
        });
    }

    /// <inheritdoc />
    /// <remarks>
    /// <b>Its file name and nothing in front of it</b>, in the folder Velopack put it in
    /// (<c>VelopackLocatorExtensions.GetLocalPackagePath</c>, 1.2.161), so a name a feed made up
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

    /// <summary>Velopack's own description of a candidate's package.</summary>
    /// <param name="candidate">The candidate.</param>
    /// <returns>It, or <see langword="null"/> for a candidate this client did not make.</returns>
    private static VelopackAsset? AssetOf(UpdateCandidate candidate) => candidate.Native switch
    {
        UpdateInfo info => info.TargetFullRelease,
        VelopackAsset staged => staged,
        _ => null,
    };
}
