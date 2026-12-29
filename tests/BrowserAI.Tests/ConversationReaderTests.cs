// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Clients;
using BrowserAI.Relay;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// Which conversation a relay serves and what the person sees it called, read from the AI app's own records.
/// Every record, configuration folder and home here is written by the suite in scratch; none is the person's
/// own.
/// </summary>
/// <remarks>
/// For Claude Code: its file for the client's process, then <c>CLAUDE_CODE_SESSION_ID</c>, then a session on the
/// command line, then the app and its folder. For Codex: the thread of its first call, named from Codex's index,
/// then by its first message, then the app and its folder.
/// </remarks>
internal sealed class ConversationReaderTests
{
    /// <summary>The pid every test's Claude Code process has.</summary>
    private const int ClientPid = 4242;

    /// <summary>Its creation time, as Claude Code writes <c>procStart</c>.</summary>
    private const long ClientStarted = 134360637732277608;

    private const string Live = "aaaaaaaa-1111-4111-8111-111111111111";
    private const string Stale = "bbbbbbbb-2222-4222-8222-222222222222";
    private const string Resumed = "cccccccc-3333-4333-8333-333333333333";
    private const string Thread = "dddddddd-4444-7444-8444-444444444444";

    /// <summary>
    /// After <c>/clear</c> the environment variable still names the conversation before it, and the file names the
    /// new one, so the file comes first. A file whose <c>procStart</c> is not the client's belongs to another
    /// process with the same pid.
    /// </summary>
    [Test]
    public async Task TheClientsOwnFileComesFirstThenTheEnvironmentThenTheCommandLineThenTheFolder()
    {
        using var scratch = await ScratchDirectory.CreateAsync("conversation-claude");
        var config = Path.Combine(scratch.Path, "config");
        var folder = Path.Combine(scratch.Path, "projects", "Apples");

        await WriteProcessFileAsync(config, ClientPid, ClientStarted, Live, folder);
        await WriteRecordAsync(config, folder, Live, padding: 3 * ClaudeCodeTitle.Window, Ai("Apples tab"));
        await WriteRecordAsync(config, folder, Stale, padding: 0, Prompt("the conversation before the clear"), Ai("Before the clear"));

        var reader = ConversationReader.Files;
        var memo = new ConversationMemo();

        var live = await reader.ReadAsync(KnownClaudeCode, Facts(config, sessionId: Stale), ClientPid, threadId: null, folder, memo);

        await Assert.That(live.Conversation).IsEqualTo(Live);
        await Assert.That(live.Name).IsEqualTo(new ConversationName("Apples tab", IsTitle: true));
        await Assert.That(live.Source).IsEqualTo(ConversationSource.ProcessFile);
        await Assert.That(live.NameSource).IsEqualTo(NameSource.AiTitle);

        // Another process's file, by its procStart: the environment answers.
        await WriteProcessFileAsync(config, ClientPid, ClientStarted + 1, Live, folder);

        var environment = await reader.ReadAsync(KnownClaudeCode, Facts(config, sessionId: Stale), ClientPid, threadId: null, folder, new ConversationMemo());

        await Assert.That(environment.Conversation).IsEqualTo(Stale);
        await Assert.That(environment.Name).IsEqualTo(new ConversationName("Before the clear", IsTitle: true));
        await Assert.That(environment.Source).IsEqualTo(ConversationSource.Environment);

        // No variable: the command line answers; and a session with no record is new.
        var commandLine = await reader.ReadAsync(KnownClaudeCode, Facts(config, commandLineSessionId: Resumed), ClientPid, threadId: null, folder, new ConversationMemo());

        await Assert.That(commandLine.Conversation).IsEqualTo(Resumed);
        await Assert.That(commandLine.Name).IsEqualTo(new ConversationName("unnamed conversation in Apples", IsTitle: false));
        await Assert.That(commandLine.Source).IsEqualTo(ConversationSource.CommandLine);
        await Assert.That(commandLine.NameSource).IsEqualTo(NameSource.NoRecordYet);

        // Nothing names a session: the app and its folder.
        var nothing = await reader.ReadAsync(KnownClaudeCode, Facts(config), ClientPid, threadId: null, folder, new ConversationMemo());

        await Assert.That(nothing.Conversation).IsNull();
        await Assert.That(nothing.Name).IsEqualTo(new ConversationName("Claude Code in Apples", IsTitle: false));
        await Assert.That(nothing.Source).IsEqualTo(ConversationSource.None);

        // An app whose records BrowserAI does not read gets no name at all.
        await Assert.That(await reader.ReadAsync("some-other-client", Facts(config, sessionId: Stale), ClientPid, threadId: null, folder, new ConversationMemo()))
            .IsEqualTo(ConversationReading.Unread);
    }

