// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Updates;

namespace BrowserAI.App.Page;

/// <summary>The sessions and the conversations, read one at a time.</summary>
internal sealed partial class PageService
{
    private SessionsSnapshot _snapshot = SessionsSnapshot.Empty;

    /// <summary>
    /// What the watch compares the sessions with, without the names: what it last saw itself, or what the page
    /// shows since a later read. Without the second, a call that ran during that read only would stay on the page.
    /// </summary>
    private string? _sessionsSignature;

    /// <summary>The read of the sessions that runs now, awaited by everyone who asks while it does, or <see langword="null"/>.</summary>
    private TaskCompletionSource? _sessionsRead;

    /// <summary>When the last read of the sessions with their conversations' names began, on the page's clock.</summary>
    private long _namesReadAt;

    /// <summary>Whether the sessions were asked for again while a read of them ran.</summary>
    private bool _sessionsAgain;

    private async Task<SessionsSnapshot?> PeekSessionsAsync()
    {
        try
        {
            return await _sessions.PeekAsync().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A read that failed changes nothing the watch sends; the next second reads again.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            PageServiceLog.SessionsUnpeeked(_logger, failure);
            return null;
        }
    }

    /// <summary>
    /// Reads the sessions with their names and sends every tab what was read. When that takes longer than
    /// <see cref="ProcessBounds.PageReadPatience"/>, the page shows what the background has in memory, with the
    /// names of the last read, until the read is in.
    /// </summary>
    private async Task RefreshSessionsAsync()
    {
        if (await InPatienceAsync(ReadSessionsInTurnAsync()).ConfigureAwait(false)
            || await PeekSessionsAsync().ConfigureAwait(false) is not { } peeked)
        {
            return;
        }

        lock (_gate)
        {
            Show(peeked with { Connections = [.. peeked.Connections.Select(connection => connection with { Conversation = nameIn(_snapshot, connection) })] });
        }

        Push();

        static ConversationName? nameIn(SessionsSnapshot last, ConnectionEntry connection) =>
            last.Connections.FirstOrDefault(other => string.Equals(other.RelayId, connection.RelayId, StringComparison.Ordinal))?.Conversation;
    }

    /// <summary>Takes a reading of the sessions as what the page shows, and as what the watch compares with. Called under the lock.</summary>
    private void Show(SessionsSnapshot read)
    {
        _snapshot = read;
        _sessionsSignature = ConversationsContent.Signature(read, _clock.GetUtcNow());
    }

    /// <summary>
    /// Reads the sessions, or waits for the read that runs and one more after it. With one read at a time, an older
    /// read cannot end last and stay on the page, and a busy file-system thread does not collect a read a second.
    /// It never faults.
    /// </summary>
    private Task ReadSessionsInTurnAsync()
    {
        TaskCompletionSource mine;

        lock (_gate)
        {
            if (_sessionsRead is { } running)
            {
                _sessionsAgain = true;
                return running.Task;
            }

            _sessionsRead = mine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        _ = ReadSessionsAsync(mine);
        return mine.Task;
    }

    private async Task ReadSessionsAsync(TaskCompletionSource mine)
    {
        bool again;

        do
        {
            SessionsSnapshot? read = null;
            PageNote? note = null;

            lock (_gate)
            {
                _namesReadAt = _clock.GetTimestamp();
            }

            try
            {
                read = await _sessions.ReadAsync(CancellationToken.None).ConfigureAwait(false);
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
                _notes[PageKind.Sessions] = note;
                _notes[PageKind.Status] = note;

                again = _sessionsAgain;
                _sessionsAgain = false;
                _sessionsRead = again ? mine : null;
            }

            Push();
        }
        while (again);

        _ = mine.TrySetResult();
    }
}
