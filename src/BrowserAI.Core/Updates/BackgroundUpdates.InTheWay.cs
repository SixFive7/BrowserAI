// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Updates;

/// <summary>What is in the way in BrowserAI's own folder: another program that has a file open, or a session.</summary>
internal sealed partial class BackgroundUpdates
{
    /// <summary>Whether a look for a program in the way is under way that the next tick waits for.</summary>
    private bool _looking;

    /// <summary>Whether that look found nobody. Good for the one tick that follows it.</summary>
    private bool _clear;

    /// <summary>What the last look found in the way, or an unfinished look, and when that was.</summary>
    private (InstallFolderReading Reading, DateTimeOffset At)? _inTheWay;

    /// <summary>How many looks for a program in a row did not get to their end.</summary>
    private int _unfinishedLooks;

    /// <summary>
    /// The program in the way, for as long as BrowserAI does not look for it again. Under
    /// <see cref="_gate"/>. A moment before the look is a clock that was set back, and keeps nothing
    /// waiting.
    /// </summary>
    private UpdateObstacle? ObstacleAt(DateTimeOffset now) =>
        _inTheWay is { } found && found.At <= now && now - found.At < UpdateBudgets.InstallFolderLookAgain
            ? new UpdateObstacle(found.Reading.Program, found.At + UpdateBudgets.InstallFolderLookAgain, found.Reading.Session)
            : null;

    /// <summary>What the person who chose <i>Install now</i> is told about what is in the way.</summary>
    private static string WhyInTheWay(UpdateObstacle obstacle, string version)
    {
        var again = $"BrowserAI looks again by itself after {UpdateBudgets.InstallFolderLookAgain.TotalMinutes:0} minutes, once nothing uses it.";

        return obstacle switch
        {
            { By: { } by } => $"{by.Program} has {by.Held} open, so BrowserAI {version} cannot be installed now. Nothing was closed. Close it there and install again, or leave it: {again}",
            { Session: { } session } => $"The session in {session} is inside BrowserAI's own program folder, and installing BrowserAI {version} would delete it. So nothing was installed, and nothing was closed. Move that folder to another place once its browser is closed and the conversation that used it has ended, or have an agent destroy the session. Then install again.",
            _ => $"BrowserAI could not find out whether another program is in the way, so BrowserAI {version} was not installed. Nothing was closed. Try again, or leave it: {again}",
        };
    }

    /// <summary>Looks for a program in the way, for the tick that follows this look and nothing else. Never faults.</summary>
    private async Task LookThenGoOnAsync(string version)
    {
        try
        {
            var found = await LookForAProgramInTheWayAsync(version).ConfigureAwait(false);

            lock (_gate)
            {
                _clear = found is null;
            }
        }
        catch (OperationCanceledException) when (_ending.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            lock (_gate)
            {
                _looking = false;
            }
        }

        ScheduleTick();
    }

    /// <summary>
    /// Asks once whether a session in the program folder would be deleted by the update, or another program
    /// would keep it from installing, and keeps the answer for the page. A question that is out to the relays
    /// is called off for it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A look that did not get to its end is no clear folder, so the update waits for the next look too.
    /// After <see cref="UpdateBudgets.UnfinishedLooks"/> in a row for a program it goes on: the try itself then
    /// meets what was not seen.
    /// </para>
    /// <para>
    /// A look for a session never gives up like that. Nothing would stop the install that deletes a closed
    /// session, so a session that was seen stays in the way until a look that got to its end does not find it.
    /// </para>
    /// </remarks>
    private async Task<UpdateObstacle?> LookForAProgramInTheWayAsync(string version)
    {
        var began = _clock.GetUtcNow();
        var sessions = await ReadTheFolderAsync(_folder.LookForASessionAsync, "Looking for a session in BrowserAI's own folder").ConfigureAwait(false);
        var reading = sessions.Finished
            ? await ReadTheFolderAsync(_folder.LookForAProgramAsync, "Looking for a program that has a file of BrowserAI's open").ConfigureAwait(false)
            : sessions;

        var now = _clock.GetUtcNow();
        int unfinished;
        UpdateObstacle? obstacle;

        lock (_gate)
        {
            if (sessions.Finished)
            {
                _unfinishedLooks = reading.Finished || reading.Program is not null ? 0 : _unfinishedLooks + 1;
            }
            else
            {
                reading = sessions with { Session = sessions.Session ?? _inTheWay?.Reading.Session };
            }

            unfinished = _unfinishedLooks;

            if (!sessions.Finished || reading.Program is not null || unfinished is > 0 and < UpdateBudgets.UnfinishedLooks)
            {
                _inTheWay = (reading, now);

                if (_phase is Phase.Asking && _attempt is { CalledOff: null } attempt)
                {
                    attempt.CalledOff = "something is in the way of the update in BrowserAI's own folder";
                }
            }
            else if (_inTheWay is { } earlier && earlier.At <= began)
            {
                // What a look found that began after this one stands.
                _inTheWay = null;
            }

            obstacle = ObstacleAt(now);
        }

        if (obstacle is null)
        {
            if (unfinished > 0)
            {
                BackgroundUpdateLog.InstallFolderLookGivenUp(_logger, unfinished, version);
            }

            return null;
        }

        switch (obstacle)
        {
            case { By: { } by }:
                BackgroundUpdateLog.ProgramInTheWay(_logger, version, by.Program, by.Held, obstacle.LooksAgainAt);
                break;

            case { Session: { } session }:
                BackgroundUpdateLog.SessionInTheProgramFolder(_logger, version, session, obstacle.LooksAgainAt);
                break;

            default:
                BackgroundUpdateLog.InstallFolderLookUnfinished(_logger, version, obstacle.LooksAgainAt);
                break;
        }

        ScheduleTick();
        return obstacle;
    }

    /// <summary>One look over the program folder, within its bound. One that takes longer, or fails, did not get to its end.</summary>
    private async Task<InstallFolderReading> ReadTheFolderAsync(Func<CancellationToken, Task<InstallFolderReading>> look, string what)
    {
        using var abandoned = CancellationTokenSource.CreateLinkedTokenSource(_ending);

        try
        {
            return await look(abandoned.Token).WaitAsync(UpdateBudgets.InstallFolderLookBound, _clock, _ending).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            await abandoned.CancelAsync().ConfigureAwait(false);
            BackgroundUpdateLog.InstallFolderLookTooLong(_logger, UpdateBudgets.InstallFolderLookBound.TotalSeconds);
        }
#pragma warning disable CA1031 // A look that fails is one that did not get to its end, and a log line.
        catch (Exception failure) when (failure is not OperationCanceledException || !_ending.IsCancellationRequested)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.SeamFailed(_logger, what, failure);
        }

        return InstallFolderReading.Unfinished;
    }
}
