// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.IO.Pipelines;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Tests.Harness;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace BrowserAI.Tests;

/// <summary>
/// The transport to the AI app, asserted on bytes. The MCP SDK's own server transport escapes characters without
/// changing the meaning, so a test that decoded both sides would pass against it as well.
/// </summary>
internal sealed class DirectStdioServerTransportTests
{
    /// <summary>
    /// One character from each class <c>JavaScriptEncoder.Default</c> escapes: a backtick, an apostrophe, both angle
    /// brackets, an ampersand, and characters outside ASCII.
    /// </summary>
    private const string AwkwardText = "Page URL: `x` it's <b>&amp;</b> café -- ünïcødé";

    private static readonly TimeSpan Patience = TestDefaults.InProcessHang;

    [Test]
    public async Task AResultLeavesWithItsCharactersIntact()
    {
        var written = await SendThroughOursAsync(AwkwardResponse());

        await Assert.That(written.AsSpan().IndexOf(Encoding.UTF8.GetBytes(AwkwardText)) >= 0).IsTrue();

        await Assert.That(written.AsSpan().IndexOf("\\u0060"u8) >= 0).IsFalse();
        await Assert.That(written.AsSpan().IndexOf("\\u0027"u8) >= 0).IsFalse();
        await Assert.That(written.AsSpan().IndexOf("\\u003C"u8) >= 0).IsFalse();
        await Assert.That(written.AsSpan().IndexOf("\\u0026"u8) >= 0).IsFalse();
        await Assert.That(written.AsSpan().IndexOf("\\u00E9"u8) >= 0).IsFalse();
    }

    [Test]
    public async Task AFrameIsLfTerminatedWithNoBomAndNoCarriageReturn()
    {
        var written = await SendThroughOursAsync(AwkwardResponse());

        await Assert.That(written[0]).IsEqualTo((byte)'{');
        await Assert.That(written[^1]).IsEqualTo((byte)'\n');
        await Assert.That(written).DoesNotContain((byte)'\r');
    }

    [Test]
    public async Task TheSdkServerTransportStillEscapesTheSameResult()
    {
        var ours = await SendThroughOursAsync(AwkwardResponse());
        var theirs = await SendThroughTheSdkAsync(AwkwardResponse());

        // The reason BrowserAI has a server transport of its own: escapes cost a model context in every result
        // with a URL or a snapshot. When this fails, the SDK no longer escapes and that reason is gone.
        await Assert.That(theirs.AsSpan().IndexOf(Encoding.UTF8.GetBytes(AwkwardText)) >= 0).IsFalse();
        await Assert.That(theirs.AsSpan().IndexOf("\\u0060"u8) >= 0).IsTrue();
        await Assert.That(ours.Length).IsLessThan(theirs.Length);

        // The same text once decoded, so only the bytes show the difference.
        await Assert.That(TextOf(theirs)).IsEqualTo(TextOf(ours));
        await Assert.That(TextOf(ours)).IsEqualTo(AwkwardText);
    }

    [Test]
    public async Task AFrameFromTheCallerArrivesAsAMessage()
    {
        await using var rig = new ServerRig();

        // The é arrives as its two raw UTF-8 bytes, which a console code page or a StreamReader that looks for
        // a BOM could get wrong.
        await rig.SendToServerAsync("""{"jsonrpc":"2.0","id":9,"method":"probe/in","params":{"text":"café"}}""");

        var received = await rig.ReceiveAsync();

        await Assert.That(received).IsTypeOf<JsonRpcRequest>();
        await Assert.That(((JsonRpcRequest)received).Params!["text"]!.GetValue<string>()).IsEqualTo("café");
    }

    [Test]
    public async Task ABlankLineAndACrlfTerminatorAreBothTolerated()
    {
        await using var rig = new ServerRig();

        // Strict on the way out, tolerant on the way in.
        await rig.SendRawToServerAsync("\n\r\n"u8.ToArray());
        await rig.SendRawToServerAsync(Encoding.UTF8.GetBytes("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"probe/in\"}\r\n"));

        var received = await rig.ReceiveAsync();
        await Assert.That(((JsonRpcRequest)received).Method).IsEqualTo("probe/in");
    }

    [Test]
    public async Task AMalformedFrameIsDroppedAndTheSessionSurvivesIt()
    {
        await using var rig = new ServerRig();

        // One bad message must not end a healthy session.
        await rig.SendToServerAsync("{ this is not json");
        await rig.SendToServerAsync("""{"jsonrpc":"2.0","id":2,"method":"probe/after"}""");

        var received = await rig.ReceiveAsync();
        await Assert.That(((JsonRpcRequest)received).Method).IsEqualTo("probe/after");
    }

