// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Coordination;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Relay;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A root two Windows users could share is refused at startup, and a per-user one that merely looks
/// shared is not.
/// </summary>
/// <remarks>
/// A junction, a <c>subst</c>ed drive letter, an 8.3 short name and the <c>\\?\</c> prefix each make a
/// per-user path fail a string comparison with the profile, and a junction inside the profile can lead
/// out of it. So the check resolves through the filesystem, and every alias here is built for real.
/// </remarks>
internal sealed class InstallRootScopeTests
{
    private static string Profile { get; } = Environment.GetFolderPath(
        Environment.SpecialFolder.UserProfile,
        Environment.SpecialFolderOption.DoNotVerify);

    [Test]
    public async Task TheProductsOwnDefaultRootIsServed()
    {
        // The default data root of every BrowserAI. Refusing it stops every one on the machine.
        var verdict = InstallRootScope.Judge(BrowserAiPaths.Real.RootAppDir, installRoot: null);

        await Assert.That(verdict.MayServe).IsTrue();
        await Assert.That(verdict.Refusal).IsNull();
        await Assert.That(verdict.Unestablished).IsNull();
    }

    [Test]
    public async Task ARootOutsideTheProfileIsRefusedAndTheRefusalSaysWhatToDo()
    {
        using var outside = await ScratchDirectory.CreateAsync("install-root-outside");

        var verdict = InstallRootScope.Judge(outside.Path, installRoot: null);

        await Assert.That(verdict.MayServe).IsFalse();

        var refusal = verdict.Refusal!;

        await Assert.That(refusal).Contains(outside.Path);
        await Assert.That(refusal).Contains(Program.AppRootVariable);
        await Assert.That(refusal).Contains(Program.DataRootArgument);

        await Assert.That(refusal).Contains("the background's pipe is named for its roots and open only to the user who made it");
        await Assert.That(refusal).DoesNotContain("live-instance set");
        // It says what a refused start leaves behind.
        await Assert.That(refusal).EndsWith(
            $"Nothing was started, and no session or browser was created under '{verdict.Detail!.Root}'. "
            + "A refused start leaves this line in the log and, for a background, the refusal in its record under the data root, which every relay answers each call from.");
        // The shipping install's data root is fixed, so the remedy names the folder it has to be in, and
        // <c>--data-root</c> only for a build that was started with it.
        await Assert.That(refusal).Contains("The shipping install keeps its data in this user's LocalAppData folder, which has to be inside the profile. A build started with --data-root has to be handed a folder there:");
        await Assert.That(refusal).DoesNotContain("naming a directory under that profile");

        // The install-to flag moves the install root and never the data root, so reinstalling without it is no
        // remedy here.
        await Assert.That(refusal).DoesNotContain("install-to flag");

        await Assert.That(refusal).Contains("it moves the install root and never the data root");

        // A build that is not installed has one root, and the sentence says so.
        await Assert.That(refusal).Contains("This build is not installed, so its one root is the data root '");
        await Assert.That(refusal).DoesNotContain("the install root is absent");

        // Case-insensitive: Windows returns a path with an upper-case drive letter, while a process keeps the
        // casing its shell gave it. An ordinal comparison passes from PowerShell and fails from Git Bash.
        await Assert.That(refusal.Contains(Profile, StringComparison.OrdinalIgnoreCase)).IsTrue();
    }

    [Test]
    public async Task ARootInsideTheProfileIsServed()
    {
        using var inside = await ScratchDirectory.CreateUnderProfileAsync("install-root-inside");

        var verdict = InstallRootScope.Judge(inside.Path, installRoot: null);

        await Assert.That(verdict.MayServe).IsTrue();
        await Assert.That(verdict.Unestablished).IsNull();
    }

