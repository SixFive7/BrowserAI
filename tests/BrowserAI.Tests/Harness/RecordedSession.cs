// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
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

    /// <summary>The last row a session logged for one tool, once it is no longer in flight: a row gets its outcome after the answer has gone out.</summary>
    public static async Task<SessionLogRow> SettledRowAsync(string directory, string tool)
    {
        var waited = Stopwatch.StartNew();

        while (true)
        {
            if ((await LogOfAsync(directory)).LastOrDefault(entry => entry.Tool == tool) is { Outcome: not SessionStore.InFlight } row)
            {
                Patience.WaitedFor($"the outcome of '{tool}' in the session's log", waited.Elapsed);
                return row;
            }

            if (waited.Elapsed > TestDefaults.InProcessHang)
            {
                throw new TimeoutException($"The row for '{tool}' never settled, so its outcome would be about a call that never came back. {Patience.RanOut($"the outcome of '{tool}' in the session's log", waited.Elapsed, TestDefaults.InProcessHang)}.");
            }

            await Task.Delay(10);
        }
    }
}
