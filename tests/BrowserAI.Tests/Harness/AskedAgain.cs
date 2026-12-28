// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A call of a browser tool that is asked for again as long as upstream answers it with its own
/// action timeout, and what every one of those answers said.
/// </summary>
/// <remarks>
/// <para>
/// <b>The maintainer's 171 of 2026-10-14</b>: a screenshot waits the 5,000 ms upstream gives an
/// action, which BrowserAI does not set, and a full run's load can spend them. The answer is then
/// upstream's <c>TimeoutError</c>, which is true, and the session's next screenshot is whole
/// (<see href="../../../internals/kb/playwright/tools-and-artifacts.md#a-firefox-screenshot-has-upstreams-five-seconds-and-a-loaded-machine-can-spend-most-of-them----measured-2026-10-14">kb</see>).
/// </para>
/// <para>
/// <b>Here since 2026-12-26 (previously in <see cref="FirefoxSessionTests"/>, for its front-door arm
/// alone)</b>, when <c>FileAccessRootTests.AWriteOutsideTheSessionIsRefusedAndOneInsideItLands</c>, whose
/// screenshot is a Chromium's, met the same answer in a full run. Every arm that needs a real browser's
/// screenshot asks through here. Any other error is the answer the arm judges, on its first ask.
/// </para>
/// </remarks>
/// <param name="Envelope">The last answer, which is the one the arm judges.</param>
/// <param name="Said">What every answer said, in order, for a failure message.</param>
internal sealed partial record AskedAgain(JsonObject Envelope, string Said)
{
    /// <summary>Asks, and asks again while the answer is upstream's action timeout and the hang detector has not run out.</summary>
    /// <param name="tool">The tool's name, for the arm's output.</param>
    /// <param name="ask">Makes the call once and answers its envelope.</param>
    /// <returns>The last answer, with what each said.</returns>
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

            answers.Add(SaidIn(envelope, took));

            // On every run and not only on a red: upstream gives the call its action timeout, and a
            // gate's report then says how close this one came to it under the gate's own load.
            await (TestContext.Current?.OutputWriter.WriteLineAsync($"{tool} answered in {took.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture)} ms{(timedOut ? ", with upstream's action timeout, so it is asked for again" : string.Empty)}") ?? Task.CompletedTask);

            if (!timedOut || asking.Elapsed > TestDefaults.ProcessHang)
            {
                return new AskedAgain(
                    envelope,
                    string.Join(Environment.NewLine, answers.Select((answer, index) => $"answer {(index + 1).ToString(CultureInfo.InvariantCulture)} of {answers.Count.ToString(CultureInfo.InvariantCulture)}, {answer}")));
            }
        }
    }

    /// <summary>
    /// What a <c>tools/call</c> envelope said, for a failure message: its text, or the
    /// whole envelope when it carries no result, and how long the call took.
    /// </summary>
    /// <param name="envelope">The response envelope.</param>
    /// <param name="took">How long the call took to be answered.</param>
    /// <returns>The sentence.</returns>
    public static string SaidIn(JsonObject envelope, TimeSpan took)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        return $"answered after {took.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)} s: "
            + (envelope["result"] is JsonObject result ? TextOf(result) : envelope.ToJsonString());
    }

    /// <summary>
    /// Whether a <c>tools/call</c> envelope is upstream's own action timeout: an error
    /// whose text names Playwright's <c>TimeoutError</c> of an action that ran past its
    /// time.
    /// </summary>
    /// <remarks>
    /// <b>Held to upstream's real text on every run</b> by
    /// <c>FirefoxSessionTests.AFirefoxScreenshotThatOutlastsUpstreamsActionTimeoutIsAnsweredWithItAndTheNextIsWhole</c>,
    /// which provokes the timeout with the browser suspended, so a text upstream changes
    /// is a red there and never a screenshot an arm stops asking for again.
    /// </remarks>
    /// <param name="envelope">The response envelope.</param>
    /// <returns>Whether it is that timeout.</returns>
    public static bool IsUpstreamsActionTimeout(JsonObject envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        return envelope["result"] is JsonObject result
            && (bool?)result["isError"] is true
            && UpstreamsActionTimeout().IsMatch(TextOf(result));
    }

    private static string TextOf(JsonObject result) =>
        string.Join('\n', (result["content"]?.AsArray() ?? []).Where(static block => (string?)block!["type"] is "text").Select(static block => (string?)block!["text"] ?? string.Empty));

    /// <summary>Upstream's own words for an action that ran past its time, as 0.0.83 answers a screenshot with them.</summary>
    [GeneratedRegex(@"TimeoutError: browserBackend\.callTool: Timeout \d+ms exceeded\.")]
    private static partial Regex UpstreamsActionTimeout();
}
