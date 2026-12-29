// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Threading.Channels;

namespace BrowserAI.App.Page;

/// <summary>Which page a tab is showing.</summary>
internal enum PageKind
{
    /// <summary>The home, a card for each other page. Its address is the root.</summary>
    Status,

    /// <summary>The conversations and their browsers, as a map or a list. An address that names a session opens it with that session chosen.</summary>
    Sessions,

    /// <summary>What holds a downloaded update, and the install button. The ready toast's <i>Install now</i> opens it.</summary>
    Update,

    /// <summary>The changelog in the build. The installed toast's <i>Changelog</i> opens it.</summary>
    Changelog,

    /// <summary>The AI apps: how each is set up, and the buttons that change it.</summary>
    Setup,

    /// <summary>Every session folder BrowserAI knows of, with its size.</summary>
    Storage,

    /// <summary>This install: its folders, its version, its background and where its updates come from.</summary>
    Install,
}

/// <summary>Each page's name, which is its route and what its tab's stream says it shows.</summary>
internal static class PageNames
{
    public static string Of(PageKind kind) => kind switch
    {
        PageKind.Sessions => "sessions",
        PageKind.Update => "update",
        PageKind.Changelog => "changelog",
        PageKind.Setup => "setup",
        PageKind.Storage => "storage",
        PageKind.Install => "install",
        _ => "status",
    };

    /// <summary>The page's route under the listener's root: the home is the root itself.</summary>
    public static string RouteOf(PageKind kind) => kind is PageKind.Status ? string.Empty : Of(kind);

    /// <summary>The page a name names; anything else is the home. <c>session</c> is an old name for the conversations page.</summary>
    public static PageKind Parse(string? name) => name switch
    {
        "sessions" or "session" => PageKind.Sessions,
        "update" => PageKind.Update,
        "changelog" => PageKind.Changelog,
        "setup" => PageKind.Setup,
        "storage" => PageKind.Storage,
        "install" => PageKind.Install,
        _ => PageKind.Status,
    };

    /// <summary>The page a route names, or <see langword="null"/> for a route that is no page. <c>session</c> is an old route to the conversations page.</summary>
    public static PageKind? OfRoute(string route) => route switch
    {
        "" => PageKind.Status,
        "sessions" or "session" => PageKind.Sessions,
        "update" => PageKind.Update,
        "changelog" => PageKind.Changelog,
        "setup" => PageKind.Setup,
        "storage" => PageKind.Storage,
        "install" => PageKind.Install,
        _ => null,
    };
}

/// <summary>One event for one tab's stream: a name from <see cref="PageEvents"/>, and its data as JSON.</summary>
internal sealed record PageEvent(string Name, string Data);

/// <summary>One open tab, as the listener sees it, with the events that wait for it.</summary>
internal sealed class TabStream(int tab, PageKind page, string? subject = null)
{
    /// <summary>The session the conversations page has chosen, or the release the changelog page shows, or <see langword="null"/>.</summary>
    public string? Subject { get; } = subject;

    /// <summary>
    /// How many events may wait for a tab. A browser that stands still keeps its connection open and reads
    /// nothing, so without a bound its tab's events would fill the background's memory.
    /// </summary>
    public const int MaximumWaitingEvents = 32;

    private readonly Channel<PageEvent> _events = Channel.CreateBounded<PageEvent>(new BoundedChannelOptions(MaximumWaitingEvents)
    {
        SingleReader = true,
    });

    private readonly TaskCompletionSource _fellBehind = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The tab's number, or zero for an address that carried none.</summary>
    public int Tab { get; } = tab;

    public PageKind Page { get; } = page;

    /// <summary>Whether a newer tab has replaced it. A replaced tab does not count as connected.</summary>
    public bool Superseded { get; private set; }

    /// <summary>What the listener writes to the tab, in order.</summary>
    public ChannelReader<PageEvent> Events => _events.Reader;

    /// <summary>
    /// Completes when an event found <see cref="MaximumWaitingEvents"/> before it. The tab's connection is
    /// then ended, and a tab that wakes up connects again and gets the state of that moment.
    /// </summary>
    public Task FellBehind => _fellBehind.Task;

