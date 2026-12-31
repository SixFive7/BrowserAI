// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The desktop the in-process rig's sessions read a person's input from: the window in
/// front, its owner and the tick counts, as the test sets them, and a check that runs when
/// the test says so. The product reads the real desktop, whose input is the developer's own.
/// </summary>
internal sealed class RigDesktop : IInputProbe
{
    private readonly Lock _gate = new();
    private readonly List<Action> _timers = [];

    private int _owner;
    private uint _lastInput;
    private uint _now = 1_000_000;

    /// <summary>The check every session in the rig shares.</summary>
    public VisibleInputWatch Watch { get; }

    public RigDesktop() =>
        Watch = new VisibleInputWatch(
            this,
            (_, _, tick) =>
            {
                lock (_gate)
                {
                    _timers.Add(tick);
                }

                return new Stop(this, tick);
            },
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

    /// <summary>Whether the check's timer runs, which it does while a visible session is in it.</summary>
    public bool CheckIsRunning
    {
        get
        {
            lock (_gate)
            {
                return _timers.Count is not 0;
            }
        }
    }

    /// <summary>Puts a window of this process in front, or no window for zero.</summary>
    public void InFront(int owner)
    {
        lock (_gate)
        {
            _owner = owner;
        }
    }

    /// <summary>A person types or clicks now.</summary>
    public void PersonTypes()
    {
        lock (_gate)
        {
            _now += 10;
            _lastInput = _now;
            _now += 10;
        }
    }

    /// <summary>Time passes with no input.</summary>
    public void TimePasses()
    {
        lock (_gate)
        {
            _now += 1_000;
        }
    }

    /// <summary>Runs one check, as the timer does.</summary>
    public void Check()
    {
        Action[] timers;

        lock (_gate)
        {
            timers = [.. _timers];
        }

        foreach (var tick in timers)
        {
            tick();
        }
    }

    /// <inheritdoc />
    public nint ForegroundWindow()
    {
        lock (_gate)
        {
            return _owner is 0 ? nint.Zero : 0x1234;
        }
    }

    /// <inheritdoc />
    public uint WindowThread(nint window, out int processId)
    {
        lock (_gate)
        {
            processId = _owner;
            return _owner is 0 ? 0u : 7u;
        }
    }

    /// <inheritdoc />
    public bool LastInput(out uint tick)
    {
        lock (_gate)
        {
            tick = _lastInput;
            return true;
        }
    }

    /// <inheritdoc />
    public uint TickCount()
    {
        lock (_gate)
        {
            return _now;
        }
    }

    private sealed class Stop(RigDesktop desktop, Action tick) : IDisposable
    {
        public void Dispose()
        {
            lock (desktop._gate)
            {
                _ = desktop._timers.Remove(tick);
            }
        }
    }
}