    /// <summary>
    /// <c>%LocalAppData%\BrowserAI</c> is created by the run that needs it, so a check that required the
    /// root to exist would refuse every first run.
    /// </summary>
    [Test]
    public async Task ARootThatDoesNotExistYetIsJudgedByItsDeepestExistingAncestor()
    {
        using var inside = await ScratchDirectory.CreateUnderProfileAsync("install-root-absent");

        var absent = Path.Combine(inside.Path, "not", "created", "yet");

        await Assert.That(Directory.Exists(absent)).IsFalse();
        await Assert.That(InstallRootScope.Judge(absent, installRoot: null).MayServe).IsTrue();

        using var outside = await ScratchDirectory.CreateAsync("install-root-absent-outside");

        // The same the other way, so this does not pass because everything absent is accepted.
        await Assert.That(InstallRootScope.Judge(Path.Combine(outside.Path, "not", "created", "yet"), installRoot: null).MayServe).IsFalse();
    }

    /// <summary>A comparison of prefixes would accept this link, and it leads to a shared root.</summary>
    [Test]
    public async Task AJunctionInsideTheProfileThatLeavesItIsRefused()
    {
        using var inside = await ScratchDirectory.CreateUnderProfileAsync("install-root-junction-out");
        using var target = await ScratchDirectory.CreateAsync("install-root-junction-out-target");

        var link = Path.Combine(inside.Path, "link");

        await PathAliases.JunctionAsync(link, target.Path);

        // The control: the link is spelled inside the profile.
        await Assert.That(link.StartsWith(Profile, StringComparison.OrdinalIgnoreCase)).IsTrue();

        var verdict = InstallRootScope.Judge(link, installRoot: null);

        await Assert.That(verdict.MayServe).IsFalse();
        await Assert.That(verdict.Refusal!.Contains(target.Path, StringComparison.OrdinalIgnoreCase)).IsTrue();
    }

    /// <summary>A comparison of prefixes would refuse this per-user root.</summary>
    [Test]
    public async Task AJunctionOutsideTheProfileThatReachesIntoItIsServed()
    {
        using var outside = await ScratchDirectory.CreateAsync("install-root-junction-in");
        using var target = await ScratchDirectory.CreateUnderProfileAsync("install-root-junction-in-target");

        var link = Path.Combine(outside.Path, "link");

        await PathAliases.JunctionAsync(link, target.Path);

        await Assert.That(InstallRootScope.Judge(link, installRoot: null).MayServe).IsTrue();
    }

    [Test]
    public async Task ASubstitutedDriveStandingForAProfileDirectoryIsServed()
    {
        using var target = await ScratchDirectory.CreateUnderProfileAsync("install-root-subst");
        using var alias = DosDeviceAlias.Substituting(target.Path);

        // The control: the spelling differs, so a comparison of strings would have refused this.
        await Assert.That(alias.Root.StartsWith(Profile, StringComparison.OrdinalIgnoreCase)).IsFalse();

        await Assert.That(InstallRootScope.Judge(alias.PathTo("app-root"), installRoot: null).MayServe).IsTrue();
    }

    [Test]
    public async Task ShortAndExtendedSpellingsOfAProfilePathAreServed()
    {
        // A name long enough to have an 8.3 form.
        using var target = await ScratchDirectory.CreateUnderProfileAsync("install-root-short-name-needs-a-long-component");

        var shortName = PathAliases.ShortNameOf(target.Path);

        await Assert.That(InstallRootScope.Judge(shortName, installRoot: null).MayServe).IsTrue();

        // 8.3 names are a setting of the volume. Without them the check above read the long path, so the run says
        // which of the two it was.
        if (TestContext.Current?.OutputWriter is { } report)
        {
            await report.WriteLineAsync(
                string.Equals(shortName, target.Path, StringComparison.OrdinalIgnoreCase)
                    ? $"8.3 names OFF for this volume: '{target.Path}' has no short name, so none was judged."
                    : $"8.3 names ON for this volume: '{shortName}' was judged.");
        }

        await Assert.That(InstallRootScope.Judge(BrowserAI.Interop.VolumeIdentity.ExtendedLengthPrefix + target.Path, installRoot: null).MayServe).IsTrue();
    }