    public void Send(PageEvent @event)
    {
        // A stream that has ended takes no event either, and that is no tab that fell behind.
        if (!_events.Writer.TryWrite(@event) && _events.Writer.TryComplete())
        {
            _fellBehind.SetResult();
        }
    }

    /// <summary>Tells the tab it was replaced, and ends its stream after that.</summary>
    internal void Supersede()
    {
        if (Superseded)
        {
            return;
        }

        Superseded = true;
        Send(new PageEvent(PageEvents.Superseded, "{}"));
        _ = _events.Writer.TryComplete();
    }

    /// <summary>Tells the tab something final, and ends its stream after that.</summary>
    internal void Close(string data)
    {
        Send(new PageEvent(PageEvents.Closing, data));
        _ = _events.Writer.TryComplete();
    }
}

internal static class PageEvents
{
    /// <summary>What the page shows now, as HTML.</summary>
    public const string State = "state";

    /// <summary>A new reading of the CPU and memory: each figure's words and each chart, which the page writes in place.</summary>
    public const string Usage = "usage";

    public const string Superseded = "superseded";

    /// <summary>The background is going, and this is the last thing it says.</summary>
    public const string Closing = "closing";
}

/// <summary>The tabs of one listener: which is the newest, which are connected, and when the last one left.</summary>
/// <remarks>
/// <para>
/// The newest tab wins. Every address handed out carries the next number. When a tab connects with the
/// highest number so far, every older tab is told it was replaced and closes itself. That happens when the
/// newer tab arrives and not when its address is handed out, so a browser that never opened the new tab
/// leaves the old one working. A reload keeps its address, and so its number.
/// </para>
/// <para>
/// A tab is connected while its stream is open. The kernel ends the stream when the tab, the browser or the
/// connection goes, so no ping is needed. The tabs count as idle only after <see cref="Linger"/> without a
/// connected tab, because a reload leaves none connected for a moment.
/// </para>
/// </remarks>
internal sealed class PageTabs : IDisposable
{
    public static readonly TimeSpan ProductLinger = ProcessBounds.PageTabsLinger;

    private readonly Lock _gate = new();
    private readonly List<TabStream> _streams = [];
    private readonly Action _changed;
    private readonly TimeProvider _clock;
    private ITimer? _timer;
    private long _lastActivity;
    private int _handedOut;
    private int _newest;
    private bool _closing;
    private bool _disposed;

    /// <summary>
    /// Tabs for one listener. <paramref name="changed"/> is called when a tab arrives or leaves, an address is
    /// handed out, or the linger runs out. The numbering goes on from <paramref name="handedOutBefore"/>, the
    /// last number of the listener before this one, so that a tab from before a restart of the background is
    /// never newer than the next one handed out.
    /// </summary>
    public PageTabs(TimeProvider clock, TimeSpan linger, Action changed, int handedOutBefore = 0)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(changed);
        ArgumentOutOfRangeException.ThrowIfNegative(handedOutBefore);

