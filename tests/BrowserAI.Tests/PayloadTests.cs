// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using System.Text.RegularExpressions;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// The payload follows upstream, and the assembled tree is what its records say.
/// </summary>
/// <remarks>
/// <c>Directory.Packages.props</c> is guarded by <see cref="BuildConfigurationTests"/>; this guards
/// the other place a version is declared, <c>upstream/payload/</c>. Tests that read the assembled tree
/// under <c>payload/</c> ask <see cref="SuiteEnvironment"/> for it first, because a scan of a
/// tree that is not there passes.
/// </remarks>
internal sealed partial class PayloadTests
{
    private static readonly string[] ExpectedDependencies = ["@playwright/mcp"];

    /// <summary>The extensions of native binaries on any platform, because the tree has to be portable everywhere.</summary>
    private static readonly HashSet<string> NativeExtensions =
        new([".node", ".dll", ".exe", ".so", ".dylib", ".a", ".lib", ".pdb"], StringComparer.OrdinalIgnoreCase);

    private static readonly string[] TheOnePortableBinary =
        ["node_modules/playwright-core/lib/webp_codec.wasm"];

    [Test]
    public async Task ThePayloadDeclaresOneDependencyAndItIsADistTag()
    {
        using var manifest = await ReadJsonAsync("package.json");

        var dependencies = manifest.RootElement.GetProperty("dependencies")
            .EnumerateObject()
            .Select(property => (property.Name, Value: property.Value.GetString()))
            .ToList();

        // playwright-core arrives as @playwright/mcp's own exact dependency. npm's `latest` of it is
        // another version, so declaring it here would install the wrong one without an error.
        await Assert.That(dependencies.Select(dependency => dependency.Name))
            .IsEquivalentTo(ExpectedDependencies);

        // `latest` makes the payload build resolve again on every run. A range like `^0.0.79` looks as
        // loose, and pins everything for a 0.0.x package.
        await Assert.That(dependencies[0].Value).IsEqualTo("latest");
    }

    /// <summary>
    /// A payload without one of the files that an install cannot do without says which one, also when the file is there
    /// and empty. They are the ones that the Playwright in the payload loads.
    /// </summary>
    [Test]
    public async Task APayloadThatLacksAFileOfPlaywrightNamesIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("payload-lacks-a-file");

        var payload = await ScriptedPayload.CreateAsync(Path.Combine(scratch.Path, "payload"), "// Never run here.");
        var whole = RepositoryPayload.Layout;
        var library = Path.Combine(Path.GetDirectoryName(whole.BrowsersManifest)!, "lib");

        // As cli.js begins an install. It then downloads in a process of its own, which runs the last script.
        var (exit, loaded) = await RunAsync(
            whole.NodeExecutable,
            [
                "-e",
                "const lib = process.argv[1]; const { program } = require(lib + '/utilsBundle'); require(lib + '/coreBundle').libCli.decorateProgram(program); console.log(Object.keys(require.cache).join('|'));",
                library,
            ]);

