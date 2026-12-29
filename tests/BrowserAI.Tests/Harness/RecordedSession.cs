// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Sessions;
using BrowserAI.Storage;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Reads a session's log as another process does: a read-only open of
/// <c>browserai.data</c>. After a crashed holder that open recovers the write-ahead log and
/// leaves a <c>-shm</c> file, so do not assert on the folder's files after it.
/// </summary>
internal static class RecordedSession
{
    /// <summary>Every row of the session's log, oldest first.</summary>
    public static async Task<IReadOnlyList<SessionLogRow>> LogOfAsync(SessionPath session)
    {
        ArgumentNullException.ThrowIfNull(session);

        await using var store = await SessionStore.OpenForReadingAsync(session.DataFile);

        return await store.LogRowsAsync(0, -1);
    }

    /// <summary>Every row of the session's log, oldest first.</summary>
    public static Task<IReadOnlyList<SessionLogRow>> LogOfAsync(string directory) => LogOfAsync(SessionPath.For(directory));
}