    /// <summary>
    /// The files are read again at every draw. A rename appends a title to the record, and a <c>/clear</c> moves the
    /// file to a session that has no record yet.
    /// </summary>
    [Test]
    public async Task ARenameAndAClearAreSeenAtTheNextRead()
    {
        using var scratch = await ScratchDirectory.CreateAsync("conversation-again");
        var config = Path.Combine(scratch.Path, "config");
        var folder = Path.Combine(scratch.Path, "projects", "Pears");
        var memo = new ConversationMemo();

        await WriteProcessFileAsync(config, ClientPid, ClientStarted, Live, folder);
        var record = await WriteRecordAsync(config, folder, Live, padding: 0, Prompt("sort the pears"), Ai("Sorting pears"));

        await Assert.That((await ConversationReader.Files.ReadAsync(KnownClaudeCode, Facts(config, sessionId: Live), ClientPid, null, folder, memo)).Name?.Text).IsEqualTo("Sorting pears");

        await File.AppendAllTextAsync(record, Custom("Pears, renamed") + "\n");

        await Assert.That((await ConversationReader.Files.ReadAsync(KnownClaudeCode, Facts(config, sessionId: Live), ClientPid, null, folder, memo)).Name?.Text).IsEqualTo("Pears, renamed");

        await WriteProcessFileAsync(config, ClientPid, ClientStarted, Resumed, folder);

        var cleared = await ConversationReader.Files.ReadAsync(KnownClaudeCode, Facts(config, sessionId: Live), ClientPid, null, folder, memo);

        await Assert.That(cleared.Conversation).IsEqualTo(Resumed);
        await Assert.That(cleared.Name).IsEqualTo(new ConversationName("unnamed conversation in Pears", IsTitle: false));
    }

    /// <summary>
    /// Claude Code 2.1.358 writes a rename at once into <c>custom-title.json</c> beside the record, and into the
    /// record again only at the end of each turn. During a long turn the new title is in neither end of the record.
    /// </summary>
    [Test]
    public async Task ARenameShowsThroughATurnLongerThanTheRecordsEnds()
    {
        using var scratch = await ScratchDirectory.CreateAsync("conversation-renamed");
        var config = Path.Combine(scratch.Path, "config");
        var folder = Path.Combine(scratch.Path, "projects", "Cherries");

        await WriteProcessFileAsync(config, ClientPid, ClientStarted, Live, folder);

        // Two windows of turns, the rename, two windows more, and the model's title last.
        var record = await WriteRecordAsync(config, folder, Live, padding: 2 * ClaudeCodeTitle.Window, Custom("Cherries, renamed"));
        var first = await File.ReadAllTextAsync(record);
        await File.AppendAllTextAsync(record, first.Replace(Custom("Cherries, renamed") + "\n", string.Empty, StringComparison.Ordinal) + Ai("Picking cherries") + "\n");

        // Without the file, the title the model gave is all that either end holds.
        await Assert.That((await read(ClientRecordFile.Files)).NameSource).IsEqualTo(NameSource.AiTitle);

        var beside = Path.Combine(Path.GetDirectoryName(record)!, Live);
        var titleFile = Path.Combine(beside, "custom-title.json");
        _ = Directory.CreateDirectory(beside);
        await File.WriteAllTextAsync(titleFile, """{"customTitle":"Cherries, renamed","by":"user","at":"2026-12-25T21:40:20.234Z"}""");

        var renamed = await read(ClientRecordFile.Files);

        await Assert.That(renamed.Name).IsEqualTo(new ConversationName("Cherries, renamed", IsTitle: true));
        await Assert.That(renamed.NameSource).IsEqualTo(NameSource.CustomTitle);

        // Half written once, it is read again; half written twice, the record answers.
        var tornOnce = new TornReads(tears: 1, "custom-title.json");
        await Assert.That((await read(tornOnce.Access)).Name?.Text).IsEqualTo("Cherries, renamed");
        await Assert.That(tornOnce.Reads).IsEqualTo(2);

        var tornTwice = new TornReads(tears: 2, "custom-title.json");
        await Assert.That((await read(tornTwice.Access)).Name?.Text).IsEqualTo("Picking cherries");
        await Assert.That(tornTwice.Reads).IsEqualTo(2).Because("a torn file was read more than twice");

        // A file that holds no title is no title.
        foreach (var nothing in (string[])["""{"customTitle":" \t "}""", """{"customTitle":7}""", """{"by":"user"}""", """["Cherries, renamed"]"""])
        {
            await File.WriteAllTextAsync(titleFile, nothing);
            await Assert.That((await read(ClientRecordFile.Files)).Name?.Text).IsEqualTo("Picking cherries").Because(nothing);
        }

        // The turn ends and the title is in the record's end again, later than the file's: the record's stands,
        // and the file is not opened.
        await File.WriteAllTextAsync(titleFile, """{"customTitle":"Cherries, renamed"}""");
        await File.AppendAllTextAsync(record, Custom("Cherries, renamed again") + "\n");

        var unasked = new TornReads(tears: 0, "custom-title.json");
        await Assert.That((await read(unasked.Access)).Name?.Text).IsEqualTo("Cherries, renamed again");
        await Assert.That(unasked.Reads).IsEqualTo(0);

        Task<ConversationReading> read(ClientRecordAccess access) =>
            new ConversationReader(access).ReadAsync(KnownClaudeCode, Facts(config), ClientPid, threadId: null, folder, new ConversationMemo());
    }

