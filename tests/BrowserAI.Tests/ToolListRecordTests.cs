// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using BrowserAI.Interop;
using BrowserAI.Relay;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The file in which a relay keeps the tool list its client was last answered: where it is, whose it is, what a
/// damaged one counts as, and which ones a write removes.
/// </summary>
/// <remarks>
/// What a relay decides from a record is in <c>RelayTests</c>. No process is started: a client is this process,
/// or this process's pid with a creation time it never had, which is what a client that has gone looks like.
/// </remarks>
internal sealed class ToolListRecordTests
{
    /// <summary>The command line of an installed build's relay.</summary>
    private const string CommandLine = "\"C:\\Users\\someone\\AppData\\Local\\BrowserAI.app\\current\\BrowserAI.exe\" --mcp";

    private static readonly ListedToolList Listed = new(
        "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
        "9.9.9-tool-list-record-tests",
        new DateTimeOffset(2026, 10, 13, 9, 30, 0, TimeSpan.Zero));

    private static ProcessStamp ThisProcess => new(Environment.ProcessId, ProcessLiveness.CreationTimeOfThisProcess());

    /// <summary>This process's pid with a creation time it never had: a client that has gone.</summary>
    private static ProcessStamp AClientThatHasGone => ThisProcess with { CreatedFileTime = ThisProcess.CreatedFileTime - 1 };

    /// <summary>
    /// What one relay writes, the next relay of the same client reads, and a write leaves nothing beside the record.
    /// </summary>
    [Test]
    public async Task WhatOneRelayWritesTheNextRelayOfTheSameClientReads()
    {
        using var data = await ScratchDirectory.CreateAsync("tool-list-record-round-trip");

        var client = ThisProcess;
        var path = ToolListRecordFile.PathFor(data.Path, client, CommandLine);
        var folder = Path.Combine(data.Path, ToolListRecordFile.DirectoryName);

        await Assert.That(Path.GetDirectoryName(path)).IsEqualTo(folder);
        await Assert.That(Path.GetFileName(path)).StartsWith(string.Create(CultureInfo.InvariantCulture, $"{client.ProcessId}-{client.CreatedFileTime}-"));
        await Assert.That(Path.GetFileName(path)).EndsWith(".json");

        var first = new ToolListRecordFile(data.Path, () => client, CommandLine);
        await first.WriteAsync(Listed);

        var next = new ToolListRecordFile(data.Path, () => client, CommandLine);

        await Assert.That(await next.ReadAsync()).IsEqualTo(Listed);
        await Assert.That(Directory.GetFiles(folder)).IsEquivalentTo([path]).Because("a write left a file beside the record");

        // A second write replaces the whole record.
        var later = Listed with { Digest = new string('f', 64), Build = "9.9.10-tool-list-record-tests" };
        await first.WriteAsync(later);

        await Assert.That(await next.ReadAsync()).IsEqualTo(later);
        await Assert.That(Directory.GetFiles(folder)).IsEquivalentTo([path]);
    }

    /// <summary>A record is found only by the client process and the relay command line that wrote it.</summary>
    /// <remarks>
    /// The command line keeps two BrowserAI registrations in one client apart, such as a checkout's build and the
    /// installed one. That client holds two lists.
    /// </remarks>
    [Test]
    public async Task ARecordIsFoundOnlyByTheClientProcessAndTheCommandLineThatWroteIt()
    {
        using var data = await ScratchDirectory.CreateAsync("tool-list-record-key");

        var client = ThisProcess;

        await new ToolListRecordFile(data.Path, () => client, CommandLine).WriteAsync(Listed);

        await Assert.That(await new ToolListRecordFile(data.Path, () => AClientThatHasGone, CommandLine).ReadAsync()).IsNull();
        await Assert.That(await new ToolListRecordFile(data.Path, () => client with { ProcessId = client.ProcessId + 4 }, CommandLine).ReadAsync()).IsNull();
        await Assert.That(await new ToolListRecordFile(data.Path, () => client, CommandLine + " --data-root \"C:\\Data\\Other\"").ReadAsync()).IsNull();

        // The same key reads it.
        await Assert.That(await new ToolListRecordFile(data.Path, () => client, CommandLine).ReadAsync()).IsEqualTo(Listed);
    }

