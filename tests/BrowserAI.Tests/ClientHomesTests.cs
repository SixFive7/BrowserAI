// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.App;
using BrowserAI.Hosting;
using BrowserAI.Registration;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// The client homes a start is handed decide which clients its RegisterAI reads and changes: a
/// test pack handed both hands exactly those to RegisterAI, a test pack handed fewer starts no
/// RegisterAI at all, and the shipping pack ignores both.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the homes are arguments, since 2026-12-21.</b> The install hook reads
/// <c>CLAUDE_CONFIG_DIR</c> and <c>CODEX_HOME</c> once, in <see cref="InstallerSettings"/>, and
/// writes them into the task's action as <c>--claude-config-dir</c> and <c>--codex-home</c>,
/// because a process the Task Scheduler starts never sees its starter's environment. Only the
/// test pack and builds that are not installed honour them. The build's choice, for his review.
/// </para>
/// <para>
/// <b>What is observed is what the process RegisterAI would be is handed.</b> Where an install
/// keeps RegisterAI, each arm puts a copy of <c>cmd.exe</c>, which an arm runs to echo the two
/// variables and nothing else of the environment, so no client is read or changed by any arm,
/// and the suite's own environment is never printed. A file no process can be started from is
/// not used: Windows answers the start of one with a dialog on the screen and waits for a
/// person to close it, seen on 2026-12-21 in a run of this class. One
/// arm runs the payload's real RegisterAI, naming client executables that do not exist, so that
/// RegisterAI says which files it would read and starts no client. Each arm was watched red
/// against the tree with the behaviour it holds taken out; its remarks say how.
/// </para>
/// </remarks>
internal sealed class ClientHomesTests
{
    /// <summary>A pack that is not the shipping one, as the suite's test pack is.</summary>
    private const string TestPack = "BrowserAI.app.test";

