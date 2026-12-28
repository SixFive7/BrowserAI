// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Proxy;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A session destroyed at the same moment as somebody looks into it: the destroy removes all
/// of it, nothing the look does brings a file back, and each caller reads what happened.
/// </summary>
/// <remarks>
/// <para>
/// <b>What stops a deletion is the look's open record.</b> A look takes no lock, and SQLite
/// opens <c>browserai.data</c>, <c>-wal</c> and <c>-shm</c> without sharing their deletion, so
/// for as long as a look reads the record or writes its row, Windows refuses to delete the
/// three. Measured 2026-12-28 (<c>internals/kb/windows/processes.md</c>). Until that day the destroy took
/// the refusal for the end of it: it left the folder with the record in it, answered that the
/// record was gone, and told its caller not to ask again.
/// </para>
/// <para>
/// <b>How the two are made to meet.</b> A look has the record open for milliseconds, so these
/// arms open it with the same call a look makes and keep it open until the destroy has tried to
/// delete it, which shows in <c>browserai.lock</c>: the last pass removes that file after it has
/// tried the record, and no pass before it can. <see cref="LooksNeverStopADestroyAndAreToldWhatIsTrue"/>
/// runs whole looks beside whole destroys, as a race.
/// </para>
/// </remarks>
internal sealed class DestroyBesideALookTests
{
    /// <summary>The folder every chat of these arms runs in.</summary>
    private const string ChatsFolder = @"C:\Source\OutlookAI";

    /// <summary>What a look is told about a session that is no longer there, in every one of its answers.</summary>
    private const string NothingThere = "nothing to catch up on";

    /// <summary>What an answer says of a session that is being deleted while it is read.</summary>
    private const string BeingDestroyed = "in use: no, it is being destroyed";

    /// <summary>What an answer says of a destroy that was cut off.</summary>
    private const string NotFinished = "and it has not finished. What it had deleted is gone";

    /// <summary>How long a wait of this file pauses between two questions.</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(5);

    /// <summary>
    /// A destroy that meets a look reading the record waits for it, and then removes the record
    /// and the folder.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ADestroyWaitsForALookThatIsReadingTheRecord()
    {
        await using var sessions = await NewSessionsAsync(TestDefaults.InProcessHang);
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var directory = await ClosedSessionAsync(rig, sessions, "destroyed-while-read");
        var path = SessionPath.For(directory);
        var destroyer = await rig.ConnectAsync(KnownClients.Codex, folder: ChatsFolder);

        Task<JsonObject> destroying;

        // The open and the read of a look, which here has not finished reading.
        await using (var look = await SessionStore.OpenForReadingAsync(path.DataFile))
        {
            _ = await look.LogRowsAsync(0, -1);

            destroying = DestroyAsync(destroyer, directory);

            await PastTheRecordAsync(path, destroying);
            await Assert.That(File.Exists(path.DataFile)).IsTrue();
        }

        await AssertAllOfItWentAsync(await destroying, directory);
    }

    /// <summary>
    /// A look that writes its row into a record that is being deleted makes SQLite's two files
    /// beside it again, and they go with the record.
    /// </summary>
    /// <remarks>
    /// <b>The one way a look brings a file back.</b> It had the record open before the destroy
    /// let go of it, so the row lands in a file nobody will read again, and SQLite makes
    /// <c>-wal</c> and <c>-shm</c> for it. A look that opens the record later than that finds
    /// none and makes none, which
    /// <c>SessionLookTests.ARowForARecordThatIsGoneMakesNoNewOne</c> holds.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ALookWritingItsRowIntoARecordBeingDeletedLeavesNothingBehind()
    {
        await using var sessions = await NewSessionsAsync(TestDefaults.InProcessHang);
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var directory = await ClosedSessionAsync(rig, sessions, "destroyed-while-written");
        var path = SessionPath.For(directory);
        var journal = $"{path.DataFile}-wal";
        var destroyer = await rig.ConnectAsync(KnownClients.Codex, folder: ChatsFolder);

        Task<JsonObject> destroying;

        // Opened as a look opens it to write its row, and at that point not a statement made.
        using (var look = SqliteDatabase.OpenExistingForWriting(path.DataFile))
        {
            destroying = DestroyAsync(destroyer, directory);

            await PastTheRecordAsync(path, destroying);

            look.Execute(
                "INSERT INTO log (at, tool, why, outcome, settled_at, failure) VALUES "
                + $"('2026-12-28T12:00:00.0000000+01:00', '{SessionToolSurface.CatchUp}', 'looking while it was being destroyed', 'successful', '2026-12-28T12:00:00.0000000+01:00', NULL);");

            // The positive control: the look did bring a file back.
            await Assert.That(File.Exists(journal)).IsTrue();
        }

        await AssertAllOfItWentAsync(await destroying, directory);
    }