        await Assert.That(exit).IsEqualTo(0).Because(loaded);
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(library, "coreBundle.js"))).Contains("libPath(\"entry\", \"oopBrowserDownload.js\")");
        await Assert.That(whole.PlaywrightFiles).IsEquivalentTo(loaded.Trim().Split('|').Append(Path.Combine(library, "entry", "oopBrowserDownload.js")));

        // The control: neither payload lacks anything.
        payload.Verify(toInstall: true);
        whole.Verify(toInstall: true);

        await KeptOnRed.WaitUntilOthersLetGoAsync(payload.Root);

        foreach (var file in payload.PlaywrightFiles)
        {
            await File.WriteAllBytesAsync(file, []);
            await Assert.That(() => payload.Verify(toInstall: true)).Throws<FileNotFoundException>().WithMessageContaining(file, StringComparison.Ordinal);

            await RemoveAsync(file);
            await Assert.That(() => payload.Verify(toInstall: true)).Throws<FileNotFoundException>().WithMessageContaining(file, StringComparison.Ordinal);

            await File.WriteAllTextAsync(file, "{}");
        }
    }

    /// <summary>
    /// A session whose browser is there needs what Playwright loads when it starts, and not the script that only a
    /// download runs. An install and a reinstall are refused without any of them.
    /// </summary>
    [Test]
    public async Task ASessionStartsWithoutTheScriptThatOnlyADownloadRuns()
    {
        using var scratch = await ScratchDirectory.CreateAsync("payload-lacks-the-download-script");

        var payload = await ScriptedPayload.CreateAsync(Path.Combine(scratch.Path, "payload"), "// Never run here.");
        var notNeeded = new List<string>();

        foreach (var file in payload.PlaywrightFiles)
        {
            await RemoveAsync(file);

            try
            {
                _ = await BrowserlessChild.OptionsAsync(scratch.Path, "lacks-a-file", payload: payload);
                notNeeded.Add(Path.GetFileName(file));
            }
            catch (FileNotFoundException incomplete)
            {
                await Assert.That(incomplete.Message).Contains(file);
            }

            await Assert.That(installAsync).Throws<FileNotFoundException>().WithMessageContaining(file, StringComparison.Ordinal);
            await Assert.That(await FileSystemThread.RunAsync(payload.WhyUnusableHere)).Contains(file);

            await File.WriteAllTextAsync(file, "{}");
        }

        await Assert.That(string.Join(", ", notNeeded)).IsEqualTo("oopBrowserDownload.js");

        async Task installAsync()
        {
            using var run = await NodeInstallerRun.StartAsync(payload, ProvisionedBrowsers.Chromium, Path.Combine(scratch.Path, "browsers"), NullLogger.Instance);
        }
    }

    /// <summary>Removes a file that was just written, once a virus scanner has let go of it.</summary>
    private static async Task RemoveAsync(string file) =>
        _ = await RenameWindow.WaitOutWhereNoOwnerIsPossibleAsync(() =>
        {
            File.Delete(file);
            return true;
        });

    [Test]
    public async Task TheLockRecordsUpstreamsOwnExactPinOfPlaywrightCore()
    {
        var declared = await DeclaredPlaywrightCoreAsync();

        // An exact version and no range, or the payload would float on a second axis. The comparison
        // with the resolved version below also fails when an `overrides` entry is added.
        await Assert.That(declared).DoesNotContain("^");
        await Assert.That(declared).DoesNotContain("~");
        await Assert.That(declared).DoesNotContain("*");
        await Assert.That(declared).DoesNotContain(" ");

        var resolved = (await ReadJsonAsync("package-lock.json")).RootElement
            .GetProperty("packages")
            .GetProperty("node_modules/playwright-core")
            .GetProperty("version")
            .GetString();

        await Assert.That(resolved)
            .IsEqualTo(declared)
            .Because(
                "playwright-core ships as @playwright/mcp's own exact dependency and nothing else resolves it. "
                + "A resolved version that is not the declared one means something in upstream/payload/package.json "
                + "holds it somewhere else, which is a change to the versioning policy: see "
                + "internals/decisions/updates.md.");
    }

    [Test]
    public async Task TheAssembledManifestDeclaresWhatTheCommittedLockRecords()
    {
        // The running child is built from the assembled manifest and the other tests read the committed
        // lock, so the two have to say the same.
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(
            RepositoryPayload.Layout.Root, "mcp", "node_modules", "@playwright", "mcp", "package.json")));

        await Assert.That(manifest.RootElement.GetProperty("dependencies").GetProperty("playwright-core").GetString())
            .IsEqualTo(await DeclaredPlaywrightCoreAsync());

        using var installed = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(
            RepositoryPayload.Layout.Root, "mcp", "node_modules", "playwright-core", "package.json")));

        await Assert.That(installed.RootElement.GetProperty("version").GetString())
            .IsEqualTo(await DeclaredPlaywrightCoreAsync());
    }

    [Test]
    public async Task TheVendoredTreeCarriesNoPlatformNativeBinary()
    {
        // That the tree has no native binary makes the JS half of the payload portable text. A dependency
        // upstream adds can end that without a word, and a `.node` file would need a toolchain the
        // installer does not carry. `node\` is outside the scan: `node.exe` is a native binary.
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var mcp = new DirectoryInfo(Path.Combine(RepositoryPayload.Layout.Root, "mcp"));

        var native = mcp.EnumerateFiles("*", SearchOption.AllDirectories)
            .Where(file => NativeExtensions.Contains(file.Extension))
            .Select(file => Path.GetRelativePath(mcp.FullName, file.FullName))
            .Order(StringComparer.Ordinal)
            .ToList();

        await Assert.That(string.Join(", ", native)).IsEmpty();
    }

    [Test]
    public async Task TheOneNonJavaScriptArtefactInTheTreeIsPortableAndIsNamed()
    {
        // The one file that is not JavaScript is a `.wasm`, which is portable bytecode. It is allowed by
        // name and not by extension, so that a second one fails.
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var mcp = new DirectoryInfo(Path.Combine(RepositoryPayload.Layout.Root, "mcp"));

        var portable = mcp.EnumerateFiles("*.wasm", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(mcp.FullName, file.FullName).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToList();

        await Assert.That(portable).IsEquivalentTo(TheOnePortableBinary);
    }

    [Test]
    public async Task TheAssembledPayloadSatisfiesTheFourChecksThatLivedOnlyInTheBuildScript()
    {
        // A payload that was assembled wrongly is caught here, because the suite never runs the build
        // script that checks the same.
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var layout = RepositoryPayload.Layout;
        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(layout.Root, "payload.json")));

        // 1: node.exe says its version itself. The manifest beside it proves nothing about the program.
        var recorded = manifest.RootElement.GetProperty("node").GetProperty("version").GetString();
        var (versionExit, versionOutput) = await RunAsync(layout.NodeExecutable, ["--version"]);

        await Assert.That(versionExit).IsEqualTo(0);
        await Assert.That(versionOutput.Trim()).IsEqualTo(recorded);

        // 2: the vendored cli.js runs under that node, so a tree that installs and cannot start is caught.
        var (helpExit, helpOutput) = await RunAsync(layout.NodeExecutable, [layout.PlaywrightMcpCli, "--help"]);

        await Assert.That(helpExit).IsEqualTo(0);
        await Assert.That(helpOutput).Contains("Usage:");

        // 3: Node's LICENSE has to ship, or the payload may not be redistributed. `.links/` appears when
        // somebody runs an installer with PLAYWRIGHT_BROWSERS_PATH pointed at the staging tree.
        await Assert.That(Directory.Exists(Path.Combine(layout.Root, "mcp", ".links"))).IsFalse();
        await Assert.That(Directory.Exists(Path.Combine(layout.Root, "node", ".links"))).IsFalse();
        await Assert.That(File.Exists(Path.Combine(layout.Root, "node", "LICENSE"))).IsTrue();
    }

    /// <summary>
    /// The payload goes to every user, so nothing the build writes into it names a folder of the
    /// person who built it.
    /// </summary>
    /// <remarks>
    /// The files read are the build's own record, the package file with its lock, and npm's note of what
    /// it installed. What Node, the npm packages and RegisterAI ship is not the build's to change.
    /// </remarks>
    [Test]
    public async Task NoFileTheBuildWritesIntoThePayloadNamesAUsersFolder()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var root = RepositoryPayload.Layout.Root;
        var mcp = Path.Combine(root, "mcp");

        string[] files =
        [
            .. Directory.EnumerateFiles(root),
            .. Directory.EnumerateFiles(mcp),
            .. Directory.EnumerateFiles(Path.Combine(mcp, "node_modules")),
        ];

        // Without these the scan reads something other than the payload.
        await Assert.That(files.Select(Path.GetFileName)).Contains("payload.json");
        await Assert.That(files.Select(Path.GetFileName)).Contains("package-lock.json");

        foreach (var file in files)
        {
            await Assert.That(UsersFolder().Match(await File.ReadAllTextAsync(file)).Value).IsEmpty()
                .Because($"'{Path.GetRelativePath(root, file)}' ships, so it names no user's folder; build/payload/Build-Payload.ps1 -FromLock writes the payload anew");
        }
    }

    [Test]
    [Arguments("""{"root": "C:\\Users\\someone\\AppData"}""")]
    [Arguments("""{"root": "C:/Users/someone/AppData"}""")]
    [Arguments("""{"root": "/c/users/someone"}""")]
    [Arguments("""{"root": "file:///C:/Users/someone"}""")]
    public async Task AUsersFolderIsFoundInEverySpelling(string text) =>
        await Assert.That(UsersFolder().IsMatch(text)).IsTrue();

    [GeneratedRegex(@"\b[a-z]:?[\\/]+users[\\/]", RegexOptions.IgnoreCase)]
    private static partial Regex UsersFolder();

    [Test]
    [Property("Ring", "Browser")]
    public async Task TheBrowsersRootHoldsFullChromiumAndNoHeadlessShell()
    {
        // BrowserAI uses full Chromium in every mode, so `--no-shell` has to stay: without it every
        // machine downloads a headless shell of 268 MB that nothing uses. The outer directory of
        // upstream's path uses underscores and the inner one dashes.
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        await Assert.That(File.Exists(BrowserAiPaths.ExpectedChromiumExecutable)).IsTrue();
        await Assert.That(BrowserAiPaths.ExpectedChromiumExecutable).Contains("chrome-win64");
        await Assert.That(BrowserAiPaths.ChromiumDirectory).Contains("chromium-");
        await Assert.That(Directory.Exists(BrowserAiPaths.HeadlessShellDirectory)).IsFalse();
    }

    [Test]
    public async Task UpstreamStillSerialisesEveryInstallOnOneLockOverTheWholeBrowsersRoot()
    {
        // BrowserAI's provisioning mutex is per browsers root and family, so a chromium and a firefox
        // install run at the same time, and both write `ffmpeg` and `winldd` into the one root. Only
        // upstream keeps those two apart: `registry.install()` holds a lock at
        // `<PLAYWRIGHT_BROWSERS_PATH>\__dirlock` for the whole install. A Playwright that drops the lock
        // fails here. See internals/facts/playwright-files.md.
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var bundle = await File.ReadAllTextAsync(Path.Combine(
            RepositoryPayload.Layout.Root,
            "mcp",
            "node_modules",
            "playwright-core",
            "lib",
            "coreBundle.js"));

        // Each text occurs once in the bundle, so an index names one place. A rename upstream fails here.
        var install = bundle.IndexOf("async install(executablesToInstall", StringComparison.Ordinal);
        var lockfileName = bundle.IndexOf("\"__dirlock\"", StringComparison.Ordinal);
        var acquire = bundle.IndexOf("await lock(registryDirectory", StringComparison.Ordinal);
        var perExecutable = bundle.IndexOf("executable._install(", StringComparison.Ordinal);
        var release = bundle.IndexOf("releaseLock()", StringComparison.Ordinal);

        await Assert.That(install).IsGreaterThanOrEqualTo(0);
        await Assert.That(lockfileName).IsGreaterThanOrEqualTo(0);
        await Assert.That(acquire).IsGreaterThanOrEqualTo(0);
        await Assert.That(perExecutable).IsGreaterThanOrEqualTo(0);
        await Assert.That(release).IsGreaterThanOrEqualTo(0);

        // Taken before the loop over the executables and released after it. A lock per executable would
        // not keep two installs apart.
        await Assert.That(lockfileName).IsGreaterThan(install);
        await Assert.That(acquire).IsGreaterThan(lockfileName);
        await Assert.That(perExecutable).IsGreaterThan(acquire);
        await Assert.That(release).IsGreaterThan(perExecutable);

        // And it covers the root both families are pointed at.
        await Assert.That(bundle).Contains("registryDirectory = ", StringComparison.Ordinal);
        await Assert.That(bundle).Contains("getFromENV(\"PLAYWRIGHT_BROWSERS_PATH\")", StringComparison.Ordinal);
    }

    /// <summary>A payload that resolved to other versions makes the published binary stale.</summary>
    /// <remarks>
    /// A publish copies the payload beside the executable, so without this the tests would drive an
    /// old payload that reads as fresh. The list of watched files is asserted, because a freshness
    /// check says nothing about a file it does not watch.
    /// </remarks>
    [Test]
    public async Task TheFreshnessCheckWatchesThePayloadsProvenanceStamp()
    {
        var watched = PublishedSlice.FreshnessInputs
            .Select(file => Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName).Replace('\\', '/'))
            .ToList();

        // The control: an empty list cannot pass.
        await Assert.That(watched).Contains("src/BrowserAI/Program.cs");
        await Assert.That(watched).Contains("third-party/sqlite/sqlite3.c");

        await Assert.That(watched)
            .Contains("upstream/payload/package-lock.json")
            .Because("a publish copies the resolved payload beside the executable, so a re-resolve that moved @playwright/mcp, playwright-core or node must make the publish stale -- and the lock is the committed record of exactly that resolution, while the resolved tree itself is gitignored and pruned from every walk");

        // A FileInfo of a missing file has a write time of 1601, so it is never newer than the binary and
        // would watch nothing.
        await Assert.That(PublishedSlice.PayloadProvenanceStamp.Exists)
            .IsTrue()
            .Because("a missing file never reads as newer than the binary, so a freshness input that is not there is indistinguishable from one that never fires");
    }

    /// <summary>
    /// Whatever says that the payload is missing or broken names the command that makes the one the commit records.
    /// Without <c>-FromLock</c> the same script takes the newest versions, which is the first step of a review, and the
    /// next build fails on them. So does the script that takes RegisterAI alone.
    /// </summary>
    [Test]
    [Arguments("build/payload/Build-Payload.ps1", 8)]
    [Arguments("build/payload/Get-RegisterAi.ps1", 3)]
    public async Task EveryMessageAboutThePayloadNamesTheCommandThatTakesWhatTheCommitRecords(string command, int messages)
    {
        var bare = new List<string>();
        var whole = 0;

        foreach (var file in RepositoryLayout.SourceAndScriptFiles.Append(new FileInfo(Path.Combine(RepositoryLayout.Root.FullName, "build", "UpstreamSnapshots.targets"))))
        {
            // This file has the bare command above, and the script's own page has both.
            if (file.Name is "PayloadTests.cs" || command.EndsWith("/" + file.Name, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var line in (await RepositoryLayout.ReadCodeAsync(file)).Split('\n').Where(line => line.Contains(command, StringComparison.Ordinal)))
            {
                if (line.Contains(command + " -FromLock", StringComparison.Ordinal))
                {
                    whole++;
                }
                else
                {
                    bare.Add($"{file.Name}: {line.Trim()}");
                }
            }
        }

        await Assert.That(string.Join(Environment.NewLine, bare)).IsEmpty();
        await Assert.That(whole).IsGreaterThanOrEqualTo(messages);
    }

    /// <summary>
    /// The payload build downloads the browser of the tests with the program's own guard before Playwright's installer. So
    /// a session that lies in the folder of a browser stays, and the browser comes from Playwright's own sites.
    /// </summary>
    /// <remarks>What the guard does is in <see cref="InstallerGuardTests"/>.</remarks>
    [Test]
    public async Task ThePayloadBuildInstallsItsBrowserBehindTheGuard()
    {
        var script = await RepositoryLayout.ReadCodeAsync(new FileInfo(RepositoryLayout.Script("Build-Payload.ps1")));
        var installs = script.Split('\n').Where(static line => line.Contains("'cli.js') install-browser ", StringComparison.Ordinal)).ToList();

        await Assert.That(installs.Count).IsEqualTo(1);
        await Assert.That(installs[0]).Contains("& $nodeExe --require $guard (");
        await Assert.That(script).Contains("$guard = Join-Path $PSScriptRoot '..' '..' 'src' 'BrowserAI' 'Runtime' 'installer-guard.cjs' -Resolve");
        await Assert.That(RepositoryLayout.ProductFile("Runtime", "installer-guard.cjs").Exists).IsTrue();
    }

    /// <summary>
    /// The payload build ends before it downloads anything when the browser of the tests runs and has lost the file that
    /// marks it complete, because Playwright's installer deletes that folder. A browser that has the file is left alone by
    /// the installer, so the build goes on.
    /// </summary>
    /// <remarks>As in <see cref="FromTheLockThePayloadBuildTakesWhatTheCommitRecords"/>, the script ends at its first read from nodejs.org.</remarks>
    [Test]
    [Property("Ring", "Scripts")]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ThePayloadBuildEmptiesNoBrowserThatStillRuns(bool isComplete)
    {
        using var scratch = await ScratchDirectory.CreateAsync("payload-under-a-running-browser");
        using var scope = new JobObjectScope();

        var directory = Path.Combine(scratch.Path, "browsers", $"chromium-{BrowserAiPaths.ChromiumRevision}");
        var (running, _) = await PlantedProcess.StartInAsync(scope, Path.Combine(directory, "chrome-win64"), directory);

        if (isComplete)
        {
            await InstallationMarker.WriteAsync(directory);
        }

        var (_, _, said) = await BuildPayloadAsync(scratch.Path);

        await Assert.That(said.Contains("Resolving the newest Node LTS", StringComparison.Ordinal)).IsEqualTo(isComplete).Because(said);
        await Assert.That(said.Contains($"pid {running.Id}", StringComparison.Ordinal)).IsEqualTo(!isComplete).Because(said);
    }

    /// <summary>
    /// With <c>-FromLock</c> the payload build installs from the committed lock, asks for the Node the
    /// commit records, and leaves the lock as it is. Without it, npm resolves anew and its lock replaces
    /// the committed one.
    /// </summary>
    /// <remarks>
    /// A copy of the script runs in a scratch folder with an npm of its own, which writes the newest lock
    /// at every install and keeps the one it is handed at <c>npm ci</c>. The proxy is an address nobody
    /// listens on, so the script ends at its first read from nodejs.org.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task FromTheLockThePayloadBuildTakesWhatTheCommitRecords()
    {
        var (taken, written, said) = await runAsync("from-lock", "-SkipBrowser", "-FromLock");

        await Assert.That(taken).Contains(Committed);
        await Assert.That(taken).DoesNotContain(Newest);
        await Assert.That(written).IsEqualTo(LockOf(Committed));
        await Assert.That(said).Contains("Taking Node v20.0.0");

        (taken, written, said) = await runAsync("newest", "-SkipBrowser");

        await Assert.That(taken).Contains(Newest);
        await Assert.That(written).IsEqualTo(LockOf(Newest));
        await Assert.That(said).Contains("Resolving the newest Node LTS");

        static async Task<(string Installed, string Kept, string Output)> runAsync(string label, params string[] arguments)
        {
            using var scratch = await ScratchDirectory.CreateAsync("payload-" + label);

            return await BuildPayloadAsync(scratch.Path, arguments);
        }
    }

    /// <summary>The version of Playwright that the lock of <see cref="BuildPayloadAsync"/> records.</summary>
    private const string Committed = "1.0.0";

    /// <summary>The version of Playwright that the npm of <see cref="BuildPayloadAsync"/> finds.</summary>
    private const string Newest = "2.0.0";

    /// <summary>
    /// Runs a copy of the payload build in a folder, with an npm of its own that downloads nothing, until it asks
    /// nodejs.org, where nobody answers.
    /// </summary>
    /// <param name="root">The folder, in which <c>browsers</c> is the browsers root.</param>
    /// <param name="arguments">The script's arguments beside that root.</param>
    /// <returns>The lock that npm installed, the lock that is in the repository after it, and what the script said.</returns>
    private static async Task<(string Installed, string Kept, string Output)> BuildPayloadAsync(string root, params string[] arguments)
    {
        var recorded = Directory.CreateDirectory(Path.Combine(root, "upstream", "payload")).FullName;
        var tools = Directory.CreateDirectory(Path.Combine(root, "tools")).FullName;
        var snapshots = Directory.CreateDirectory(Path.Combine(root, "upstream", "snapshots")).FullName;
        var script = RepositoryLayout.ScriptIn(root, "Build-Payload.ps1");
        var kept = Path.Combine(recorded, "package-lock.json");

        await TestFiles.CopyAsync(RepositoryLayout.Script("Build-Payload.ps1"), script);
        await File.WriteAllTextAsync(Path.Combine(recorded, "package.json"), "{}");
        await File.WriteAllTextAsync(kept, LockOf(Committed));
        await File.WriteAllTextAsync(Path.Combine(snapshots, "tools-list.json"), "{\"resolvedFrom\":{\"node\":\"v20.0.0\"}}");
        await File.WriteAllTextAsync(Path.Combine(tools, "newest.json"), LockOf(Newest));
        await File.WriteAllBytesAsync(Path.Combine(tools, "browsers.json"), RepositoryCopy.Bytes(RepositoryCopy.BrowsersSnapshot));
        await File.WriteAllTextAsync(
            Path.Combine(tools, "npm.cmd"),
            "@echo off\r\n"
            + "if \"%1\"==\"install\" copy /y \"%~dp0newest.json\" package-lock.json >nul\r\n"
            + "if \"%1\"==\"ci\" copy /y package-lock.json \"%~dp0installed.json\" >nul\r\n"
            + "if \"%1\"==\"ci\" mkdir node_modules\\playwright-core\r\n"
            + "if \"%1\"==\"ci\" copy /y \"%~dp0browsers.json\" node_modules\\playwright-core >nul\r\n"
            + "exit /b 0\r\n");

        var run = await ChildRunner.RunAsync(
            "pwsh",
            ["-NoProfile", "-NonInteractive", "-File", script, "-BrowsersPath", Path.Combine(root, "browsers"), .. arguments],
            root,
            TestDefaults.ProcessHang,
            new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["PATH"] = tools + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"),
                ["HTTPS_PROXY"] = "http://127.0.0.1:9",
                ["NO_PROXY"] = null,
            });
        var output = run.StandardOutput + run.StandardError;
        var installed = Path.Combine(tools, "installed.json");

        await Assert.That(File.Exists(installed)).IsTrue().Because($"the script never came to `npm ci`: {output}");

        return (await File.ReadAllTextAsync(installed), await File.ReadAllTextAsync(kept), output);
    }

    /// <summary>A lock with one version of <c>@playwright/mcp</c> and the <c>playwright-core</c> it asks for.</summary>
    private static string LockOf(string version) => $$$"""
        {
          "packages": {
            "": {},
            "node_modules/@playwright/mcp": { "version": "{{{version}}}", "dependencies": { "playwright-core": "{{{version}}}" } },
            "node_modules/playwright-core": { "version": "{{{version}}}" }
          }
        }
        """;

    private static async Task<(int ExitCode, string Output)> RunAsync(string executable, string[] arguments)
    {
        // Through the product's launcher, which opens no console window and parks no thread on a pipe.
        // The working directory is explicit, because an unset one is the test host's.
        var run = await ChildRunner.RunAsync(executable, arguments, RepositoryLayout.Root.FullName, TestDefaults.ProcessHang);

        return (run.ExitCode ?? -1, run.StandardOutput + run.StandardError);
    }

    /// <summary>The exact <c>playwright-core</c> version <c>@playwright/mcp</c> pins, as the committed lock records it.</summary>
    private static async Task<string?> DeclaredPlaywrightCoreAsync()
    {
        using var lockFile = await ReadJsonAsync("package-lock.json");

        return lockFile.RootElement
            .GetProperty("packages")
            .GetProperty("node_modules/@playwright/mcp")
            .GetProperty("dependencies")
            .GetProperty("playwright-core")
            .GetString();
    }

    // Nothing here ranks playwright-core versions: upstream's shapes differ, such as
    // `1.64.0-alpha-1789764292000`, so a version is only ever compared for equality.

    private static async Task<JsonDocument> ReadJsonAsync(string name) =>
        JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(RepositoryLayout.Root.FullName, "upstream", "payload", name)));
}
