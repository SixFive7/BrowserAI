// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.Text;
using BrowserAI.Protocol;

namespace BrowserAI.Tests;

/// <summary>How the two readers of BrowserAI's pipes find the end of a line.</summary>
internal sealed class LineCutterTests
{
    /// <summary>
    /// A long line arrives in many reads, and each hands out the whole line so far. A search that began at the start
    /// each time would take a hundred times as long for a line of ten times the length.
    /// </summary>
    [Test]
    public async Task WhatWasSearchedOnceIsNotSearchedAgain()
    {
        var lines = new LineCutter();
        var buffer = Of("so far");

        await Assert.That(lines.TryCut(ref buffer, out _)).IsFalse();

        // No reader changes what it handed out before. The line feeds here show whether anybody looks at it again.
        buffer = Of("\n\n\n\n\n\n, and on\nnext");

        await Assert.That(lines.TryCut(ref buffer, out var line)).IsTrue();
        await Assert.That(TextOf(line)).IsEqualTo("\n\n\n\n\n\n, and on");
        await Assert.That(TextOf(buffer)).IsEqualTo("next");
    }

    /// <summary>After a cut the search begins at the start of what is left, which nothing has searched yet.</summary>
    [Test]
    public async Task EveryLineOfOneReadIsCutAndTheRestWaitsForTheNext()
    {
        var lines = new LineCutter();
        var buffer = Of("begin");

        await Assert.That(lines.TryCut(ref buffer, out _)).IsFalse();

        buffer = Of("begin, end\n\na\nrest");

        var cut = new List<string>();

        while (lines.TryCut(ref buffer, out var line))
        {
            cut.Add(TextOf(line));
        }

        await Assert.That(string.Join('|', cut)).IsEqualTo("begin, end||a");

        buffer = Of("rest\n");

        await Assert.That(lines.TryCut(ref buffer, out var last)).IsTrue();
        await Assert.That(TextOf(last)).IsEqualTo("rest");
        await Assert.That(buffer.IsEmpty).IsTrue();
    }

    private static ReadOnlySequence<byte> Of(string text) => new(Encoding.UTF8.GetBytes(text));

    private static string TextOf(ReadOnlySequence<byte> bytes) => Encoding.UTF8.GetString(bytes);
}
