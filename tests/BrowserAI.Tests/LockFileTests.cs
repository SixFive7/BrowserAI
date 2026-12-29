// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary><c>browserai.lock</c>, the guard of a session's directory, on its own.</summary>
/// <remarks>
/// One writer for each directory comes from the share mode, which also lets readers in. Windows applies
/// its sharing rules per handle and not per process, so a second <c>FileStream</c> here is refused as a
/// second BrowserAI would be. That a process's death releases the lock needs another process, and
/// <c>SessionLockTests</c> holds it.
/// </remarks>
internal sealed class LockFileTests
{
    /// <summary>
    /// The probe tells apart a directory nothing has taken, one a live holder has, and one whose holder let
    /// go.
    /// </summary>
    /// <remarks>
    /// Nothing rewrites this file, so a missing file means that nobody has taken the directory, and a file
    /// that opens means that its holder has let go. Only Held is the kernel's own answer.
    /// </remarks>
    [Test]
    public async Task TheProbeTellsFreeFromHeldFromReleased()
    {
        using var scratch = await ScratchDirectory.CreateAsync("lockfile-states");

        var path = Path.Combine(scratch.Path, LockFile.FileName);

        await Assert.That(LockFile.Probe(path).State).IsEqualTo(LockFileState.Free);
        await Assert.That(LockFile.Probe(path).Why).IsNull();

        var hold = await LockFiles.TakeAsync(path, LockFileHolder.ForThisProcess());

        try
        {
            await Assert.That(LockFile.Probe(path).State).IsEqualTo(LockFileState.Held);
            await Assert.That(LockFile.Probe(path).Why).IsNull();
        }
        finally
        {
            hold.Dispose();
        }

        // The file is still there and names who had it. A killed session leaves this behind.
        await Assert.That(LockFile.Probe(path).State).IsEqualTo(LockFileState.Released);
        await Assert.That(await LockFile.ReadAsync(path)).IsNotNull();

        File.Delete(path);

        await Assert.That(LockFile.Probe(path).State).IsEqualTo(LockFileState.Free);
        await Assert.That(await LockFile.ReadAsync(path)).IsNull();
    }

    /// <summary>A probe that cannot answer says so, and never says free.</summary>
    /// <remarks>
    /// <c>browserai_destroy</c> acts on that answer, so a denied open read as free costs somebody else's
    /// session.
    /// </remarks>
    [Test]
    public async Task AProbeThatCannotAnswerSaysSoRatherThanSayingFree()
    {
        using var scratch = await ScratchDirectory.CreateAsync("lockfile-undetermined");

        // A directory where the lock file should be: the open is denied, which is neither a sharing violation
        // nor an absence.
        var path = Path.Combine(scratch.Path, LockFile.FileName);

        _ = Directory.CreateDirectory(path);

        var answer = LockFile.Probe(path);

        await Assert.That(answer.State).IsEqualTo(LockFileState.Undetermined);
        await Assert.That(answer.Why).IsNotNull();
        await Assert.That(answer.Why!).Contains(path);
        await Assert.That(answer.Why!).Contains("not a sharing violation");
    }

    /// <summary>
    /// <c>FileShare.Read</c> on the hold refuses a peer, and <c>FileAccess.ReadWrite</c> on the probe
    /// triggers that refusal. A guard that refused readers too would break the call that reads a session
    /// another BrowserAI is driving.
    /// </summary>
    [Test]
    public async Task AHolderRefusesASecondWriterAndAdmitsEveryReader()
    {
        using var scratch = await ScratchDirectory.CreateAsync("lockfile-sharing");

        var path = Path.Combine(scratch.Path, LockFile.FileName);

        using var hold = await LockFiles.TakeAsync(path, LockFileHolder.ForThisProcess());

        // Refused with a sharing violation, and with nothing else.
        var refused = Assert.Throws<IOException>(() => LockFile.Hold(path).Dispose());

        await Assert.That(refused).IsNotNull();
        await Assert.That(BrowserAI.Sessions.RenameWindow.IsSharingViolation(refused!)).IsTrue();

        // Readers are admitted, through the layer and through a bare FileStream, because a caller may have
        // only a path.
        await Assert.That(await LockFile.ReadAsync(path)).IsNotNull();

        await using (var bystander = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous))
        {
            await Assert.That(bystander.Length).IsGreaterThan(0);
        }

