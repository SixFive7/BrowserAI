// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

/// <summary>Opens a session whose browser stays open however long the test takes over its next call.</summary>
/// <remarks>
/// BrowserAI closes a browser that no call has named for its idle time, and that time runs on the PC's own clock in the
/// published program. With the usual ten minutes a test that waits longer than that, on a busy PC or for another
/// session, finds its browser closed, and says something else than that. It is for a test that has nothing to say about
/// the idle time.
/// </remarks>
internal static class LongIdle
{
    /// <summary>Four hours, which is longer than every limit of a test together.</summary>
    public const int Minutes = 240;

    /// <summary>
    /// Makes an init or a resume with <see cref="Minutes"/> as its idle time, and once more when it is held back:
    /// BrowserAI does that once with a longer idle time than the usual one.
    /// </summary>
    /// <param name="call">Makes one call of a tool.</param>
    /// <param name="tool">The init or the resume.</param>
    /// <param name="arguments">Its arguments without an idle time.</param>
    /// <returns>The last answer, which the caller judges.</returns>
    public static async Task<JsonObject> OpenAsync(Func<string, JsonObject, Task<JsonObject>> call, string tool, JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(arguments);

        arguments[IdleSetting.ParameterName] = Minutes;

        var answer = await call(tool, arguments.DeepClone().AsObject());

        return (bool?)answer["isError"] is true && ToolCalls.TextOf(answer).StartsWith(SettingsHoldBack.HeldBackOnce, StringComparison.Ordinal)
            ? await call(tool, arguments.DeepClone().AsObject())
            : answer;
    }
}
