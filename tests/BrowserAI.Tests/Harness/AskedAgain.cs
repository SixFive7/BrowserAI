// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A browser tool's answer, asked for again as long as upstream answers with its own action
/// timeout, and what every answer said.
/// </summary>
/// <remarks>
/// Upstream gives a screenshot <c>SessionTimes.ActionLimit</c>, which a very busy machine can still use
/// up. The answer is then upstream's <c>TimeoutError</c>, and the next screenshot is whole. Any
/// other error counts on the first ask. How to check it again is in
/// <c>internals/facts/playwright.md</c>.
/// </remarks>
/// <param name="Envelope">The last answer, which is the one that counts.</param>
/// <param name="Said">What every answer said, in order, for a failure message.</param>
internal sealed partial record AskedAgain(JsonObject Envelope, string Said)
{
    /// <summary>
    /// The result of the last answer. An answer with an error of the protocol has none, and then the failure says what
    /// every answer said.
    /// </summary>
    public JsonObject Result => Envelope["result"] as JsonObject
        ?? throw new InvalidOperationException($"The answer has no result.{Environment.NewLine}{Said}");

    /// <summary>
    /// Asks until the answer is not upstream's action timeout, or until the hang detector runs out.
    /// </summary>
    public static async Task<AskedAgain> WhileUpstreamsTimeRunsOutAsync(string tool, Func<Task<JsonObject>> ask)
    {
        ArgumentNullException.ThrowIfNull(ask);

        var answers = new List<string>();
        var asking = Stopwatch.StartNew();

        while (true)
        {
            var asked = Stopwatch.StartNew();
            var envelope = await ask();
            var took = asked.Elapsed;
            var timedOut = IsUpstreamsActionTimeout(envelope);
            var again = timedOut && asking.Elapsed <= TestDefaults.ProcessHang;

            answers.Add(SaidIn(envelope, took));

            // Written on every run and not only on a failure, so that a report shows how close this
            // call came to the limit.
            await (TestContext.Current?.OutputWriter.WriteLineAsync($"{tool} answered in {took.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture)} ms{(timedOut ? $", with upstream's action timeout, {(again ? "so it is asked for again" : "and the time for asking again is over")}" : string.Empty)}") ?? Task.CompletedTask);

            if (!again)
            {
                return new AskedAgain(
                    envelope,
                    string.Join(Environment.NewLine, answers.Select((answer, index) => $"answer {(index + 1).ToString(CultureInfo.InvariantCulture)} of {answers.Count.ToString(CultureInfo.InvariantCulture)}, {answer}")));
            }

            Patience.AskedAgain(tool, SessionTimes.ActionLimit);
        }
    }

    /// <summary>
    /// What an answer said, for a failure message: its text, or the whole envelope when it has no
    /// result, and how long it took.
    /// </summary>
    public static string SaidIn(JsonObject envelope, TimeSpan took)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        return $"answered after {took.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)} s: "
            + (envelope["result"] is JsonObject result ? LinesOf(result) : envelope.ToJsonString());
    }

    /// <summary>Whether an answer is upstream's own action timeout.</summary>
    /// <remarks>
    /// Held to upstream's real text by
    /// <c>FirefoxSessionTests.AFirefoxScreenshotThatOutlastsUpstreamsActionTimeoutIsAnsweredWithItAndTheNextIsWhole</c>,
    /// so a text that upstream changes fails there.
    /// </remarks>
    public static bool IsUpstreamsActionTimeout(JsonObject envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        return envelope["result"] is JsonObject result
            && (bool?)result["isError"] is true
            && UpstreamsActionTimeout().IsMatch(LinesOf(result));
    }

    /// <summary>
    /// Whether an answer says that the page went on to another address while it was asked. Nothing is wrong with such a
    /// page, and the same question gets an answer once the page is there.
    /// </summary>
    public static bool ThePageWentOn(JsonObject result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return (bool?)result["isError"] is true && LinesOf(result).Contains("Execution context was destroyed", StringComparison.Ordinal);
    }

    /// <summary>
    /// Upstream's words for an action that ran past its time, as @playwright/mcp 0.0.88 says them.
    /// </summary>
    [GeneratedRegex(@"TimeoutError: browserBackend\.callTool: Timeout \d+ms exceeded\.")]
    private static partial Regex UpstreamsActionTimeout();
}