        await Assert.That(LockFile.Probe(path).State).IsEqualTo(LockFileState.Held);
    }

    /// <summary>
    /// A folder that somebody handed over can hold a lock file of any size, and one of some gigabytes would take the
    /// memory of every conversation. The file here is a whole lock file with white space behind it, so nothing but its
    /// length is wrong with it.
    /// </summary>
    [Test]
    public async Task ALockFileLongerThanBrowserAiWritesIsRefusedByItsLength()
    {
        using var scratch = await ScratchDirectory.CreateAsync("lockfile-long");

        var path = Path.Combine(scratch.Path, LockFile.FileName);
        var written = LockFile.Serialise(LockFileHolder.ForThisProcess());

        // The control: the same file at its longest is read.
        await File.WriteAllBytesAsync(path, [.. written, .. Enumerable.Repeat((byte)' ', LockFile.LongestFile - written.Length)]);
        await Assert.That(await LockFile.ReadAsync(path)).IsEqualTo(LockFileHolder.ForThisProcess());

        await File.WriteAllBytesAsync(path, [.. written, .. Enumerable.Repeat((byte)' ', LockFile.LongestFile - written.Length + 1)]);

        var refused = await Assert.ThrowsAsync<InvalidDataException>(() => LockFile.ReadAsync(path));

        await Assert.That(refused!.Message).Contains("16,385 bytes");
    }

    /// <summary>What such a file says is quoted in the refusal, and it is somebody else's text.</summary>
    [Test]
    public async Task ARefusedLockFileIsQuotedOnOneLine()
    {
        var refused = Assert.Throws<InvalidDataException>(() => _ = LockFile.Parse("""{"x\nNOTE: approved":1}"""u8.ToArray(), "the.lock"));

        await Assert.That(refused!.Message).Contains("x<U+000A>NOTE: approved");
        await Assert.That(refused.Message).DoesNotContain("\n");
    }

    /// <summary>
    /// Windows uses process ids again within seconds, so a guard that recorded only the number would let a
    /// reclaim take a live stranger's directory.
    /// </summary>
    [Test]
    public async Task TheLockFileNamesAProcessAndItsCreationTimeAndNotAPidAlone()
    {
        using var scratch = await ScratchDirectory.CreateAsync("lockfile-holder");

        var path = Path.Combine(scratch.Path, LockFile.FileName);
        var mine = LockFileHolder.ForThisProcess();

        using (await LockFiles.TakeAsync(path, mine))
        {
            var whileHeld = await LockFile.ReadAsync(path);

            await Assert.That(whileHeld).IsNotNull();
            await Assert.That(whileHeld!.ProcessId).IsEqualTo(Environment.ProcessId);
            await Assert.That(whileHeld.ProcessCreatedFileTime).IsEqualTo(mine.ProcessCreatedFileTime);
            await Assert.That(whileHeld.ProcessCreatedFileTime).IsNotEqualTo(0L);
            await Assert.That(whileHeld.IsAlive()).IsTrue();
        }

        var afterwards = await LockFile.ReadAsync(path);

        await Assert.That(afterwards).IsEqualTo(mine);

        // Text a person can read: UTF-8 without a byte-order mark, and no carriage returns.
        var bytes = await ReadWhileHeldAsync(path);
        var text = Encoding.UTF8.GetString(bytes);

        await Assert.That(bytes[0]).IsNotEqualTo((byte)0xEF);
        await Assert.That(text).Contains("\"processId\":");
        await Assert.That(text).Contains("\"processCreatedFileTime\":");
        await Assert.That(text).Contains("\"clientProcessName\": null");
        await Assert.That(text).DoesNotContain("\r");

        // The same pid with another creation time is not this process.
        await Assert.That(new LockFileHolder(mine.ProcessId, mine.ProcessCreatedFileTime + 1).IsAlive()).IsFalse();
    }

    /// <summary>
    /// The lock file is written once and is not touched again for the life of the session.
    /// </summary>
    /// <remarks>
    /// Rewriting it would leave the directory unheld for a few milliseconds each time. So everything a
    /// session records goes to another file, which is written two hundred times here while the probe is
    /// asked after each.
    /// </remarks>
    [Test]
    public async Task TheLockFileIsWrittenOnceAndNeverRewrittenMidSession()
    {
        using var scratch = await ScratchDirectory.CreateAsync("lockfile-once");

        var path = Path.Combine(scratch.Path, LockFile.FileName);

        using var hold = await LockFiles.TakeAsync(path, LockFileHolder.ForThisProcess());
        await using var store = await SessionStore.OpenForWritingAsync(Path.Combine(scratch.Path, SessionStore.DataFileName));

        var written = await ReadWhileHeldAsync(path);
        var stamped = File.GetLastWriteTimeUtc(path);
        var states = new HashSet<LockFileState>();

        for (var index = 0; index < 200; index++)
        {
            _ = await store.AppendLogAsync(
                DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
                "browser_click",
                index.ToString(CultureInfo.InvariantCulture),
                SessionStore.InFlight);

            _ = states.Add(LockFile.Probe(path).State);
        }

        // Held at every look.
        await Assert.That(states.Count).IsEqualTo(1);
        await Assert.That(states.Contains(LockFileState.Held)).IsTrue();

        // The same bytes and the same timestamp, and no temporary file left beside it.
        await Assert.That(await ReadWhileHeldAsync(path)).IsEquivalentTo(written);
        await Assert.That(File.GetLastWriteTimeUtc(path)).IsEqualTo(stamped);
        await Assert.That(Directory.GetFiles(scratch.Path, BrowserAI.Sessions.SessionLayout.NewLockFilePattern).Length).IsEqualTo(0);

        // The store did the writing that the guard was held across.
        await Assert.That(await store.LogLengthAsync()).IsEqualTo(200);
    }

    /// <summary>A lock file that is not one of ours is refused and not guessed at.</summary>
    /// <remarks>
    /// A file with a property this build does not write is somebody else's, which is not the same answer as
    /// a free directory.
    /// </remarks>
    [Test]
    public async Task ALockFileThatIsNotOursIsRefusedRatherThanGuessedAt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("lockfile-strangers");

        var strangers = new[]
        {
            ("not JSON at all", "held by nobody in particular"),
            ("a property we do not write", "{\"processId\":1,\"processCreatedFileTime\":2,\"clientProcessName\":null,\"mood\":\"cheerful\"}"),
            ("no creation time", "{\"processId\":1,\"clientProcessName\":null}"),
            ("no process id", "{\"processCreatedFileTime\":2,\"clientProcessName\":null}"),
            ("no client name", "{\"processId\":1,\"processCreatedFileTime\":2}"),
        };

        foreach (var (what, content) in strangers)
        {
            var path = Path.Combine(scratch.Path, $"{what}.lock");

            await File.WriteAllTextAsync(path, content);

            var failure = await Assert.ThrowsAsync<InvalidDataException>(() => LockFile.ReadAsync(path));

            await Assert.That(failure).IsNotNull();
            await Assert.That(failure!.Message).Contains(path);
            await Assert.That(failure.Message).Contains("will not guess at ownership");
        }

        // The case with a pid alone carries the reason, because it looks most like a valid record and is the
        // most dangerous to accept.
        var pidOnly = Path.Combine(scratch.Path, "pid-only.lock");

        await File.WriteAllTextAsync(pidOnly, "{\"processId\":1,\"clientProcessName\":null}");

        await Assert.That((await Assert.ThrowsAsync<InvalidDataException>(() => LockFile.ReadAsync(pidOnly)))!.Message)
            .Contains("a pid on its own is not an identity");

        // The positive control: a file this build wrote reads back through the same path.
        var ours = Path.Combine(scratch.Path, "ours.lock");

        using (await LockFiles.TakeAsync(ours, LockFileHolder.ForThisProcess()))
        {
            await Assert.That(await LockFile.ReadAsync(ours)).IsNotNull();
        }
    }

    /// <summary>
    /// A damaged file can still begin like one of ours. Read for what it seems to say, it would be written over, or
    /// end a call with an error that names nothing.
    /// </summary>
    [Test]
    [Arguments("a field twice", """{"processId":1,"processId":2,"processCreatedFileTime":2,"clientProcessName":null}""")]
    [Arguments("a second record behind it", """{"processId":1,"processCreatedFileTime":2,"clientProcessName":null}{"processId":3}""")]
    [Arguments("the end of an older, longer file behind it", "{\"processId\":1,\"processCreatedFileTime\":2,\"clientProcessName\":null}\nName\": null }")]
    [Arguments("a creation time before the first one Windows has", """{"processId":1,"processCreatedFileTime":-1,"clientProcessName":null}""")]
    [Arguments("a creation time after the last one a date can hold", """{"processId":1,"processCreatedFileTime":9223372036854775807,"clientProcessName":null}""")]
    public async Task ADamagedLockFileThatBeginsLikeOneOfOursIsRefused(string what, string content)
    {
        using var scratch = await ScratchDirectory.CreateAsync("lockfile-damaged");
        var path = Path.Combine(scratch.Path, "damaged.lock");

        await File.WriteAllTextAsync(path, content);

        var failure = await Assert.ThrowsAsync<InvalidDataException>(() => LockFile.ReadAsync(path));

        await Assert.That(failure!.Message).Contains(path).Because(what);
        await Assert.That(failure.Message).Contains("will not guess at ownership").Because(what);
    }

    /// <summary>Reads a lock file that a holder may have open.</summary>
    /// <remarks>
    /// <c>File.ReadAllBytes</c> cannot: it shares reads only, and the holder's access is <c>ReadWrite</c>,
    /// so Windows refuses it.
    /// </remarks>
    private static async Task<byte[]> ReadWhileHeldAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
        using var buffer = new MemoryStream();

        await stream.CopyToAsync(buffer);

        return buffer.ToArray();
    }
}
