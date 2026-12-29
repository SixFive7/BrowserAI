// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Clients;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A Codex thread's first message, read from the <c>threads</c> table of Codex's state database without
/// leaving a file in Codex's home. Codex 0.162.0 keeps that message in the row's <c>title</c>. Every database
/// here is written by the suite; none is the person's own.
/// </summary>
internal sealed class CodexStateTests
{
    private const string Thread = "dddddddd-4444-7444-8444-444444444444";

    /// <summary>
    /// SQLite 3.50.4 creates a <c>-wal</c> and a <c>-shm</c>, and leaves both, when it opens a database read-only
    /// whose log was checkpointed away. An <c>immutable=1</c> open creates nothing and does not read the log. So
    /// what lies beside the database decides how it is opened, and a log without its <c>-shm</c> is not opened at
    /// all. The first folder's name holds characters that mean something in a <c>file:</c> URI.
    /// </summary>
    [Test]
    public async Task CodexsStateIsReadAsASecondReaderReadsItAndNoFileAppearsBesideIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("codex-state");

        // Closed cleanly: write-ahead-log mode, with its log checkpointed away at the close.
        var closed = Path.Combine(scratch.Path, "home #1 100% Zo\u00EB");
        var closedDatabase = Path.Combine(closed, CodexState.FileName);

        _ = Directory.CreateDirectory(closed);

        using (var codex = SqliteDatabase.OpenForWriting(closedDatabase))
        {
            codex.Execute("PRAGMA journal_mode=WAL");
            Create(codex, "Plan the lemon harvest");
        }

        await Assert.That(FilesIn(closed)).IsEqualTo(CodexState.FileName);
        await Assert.That(await CodexState.TitleOfAsync(closedDatabase, Thread)).IsEqualTo("Plan the lemon harvest");
        await Assert.That(FilesIn(closed)).IsEqualTo(CodexState.FileName);

        // Held by a writer, every row still in its log.
        var live = Path.Combine(scratch.Path, "live");
        var liveDatabase = Path.Combine(live, CodexState.FileName);

        _ = Directory.CreateDirectory(live);

        using var writer = SqliteDatabase.OpenForWriting(liveDatabase);

        writer.Execute("PRAGMA journal_mode=WAL");
        Create(writer, "Weigh the lemons");

        var held = FilesIn(live);

        await Assert.That(held).IsEqualTo($"{CodexState.FileName}, {CodexState.FileName}-shm, {CodexState.FileName}-wal");
        await Assert.That(await CodexState.TitleOfAsync(liveDatabase, Thread)).IsEqualTo("Weigh the lemons");
        await Assert.That(FilesIn(live)).IsEqualTo(held);

        // A log with no -shm beside it, copied while the writer holds both.
        var orphan = Path.Combine(scratch.Path, "log-without-its-index");
        var orphanDatabase = Path.Combine(orphan, CodexState.FileName);

        _ = Directory.CreateDirectory(orphan);
        await CopySharedAsync(liveDatabase, orphanDatabase);
        await CopySharedAsync(liveDatabase + "-wal", orphanDatabase + "-wal");

        await Assert.That(await CodexState.TitleOfAsync(orphanDatabase, Thread)).IsNull();
        await Assert.That(FilesIn(orphan)).IsEqualTo($"{CodexState.FileName}, {CodexState.FileName}-wal");

        // A thread the table does not have, and a home with no database.
        await Assert.That(await CodexState.TitleOfAsync(liveDatabase, "99999999-9999-7999-8999-999999999999")).IsNull();
        await Assert.That(await CodexState.TitleOfAsync(Path.Combine(scratch.Path, "no-home", CodexState.FileName), Thread)).IsNull();
    }

    [Test]
    public async Task APathIsAFileUriThatKeepsEveryCharacterOfItsName()
    {
        await Assert.That(SqliteDatabase.ImmutableUri(@"C:\Users\Zo" + "\u00EB" + @"\.codex #1\100%\state_5.sqlite"))
            .IsEqualTo("file:///C:/Users/Zo%C3%AB/.codex%20%231/100%25/state_5.sqlite?immutable=1");
        await Assert.That(SqliteDatabase.ImmutableUri(@"\\server\share\state_5.sqlite"))
            .IsEqualTo("file:////server/share/state_5.sqlite?immutable=1");
    }

    /// <summary>One thread, as Codex's table holds it.</summary>
    private static void Create(SqliteDatabase database, string title)
    {
        database.Execute("CREATE TABLE threads (id TEXT PRIMARY KEY, rollout_path TEXT NOT NULL DEFAULT '', title TEXT NOT NULL, name TEXT)");

        using var insert = database.Prepare("INSERT INTO threads (id, title) VALUES (?1, ?2)");

        insert.BindText(1, Thread).BindText(2, title).Run();
    }

    /// <summary>The names of a folder's files, in ordinal order, joined.</summary>
    private static string FilesIn(string folder) =>
        string.Join(", ", Directory.EnumerateFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));

    /// <summary>Copies a file that a writer holds.</summary>
    private static async Task CopySharedAsync(string from, string to)
    {
        await using var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
        await using var target = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 4096, FileOptions.Asynchronous);

        await source.CopyToAsync(target);
    }
}
