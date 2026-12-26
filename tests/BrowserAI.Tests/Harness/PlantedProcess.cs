// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using BrowserAI.Interop;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A real, long-lived process whose <b>image path</b> is inside a directory the
/// test chooses -- which is the only way to provoke the checks that ask whether
/// something is running out of BrowserAI's browsers root.
/// </summary>
/// <remarks>
/// <para>
/// <b>It plants <c>cmd.exe</c>, and the choice is forced, not
/// arbitrary.</b> The obvious candidate was this suite's own
/// <c>BrowserAI.TestProbe.exe</c>, and copying it does not work: it is a
/// framework-dependent apphost, so a lone <c>.exe</c> in a strange directory
/// fails to find its <c>.dll</c>, its <c>runtimeconfig.json</c> and its
/// dependency closure, and dies immediately. That failure is silent from the
/// outside -- the launch succeeds, the process is gone before anything looks --
/// and it made a tool that <i>deletes browser trees</i> act on an empty answer.
/// Observed twice on 2026-08-16 before the wait below existed.
/// </para>
/// <para>
/// <c>cmd.exe</c> is self-contained in the sense that matters: it loads only
/// System32 DLLs, which resolve by absolute path and not beside the image.
/// With <b>no arguments</b> it reads its stdin forever, and
/// <see cref="JobObjectScope"/> holds the write end of that pipe for the scope's
/// life -- so it stays alive without a busy loop, a timer or a script.
/// <c>node.exe</c> from the payload would work equally well and was rejected for
/// one reason: it is 88 MB to copy, and it is absent on a clean clone, which
/// would make the error catalogue's census depend on whether somebody had run
/// the payload build.
/// </para>
/// <para>
/// <b>The wait is not optional.</b> <c>CreateProcessW</c> returns as soon as the
/// process object exists, and a snapshot taken in that instant can legitimately
/// miss it. A test that skipped the wait would ask a destructive tool to act on
/// "nothing is running", which is the one wrong answer that cannot be undone.
/// </para>
/// </remarks>
internal static class PlantedProcess
{
    /// <summary>
    /// Copies a runnable image into <paramref name="directory"/>, starts it, and
    /// waits until the product's own enumeration can see it.
    /// </summary>
    /// <param name="scope">The job that owns it, so a failed assertion cannot leak it.</param>
    /// <param name="directory">Where to plant it. Created if absent.</param>
    /// <param name="root">
    /// The root the caller is going to ask about, which is what the wait watches.
    /// Usually the browsers root or the browser's own directory.
    /// </param>
    /// <returns>The running process and where its image was planted.</returns>
    /// <exception cref="InvalidOperationException">It never became visible.</exception>
    public static async Task<(LaunchedProcess Process, string ImagePath)> StartInAsync(
        JobObjectScope scope,
        string directory,
        string root)
    {
        var planted = Path.Combine(directory, "planted-process.exe");

        return (await StartAsync(scope, planted, root), planted);
    }

    /// <summary>Copies a runnable image to one path, starts it, and waits until the product's own enumeration can see it.</summary>
    /// <param name="scope">The scope whose job ends it.</param>
    /// <param name="planted">Where the image goes, its file name included.</param>
    /// <returns>The running process.</returns>
    /// <exception cref="InvalidOperationException">It never became visible.</exception>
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
    /// Copies a runnable image into <paramref name="directory"/> and creates a process of it
    /// that never runs: its main thread waits for a resume that does not come.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>What a start that is cut off leaves</b>, and what a reading of processes misses when
    /// it takes the path out of the process's own memory, which such a process has not filled
    /// in. A process suspended after it ran keeps its path there, so it would not do.
    /// </para>
    /// <para>
    /// <b>The scope's job holds it</b>, as the child of <c>BrowserAI.TestProbe.exe
    /// launch-suspended</c>, which has exited by the time this returns.
    /// </para>
    /// </remarks>
    /// <param name="scope">The scope whose job ends it.</param>
    /// <param name="directory">The folder its image is planted in.</param>
    /// <returns>Its pid and where its image was planted.</returns>
    /// <exception cref="InvalidOperationException">It was not created.</exception>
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
