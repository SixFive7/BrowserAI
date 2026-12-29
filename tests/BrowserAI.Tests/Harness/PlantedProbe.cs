// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Interop;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A copy of <c>BrowserAI.TestProbe.exe</c> at an image path of the test's own, because the
/// stray sweep matches on the full image path and nothing else. Unlike
/// <see cref="PlantedProcess"/>'s <c>cmd.exe</c>, the probe can publish a
/// <c>Chrome_MessageWindow</c>.
/// </summary>
/// <remarks>
/// The whole output directory is copied: the probe is a framework-dependent apphost, and a
/// lone <c>.exe</c> dies at once without its <c>.dll</c> and <c>runtimeconfig.json</c>. One
/// copy is shared, so the tests that use it may not run at the same time.
/// </remarks>
internal static class PlantedProbe
{
    private static readonly Lazy<Task<string>> Planted = new(PlantAsync, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// The planted executable, copied on first use. Nothing else on the machine runs this path,
    /// so a test may name it as a provisioned browser and end what it finds there.
    /// </summary>
    public static Task<string> ExecutablePathAsync() => Planted.Value;

    /// <summary>
    /// Starts a planted probe that publishes one message-only window and stays alive. It
    /// returns the probe's own report. With <paramref name="suppress"/> the window does not
    /// answer <c>WM_GETTEXT</c>.
    /// </summary>
    public static async Task<JsonNode> PublishWindowAsync(
        JobObjectScope scope,
        string workingDirectory,
        string className,
        string title,
        bool suppress = false) =>
        await PublishWindowAsync(scope, await ExecutablePathAsync(), workingDirectory, className, title, suppress);

    /// <summary>The same, from an image path of the caller's.</summary>
    public static async Task<JsonNode> PublishWindowAsync(
        JobObjectScope scope,
        string executablePath,
        string workingDirectory,
        string className,
        string title,
        bool suppress = false)
    {
        ArgumentNullException.ThrowIfNull(scope);

        _ = Directory.CreateDirectory(workingDirectory);
        var report = Path.Combine(workingDirectory, $"window-{Guid.NewGuid():N}.json");

        _ = await scope.LaunchAsync(
            executablePath,
            workingDirectory,
            "window",
            className,
            title,
            report,
            suppress ? "suppress" : "answer");

        var published = await ProbeReport.ReadAsync(report, TestDefaults.ProcessHang).ConfigureAwait(false);

        return (string?)published["error"] is { } failure
            ? throw new InvalidOperationException($"The window probe could not publish '{title}': {failure}")
            : published;
    }

    /// <summary>
    /// Waits until the product's own scan sees the process. <c>CreateProcessW</c> returns before
    /// a scan can see it, and without this wait a test that a sweep left something alone could
    /// pass because the sweep never saw it.
    /// </summary>
    public static async Task WaitUntilDetectableAsync(IReadOnlyCollection<string> images, int processId)
    {
        var deadline = DateTime.UtcNow + TestDefaults.ProcessHang;

        while (DateTime.UtcNow < deadline)
        {
            using (var scan = BrowserProcesses.ScanFor(images))
            {
                if (scan.Candidates.Any(candidate => candidate.ProcessId == processId))
                {
                    return;
                }
            }

            await Task.Delay(25).ConfigureAwait(false);
        }

        throw new InvalidOperationException(
            $"Process {processId} never became visible to the product's own detection under {string.Join(", ", images)}. "
            + "Without it, a test about what the sweep does would be asserting against an empty answer.");
    }

    private static async Task<string> PlantAsync()
    {
        var source = ProbeOutputDirectory();
        var target = Path.Combine(await ScratchRoot.PathAsync(), "planted-probe");

        _ = Directory.CreateDirectory(target);

        foreach (var file in Directory.EnumerateFiles(source))
        {
            await TestFiles.CopyAsync(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        }

        var planted = Path.Combine(target, "BrowserAI.TestProbe.exe");

        return File.Exists(planted)
            ? planted
            : throw new InvalidOperationException($"'{source}' was copied to '{target}' and produced no probe executable.");
    }

    /// <summary>
    /// The probe project's own build output. The test host's directory holds the probe too, with
    /// tens of megabytes it never loads.
    /// </summary>
    private static string ProbeOutputDirectory()
    {
        var host = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var framework = host.Name;
        var configuration = host.Parent?.Name
            ?? throw new InvalidOperationException($"'{host.FullName}' has no configuration directory above it.");

        var probe = Path.Combine(
            RepositoryLayout.Root.FullName,
            "tests",
            "BrowserAI.TestProbe",
            "bin",
            configuration,
            framework);

        return Directory.Exists(probe)
            ? probe
            : throw new InvalidOperationException($"'{probe}' does not exist, so the probe cannot be planted at an image path of the test's choosing.");
    }
}
