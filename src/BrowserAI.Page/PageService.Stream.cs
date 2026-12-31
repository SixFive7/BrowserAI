// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace BrowserAI.Page;

/// <summary>The stream to each tab, and the states that go over it.</summary>
internal sealed partial class PageService
{
    /// <summary>
    /// Held by a push while it draws and sends, so that the tabs get their states in the order they were drawn. Figures that
    /// are sent by themselves take a turn as well, or a state that was drawn before them could put older ones in their place.
    /// </summary>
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
    /// Sends every tab a state drawn now, or only the tabs that <paramref name="only"/> picks. Two pushes at once
    /// could send their states the wrong way round, and the tab would show the older one until the next change.
    /// </summary>
    private void Push(Func<TabStream, bool>? only = null) =>
        _ = DrawInTurnAsync(() => Tabs?.Broadcast(stream => only is null || only(stream) ? StateFor(stream) : null));

    /// <summary>
    /// Sends a stream its first state, in turn with every push. Out of turn, a push could send a newer state
    /// first, and the tab would show the older one until the next change.
    /// </summary>
    private Task SendFirstStateAsync(TabStream stream) => DrawInTurnAsync(() =>
    {
        if (!stream.Superseded)
        {
            stream.Send(StateFor(stream));
        }
    });

    /// <summary>
    /// Draws and sends when it is this caller's turn (<see cref="_pushing"/>). What is drawn is therefore what the page
    /// shows at that moment and not at the call. Once the page is gone, and its tabs with it, nothing is drawn.
    /// </summary>
    private async Task DrawInTurnAsync(Action draw)
    {
        try
        {
            await _pushing.WaitAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            draw();
        }
        finally
        {
            try
            {
                _ = _pushing.Release();
            }
            catch (ObjectDisposedException)
            {
                // Disposed with the page while this draw ran; nothing waits for it now.
            }
        }
    }

    /// <summary>One tab's stream: a WebSocket that carries what the page shows, for as long as the tab is open.</summary>
    /// <remarks>
    /// <para>
    /// It is a WebSocket and not an event stream over HTTP, because a browser opens only six connections to
    /// one address over all its tabs, and six open tabs would leave none for a button. WebSockets are
    /// counted apart: 255 to one address in Chromium and 200 in all in Firefox. The files of both browsers
    /// that say so are in <c>internals/facts/numbers.md</c>.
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

        if (Tabs is not { } tabs)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var page = PageNames.Parse(PageGate.QueryValue(query, "page"));
        var figures = FiguresForAsync(page);
        var stream = tabs.Connect(TabOf(query), page, SubjectOf(page, query));

        if (ShownFigures.AreOn(page))
        {
            _figures.ReadFor(stream);
        }

        try
        {
            await _notice.WaitAsync().ConfigureAwait(false);

            using var socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);

            // A tab that reconnects, after a restart of the background or a sleep of the PC, had no draw before its
            // stream. So what holds the update is read here as well, and so are the figures and the switch for an
            // agent's own code.
            await figures.ConfigureAwait(false);

            if (page is PageKind.Update or PageKind.Status or PageKind.Sessions)
            {
                await _holds.RefreshAsync().ConfigureAwait(false);
            }

            await _ownCode.ReadForAsync(page).ConfigureAwait(false);

            await SendFirstStateAsync(stream).ConfigureAwait(false);
            await TabSocket.SendUntilItGoesAsync(socket, stream, context.RequestAborted).ConfigureAwait(false);

            if (stream.FellBehind.IsCompleted)
            {
                // The tab reads nothing, so what was written to it would keep the connection open.
                context.Abort();
            }
        }
        finally
        {
            tabs.Disconnect(stream);
        }
    }
}