    /// <summary>
    /// The slug is Claude Code's rule for a project's folder name, as in its VS Code extension 2.1.296. When that
    /// rule changes, the search under every project folder still finds the record.
    /// </summary>
    [Test]
    public async Task ARecordIsFoundUnderAnotherProjectFolderWhenTheSlugNamesNone()
    {
        await Assert.That(ClaudeCodeRecords.Slug(@"C:\Source\SixFive7\BrowserAI\.work\client-tabs\proj\w2")).IsEqualTo("C--Source-SixFive7-BrowserAI--work-client-tabs-proj-w2");

        var deep = @"C:\" + string.Join(@"\", Enumerable.Repeat("a-long-folder-name", 14));
        var slug = ClaudeCodeRecords.Slug(deep);

        await Assert.That(slug.Length).IsGreaterThan(ClaudeCodeRecords.SlugWidth);
        await Assert.That(slug[..ClaudeCodeRecords.SlugWidth]).IsEqualTo(deep.Replace(':', '-').Replace('\\', '-')[..ClaudeCodeRecords.SlugWidth]);
        await Assert.That(slug[ClaudeCodeRecords.SlugWidth]).IsEqualTo('-');

        using var scratch = await ScratchDirectory.CreateAsync("conversation-scan");
        var config = Path.Combine(scratch.Path, "config");
        var folder = Path.Combine(scratch.Path, "projects", "Plums");
        var elsewhere = Path.Combine(config, "projects", "a-folder-the-slug-does-not-name");

        await WriteProcessFileAsync(config, ClientPid, ClientStarted, Live, folder);
        _ = Directory.CreateDirectory(elsewhere);
        await File.WriteAllTextAsync(Path.Combine(elsewhere, Live + ".jsonl"), Lines(Prompt("pick the plums"), Ai("Plum picking")));

        var found = await ConversationReader.Files.ReadAsync(KnownClaudeCode, Facts(config), ClientPid, null, folder, new ConversationMemo());

        await Assert.That(found.Name).IsEqualTo(new ConversationName("Plum picking", IsTitle: true));
    }

    /// <summary>Claude Code rewrites the file at every change of its status, so a read can meet it half written.</summary>
    [Test]
    public async Task AHalfWrittenFileIsReadOnceMoreAndThenPassedOver()
    {
        using var scratch = await ScratchDirectory.CreateAsync("conversation-torn");
        var config = Path.Combine(scratch.Path, "config");
        var folder = Path.Combine(scratch.Path, "projects", "Figs");

        await WriteProcessFileAsync(config, ClientPid, ClientStarted, Live, folder);
        _ = await WriteRecordAsync(config, folder, Live, padding: 0, Ai("Fig tab"));
        _ = await WriteRecordAsync(config, folder, Stale, padding: 0, Ai("Stale fig tab"));

        var tornOnce = new TornReads(tears: 1);
        var once = await new ConversationReader(tornOnce.Access).ReadAsync(KnownClaudeCode, Facts(config, sessionId: Stale), ClientPid, null, folder, new ConversationMemo());

        await Assert.That(once.Source).IsEqualTo(ConversationSource.ProcessFile);
        await Assert.That(once.Name?.Text).IsEqualTo("Fig tab");
        await Assert.That(tornOnce.Reads).IsEqualTo(2);

        var tornTwice = new TornReads(tears: 2);
        var twice = await new ConversationReader(tornTwice.Access).ReadAsync(KnownClaudeCode, Facts(config, sessionId: Stale), ClientPid, null, folder, new ConversationMemo());

        await Assert.That(twice.Source).IsEqualTo(ConversationSource.Environment);
        await Assert.That(twice.Name?.Text).IsEqualTo("Stale fig tab");
        await Assert.That(tornTwice.Reads).IsEqualTo(2).Because("a torn file was read more than twice");
    }

    /// <summary>
    /// Claude Code deletes its file when it exits, so the file has to be opened sharing delete, and no handle may
    /// stay open.
    /// </summary>
    [Test]
    public async Task AFileTheClientHoldsToWriteAndToDeleteIsStillReadAndLeftAlone()
    {
        using var scratch = await ScratchDirectory.CreateAsync("conversation-held");
        var config = Path.Combine(scratch.Path, "config");
        var folder = Path.Combine(scratch.Path, "projects", "Kiwis");

        var processFile = await WriteProcessFileAsync(config, ClientPid, ClientStarted, Live, folder);
        var record = await WriteRecordAsync(config, folder, Live, padding: 0, Prompt("weigh the kiwis"), Ai("Kiwi scales"));

        ConversationReading read;

        using (HeldLikeTheClient(processFile))
        using (HeldLikeTheClient(record))
        {
            read = await ConversationReader.Files.ReadAsync(KnownClaudeCode, Facts(config), ClientPid, null, folder, new ConversationMemo());
        }

        await Assert.That(read.Source).IsEqualTo(ConversationSource.ProcessFile);
        await Assert.That(read.Name?.Text).IsEqualTo("Kiwi scales");

        // The client's handles deleted both files as they closed. A name is free to be written again only when
        // every handle on it has gone, so the reader left none open.
        await File.WriteAllTextAsync(processFile, "{}");
        await File.WriteAllTextAsync(record, "{}");
    }

