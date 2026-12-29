// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;

namespace BrowserAI.Tests.Harness;

/// <summary>Waits until something is so.</summary>
/// <remarks>
/// The limit finds a hang and judges no speed. The project file brings these names into every file, as
/// with <see cref="ToolCalls"/>.
/// </remarks>
internal static class Waits
{
    /// <summary>How long between two looks. A look at a thing of this process costs nothing.</summary>
    private static readonly TimeSpan BetweenTwoLooks = TimeSpan.FromMilliseconds(20);

    /// <summary>Waits until a condition holds, and throws <paramref name="whatWentWrong"/> when it never does.</summary>
    /// <param name="condition">The condition.</param>
    /// <param name="whatWentWrong">What the test says when it never holds.</param>
    /// <param name="patience">The limit, <see cref="TestDefaults.InProcessHang"/> when none is given.</param>
    public static Task WaitUntilAsync(Func<bool> condition, string whatWentWrong, TimeSpan? patience = null) =>
        WaitUntilAsync(() => Task.FromResult(condition()), whatWentWrong, patience);

    /// <inheritdoc cref="WaitUntilAsync(Func{bool}, string, TimeSpan?)"/>
    public static async Task WaitUntilAsync(Func<Task<bool>> condition, string whatWentWrong, TimeSpan? patience = null)
    {
        var waited = Stopwatch.StartNew();

        if (!await WaitForAsync(condition, patience))
        {
            throw new TimeoutException($"{whatWentWrong} -- after {waited.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)} s.");
        }
    }

    /// <summary>Waits until a condition holds, and says whether it did, for a test that asserts on it.</summary>
    /// <param name="condition">The condition.</param>
    /// <param name="patience">The limit, <see cref="TestDefaults.InProcessHang"/> when none is given.</param>
    public static Task<bool> WaitForAsync(Func<bool> condition, TimeSpan? patience = null) =>
        WaitForAsync(() => Task.FromResult(condition()), patience);

    /// <inheritdoc cref="WaitForAsync(Func{bool}, TimeSpan?)"/>
    public static async Task<bool> WaitForAsync(Func<Task<bool>> condition, TimeSpan? patience = null)
    {
        var bound = patience ?? TestDefaults.InProcessHang;
        var waited = Stopwatch.StartNew();

        while (!await condition())
        {
            if (waited.Elapsed > bound)
            {
                return false;
            }

            await Task.Delay(BetweenTwoLooks);
        }

        return true;
    }
}
