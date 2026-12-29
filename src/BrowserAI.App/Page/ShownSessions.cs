// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Updates;
using Microsoft.Extensions.Logging;

namespace BrowserAI.App.Page;

/// <summary>The sessions and the conversations that the page shows, read one at a time and kept until the next read.</summary>
/// <param name="source">The background's sessions and connections.</param>
/// <param name="clock">The page's clock.</param>
/// <param name="patience">How long a page waits for a read.</param>
/// <param name="logger">The page's log.</param>
/// <param name="push">Sends every tab a new state.</param>
internal sealed class ShownSessions(IPageSessions source, TimeProvider clock, PagePatience patience, ILogger logger, Action push)
{
    private readonly Lock _gate = new();
    private readonly OneAtATime _turn = new();

    private SessionsSnapshot _snapshot = SessionsSnapshot.Empty;
    private PageNote? _note;

    /// <summary>
    /// What the watch compares the sessions with, without the names: what it last saw itself, or what the page
    /// shows since a later read. Without the second, a call that ran during that read only would stay on the page.
    /// </summary>
    private string? _signature;

    /// <summary>The read that runs now, or the last one, awaited by everyone who asks while it runs.</summary>
    private Task _read = Task.CompletedTask;

    /// <summary>When the last read of the sessions with their conversations' names began, on the page's clock.</summary>
    private long _namesReadAt;

    /// <summary>What was read last, and the sentence about a read that failed since, or <see langword="null"/>.</summary>
    public (SessionsSnapshot Snapshot, PageNote? Note) Last
    {
        get
        {
            lock (_gate)
            {
                return (_snapshot, _note);
            }
        }
    }

    /// <summary>
    /// Reads the sessions with their names and sends every tab what was read. When that takes longer than
    /// <see cref="ProcessBounds.PageReadPatience"/>, the page shows what the background has in memory, with the
    /// names of the last read, until the read is in.
    /// </summary>
    public async Task RefreshAsync()
    {
        if (await patience.EndsInTimeAsync(ReadInTurnAsync()).ConfigureAwait(false)
            || await PeekAsync().ConfigureAwait(false) is not { } peeked)
        {
            return;
        }

        lock (_gate)
        {
            Show(peeked with { Connections = [.. peeked.Connections.Select(connection => connection with { Conversation = nameIn(_snapshot, connection) })] });
        }

        push();

        static ConversationName? nameIn(SessionsSnapshot last, ConnectionEntry connection) =>
            last.Connections.FirstOrDefault(other => string.Equals(other.RelayId, connection.RelayId, StringComparison.Ordinal))?.Conversation;
    }

    /// <summary>
    /// The watch's look: whether the page has to read the sessions again, and which sessions are held, or
    /// <see langword="null"/> where that could not be read. They are compared without their conversations' names, so
    /// that a second does not read any app's records for them. The names are read again every
    /// <see cref="ProcessBounds.PageNamesInterval"/>, because nothing tells BrowserAI of a new one.
    /// </summary>
    public async Task<(bool ReadAgain, string? Held)> LookAsync()
    {
        var peeked = await PeekAsync().ConfigureAwait(false);
        var signature = peeked is null ? null : ConversationsContent.Signature(peeked, clock.GetUtcNow());
        var held = peeked is null ? null : ConversationsContent.HeldFolders(peeked);

        lock (_gate)
        {
            var changed = signature is not null && !string.Equals(signature, _signature, StringComparison.Ordinal);
            _signature = signature ?? _signature;

            return (changed || clock.GetElapsedTime(_namesReadAt) >= ProcessBounds.PageNamesInterval, held);
        }
    }

    private async Task<SessionsSnapshot?> PeekAsync()
    {
        try
        {
            return await source.PeekAsync().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A read that failed changes nothing the watch sends; the next second reads again.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            PageServiceLog.SessionsUnpeeked(logger, failure);
            return null;
        }
    }

    /// <summary>Takes a reading of the sessions as what the page shows, and as what the watch compares with. Called under the lock.</summary>
    private void Show(SessionsSnapshot read)
    {
        _snapshot = read;
        _signature = ConversationsContent.Signature(read, clock.GetUtcNow());
    }

    /// <summary>
    /// Reads the sessions, or waits for the read that runs and one more after it. With one read at a time, an older
    /// read cannot end last and stay on the page, and a busy file-system thread does not collect a read a second.
    /// It never faults.
    /// </summary>
    private Task ReadInTurnAsync()
    {
        TaskCompletionSource mine;

        lock (_gate)
        {
            if (!_turn.Starts())
            {
                return _read;
            }

            mine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _read = mine.Task;
        }

        _ = ReadAsync(mine);
        return mine.Task;
    }

    private async Task ReadAsync(TaskCompletionSource mine)
    {
        bool again;

        do
        {
            SessionsSnapshot? read = null;
            PageNote? note = null;

            lock (_gate)
            {
                _namesReadAt = clock.GetTimestamp();
            }

            try
            {
                read = await source.ReadAsync(CancellationToken.None).ConfigureAwait(false);
            }
#pragma warning disable CA1031
            catch (Exception failure)
#pragma warning restore CA1031
            {
                note = new PageNote("BrowserAI could not read its conversations and sessions.", failure.Message);
            }

            lock (_gate)
            {
                if (read is not null)
                {
                    Show(read);
                }

                // A read that worked also takes away the sentence of one that failed.
                _note = note;
                again = _turn.RunsAgain();
            }

            push();
        }
        while (again);

        _ = mine.TrySetResult();
    }
}
