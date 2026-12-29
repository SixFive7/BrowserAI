// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.TestProbe;

/// <summary>
/// Stands in for a Chromium that is asked for its user agent: it answers with the text of a file beside it,
/// or never while there is no such file. A real browser cannot be made to run out of time on order.
/// </summary>
internal static class UserAgentStandIn
{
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
