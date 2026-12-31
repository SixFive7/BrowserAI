// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Proxy;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A session is destroyed at the moment somebody looks into it: the destroy removes all of it, the look brings no
/// file back, and each caller reads what happened.
/// </summary>
/// <remarks>
/// A look takes no lock, and SQLite opens <c>browserai.data</c>, <c>-wal</c> and <c>-shm</c> without sharing their
/// deletion, so Windows refuses to delete them while a look has them open. That lasts milliseconds. The tests open
/// the record as a look does and keep it open until the destroy has tried to delete it, which
/// <see cref="PastTheRecordAsync"/> reads off <c>browserai.lock</c>.
/// </remarks>
internal sealed class DestroyBesideALookTests
{
    /// <summary>The folder every conversation of these tests runs in.</summary>
    private const string ChatsFolder = @"C:\Source\OutlookAI";

    /// <summary>What a look is told about a session that is no longer there, in every one of its answers.</summary>
    private const string NothingThere = "nothing to catch up on";

    /// <summary>What an answer says of a session that is being deleted while it is read.</summary>
    private const string BeingDestroyed = "in use: no, it is being destroyed";

    /// <summary>What an answer says of a destroy that was cut off.</summary>
    private const string NotFinished = "and it has not finished. What it had deleted is gone";

    /// <summary>How long a wait of this file pauses between two questions.</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(5);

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
    /// A look that has the record open before the destroy lets go of it writes its row into a file nobody reads again,
    /// and SQLite makes <c>-wal</c> and <c>-shm</c> for that. A look that opens later finds no record and makes none:
    /// <c>SessionLookTests.ARowForARecordThatIsGoneMakesNoNewOne</c>.
    /// </summary>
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

        // Opened as a look opens it to write its row, with no statement made yet.
        using (var look = SqliteDatabase.OpenExistingForWriting(path.DataFile))
        {
            destroying = DestroyAsync(destroyer, directory);

            await PastTheRecordAsync(path, destroying);

            look.Execute(
                "INSERT INTO log (at, tool, why, outcome, settled_at, failure) VALUES "
                + $"('2026-12-28T12:00:00.0000000+01:00', '{SessionToolSurface.CatchUp}', 'looking while it was being destroyed', 'successful', '2026-12-28T12:00:00.0000000+01:00', NULL);");

            // The control: the look did bring a file back.
            await Assert.That(File.Exists(journal)).IsTrue();
        }

