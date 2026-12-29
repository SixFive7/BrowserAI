// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.Clients;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>The reads of a client's own record, which can be far longer than what is taken of it.</summary>
internal sealed class ClientRecordFileTests
{
    private const int Window = 8;

    /// <summary>
    /// The first bytes are the same whether the last are asked for or not. A character that a window cuts in two reads as
    /// U+FFFD.
    /// </summary>
    [Test]
    public async Task ARecordIsReadToTheWindowFromEachEndAndWholeWhenItFits()
    {
        using var scratch = await ScratchDirectory.CreateAsync("client-record");
        var record = Path.Combine(scratch.Path, "record.jsonl");

        (string Written, string Head, string Tail)[] cases =
        [
            ("1", "1", "1"),
            ("1234567", "1234567", "1234567"),
            ("12345678", "12345678", "12345678"),
            ("123456789", "12345678", "23456789"),
            ("1234567890abcdefghij", "12345678", "cdefghij"),
            ("1234567é", "1234567\uFFFD", "234567é"),
            ("é1234567", "é123456", "\uFFFD1234567"),
        ];

        foreach (var (written, head, tail) in cases)
        {
            await File.WriteAllBytesAsync(record, Encoding.UTF8.GetBytes(written));

            await Assert.That(await ClientRecordFile.ReadHeadAsync(record, Window)).IsEqualTo(head).Because(written);
            await Assert.That(await ClientRecordFile.ReadEndsAsync(record, Window)).IsEqualTo((head, tail)).Because(written);
        }
    }

    /// <summary>Nothing in it, nothing there, or no file: the caller tries its next source.</summary>
    [Test]
    public async Task AnEmptyOrAbsentRecordReadsAsNothing()
    {
        using var scratch = await ScratchDirectory.CreateAsync("client-record-none");
        var empty = Path.Combine(scratch.Path, "empty.jsonl");

        await File.WriteAllBytesAsync(empty, []);

        foreach (var path in (string[])[empty, Path.Combine(scratch.Path, "absent.jsonl"), scratch.Path])
        {
            await Assert.That(await ClientRecordFile.ReadHeadAsync(path, Window)).IsNull().Because(path);
            await Assert.That(await ClientRecordFile.ReadEndsAsync(path, Window)).IsNull().Because(path);
        }
    }
}
