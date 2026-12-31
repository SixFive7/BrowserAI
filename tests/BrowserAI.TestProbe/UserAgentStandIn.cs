// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.TestProbe;

/// <summary>
/// Stands in for a Chromium that is asked for its user agent: it answers with the text of a file beside it,
/// and waits for as long as there is no such file. A real browser cannot be made to run out of time on order.
/// </summary>
internal static class UserAgentStandIn
{
    public static async Task<int> AnswerAsync()
    {
        var answer = Path.Combine(AppContext.BaseDirectory, "answer.txt");
        string? text = null;

        while (text is null)
        {
            try
            {
                text = await File.ReadAllTextAsync(answer);
            }
            catch (IOException)
            {
                // Not there yet, or the test is still writing it.
                await Task.Delay(20);
            }
        }

        await Console.Out.WriteAsync($"<html><head></head><body>{text}</body></html>\n");
        return 0;
    }
}
