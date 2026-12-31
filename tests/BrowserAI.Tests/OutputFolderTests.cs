// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Protocol;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// Nothing in a session's <c>output</c> folder is started, loaded or read as a setting.
/// </summary>
/// <remarks>
/// The folder is the working folder of the session's node, so a program that looks for a file "here" looks among what
/// sites had downloaded. The test plants files under the names that Node.js, Playwright and the browsers know, opens
/// the session on them and drives its real browser. Every planted script writes a mark, and a planted library is found
/// among the modules of the session's processes. The start of a program by its bare name is not in it: that is a
/// variable in the child's environment, with a test of its own.
/// </remarks>
internal sealed class OutputFolderTests
{
    /// <summary>
    /// Libraries that the browsers name in their own files and that lie neither beside them nor in System32, so that a
    /// search for one goes on to the working folder, and three that Windows has, for a search in the wrong order.
    /// </summary>
    private static readonly string[] Libraries =
    [
        "atidxx32.dll", "d3dcompiler_46.dll", "dxil.dll", "gssapi64.dll", "igd10umd32.dll", "libtranslatekit.dll",
        "mfh264dec.dll", "mozwer.dll", "msdia140.dll", "nspr4.dll", "renderdoc.dll", "soda.dll", "uiautomation.dll",
        "winpixeventruntime.dll", "wmfclearkey.dll", "xpcom.dll", "cryptbase.dll", "dbghelp.dll", "version.dll",
    ];

    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task NothingInTheOutputFolderIsRunOrLoadedByASession(string browser)
    {
        ArgumentNullException.ThrowIfNull(browser);

        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var firefox = browser is ProvisionedBrowsers.Firefox;

        if (firefox)
        {
            await SuiteEnvironment.RequireProvisionedFirefoxAsync();
        }
        else
        {
            await SuiteEnvironment.RequireProvisionedChromiumAsync();
        }

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, realSessionChildren: true);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, $"planted-{browser}");
        var output = Path.Combine(directory, SessionLayout.OutputFolderName);
        var marks = Directory.CreateDirectory(Path.Combine(sessions.Root, $"marks-{browser}")).FullName;

        _ = await CallOkAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session whose output folder holds files that must not run",
            ["browser"] = browser,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        _ = await CallOkAsync(rig, SessionToolSurface.Close, new JsonObject
        {
            [SessionToolSurface.SessionParameter] = directory,
            [SessionToolSurface.WhyParameter] = "the suite planting files before the session opens again",
        });

        await PlantAsync(output, marks);

        // The two ways of looking do find what is there: a node that asks for a planted module runs it, and a planted
        // library in this process is among its modules.
        await RunTheControlAsync(output);
        await Assert.That(MarksIn(marks)).IsEquivalentTo(["module-playwright-core"]);
        await TestFiles.WaitUntilOthersLetGoAsync(Path.Combine(marks, "module-playwright-core"));
        File.Delete(Path.Combine(marks, "module-playwright-core"));

        var library = NativeLibrary.Load(Path.Combine(output, Libraries[0]));

        try
        {
            await Assert.That(ModulesOf(Environment.ProcessId).Where(module => IsIn(output, module)).Count()).IsEqualTo(1);
        }
        finally
        {
            NativeLibrary.Free(library);
        }

        _ = await CallOkAsync(rig, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            [SessionToolSurface.WhyParameter] = "the suite opening the session on the planted files",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        _ = await CallOkAsync(rig, "browser_navigate", new JsonObject
        {
            [SessionToolSurface.SessionParameter] = directory,
            [SessionToolSurface.WhyParameter] = "the suite starting the session's browser",
            ["url"] = "data:text/html,<canvas id=c></canvas><script>c.getContext('webgl')</script><p>planted</p>",
        });

        _ = await CallOkAsync(rig, "browser_take_screenshot", new JsonObject
        {
            [SessionToolSurface.SessionParameter] = directory,
            [SessionToolSurface.WhyParameter] = "the suite having the browser draw the page",
        });

        var child = sessions.RealSessionChildren[^1];
        var programs = Path.GetDirectoryName(firefox ? BrowserAiPaths.FirefoxExecutable : BrowserAiPaths.ExpectedChromiumExecutable)!;
        var engine = firefox ? "xul.dll" : "chrome.dll";

        IReadOnlyList<string> ofTheNode = [];
        List<string> ofTheBrowser = [];
        var planted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // A helper that has ended or that Windows keeps closed is left out. The browser's engine and node have to be there,
        // and Windows can refuse to list the modules of a process that is loading one, so they are read until both are. A
        // planted one counts in whichever look it was seen.
        _ = await WaitForAsync(
            () =>
            {
                var modules = child.JobProcessIds().ToDictionary(static process => process, ModulesOf);
                var all = modules.Values.SelectMany(static read => read).ToList();

                ofTheNode = modules.GetValueOrDefault(child.ProcessId!.Value, []);
                ofTheBrowser = [.. all.Where(module => IsIn(programs, module)).Select(static module => Path.GetFileName(module))];
                planted.UnionWith(all.Where(module => IsIn(output, module)));

                return ofTheNode.Count > 0 && ofTheBrowser.Contains(engine);
            },
            TestDefaults.ProcessHang);

        await Assert.That(ofTheBrowser).Contains(engine).Because("the browser runs, and its modules were read");
        await Assert.That(ofTheNode).IsNotEmpty().Because("this is the session's node");
        await Assert.That(planted).IsEmpty();

        _ = await CallOkAsync(rig, SessionToolSurface.Close, new JsonObject
        {
            [SessionToolSurface.SessionParameter] = directory,
            [SessionToolSurface.WhyParameter] = "the suite ending the browser, which is the last thing that could run a file",
        });

        await Assert.That(MarksIn(marks)).IsEmpty();
    }

    /// <summary>Plants every file. A script writes a mark named after itself.</summary>
    private static async Task PlantAsync(string output, string marks)
    {
        string script(string mark) =>
            $"require('fs').writeFileSync({JsonValue.Create(Path.Combine(marks, mark))!.ToJsonString()}, '');";

        foreach (var module in (string[])["playwright-core", "playwright", "@playwright/mcp", "dotenv", "bufferutil", "utf-8-validate", "fsevents"])
        {
            await WriteAsync(Path.Combine(output, "node_modules", module, "index.js"), script($"module-{module.Replace('/', '-')}"));
        }

        await WriteAsync(Path.Combine(output, "preload.js"), script("preload"));
        await WriteAsync(Path.Combine(output, "init-page.js"), script("init-page"));
        await WriteAsync(Path.Combine(output, "playwright.config.js"), script("playwright-config"));
        await WriteAsync(Path.Combine(output, "package.json"), """{ "main": "./preload.js", "type": "commonjs" }""");
        await WriteAsync(Path.Combine(output, "node.config.json"), """{ "nodeOptions": { "require": ["./preload.js"] } }""");
        await WriteAsync(Path.Combine(output, ".npmrc"), "node-options=--require ./preload.js\n");
        await WriteAsync(Path.Combine(output, ".env"), "NODE_OPTIONS=--require ./preload.js\n");
        await WriteAsync(Path.Combine(output, "playwright.env"), "NODE_OPTIONS=--require ./preload.js\n");

        foreach (var settings in (string[])[".playwright/cli.config.json", "playwright-mcp.config.json", "config.json"])
        {
            await WriteAsync(Path.Combine(output, settings), """{ "browser": { "initPage": ["./init-page.js"] } }""");
        }

        var harmless = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "normaliz.dll");

        foreach (var library in Libraries)
        {
            await TestFiles.CopyAsync(harmless, Path.Combine(output, library));
        }
    }

    private static async Task WriteAsync(string path, string text)
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, text);
    }

    /// <summary>Has the shipped node ask for a module by its name in the folder with the planted files.</summary>
    private static async Task RunTheControlAsync(string output)
    {
        using var job = JobObject.CreateKillOnClose();
        using var node = await JobLauncher.Start(
            job,
            RepositoryPayload.Layout.NodeExecutable,
            ["-e", "require('playwright-core')"],
            output,
            ChildEnvironment.Build());

        await Assert.That(await node.WaitForExitAsync(TestDefaults.ProcessHang)).IsTrue();
        await Assert.That(node.TryReadExitCode()).IsEqualTo(0);
    }

    private static IReadOnlyList<string> MarksIn(string marks) =>
        [.. Directory.EnumerateFiles(marks).Select(mark => Path.GetFileName(mark))];

    /// <summary>The full paths of a process's modules, or none when it has ended or cannot be read.</summary>
    private static IReadOnlyList<string> ModulesOf(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return [.. process.Modules.Cast<ProcessModule>().Select(module => module.FileName)];
        }
        catch (Exception gone) when (gone is Win32Exception or ArgumentException or InvalidOperationException)
        {
            return [];
        }
    }

    private static bool IsIn(string folder, string path) =>
        path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