    /// <summary>
    /// A destroy whose record something keeps open to the end says that the session is still
    /// there and to ask again, and asking again finishes it.
    /// </summary>
    /// <remarks>
    /// <b>The two halves of the answer agree with the disk.</b> The record stands, so the
    /// session is still a session: it stays in BrowserAI's index, a listing shows it, and a
    /// second destroy finds it. Until 2026-12-28 the answer said that the record was gone, the
    /// index forgot a session that was there, and the caller was told that a second call would
    /// be refused.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ADestroyWhoseRecordStaysOpenSaysSoAndASecondOneFinishesIt()
    {
        const string Name = "destroyed-while-held";

        await using var sessions = await NewSessionsAsync(TimeSpan.FromMilliseconds(300));
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var directory = await ClosedSessionAsync(rig, sessions, Name);
        var path = SessionPath.For(directory);
        var destroyer = await rig.ConnectAsync(KnownClients.Codex, folder: ChatsFolder);

        JsonObject first;

        await using (var holder = await SessionStore.OpenForReadingAsync(path.DataFile))
        {
            _ = await holder.LogRowsAsync(0, -1);
            first = await DestroyAsync(destroyer, directory);
        }

        var told = HostConnection.TextOf(first);

        // What it left is named, the record among it.
        await DestroyAnswer.AccountsForWhatItLeftAsync(told, (bool?)first["isError"], directory);
        await Assert.That((bool?)first["isError"]).IsTrue().Because(told);
        await Assert.That(File.Exists(path.DataFile)).IsTrue();
        await Assert.That((DestroyAnswer.SurvivorsNamedIn(told)?.Listed ?? []).Any(line => line.StartsWith($"{path.DataFile}:", StringComparison.OrdinalIgnoreCase)))
            .IsTrue()
            .Because(told);

        // The session is still there, for a listing and for the caller.
        await Assert.That(told).Contains("The session is NOT destroyed yet").Because(told);
        await Assert.That(told).Contains($"Call {SessionToolSurface.Destroy} on").Because(told);
        await Assert.That(told).DoesNotContain("IS destroyed").Because(told);
        await Assert.That(told).DoesNotContain("Do NOT call").Because(told);
        await Assert.That(HostConnection.TextOf(await ListAsync(destroyer, sessions.Root))).Contains(Name);

        // And the call it asked for does what it says.
        await AssertAllOfItWentAsync(await DestroyAsync(destroyer, directory), directory);
        await Assert.That(HostConnection.TextOf(await ListAsync(destroyer, sessions.Root))).DoesNotContain(Name);
    }

