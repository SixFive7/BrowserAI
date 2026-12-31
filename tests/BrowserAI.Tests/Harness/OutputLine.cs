// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Tests.Harness;

/// <summary>A line in the running test's output, for a loop of a test's own that asks again.</summary>
/// <remarks>
/// A test that needed many tries is green, so without this nobody sees that it did.
/// </remarks>
internal static class OutputLine
{
    /// <summary>Writes the line. Outside a test it is dropped.</summary>
    public static Task SayAsync(string line) => TestContext.Current?.OutputWriter.WriteLineAsync(line) ?? Task.CompletedTask;
}