    /// <summary>
    /// A test pack handed no client homes, or one of the two, starts no RegisterAI: not for a
    /// read of the page, and not for the pass every start runs. What it says instead names why.
    /// </summary>
    /// <remarks>
    /// Red against a <see cref="ClientHomes.ToolFor"/> that handed a test pack with fewer than
    /// both homes the RegisterAI beside its image: what it made for no homes was a RegisterAI
    /// that starts.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ATestPackHandedNoHomesOrOneStartsNoRegisterAiForAPageReadOrAtItsStart()
    {
        using var install = await ScratchDirectory.CreateAsync("homes-none");
        using var data = await ScratchDirectory.CreateAsync("homes-none-data");
        using var homes = await ScratchDirectory.CreateAsync("homes-none-homes");

        var image = await InstalledLayout.CreateAsync(install.Path);

        await PutAnEchoWhereRegisterAiIsAsync(image);

        // The control: the RegisterAI an install keeps is started where it is, which the copy
        // there shows by what it echoes.
        var tried = await RegisterAiTool.Beside(image).RunAsync(["/d", "/c", "echo", "started"], TestDefaults.ProcessHang);

        await Assert.That(tried.Failure).IsNull();
        await Assert.That(tried.Output.Trim()).IsEqualTo("started");

        var claude = Directory.CreateDirectory(Path.Combine(homes.Path, "claude")).FullName;
        var codex = Directory.CreateDirectory(Path.Combine(homes.Path, "codex")).FullName;

        foreach (var handed in new[] { ClientHomes.None, new ClientHomes(claude, null), new ClientHomes(null, codex) })
        {
            var tool = ClientHomes.ToolFor(image, TestPack, handed);

            await Assert.That(tool is RefusingRegisterAi).IsTrue().Because($"handed {handed}");

            // A read of the page.
            var state = await AppState.ReadAsync(tool, install.Path, data.Path);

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
    }

    /// <summary>
    /// A test pack handed both homes hands RegisterAI exactly those, each under its own
    /// variable, and RegisterAI reads each client's entry in its home.
    /// </summary>
    /// <remarks>
    /// Red against a <see cref="ClientHomes.ToolFor"/> that handed a test pack the RegisterAI
    /// beside its image with no homes: the echo found neither variable set.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ATestPackHandedBothHomesHandsExactlyThoseToRegisterAi()
    {
        using var install = await ScratchDirectory.CreateAsync("homes-both");
        using var homes = await ScratchDirectory.CreateAsync("homes-both-homes");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var claude = Directory.CreateDirectory(Path.Combine(homes.Path, "claude")).FullName;
        var codex = Directory.CreateDirectory(Path.Combine(homes.Path, "codex")).FullName;
        var handed = new ClientHomes(claude, codex);

        await PutAnEchoWhereRegisterAiIsAsync(image);

        var tool = ClientHomes.ToolFor(image, TestPack, handed);

        await Assert.That(tool is RefusingRegisterAi).IsFalse();
        await Assert.That(tool.Executable).IsEqualTo(RegisterAiTool.Beside(image).Executable);
        await Assert.That(await EchoedHomesAsync(tool)).IsEqualTo($"[{claude}] [{codex}]");

        // RegisterAI itself, the payload's, reads each client's entry in its home. Naming client
        // executables that are not there keeps it from starting either client.
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var real = ClientHomes.ToolFor(Path.Combine(RepositoryLayout.Root.FullName, RegistrationTarget.AppFileName), TestPack, handed);

        await Assert.That(real.Executable).IsEqualTo(RepositoryPayload.RegisterAi);

        var missing = Path.Combine(homes.Path, "no-client-here");
        var run = await real.RunAsync(
            [
                "status", "--name", McpRegistrar.ServerName, "--client", "all",
                "--client-exe", $"claude-code={Path.Combine(missing, "claude.exe")}",
                "--client-exe", $"codex={Path.Combine(missing, "codex.exe")}",
                "--timeout", "10",
            ],
            McpRegistrar.ToolBudget);

        await Assert.That(ToolDocuments.TryRead(run, out var document, out var problem)).IsTrue().Because(problem);
        await Assert.That(document!.For(RegistrationClient.ClaudeCode.ToolId)!.Config).IsEqualTo(Path.Combine(claude, ".claude.json"));
        await Assert.That(document.For(RegistrationClient.Codex.ToolId)!.Config).IsEqualTo(Path.Combine(codex, "config.toml"));
        await Assert.That(Directory.EnumerateFileSystemEntries(claude).Any()).IsFalse();
        await Assert.That(Directory.EnumerateFileSystemEntries(codex).Any()).IsFalse();
    }

    /// <summary>
    /// The homes reach the task's action quoted and trimmed, a start reads them back from its
    /// arguments, and a start handed none reads them from what its install's hooks saved.
    /// </summary>
    /// <remarks>
    /// Red against a <see cref="ClientHomes.ForStartAsync"/> that took only what it was handed:
    /// the start handed none read no homes back from its install's task.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheHomesTravelInTheTasksActionAndAStartReadsThemBack()
    {
        using var install = await ScratchDirectory.CreateAsync("homes-action");

        const string Claude = @"C:\Users\some one\scratch\claude";
        const string Codex = @"C:\Users\some one\scratch\codex";

        var action = SignInTask.ArgumentsFor(dataRoot: null, updateSource: null, new ClientHomes(Claude + @"\", Codex));

        await Assert.That(action).Contains($"{ClientHomes.ClaudeConfigDirArgument} \"{Claude}\"");
        await Assert.That(action).Contains($"{ClientHomes.CodexHomeArgument} \"{Codex}\"");

        var args = Relay.ClientRecognition.Split(@"""C:\Users\someone\BrowserAI\current\BrowserAI.exe"" " + action.Replace("$(Arg0)", "person", StringComparison.Ordinal))
            .Skip(1)
            .ToList();

        await Assert.That(ClientHomes.In(args)).IsEqualTo(new ClientHomes(Claude, Codex));
        await Assert.That(await ClientHomes.ForStartAsync(ClientHomes.In(args), install.Path, TestPack)).IsEqualTo(new ClientHomes(Claude, Codex));

        // Handed none, the start reads what the install's hooks saved.
        var image = await InstalledLayout.CreateAsync(install.Path);

        await File.WriteAllTextAsync(
            Path.Combine(install.Path, SignInTask.SavedDefinitionFileName),
            SignInTask.DefinitionFor(image, "S-1-5-21-0-0-0-1001", install.Path, action));

        await Assert.That(await ClientHomes.ForStartAsync(ClientHomes.None, install.Path, TestPack)).IsEqualTo(new ClientHomes(Claude, Codex));
        await Assert.That(await ClientHomes.ForStartAsync(ClientHomes.None, installRoot: null, TestPack)).IsEqualTo(ClientHomes.None);

        // A relative folder is no home.
        await Assert.That(ClientHomes.In([ClientHomes.ClaudeConfigDirArgument, @"scratch\claude", ClientHomes.CodexHomeArgument, Codex]))
            .IsEqualTo(new ClientHomes(null, Codex));
    }

    /// <summary>
    /// The shipping pack ignores both homes, whether its start was handed them, its install's
    /// task names them or the installer's environment does, and its RegisterAI is handed
    /// neither.
    /// </summary>
    /// <remarks>
    /// Red against a <see cref="ClientHomes"/> that judged no pack: the shipping pack kept the
    /// homes it was handed.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheShippingPackIgnoresBothHomes()
    {
        using var install = await ScratchDirectory.CreateAsync("homes-shipping");
        using var homes = await ScratchDirectory.CreateAsync("homes-shipping-homes");

        const string Shipping = StandardLocation.ShippingPackId;

        var image = await InstalledLayout.CreateAsync(install.Path);
        var claude = Directory.CreateDirectory(Path.Combine(homes.Path, "claude")).FullName;
        var codex = Directory.CreateDirectory(Path.Combine(homes.Path, "codex")).FullName;
        var handed = new ClientHomes(claude, codex);

        await Assert.That(ClientHomes.For(Shipping, claude, codex)).IsEqualTo(ClientHomes.None);
        await Assert.That(await ClientHomes.ForStartAsync(handed, install.Path, Shipping)).IsEqualTo(ClientHomes.None);

        // Its task saved with both, and the installer's environment naming both.
        await File.WriteAllTextAsync(
            Path.Combine(install.Path, SignInTask.SavedDefinitionFileName),
            SignInTask.DefinitionFor(image, "S-1-5-21-0-0-0-1001", install.Path, SignInTask.ArgumentsFor(null, null, handed)));

        await Assert.That(await ClientHomes.ForStartAsync(ClientHomes.None, install.Path, Shipping)).IsEqualTo(ClientHomes.None);

        var installed = await InstallerSettings.ReadAsync(install.Path, Shipping, name => name switch
        {
            ClientHomes.ClaudeConfigDirVariable => claude,
            ClientHomes.CodexHomeVariable => codex,
            _ => null,
        });

        await Assert.That(installed.HomesNamed).IsEqualTo(ClientHomes.None);
        await Assert.That(SignInTask.ArgumentsFor(installed.DataRoot, installed.UpdateSource, installed.Homes)).IsEqualTo(SignInTask.Arguments);

        // The control: the same reads under the test pack name both.
        var tested = await InstallerSettings.ReadAsync(install.Path, TestPack, name => name switch
        {
            ClientHomes.ClaudeConfigDirVariable => claude,
            ClientHomes.CodexHomeVariable => codex,
            _ => null,
        });

        await Assert.That(tested.HomesNamed).IsEqualTo(handed);

        // What RegisterAI is handed: the test pack both, the shipping pack neither.
        await PutAnEchoWhereRegisterAiIsAsync(image);

        await Assert.That(await EchoedHomesAsync(ClientHomes.ToolFor(image, TestPack, handed))).IsEqualTo($"[{claude}] [{codex}]");

        var shipped = await EchoedHomesAsync(ClientHomes.ToolFor(image, Shipping, handed));

        await Assert.That(shipped).DoesNotContain(claude);
        await Assert.That(shipped).DoesNotContain(codex);
    }

    /// <summary>
    /// Every RegisterAI the product starts is made by <see cref="ClientHomes.ToolFor"/>, so no
    /// path of the background, the page, the report or a hook reaches RegisterAI without the
    /// judgement above.
    /// </summary>
    /// <remarks>
    /// The positive control is the one place that makes it, which the scan has to find. Red
    /// against a tree with a call of <c>RegisterAiTool.Beside</c> added to the page read's file:
    /// the scan named <c>AppState.cs</c> beside <c>ClientHomes.cs</c>.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryRegisterAiTheProductStartsIsMadeByTheOneJudgementOfItsHomes()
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

        await Assert.That(string.Join(", ", found)).IsEqualTo(Path.Combine("src", "BrowserAI.Core", "Registration", "ClientHomes.cs"));
    }

    /// <summary>
    /// The walk for a project passes over the profile and every folder whose <c>.claude</c> or
    /// <c>.codex</c> is a home in use, for both clients, and goes on upward; a project below them
    /// is still found.
    /// </summary>
    /// <remarks>
    /// The profile is a scratch folder standing in for it, holding both clients' project files,
    /// as a person's profile holds Codex's <c>.codex\config.toml</c>. What lies above the scratch
    /// tree is whatever the machine has there, so each walk is held to the walk from above it.
    /// Red against a walk that passed over nothing: from under the stand-in, and from under each
    /// home's folder, both clients answered that folder.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheWalkForAProjectPassesOverEveryFolderThatHoldsAClientsOwnSettings()
    {
        using var scratch = await ScratchDirectory.CreateAsync("homes-walk");

        var profile = Directory.CreateDirectory(Path.Combine(scratch.Path, "profile")).FullName;
        var start = Directory.CreateDirectory(Path.Combine(profile, "work", "repo", "deep")).FullName;
        var above = Path.GetDirectoryName(scratch.Path)!;
        var defaults = HomesInUse.Of(new Dictionary<string, string>(), _ => null, profile);

        await PlantBothProjectFilesAsync(profile);

        foreach (var who in RegistrationClient.All)
        {
            await Assert.That(RegistrationReader.NearestProject(who, start, defaults))
                .IsEqualTo(RegistrationReader.NearestProject(who, above, defaults))
                .Because($"{who.DisplayName}'s walk from under the profile went no further than the walk from above it would");
        }

        // Homes named elsewhere, one handed and one inherited: the folder each is the .claude or
        // the .codex of is passed over by both walks.
        var claudeParent = Directory.CreateDirectory(Path.Combine(scratch.Path, "claude-parent")).FullName;
        var codexParent = Directory.CreateDirectory(Path.Combine(scratch.Path, "codex-parent")).FullName;
        var named = HomesInUse.Of(
            new Dictionary<string, string> { [ClientHomes.ClaudeConfigDirVariable] = Path.Combine(claudeParent, ".claude") },
            variable => variable == ClientHomes.CodexHomeVariable ? Path.Combine(codexParent, ".codex") : null,
            profile);

        foreach (var parent in new[] { claudeParent, codexParent })
        {
            await PlantBothProjectFilesAsync(parent);

            var under = Directory.CreateDirectory(Path.Combine(parent, "deep")).FullName;

            foreach (var who in RegistrationClient.All)
            {
                await Assert.That(RegistrationReader.NearestProject(who, under, named))
                    .IsEqualTo(RegistrationReader.NearestProject(who, above, named))
                    .Because($"{who.DisplayName}'s walk from under '{parent}', whose client folder is a home in use, went no further than the walk from above it would");
            }
        }

        // The control: a project below the profile is found by both walks, the nearest first.
        var repository = Path.Combine(profile, "work", "repo");

        await PlantBothProjectFilesAsync(repository);

        foreach (var who in RegistrationClient.All)
        {
            await Assert.That(RegistrationReader.NearestProject(who, start, defaults)).IsEqualTo(repository);
        }
    }

    /// <summary>
    /// A home in use is the one RegisterAI's run is handed, else the one this process has, which
    /// the run inherits, else the client's own folder under the profile; and a RegisterAI the
    /// product makes hands its runs the homes its start was handed.
    /// </summary>
    /// <remarks>
    /// Red against a reading of a RegisterAI that left out the variables it hands its runs: the
    /// homes read were this process's, and not the ones the test pack was handed.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AHomeInUseIsTheOneARunIsHandedElseTheOneItInheritsElseTheClientsOwnFolder()
    {
        const string Profile = @"C:\stand-in\profile";

        var handed = new Dictionary<string, string>
        {
            [ClientHomes.ClaudeConfigDirVariable] = @"C:\handed\claude",
            [ClientHomes.CodexHomeVariable] = @"C:\handed\codex",
        };

        await Assert.That(HomesInUse.Of(handed, variable => @"C:\inherited\" + variable, Profile))
            .IsEqualTo(new HomesInUse(Profile, @"C:\handed\claude", @"C:\handed\codex"));
        await Assert.That(HomesInUse.Of(new Dictionary<string, string>(), variable => @"C:\inherited\" + variable, Profile))
            .IsEqualTo(new HomesInUse(Profile, @"C:\inherited\" + ClientHomes.ClaudeConfigDirVariable, @"C:\inherited\" + ClientHomes.CodexHomeVariable));
        await Assert.That(HomesInUse.Of(new Dictionary<string, string> { [ClientHomes.CodexHomeVariable] = string.Empty }, _ => string.Empty, Profile))
            .IsEqualTo(new HomesInUse(Profile, Path.Combine(Profile, ".claude"), Path.Combine(Profile, ".codex")));

        // A RegisterAI the product makes: a test pack's carries the homes it was handed, and the
        // profile is the one Windows names.
        using var install = await ScratchDirectory.CreateAsync("homes-in-use");

        var image = await InstalledLayout.CreateAsync(install.Path);
        var claude = Path.Combine(install.Path, "claude");
        var codex = Path.Combine(install.Path, "codex");
        var inUse = HomesInUse.Of(ClientHomes.ToolFor(image, TestPack, new ClientHomes(claude, codex)));

        await Assert.That(inUse).IsEqualTo(new HomesInUse(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), claude, codex));
    }

    /// <summary>
    /// A read of the page from under a folder whose client folders are the homes in use asks
    /// RegisterAI about no project there.
    /// </summary>
    /// <remarks>
    /// RegisterAI is a fake that says it hands its runs the two homes. The control is the same
    /// read with a fake that names no home there, which asks about that folder as a project's.
    /// Red against a walk that passed over nothing: the read asked RegisterAI for the status of
    /// both clients' project in that folder.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task APageReadFromUnderTheHomesInUseAsksRegisterAiAboutNoProjectThere()
    {
        using var scratch = await ScratchDirectory.CreateAsync("homes-read");

        var parent = Directory.CreateDirectory(Path.Combine(scratch.Path, "home-parent")).FullName;
        var start = Directory.CreateDirectory(Path.Combine(parent, "work", "deep")).FullName;

        await PlantBothProjectFilesAsync(parent);

        var tool = new FakeRegisterAi
        {
            Variables = new Dictionary<string, string>
            {
                [ClientHomes.ClaudeConfigDirVariable] = Path.Combine(parent, ".claude"),
                [ClientHomes.CodexHomeVariable] = Path.Combine(parent, ".codex"),
            },
        };

        var readings = await RegistrationReader.ReadAsync(tool, RegistrationClient.All, installRoot: null, server: null, start);
        var asked = tool.Calls.Where(call => call.Contains(parent, StringComparer.OrdinalIgnoreCase)).Select(call => string.Join(' ', call));

        await Assert.That(string.Join(Environment.NewLine, asked)).IsEmpty();

        foreach (var reading in readings)
        {
            await Assert.That(reading.ProjectDirectory ?? string.Empty).IsNotEqualTo(parent);
        }

        var control = new FakeRegisterAi();

        _ = await RegistrationReader.ReadAsync(control, RegistrationClient.All, installRoot: null, server: null, start);

        await Assert.That(control.Calls.Count(call => call.Contains(parent, StringComparer.OrdinalIgnoreCase))).IsEqualTo(RegistrationClient.All.Count);
    }

    /// <summary>Writes both clients' project files in a folder.</summary>
    /// <param name="folder">The folder.</param>
    /// <returns>The task.</returns>
    private static async Task PlantBothProjectFilesAsync(string folder)
    {
        foreach (var who in RegistrationClient.All)
        {
            var file = who.ProjectFileIn(folder);

            _ = Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, string.Empty);
        }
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
    /// The two variables the process at RegisterAI's place is handed, each in brackets, and
    /// nothing else of its environment. A variable it is not handed echoes as its own name.
    /// </summary>
    /// <param name="tool">The RegisterAI, whose file is the echo.</param>
    /// <returns>What it echoed, trimmed.</returns>
    private static async Task<string> EchoedHomesAsync(IRegisterAi tool)
    {
        var run = await tool.RunAsync(
            ["/d", "/c", "echo", $"[%{ClientHomes.ClaudeConfigDirVariable}%]", $"[%{ClientHomes.CodexHomeVariable}%]"],
            TestDefaults.ProcessHang);

        await Assert.That(run.Failure).IsNull();
        await Assert.That(run.TimedOut).IsFalse();

        return run.Output.Trim();
    }
}
