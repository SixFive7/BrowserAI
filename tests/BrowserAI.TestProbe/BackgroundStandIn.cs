// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using BrowserAI.Background;
using BrowserAI.Interop;

namespace BrowserAI.TestProbe;

/// <summary>
/// A background that hangs: it takes the background's pipe and writes the background's record
/// through the product's own code, and answers no connection.
/// </summary>
/// <remarks>
/// It takes the first instance of the pipe and never calls for a client, so a client's open succeeds
/// and its question waits for ever, which is how a hung background looks from outside. It is a process
/// of its own because the record names its pid and creation time, and a person's start checks its image
/// before it ends it. When its standard input ends it exits with the code it was given, as a background
/// that crashed with that code would.
/// </remarks>
internal static class BackgroundStandIn
{
    /// <summary>The longest it lives when nothing ends it. No test waits for this.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Takes the pipe, with places for two relays, writes the record, writes its pid to <paramref name="readyPath"/> and waits.
    /// Answers <paramref name="exitCode"/> once standard input ends, or 2 when the patience runs out first.
    /// </summary>
    public static async Task<int> RunAsync(string pipeName, string recordPath, string readyPath, int exitCode)
    {
        using var listening = NamedPipes.CreateStreamServer(pipeName);
        using var second = NamedPipes.CreateStreamInstance(pipeName);

        _ = await BackgroundRecord.StartedAsync(recordPath, "9.9.9-background-stand-in", Environment.ProcessPath ?? string.Empty, DateTimeOffset.UtcNow);

        var temporary = readyPath + ".writing";
        await File.WriteAllTextAsync(temporary, Environment.ProcessId.ToString(CultureInfo.InvariantCulture), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(temporary, readyPath, overwrite: true);

        // The product's channel reads the input on a thread of its own, so the wait for its end is an await.
        using var channel = global::BrowserAI.Protocol.StdioChannel.OpenStandardStreams();

        try
        {
            await DrainAsync(channel.Input).WaitAsync(Patience);
            return exitCode;
        }
        catch (TimeoutException)
        {
            return 2;
        }
    }

    private static async Task DrainAsync(Stream input)
    {
        var buffer = new byte[64];

        while (await input.ReadAsync(buffer) > 0)
        {
        }
    }
}