    /// <summary>
    /// A look and a listing of a session that is being destroyed say that, and conclude nothing
    /// from what the destroy has already deleted.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> The destroy is kept from ending by a record somebody reads, so by
    /// the time of the look the profile and the guard are gone. The look answered that nothing
    /// held the session and that nothing had signed in through it yet.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ALookAtASessionThatIsBeingDestroyedSaysSo()
    {
        await using var sessions = await NewSessionsAsync(TestDefaults.InProcessHang);
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var directory = await ClosedSessionAsync(rig, sessions, "looked-at-while-destroyed");
        var path = SessionPath.For(directory);
        var destroyer = await rig.ConnectAsync(KnownClients.Codex, folder: ChatsFolder);
        var looker = await rig.ConnectAsync(KnownClients.ClaudeCode, folder: ChatsFolder);

        Task<JsonObject> destroying;

        await using (var held = await SessionStore.OpenForReadingAsync(path.DataFile))
        {
            _ = await held.LogRowsAsync(0, -1);

            destroying = DestroyAsync(destroyer, directory);

            await PastTheRecordAsync(path, destroying);

            var looked = HostConnection.TextOf(await LookAsync(looker, directory));
            var listed = HostConnection.TextOf(await ListAsync(looker, sessions.Root));

            await Assert.That(looked).Contains(BeingDestroyed).Because(looked);
            await Assert.That(looked).Contains("which does not say that nothing signed in (").Because(looked);
            await Assert.That(looked).DoesNotContain("so nothing has signed in").Because(looked);
            await Assert.That(looked).DoesNotContain(NotFinished).Because(looked);
            await Assert.That(listed).Contains(BeingDestroyed).Because(listed);
            await Assert.That(listed).DoesNotContain(NotFinished).Because(listed);
        }

        await AssertAllOfItWentAsync(await destroying, directory);
    }

    /// <summary>
    /// The destroy of another BrowserAI, which this one learns of from the record, is told as a
    /// destroy for as long as it holds the session, and as one that has not finished once
    /// nothing holds it.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> A look said <i>"in use: YES"</i> of a session whose only holder
    /// was deleting it. The record is written here by the calls a destroy makes, and the destroy
    /// goes no further, as one whose process was ended.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ADestroyOfAnotherBrowserAiIsReadOffTheRecord()
    {
        await using var sessions = await NewSessionsAsync(TestDefaults.InProcessHang);
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var directory = await ClosedSessionAsync(rig, sessions, "destroyed-by-another");
        var path = SessionPath.For(directory);
        var looker = await rig.ConnectAsync(KnownClients.ClaudeCode, folder: ChatsFolder);
        var record = (await SessionLock.ReadRecordAsync(path))!;

        await using (var taken = (await SessionLock.TryAcquireAsync(
            path,
            new SessionLockRequest { Browser = record.Browser, Purpose = record.Purpose },
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance)).Acquired!)
        {
            await taken.AppendLifecycleAsync(RecordFields.DestroyBegun, "the work here is done");

            foreach (var answer in new[] { await LookAsync(looker, directory), await ListAsync(looker, sessions.Root) })
            {
                var text = HostConnection.TextOf(answer);

                await Assert.That(text).Contains(BeingDestroyed).Because(text);
                await Assert.That(text).DoesNotContain("in use: YES").Because(text);
            }
        }

        foreach (var answer in new[] { await LookAsync(looker, directory), await ListAsync(looker, sessions.Root) })
        {
            var text = HostConnection.TextOf(answer);

            await Assert.That(text).DoesNotContain(BeingDestroyed).Because(text);
            await Assert.That(text).Contains(NotFinished).Because(text);
            await Assert.That(text).Contains("which gave the reason \"the work here is done\"").Because(text);
        }
    }

    /// <summary>
    /// A session whose destroy was cut off says so to whoever meets it: in a listing, a look, the
    /// refusal of an init there and the answer of the resume that opens it again, after which a
    /// listing has nothing more to say of it.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> A resume opened such a session on an empty profile, beside a log
    /// that could speak of a login, and said nothing of the destroy.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ASessionWhoseDestroyWasCutOffSaysSoInEveryAnswerAboutIt()
    {
        await using var sessions = await NewSessionsAsync(TimeSpan.FromMilliseconds(300));
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var directory = await ClosedSessionAsync(rig, sessions, "destroy-cut-off");
        var client = await rig.ConnectAsync(KnownClients.ClaudeCode, folder: ChatsFolder);

        await using (var held = await SessionStore.OpenForReadingAsync(SessionPath.For(directory).DataFile))
        {
            _ = await held.LogRowsAsync(0, -1);

            var destroyed = await DestroyAsync(client, directory);

            await Assert.That((bool?)destroyed["isError"]).IsTrue().Because(HostConnection.TextOf(destroyed));
        }

        JsonObject open(string argument, string text) => new()
        {
            ["directory"] = directory,
            [argument] = text,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        };

        var listed = HostConnection.TextOf(await ListAsync(client, sessions.Root));
        var looked = HostConnection.TextOf(await LookAsync(client, directory));
        var made = await client.CallAsync(SessionToolSurface.Init, open("purpose", "a new session in the same place"));
        var resumed = await client.CallAsync(SessionToolSurface.Resume, open("why", "picking the session up again"));

        await Assert.That((bool?)made["isError"]).IsTrue().Because(HostConnection.TextOf(made));
        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(resumed));

