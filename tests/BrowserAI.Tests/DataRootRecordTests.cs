// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Page;
using BrowserAI.Registration;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// The small text files of the data root. Each answers in its own way when its file is not there, is held by
/// another program, is closed to this user or holds something else, and each is replaced as a whole.
/// </summary>
internal sealed class DataRootRecordTests
{
    /// <summary>A record whose file or folder does not exist is no failure anywhere.</summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ARecordThatIsNotThereIsNoFailure(bool folder)
    {
        using var scratch = await ScratchDirectory.CreateAsync("records-missing");

        var root = folder ? scratch.Path : Path.Combine(scratch.Path, "nobody", "made", "this");

        await Assert.That(await UpdateCheckStampFile.In(root).ReadAsync()).IsEqualTo(default);
        await Assert.That(await UpdateTriesFile.In(root).ReadAsync()).IsEqualTo(default);
        await Assert.That(await PageListenerMemoryFile.In(root).ReadAsync()).IsEqualTo(new PageListenerRecall(null, 0));
        await Assert.That(await UpdateNoticeFile.ReadAsync(root)).IsNull();
        await Assert.That(await RegistrationSettingsFile.In(root).ReadAsync()).IsEqualTo(new RegistrationSettingsReading(RegistrationSettings.Defaults, null));
    }

    /// <summary>
    /// The records of the updates and the settings say why they cannot be read, and the page's two read as nothing
    /// remembered.
    /// </summary>
    /// <param name="held">Whether another program holds the files; otherwise Windows refuses to open them.</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ARecordThatCannotBeReadSaysWhyOrReadsAsNothing(bool held)
    {
        using var scratch = await ScratchDirectory.CreateAsync("records-closed");

        string[] names = [UpdateCheckStampFile.FileName, UpdateTriesFile.FileName, PageListenerMemoryFile.FileName, UpdateNoticeFile.FileName, RegistrationSettingsFile.FileName];
        var holders = new List<FileStream>();
        var why = new Dictionary<string, string>(StringComparer.Ordinal);

        try
        {
            foreach (var path in names.Select(name => Path.Combine(scratch.Path, name)))
            {
                if (held)
                {
                    holders.Add(new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, bufferSize: 0, FileOptions.Asynchronous));
                }
                else
                {
                    // Windows refuses to open a folder as a file, in the words it has for a file closed to this user.
                    _ = Directory.CreateDirectory(path);
                }

                try
                {
                    _ = await File.ReadAllTextAsync(path);
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
                {
                    why[Path.GetFileName(path)] = failure.Message;
                }
            }

            await Assert.That(why.Count).IsEqualTo(names.Length);

            await Assert.That(await UpdateCheckStampFile.In(scratch.Path).ReadAsync()).IsEqualTo(new UpdateCheckStampReading(null, why[UpdateCheckStampFile.FileName]));
            await Assert.That(await UpdateTriesFile.In(scratch.Path).ReadAsync()).IsEqualTo(new UpdateTriesReading(null, why[UpdateTriesFile.FileName]));
            await Assert.That(await PageListenerMemoryFile.In(scratch.Path).ReadAsync()).IsEqualTo(new PageListenerRecall(null, 0));
            await Assert.That(await UpdateNoticeFile.ReadAsync(scratch.Path)).IsNull();

            var settings = RegistrationSettingsFile.In(scratch.Path);

            await Assert.That(await settings.ReadAsync()).IsEqualTo(new RegistrationSettingsReading(null, $"'{settings.Where}' could not be read: {why[RegistrationSettingsFile.FileName]}", MayPass: true));
        }
        finally
        {
            foreach (var holder in holders)
            {
                await holder.DisposeAsync();
            }
        }
    }

