// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.TestProbe;

/// <summary>
/// A Chromium that is asked for its user agent, as an arm wants it to answer: with the text
/// of a file beside it, or never while there is no such file.
/// </summary>
/// <remarks>
/// <b>Added 2026-12-26</b>, for an ask that runs out of time, which a real browser cannot be
/// made to do without loading the machine.
/// </remarks>
internal static class UserAgentStandIn
{
    /// <summary>Answers the ask, when there is an answer.</summary>
    /// <returns>Zero once it answered. Never, while there is nothing to answer with.</returns>
    public static async Task<int> AnswerAsync()
    {
        var answer = Path.Combine(AppContext.BaseDirectory, "answer.txt");

        if (!File.Exists(answer))
        {
            await Task.Delay(Timeout.InfiniteTimeSpan);
        }

        await Console.Out.WriteAsync($"<html><head></head><body>{await File.ReadAllTextAsync(answer)}</body></html>\n");
        return 0;
    }
}