    /// <summary>
    /// The published background refuses a shared root: it exits non-zero, writes the refusal to the process
    /// log, and creates nothing under the root but its log and the record of the refusal. A relay over that
    /// root answers at once with what was refused and the remedy.
    /// </summary>
    /// <remarks>
    /// The check comes before the sweep, the instance directory and every session. The background judges
    /// the root, and not the relay: a relay started over this root serves its client and waits on its
    /// input.
    /// </remarks>
    [Test]
    [Property("Ring", "Program")]
    public async Task ThePublishedBinaryRefusesToServeOutOfASharedRootAndSaysWhyInTheLog()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        PublishedSlice.EnsureFresh();

        using var outside = await ScratchDirectory.CreateAsync("install-root-published");

        var environment = PublishedSlice.InheritedEnvironment();
        var pipe = PublishedBackground.NewPipeName();
        List<string> arguments = [Program.BackgroundArgument, BackgroundPipe.PipeArgument, pipe, Program.DataRootArgument, outside.Path];

        // Inside a kill-on-close job: a build without the check starts serving and never exits on its own.
        using var job = JobObject.CreateKillOnClose();

        using var process = await JobLauncher.Start(job, PublishedSlice.Executable, arguments, outside.Path, environment);

        var logs = Path.Combine(outside.Path, "logs");
        var said = string.Empty;
        var waited = System.Diagnostics.Stopwatch.StartNew();

        // Until it exits or says that it serves: a hang detector, not a budget.
        while (!process.HasExited && waited.Elapsed < TestDefaults.ProcessHang)
        {
            said = await SaidAsync(logs);

            if (said.Contains(ServesSentence, StringComparison.Ordinal))
            {
                break;
            }

            await Task.Delay(50);
        }

        var exited = await process.WaitForExitAsync(TimeSpan.Zero);

        said = await SaidAsync(logs);

        await Assert.That(said).DoesNotContain(ServesSentence);
        await Assert.That(exited).IsTrue().Because(said);
        await Assert.That(process.TryReadExitCode()).IsEqualTo(1);

        await Assert.That(said).Contains("will not serve out of the data root");
        await Assert.That(said).Contains(Program.AppRootVariable);

        // Nothing was created but the record that names the refusal. BrowserAI's own state under a shared root
        // is what the refusal prevents.
        var record = BackgroundRecord.PathFor(outside.Path, pipe);

        var created = Directory.EnumerateFileSystemEntries(outside.Path)
            .Select(Path.GetFileName)
            .Where(name => !string.Equals(name, "logs", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(name, BackgroundRecord.DirectoryName, StringComparison.OrdinalIgnoreCase))
            .ToList();

        await Assert.That(string.Join(", ", created)).IsEmpty();
        await Assert.That(string.Join(", ", Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(record)!).Select(Path.GetFileName)))
            .IsEqualTo(Path.GetFileName(record));

        // The record names the refusal, the root and the remedy.
        var state = await BackgroundRecord.ReadAsync(record);

        await Assert.That(state).IsNotNull();
        await Assert.That(state!.ProcessId).IsEqualTo(process.Id);
        await Assert.That(state.Ended).IsEqualTo(BackgroundEnd.Refused);
        await Assert.That(state.Refusal).IsNotNull();
        await Assert.That(state.Refusal!.Which).IsEqualTo(JudgedRoot.Data);
        await Assert.That(state.Refusal.Remedy).StartsWith("give BrowserAI a data root under");

        // A relay over this root answers its first call at once. Without the record it would hold each call
        // for its whole bound and then say that no background is running.
        List<string> relayArguments = [Program.McpArgument, BackgroundPipe.PipeArgument, pipe, Program.DataRootArgument, outside.Path];

        await using var relay = await RawStdioClient.StartAsync(PublishedSlice.Executable, relayArguments, outside.Path, environment);