        await AssertAllOfItWentAsync(await destroying, directory);
    }

    /// <summary>
    /// The record stands, so the session is still one: it stays in the index and in a listing, and a second destroy
    /// finds it.
    /// </summary>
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

        var told = TextOf(first);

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
        await Assert.That(TextOf(await ListAsync(destroyer, sessions.Root))).Contains(Name);

        // The call it asked for does what it says. It has the short wait of the first one, so whoever else has the record
        // open has to be gone.
        await KeptOnRed.WaitUntilOthersLetGoAsync(directory);
        await AssertAllOfItWentAsync(await DestroyAsync(destroyer, directory), directory);
        await Assert.That(TextOf(await ListAsync(destroyer, sessions.Root))).DoesNotContain(Name);
    }

    /// <summary>
    /// By the time of the look the profile and the guard are gone, and that must not be read as a session that nothing
    /// holds and nothing signed in through.
    /// </summary>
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

            var looked = TextOf(await LookAsync(looker, directory));
            var listed = TextOf(await ListAsync(looker, sessions.Root));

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
    /// The record is written here by the calls a destroy makes, and the destroy goes no further, like one whose
    /// process was ended.
    /// </summary>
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
                var text = TextOf(answer);

                await Assert.That(text).Contains(BeingDestroyed).Because(text);
                await Assert.That(text).DoesNotContain("in use: YES").Because(text);
            }
        }

        foreach (var answer in new[] { await LookAsync(looker, directory), await ListAsync(looker, sessions.Root) })
        {
            var text = TextOf(answer);

            await Assert.That(text).DoesNotContain(BeingDestroyed).Because(text);
            await Assert.That(text).Contains(NotFinished).Because(text);
            await Assert.That(text).Contains("which gave the reason \"the work here is done\"").Because(text);
        }
    }

    /// <summary>
    /// The profile can be gone while the log still speaks of a login, so everybody who meets the session is told, up
    /// to the resume that opens it again.
    /// </summary>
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

            await Assert.That((bool?)destroyed["isError"]).IsTrue().Because(TextOf(destroyed));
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

        var listed = TextOf(await ListAsync(client, sessions.Root));
        var looked = TextOf(await LookAsync(client, directory));
        var made = await client.CallAsync(SessionToolSurface.Init, open("purpose", "a new session in the same place"));
        var resumed = await client.CallAsync(SessionToolSurface.Resume, open("why", "picking the session up again"));

        await Assert.That((bool?)made["isError"]).IsTrue().Because(TextOf(made));
        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(TextOf(resumed));

        foreach (var text in new[] { listed, looked, TextOf(made), TextOf(resumed) })
        {
            await Assert.That(text).Contains($"A {SessionToolSurface.Destroy} of this session began at ").Because(text);
            await Assert.That(text).Contains("which gave the reason \"the suite destroying a session somebody looks at\"").Because(text);
            await Assert.That(text).Contains(NotFinished).Because(text);
            await Assert.That(text).DoesNotContain(BeingDestroyed).Because(text);
        }

        await Assert.That(looked).DoesNotContain("so nothing has signed in").Because(looked);

        // Whoever opened it was told, and what the destroy deleted is still gone.
        listed = TextOf(await ListAsync(client, sessions.Root));
        looked = TextOf(await LookAsync(client, directory));

        await Assert.That(listed).DoesNotContain(NotFinished).Because(listed);
        await Assert.That(listed).Contains("in use: YES -- this BrowserAI process is driving it right now.").Because(listed);
        await Assert.That(looked).Contains(NotFinished).Because(looked);
        await Assert.That(looked).DoesNotContain(BeingDestroyed).Because(looked);
    }

    /// <summary>
    /// The patience the other tests set by hand is, in the product, the wait for a holder of a file it replaces. It has
    /// to end before another BrowserAI that waits for the folder gives up.
    /// </summary>
    [Test]
    public async Task TheProductWaitsForAHeldRecordAsLongAsForAFileItReplaces()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);

        await Assert.That(sessions.Environment.HeldRecordPatience).IsEqualTo(SessionTimes.RenameBudget);
        await Assert.That(sessions.Environment.HeldRecordPatience).IsLessThan(LockScopes.PerDirectoryGate);
    }

    /// <summary>
    /// Two rounds, for an answer while somebody works. It can happen that every look comes too late, so that one was in
    /// time is asked of the rounds below.
    /// </summary>
    [Test]
    public async Task LooksNeverStopADestroyAndAreToldWhatIsTrue() =>
        _ = await RaceAsync(rounds: 2);

    /// <summary>
    /// Eight rounds, because each meets other orders of the same steps. It takes four times as long, and goes on until a
    /// look was in time.
    /// </summary>
    [Test]
    [Property("Ring", "Long")]
    public async Task InEightRoundsLooksNeverStopADestroyAndAreToldWhatIsTrue() =>
        await Assert.That(await RaceAsync(rounds: 8, untilALookIsInTime: true)).IsGreaterThan(0).Because("no look was in time, so none was read beside a destroy");

    /// <summary>
    /// A race over the orders the other tests do not name, from four conversations and two BrowserAIs. It must never
    /// find a destroy that failed, a folder that stayed, or a look that was told something untrue.
    /// </summary>
    /// <param name="rounds">How many rounds there are at the least.</param>
    /// <param name="untilALookIsInTime">Whether more follow while every look so far came too late. Each of them is judged as well.</param>
    /// <returns>How many looks were in time to be told about the session.</returns>
    private static async Task<int> RaceAsync(int rounds, bool untilALookIsInTime = false)
    {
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
        var made = 0;
        var refusedLate = 0;
        var waited = Stopwatch.StartNew();

        for (var round = 0; round < rounds || (untilALookIsInTime && answered is 0 && waited.Elapsed < TestDefaults.InProcessHang); round++)
        {
            if (round >= rounds)
            {
                Patience.AskedAgain("looks beside a destroy, because none was in time to be told about the session", $"{rounds} rounds");
            }

            var directory = await ClosedSessionAsync(rig, sessions, $"destroyed-beside-looks-{round}");

            // A saved login is the one file a look opens beside the record.
            await File.WriteAllTextAsync(Path.Combine(Directory.CreateDirectory(Path.Combine(directory, SessionLayout.OutputFolderName)).FullName, "login.json"), SavedLogin);
            await KeptOnRed.WaitUntilOthersLetGoAsync(directory);

            var looks = lookers.Select(looker => LooksAsync(looker, directory, LooksEach)).ToArray();
            var destroyed = await DestroyAsync(destroyer, directory);
            var left = Directory.Exists(directory);
            var answers = (await Task.WhenAll(looks)).SelectMany(each => each).ToList();

            if ((bool?)destroyed["isError"] is true || left || Directory.Exists(directory))
            {
                wrong.Add($"round {round}, the destroy: {TextOf(destroyed)}");
            }

            made += answers.Count;
            answered += answers.Count(look => (bool?)look.Answer["isError"] is not true);

            refusedLate += answers.Count(static look => SaysItCouldNotRead(TextOf(look.Answer)));
            wrong.AddRange(answers
                .Where(static look => !IsToldWhatIsTrue(look.Answer, look.Took))
                .Select(look => $"round {round}, a look of {look.Took.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture)} ms: {TextOf(look.Answer)}"));
        }

        await OutputLine.SayAsync(
            $"{answered.ToString(CultureInfo.InvariantCulture)} of {made.ToString(CultureInfo.InvariantCulture)} looks were in time to be told about the session"
            + $", and {refusedLate.ToString(CultureInfo.InvariantCulture)} met the deletion at every try until their time was over.");
        await Assert.That(string.Join(Environment.NewLine, wrong)).IsEmpty();

        return answered;
    }

    /// <summary>
    /// A handle that shares nothing but deletion refuses SQLite's open and allows the delete, and SQLite asks again for
    /// 1.4 s before it gives up. That holds the gap open. A round in which the reader gave up before the file went says
    /// nothing, so it runs again.
    /// </summary>
    [Test]
    public async Task ARecordThatGoesWhileItIsBeingOpenedIsNoRecord()
    {
        using var scratch = await ScratchDirectory.CreateAsync("record-goes-while-opened");

        var attempt = 0;
        var waited = Stopwatch.StartNew();

        while (waited.Elapsed < TestDefaults.InProcessHang)
        {
            if (attempt++ > 0)
            {
                Patience.AskedAgain("a record that is deleted while a reader has it half open", "one attempt");
            }

            var path = SessionPath.For(Path.Combine(scratch.Path, $"session-{attempt}"));

            _ = Directory.CreateDirectory(path.FullPath);
            await (await SessionStore.OpenForWritingAsync(path.DataFile)).CloseAsync();

            // A virus scanner can have the new file open.
            await using var refusing = await RenameWindow.WaitOutWhereNoOwnerIsPossibleAsync(
                () => new FileStream(path.DataFile, FileMode.Open, FileAccess.Read, FileShare.Delete, bufferSize: 1, FileOptions.Asynchronous));

            var reading = SessionLock.ReadRecordAsync(path);

            await Task.Delay(TimeSpan.FromMilliseconds(200));

            var stillOpening = !reading.IsCompleted;

            File.Delete(path.DataFile);

            if (stillOpening)
            {
                SessionRecord? read;

                try
                {
                    read = await reading;
                }
                catch (SessionRecordException)
                {
                    // It gave up between the look above and the delete, while the file was still there. That says nothing, so
                    // it runs again.
                    continue;
                }

                await OutputLine.SayAsync($"The reader had the record half open when it was deleted at attempt {attempt.ToString(CultureInfo.InvariantCulture)}.");
                await Assert.That(read).IsNull();
                return;
            }

            // It gave up while the file was there, which is the other answer and a true one.
            _ = await Assert.That(async () => await reading).Throws<SessionRecordException>();
        }

        Assert.Fail($"In {attempt} attempts the reader never had the record half open when it was deleted, so nothing was tested.");
    }

    /// <summary>
    /// In two halves, because that handle is there for an instant. The first keeps one on the <c>-shm</c> and finds what
    /// SQLite makes of it. The second hands that refusal to the reader of the record and counts how often it asks.
    /// </summary>
    [Test]
    public async Task ALookThatMeetsADeletionsHandleAsksAgain()
    {
        using var scratch = await ScratchDirectory.CreateAsync("look-meets-a-deletion");
        var path = SessionPath.For(scratch.Path);
        var shared = $"{path.DataFile}-shm";

        await (await SessionStore.OpenForWritingAsync(path.DataFile)).CloseAsync();
        await File.WriteAllBytesAsync(shared, []);

        SqliteException? met;
        SessionToolException? refused;
        TimeSpan took;

        // It asks for what a deletion asks for, shares everything, and still refuses SQLite.
        await using (new FileStream(shared, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.Asynchronous | FileOptions.DeleteOnClose))
        {
            met = await Assert.That(async () => await (await SessionStore.OpenForReadingAsync(path.DataFile)).CloseAsync()).Throws<SqliteException>();

            // The page of a look that had read the record before.
            var asking = Stopwatch.StartNew();
            refused = await Assert.That(async () => await CatchUpTool.PageOfAsync(path, origin: string.Empty, skip: 0, page: 1)).Throws<SessionToolException>();
            took = asking.Elapsed;
        }

        // It asked for as long as it has, and not once. The race above takes the refusal for a true answer after that time
        // only, and only as an error.
        await Assert.That(took).IsGreaterThanOrEqualTo(SessionTimes.RecordReopenPatience);
        await Assert.That(IsToldWhatIsTrue(answered(isError: true), took)).IsTrue().Because(refused!.Message);
        await Assert.That(IsToldWhatIsTrue(answered(isError: true), TimeSpan.Zero)).IsFalse().Because(refused.Message);
        await Assert.That(IsToldWhatIsTrue(answered(isError: false), took)).IsFalse().Because(refused.Message);

        await Assert.That(met!.Result).IsEqualTo(Sqlite.CannotOpen);

        // The record was there all along, so the same open a moment later reads it.
        await Assert.That(await TimesAskedAsync(path, met.Result, SessionTimes.RenameBudget)).IsEqualTo(2);
        await Assert.That(await TimesAskedAsync(path, Sqlite.ReadOnly, SessionTimes.RenameBudget)).IsEqualTo(2);

        // Any other refusal is taken for the answer, and so is every refusal when the caller has no time.
        await Assert.That(await TimesAskedAsync(path, Sqlite.NotADatabase, SessionTimes.RenameBudget)).IsEqualTo(1);
        await Assert.That(await TimesAskedAsync(path, met.Result, TimeSpan.Zero)).IsEqualTo(1);

        JsonObject answered(bool isError) => new()
        {
            ["isError"] = isError,
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = refused!.Message }),
        };
    }

    /// <summary>
    /// A caller without patience gets its answer at once. SQLite waits by itself for a connection that has the
    /// whole file, and that wait would come on top of whatever the caller gives.
    /// </summary>
    [Test]
    public async Task AReadWithoutPatienceDoesNotWaitForAConnectionThatHasTheWholeFile()
    {
        using var scratch = await ScratchDirectory.CreateAsync("read-without-patience");
        var path = SessionPath.For(scratch.Path);

        await (await SessionStore.OpenForWritingAsync(path.DataFile)).CloseAsync();

        using var whole = SqliteDatabase.OpenForWriting(path.DataFile);

        _ = whole.Query("PRAGMA locking_mode=EXCLUSIVE;");
        whole.Execute("BEGIN IMMEDIATE; INSERT INTO statements VALUES ('purpose', '2026-12-29T10:00:00.0000000Z', 'written by whoever has the file'); COMMIT;");

        var clock = Stopwatch.StartNew();
        var refused = await Assert.That(async () => await SessionLock.ReadStoreAsync(path, static opened => opened.LogLength(), TimeSpan.Zero)).Throws<SqliteException>();

        await Assert.That(refused!.Message).Contains("locked");
        await Assert.That(clock.Elapsed).IsLessThan(SessionStore.BusyTimeout);
    }

    /// <summary>How often a reader of a store asks when it is refused the first time and not the second.</summary>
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

    [Test]
    public async Task ALookWhoseSessionGoesHalfwayIsToldThatItWent()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-goes-halfway");
        var gone = SessionPath.For(Path.Combine(scratch.Path, "destroyed-meanwhile"));

        // The record goes between the look's first read of it and its page.
        var refused = await Assert.That(async () => await CatchUpTool.PageOfAsync(gone, origin: string.Empty, skip: 0, page: 1)).Throws<SessionToolException>();

        await Assert.That(refused!.Message).Contains(NothingThere);
        await Assert.That(refused.Message).DoesNotContain("could not be read");
        await Assert.That(Directory.Exists(gone.FullPath)).IsFalse();

        // A record that is there and cannot be read is still told as that.
        var damaged = SessionPath.For(Path.Combine(scratch.Path, "damaged"));

        _ = Directory.CreateDirectory(damaged.FullPath);
        await File.WriteAllTextAsync(damaged.DataFile, new string('x', 4096));

        var unreadable = await Assert.That(async () => await CatchUpTool.PageOfAsync(damaged, origin: string.Empty, skip: 0, page: 1)).Throws<SessionToolException>();

        await Assert.That(unreadable!.Message).Contains("could not be read for page 1");

        // The folder goes between the page and the walk.
        var going = SessionPath.For(Path.Combine(scratch.Path, "gone-before-the-walk"));

        SessionFolders.Create(going);
        await (await SessionLock.TryAcquireAsync(
            going,
            new SessionLockRequest { Browser = "chromium", Purpose = "goes while it is looked at" },
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance)).Acquired!.DisposeAsync();

        var record = await SessionLock.ReadRecordAsync(going);

        await Assert.That(string.Join(Environment.NewLine, ScratchDirectory.RemoveTree(going.FullPath))).IsEmpty();

        var text = CatchUpText.PageOne(static _ => string.Empty, new SessionAtOneMoment
        {
            Location = going,
            Record = record!,
            Now = DateTimeOffset.Now,
            Destroy = SessionStanding.DestroyStands.None,
            InUse = string.Empty,
            IsHeld = false,
            LastClose = null,
            Contents = await SessionInventory.OfAsync(going),
        });

        await Assert.That(text).Contains("the directory is gone");
        await Assert.That(text).DoesNotContain("UNKNOWN");
    }

    /// <summary>
    /// Beside a handle that deletes the file when it closes, Windows allows only an open that shares deletion. A read
    /// that does not share it is refused here, and the login would then go unnamed.
    /// </summary>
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
    /// Waits until the destroy has tried to delete the record and gone on, or has answered. Its last pass deletes the
    /// files in the order of their names, so <c>browserai.lock</c> goes after the record, and no earlier pass can delete
    /// it.
    /// </summary>
    private static async Task PastTheRecordAsync(SessionPath path, Task destroying)
    {
        while (!destroying.IsCompleted && await SessionFolders.GuardIsThereAsync(path))
        {
            await Task.Delay(PollInterval);
        }
    }

    /// <summary>The destroy left nothing and said so.</summary>
    private static async Task AssertAllOfItWentAsync(JsonObject answer, string directory)
    {
        var told = TextOf(answer);

        await DestroyAnswer.AccountsForWhatItLeftAsync(told, (bool?)answer["isError"], directory);
        await Assert.That((bool?)answer["isError"]).IsNotEqualTo(true).Because(told);
        await Assert.That(Directory.Exists(directory)).IsFalse().Because(told);
    }

    /// <summary>What a look says of a record that is there and that SQLite could not open or read.</summary>
    private const string CouldNotRead = "is there and BrowserAI could not read it: ";

    /// <summary>What it says when that happens at its second read, for the page.</summary>
    private const string CouldNotReadThePage = "could not be read for page ";

    /// <summary>
    /// Whether an answer is a refusal of a look that could not read the record. It opens with the record's path, and the
    /// answer of a look that did read the session can hold that sentence further on, as the failure of an earlier look.
    /// </summary>
    private static bool SaysItCouldNotRead(string text) =>
        text.StartsWith('\'', StringComparison.Ordinal) && (text.Contains(CouldNotRead, StringComparison.Ordinal) || text.Contains(CouldNotReadThePage, StringComparison.Ordinal));

    /// <summary>Whether a look beside a destroy got a true answer.</summary>
    /// <remarks>
    /// A look that meets the deletion at each of its tries says that it could not read the record, once its time for that is
    /// over. On a busy PC two tries can be that far apart. One that says so sooner did not wait.
    /// </remarks>
    private static bool IsToldWhatIsTrue(JsonObject answer, TimeSpan took)
    {
        var refused = (bool?)answer["isError"] is true;
        var text = TextOf(answer);

        return SaysItCouldNotRead(text)
            ? refused && took >= SessionTimes.RecordReopenPatience
            : refused == text.Contains(NothingThere, StringComparison.Ordinal) && !text.Contains("UNKNOWN, not empty", StringComparison.Ordinal);
    }

    private static async Task<List<(JsonObject Answer, TimeSpan Took)>> LooksAsync(HostConnection looker, string directory, int times)
    {
        var answers = new List<(JsonObject, TimeSpan)>();

        for (var look = 0; look < times; look++)
        {
            var asked = Stopwatch.StartNew();
            var answer = await looker.CallAsync(SessionToolSurface.CatchUp, new JsonObject
            {
                ["session"] = directory,
                ["why"] = $"look {look} beside a destroy",
            });

            answers.Add((answer, asked.Elapsed));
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

    /// <summary>A session one conversation made and left with no browser open, so BrowserAI let it go.</summary>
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
            throw new InvalidOperationException($"The rig could not open '{directory}': {TextOf(opened)}");
        }

        await opener.EndAsync();

        return rig.Host.Sessions.Find(directory) is null
            ? directory
            : throw new InvalidOperationException($"'{directory}' is still held after its client went.");
    }
}
