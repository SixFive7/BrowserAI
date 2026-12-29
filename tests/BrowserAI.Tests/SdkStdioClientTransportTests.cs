// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Tests.Harness;
using ModelContextProtocol.Client;

namespace BrowserAI.Tests;

/// <summary>
/// Whether the MCP SDK's own stdio client transport still puts <c>cmd.exe</c> between a client and
/// its child.
/// </summary>
/// <remarks>
/// That is why BrowserAI has a client transport of its own: the shell in between breaks arguments
/// and hides the child. A failure here means that the SDK has stopped doing it. It is no bug in
/// BrowserAI, and the transport can stay. Correct the reason that is written down for it
/// (<c>internals/kb/re-verification.md</c>).
/// </remarks>
internal sealed class SdkStdioClientTransportTests
{
    [Test]
    public async Task TheSdkTransportStillPutsCmdExeBetweenUsAndTheChild()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sdk-cmd-wrapping");

        var reportPath = Path.Combine(scratch.Path, "report.json");
        var framePath = Path.Combine(scratch.Path, "frames.jsonl");

        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Command = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe"),
            Arguments = ["transport-child", reportPath, "0", framePath],
            WorkingDirectory = scratch.Path,
        });

        var session = await transport.ConnectAsync();

        try
        {
            var childProcessId = await WaitForReportedProcessIdAsync(reportPath);

            // The child is real, it started, and it answered. Its parent is a shell that BrowserAI never
            // asked for.
            await Assert.That(ParentProcess.IdOf(childProcessId)).IsNotEqualTo(Environment.ProcessId);
            await Assert.That(ParentProcess.ParentImageNameOf(childProcessId)).IsEqualTo("cmd");
        }
        finally
        {
            await session.DisposeAsync();
        }
    }

    private static async Task<int> WaitForReportedProcessIdAsync(string reportPath)
    {
        for (var attempt = 0; attempt < 1200; attempt++)
        {
            if (File.Exists(reportPath))
            {
                try
                {
                    if (JsonNode.Parse(await File.ReadAllTextAsync(reportPath)) is JsonObject report)
                    {
                        return (int)report["pid"]!;
                    }
                }
                catch (Exception exception) when (exception is System.Text.Json.JsonException or IOException)
                {
                    // Caught mid-write; retried, not failed.
                }
            }

            await Task.Delay(25);
        }

        throw new TimeoutException($"The probe child never wrote '{reportPath}'.");
    }
}
