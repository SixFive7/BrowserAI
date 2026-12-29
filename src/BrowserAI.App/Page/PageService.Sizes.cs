// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.App.Page;

/// <summary>The sizes of the session folders.</summary>
internal sealed partial class PageService
{
    private FolderMeasure? _folders;

    /// <summary>Whether a measurement is running, and whether another was asked for while it ran.</summary>
    private bool _measureRunning;

    private bool _measureAgain;

    /// <summary>Whether the person asked for the running measurement, which the storage page then says.</summary>
    private bool _measuring;

    internal required IPageFolders Folders { get; init; }

    /// <summary>Measures every session folder on the thread pool. A request during a measurement starts one more after it.</summary>
    /// <param name="asked">Whether the person asked, which the storage page says while it runs. Any other measurement sends a new state only when it found something new.</param>
    private void StartMeasure(bool asked)
    {
        lock (_gate)
        {
            _measuring |= asked;

            if (_measureRunning)
            {
                _measureAgain = true;
                return;
            }

            _measureRunning = true;
        }

        if (asked)
        {
            Push();
        }

        _ = Task.Run(RunMeasurementsAsync, CancellationToken.None);
    }

    /// <summary>The storage page's <i>Measure again</i>.</summary>
    private bool MeasureAsked()
    {
        StartMeasure(asked: true);
        return true;
    }

    /// <summary>Measures, and once more when that was asked for meanwhile. It never faults.</summary>
    private async Task RunMeasurementsAsync()
    {
        while (true)
        {
            FolderMeasure? measured;
            PageNote? note = null;

            try
            {
                measured = await Folders.MeasureAsync().ConfigureAwait(false);
            }
#pragma warning disable CA1031 // A measurement that failed leaves the last one standing and is logged; the background keeps running.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                PageServiceLog.FoldersUnmeasured(_logger, failure);
                measured = null;
                note = new PageNote("BrowserAI could not measure the session folders.", failure.Message);
            }

            bool changed;
            bool again;

            lock (_gate)
            {
                changed = _measuring || note != _notes[PageKind.Storage] || (measured is not null && !SameFolders(_folders, measured));
                _folders = measured ?? _folders;
                _notes[PageKind.Storage] = note;
                again = _measureAgain;
                _measureAgain = false;
                _measureRunning = again;
                _measuring &= again;
            }

            if (changed || measured is not null)
            {
                PushMeasurement(changed);
            }

            if (!again)
            {
                return;
            }
        }
    }

    /// <summary>Shows a measurement that the page did not ask for, so that it says no other sizes than an agent is told.</summary>
    private void ShowTheLatestMeasurement()
    {
        if (Folders.Latest is not { } latest)
        {
            return;
        }

        bool changed;

        lock (_gate)
        {
            if (ReferenceEquals(_folders, latest))
            {
                return;
            }

            changed = _notes[PageKind.Storage] is not null || !SameFolders(_folders, latest);
            _folders = latest;
            _notes[PageKind.Storage] = null;
        }

        PushMeasurement(changed);
    }

    /// <summary>Sends every tab a new measurement, or only the storage page, which says when it was, where the sizes are the same.</summary>
    private void PushMeasurement(bool changed) => Push(changed ? null : static stream => stream.Page is PageKind.Storage);

    private static bool SameFolders(FolderMeasure? before, FolderMeasure after) =>
        before is not null
        && before.Folders.Count == after.Folders.Count
        && before.Folders.Zip(after.Folders).All(static pair => pair.First == pair.Second);
}
