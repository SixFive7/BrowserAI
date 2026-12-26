// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using BrowserAI.App;
using BrowserAI.Hosting;
using BrowserAI.Registration;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// The folders a start is handed decide whose settings its RegisterAI reads and changes: a test pack
/// handed a set hands exactly that to RegisterAI, a test pack handed none starts no RegisterAI at
/// all, and the shipping pack ignores them; and every set this suite hands over covers every AI app
/// the payload's RegisterAI knows.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the folders are arguments, since 2026-12-21.</b> The install hook reads
/// <c>BROWSERAI_HARNESS_HOMES</c> once, in <see cref="InstallerSettings"/>, and writes each folder
/// into the task's action as <c>--harness-home</c>, because a process the Task Scheduler starts
/// never sees its starter's environment. Only the test pack and builds that are not installed
/// honour them. The build's choice, for his review. <i>Previously <c>ClientHomesTests</c>, over a
/// variable and an argument each for Claude Code and for Codex, until 2026-12-26.</i>
/// </para>
/// <para>
/// <b>What is observed is what the process RegisterAI would be is handed.</b> Where an install
/// keeps RegisterAI, each arm puts a copy of <c>cmd.exe</c>, which an arm runs to echo the
/// variables and nothing else of the environment, so no app is read or changed by any arm,
/// and the suite's own environment is never printed. A file no process can be started from is
/// not used: Windows answers the start of one with a dialog on the screen and waits for a
/// person to close it, seen on 2026-12-21 in a run of this class. One
/// arm runs the payload's real RegisterAI, naming programs that do not exist, so that
/// RegisterAI says which files it would read and starts no app. Each arm was watched red
/// against the tree with the behaviour it holds taken out; its remarks say how.
/// </para>
/// </remarks>
internal sealed class HarnessHomesTests
{
    private static readonly string TestPack = ReleaseLayout.TestPackId;

    /// <summary>The settings folder of an app nobody knows, whose variable the product takes like any other.</summary>
    private const string Invented = "SOME_NEW_APP_HOME";

