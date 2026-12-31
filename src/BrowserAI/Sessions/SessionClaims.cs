// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Storage;
using Microsoft.Extensions.Logging;
using static BrowserAI.Sessions.CallArguments;

namespace BrowserAI.Sessions;

/// <summary>
/// Which conversation drives an open session: it is claimed here, and let go here when that
/// conversation ends.
/// </summary>
/// <remarks>
/// In one place, because a claim and a release can meet. Every tool that uses an open session gets it
/// from <see cref="ClaimAsync"/>.
/// </remarks>
/// <param name="live">The sessions this process has open, by their key.</param>
/// <param name="logger">The process log.</param>
/// <param name="shutdownCause">Why this process closes its sessions, or <c>null</c> while it does not.</param>
/// <param name="idleIsOver">Told once an idle countdown has run out and what came of it is over.</param>
internal sealed class SessionClaims(ConcurrentDictionary<string, LiveSession> live, ILogger logger, Func<SessionCloseCause?> shutdownCause, Action idleIsOver)
{
    private readonly ConcurrentDictionary<string, LiveSession> _live = live;
    private readonly ILogger _logger = logger;

    /// <summary>
    /// Claims the session that is open at a folder for a connection, or says why it cannot. Every
    /// tool that does something with an open session gets it here.
    /// </summary>
    /// <remarks>
    /// One that is being let go is waited for, because this process holds its lock until then. Then
    /// the folder is looked at again, because another chat can have opened the session meanwhile, or
    /// deleted it and made a new one. A new one is refused: the caller asked about the first.
    /// </remarks>
    /// <param name="tool">The tool that names the session.</param>
    /// <param name="why">Its reason, for the log of a session that another conversation drives.</param>
    /// <param name="location">The folder.</param>
    /// <param name="connection">The connection that asks.</param>
    /// <param name="cutTheCloseShort">
    /// Whether a release that waits for a close is to end that close, which only a destroy asks for:
    /// it deletes what the close would save.
    /// </param>
    /// <param name="origin">What an earlier look of the same call found, or <c>null</c>.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <param name="file">
    /// The <see cref="SessionRecord.FileId"/> the call means, for a destroy that waited before it asks here, or
    /// <c>null</c>. It can be known when nothing was open that has an origin.
    /// </param>
    public async Task<ClaimedSession> ClaimAsync(string tool, string why, SessionPath location, CallerConnection connection, bool cutTheCloseShort, string? origin, CancellationToken cancellationToken, string? file = null)
    {
        while (_live.TryGetValue(location.Key, out var found))
        {
            // Once more: a call can have waited for minutes since it came.
            found.NoteActivity();

            origin ??= found.Lock.Record.Origin;

            if (!string.Equals(found.Lock.Record.Origin, origin, StringComparison.Ordinal)
                || (file is not null && !string.Equals(found.Lock.Record.FileId, file, StringComparison.Ordinal)))
            {
                return new ClaimedSession { Origin = origin, Refusal = SessionErrors.SessionWasDeletedWhileTheCallWaited(location.FullPath, another: true) };
            }

            switch (found.Claim(connection, out var holder))
            {
                case SessionClaim.Releasing:
                    if (cutTheCloseShort)
                    {
                        found.CutTheCloseShort();
                    }

                    await found.Released.WaitAsync(cancellationToken).ConfigureAwait(false);
                    continue;

                case SessionClaim.HeldElsewhere:
                    var driven = SessionErrors.SessionDrivenByAnotherClient(tool, location.FullPath, holder!.Conversation());

                    await RecordTheRefusalAsync(found.Lock, found.Logger, tool, why, driven).ConfigureAwait(false);

                    return new ClaimedSession { Origin = origin, Refusal = driven };

                case SessionClaim.TakenOver:
                    if (found.Logger.IsEnabled(LogLevel.Information))
                    {
                        var taking = connection.Describe();

                        SessionToolLog.TakenOver(found.Logger, location.FullPath, taking);
                    }

                    return new ClaimedSession { Live = found, Origin = origin, TakenOver = true };

                default:
                    return new ClaimedSession { Live = found, Origin = origin };
            }
        }

        return new ClaimedSession { Origin = origin };
    }

