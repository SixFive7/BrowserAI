// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;

namespace BrowserAI.TestProbe;

/// <summary>
/// A RegisterAI that writes its whole document, leaves a process behind that holds its output open, and
/// exits. A reader that waits for the end of the pipe would lose or delay the document.
/// </summary>
/// <remarks>
/// The process left behind is this probe started again. The framework's start hands on every inheritable
/// handle, so it holds the pipe until it exits.
/// </remarks>
internal static class LingeringOutputProbe
{
    /// <summary>Writes the document, starts the holder, and exits.</summary>
    public static async Task<int> WriteAsync(string documentPath, string holdSeconds)
    {
        var document = await File.ReadAllTextAsync(documentPath);

        // Console's handle, and not a logger: what is under test is the pipe.
        await WriteToStandardOutputAsync(document);

        using var holder = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { "registerai-holder", holdSeconds },
        });

        return 0;
    }

    /// <summary>
    /// Does the same, and writes the holder's pid and creation time to <paramref name="reportPath"/> before it
    /// exits, so that a test can ask whether the holder is alive.
    /// </summary>
    public static async Task<int> WriteAndReportAsync(string documentPath, string holdSeconds, string reportPath)
    {
        var document = await File.ReadAllTextAsync(documentPath);

        await WriteToStandardOutputAsync(document);

        using var holder = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { "registerai-holder", holdSeconds },
        }) ?? throw new InvalidOperationException("The holder did not start.");

        await File.WriteAllTextAsync(
            reportPath,
            string.Create(CultureInfo.InvariantCulture, $"{holder.Id} {holder.StartTime.ToUniversalTime().ToFileTimeUtc()}"));

        return 0;
    }

    /// <summary>
    /// Writes the document to this process's standard output and waits until it is on the wire. The pump leaves
    /// the handle open, which is what the holder inherits.
    /// </summary>
    private static async Task WriteToStandardOutputAsync(string document)
    {
#pragma warning disable CA2000 // The pump disposes the stream it wraps.
        await using var output = global::BrowserAI.Protocol.StdioChannel.PumpWrites(Console.OpenStandardOutput());
#pragma warning restore CA2000
        await output.WriteAsync(Console.OutputEncoding.GetBytes(document));
        await output.FlushAsync();
    }

    /// <summary>Holds what it inherited for a while, and exits.</summary>
    public static async Task<int> HoldAsync(string holdSeconds)
    {
        await Task.Delay(TimeSpan.FromSeconds(double.Parse(holdSeconds, CultureInfo.InvariantCulture)));
        return 0;
    }
}
