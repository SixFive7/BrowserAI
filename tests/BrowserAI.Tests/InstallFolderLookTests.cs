// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Registration;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// The look over the program folder before an update closes anything: which program it names, held to
/// what Windows itself does with the rename the installer makes.
/// </summary>
/// <remarks>
/// Every test also asks Windows, by renaming <c>current\</c> away and back
/// (<see cref="CanBeReplacedAsync"/>), so an answer of the look is never held to another reading of the
/// same call.
/// </remarks>
internal sealed class InstallFolderLookTests
{
    private const string Probe = "BrowserAI.TestProbe.exe";

    private static string ProbePath => Path.Combine(AppContext.BaseDirectory, Probe);

    [Test]
    public async Task AProgramThatHasAFileOpenIsNamedWithTheFile()
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-file");
        var install = await PlantAsync(scratch);
        var file = Path.Combine(install.Current, "payload", "index.js");
        var ready = Path.Combine(scratch.Path, "ready.json");

        await Assert.That(await install.ReadAsync()).IsEqualTo(InstallFolderReading.Clear);
        await Assert.That(await CanBeReplacedAsync(install.Current)).IsTrue();

        using (var scope = new JobObjectScope())
        {
            _ = await scope.LaunchAsync(ProbePath, scratch.Path, "hold-file", file, ready);
            _ = await ProbeReport.ReadAsync(ready, TestDefaults.ProcessHang);

            await Assert.That(await install.LookAsync()).IsEqualTo(new ProgramInTheWay(Probe, file));
            await Assert.That(await CanBeReplacedAsync(install.Current)).IsFalse();
        }

