// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Page;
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
    private readonly Lock _state = new();
    private TaskCompletionSource<FolderMeasure>? _running;
    private FolderMeasure? _latest;

    /// <inheritdoc />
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
    /// <returns>The measurement, with its moment by the time of day as it is set now: that moment and now are as far apart as the sizes are old.</returns>
    public async Task<FolderMeasure> ForAsync(IReadOnlyCollection<SessionPath> sessions, TimeSpan freshFor)
    {
        ArgumentNullException.ThrowIfNull(sessions);

        var latest = Latest;

        if (latest is null || misses(latest))
        {
            var measured = await MeasureAsync().ConfigureAwait(false);

            // That one can have begun before a session was made that is closed again by now. The next one has it.
            return misses(measured) ? await MeasureAsync().ConfigureAwait(false) : measured;
        }

        var age = clock.GetElapsedTime(latest.Timestamp);

        if (age > freshFor)
        {
            // Not awaited: the answer is the newest measurement, said with its age. Its failure is read here so
            // that it does not count as unobserved.
            _ = MeasureAsync().ContinueWith(
                static measured => _ = measured.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        return latest with { MeasuredAt = clock.GetUtcNow() - age };

        bool misses(FolderMeasure measure) => sessions.Any(session => measure.ById(OpaqueId.Of(session.FullPath)) is null);
    }

    /// <summary>Runs one measurement, keeps it, and lets the next asker start another.</summary>
    /// <param name="mine">What every asker of this measurement awaits.</param>
    private async Task FinishAsync(TaskCompletionSource<FolderMeasure> mine)
    {
        try
        {
            var folders = new Dictionary<string, string>(StringComparer.Ordinal);
            var before = (Latest?.Folders ?? []).Select(static folder => Canonical(folder.Directory)).OfType<SessionPath>().ToList();

            foreach (var session in await index.PresentAsync(before).ConfigureAwait(false))
            {
                _ = folders.TryAdd(session.Key, session.FullPath);
            }

            _ = AddTheHeld(folders);

            var weighed = new List<SessionFolder>();
            List<string> left = [.. folders.Values];
            FolderMeasure? measured = null;

            // Weighing can take minutes, and who asks meanwhile because a session was opened joins this measurement. So it
            // is over only when every session that is held is in it, which is asked under the lock that a joiner takes.
            while (measured is null)
            {
                weighed.AddRange(await WeighEachAsync(left, folders.Values).ConfigureAwait(false));

                lock (_state)
                {
                    left = AddTheHeld(folders);

                    if (left.Count is 0)
                    {
                        measured = MeasuredNow(weighed);
                        Volatile.Write(ref _latest, measured);
                        _running = null;
                    }
                }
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

    /// <summary>Adds the folders of the sessions that are held now, and gives those that were not among them.</summary>
    private List<string> AddTheHeld(Dictionary<string, string> folders) =>
        [.. held().Select(Canonical).OfType<SessionPath>().Where(session => folders.TryAdd(session.Key, session.FullPath)).Select(static session => session.FullPath)];

    private FolderMeasure MeasuredNow(IEnumerable<SessionFolder> weighed) =>
        new(
            clock.GetUtcNow(),
            [
                .. weighed
                    .OrderByDescending(static folder => folder.Bytes ?? -1)
                    .ThenBy(static folder => folder.Directory, StringComparer.OrdinalIgnoreCase),
            ])
        {
            Timestamp = clock.GetTimestamp(),
        };

    /// <summary>
    /// Weighs folders on the file-system thread, one item for each: that thread runs its items in order,
    /// so any other creation, rename or listing waits for one folder at most and not for all.
    /// </summary>
    /// <param name="folders">The folders to weigh.</param>
    /// <param name="sessions">Every session's folder, because one can lie in another.</param>
    internal static async Task<IReadOnlyList<SessionFolder>> WeighEachAsync(IEnumerable<string> folders, IReadOnlyCollection<string> sessions)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(sessions);

        var weighed = new List<SessionFolder>();

        foreach (var directory in folders)
        {
            weighed.Add(await FileSystemThread.RunAsync(() => Weigh(directory, sessions)).ConfigureAwait(false));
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
    /// What a session's files weigh together, or no size when its folder could not be listed. Out of the same listing
    /// come what is in the folder of another session, and what its <c>output</c> folder holds.
    /// </summary>
    private static SessionFolder Weigh(string directory, IReadOnlyCollection<string> sessions)
    {
        var output = Path.Combine(directory, SessionLayout.OutputFolderName) + Path.DirectorySeparatorChar;
        var inside = directory + Path.DirectorySeparatorChar;
        var others = sessions.Where(other => other.StartsWith(inside, StringComparison.OrdinalIgnoreCase)).Select(static other => other + Path.DirectorySeparatorChar).ToList();
        var folder = new SessionFolder(OpaqueId.Of(directory), directory, null);

        try
        {
            var (files, areAll) = FileSystemThread.Here.EveryFileWithSizes(directory);
            var bytes = 0L;
            var bytesOfOthers = 0L;
            var outputBytes = 0L;
            var outputFiles = 0;

            foreach (var file in files)
            {
                bytes += file.Length;

                if (others.Exists(other => file.FullName.StartsWith(other, StringComparison.OrdinalIgnoreCase)))
                {
                    bytesOfOthers += file.Length;
                }

                if (file.FullName.StartsWith(output, StringComparison.OrdinalIgnoreCase))
                {
                    outputBytes += file.Length;
                    outputFiles++;
                }
            }

            return folder with { Bytes = bytes, BytesOfOthers = bytesOfOthers, Partly = !areAll, OutputBytes = outputBytes, OutputFiles = outputFiles };
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return folder;
        }
    }
}
