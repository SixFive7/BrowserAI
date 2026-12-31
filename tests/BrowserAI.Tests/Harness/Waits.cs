// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace BrowserAI.Tests.Harness;

/// <summary>Waits until something is so.</summary>
/// <remarks>
/// The limit finds a hang and judges no speed. How long each wait took goes to <see cref="Patience"/>, with
/// the condition and its place as the compiler hands them over. The project file brings these names into
/// every file, as with <see cref="ToolCalls"/>. A helper that hands its caller's condition on hands the
/// last three arguments on as well, or every wait through it stands under the helper's own line.
/// </remarks>
internal static class Waits
{
    /// <summary>How long between two looks. A look at a thing of this process costs nothing.</summary>
    private static readonly TimeSpan BetweenTwoLooks = TimeSpan.FromMilliseconds(20);

    /// <summary>Waits until a condition holds, and throws <paramref name="whatWentWrong"/> when it never does.</summary>
    /// <param name="condition">The condition.</param>
    /// <param name="whatWentWrong">What the test says when it never holds.</param>
    /// <param name="patience">The limit, <see cref="TestDefaults.InProcessHang"/> when none is given.</param>
    /// <param name="what">The condition as it stands in the code.</param>
    /// <param name="file">The file that waits.</param>
    /// <param name="line">Its line.</param>
    public static Task WaitUntilAsync(
        Func<bool> condition,
        string whatWentWrong,
        TimeSpan? patience = null,
        [CallerArgumentExpression(nameof(condition))] string what = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0) =>
        WaitUntilAsync(() => Task.FromResult(condition()), whatWentWrong, patience, what, file, line);

    /// <inheritdoc cref="WaitUntilAsync(Func{bool}, string, TimeSpan?, string, string, int)"/>
    public static async Task WaitUntilAsync(
        Func<Task<bool>> condition,
        string whatWentWrong,
        TimeSpan? patience = null,
        [CallerArgumentExpression(nameof(condition))] string what = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
    {
        if (await RunOutAsync(condition, patience, what, file, line) is { } ranOut)
        {
            throw new TimeoutException($"{whatWentWrong} -- {ranOut}.");
        }
    }

    /// <summary>
    /// Waits until a condition holds, and says whether it did, for a test that asserts on it. When it never
    /// held, the test's output says what was waited for, where and how long.
    /// </summary>
    /// <param name="condition">The condition.</param>
    /// <param name="patience">The limit, <see cref="TestDefaults.InProcessHang"/> when none is given.</param>
    /// <param name="what">The condition as it stands in the code.</param>
    /// <param name="file">The file that waits.</param>
    /// <param name="line">Its line.</param>
    public static Task<bool> WaitForAsync(
        Func<bool> condition,
        TimeSpan? patience = null,
        [CallerArgumentExpression(nameof(condition))] string what = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0) =>
        WaitForAsync(() => Task.FromResult(condition()), patience, what, file, line);

    /// <inheritdoc cref="WaitForAsync(Func{bool}, TimeSpan?, string, string, int)"/>
    public static async Task<bool> WaitForAsync(
        Func<Task<bool>> condition,
        TimeSpan? patience = null,
        [CallerArgumentExpression(nameof(condition))] string what = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0) =>
        await RunOutAsync(condition, patience, what, file, line) is null;

    /// <summary>The one loop. <see langword="null"/> when the condition held, and otherwise the sentence that says it never did.</summary>
    private static async Task<string?> RunOutAsync(Func<Task<bool>> condition, TimeSpan? patience, string what, string file, int line)
    {
        var bound = patience ?? TestDefaults.InProcessHang;
        var waited = Stopwatch.StartNew();

        while (!await condition())
        {
            if (waited.Elapsed > bound)
            {
                return Patience.RanOut(what, waited.Elapsed, bound, file, line);
            }

            await Task.Delay(BetweenTwoLooks);
        }

        Patience.WaitedFor(what, waited.Elapsed, file, line);
        return null;
    }
}