    /// <summary>
    /// Codex appends a line to <c>session_index.jsonl</c> each time a thread is named, so the last one counts.
    /// </summary>
    [Test]
    public async Task ACodexThreadIsNamedFromCodexsIndexByTheLastNameItWasGiven()
    {
        using var scratch = await ScratchDirectory.CreateAsync("conversation-codex");
        var home = Path.Combine(scratch.Path, "codex-home");
        var folder = Path.Combine(scratch.Path, "projects", "Lemons");
        var index = Path.Combine(home, "session_index.jsonl");
        var facts = new ConversationFacts(null, null, null, null, home);

        _ = Directory.CreateDirectory(home);
        await File.WriteAllTextAsync(index, Lines(
            Indexed("ffffffff-6666-7666-8666-666666666666", "Another thread"),
            Indexed(Thread, "Lemon list"),
            Indexed(Thread, "Lemon list, renamed")));

        var named = await ConversationReader.Files.ReadAsync(KnownCodex, facts, clientPid: null, Thread, folder, new ConversationMemo());

        await Assert.That(named.Conversation).IsEqualTo(Thread);
        await Assert.That(named.Name).IsEqualTo(new ConversationName("Lemon list, renamed", IsTitle: true));
        await Assert.That(named.Source).IsEqualTo(ConversationSource.CodexCall);
        await Assert.That(named.NameSource).IsEqualTo(NameSource.CodexIndex);

        // A thread the index does not name.
        var unnamed = await ConversationReader.Files.ReadAsync(KnownCodex, facts, null, "99999999-9999-7999-8999-999999999999", folder, new ConversationMemo());

        await Assert.That(unnamed.Name).IsEqualTo(new ConversationName("Codex in Lemons", IsTitle: false));
        await Assert.That(unnamed.Source).IsEqualTo(ConversationSource.CodexCall);

        // Before its first call there is no thread.
        var before = await ConversationReader.Files.ReadAsync(KnownCodex, facts, null, threadId: null, folder, new ConversationMemo());

        await Assert.That(before.Conversation).IsNull();
        await Assert.That(before.Name).IsEqualTo(new ConversationName("Codex in Lemons", IsTitle: false));

        // The last line half appended: read once more, and the whole index answers.
        var whole = await File.ReadAllTextAsync(index);
        var halfAppended = whole + Indexed(Thread, "Lemon list, renamed again")[..30];
        var reads = 0;
        var access = new ClientRecordAccess(
            async path => path == index && reads++ is 0 ? halfAppended : await ClientRecordFile.ReadAllAsync(path),
            ClientRecordFile.ReadEndsAsync,
            ClientRecordFile.FoldersIn,
            ClientRecordFile.ReadHeadAsync,
            ClientRecordFile.FilesUnder,
            CodexState.TitleOfAsync);

        await File.AppendAllTextAsync(index, Indexed(Thread, "Lemon list, renamed again") + "\n");

        var again = await new ConversationReader(access).ReadAsync(KnownCodex, facts, null, Thread, folder, new ConversationMemo());

        await Assert.That(again.Name?.Text).IsEqualTo("Lemon list, renamed again");
        await Assert.That(reads).IsEqualTo(2);
    }

