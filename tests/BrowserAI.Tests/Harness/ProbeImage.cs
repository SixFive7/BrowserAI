// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The suite's probe copied into a directory of the test's choice, so that a process of it
/// has its image under a root the product verifies.
/// </summary>
/// <remarks>
/// A lone <c>.exe</c> dies at once, because it is a framework-dependent apphost, so this
/// copies every file the probe's own <c>.deps.json</c> names. A list written here would miss
/// a reference the probe gains later.
/// </remarks>
internal static class ProbeImage
{
    public const string Name = "BrowserAI.TestProbe";

    public static async Task<string> CopyIntoAsync(string directory)
    {
        var source = AppContext.BaseDirectory;

        _ = Directory.CreateDirectory(directory);

        foreach (var file in new[] { Name + ".exe", Name + ".dll", Name + ".runtimeconfig.json", Name + ".deps.json" })
        {
            await TestFiles.CopyAsync(Path.Combine(source, file), Path.Combine(directory, file), overwrite: true);
        }

        using var manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(source, Name + ".deps.json")));

        foreach (var target in manifest.RootElement.GetProperty("targets").EnumerateObject())
        {
            foreach (var library in target.Value.EnumerateObject())
            {
                if (library.Value.TryGetProperty("runtime", out var runtime))
                {
                    foreach (var asset in runtime.EnumerateObject())
                    {
                        var leaf = Path.GetFileName(asset.Name);
                        await TestFiles.CopyAsync(Path.Combine(source, leaf), Path.Combine(directory, leaf), overwrite: true);
                    }
                }

                if (library.Value.TryGetProperty("runtimeTargets", out var native))
                {
                    foreach (var asset in native.EnumerateObject())
                    {
                        var relative = asset.Name.Replace('/', Path.DirectorySeparatorChar);

                        if (!relative.StartsWith(Path.Combine("runtimes", "win"), StringComparison.OrdinalIgnoreCase)
                            || !File.Exists(Path.Combine(source, relative)))
                        {
                            continue;
                        }

                        var copy = Path.Combine(directory, relative);
                        _ = Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                        await TestFiles.CopyAsync(Path.Combine(source, relative), copy, overwrite: true);
                    }
                }
            }
        }

        return Path.Combine(directory, Name + ".exe");
    }
}