    /// <summary>A file that is there and holds nothing of use is quoted, and is never read as one that is not there.</summary>
    /// <param name="text">What the file holds.</param>
    /// <param name="check">What the record of the last check quotes of it.</param>
    /// <param name="tries">What the record of the last try quotes of it.</param>
    [Test]
    [Arguments("", "", "")]
    [Arguments(" \r\n\t\n", "", "")]
    [Arguments("  soon \n", "soon", "soon")]
    [Arguments(
        "0123456789012345678901234567890123456789012345678901234567890123456789",
        "0123456789012345678901234567890123456789...",
        "012345678901234567890123456789012345678901234567890123456789...")]
    public async Task ARecordThatHoldsSomethingElseIsQuotedUpToItsOwnLength(string text, string check, string tries)
    {
        using var scratch = await ScratchDirectory.CreateAsync("records-other");

        await File.WriteAllTextAsync(Path.Combine(scratch.Path, UpdateCheckStampFile.FileName), text);
        await File.WriteAllTextAsync(Path.Combine(scratch.Path, UpdateTriesFile.FileName), text);

        await Assert.That(await UpdateCheckStampFile.In(scratch.Path).ReadAsync()).IsEqualTo(new UpdateCheckStampReading(null, $"it holds '{check}', which is not a time"));
        await Assert.That(await UpdateTriesFile.In(scratch.Path).ReadAsync()).IsEqualTo(new UpdateTriesReading(null, $"it holds '{tries}', which is not a version, a number of tries and a time"));
    }

    /// <summary>
    /// What is written is read back, over what was there, and leaves no part beside it. Only the settings and the
    /// notice make their folder.
    /// </summary>
    [Test]
    public async Task ARecordIsReplacedAsAWholeAndLeavesNoPartBehind()
    {
        using var scratch = await ScratchDirectory.CreateAsync("records-written");

        var at = new DateTimeOffset(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var made = new UpdateTry("1.2.0", 3, at);

        // Twice, so that the second goes over the first.
        for (var round = 0; round < 2; round++)
        {
            await UpdateCheckStampFile.In(scratch.Path).WriteAsync(at);
            await UpdateTriesFile.In(scratch.Path).WriteAsync(made);
            await PageListenerMemoryFile.In(scratch.Path).WriteAsync(5000, 2, "0123456789abcdef0123456789abcdef");
            await UpdateNoticeFile.WriteAsync(scratch.Path, new UpdateNotice("1.2.0", Seen: true));
        }

        await Assert.That(await File.ReadAllTextAsync(Path.Combine(scratch.Path, UpdateCheckStampFile.FileName))).IsEqualTo("2030-01-02T03:04:05.0000000+00:00\n");
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(scratch.Path, UpdateTriesFile.FileName))).IsEqualTo("1.2.0 3 2030-01-02T03:04:05.0000000+00:00\n");
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(scratch.Path, PageListenerMemoryFile.FileName))).IsEqualTo("port 5000\ntab 2\nname 0123456789abcdef0123456789abcdef\n");
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(scratch.Path, UpdateNoticeFile.FileName))).IsEqualTo("1.2.0 seen\n");
        await Assert.That((await UpdateCheckStampFile.In(scratch.Path).ReadAsync()).At).IsEqualTo(at);
        await Assert.That((await UpdateTriesFile.In(scratch.Path).ReadAsync()).Last).IsEqualTo(made);
        await Assert.That(Directory.GetFiles(scratch.Path, "*.partial")).IsEmpty();

        var missing = Path.Combine(scratch.Path, "missing");

        await Assert.That(async () => await UpdateCheckStampFile.In(missing).WriteAsync(at)).Throws<DirectoryNotFoundException>();
        await Assert.That(async () => await UpdateTriesFile.In(missing).WriteAsync(made)).Throws<DirectoryNotFoundException>();
        await Assert.That(async () => await PageListenerMemoryFile.In(missing).WriteAsync(5000, 2, "0123456789abcdef0123456789abcdef")).Throws<DirectoryNotFoundException>();
        await Assert.That(Directory.Exists(missing)).IsFalse();

        await UpdateNoticeFile.WriteAsync(missing, new UpdateNotice("1.2.0", Seen: false));

        await Assert.That(await UpdateNoticeFile.ReadAsync(missing)).IsEqualTo(new UpdateNotice("1.2.0", Seen: false));
    }
}