    /// <summary>A relay that cannot read its client writes nothing and reads no record.</summary>
    /// <remarks>Under a guessed key, a relay of another client could read the record.</remarks>
    [Test]
    public async Task ARelayThatCannotReadItsClientWritesNothingAndReadsNone()
    {
        using var data = await ScratchDirectory.CreateAsync("tool-list-record-no-client");

        var record = new ToolListRecordFile(data.Path, () => null, CommandLine);

        await record.WriteAsync(Listed);

        await Assert.That(Directory.Exists(Path.Combine(data.Path, ToolListRecordFile.DirectoryName))).IsFalse();
        await Assert.That(await record.ReadAsync()).IsNull();
    }

    /// <summary>A file that does not hold a whole record is no record.</summary>
    /// <remarks>
    /// That is the safe side: without a record the relay refuses a call made before a list, so a damaged file costs
    /// a client one refusal and never lets a call through from a list that differs.
    /// </remarks>
    [Test]
    public async Task AFileThatDoesNotHoldAWholeRecordIsNone()
    {
        using var data = await ScratchDirectory.CreateAsync("tool-list-record-unreadable");

        var client = ThisProcess;
        var path = ToolListRecordFile.PathFor(data.Path, client, CommandLine);
        var record = new ToolListRecordFile(data.Path, () => client, CommandLine);

        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        // Nothing there at all.
        await Assert.That(await record.ReadAsync()).IsNull();

        var digest = Listed.Digest;
        var at = Listed.ListedAt.ToString("O", CultureInfo.InvariantCulture);

        string[] damaged =
        [
            string.Empty,
            "not a record",
            "[]",
            "{}",
            $"{{\"digest\":\"{digest[..63]}\",\"build\":\"b\",\"listedAt\":\"{at}\"}}",
            $"{{\"digest\":\"{digest.ToUpperInvariant()}\",\"build\":\"b\",\"listedAt\":\"{at}\"}}",
            $"{{\"digest\":\"{digest[..63]}g\",\"build\":\"b\",\"listedAt\":\"{at}\"}}",
            $"{{\"digest\":\"{digest}\",\"listedAt\":\"{at}\"}}",
            $"{{\"digest\":\"{digest}\",\"build\":\"b\",\"listedAt\":\"yesterday\"}}",
            $"{{\"digest\":\"{digest}\",\"build\":\"b\",\"listedAt\":5}}",
            $"{{\"digest\":\"{digest}\",\"build\":\"b\"",
        ];

        foreach (var text in damaged)
        {
            await File.WriteAllBytesAsync(path, Encoding.UTF8.GetBytes(text));

            await Assert.That(await record.ReadAsync()).IsNull().Because($"'{text}' was read as a record");
        }

        // The bytes a write produces read back.
        await File.WriteAllBytesAsync(path, ToolListRecordFile.Serialised(Listed));

        await Assert.That(await record.ReadAsync()).IsEqualTo(Listed);
    }