    /// <summary>
    /// The rollout is laid out as Codex 0.162.0 does it: the project's instructions come first in a message of the
    /// <c>user</c> role, and the person's own message starts past the first 64 KB.
    /// </summary>
    [Test]
    public async Task ACodexThreadTheIndexDoesNotNameIsCalledByItsFirstMessageFromCodexsStateAndElseItsRollout()
    {
        const string Stated = Thread;
        const string Rolled = "eeeeeeee-5555-7555-8555-555555555555";
        const string Neither = "99999999-9999-7999-8999-999999999999";

        using var scratch = await ScratchDirectory.CreateAsync("conversation-codex-first");
        var home = Path.Combine(scratch.Path, "codex-home");
        var folder = Path.Combine(scratch.Path, "projects", "Lemons");
        var index = Path.Combine(home, "session_index.jsonl");
        var facts = new ConversationFacts(null, null, null, null, home);

        _ = Directory.CreateDirectory(home);
        await File.WriteAllTextAsync(index, Lines(Indexed("ffffffff-6666-7666-8666-666666666666", "Another thread")));

        var picks = string.Join(" ", Enumerable.Repeat("pick", 60));

        WriteState(home, (Stated, "Plan the lemon\r\n\tharvest,   then " + picks + " "));
        _ = await WriteRolloutAsync(home, Stated, "what the rollout says first");
        var rollout = await WriteRolloutAsync(home, Rolled, "Weigh the lemons\nand sort them");

        // In the state database: on one line, then cut past 200 characters.
        var stated = await ConversationReader.Files.ReadAsync(KnownCodex, facts, clientPid: null, Stated, folder, new ConversationMemo());
        var oneLine = "Plan the lemon harvest, then " + picks;

        await Assert.That(stated.Conversation).IsEqualTo(Stated);
        await Assert.That(stated.Name).IsEqualTo(new ConversationName(oneLine[..ClaudeCodeTitle.PromptWidth].Trim() + "...", IsTitle: true));
        await Assert.That(stated.NameSource).IsEqualTo(NameSource.CodexState);

        // Not in it: the rollout, held by the client as it is read.
        ConversationReading rolled;

        using (HeldLikeTheClient(rollout))
        {
            rolled = await ConversationReader.Files.ReadAsync(KnownCodex, facts, null, Rolled, folder, new ConversationMemo());
        }

        await Assert.That(rolled.Name).IsEqualTo(new ConversationName("Weigh the lemons and sort them", IsTitle: true));
        await Assert.That(rolled.NameSource).IsEqualTo(NameSource.CodexRollout);

        // The client's handle deleted the rollout as it closed, and the name is free only when every handle on
        // it has gone, so the reader left none open.
        await File.WriteAllTextAsync(rollout, "{}");

        // Neither: the app and its folder.
        var neither = await ConversationReader.Files.ReadAsync(KnownCodex, facts, null, Neither, folder, new ConversationMemo());

        await Assert.That(neither.Name).IsEqualTo(new ConversationName("Codex in Lemons", IsTitle: false));
        await Assert.That(neither.NameSource).IsEqualTo(NameSource.ClientAndFolder);

        // A name the index gives comes before the first message.
        await File.AppendAllTextAsync(index, Indexed(Stated, "Lemon harvest") + "\n");

        var named = await ConversationReader.Files.ReadAsync(KnownCodex, facts, null, Stated, folder, new ConversationMemo());

        await Assert.That(named.Name).IsEqualTo(new ConversationName("Lemon harvest", IsTitle: true));
        await Assert.That(named.NameSource).IsEqualTo(NameSource.CodexIndex);
    }

    /// <summary>
    /// Finding a rollout means walking every day Codex keeps, so the memo keeps where it is, and nothing of what it
    /// says. The text ends where a write in progress can have left half a record.
    /// </summary>
    [Test]
    public async Task ARolloutHalfWrittenAtItsFirstMessageIsReadOnceMoreAndIsLookedForOnce()
    {
        using var scratch = await ScratchDirectory.CreateAsync("conversation-codex-torn");
        var home = Path.Combine(scratch.Path, "codex-home");
        var folder = Path.Combine(scratch.Path, "projects", "Limes");
        var facts = new ConversationFacts(null, null, null, null, home);
        var rollout = await WriteRolloutAsync(home, Thread, "Squeeze the limes");
        var whole = await File.ReadAllTextAsync(rollout);
        var cut = whole.IndexOf("\"UserMessage\"", StringComparison.Ordinal) + 20;
        var heads = 0;
        var walks = 0;
        var access = new ClientRecordAccess(
            ClientRecordFile.ReadAllAsync,
            ClientRecordFile.ReadEndsAsync,
            ClientRecordFile.FoldersIn,
            async (path, bytes) => heads++ is 0 ? whole[..cut] : await ClientRecordFile.ReadHeadAsync(path, bytes),
            (path, pattern) =>
            {
                walks++;
                return ClientRecordFile.FilesUnder(path, pattern);
            },
            CodexState.TitleOfAsync);
        var reader = new ConversationReader(access);
        var memo = new ConversationMemo();

        var first = await reader.ReadAsync(KnownCodex, facts, null, Thread, folder, memo);

        await Assert.That(first.Name?.Text).IsEqualTo("Squeeze the limes");
        await Assert.That(heads).IsEqualTo(2);

        var second = await reader.ReadAsync(KnownCodex, facts, null, Thread, folder, memo);

        await Assert.That(second.Name?.Text).IsEqualTo("Squeeze the limes");
        await Assert.That(heads).IsEqualTo(3);
        await Assert.That(walks).IsEqualTo(1);
    }

