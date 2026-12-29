// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.App.Page;

/// <summary>
/// Whether a piece of work runs, and whether it was asked for again meanwhile. Such work runs one at a time, and once
/// more after a run during which somebody asked for it: that run can have passed the change the request follows.
/// </summary>
/// <remarks>
/// It has no lock. Its owner calls it under the lock that guards what the work finds, so that both change together.
/// </remarks>
internal sealed class OneAtATime
{
    private bool _again;

    public bool Runs { get; private set; }

    /// <summary>Asks for the work, and says whether the caller has to start it.</summary>
    /// <param name="joins">Whether the run under way, if there is one, will do.</param>
    public bool Starts(bool joins = false)
    {
        if (Runs)
        {
            _again |= !joins;
            return false;
        }

        return Runs = true;
    }

    /// <summary>A run has ended. Says whether the work has to run once more, which its caller then does.</summary>
    public bool RunsAgain()
    {
        Runs = _again;
        _again = false;

        return Runs;
    }
}