    /// <summary>
    /// Detaches every session a connection drove, once that connection has ended, and lets each one
    /// go or keeps it for a client that comes back.
    /// </summary>
    public async Task DetachAsync(CallerConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        _ = connection.End();

        foreach (var live in _live.Values)
        {
            if (live.DetachFrom(connection))
            {
                await JudgeDetachedAsync(live, connection).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// What happens to a session whose client went: let go when there is nothing to keep, and
    /// otherwise kept with something that will end it.
    /// </summary>
    /// <remarks>
    /// The idle countdown ends a kept session. One with a window, or set to never, is also looked
    /// at every <see cref="LiveSession.DetachedWindowLook"/>, and let go once its browser has gone.
    /// </remarks>
    public async Task JudgeDetachedAsync(LiveSession live, CallerConnection connection)
    {
        // Judged once more as the release is reserved. Until then a chat that comes back can take the
        // session over, and then nothing of this may be recorded or ended.
        if (NothingToKeepOf(live) is { } nothingToKeep
            && (await ReleaseDetachedAsync(live, nothingToKeep, () => NothingToKeepOf(live) is not null).ConfigureAwait(false) || !live.IsDetached))
        {
            return;
        }

        // The clauses are built only when the line is written.
        if (live.Logger.IsEnabled(LogLevel.Information))
        {
            var ended = connection.Describe();
            var until = live.Idle is { } idle
                ? $"until it has gone {SessionErrors.Duration(idle.Period)} with no call{(live.Settings.Headed ? " and nobody using its window, or until its window is closed" : string.Empty)}, when the session is let go"
                : $"for as long as its browser is up: its idle setting is never, so it is looked at every {SessionErrors.Duration(LiveSession.DetachedWindowLook)} and let go once its browser has gone";

            SessionToolLog.KeptWithoutAClient(live.Logger, live.Location.FullPath, ended, until);
        }

        // The look catches a window that the person closed and that the wait on the browser missed.
        if (live.Idle is null || live.Settings.Headed)
        {
            live.WatchTheWindowWhileDetached(session => ReleaseDetachedAsync(session, "the look at its window found no browser up"));
        }
    }

    /// <summary>
    /// Why there is nothing to keep of a session whose client went, or <c>null</c> when there is.
    /// </summary>
    private static string? NothingToKeepOf(LiveSession live) =>
        live.Closed is not null ? "its browser had already been closed, so there was nothing to keep"
            : live.Child.ChildHasGone ? "its browser server had ended, so there was nothing to keep"
            // A call that still runs may be starting the browser, and it goes on without its
            // client.
            : !live.BrowserIsOpen && !live.HasACallRunning ? "no browser was up, so there was nothing to keep"
            : null;

    /// <summary>The idle timer fired: a session nobody drives is let go.</summary>
    public async Task OnIdleFiredAsync(LiveSession live)
    {
        if (live.IsDetached)
        {
            await ReleaseDetachedAsync(
                live,
                live.Closed is not null
                    ? "the idle close ended its browser"
                    : "the idle timer fired and found no browser up").ConfigureAwait(false);
        }

        idleIsOver();
    }

    /// <summary>
    /// What a browser that ended by itself means for a session nobody drives: the session is let
    /// go, with its close already recorded. A session that a client drives stays.
    /// </summary>
    public async Task OnTheBrowserEndedAsync(LiveSession live)
    {
        if (!live.IsDetached)
        {
            return;
        }

        await ReleaseDetachedAsync(live, "its browser ended with nobody asking").ConfigureAwait(false);
    }

    /// <summary>Tears a detached session down and lets its folder go.</summary>
    /// <remarks>
    /// It stays in the dictionary as <see cref="SessionClaim.Releasing"/> until the teardown has
    /// finished, so that a resume waits for this process's own lock and does not take it for
    /// another holder's.
    /// </remarks>
    /// <param name="live">The session.</param>
    /// <param name="why">Why it is let go, for the log.</param>
    /// <param name="still">Whether that is still so, asked as the release is reserved.</param>
    /// <returns>Whether the release was this call's to do.</returns>
    private async Task<bool> ReleaseDetachedAsync(LiveSession live, string why, Func<bool>? still = null)
    {
        if (!live.TryBeginRelease(still))
        {
            return false;
        }

        try
        {
            try
            {
                // Only once the release is reserved: recorded earlier, it would close a session that a chat takes
                // over in between.
                await RecordItsEndAsync(live).ConfigureAwait(false);
            }
            finally
            {
                await live.TearDownAsync().ConfigureAwait(false);
            }

            SessionToolLog.ReleasedWithoutAClient(_logger, live.Location.FullPath, why);
        }
#pragma warning disable CA1031 // // The child's job still ends its browser when this process ends.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            SessionToolLog.ReleaseFailed(_logger, live.Location.FullPath, failure);
        }
        finally
        {
            _ = _live.TryRemove(new KeyValuePair<string, LiveSession>(live.Location.Key, live));
            live.ReleaseFinished();
        }

        return true;
    }

    /// <summary>
    /// Records how a session that is let go came to its end. Every release does it, because an
    /// opening without a close reads as one that a crash or a kill of BrowserAI ended. What is
    /// recorded already stays.
    /// </summary>
    private Task RecordItsEndAsync(LiveSession live)
    {
        // Nobody asked a browser to close that was up and is not any more. This is recorded as for a session that has a
        // client, for which the wait on the browser says it.
        if (live is { BrowserWasSeenUp: true, BrowserIsOpen: false })
        {
            live.TheBrowserEnded(exitCode: null);
        }

        // The background's own end and not a client that went: an update told the relay to end, or
        // the shutdown has said why it closes.
        return live.Child.ChildHasGone ? live.RecordTheServerEndedAsync()
            : (live.LeftBy?.EndedFor ?? shutdownCause()) is { } ending ? live.RecordTheReleaseAsync(ending, live.LeftBy?.Conversation(), detail: null)
            : live.RecordTheReleaseAsync(SessionCloseCause.Released, live.LeftBy?.Conversation(), "no browser was open");
    }

    /// <summary>
    /// Refuses a call of BrowserAI's own tools, and writes it into the log of the session that is
    /// open in the folder it names, when there is one.
    /// </summary>
    /// <remarks>
    /// For a refusal that comes before the call has claimed a session. A person reads that log to
    /// learn what was tried, so a refused call is in it as every other is.
    /// </remarks>
    /// <param name="tool">The tool.</param>
    /// <param name="arguments">The call's arguments, which may be what is refused.</param>
    /// <param name="refusal">What the caller is told.</param>
    public async Task<ToolOutcome> RefuseAsync(string tool, JsonObject? arguments, string refusal)
    {
        if (NamedBy(arguments) is { } location && _live.TryGetValue(location.Key, out var open))
        {
            var why = Said(arguments, SessionToolSurface.ReasonParameterOf(tool)) ?? string.Empty;

            await RecordTheRefusalAsync(open.Lock, open.Logger, tool, why, refusal).ConfigureAwait(false);
        }

        return new ToolOutcome(refusal, IsError: true);
    }

    /// <summary>The folder a call names, or <c>null</c> when what it names cannot be one.</summary>
    private static SessionPath? NamedBy(JsonObject? arguments)
    {
        try
        {
            return (Said(arguments, SessionToolSurface.SessionParameter) ?? Said(arguments, "directory")) is { } named ? Resolve(named, "directory") : null;
        }
        catch (SessionToolException)
        {
            return null;
        }
    }

    /// <summary>An argument's text, or <c>null</c> when it is missing or is no text.</summary>
    private static string? Said(JsonObject? arguments, string name) =>
        WireJson.TextMember(arguments, name) is { } text && !string.IsNullOrWhiteSpace(text) ? text : null;

    /// <summary>
    /// Writes a refused call into a session's log, whether it was for one of BrowserAI's own tools
    /// or for the browser. The refusal goes out all the same when that fails.
    /// </summary>
    public static async Task RecordTheRefusalAsync(SessionLock session, ILogger logger, string tool, string why, string refusal)
    {
        try
        {
            var row = await session.AppendAsync(tool, why).ConfigureAwait(false);

            await session.SettleAsync(row, SessionStore.Failed, Encoding.UTF8.GetBytes(refusal)).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is SqliteException or ObjectDisposedException)
        {
            ProxyLog.LogEntryRefused(logger, tool, session.Location.FullPath, failure);
        }
    }
}
