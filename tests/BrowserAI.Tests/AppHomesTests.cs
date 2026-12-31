// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using BrowserAI.Hosting;
using BrowserAI.Page.Start;
using BrowserAI.Registration;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// The folders a start gets decide whose app settings its RegisterAI reads and changes. A test
/// pack starts RegisterAI only with a whole set of them, and the shipping pack ignores them.
/// </summary>
/// <remarks>
/// The folders travel as arguments in the task's action, because a process that the Task
/// Scheduler starts does not get its starter's environment. Most tests put a copy of
/// <c>cmd.exe</c> where RegisterAI would be and let it echo its variables, so no app is
/// touched. A file that is no program would not do: Windows shows a dialog for it and waits.
/// </remarks>
internal sealed class AppHomesTests
{
    private static readonly string TestPack = ReleaseLayout.TestPackId;

    /// <summary>The settings variable of an app nobody knows.</summary>
    private const string Invented = "SOME_NEW_APP_HOME";

    [Test]
    public async Task ATestPackHandedNoWholeSetOfFoldersStartsNoRegisterAiForAPageReadOrAtItsStart()
    {
        using var install = await ScratchDirectory.CreateAsync("homes-none");
        using var data = await ScratchDirectory.CreateAsync("homes-none-data");
        using var folders = await ScratchDirectory.CreateAsync("homes-none-homes");

        var image = await InstalledLayout.CreateAsync(install.Path);

        await PutAnEchoWhereRegisterAiIsAsync(image);

        // The control: what lies at RegisterAI's place can be started.
        var tried = await RegisterAiTool.Beside(image).RunAsync(["/d", "/c", "echo", "started"], TestDefaults.ProcessHang);

        await Assert.That(tried.Failure).IsNull();
        await Assert.That(tried.Output.Trim()).IsEqualTo("started");

        var whole = (await ScratchHomes.CreateWithoutAskingAsync(folders.Path)).Homes;

        foreach (var handed in new[]
        {
            AppHomes.None,
            AppHomes.Of([.. whole.Entries, $@"{Invented}=scratch\relative"]),
            AppHomes.Of([.. whole.Entries, $@"USER PROFILE={folders.Path}"]),
            AppHomes.Of([.. whole.Entries, whole.Entries[0]]),
            AppHomes.In([.. whole.Arguments, AppHomes.Argument]),
        })
        {
            await Assert.That(handed.Any).IsFalse().Because($"handed {handed}");

            var tool = AppHomes.ToolFor(image, TestPack, handed);

            await Assert.That(tool is RefusingRegisterAi).IsTrue().Because($"handed {handed}");

            // A read of the page.
            var state = await AppState.ReadAsync(tool, data.Path);

            await Assert.That(state.Clients).IsEmpty().Because($"handed {handed}");
            await Assert.That(state.Unanswered).Contains("RegisterAI is not started").Because($"handed {handed}");

            // What a start runs.
            var outcome = await SettingsRegistration.FollowAsync(RegistrationIntent.Start, image, tool, data.Path, TestPack, "9.9.9", NullLogger.Instance);

            await Assert.That(outcome.NotFollowed).Contains("RegisterAI is not started").Because($"handed {handed}");
            await Assert.That(outcome.Wrote).IsFalse();
            await Assert.That(File.Exists(RegistrationRecord.PathFor(data.Path))).IsFalse();
        }

        // A set without one of the profile's variables, which every app reads, is refused by name.
        foreach (var variable in AppHomes.ProfileVariables)
        {
            var without = AppHomes.Of(whole.Entries.Where(entry => !entry.StartsWith(variable + "=", StringComparison.Ordinal)));

            await Assert.That(without.Problem).IsNull();

            foreach (var pack in new[] { TestPack, null })
            {
                await Assert.That((AppHomes.ToolFor(image, pack, without) as RefusingRegisterAi)?.Why).Contains($"none for {variable} (");
            }
        }

        // A build that is not installed runs the RegisterAI beside it when it gets no folders, and
        // none when it gets a set that cannot be used.
        await Assert.That(AppHomes.ToolFor(image, packId: null, AppHomes.None) is RegisterAiTool).IsTrue();
        await Assert.That(AppHomes.ToolFor(image, packId: null, AppHomes.Of(["=x"])) is RefusingRegisterAi).IsTrue();
    }