    /// <summary>
    /// The files are the AI apps' own, so a member can be missing or of another kind in any release. It then counts as
    /// not there, and of a name twice the last one counts. Half of a surrogate pair is no JSON that fails to parse, so
    /// it is not tried again as a file read half written is: it throws, and the app and its folder are the name.
    /// </summary>
    [Test]
    public async Task AnOddMemberOfAnAppsOwnFileCountsAsNotThere()
    {
        const string Id = "\"sessionId\":\"" + Live + "\"";
        const string Start = "\"procStart\":\"134360637732277608\"";
        const string Broken = nameof(InvalidOperationException);

        (string File, string Reads)[] ofTheProcess =
        [
            ($"{{{Start},{Id},\"cwd\":\"f\"}}", Live + " f"),
            ($"{{\"procStart\":134360637732277608,{Id},\"cwd\":7}}", Live + " "),
            ($"{{{Start},{Id},\"cwd\":null}}", Live + " "),
            ($"{{{Start},\"sessionId\":7,{Id}}}", Live + " "),
            ($"{{{Start},{Id},\"sessionId\":7}}", "(none)"),
            ($"{{{Start},\"sessionId\":null}}", "(none)"),
            ($"{{{Start}}}", "(none)"),
            ($"{{{Start},\"sessionId\":\"\\ud83d\"}}", Broken),
            ($"{{{Start},{Id},\"cwd\":\"\\ud83d\"}}", Broken),
            ($"{{{Id}}}", "(none)"),
            ($"{{\"procStart\":null,{Id}}}", "(none)"),
            ($"{{\"procStart\":134360637732277608.5,{Id}}}", "(none)"),
            ($"{{\"procStart\":1343606377322776080000,{Id}}}", "(none)"),
            ($"{{\"procStart\":\"\\ud83d\",{Id}}}", Broken),
            ("[]", "(none)"),
        ];

        foreach (var (file, reads) in ofTheProcess)
        {
            await Assert.That(await Json.ReadingAsync(async () => await ClaudeCodeRecords.FromProcessFileAsync("config", ClientPid, ClientStarted, holding(file)) is { } read
                ? $"{read.SessionId} {read.Folder}"
                : null)).IsEqualTo(reads).Because(file);
        }

        (string File, string Reads)[] ofTheRename =
        [
            ("""{"customTitle":"Plums"}""", "Plums"),
            ("""{"customTitle":7,"customTitle":"Plums"}""", "Plums"),
            ("""{"customTitle":"Plums","customTitle":7}""", "(none)"),
            ("""{"customTitle":null}""", "(none)"),
            ("""{"customTitle":["Plums"]}""", "(none)"),
            ("""{"customTitle":" "}""", "(none)"),
            ("""{"customTitle":"\ud83d"}""", Broken),
            ("{}", "(none)"),
            ("7", "(none)"),
        ];

        foreach (var (file, reads) in ofTheRename)
        {
            await Assert.That(await Json.ReadingAsync(() => ClaudeCodeRecords.TitleFileOfAsync(@"C:\projects\p\s.jsonl", holding(file)))).IsEqualTo(reads).Because(file);
        }

        const string Named = "{\"id\":\"" + Thread + "\",\"thread_name\":\"Plums\"}";

        (string Line, string Reads)[] ofTheIndex =
        [
            ("{\"id\":\"" + Thread + "\",\"thread_name\":\"Pears\"}", "Pears"),
            ("{\"id\":\"" + Thread.ToUpperInvariant() + "\",\"thread_name\":\"\"}", "(none)"),
            ("{\"id\":\"" + Thread + "\",\"thread_name\":7}", "Plums"),
            ("{\"id\":\"" + Thread + "\",\"thread_name\":null}", "Plums"),
            ("{\"id\":\"" + Thread + "\"}", "Plums"),
            ("{\"id\":7,\"thread_name\":\"Pears\"}", "Plums"),
            ("{\"id\":null,\"thread_name\":\"Pears\"}", "Plums"),
            ("{\"thread_name\":\"\\ud83d\"}", "Plums"),
            ("{\"id\":\"\\ud83d\",\"thread_name\":\"Pears\"}", Broken),
            ("{\"id\":\"" + Thread + "\",\"thread_name\":\"\\ud83d\"}", Broken),
            ("[7]", "Plums"),
        ];

        foreach (var (line, reads) in ofTheIndex)
        {
            await Assert.That(await Json.ReadingAsync(() => CodexThreads.NameOfAsync("home", Thread, holding(Named + "\n" + line + "\n")))).IsEqualTo(reads).Because(line);
        }

        // One content of a person's message in a rollout.
        (string Content, string Reads)[] ofTheRollout =
        [
            ("""[{"type":"text","text":"Pick"},{"type":"text","text":"plums"}]""", "Pick\nplums"),
            ("""[{"type":7,"text":"Pick"},{"type":"text","text":7},{"type":"text"},7,{"type":"text","text":"plums"}]""", "plums"),
            ("""[{"type":"text","text":null}]""", "(none)"),
            ("\"plums\"", "(none)"),
            ("""[{"type":"text","text":"\ud83d"}]""", Broken),
        ];

        foreach (var (content, reads) in ofTheRollout)
        {
            var record = """{"type":"event_msg","payload":{"type":"item_completed","item":{"type":"UserMessage","content":""" + content + "}}}";

            await Assert.That(await Json.ReadingAsync(() => CodexThreads.FirstMessage(record).Message)).IsEqualTo(reads).Because(record);
        }

        foreach (var other in new[] { "\"type\":7,\"payload\":{}", "\"type\":\"event_msg\",\"payload\":7", "\"type\":\"event_msg\",\"payload\":{\"type\":null}", "\"type\":\"event_msg\",\"payload\":{\"type\":\"item_completed\",\"item\":{\"type\":7}}" })
        {
            await Assert.That(CodexThreads.FirstMessage("{\"UserMessage\":7," + other + "}")).IsEqualTo((null, false)).Because(other);
        }

        static Func<string, Task<string?>> holding(string text) => _ => Task.FromResult<string?>(text);
    }

