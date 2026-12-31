// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32.SafeHandles;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Tests;

/// <summary>
/// No program of a session follows a link that was made without administrator rights, and BrowserAI's own folders may
/// lie behind one all the same.
/// </summary>
/// <remarks>
/// The links here are made as an agent makes them, without administrator rights. In a run with those rights Windows
/// follows them, and the first two tests are red.
/// </remarks>
internal sealed partial class LinkGuardTests
{
    /// <summary>What <c>ProcessRedirectionTrustPolicy</c> is to Windows.</summary>
    private const int RedirectionTrustPolicy = 16;

    /// <summary>Has the browser server and a program that it starts write a file through a link, and one in a plain folder.</summary>
    private const string WritesThroughTheLink =
        """
        const fs = require('node:fs');
        const { spawnSync } = require('node:child_process');
        const who = process.argv[2] === 'child' ? 'child' : 'server';
        for (const folder of ['plain', 'link']) {
          let said = 'written';
          try { fs.writeFileSync(`${folder}/${who}.txt`, ''); } catch (failure) { said = 'refused'; }
          console.log(`${who}, ${folder}: ${said}`);
        }
        if (who === 'server') process.stdout.write(spawnSync(process.execPath, [__filename, 'child'], { windowsHide: true }).stdout);
        """;

    [Test]
    public async Task NoProgramOfASessionWritesThroughALinkThatAnAgentMade()
    {
        using var scratch = await ScratchDirectory.CreateAsync("link-guard");

        var (options, away) = await LaunchAsync(scratch, WritesThroughTheLink);
        var run = await ChildRunner.RunAsync(options.Command, options.Arguments, options.WorkingDirectory, TestDefaults.ProcessHang);

        await Assert.That(Lines(run.StandardOutput)).IsEquivalentTo(
            ["server, plain: written", "server, link: refused", "child, plain: written", "child, link: refused"]);
        await Assert.That(Directory.EnumerateFileSystemEntries(away)).IsEmpty();

        // Node says that it is experimental at every start, and a session's log would show it.
        await Assert.That(run.StandardError).IsEmpty();

        // The control: the same link is followed without the module.
        var plain = await ChildRunner.RunAsync(options.Command, options.Arguments.SkipWhile(static argument => !argument.EndsWith("cli.js", StringComparison.Ordinal)), options.WorkingDirectory, TestDefaults.ProcessHang);

        await Assert.That(plain.StandardOutput).DoesNotContain("refused");
        await Assert.That(new DirectoryInfo(away).EnumerateFiles().Select(static file => file.Name)).IsEquivalentTo(["server.txt", "child.txt"]);
    }

    /// <summary>A real browser works under the guard, all its processes have it, and BrowserAI's own folders may be links.</summary>
    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task EveryProgramOfASessionHasTheGuardAndBrowserAisOwnFoldersMayBeLinks(string browser)
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        if (browser is ProvisionedBrowsers.Firefox)
        {
            await SuiteEnvironment.RequireProvisionedFirefoxAsync();
        }
        else
        {
            await SuiteEnvironment.RequireProvisionedChromiumAsync();
        }

        using var scratch = await ScratchDirectory.CreateAsync("link-guard-browser");

        var session = SessionPath.For(Path.Combine(scratch.Path, "session"));
        var output = Path.Combine(session.FullPath, SessionLayout.OutputFolderName);

        await SessionLayout.CreateAsync(session);

        // As on the PC of a person who moved BrowserAI's folders to another drive.
        var instances = await linkedAsync("instances", Directory.CreateDirectory(Path.Combine(scratch.Path, "moved")).FullName);

        var options = await ChildLaunch.CreateAsync(
            new PayloadLayout(await linkedAsync("payload", RepositoryPayload.Layout.Root)),
            await linkedAsync("browsers", BrowserAiPaths.BrowsersDirectory),
            output,
            Path.Combine(instances, "config.json"),
            BrowserConfiguration.ForSession(session, headed: false, browser, transcript: false, RunOptions.Default));

        await using var child = await ChildConnection.ConnectAsync(
            new DirectStdioClientTransport(options, NullLoggerFactory.Instance),
            NullLoggerFactory.Instance,
            "links/",
            static (_, _) => ValueTask.CompletedTask);

        await Assert.That(await failureOfAsync("browser_navigate", new JsonObject { ["url"] = "data:text/html,<p>a page</p>" })).IsNull();
        await Assert.That(await failureOfAsync("browser_take_screenshot", new JsonObject { ["filename"] = "folder/page.png", ["scale"] = "css" })).IsNull();
        await Assert.That(new FileInfo(Path.Combine(output, "folder", "page.png")).Length).IsGreaterThan(0);

