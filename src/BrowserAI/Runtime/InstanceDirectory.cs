// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using BrowserAI.Hosting;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Runtime;

/// <summary>The directory one run of BrowserAI gives its sessions' children: each one's generated config, and temporary files.</summary>
/// <remarks>
/// <para>
/// A run can be ended from outside and then runs no code, so what it leaves behind is removed by the sweep of the next run
/// (<see cref="CreateFreshAsync"/>). That sweep may never touch the directory of a run that is still going.
/// </para>
/// <para>
/// A run proves it is alive with <see cref="MarkerFileName"/>, a file it holds open for its whole life. The kernel lets go of
/// it however the process ends, and it does not depend on any child staying alive.
/// </para>
/// <para>
/// The sweep renames a directory before it deletes it. A recursive delete of a directory that is in use empties it first and
/// fails only on the directory itself; a rename is refused with nothing touched. The rename is also a claim that only one of
/// two sweeping BrowserAIs can win.
/// </para>
/// <para>
/// It takes only the names that a run or a sweep makes, and never a directory with a session in it: a person can move one
/// in, and older versions let one be made here. A run that ends keeps such a session too, because <see cref="TreeDelete"/>
/// does.
/// </para>
/// </remarks>
internal static class InstanceDirectory
{
    /// <summary>The name a directory takes while it is being removed, so that a half removed one is never taken for a live run's.</summary>
    /// <remarks>A fixed shape and not a suffix, which would make the path longer at every sweep that could not finish.</remarks>
    private const string ClaimedPrefix = "sweeping-";

    /// <summary>
    /// How recently a directory may have been touched and still be left alone. It covers the moment between the creation of a
    /// directory and the open of its marker.
    /// </summary>
    private static readonly TimeSpan YoungEnoughToStillBeStarting = SessionTimes.InstanceDirectoryYoungAge;

    /// <summary>The file one run holds open in its own instance directory for the whole of its life. Nothing is ever written into it.</summary>
    public const string MarkerFileName = "instance.live";

    /// <summary>Reclaims what earlier runs left behind, then creates this run's own directory and takes the marker that proves it is live.</summary>
    /// <remarks>
    /// Dispose the answer before you call <see cref="DeleteAsync"/>: the marker is a file inside the tree, and would be the one
    /// file that does not go.
    /// </remarks>
    /// <param name="paths">Where instance directories live.</param>
    /// <param name="logger">Where a directory that would not go is reported.</param>
    /// <returns>The new directory and the marker held inside it.</returns>
    public static async Task<InstanceDirectoryHold> CreateFreshAsync(IAppPaths paths, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(logger);

        // The sweep lists, renames and deletes, all of it on the file-system thread.
        await FileSystemThread.RunAsync(() => Sweep(paths.InstanceRoot, logger)).ConfigureAwait(false);

        var directory = Path.Combine(
            paths.InstanceRoot,
            $"{Environment.ProcessId}-{Guid.NewGuid():N}");

        _ = await FileSystemThread.CreateDirectoryAsync(directory).ConfigureAwait(false);

        var marker = Path.Combine(directory, MarkerFileName);

        try
        {
            // Opened inline, because CA2000 cannot follow the ownership of a FileStream through a helper's
            // return value.
            return new InstanceDirectoryHold(
                directory,
                new FileStream(marker, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, bufferSize: 1, FileOptions.Asynchronous));
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // A run without a marker still serves. Another run's sweep then judges its directory by the rename
            // and the age alone.
            InstanceDirectoryLog.NotMarked(logger, marker, failure);
            return new InstanceDirectoryHold(directory, marker: null);
        }
    }

    /// <summary>Deletes a directory item by item, tries again while something is left, and reports whatever would not go.</summary>
    /// <remarks>
    /// It runs right after a browser has ended. Windows closes a process's handles a moment after it signals that the process has
    /// ended, and a virus scanner opens what was just written, so the first pass often meets a locked file.
    /// </remarks>
    /// <param name="directory">The directory to remove.</param>
    /// <param name="logger">Where what survived is reported.</param>
    /// <param name="patience">How long to go on trying, or <see langword="null"/> for <see cref="SessionTimes.InstanceDirectoryRemoval"/>.</param>
    /// <returns>A task that completes when the directory is gone or the time is up.</returns>
    public static async Task DeleteAsync(string directory, ILogger logger, TimeSpan? patience = null)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(logger);

