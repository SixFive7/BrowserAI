// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// One <c>BrowserAI.TestProbe transport-child</c> behind a real
/// <see cref="DirectStdioClientTransport"/>, with the report it wrote about itself.
/// </summary>
internal sealed class ProbeChild : IAsyncDisposable
{
    private static readonly string ProbePath = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");

    private static readonly TimeSpan Patience = TestDefaults.ProcessHang;

    private readonly ScratchDirectory _scratch;
    private readonly string _framePath;

    private ProbeChild(ScratchDirectory scratch, ChildProcessSession session, JsonObject report, string framePath)
    {
        _scratch = scratch;
        _framePath = framePath;
        Session = session;
        Report = report;
    }

    public ChildProcessSession Session { get; }

    /// <summary>The folder that the transport was told to start the child in.</summary>
    public string WorkingDirectory => _scratch.Path;

    /// <summary>What the child said about itself once it was running.</summary>
    public JsonObject Report { get; }

    public int ReportedProcessId => (int)Report["pid"]!;

    /// <summary>The environment block the child was handed.</summary>
    public IReadOnlyDictionary<string, string> Environment =>
        Report["environment"]!.AsObject().ToDictionary(
            entry => entry.Key,
            entry => entry.Value!.GetValue<string>(),
            StringComparer.OrdinalIgnoreCase);

    /// <summary>Every frame the child received, byte for byte.</summary>
    public async Task<byte[]> ReceivedFrameBytesAsync()
    {
        await using var stream = new FileStream(_framePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        return buffer.ToArray();
    }

    /// <summary>Starts a probe child behind the transport.</summary>
    public static async Task<ProbeChild> StartAsync(
        string label,
        int standardErrorLineCount = 0,
        Action<string>? standardErrorLines = null,
        IEnumerable<KeyValuePair<string, string>>? additionalEnvironment = null,
        TimeSpan? treeEndTimeout = null,
        ILoggerFactory? loggerFactory = null,
        TimeSpan? shutdownTimeout = null)
    {
        var scratch = await ScratchDirectory.CreateAsync(label);

        try
        {
            var reportPath = Path.Combine(scratch.Path, "report.json");
            var framePath = Path.Combine(scratch.Path, "frames.jsonl");

            var transport = new DirectStdioClientTransport(new ChildProcessOptions
            {
                Command = ProbePath,
                WorkingDirectory = scratch.Path,
                Environment = ChildEnvironment.Build(additionalEnvironment),
                Arguments =
                [
                    "transport-child",
                    reportPath,
                    standardErrorLineCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    framePath,
                ],
                StandardErrorLines = standardErrorLines,
                ShutdownTimeout = shutdownTimeout ?? TimeSpan.FromSeconds(5),
                TreeEndTimeout = treeEndTimeout ?? ChildProcessOptions.DefaultTreeEndTimeout,
            }, loggerFactory);

            var session = (ChildProcessSession)await transport.ConnectAsync().ConfigureAwait(false);

            try
            {
                var report = await WaitForReportAsync(reportPath).ConfigureAwait(false);
                return new ProbeChild(scratch, session, report, framePath);
            }
            catch
            {
                await session.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        catch
        {
            scratch.Dispose();
            throw;
        }
    }

    public Task SendAsync(JsonRpcMessage message) => Session.SendMessageAsync(message);

    public async Task<JsonRpcMessage> ReceiveAsync()
    {
        using var deadline = new CancellationTokenSource(Patience);

        return await Session.MessageReader.ReadAsync(deadline.Token).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await Session.DisposeAsync().ConfigureAwait(false);
        _scratch.Dispose();
    }

    private static async Task<JsonObject> WaitForReportAsync(string reportPath)
    {
        var deadline = Stopwatch.StartNew();

        while (deadline.Elapsed < Patience)
        {
            if (File.Exists(reportPath))
            {
                try
                {
                    var text = await File.ReadAllTextAsync(reportPath).ConfigureAwait(false);

                    if (JsonNode.Parse(text) is JsonObject report)
                    {
                        return report;
                    }
                }
                catch (JsonException)
                {
                    // Read in the middle of the write. Read again.
                }
                catch (IOException)
                {
                    // The child still has the file open. Read again.
                }
            }

            await Task.Delay(25).ConfigureAwait(false);
        }

        throw new TimeoutException($"The probe child never wrote '{reportPath}'.");
    }
}
