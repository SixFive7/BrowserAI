// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The suite's probe as a program that writes a document and exits, while a process it left behind goes on
/// holding its output open. That process is ended here, by the identity the probe wrote.
/// </summary>
/// <remarks>
/// The process holds the output for longer than any test waits, so a test that gets an answer did not get it
/// from the end of that output.
/// </remarks>
internal sealed class OutputHolder : IAsyncDisposable
{
    private readonly string _report;

    private OutputHolder(string document, string report)
    {
        _report = report;
        Arguments = ["output-holder", document, (TestDefaults.ProcessHang * 2).TotalSeconds.ToString("F0", CultureInfo.InvariantCulture), report];
    }

    /// <summary>The probe.</summary>
    public static string Program { get; } = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");

    /// <summary>What the probe is started with, once.</summary>
    public IReadOnlyList<string> Arguments { get; }

    /// <summary>Puts the document the probe has to write into a scratch directory. Nothing is started.</summary>
    public static async Task<OutputHolder> InAsync(string directory, string document)
    {
        var path = Path.Combine(directory, "document.json");

        await File.WriteAllTextAsync(path, document);
        return new OutputHolder(path, Path.Combine(directory, "holder.txt"));
    }

    /// <summary>
    /// Whether the probe has run and the process it left behind is still there.
    /// </summary>
    public async Task<bool> HoldsAsync() =>
        await IdentityAsync() is { } holder && ProcessIdentity.IsAlive(holder.ProcessId, holder.Created);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (await IdentityAsync() is { } holder && ProcessIdentity.IsAlive(holder.ProcessId, holder.Created))
        {
            ProcessIdentity.Terminate(holder.ProcessId, holder.Created);
        }
    }

    /// <summary>The process left behind, or <see langword="null"/> when the probe did not come that far.</summary>
    private async Task<(int ProcessId, long Created)?> IdentityAsync()
    {
        if (!File.Exists(_report))
        {
            return null;
        }

        var parts = (await File.ReadAllTextAsync(_report)).Trim().Split(' ');

        return (int.Parse(parts[0], CultureInfo.InvariantCulture), long.Parse(parts[1], CultureInfo.InvariantCulture));
    }
}