    /// <summary>A member that is missing or of another kind makes a record none, and of a name twice the last one counts.</summary>
    [Test]
    public async Task AnOddMemberOfARecordMakesItNone()
    {
        const string Digest = "\"digest\":\"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef\"";
        const string At = "\"listedAt\":\"2026-10-13T09:30:00.0000000+00:00\"";

        (string Members, string Reads)[] table =
        [
            (Digest + ",\"build\":\"b\"," + At, "b"),
            (Digest + ",\"build\":\"b\",\"build\":\"c\"," + At, "c"),
            (Digest + ",\"build\":\"b\",\"build\":7," + At, "(none)"),
            (Digest + ",\"build\":\"\"," + At, ""),
            (Digest + ",\"build\":null," + At, "(none)"),
            (Digest + ",\"build\":7," + At, "(none)"),
            (Digest + ",\"build\":[\"b\"]," + At, "(none)"),
            (Digest + ",\"build\":\"\\ud83d\"," + At, nameof(InvalidOperationException)),
            ("\"digest\":7,\"build\":\"b\"," + At, "(none)"),
            ("\"digest\":null,\"build\":\"b\"," + At, "(none)"),
            (Digest + ",\"build\":\"b\",\"listedAt\":null", "(none)"),
            (Digest + ",\"build\":\"b\",\"listedAt\":\"\"", "(none)"),
        ];

        foreach (var (members, reads) in table)
        {
            await Assert.That(await Json.ReadingAsync(() => ToolListRecordFile.Parse(Encoding.UTF8.GetBytes("{" + members + "}"))?.Build)).IsEqualTo(reads).Because(members);
        }
    }

    /// <summary>
    /// A relay's first write removes the records of clients that have gone, with every file a write left beside one,
    /// and nothing else. Its next write removes nothing.
    /// </summary>
    /// <remarks>
    /// A client that has gone holds no list. Without the removal the folder would grow by a file for every client
    /// process BrowserAI ever served.
    /// </remarks>
    [Test]
    public async Task AWriteRemovesTheRecordsOfClientsThatHaveGoneAndNothingElse()
    {
        using var data = await ScratchDirectory.CreateAsync("tool-list-record-removal");

        var client = ThisProcess;
        var folder = Path.Combine(data.Path, ToolListRecordFile.DirectoryName);

        _ = Directory.CreateDirectory(folder);

        var gone = ToolListRecordFile.PathFor(data.Path, AClientThatHasGone, CommandLine);
        var goneBeside = gone + ".4242.tmp";
        var live = ToolListRecordFile.PathFor(data.Path, client, CommandLine + " --pipe suite");

        // A person's, also when a name begins as a record's does.
        string[] unrelated = [.. new[] { "notes.txt", "0-0-notes.txt", "2026-12-notes.txt", Path.GetFileName(gone) + ".bak" }.Select(name => Path.Combine(folder, name))];

        foreach (var file in new[] { gone, goneBeside, live }.Concat(unrelated))
        {
            await File.WriteAllBytesAsync(file, ToolListRecordFile.Serialised(Listed));
        }

        var record = new ToolListRecordFile(data.Path, () => client, CommandLine);
        await record.WriteAsync(Listed);

        var own = ToolListRecordFile.PathFor(data.Path, client, CommandLine);

        await Assert.That(Directory.GetFiles(folder).Order(StringComparer.OrdinalIgnoreCase))
            .IsEquivalentTo(new[] { own, live }.Concat(unrelated).Order(StringComparer.OrdinalIgnoreCase))
            .Because("a write removed a record it had no reason to, or left one of a client that has gone");

        // Once in a relay's life: a record that arrives after the first write stays through the second.
        await File.WriteAllBytesAsync(gone, ToolListRecordFile.Serialised(Listed));
        await record.WriteAsync(Listed);

        await Assert.That(File.Exists(gone)).IsTrue();
    }

    /// <summary>
    /// A write that fails removes the record it could not replace, and the file beside it, so the next relay of the
    /// client finds no record.
    /// </summary>
    /// <remarks>
    /// The write fails because a reader holds the record: Windows renames a file over another only when nobody has
    /// that one open, whatever its share mode. This reader shares it for deletion, so the removal does go through.
    /// A record left in place would name a list the client no longer holds, and a relay that served that older list
    /// after a rollback would pass on a call made from another one.
    /// </remarks>
    [Test]
    public async Task AWriteThatFailsRemovesTheRecordItCouldNotReplace()
    {
        using var data = await ScratchDirectory.CreateAsync("tool-list-record-failed-write");

        var client = ThisProcess;
        var path = ToolListRecordFile.PathFor(data.Path, client, CommandLine);
        var folder = Path.Combine(data.Path, ToolListRecordFile.DirectoryName);

        await new ToolListRecordFile(data.Path, () => client, CommandLine).WriteAsync(Listed);

        var record = new ToolListRecordFile(data.Path, () => client, CommandLine, patience: TimeSpan.Zero);
        Exception? failed = null;

        await using (var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous))
        {
            try
            {
                await record.WriteAsync(Listed with { Digest = new string('f', 64) });
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                failed = failure;
            }
        }

