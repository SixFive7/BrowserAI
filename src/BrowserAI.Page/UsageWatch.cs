// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Page;

/// <summary>
/// The timer behind the CPU and memory figures. It runs while an open tab shows them and never otherwise.
/// </summary>
/// <remarks>
/// A tab can leave at the moment another arrives, as at a reload. The count and the timer therefore change
/// under one lock: with a gap between them, the arriving tab's timer would be the one that is ended, and
/// the other one would run for as long as the background does.
/// </remarks>
internal sealed class UsageWatch(TimeProvider clock, TimeSpan interval, Action read) : IDisposable
{
    private readonly Lock _gate = new();
    private ITimer? _timer;
    private int _tabs;
    private bool _over;

    /// <summary>Whether a tab shows the figures, so that they are read at the interval.</summary>
    public bool Runs
    {
        get
        {
            lock (_gate)
            {
                return _tabs > 0;
            }
        }
    }

    /// <summary>A tab that shows the figures connected. The first one starts the readings.</summary>
    public void TabArrived()
    {
        lock (_gate)
        {
            if (_tabs++ is 0 && !_over)
            {
                _timer = clock.CreateTimer(static state => ((Action)state!)(), read, interval, interval);
            }
        }
    }

    /// <summary>A tab that shows the figures left. The last one stops the readings.</summary>
    public void TabLeft()
    {
        lock (_gate)
        {
            if (--_tabs is 0)
            {
                StopLocked();
            }
        }
    }

    /// <summary>Stops the readings, and no tab starts them again.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _over = true;
            StopLocked();
        }
    }

    private void StopLocked()
    {
        _timer?.Dispose();
        _timer = null;
    }
}
