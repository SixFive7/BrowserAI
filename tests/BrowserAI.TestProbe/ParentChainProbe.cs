// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Interop;

namespace BrowserAI.TestProbe;

/// <summary>
/// A middle process that starts a leaf and waits, and a leaf that reads its parent and its parent's parent
/// the way the relay does.
/// </summary>
/// <remarks>
/// In a VS Code tab the window's extension host starts Claude Code, which starts the relay. Here the test
/// host, the middle and the leaf take those places, so every process the leaf reads is alive and the test
/// knows its pid and creation time.
/// </remarks>
internal static class ParentChainProbe
{
    /// <summary>Writes its own pid and creation time beside the report, starts the leaf, and waits for it.</summary>
    public static async Task<int> MiddleAsync(string reportPath)
    {
        await WriteAsync(reportPath + ".middle", new JsonObject
        {
            ["pid"] = Environment.ProcessId,
            ["created"] = ProcessLiveness.CreationTimeOfThisProcess().ToString(CultureInfo.InvariantCulture),
        });

        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.CurrentDirectory,
        };

        start.ArgumentList.Add("parent-chain");
        start.ArgumentList.Add(reportPath);

        using var leaf = Process.Start(start) ?? throw new InvalidOperationException("The leaf did not start.");

        await leaf.WaitForExitAsync();
        return leaf.ExitCode;
    }

    /// <summary>Reads its parent as the relay does, and writes what it read.</summary>
    public static async Task<int> LeafAsync(string reportPath)
    {
        var reading = ProcessLiveness.ReadParent();

        await WriteAsync(reportPath, new JsonObject
        {
            ["read"] = reading is not null,
            ["pid"] = reading?.ProcessId,
            ["created"] = reading?.CreatedFileTime.ToString(CultureInfo.InvariantCulture),
            ["commandLine"] = reading?.CommandLine,
            ["parentPid"] = reading?.Parent?.ProcessId,
            ["parentCreated"] = reading?.Parent?.CreatedFileTime.ToString(CultureInfo.InvariantCulture),
        });

        return 0;
    }

    /// <summary>Writes a report whole or not at all: to a name beside it, then moved into place.</summary>
    private static async Task WriteAsync(string path, JsonObject report)
    {
        var partial = path + ".partial";

        await File.WriteAllTextAsync(partial, report.ToJsonString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(partial, path, overwrite: true);
    }
}
