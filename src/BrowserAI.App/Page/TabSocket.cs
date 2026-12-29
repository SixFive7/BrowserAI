// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Net.WebSockets;
using System.Text;

namespace BrowserAI.App.Page;

/// <summary>What goes over one tab's WebSocket, and how it ends.</summary>
internal static class TabSocket
{
    /// <summary>
    /// Sends a tab its events until the tab goes, falls behind or has had the last one, and then closes. A tab
    /// that went is no failure.
    /// </summary>
    public static async Task SendUntilItGoesAsync(WebSocket socket, TabStream stream, CancellationToken aborted)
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
}