        // A program's handles go a moment after the job has ended it.
        await WaitUntilAsync(() => FileUsers.Of(file).Count is 0, "the file was still open after its process had ended");
        await Assert.That(await install.ReadAsync()).IsEqualTo(InstallFolderReading.Clear);
        await Assert.That(await CanBeReplacedAsync(install.Current)).IsTrue();
    }

    /// <summary>
    /// A program that this user may not open, as one of a service is, is in the way with what it has open and
    /// is named by its file name, whatever kind of file it has.
    /// </summary>
    [Test]
    [Arguments("index.js")]
    [Arguments("node.exe")]
    public async Task AProgramThatMayNotBeOpenedIsInTheWayToo(string held)
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-refused");
        var install = await PlantAsync(scratch);
        var file = Path.Combine(install.Current, "payload", held);
        var ready = Path.Combine(scratch.Path, "ready.json");

        using var scope = new JobObjectScope();
        var probe = await scope.LaunchAsync(ProbePath, scratch.Path, "hold-file", file, ready);

        _ = await ProbeReport.ReadAsync(ready, TestDefaults.ProcessHang);
        ProcessIdentity.DenyEveryOpen(probe.Id);

        await Assert.That(BrowserProcesses.ImageOf(probe.Id, long.MaxValue)).IsNull().Because("the control: the program cannot be opened");
        await Assert.That(await install.LookAsync()).IsEqualTo(new ProgramInTheWay(Probe, file));
        await Assert.That(await CanBeReplacedAsync(install.Current)).IsFalse();

        // A virus scanner has a file for a moment, so whoever is gone at a second question does not count.
        var asked = 0;

        await Assert.That(InstallFolderLook.OtherProgramWith(file, [], _ => asked++ is 0 ? [probe.Id] : [])).IsNull();
        await Assert.That(asked).IsEqualTo(2);
        await Assert.That(InstallFolderLook.OtherProgramWith(file, [], _ => [probe.Id])).IsEqualTo(new ProgramInTheWay(Probe, file));
    }

    /// <summary>
    /// A program that this user may not open and that only runs a file is not in the way with that file. Another account
    /// can run BrowserAI, and the update goes through beside it.
    /// </summary>
    [Test]
    public async Task AProgramThatMayNotBeOpenedAndOnlyRunsTheFileIsNotInTheWay()
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-runs");
        var ready = Path.Combine(scratch.Path, "ready.json");

        using var scope = new JobObjectScope();
        var probe = await scope.LaunchAsync(ProbePath, scratch.Path, "hold-file", Path.Combine(scratch.Path, "outside.bin"), ready);

        _ = await ProbeReport.ReadAsync(ready, TestDefaults.ProcessHang);
        ProcessIdentity.DenyEveryOpen(probe.Id);

        await Assert.That(FileUsers.Of(ProbePath)).Contains(probe.Id).Because("the control: Windows names whoever runs a file as well");
        await Assert.That(InstallFolderLook.OtherProgramWith(ProbePath, [AppContext.BaseDirectory])).IsNull();
    }

    /// <summary>
    /// A session inside the program folder is found, however deep it is and whichever of its files it still has,
    /// because an update would delete it. One beside the program folder is no matter of an update.
    /// </summary>
    [Test]
    [Arguments(SessionLayout.LockFileName)]
    [Arguments(SessionLayout.DataFileName)]
    [Arguments(SessionLayout.LegacyRecordFileName)]
    public async Task ASessionInsideTheProgramFolderIsFound(string file)
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-session");
        var install = await PlantAsync(scratch);
        var beside = Path.Combine(install.Root, "work", "one");
        var inside = Path.Combine(install.Current, "work", "two");

        foreach (var session in (string[])[beside, inside])
        {
            _ = Directory.CreateDirectory(Path.Combine(session, SessionLayout.ProfileFolderName));
        }

        await File.WriteAllTextAsync(Path.Combine(beside, file), "{}");
        await Assert.That(await install.SessionAsync()).IsEqualTo(InstallFolderReading.Clear);

        await File.WriteAllTextAsync(Path.Combine(inside, file), "{}");
        await Assert.That((await install.SessionAsync()).Session).IsEqualTo(inside);
        await Assert.That((await install.SessionAsync()).Program).IsNull();
        await Assert.That(await install.ReadAsync()).IsEqualTo(InstallFolderReading.Clear);
    }

    /// <summary>
    /// An update by a version that does not look for sessions moves them away with the old program folder, and an
    /// installer that a person runs over the install does so with the whole of it. The hook of this version puts them
    /// back where they were, and leaves everything else to Velopack.
    /// </summary>
    /// <remarks>
    /// The folders are laid out as Velopack 1.2.161 has them while the hook runs. No installer runs here.
    /// </remarks>
    [Test]
    [Arguments(RegistrationIntent.Update)]
    [Arguments(RegistrationIntent.Install)]
    public async Task TheHookPutsBackTheSessionsThatWereMovedAwayWithTheOldProgram(RegistrationIntent intent)
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-put-back");
        var install = new Install(Path.Combine(scratch.Path, ReleaseLayout.PackId), Path.Combine(scratch.Path, "data"));
        var image = await InstalledLayout.CreateAsync(install.Root);
        var old = await MovedAwayAsync(install, intent);
        var program = await File.ReadAllBytesAsync(image);

        // A folder of a person's own, which only has a name like the one that an installer makes.
        var theirs = await MovedSession.LayDownAsync(Path.Combine(install.Beside("mysessionsfolder"), "shop"));

        await saveAsync(Path.Combine(old, "BrowserAI.exe"), "the old program");
        await saveAsync(Path.Combine(old, "payload", "index.js"), "// a file of the old version");
        await saveAsync(Path.Combine(old, "work", "one", SessionLayout.LockFileName), "{}");
        await saveAsync(Path.Combine(old, "work", "one", SessionLayout.ProfileFolderName, "Cookies"), "a login");
        await saveAsync(Path.Combine(old, "two", SessionLayout.LegacyRecordFileName), "{}");

        // The new version has a folder of this name too, so the session goes beside it.
        await saveAsync(Path.Combine(old, "taken", SessionLayout.DataFileName), "of the session");
        await saveAsync(Path.Combine(install.Current, "taken", "mine.txt"), "of the new version");

        // The hook moves a folder that something holds only for as long as Velopack leaves it.
        await KeptOnRed.WaitUntilOthersLetGoAsync(old);

        _ = await RunTheHookAsync(intent, install, image);

        await Assert.That(await readAsync(Path.Combine(install.Current, "work", "one", SessionLayout.ProfileFolderName, "Cookies"))).IsEqualTo("a login");
        await Assert.That(File.Exists(Path.Combine(install.Current, "work", "one", SessionLayout.LockFileName))).IsTrue();
        await Assert.That(File.Exists(Path.Combine(install.Current, "two", SessionLayout.LegacyRecordFileName))).IsTrue();
        await Assert.That(await File.ReadAllBytesAsync(image)).IsEquivalentTo(program);
        await Assert.That(File.Exists(Path.Combine(install.Current, "payload", "index.js"))).IsFalse();
        await Assert.That(string.Join(", ", Directory.EnumerateFileSystemEntries(Path.Combine(install.Current, "taken")).Select(Path.GetFileName))).IsEqualTo("mine.txt");
        await Assert.That(await readAsync(Path.Combine(install.Current, "taken (2)", SessionLayout.DataFileName))).IsEqualTo("of the session");
        await Assert.That(ListedIn(install, Path.Combine(install.Current, "taken (2)"))).IsFalse()
            .Because("nobody has opened it here, and an agent that opens one on the list is not warned that it comes from elsewhere");
        await Assert.That(File.Exists(Path.Combine(old, "BrowserAI.exe"))).IsTrue();
        await Assert.That(Directory.Exists(Path.Combine(old, "work", "one"))).IsFalse();
        await Assert.That(theirs.IsWhole).IsTrue();

        // From here on this version keeps an update waiting for them.
        await Assert.That((await install.SessionAsync()).Session).IsNotNull();

        static async Task saveAsync(string path, string text)
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, text);
        }

        static async Task<string?> readAsync(string path) => File.Exists(path) ? await File.ReadAllTextAsync(path) : null;
    }

    /// <summary>
    /// Two old installs can each have a session at the same place, when the installer that ran before this one could not
    /// delete what it had moved aside. Nobody can tell which one a person wants, so both stay: the second beside the first,
    /// named in the log and, when their place was on it, on the list of sessions, because nobody would tell an agent where
    /// it is.
    /// </summary>
    [Test]
    public async Task TwoSessionsThatWereAtTheSamePlaceAreBothKept()
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-put-back-two");
        using var logs = new CapturingLoggerProvider();
        var install = await PlantAsync(scratch);
        var place = Path.Combine(install.Current, "work", "one");
        var index = new LocalAppDataPaths(install.Data).IndexDirectory;

        foreach (var name in (string[])["0123456789abcdef", "fedcba9876543210"])
        {
            var aside = install.Beside(name);
            var session = await MovedSession.LayDownAsync(Path.Combine(aside, RegistrationTarget.CurrentDirectoryName, "work", "one"));

            await File.WriteAllTextAsync(Path.Combine(aside, BrowserProcesses.UpdaterFileName), "an old updater");
            await File.WriteAllTextAsync(Path.Combine(session.Folder, "whose.txt"), name);
            await KeptOnRed.WaitUntilOthersLetGoAsync(aside);
        }

        _ = Directory.CreateDirectory(index);
        await File.WriteAllTextAsync(Path.Combine(index, SessionPath.For(place).IndexKey), place);

        var left = await ReplacedProgramFolder.PutSessionsBackAsync(RegistrationIntent.Install, install.Root, TimeSpan.Zero, logs.CreateLogger("hook"), index);

        await Assert.That(left).IsEmpty();

        List<string> whose = [];

        foreach (var folder in (string[])[place, $"{place} (2)"])
        {
            await Assert.That(File.Exists(Path.Combine(folder, SessionLayout.DataFileName))).IsTrue().Because(folder);
            await Assert.That(File.Exists(Path.Combine(folder, SessionLayout.ProfileFolderName, "Default", "Login Data"))).IsTrue().Because(folder);
            whose.Add(await File.ReadAllTextAsync(Path.Combine(folder, "whose.txt")));
        }

        await Assert.That(whose).IsEquivalentTo(["0123456789abcdef", "fedcba9876543210"]);
        await Assert.That(logs.Records.Count(record => record.Message.Contains($"{place} (2)", StringComparison.Ordinal) && record.Message.Contains($"{place} ", StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That((await new SessionIndex(new LocalAppDataPaths(install.Data), NullLogger.Instance).PresentAsync([])).Select(static session => session.FullPath)).IsEquivalentTo([place, $"{place} (2)"]);
    }

    /// <summary>
    /// A session that gets a numbered name takes none that another session of an old folder still needs, for itself or for a
    /// folder above it. Windows can refuse that one at the first try, and then it comes back later.
    /// </summary>
    /// <param name="intent">Which hook.</param>
    /// <param name="inside">Where the other session is in the folder with the numbered name.</param>
    [Test]
    [Arguments(RegistrationIntent.Update, "")]
    [Arguments(RegistrationIntent.Install, @"work\shop")]
    public async Task ANumberedNameIsNoneThatAnotherSessionStillNeeds(RegistrationIntent intent, string inside)
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-put-back-numbered");
        using var logs = new CapturingLoggerProvider();
        var install = await PlantAsync(scratch);
        var old = await MovedAwayAsync(install, intent);

        // The new version has a folder of the first one's name too.
        var first = await MovedSession.LayDownAsync(Path.Combine(old, "payload"));

        await File.WriteAllTextAsync(Path.Combine(first.Folder, "work"), "a file of the first");
        _ = await MovedSession.LayDownAsync(Path.Combine(old, "payload (2)", inside));
        await KeptOnRed.WaitUntilOthersLetGoAsync(old);

        IReadOnlyList<ReplacedProgramFolder.Left> left;

        using (var refusal = DirectoryDenial.Apply(Path.Combine(old, "payload (2)"), FileSystemRights.ListDirectory, InheritanceFlags.None, PropagationFlags.None))
        {
            // The first line of the log is about the first session, which is back by then.
            logs.Written = _ => refusal.Dispose();

            left = await ReplacedProgramFolder.PutSessionsBackAsync(intent, install.Root, TestDefaults.InProcessHang, logs.CreateLogger("hook"));
        }

        var said = string.Join(" | ", logs.Records.Select(static record => record.Message));

        await Assert.That(left).IsEmpty().Because(said);
        await Assert.That(File.Exists(Path.Combine(install.Current, "payload (2)", inside, SessionLayout.DataFileName))).IsTrue().Because(said);
        await Assert.That(File.Exists(Path.Combine(install.Current, "payload (3)", "work"))).IsTrue().Because(said);
        await Assert.That(logs.Records[0].Message).Contains(Path.Combine(install.Current, "payload (3)"));
    }

    /// <summary>
    /// No folder can be made in a file, and what lies in a session's folder is deleted with that session. So when one of the
    /// two has the place of a folder that a session was in, that folder gets another name, and the session is not lost.
    /// </summary>
    [Test]
    public async Task ASessionWhoseFolderCannotBeMadeGetsOneBesideIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-put-back-blocked");
        using var logs = new CapturingLoggerProvider();
        var install = await PlantAsync(scratch);

        await File.WriteAllTextAsync(Path.Combine(install.Current, "work"), "a file of the new version");

        foreach (var (name, sessions) in ((string, string[])[])[("0123456789abcdef", [@"work\one", @"work\two", "shop"]), ("fedcba9876543210", [@"shop\inside"])])
        {
            var aside = install.Beside(name);

            foreach (var session in sessions)
            {
                _ = await MovedSession.LayDownAsync(Path.Combine(aside, RegistrationTarget.CurrentDirectoryName, session));
            }

            await File.WriteAllTextAsync(Path.Combine(aside, BrowserProcesses.UpdaterFileName), "an old updater");
            await KeptOnRed.WaitUntilOthersLetGoAsync(aside);
        }

        var left = await ReplacedProgramFolder.PutSessionsBackAsync(RegistrationIntent.Install, install.Root, TestDefaults.InProcessHang, logs.CreateLogger("hook"));
        var said = string.Join(" | ", logs.Records.Select(static record => record.Message));

        await Assert.That(left).IsEmpty().Because(said);
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(install.Current, "work"))).IsEqualTo("a file of the new version");

        // A session inside another one is not among them. Which of the two installs comes first is Windows' choice.
        var back = (await FileSystemThread.RunAsync(() => InstallFolderLook.SessionsUnder(install.Current, CancellationToken.None))).Sessions;

        await Assert.That(back.Select(folder => Path.GetRelativePath(install.Current, folder)).Order(StringComparer.Ordinal)).IsEquivalentTo(
            Directory.Exists(Path.Combine(install.Current, "shop", "inside"))
                ? ["shop (2)", @"shop\inside", @"work (2)\one", @"work (2)\two"]
                : (string[])["shop", @"shop (2)\inside", @"work (2)\one", @"work (2)\two"]).Because(said);
    }

    /// <summary>
    /// The search for a free name has an end. The session stays where it is then, and is named as one that is not back.
    /// </summary>
    [Test]
    public async Task ASearchForAFreeNameHasAnEnd()
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-put-back-full");
        using var logs = new CapturingLoggerProvider();
        var install = await PlantAsync(scratch);
        var old = await MovedAwayAsync(install, RegistrationIntent.Update);
        var session = await MovedSession.LayDownAsync(Path.Combine(old, "payload"));

        for (var number = 2; number <= 100; number++)
        {
            _ = Directory.CreateDirectory(Path.Combine(install.Current, string.Create(CultureInfo.InvariantCulture, $"payload ({number})")));
        }

        var left = await ReplacedProgramFolder.PutSessionsBackAsync(RegistrationIntent.Update, install.Root, TimeSpan.Zero, logs.CreateLogger("hook"));

        await Assert.That(left.Count).IsEqualTo(1);
        await Assert.That(left[0].Place).IsEqualTo(Path.Combine(install.Current, "payload"));
        await Assert.That(left[0].Why.Message).IsEqualTo($"No name beside '{left[0].Place}' is known to be free.");
        await Assert.That(session.IsWhole).IsTrue();
    }

    /// <summary>
    /// The number behind a name can make the path of a session too long to be opened there. The session is not lost, and the
    /// log says what to do with it.
    /// </summary>
    [Test]
    public async Task ASessionWhosePathTheNumberMakesTooLongIsSaid()
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-put-back-long");
        using var logs = new CapturingLoggerProvider();
        var install = await PlantAsync(scratch);
        var old = await MovedAwayAsync(install, RegistrationIntent.Update);
        var name = new string('x', SessionPath.LongestSessionDirectory - install.Current.Length - 1);
        var place = Path.Combine(install.Current, name);

        _ = Directory.CreateDirectory(place);
        _ = await MovedSession.LayDownAsync(Path.Combine(old, name));

        var left = await ReplacedProgramFolder.PutSessionsBackAsync(RegistrationIntent.Update, install.Root, TestDefaults.InProcessHang, logs.CreateLogger("hook"), new LocalAppDataPaths(install.Data).IndexDirectory);

        await Assert.That(left).IsEmpty();
        await Assert.That(File.Exists(Path.Combine($"{place} (2)", SessionLayout.DataFileName))).IsTrue();
        await Assert.That(string.Join(", ", logs.Records.Select(static record => record.EventId.Id))).IsEqualTo("11, 13");
        await Assert.That(logs.Records[^1].Message).StartsWith($"No agent can open the session in {place} (2) there. Nothing of it is lost: move its folder to a shorter path. ");
        await Assert.That(logs.Records[^1].Message).Contains("4 character(s) shorter");
    }

    /// <summary>
    /// A hook that a busy PC has begun late has no time to go on trying at its beginning. What was not back then is tried
    /// again behind its other steps, with the time that is really left: Velopack deletes the old folder after the hook.
    /// </summary>
    /// <param name="intent">Which hook.</param>
    /// <param name="spent">How many seconds it has run at its first step.</param>
    /// <param name="elsewhere">Whether it is one of a copy that is not set up, because it is not in the standard folder.</param>
    /// <param name="untilRegisterAi">Whether Windows refuses the session until RegisterAI runs, and not only until the steps for Windows.</param>
    [Test]
    [Arguments(RegistrationIntent.Update, 7, false, false)]
    [Arguments(RegistrationIntent.Install, 14, false, false)]
    [Arguments(RegistrationIntent.Install, 14, false, true)]
    [Arguments(RegistrationIntent.Update, 7, true, false)]
    [Arguments(RegistrationIntent.Install, 14, true, false)]
    public async Task ALateHookPutsASessionBackBehindItsOtherSteps(RegistrationIntent intent, int spent, bool elsewhere, bool untilRegisterAi)
    {
        List<bool> atRegisterAi = [];
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-put-back-late");
        var install = await PlantAsync(scratch);
        var image = await InstalledLayout.CreateAsync(install.Root);
        var old = await MovedAwayAsync(install, intent);

        _ = await MovedSession.LayDownAsync(Path.Combine(old, "work", "one"));

        using (var refusal = DirectoryDenial.Apply(Path.Combine(old, "work"), FileSystemRights.ListDirectory, InheritanceFlags.None, PropagationFlags.None))
        {
            var back = false;

            _ = await RunTheHookAsync(
                intent,
                install,
                image,
                elsewhere ? ReleaseLayout.PackId : ScratchLogonTasks.AppId,
                elsewhere ? Path.Combine(scratch.Path, "standard") : null,
                TimeSpan.FromSeconds(spent),
                forWindows: () =>
                {
                    back = Directory.Exists(Path.Combine(install.Current, "work", "one"));

                    if (!untilRegisterAi)
                    {
                        refusal.Dispose();
                    }
                },
                forRegisterAi: () =>
                {
                    atRegisterAi.Add(Directory.Exists(Path.Combine(install.Current, "work", "one")));
                    refusal.Dispose();
                });

            await Assert.That(back).IsFalse().Because("the control: the session was not back at the hook's first step");
        }

        // RegisterAI can take the rest of the time, so the session is tried before it and once more behind it.
        await Assert.That(string.Join(", ", atRegisterAi)).IsEqualTo(intent is RegistrationIntent.Install && !elsewhere ? $"{!untilRegisterAi}" : string.Empty);

        await Assert.That(File.Exists(Path.Combine(install.Current, "work", "one", SessionLayout.DataFileName))).IsTrue();

        if (!elsewhere)
        {
            await Assert.That(await LogOfAsync(install)).DoesNotContain("could not be put back").Because("the hook said that it is lost");
        }
    }

    /// <summary>
    /// Where the hook runs is all it needs to put a session back. A new program that something holds for a moment costs
    /// the registration, which a later start makes, and never the session.
    /// </summary>
    [Test]
    [Arguments(RegistrationIntent.Update)]
    [Arguments(RegistrationIntent.Install)]
    public async Task TheSessionsGoBackAlsoWhenTheNewProgramCannotBeRead(RegistrationIntent intent)
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-put-back-unread");
        var install = await PlantAsync(scratch);
        var image = await InstalledLayout.CreateAsync(install.Root);
        var old = await MovedAwayAsync(install, intent);

        _ = await MovedSession.LayDownAsync(Path.Combine(old, "work", "one"));
        await KeptOnRed.WaitUntilOthersLetGoAsync(old);

        await using (await TestFiles.OpenAloneAsync(image, FileAccess.Read))
        {
            await Assert.That((await RegistrationTarget.ResolveAsync(image)).Resolved).IsFalse().Because("the control: the program cannot be read");

            _ = await RunTheHookAsync(intent, install, image);
        }

        await Assert.That(File.Exists(Path.Combine(install.Current, "work", "one", SessionLayout.DataFileName))).IsTrue();
    }

    /// <summary>
    /// A copy outside the standard folder is not set up, and the installer replaces and deletes its program all the same.
    /// </summary>
    [Test]
    [Arguments(RegistrationIntent.Update)]
    [Arguments(RegistrationIntent.Install)]
    public async Task ACopyThatIsNotSetUpPutsItsSessionsBackToo(RegistrationIntent intent)
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-put-back-elsewhere");
        var install = await PlantAsync(scratch);
        var image = await InstalledLayout.CreateAsync(install.Root);
        var old = await MovedAwayAsync(install, intent);

        _ = await MovedSession.LayDownAsync(Path.Combine(old, "work", "one"));
        await KeptOnRed.WaitUntilOthersLetGoAsync(old);

        var outcome = await RunTheHookAsync(intent, install, image, ReleaseLayout.PackId, standardRoot: Path.Combine(scratch.Path, "standard"));

        await Assert.That(outcome.NotSetUp).IsNotNull();
        await Assert.That(File.Exists(Path.Combine(install.Current, "work", "one", SessionLayout.DataFileName))).IsTrue();
        await Assert.That(Directory.EnumerateFileSystemEntries(install.Data)).IsEmpty();
    }

    /// <summary>
    /// An install that has lost a part of itself is what a person repairs with the installer. One file that only an
    /// install has is enough to know it by.
    /// </summary>
    [Test]
    [Arguments("Update.exe")]
    [Arguments(@"current\BrowserAI.exe")]
    [Arguments(@"current\sq.version")]
    public async Task AnOldInstallIsKnownByWhatIsLeftOfIt(string left)
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-put-back-damaged");
        using var logs = new CapturingLoggerProvider();
        var install = await PlantAsync(scratch);
        var aside = install.Beside("0123456789abcdef");

        _ = await MovedSession.LayDownAsync(Path.Combine(aside, RegistrationTarget.CurrentDirectoryName, "work", "one"));
        await File.WriteAllTextAsync(Path.Combine(aside, left), "of the old install");

        // It gets one try for each session.
        await KeptOnRed.WaitUntilOthersLetGoAsync(aside);

        _ = await ReplacedProgramFolder.PutSessionsBackAsync(RegistrationIntent.Install, install.Root, TimeSpan.Zero, logs.CreateLogger("hook"));

        await Assert.That(File.Exists(Path.Combine(install.Current, "work", "one", SessionLayout.DataFileName))).IsTrue();
    }

    /// <summary>
    /// Folders of a person's own beside the install, which nobody has replaced: one with sessions under a name like the
    /// one that an installer gives, and a copy of an install under a name that no installer gives.
    /// </summary>
    [Test]
    public async Task AFolderThatAPersonMadeIsNeverTakenForAnOldInstall()
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-put-back-theirs");
        using var logs = new CapturingLoggerProvider();
        var install = await PlantAsync(scratch);
        var copy = install.Beside("backup-2026-1230");

        MovedSession[] theirs =
        [
            await MovedSession.LayDownAsync(Path.Combine(install.Beside("mysessionsfolder"), "shop")),
            await MovedSession.LayDownAsync(Path.Combine(install.Beside("mysessionsfolder"), RegistrationTarget.CurrentDirectoryName, "bank")),
            await MovedSession.LayDownAsync(Path.Combine(copy, RegistrationTarget.CurrentDirectoryName, "work", "one")),
        ];

        await File.WriteAllTextAsync(Path.Combine(copy, BrowserProcesses.UpdaterFileName), "a copy of the updater");

        _ = await ReplacedProgramFolder.PutSessionsBackAsync(RegistrationIntent.Install, install.Root, TimeSpan.Zero, logs.CreateLogger("hook"));

        await Assert.That(theirs.Count(static session => session.IsWhole)).IsEqualTo(theirs.Length);
        await Assert.That(logs.Records).IsEmpty();
    }

    /// <summary>
    /// A folder with the name of an old install that Windows does not show at the first try can be one, so it is looked
    /// at again.
    /// </summary>
    [Test]
    public async Task AnOldInstallThatCannotBeKnownAtFirstIsTriedAgain()
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-put-back-unknown");
        using var logs = new CapturingLoggerProvider();
        var install = await PlantAsync(scratch);
        var closed = Path.GetDirectoryName(await MovedAwayAsync(install, RegistrationIntent.Install))!;
        var open = install.Beside("fedcba9876543210");

        _ = await MovedSession.LayDownAsync(Path.Combine(closed, "one"));
        _ = await MovedSession.LayDownAsync(Path.Combine(open, "two"));
        await File.WriteAllTextAsync(Path.Combine(open, BrowserProcesses.UpdaterFileName), "the updater of an install before that");

        // Neither the folder's listing nor the updater's own attributes: Windows answers from either of the two.
        using (var refusal = DirectoryDenial.Apply(closed, FileSystemRights.ListDirectory | FileSystemRights.ReadAttributes, InheritanceFlags.ObjectInherit, PropagationFlags.None))
        {
            await Assert.That(File.Exists(Path.Combine(closed, BrowserProcesses.UpdaterFileName))).IsFalse().Because("the control: Windows does not show it");

            // The first try moves the session of the other one, and that is the first line of the log.
            logs.Written = _ => refusal.Dispose();

            _ = await ReplacedProgramFolder.PutSessionsBackAsync(RegistrationIntent.Install, install.Root, TestDefaults.InProcessHang, logs.CreateLogger("hook"));
        }

        await Assert.That(File.Exists(Path.Combine(install.Root, "two", SessionLayout.DataFileName))).IsTrue();
        await Assert.That(File.Exists(Path.Combine(install.Root, "one", SessionLayout.DataFileName))).IsTrue();
        await Assert.That(logs.Records.Count(static record => record.EventId.Id is 10)).IsEqualTo(0);
    }

    /// <summary>
    /// A folder that cannot be listed at the first try can hold a session, so it is looked at again.
    /// </summary>
    [Test]
    [Arguments(RegistrationIntent.Update)]
    [Arguments(RegistrationIntent.Install)]
    public async Task AFolderThatCannotBeListedAtFirstIsTriedAgain(RegistrationIntent intent)
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-put-back-again");
        using var logs = new CapturingLoggerProvider();
        var install = await PlantAsync(scratch);
        var old = await MovedAwayAsync(install, intent);

        _ = await MovedSession.LayDownAsync(Path.Combine(old, "work", "one"));
        _ = await MovedSession.LayDownAsync(Path.Combine(old, "two"));

        using (var refusal = DirectoryDenial.Apply(Path.Combine(old, "work"), FileSystemRights.ListDirectory, InheritanceFlags.None, PropagationFlags.None))
        {
            // The first try lists everything before it moves the other session, and that is the first line of the log.
            logs.Written = _ => refusal.Dispose();

            _ = await ReplacedProgramFolder.PutSessionsBackAsync(intent, install.Root, TestDefaults.InProcessHang, logs.CreateLogger("hook"));
        }

        await Assert.That(File.Exists(Path.Combine(install.Current, "two", SessionLayout.DataFileName))).IsTrue();
        await Assert.That(File.Exists(Path.Combine(install.Current, "work", "one", SessionLayout.DataFileName))).IsTrue();
        await Assert.That(logs.Records.Count(static record => record.EventId.Id is 10)).IsEqualTo(0);
    }

    /// <summary>
    /// A folder that still cannot be listed when the hook's time is over is named in the log, because it is deleted then.
    /// It is named once, although it was tried more than once.
    /// </summary>
    [Test]
    [Arguments(RegistrationIntent.Update)]
    [Arguments(RegistrationIntent.Install)]
    public async Task AFolderThatCouldNeverBeListedIsNamed(RegistrationIntent intent)
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-put-back-never");
        using var logs = new CapturingLoggerProvider();
        var install = await PlantAsync(scratch);
        var old = await MovedAwayAsync(install, intent);

        _ = await MovedSession.LayDownAsync(Path.Combine(old, "work", "one"));

        using (DirectoryDenial.Apply(Path.Combine(old, "work"), FileSystemRights.ListDirectory, InheritanceFlags.None, PropagationFlags.None))
        {
            var left = await ReplacedProgramFolder.PutSessionsBackAsync(intent, install.Root, TimeSpan.Zero, logs.CreateLogger("hook"));

            await Assert.That(logs.Records).IsEmpty().Because("another try can still put it back");
            ReplacedProgramFolder.SayWhatIsLost(left, logs.CreateLogger("hook"));

            // A hook with no time left says it too, behind its last try.
            _ = await RunTheHookAsync(intent, install, await InstalledLayout.CreateAsync(install.Root), spent: TimeSpan.FromMinutes(1));
        }

        await Assert.That((await LogOfAsync(install)).Split("could not be put back").Length).IsEqualTo(2);
        await Assert.That(logs.Records.Count).IsEqualTo(1);
        await Assert.That(logs.Records[0].Message).StartsWith($"What was in {Path.Combine(install.Current, "work")} was moved away");
        await Assert.That(logs.Records[0].Level).IsEqualTo(Microsoft.Extensions.Logging.LogLevel.Error);
    }

    /// <summary>
    /// A folder that Windows does not let BrowserAI list leaves both looks unfinished: a session can be in it, and the
    /// next moment nothing keeps the update from deleting that one.
    /// </summary>
    [Test]
    public async Task AFolderThatCannotBeListedLeavesTheLookUnfinished()
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-unlisted");
        var install = await PlantAsync(scratch);
        var closed = new DirectoryInfo(Path.Combine(install.Current, "payload"));
        var session = Path.Combine(closed.FullName, "one");

        _ = Directory.CreateDirectory(session);
        await File.WriteAllTextAsync(Path.Combine(session, SessionLayout.LockFileName), "{}");
        await Assert.That((await install.SessionAsync()).Session).IsEqualTo(session);

        var rights = closed.GetAccessControl();
        var refusal = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);

        rights.AddAccessRule(refusal);
        closed.SetAccessControl(rights);

        try
        {
            await Assert.That(await install.ReadAsync()).IsEqualTo(InstallFolderReading.Unfinished);
            await Assert.That(await install.SessionAsync()).IsEqualTo(InstallFolderReading.Unfinished);
        }
        finally
        {
            _ = rights.RemoveAccessRule(refusal);
            closed.SetAccessControl(rights);
        }

        await Assert.That(await install.ReadAsync()).IsEqualTo(InstallFolderReading.Clear);
        await Assert.That((await install.SessionAsync()).Session).IsEqualTo(session);
    }

    [Test]
    [Arguments("payload")]
    [Arguments("")]
    public async Task AProgramWithOnlyItsCurrentFolderThereIsNamedWithTheFolder(string inside)
    {
        ArgumentNullException.ThrowIfNull(inside);

        using var scratch = await ScratchDirectory.CreateAsync("folder-look-current");
        var install = await PlantAsync(scratch);
        var folder = inside.Length > 0 ? Path.Combine(install.Current, inside) : install.Current;
        var ready = Path.Combine(scratch.Path, "ready.json");

        using var scope = new JobObjectScope();

        _ = await scope.LaunchAsync(ProbePath, folder, "hold-file", Path.Combine(scratch.Path, "outside.bin"), ready);
        _ = await ProbeReport.ReadAsync(ready, TestDefaults.ProcessHang);

        await Assert.That(await install.LookAsync()).IsEqualTo(new ProgramInTheWay(Probe, folder));
        await Assert.That(await CanBeReplacedAsync(install.Current)).IsFalse();
    }

    /// <summary>
    /// BrowserAI's own programs are not in the way, whatever they have open there: one that runs from the
    /// program folder, and one that runs from the data root, where its browsers are. The same second
    /// program is in the way of an install whose data root is somewhere else.
    /// </summary>
    [Test]
    public async Task BrowserAisOwnProgramsAreNotInTheWay()
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-own");
        var install = await PlantAsync(scratch);
        var payload = Path.Combine(install.Current, "payload");
        var browsers = Path.Combine(install.Data, "browsers");
        List<int> own = [];

        using var scope = new JobObjectScope();

        foreach (var folder in (string[])[install.Current, browsers])
        {
            _ = Directory.CreateDirectory(folder);

            foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(await PlantedProbe.ExecutablePathAsync())!))
            {
                await TestFiles.CopyAsync(file, Path.Combine(folder, Path.GetFileName(file)));
            }

            var ready = Path.Combine(scratch.Path, $"ready-{own.Count}.json");
            var started = await scope.LaunchAsync(Path.Combine(folder, Probe), payload, "hold-file", Path.Combine(scratch.Path, $"outside-{own.Count}.bin"), ready);

            _ = await ProbeReport.ReadAsync(ready, TestDefaults.ProcessHang);
            own.Add(started.Id);
        }

        // The control: Windows says that both have the folder.
        var users = FileUsers.Of(payload);

        await Assert.That(own.All(users.Contains)).IsTrue();

        // A virus scanner can still have one of the copied programs open, and then the look is right to name it. A look
        // that did not get to its end names nobody either, and it says nothing.
        var reading = InstallFolderReading.Unfinished;

        await Assert.That(await WaitForAsync(async () =>
        {
            reading = await install.ReadAsync();

            await Assert.That(reading.Program?.Program).IsNotEqualTo(Probe).Because("the look named one of BrowserAI's own programs");
            return reading == InstallFolderReading.Clear;
        })).IsTrue().Because($"only BrowserAI's own programs have the folder, and the look says {reading}");

        var elsewhere = new InstallFolderLook(install.Root, Path.Combine(scratch.Path, "another-data-root"));

        await Assert.That((await elsewhere.LookForAProgramAsync(CancellationToken.None)).Program).IsEqualTo(new ProgramInTheWay(Probe, payload));
    }

    /// <summary>
    /// A window that lists the program folder shares its deletion and is not in the way, because the rename
    /// goes through. The same window on a folder inside it is in the way, and so is a file open with
    /// everything shared.
    /// </summary>
    [Test]
    public async Task AFolderWindowOnTheProgramFolderItselfIsNotInTheWayAndOneInsideItIs()
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-window");
        var install = await PlantAsync(scratch);
        var payload = Path.Combine(install.Current, "payload");
        var file = Path.Combine(payload, "index.js");
        var host = Path.GetFileName(Environment.ProcessPath)!;

        // An enumeration that has begun holds its folder open the way an Explorer window does.
        using (var listing = Directory.EnumerateFileSystemEntries(install.Current).GetEnumerator())
        {
            _ = listing.MoveNext();

            await Assert.That(FileUsers.Of(install.Current)).Contains(Environment.ProcessId);
            await Assert.That(await install.ReadAsync()).IsEqualTo(InstallFolderReading.Clear);
            await Assert.That(await CanBeReplacedAsync(install.Current)).IsTrue();
        }

        using (var listing = Directory.EnumerateFileSystemEntries(payload).GetEnumerator())
        {
            _ = listing.MoveNext();

            await Assert.That(await install.LookAsync()).IsEqualTo(new ProgramInTheWay(host, payload));
            await Assert.That(await CanBeReplacedAsync(install.Current)).IsFalse();
        }

        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.Asynchronous))
        {
            await Assert.That(await install.LookAsync()).IsEqualTo(new ProgramInTheWay(host, file));
            await Assert.That(await CanBeReplacedAsync(install.Current)).IsFalse();
        }
    }

    /// <summary>
    /// A BrowserAI that is not installed, or whose program folder is not there, has nobody in the way.
    /// </summary>
    [Test]
    public async Task WithNoProgramFolderNobodyIsInTheWay()
    {
        using var scratch = await ScratchDirectory.CreateAsync("folder-look-none");

        foreach (var root in new[] { null, Path.Combine(scratch.Path, "app") })
        {
            var look = new InstallFolderLook(root, scratch.Path);

            await Assert.That(await look.LookForAProgramAsync(CancellationToken.None)).IsEqualTo(InstallFolderReading.Clear);
            await Assert.That(await look.LookForASessionAsync(CancellationToken.None)).IsEqualTo(InstallFolderReading.Clear);
        }
    }

    /// <summary>
    /// Whether Windows lets the folder be renamed, which is what the installer does with it; renamed back
    /// where it does.
    /// </summary>
    private static async Task<bool> CanBeReplacedAsync(string current)
    {
        var aside = current + "-aside";

        try
        {
            Directory.Move(current, aside);
        }
        catch (Exception refusal) when (refusal is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        // What the test itself has open let the first rename through, so it lets this one through too.
        await KeptOnRed.MoveOnceReleasedAsync(aside, current);
        return true;
    }

    /// <summary>
    /// Makes the folder that Velopack has moved the old program to, and answers where the old <c>current\</c> is. An
    /// update moves only that one, and an installer the whole install folder.
    /// </summary>
    private static async Task<string> MovedAwayAsync(Install install, RegistrationIntent intent)
    {
        var aside = intent is RegistrationIntent.Update
            ? Path.Combine(install.Root, "packages", "VelopackTemp", "tmp_0123456789abcdef")
            : install.Beside("0123456789abcdef");
        var old = intent is RegistrationIntent.Update ? aside : Path.Combine(aside, RegistrationTarget.CurrentDirectoryName);

        _ = Directory.CreateDirectory(old);

        if (intent is RegistrationIntent.Install)
        {
            await File.WriteAllTextAsync(Path.Combine(aside, BrowserProcesses.UpdaterFileName), "the old updater");
        }

        return old;
    }

    /// <summary>
    /// Runs the hook of an update or an install on a scratch install, with stand-ins for all that is outside it. No time
    /// goes by for it, so a slow PC takes nothing from what it has for each step.
    /// </summary>
    /// <param name="intent">Which hook.</param>
    /// <param name="install">The scratch install.</param>
    /// <param name="image">The program that the hook runs in.</param>
    /// <param name="appId">The pack.</param>
    /// <param name="standardRoot">The folder that a shipping install has to be in.</param>
    /// <param name="spent">How long the hook has run, at each of its steps.</param>
    /// <param name="forWindows">Happens at one of the steps for Windows. A copy that is not set up has its task removed then.</param>
    /// <param name="forRegisterAi">Happens when RegisterAI is started.</param>
    private static Task<HookOutcome> RunTheHookAsync(
        RegistrationIntent intent,
        Install install,
        string image,
        string appId = ScratchLogonTasks.AppId,
        string? standardRoot = null,
        TimeSpan spent = default,
        Action? forWindows = null,
        Action? forRegisterAi = null) =>
        HookRegistration.RunAsync(
            intent,
            "9.9.9",
            image,
            new SignInTaskTests.RegisterAiWithALook(_ => forRegisterAi?.Invoke()),
            new LocalAppDataPaths(install.Data),
            new ScratchUserPath(),
            new ScratchLogonTasks { WhenRemoved = forWindows },
            appId,
            standardRoot: standardRoot,
            toastActivator: (_, _) =>
            {
                forWindows?.Invoke();
                return "the scratch registry";
            },
            elapsed: () => spent);

    /// <summary>Whether a session's folder has an entry of its own on the list of sessions.</summary>
    private static bool ListedIn(Install install, string session) =>
        new SessionIndex(new LocalAppDataPaths(install.Data), NullLogger.Instance).Knows(SessionPath.For(session));

    /// <summary>What the hooks wrote in their log.</summary>
    private static async Task<string> LogOfAsync(Install install)
    {
        List<string> logs = [];

        foreach (var path in Directory.EnumerateFiles(new LocalAppDataPaths(install.Data).LogDirectory, "*.log"))
        {
            logs.Add(await TestFiles.ReadSharedAsync(path));
        }

        return string.Join('\n', logs);
    }

    private static async Task<Install> PlantAsync(ScratchDirectory scratch)
    {
        var install = new Install(Path.Combine(scratch.Path, ReleaseLayout.PackId), Path.Combine(scratch.Path, "data"));

        _ = Directory.CreateDirectory(Path.Combine(install.Current, "payload"));
        _ = Directory.CreateDirectory(install.Data);
        await File.WriteAllTextAsync(Path.Combine(install.Current, "payload", "index.js"), "// a file of the program folder");

        // The tests ask who has a file of the folder open, and a virus scanner can have the new one for a moment.
        await KeptOnRed.WaitUntilOthersLetGoAsync(install.Current);

        return install;
    }

    /// <summary>A scratch folder with the shape and the name of an install.</summary>
    private sealed record Install(string Root, string Data)
    {
        /// <summary>A folder beside the install, named as an installer names the old one: its extension is replaced, and not added to.</summary>
        public string Beside(string extension) => Path.Combine(Path.GetDirectoryName(Root)!, "BrowserAI." + extension);

        public string Current { get; } = Path.Combine(Root, RegistrationTarget.CurrentDirectoryName);

        /// <summary>The look for a program.</summary>
        public Task<InstallFolderReading> ReadAsync() => new InstallFolderLook(Root, Data).LookForAProgramAsync(CancellationToken.None);

        /// <summary>The look for a session.</summary>
        public Task<InstallFolderReading> SessionAsync() => new InstallFolderLook(Root, Data).LookForASessionAsync(CancellationToken.None);

        public async Task<ProgramInTheWay?> LookAsync() => (await ReadAsync()).Program;
    }
}