    /// <summary>
    /// A test pack handed no folder, or a set with one entry that cannot be used, starts no
    /// RegisterAI: not for a read of the page and not at its start.
    /// </summary>
    /// <remarks>
    /// Red against a <see cref="HarnessHomes.ToolFor"/> that handed a test pack with no folder the
    /// RegisterAI beside its image: what it made was a RegisterAI that starts. Red also against a
    /// <see cref="HarnessHomes.Of"/> that left an entry it could not use out of the set, which
    /// handed RegisterAI every folder but that one, and against a <see cref="HarnessHomes.ToolFor"/>
    /// that took a set without the profile's own variables.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ATestPackHandedNoWholeSetOfFoldersStartsNoRegisterAiForAPageReadOrAtItsStart()
    {
        using var install = await ScratchDirectory.CreateAsync("homes-none");
        using var data = await ScratchDirectory.CreateAsync("homes-none-data");
        using var folders = await ScratchDirectory.CreateAsync("homes-none-homes");

        var image = await InstalledLayout.CreateAsync(install.Path);

        await PutAnEchoWhereRegisterAiIsAsync(image);

        // The control: the RegisterAI an install keeps is started where it is, which the copy
        // there shows by what it echoes.
        var tried = await RegisterAiTool.Beside(image).RunAsync(["/d", "/c", "echo", "started"], TestDefaults.ProcessHang);

        await Assert.That(tried.Failure).IsNull();
        await Assert.That(tried.Output.Trim()).IsEqualTo("started");

        var whole = (await ScratchHomes.CreateAsync(folders.Path)).Homes;

        foreach (var handed in new[]
        {
            HarnessHomes.None,
            HarnessHomes.Of([.. whole.Entries, $@"{Invented}=scratch\relative"]),
            HarnessHomes.Of([.. whole.Entries, $@"USER PROFILE={folders.Path}"]),
            HarnessHomes.Of([.. whole.Entries, whole.Entries[0]]),
            HarnessHomes.In([.. whole.Arguments, HarnessHomes.Argument]),
        })
        {
            await Assert.That(handed.Any).IsFalse().Because($"handed {handed}");

            var tool = HarnessHomes.ToolFor(image, TestPack, handed);

            await Assert.That(tool is RefusingRegisterAi).IsTrue().Because($"handed {handed}");

            // A read of the page.
            var state = await AppState.ReadAsync(tool, data.Path);

            await Assert.That(state.Clients.Count).IsEqualTo(RegistrationClient.All.Count);

            foreach (var client in state.Clients)
            {
                await Assert.That(client.Unanswered).Contains("RegisterAI is not started").Because($"handed {handed}");
            }

            // The pass a start runs.
            var outcome = await SettingsRegistration.FollowAsync(RegistrationIntent.Start, image, tool, data.Path, TestPack, "9.9.9", NullLogger.Instance);

            await Assert.That(outcome.NotFollowed).Contains("RegisterAI is not started").Because($"handed {handed}");
            await Assert.That(outcome.Wrote).IsFalse();
            await Assert.That(File.Exists(RegistrationRecord.PathFor(data.Path))).IsFalse();
        }

        // A set that leaves one of the profile's own variables out, which every app has, is
        // refused by that name, for the test pack and for a build that is not installed.
        foreach (var variable in HarnessHomes.ProfileVariables)
        {
            var without = HarnessHomes.Of(whole.Entries.Where(entry => !entry.StartsWith(variable + "=", StringComparison.Ordinal)));

            await Assert.That(without.Problem).IsNull();

            foreach (var pack in new[] { TestPack, null })
            {
                await Assert.That((HarnessHomes.ToolFor(image, pack, without) as RefusingRegisterAi)?.Why).Contains($"none for {variable} (");
            }
        }

        // A build that is not installed is not a test pack: handed none, it runs the RegisterAI
        // beside it, and handed a set that cannot be used, none.
        await Assert.That(HarnessHomes.ToolFor(image, packId: null, HarnessHomes.None) is RegisterAiTool).IsTrue();
        await Assert.That(HarnessHomes.ToolFor(image, packId: null, HarnessHomes.Of(["=x"])) is RefusingRegisterAi).IsTrue();
    }

    /// <summary>
    /// A test pack handed a set hands RegisterAI exactly that, each folder under its own variable,
    /// an app's nobody knows included, and RegisterAI reads every app's entry in its folder.
    /// </summary>
    /// <remarks>
    /// Red against a <see cref="HarnessHomes.ToolFor"/> that handed a test pack the RegisterAI
    /// beside its image with no folders: the echo named the test host's own.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ATestPackHandedTheFoldersHandsExactlyThoseToRegisterAi()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var install = await ScratchDirectory.CreateAsync("homes-all");
        using var folders = await ScratchDirectory.CreateAsync("homes-all-homes");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var homes = await ScratchHomes.CreateAsync(folders.Path);
        var handed = HarnessHomes.Of([.. homes.Homes.Entries, $"{Invented}={folders.Path}"]);

        await Assert.That(handed.Problem).IsNull();
        await PutAnEchoWhereRegisterAiIsAsync(image);

        var tool = HarnessHomes.ToolFor(image, TestPack, handed);

        await Assert.That(tool is RefusingRegisterAi).IsFalse();
        await Assert.That(tool.Executable).IsEqualTo(RegisterAiTool.Beside(image).Executable);
        await Assert.That(await EchoedAsync(tool, handed.Folders.Keys)).IsEqualTo(string.Join(' ', handed.Folders.Values.Select(folder => $"[{folder}]")));

        // RegisterAI itself, the payload's, reads every app's entry in its folder. Naming
        // programs that are not there keeps it from starting any of them.
        var before = Directory.EnumerateFileSystemEntries(folders.Path, "*", SearchOption.AllDirectories).Count();
        var real = HarnessHomes.ToolFor(Path.Combine(RepositoryLayout.Root.FullName, RegistrationTarget.AppFileName), TestPack, homes.Homes);
        var variables = HarnessVariables.FromDescribe(await DescribedAsync(homes));