        _clock = clock;
        _changed = changed;
        Linger = linger;
        _lastActivity = clock.GetTimestamp();
        _handedOut = handedOutBefore;
    }

    /// <summary>How long after the last tab left, or the last address was handed out, the tabs count as idle.</summary>
    public TimeSpan Linger { get; }

    /// <summary>How many tabs are connected and not replaced.</summary>
    public int Connected
    {
        get
        {
            lock (_gate)
            {
                return _streams.Count(stream => !stream.Superseded);
            }
        }
    }

    /// <summary>The newest tab number handed out, or zero before the first.</summary>
    public int HandedOut
    {
        get
        {
            lock (_gate)
            {
                return _handedOut;
            }
        }
    }

    /// <summary>Whether <see cref="TryClose"/> has said yes, after which nothing is handed out.</summary>
    public bool Closing
    {
        get
        {
            lock (_gate)
            {
                return _closing;
            }
        }
    }

    /// <summary>Every connected tab that is not replaced, newest last.</summary>
    public IReadOnlyList<TabStream> Streams()
    {
        lock (_gate)
        {
            return [.. _streams.Where(stream => !stream.Superseded).OrderBy(stream => stream.Tab)];
        }
    }

    /// <summary>Takes the next tab number, or <see langword="null"/> once <see cref="Closing"/> is set.</summary>
    public int? HandOut()
    {
        int tab;

        lock (_gate)
        {
            if (_closing)
            {
                return null;
            }

            tab = ++_handedOut;
            _lastActivity = _clock.GetTimestamp();
            ArmLocked();
        }

        _changed();
        return tab;
    }

    /// <summary>
    /// Registers one tab's stream as it opens, or gives <see langword="null"/> once <see cref="Closing"/> is set.
    /// Any number of tabs may carry one number: a link opened in a new tab keeps the number of the tab it came
    /// from.
    /// </summary>
    public TabStream? Connect(int tab, PageKind page, string? subject = null)
    {
        var stream = new TabStream(tab, page, subject);
        List<TabStream> replaced = [];

        lock (_gate)
        {
            if (_closing)
            {
                return null;
            }

            _streams.Add(stream);

            if (tab > _newest)
            {
                _newest = tab;
                replaced.AddRange(_streams.Where(other => other.Tab < tab && !other.Superseded));
            }
            else if (tab < _newest)
            {
                replaced.Add(stream);
            }

            foreach (var old in replaced)
            {
                old.Supersede();
            }
        }

        _changed();
        return stream;
    }

    public void Disconnect(TabStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        lock (_gate)
        {
            if (!_streams.Remove(stream))
            {
                return;
            }

            if (_streams.All(other => other.Superseded))
            {
                _lastActivity = _clock.GetTimestamp();
                ArmLocked();
            }
        }

        _changed();
    }

    /// <summary>Queues one event on every connected tab that is not replaced; <see langword="null"/> skips a tab.</summary>
    public void Broadcast(Func<TabStream, PageEvent?> render)
    {
        ArgumentNullException.ThrowIfNull(render);

        foreach (var stream in Streams())
        {
            if (render(stream) is { } @event)
            {
                stream.Send(@event);
            }
        }
    }

    /// <summary>Says one last thing to every tab and ends their streams.</summary>
    public void CloseAll(string data)
    {
        foreach (var stream in Streams())
        {
            stream.Close(data);
        }
    }

    /// <summary>
    /// Decides, under the lock that a hand-out takes, that the tabs are over: none is connected and the linger has
    /// run out. Once this has said yes, <see cref="HandOut"/> refuses.
    /// </summary>
    public bool TryClose()
    {
        lock (_gate)
        {
            if (_closing)
            {
                return true;
            }

            if (_streams.Any(stream => !stream.Superseded))
            {
                return false;
            }

            if (_clock.GetElapsedTime(_lastActivity) < Linger)
            {
                ArmLocked();
                return false;
            }

            _closing = true;
            return true;
        }
    }

    /// <summary>Whether no tab is connected and the linger has run out, without deciding anything.</summary>
    public bool IsIdle()
    {
        lock (_gate)
        {
            return !_streams.Any(stream => !stream.Superseded) && _clock.GetElapsedTime(_lastActivity) >= Linger;
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// A timer's <c>Dispose</c> does not wait for a tick that the thread pool already has. Such a tick would wake a
    /// background that is disposed too, and an exception on a pool thread ends the process, so the tick reads the
    /// flag first.
    /// </remarks>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
        }
    }

    /// <summary>Arms the linger timer for what is left of the linger. Called under the lock.</summary>
    private void ArmLocked()
    {
        if (_disposed)
        {
            return;
        }

        var left = Linger - _clock.GetElapsedTime(_lastActivity);

        if (left < TimeSpan.Zero)
        {
            left = TimeSpan.Zero;
        }

        if (_timer is null)
        {
            _timer = _clock.CreateTimer(static state => ((PageTabs)state!).Expired(), this, left, Timeout.InfiniteTimeSpan);
        }
        else
        {
            _ = _timer.Change(left, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// The linger ran out. The wake runs under the lock that <see cref="Dispose"/> takes, so a tick that runs now
    /// ends before <see cref="Dispose"/> returns, and a later one finds the flag. The wake may take no lock of its
    /// own.
    /// </summary>
    private void Expired()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _changed();
        }
    }
}