        // One that has ended by now cannot be read and is left out. Windows starts the console host with node, before the
        // module is loaded, and it writes no file of the session.
        var programs = child.JobProcessIds()
            .Select(static id => (Name: Path.GetFileName(ProcessCommandLine.ImagePathOf(id)), Guarded: HasTheGuard(id)))
            .Where(static program => program is { Guarded: not null, Name: not "conhost.exe" })
            .ToList();

        await Assert.That(programs.Where(static program => program.Guarded is false).Select(static program => program.Name)).IsEmpty();
        await Assert.That(programs.Select(static program => program.Name)).Contains("node.exe");
        await Assert.That(programs.Select(static program => program.Name)).Contains(browser is ProvisionedBrowsers.Firefox ? "firefox.exe" : "chrome.exe");

        // The control: this process has none.
        await Assert.That(HasTheGuard(Environment.ProcessId)).IsFalse();

        async Task<string> linkedAsync(string name, string target)
        {
            var link = Path.Combine(scratch.Path, name);

            await PathAliases.JunctionAsync(link, target);
            return link;
        }

        // Playwright's limit on a screenshot can run out on a busy PC, and that says nothing about the links.
        async Task<string?> failureOfAsync(string tool, JsonObject arguments)
        {
            string? failure = null;

            _ = await AskedAgain.WhileUpstreamsTimeRunsOutAsync(tool, async () =>
            {
                var answer = await child.AskAsync(RequestMethods.ToolsCall, new JsonObject { ["name"] = tool, ["arguments"] = arguments.DeepClone() }, CancellationToken.None);

                failure = TabRestore.SaidBy(answer).Failure;
                return new JsonObject { ["result"] = answer.Response?.Result?.DeepClone() };
            });

            return failure;
        }
    }

    [Test]
    public async Task ASessionOpensWithoutTheGuardOnAWindowsThatDoesNotKnowIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("link-guard-unknown");

        var (options, _) = await LaunchAsync(scratch, "console.log('the server runs');");
        var refusing = Path.Combine(scratch.Path, "refusing.cjs");

        await File.WriteAllTextAsync(
            refusing,
            """
            const Module = require('node:module');
            const load = Module._load;
            const library = { functions: { SetProcessMitigationPolicy: () => 0 }, lib: { close() {} } };
            Module._load = (name, ...rest) => name === 'node:ffi' ? { dlopen: () => library } : load(name, ...rest);
            """);

        var run = await ChildRunner.RunAsync(options.Command, ["--require", refusing, .. options.Arguments], options.WorkingDirectory, TestDefaults.ProcessHang);

        await Assert.That(run.ExitCode).IsEqualTo(0);
        await Assert.That(Lines(run.StandardOutput)).IsEquivalentTo(["the server runs"]);

        // One line, which the session's log shows as a warning.
        await Assert.That(Lines(run.StandardError).Length).IsEqualTo(1);
        await Assert.That(StandardErrorClassifier.LooksLikeError(run.StandardError)).IsTrue();
    }

    /// <summary>
    /// The background can run for weeks and open thousands of sessions, each with a module of its own. A session that is
    /// closed is still held by its conversation, for a resume, and its files go when the conversation lets it go.
    /// </summary>
    [Test]
    public async Task ASessionThatIsLetGoLeavesNoFileOfItsLaunch()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync();

        await using (await McpTestHarness.ThroughTheProxyAsync(sessions: sessions))
        {
            await Assert.That(FilesOfLaunches(sessions)).Count().IsEqualTo(2).Because("the config file and the module lie beside each other");
            await NobodyElseHasThemAsync(sessions);
        }

        await Assert.That(FilesOfLaunches(sessions)).IsEmpty();
    }

    /// <summary>
    /// A virus scanner or a backup can have the files of a launch open while the session starts anew. A file that is held
    /// cannot be written over, so the next launch has files of its own.
    /// </summary>
    [Test]
    public async Task ASessionStartsAnewWhileAProgramHoldsTheFilesOfItsLastLaunch()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var location = SessionPath.For(Path.Combine(sessions.Root, "held-files"));

        await Assert.That((bool?)(await OpenAsync(rig, location))["isError"]).IsNotEqualTo(true);

        var first = FilesOfLaunches(sessions).ToList();
        var held = new List<FileStream>();

        await Assert.That(first.Count).IsEqualTo(2);

        try
        {
            foreach (var file in first)
            {
                held.Add(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0, FileOptions.Asynchronous));
            }

            _ = await CallAsync(rig, SessionToolSurface.Close, new JsonObject { [SessionToolSurface.SessionParameter] = location.FullPath, [SessionToolSurface.WhyParameter] = "the suite closing it" });

            var again = await CallAsync(rig, SessionToolSurface.Resume, new JsonObject
            {
                ["directory"] = location.FullPath,
                [SessionToolSurface.WhyParameter] = "the suite starting it anew",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            });

            await Assert.That((bool?)again["isError"]).IsNotEqualTo(true).Because(TextOf(again));
            await Assert.That(sessions.SessionChildren.Count).IsEqualTo(2);
            await Assert.That(FilesOfLaunches(sessions).Except(first, StringComparer.OrdinalIgnoreCase)).Count().IsEqualTo(2);
        }
        finally
        {
            foreach (var file in held)
            {
                await file.DisposeAsync();
            }
        }
    }

    [Test]
    public async Task ASessionWhoseBrowserServerDoesNotStartLeavesNoFileOfItsLaunch()
    {
        await using var sessions = await RigSessionEnvironment.FailingAsync("spawn EFTYPE");
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var refused = await OpenAsync(rig, SessionPath.For(Path.Combine(sessions.Root, "cannot-start")));

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused)).Contains("spawn EFTYPE");
        await Assert.That(FilesOfLaunches(sessions)).IsEmpty();
    }

    /// <summary>A virus scanner that has one of the two files open keeps neither the other one nor the session.</summary>
    [Test]
    public async Task AFileOfALaunchThatAProgramHoldsCostsOnlyItself()
    {
        using var scratch = await ScratchDirectory.CreateAsync("link-guard-held");

        foreach (var heldIsTheModule in new[] { false, true })
        {
            var config = Path.Combine(scratch.Path, $"config-{heldIsTheModule}.json");
            var module = await LinkGuard.WriteAsync(config);

            await File.WriteAllTextAsync(config, "{}");

            var (held, other) = heldIsTheModule ? (module, config) : (config, module);

            // BrowserAI tries once, and a virus scanner can still be reading the file that nobody is to hold here.
            await TestFiles.WaitUntilOthersLetGoAsync(other);

            await using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0, FileOptions.Asynchronous))
            {
                await ChildLaunch.DeleteFilesAsync(config);

                await Assert.That(File.Exists(held)).IsTrue();
                await Assert.That(File.Exists(other)).IsFalse();
            }
        }
    }

    /// <summary>
    /// Waits until no other program has a file of a launch open. BrowserAI tries once to delete one, and leaves it when a
    /// virus scanner is still reading it.
    /// </summary>
    private static async Task NobodyElseHasThemAsync(RigSessionEnvironment sessions)
    {
        foreach (var file in FilesOfLaunches(sessions).ToList())
        {
            await (await TestFiles.OpenAloneAsync(file, FileAccess.Read)).DisposeAsync();
        }
    }

    private static IEnumerable<string> FilesOfLaunches(RigSessionEnvironment sessions) => Directory.EnumerateFiles(sessions.Environment.InstanceDirectory);

    private static Task<JsonObject> OpenAsync(McpTestHarness rig, SessionPath location) =>
        rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Init,
            ["arguments"] = new JsonObject
            {
                ["directory"] = location.FullPath,
                ["purpose"] = "a launch and its files",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            },
        });

    /// <summary>A launch as the product makes one, with a script in Playwright's place and a link in its working folder.</summary>
    private static async Task<(ChildProcessOptions Options, string Away)> LaunchAsync(ScratchDirectory scratch, string script)
    {
        var payload = await ScriptedPayload.CreateAsync(Path.Combine(scratch.Path, "payload"), script);
        var session = SessionPath.For(Path.Combine(scratch.Path, "session"));
        var output = Path.Combine(session.FullPath, SessionLayout.OutputFolderName);
        var away = Directory.CreateDirectory(Path.Combine(scratch.Path, "away")).FullName;

        await SessionLayout.CreateAsync(session);
        _ = Directory.CreateDirectory(Path.Combine(output, "plain"));
        await PathAliases.JunctionAsync(Path.Combine(output, "link"), away);

        return (
            await ChildLaunch.CreateAsync(
                payload,
                BrowserAiPaths.BrowsersDirectory,
                output,
                Path.Combine(scratch.Path, "config.json"),
                BrowserConfiguration.ForSession(session, headed: false, ProvisionedBrowsers.Chromium, transcript: false, RunOptions.Default)),
            away);
    }

    private static string[] Lines(string text) => text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Whether Windows refuses such links to a process, or <see langword="null"/> when it has ended or cannot be asked.</summary>
    private static bool? HasTheGuard(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);

            return GetProcessMitigationPolicy(process.SafeHandle, RedirectionTrustPolicy, out var flags, sizeof(uint)) ? (flags & 1) is not 0 : null;
        }
        catch (Exception gone) when (gone is Win32Exception or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessMitigationPolicy(SafeProcessHandle hProcess, int mitigationPolicy, out uint lpBuffer, nuint dwLength);
}
