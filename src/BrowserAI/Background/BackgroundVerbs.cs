// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.App.Page;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Background;

/// <summary>What the background answers when a person starts BrowserAI, follows a link on its page, or asks it to stop.</summary>
/// <param name="logger">Where it reports.</param>
internal sealed partial class BackgroundVerbs(ILogger logger) : IBackgroundVerbs
{
    private const string Stops = "BrowserAI's background is stopping, so it opens no page now. Start it again in a minute.";

    private int _state = (int)BackgroundState.Serving;

    /// <summary>The page to hand out tabs of. Null until the background has built it.</summary>
    public PageService? Page { get; set; }

    /// <summary>Ends the background's wait, so that it stops.</summary>
    public Action StopRequested { get; set; } = static () => { };

    /// <inheritdoc />
    public BackgroundState State
    {
        get => (BackgroundState)Volatile.Read(ref _state);
        set => Volatile.Write(ref _state, (int)value);
    }

    /// <summary>The update core's word that an install begins, or that it came to nothing.</summary>
    /// <remarks>
    /// It only moves between <see cref="BackgroundState.Serving"/> and <see cref="BackgroundState.Installing"/>,
    /// so it never undoes a stop or a hand-over that came first.
    /// </remarks>
    /// <param name="begun">Whether an install begins; otherwise it came to nothing.</param>
    public void Installing(bool begun)
    {
        var (from, to) = begun
            ? (BackgroundState.Serving, BackgroundState.Installing)
            : (BackgroundState.Installing, BackgroundState.Serving);

        _ = Interlocked.CompareExchange(ref _state, (int)to, (int)from);
    }

    /// <inheritdoc />
    public async Task<(string? Address, string? Refusal)> ShowAsync(string? page)
    {
        if (State is not (BackgroundState.Serving or BackgroundState.Installing))
        {
            return (null, State is BackgroundState.Updating
                ? "BrowserAI is installing an update, so it opens no page now. Start it again once the update is installed."
                : Stops);
        }

        // The background sets the page before its pipe serves, so this only answers for an instance
        // that was never given one.
        if (Page is not { } served)
        {
            return (null, "BrowserAI's background is still starting, so it has no page to open yet. Start it again in a few seconds.");
        }

        try
        {
            var address = await served.HandOutAsync(PageNames.Parse(page)).ConfigureAwait(false);

            return address is null ? (null, Stops) : (address, null);
        }
#pragma warning disable CA1031 // Whatever it was, it gets an answer: a person's start takes a background that gives none for one that hangs, and ends it with every browser.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            VerbsLog.PageNotOpened(logger, failure);
            return (null, "BrowserAI's page could not start its listener; the log says why. Start BrowserAI again, and restart the PC when that does not help.");
        }
    }

    /// <inheritdoc />
    /// <remarks>The page answers, because the token in the link belongs to its listener.</remarks>
    public Task<LinkAnswer> LinkAsync(LinkAsk ask) =>
        State switch
        {
            BackgroundState.Updating => Task.FromResult<LinkAnswer>(new LinkAnswer.Refused("BrowserAI is installing an update, so it opens no folder now.")),
            not (BackgroundState.Serving or BackgroundState.Installing) => Task.FromResult<LinkAnswer>(new LinkAnswer.Refused("BrowserAI's background is stopping, so it opens no folder now.")),
            _ => Page is { } served
                ? served.LinkAsync(ask)
                : Task.FromResult<LinkAnswer>(new LinkAnswer.Refused("BrowserAI's background is still starting, so it has no page a link could be from.")),
        };

    /// <inheritdoc />
    public void Stop()
    {
        if (State is BackgroundState.Serving or BackgroundState.Installing)
        {
            State = BackgroundState.Stopping;
        }

        VerbsLog.Stopping(logger);
        StopRequested();
    }

    private static partial class VerbsLog
    {
        [LoggerMessage(EventId = 20, Level = LogLevel.Information, Message = "The background was asked to stop: every session closes cleanly, each within a minute, and then it ends.")]
        public static partial void Stopping(ILogger logger);

        [LoggerMessage(EventId = 21, Level = LogLevel.Error, Message = "The page could not be opened, so the person's start is told so. The background and its sessions go on.")]
        public static partial void PageNotOpened(ILogger logger, Exception failure);
    }
}