    /// <summary>The last prompt can be a title, and a prompt can hold line breaks that would break a toast's line.</summary>
    [Test]
    public async Task ATitleIsShownOnOneLine()
    {
        using var scratch = await ScratchDirectory.CreateAsync("conversation-line");
        var config = Path.Combine(scratch.Path, "config");
        var folder = Path.Combine(scratch.Path, "projects", "Limes");

        await WriteProcessFileAsync(config, ClientPid, ClientStarted, Live, folder);
        _ = await WriteRecordAsync(config, folder, Live, padding: 0, Line(new JsonObject { ["type"] = "last-prompt", ["lastPrompt"] = "check the\nlogin\t\tpage  " }));

        var read = await ConversationReader.Files.ReadAsync(KnownClaudeCode, Facts(config), ClientPid, null, folder, new ConversationMemo());

        await Assert.That(read.Name).IsEqualTo(new ConversationName("check the login page", IsTitle: true));
        await Assert.That(read.NameSource).IsEqualTo(NameSource.LastPrompt);

        // A custom title of white space alone names nothing.
        await WriteProcessFileAsync(config, ClientPid, ClientStarted, Stale, folder);
        _ = await WriteRecordAsync(config, folder, Stale, padding: 0, Custom(" \t "));

        var blank = await ConversationReader.Files.ReadAsync(KnownClaudeCode, Facts(config), ClientPid, null, folder, new ConversationMemo());

        await Assert.That(blank.Name).IsEqualTo(new ConversationName("unnamed conversation in Limes", IsTitle: false));
    }

    [Test]
    public async Task AValueThatIsNotASessionIdIsNeverTakenForOne()
    {
        using var scratch = await ScratchDirectory.CreateAsync("conversation-shape");
        var config = Path.Combine(scratch.Path, "config");
        var folder = Path.Combine(scratch.Path, "projects", "Dates");

        // A record at the place a path climbing out of the projects folder would reach.
        await File.WriteAllTextAsync(Path.Combine(scratch.Path, "outside.jsonl"), Lines(Ai("Read from outside the projects folder")));

        var read = await ConversationReader.Files.ReadAsync(
            KnownClaudeCode,
            new ConversationFacts(config, ClientStarted, @"..\..\outside", "not-a-session-id", null),
            ClientPid,
            null,
            folder,
            new ConversationMemo());

        await Assert.That(read.Conversation).IsNull();
        await Assert.That(read.Name).IsEqualTo(new ConversationName("Claude Code in Dates", IsTitle: false));

        await Assert.That(SessionIds.Valid(Live)).IsEqualTo(Live);
        await Assert.That(SessionIds.Valid(Live.ToUpperInvariant())).IsEqualTo(Live.ToUpperInvariant());
        await Assert.That(SessionIds.Valid(Live[..35] + "g")).IsNull();
        await Assert.That(SessionIds.Valid(Live.Replace('-', '_'))).IsNull();
    }

    private const string KnownClaudeCode = "claude-code";
    private const string KnownCodex = "codex-mcp-client";

    private static ConversationFacts Facts(string config, string? sessionId = null, string? commandLineSessionId = null) =>
        new(config, ClientStarted, sessionId, commandLineSessionId, null);

    /// <summary>Writes Claude Code's file for one process, in the shape of 2.1.296.</summary>
    private static async Task<string> WriteProcessFileAsync(string config, int pid, long procStart, string sessionId, string folder)
    {
        var sessions = Path.Combine(config, "sessions");
        _ = Directory.CreateDirectory(sessions);

        var path = Path.Combine(sessions, pid.ToString(CultureInfo.InvariantCulture) + ".json");

        await File.WriteAllTextAsync(path, new JsonObject
        {
            ["pid"] = pid,
            ["sessionId"] = sessionId,
            ["cwd"] = folder,
            ["startedAt"] = 1791499016887,
            ["procStart"] = procStart.ToString(CultureInfo.InvariantCulture),
            ["version"] = "2.1.296",
            ["kind"] = "interactive",
            ["entrypoint"] = "claude-vscode",
            ["name"] = "derived-0c",
            ["nameSource"] = "derived",
            ["status"] = "idle",
        }.ToJsonString());

        return path;
    }

    /// <summary>Writes a session's record where the slug of its folder puts it, padded in the middle.</summary>
    private static async Task<string> WriteRecordAsync(string config, string folder, string sessionId, int padding, params string[] lines)
    {
        var project = Path.Combine(config, "projects", ClaudeCodeRecords.Slug(folder));
        _ = Directory.CreateDirectory(project);

        var path = Path.Combine(project, sessionId + ".jsonl");
        var text = new StringBuilder(Lines(Prompt("the first prompt of " + sessionId[..8])));

        // Padding: assistant turns that carry no field the rule reads.
        var turn = Line(new JsonObject { ["type"] = "assistant", ["message"] = new JsonObject { ["content"] = new string('x', 900) } }) + "\n";

        while (text.Length < padding)
        {
            _ = text.Append(turn);
        }

        _ = text.Append(Lines(lines));
        await File.WriteAllTextAsync(path, text.ToString());

        return path;
    }

