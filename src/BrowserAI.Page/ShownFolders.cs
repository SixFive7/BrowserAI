// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Page;

/// <summary>The session folders with their sizes, as the page shows them, measured one at a time.</summary>
/// <param name="source">The folders BrowserAI knows of.</param>
/// <param name="logger">The page's log.</param>
/// <param name="push">Sends a new state to every tab, or only to those that its argument picks.</param>
internal sealed class ShownFolders(IPageFolders source, ILogger logger, Action<Func<TabStream, bool>?> push)
{
    private readonly Lock _gate = new();
    private readonly OneAtATime _turn = new();

    private FolderMeasure? _folders;
    private PageNote? _note;

    /// <summary>Whether the person asked for the running measurement, which the storage page then says.</summary>
    private bool _measuring;

    /// <summary>The last measurement, the sentence about one that failed since, and whether one runs that the person asked for.</summary>
    public (FolderMeasure? Folders, PageNote? Note, bool Measuring) Last
    {
        get
        {
            lock (_gate)
            {
                return (_folders, _note, _measuring);
            }
        }
    }

    /// <summary>Measures every session folder on the thread pool. A request during a measurement starts one more after it.</summary>
    /// <param name="asked">Whether the person asked, which the storage page says while it runs. Any other measurement sends a new state only when it found something new.</param>
    public void Measure(bool asked)
    {
        bool starts;

        lock (_gate)
        {
            _measuring |= asked;
            starts = _turn.Starts();
        }

        if (asked)
        {
            push(null);
        }

        if (starts)
        {
            _ = Task.Run(RunAsync, CancellationToken.None);
        }
    }

    /// <summary>Shows a measurement that the page did not ask for, so that it says no other sizes than an agent is told.</summary>
    public void TakeTheLatest()
    {
        if (source.Latest is not { } latest)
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

            changed = _note is not null || !AreTheSame(_folders, latest);
            _folders = latest;
            _note = null;
        }

        Push(changed);
    }

    /// <summary>Measures, and once more when that was asked for meanwhile. It never faults.</summary>
    private async Task RunAsync()
    {
        while (true)
        {
            FolderMeasure? measured;
            PageNote? note = null;

            try
            {
                measured = await source.MeasureAsync().ConfigureAwait(false);
            }
#pragma warning disable CA1031 // A measurement that failed leaves the last one standing and is logged; the background keeps running.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                PageServiceLog.FoldersUnmeasured(logger, failure);
                measured = null;
                note = new PageNote("BrowserAI could not measure the session folders.", failure.Message);
            }

            bool changed;
            bool again;

            lock (_gate)
            {
                changed = _measuring || note != _note || (measured is not null && !AreTheSame(_folders, measured));
                _folders = measured ?? _folders;
                _note = note;
                again = _turn.RunsAgain();
                _measuring &= again;
            }

            if (changed || measured is not null)
            {
                Push(changed);
            }

            if (!again)
            {
                return;
            }
        }
    }

    /// <summary>Sends every tab a new measurement, or only the storage page, which says when it was, where the sizes are the same.</summary>
    private void Push(bool changed) => push(changed ? null : static stream => stream.Page is PageKind.Storage);

    private static bool AreTheSame(FolderMeasure? before, FolderMeasure after) =>
        before is not null
        && before.Folders.Count == after.Folders.Count
        && before.Folders.Zip(after.Folders).All(static pair => pair.First == pair.Second);
}
