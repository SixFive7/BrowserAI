// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Threading.Channels;

namespace BrowserAI.Page;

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

    /// <summary>The page a name names; anything else is the home.</summary>
    public static PageKind Parse(string? name) => OfRoute(name ?? string.Empty) ?? PageKind.Status;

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

    private readonly TaskCompletionSource _over = new();

    /// <summary>The tab's number, or zero for an address that carried none.</summary>
    public int Tab { get; } = tab;

    public PageKind Page { get; } = page;

    /// <summary>Whether a newer tab has replaced it. A replaced tab does not count as connected.</summary>
    public bool Superseded { get; private set; }

    /// <summary>
    /// Completes when nothing more is sent to the tab: when a newer one has replaced it or its connection has ended,
    /// whichever comes first. The connection of a replaced tab can stand long after that, because it ends with the
    /// browser's answer to the goodbye. What waits for this runs before the tab is let go.
    /// </summary>
    public Task Over => _over.Task;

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

    /// <summary>Says that nothing more is sent to the tab. Not called under a lock, because what waits for it runs here.</summary>
    internal void End() => _ = _over.TrySetResult();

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

/// <summary>The tabs of one listener: which is the newest, and which are connected.</summary>
/// <remarks>
/// <para>
/// The newest open tab wins. Every address handed out carries the next number. When a tab connects, every
/// open tab with a lower number is told it was replaced and closes itself, and so is the tab that connects
/// when one with a higher number is open. That happens when the newer tab arrives and not when its address
/// is handed out, so a browser that never opened the new tab leaves the old one working. An older address,
/// from the browser's history for instance, works while no newer tab is open. A reload keeps its address,
/// and so its number.
/// </para>
/// <para>
/// A tab is connected while its stream is open. The kernel ends the stream when the tab, the browser or the
/// connection goes, so no ping is needed.
/// </para>
/// </remarks>
/// <param name="handedOutBefore">
/// The last number of the listener before this one. The numbering goes on from it, so that a tab from before a
/// restart of the background is never newer than the next one handed out.
/// </param>
internal sealed class PageTabs(int handedOutBefore)
{
    private readonly Lock _gate = new();
    private readonly List<TabStream> _streams = [];
    private int _handedOut = handedOutBefore;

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

    /// <summary>Every connected tab that is not replaced, newest last.</summary>
    public IReadOnlyList<TabStream> Streams()
    {
        lock (_gate)
        {
            return [.. _streams.Where(stream => !stream.Superseded).OrderBy(stream => stream.Tab)];
        }
    }

    /// <summary>Takes the next tab number.</summary>
    public int HandOut()
    {
        lock (_gate)
        {
            return ++_handedOut;
        }
    }

    /// <summary>
    /// Registers one tab's stream as it opens, and tells every tab that is older than the newest one that it was replaced.
    /// Any number of tabs may carry one number: a link opened in a new tab keeps the number of the tab it came
    /// from.
    /// </summary>
    public TabStream Connect(int tab, PageKind page, string? subject = null)
    {
        var stream = new TabStream(tab, page, subject);
        List<TabStream> replaced;

        lock (_gate)
        {
            _streams.Add(stream);

            var newest = _streams.Where(other => !other.Superseded).Max(other => other.Tab);

            replaced = [.. _streams.Where(other => other.Tab < newest)];

            foreach (var old in replaced)
            {
                old.Supersede();
            }
        }

        foreach (var old in replaced)
        {
            old.End();
        }

        return stream;
    }

    public void Disconnect(TabStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        stream.End();

        lock (_gate)
        {
            _ = _streams.Remove(stream);
        }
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
}