    /// <summary>A handle on a file as Claude Code holds one: writing, and deleting it when it closes.</summary>
    private static FileStream HeldLikeTheClient(string path) =>
        new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.DeleteOnClose);

    private static string Lines(params string[] lines) => string.Join("\n", lines) + "\n";

    private static string Line(JsonObject record) => record.ToJsonString();

    private static string Prompt(string text) =>
        Line(new JsonObject { ["type"] = "user", ["message"] = new JsonObject { ["role"] = "user", ["content"] = text } });

    private static string Ai(string title) => Line(new JsonObject { ["type"] = "ai-title", ["aiTitle"] = title, ["sessionId"] = Live });

    private static string Custom(string title) => Line(new JsonObject { ["type"] = "custom-title", ["customTitle"] = title, ["sessionId"] = Live });

    private static string Indexed(string id, string name) =>
        Line(new JsonObject { ["id"] = id, ["thread_name"] = name, ["updated_at"] = "2026-10-08T22:49:45.7084484Z" });

    /// <summary>Writes Codex's state database, with the columns of 0.162.0 that BrowserAI reads.</summary>
    private static void WriteState(string home, params (string Id, string Title)[] threads)
    {
        using var database = BrowserAI.Storage.SqliteDatabase.OpenForWriting(Path.Combine(home, CodexState.FileName));

        database.Execute("CREATE TABLE threads (id TEXT PRIMARY KEY, rollout_path TEXT NOT NULL DEFAULT '', title TEXT NOT NULL, name TEXT)");

        foreach (var (id, title) in threads)
        {
            using var insert = database.Prepare("INSERT INTO threads (id, title) VALUES (?1, ?2)");

            insert.BindText(1, id).BindText(2, title).Run();
        }
    }

    /// <summary>
    /// Writes a thread's rollout as Codex 0.162.0 lays one out: its session record with Codex's own instructions, a
    /// message of the <c>user</c> role with the project's instructions, the world state, the person's message, its
    /// <c>UserMessage</c> record, and those of a later turn.
    /// </summary>
    private static async Task<string> WriteRolloutAsync(string home, string thread, string firstMessage)
    {
        var day = Path.Combine(home, "sessions", "2026", "10", "09");
        _ = Directory.CreateDirectory(day);

        var path = Path.Combine(day, $"rollout-2026-10-09T00-50-42-{thread}.jsonl");

        await File.WriteAllTextAsync(path, Lines(
            Line(new JsonObject { ["type"] = "session_meta", ["payload"] = new JsonObject { ["id"] = thread, ["cli_version"] = "0.162.0", ["base_instructions"] = new string('i', 22_000) } }),
            message("user", "# AGENTS.md instructions for the project\n\n" + new string('a', 34_000)),
            Line(new JsonObject { ["type"] = "world_state", ["payload"] = new JsonObject { ["state"] = new string('w', 36_000) } }),
            message("user", firstMessage),
            said(thread, firstMessage),
            message("assistant", "Done."),
            message("user", "and a later message"),
            said(thread, "and a later message")));

        return path;

        static string message(string role, string text) => Line(new JsonObject
        {
            ["type"] = "response_item",
            ["payload"] = new JsonObject
            {
                ["type"] = "message",
                ["role"] = role,
                ["content"] = new JsonArray(new JsonObject { ["type"] = role is "user" ? "input_text" : "output_text", ["text"] = text }),
            },
        });

        static string said(string thread, string text) => Line(new JsonObject
        {
            ["type"] = "event_msg",
            ["payload"] = new JsonObject
            {
                ["type"] = "item_completed",
                ["thread_id"] = thread,
                ["item"] = new JsonObject
                {
                    ["type"] = "UserMessage",
                    ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text, ["text_elements"] = new JsonArray() }),
                },
            },
        });
    }

    /// <summary>The product's reads, except that one file comes back half written a given number of times.</summary>
    /// <param name="tears">How many reads of that file come back torn.</param>
    /// <param name="file">The file's name, or the per-process file's when null.</param>
    private sealed class TornReads(int tears, string? file = null)
    {
        private readonly string _file = file ?? (ClientPid.ToString(CultureInfo.InvariantCulture) + ".json");

        public int Reads { get; private set; }

        public ClientRecordAccess Access => new(
            async path =>
            {
                var whole = await ClientRecordFile.ReadAllAsync(path);

                if (!string.Equals(Path.GetFileName(path), _file, StringComparison.OrdinalIgnoreCase) || whole is null)
                {
                    return whole;
                }

                return ++Reads <= tears ? whole[..(whole.Length / 2)] : whole;
            },
            ClientRecordFile.ReadEndsAsync,
            ClientRecordFile.FoldersIn,
            ClientRecordFile.ReadHeadAsync,
            ClientRecordFile.FilesUnder,
            CodexState.TitleOfAsync);
    }
}
