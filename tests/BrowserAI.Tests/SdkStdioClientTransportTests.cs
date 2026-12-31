// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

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
/// (<c>internals/facts/mcp.md</c>).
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
            var childProcessId = (int)(await ProbeReport.ReadAsync(reportPath, TestDefaults.ProcessHang))["pid"]!;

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
}