        await Assert.That(real.Executable).IsEqualTo(RepositoryPayload.RegisterAi);
        await HarnessVariables.HoldAsync(real, variables, homes.Environment);
        await Assert.That(Directory.EnumerateFileSystemEntries(folders.Path, "*", SearchOption.AllDirectories).Count()).IsEqualTo(before);
    }

    /// <summary>
    /// The folders reach the task's action quoted and trimmed, a start reads them back from its
    /// arguments, and a start handed none reads them from what its install's hooks saved.
    /// </summary>
    /// <remarks>
    /// Red against a <see cref="HarnessHomes.ForStartAsync"/> that took only what it was handed:
    /// the start handed none read no folders back from its install's task. Red also against a
    /// <see cref="SignInTask.HarnessHomesIn"/> that read the first folder of the action alone.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheFoldersTravelInTheTasksActionAndAStartReadsThemBack()
    {
        using var install = await ScratchDirectory.CreateAsync("homes-action");

        const string First = @"C:\Users\some one\scratch\first";
        const string Second = @"C:\Users\some one\scratch\second";
        const string Third = @"C:\Users\some one\scratch\third";

        var handed = HarnessHomes.Of([$"{HarnessVariables.ClaudeConfigDir}={First}", $"{HarnessVariables.CodexHome}={Second}", $"{Invented}={Third}"]);
        var action = SignInTask.ArgumentsFor(
            dataRoot: null,
            updateSource: null,
            HarnessHomes.Of([$@"{HarnessVariables.ClaudeConfigDir}={First}\", $"{HarnessVariables.CodexHome}={Second}", $"{Invented}={Third}"]));

        foreach (var entry in handed.Entries)
        {
            await Assert.That(action).Contains($"{HarnessHomes.Argument} \"{entry}\"");
        }

        var args = Relay.ClientRecognition.Split(@"""C:\Users\someone\BrowserAI\current\BrowserAI.exe"" " + action.Replace("$(Arg0)", "person", StringComparison.Ordinal))
            .Skip(1)
            .ToList();

        await Assert.That(HarnessHomes.In(args)).IsEqualTo(handed);
        await Assert.That(await HarnessHomes.ForStartAsync(HarnessHomes.In(args), install.Path, TestPack)).IsEqualTo(handed);

        // Handed none, the start reads what the install's hooks saved.
        var image = await InstalledLayout.CreateAsync(install.Path);

        await File.WriteAllTextAsync(
            Path.Combine(install.Path, SignInTask.SavedDefinitionFileName),
            SignInTask.DefinitionFor(image, "S-1-5-21-0-0-0-1001", install.Path, action));

        await Assert.That(await HarnessHomes.ForStartAsync(HarnessHomes.None, install.Path, TestPack)).IsEqualTo(handed);
        await Assert.That(await HarnessHomes.ForStartAsync(HarnessHomes.None, installRoot: null, TestPack)).IsEqualTo(HarnessHomes.None);

        // Handed a set that cannot be used, a start does not fall back on the saved one.
        await Assert.That((await HarnessHomes.ForStartAsync(HarnessHomes.Of([$@"{Invented}=scratch\relative"]), install.Path, TestPack)).Problem).IsNotNull();

        // The installer's one variable, and a hook run without it.
        var installers = await InstallerSettings.ReadAsync(install.Path, TestPack, name => name == HarnessHomes.InstallerVariable ? handed.InstallerValue : null);
        var saved = await InstallerSettings.ReadAsync(install.Path, TestPack, _ => null);

        await Assert.That(installers.HomesNamed).IsEqualTo(handed);
        await Assert.That(saved.HomesNamed).IsEqualTo(handed);
    }

    /// <summary>
    /// The shipping pack ignores the folders, whether its start was handed them, its install's
    /// task names them or the installer's environment does, and its RegisterAI is handed none.
    /// </summary>
    /// <remarks>
    /// Red against a <see cref="HarnessHomes.For"/> and a <see cref="HarnessHomes.ForStartAsync"/>
    /// that judged no pack: the shipping pack kept the folders it was handed.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheShippingPackIgnoresTheFolders()
    {
        using var install = await ScratchDirectory.CreateAsync("homes-shipping");
        using var folders = await ScratchDirectory.CreateAsync("homes-shipping-homes");

        const string Shipping = StandardLocation.ShippingPackId;

        var image = await InstalledLayout.CreateAsync(install.Path);
        var handed = (await ScratchHomes.CreateAsync(folders.Path)).Homes;

        await Assert.That(HarnessHomes.For(Shipping, handed)).IsEqualTo(HarnessHomes.None);
        await Assert.That(await HarnessHomes.ForStartAsync(handed, install.Path, Shipping)).IsEqualTo(HarnessHomes.None);

        // Its task saved with them, and the installer's environment naming them.
        await File.WriteAllTextAsync(
            Path.Combine(install.Path, SignInTask.SavedDefinitionFileName),
            SignInTask.DefinitionFor(image, "S-1-5-21-0-0-0-1001", install.Path, SignInTask.ArgumentsFor(null, null, handed)));

        await Assert.That(await HarnessHomes.ForStartAsync(HarnessHomes.None, install.Path, Shipping)).IsEqualTo(HarnessHomes.None);

        string? installers(string name) => name == HarnessHomes.InstallerVariable ? handed.InstallerValue : null;

        var installed = await InstallerSettings.ReadAsync(install.Path, Shipping, installers);

        await Assert.That(installed.HomesNamed).IsEqualTo(HarnessHomes.None);
        await Assert.That(SignInTask.ArgumentsFor(installed.DataRoot, installed.UpdateSource, installed.Homes)).IsEqualTo(SignInTask.Arguments);

        // The control: the same read under the test pack names them.
        await Assert.That((await InstallerSettings.ReadAsync(install.Path, TestPack, installers)).HomesNamed).IsEqualTo(handed);

        // What RegisterAI is handed: the test pack every folder, the shipping pack none.
        await PutAnEchoWhereRegisterAiIsAsync(image);

        await Assert.That(await EchoedAsync(HarnessHomes.ToolFor(image, TestPack, handed), handed.Folders.Keys)).Contains(folders.Path);
        await Assert.That(await EchoedAsync(HarnessHomes.ToolFor(image, Shipping, handed), handed.Folders.Keys)).DoesNotContain(folders.Path);
    }

    /// <summary>
    /// The set of variables is worked out from RegisterAI's own <c>describe</c>, and an app that
    /// yields none of its own stops the suite by name.
    /// </summary>
    /// <remarks>
    /// Red against a <see cref="HarnessVariables.FromDescribe"/> that skipped an app whose
    /// <c>config</c> opens with no variable, and against one that took <c>%USERPROFILE%</c> for a
    /// variable of the app's own: RegisterAI does not read that one, so moving it moves nothing.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnAppRegisterAiKnowsWithNoVariableOfItsOwnStopsTheSuiteByName()
    {
        static string described(string config) =>
            $$"""{"harnesses":[{"id":"known","config":"%KNOWN_HOME%\\settings.json when that variable is set, else elsewhere"},{"id":"newcomer"{{config}}}]}""";

        // The control: two apps, each with a variable of its own.
        var both = HarnessVariables.FromDescribe(described(""","config":"%NEWCOMER_HOME%\\config.yml" """));

        await Assert.That(string.Join(", ", both.Select(pair => $"{pair.Key}={pair.Value}"))).IsEqualTo("known=KNOWN_HOME, newcomer=NEWCOMER_HOME");

        foreach (var config in new[]
        {
            string.Empty,
            ""","config":null""",
            ""","config":"C:\\ProgramData\\Newcomer\\settings.json" """,
            ""","config":".newcomer\\settings.json in the user profile, or %NEWCOMER_HOME%" """,
            ""","config":"%USERPROFILE%\\.newcomer\\settings.json" """,
            ""","config":"%AppData%\\Newcomer\\settings.json" """,
        })
        {
            await Assert.That(() => HarnessVariables.FromDescribe(described(config)))
                .Throws<InvalidOperationException>()
                .WithMessageContaining("'newcomer'", StringComparison.Ordinal);
        }

        await Assert.That(() => HarnessVariables.FromDescribe("""{"harnesses":[]}""")).Throws<InvalidOperationException>();
        await Assert.That(() => HarnessVariables.FromDescribe("""{"schemaVersion":1}""")).Throws<InvalidOperationException>();
    }

    /// <summary>
    /// A variable that does not move an app's settings is found out before the set is handed over:
    /// RegisterAI has to name every app's file below its own folder.
    /// </summary>
    /// <remarks>
    /// Red against a <see cref="HarnessVariables.HoldAsync"/> that asked whether RegisterAI
    /// answered and not where the files are.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AVariableThatDoesNotMoveAnAppsSettingsIsFoundOut()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var folders = await ScratchDirectory.CreateAsync("homes-hold");

        var homes = await ScratchHomes.CreateAsync(folders.Path);
        var variables = HarnessVariables.FromDescribe(await DescribedAsync(homes));
        var tool = homes.Tool(RepositoryPayload.RegisterAi);

        // The control: the set as it is.
        await HarnessVariables.HoldAsync(tool, variables, homes.Environment);

        // One app is said to be moved by another folder than the one RegisterAI reads it in.
        foreach (var id in variables.Keys)
        {
            var elsewhere = homes.Environment.ToDictionary(StringComparer.OrdinalIgnoreCase);

            elsewhere[variables[id]] = Path.Combine(folders.Path, "elsewhere");

            await Assert.That(async () => await HarnessVariables.HoldAsync(tool, variables, elsewhere))
                .Throws<InvalidOperationException>()
                .WithMessageContaining($"'{id}'", StringComparison.Ordinal);
        }

        // An app RegisterAI does not answer for.
        await Assert.That(async () => await HarnessVariables.HoldAsync(
                tool,
                variables.Append(new KeyValuePair<string, string>("newcomer", HarnessVariables.CodexHome)).ToDictionary(),
                homes.Environment))
            .Throws<InvalidOperationException>();
    }

    /// <summary>
    /// Every variable of the payload's RegisterAI is one of the three this test host names empty
    /// folders for from its first moment, so an arm that hands a process no folder reaches those.
    /// </summary>
    /// <remarks>
    /// A red here is a RegisterAI that knows one app more: every set the suite hands over covers it
    /// already, and <see cref="HarnessVariables.KnownToday"/>, the setup of
    /// <c>build/Get-RegisterAi.ps1</c> and this list take its variable. Red against a
    /// <see cref="HarnessVariables.KnownToday"/> without DeepSeek Harness's.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheTestHostNamesAnEmptyFolderForEveryAppTheRegisterAiInThePayloadKnows()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        await Assert.That(string.Join(", ", await HarnessVariables.AllAsync()))
            .IsEqualTo(string.Join(", ", HarnessVariables.KnownToday.Order(StringComparer.Ordinal)));

        foreach (var variable in HarnessVariables.KnownToday)
        {
            await Assert.That(Environment.GetEnvironmentVariable(variable)).IsEqualTo(Path.Combine(HomeCanaries.Root, variable));
        }

        // And its programs are the ones no arm starts without the whole set.
        using var folders = await ScratchDirectory.CreateAsync("homes-known");
        using var described = JsonDocument.Parse(await DescribedAsync(await ScratchHomes.CreateAsync(folders.Path)));

        await Assert.That(string.Join(", ", described.RootElement.GetProperty("harnesses").EnumerateArray().Select(harness => harness.GetProperty("executable").GetString()).Order(StringComparer.Ordinal)))
            .IsEqualTo(string.Join(", ", HarnessVariables.ProgramsKnownToday.Order(StringComparer.Ordinal)));
    }

    /// <summary>
    /// Every set the suite hands over moves the person's whole profile beside the apps' settings,
    /// and an app, or a program that is handed one to start, does not start without all of it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why, 2026-12-26.</b> An app started that day to print its help, with its settings folder
    /// left out, wrote into the person's own. The settings folder is what <c>describe</c> names; what
    /// an app writes beside it, it finds through the profile's variables, which are the same for all.
    /// </para>
    /// <para>
    /// Red against a <see cref="HarnessVariables.FoldersIn"/> that made the apps' folders alone, and
    /// against a <see cref="ClientRun"/> and a <see cref="RawStdioClient"/> that started what they
    /// were given: the stand-in for the app ran.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task NoAppIsStartedWithAFolderOfThePersonsLeftWhereItIs()
    {
        using var scratch = await ScratchDirectory.CreateAsync("homes-nine");

        var homes = await ScratchHomes.CreateAsync(scratch.Path);
        var every = HarnessVariables.KnownToday.Concat(HarnessHomes.ProfileVariables).ToList();

        await Assert.That(every.Count).IsEqualTo(9);

        foreach (var variable in every)
        {
            await Assert.That(homes.Environment[variable]).StartsWith(scratch.Path + Path.DirectorySeparatorChar);
            await Assert.That(Directory.Exists(homes.Environment[variable])).IsTrue();
        }

        // A stand-in under an app's name, so that a start that is not refused starts no app.
        var app = Path.Combine(scratch.Path, HarnessVariables.ProgramsKnownToday[1]);
        var starter = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        string[] nothing = ["/d", "/c", "exit"];

        await TestFiles.CopyAsync(starter, app, overwrite: true);

        foreach (var variable in every)
        {
            var person = homes.Environment.ToDictionary(StringComparer.OrdinalIgnoreCase);

            person[variable] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            await Assert.That(async () => (await ClientRun.StartAsync(app, scratch.Path, person, nothing)).Dispose())
                .Throws<InvalidOperationException>()
                .WithMessageContaining($"{variable} would name", StringComparison.Ordinal);

            await Assert.That(async () => (await ClientRun.StartAsync(starter, scratch.Path, new Dictionary<string, string>(person, StringComparer.OrdinalIgnoreCase) { ["AN_APP"] = app }, nothing)).Dispose())
                .Throws<InvalidOperationException>()
                .WithMessageContaining($"{variable} would name", StringComparison.Ordinal);

            await Assert.That(async () => await (await RawStdioClient.StartAsync(app, nothing, scratch.Path, person)).DisposeAsync())
                .Throws<InvalidOperationException>()
                .WithMessageContaining($"{variable} would name", StringComparison.Ordinal);
        }

        // The controls: with the whole set the app's stand-in runs, and a program that is no app and
        // is handed none is not held to it.
        using var whole = await ClientRun.StartAsync(app, scratch.Path, homes.Environment, nothing);
        using var other = await ClientRun.StartAsync(starter, scratch.Path, new Dictionary<string, string>(), nothing);

        await Assert.That(await whole.WaitForExitAsync(TestDefaults.ProcessHang)).IsTrue();
        await Assert.That(await other.WaitForExitAsync(TestDefaults.ProcessHang)).IsTrue();
    }

    /// <summary>
    /// A run in which a process reached one of the empty folders is refused, and one in which none
    /// did is not.
    /// </summary>
    /// <remarks>
    /// Red against a <see cref="HomeCanaries.FilesIn"/> that read the top directory alone. The
    /// refusal itself is raised in the session hook that writes the coverage block, which no filter
    /// can deselect.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ARunThatReachedAnAppsSettingsWithoutTheArmsOwnFoldersIsRefused()
    {
        using var scratch = await ScratchDirectory.CreateAsync("homes-canary");

        var home = Directory.CreateDirectory(Path.Combine(scratch.Path, "app", "profiles", "desktop")).FullName;

        await Assert.That(HomeCanaries.FilesIn(scratch.Path)).IsEmpty();
        await Assert.That(HomeCanaries.Refusal(HomeCanaries.FilesIn(scratch.Path))).IsNull();
        await Assert.That(HomeCanaries.FilesIn(Path.Combine(scratch.Path, "not-there"))).IsEmpty();

        await File.WriteAllTextAsync(Path.Combine(home, "cordis.patch.yml"), "- id: browserai\n");

        await Assert.That(HomeCanaries.Refusal(HomeCanaries.FilesIn(scratch.Path)))
            .Contains(Path.Combine("app", "profiles", "desktop", "cordis.patch.yml"));
    }

    /// <summary>
    /// Every RegisterAI the product starts is made by <see cref="HarnessHomes.ToolFor"/>, so no
    /// path of the background, the page, the report or a hook reaches RegisterAI without the
    /// judgement above.
    /// </summary>
    /// <remarks>
    /// The positive control is the one place that makes it, which the scan has to find. Red
    /// against a tree with a call of <c>RegisterAiTool.Beside</c> added to the page read's file:
    /// the scan named <c>AppState.cs</c> beside <c>HarnessHomes.cs</c>.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryRegisterAiTheProductStartsIsMadeByTheOneJudgementOfItsFolders()
    {
        string[] makers = ["RegisterAiTool.Beside(", "new RegisterAiTool("];

        var found = new List<string>();

        foreach (var file in RepositoryLayout.ProductSourceFiles)
        {
            var code = await RepositoryLayout.ReadCodeAsync(file);

            if (makers.Any(maker => code.Contains(maker, StringComparison.Ordinal)))
            {
                found.Add(Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName));
            }
        }

        await Assert.That(string.Join(", ", found)).IsEqualTo(Path.Combine("src", "BrowserAI.Core", "Registration", "HarnessHomes.cs"));
    }

    /// <summary>
    /// Every RegisterAI a test makes is handed the folders by the harness that makes the whole set,
    /// except the five that name a stand-in or a file that is not there; and the build script that
    /// asks a RegisterAI for its version names every folder before it starts it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why it matters more since RegisterAI 1.0.0, 2026-12-25.</b> Until then RegisterAI's own
    /// hand wrote no file of Claude Code's: <c>claude</c> did, in the folder
    /// <c>CLAUDE_CONFIG_DIR</c> names. From 1.0.0 on <c>register</c> and <c>unregister</c> write
    /// the approval rule into that folder's <c>settings.json</c> themselves, and since 2026-12-26
    /// the settings of every app it knows, DeepSeek Harness's by its own hand, so a start of the
    /// real one without a scratch folder reaches the person's own settings.
    /// </para>
    /// <para>
    /// Red against the tree it was written in: the scan named <c>RegistrationTests.cs</c>, whose
    /// real-client arm made its RegisterAI with no folders and relied on this process's
    /// environment, and the script, which started <c>--version</c> with its caller's. Red on
    /// 2026-12-26 against the script without DeepSeek Harness's variable, and against the script
    /// without the profile's.
    /// <b>What it cannot see</b>: a RegisterAI made some other way. <c>RegisterAiTool.Beside</c>
    /// names no folders, and no test starts the real one through it. An installer's hooks start
    /// one, and every arm that runs an installer names the folders in that installer's environment.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryRegisterAiTheSuiteAndTheBuildStartIsHandedEveryFolder()
    {
        // The controls: an argument with a comma inside it is one argument.
        await Assert.That(Made("new RegisterAiTool(Path.Combine(root, \"RegisterAI.exe\"))")).IsEqualTo((1, 0));
        await Assert.That(Made("new RegisterAiTool(Path.Combine(root, \"RegisterAI.exe\"), homes)")).IsEqualTo((0, 1));

        var without = new List<string>();
        var with = new List<string>();

        foreach (var file in RepositoryLayout.SourceFilesUnder(["tests"], ["*.cs"]))
        {
            if (string.Equals(file.Name, "HarnessHomesTests.cs", StringComparison.Ordinal))
            {
                continue;
            }

            var (bare, handed) = Made(await RepositoryLayout.ReadCodeAsync(file));

            if (bare > 0)
            {
                without.Add($"{file.Name} {bare}");
            }

            if (handed > 0)
            {
                with.Add($"{file.Name} {handed}");
            }
        }

        without.Sort(StringComparer.Ordinal);
        with.Sort(StringComparer.Ordinal);

        // A probe that stands in for RegisterAI, twice, a file that is not there, twice, and a
        // program of Windows' own that runs for as long as an arm needs a run under way.
        await Assert.That(string.Join(", ", without)).IsEqualTo("RegisterAiTests.cs 3, RegistrationBudgetTests.cs 1, RegistrationPassLockTests.AfterAHook.cs 1");

        // The set itself, asked of describe and tried; every other set is ScratchHomes', whose
        // tool is made target-typed.
        await Assert.That(string.Join(", ", with)).IsEqualTo("HarnessVariables.cs 2");

        var script = await RepositoryLayout.ReadCodeAsync(new FileInfo(Path.Combine(RepositoryLayout.Root.FullName, "build", "Get-RegisterAi.ps1")));
        var start = script.IndexOf("& $exe", StringComparison.Ordinal);

        await Assert.That(start).IsGreaterThan(0);
        await Assert.That(script.LastIndexOf("& $exe", StringComparison.Ordinal)).IsEqualTo(start);

        foreach (var variable in HarnessVariables.KnownToday.Concat(HarnessHomes.ProfileVariables))
        {
            await Assert.That(script.IndexOf($"$env:{variable} = Join-Path", StringComparison.Ordinal))
                .IsBetween(0, start)
                .Because($"build/Get-RegisterAi.ps1 names {variable} before it starts RegisterAI");
        }
    }

    /// <summary>How often a text makes a RegisterAI with the executable alone, and how often with a block beside it.</summary>
    /// <param name="code">The code.</param>
    /// <returns>The two counts.</returns>
    private static (int Without, int With) Made(string code)
    {
        const string Maker = "new RegisterAiTool(";

        var (without, with) = (0, 0);

        for (var at = code.IndexOf(Maker, StringComparison.Ordinal); at >= 0; at = code.IndexOf(Maker, at + 1, StringComparison.Ordinal))
        {
            var depth = 1;
            var second = false;

            for (var index = at + Maker.Length; index < code.Length && depth > 0; index++)
            {
                depth += code[index] switch { '(' => 1, ')' => -1, _ => 0 };
                second |= depth is 1 && code[index] is ',';
            }

            (without, with) = second ? (without, with + 1) : (without + 1, with);
        }

        return (without, with);
    }

    /// <summary>What the payload's RegisterAI says of itself.</summary>
    /// <param name="homes">The folders it is started with.</param>
    /// <returns>The document.</returns>
    private static async Task<string> DescribedAsync(ScratchHomes homes)
    {
        var run = await homes.Tool(RepositoryPayload.RegisterAi).RunAsync(["describe"], McpRegistrar.ToolBudget);

        await Assert.That(run.Failure).IsNull();

        return run.Output;
    }

    /// <summary>Puts a copy of <c>cmd.exe</c> where an install keeps RegisterAI.</summary>
    /// <param name="image">The installed image, beside which RegisterAI is.</param>
    /// <returns>The copy.</returns>
    private static async Task PutAnEchoWhereRegisterAiIsAsync(string image)
    {
        var beside = RegisterAiTool.Beside(image).Executable;

        _ = Directory.CreateDirectory(Path.GetDirectoryName(beside)!);
        await TestFiles.CopyAsync(Path.Combine(Environment.SystemDirectory, "cmd.exe"), beside, overwrite: true);
    }

    /// <summary>
    /// The variables the process at RegisterAI's place is handed, each in brackets, and
    /// nothing else of its environment. A variable it is not handed echoes as its own name.
    /// </summary>
    /// <param name="tool">The RegisterAI, whose file is the echo.</param>
    /// <param name="variables">The variables to echo.</param>
    /// <returns>What it echoed, trimmed.</returns>
    private static async Task<string> EchoedAsync(IRegisterAi tool, IEnumerable<string> variables)
    {
        var run = await tool.RunAsync(["/d", "/c", "echo", .. variables.Select(variable => $"[%{variable}%]")], TestDefaults.ProcessHang);

        await Assert.That(run.Failure).IsNull();
        await Assert.That(run.TimedOut).IsFalse();

        return run.Output.Trim();
    }
}