        _ = await relay.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var crash = await relay.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_snapshot",
            ["arguments"] = new JsonObject
            {
                ["session"] = Path.Combine(outside.Path, "never-opened"),
                ["why"] = "the suite calling a relay whose background refused its root",
            },
        });

        var text = string.Concat((crash["content"]?.AsArray() ?? []).Select(block => (string?)block?["text"] ?? string.Empty));

        await Assert.That((bool?)crash["isError"]).IsTrue();
        await Assert.That(text).IsEqualTo(RelayErrors.RootRefused("browser_snapshot", state.Refusal, logs)).Because(text);
        await Assert.That(text).DoesNotContain("crashed");
        await Assert.That(await RelayRecords.ReasonsAsync(outside.Path, relay)).IsEqualTo(RelayRecords.HeldNothing)
            .Because("holding cannot change a recorded refusal, so the relay holds nothing");
    }

    /// <summary>What a background writes once its pipe is taken and it serves.</summary>
    private const string ServesSentence = "BrowserAI's background serves";

    /// <summary>
    /// Every log file under a root's <c>logs\</c>, joined, or an empty string when there is none.
    /// </summary>
    private static async Task<string> SaidAsync(string logs) =>
        Directory.Exists(logs)
            ? string.Join(Environment.NewLine, await Task.WhenAll(Directory.EnumerateFiles(logs).Select(ReadSharedAsync)))
            : string.Empty;

    /// <summary>Reads a log file that the writer may still hold open.</summary>
    private static async Task<string> ReadSharedAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
        using var reader = new StreamReader(stream);

        return await reader.ReadToEndAsync();
    }

    /// <summary>A UNC root is refused without opening anything on it.</summary>
    /// <remarks>
    /// A filesystem call against an unreachable share takes about 22 seconds, so a check that does not
    /// decide on the spelling alone stalls every start.
    /// </remarks>
    [Test]
    public async Task AUncRootIsRefusedOnItsSpellingAlone()
    {
        var verdict = InstallRootScope.Judge(@"\\10.255.255.1\browserai\root", installRoot: null);

        await Assert.That(verdict.MayServe).IsFalse();
        await Assert.That(verdict.Refusal!).Contains("UNC");
    }

    /// <summary>
    /// An install root outside the profile is refused even when the data root is inside it, and the refusal
    /// offers the remedy that can move it.
    /// </summary>
    /// <remarks>
    /// Applying an update ends every process under the install root, another user's included. The data root
    /// is a good one here, so that a check that never looks at the second argument fails.
    /// </remarks>
    [Test]
    public async Task AnInstallRootOutsideTheProfileIsRefusedEvenWhenTheDataRootIsNot()
    {
        using var good = await ScratchDirectory.CreateUnderProfileAsync("install-root-data-ok");
        using var outside = await ScratchDirectory.CreateAsync("install-root-install-outside");

        // The control first: the same data root with no install root is served.
        await Assert.That(InstallRootScope.Judge(good.Path, installRoot: null).MayServe).IsTrue();

        var verdict = InstallRootScope.Judge(good.Path, outside.Path);

        await Assert.That(verdict.MayServe).IsFalse();

        var refusal = verdict.Refusal!;

        // It names the root at fault, and says which kind of root it is.
        await Assert.That(refusal).Contains(outside.Path);
        await Assert.That(refusal).Contains("install root");

        // Both roots, always, because two different settings move them.
        await Assert.That(refusal).Contains(good.Path);

        // The remedy that can move an install root. Offering BROWSERAI_ROOT here would send somebody to a
        // setting that has no effect on this root.
        await Assert.That(refusal).Contains("uninstall this copy, then run BrowserAI.exe again without --installto, which installs it into this user's LocalAppData folder; that folder has to be inside '");
        await Assert.That(refusal).DoesNotContain(Program.AppRootVariable);
        await Assert.That(refusal).Contains("applying an update ends every process under the install root");
        await Assert.That(refusal.Contains(Profile, StringComparison.OrdinalIgnoreCase)).IsTrue();
        await Assert.That(refusal).DoesNotContain("Setup.exe");

        await Assert.That(refusal).Contains($"Its two roots are the data root '");
        await Assert.That(refusal).DoesNotContain("two different levers");
    }

    /// <summary>
    /// The default installed layout, <c>%LocalAppData%\BrowserAI.app</c> beside
    /// <c>%LocalAppData%\BrowserAI</c>, is served, and so is any install root inside the profile.
    /// </summary>
    [Test]
    public async Task TheInstalledLayoutIsServedAndSoIsAnyInstallRootInsideTheProfile()
    {
        using var inside = await ScratchDirectory.CreateUnderProfileAsync("install-root-install-inside");

        var scratch = InstallRootScope.Judge(BrowserAiPaths.Real.RootAppDir, inside.Path);

        await Assert.That(scratch.MayServe).IsTrue();
        await Assert.That(scratch.Refusal).IsNull();
        await Assert.That(scratch.Unestablished).IsNull();

        // The real pair, composed from the product's own data root. Refusing it stops every installed
        // BrowserAI.
        var installed = BrowserAiPaths.Real.RootAppDir + ".app";

        var real = InstallRootScope.Judge(BrowserAiPaths.Real.RootAppDir, installed);

        await Assert.That(real.MayServe).IsTrue();
        await Assert.That(real.Refusal).IsNull();
    }

    /// <summary>
    /// Two roots neither of which could be settled are said in one line that names each root once and says
    /// the cost once.
    /// </summary>
    /// <remarks>
    /// Neither case can be provoked on a working filesystem, so the composition is asked directly, with the
    /// sentences <c>Judge</c> writes for one root.
    /// </remarks>
    [Test]
    public async Task TwoRootsNeitherOfWhichCouldBeSettledAreSaidInOneLine()
    {
        const string Tail = " It is serving anyway. If two Windows users share this root, nothing reports it at run time: the second user's background finds its pipe's name taken and exits, and applying an update ends every process under the install root, the other user's browsers included. This is the one line that would say so.";

        var data = @"The filesystem would not say what it calls 'C:\Users\someone', so BrowserAI cannot tell whether its data root 'C:\Users\someone\data' is inside this user's profile at 'C:\Users\someone'." + Tail;
        var install = @"The filesystem would not say what it calls 'C:\Users\someone', so BrowserAI cannot tell whether its install root 'C:\Users\someone\app' is inside this user's profile at 'C:\Users\someone'." + Tail;

        var both = InstallRootScope.BothUnestablished(data, install, @"C:\Users\someone\data", @"C:\Users\someone\app");

        await Assert.That(both.Split("It is serving anyway.").Length - 1).IsEqualTo(1).Because(both);
        await Assert.That(both.Split("This is the one line that would say so.").Length - 1).IsEqualTo(1).Because(both);
        await Assert.That(both).Contains(@"its data root 'C:\Users\someone\data' is inside this user's profile at 'C:\Users\someone'. The filesystem would not say");
        await Assert.That(both).Contains("If two Windows users share these roots, nothing reports it at run time");

        var noProfile = InstallRootScope.BothUnestablished(
            @"Windows reported no profile directory for this user, so BrowserAI cannot tell whether its data root 'D:\data' is a per-user one.",
            @"Windows reported no profile directory for this user, so BrowserAI cannot tell whether its install root 'D:\app' is a per-user one.",
            @"D:\data",
            @"D:\app");

        await Assert.That(noProfile).IsEqualTo(@"Windows reported no profile directory for this user, so BrowserAI cannot tell whether its data root 'D:\data' and its install root 'D:\app' are per-user ones.");
    }

    /// <summary>
    /// The data root is judged first: a refusal that names the install root would send somebody to
    /// reinstall over a problem that a setting caused.
    /// </summary>
    [Test]
    public async Task WhenBothRootsAreOutsideTheProfileTheDataRootIsTheOneRefused()
    {
        using var badData = await ScratchDirectory.CreateAsync("install-root-both-data");
        using var badInstall = await ScratchDirectory.CreateAsync("install-root-both-install");

        var verdict = InstallRootScope.Judge(badData.Path, badInstall.Path);

        await Assert.That(verdict.MayServe).IsFalse();

        var refusal = verdict.Refusal!;

        await Assert.That(refusal).Contains($"will not serve out of the data root '{badData.Path}'");
        await Assert.That(refusal).Contains(Program.AppRootVariable);

        // Both are named, so the first problem does not hide the second.
        await Assert.That(refusal).Contains(badInstall.Path);
    }
}
