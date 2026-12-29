// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace BrowserAI.App.Page;

/// <summary>The stream to each tab, and the states that go over it.</summary>
internal sealed partial class PageService
{
    /// <summary>Held by a push while it draws and sends, so that the tabs get their states in the order they were drawn.</summary>
    private readonly SemaphoreSlim _pushing = new(1, 1);

    private static string Json(Action<Utf8JsonWriter> members)
    {
        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            members(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// What a tab shows now: its main part, and the words of the bar above it. The bar is sent too, because
    /// its <c>Running since</c> gets a date after midnight.
    /// </summary>
    private PageEvent StateFor(TabStream stream)
    {
        var now = _clock.GetUtcNow();

        return new(PageEvents.State, Json(writer =>
        {
            writer.WriteString("html", PageContent.Fragment(View(stream.Page, stream.Subject), stream.Page, stream.Tab, OccasionFor(stream.Tab), now));
            writer.WriteString("running", PageContent.RunningWords(_facts, now));
        }));
    }

    /// <summary>
    /// Sends every tab a state drawn now, or only the tabs that <paramref name="only"/> picks. One push
    /// draws and sends at a time (<see cref="_pushing"/>). Two at once could send their states the wrong
    /// way round, and the tab would show the older one until the next change.
    /// </summary>
    private void Push(Func<TabStream, bool>? only = null) => _ = DrawAndSendInTurnAsync(only);

    private async Task DrawAndSendInTurnAsync(Func<TabStream, bool>? only)
    {
        try
        {
            await _pushing.WaitAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // The page is gone, and its tabs with it.
            return;
        }

        try
        {
            Tabs?.Broadcast(stream => only is null || only(stream) ? StateFor(stream) : null);
        }
        finally
        {
            ReleasePushing();
        }
    }

    private void ReleasePushing()
    {
        try
        {
            _ = _pushing.Release();
        }
        catch (ObjectDisposedException)
        {
            // Disposed with the page while this push drew; nothing waits for it now.
        }
    }

    /// <summary>One tab's stream: a WebSocket that carries what the page shows, for as long as the tab is open.</summary>
    /// <remarks>
    /// <para>
    /// It is a WebSocket and not an event stream over HTTP, because a browser opens only six connections to
    /// one address over all its tabs, and six open tabs would leave none for a button. WebSockets are
    /// counted apart: 255 to one address in Chromium and 200 in all in Firefox. The files of both browsers
    /// that say so are in <c>internals/kb/numbers.md</c>.
    /// </para>
    /// <para>
    /// A request without the upgrade is answered with 426. The page's script asks that way before it opens
    /// its stream again, because a WebSocket that fails does not say whether BrowserAI is gone or no longer
    /// knows the tab, which is the gate's 404.
    /// </para>
    /// </remarks>
    private async Task StreamAsync(HttpContext context, string query)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status426UpgradeRequired;
            context.Response.Headers.Upgrade = "websocket";
            return;
        }

        var tabs = Tabs;
        var page = PageNames.Parse(PageGate.QueryValue(query, "page"));

        if (tabs?.Connect(TabOf(query), page, SubjectOf(page, query)) is not { } stream)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (ShowsUsage(page))
        {
            _usageWatch.TabArrived();
        }

        try
        {
            await WaitForTheNoticeAsync().ConfigureAwait(false);

            using var socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);

            // A tab that reconnects after a restart of the background had no draw before its stream, so what
            // holds the update is read here as well.
            if (page is PageKind.Update or PageKind.Status or PageKind.Sessions)
            {
                await RefreshHoldsAsync().ConfigureAwait(false);
            }

            await SendFirstStateAsync(stream).ConfigureAwait(false);
            await SendUntilItGoesAsync(socket, stream, context.RequestAborted).ConfigureAwait(false);

            if (stream.FellBehind.IsCompleted)
            {
                // The tab reads nothing, so what was written to it would keep the connection open.
                context.Abort();
            }
        }
        finally
        {
            // Before the tab is let go, so that no reading comes for a tab that counts as gone.
            if (ShowsUsage(page))
            {
                _usageWatch.TabLeft();
            }

            tabs.Disconnect(stream);
        }
    }

    /// <summary>
    /// Sends a tab its events until the tab goes, falls behind or has had the last one, and then closes. A tab
    /// that went is no failure.
    /// </summary>
    private static async Task SendUntilItGoesAsync(WebSocket socket, TabStream stream, CancellationToken aborted)
    {
        using var gone = CancellationTokenSource.CreateLinkedTokenSource(aborted);

        var going = CancelWhenItGoesAsync(socket, stream, gone.CancelAsync, gone.Token);

        try
        {
            await foreach (var @event in stream.Events.ReadAllAsync(gone.Token).ConfigureAwait(false))
            {
                await socket.SendAsync(Encoding.UTF8.GetBytes($"{{\"event\":\"{@event.Name}\",\"data\":{@event.Data}}}"), WebSocketMessageType.Text, endOfMessage: true, gone.Token).ConfigureAwait(false);
            }

            // Waits for the tab's own goodbye: ending the read early resets the connection, and the last
            // thing the tab was told is lost with it. A tab that never answers holds BrowserAI's end up no
            // longer than ProcessBounds.PageListenerStopBound.
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, gone.Token).ConfigureAwait(false);
            await going.ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is OperationCanceledException or WebSocketException)
        {
            // The tab went, which is how nearly every stream ends.
        }
        finally
        {
            await gone.CancelAsync().ConfigureAwait(false);
            await going.ConfigureAwait(false);
        }
    }

    /// <summary>Calls <paramref name="gone"/> once the tab has gone or has fallen behind, also in the middle of a send. It never faults.</summary>
    /// <remarks>
    /// Kestrel does not notice a tab that takes nothing in. It cuts a connection that goes slower than its
    /// lowest rate, but every write adds to the time it allows, and time that was not needed stays: a tab
    /// that worked for a day would have days. Kestrel's stop ends no read of a WebSocket, so what a tab is
    /// told last still goes out. Both are in the source of ASP.NET Core 11.0.1.
    /// </remarks>
    private static async Task CancelWhenItGoesAsync(WebSocket socket, TabStream stream, Func<Task> gone, CancellationToken ended)
    {
        var reading = ReadUntilItGoesAsync(socket, ended);

        _ = await Task.WhenAny(reading, stream.FellBehind).ConfigureAwait(false);
        await gone().ConfigureAwait(false);
        await reading.ConfigureAwait(false);
    }

    /// <summary>Reads what a tab sends, and drops it, until the tab closes its end or is gone. It never faults.</summary>
    private static async Task ReadUntilItGoesAsync(WebSocket socket, CancellationToken ended)
    {
        var dropped = new byte[128];

        try
        {
            while ((await socket.ReceiveAsync(dropped.AsMemory(), ended).ConfigureAwait(false)).MessageType is not WebSocketMessageType.Close)
            {
            }
        }
        catch (Exception failure) when (failure is OperationCanceledException or WebSocketException)
        {
            // Gone without a word, or this stream has ended already.
        }
    }

    /// <summary>
    /// Sends a stream its first state, in turn with every push. Out of turn, a push could send a newer state
    /// first, and the tab would show the older one until the next change.
    /// </summary>
    private async Task SendFirstStateAsync(TabStream stream)
    {
        try
        {
            await _pushing.WaitAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // The page is gone, and its tabs with it.
            return;
        }

        try
        {
            if (!stream.Superseded)
            {
                stream.Send(StateFor(stream));
            }
        }
        finally
        {
            ReleasePushing();
        }
    }
}
