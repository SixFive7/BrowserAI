// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.App.Page;
using BrowserAI.Runtime;
using BrowserAI.Sessions;

namespace BrowserAI.Background;

/// <summary>
/// The session folders and what each weighs: every folder the session index names and every session
/// the background holds. The page and <c>browserai_list</c> both read it.
/// </summary>
/// <remarks>
/// It only reads. It opens no session's store and tries no lock, so a session in use is not touched,
/// and it follows no junction or link, so a folder linked into a session is not counted as part of
/// it. One measurement runs at a time, and who asks meanwhile joins it.
/// </remarks>
/// <param name="index">The session index of the background's data root.</param>
/// <param name="held">The folders of the sessions the background holds now.</param>
/// <param name="clock">The clock a measurement is stamped with.</param>
internal sealed class BackgroundPageFolders(SessionIndex index, Func<IEnumerable<string>> held, TimeProvider clock) : IPageFolders
{
    /// <summary>How a folder's files are listed: every file below it, past what cannot be read, and no reparse point followed.</summary>
    private static readonly EnumerationOptions Every = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    private readonly Lock _state = new();
    private TaskCompletionSource<FolderMeasure>? _running;
    private FolderMeasure? _latest;

    /// <summary>The newest measurement that finished, or <see langword="null"/> before the first.</summary>
    public FolderMeasure? Latest => Volatile.Read(ref _latest);

    /// <summary>Measures every folder, or joins the measurement already running.</summary>
    public Task<FolderMeasure> MeasureAsync()
    {
        TaskCompletionSource<FolderMeasure> mine;

        lock (_state)
        {
            if (_running is { } running)
            {
                return running.Task;
            }

            _running = mine = new TaskCompletionSource<FolderMeasure>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        _ = FinishAsync(mine);

        return mine.Task;
    }

    /// <summary>
    /// The measurement <c>browserai_list</c> answers from: the newest. When that is older than
    /// <paramref name="freshFor"/> a new one is started, for the next answer to read. It is waited for
    /// only when no measurement has met one of <paramref name="sessions"/> yet.
    /// </summary>
    public async Task<FolderMeasure> ForAsync(IReadOnlyCollection<SessionPath> sessions, TimeSpan freshFor)
    {
        ArgumentNullException.ThrowIfNull(sessions);

        var latest = Latest;

        if (latest is null || sessions.Any(session => latest.ById(CensusPageSessions.IdOf(session.FullPath)) is null))
        {
            return await MeasureAsync().ConfigureAwait(false);
        }

        if (clock.GetUtcNow() - latest.MeasuredAt > freshFor)
        {
            // Not awaited: the answer is the newest measurement, said with its age. Its failure is read here so
            // that it does not count as unobserved.
            _ = MeasureAsync().ContinueWith(
                static measured => _ = measured.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        return latest;
    }

    /// <summary>Runs one measurement, keeps it, and lets the next asker start another.</summary>
    /// <param name="mine">What every asker of this measurement awaits.</param>
    private async Task FinishAsync(TaskCompletionSource<FolderMeasure> mine)
    {
        try
        {
            var measured = await MeasureNowAsync().ConfigureAwait(false);

            lock (_state)
            {
                Volatile.Write(ref _latest, measured);
                _running = null;
            }

            _ = mine.TrySetResult(measured);
        }
#pragma warning disable CA1031 // The measurement's boundary: its failure goes to every asker, who awaits it.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            lock (_state)
            {
                _running = null;
            }

            _ = mine.TrySetException(failure);
        }
    }

    private async Task<FolderMeasure> MeasureNowAsync()
    {
        var folders = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var session in await index.PresentAsync().ConfigureAwait(false))
        {
            _ = folders.TryAdd(session.Key, session.FullPath);
        }

        foreach (var directory in held())
        {
            if (Canonical(directory) is { } session)
            {
                _ = folders.TryAdd(session.Key, session.FullPath);
            }
        }

        var weighed = await WeighEachAsync(folders.Values).ConfigureAwait(false);

        return new FolderMeasure(
            clock.GetUtcNow(),
            [
                .. weighed
                    .Select(static folder => new SessionFolder(CensusPageSessions.IdOf(folder.Directory), folder.Directory, folder.Weight.Bytes)
                    {
                        OutputBytes = folder.Weight.OutputBytes,
                        OutputFiles = folder.Weight.OutputFiles,
                    })
                    .OrderByDescending(static folder => folder.Bytes ?? -1)
                    .ThenBy(static folder => folder.Directory, StringComparer.OrdinalIgnoreCase),
            ]);
    }

    /// <summary>
    /// Weighs folders on the file-system thread, one item for each: that thread runs its items in order,
    /// so any other creation, rename or listing waits for one folder at most and not for all.
    /// </summary>
    internal static async Task<IReadOnlyList<(string Directory, (long? Bytes, long OutputBytes, int OutputFiles) Weight)>> WeighEachAsync(IEnumerable<string> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);

        var weighed = new List<(string Directory, (long? Bytes, long OutputBytes, int OutputFiles) Weight)>();

        foreach (var directory in folders)
        {
            weighed.Add((directory, await FileSystemThread.RunAsync(() => Weigh(directory)).ConfigureAwait(false)));
        }

        return weighed;
    }

    /// <summary>A held session's folder as the index spells it, or <see langword="null"/> for one that names no session folder.</summary>
    private static SessionPath? Canonical(string directory)
    {
        try
        {
            return SessionPath.For(directory);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// What a folder's files weigh together, or <see langword="null"/> when it could not be listed, and
    /// what its <c>output</c> folder holds, out of the same listing.
    /// </summary>
    private static (long? Bytes, long OutputBytes, int OutputFiles) Weigh(string directory)
    {
        var output = Path.Combine(directory, SessionLayout.OutputFolderName) + Path.DirectorySeparatorChar;

        try
        {
            var bytes = 0L;
            var outputBytes = 0L;
            var outputFiles = 0;

            foreach (var file in FileSystemThread.Here.FilesWithSizes(directory, "*", Every))
            {
                bytes += file.Length;

                if (file.FullName.StartsWith(output, StringComparison.OrdinalIgnoreCase))
                {
                    outputBytes += file.Length;
                    outputFiles++;
                }
            }

            return (bytes, outputBytes, outputFiles);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return (null, 0, 0);
        }
    }
}
