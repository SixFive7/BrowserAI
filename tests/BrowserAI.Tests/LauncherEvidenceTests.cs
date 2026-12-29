// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// What the containment tests print when a launch fails: it has to read a file that somebody is still
/// writing, and every byte count in it has to be measured.
/// </summary>
/// <remarks>
/// It is written at the moment a launch did not happen, when every writer in the tree still holds its
/// file, and the scratch folder is deleted afterwards. What it cannot read is lost.
/// </remarks>
internal sealed class LauncherEvidenceTests
{
    /// <summary>A file that a live writer is holding comes back readable and at its true length.</summary>
    /// <remarks>
    /// Node opens a file with every share right, and <c>File.ReadAllText</c> is still refused: it offers
    /// <c>FileShare.Read</c> only, which does not allow the write access the writer already has. The length
    /// that an enumeration returns can be stale, 0 bytes for a file just written.
    /// </remarks>
    [Test]
    public async Task AFileALiveWriterIsHoldingComesBackReadableAndAtItsTrueLength()
    {
        using var scratch = await ScratchDirectory.CreateAsync("launcher-evidence-held");

        // What a stalled launch writes.
        var written = Encoding.UTF8.GetBytes("TimeoutError: async initializeServer: Timeout 180000ms exceeded");

        // It stays open across the call below. It is declared after the scratch directory, so that it is
        // disposed before the directory is removed.
        await using var writer = new FileStream(
            Path.Combine(scratch.Path, "cli-stderr.log"),
            FileMode.Append,
            FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);

        await writer.WriteAsync(written);

        // In the OS once this returns, so that another process can read it.
        await writer.FlushAsync();

        var evidence = await LauncherWait.EvidenceAsync(scratch.Path);

        await Assert.That(evidence).Contains("TimeoutError: async initializeServer").Because(evidence);
        await Assert.That(evidence).DoesNotContain("used by another process").Because(evidence);

        // The file's real size, and not the one the enumeration carried.
        await Assert.That(evidence)
            .Contains($"cli-stderr.log ({written.Length} bytes)")
            .Because(evidence);
    }

    /// <summary>A file nothing could open carries no byte count, because nothing measured one.</summary>
    /// <remarks>
    /// An exclusive holder refuses every reader, so <c>(unreadable: ...)</c> is the right answer here.
    /// </remarks>
    [Test]
    public async Task AFileNothingCouldOpenCarriesNoByteCountBecauseNothingMeasuredOne()
    {
        using var scratch = await ScratchDirectory.CreateAsync("launcher-evidence-exclusive");

        var path = Path.Combine(scratch.Path, "sealed.log");

        await File.WriteAllTextAsync(path, "content a cached length would happily report");

        // FileShare.None, which no reader can get past.
        await using var heldByAnother = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, bufferSize: 4096, FileOptions.Asynchronous);

        var evidence = await LauncherWait.EvidenceAsync(scratch.Path);

        await Assert.That(evidence).Contains("--- sealed.log ---").Because(evidence);
        await Assert.That(evidence).Contains("(unreadable: ").Because(evidence);
        await Assert.That(evidence).DoesNotContain("bytes)").Because(evidence);
    }
}
