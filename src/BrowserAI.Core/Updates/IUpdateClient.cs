// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Updates;

/// <summary>
/// Everything the update path asks of Velopack, behind one interface, because a process that is not
/// installed can neither check nor apply. Everything that is not Velopack stays on this side of it,
/// where a test can see it.
/// </summary>
internal interface IUpdateClient
{
    /// <summary>Where this client is looking, composed exactly as Velopack will compose it.</summary>
    string ManifestUrl { get; }

    /// <summary>Asks the feed what is available. <see langword="null"/> is nothing to do.</summary>
    Task<UpdateCandidate?> CheckAsync(CancellationToken cancellationToken);

    /// <summary>Downloads and stages a candidate.</summary>
    /// <param name="candidate">What <see cref="CheckAsync"/> returned.</param>
    /// <param name="progress">Called with 0 to 100. Every call resets the stall timer, so it must come from the download and never from a clock.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    Task DownloadAsync(UpdateCandidate candidate, Action<int> progress, CancellationToken cancellationToken);

}

/// <summary>
/// What the background asks of Velopack besides: the package already staged, an apply that starts
/// BrowserAI again, and the end of a package.
/// </summary>
internal interface IBackgroundUpdateClient : IUpdateClient
{
    /// <summary>
    /// The newest package already downloaded whose version is above the installed one, or
    /// <see langword="null"/>. No request is made.
    /// </summary>
    /// <remarks>
    /// Velopack 1.2.161 looks at the version and not at the pack id, so compare
    /// <see cref="UpdateCandidate.PackId"/> before you trust the answer.
    /// </remarks>
    UpdateCandidate? Staged();

    /// <summary>
    /// Hands a downloaded package to <c>Update.exe</c>, which applies it once this process has exited
    /// and then starts BrowserAI with <paramref name="restartArguments"/>, after a failed apply too.
    /// </summary>
    /// <remarks>
    /// Never <c>ApplyUpdatesAndRestart</c>: that runs <c>Update.exe</c> without <c>--silent</c>, which
    /// shows a progress window (Velopack 1.2.161). This returns at once, and the caller has to exit
    /// within 60 s, the longest <c>Update.exe</c> waits before it goes on.
    /// </remarks>
    void ApplyAndRestartAfterThisProcessExits(UpdateCandidate candidate, IReadOnlyList<string> restartArguments);

    /// <summary>
    /// Deletes a downloaded package, so that the next download of the same version is made again. One
    /// that is not there is no failure.
    /// </summary>
    /// <remarks>
    /// Only a download writes <c>Update.exe</c>, and Velopack 1.2.161 returns before that when it finds
    /// the package on disk. So an <c>Update.exe</c> that was cut off half way stays broken until the
    /// package is gone.
    /// </remarks>
    /// <exception cref="IOException">The package could not be deleted.</exception>
    /// <exception cref="UnauthorizedAccessException">The package could not be deleted.</exception>
    Task DropAsync(UpdateCandidate candidate);
}

/// <summary>What the feed is offering, in terms this side of the seam can read.</summary>
internal sealed record UpdateCandidate
{
    /// <summary>The version being offered.</summary>
    public required string Version { get; init; }

    /// <summary>How many delta packages stand between the installed version and the target. Zero means a full download.</summary>
    public required int DeltaCount { get; init; }

    /// <summary>The size of the full package, in bytes.</summary>
    public required long FullPackageSize { get; init; }

    /// <summary>
    /// The pack id the package was published under, or <see langword="null"/> when the source did not
    /// say.
    /// </summary>
    /// <remarks>
    /// Velopack 1.2.161 picks the newest package without looking at its pack id, so a source that holds
    /// a second pack can offer it. The background takes only a candidate with the installed pack id.
    /// </remarks>
    public string? PackId { get; init; }

    /// <summary>Velopack's own <c>UpdateInfo</c>, which only <see cref="VelopackUpdateClient"/> reads.</summary>
    public object? Native { get; init; }
}