        foreach (var text in new[] { listed, looked, HostConnection.TextOf(made), HostConnection.TextOf(resumed) })
        {
            await Assert.That(text).Contains($"A {SessionToolSurface.Destroy} of this session began at ").Because(text);
            await Assert.That(text).Contains("which gave the reason \"the suite destroying a session somebody looks at\"").Because(text);
            await Assert.That(text).Contains(NotFinished).Because(text);
            await Assert.That(text).DoesNotContain(BeingDestroyed).Because(text);
        }

        await Assert.That(looked).DoesNotContain("so nothing has signed in").Because(looked);

        // Whoever opened it was told, and what the destroy deleted is still gone.
        listed = HostConnection.TextOf(await ListAsync(client, sessions.Root));
        looked = HostConnection.TextOf(await LookAsync(client, directory));

        await Assert.That(listed).DoesNotContain(NotFinished).Because(listed);
        await Assert.That(listed).Contains("in use: YES -- this BrowserAI process is driving it right now.").Because(listed);
        await Assert.That(looked).Contains(NotFinished).Because(looked);
        await Assert.That(looked).DoesNotContain(BeingDestroyed).Because(looked);
    }

    /// <summary>
    /// What the arms here set by hand is, in the product, the wait for a holder of a file it
    /// replaces, and it ends before a peer waiting for the directory gives up.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheProductWaitsForAHeldRecordAsLongAsForAFileItReplaces()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);

        await Assert.That(sessions.Environment.HeldRecordPatience).IsEqualTo(SessionTimes.RenameBudget);
        await Assert.That(sessions.Environment.HeldRecordPatience).IsLessThan(LockScopes.PerDirectoryGate);
    }

    /// <summary>
    /// Looks from four chats and two BrowserAIs beside the destroy of the session they look at,
    /// round after round: every destroy removes everything, and every look is answered or told
    /// that there is nothing to catch up on.
    /// </summary>
    /// <remarks>
    /// <b>A race, run as one</b>, over the interleavings the arms above do not name. What it
    /// must never find is a destroy that failed, a folder that stayed, or a look that was told
    /// something untrue: that a record which has gone "is there", or that a folder which has
    /// gone may still hold something.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task LooksNeverStopADestroyAndAreToldWhatIsTrue()
    {
        const int Rounds = 8;
        const int LooksEach = 4;

        await using var sessions = await NewSessionsAsync(TestDefaults.InProcessHang);
        await using var rig = await SessionHostRig.StartAsync(sessions);
        await using var otherSessions = await NewSessionsAsync(TestDefaults.InProcessHang);
        await using var other = await SessionHostRig.StartAsync(otherSessions);

        var destroyer = await rig.ConnectAsync(KnownClients.ClaudeCode, folder: ChatsFolder);

        HostConnection[] lookers =
        [
            await rig.ConnectAsync(KnownClients.Codex, folder: ChatsFolder),
            await rig.ConnectAsync(KnownClients.ClaudeCode, folder: ChatsFolder),
            await other.ConnectAsync(KnownClients.Codex, folder: ChatsFolder),
            await other.ConnectAsync(KnownClients.ClaudeCode, folder: ChatsFolder),
        ];

        var wrong = new List<string>();
        var answered = 0;

        for (var round = 0; round < Rounds; round++)
        {
            var directory = await ClosedSessionAsync(rig, sessions, $"destroyed-beside-looks-{round}");

            // A saved login is the one file a look opens beside the record.
            await File.WriteAllTextAsync(Path.Combine(Directory.CreateDirectory(Path.Combine(directory, SessionLayout.OutputFolderName)).FullName, "login.json"), SavedLogin);

            var looks = lookers.Select(looker => LooksAsync(looker, directory, LooksEach)).ToArray();
            var destroyed = await DestroyAsync(destroyer, directory);
            var left = Directory.Exists(directory);
            var answers = (await Task.WhenAll(looks)).SelectMany(each => each).ToList();

            if ((bool?)destroyed["isError"] is true || left || Directory.Exists(directory))
            {
                wrong.Add($"round {round}, the destroy: {HostConnection.TextOf(destroyed)}");
            }

            answered += answers.Count(answer => (bool?)answer["isError"] is not true);
            wrong.AddRange(answers
                .Select(answer => (Refused: (bool?)answer["isError"] is true, Text: HostConnection.TextOf(answer)))
                .Where(answer => answer.Refused != answer.Text.Contains(NothingThere, StringComparison.Ordinal)
                    || answer.Text.Contains("UNKNOWN, not empty", StringComparison.Ordinal))
                .Select(answer => $"round {round}, a look: {answer.Text}"));
        }

        await Assert.That(string.Join(Environment.NewLine, wrong)).IsEmpty();

        // Not vacuous: some of the looks were in time.
        await Assert.That(answered).IsGreaterThan(0);
    }

    /// <summary>
    /// A record that goes between the question whether it is there and the open is no record,
    /// and never one that "is there" and cannot be read.
    /// </summary>
    /// <remarks>
    /// <b>The gap between the two is held open on purpose.</b> A handle that shares nothing but
    /// deletion refuses SQLite's open and allows the delete, and SQLite asks again for 1.4 s
    /// before it gives up, measured 2026-12-28. A round in which the reader had given up before
    /// the file went says nothing about the gap, so it is run again.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ARecordThatGoesWhileItIsBeingOpenedIsNoRecord()
    {
        const int Attempts = 20;

        using var scratch = await ScratchDirectory.CreateAsync("record-goes-while-opened");

        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            var path = SessionPath.For(Path.Combine(scratch.Path, $"session-{attempt}"));

            _ = Directory.CreateDirectory(path.FullPath);
            await (await SessionStore.OpenForWritingAsync(path.DataFile)).CloseAsync();

            await using var refusing = new FileStream(path.DataFile, FileMode.Open, FileAccess.Read, FileShare.Delete, bufferSize: 1, FileOptions.Asynchronous);

            var reading = SessionLock.ReadRecordAsync(path);

            await Task.Delay(TimeSpan.FromMilliseconds(200));

            var stillOpening = !reading.IsCompleted;

            File.Delete(path.DataFile);

            if (stillOpening)
            {
                await Assert.That(await reading).IsNull();
                return;
            }

            // It gave up while the file was there, which is the other answer and a true one.
            _ = await Assert.That(async () => await reading).Throws<SessionRecordException>();
        }

        Assert.Fail($"In {Attempts} attempts the reader never had the record half open when it was deleted, so nothing was tested.");
    }

    /// <summary>
    /// A look that meets a deletion's own handle on a file of the record asks again, where it
    /// used to say that BrowserAI could not read the record.
    /// </summary>
    /// <remarks>
    /// <b>In two halves, because the handle is there for an instant.</b> The first keeps one on
    /// the <c>-shm</c>, as a deletion has it, and finds what SQLite makes of it. The second
    /// hands that refusal to the reader of the record, and counts how often it asks.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ALookThatMeetsADeletionsHandleAsksAgain()
    {
        using var scratch = await ScratchDirectory.CreateAsync("look-meets-a-deletion");
        var path = SessionPath.For(scratch.Path);
        var shared = $"{path.DataFile}-shm";

        await (await SessionStore.OpenForWritingAsync(path.DataFile)).CloseAsync();
        await File.WriteAllBytesAsync(shared, []);

        SqliteException? met;

        // It asks for what a deletion asks for, shares everything, and still refuses SQLite.
        await using (new FileStream(shared, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.Asynchronous | FileOptions.DeleteOnClose))
        {
            met = await Assert.That(async () => await (await SessionStore.OpenForReadingAsync(path.DataFile)).CloseAsync()).Throws<SqliteException>();
        }

        await Assert.That(met!.Result).IsEqualTo(Sqlite.CannotOpen);

        // The record was there all along, so the same open a moment later reads it.
        await Assert.That(await TimesAskedAsync(path, met.Result, SessionTimes.RenameBudget)).IsEqualTo(2);
        await Assert.That(await TimesAskedAsync(path, Sqlite.ReadOnly, SessionTimes.RenameBudget)).IsEqualTo(2);

        // An answer is taken for one, and so is everything by a caller that has no time.
        await Assert.That(await TimesAskedAsync(path, Sqlite.NotADatabase, SessionTimes.RenameBudget)).IsEqualTo(1);
        await Assert.That(await TimesAskedAsync(path, met.Result, TimeSpan.Zero)).IsEqualTo(1);
    }

    /// <summary>How often a reader of a store asks when the first time is refused and the second is not.</summary>
    /// <param name="path">The session.</param>
    /// <param name="refusal">The code the first time is refused with.</param>
    /// <param name="patience">The reader's patience.</param>
    /// <returns>The number of times.</returns>
    private static async Task<int> TimesAskedAsync(SessionPath path, int refusal, TimeSpan patience)
    {
        var asked = 0;

        try
        {
            return await SessionLock.ReadStoreAsync(
                path,
                _ => Interlocked.Increment(ref asked) is 1 ? throw new SqliteException(refusal, "refused once by the suite") : asked,
                patience);
        }
        catch (SqliteException)
        {
            return asked;
        }
    }

    /// <summary>
    /// A look whose session goes after it was found is told so, for the page of the log and for
    /// the folder.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ALookWhoseSessionGoesHalfwayIsToldThatItWent()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-goes-halfway");
        var gone = SessionPath.For(Path.Combine(scratch.Path, "destroyed-meanwhile"));

        // The record, between the look's first read of it and its page.
        var refused = await Assert.That(async () => await SessionManager.PageOfAsync(gone, skip: 0, page: 1)).Throws<SessionToolException>();

        await Assert.That(refused!.Message).Contains(NothingThere);
        await Assert.That(refused.Message).DoesNotContain("could not be read");
        await Assert.That(Directory.Exists(gone.FullPath)).IsFalse();

        // One that is there and cannot be read is still told as that.
        var damaged = SessionPath.For(Path.Combine(scratch.Path, "damaged"));

        _ = Directory.CreateDirectory(damaged.FullPath);
        await File.WriteAllTextAsync(damaged.DataFile, new string('x', 4096));

        var unreadable = await Assert.That(async () => await SessionManager.PageOfAsync(damaged, skip: 0, page: 1)).Throws<SessionToolException>();

        await Assert.That(unreadable!.Message).Contains("could not be read for page 1");

        // The folder, between the page and the walk.
        var text = new StringBuilder();

        await SessionManager.AppendWhatIsHereNowAsync(text, gone, DateTimeOffset.Now);

        await Assert.That(text.ToString()).Contains("the directory is gone");
        await Assert.That(text.ToString()).DoesNotContain("UNKNOWN");
    }

    /// <summary>
    /// A look reads a saved login without stopping its deletion.
    /// </summary>
    /// <remarks>
    /// <b>The other file sits on a handle that deletes it when it closes</b>, and beside such a
    /// handle Windows admits only an open that shares deletion. So a read that does not share
    /// it, which would refuse a destroy for as long as it lasts, is refused here, and the login
    /// then goes unnamed.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ALookReadsASavedLoginWithoutStoppingItsDeletion()
    {
        using var scratch = await ScratchDirectory.CreateAsync("login-read-beside-a-delete");
        var login = Path.Combine(Directory.CreateDirectory(Path.Combine(scratch.Path, SessionLayout.OutputFolderName)).FullName, "login.json");

        await File.WriteAllTextAsync(login, SavedLogin);

        await using var deleting = new FileStream(login, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.Asynchronous | FileOptions.DeleteOnClose);

        var contents = await SessionInventory.OfAsync(SessionPath.For(scratch.Path));

        await Assert.That(string.Join(", ", contents.Sensitive.Select(group => $"{group.Kind} {group.Files.Count}"))).IsEqualTo($"{SensitiveKind.SavedLogin} 1");
    }

    /// <summary>What <c>browser_storage_state</c> writes for a browser that holds nothing.</summary>
    private const string SavedLogin = "{\"cookies\":[],\"origins\":[]}";

    /// <summary>
    /// Waits until the destroy has tried to delete the record and gone on, or has answered.
    /// </summary>
    /// <remarks>
    /// A closed session keeps its <c>browserai.lock</c>, and the destroy that takes the session
    /// holds the file until its last pass, which removes it after it has tried the record: the
    /// walk deletes a folder's files in the order NTFS lists them, by name.
    /// </remarks>
    /// <param name="path">The session.</param>
    /// <param name="destroying">The destroy.</param>
    /// <returns>The wait.</returns>
    private static async Task PastTheRecordAsync(SessionPath path, Task destroying)
    {
        while (!destroying.IsCompleted && await GuardIsThereAsync(path))
        {
            await Task.Delay(PollInterval);
        }
    }

    private static async Task<bool> GuardIsThereAsync(SessionPath path)
    {
        try
        {
            return await LockFile.ReadAsync(path.LockFile) is not null;
        }
        catch (Exception replacing) when (replacing is IOException or UnauthorizedAccessException)
        {
            // Refused for the instant of a rename or a deletion, so it is there or was a moment ago.
            return true;
        }
    }

    /// <summary>A destroy that left nothing said so, and nothing is there.</summary>
    private static async Task AssertAllOfItWentAsync(JsonObject answer, string directory)
    {
        var told = HostConnection.TextOf(answer);

        await DestroyAnswer.AccountsForWhatItLeftAsync(told, (bool?)answer["isError"], directory);
        await Assert.That((bool?)answer["isError"]).IsNotEqualTo(true).Because(told);
        await Assert.That(Directory.Exists(directory)).IsFalse().Because(told);
    }

    private static async Task<List<JsonObject>> LooksAsync(HostConnection looker, string directory, int times)
    {
        var answers = new List<JsonObject>();

        for (var look = 0; look < times; look++)
        {
            answers.Add(await looker.CallAsync(SessionToolSurface.CatchUp, new JsonObject
            {
                ["session"] = directory,
                ["why"] = $"look {look} beside a destroy",
            }));
        }

        return answers;
    }

    private static Task<JsonObject> DestroyAsync(HostConnection connection, string directory) =>
        connection.CallAsync(SessionToolSurface.Destroy, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite destroying a session somebody looks at",
        });

    private static Task<JsonObject> LookAsync(HostConnection connection, string directory) =>
        connection.CallAsync(SessionToolSurface.CatchUp, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite looking at a session around its destroy",
        });

    private static Task<JsonObject> ListAsync(HostConnection connection, string root) =>
        connection.CallAsync(SessionToolSurface.List, new JsonObject { ["directory"] = root });

    private static Task<RigSessionEnvironment> NewSessionsAsync(TimeSpan heldRecordPatience) =>
        RigSessionEnvironment.CreateAsync(
            child => child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour(),
            opensDefaultSession: false,
            heldRecordPatience: heldRecordPatience);

    /// <summary>A session one chat made and left with no browser open, so BrowserAI let it go.</summary>
    private static async Task<string> ClosedSessionAsync(SessionHostRig rig, RigSessionEnvironment sessions, string name)
    {
        var opener = await rig.ConnectAsync(KnownClients.ClaudeCode, folder: ChatsFolder);
        var directory = Path.Combine(sessions.Root, name);

        var opened = await opener.CallAsync(SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session somebody looks at while it is destroyed",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        if ((bool?)opened["isError"] is true)
        {
            throw new InvalidOperationException($"The rig could not open '{directory}': {HostConnection.TextOf(opened)}");
        }

        await opener.EndAsync();

        return rig.Host.Sessions.Find(directory) is null
            ? directory
            : throw new InvalidOperationException($"'{directory}' is still held after its client went.");
    }
}