    [Test]
    public async Task ATestPackHandedTheFoldersHandsExactlyThoseToRegisterAi()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var install = await ScratchDirectory.CreateAsync("homes-all");
        using var folders = await ScratchDirectory.CreateAsync("homes-all-homes");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var homes = await ScratchHomes.CreateAsync(folders.Path);
        var handed = AppHomes.Of([.. homes.Homes.Entries, $"{Invented}={folders.Path}"]);

        await Assert.That(handed.Problem).IsNull();
        await PutAnEchoWhereRegisterAiIsAsync(image);

        var tool = AppHomes.ToolFor(image, TestPack, handed);

        await Assert.That(tool is RefusingRegisterAi).IsFalse();
        await Assert.That(tool.Executable).IsEqualTo(RegisterAiTool.Beside(image).Executable);
        await Assert.That(await EchoedAsync(tool, handed.Folders.Keys)).IsEqualTo(string.Join(' ', handed.Folders.Values.Select(folder => $"[{folder}]")));

        // The real RegisterAI reads every app's settings in its folder. It is given programs that do
        // not exist, so it starts no app.
        var before = Directory.EnumerateFileSystemEntries(folders.Path, "*", SearchOption.AllDirectories).Count();
        var real = AppHomes.ToolFor(Path.Combine(RepositoryLayout.Root.FullName, RegistrationTarget.AppFileName), TestPack, homes.Homes);
        var variables = AppVariables.FromDescribe(await DescribedAsync(homes));

