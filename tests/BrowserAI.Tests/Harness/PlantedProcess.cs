// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using BrowserAI.Interop;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A real, long-lived process whose image path is inside a directory of the test's choice,
/// for the checks that ask whether something runs out of BrowserAI's browsers root.
/// </summary>
/// <remarks>
/// It plants <c>cmd.exe</c>, which loads only System32 DLLs. A lone copy of
/// <c>BrowserAI.TestProbe.exe</c> dies at once, because a framework-dependent apphost needs
/// the files beside it. Without arguments <c>cmd.exe</c> reads its stdin, and
/// <see cref="JobObjectScope"/> holds the other end of that pipe, so it stays alive.
/// </remarks>
internal static class PlantedProcess
{
    /// <summary>
    /// Plants an image in <paramref name="directory"/>, starts it, and waits until the product
    /// sees it under <paramref name="root"/>. Without the wait a tool that deletes browser trees
    /// could be asked to act on "nothing is running".
    /// </summary>
    public static async Task<(LaunchedProcess Process, string ImagePath)> StartInAsync(
        JobObjectScope scope,
        string directory,
        string root)
    {
        var planted = Path.Combine(directory, "planted-process.exe");

        return (await StartAsync(scope, planted, root), planted);
    }

    /// <summary>The same at one path, its file name included.</summary>
    public static Task<LaunchedProcess> StartAtAsync(JobObjectScope scope, string planted) =>
        StartAsync(scope, planted, Path.GetDirectoryName(planted)!);

    private static async Task<LaunchedProcess> StartAsync(JobObjectScope scope, string planted, string root)
    {
        ArgumentNullException.ThrowIfNull(scope);

        var directory = Path.GetDirectoryName(planted)!;

        _ = Directory.CreateDirectory(directory);
        await TestFiles.CopyAsync(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"), planted, overwrite: true);

        var process = await scope.LaunchAsync(planted, directory);
        var waited = Stopwatch.StartNew();

        while (BrowserProcesses.RunningFrom(root).All(entry => entry.ProcessId != process.Id))
        {
            if (waited.Elapsed > TestDefaults.ProcessHang)
            {
                throw new InvalidOperationException(
                    $"The process planted at '{planted}' (pid {process.Id}) was never visible under '{root}' after {waited.Elapsed.TotalSeconds:F1} s. "
                    + "Without it this test would ask a tool that deletes browser trees to act on an empty answer.");
            }

            await Task.Delay(25).ConfigureAwait(false);
        }

        return process;
    }

    /// <summary>
    /// Plants an image and creates a process of it that never runs, which is what a start that
    /// is cut off leaves. A reading that takes the path out of the process's own memory misses
    /// it, because the process has not filled that in. One suspended after it ran would not do.
    /// </summary>
    /// <remarks>
    /// The scope's job holds it as the child of <c>BrowserAI.TestProbe.exe launch-suspended</c>,
    /// which has exited when this returns.
    /// </remarks>
    public static async Task<(int ProcessId, string ImagePath)> CreateSuspendedInAsync(JobObjectScope scope, string directory)
    {
        ArgumentNullException.ThrowIfNull(scope);

        var planted = Path.Combine(directory, "suspended-process.exe");
        var report = Path.Combine(directory, "suspended-process.txt");

        _ = Directory.CreateDirectory(directory);
        await TestFiles.CopyAsync(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"), planted, overwrite: true);

        var launcher = await scope.LaunchAsync(Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe"), directory, "launch-suspended", planted, report);
        var exited = await launcher.WaitForExitAsync(TestDefaults.ProcessHang);
        var said = File.Exists(report) ? await File.ReadAllTextAsync(report) : "<no report>";

        return exited && int.TryParse(said.Split(' ')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var processId)
            ? (processId, planted)
            : throw new InvalidOperationException($"The launcher probe reported '{said}' for '{planted}'. It said: {await scope.SaidByAsync(launcher.Id)}");
    }
}