        var failures = new List<string>();
        var clock = Stopwatch.StartNew();
        var delay = SessionTimes.RenameRetryFirstDelayMilliseconds;

        await TreeDelete.RemoveAsync(directory, failures).ConfigureAwait(false);

        while (failures.Count is not 0 && clock.Elapsed < (patience ?? SessionTimes.InstanceDirectoryRemoval))
        {
            await Task.Delay(delay).ConfigureAwait(false);
            delay = Math.Min(delay * 2, SessionTimes.RenameRetryLongestDelayMilliseconds);

            failures.Clear();
            await TreeDelete.RemoveAsync(directory, failures).ConfigureAwait(false);
        }

        Report(directory, failures, logger);
    }

    /// <summary>Removes a claimed directory inside the sweep, on the file-system thread.</summary>
    private static void DeleteHere(string directory, ILogger logger)
    {
        var failures = new List<string>();
        TreeDelete.RemoveHere(directory, failures);
        Report(directory, failures, logger);
    }

    private static void Report(string directory, List<string> failures, ILogger logger)
    {

        if (failures.Count is not 0)
        {
            // Not a throw: what something still holds open is for the next run's sweep.
            InstanceDirectoryLog.NotFullyRemoved(
                logger,
                directory,
                failures.Count,
                string.Join(Environment.NewLine, failures));
        }
    }

    private static void Sweep(string root, ILogger logger)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        var cutoff = DateTime.UtcNow - YoungEnoughToStillBeStarting;
        IReadOnlyList<string> directories;

        try
        {
            directories = FileSystemThread.Here.Directories(root);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // What earlier runs left can wait. A start that failed on it would leave every AI app without a browser.
            InstanceDirectoryLog.NotListed(logger, root, failure);
            return;
        }

        foreach (var directory in directories)
        {
            if (!IsOneOfOurs(Path.GetFileName(directory)))
            {
                continue;
            }

            // Before anything else is asked, because the kernel answers it: a held marker is a live BrowserAI. The
            // rename below is refused for a scanner's handle as well, so it cannot say why.
            if (IsMarkerHeld(directory))
            {
                InstanceDirectoryLog.HeldByALiveInstance(logger, directory, MarkerFileName);
                continue;
            }

            try
            {
                if (Directory.GetLastWriteTimeUtc(directory) > cutoff)
                {
                    continue;
                }
            }
#pragma warning disable CA1031 // A directory that cannot be examined is left alone.
            catch (Exception)
#pragma warning restore CA1031
            {
                continue;
            }

            if (SessionLayout.HoldsASessionHere(directory))
            {
                InstanceDirectoryLog.HoldsASession(logger, directory);
                continue;
            }

            if (Claim(directory) is not { } claimed)
            {
                InstanceDirectoryLog.StillHeld(logger, directory);
                continue;
            }

            DeleteHere(claimed, logger);
        }
    }

    /// <summary>Whether a name is one that <see cref="CreateFreshAsync"/> or <see cref="Claim"/> gives a directory: a process id and a GUID, or the prefix and a GUID.</summary>
    internal static bool IsOneOfOurs(string name)
    {
        var dash = name.IndexOf('-', StringComparison.Ordinal);

        return dash > 0
            && Guid.TryParseExact(name.AsSpan(dash + 1), "N", out _)
            && (name.StartsWith(ClaimedPrefix, StringComparison.Ordinal) || !name.AsSpan(0, dash).ContainsAnyExceptInRange('0', '9'));
    }

    /// <summary>Whether a live process holds a directory's marker open.</summary>
    /// <remarks>
    /// A crashed run leaves the marker behind, so its existence proves nothing. Only a sharing violation answers
    /// <see langword="true"/>: with <see langword="true"/> for an unreadable marker, a directory this user cannot open would stay
    /// for ever, and the rename that follows is refused in every such case anyway.
    /// </remarks>
    private static bool IsMarkerHeld(string directory)
    {
        try
        {
            // Opened for asynchronous I/O, and nothing is read or written: the open is the question.
            using var probe = File.OpenHandle(
                Path.Combine(directory, MarkerFileName),
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.Read,
                FileOptions.Asynchronous);

            return false;
        }
        catch (IOException failure) when (failure.IsSharingViolation)
        {
            return true;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Renames a directory aside, which claims it for deletion, or answers <see langword="null"/> when something still holds it.</summary>
    /// <remarks>The rename fails before a single file is touched, and only one of two BrowserAIs that sweep at once can win it.</remarks>
    private static string? Claim(string directory)
    {
        var claimed = Path.Combine(
            Path.GetDirectoryName(directory) ?? directory,
            $"{ClaimedPrefix}{Guid.NewGuid():N}");

        try
        {
            FileSystemThread.Here.MoveDirectory(directory, claimed);
            return claimed;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>One run's instance directory, and the marker that proves this process is still alive in it.</summary>
/// <remarks>
/// Disposing it releases the marker only, and has to come before <see cref="InstanceDirectory.DeleteAsync"/>, or this process's
/// own handle keeps the directory there.
/// </remarks>
internal sealed class InstanceDirectoryHold : IDisposable
{
    private readonly FileStream? _marker;

    /// <summary>Takes ownership of one run's directory and its marker, which is <see langword="null"/> when it could not be taken.</summary>
    internal InstanceDirectoryHold(string directory, FileStream? marker)
    {
        Directory = directory;
        _marker = marker;
    }

    /// <summary>This run's instance directory, absolute.</summary>
    public string Directory { get; }

    /// <summary>Whether the marker was taken. When it was not, that has been reported already.</summary>
    public bool IsMarked => _marker is not null;

    /// <inheritdoc />
    public void Dispose() => _marker?.Dispose();
}

/// <summary>What the instance sweep could not do, and why.</summary>
internal static partial class InstanceDirectoryLog
{
    /// <summary>A tree was walked and something in it survived.</summary>
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Warning,
        Message = "The instance directory {Directory} was not fully removed: {Count} node(s) would not go. The next run's sweep tries again.\n{Failures}")]
    public static partial void NotFullyRemoved(ILogger logger, string directory, int count, string failures);

    /// <summary>A candidate could not be renamed aside, so nothing in it was touched.</summary>
    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Debug,
        Message = "The instance directory {Directory} could not be renamed aside, so something still holds it and it was left untouched.")]
    public static partial void StillHeld(ILogger logger, string directory);

    /// <summary>A candidate belongs to a BrowserAI that is still running, proven by the marker it holds.</summary>
    [LoggerMessage(
        EventId = 3,
        Level = LogLevel.Debug,
        Message = "The instance directory {Directory} belongs to a BrowserAI that is still running -- its marker '{Marker}' is open -- so nothing in it was touched.")]
    public static partial void HeldByALiveInstance(ILogger logger, string directory, string marker);

    /// <summary>This run could not take the marker inside its own instance directory.</summary>
    [LoggerMessage(
        EventId = 4,
        Level = LogLevel.Warning,
        Message = "'{Marker}' could not be created and held, so this run cannot prove its instance directory is live. It is serving anyway; another BrowserAI's sweep now judges that directory on a rename and a timestamp, which is what the marker replaced.")]
    public static partial void NotMarked(ILogger logger, string marker, Exception failure);

    /// <summary>A candidate has a session in it, which no sweep may delete.</summary>
    [LoggerMessage(
        EventId = 5,
        Level = LogLevel.Information,
        Message = "The instance directory {Directory} holds a BrowserAI session, or could not be looked through, so nothing in it was touched.")]
    public static partial void HoldsASession(ILogger logger, string directory);

    /// <summary>The folder of the instance directories could not be listed, so nothing in it was reclaimed.</summary>
    [LoggerMessage(
        EventId = 6,
        Level = LogLevel.Warning,
        Message = "The instance directories in {Root} could not be listed, so what earlier runs left there stays until the next start.")]
    public static partial void NotListed(ILogger logger, string root, Exception failure);
}