        // The rename has to fail, or this test shows nothing.
        await Assert.That(failed).IsNotNull().Because("the rename went through while a reader held the record");

        await Assert.That(await record.ReadAsync()).IsNull().Because("a write that failed left the record of the list before it");
        await Assert.That(Directory.GetFiles(folder)).IsEmpty().Because("a write that failed left a file in the folder");
    }

    /// <summary>
    /// A program that has the record open for a moment, such as a virus scanner, does not cost the record: the write waits
    /// for it. Without a record the relay's next start refuses its client's first call.
    /// </summary>
    [Test]
    public async Task AWriteWaitsForAProgramThatHasTheRecordOpen()
    {
        using var data = await ScratchDirectory.CreateAsync("tool-list-record-held");

        var client = ThisProcess;
        var path = ToolListRecordFile.PathFor(data.Path, client, CommandLine);
        var clock = new ManualClock();
        var record = new ToolListRecordFile(data.Path, () => client, CommandLine, clock: clock);
        var later = Listed with { Digest = new string('f', 64) };

        // A virus scanner can hold this one too, on a clock that stands still.
        await new ToolListRecordFile(data.Path, () => client, CommandLine).WriteAsync(Listed);

        Task writing;

        await using (var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous))
        {
            writing = record.WriteAsync(later);

            // The first try failed once the write waits to make it again.
            using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);

            while (!writing.IsCompleted && clock.TimersCreated is 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(1), hang.Token);
            }

            await Assert.That(writing.IsCompleted).IsFalse().Because("the write did not wait for the program that has the record open");
        }

        // Every try that a virus scanner refuses waits on the clock again.
        using var over = new CancellationTokenSource(TestDefaults.InProcessHang);

        while (!writing.IsCompleted)
        {
            clock.Advance(TimeSpan.FromMilliseconds(SessionTimes.RenameRetryFirstDelayMilliseconds));
            await Task.Delay(TimeSpan.FromMilliseconds(1), over.Token);
        }

        await writing;
        await Assert.That(await record.ReadAsync()).IsEqualTo(later);
    }

    /// <summary>A record's file name names its client, and no other file name names one.</summary>
    [Test]
    public async Task ARecordsFileNameNamesItsClientAndNoOtherNameDoes()
    {
        var client = ThisProcess;
        var name = Path.GetFileName(ToolListRecordFile.PathFor(@"C:\Data", client, CommandLine));

        await Assert.That(ToolListRecordFile.ClientOf(name)).IsEqualTo(client);
        await Assert.That(ToolListRecordFile.ClientOf(name + ".4242.tmp")).IsEqualTo(client);

        await Assert.That(ToolListRecordFile.ClientOf("notes.txt")).IsNull();
        await Assert.That(ToolListRecordFile.ClientOf("12-x-y.json")).IsNull();
        await Assert.That(ToolListRecordFile.ClientOf("-12-34-y.json")).IsNull();
        await Assert.That(ToolListRecordFile.ClientOf("12-34")).IsNull();
        await Assert.That(ToolListRecordFile.ClientOf("12-34-y.json")).IsNull();
        await Assert.That(ToolListRecordFile.ClientOf(name + ".bak")).IsNull();
        await Assert.That(ToolListRecordFile.ClientOf(name + ".tmp")).IsNull();
        await Assert.That(ToolListRecordFile.ClientOf("copy of " + name)).IsNull();
        await Assert.That(ToolListRecordFile.ClientOf(name.ToUpperInvariant())).IsNull();
    }
}