    private static JsonRpcResponse AwkwardResponse() => new()
    {
        Id = new RequestId(1),
        Result = new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = AwkwardText }),
        },
    };

    private static string TextOf(byte[] frame) =>
        JsonNode.Parse(Encoding.UTF8.GetString(frame))!["result"]!["content"]![0]!["text"]!.GetValue<string>();

    private static async Task<byte[]> SendThroughOursAsync(JsonRpcMessage message)
    {
        await using var rig = new ServerRig();
        await rig.Transport.SendMessageAsync(message);
        return rig.Written();
    }

    private static async Task<byte[]> SendThroughTheSdkAsync(JsonRpcMessage message)
    {
        using var output = new MemoryStream();
        var input = new Pipe();

        var transport = new StreamServerTransport(input.Reader.AsStream(), output, "sdk");

        try
        {
            await transport.SendMessageAsync(message);
        }
        finally
        {
            await input.Writer.CompleteAsync();
            await transport.DisposeAsync();
        }

        // ToArray works after the stream is closed, which the SDK's transport does.
        return output.ToArray();
    }

    /// <summary>
    /// The other end of stdin belongs to the AI app, and on .NET 10 neither a cancelled token nor a disposed stream
    /// completes a read that is parked on it. A disposal that waited for that read would keep the process alive for as
    /// long as nobody writes, as with the console an installer's start gets. The read can be left behind: it does not
    /// keep the process from exiting.
    /// <c>InstallerHandoffTests.ThePublishedBinaryExitsWhenItsLauncherIsGoneAndStdinIsAConsole</c> does this with a real
    /// console.
    /// </summary>
    [Test]
    public async Task DisposingDoesNotWaitForAReadTheCallerWillNeverEnd()
    {
        using var caller = new ParkedStream();
        using var answers = new MemoryStream();

        var transport = new DirectStdioServerTransport(StdioChannel.Over(caller, answers));

        // For CA2000 only. The disposal under test is the one below, and a second one returns at once.
        await using var ownership = transport.ConfigureAwait(false);

        // The loop has to be inside the read before disposal means anything.
        await Assert.That(await caller.WaitUntilParkedAsync(Patience)).IsTrue();

        var released = true;

        try
        {
            await transport.DisposeAsync().AsTask().WaitAsync(Patience);
        }
        catch (TimeoutException)
        {
            released = false;
        }

        await Assert.That(released).IsTrue();

        // Let the read that was left behind go, so that it does not outlive the test.
        caller.Release();
    }

    /// <summary>
    /// A stream whose read parks until it is released, as a console's standard input does until somebody types. Neither
    /// <c>Dispose</c> nor a cancelled token releases it, because a double that did would let a transport pass that waits
    /// for its read.
    /// </summary>
    private sealed class ParkedStream : Stream
    {
        private readonly TaskCompletionSource _parked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        /// <summary>Waits until a read is parked in this stream, and says whether one is.</summary>
        public async Task<bool> WaitUntilParkedAsync(TimeSpan patience)
        {
            try
            {
                await _parked.Task.WaitAsync(patience);
                return true;
            }
            catch (TimeoutException)
            {
                return false;
            }
        }

        /// <summary>Lets the parked read return the end of the stream.</summary>
        public void Release() => _ = _released.TrySetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _ = _parked.TrySetResult();
            await _released.Task;

            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("The suite's parked stream is read with ReadAsync.");

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
        }
    }

    private sealed class ServerRig : IAsyncDisposable
    {
        private readonly Pipe _input = new();
        private readonly MemoryStream _output = new();

        public ServerRig() =>
            Transport = new DirectStdioServerTransport(StdioChannel.Over(_input.Reader.AsStream(), _output));

        public DirectStdioServerTransport Transport { get; }

        public byte[] Written() => _output.ToArray();

        public async Task SendToServerAsync(string frame) =>
            await SendRawToServerAsync(Encoding.UTF8.GetBytes(frame + "\n"));

        public async Task SendRawToServerAsync(byte[] bytes)
        {
            _ = await _input.Writer.WriteAsync(bytes);
            _ = await _input.Writer.FlushAsync();
        }

        public async Task<JsonRpcMessage> ReceiveAsync()
        {
            using var deadline = new CancellationTokenSource(Patience);
            return await Transport.MessageReader.ReadAsync(deadline.Token);
        }

        public async ValueTask DisposeAsync()
        {
            await _input.Writer.CompleteAsync();
            await Transport.DisposeAsync();
            await _output.DisposeAsync();
        }
    }
}