        await Assert.That(real.Executable).IsEqualTo(RepositoryPayload.RegisterAi);
        await AppVariables.HoldAsync(real, variables, homes.Environment);
        await Assert.That(Directory.EnumerateFileSystemEntries(folders.Path, "*", SearchOption.AllDirectories).Count()).IsEqualTo(before);
    }

    /// <summary>
    /// The folders are quoted in the task's action and read back from the arguments. A start that
    /// gets none takes them from what its install saved.
    /// </summary>
    [Test]
    public async Task TheFoldersTravelInTheTasksActionAndAStartReadsThemBack()
    {
        using var install = await ScratchDirectory.CreateAsync("homes-action");

        const string First = @"C:\Users\some one\scratch\first";
        const string Second = @"C:\Users\some one\scratch\second";
        const string Third = @"C:\Users\some one\scratch\third";

        var handed = AppHomes.Of([$"{AppVariables.ClaudeConfigDir}={First}", $"{AppVariables.CodexHome}={Second}", $"{Invented}={Third}"]);
        var action = SignInTask.ArgumentsFor(
            dataRoot: null,
            updateSource: null,
            AppHomes.Of([$@"{AppVariables.ClaudeConfigDir}={First}\", $"{AppVariables.CodexHome}={Second}", $"{Invented}={Third}"]));

        foreach (var entry in handed.Entries)
        {
            await Assert.That(action).Contains($"{AppHomes.Argument} \"{entry}\"");
        }

        var args = Relay.ClientRecognition.Split(@"""C:\Users\someone\BrowserAI\current\BrowserAI.exe"" " + action.Replace("$(Arg0)", "person", StringComparison.Ordinal))
            .Skip(1)
            .ToList();

        await Assert.That(AppHomes.In(args)).IsEqualTo(handed);
        await Assert.That(await AppHomes.ForStartAsync(AppHomes.In(args), install.Path, TestPack)).IsEqualTo(handed);

        // Without folders, a start reads what the install's hooks saved.
        var image = await InstalledLayout.CreateAsync(install.Path);

        await File.WriteAllTextAsync(
            Path.Combine(install.Path, SignInTask.SavedDefinitionFileName),
            SignInTask.DefinitionFor(image, "S-1-5-21-0-0-0-1001", install.Path, action));

        await Assert.That(await AppHomes.ForStartAsync(AppHomes.None, install.Path, TestPack)).IsEqualTo(handed);
        await Assert.That(await AppHomes.ForStartAsync(AppHomes.None, installRoot: null, TestPack)).IsEqualTo(AppHomes.None);

        // With a set that cannot be used, it does not take the saved one instead.
        await Assert.That((await AppHomes.ForStartAsync(AppHomes.Of([$@"{Invented}=scratch\relative"]), install.Path, TestPack)).Problem).IsNotNull();

        // The installer's one variable, and a hook that runs without it.
        var installers = await InstallerSettings.ReadAsync(install.Path, TestPack, name => name == AppHomes.InstallerVariable ? handed.InstallerValue : null);
        var saved = await InstallerSettings.ReadAsync(install.Path, TestPack, _ => null);

        await Assert.That(installers.HomesNamed).IsEqualTo(handed);
        await Assert.That(saved.HomesNamed).IsEqualTo(handed);
    }

    /// <summary>
    /// The sign-in task of an older test install and the environment for an older installer have other names for
    /// the folders. Both are read, and nothing writes them.
    /// </summary>
    [Test]
    public async Task TheOlderNamesForTheFoldersAreReadAndNotWritten()
    {
        using var install = await ScratchDirectory.CreateAsync("homes-older-names");

        const string Folder = @"C:\Users\some one\scratch\first";
        const string OtherFolder = @"C:\Users\some one\scratch\second";

        var handed = AppHomes.Of([$"{AppVariables.ClaudeConfigDir}={Folder}", $"{Invented}={OtherFolder}"]);
        var action = SignInTask.ArgumentsFor(dataRoot: null, updateSource: null, handed);
        var image = await InstalledLayout.CreateAsync(install.Path);
        var older = SignInTask.DefinitionFor(image, "S-1-5-21-0-0-0-1001", install.Path, action.Replace(AppHomes.Argument, AppHomes.OlderArgument, StringComparison.Ordinal));

        await Assert.That(action).DoesNotContain(AppHomes.OlderArgument);
        await Assert.That(older).Contains(AppHomes.OlderArgument);
        await Assert.That(older).DoesNotContain(AppHomes.Argument);

        await Assert.That(SignInTask.AppHomesIn(older)).IsEqualTo(handed);
        await Assert.That(AppHomes.In([.. handed.Entries.SelectMany(entry => new[] { AppHomes.OlderArgument, entry })])).IsEqualTo(handed);

        // An older variable alone is read, and the newer one goes before it.
        var alone = await InstallerSettings.ReadAsync(install.Path, TestPack, name => name == AppHomes.OlderInstallerVariable ? handed.InstallerValue : null);
        var both = await InstallerSettings.ReadAsync(install.Path, TestPack, name => name switch
        {
            AppHomes.InstallerVariable => handed.InstallerValue,
            AppHomes.OlderInstallerVariable => $"{Invented}={Folder}",
            _ => null,
        });

        await Assert.That(alone.HomesNamed).IsEqualTo(handed);
        await Assert.That(both.HomesNamed).IsEqualTo(handed);
    }

    [Test]
    public async Task TheShippingPackIgnoresTheFolders()
    {
        using var install = await ScratchDirectory.CreateAsync("homes-shipping");
        using var folders = await ScratchDirectory.CreateAsync("homes-shipping-homes");

        const string Shipping = StandardLocation.ShippingPackId;

        var image = await InstalledLayout.CreateAsync(install.Path);
        var handed = (await ScratchHomes.CreateWithoutAskingAsync(folders.Path)).Homes;

        await Assert.That(AppHomes.For(Shipping, handed)).IsEqualTo(AppHomes.None);
        await Assert.That(await AppHomes.ForStartAsync(handed, install.Path, Shipping)).IsEqualTo(AppHomes.None);

        // Saved in its task, and in the installer's environment.
        await File.WriteAllTextAsync(
            Path.Combine(install.Path, SignInTask.SavedDefinitionFileName),
            SignInTask.DefinitionFor(image, "S-1-5-21-0-0-0-1001", install.Path, SignInTask.ArgumentsFor(null, null, handed)));

        await Assert.That(await AppHomes.ForStartAsync(AppHomes.None, install.Path, Shipping)).IsEqualTo(AppHomes.None);

        string? installers(string name) => name == AppHomes.InstallerVariable ? handed.InstallerValue : null;

        var installed = await InstallerSettings.ReadAsync(install.Path, Shipping, installers);

        await Assert.That(installed.HomesNamed).IsEqualTo(AppHomes.None);
        await Assert.That(SignInTask.ArgumentsFor(installed.DataRoot, installed.UpdateSource, installed.Homes)).IsEqualTo(SignInTask.Arguments);

        // The control: the same read under the test pack names them.
        await Assert.That((await InstallerSettings.ReadAsync(install.Path, TestPack, installers)).HomesNamed).IsEqualTo(handed);

        // The test pack hands RegisterAI every folder, and the shipping pack none.
        await PutAnEchoWhereRegisterAiIsAsync(image);

        await Assert.That(await EchoedAsync(AppHomes.ToolFor(image, TestPack, handed), handed.Folders.Keys)).Contains(folders.Path);
        await Assert.That(await EchoedAsync(AppHomes.ToolFor(image, Shipping, handed), handed.Folders.Keys)).DoesNotContain(folders.Path);
    }

    /// <summary>
    /// The variables come from RegisterAI's own <c>describe</c>. <c>%USERPROFILE%</c> is no app's
    /// own variable, because RegisterAI does not read it, so setting it would move nothing.
    /// </summary>
    [Test]
    public async Task AnAppRegisterAiKnowsWithNoVariableOfItsOwnStopsTheSuiteByName()
    {
        static string described(string config) =>
            $$"""{"harnesses":[{"id":"known","config":"%KNOWN_HOME%\\settings.json when that variable is set, else elsewhere"},{"id":"newcomer"{{config}}}]}""";

        // The control: two apps, each with a variable of its own.
        var both = AppVariables.FromDescribe(described(""","config":"%NEWCOMER_HOME%\\config.yml" """));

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
            await Assert.That(() => AppVariables.FromDescribe(described(config)))
                .Throws<InvalidOperationException>()
                .WithMessageContaining("'newcomer'", StringComparison.Ordinal);
        }

        await Assert.That(() => AppVariables.FromDescribe("""{"harnesses":[]}""")).Throws<InvalidOperationException>();
        await Assert.That(() => AppVariables.FromDescribe("""{"schemaVersion":1}""")).Throws<InvalidOperationException>();
    }

    /// <summary>RegisterAI has to name every app's file below the folder that was set for that app.</summary>
    [Test]
    public async Task AVariableThatDoesNotMoveAnAppsSettingsIsFoundOut()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var folders = await ScratchDirectory.CreateAsync("homes-hold");

        var homes = await ScratchHomes.CreateAsync(folders.Path);
        var variables = AppVariables.FromDescribe(await DescribedAsync(homes));
        var tool = homes.Tool(RepositoryPayload.RegisterAi);

        // The control: the set as it is.
        await AppVariables.HoldAsync(tool, variables, homes.Environment);

        // One app whose folder is not where RegisterAI reads it.
        foreach (var id in variables.Keys)
        {
            var elsewhere = homes.Environment.ToDictionary(StringComparer.OrdinalIgnoreCase);

            elsewhere[variables[id]] = Path.Combine(folders.Path, "elsewhere");

            await Assert.That(async () => await AppVariables.HoldAsync(tool, variables, elsewhere))
                .Throws<InvalidOperationException>()
                .WithMessageContaining($"'{id}'", StringComparison.Ordinal);
        }

        // An app RegisterAI does not answer for.
        await Assert.That(async () => await AppVariables.HoldAsync(
                tool,
                variables.Append(new KeyValuePair<string, string>("newcomer", AppVariables.CodexHome)).ToDictionary(),
                homes.Environment))
            .Throws<InvalidOperationException>();
    }

    /// <summary>
    /// The test host names empty folders for these variables, so that a process that gets none
    /// reaches those. When this fails, RegisterAI knows a new app: add its variable to
    /// <see cref="AppVariables.KnownToday"/> and to <c>build/payload/Get-RegisterAi.ps1</c>.
    /// </summary>
    [Test]
    public async Task TheTestHostNamesAnEmptyFolderForEveryAppTheRegisterAiInThePayloadKnows()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        await Assert.That(string.Join(", ", await AppVariables.AllAsync()))
            .IsEqualTo(string.Join(", ", AppVariables.KnownToday.Order(StringComparer.Ordinal)));

        foreach (var variable in AppVariables.KnownToday)
        {
            await Assert.That(Environment.GetEnvironmentVariable(variable)).IsEqualTo(Path.Combine(HomeCanaries.Root, variable));
        }

        // Its programs are the ones no test starts without a whole set.
        using var folders = await ScratchDirectory.CreateAsync("homes-known");
        using var described = JsonDocument.Parse(await DescribedAsync(await ScratchHomes.CreateAsync(folders.Path)));

        await Assert.That(string.Join(", ", described.RootElement.GetProperty("harnesses").EnumerateArray().Select(harness => harness.GetProperty("executable").GetString()).Order(StringComparer.Ordinal)))
            .IsEqualTo(string.Join(", ", AppVariables.ProgramsKnownToday.Order(StringComparer.Ordinal)));
    }

    /// <summary>
    /// An app also writes outside its settings folder, and it finds those places through the
    /// profile's variables. So a set moves the whole profile, and an app does not start without
    /// all of it.
    /// </summary>
    [Test]
    public async Task NoAppIsStartedWithAFolderOfThePersonsLeftWhereItIs()
    {
        using var scratch = await ScratchDirectory.CreateAsync("homes-nine");

        var homes = await ScratchHomes.CreateWithoutAskingAsync(scratch.Path);
        var every = AppVariables.KnownToday.Concat(AppHomes.ProfileVariables).ToList();

        await Assert.That(every.Count).IsEqualTo(9);

        foreach (var variable in every)
        {
            await Assert.That(homes.Environment[variable]).StartsWith(scratch.Path + Path.DirectorySeparatorChar);
            await Assert.That(Directory.Exists(homes.Environment[variable])).IsTrue();
        }

        // A copy of cmd.exe under an app's name, so that no app starts when the refusal is missing.
        var app = Path.Combine(scratch.Path, AppVariables.ProgramsKnownToday[1]);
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

        // The controls: with the whole set it runs, and a program that is no app needs none.
        using var whole = await ClientRun.StartAsync(app, scratch.Path, homes.Environment, nothing);
        using var other = await ClientRun.StartAsync(starter, scratch.Path, new Dictionary<string, string>(), nothing);

        await Assert.That(await whole.WaitForExitAsync(TestDefaults.ProcessHang)).IsTrue();
        await Assert.That(await other.WaitForExitAsync(TestDefaults.ProcessHang)).IsTrue();
    }

    /// <summary>
    /// A file in one of the empty folders fails the run. The refusal itself is raised in the
    /// session hook, which no filter can leave out.
    /// </summary>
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
    /// Only <see cref="AppHomes.ToolFor"/> makes a RegisterAI in the product, so nothing gets
    /// round the check of its folders.
    /// </summary>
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

        await Assert.That(string.Join(", ", found)).IsEqualTo(Path.Combine("src", "BrowserAI.Core", "Registration", "AppHomes.cs"));
    }

    /// <summary>
    /// A real RegisterAI without scratch folders writes the user's own app settings. The files
    /// that make one without them name a stand-in or a file that does not exist. The build script
    /// has to set every variable before it starts one.
    /// </summary>
    /// <remarks>
    /// It does not see a RegisterAI that is made in another way. An installer's hooks start one,
    /// and every test that runs an installer names the folders in its environment.
    /// </remarks>
    [Test]
    public async Task EveryRegisterAiTheSuiteAndTheBuildStartIsHandedEveryFolder()
    {
        // The controls: a comma inside an argument does not make it two.
        await Assert.That(Made("new RegisterAiTool(Path.Combine(root, \"RegisterAI.exe\"))")).IsEqualTo((1, 0));
        await Assert.That(Made("new RegisterAiTool(Path.Combine(root, \"RegisterAI.exe\"), homes)")).IsEqualTo((0, 1));

        var without = new List<string>();
        var with = new List<string>();

        foreach (var file in RepositoryLayout.SourceFilesUnder(["tests"], ["*.cs"]))
        {
            if (string.Equals(file.Name, "AppHomesTests.cs", StringComparison.Ordinal))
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

        // Stand-ins, files that do not exist, and a program of Windows that runs for a while.
        await Assert.That(string.Join(", ", without)).IsEqualTo("RegisterAiTests.cs 3, RegistrationBudgetTests.cs 1, RegistrationPassLockTests.AfterAHook.cs 4");

        // The set itself. ScratchHomes makes every other one, with a target-typed new.
        await Assert.That(string.Join(", ", with)).IsEqualTo("AppVariables.cs 2");

        var script = await RepositoryLayout.ReadCodeAsync(new FileInfo(RepositoryLayout.Script("Get-RegisterAi.ps1")));
        var start = script.IndexOf("& $exe", StringComparison.Ordinal);

        await Assert.That(start).IsGreaterThan(0);
        await Assert.That(script.LastIndexOf("& $exe", StringComparison.Ordinal)).IsEqualTo(start);

        foreach (var variable in AppVariables.KnownToday.Concat(AppHomes.ProfileVariables))
        {
            await Assert.That(script.IndexOf($"$env:{variable} = Join-Path", StringComparison.Ordinal))
                .IsBetween(0, start)
                .Because($"Get-RegisterAi.ps1 names {variable} before it starts RegisterAI");
        }
    }

    /// <summary>How often a text makes a RegisterAI with one argument, and how often with more.</summary>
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

    /// <summary>What the payload's RegisterAI says about itself.</summary>
    private static async Task<string> DescribedAsync(ScratchHomes homes)
    {
        var run = await homes.Tool(RepositoryPayload.RegisterAi).RunAsync(["describe"], TestDefaults.RegisterAiWait);

        await Assert.That(AppVariables.WhyNoAnswer(run)).IsNull();

        return run.Output;
    }

    /// <summary>Puts a copy of <c>cmd.exe</c> where an install has RegisterAI.</summary>
    private static async Task PutAnEchoWhereRegisterAiIsAsync(string image)
    {
        var beside = RegisterAiTool.Beside(image).Executable;

        _ = Directory.CreateDirectory(Path.GetDirectoryName(beside)!);
        await TestFiles.CopyAsync(Path.Combine(Environment.SystemDirectory, "cmd.exe"), beside, overwrite: true);
    }

    /// <summary>
    /// What the process at RegisterAI's place got for these variables, each in brackets. One it
    /// did not get comes back as its own name.
    /// </summary>
    private static async Task<string> EchoedAsync(IRegisterAi tool, IEnumerable<string> variables)
    {
        var run = await tool.RunAsync(["/d", "/c", "echo", .. variables.Select(variable => $"[%{variable}%]")], TestDefaults.ProcessHang);

        await Assert.That(run.Failure).IsNull();
        await Assert.That(run.TimedOut).IsFalse();

        return run.Output.Trim();
    }
}
