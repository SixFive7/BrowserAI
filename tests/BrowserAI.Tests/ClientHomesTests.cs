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
    /// Every RegisterAI a test makes is handed the client homes, except the four that name a
    /// stand-in or a file that is not there; and the build script that asks a RegisterAI for its
    /// version names both homes before it starts it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why it matters more since RegisterAI 1.0.0, 2026-12-25.</b> Until then RegisterAI's own
    /// hand wrote no file of Claude Code's: <c>claude</c> did, in the folder
    /// <c>CLAUDE_CONFIG_DIR</c> names. From 1.0.0 on <c>register</c> and <c>unregister</c> write
    /// the approval rule into that folder's <c>settings.json</c> themselves, so a start of the
    /// real one without a scratch folder reaches the person's own settings.
    /// </para>
    /// <para>
    /// Red against the tree it was written in: the scan named <c>RegistrationTests.cs</c>, whose
    /// real-client arm made its RegisterAI with no homes and relied on this process's
    /// environment, and the script, which started <c>--version</c> with its caller's.
    /// <b>What it cannot see</b>: a RegisterAI made some other way. <c>RegisterAiTool.Beside</c>
    /// names no homes, and no test starts the real one through it. An installer's hooks start
    /// one, and every arm that runs an installer names both homes in that installer's environment.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryRegisterAiTheSuiteAndTheBuildStartIsHandedBothClientHomes()
    {
        // The controls: an argument with a comma inside it is one argument.
        await Assert.That(MadeWithoutHomes("new RegisterAiTool(Path.Combine(root, \"RegisterAI.exe\"))")).IsEqualTo(1);
        await Assert.That(MadeWithoutHomes("new RegisterAiTool(Path.Combine(root, \"RegisterAI.exe\"), homes)")).IsEqualTo(0);

        var found = new List<string>();

        foreach (var file in RepositoryLayout.SourceFilesUnder(["tests"], ["*.cs"]))
        {
            if (string.Equals(file.Name, "ClientHomesTests.cs", StringComparison.Ordinal))
            {
                continue;
            }

            if (MadeWithoutHomes(await RepositoryLayout.ReadCodeAsync(file)) is > 0 and var count)
            {
                found.Add($"{file.Name} {count}");
            }
        }

        found.Sort(StringComparer.Ordinal);

        // A probe that stands in for RegisterAI, twice, and a file that is not there, twice.
        await Assert.That(string.Join(", ", found)).IsEqualTo("RegisterAiTests.cs 3, RegistrationBudgetTests.cs 1");

        var script = await RepositoryLayout.ReadCodeAsync(new FileInfo(Path.Combine(RepositoryLayout.Root.FullName, "build", "Get-RegisterAi.ps1")));
        var start = script.IndexOf("& $exe", StringComparison.Ordinal);

        await Assert.That(start).IsGreaterThan(0);
        await Assert.That(script.LastIndexOf("& $exe", StringComparison.Ordinal)).IsEqualTo(start);

        foreach (var variable in new[] { ClientHomes.ClaudeConfigDirVariable, ClientHomes.CodexHomeVariable })
        {
            await Assert.That(script.IndexOf($"$env:{variable} = Join-Path", StringComparison.Ordinal))
                .IsBetween(0, start)
                .Because($"build/Get-RegisterAi.ps1 names {variable} before it starts RegisterAI");
        }
    }

    /// <summary>How often a text makes a RegisterAI with the executable alone.</summary>
    /// <param name="code">The code.</param>
    /// <returns>The count.</returns>
    private static int MadeWithoutHomes(string code)
    {
        const string Maker = "new RegisterAiTool(";

        var count = 0;

        for (var at = code.IndexOf(Maker, StringComparison.Ordinal); at >= 0; at = code.IndexOf(Maker, at + 1, StringComparison.Ordinal))
        {
            var depth = 1;
            var second = false;

            for (var index = at + Maker.Length; index < code.Length && depth > 0; index++)
            {
                depth += code[index] switch { '(' => 1, ')' => -1, _ => 0 };
                second |= depth is 1 && code[index] is ',';
            }

            count += second ? 0 : 1;
        }

        return count;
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
